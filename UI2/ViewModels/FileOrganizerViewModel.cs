using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.Tabs.ConfigOrganizer;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 「文件整理」页的数据与流程（WPF 版）。
    ///
    /// 【和旧 WinForms 页的关系】
    /// 业务一行没重写：扫描/检查用 FileOrgScanner，计划用 FileOrgPlanner，
    /// 执行用 FileOrgExecutor，虚拟件与 Toolbox 件用 FileOrgExternalizer。
    /// 这里只负责"什么时候调、调完界面怎么变"。
    ///
    /// 【流程只有三步】检查 → 生成计划 → 开始执行。
    /// 目标目录恒等于总装所在目录、模式恒为移动整理（这两条是旧版反复简化后定下的结论，
    /// 见 FileOrganizerPage.GeneratePlan 的注释），所以界面上不再有选项要选。
    /// </summary>
    public sealed class FileOrganizerViewModel : ObservableObject
    {
        private const string FilterAll = "全部";
        private const string FilterTransfer = "待搬";
        private const string FilterConflict = "冲突";
        private const string FilterShared = "共享";
        private const string FilterUncategorized = "未分类";
        private const string FilterSkip = "跳过";

        private IToolboxHost _host;
        private readonly List<FileOrgRowVm> _allRows = new List<FileOrgRowVm>();

        private FileOrgScanResult _scan;
        private FileOrgPlan _plan;
        private FileOrgExecResult _lastRun;

        private bool _busy;
        private bool _cancelRequested;
        private double _progress;
        private string _filter = FilterAll;
        private string _lastResult = "";

        public FileOrganizerViewModel(IToolboxHost host)
        {
            _host = host;

            Rows = new ObservableCollection<FileOrgRowVm>();

            PrimaryCommand = new RelayCommand((Action)RunPrimary, (Func<bool>)delegate { return !_busy; });
            RescanCommand = new RelayCommand((Action)delegate { Check(); }, (Func<bool>)delegate { return _scan != null && !_busy; });
            StopCommand = new RelayCommand((Action)RequestStop, (Func<bool>)delegate { return _busy; });
            FilterCommand = new RelayCommand(SetFilter, (Func<object, bool>)null);
            RefreshDocCommand = new RelayCommand(ReadDocumentInfo);
            OpenTargetCommand = new RelayCommand(OpenTarget);
            HelpCommand = new RelayCommand(ShowHelp);

            ReadDocumentInfo();
        }

        #region 页面/宿主对接

        /// <summary>
        /// 检查结果弹窗（列出问题、可以就地补零件类型）。
        /// 返回值沿用旧约定：0 = 关闭，1 = 继续生成计划，2 = 去保存虚拟件/Toolbox 件。
        /// 由 View 注入 —— ViewModel 不直接 new WinForms 窗体。
        /// </summary>
        public Func<FileOrgScanResult, int> CheckResultPopup;

        /// <summary>执行前的确认框（说清代价）。返回 true 才真的动文件。</summary>
        public Func<FileOrgPlan, bool> RunConfirm;

        /// <summary>给弹窗层用（检查结果窗要自己调 SolidWorks）</summary>
        public IToolboxHost HostForDialogs { get { return _host; } }

        public void AttachHost(IToolboxHost host)
        {
            if (host == null) return;
            _host = host;
            ReadDocumentInfo();
        }

        public void RefreshDocInfo()
        {
            ReadDocumentInfo();
        }

        #endregion

        #region 命令

        public RelayCommand PrimaryCommand { get; private set; }
        public RelayCommand RescanCommand { get; private set; }
        public RelayCommand StopCommand { get; private set; }
        public RelayCommand FilterCommand { get; private set; }
        public RelayCommand RefreshDocCommand { get; private set; }
        public RelayCommand OpenTargetCommand { get; private set; }
        public RelayCommand HelpCommand { get; private set; }

        #endregion

        #region 文档

        private string _docTitle = "没有打开的文档";
        private string _docPath = "请先在 SolidWorks 里打开一个装配体（.SLDASM）";
        private string _docKind = "无文档";

        public string DocTitle { get { return _docTitle; } private set { Set(ref _docTitle, value); } }
        public string DocPath { get { return _docPath; } private set { Set(ref _docPath, value); } }
        public string DocKind { get { return _docKind; } private set { Set(ref _docKind, value); } }

        private void ReadDocumentInfo()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                SolidWorks.Interop.sldworks.IModelDoc2 doc = app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;

                if (doc == null)
                {
                    BaseDirectory = "";
                    DocTitle = "没有打开的文档";
                    DocPath = "请先在 SolidWorks 里打开一个装配体（.SLDASM）";
                    DocKind = "无文档";
                    return;
                }

                DocTitle = doc.GetTitle();
                DocPath = doc.GetPathName();

                bool asm = (doc as SolidWorks.Interop.sldworks.IAssemblyDoc) != null;
                DocKind = asm ? "装配体" : "非装配体";

                if (!asm) DocPath = DocPath + "（本功能只对装配体生效）";

                RefreshBaseDirectory();
            }
            catch (Exception ex)
            {
                DocTitle = "读取文档失败";
                DocPath = ex.Message;
                DocKind = "未知";
            }
        }

        private string _baseDirectory = "";

        /// <summary>
        /// 整理基准 = 总装所在目录（界面上只显示，不给改）。
        ///
        /// 【为什么缓存】这个值原先是在 getter 里现取 ActiveDoc 再取路径。
        /// 绑定会在每次界面刷新时求值，而 COM 调用既慢又有可能因为 SolidWorks 正在
        /// 忙别的事而返回空 —— 表现出来就是界面上"整理基准："后面一片空白。
        /// 现在只在"读文档 / 检查完"这两个时刻算一次，存下来。
        /// </summary>
        public string BaseDirectory { get { return _baseDirectory; } private set { Set(ref _baseDirectory, value); } }

        private void RefreshBaseDirectory()
        {
            string dir = "";
            try
            {
                if (_scan != null && !string.IsNullOrEmpty(_scan.SourceRoot))
                {
                    dir = _scan.SourceRoot;
                }
                else
                {
                    SolidWorks.Interop.sldworks.IModelDoc2 doc = ActiveDocument();
                    if (doc != null)
                    {
                        string path = doc.GetPathName();
                        if (!string.IsNullOrEmpty(path)) dir = System.IO.Path.GetDirectoryName(path);
                    }
                }
            }
            catch { dir = ""; }

            BaseDirectory = dir ?? "";
        }

        private SolidWorks.Interop.sldworks.IModelDoc2 ActiveDocument()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                return app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;
            }
            catch { return null; }
        }

        private void OpenTarget()
        {
            string dir = BaseDirectory;
            if (string.IsNullOrEmpty(dir))
            {
                Status("还没有可打开的目录。先检查一次总装。", true);
                return;
            }

            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); }
            catch (Exception ex) { Status("打开目录失败：" + ex.Message, true); }
        }

        #endregion

        #region 状态

        public bool Busy
        {
            get { return _busy; }
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise("PrimaryText");
                Raise("PrimaryEnabled");
                PrimaryCommand.Refresh();
                RescanCommand.Refresh();
                StopCommand.Refresh();
                Raise("ShowRescan");
            }
        }

        public double Progress
        {
            get { return _progress; }
            private set
            {
                if (!Set(ref _progress, value)) return;
                Raise("ProgressText");
            }
        }

        public string ProgressText { get { return ((int)Math.Round(_progress)) + "%"; } }

        private string _statusText = "准备就绪";

        public string StatusText { get { return _statusText; } private set { Set(ref _statusText, value); } }

        private bool _statusError;

        public bool StatusIsError { get { return _statusError; } private set { Set(ref _statusError, value); } }

        public string ReportDetail
        {
            get { return string.IsNullOrEmpty(_lastResult) ? null : _lastResult; }
        }

        /// <summary>
        /// 清掉目标目录里"名字带 % 且完全是空"的目录（SolidWorks 打开文档时自己建的），
        /// 返回一句给用户看的说明；没清到任何东西时返回空串。
        /// </summary>
        private string CleanStrayFolders()
        {
            try
            {
                string root = BaseDirectory;
                if (string.IsNullOrEmpty(root)) return "";

                System.Collections.Generic.List<string> removed =
                    FileOrgCleaner.RemoveStrayEnvFolders(root);

                if (removed == null || removed.Count == 0) return "";

                string text = "另外清掉了 " + removed.Count + " 个无效的空目录（" +
                              string.Join("、", removed.ToArray()) +
                              "）——这类目录是 SolidWorks 打开文档时自己建的，跟整理无关。";

                AddinLog.Write("文件整理 · " + text);
                return text;
            }
            catch
            {
                return "";
            }
        }

        private void Status(string text, bool error)
        {
            StatusText = text;
            StatusIsError = error;
        }

        private void SetResult(string text)
        {
            _lastResult = text;
            Raise("ReportDetail");
            Raise("HasResult");
        }

        public bool HasResult { get { return !string.IsNullOrEmpty(_lastResult); } }

        public string ResultText
        {
            get { return _lastResult; }
        }

        #endregion

        #region 流程状态

        public bool Scanned { get { return _scan != null && _scan.Success; } }
        public bool Planned { get { return _plan != null && _plan.Success; } }

        /// <summary>有计划才画构成条（否则"全绿的条 + 一堆 0"自相矛盾）</summary>
        public bool HasPlan { get { return Planned; } }

        public bool Step1Done { get { return Scanned; } }

        public string Step1Note
        {
            get
            {
                if (!Scanned) return "待执行";
                int files = _scan.UniqueFileCount;
                if (_scan.ErrorCount > 0) return "发现 " + _scan.ErrorCount + " 条问题";
                return "已完成 " + files + " 个文件";
            }
        }

        public bool Step2Done { get { return Planned; } }

        public string Step2Note
        {
            get
            {
                if (!Planned) return Scanned ? "待执行" : "先检查";
                // 只说"计划 0 个文件"会被读成"什么都没算出来"，
                // 而实际含义是"35 个文件都在正确位置、不用搬"。两个数字一起给。
                return "共 " + _plan.CountTotal + " 个 · 待搬 " + _plan.CountTransfer;
            }
        }

        public bool Step3Done
        {
            get
            {
                return _lastRun != null && _lastRun.Success
                    && _plan != null && !string.IsNullOrEmpty(_plan.Message);
            }
        }

        public string Step3Note
        {
            get
            {
                if (_lastRun != null && _lastRun.Success) return "已移动 " + _lastRun.CountMoved + " 个";
                if (!Planned) return "先出计划";
                return "待执行";
            }
        }

        public string PrimaryText
        {
            get
            {
                if (_busy) return "处理中…";
                if (!Scanned) return "检查总装文件";
                if (!Planned)
                {
                    if (_scan != null && _scan.ErrorCount > 0) return "处理 N 条问题并生成计划";
                    return "生成整理计划";
                }
                return "开始执行整理";
            }
        }

        public bool PrimaryEnabled
        {
            get { return !_busy; }
        }

        public bool ShowRescan
        {
            get { return _scan != null; }
        }

        public string HintText
        {
            get
            {
                if (!Scanned) return "先检查一次：看清楚这个总装牵扯哪些文件、哪些有问题。不动任何文件。";
                if (_scan.ErrorCount > 0) return _scan.ErrorCount + " 条问题需要处理，处理完再生成计划。";
                if (!Planned) return "检查没发现必须处理的问题，可以生成整理计划了。";
                if (_plan.CountConflict > 0) return "计划里有 " + _plan.CountConflict + " 个冲突，执行时会被跳过，不会覆盖任何文件。";
                return "计划已就绪。执行会真的搬文件，动手前会再确认一次。";
            }
        }

        private void NotifyFlow()
        {
            Raise("Scanned");
            Raise("Planned");
            Raise("Step1Done");
            Raise("Step1Note");
            Raise("Step2Done");
            Raise("Step2Note");
            Raise("Step3Done");
            Raise("Step3Note");
            Raise("PrimaryText");
            Raise("HintText");
            Raise("ShowRescan");
            Raise("HasPlan");
            Raise("HasRows");
            Raise("EmptyText");
            Raise("FooterText");
            Raise("BaseDirectory");
        }

        #endregion

        #region 统计

        public string TotalText { get { return _plan != null ? _plan.CountTotal.ToString() : (_scan != null ? _scan.UniqueFileCount.ToString() : "0"); } }
        public string TransferText { get { return _plan != null ? _plan.CountTransfer.ToString() : "0"; } }
        public string ConflictText { get { return _plan != null ? _plan.CountConflict.ToString() : "0"; } }
        public string SharedText { get { return _plan != null ? _plan.CountShared.ToString() : "0"; } }
        public string UncategorizedText { get { return _plan != null ? _plan.CountUncategorized.ToString() : "0"; } }

        public string SizeText
        {
            get { return _plan != null ? FileOrgEntry.SizeTextOf(_plan.TotalBytes) : "—"; }
        }

        /// <summary>
        /// 构成条的比例。计划还没生成时按"检查结果"估一个（全绿），
        /// 免得左边一排三个 0 看起来像坏掉了。
        /// </summary>
        public GridLength TransferWeight { get { return Star(_plan == null ? 0 : _plan.CountTransfer); } }
        public GridLength ConflictWeight { get { return Star(_plan == null ? 0 : _plan.CountConflict); } }
        public GridLength SharedWeight { get { return Star(_plan == null ? 0 : _plan.CountShared); } }
        public GridLength SpacerWeight { get { return new GridLength(2); } }

        private static GridLength Star(int n)
        {
            return new GridLength(n <= 0 ? 0 : n, GridUnitType.Star);
        }

        private void RefreshStats()
        {
            Raise("TotalText");
            Raise("TransferText");
            Raise("ConflictText");
            Raise("SharedText");
            Raise("UncategorizedText");
            Raise("SizeText");
            Raise("TransferWeight");
            Raise("ConflictWeight");
            Raise("SharedWeight");
            Raise("Step2Note");
            Raise("HintText");
        }

        #endregion

        #region 清单

        public ObservableCollection<FileOrgRowVm> Rows { get; private set; }

        public bool HasRows { get { return Rows.Count > 0; } }

        public string EmptyText
        {
            get
            {
                if (_scan == null) return "还没有检查。点右上角的「检查总装文件」开始。";
                if (_plan == null) return "检查完成，还没有生成整理计划。";
                if (Rows.Count == 0 && _filter != FilterAll) return "当前筛选条件下没有文件。";
                return "计划里没有文件。";
            }
        }

        public string FooterText
        {
            get
            {
                if (_plan == null) return "共 0 项";
                string s = "共 " + _plan.CountTotal + " 项";
                if (Rows.Count != _plan.CountTotal) s += " · 当前显示 " + Rows.Count + " 项";
                return s;
            }
        }

        public string Filter { get { return _filter; } private set { Set(ref _filter, value); } }

        public string AllChip { get { return FilterAll; } }

        public string TransferChip
        {
            get { return FilterTransfer + " " + (_plan == null ? 0 : _plan.CountTransfer); }
        }

        public string ConflictChip
        {
            get { return FilterConflict + " " + (_plan == null ? 0 : _plan.CountConflict); }
        }

        public string SharedChip
        {
            get { return FilterShared + " " + (_plan == null ? 0 : _plan.CountShared); }
        }

        public string UncategorizedChip
        {
            get { return FilterUncategorized + " " + (_plan == null ? 0 : _plan.CountUncategorized); }
        }

        private void SetFilter(object param)
        {
            string f = param as string;
            if (string.IsNullOrEmpty(f)) f = FilterAll;
            Filter = f;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            Rows.Clear();

            if (_plan == null || !_plan.Success)
            {
                NotifyFlow();
                return;
            }

            foreach (FileOrgRowVm r in _allRows)
            {
                if (!MatchFilter(r)) continue;
                Rows.Add(r);
            }

            NotifyFlow();
        }

        private bool MatchFilter(FileOrgRowVm r)
        {
            switch (_filter)
            {
                case FilterTransfer: return r.IsTransfer;
                case FilterConflict: return r.IsConflict;
                case FilterShared: return r.IsShared;
                case FilterUncategorized: return r.IsUncategorized;
                case FilterSkip: return r.IsSkip || r.Excluded;
                default: return true;
            }
        }

        /// <summary>某一行被勾掉/取消勾掉之后：统计、胶囊数字、清单都要跟着变</summary>
        private void OnRowChanged()
        {
            if (_plan != null)
            {
                _plan.Recount();
                RefreshStats();
                Raise("TransferChip");
                Raise("ConflictChip");
                Raise("SharedChip");
                Raise("UncategorizedChip");
                Raise("FooterText");
                Raise("Step2Note");
                Raise("HintText");
                // 清单本身不重建：重建会让滚动位置跳走，用户刚勾完就找不到自己那一行
            }
        }

        private void RebuildRows()
        {
            _allRows.Clear();

            if (_plan != null && _plan.Entries != null)
            {
                int i = 1;
                foreach (FileOrgEntry e in _plan.Entries)
                {
                    _allRows.Add(new FileOrgRowVm(e, i, OnRowChanged));
                    i++;
                }
            }

            ApplyFilter();
        }

        #endregion

        #region 主流程

        private void RunPrimary()
        {
            if (_busy) return;

            if (!Scanned) { Check(); return; }
            if (!Planned) { Plan(); return; }
            Execute();
        }

        private void RequestStop()
        {
            if (!_busy) return;
            _cancelRequested = true;
            Status("正在停止…（当前这一步做完就停；不会删任何源文件）", false);
        }

        /// <summary>① 检查：扫描总装 + 跑检查项。完全不写磁盘。</summary>
        public void Check()
        {
            if (_busy) return;

            _cancelRequested = false;
            Busy = true;
            Progress = 0;
            SetResult("");

            _scan = null;
            _plan = null;
            _lastRun = null;
            _allRows.Clear();
            ApplyFilter();

            ReadDocumentInfo();
            Status("正在扫描总装，首次扫描大装配体可能比较慢…", false);
            NotifyFlow();

            FileOrgScanResult result = null;

            try
            {
                result = FileOrgScanner.Scan(_host,
                    delegate (int done, string name)
                    {
                        Progress = Math.Min(99, 100 - 10000.0 / (done + 100));
                        Status("已扫描 " + done + " 个零部件…（" + name + "）", false);
                        Pump();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 检查时异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                result = null;
            }

            Busy = false;

            if (result == null)
            {
                Progress = 0;
                Status("检查失败（异常已写入日志）。请重试一次；仍然失败请把日志发给开发者。", true);
                NotifyFlow();
                return;
            }

            Progress = result.Success ? 100 : 0;
            _scan = result;

            ReadDocumentInfo();
            RefreshBaseDirectory();
            RebuildRows();
            RefreshStats();
            NotifyFlow();

            Status(result.Message, !result.Success || result.ErrorCount > 0);

            if (!result.Success) return;

            if (result.Issues.Count == 0)
            {
                Status(result.Message + " 可以直接「生成整理计划」。", false);
                return;
            }

            // 弹窗本身也要兜住：它只是"报告"，弹不出来不该阻断"生成计划"
            int action = 0;
            if (CheckResultPopup != null)
            {
                try { action = CheckResultPopup(result); }
                catch (Exception ex)
                {
                    AddinLog.Write("文件整理 · 检查结果弹窗异常：" + ex.GetType().Name + " - " + ex.Message);
                    Status(result.Message + "（结果弹窗没能打开，问题详情已写进日志）", result.ErrorCount > 0);
                    return;
                }
            }

            if (action == 1) { Plan(); return; }
            if (action == 2) { Externalize(); return; }

            Status(result.Message, result.ErrorCount > 0);
        }

        /// <summary>② 生成计划：纯计算，只读磁盘，不动任何文件。</summary>
        public void Plan()
        {
            if (_busy) return;

            if (!Scanned)
            {
                Status("请先「检查总装文件」—— 计划是按检查结果算的。", true);
                return;
            }

            FileOrgOptions opt = new FileOrgOptions();
            opt.InPlace = true;          // 目标恒等于总装所在目录
            opt.TargetRoot = "";
            opt.DrawingFolder = "";
            opt.Mode = FileOrgMode.Move; // 旧版定死的结论：复制到子文件夹后删源
            opt.IncludeDrawings = true;
            opt.IncludeBom = true;
            opt.SkipToolbox = true;

            FileOrgPlan plan = null;

            try
            {
                plan = FileOrgPlanner.Build(_scan, opt);
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 生成计划异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                Status("生成计划时出错：" + ex.Message, true);
                return;
            }

            _plan = plan;

            if (plan == null || !plan.Success)
            {
                RebuildRows();
                RefreshStats();
                Status(plan == null ? "生成计划失败。" : plan.Message, true);
                return;
            }

            RebuildRows();
            RefreshStats();
            Raise("TransferChip");
            Raise("ConflictChip");
            Raise("SharedChip");
            Raise("UncategorizedChip");

            Status(plan.Message + "（整理基准就是总装所在目录，点「开始执行整理」才会动文件）",
                   plan.CountConflict > 0);
            NotifyFlow();
        }

        /// <summary>③ 执行：唯一会写磁盘的入口。全程总装不关不重开。</summary>
        public void Execute()
        {
            if (_busy) return;

            if (_plan == null || !_plan.Success)
            {
                Status("还没有可执行的计划。请先「生成整理计划」。", true);
                return;
            }

            SolidWorks.Interop.sldworks.IModelDoc2 top = ActiveAssembly();
            if (top == null)
            {
                Status("当前激活的不是装配体。请先切回总装窗口再执行。", true);
                return;
            }

            if (_scan == null || !_scan.Success || string.IsNullOrEmpty(_scan.DocumentPath))
            {
                Status("检查结果已经失效，请重新检查再生成计划。", true);
                return;
            }

            string topPath = "";
            try { topPath = top.GetPathName(); }
            catch { }

            if (!string.Equals(topPath, _scan.DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                Status("当前激活的装配体不是生成计划时的那个了。为避免搬错项目，请重新检查并生成计划。", true);
                return;
            }

            bool go = true;
            if (RunConfirm != null)
            {
                try { go = RunConfirm(_plan); }
                catch { go = false; }
            }
            if (!go) { Status("已取消执行，没有动任何文件。", false); return; }

            // 确认框是模态的，但用户仍可能在它前后切换文档。执行前最后一次核对。
            top = ActiveAssembly();
            if (top == null)
            {
                Status("切回总装窗口后再执行。", true);
                return;
            }

            string again = "";
            try { again = top.GetPathName(); }
            catch { }

            if (!string.Equals(again, _scan.DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                Status("激活的文档变了，已中止（没有动任何文件）。请切回原总装重新执行。", true);
                return;
            }

            _cancelRequested = false;
            Busy = true;
            Progress = 0;
            _lastRun = null;
            Status("正在执行…", false);

            FileOrgExecResult run = null;

            try
            {
                run = FileOrgExecutor.Execute(_host.SwApp, top, _plan,
                    delegate (int percent, string text)
                    {
                        Progress = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
                        Status(text, false);
                        Pump();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 执行异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                run = null;
            }

            Busy = false;

            if (run == null)
            {
                Progress = 0;
                Status("执行过程出错（异常已写进日志）。请检查是否有 SolidWorks 对话框没关掉，然后重试。", true);
                NotifyFlow();
                return;
            }

            _lastRun = run;
            Progress = run.Cancelled ? 0 : 100;

            // 顺手清掉 SolidWorks 在文档目录里留下的无效空目录。
            // 放在这里（而不是执行器内部）是因为"没有需要整理的文件"会提前返回，
            // 而用户恰恰最常在这种状态下把目录整理一遍。
            string cleanedNote = CleanStrayFolders();

            // "没有需要整理的文件"是提示，不是错误：它 Success=false 只是因为执行器
            // 没搬任何东西。用红色报它会让用户以为出了问题。
            bool failed = run.CountFailed > 0;
            Status(run.Message, failed);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(run.Message);
            sb.AppendLine();
            sb.AppendLine("已移动 " + run.CountMoved + " 个 · 跳过 " + run.CountSkipped + " 个 · 失败 " + run.CountFailed + " 个");

            if (!string.IsNullOrEmpty(cleanedNote)) sb.AppendLine(cleanedNote);

            int shown = 0;
            foreach (FileOrgExecItem it in run.Items)
            {
                if (it.Success) continue;
                if (shown >= 10) { sb.AppendLine("…还有更多，详见日志。"); break; }
                sb.AppendLine("· " + it.FileName + "：" + it.Message);
                shown++;
            }

            AppendLog(sb.ToString());
            SetResult(sb.ToString().Trim());

            if (run.Success)
            {
                Status(run.TopSynced
                    ? "整理完成。总装没关过，引用已同步到新位置。"
                    : "整理完成，但总装里还有组件指向旧位置 —— 先不要保存或关闭总装，把报告发给我看一下。",
                    !run.TopSynced);
            }

            NotifyFlow();
        }

        /// <summary>保存虚拟件 / Toolbox 件（检查结果弹窗的另一个出口）。</summary>
        public void Externalize()
        {
            if (_busy || _scan == null) return;

            int virt = _scan.CountOf("虚拟件");
            int tbox = _scan.CountOf("Toolbox 件");

            if (virt + tbox == 0)
            {
                Status("没有虚拟件或 Toolbox 件，不需要保存。", false);
                return;
            }

            bool go = true;
            if (ExternalizeConfirm != null)
            {
                try { go = ExternalizeConfirm(virt, tbox); }
                catch { go = false; }
            }
            if (!go) { Status("已取消，没有动任何文件。", false); return; }

            _cancelRequested = false;
            Busy = true;
            Progress = 0;
            Status("正在保存虚拟件 / Toolbox 件…", false);

            FileOrgExternalizeResult exp = null;

            try
            {
                exp = FileOrgExternalizer.Run(_host, _scan,
                    delegate (int done, int total, string name)
                    {
                        Progress = total <= 0 ? 0 : (int)(done * 100.0 / total);
                        Status("正在处理 " + done + "/" + total + "：" + name, false);
                        Pump();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 保存虚拟/Toolbox 件异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                exp = null;
            }

            Busy = false;

            if (exp == null)
            {
                Progress = 0;
                Status("保存过程出错（异常已写进日志）。请检查是否还有 SolidWorks 对话框没关掉。", true);
                return;
            }

            Progress = exp.Cancelled ? 0 : 100;
            Status(exp.Message, exp.CountFailed > 0);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(exp.Message);
            int shown = 0;
            foreach (FileOrgExternalizeItem it in exp.Items)
            {
                if (it.Success && !it.Skipped) continue;
                if (shown >= 12) { sb.AppendLine("…还有更多，详见日志。"); break; }
                sb.AppendLine("· " + it.KindText + "「" + it.Name + "」：" + it.Message);
                shown++;
            }
            AppendLog(sb.ToString());
            SetResult(sb.ToString().Trim());

            // 落盘后装配体结构变了（虚拟件有了路径、Toolbox 换了引用），必须重扫
            if (!exp.Cancelled && (exp.CountSaved > 0 || exp.CountCopied > 0 || exp.Reopened))
            {
                Check();
            }
        }

        /// <summary>保存虚拟件/Toolbox 件之前的确认（由 View 注入）。</summary>
        public Func<int, int, bool> ExternalizeConfirm;

        private SolidWorks.Interop.sldworks.IModelDoc2 ActiveAssembly()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                SolidWorks.Interop.sldworks.IModelDoc2 doc = app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;
                if (doc == null) return null;
                return (doc as SolidWorks.Interop.sldworks.IAssemblyDoc) == null ? null : doc;
            }
            catch { return null; }
        }

        private void AppendLog(string text)
        {
            try
            {
                string p = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ConvenientToolbox", "file-organizer-report.txt");
                System.IO.Path.GetDirectoryName(p);
                System.IO.File.WriteAllText(p, text, Encoding.UTF8);
            }
            catch { }
        }

        private void ShowHelp()
        {
            MessageBox.Show(
                "1. 在 SolidWorks 里打开要整理的总装；\n" +
                "2. 点「检查总装文件」：看清牵扯哪些文件、哪些有问题（不写磁盘）；\n" +
                "3. 点「生成整理计划」：算出每个文件该去哪（不写磁盘）；\n" +
                "4. 点「开始执行整理」：真的搬文件。整理基准 = 总装所在目录。\n\n" +
                "目标结构：总装 + 一级装配文件夹（里面平铺所有子孙装配 + 按零件类型的子文件夹）。\n" +
                "Toolbox 库件默认不搬；要带走走检查结果里的「保存虚拟件/Toolbox 件」。",
                "文件整理 · 使用说明");
        }

        /// <summary>扫描/执行期间让界面画一帧并处理点击（等价 WinForms 的 DoEvents）</summary>
        private static void Pump()
        {
            System.Windows.Threading.DispatcherFrame frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(delegate { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        #endregion
    }
}