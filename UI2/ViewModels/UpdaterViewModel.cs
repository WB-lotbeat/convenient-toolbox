using System;
using System.Text;
using System.Threading;
using System.Windows;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Core;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 「插件更新」页的数据与流程（WPF 版）。
    ///
    /// 检查逻辑完全复用 Core\UpdateChecker（网络请求在后台线程、超时 8 秒、失败只记日志），
    /// 下载与替换复用 Core\UpdateInstaller（由既有的更新窗口驱动）。
    /// 这里只管：什么时候查、查完界面怎么变、按钮什么时候能点。
    ///
    /// 【为什么不自己发网络请求】UpdateChecker 里已经踩平了这些：GitHub 字段可能缺失、
    /// 说明里带 HTML 实体、版本号解析失败不能当成"有新版本"。重写一遍没有意义。
    /// </summary>
    public sealed class UpdaterViewModel : ObservableObject
    {
        private readonly IToolboxHost _host;

        private bool _busy;
        private UpdateInfo _info;

        public UpdaterViewModel(IToolboxHost host)
        {
            _host = host;

            CheckCommand = new RelayCommand(CheckNow, delegate { return !_busy; });
            UpdateCommand = new RelayCommand(RunUpdate, delegate { return !_busy && _info != null && _info.HasUpdate; });
            OpenReleasesCommand = new RelayCommand(OpenReleases);
            HelpCommand = new RelayCommand(ShowHelp);
            UninstallCommand = new RelayCommand(RunUninstall, delegate { return !_busy; });

            CurrentVersion = AppVersion.Display;
        }

        #region 页面/宿主对接

        public void AttachHost(IToolboxHost host)
        {
            // 更新流程要"关掉 SolidWorks 再替换 DLL"，宿主可以后补，这里只在用到时取
        }

        public void RefreshDocInfo() { }

        /// <summary>更新执行窗（会下载、确认、关 SW、替换文件）。由 View 注入。</summary>
        public Action<UpdateInfo> RunUpdateDialog;

        #endregion

        #region 命令

        public RelayCommand CheckCommand { get; private set; }
        public RelayCommand UpdateCommand { get; private set; }
        public RelayCommand OpenReleasesCommand { get; private set; }
        public RelayCommand HelpCommand { get; private set; }
        public RelayCommand UninstallCommand { get; private set; }

        #endregion

        #region 版本

        private string _currentVersion = "";

        public string CurrentVersion { get { return _currentVersion; } private set { Set(ref _currentVersion, value); } }

        private string _latestVersion = "—";

        public string LatestVersion { get { return _latestVersion; } private set { Set(ref _latestVersion, value); } }

        private string _stateText = "未检查";

        public string StateText { get { return _stateText; } private set { Set(ref _stateText, value); } }

        private string _stateKind = "normal";

        /// <summary>ok = 有新版本（绿），warn = 检查失败（橙），normal = 普通</summary>
        public string StateKind { get { return _stateKind; } private set { Set(ref _stateKind, value); } }

        public bool IsOk { get { return _stateKind == "ok"; } }
        public bool IsWarn { get { return _stateKind == "warn"; } }

        private string _notes = "";

        public string Notes { get { return _notes; } private set { Set(ref _notes, value); } }

        public bool HasNotes { get { return !string.IsNullOrEmpty(_notes); } }

        public bool HasUpdate { get { return _info != null && _info.HasUpdate; } }

        public string UpdateText
        {
            get
            {
                if (_info == null || !_info.HasUpdate) return "立即更新";
                return "立即更新到 " + _info.VersionText;
            }
        }

        public string UpdateTip
        {
            get
            {
                if (_info == null) return "先检查一次。";
                if (!_info.HasUpdate) return "当前已经是最新版本。";
                return "从 " + AppVersion.Display + " 更新到 " + _info.VersionText +
                       "。\n程序不会保存任何文件，会直接关闭 SolidWorks —— 请先自己存好。";
            }
        }

        #endregion

        #region 状态

        public bool Busy
        {
            get { return _busy; }
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise("CheckText");
                CheckCommand.Refresh();
                UpdateCommand.Refresh();
                Raise("UpdateText");
            }
        }

        public string CheckText { get { return _busy ? "正在检查…" : "检查更新"; } }

        private string _statusText = "准备就绪。点「检查更新」去 GitHub 看有没有新版本。";

        public string StatusText { get { return _statusText; } private set { Set(ref _statusText, value); } }

        private bool _statusError;

        public bool StatusIsError { get { return _statusError; } private set { Set(ref _statusError, value); } }

        /// <summary>给 View 里"操作没开始就失败"的场景用（比如找不到卸载执行器）</summary>
        public void SetStatusForDialog(string text, bool error)
        {
            Status(text, error);
        }

        private void Status(string text, bool error)
        {
            StatusText = text;
            StatusIsError = error;
        }

        #endregion

        #region 流程

        public void CheckNow()
        {
            if (_busy) return;

            Busy = true;
            StateText = "检查中";
            StateKind = "normal";
            Status("正在连接 GitHub，最多等 8 秒…", false);

            // 网络请求必须在后台线程：UpdateChecker 内部有 8 秒超时，
            // 但哪怕是 1 秒，也不能让 SolidWorks 的界面卡住。
            Thread t = new Thread(delegate ()
            {
                string err;
                UpdateInfo info = UpdateChecker.Fetch(out err);
                Post(delegate { OnChecked(info, err); });
            });

            t.IsBackground = true;
            t.Name = "ConvenientToolbox-CheckUpdateUi2";
            t.Start();
        }

        private void OnChecked(UpdateInfo info, string error)
        {
            Busy = false;

            if (info == null)
            {
                StateText = "检查失败";
                StateKind = "warn";
                Status("检查失败：" + error + "　（不影响插件其它功能，可以稍后再试）", true);
                return;
            }

            _info = info;

            LatestVersion = info.VersionText;
            Notes = CleanNotes(info.Notes);
            Raise("HasNotes");
            Raise("UpdateText");
            Raise("UpdateTip");
            Raise("HasUpdate");
            UpdateCommand.Refresh();

            if (info.HasUpdate)
            {
                StateText = "有新版本";
                StateKind = "ok";
                Status("发现新版本 " + info.VersionText + "（本地 " + AppVersion.Display +
                       "）。看完下面的说明，点右边的「立即更新」开始。", false);
            }
            else
            {
                StateText = "已是最新";
                StateKind = "normal";
                Status("已经是最新版本（本地 " + AppVersion.Display + "，GitHub 上 " + info.VersionText + "）。", false);
            }
        }

        public void RunUpdate()
        {
            if (_info == null)
            {
                Status("还没检查过。先点「检查更新」。", true);
                return;
            }

            if (!_info.HasUpdate)
            {
                Status("当前已经是最新版本（本地 " + AppVersion.Display + "，GitHub 上 " +
                       _info.VersionText + "），没有可更新的内容。", false);
                return;
            }

            if (RunUpdateDialog == null)
            {
                Status("更新窗口没有接上（内部错误），请把日志发给开发者。", true);
                return;
            }

            try { RunUpdateDialog(_info); }
            catch (Exception ex)
            {
                AddinLog.Write("插件更新 · 打开更新窗失败：" + ex.GetType().Name + " - " + ex.Message);
                Status("打开更新窗口失败：" + ex.Message, true);
            }
        }

        /// <summary>
        /// 「卸载插件」——由 View 弹确认框并启动卸载执行器。
        ///
        /// 【为什么不在插件里直接反注册】插件 DLL 正被 SolidWorks 占用，
        /// RegAsm /u 在文件被锁的情况下常常失败。所以走跟更新同一条路：
        /// 先启动独立执行器，再关掉 SolidWorks，由它在 SW 退出之后完成反注册。
        /// </summary>
        public void RunUninstall()
        {
            if (_busy) return;

            if (UninstallDialog == null)
            {
                Status("卸载入口没有接上（内部错误），请把日志发给开发者。", true);
                return;
            }

            try { UninstallDialog(); }
            catch (Exception ex)
            {
                AddinLog.Write("插件更新 · 启动卸载失败：" + ex.GetType().Name + " - " + ex.Message);
                Status("启动卸载失败：" + ex.Message, true);
            }
        }

        /// <summary>由 View 实现：确认 → 启动执行器 → 关闭 SolidWorks</summary>
        public Action UninstallDialog;

        /// <summary>插件安装目录（DLL 所在目录），卸载时传给执行器</summary>
        public static string InstallDirectory()
        {
            try
            {
                return System.IO.Path.GetDirectoryName(typeof(UpdaterViewModel).Assembly.Location) ?? "";
            }
            catch { return ""; }
        }

        private void OpenReleases()
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = UpdateChecker.ReleasesUrl;
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex)
            {
                Status("打开发布页失败：" + ex.Message, true);
            }
        }

        private void ShowHelp()
        {
            MessageBox.Show(
                "1. 点「检查更新」：读 GitHub 上最新正式版的版本号（最多等 8 秒）；\n" +
                "2. 有新版本时，右下的按钮会亮起来，下面能看到这个版本改了什么；\n" +
                "3. 点「立即更新」：下载安装包 → 关闭 SolidWorks → 替换插件文件 → 重新打开。\n\n" +
                "注意：更新过程不会保存你的文档，请先自己存好。\n" +
                "插件启动时也会静默检查一次，但只在有新版本时才提示。",
                "插件更新 · 使用说明");
        }

        /// <summary>
        /// GitHub release 正文里可能带形如 &amp;#8203; 的 HTML 字符引用（写说明时用零宽空格撑空行）。
        /// 网页上会被渲染掉，API 返回的却是原文 —— 不还原就是满屏 `&amp;#8203;`。
        /// </summary>
        private static string CleanNotes(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            string t = s
                .Replace("&#8203;", "")
                .Replace("&#8202;", "")
                .Replace("&nbsp;", " ")
                .Replace("&#160;", " ")
                .Replace("&lt;", "<")
                .Replace("&gt;", ">")
                .Replace("&quot;", "\"")
                .Replace("&amp;", "&");   // 放最后：上面的实体本身可能被转义过

            t = t.Replace("\r\n", "\n");

            // GitHub Release 的正文是 Markdown 原文。WPF 这里只用一个 TextBlock 显示，
            // 不处理的话用户会看到一排 "##"、反引号、双星号 —— 看着像程序出错。
            // 这里做"去符号"而不是"完整渲染"：标题保留文字、去掉标记，
            // 因为这块只是让用户扫一眼"这个版本改了什么"，不是文档排版。
            StringBuilder sb = new StringBuilder();

            foreach (string raw in t.Split('\n'))
            {
                string line = raw;

                // 代码块围栏：整行删掉（里面的内容原样保留）
                if (line.Trim().StartsWith("```")) continue;

                int h = 0;
                while (h < line.Length && line[h] == '#') h++;
                if (h > 0 && h <= 6) line = line.Substring(h).TrimStart();

                line = line.Replace("**", "").Replace("`", "");

                if (line.TrimStart().StartsWith(">")) line = line.TrimStart().Substring(1).TrimStart();

                sb.Append(line).Append("\n");
            }

            string collapsed = sb.ToString();
            while (collapsed.Contains("\n\n\n")) collapsed = collapsed.Replace("\n\n\n", "\n\n");

            return collapsed.Trim();
        }

        /// <summary>
        /// 界面线程的 Dispatcher（由 View 注入）。
        ///
        /// 【为什么不能只靠 Application.Current】
        /// 插件是装在 SolidWorks 进程里的 —— 那儿根本没有 WPF 的 Application 实例，
        /// Application.Current 是 null。原来拿不到就"直接在当前线程执行"，
        /// 于是后台线程去改绑定属性，WPF 抛跨线程异常又被吞掉，
        /// 界面永远停在「检查中」，日志里也看不出问题。这个坑只有真机才会踩到。
        /// </summary>
        public System.Windows.Threading.Dispatcher UiDispatcher;

        private void Post(Action action)
        {
            try
            {
                System.Windows.Threading.Dispatcher d = UiDispatcher;

                if (d == null && System.Windows.Application.Current != null)
                {
                    d = System.Windows.Application.Current.Dispatcher;
                }

                if (d == null) { action(); return; }

                if (d.CheckAccess()) action();
                else d.BeginInvoke(action);
            }
            catch (Exception ex)
            {
                AddinLog.Write("插件更新 · 回传界面失败：" + ex.GetType().Name + " - " + ex.Message);
            }
        }

        #endregion
    }
}