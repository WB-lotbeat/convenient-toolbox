using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 「配置整理」页的数据与流程（WPF 版）。
    ///
    /// 【和旧 WinForms 页的关系】
    /// 业务算法一行没重写：扫描用 PartScanner、写属性用 PropertyWriter、
    /// 生成配置用 ConfigGenerator —— 这个类只负责"什么时候调、调完界面怎么变"。
    /// 好处是旧页面还在，出问题可以立刻拿两边跑同样的装配体对比结果。
    ///
    /// 【为什么扫描要自己泵消息】
    /// SolidWorks 的 API 必须在主线程调，248 个零件的扫描要几十秒。
    /// 如果直接同步跑，整个窗口就是卡死的白板，用户以为插件崩了。
    /// 所以每扫一批就 PushFrame 让界面画一帧、顺便处理"停止"按钮的点击 ——
    /// 等价于 WinForms 里的 Application.DoEvents()，只是换成 WPF 的做法。
    /// </summary>
    public sealed class ConfigOrganizerViewModel : ObservableObject
    {
        private const string FilterAll = "全部";
        private const string FilterNoType = "无类型";
        private const string FilterUnknown = "未知";
        private const string FilterIllegal = "不在清单";

        private IToolboxHost _host;
        private readonly WhitelistStore _whitelist = new WhitelistStore();
        private readonly List<PartRecord> _all = new List<PartRecord>();
        private readonly List<PartRowVm> _allRows = new List<PartRowVm>();

        private ObservableCollection<string> _typeOptions;

        /// <summary>「零件类型」管理面板用的清单（类型名 + 是否生成配置）</summary>
        private ObservableCollection<TypeChoiceVm> _typeChoices;

        private string _keyword = "";
        private string _filter = FilterAll;

        private bool _busy;
        private bool _cancelRequested;
        private double _progress;

        private bool _scanned;

        /// <summary>
        /// 这份清单是在哪个配置下扫出来的。
        /// 压缩/隐藏状态跟着配置走，所以提示语里必须说清"按配置 X 统计"，
        /// 否则用户切了配置再来质疑"怎么跟我看到的不一样"，双方都说不清。
        /// </summary>
        private string _scannedConfig = "";
        private int _writtenCount;
        private ConfigGenReport _lastReport;
        private string _lastResult = "";

        private string _docTitle = "未读取文档";
        private string _docPath = "点「开始检查」读取当前打开的装配体";

        /// <summary>当前这份清单是从哪个文档扫出来的。文档一换，清单必须作废。</summary>
        private string _scannedDocPath = "";
        private string _docKind = "无文档";

        public ConfigOrganizerViewModel(IToolboxHost host)
        {
            _host = host;

            Rows = new ObservableCollection<PartRowVm>();

            _typeOptions = new ObservableCollection<string>(_whitelist.Items);
            _typeChoices = new ObservableCollection<TypeChoiceVm>();
            RebuildTypeChoices();

            PrimaryCommand = new RelayCommand(RunPrimary, CanRunPrimary);
            RescanCommand = new RelayCommand(Rescan, CanRescan);
            StopCommand = new RelayCommand(RequestStop, delegate { return _busy; });
            FilterCommand = new RelayCommand(SetFilter, (Func<object, bool>)null);
            RefreshDocCommand = new RelayCommand(ReadDocumentInfo);
            HelpCommand = new RelayCommand(ShowHelp);

            // 进页面先把"现在是哪个文档"读出来：不扫描也能确认自己站在哪个装配体上
            ReadDocumentInfo();
        }

        #region 页面/宿主对接

        /// <summary>
        /// 扫描前问用户「这次检查哪个配置」。
        /// 参数：（可选配置列表，当前激活的配置名）；返回 null 表示用户取消。
        ///
        /// 【为什么要做成委托】ViewModel 不该知道界面长什么样：
        /// 它只说"我要用户从这几项里选一个"，具体是覆盖层、下拉框还是对话框，
        /// 由 View 决定。试验台/预览里没接这个委托时，扫描会直接跳过选择，不影响其他验证。
        /// </summary>
        public Func<string[], string, string> ConfigPicker;

        /// <summary>
        /// 生成前发现总装里有被压缩/隐藏的零件时，问用户要不要照旧生成。
        /// 参数：（压缩个数，隐藏个数，统计口径说明）；返回 true = 无视它们继续生成。
        /// </summary>
        public Func<int, int, string, bool> ConfirmSuppressed;

        /// <summary>
        /// 补上 SolidWorks 宿主。
        /// 场景：预览或自检先建了窗口（此时没有宿主），用户后来才点按钮进来，
        /// 必须把宿主接上，否则扫描永远只会说"没有打开的文档"。
        /// </summary>
        public void AttachHost(IToolboxHost host)
        {
            if (host == null) return;
            _host = host;
            ReadDocumentInfo();
        }

        /// <summary>切回本页时刷一次页头（用户在 SolidWorks 里可能已经换了文档）</summary>
        public void RefreshDocInfo()
        {
            ReadDocumentInfo();
        }

        /// <summary>页面弹菜单时用：把"这个零件读不到属性"这类话说给状态栏</summary>
        public void StatusForRow(PartRowVm row, string message)
        {
            Status(message, true);
        }

        #endregion

        #region 绑定属性

        public ObservableCollection<PartRowVm> Rows { get; private set; }

        public RelayCommand PrimaryCommand { get; private set; }
        /// <summary>重新检查。扫完之后主按钮只会往前走，这是唯一的回退入口</summary>
        public RelayCommand RescanCommand { get; private set; }
        public RelayCommand StopCommand { get; private set; }
        public RelayCommand FilterCommand { get; private set; }
        public RelayCommand RefreshDocCommand { get; private set; }
        public RelayCommand HelpCommand { get; private set; }

        public string DocTitle
        {
            get { return _docTitle; }
            private set { Set(ref _docTitle, value); }
        }

        public string DocPath
        {
            get { return _docPath; }
            private set { Set(ref _docPath, value); }
        }

        public string DocKind
        {
            get { return _docKind; }
            private set { Set(ref _docKind, value); }
        }

        public string Keyword
        {
            get { return _keyword; }
            set
            {
                if (!Set(ref _keyword, value)) return;
                ApplyFilter();
            }
        }

        public string Filter
        {
            get { return _filter; }
            private set { Set(ref _filter, value); }
        }

        public bool Busy
        {
            get { return _busy; }
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise("PrimaryEnabled");
                PrimaryCommand.Refresh();
            RescanCommand.Refresh();
            Raise("ShowRescan");
                StopCommand.Refresh();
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

        /// <summary>进度条右边的百分数。取整，"43.7%"这种精度在一条细进度条上没有意义。</summary>
        public string ProgressText
        {
            get { return ((int)Math.Round(_progress)) + "%"; }
        }

        private string _statusText = "准备就绪";

        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        // ---- 统计卡 ----
        private int _total, _classified, _noType, _unknown;

        public int Total { get { return _total; } private set { if (Set(ref _total, value)) Raise("TotalText"); } }
        public int Classified { get { return _classified; } private set { if (Set(ref _classified, value)) Raise("ClassifiedText"); } }
        public int NoTypeCount { get { return _noType; } private set { if (Set(ref _noType, value)) Raise("NoTypeText"); } }
        public int UnknownCount { get { return _unknown; } private set { if (Set(ref _unknown, value)) Raise("UnknownText"); } }

        /// <summary>
        /// 标题旁的数字：没过滤时就是总数；一旦有筛选/搜索，显示"4 / 54"，
        /// 否则用户看到 54 却只有 4 行，会以为表格少了几行。
        /// </summary>
        /// <summary>已分类占比（0~100），给进度环用</summary>
        public double ClassifiedPercent
        {
            get
            {
                if (_total <= 0) return 0;
                double p = _classified * 100.0 / _total;
                return p > 100 ? 100 : p;
            }
        }

        /// <summary>环里的那个百分比文字。没扫描时显示 "—"，不要显示 0%（会被误读成"全都不合格"）</summary>
        public string ClassifiedPercentText
        {
            get
            {
                if (!_scanned) return "—";
                if (_total <= 0) return "—";
                return ((int)Math.Round(ClassifiedPercent)).ToString() + "%";
            }
        }

        public string TotalText
        {
            get
            {
                int shown = Rows == null ? 0 : Rows.Count;
                if (!_scanned) return "0";
                if (shown == _total) return _total.ToString();
                return shown + " / " + _total;
            }
        }
        public string ClassifiedText { get { return _classified.ToString(); } }
        public string NoTypeText { get { return _noType.ToString(); } }
        public string UnknownText { get { return _unknown.ToString(); } }

        /// <summary>构成条的列宽：按真实比例给星号，全 0 时平均分，避免除零后条子消失</summary>
        public GridLength OkWeight { get { return Star(_classified); } }
        public GridLength NoTypeWeight { get { return Star(_noType); } }
        public GridLength UnknownWeight { get { return Star(_unknown); } }
        public GridLength Spacer1 { get { return new GridLength(2); } }
        public GridLength Spacer2 { get { return new GridLength(2); } }
        public GridLength Spacer3 { get { return new GridLength(2); } }
        public GridLength IllegalWeight { get { return Star(IllegalCount); } }

        private GridLength Star(int n)
        {
            if (_total <= 0 || n <= 0) return new GridLength(0);
            return new GridLength(Math.Max(n, 1), GridUnitType.Star);
        }

        public string HintText
        {
            get
            {
                if (!_scanned) return "还没有扫描。先打开一个装配体，再点右上角的主按钮。";
                if (_unknown > 0) return _unknown + " 个零件读取失败，请先解决加载状态再生成配置";
                if (_noType > 0) return _noType + " 个零件没填类型，改完点「写入」即可";

                int illegal = IllegalCount;
                if (illegal > 0)
                {
                    // 这些零件不会生成配置，不提醒的话用户会以为已经处理完了
                    return illegal + " 个零件的类型不在清单里，它们不会生成配置。点右上「零件类型」可加入清单。";
                }

                if (_lastReport != null) return "配置生成完成，共 " + _lastReport.ConfigsCreated + " 个配置";
                return "全部零件类型正常，可以直接生成配置";
            }
        }

        // ---- 步骤条 ----
        public bool Step1Done { get { return _scanned && !_busy; } }
        public bool Step1Active { get { return _busy; } }
        public string Step1Note
        {
            get
            {
                if (_busy) return "扫描中…";
                return _scanned ? "已完成 " + _total + " 个" : "待执行";
            }
        }

        public bool Step2Done { get { return _lastReport != null && _lastReport.Success; } }
        public string Step2Note
        {
            get
            {
                if (!_scanned) return "未开始";
                if (PendingCount > 0) return "待写入 " + PendingCount + " 项";
                if (_lastReport != null && _lastReport.Success) return "已生成 " + _lastReport.ConfigsCreated + " 个";

                // 这里必须说清"待执行的是什么"：用户要能一眼看到会生成几个配置，
                // 而不是点下去才知道。具体是哪几个类型，鼠标停在这句话上有提示。
                IList<string> plan = _whitelist.ConfigItems;
                return "将生成 " + (plan == null ? 0 : plan.Count) + " 个配置";
            }
        }

        public bool Step3Done { get { return _writtenCount > 0 && PendingCount == 0 && _lastReport != null && _lastReport.Success; } }

        /// <summary>
        /// 步骤 3 的副标题。刚扫完还没写过时不能写"已写入"——
        /// 用户会以为属性已经改了，其实什么都还没做。
        /// </summary>
        public string Step3Note
        {
            get
            {
                if (!_scanned) return "未开始";
                if (PendingCount > 0) return "待写入 " + PendingCount + " 项";
                if (_writtenCount > 0) return "已写入 " + _writtenCount + " 项";
                return "无需写入";
            }
        }

        public int PendingCount
        {
            get
            {
                int n = 0;
                foreach (PartRowVm r in _allRows)
                {
                    if (r.CanWrite) n++;
                }
                return n;
            }
        }

        public bool PrimaryEnabled { get { return !_busy; } }

        /// <summary>主按钮文字随流程走：检查 → 写入 → 生成，不会出现"两个都能点、不知道点哪个"</summary>
        public string PrimaryText
        {
            get
            {
                if (_busy)
                {
                    bool cancelling = _cancelRequested;
                    return cancelling ? "正在停止…" : "处理中…";
                }
                if (!_scanned) return "开始检查";
                if (PendingCount > 0) return "写入 " + PendingCount + " 项修改";
                if (_lastReport != null && _lastReport.Success) return "重新生成配置";
                return "一键生成配置";
            }
        }

        public string ListTitle
        {
            get { return _scanned ? "零部件明细" : "零部件明细"; }
        }

        public string FooterText
        {
            get
            {
                if (!_scanned) return "共 0 项";
                string s = "共 " + _total + " 项 · 当前显示 " + Rows.Count + " 项";
                if (PendingCount > 0) s += " · 待写入 " + PendingCount + " 项";
                return s;
            }
        }

        public string EmptyText
        {
            get
            {
                if (!_scanned) return "还没有数据。点「开始检查」扫描当前装配体。";
                if (Rows.Count > 0) return "";
                if (_filter != FilterAll) return "当前筛选条件下没有零部件。";
                return "本次没有扫到零部件。";
            }
        }

        public bool HasRows { get { return Rows.Count > 0; } }

        public string ResultText
        {
            get { return _lastResult; }
            private set { Set(ref _lastResult, value); Raise("HasResult"); }
        }

        public bool HasResult { get { return !string.IsNullOrEmpty(_lastResult); } }

        #endregion

        #region 读当前文档

        /// <summary>
        /// 只读页头信息，不触发扫描。窗口每次切回来都调一次，
        /// 这样在 SolidWorks 里换了文档，页头能立刻跟上。
        /// </summary>
        /// <summary>作废当前清单（换文档、或用户要求重来时用）。</summary>
        private void ClearScanResults()
        {
            _all.Clear();
            _allRows.Clear();
            Rows.Clear();
            _lastReport = null;
            _scanned = false;
            _scannedDocPath = "";
            Progress = 0;
            ResultText = "";

            RefreshStats();
            Raise("TotalText");
            NotifyFlow();
            Status("已经切换到另一个文档，清单已清空，请重新点「开始检查」。", false);
        }

        private void ReadDocumentInfo()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                SolidWorks.Interop.sldworks.IModelDoc2 doc = app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;

                if (doc == null)
                {
                    DocTitle = "没有打开的文档";
                    DocPath = "请先在 SolidWorks 里打开一个装配体（.SLDASM）";
                    DocKind = "无文档";
                    return;
                }

                string nowPath = doc.GetPathName();

                // 用户在 SolidWorks 里换了个装配体：页头跟着变，但清单还是旧文档的零件。
                // 这种状态下点「写入」会往对不上的对象上写属性，所以必须整份作废。
                if (_scanned && !string.Equals(nowPath, _scannedDocPath, StringComparison.OrdinalIgnoreCase))
                {
                    ClearScanResults();
                }

                DocTitle = doc.GetTitle();
                DocPath = nowPath;

                SolidWorks.Interop.sldworks.IAssemblyDoc asm = doc as SolidWorks.Interop.sldworks.IAssemblyDoc;
                DocKind = asm != null ? "装配体" : "非装配体";

                if (asm == null)
                {
                    DocPath = DocPath + "（本功能只对装配体生效）";
                }
            }
            catch (Exception ex)
            {
                DocTitle = "读取文档失败";
                DocPath = ex.Message;
                DocKind = "未知";
            }
        }

        /// <summary>
        /// 扫描前选配置。返回 false 表示用户取消（此时什么都不该做）。
        ///
        /// 只在"当前文档确实是装配体、而且配置多于一个"时才问：
        /// 单配置的装配体问了也没得选，纯属多一次点击。
        /// 没有宿主（离屏预览/试验台）时静默跳过。
        /// </summary>
        private bool ChooseConfiguration()
        {
            if (ConfigPicker == null) return true;

            SolidWorks.Interop.sldworks.IModelDoc2 doc = ActiveDocument();
            if (doc == null) return true;          // 后面扫描会给"没有打开的文档"，不必在这里重复

            if (!(doc is SolidWorks.Interop.sldworks.IAssemblyDoc)) return true;

            string[] names;
            try { names = PartScanner.GetConfigurationNames(doc); }
            catch { return true; }

            if (names == null || names.Length <= 1) return true;

            string active = PartScanner.GetActiveConfiguration(doc);

            string picked = ConfigPicker(names, active);
            if (picked == null)
            {
                Status("已取消检查。", false);
                return false;
            }

            if (string.Equals(picked, active, StringComparison.OrdinalIgnoreCase)) return true;

            // 切配置 = 一次重建，可能几秒到几十秒。这里没有进度条可言（SolidWorks 自己在忙），
            // 所以先把话说清楚，用户才知道不是卡死了。
            Status("正在切换到配置「" + picked + "」，大装配体需要等一会儿…", false);
            Pump();

            bool ok = false;
            try { ok = PartScanner.ShowConfiguration(doc, picked); }
            catch { ok = false; }

            if (!ok)
            {
                Status("切不到配置「" + picked + "」，将按当前配置继续检查。", true);
                return true;
            }

            return true;
        }

        private SolidWorks.Interop.sldworks.IModelDoc2 ActiveDocument()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                return app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        #endregion

        #region 主流程

        private bool CanRunPrimary()
        {
            return !_busy;
        }

        private bool CanRescan()
        {
            // 只在"已经扫过"并且不忙时才给重新检查的入口；
            // 没扫过的时候主按钮本来就是「开始检查」，两个口子并存会让人分不清该点哪个
            return _scanned && !_busy;
        }

        /// <summary>
        /// 重新检查：装配体在 SolidWorks 里改过（加了零件、改了属性）之后复查。
        ///
        /// 【为什么需要单独的入口】主按钮是"状态的下一动作"：扫完之后它变成「生成配置」，
        /// 再也不会自己变回「开始检查」。没有这个按钮，用户想复查只能关掉窗口重开。
        /// </summary>
        public void Rescan()
        {
            if (_busy) return;

            if (PendingCount > 0)
            {
                string msg = "清单里有 " + PendingCount + " 处修改还没有写入零件属性。" + "\n\n"
                           + "重新检查会重建清单，这些修改会丢失。" + "\n\n"
                           + "要继续吗？";

                MessageBoxResult r = MessageBox.Show(msg, "还有修改没写入",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning);

                if (r != MessageBoxResult.OK) return;
            }

            DoScan();
        }

        public bool ShowRescan
        {
            get { return _scanned; }
        }

        private void RunPrimary()
        {
            if (_busy) return;

            if (!_scanned)
            {
                DoScan();
                return;
            }

            if (PendingCount > 0)
            {
                DoWrite();
                return;
            }

            DoGenerate();
        }

        private void RequestStop()
        {
            if (!_busy) return;
            _cancelRequested = true;
            Status("正在停止，等当前零件处理完…", false);
            Raise("PrimaryText");
        }

        /// <summary>扫描：读当前装配体的全部零部件 + 各自的「零件类型」属性</summary>
        private void DoScan()
        {
            _cancelRequested = false;

            // ---- 第一件事：让用户选「这次检查哪个配置」 ----
            // 必须放在清空清单之前：用户取消选择时，之前扫出来的东西不能被白白抹掉。
            if (!ChooseConfiguration()) return;

            Busy = true;
            Progress = 0;
            ResultText = "";

            _all.Clear();
            _allRows.Clear();
            Rows.Clear();
            _lastReport = null;
            _scanned = false;

            RefreshStats();
            NotifyFlow();

            ReadDocumentInfo();
            Status("正在扫描装配体，大装配体第一次会比较慢…", false);

            ScanResult r = null;
            try
            {
                r = PartScanner.Scan(_host, PartTypeCatalog.PropertyName,
                    delegate (int done, string name)
                    {
                        Progress = Math.Min(99, done);
                        Status("已扫描 " + done + " 个零部件…（" + name + "）", false);
                        Pump();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                Busy = false;
                Progress = 0;
                Status("扫描失败：" + ex.Message, true);
                return;
            }

            Busy = false;

            if (r == null)
            {
                Status("扫描失败：没有拿到结果。", true);
                return;
            }

            if (!r.Success)
            {
                Progress = 0;
                Status(r.Message, true);
                NotifyFlow();
                return;
            }

            if (r.Cancelled)
            {
                Progress = 0;
                Status("已停止，清单不完整。可以重新点「开始检查」。", true);
                NotifyFlow();
                return;
            }

            _all.AddRange(r.Records);
            RebuildRows();

            Progress = 100;
            _scanned = true;
            _scannedConfig = PartScanner.GetActiveConfiguration(ActiveDocument());

            // TotalText 依赖 _scanned：不清空时它要显示真实总数，
            // 而这个字段没有自己的 setter，必须手动通知一次。
            Raise("TotalText");
            // 记住这份清单属于哪个文档，之后用它判断"用户是不是换了装配体"
            _scannedDocPath = r.DocumentPath ?? "";

            DocTitle = string.IsNullOrEmpty(r.DocumentTitle) ? DocTitle : r.DocumentTitle;
            DocPath = string.IsNullOrEmpty(r.DocumentPath) ? DocPath : r.DocumentPath;

            Status("扫描完成：" + _total + " 个零部件，其中 " + _noType + " 个没填类型、" + _unknown + " 个读取失败。", false);
            NotifyFlow();
        }

        /// <summary>把清单里改过的类型真正写进零件属性</summary>
        private void DoWrite()
        {
            List<PartRecord> pending = new List<PartRecord>();
            foreach (PartRowVm r in _allRows)
            {
                if (r.CanWrite) pending.Add(r.Record);
            }

            if (pending.Count == 0)
            {
                Status("没有需要写入的修改。", false);
                return;
            }

            _cancelRequested = false;
            Busy = true;
            Progress = 0;
            Status("正在写入 " + pending.Count + " 个零件的属性…", false);

            int ok = 0;
            int fail = 0;
            List<string> errors = null;

            try
            {
                // 写入是逐个零件调 SolidWorks 的，没法在中途回调，
                // 所以这里只能一次跑完 —— 好在比扫描快得多
                PropertyWriter.WriteEach(_host, pending, PartTypeCatalog.PropertyName,
                    delegate (PartRecord rec) { return rec.EffectiveType; },
                    out ok, out fail, out errors);
            }
            catch (Exception ex)
            {
                Busy = false;
                Status("写入失败：" + ex.Message, true);
                return;
            }

            Busy = false;
            Progress = 100;

            // 全部成功才把"改过"状态清掉。
            // 有失败的就保留编辑状态：那几行还留着用户改的值，可以直接再点一次重试，
            // 全清掉的话用户得重新一个个改回来。
            if (fail == 0)
            {
                foreach (PartRecord rec in pending)
                {
                    rec.PartType = rec.EffectiveType;
                    rec.RevertEdit();
                }
            }

            foreach (PartRowVm r in _allRows) r.RefreshAll();

            RefreshStats();
            RebuildRows();

            if (fail == 0)
            {
                _writtenCount = ok;
                Status("写入完成：" + ok + " 个零件已更新属性。", false);
                ResultText = "已写入 " + ok + " 个零件";
            }
            else
            {
                string first = (errors != null && errors.Count > 0) ? "，例如：" + errors[0] : "";
                Status("写入结束：成功 " + ok + " 个，失败 " + fail + " 个" + first, true);
                ResultText = "写入成功 " + ok + "，失败 " + fail;
            }

            NotifyFlow();
        }

        /// <summary>按零件类型生成装配体配置（旧页面的「一键生成配置」）</summary>
        private void DoGenerate()
        {
            if (_total == 0)
            {
                Status("清单是空的，先检查一次。", true);
                return;
            }

            if (_unknown > 0)
            {
                Status("还有 " + _unknown + " 个零件读取失败，先处理它们再生成配置。", true);
                return;
            }

            // ---- 生成前的拦一道：总装里有被压缩/隐藏的零件 ----
            // 为什么必须问：这些件在当前配置下不显示，用户往往"心里那台机器"根本没有它们；
            // 而生成配置会把每个配置的显示状态整份重写一遍，压缩件的位置/状态会被定死，
            // 事后很难看出是哪一步被带进去的。所以先问，别自作主张。
            int sup = 0, hid = 0;
            foreach (PartRecord r in _all)
            {
                if (r == null) continue;
                if (r.Suppressed) sup++;
                else if (r.Hidden) hid++;
            }

            if (sup + hid > 0 && ConfirmSuppressed != null)
            {
                bool go = false;
                string cfg = string.IsNullOrEmpty(_scannedConfig)
                    ? ""
                    : "（按检查时的配置「" + _scannedConfig + "」统计）";
                try { go = ConfirmSuppressed(sup, hid, cfg); }
                catch { go = false; }

                if (!go)
                {
                    Status("已取消生成：总装里有被压缩/隐藏的零件，先处理它们再说。", true);
                    NotifyFlow();
                    return;
                }
            }

            _cancelRequested = false;
            Busy = true;
            Progress = 0;
            Status("正在生成配置，期间会自动开关零件窗口，请不要操作 SolidWorks…", false);

            ConfigGenReport rep = null;
            try
            {
                rep = ConfigGenerator.Generate(_host, _all, _whitelist.ConfigItems,
                    delegate (int done, string name)
                    {
                        Progress = done;
                        Status("正在生成：" + name, false);
                        Pump();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                Busy = false;
                Status("生成失败：" + ex.Message, true);
                return;
            }

            Busy = false;
            _lastReport = rep;

            if (rep == null)
            {
                Status("生成失败：没有拿到报告。", true);
                NotifyFlow();
                return;
            }

            if (rep.Cancelled)
            {
                Status("已停止。已做过的配置不会回滚，请注意核对。", true);
            }
            else if (!rep.Success)
            {
                // 只报"有 1 个问题需要处理"等于没说 —— 必须把第一个问题摆出来，
                // 完整清单进日志和悬停提示（面板上放不下十几条）。
                string first = (rep.Errors.Count > 0) ? "　首个问题：" + rep.Errors[0] : "";
                Status(rep.Message + first, true);
            }
            else
            {
                Progress = 100;
                // 直接用生成器给的完整说明：里面包含"清掉旧配置 N 个"。
                // 自己拼短句会把这一段丢掉，重复生成时用户只看到"4 个新建"，
                // 会以为系统在不停地堆重复配置。
                Status(rep.Message, false);
            }

            // 生成器的问题清单只留在内存里，用户一旦关掉窗口就查不到了。
            // 落一份到日志 + 挂到 ReportDetail，界面悬停能看全。
            foreach (string e in rep.Errors) AddinLog.Write("【生成错误】" + e);
            foreach (string w in rep.Warnings) AddinLog.Write("【生成警告】" + w);
            foreach (string nt in rep.Notes) AddinLog.Write("【生成记录】" + nt);

            SetReportDetail(rep);

            ResultText = string.IsNullOrEmpty(rep.Message)
                ? "新建 " + rep.ConfigsCreated + " · 应用 " + rep.ConfigsApplied
                : rep.Message;

            NotifyFlow();
        }

        #endregion

        #region 清单 / 筛选 / 统计

        private void RebuildRows()
        {
            _allRows.Clear();

            int i = 1;
            foreach (PartRecord r in _all)
            {
                PartRowVm row = new PartRowVm(r, i, _typeOptions, IsLegalType);
                row.Edited += OnRowEdited;
                _allRows.Add(row);
                i++;
            }

            RefreshStats();
            ApplyFilter();
        }

        private void OnRowEdited(PartRowVm row)
        {
            // 改了类型会影响统计和按钮文字，但不用重建整个清单（否则滚动位置会跳）
            RefreshStats();
            NotifyFlow();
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

            string kw = (_keyword ?? "").Trim();
            int shown = 1;

            foreach (PartRowVm r in _allRows)
            {
                if (!MatchFilter(r)) continue;
                if (kw.Length > 0 && !MatchKeyword(r, kw)) continue;

                r.SetNo(shown++);
                Rows.Add(r);
            }

            Raise("HasRows");
            Raise("TotalText");
            Raise("EmptyText");
            Raise("FooterText");
            Raise("NoTypeChip");
            Raise("UnknownChip");
            Raise("IllegalChip");
            Raise("HasIllegal");
            Raise("IllegalHintText");
        }

        private bool MatchFilter(PartRowVm r)
        {
            if (_filter == FilterNoType) return r.IsNoType;
            if (_filter == FilterUnknown) return r.IsUnknown;
            if (_filter == FilterIllegal) return r.IsIllegal;
            return true;
        }

        /// <summary>这个类型算不算合法（白名单里有没有）。行对象和统计都用它，口径必须一致。</summary>
        private bool IsLegalType(string typeName)
        {
            return _whitelist.Contains(typeName);
        }

        private static bool MatchKeyword(PartRowVm r, string kw)
        {
            if (Contains(r.Name, kw)) return true;
            if (Contains(r.Code, kw)) return true;
            if (Contains(r.Kind, kw)) return true;
            if (Contains(r.Config, kw)) return true;
            return false;
        }

        private static bool Contains(string s, string kw)
        {
            return !string.IsNullOrEmpty(s) && s.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void RefreshStats()
        {
            int total = 0, ok = 0, noType = 0, unknown = 0, illegal = 0;

            foreach (PartRowVm r in _allRows)
            {
                total++;
                if (r.IsUnknown) unknown++;
                else if (r.IsNoType) noType++;
                else if (r.IsIllegal) illegal++;
                else ok++;
            }

            Total = total;
            Classified = ok;
            NoTypeCount = noType;
            UnknownCount = unknown;

            Raise("ClassifiedPercent");
            Raise("ClassifiedPercentText");
            Raise("OkWeight");
            Raise("NoTypeWeight");
            Raise("UnknownWeight");
            Raise("IllegalWeight");
            Raise("HintText");
            Raise("NoTypeChip");
            Raise("UnknownChip");
        }

        public string NoTypeChip { get { return "无类型 " + _noType; } }

        #region 零件类型清单（白名单）

        public ObservableCollection<TypeChoiceVm> TypeChoices { get { return _typeChoices; } }

        /// <summary>页头按钮上的小徽标：清单里一共有几个类型</summary>
        public string TypeCountText { get { return _whitelist.Items.Count.ToString(); } }

        /// <summary>
        /// 生成配置时到底会建几个配置、都是哪些。
        /// 这句话是回答"插件凭什么知道哪些类型要生成配置"的 —— 直接摆在界面上，
        /// 而不是让用户去翻 AppData 下的文本文件。
        /// </summary>
        public string GeneratePlanText
        {
            get
            {
                IList<string> items = _whitelist.ConfigItems;
                if (items == null || items.Count == 0) return "当前没有任何类型会生成配置（全部没勾「生成配置」）。";
                return "将生成 " + items.Count + " 个配置：" + string.Join(" / ", ToArray(items));
            }
        }

        /// <summary>清单里出现、但不在白名单里的类型（去重）</summary>
        public IList<string> IllegalTypes
        {
            get
            {
                List<string> list = new List<string>();
                foreach (PartRowVm r in _allRows)
                {
                    if (!r.IsIllegal) continue;
                    string t = r.SelectedType;
                    bool exists = false;
                    foreach (string x in list)
                    {
                        if (string.Equals(x, t, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                    }
                    if (!exists) list.Add(t);
                }
                return list;
            }
        }

        public bool HasIllegal { get { return IllegalCount > 0; } }

        public int IllegalCount
        {
            get
            {
                int n = 0;
                foreach (PartRowVm r in _allRows) if (r.IsIllegal) n++;
                return n;
            }
        }

        public string IllegalChip { get { return "不在清单 " + IllegalCount; } }

        #region 生成报告明细

        private string _reportDetail = "";

        /// <summary>上一次生成的错误/警告全清单（状态栏和结果卡悬停可见）</summary>
        public string ReportDetail
        {
            get { return _reportDetail; }
            private set { Set(ref _reportDetail, value); }
        }

        private void SetReportDetail(ConfigGenReport rep)
        {
            if (rep == null) { ReportDetail = ""; return; }

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (string e in rep.Errors) sb.AppendLine("错误：" + e);
            foreach (string w in rep.Warnings) sb.AppendLine("警告：" + w);
            foreach (string nt in rep.Notes) sb.AppendLine("记录：" + nt);

            ReportDetail = sb.ToString().Trim();
        }

        #endregion

        /// <summary>这些非法类型其实是"合法清单漏了它"，一键补进清单</summary>
        public string IllegalHintText
        {
            get
            {
                IList<string> t = IllegalTypes;
                if (t.Count == 0) return "";
                return "清单里出现了不在类型清单中的值：" + string.Join("、", ToArray(t));
            }
        }

        /// <summary>添加一个类型；返回 false 表示重名或空</summary>
        public bool AddType(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;

            string t = name.Trim();
            if (t.Length == 0) return false;
            if (_whitelist.Contains(t))
            {
                Status("「" + t + "」已经在类型清单里了。", true);
                return false;
            }

            _whitelist.Add(t);
            AfterWhitelistChanged();
            Status("已添加类型「" + t + "」，会为它生成同名配置。", false);
            return true;
        }

        public void RemoveType(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            _whitelist.Remove(name);
            AfterWhitelistChanged();
            Status("已从类型清单删除「" + name + "」。", false);
        }

        public void SetGeneratesConfig(string name, bool value)
        {
            if (string.IsNullOrEmpty(name)) return;
            _whitelist.SetGeneratesConfig(name, value);
            _whitelist.Save();
            Raise("GeneratePlanText");
            Raise("Step2Note");
            Status(value
                ? "「" + name + "」会生成同名配置。"
                : "「" + name + "」不再生成配置（仍算合法类型）。", false);
        }

        public void ResetTypes()
        {
            _whitelist.Reset();
            AfterWhitelistChanged();
            Status("类型清单已恢复出厂默认。", false);
        }

        /// <summary>把清单里那些"不在清单"的值一次性加进白名单</summary>
        public int AddAllIllegalTypes()
        {
            IList<string> list = IllegalTypes;
            int n = 0;
            foreach (string t in list)
            {
                if (_whitelist.Contains(t)) continue;
                _whitelist.Add(t);
                n++;
            }
            if (n > 0) AfterWhitelistChanged();
            Status(n > 0 ? "已把 " + n + " 个类型加进清单。" : "没有需要加入的类型。", false);
            return n;
        }

        private void AfterWhitelistChanged()
        {
            // 下拉选项要跟着变（同一份 ObservableCollection，胶囊菜单会立刻刷新）
            _typeOptions.Clear();
            foreach (string t in _whitelist.Items) _typeOptions.Add(t);

            RebuildTypeChoices();

            // 已有行的"合法/不在清单"判定跟着变，要重新算状态
            foreach (PartRowVm r in _allRows) r.RefreshAll();

            RefreshStats();
            ApplyFilter();
        }

        private void RebuildTypeChoices()
        {
            _typeChoices.Clear();
            foreach (string t in _whitelist.Items)
            {
                string name = t;   // 闭包安全
                _typeChoices.Add(new TypeChoiceVm(name, _whitelist.GeneratesConfig(name),
                    delegate(string n, bool v) { SetGeneratesConfig(n, v); }));
            }

            Raise("GeneratePlanText");
            Raise("TypeCountText");
            Raise("IllegalTypes");
            Raise("IllegalHintText");
            Raise("HasIllegal");
            Raise("IllegalCount");
            Raise("IllegalChip");
            Raise("Step2Note");
        }

        private static string[] ToArray(IList<string> list)
        {
            string[] a = new string[list.Count];
            for (int i = 0; i < list.Count; i++) a[i] = list[i];
            return a;
        }

        #endregion
        public string UnknownChip { get { return "未知 " + _unknown; } }

        #endregion

        #region 小工具

        private void NotifyFlow()
        {
            Raise("Step1Done");
            Raise("Step1Active");
            Raise("Step1Note");
            Raise("Step2Done");
            Raise("Step2Note");
            Raise("Step3Done");
            Raise("Step3Note");
            Raise("PrimaryText");
            Raise("PrimaryEnabled");
            Raise("FooterText");
            Raise("HintText");
            Raise("EmptyText");
            PrimaryCommand.Refresh();
            RescanCommand.Refresh();
            Raise("ShowRescan");
        }

        private void Status(string text, bool error)
        {
            StatusText = text;
            _lastWasError = error;

            Raise("StatusText");
            Raise("StatusIsError");

            // 状态也往插件日志里写一份：用户说"点了没反应"时，这是唯一的线索
            try { AddinLog.Detail("【界面】" + (error ? "！ " : "") + text); }
            catch { }
        }

        private bool _lastWasError;

        public bool StatusIsError { get { return _lastWasError; } }

        private void ShowHelp()
        {
            MessageBox.Show(
                "1. 在 SolidWorks 里打开一个装配体；\n" +
                "2. 点「开始检查」，插件会读出每个零件的【零件类型】属性；\n" +
                "3. 在清单里改掉没填或填错的类型（点类型那一格就能选）；\n" +
                "4. 点「写入 N 项修改」，把改后的值写进零件属性；\n" +
                "5. 点「一键生成配置」，按类型生成装配体配置。\n\n" +
                "合法零件类型清单：%AppData%\\ConvenientToolbox\\whitelist.txt",
                "配置整理 · 使用说明");
        }

        /// <summary>
        /// 扫描过程中让界面画一帧、并处理一次点击。
        /// 等价于 WinForms 的 Application.DoEvents()，但走的是 WPF 自己的消息循环。
        /// </summary>
        private static void Pump()
        {
            DispatcherFrame frame = new DispatcherFrame();

            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(delegate { frame.Continue = false; }));

            Dispatcher.PushFrame(frame);
        }

        #endregion
    }
}
