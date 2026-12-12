using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI2.ViewModels;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 配置整理页（WPF 版）。
    ///
    /// 这个文件只做"界面上的手艺活"：建 ViewModel、类型胶囊的菜单、类型清单覆盖层的动画。
    /// 业务算法在 Tabs/ConfigOrganizer 里原样复用，界面状态在 ViewModel 里 ——
    /// 改界面不用碰扫描/写入代码，改算法也不用碰界面。
    /// </summary>
    public partial class ConfigOrganizerView : UserControl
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

            TypeLayer.Visibility = Visibility.Visible;
            TypeLayer.Opacity = 0;

            // 动效：遮罩淡入 + 卡片从 0.92 弹到 1（BackEase 才有"弹出来"的手感）
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            TypeLayer.BeginAnimation(UIElement.OpacityProperty, fade);

            AnimateCardIn();

            NewTypeBox.Text = "";
            TypeLayer.Focus();
            NewTypeBox.Focus();
        }

        private void AnimateCardIn()
        {
            TypeCardScale.ScaleX = 0.92;
            TypeCardScale.ScaleY = 0.92;

            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

            Timeline sx = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
            Timeline sy = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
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

            // 关得快一点：关闭动画慢会让人觉得"卡住了"
            var fade = new DoubleAnimation(TypeLayer.Opacity, 0, TimeSpan.FromMilliseconds(120))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };

            fade.Completed += delegate
            {
                TypeLayer.Visibility = Visibility.Collapsed;
                TypeLayer.BeginAnimation(UIElement.OpacityProperty, null);
                TypeLayer.Opacity = 1;
            };

            TypeLayer.BeginAnimation(UIElement.OpacityProperty, fade);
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
    }
}