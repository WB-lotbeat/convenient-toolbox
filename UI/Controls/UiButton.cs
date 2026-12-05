using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>按钮外观风格</summary>
    public enum UiButtonStyle
    {
        /// <summary>主按钮：黄底深字，一个界面只放一个（最重要的动作）</summary>
        Primary,
        /// <summary>次按钮：白底灰边</summary>
        Secondary,
        /// <summary>幽灵按钮：无底色，只有文字（用在标题栏右侧这类地方）</summary>
        Ghost,
        /// <summary>危险按钮：红底白字</summary>
        Danger
    }

    /// <summary>
    /// 自绘圆角按钮。
    ///
    /// 【为什么不用原生 Button】WinForm 自带按钮是 Windows 经典方角样式，
    /// 放在深色侧边栏和卡片里会非常突兀。这里继承 Button 但完全自己绘制，
    /// 既保留 Click 事件、键盘操作、Tab 焦点等原生行为，又拿到现代外观。
    ///
    /// 【质感从哪来】四个细节叠加：
    ///   1. 垂直渐变（上亮下暗）→ 看起来是"有厚度的实体"，不是一张纸；
    ///   2. 顶部 1px 内高光 → 亚克力/玻璃的边光；
    ///   3. 投射到下方的柔光阴影 → 从背景上"浮起来"；
    ///   4. 悬停时颜色渐变过渡 + 点击时从鼠标位置扩散的涟漪 → 有"被按到"的反馈。
    /// </summary>
    public class UiButton : Button
    {
        private readonly Smooth _hover = new Smooth();
        private readonly Smooth _press = new Smooth();
        private readonly Tween _ripple = new Tween();
        private Point _rippleAt;
        private bool _rippleOn;

        /// <summary>外观风格</summary>
        public UiButtonStyle Style { get; set; }

        /// <summary>圆角半径</summary>
        public int Radius { get; set; }

        /// <summary>是否画外投影（密集的小按钮可以关掉，避免太"重"）</summary>
        public bool ShowShadow { get; set; }

        public UiButton()
        {
            Style = UiButtonStyle.Secondary;
            Radius = 8;
            ShowShadow = true;

            // 接管全部绘制
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Font = Theme.Button9;
            Size = new Size(132, 36);
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            TabStop = true;
        }

        #region 动画驱动

        /// <summary>开始跑动画（悬停、按下、涟漪都走同一条驱动）</summary>
        private void StartAnim()
        {
            Animator.Run(this, StepAnim);
        }

        private bool StepAnim(double dt)
        {
            bool moving = false;

            if (_hover.Step(dt)) moving = true;
            if (_press.Step(dt)) moving = true;

            if (_rippleOn)
            {
                bool playing = _ripple.Step(dt * 1000.0);
                moving = true;                 // 这一帧无论如何要重绘
                if (!playing) _rippleOn = false;
            }

            return moving;
        }

        #endregion

        #region 交互

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover.Target = 1;
            StartAnim();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover.Target = 0;
            _press.Target = 0;
            StartAnim();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            _press.Target = 1;
            StartAnim();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            _press.Target = 0;
            StartAnim();
            base.OnMouseUp(mevent);
        }

        protected override void OnClick(EventArgs e)
        {
            // 涟漪从鼠标位置开始扩散，像水面被戳了一下
            if (Enabled && Width > 4 && Height > 4)
            {
                Point p = PointToClient(Cursor.Position);
                if (!ClientRectangle.Contains(p)) p = new Point(Width / 2, Height / 2);

                _rippleAt = p;
                _ripple.Restart(0, 1, 460);
                _rippleOn = true;
                StartAnim();
            }

            base.OnClick(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled)
            {
                _hover.Snap(0);
                _press.Snap(0);
                _rippleOn = false;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        #endregion

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 先把父容器底色铺满，否则圆角外的四角会残留黑色
            Color surface = Parent != null ? Parent.BackColor : Theme.Card;
            using (SolidBrush bg = new SolidBrush(surface))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            double h = _hover.Value;      // 0=常态，1=完全悬停
            double pr = _press.Value;     // 0=抬起，1=按下

            Color back;
            Color fore;
            Color border;
            bool colored = false;         // 是否彩底按钮（决定高光和涟漪用白色还是主色）

            switch (Style)
            {
                case UiButtonStyle.Primary:
                    back = Theme.Lerp(Theme.Primary, Theme.PrimaryHover, h);
                    // 【必须是深色字】黄底白字的对比度只有 1.7:1，正文级的字会糊成一片
                    fore = Theme.OnPrimary;
                    border = Color.Empty;
                    colored = true;
                    break;

                case UiButtonStyle.Danger:
                    back = Theme.Lerp(Theme.Danger, Theme.Shade(Theme.Danger, 0.86f), h);
                    fore = Color.White;
                    border = Color.Empty;
                    colored = true;
                    break;

                case UiButtonStyle.Ghost:
                    back = Theme.Lerp(surface, Theme.HoverSoft, h);
                    // 悬停时文字转深而不是转黄：黄字在浅底上读不清
                    fore = Theme.Lerp(Theme.TextSecondary, Theme.Text, h);
                    border = Color.Empty;
                    break;

                default: // Secondary
                    back = Theme.Lerp(Color.White, Theme.HoverSoft, h);
                    fore = Theme.Text;      // 文字不跟着变黄，靠边框和底色给反馈
                    border = Theme.Lerp(Theme.Border, Theme.Tint(Theme.Primary, 0.55f), h);
                    break;
            }

            if (!Enabled)
            {
                back = Color.FromArgb(243, 245, 249);
                fore = Theme.TextMuted;
                border = Theme.Border;
                colored = false;
            }

            // 按下时整体压暗一点点，模拟"被按下去"
            if (pr > 0.01) back = Theme.Shade(back, (float)(1.0 - 0.055 * pr));

            // 按下时轻微内缩 1px，是"物理下压"的视觉暗示
            int inset = pr > 0.55 ? 1 : 0;

            // 彩底按钮底部留 2px 给"投影"：按钮看起来是浮在背景上的。
            // 【为什么要留这 2px】控件只能在自身矩形内绘制，超出部分会被裁掉。
            // 所以把按钮本体往上缩 2px，投影就有地方显示了。
            int lift = (Enabled && ShowShadow && colored) ? 2 : 0;

            Rectangle r = new Rectangle(inset, inset, Width - 1 - inset, Height - 1 - inset - lift);
            if (r.Width <= 2 || r.Height <= 2) return;

            // ---- 投影：底部一小片柔光，悬停时更明显 ----
            if (lift > 0)
            {
                Texture.DrawShadow(g, r, Radius, 5, (int)(22 + 26 * h), 2);
            }
            else if (Enabled && ShowShadow && Style == UiButtonStyle.Secondary && h > 0.02)
            {
                Texture.DrawShadow(g, r, Radius, 4, (int)(12 * h), 1);
            }

            using (GraphicsPath path = Theme.RoundedRect(r, Radius))
            {
                // ---- 垂直渐变主体 ----
                Color top = Theme.Tint(back, colored ? 0.10f : 0.35f);
                Color bottom = Theme.Shade(back, colored ? 0.97f : 1.0f);

                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)),
                    top, bottom, LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                // ---- 细颗粒噪点：几乎看不见，但去掉就会显得"塑料" ----
                GraphicsState noiseState = g.Save();
                g.SetClip(path);
                Texture.DrawNoise(g, r);
                g.Restore(noiseState);

                // ---- 顶部内高光 ----
                Texture.DrawTopHighlight(g, r, Radius, colored ? 90 : 150);

                // ---- 描边 ----
                if (border != Color.Empty)
                {
                    using (Pen p = new Pen(border))
                    {
                        g.DrawPath(p, path);
                    }
                }

                // ---- 点击涟漪 ----
                if (_rippleOn)
                {
                    double p = _ripple.Progress;
                    double eased = Easing.OutCubic(p);

                    float maxR = (float)Math.Sqrt(Width * Width + Height * Height);
                    float rad = (float)(maxR * 0.72 * eased);
                    int a = (int)((colored ? 78 : 46) * (1 - p));

                    if (a > 0 && rad > 1)
                    {
                        GraphicsState st = g.Save();
                        g.SetClip(path);
                        using (SolidBrush rb = new SolidBrush(Color.FromArgb(a, 255, 255, 255)))
                        {
                            g.FillEllipse(rb, _rippleAt.X - rad, _rippleAt.Y - rad, rad * 2, rad * 2);
                        }
                        g.Restore(st);
                    }
                }
            }

            // 文字居中绘制（TextRenderer 比 Graphics.DrawString 更清晰，不会发虚）
            TextRenderer.DrawText(g, Text, Font, r, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
