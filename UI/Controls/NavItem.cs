using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 左侧导航项（深色侧边栏里的一行）。
    ///
    /// 结构：一个圆角小方块（图标位）+ 功能名称，选中时整行高亮并在左侧画一条竖线。
    /// 图标位里放的是功能名的第一个字，不用外部图标文件，也不会因为缺字体变成方块。
    ///
    /// 【动画】
    ///   · 悬停：底色和文字颜色平滑过渡，不"啪"地一下变色；
    ///   · 选中：左侧强调条从中间向上下"长"出来，图标块从半透明渐变为实色。
    /// 这些都是 200ms 级的短动效，只为让切换有"被响应"的感觉，不喧宾夺主。
    /// </summary>
    public class NavItem : Control
    {
        private readonly Smooth _hover = new Smooth();
        private readonly Smooth _sel = new Smooth();

        private bool _selected;
        private string _caption = "";
        private string _glyph = "";

        /// <summary>图标方块的颜色</summary>
        public Color Accent { get; set; }

        /// <summary>是否处于选中状态</summary>
        public bool Selected
        {
            get { return _selected; }
            set
            {
                if (_selected == value) return;

                _selected = value;
                _sel.Target = value ? 1 : 0;
                Animator.Run(this, StepAnim);
                Invalidate();
            }
        }

        public string Caption
        {
            get { return _caption; }
            set { _caption = value ?? ""; Invalidate(); }
        }

        /// <summary>图标位里显示的字（一般取功能名第一个字）</summary>
        public string Glyph
        {
            get { return _glyph; }
            set { _glyph = value ?? ""; Invalidate(); }
        }

        public NavItem()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            Accent = Theme.Primary;
            Font = Theme.BodyBold;
            Height = 44;
            Cursor = Cursors.Hand;
        }

        private bool StepAnim(double dt)
        {
            bool moving = false;
            if (_hover.Step(dt)) moving = true;
            if (_sel.Step(dt)) moving = true;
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

            using (SolidBrush bg = new SolidBrush(Theme.SidebarBg))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            double hv = _hover.Value;
            double sv = _sel.Value;

            Rectangle r = new Rectangle(10, 2, Width - 20, Height - 4);

            // ---- 行底色：悬停 / 选中两种状态叠加渐变 ----
            if (hv > 0.01 || sv > 0.01)
            {
                Color baseColor = Theme.SidebarBg;
                Color hot = Theme.Lerp(Theme.SidebarHover, Theme.SidebarActive, sv);
                Color fill = Theme.Lerp(baseColor, hot, Math.Max(hv * 0.85, sv));
                Color top = Theme.Tint(fill, 0.06f);

                Texture.FillGradient(g, r, 10, top, fill);
                Texture.DrawTopHighlight(g, r, 10, (int)(26 * Math.Max(hv, sv)));
            }

            // ---- 左侧强调条：从中心向上下"长"出来 ----
            if (sv > 0.01)
            {
                double grow = Easing.OutCubic(sv);
                int fullH = r.Height - 18;
                int bh = (int)Math.Round(fullH * grow);
                if (bh < 2) bh = 2;

                int by = r.Y + (r.Height - bh) / 2;
                Rectangle bar = new Rectangle(r.X + 1, by, 3, bh);
                Theme.FillRounded(g, Accent, bar, 2);

                // 条形旁边一圈很淡的光晕，让强调条"发光"
                if (sv > 0.4)
                {
                    using (SolidBrush glow = new SolidBrush(Theme.Alpha(Accent, (int)(46 * sv))))
                    {
                        g.FillRectangle(glow, bar.X, bar.Y, bar.Width + 3, bar.Height);
                    }
                }
            }

            // ---- 图标位：半透明色块 + 单字 ----
            Rectangle icon = new Rectangle(r.X + 14, r.Y + (r.Height - 26) / 2, 26, 26);

            Color iconSoft = Theme.Alpha(Accent, 70);
            Color iconFull = Accent;
            Color iconColor = Theme.Lerp(iconSoft, iconFull, Math.Max(sv, hv * 0.5));

            using (GraphicsPath ip = Theme.RoundedRect(icon, 8))
            {
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(icon.X, icon.Y, icon.Width, Math.Max(2, icon.Height)),
                    Theme.Tint(iconColor, 0.12f), Theme.Shade(iconColor, 0.98f), LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, ip);
                }
                Texture.DrawTopHighlight(g, icon, 8, 70);
            }

            TextRenderer.DrawText(g, _glyph, Theme.Small, icon, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // ---- 文字 ----
            Color fore = Theme.Lerp(Theme.SidebarText, Theme.SidebarTextOn, Math.Max(sv, hv * 0.45));
            TextRenderer.DrawText(g, _caption, Font,
                new Rectangle(icon.Right + 10, r.Y, r.Width - icon.Width - 30, r.Height), fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
