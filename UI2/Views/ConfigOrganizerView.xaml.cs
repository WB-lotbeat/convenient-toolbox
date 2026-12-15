using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI2.ViewModels;
using ConvenientToolbox.UI2.Controls;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 配置整理页（WPF 版）。
    ///
    /// 这个文件只做"界面上的手艺活"：建 ViewModel、类型胶囊的菜单、类型清单覆盖层的动画。
    /// 业务算法在 Tabs/ConfigOrganizer 里原样复用，界面状态在 ViewModel 里 ——
    /// 改界面不用碰扫描/写入代码，改算法也不用碰界面。
    /// </summary>
    public partial class ConfigOrganizerView : UserControl, IPaletteSource
    {
        private ConfigOrganizerViewModel _vm;

        public ConfigOrganizerView() : this(null) { }

        public ConfigOrganizerView(IToolboxHost host)
        {
            InitializeComponent();

            _vm = new ConfigOrganizerViewModel(host);
            DataContext = _vm;

            // 两件"必须问用户"的事交给界面来做：
            //   · 检查前选配置（配置列表只有界面知道怎么展示才好选）
            //   · 生成前遇到压缩/隐藏件要不要照旧生成
            // ViewModel 只声明"我需要问一下"，具体怎么问由这里实现。
            _vm.ConfigPicker = PickConfiguration;
            _vm.ConfirmSuppressed = ConfirmSuppressedBeforeGenerate;
        }

        /// <summary>给试验台/预览用的入口（也能让外部直接读状态做断言）</summary>
        public ConfigOrganizerViewModel ViewModel { get { return _vm; } }

        public void AttachHost(IToolboxHost host)
        {
            if (_vm == null) return;
            _vm.AttachHost(host);
        }

        /// <summary>切回本页时刷一次页头（用户在 SolidWorks 里可能已经换了文档）</summary>
        public void RefreshDocument()
        {
            if (_vm != null) _vm.RefreshDocInfo();
        }

        #region 类型胶囊 → 菜单

        /// <summary>
        /// 点类型胶囊弹菜单。
        /// 不用 ComboBox：自绘模板里的 ToggleButton 收不到点击（试过 Press/Release 两版），
        /// Button.Click + ContextMenu 是唯一稳的组合。
        /// </summary>
        private void TypePill_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null) return;

            PartRowVm row = btn.DataContext as PartRowVm;
            if (row == null) return;
            if (row.Record == null) return;

            // 只读/未加载的零件不给改：改了也写不进去，只会让人白高兴
            if (!row.Record.Loaded)
            {
                _vm.StatusForRow(row, "这个零件没读到属性（可能没加载），先解决加载状态再改类型。");
                return;
            }

            ContextMenu menu = BuildTypeMenu(row);
            menu.PlacementTarget = btn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private ContextMenu BuildTypeMenu(PartRowVm row)
        {
            ContextMenu menu = new ContextMenu();
            menu.SetResourceReference(StyleProperty, "TypeMenu");

            // Popup 是独立视觉树，主题字典查不到窗口挂的那一份 —— 必须自己带一份，
            // 否则菜单会是"透明底 + 黑字"，在深色主题下几乎看不见。
            menu.Resources.MergedDictionaries.Add(ThemeManager.NewCurrentTheme());
            menu.Resources.MergedDictionaries.Add(ThemeManager.NewControls());

            // 「未填写」永远排第一：把类型清空的场景是存在的
            menu.Items.Add(MakeItem("（未填写）", "", row.SelectedType.Length == 0, row));

            foreach (string opt in row.TypeOptions)
            {
                menu.Items.Add(MakeItem(opt, opt,
                    string.Equals(opt, row.SelectedType, StringComparison.OrdinalIgnoreCase), row));
            }

            menu.Items.Add(new Separator());

            // 清单里没有的类型，在这里也能直接加进白名单 ——
            // 不用为了加一个类型先跑到上面的管理面板里
            MenuItem add = new MenuItem();
            add.Header = "添加新的零件类型…";
            add.Click += delegate { OpenTypePanel(); };
            menu.Items.Add(add);

            return menu;
        }

        private MenuItem MakeItem(string header, string value, bool isCurrent, PartRowVm row)
        {
            MenuItem item = new MenuItem();
            item.Header = header;
            item.IsCheckable = true;
            item.IsChecked = isCurrent;
            item.Tag = value;

            item.Click += delegate
            {
                row.SelectedType = value;
            };

            return item;
        }

        #endregion

        #region 零件类型覆盖层

        private void TypeBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenTypePanel();
        }

        private void OpenTypePanel()
        {
            if (TypeLayer.Visibility == Visibility.Visible) return;

            // 【可见性绝不依赖动画】实机上出现过"点了按钮，遮罩出来了但卡片不显示，
            // 而且之后再也点不开"——根因是动画时钟在某些宿主里不推进，
            // Opacity 停在 0 或中间值，面板等于半开。这里直接把状态设成最终值，
            // 动画只做"锦上添花"的放大器效果。
            TypeLayer.Visibility = Visibility.Visible;
            TypeLayer.Opacity = 1;

            try { AnimateCardIn(); }
            catch
            {
                // 动画失败也必须保证卡片是正常大小，否则就是一层面板看不见的遮罩
                try
                {
                    TypeCardScale.ScaleX = 1;
                    TypeCardScale.ScaleY = 1;
                }
                catch { }
            }

            // 复位触发按钮的视觉：按下时的柔光/缩放由 Trigger 的动画驱动，
            // 面板一出现鼠标就被遮罩接走，Trigger 的退出动画在某些宿主里不执行，
            // 按钮会永久停在"按下"的样子（实机反馈：关掉面板后按钮一直没恢复）。
            ResetButtonVisualsSoon();

            NewTypeBox.Text = "";
            TypeLayer.Focus();
            NewTypeBox.Focus();

            // 诊断：把面板和卡片的真实尺寸写进日志。
            // 实机上出现"面板开了但看不见内容"时，只有这两个数能区分
            // "卡片没渲染出来"（尺寸 0）和"渲染了但被蓋住/透明"。
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    AddinLog.Write("【面板】TypeLayer=" + TypeLayer.ActualWidth + "x" + TypeLayer.ActualHeight +
                                   " opacity=" + TypeLayer.Opacity +
                                   " ｜ TypeCard=" + TypeCard.ActualWidth + "x" + TypeCard.ActualHeight +
                                   " scale=" + TypeCardScale.ScaleX);
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }
        }

        /// <summary>
        /// 强行把按钮的模板动画清掉、恢复常态。
        ///
        /// 【为什么需要它】按钮的 hover/pressed 效果是靠 Trigger 的 Storyboard 实现的，
        /// 动画默认 HoldEnd —— 值会一直保持。而"面板显示 → 遮罩接走鼠标"这种切换里，
        /// Trigger 的退出动画并不保证执行（在 SolidWorks 宿主里实测就不执行），
        /// 于是按钮会永久停在放大 1.05、柔光 0.26 的按下状态。
        /// 直接 BeginAnimation(..., null) 把动画摘掉、再把值写成本地值，最可靠。
        /// </summary>
        /// <summary>
        /// 复位按钮视觉：立即一次防闪现，280ms 后再定一次。
        ///
        /// 【为什么必须延时】按钮的 hover/pressed 动画由 Trigger 驱动，默认 HoldEnd。
        /// 遮罩一出现，鼠标被接走，Trigger 的退出动画会在随后几十~几百毫秒内才跑完，
        /// 并且可能把值再写回去一次。只复位一次会被它覆盖（实测：复位成 0 后又被写回 0.16）。
        /// 280ms 覆盖最长的那条动画（0.22s），之后定音。
        /// </summary>
        private void ResetButtonVisualsSoon()
        {
            ResetAllButtonVisuals();

            DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
            t.Tick += delegate
            {
                t.Stop();
                ResetAllButtonVisuals();
            };
            t.Start();
        }

        /// <summary>
        /// 把本页所有按钮的模板动画清掉、恢复常态。
        /// 只在覆盖层打开/关闭时调用（一次几十个控件，开销可忽略）。
        /// </summary>
        private void ResetAllButtonVisuals()
        {
            foreach (Button b in FindAllButtons(this))
                ResetButtonVisual(b);
        }

        private static System.Collections.Generic.IEnumerable<Button> FindAllButtons(DependencyObject root)
        {
            if (root == null) yield break;

            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                Button b = c as Button;
                if (b != null) yield return b;

                foreach (Button inner in FindAllButtons(c))
                    yield return inner;
            }
        }

        private static void ResetButtonVisual(Button b)
        {
            if (b == null) return;

            try
            {
                // 【用"动画回位"而不是"清掉动画"】
                // 清掉动画（BeginAnimation(..., null)）虽然能把值立刻设回去，
                // 但它会把 Trigger 挂着的动画一起摘掉；万一以后 Trigger 不再重发，
                // hover 就再也不亮了。用一条新的短动画回位则不会破坏任何原有链条 ——
                // 之后 Trigger 再触发时，新启动的动画天然覆盖这一条。
                TimeSpan dur = TimeSpan.FromMilliseconds(120);

                ScaleTransform sc = b.Template.FindName("sc", b) as ScaleTransform;
                if (sc != null)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, dur));
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, dur));
                }

                Border glow = b.Template.FindName("glow", b) as Border;
                if (glow != null)
                    glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, dur));
            }
            catch { }
        }

        private void AnimateCardIn()
        {
            // 先给最终值：动画中途失败/不推进时，卡片也是正常大小，不会缩成看不见。
            TypeCardScale.ScaleX = 1;
            TypeCardScale.ScaleY = 1;

            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

            Timeline sx = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
            Timeline sy = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(sx, 90);
            Timeline.SetDesiredFrameRate(sy, 90);

            TypeCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, (DoubleAnimation)sx);
            TypeCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, (DoubleAnimation)sy);
        }

        private void TypeClose_Click(object sender, RoutedEventArgs e)
        {
            CloseTypePanel();
        }

        private void CloseTypePanel()
        {
            if (TypeLayer.Visibility != Visibility.Visible) return;

            // 【关闭必须是同步动作，不能挂在动画的 Completed 上】
            // 原来用淡出动画 + Completed 里设 Visibility，实测在宿主里 Animation 时钟
            // 一旦不推进，Completed 永不触发 —— 面板就一直"半开着"：遮罩还在、
            // 卡片已经淡走，用户看到的是一层擦不掉的灰，以为界面卡死。
            // 现在直接收起来：哪怕动画系统完全不可用，也一定关得掉。
            TypeLayer.BeginAnimation(UIElement.OpacityProperty, null);
            TypeLayer.Opacity = 1;                 // 复位，下次打开从满不透明开始
            TypeLayer.Visibility = Visibility.Collapsed;
            ResetAllButtonVisuals();
        }

        private void TypeLayer_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 点遮罩空白处关闭；点卡片内部不关（卡片自己会吃掉这个事件）
            if (ReferenceEquals(e.OriginalSource, TypeLayer)) CloseTypePanel();
        }

        private void TypeLayer_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseTypePanel();
                e.Handled = true;
            }
        }

        private void TypeAdd_Click(object sender, RoutedEventArgs e)
        {
            AddFromBox();
        }

        private void NewTypeBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                AddFromBox();
                e.Handled = true;
            }
        }

        private void AddFromBox()
        {
            string name = NewTypeBox.Text;
            if (string.IsNullOrEmpty(name) || name.Trim().Length == 0) return;

            if (_vm.AddType(name)) NewTypeBox.Text = "";
            NewTypeBox.Focus();
        }

        private void TypeRemove_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            TypeChoiceVm choice = (btn == null ? null : btn.Tag) as TypeChoiceVm;
            if (choice == null || _vm == null) return;

            _vm.RemoveType(choice.Name);
        }

        private void TypeAddIllegal_Click(object sender, RoutedEventArgs e)
        {
            if (_vm == null) return;
            _vm.AddAllIllegalTypes();
        }

        private void TypeReset_Click(object sender, RoutedEventArgs e)
        {
            if (_vm == null) return;
            _vm.ResetTypes();
        }

        #endregion

        #region 检查前：选配置

        // ---- 同步模态的两个小钩子 ----
        // 扫描/生成都在 UI 线程上同步跑，没法 await。做法跟旧 WinForms 的
        // ShowDialog 一样：推一个 DispatcherFrame，界面照常响应，等用户点完再往下走。
        private DispatcherFrame _modalFrame;
        private string _configChoice;
        private bool _supGo;

        /// <summary>
        /// 让用户选"这次检查哪个配置"。返回 null 表示取消。
        /// 由 ViewModel 在清空清单之前调用，所以取消不会把已有结果弄丢。
        /// </summary>
        private string PickConfiguration(string[] names, string active)
        {
            if (names == null || names.Length == 0) return active;

            ConfigList.ItemsSource = names;

            string pick = null;
            foreach (string n in names)
            {
                if (string.Equals(n, active, StringComparison.OrdinalIgnoreCase)) { pick = n; break; }
            }
            if (pick == null) pick = names[0];

            ConfigList.SelectedItem = pick;
            ConfigCurrentText.Text = string.IsNullOrEmpty(active)
                ? "共 " + names.Length + " 个配置"
                : "当前激活：" + active + " · 共 " + names.Length + " 个";

            _configChoice = null;
            ShowLayer(ConfigLayer, ConfigCardScale);
            ConfigList.Focus();

            WaitForModal();

            HideLayer(ConfigLayer);
            return _configChoice;
        }

        private void ConfigPick_Click(object sender, RoutedEventArgs e)
        {
            ConfirmConfigChoice();
        }

        private void ConfigList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ConfirmConfigChoice();
        }

        private void ConfirmConfigChoice()
        {
            string sel = ConfigList.SelectedItem as string;
            if (string.IsNullOrEmpty(sel)) return;

            _configChoice = sel;
            CloseModal();
        }

        private void ConfigCancel_Click(object sender, RoutedEventArgs e)
        {
            _configChoice = null;
            CloseModal();
        }

        private void ConfigLayer_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                _configChoice = null;
                CloseModal();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ConfirmConfigChoice();
                e.Handled = true;
            }
        }

        #endregion

        #region 生成前：压缩/隐藏件确认

        /// <summary>
        /// 返回 true = 无视被压缩/隐藏的零件，照旧生成。
        /// </summary>
        private bool ConfirmSuppressedBeforeGenerate(int suppressed, int hidden, string scope)
        {
            SupDetailText.Text = "压缩 " + suppressed + " 个、隐藏 " + hidden + " 个" + scope + "。";

            _supGo = false;
            ShowLayer(SupLayer, SupCardScale);

            WaitForModal();

            HideLayer(SupLayer);
            return _supGo;
        }

        private void SupGo_Click(object sender, RoutedEventArgs e)
        {
            _supGo = true;
            CloseModal();
        }

        private void SupStop_Click(object sender, RoutedEventArgs e)
        {
            _supGo = false;
            CloseModal();
        }

        private void SupLayer_KeyDown(object sender, KeyEventArgs e)
        {
            // Esc = 什么都不做（等同"先去处理"），这是这一类"劝退式提示"的安全默认
            if (e.Key == Key.Escape)
            {
                _supGo = false;
                CloseModal();
                e.Handled = true;
            }
        }

        #endregion

        #region 同步模态的两个小工具

        private void ShowLayer(Grid layer, ScaleTransform scale)
        {
            // 覆盖层一出，鼠标就被遮罩接走。点它的那个按钮（开始检查 / 重新检查 / 零件类型…）
            // 会永久停在"按下"的视觉上（实机反馈：关掉面板后按钮一直没恢复）。
            //
            // 【为什么要复位两次】Trigger 的退出动画是在遮罩出现之后才触发的，
            // 只复位一次会被那些动画重新写一遍值（实测：复位成 0，随后又被写回 0.16）。
            // 所以立即复位一次防闪现，再在消息队列排空后强制复位一次定音。
            ResetButtonVisualsSoon();

            layer.Visibility = Visibility.Visible;
            layer.Opacity = 0;

            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(fade, 90);
            layer.BeginAnimation(UIElement.OpacityProperty, fade);

            if (scale != null)
            {
                scale.ScaleX = 0.94;
                scale.ScaleY = 0.94;

                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
                Timeline sx = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                Timeline sy = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                Timeline.SetDesiredFrameRate(sx, 90);
                Timeline.SetDesiredFrameRate(sy, 90);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, (DoubleAnimation)sx);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, (DoubleAnimation)sy);
            }
        }

        /// <summary>卡住当前这行代码，让界面继续跑，直到 CloseModal。</summary>
        private void WaitForModal()
        {
            _modalFrame = new DispatcherFrame();
            Dispatcher.PushFrame(_modalFrame);
            _modalFrame = null;
        }

        private void CloseModal()
        {
            if (_modalFrame != null) _modalFrame.Continue = false;
        }

        private void HideLayer(Grid layer)
        {
            // 不做关闭动画：这里要立刻继续扫描/生成，慢慢淡出只会挡住后面的界面更新
            layer.BeginAnimation(UIElement.OpacityProperty, null);
            layer.Opacity = 1;
            layer.Visibility = Visibility.Collapsed;
        }


        #endregion

        #region 卡片收起（⑩）

        private bool _docCollapsed;

        /// <summary>
        /// 收起「当前对象」：把图标和路径淡出、高度收掉，只留文件 + 类型一行。
        /// 扫描完以后这个卡片的信息价值很低（用户知道自己开着哪个装配体），
        /// 收起它能把 40 多像素让给零件列表。
        /// </summary>
        private void DocToggle_Click(object sender, RoutedEventArgs e)
        {
            _docCollapsed = !_docCollapsed;

            double dur = 160;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            if (_docCollapsed)
            {
                FadeOut(DocPathText, dur, ease, true);
                FadeOut(DocIcon, dur, ease, true);
                Rotate(DocChevron, -90);
            }
            else
            {
                DocPathText.Visibility = Visibility.Visible;
                DocIcon.Visibility = Visibility.Visible;
                FadeIn(DocPathText, dur, ease);
                FadeIn(DocIcon, dur, ease);
                Rotate(DocChevron, 0);
            }
        }

        private static void FadeOut(UIElement el, double ms, IEasingFunction ease, bool collapse)
        {
            if (el == null) return;
            DoubleAnimation a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };

            if (collapse)
            {
                // 动画结束再折叠最干净，但不能**只**靠它：
                // 宿主里动画时钟不推进时 Completed 不触发，元素会永远留在半透明状态。
                // 所以再挂一个定时器兜底，到点无论如何都折叠（幂等，重复设无害）。
                a.Completed += delegate { el.Visibility = Visibility.Collapsed; };

                try
                {
                    var guard = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(ms + 120)
                    };
                    guard.Tick += delegate
                    {
                        guard.Stop();
                        el.Visibility = Visibility.Collapsed;
                    };
                    guard.Start();
                }
                catch { }
            }

            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        private static void FadeIn(UIElement el, double ms, IEasingFunction ease)
        {
            if (el == null) return;
            el.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        }

        private static void Rotate(UIElement el, double angle)
        {
            FrameworkElement fe = el as FrameworkElement;
            if (fe == null) return;

            RotateTransform rt = fe.RenderTransform as RotateTransform;
            if (rt == null)
            {
                rt = new RotateTransform(0);
                fe.RenderTransform = rt;
            }

            rt.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(angle, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        #endregion

        #region 命令面板（⑧）

        /// <summary>
        /// 页面向命令面板"交底"：这一页能做什么。
        /// 只放真正有意义的动作，不放"点一下等于没点"的项。
        /// </summary>
        public System.Collections.Generic.IEnumerable<PaletteEntry> GetPalette()
        {
            yield return new PaletteEntry("开始检查 / 重新检查", "扫描当前装配体，读取每个零件的零件类型", delegate
            {
                if (_vm.RescanCommand.CanExecute(null)) _vm.RescanCommand.Execute(null);
                else if (_vm.PrimaryCommand.CanExecute(null)) _vm.PrimaryCommand.Execute(null);
            });

            yield return new PaletteEntry("执行主操作", "按当前阶段自动决定：检查 → 写入 → 生成配置", delegate
            {
                if (_vm.PrimaryCommand.CanExecute(null)) _vm.PrimaryCommand.Execute(null);
            });

            yield return new PaletteEntry("零件类型清单", "增删合法类型、设置哪些类型生成配置", delegate { OpenTypePanel(); });

            yield return new PaletteEntry("刷新当前文档", "重新读取 SolidWorks 当前激活的文档", delegate
            {
                if (_vm.RefreshDocCommand.CanExecute(null)) _vm.RefreshDocCommand.Execute(null);
            });

            yield return new PaletteEntry("使用说明", "这一步该按什么顺序点", delegate { if (_vm.HelpCommand.CanExecute(null)) _vm.HelpCommand.Execute(null); });

            yield return new PaletteEntry("收起 / 展开当前对象", "扫描完成后可以腾出更多列表空间", delegate { DocToggle_Click(null, null); });
        }

        #endregion
    }
}