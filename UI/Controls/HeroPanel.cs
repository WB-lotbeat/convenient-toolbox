using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 页面标题区背景：一条从左到右渐隐的淡黄光带。
    ///
    /// 【为什么要它】页面背景是统一的浅灰白，如果标题区也是同样的灰白，
    /// 整块区域会显得"没有起点"。加一条极淡的品牌色渐变后，
    /// 视线会自然落在标题上，同时让"卡片浮在背景上"的层次更清楚。
    ///
    /// 【关键实现】纹理和渐变都画在 OnPaintBackground 里，
    /// 因为上面的文字标签设了透明背景 —— 透明控件只会向父级索取"背景"，
    /// 画在 OnPaint 里它们是看不到的（会被自己那层底色盖住）。
    /// </summary>
    public class HeroPanel : Panel
    {
        public HeroPanel()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            BackColor = Theme.AppBg;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;

            // 左端淡黄 → 右端回归页面底色；用三色渐变，收尾更自然。
            // 跟着主色换（原来是淡蓝）：光带如果还是蓝的，和黄色按钮就不像一套东西了。
            Color left = Color.FromArgb(255, 248, 222);
            Color mid = Color.FromArgb(255, 252, 240);
            Color right = Theme.AppBg;

            using (LinearGradientBrush lb = new LinearGradientBrush(
                new Rectangle(r.X, r.Y, System.Math.Max(2, r.Width), System.Math.Max(2, r.Height)),
                left, right, LinearGradientMode.Horizontal))
            {
                ColorBlend blend = new ColorBlend(3);
                blend.Colors = new Color[] { left, mid, right };
                blend.Positions = new float[] { 0f, 0.55f, 1f };
                lb.InterpolationColors = blend;

                g.FillRectangle(lb, r);
            }

            // 细颗粒：跟卡片、按钮用同一张噪点图，整界面材质统一
            Texture.DrawNoise(g, r);
        }
    }
}
