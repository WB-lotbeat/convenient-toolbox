using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI
{
    /// <summary>
    /// 工具箱主窗口（WinForm 无边框窗体）。
    ///
    /// 布局结构：
    ///   ┌──────────────────────────────────────────────┐
    ///   │ 标题栏（深色，可拖动，右上角最小化/最大化/关闭） │
    ///   ├───────────┬──────────────────────────────────┤
    ///   │ 侧边导航   │  功能页内容区（浅色）              │
    ///   │ 配置整理   │                                  │
    ///   └───────────┴──────────────────────────────────┘
    ///
    /// 【为什么不用原生边框】原生标题栏是 Windows 经典蓝条，和 SolidWorks 的浅灰界面
    /// 以及现代 App 的观感都不搭。改成无边框后自己画标题栏，就能做出 App 级的效果。
    /// 代价是要自己处理"拖动窗口"和"边缘拉伸"，下面 WndProc 里就是干这两件事。
    /// </summary>
    public class ShellForm : Form
    {
        private const int TitleH = 48;
        private const int SidebarW = 212;

        /// <summary>窗口圆角半径。越大越圆，18 接近 Windows 11 的观感</summary>
        private const int CornerRadius = 18;

        private readonly IToolboxHost _host;
        private readonly IList<IToolboxFeature> _features;

        private readonly Dictionary<string, NavItem> _navs = new Dictionary<string, NavItem>();
        private readonly Dictionary<string, Control> _pages = new Dictionary<string, Control>();

        private ShellPanel _titleBar;
        private ShellPanel _sidebar;
        private Panel _content;
        private Label _lblFeature;
        private WindowGlyphButton _btnMin;
        private WindowGlyphButton _btnMax;
        private WindowGlyphButton _btnClose;

        public ShellForm(IToolboxHost host, IList<IToolboxFeature> features)
        {
            _host = host;
            _features = features;

            // 让宿主知道"窗口是哪个"，这样页面里调用 ShowFeature 才能生效
            ToolboxHost th = host as ToolboxHost;
            if (th != null) th.Attach(this);

            BuildWindow();
            BuildTitleBar();
            BuildSidebar();

            if (_features.Count > 0) ShowFeature(_features[0].Key);
        }

        #region 窗口骨架

        private void BuildWindow()
        {
            Text = "convenient工具箱";
            FormBorderStyle = FormBorderStyle.None;   // 去掉系统边框，全部自己画
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 800);
            MinimumSize = new Size(1000, 680);
            BackColor = Theme.AppBg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);   // 改变大小时重画圆角边框
            KeyPreview = true;
            ShowInTaskbar = true;
            AutoScaleMode = AutoScaleMode.None;        // 不做自动缩放，避免布局被撑乱
            Font = Theme.Body;
            Padding = new Padding(1);                  // 留 1px 给边框线

            MaximizedBounds = Screen.FromControl(this).WorkingArea;

            _content = new Panel();
            _content.Dock = DockStyle.Fill;
            _content.BackColor = Theme.AppBg;

            _sidebar = new ShellPanel();
            _sidebar.IsSidebar = true;
            _sidebar.Dock = DockStyle.Left;
            _sidebar.Width = SidebarW;
            _sidebar.BackColor = Theme.SidebarBg;

            _titleBar = new ShellPanel();
            _titleBar.IsTitleBar = true;
            _titleBar.Dock = DockStyle.Top;
            _titleBar.Height = TitleH;
            _titleBar.BackColor = Theme.SidebarBg;

            // ★ 顺序很重要：先加 Fill，再加 Left，最后加 Top。
            //   反过来加会导致侧边栏跑到标题栏上面去。
            Controls.Add(_content);
            Controls.Add(_sidebar);
            Controls.Add(_titleBar);
        }

        private void BuildTitleBar()
        {
            Label app = new Label();
            app.Text = "convenient工具箱";
            app.ForeColor = Color.White;
            app.Font = Theme.H2;
            app.AutoSize = false;
            app.TextAlign = ContentAlignment.MiddleLeft;
            app.Location = new Point(54, 0);      // 左边 18~44px 留给自绘的图标
            app.Size = new Size(140, TitleH);
            app.BackColor = Color.Transparent;
            _titleBar.Controls.Add(app);

            _lblFeature = new Label();
            _lblFeature.Text = "";
            _lblFeature.ForeColor = Theme.SidebarText;
            _lblFeature.Font = Theme.Body;
            _lblFeature.AutoSize = false;
            _lblFeature.TextAlign = ContentAlignment.MiddleLeft;
            _lblFeature.Location = new Point(188, 1);
            _lblFeature.Size = new Size(300, TitleH);
            _lblFeature.BackColor = Color.Transparent;
            _titleBar.Controls.Add(_lblFeature);

            _btnMin = new WindowGlyphButton(WindowGlyphKind.Minimize);
            _btnMax = new WindowGlyphButton(WindowGlyphKind.Maximize);
            _btnClose = new WindowGlyphButton(WindowGlyphKind.Close);

            _btnMin.Size = new Size(46, TitleH);
            _btnMax.Size = new Size(46, TitleH);
            _btnClose.Size = new Size(46, TitleH);

            _btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            _btnMax.Click += delegate { ToggleMaximize(); };
            _btnClose.Click += delegate { Close(); };

            _titleBar.Controls.Add(_btnMin);
            _titleBar.Controls.Add(_btnMax);
            _titleBar.Controls.Add(_btnClose);

            // 让标题栏本体和上面的文字都能拖动窗口（子控件会吃掉鼠标消息，必须逐个挂）
            HookDrag(_titleBar);
            HookDrag(app);
            HookDrag(_lblFeature);

            LayoutTitleButtons();
        }

        private void LayoutTitleButtons()
        {
            if (_titleBar == null || _btnClose == null) return;

            int right = _titleBar.Width - 1;
            int bw = _btnClose.Width > 0 ? _btnClose.Width : 46;

            _btnClose.Location = new Point(right - bw, 0);
            _btnMax.Location = new Point(right - bw * 2, 0);
            _btnMin.Location = new Point(right - bw * 3, 0);
        }

        /// <summary>
        /// 窗口显示后做一次"别超出屏幕"的修正：
        /// 大屏笔记本 125%/150% 缩放下，按设计尺寸弹出的窗口可能比屏幕还大。
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int maxW = (int)(wa.Width * 0.94);
            int maxH = (int)(wa.Height * 0.94);

            if (Width > maxW) Width = maxW;
            if (Height > maxH) Height = maxH;

            if (Width < MinimumSize.Width) Width = MinimumSize.Width;
            if (Height < MinimumSize.Height) Height = MinimumSize.Height;

            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);

            UpdateWindowRegion();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutTitleButtons();
            UpdateWindowRegion();
        }

        private void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
            }
            else
            {
                // 无边框窗体最大化会盖住任务栏，必须限定到"工作区"
                MaximizedBounds = Screen.FromControl(this).WorkingArea;
                WindowState = FormWindowState.Maximized;
            }
            LayoutTitleButtons();
            UpdateWindowRegion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            // 圆角边框：沿着窗口外轮廓画一圈，配合下面的 Region 裁剪，
            // 直角就被"磨圆"了，看起来才像 App，而不是一个方盒子。
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
            using (Pen p = new Pen(Color.FromArgb(203, 212, 225), 1f))
            {
                e.Graphics.DrawPath(p, path);
            }
        }

        /// <summary>把窗口外形裁成圆角矩形；最大化时恢复成直角（否则四周会露出桌面）</summary>
        private void UpdateWindowRegion()
        {
            if (WindowState == FormWindowState.Maximized || WindowState == FormWindowState.Minimized)
            {
                Region prevMax = Region;
                Region = null;
                if (prevMax != null) prevMax.Dispose();
                return;
            }

            // 窗口太小时圆角会画不出来，直接跳过
            if (Width <= CornerRadius * 2 || Height <= CornerRadius * 2)
            {
                Region = null;
                return;
            }

            using (GraphicsPath path = RoundRect(new Rectangle(0, 0, Width, Height), CornerRadius))
            {
                Region prev = Region;
                Region = new Region(path);
                if (prev != null) prev.Dispose();
            }
        }

        /// <summary>圆角矩形路径</summary>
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

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }

        #endregion

        #region 侧边导航

        private void BuildSidebar()
        {
            Label caption = new Label();
            caption.Text = "功能";
            caption.ForeColor = Color.FromArgb(110, 122, 143);
            caption.Font = Theme.Small;
            caption.AutoSize = true;
            caption.Location = new Point(26, 16);
            _sidebar.Controls.Add(caption);

            int y = 44;

            foreach (IToolboxFeature f in _features)
            {
                NavItem nav = new NavItem();
                nav.Caption = f.Title;
                nav.Glyph = FirstChar(f.Title);
                nav.Accent = f.Accent;
                nav.Location = new Point(0, y);
                nav.Size = new Size(SidebarW, 44);

                string key = f.Key;           // 闭包安全：每个循环变量单独持有
                nav.Click += delegate { ShowFeature(key); };

                _sidebar.Controls.Add(nav);
                _navs[f.Key] = nav;
                y += 48;
            }

            Label ver = new Label();
            ver.Text = "v1.0.0";
            ver.ForeColor = Color.FromArgb(96, 108, 128);
            ver.Font = Theme.Small;
            ver.Dock = DockStyle.Bottom;
            ver.Height = 34;
            ver.TextAlign = ContentAlignment.MiddleCenter;
            _sidebar.Controls.Add(ver);
        }

        private static string FirstChar(string s)
        {
            if (string.IsNullOrEmpty(s)) return "?";
            return s.Substring(0, 1);
        }

        #endregion

        #region 页面切换

        /// <summary>
        /// 显示指定功能页。页面是"第一次打开才创建"，所以启动很快，
        /// 也只有你用到的功能才会去调 SolidWorks API。
        /// </summary>
        public void ShowFeature(string featureKey)
        {
            if (string.IsNullOrEmpty(featureKey)) return;

            Control page;
            if (!_pages.TryGetValue(featureKey, out page))
            {
                IToolboxFeature feature = FindFeature(featureKey);
                if (feature == null) return;

                page = feature.CreatePage(_host);
                if (page == null) return;

                page.Dock = DockStyle.Fill;
                page.Visible = false;
                _content.Controls.Add(page);
                _pages.Add(featureKey, page);
            }

            foreach (KeyValuePair<string, Control> kv in _pages)
            {
                kv.Value.Visible = false;
            }

            page.Visible = true;
            page.BringToFront();

            // 页面入场：从下方 12px 处轻轻"升"到位（只裁剪不重排，所以不卡）
            AnimatePageIn(page);

            foreach (KeyValuePair<string, NavItem> kv in _navs)
            {
                kv.Value.Selected = (kv.Key == featureKey);
            }

            IToolboxFeature current = FindFeature(featureKey);
            if (current != null && _lblFeature != null)
            {
                _lblFeature.Text = "· " + current.Title;
            }
        }

        private IToolboxFeature FindFeature(string key)
        {
            foreach (IToolboxFeature f in _features)
            {
                if (f.Key == key) return f;
            }
            return null;
        }

        /// <summary>
        /// 页面入场动画：把页面外形从"往下偏 12px"平滑收回到原位。
        ///
        /// 【为什么不直接移动控件】页面是 Dock=Fill 的，改 Location 会被布局立刻改回去，
        /// 而且每帧重排子控件非常卡。这里用 Region（裁剪区域）做视觉偏移：
        /// 只影响"画在哪"，不影响布局，代价极小。
        /// </summary>
        private void AnimatePageIn(Control page)
        {
            if (page == null || page.Width <= 0 || page.Height <= 0) return;

            if (!Animator.Enabled)
            {
                ClearRegion(page);
                return;
            }

            Tween tw = new Tween(0, 1, 240);

            Animator.Run(page, delegate (double dt)
            {
                tw.Step(dt * 1000.0);
                double p = tw.Progress;

                if (p >= 1)
                {
                    ClearRegion(page);
                    return false;      // 动画结束，自动注销
                }

                double eased = Easing.OutCubic(p);
                int offset = (int)Math.Round(12.0 * (1.0 - eased));
                if (offset < 0) offset = 0;

                Region old = page.Region;
                page.Region = new Region(new Rectangle(0, offset, page.Width, Math.Max(1, page.Height - offset)));
                if (old != null) old.Dispose();

                return true;
            });
        }

        private static void ClearRegion(Control c)
        {
            if (c == null) return;

            Region old = c.Region;
            c.Region = null;
            if (old != null) old.Dispose();
        }

        #endregion

        #region 拖动与边缘拉伸

        private const int WM_NCHITTEST = 0x0084;

        private const int HTCLIENT = 1;
        private const int HTCAPTION = 2;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;

        private const int WM_NCLBUTTONDOWN = 0x00A1;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// 让某个控件充当"窗口标题栏"：按住即可拖动，双击最大化 / 还原。
        ///
        /// 【为什么必须这么做】无边框窗体里，拖动是靠"窗体自己"处理鼠标消息实现的，
        /// 但标题栏是一个 Panel、上面还盖着两个 Label。鼠标点到它们身上时，
        /// 消息被这些子控件吃掉，窗体根本收不到，表现就是"窗口拖不动"。
        /// 这里对每个子控件单独挂事件：按下时把控制权交回系统，
        /// 由系统接管拖动（顺带保留拖到屏幕边缘自动分屏的能力）。
        /// </summary>
        private void HookDrag(Control c)
        {
            if (c == null) return;

            c.MouseDown += delegate (object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks > 1) return;      // 双击交给下面的事件，否则会被拖动流程吃掉

                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            };

            c.MouseDoubleClick += delegate (object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ToggleMaximize();
            };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);

                if ((int)m.Result == HTCLIENT)
                {
                    // LParam 的低 16 位是 X，高 16 位是 Y；必须转 short，否则多屏负坐标会错
                    int lp = m.LParam.ToInt32();
                    int sx = (short)(lp & 0xFFFF);
                    int sy = (short)((lp >> 16) & 0xFFFF);
                    Point p = PointToClient(new Point(sx, sy));

                    int edge = 6;
                    bool left = p.X <= edge;
                    bool right = p.X >= ClientSize.Width - edge;
                    bool top = p.Y <= edge;
                    bool bottom = p.Y >= ClientSize.Height - edge;

                    if (top && left) m.Result = (IntPtr)HTTOPLEFT;
                    else if (top && right) m.Result = (IntPtr)HTTOPRIGHT;
                    else if (bottom && left) m.Result = (IntPtr)HTBOTTOMLEFT;
                    else if (bottom && right) m.Result = (IntPtr)HTBOTTOMRIGHT;
                    else if (left) m.Result = (IntPtr)HTLEFT;
                    else if (right) m.Result = (IntPtr)HTRIGHT;
                    else if (top) m.Result = (IntPtr)HTTOP;
                    else if (bottom) m.Result = (IntPtr)HTBOTTOM;
                    else if (p.Y < _titleBar.Height && p.X < ClientSize.Width - _btnMin.Width * 3)
                    {
                        // 标题栏空白处：交给系统当作"标题栏"处理，拖动和双击最大化就都能用了
                        m.Result = (IntPtr)HTCAPTION;
                    }
                }
                return;
            }

            base.WndProc(ref m);
        }

        #endregion
    }

    /// <summary>
    /// 标题栏 / 侧边栏的专用面板：自己画渐变、颗粒纹理、分隔线和品牌图标。
    ///
    /// 【为什么要单独一个类】深色区域如果只用纯色填充，会像贴了一张色纸；
    /// 加上极淡的上下渐变 + 细颗粒，才有"金属/磨砂"的厚度感。
    /// 这里把纹理画在 OnPaintBackground 里，是为了让透明的子控件（标题文字）
    /// 能正确透出背景——透明控件只会向父级要"背景"，不会要"前景"。
    /// </summary>
    internal class ShellPanel : Panel
    {
        /// <summary>是不是窗口顶栏（顶栏额外画底部分隔线和左侧图标）</summary>
        public bool IsTitleBar { get; set; }

        /// <summary>是不是左侧导航栏（画右侧 1px 亮线）</summary>
        public bool IsSidebar { get; set; }

        public ShellPanel()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;

            if (IsTitleBar)
            {
                // 上浅下深：模拟光从窗口顶部照下来
                Texture.FillGradient(g, r, 0, Theme.ChromeTop, Theme.ChromeBottom);
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Theme.SidebarBg))
                {
                    g.FillRectangle(b, r);
                }
            }

            // 细颗粒：几乎看不见，但去掉就"塑料"
            Texture.DrawNoise(g, r);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = ClientRectangle;

            if (IsTitleBar)
            {
                // 底部 1px 分隔线，把顶栏和内容区分开（比整块换色干净）
                using (Pen p = new Pen(Theme.SidebarDivider))
                {
                    g.DrawLine(p, 0, r.Height - 1, r.Width, r.Height - 1);
                }

                DrawBrandMark(g, new Rectangle(18, (r.Height - 26) / 2, 26, 26));
            }
            else if (IsSidebar)
            {
                // 右侧 1px 亮线，让侧边栏从内容区"立"起来
                using (Pen p = new Pen(Color.FromArgb(34, 42, 60)))
                {
                    g.DrawLine(p, r.Width - 1, 0, r.Width - 1, r.Height);
                }
            }

            base.OnPaint(e);
        }

        /// <summary>
        /// 左上角的品牌图标：渐变圆角方块 + 三条白色横杠（像层叠的抽屉）。
        /// 全部用 GDI 线条画，不依赖任何图片文件，也不会因为缺字体变成方块。
        /// </summary>
        private static void DrawBrandMark(Graphics g, Rectangle box)
        {
            using (GraphicsPath path = Theme.RoundedRect(box, 8))
            {
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    box, Theme.Tint(Theme.Primary, 0.25f), Theme.PrimaryDeep, LinearGradientMode.Vertical))
                {
                    g.FillPath(lb, path);
                }

                Texture.DrawTopHighlight(g, box, 8, 110);

                using (Pen p = new Pen(Color.FromArgb(90, 255, 255, 255)))
                {
                    g.DrawPath(p, path);
                }
            }

            int x = box.X + 7;
            int w1 = box.Width - 14;
            int y = box.Y + 8;

            using (Pen bar = new Pen(Color.FromArgb(235, 255, 255, 255), 2f))
            using (Pen bar2 = new Pen(Color.FromArgb(180, 255, 255, 255), 2f))
            {
                bar.StartCap = LineCap.Round;
                bar.EndCap = LineCap.Round;
                bar2.StartCap = LineCap.Round;
                bar2.EndCap = LineCap.Round;

                g.DrawLine(bar, x, y, x + w1, y);
                g.DrawLine(bar, x, y + 5, x + w1, y + 5);
                g.DrawLine(bar2, x, y + 10, x + w1 - 4, y + 10);
            }
        }
    }

    /// <summary>窗口按钮的三种图形</summary>
    internal enum WindowGlyphKind
    {
        Minimize,
        Maximize,
        Close
    }

    /// <summary>
    /// 标题栏右上角的最小化 / 最大化 / 关闭按钮。
    /// 图形用 GDI 线条直接画，不依赖任何字体或图标文件，绝不会出现"方块乱码"。
    /// </summary>
    internal class WindowGlyphButton : Control
    {
        private readonly WindowGlyphKind _kind;
        private readonly Smooth _hover = new Smooth();

        public WindowGlyphButton(WindowGlyphKind kind)
        {
            _kind = kind;
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.SidebarBg;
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

        private bool StepAnim(double dt)
        {
            return _hover.Step(dt);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 底：和顶栏同一套渐变，避免出现"一块补丁"
            Texture.FillGradient(g, ClientRectangle, 0, Theme.ChromeTop, Theme.ChromeBottom);

            double hv = _hover.Value;

            if (hv > 0.01)
            {
                Color tint = _kind == WindowGlyphKind.Close ? Theme.Danger : Color.White;
                int alpha = (int)((_kind == WindowGlyphKind.Close ? 215 : 26) * hv);

                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B)))
                {
                    g.FillRectangle(b, ClientRectangle);
                }
            }

            Color fg = Theme.Lerp(Color.FromArgb(200, 208, 220), Color.White, hv);
            int cx = Width / 2;
            int cy = Height / 2;

            using (Pen p = new Pen(fg, 1.6f))
            {
                switch (_kind)
                {
                    case WindowGlyphKind.Minimize:
                        g.DrawLine(p, cx - 6, cy, cx + 6, cy);
                        break;

                    case WindowGlyphKind.Maximize:
                        g.DrawRectangle(p, cx - 6, cy - 6, 12, 12);
                        break;

                    default:
                        g.DrawLine(p, cx - 6, cy - 6, cx + 6, cy + 6);
                        g.DrawLine(p, cx + 6, cy - 6, cx - 6, cy + 6);
                        break;
                }
            }
        }
    }
}
