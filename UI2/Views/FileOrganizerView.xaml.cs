using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI.Dialogs;
using ConvenientToolbox.UI2.ViewModels;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.UI2.Controls;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 文件整理页（WPF 版）。
    ///
    /// 页面本身只做三件事：建 ViewModel、把"要弹窗"的三个点接到现有 WinForms 对话框上、
    /// 把宿主转给 ViewModel。业务逻辑全在 Tabs/FileOrganizer 里原样复用。
    ///
    /// 【为什么弹窗先沿用 WinForms 的】
    /// 检查结果窗里有一套"就地补零件类型 + 保存虚拟件/Toolbox 件"的交互，
    /// 直接在 WPF 里重画一遍风险不小（补类型会写零件属性）。
    /// 先把新页面跑通，弹窗留到后面单独替换 —— 它们不在这条主链路上卡人。
    /// </summary>
    public partial class FileOrganizerView : UserControl, IPaletteSource
    {
        private FileOrganizerViewModel _vm;

        public FileOrganizerView() : this(null) { }

        public FileOrganizerView(IToolboxHost host)
        {
            InitializeComponent();

            _vm = new FileOrganizerViewModel(host);
            DataContext = _vm;

            _vm.CheckResultPopup = ShowCheckResult;
            _vm.RunConfirm = ConfirmRun;
            _vm.ExternalizeConfirm = ConfirmExternalize;
        }

        public FileOrganizerViewModel ViewModel { get { return _vm; } }

        public void AttachHost(IToolboxHost host)
        {
            if (_vm != null) _vm.AttachHost(host);
        }

        public void RefreshDocument()
        {
            if (_vm != null) _vm.RefreshDocInfo();
        }

        /// <summary>
        /// 把 WinForms 对话框的 owner 绑到当前 WPF 窗口的 HWND 上。
        /// 不这么做的话，对话框会以"屏幕居中"出现，还可能跑到 SolidWorks 后面去。
        /// </summary>
        private System.Windows.Forms.IWin32Window Owner()
        {
            Window w = Window.GetWindow(this);
            if (w == null) return null;

            IntPtr h = new WindowInteropHelper(w).Handle;
            return h == IntPtr.Zero ? null : (System.Windows.Forms.IWin32Window)new Win32Owner(h);
        }

        private sealed class Win32Owner : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _handle;
            public Win32Owner(IntPtr handle) { _handle = handle; }
            public IntPtr Handle { get { return _handle; } }
        }

        /// <summary>返回值：0 = 关闭，1 = 继续生成计划，2 = 去保存虚拟件/Toolbox 件</summary>
        private int ShowCheckResult(FileOrgScanResult result)
        {
            FileCheckAction action = FileCheckForm.ShowResult(Owner(), _vm.HostForDialogs, result);

            if (action == FileCheckAction.Continue) return 1;
            if (action == FileCheckAction.SaveExternal) return 2;
            return 0;
        }

        private bool ConfirmRun(FileOrgPlan plan)
        {
            return FileOrgRunForm.Confirm(Owner(), plan);
        }

        private bool ConfirmExternalize(int virt, int tbox)
        {
            string msg =
                "将要执行：\r\n\r\n" +
                "· 虚拟件 " + virt + " 个 → 另存到各自父装配体所在目录，变成正常的外部文件\r\n" +
                "· Toolbox 件 " + tbox + " 个 → 复制一份到父装配体目录，并把装配体引用改成这份副本\r\n\r\n" +
                "需要注意：\r\n" +
                "1. 会先把有改动的文档（含零件）保存一遍。Toolbox 那一步要关闭总装、改完引用再自动重新打开，\r\n" +
                "   大装配体可能要等一会儿，屏幕上会出现窗口一闪。\r\n" +
                "2. 改成副本之后，这些标准件不再随 Toolbox 库更新。\r\n" +
                "3. 目标目录已有同名文件时不覆盖，会跳过并写进明细。\r\n" +
                "4. 完成后会自动重新检查一次。\r\n\r\n" +
                "继续吗？";

            return MessageForm.ShowChoice(Owner(), "保存虚拟件 / Toolbox 件", msg, "开始保存", "取消");
        }

        /// <summary>页面向命令面板交底（Ctrl+K 里能看到这些动作）</summary>
        public System.Collections.Generic.IEnumerable<PaletteEntry> GetPalette()
        {
            yield return new PaletteEntry("检查总装文件", "扫描装配体，列出每一份文件的归属", delegate
            {
                if (_vm.PrimaryCommand.CanExecute(null)) _vm.PrimaryCommand.Execute(null);
            });

            yield return new PaletteEntry("重新检查", "丢到当前结果重新扫一次", delegate
            {
                if (_vm.RescanCommand.CanExecute(null)) _vm.RescanCommand.Execute(null);
            });

            yield return new PaletteEntry("打开目标文件夹", "在资源管理器里打开整理后的目录", delegate
            {
                if (_vm.OpenTargetCommand.CanExecute(null)) _vm.OpenTargetCommand.Execute(null);
            });

            yield return new PaletteEntry("刷新当前文档", "重新读取 SolidWorks 当前激活的文档", delegate
            {
                if (_vm.RefreshDocCommand.CanExecute(null)) _vm.RefreshDocCommand.Execute(null);
            });

            yield return new PaletteEntry("使用说明", "整理顺序与注意事项", delegate
            {
                if (_vm.HelpCommand.CanExecute(null)) _vm.HelpCommand.Execute(null);
            });
        }
    }
}