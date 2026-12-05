using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 统计卡片：显示一个大数字 + 一行说明，例如「零部件总数 1286」。
    ///
    /// 这类卡片是"一眼看到关键信息"的核心：不用看表格，
    /// 光看顶部几个数字就知道现在有多少零件没填类型、有多少类型不合法。
    /// 支持点击——点一下就自动按该类别筛选下面的清单。
    ///
    /// 【动画】
    ///   · 数字滚动：扫描出 1286 个零件时，数字从 0 一路滚到 1286，而不是突然蹦出来；
    ///   · 悬停抬起：卡片轻轻上浮 2px、投影变深、描边染上自己的强调色。
    /// 这两种动效都在自绘层完成，不改变控件实际位置，所以不会把布局挤乱。
    /// </summary>
    public class StatCard : Control
    {
        private readonly Smooth _hover = new Smooth();
        private readonly Smooth _num = new Smooth();

        private string _caption = "";
        private string _text = "0";
        private double _targetNum;
        private bool _numeric = true;

        /// <summary>从左到右滚动的数字用这个时间常数（比悬停慢，看得清）</summary>
        private const double CountUpTau = 0.26;

        /// <summary>左上角小圆点的颜色，用来区分类别</summary>
        public Color Accent { get; set; }

        /// <summary>
        /// 紧凑模式：一行只放「标签 / 数字」，高度 56，没有投影和颗粒。
        /// 【为什么要有这个模式】完整模式一张卡 78 高，五张竖排要吃掉近百像素；
        /// 而这一排数字本质上是"同一组事实"，摊成一条概览带更好读，也把高度还给表格。
        /// 点击行为和完整模式完全一致。
        /// </summary>
        public bool Compact { get; set; }

        /// <summary>说明文字，如"零部件总数"</summary>
        public string Caption
        {
            get { return _caption; }
            set { _caption = value ?? ""; Invalidate(); }
        }

        /// <summary>大号数字（传数字字符串时会自动做滚动动画）</summary>
        public string Value
        {
            get { return _text; }
            set
            {
                _text = value ?? "0";

                double d;
                if (double.TryParse(_text, out d))
                {
                    _numeric = true;
                    _targetNum = d;
                    _num.Tau = CountUpTau;
                    _num.Target = d;
                    Animator.Run(this, StepAnim);
                }
                else
                {
                    _numeric = false;
                }

                Invalidate();
            }
        }

        public StatCard()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            Accent = Theme.Primary;
            Cursor = Cursors.Hand;
            Height = 78;
            _num.Snap(0);
        }

        private bool StepAnim(double dt)
        {
            bool moving = false;
            if (_hover.Step(dt)) moving = true;
            if (_num.Step(dt)) moving = true;
            return moving;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover.Target = 1;
            Animator.Run(this, StepAnim);
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover.Target = 0;
            Animator.Run(this, StepAnim);
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color surface = Parent != null ? Parent.BackColor : Theme.AppBg;
            using (SolidBrush bg = new SolidBrush(surface))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            double hv = _hover.Value;

            if (Compact)
            {
                DrawCompact(g, hv);
                return;
            }

            // 卡片本体四周各留 3px：这 3px 就是给投影用的地方
            // （控件只能画在自身矩形内，不留边距的话投影会被裁掉，只剩一边有阴影，很怪）
            int lift = (int)Math.Round(2.0 * hv);

            Rectangle r = new Rectangle(3, 3 - lift, Width - 7, Height - 7);
            if (r.Width <= 8 || r.Height <= 8) return;

            // ---- 投影：贴底时很淡，悬停变深 → 有"抬起来"的错觉 ----
            Texture.DrawShadow(g, r, 12, 7, (int)(13 + 17 * hv), 2);

            using (GraphicsPath path = Theme.RoundedRect(r, 12))
            {
                // ---- 白底 + 极淡渐变（上纯白、下偏冷），避免"一片死白" ----
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)),
                    Color.White, Color.FromArgb(252, 253, 255), LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                // ---- 细颗粒材质 ----
                GraphicsState st = g.Save();
                g.SetClip(path);
                Texture.DrawNoise(g, r);
                g.Restore(st);

                // ---- 顶部高光边 ----
                Texture.DrawTopHighlight(g, r, 12, 170);

                // ---- 描边：常态浅灰，悬停染上强调色 ----
                Color border = Theme.Lerp(Theme.Border, Theme.Tint(Accent, 0.45f), hv);
                using (Pen p = new Pen(border))
                {
                    g.DrawPath(p, path);
                }
            }

            // ---- 左上角小圆点（带一圈淡淡的光环）----
            int dotX = r.X + 15;
            int dotY = r.Y + 15;

            using (SolidBrush halo = new SolidBrush(Theme.Alpha(Accent, (int)(26 + 34 * hv))))
            {
                g.FillEllipse(halo, dotX - 5, dotY - 5, 18, 18);
            }
            using (SolidBrush dot = new SolidBrush(Accent))
            {
                g.FillEllipse(dot, dotX, dotY, 8, 8);
            }

            // ---- 说明文字 ----
            TextRenderer.DrawText(g, _caption, Theme.Small,
                new Rectangle(r.X + 32, r.Y + 11, r.Width - 44, 20), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // ---- 数字：滚动中读实时值，滚完就是准确值 ----
            string shown = _numeric
                ? ((long)Math.Round(_num.Value)).ToString()
                : _text;

            // 数字向"加深后的强调色"过渡，而不是原色：
            // 原来的写法遇到黄色会让数字发白、读不清；加深到 62% 仍是同一个色相，但足够深。
            Color numColor = Theme.Lerp(Theme.Text, Theme.Shade(Accent, 0.62f), hv * 0.5);
            TextRenderer.DrawText(g, shown, Theme.Number,
                new Rectangle(r.X + 15, r.Y + 33, r.Width - 26, 34), numColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        /// <summary>
        /// 紧凑模式绘制：标签在上、数字在下，左上角一个 5px 色点。
        /// 上下排而不是左右排 —— 五格平分宽度时每格只有 120 出头，
        /// 左右排会让"零部件总数"这种五字标签被压成两三个字。
        /// </summary>
        private void DrawCompact(Graphics g, double hv)
        {
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            if (r.Width < 40 || r.Height < 30) return;

            using (GraphicsPath path = Theme.RoundedRect(r, 10))
            {
                using (SolidBrush b = new SolidBrush(Color.White))
                {
                    g.FillPath(b, path);
                }

                Color border = Theme.Lerp(Theme.Border, Theme.Tint(Accent, 0.5f), hv);
                using (Pen p = new Pen(border))
                {
                    g.DrawPath(p, path);
                }
            }

            using (SolidBrush dot = new SolidBrush(Accent))
            {
                g.FillEllipse(dot, r.X + 14, r.Y + 9, 5, 5);
            }

            TextRenderer.DrawText(g, _caption, Theme.Small,
                new Rectangle(r.X + 24, r.Y + 4, r.Width - 32, 16), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            string shown = _numeric
                ? ((long)Math.Round(_num.Value)).ToString()
                : _text;

            Color numColor = Theme.Lerp(Theme.Text, Theme.Shade(Accent, 0.62f), hv * 0.5);

            TextRenderer.DrawText(g, shown, Theme.Number,
                new Rectangle(r.X + 13, r.Y + 20, r.Width - 24, 30), numColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
