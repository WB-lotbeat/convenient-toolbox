using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 圆角卡片容器。界面上一块块"分组区域"都用它，视觉上比 GroupBox 现代得多。
    ///
    /// 用法：new UiCard() → 设置 Padding → 往里 Dock 子控件。
    /// 注意它自带 18px 内边距，子控件用 Dock 时会自动留白，不会顶到边框。
    ///
    /// 【质感细节】卡片内边距那一圈是唯一露出卡片本体的地方，所以质感都画在这里：
    ///   1. 极淡的垂直渐变（纯白 → 微冷白），避免"一整块死白"；
    ///   2. 细颗粒噪点，模拟纸面/亚克力的材质；
    ///   3. 内侧顶部 1px 白色高光 + 底部 6px 渐隐暗边 → 有厚度、有光。
    /// 这些都是 1% 级别的差异，单看不起眼，叠起来就是"精致"和"廉价"的区别。
    /// </summary>
    public class UiCard : Panel
    {
        public int Radius { get; set; }
        public bool ShowBorder { get; set; }
        public Color BorderColor { get; set; }

        /// <summary>是否绘制材质噪点（大面积纯白面板可关掉，几乎无视觉差异）</summary>
        public bool ShowTexture { get; set; }

        public UiCard()
        {
            Radius = 12;
            ShowBorder = true;
            ShowTexture = true;
            BorderColor = Theme.Border;

            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            BackColor = Theme.Card;
            Padding = new Padding(18);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 铺父容器底色，盖掉圆角外的残留像素
            using (SolidBrush bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.AppBg))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (r.Width <= 2 || r.Height <= 2) return;

            using (GraphicsPath path = Theme.RoundedRect(r, Radius))
            {
                // 1. 极淡渐变（底部往冷调偏一点点，看起来像"有光照在上面"）
                Color bodyBottom = Theme.Lerp(BackColor, Color.FromArgb(244, 247, 252), 0.45);
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, r.Width, System.Math.Max(2, r.Height)),
                    BackColor, bodyBottom, LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                // 2. 细颗粒
                if (ShowTexture)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(path);
                    Texture.DrawNoise(g, r);
                    g.Restore(st);
                }

                // 3. 顶部高光 + 底部暗边 → 厚度感
                Texture.DrawTopHighlight(g, r, Radius, 190);
                Texture.DrawBottomShade(g, r, Radius, 12);

                // 4. 描边
                if (ShowBorder)
                {
                    using (Pen p = new Pen(BorderColor))
                    {
                        g.DrawPath(p, path);
                    }
                }
            }
        }
    }
}
