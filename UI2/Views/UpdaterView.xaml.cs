using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Core;
using ConvenientToolbox.UI.Dialogs;
using ConvenientToolbox.UI2.ViewModels;
using ConvenientToolbox.UI2.Controls;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 插件更新页（WPF 版）。
    ///
    /// 检查复用 Core\UpdateChecker；「立即更新」交给既有的更新窗口
    /// （下载 → 确认 → 关 SolidWorks → 替换文件 → 重新打开）。
    /// 那个窗口是整条链路上唯一会动 DLL 文件的地方，暂时不重画 ——
    /// 换外观的收益远小于"替换失败导致插件装不回去"的风险。
    /// </summary>
    public partial class UpdaterView : UserControl, IPaletteSource
    {
        private UpdaterViewModel _vm;

        public UpdaterView() : this(null) { }

        public UpdaterView(IToolboxHost host)
        {
            InitializeComponent();

            _vm = new UpdaterViewModel(host);
            DataContext = _vm;

            // 后台线程把结果交回界面时要用它（SolidWorks 里没有 Application.Current）
            _vm.UiDispatcher = Dispatcher;

            _vm.RunUpdateDialog = ShowUpdateDialog;
            _vm.UninstallDialog = ConfirmAndUninstall;
        }

        public UpdaterViewModel ViewModel { get { return _vm; } }

        public void AttachHost(IToolboxHost host)
        {
            _vmHost = host;
        }

        public void RefreshDocument()
        {
            // 更新页跟当前文档无关，切回来什么也不用刷
        }

        private IToolboxHost _vmHost;

        private void ShowUpdateDialog(UpdateInfo info)
        {
            Window w = Window.GetWindow(this);
            System.Windows.Forms.IWin32Window owner = null;

            if (w != null)
            {
                IntPtr h = new WindowInteropHelper(w).Handle;
                if (h != IntPtr.Zero) owner = (System.Windows.Forms.IWin32Window)new Win32Owner(h);
            }

            ISldWorksHolder holder = new ISldWorksHolder(_vmHost);
            UpdateForm.ShowAndRun(owner, info, holder.App);
        }

        /// <summary>
        /// 卸载：确认 → 启动带界面的执行器 → 关闭 SolidWorks。
        ///
        /// 顺序不能反：执行器要先起来，它才会去等 SolidWorks 退出；
        /// 如果先关 SolidWorks，插件已经没了，没人再启动执行器。
        /// </summary>
        private void ConfirmAndUninstall()
        {
            string dir = UpdaterViewModel.InstallDirectory();

            if (string.IsNullOrEmpty(dir))
            {
                _vm.SetStatusForDialog("找不到插件安装目录，无法卸载。", true);
                return;
            }

            string runner = System.IO.Path.Combine(dir, "UpdateRunner.exe");

            if (!System.IO.File.Exists(runner))

            {

                _vm.SetStatusForDialog(

                    "这个安装目录里没有卸载执行器（UpdateRunner.exe）。\n\n"

                    + "请用发布包里的「卸载插件.exe」，或者手动运行「卸载插件.bat」。", true);

                return;

            }



            bool go = ConvenientToolbox.UI.Dialogs.MessageForm.ShowChoice(

                Owner(),

                "卸载 convenient工具箱",

                "要从 SolidWorks 里移除这个插件吗？\n\n"

                + "· 会取消插件在 Windows 里的注册，并清掉 SolidWorks 的登记项；\n"

                + "· 不会删除任何文件，以后想用再运行「注册插件」即可；\n"

                + "· 卸载前会关闭 SolidWorks（不保存任何文件，请先自己存好）。\n\n"

                + "继续吗？",

                "卸载", "取消");



            if (!go) return;

            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = runner;
                psi.WorkingDirectory = dir;
                psi.Arguments = "--uninstall --target " + Quote(dir);
                psi.UseShellExecute = true;
                psi.Verb = "runas";                 // 需要管理员权限
                psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Normal;

                System.Diagnostics.Process.Start(psi);

                AddinLog.Write("已启动卸载执行器：" + runner);
            }
            catch (System.ComponentModel.Win32Exception we)
            {
                if (we.NativeErrorCode == 1223)
                {
                    _vm.SetStatusForDialog("你取消了权限请求，卸载没有开始。", true);
                    return;
                }

                _vm.SetStatusForDialog("启动卸载程序失败：" + we.Message, true);
                return;
            }
            catch (Exception ex)
            {
                AddinLog.Write("启动卸载执行器异常：" + ex.Message);
                _vm.SetStatusForDialog("启动卸载程序失败：" + ex.Message, true);
                return;
            }

            // 执行器已经起来了，现在关 SolidWorks（不保存）
            try
            {
                if (_vmHost != null && _vmHost.SwApp != null)
                {
                    _vmHost.SwApp.ExitApp();
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("卸载时关闭 SolidWorks 失败：" + ex.Message);
            }
        }

        /// <summary>当前 WPF 窗口的 HWND，包成 WinForms 认的 owner（对话框才会居中在窗口上）</summary>
        private System.Windows.Forms.IWin32Window Owner()
        {
            Window w = Window.GetWindow(this);
            if (w == null) return null;

            IntPtr h = new WindowInteropHelper(w).Handle;
            return h == IntPtr.Zero ? null : (System.Windows.Forms.IWin32Window)new Win32Owner(h);
        }

        private static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.TrimEnd('\\') + "\"";
        }

        private sealed class Win32Owner : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _handle;
            public Win32Owner(IntPtr handle) { _handle = handle; }
            public IntPtr Handle { get { return _handle; } }
        }

        /// <summary>只为把 ISldWorks 安全取出来（宿主可能为 null）</summary>
        private sealed class ISldWorksHolder
        {
            private readonly IToolboxHost _host;
            public ISldWorksHolder(IToolboxHost host) { _host = host; }

            public SolidWorks.Interop.sldworks.ISldWorks App
            {
                get
                {
                    try { return _host == null ? null : _host.SwApp; }
                    catch { return null; }
                }
            }
        }

        /// <summary>页面向命令面板交底（Ctrl+K 里能看到这些动作）</summary>
        public System.Collections.Generic.IEnumerable<PaletteEntry> GetPalette()
        {
            yield return new PaletteEntry("检查更新", "去 GitHub 看有没有新版本", delegate
            {
                if (_vm.CheckCommand.CanExecute(null)) _vm.CheckCommand.Execute(null);
            });

            yield return new PaletteEntry("立即更新", "下载并安装新版本（会重启 SolidWorks）", delegate
            {
                if (_vm.UpdateCommand.CanExecute(null)) _vm.UpdateCommand.Execute(null);
            });

            yield return new PaletteEntry("打开发布页", "在浏览器里查看所有版本", delegate
            {
                if (_vm.OpenReleasesCommand.CanExecute(null)) _vm.OpenReleasesCommand.Execute(null);
            });

            yield return new PaletteEntry("卸载插件", "从 SolidWorks 里移除本插件", delegate
            {
                if (_vm.UninstallCommand.CanExecute(null)) _vm.UninstallCommand.Execute(null);
            });
        }
    }
}