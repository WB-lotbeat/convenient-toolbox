using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 筛选胶囊（Filter Chip）。
    ///
    /// 【为什么不用下拉框】原来"选类型 + 点筛选"要点两次，而且看不到每类有多少个。
    /// 改成胶囊后：每类的数量直接写在上面，点一下立刻筛，状态一目了然——
    /// 这就是 App 里常见的做法。
    ///
    /// 【动画】选中时底色不是"啪"地变，而是从白底渐变到主色底；
    /// 同时有一次很短的高光闪动，像被点亮了一下。
    /// </summary>
    public class FilterChip : Control
    {
        private readonly Smooth _check = new Smooth();
        private readonly Smooth _hover = new Smooth();
        private readonly Tween _flash = new Tween();

        private bool _checked;
        private bool _flashing;
        private string _caption = "";
        private int _count = -1;
        private Color _accent = Color.Empty;

        /// <summary>
        /// 强调色。留空 = 用全局主色；
        /// 像「待处理」这种需要警示的分类，传红色进去，胶囊选中时会变红而不是变蓝。
        /// </summary>
        public Color Accent
        {
            get { return _accent; }
            set
            {
                _accent = value;
                Invalidate();
            }
        }

        /// <summary>当前实际使用的强调色</summary>
        private Color AccentColor
        {
            get { return _accent.IsEmpty ? Theme.Primary : _accent; }
        }

        /// <summary>选中状态</summary>
        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;

                _checked = value;
                _check.Target = value ? 1 : 0;

                // 切换瞬间闪一下，给"点到了"的反馈
                _flash.Restart(0, 1, 260);
                _flashing = true;

                Animator.Run(this, StepAnim);
                Invalidate();
            }
        }

        /// <summary>文字，例如"钣金件"</summary>
        public string Caption
        {
            get { return _caption; }
            set { _caption = value ?? ""; Recalc(); }
        }

        /// <summary>数量，-1 表示不显示</summary>
        public int Count
        {
            get { return _count; }
            set { _count = value; Recalc(); }
        }

        public FilterChip()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            Font = Theme.Body;
            Height = 30;
            Width = 90;
            Cursor = Cursors.Hand;
        }

        private void Recalc()
        {
            string full = _count >= 0 ? _caption + "  " + _count : _caption;
            Size sz = TextRenderer.MeasureText(full, Font);
            Width = sz.Width + 30;
            Invalidate();
        }

        private bool StepAnim(double dt)
        {
            bool moving = false;
            if (_check.Step(dt)) moving = true;
            if (_hover.Step(dt)) moving = true;

            if (_flashing)
            {
                bool playing = _flash.Step(dt * 1000.0);
                moving = true;
                if (!playing) _flashing = false;
            }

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

            using (SolidBrush bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Card))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            double cv = _check.Value;      // 0=未选，1=选中
            double hv = _hover.Value;

            Color accent = AccentColor;
            Color soft = Theme.Lerp(Color.White, accent, 0.12);

            Color fill = Theme.Lerp(Color.White, soft, cv);
            Color border = Theme.Lerp(Theme.Border, accent, cv);
            // 选中态文字不跟着变强调色：黄字落在白/淡黄底上几乎看不见，
            // 所以文字一律往深走，颜色只由边框和淡底承担。
            Color fore = Theme.Lerp(Theme.TextSecondary, Theme.Text, cv);

            if (hv > 0.01 && cv < 0.5)
            {
                fill = Theme.Lerp(fill, Theme.HoverSoft, hv);
                border = Theme.Lerp(border, Theme.Tint(accent, 0.6f), hv);
                fore = Theme.Lerp(fore, Theme.Text, hv);
            }

            // 切换瞬间的提亮
            if (_flashing)
            {
                double k = 1.0 - _flash.Progress;
                fill = Theme.Lerp(fill, Theme.Tint(accent, 0.55f), k * 0.55);
                border = Theme.Lerp(border, accent, k * 0.8);
            }

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Height / 2;

            using (GraphicsPath path = Theme.RoundedRect(r, radius))
            {
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)),
                    Theme.Tint(fill, 0.25f), fill, LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                Texture.DrawTopHighlight(g, r, radius, 120);

                using (Pen p = new Pen(border))
                {
                    g.DrawPath(p, path);
                }
            }

            string full = _count >= 0 ? _caption + "  " + _count : _caption;
            TextRenderer.DrawText(g, full, Font, r, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
