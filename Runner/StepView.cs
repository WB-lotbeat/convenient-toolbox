using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolboxRunner
{
    /// <summary>步骤状态</summary>
    internal enum StepState
    {
        Pending,
        Running,
        Done,
        Failed
    }

    /// <summary>
    /// 一行"步骤"：左边一个状态圆点，右边标题 + 说明。
    ///
    /// 用自绘而不是 4 个 Label：[√] / [•] / [×] 这些符号在不同字体下宽度不一致，
    /// 用文字对齐会参差不齐；画圆点则永远规整。
    /// </summary>
    internal sealed class StepView : Control
    {
        public string Title { get; set; }
        public string Detail { get; set; }

        private StepState _state = StepState.Pending;

        public StepView(string title, string detail)
        {
            Title = title;
            Detail = detail ?? "";
            Height = 44;
            Dock = DockStyle.Top;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                     | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetState(StepState state, string detail)
        {
            _state = state;
            if (detail != null) Detail = detail;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            const int dotX = 14;
            int dotY = (Height - 18) / 2;

            Color dot, ring;
            switch (_state)
            {
                case StepState.Done:
                    dot = Color.FromArgb(18, 183, 106);   // 绿
                    ring = Color.FromArgb(60, 18, 183, 106);
                    break;
                case StepState.Running:
                    dot = Color.FromArgb(245, 179, 1);    // 品牌黄
                    ring = Color.FromArgb(70, 245, 179, 1);
                    break;
                case StepState.Failed:
                    dot = Color.FromArgb(240, 68, 56);    // 红
                    ring = Color.FromArgb(60, 240, 68, 56);
                    break;
                default:
                    dot = Color.FromArgb(196, 205, 217);  // 灰
                    ring = Color.FromArgb(30, 22, 32, 46);
                    break;
            }

            using (SolidBrush halo = new SolidBrush(ring))
            {
                g.FillEllipse(halo, dotX - 5, dotY - 5, 28, 28);
            }

            using (SolidBrush b = new SolidBrush(dot))
            {
                g.FillEllipse(b, dotX, dotY, 18, 18);
            }

            // 完成/失败画一个符号，进行中画一个实心点
            if (_state == StepState.Done || _state == StepState.Failed)
            {
                using (Pen p = new Pen(Color.White, 2f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;

                    if (_state == StepState.Done)
                    {
                        g.DrawLines(p, new PointF[]
                        {
                            new PointF(dotX + 4.5f, dotY + 9.2f),
                            new PointF(dotX + 7.6f, dotY + 12.4f),
                            new PointF(dotX + 13.6f, dotY + 5.6f)
                        });
                    }
                    else
                    {
                        g.DrawLine(p, dotX + 5.5f, dotY + 5.5f, dotX + 12.5f, dotY + 12.5f);
                        g.DrawLine(p, dotX + 12.5f, dotY + 5.5f, dotX + 5.5f, dotY + 12.5f);
                    }
                }
            }
            else if (_state == StepState.Running)
            {
                using (SolidBrush b = new SolidBrush(Color.White))
                {
                    g.FillEllipse(b, dotX + 6.5f, dotY + 6.5f, 5, 5);
                }
            }

            int textX = dotX + 34;

            using (Font f = new Font("Microsoft YaHei UI", 10f,
                       _state == StepState.Running ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush tb = new SolidBrush(
                       _state == StepState.Pending ? Color.FromArgb(140, 150, 165) : Color.FromArgb(22, 32, 46)))
            {
                g.DrawString(Title ?? "", f, tb, textX, 6);
            }

            if (!string.IsNullOrEmpty(Detail))
            {
                using (Font f = new Font("Microsoft YaHei UI", 8.5f))
                using (SolidBrush tb = new SolidBrush(
                           _state == StepState.Failed ? Color.FromArgb(200, 40, 34) : Color.FromArgb(120, 130, 145)))
                using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter })
                {
                    Rectangle rect = new Rectangle(textX, 25, Width - textX - 12, 18);
                    g.DrawString(Detail, f, tb, rect, sf);
                }
            }
        }
    }

    /// <summary>
    /// 细进度条（6px 圆角）。
    /// 不用系统 ProgressBar：它在高 DPI 下会糊，而且默认是绿色实心块，
    /// 跟插件其它界面的黄条不是一回事。
    /// </summary>
    internal sealed class ThinBar : Control
    {
        private int _value;

        public ThinBar()
        {
            Height = 6;
            Dock = DockStyle.Top;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                     | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = value < 0 ? 0 : (value > 100 ? 100 : value);
                if (_value == v) return;
                _value = v;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int h = Math.Max(6, Height - 2);
            Rectangle track = new Rectangle(0, (Height - h) / 2, Width, h);

            using (GraphicsPath p = Round(track, h / 2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(28, 22, 32, 46)))
            {
                g.FillPath(b, p);
            }

            if (_value <= 0) return;

            int w = (int)(Width * (_value / 100f));
            if (w < h) w = h;   // 极小进度也留一个圆头，别显示成一根针

            Rectangle fill = new Rectangle(0, track.Y, Math.Min(w, Width), h);

            using (GraphicsPath p = Round(fill, h / 2f))
            using (LinearGradientBrush b = new LinearGradientBrush(
                       fill, Color.FromArgb(255, 210, 74), Color.FromArgb(240, 164, 0), 0f))
            {
                g.FillPath(b, p);
            }
        }

        private static GraphicsPath Round(Rectangle r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;

            if (r.Width < d) d = r.Width;
            if (r.Height < d) d = r.Height;

            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }
    }
}