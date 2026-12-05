using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 小圆角标签（用于"装配体""已连接""异常"这类状态提示）。
    /// 宽度会随文字自动计算，所以调用方只需要设置 Text。
    ///
    /// 【动画】文字一变（比如从"未打开"变成"装配体"），标签会淡入一下，
    /// 让人注意到"这里更新了"，而不是默默换字。
    /// </summary>
    public class UiBadge : Control
    {
        private readonly Smooth _fade = new Smooth();

        private string _text = "";

        /// <summary>胶囊底色</summary>
        public Color Fill { get; set; }

        /// <summary>文字颜色</summary>
        public Color TextColor { get; set; }

        public UiBadge()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            Fill = Theme.PrimarySoft;
            // 淡黄底上必须是深黄字，用主色本身（纯黄）会看不清
            TextColor = Theme.PrimaryDeep;
            Font = Theme.Small;
            Height = 22;
            Width = 60;
            _fade.Snap(1);
        }

        public override string Text
        {
            get { return _text; }
            set
            {
                string v = value ?? "";
                if (v == _text) return;

                _text = v;
                if (IsHandleCreated && Visible)
                {
                    _fade.Snap(0.25);
                    _fade.Target = 1;
                    Animator.Run(this, StepAnim);
                }

                Size sz = TextRenderer.MeasureText(_text, Font);
                Width = System.Math.Max(28, sz.Width + 20);
                Invalidate();
            }
        }

        private bool StepAnim(double dt)
        {
            return _fade.Step(dt);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Card))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            double a = _fade.Value;
            if (a < 0.02) return;

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Height / 2;

            // 渐变底：上浅下深一点点，跟按钮同一套语言
            Color top = Theme.Tint(Fill, 0.3f);
            Color body = Fill;

            if (a < 0.995)
            {
                top = Theme.Lerp(Color.White, top, a);
                body = Theme.Lerp(Color.White, body, a);
            }

            Texture.FillGradient(g, r, radius, top, body);

            // 一圈极淡同色描边，边缘更"实"
            using (Pen p = new Pen(Theme.Alpha(TextColor, (int)(38 * a))))
            {
                using (GraphicsPath path = Theme.RoundedRect(r, radius))
                {
                    g.DrawPath(p, path);
                }
            }

            Texture.DrawTopHighlight(g, r, radius, (int)(120 * a));

            Color fore = a < 0.995 ? Theme.Alpha(TextColor, (int)(255 * a)) : TextColor;

            if (a < 0.995)
            {
                // GDI 的 TextRenderer 不认透明度（只能整块不透明），
                // 淡入过程中改用 GDI+ 的 DrawString 才能画半透明文字
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    using (SolidBrush tb = new SolidBrush(fore))
                    {
                        g.DrawString(_text, Font, tb, r, sf);
                    }
                }
            }
            else
            {
                TextRenderer.DrawText(g, _text, Font, r, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }
}
