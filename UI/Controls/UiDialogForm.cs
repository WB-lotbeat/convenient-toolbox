using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 所有弹窗的基类：无边框 + 圆角 + 1px 描边 + 可拖动。
    ///
    /// 【为什么无边框】WinForm 默认弹窗是 Win7 时代的粗边框 + 蓝标题，
    /// 和主窗口的现代风格完全冲突。去掉系统边框后要自己补三件事：
    ///   1. 画圆角外形（Region 裁剪）；
    ///   2. 画一圈细描边；
    ///   3. 让窗口能拖动 —— 见 HookDragRecursive。
    ///
    /// 【拖动为什么要遍历子控件】无边框窗体的拖动靠窗体自己处理消息，
    /// 但弹窗里内容都铺在 Panel 上，鼠标点上去消息被 Panel 吃掉，
    /// 窗体收不到，窗口就"拖不动"。所以这里把所有 Panel / Label 都挂上拖动事件
    /// （输入框、按钮这些交互控件不挂，否则会影响正常点击）。
    /// </summary>
    public class UiDialogForm : Form
    {
        /// <summary>圆角半径</summary>
        protected virtual int CornerRadius
        {
            get { return 14; }
        }

        public UiDialogForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.White;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            DoubleBuffered = true;
            KeyPreview = true;
            Padding = new Padding(1);
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
            using (Pen p = new Pen(Color.FromArgb(206, 215, 227), 1f))
            {
                e.Graphics.DrawPath(p, path);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            HookDragRecursive(this);
            UpdateWindowRegion();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            // 弹窗入场：轻微下滑 + 淡入，比"啪"地出现柔和很多
            AnimateIn();
        }

        /// <summary>入场动画：从上方 14px 滑到位，同时透明度 0.35 → 1</summary>
        private void AnimateIn()
        {
            if (!Animator.Enabled)
            {
                Opacity = 1;
                return;
            }

            int targetTop = Top;
            Tween tw = new Tween(0, 1, 230);

            try { Opacity = 0.35; }
            catch { }

            Animator.Run(this, delegate (double dt)
            {
                tw.Step(dt * 1000.0);
                double p = tw.Progress;

                if (p >= 1)
                {
                    Top = targetTop;
                    Opacity = 1;
                    return false;
                }

                double eased = Easing.OutCubic(p);
                Top = targetTop - (int)Math.Round(14.0 * (1.0 - eased));
                Opacity = 0.35 + 0.65 * eased;

                return true;
            });
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateWindowRegion();
        }

        private void UpdateWindowRegion()
        {
            using (GraphicsPath path = RoundRect(new Rectangle(0, 0, Width, Height), CornerRadius))
            {
                Region prev = Region;
                Region = new Region(path);
                if (prev != null) prev.Dispose();
            }
        }

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();

            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }

        // ---------------- 拖动 ----------------

        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>给所有"容器/文字"类控件挂上拖动，输入框和按钮保持原样</summary>
        private void HookDragRecursive(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Panel || c is Label || c is FlowLayoutPanel || c is TableLayoutPanel)
                {
                    HookDrag(c);
                }

                // 继续往下钻（卡片里还套着面板）
                if (c.Controls.Count > 0) HookDragRecursive(c);
            }
        }

        private void HookDrag(Control c)
        {
            c.MouseDown += delegate (object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;

                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
            base.OnKeyDown(e);
        }
    }
}
