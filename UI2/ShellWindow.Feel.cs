using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ConvenientToolbox.UI2.Controls;

namespace ConvenientToolbox.UI2
{
    /// <summary>
    /// 窗口级的三件"手感"：磁吸按钮、惯性滚动、命令面板。
    ///
    /// 【为什么放在窗口里而不是每个页面里】这三件事用户在任何一页都要，
    /// 写进页面就得在四个页面里各写一遍，改一次要改四处。挂在窗口上只做一份。
    /// </summary>
    public partial class ShellWindow
    {
        #region 按钮视觉归位（全局兜底）

        /// <summary>
        /// 任何按钮被点过之后，稍后把它的视觉放回常态。
        ///
        /// 【为什么在窗口层做】逐页去修是不行的：四个页面各有各的按钮，
        /// 今天修好这个、明天新加一个又漏。挂在窗口上一个类处理，全窗口所有按钮
        /// （含以后新增的）都自动覆盖。
        ///
        /// 【它修的是什么】点按钮 → 弹出 WinForms 对话框 / WPF 遮罩 / 打开新窗口，
        /// 鼠标被抢走，Trigger 的退出动画不执行，按钮就永久停在"按下"的样子：
        /// 放大 1.05、盖一层柔光 —— 看着像灰掉了。
        /// </summary>
        private void HookButtonVisualReset()
        {
            AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
                       new RoutedEventHandler(OnAnyButtonClick), true);
        }

        private void OnAnyButtonClick(object sender, RoutedEventArgs e)
        {
            Button b = e.OriginalSource as Button;
            ButtonVisualReset.OneSoon(b);
        }

        #endregion

        #region 磁吸（②）

        private Button _magnetCurrent;

        private readonly Dictionary<Button, double> _magnetLast = new Dictionary<Button, double>();
        private readonly Dictionary<Button, double> _magnetLastY = new Dictionary<Button, double>();
        private Style _primaryStyle;

        private static Button FindAncestorButton(DependencyObject node)
        {
            while (node != null)
            {
                Button b = node as Button;
                if (b != null) return b;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : null;
            }
            return null;
        }

        /// <summary>
        /// 鼠标靠近主按钮时，按钮朝鼠标方向偏一点点（最多 4px）。
        ///
        /// 【幅度为什么这么小】按钮"跟着鼠标走"多了会像在躲人，手会追不上；
        /// 4px 刚好能被感觉到"它注意到了我"，又不会影响点击。
        /// </summary>
        private void UpdateMagnet(MouseEventArgs e)
        {
            if (_primaryStyle == null) _primaryStyle = TryFindResource("PrimaryBtn") as Style;

            Button hit = FindAncestorButton(e.OriginalSource as DependencyObject);
            if (hit != null && !ReferenceEquals(hit.Style, _primaryStyle)) hit = null;

            if (!ReferenceEquals(hit, _magnetCurrent))
            {
                if (_magnetCurrent != null)
                {
                    TranslateTransform old = _magnetCurrent.RenderTransform as TranslateTransform;
                    if (old != null) Glide(old, 0, 0, 260);
                }
                _magnetCurrent = hit;
            }

            if (hit == null) return;

            Point p = e.GetPosition(hit);
            double cx = Math.Max(1, hit.ActualWidth / 2);
            double cy = Math.Max(1, hit.ActualHeight / 2);

            TranslateTransform t = hit.RenderTransform as TranslateTransform;
            if (t == null)
            {
                t = new TranslateTransform();
                hit.RenderTransform = t;
            }

            // 磁吸也节流：同一按钮、偏移变化不到 0.6px 就不重发动画。
            // 否则每次 MouseMove 都重启一次，按钮会"抖"而不是"吸"。
            double tx = (p.X - cx) / cx * 4.0;
            double ty = (p.Y - cy) / cy * 2.5;

            double lx, ly;
            if (_magnetLast.TryGetValue(hit, out lx) && _magnetLast.TryGetValue(hit, out ly) &&
                Math.Abs(tx - lx) < 0.6 && Math.Abs(ty - ly) < 0.6)
            {
                return;
            }

            _magnetLast[hit] = tx;      // 记 x
            _magnetLastY[hit] = ty;     // 记 y（两个字典分开存，避免 tuple 依赖）

            Glide(t, tx, ty, 170);
        }

        #endregion

        #region 惯性滚动（⑦）

        private ScrollViewer _inertiaTarget;
        private double _inertiaFrom;
        private double _inertiaTo;
        private int _inertiaStartMs;
        private DispatcherTimer _inertiaTimer;

        private static ScrollViewer FindAncestorScrollViewer(DependencyObject node)
        {
            while (node != null)
            {
                ScrollViewer sv = node as ScrollViewer;
                if (sv != null) return sv;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : null;
            }
            return null;
        }

        /// <summary>
        /// 滚轮改成"滑过去"而不是"跳过去"。
        ///
        /// 【为什么不用 ScrollViewer 的动画】VerticalOffset 是只读的、不能直接做动画，
        /// 所以用一个 60fps 的定时器按缓出曲线逐帧调 ScrollToVerticalOffset。
        /// 一帧只算一次插值 + 一次滚动调用，比重新排版便宜得多。
        /// </summary>
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);

            if (e.Handled) return;

            ScrollViewer sv = FindAncestorScrollViewer(e.OriginalSource as DependencyObject);
            if (sv == null || sv.ScrollableHeight <= 0) return;

            double step = e.Delta * 0.9;
            double target = sv.VerticalOffset - step;
            if (target < 0) target = 0;
            if (target > sv.ScrollableHeight) target = sv.ScrollableHeight;

            if (Math.Abs(target - sv.VerticalOffset) < 0.5) return;

            _inertiaTarget = sv;
            _inertiaFrom = sv.VerticalOffset;
            _inertiaTo = target;
            _inertiaStartMs = Environment.TickCount;

            if (_inertiaTimer == null)
            {
                _inertiaTimer = new DispatcherTimer(DispatcherPriority.Input);
                _inertiaTimer.Interval = TimeSpan.FromMilliseconds(15);
                _inertiaTimer.Tick += InertiaTick;
            }
            _inertiaTimer.Start();

            e.Handled = true;
        }

        private void InertiaTick(object sender, EventArgs e)
        {
            const int durMs = 210;
            int el = Environment.TickCount - _inertiaStartMs;

            if (_inertiaTarget == null || el >= durMs)
            {
                if (_inertiaTarget != null) _inertiaTarget.ScrollToVerticalOffset(_inertiaTo);
                _inertiaTimer.Stop();
                return;
            }

            double t = (double)el / durMs;
            double eased = 1 - Math.Pow(1 - t, 3);       // easeOutCubic
            _inertiaTarget.ScrollToVerticalOffset(_inertiaFrom + (_inertiaTo - _inertiaFrom) * eased);
        }

        #endregion

        #region 命令面板（⑧）

        private Grid _paletteLayer;
        private TextBox _paletteBox;
        private ListBox _paletteList;
        private List<PaletteEntry> _paletteAll = new List<PaletteEntry>();

        private void BuildPalette()
        {
            _paletteLayer = new Grid();
            _paletteLayer.Visibility = Visibility.Collapsed;
            _paletteLayer.Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x08, 0x0C, 0x12));

            // 点遮罩空白处关闭
            _paletteLayer.MouseLeftButtonDown += delegate { HidePalette(); };

            Border panel = new Border
            {
                Width = 520,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 96, 0, 0),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14),
                RenderTransformOrigin = new Point(0.5, 0.2)
            };
            panel.SetResourceReference(Border.BackgroundProperty, "PanelSolid");
            panel.SetResourceReference(Border.BorderBrushProperty, "GlassStroke");
            panel.BorderThickness = new Thickness(1);
            panel.SetResourceReference(Border.EffectProperty, "DepthShadow");

            Grid inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(280) });

            _paletteBox = new TextBox
            {
                FontSize = 14,
                Padding = new Thickness(10, 8, 10, 8),
                BorderThickness = new Thickness(0)
            };
            _paletteBox.SetResourceReference(TextBox.ForegroundProperty, "Ink");
            _paletteBox.SetResourceReference(TextBox.BackgroundProperty, "GlassFillSoft");
            _paletteBox.TextChanged += delegate { FilterPalette(_paletteBox.Text); };
            _paletteBox.PreviewKeyDown += PaletteBox_KeyDown;

            _paletteList = new ListBox { BorderThickness = new Thickness(0), Padding = new Thickness(0) };
            _paletteList.SetResourceReference(ListBox.BackgroundProperty, "PanelSolid");
            _paletteList.SetResourceReference(ListBox.BorderBrushProperty, "GlassDivider");
            _paletteList.ItemTemplate = BuildPaletteTemplate();
            _paletteList.MouseLeftButtonUp += delegate { RunPaletteSelection(); };

            // 输入框 + 占位提示（没有提示的话，用户打开面板只看到一个空框，不知道该干什么）
            Grid boxHost = new Grid();
            boxHost.Children.Add(_paletteBox);

            TextBlock placeholder = new TextBlock
            {
                Text = "输入命令，↑↓ 选择，Enter 执行，Esc 关闭",
                FontSize = 12,
                Margin = new Thickness(12, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
            boxHost.Children.Add(placeholder);

            _paletteBox.TextChanged += delegate
            {
                placeholder.Visibility = string.IsNullOrEmpty(_paletteBox.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
            };

            Grid.SetRow(boxHost, 0);
            Grid.SetRow(_paletteList, 2);
            inner.Children.Add(boxHost);
            inner.Children.Add(_paletteList);

            panel.Child = inner;
            _paletteLayer.Children.Add(panel);

            // 面板内部点击必须吞掉，否则会冒泡到遮罩，一点列表就关掉
            panel.MouseLeftButtonDown += delegate (object s2, MouseButtonEventArgs e2) { e2.Handled = true; };

            RootGrid.Children.Add(_paletteLayer);
        }

        private DataTemplate BuildPaletteTemplate()
        {
            // 用代码拼模板：这里只有两行文字，写 XAML 反而要来回跳文件
            FrameworkElementFactory root = new FrameworkElementFactory(typeof(StackPanel));
            root.SetValue(StackPanel.MarginProperty, new Thickness(10, 7, 10, 7));

            FrameworkElementFactory title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetValue(TextBlock.FontSizeProperty, 13.0);
            title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Title"));
            title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

            FrameworkElementFactory hint = new FrameworkElementFactory(typeof(TextBlock));
            hint.SetValue(TextBlock.FontSizeProperty, 11.0);
            hint.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 0));
            hint.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Hint"));
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");

            root.AppendChild(title);
            root.AppendChild(hint);

            return new DataTemplate { VisualTree = root };
        }

        private void CollectPalette()
        {
            _paletteAll = new List<PaletteEntry>();

            IPaletteSource src = PageHost.Content as IPaletteSource;
            if (src != null)
            {
                try
                {
                    foreach (PaletteEntry p in src.GetPalette())
                    {
                        if (p != null) _paletteAll.Add(p);
                    }
                }
                catch { }
            }

            _paletteAll.Add(new PaletteEntry("切换深色 / 浅色", "外观", delegate { ThemeManager.Toggle(this); UpdateThemeButton(); }));
            _paletteAll.Add(new PaletteEntry("最小化窗口", "窗口", delegate { WindowState = WindowState.Minimized; }));
            _paletteAll.Add(new PaletteEntry("关闭窗口", "窗口", Close));
        }

        private void ShowPalette()
        {
            if (_paletteLayer == null) BuildPalette();

            CollectPalette();
            FilterPalette("");
            _paletteBox.Text = "";

            _paletteLayer.Visibility = Visibility.Visible;
            _paletteLayer.Opacity = 0;
            _paletteLayer.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));

            _paletteBox.Focus();
            Keyboard.Focus(_paletteBox);
        }

        private void HidePalette()
        {
            if (_paletteLayer == null) return;
            _paletteLayer.Visibility = Visibility.Collapsed;
        }

        private void FilterPalette(string keyword)
        {
            string k = (keyword ?? "").Trim().ToLowerInvariant();

            List<PaletteEntry> list = new List<PaletteEntry>();
            foreach (PaletteEntry p in _paletteAll)
            {
                if (k.Length == 0 ||
                    (p.Title ?? "").ToLowerInvariant().Contains(k) ||
                    (p.Hint ?? "").ToLowerInvariant().Contains(k))
                {
                    list.Add(p);
                }
            }

            _paletteList.ItemsSource = list;
            if (list.Count > 0) _paletteList.SelectedIndex = 0;
        }

        private void PaletteBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { HidePalette(); e.Handled = true; return; }

            if (e.Key == Key.Enter) { RunPaletteSelection(); e.Handled = true; return; }

            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                int i = _paletteList.SelectedIndex;
                i += (e.Key == Key.Down) ? 1 : -1;
                if (i < 0) i = 0;
                if (i >= _paletteList.Items.Count) i = _paletteList.Items.Count - 1;
                _paletteList.SelectedIndex = i;
                e.Handled = true;
            }
        }

        private void RunPaletteSelection()
        {
            PaletteEntry p = _paletteList.SelectedItem as PaletteEntry;
            if (p == null || p.Run == null) return;

            HidePalette();
            try { p.Run(); } catch { }
        }

        #endregion
    }
}