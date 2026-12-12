using System;
using System.Collections.Generic;
using ConvenientToolbox.Addin;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ConvenientToolbox.UI2
{
    /// <summary>
    /// WPF 窗口骨架。
    ///
    /// 【布局】左侧玻璃导航（4 个功能）+ 右侧工作区 + 底部状态条。
    /// 功能切换不再开新窗口：插件本身就是 4 个功能，开 4 个窗口只会让用户来回找。
    ///
    /// 【动效】
    ///   页面切换：淡入 + 上移 26px + 从 0.97 放大到 1（420ms QuartEase，略带回弹）
    ///   导航项  ：hover 底色淡入 + 图标放大 1.14；选中胶囊 0.78→1 弹出
    ///   按钮    ：hover 1.05 + 柔光；按下 0.93
    /// </summary>
    public partial class ShellWindow : Window
    {
        private string _currentTag = "config";

        private ScaleTransform _pageScale;
        private TranslateTransform _pageMove;

        /// <summary>SolidWorks 宿主。离屏预览时为 null，此时页面显示"没有打开的文档"。</summary>
        private IToolboxHost _host;

        /// <summary>
        /// 页面缓存：一个功能只建一次。
        /// 每次切页都新建页面的话，会有三笔开销叠在动画上：
        ///   1. 建控件树 + 排版；2. ViewModel 构造里要问一次 SolidWorks 当前文档（COM 调用）；
        ///   3. 读白名单文件。
        /// 实测就是这样掉到 45~52fps。缓存之后切回来是瞬时，而且扫描结果不会丢。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<string, FrameworkElement> _pages =
            new System.Collections.Generic.Dictionary<string, FrameworkElement>();

        /// <summary>
        /// 单页窗口承载的页面标签；为 null 表示"带左侧导航的多页窗口"（只有离屏预览会这样用）。
        ///
        /// 【为什么改成每个功能一个窗口】用户明确要求："所有核心功能都要有单独的窗口，
        /// 不要全放在一个窗口里"。多页窗口看着省事，但用户点「文件整理」时
        /// 期望看到一个"文件整理窗口"，而不是一个装着四个功能的壳。
        /// </summary>
        private readonly string _onlyTag;

        public ShellWindow() : this(null) { }

        public ShellWindow(IToolboxHost host) : this(host, null) { }

        public ShellWindow(IToolboxHost host, string onlyTag)
        {
            _host = host;
            _onlyTag = onlyTag;

            InitializeComponent();
            ThemeManager.Apply(this, false);
            UpdateThemeButton();

            // 右下角的版本号
            VersionText.Text = "v" + ConvenientToolbox.Core.AppVersion.Display;

            if (!string.IsNullOrEmpty(_onlyTag))
            {
                // 单页窗口：把左侧导航整列收起来，工作区直接铺满
                Rail.Visibility = Visibility.Collapsed;
                RailCol.Width = new GridLength(0);

                _currentTag = _onlyTag;
                ShowPage(_onlyTag, false);
            }
            else
            {
                // 直接建首屏：离屏渲染不触发 Loaded，放在构造函数里更可靠
                ShowPage("config", false);
            }
        }

        public void ShowPage(string tag, bool animate = true)
        {
            _currentTag = tag;

            FrameworkElement page;
            if (_pages.TryGetValue(tag, out page))
            {
                // 复用的页面：只补一次"当前文档"刷新，其余状态（扫描结果、筛选）全部保留
                RefreshPageDocument(page);
            }
            else
            {
                page = CreatePage(tag);
                _pages[tag] = page;
            }

            string title = TitleOf(tag);
            FeatureName.Text = title;
            Title = "convenient工具箱 · " + title;

            PageHost.Content = page;
            SyncNav(tag);
            if (animate) AnimateIn(page);
        }

        /// <summary>
        /// 切页时把左侧导航的高亮同步过去。
        /// 必要性：页面不再只能从导航进入 —— 工具栏的「文件整理」按钮会直接跳到 file 页，
        /// 不同步的话导航还亮着上一个功能，用户会以为点错了。
        /// </summary>
        private void SyncNav(string tag)
        {
            if (!string.IsNullOrEmpty(_onlyTag)) return;   // 单页窗口没有导航可同步

            RadioButton target = null;

            if (tag == "config") target = NavConfig;
            else if (tag == "file") target = NavFile;
            else if (tag == "update") target = NavUpdate;

            if (target == null || target.IsChecked == true) return;

            target.IsChecked = true;   // 会触发 Nav_Checked，但它发现 tag 相同会直接返回
        }

        /// <summary>页面自己的"刷新当前文档"（三类页面各有一套）</summary>
        private static void RefreshPageDocument(FrameworkElement page)
        {
            Views.ConfigOrganizerView c = page as Views.ConfigOrganizerView;
            if (c != null) { c.RefreshDocument(); return; }

            Views.FileOrganizerView f = page as Views.FileOrganizerView;
            if (f != null) { f.RefreshDocument(); return; }

            Views.UpdaterView u = page as Views.UpdaterView;
            if (u != null) { u.RefreshDocument(); return; }

            Views.AutoDrawingView a = page as Views.AutoDrawingView;
            if (a != null) { a.RefreshDocument(); }
        }

        private static string TitleOf(string tag)
        {
            if (tag == "file") return "文件整理";
            if (tag == "draw") return "自动出图";
            if (tag == "update") return "插件更新";
            return "配置整理";
        }

        private FrameworkElement CreatePage(string tag)
        {
            switch (tag)
            {
                case "file":
                    return new Views.FileOrganizerView(_host);

                case "update":
                    return new Views.UpdaterView(_host);

                case "draw":
                    return new Views.AutoDrawingView(_host);

                default:
                    return new Views.ConfigOrganizerView(_host);
            }
        }

        /// <summary>
        /// 补上 SolidWorks 宿主。
        /// 场景：自检/预览先建了窗口（此时没有宿主），用户再点按钮进来时必须把宿主接上，
        /// 否则扫描永远只会说"没有打开的文档"。
        /// </summary>
        public void AttachHost(IToolboxHost host)
        {
            if (host == null) return;

            _host = host;

            // 已经建好的页面都要补上宿主（用户可能先点按钮开了窗口、宿主是后到的）
            bool attached = false;

            Views.ConfigOrganizerView c = PageHost.Content as Views.ConfigOrganizerView;
            if (c != null) { c.AttachHost(host); attached = true; }

            Views.FileOrganizerView f = PageHost.Content as Views.FileOrganizerView;
            if (f != null) { f.AttachHost(host); attached = true; }

            Views.UpdaterView u = PageHost.Content as Views.UpdaterView;
            if (u != null) { u.AttachHost(host); attached = true; }

            Views.AutoDrawingView a = PageHost.Content as Views.AutoDrawingView;
            if (a != null) { a.AttachHost(host); attached = true; }

            // 缓存里别的页面也要补，否则切回去还是"没有打开的文档"
            foreach (FrameworkElement p in _pages.Values)
            {
                Views.ConfigOrganizerView pc = p as Views.ConfigOrganizerView;
                if (pc != null && !ReferenceEquals(pc, c)) pc.AttachHost(host);

                Views.FileOrganizerView pf = p as Views.FileOrganizerView;
                if (pf != null && !ReferenceEquals(pf, f)) pf.AttachHost(host);

                Views.UpdaterView pu = p as Views.UpdaterView;
                if (pu != null && !ReferenceEquals(pu, u)) pu.AttachHost(host);

                Views.AutoDrawingView pa = p as Views.AutoDrawingView;
                if (pa != null && !ReferenceEquals(pa, a)) pa.AttachHost(host);
            }

            if (!attached && PageHost.Content == null)
            {
                ShowPage(_currentTag, false);
            }
        }

        /// <summary>窗口被激活时刷新页头（用户可能在 SolidWorks 里换了文档）</summary>
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);

            FrameworkElement page = PageHost.Content as FrameworkElement;
            if (page != null) RefreshPageDocument(page);
        }

        /// <summary>
        /// 页面入场：淡入 + 上移 + 轻微放大，结束时有一点回弹。
        ///
        /// 【别在这里加 BitmapCache】
        /// 试过：动画期间把整页缓存成位图，理论上每帧只是贴图。实测帧率没有任何提升
        /// （瓶颈不在合成，在别处），却带来一个更糟的问题 —— 动画被打断时
        /// （切页太快、窗口被遮挡导致动画时钟停摆）缓存不会撤，于是旧位图和新内容
        /// 叠在一起，界面上文字出现重影、数字一旧一新。得不偿失，已回退。
        /// </summary>
        private void AnimateIn(UIElement page)
        {
            if (page == null) return;

            _pageScale = new ScaleTransform(0.97, 0.97);
            _pageMove = new TranslateTransform(0, 26);

            var group = new TransformGroup();
            group.Children.Add(_pageScale);
            group.Children.Add(_pageMove);

            page.RenderTransformOrigin = new Point(0.5, 0.42);
            page.RenderTransform = group;
            page.Opacity = 0;

            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var soft = new CubicEase { EasingMode = EasingMode.EaseOut };

            // WPF 默认把动画时钟压在 60fps。显示器够快时这就是天花板 ——
            // 所以显式提到 90：60Hz 屏看不出差别，120/144Hz 屏能真的跑上去。
            Timeline t1 = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = soft };
            Timeline t2 = new DoubleAnimation(26, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease };
            Timeline t3 = new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease };
            Timeline t4 = new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease };

            foreach (Timeline t in new Timeline[] { t1, t2, t3, t4 })
            {
                Timeline.SetDesiredFrameRate(t, 90);
            }

            page.BeginAnimation(UIElement.OpacityProperty, (DoubleAnimation)t1);
            _pageMove.BeginAnimation(TranslateTransform.YProperty, (DoubleAnimation)t2);
            _pageScale.BeginAnimation(ScaleTransform.ScaleXProperty, (DoubleAnimation)t3);
            _pageScale.BeginAnimation(ScaleTransform.ScaleYProperty, (DoubleAnimation)t4);

            // 诊断：WPF 在这个宿主进程里到底是硬件渲染还是软件渲染。
            // 软件渲染下"玻璃+模糊"这套画法注定跑不满帧率，先把事实记下来，
            // 免得以后对着数字瞎调。
            try
            {
                int tier = (System.Windows.Media.RenderCapability.Tier >> 16);
                AddinLog.Write("【渲染】WPF 层级=" + tier + "（0/1=软件渲染，2=硬件），" +
                               "进程渲染模式=" + System.Windows.Media.RenderOptions.ProcessRenderMode);
            }
            catch (Exception ex)
            {
                AddinLog.Write("【渲染】取层级失败：" + ex.Message);
            }

            MeasureFrameRate();
        }

        /// <summary>
        /// 只给预览渲染用：按动画进度 0~1 直接设定页面状态，
        /// 方便把动画关键帧截成图给用户看。真机上不会调用。
        /// </summary>
        public void PreviewTransition(double progress)
        {
            var page = PageHost.Content as FrameworkElement;
            if (page == null) return;

            double p = Math.Max(0, Math.Min(1, progress));
            double eased = 1 - Math.Pow(1 - p, 4);   // 与 QuarticEase Out 一致

            page.RenderTransformOrigin = new Point(0.5, 0.42);
            var group = new TransformGroup();
            group.Children.Add(new ScaleTransform(0.97 + 0.03 * eased, 0.97 + 0.03 * eased));
            group.Children.Add(new TranslateTransform(0, 26 * (1 - eased)));
            page.RenderTransform = group;
            page.Opacity = 1 - Math.Pow(1 - p, 2);
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;

            string tag = rb.Tag.ToString();
            if (tag == _currentTag) return;

            ShowPage(tag);
        }

        private void UpdateThemeButton()
        {
            ThemeBtn.Content = ThemeManager.IsDark ? "浅色" : "深色";
        }

        private void ThemeBtn_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.Toggle(this);
            UpdateThemeButton();
        }

        private void MinBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaxBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>
        /// 实测一次动画期间的帧率，写进插件日志。
        ///
        /// 【为什么要测】"改成 90 帧了"这句话没法自证：WPF 的实际上限由
        /// 显示器刷新率和渲染能力共同决定，不测就只能靠感觉。
        /// 测的是 CompositionTarget.Rendering 的真实回调频率，也就是屏幕真正画出来的帧数。
        /// </summary>
        public static void MeasureFrameRate()
        {
            // 用 Stopwatch 的高精度计数：DateTime.Now 在 Windows 上只有 15.6ms 粒度，
            // 测出来的"帧间隔"会全部塌到 15/31ms 上，等于没测
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            long last = -1;
            int frames = 0;
            int slow = 0;
            List<double> gaps = new List<double>();
            EventHandler onFrame = null;

            onFrame = delegate
            {
                long now = clock.ElapsedTicks;

                if (last >= 0)
                {
                    double gap = (now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    gaps.Add(gap);
                }
                last = now;
                frames++;

                double ms = now * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (ms < 900) return;

                CompositionTarget.Rendering -= onFrame;

                // 前两帧是"开始动"的布局开销，不算进稳态帧率，否则数字会被人为压低
                List<double> steady = gaps.Count > 2 ? gaps.GetRange(2, gaps.Count - 2) : gaps;
                steady.Sort();

                double median = steady.Count > 0 ? steady[steady.Count / 2] : 0;
                foreach (double g in steady)
                {
                    if (g > 1000.0 / 45.0) slow++;   // 比 45fps 还慢的帧算掉帧
                }

                LastMeasuredFps = median > 0 ? 1000.0 / median : 0;

                AddinLog.Write(string.Format(
                    "【帧率】{0:F0}ms 共 {1} 帧｜稳态中位帧间隔 {2:F1}ms（约 {3:F0} fps）｜掉帧 {4} 次",
                    ms, frames, median, LastMeasuredFps, slow));
            };

            CompositionTarget.Rendering += onFrame;
        }

        /// <summary>最近一次实测帧率（0 表示还没测过）</summary>
        public static double LastMeasuredFps { get; private set; }
    }
}