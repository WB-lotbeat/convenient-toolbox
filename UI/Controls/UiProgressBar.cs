using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 细长进度条。原生 ProgressBar 是绿色方块、有立体边框，
    /// 放在扁平的现代界面里很难看，所以这里自己画一条。
    ///
    /// 【动画】
    ///   · 数值变化时不是瞬间跳过去，而是平滑追上去（扫描时一格一格往上爬）；
    ///   · 进度在中间时，条内有一道缓慢流动的高光带（shimmer），
    ///     告诉用户"还在跑，没卡死"——这比转圈的 loading 更不打扰。
    /// </summary>
    public class UiProgressBar : Control
    {
        private readonly Smooth _v = new Smooth();

        private int _value;
        private double _phase;

        /// <summary>进度 0~100</summary>
        public int Value
        {
            get { return _value; }
            set
            {
                int v = value;
                if (v < 0) v = 0;
                if (v > 100) v = 100;
                if (v == _value) return;

                _value = v;
                _v.Tau = 0.16;
                _v.Target = v;
                Animator.Run(this, StepAnim);
                Invalidate();
            }
        }

        /// <summary>是否显示流动光带（默认在"进行中"自动显示）</summary>
        public bool ShowShimmer { get; set; }

        public UiProgressBar()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);

            ShowShimmer = true;
            Height = 8;
            Width = 200;
        }

        private bool StepAnim(double dt)
        {
            bool moving = false;

            if (_v.Step(dt)) moving = true;

            // 光带只在"数值还在往上追"的时候流；追到位就停，
            // 否则会一直以 66fps 重绘，白白吃 CPU。
            bool running = ShowShimmer && _value > 0 && _value < 100 && !_v.Settled;
            if (running)
            {
                _phase += dt * 0.85;
                if (_phase > 1) _phase -= 1;
                moving = true;
            }

            return moving;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Card))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            Rectangle track = new Rectangle(0, (Height - 8) / 2, Width - 1, 8);
            if (track.Width <= 2) return;

            // 轨道：浅灰 + 内嵌阴影感（顶部略深）
            Texture.FillGradient(g, track, 4, Color.FromArgb(235, 239, 245), Theme.Divider);

            double pct = _v.Value / 100.0;
            int w = (int)Math.Round(track.Width * pct);
            if (w <= 0) return;
            if (w < 8) w = 8;                       // 太短时保持圆头好看
            if (w > track.Width) w = track.Width;

            Rectangle fill = new Rectangle(track.X, track.Y, w, track.Height);

            using (GraphicsPath path = Theme.RoundedRect(fill, 4))
            {
                // 渐变填充（上亮下暗），比纯色更有"有厚度"的感觉
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(fill.X, fill.Y, fill.Width, fill.Height),
                    Theme.Tint(Theme.Primary, 0.28f), Theme.Primary, LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                // 流动光带：一条倾斜的半透明白色带在条内扫过
                if (ShowShimmer && pct > 0.02 && pct < 0.995)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(path);

                    int bandW = Math.Max(24, fill.Height * 4);
                    int x = (int)((fill.Width + bandW) * _phase) - bandW;

                    using (LinearGradientBrush sb = new LinearGradientBrush(
                        new Rectangle(x, fill.Y, bandW, Math.Max(2, fill.Height)),
                        Color.FromArgb(0, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        LinearGradientMode.Horizontal))
                    {
                        ColorBlend blend = new ColorBlend(3);
                        blend.Colors = new Color[]
                        {
                            Color.FromArgb(0, 255, 255, 255),
                            Color.FromArgb(110, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255)
                        };
                        blend.Positions = new float[] { 0f, 0.5f, 1f };
                        sb.InterpolationColors = blend;

                        g.FillRectangle(sb, fill);
                    }

                    g.Restore(st);
                }

                Texture.DrawTopHighlight(g, fill, 4, 90);
            }
        }
    }
}
