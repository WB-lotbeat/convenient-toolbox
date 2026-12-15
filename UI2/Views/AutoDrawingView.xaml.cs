using System;
using System.Windows;
using System.Windows.Controls;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI2.ViewModels;
using ConvenientToolbox.UI2.Controls;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 自动出图页（WPF 版）。
    ///
    /// 业务完全复用 `PartAuditor`（扫描）与 `DrawingBuilder`（临时主视图）。
    /// 旧页面把结果全塞进一个文本框；这一版拆成"画像 / 结构 / 标注计划"三块，
    /// 完整文本仍然保留在「完整报告」里，需要细看时随时能翻。
    /// </summary>
    public partial class AutoDrawingView : UserControl, IPaletteSource
    {
        private AutoDrawingViewModel _vm;

        public AutoDrawingView() : this(null) { }

        public AutoDrawingView(IToolboxHost host)
        {
            InitializeComponent();

            _vm = new AutoDrawingViewModel(host);
            DataContext = _vm;

            _vm.ShowReportDialog = ShowReportWindow;
            _vm.PreviewResultDialog = ShowPreviewResult;
        }

        public AutoDrawingViewModel ViewModel { get { return _vm; } }

        public void AttachHost(IToolboxHost host)
        {
            if (_vm != null) _vm.AttachHost(host);
        }

        public void RefreshDocument()
        {
            if (_vm != null) _vm.RefreshDocInfo();
        }

        /// <summary>
        /// 完整报告：一个等宽字的只读文本框，比 MessageBox 更适合看长文本（能滚动、能复制）。
        /// </summary>
        private void ShowReportWindow(string text)
        {
            Window owner = Window.GetWindow(this);

            Window w = new Window();
            w.Owner = owner;
            w.Title = "自动出图 · 完整报告";
            w.Width = 760;
            w.Height = 620;
            w.WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner;

            if (owner != null)
            {
                w.Background = owner.Background;
            }

            TextBox box = new TextBox();
            box.Text = text ?? "";
            box.IsReadOnly = true;
            box.BorderThickness = new Thickness(0);
            box.Background = System.Windows.Media.Brushes.Transparent;
            box.Foreground = (System.Windows.Media.Brush)FindResourceOrFallback("Ink", System.Windows.Media.Brushes.Black);
            box.FontFamily = new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei");
            box.FontSize = 12;
            box.TextWrapping = TextWrapping.NoWrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.Padding = new Thickness(16);
            box.AcceptsReturn = true;

            w.Content = box;
            w.ShowDialog();
        }

        private object FindResourceOrFallback(string key, object fallback)
        {
            try
            {
                object v = TryFindResource(key);
                return v ?? fallback;
            }
            catch { return fallback; }
        }

        /// <summary>临时主视图的提示：用项目里的 MessageForm 保持弹窗风格一致</summary>
        private void ShowPreviewResult(string message, bool error)
        {
            Window owner = Window.GetWindow(this);

            System.Windows.Forms.IWin32Window win32 = null;
            if (owner != null)
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                if (h != IntPtr.Zero) win32 = new Win32Owner(h);
            }

            string title = error ? "自动出图 · 出错" : "自动出图 · 临时主视图";

            if (error)
            {
                System.Windows.Forms.MessageBox.Show(
                    win32, message, title,
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
                return;
            }

            ConvenientToolbox.UI.Dialogs.MessageForm.ShowInfo(win32, title, message);
        }

        private sealed class Win32Owner : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _handle;
            public Win32Owner(IntPtr handle) { _handle = handle; }
            public IntPtr Handle { get { return _handle; } }
        }

        /// <summary>页面向命令面板交底（Ctrl+K 里能看到这些动作）</summary>
        public System.Collections.Generic.IEnumerable<PaletteEntry> GetPalette()
        {
            yield return new PaletteEntry("扫描当前零件", "读取实体、特征树与参数", delegate
            {
                if (_vm.ScanCommand.CanExecute(null)) _vm.ScanCommand.Execute(null);
            });

            yield return new PaletteEntry("生成临时主视图", "按扫描结果建一张临时工程图看方向", delegate
            {
                if (_vm.PreviewCommand.CanExecute(null)) _vm.PreviewCommand.Execute(null);
            });

            yield return new PaletteEntry("完整报告", "查看逐条特征的扫描明细", delegate
            {
                if (_vm.ReportCommand.CanExecute(null)) _vm.ReportCommand.Execute(null);
            });
        }
    }
}