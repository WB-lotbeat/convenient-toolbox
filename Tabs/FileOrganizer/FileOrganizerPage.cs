using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI;
using ConvenientToolbox.UI.Controls;
using ConvenientToolbox.UI.Dialogs;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 「文件整理」功能页面。
    ///
    /// 界面从上到下六段：
    ///   ① 文档卡   —— 当前总装是谁、在哪、多少个零部件
    ///   ② 目标区   —— 目标顶层文件夹（或就地整理）
    ///   ③ 操作区   —— 检查 / 生成计划 / 开始执行 / 取消
    ///   ④ 统计卡   —— 文件总数 / 将搬运 / 冲突 / 共享 / 未分类 / 预计体积
    ///   ⑤ 清单表格 —— 类型 / 状态 / 文件名 / 目标相对路径 / 说明，可排序、可排除单行
    ///   ⑥ 状态栏   —— 进度条 + 一句话 + 导出 / 打开目标文件夹
    ///
    /// 【模式为什么不在页面上，而是点「生成整理计划」时才问】
    /// 模式决定 Action 写「复制」还是「移动」，它只在"算这份计划"的那一刻起作用。
    /// 常驻在页面上等于让用户随时看到一个不影响任何显示结果的开关 ——
    /// 既占 92px 高度，又制造"改了没反应"的错觉。改成进计划前问一次，选完就体现在表里。
    /// 最后一次的选择会被记住，连续生成两次不用重选。
    ///
    /// 【工程图/明细表/Toolbox 三个勾选已经删了】它们的答案不该由用户当场决定：
    /// 工程图必须跟着模型、明细表跟着装配体、Toolbox 库件默认不搬。
    ///
    /// 【执行阶段做什么】
    /// 「开始执行」→ 确认窗 → Pack and Go 按计划逐个文档指定目标路径 → 真打开目标总装校验引用
    /// →（移动模式）再确认一次 → 删源 → 作废旧计划。
    /// 任何一步失败都中止在"下一步不可逆"之前：复制失败不校验、校验不过不删源。
    /// 会写磁盘的两个入口（「一键保存虚拟/Toolbox 文件」和「开始执行」）都必须是用户显式点的，
    /// 且都要先看到代价说明。
    ///
    /// 【布局原则】全部用 TableLayoutPanel 按行分配高度，不写死绝对坐标，
    /// 窗口放大缩小、换分辨率都不会互相遮挡 —— 和「配置整理」页同一套做法。
    /// </summary>
    public class FileOrganizerPage : UserControl
    {
        #region 字段

        private readonly IToolboxHost _host;

        /// <summary>最近一次检查的结果（生成计划要用它）</summary>
        private FileOrgScanResult _scan;

        /// <summary>最近一次生成的计划</summary>
        private FileOrgPlan _plan;

        /// <summary>
        /// 最近一次执行的结果。它比 _plan 更"真" —— 计划说"要搬 100 个"，
        /// 而它说"实际搬了 98 个、2 个失败、失败原因是……"。
        /// 导出日志时优先给它，因为对账看的是实际做了什么。
        /// </summary>
        private FileOrgExecResult _lastRun;

        /// <summary>最近一次删源的结果（只有移动模式才有）</summary>

        private bool _busy;
        private bool _cancelRequested;

        /// <summary>正在往表格里填数据。填的时候会触发 CellValueChanged，必须挡住，否则会把"排除"勾错</summary>
        private bool _binding;

        private string _filter = FilterAll;

        // 筛选项（和胶囊的 Tag 对应）
        private const string FilterAll = "全部";
        private const string FilterTransfer = "待搬";
        private const string FilterConflict = "冲突";
        private const string FilterShared = "共享";
        private const string FilterUncategorized = "未分类";
        private const string FilterSkip = "跳过";

        // ---- ① 文档卡 ----
        private Label _docName;
        private Label _docPath;
        private UiBadge _docBadge;
        private Label _docCount;

        // ---- ② 目标区（只读：整理基准 = 总装所在目录）----
        private Label _lblBaseDir;

        // ---- ③ 操作区 ----
        private UiButton _btnCheck;
        private UiButton _btnPlan;
        private UiButton _btnRun;
        private UiButton _btnCancel;

        // ---- ④ 统计卡 ----
        private StatCard _cardTotal;
        private StatCard _cardTransfer;
        private StatCard _cardConflict;
        private StatCard _cardShared;
        private StatCard _cardUncategorized;
        private StatCard _cardSize;

        // ---- ⑥ 清单 ----
        private DataGridView _grid;
        private Label _empty;
        private Label _listTitle;
        private Label _listFooter;
        private FlowLayoutPanel _chipPanel;

        // ---- ⑦ 状态栏 ----
        private UiProgressBar _bar;
        private Label _status;
        private UiButton _btnExport;
        private UiButton _btnOpenTarget;

        private ToolTip _tip;

        #endregion

        public FileOrganizerPage(IToolboxHost host)
        {
            _host = host;

            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.AppBg;
            Font = Theme.Body;
            DoubleBuffered = true;
            Padding = new Padding(22, 14, 22, 8);

            BuildUi();

            RebuildChips();
            RefreshStats();
            ApplyFilter();

            // 从隐藏变可见时刷新文档信息（用户可能中途换了总装）
            VisibleChanged += delegate
            {
                if (Visible) RefreshDocument();
            };

            RefreshDocument();
            UpdateActionState();
        }

        #region 界面搭建

        private void BuildUi()
        {
            _tip = new ToolTip();

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Theme.AppBg;
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));   // ① 文档卡
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));   // ② 目标区
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));   // ③ 操作区
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));   // ④ 统计卡
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // ⑤ 清单
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));   // ⑥ 状态栏
            Controls.Add(root);

            root.Controls.Add(BuildDocCard(), 0, 0);
            root.Controls.Add(BuildTargetCard(), 0, 1);
            root.Controls.Add(BuildActionBar(), 0, 2);
            root.Controls.Add(BuildStats(), 0, 3);
            root.Controls.Add(BuildListCard(), 0, 4);
            root.Controls.Add(BuildStatusBar(), 0, 5);
        }

        /// <summary>① 文档卡：当前操作对象是谁，必须一眼看清（弄错对象是最贵的错误）</summary>
        private Control BuildDocCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 10);
            card.Padding = new Padding(18, 10, 18, 10);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 3;
            t.RowCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _docName = new Label();
            _docName.Text = "（未打开文档）";
            _docName.Font = Theme.H2;
            _docName.ForeColor = Theme.Text;
            _docName.Dock = DockStyle.Fill;
            _docName.TextAlign = ContentAlignment.MiddleLeft;
            _docName.AutoEllipsis = true;

            Panel badgeHost = new Panel();
            badgeHost.Dock = DockStyle.Fill;
            badgeHost.BackColor = Color.White;

            _docBadge = new UiBadge();
            _docBadge.Text = "—";
            _docBadge.Location = new Point(0, 3);
            badgeHost.Controls.Add(_docBadge);

            // 组件数单独占一列靠右：这个数字决定"排计划要多久"，用户会先看它
            _docCount = new Label();
            _docCount.Text = "";
            _docCount.Font = Theme.Small;
            _docCount.ForeColor = Theme.TextMuted;
            _docCount.Dock = DockStyle.Fill;
            _docCount.TextAlign = ContentAlignment.MiddleRight;

            _docPath = new Label();
            _docPath.Text = "请先打开一个总装（.SLDASM）";
            _docPath.Font = Theme.Small;
            _docPath.ForeColor = Theme.TextMuted;
            _docPath.Dock = DockStyle.Fill;
            _docPath.TextAlign = ContentAlignment.MiddleLeft;
            _docPath.AutoEllipsis = true;

            t.Controls.Add(_docName, 0, 0);
            t.Controls.Add(badgeHost, 1, 0);
            t.Controls.Add(_docCount, 2, 0);
            t.Controls.Add(_docPath, 0, 1);
            t.SetColumnSpan(_docPath, 3);

            card.Controls.Add(t);
            return card;
        }

        /// <summary>② 目标区：只读显示"整理基准 = 总装所在目录"</summary>
        private Control BuildTargetCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 10);
            card.Padding = new Padding(16, 8, 16, 6);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            Label lbl1 = new Label();
            lbl1.Text = "整理基准目录";
            lbl1.Font = Theme.Body;
            lbl1.ForeColor = Theme.TextSecondary;
            lbl1.Dock = DockStyle.Fill;
            lbl1.TextAlign = ContentAlignment.MiddleLeft;

            _lblBaseDir = new Label();
            _lblBaseDir.Text = "（检查总装后自动显示）";
            _lblBaseDir.Font = Theme.Body;
            _lblBaseDir.ForeColor = Theme.Text;
            _lblBaseDir.Dock = DockStyle.Fill;
            _lblBaseDir.TextAlign = ContentAlignment.MiddleLeft;
            _lblBaseDir.AutoEllipsis = true;
            _lblBaseDir.Margin = new Padding(0, 8, 8, 8);

            _tip.SetToolTip(_lblBaseDir,
                "文件整理以总装所在的文件夹为基准开始，总装本体不动，\r\n只把零部件按规则归位到这个目录下的子文件夹里。");

            t.Controls.Add(lbl1, 0, 0);
            t.Controls.Add(_lblBaseDir, 1, 0);

            card.Controls.Add(t);
            return card;
        }

        /// <summary>④ 操作区：四个按钮排一行。放卡片外面，视觉上像一条工具栏，也省高度</summary>
        private Control BuildActionBar()
        {
            Panel host = new Panel();
            host.Dock = DockStyle.Fill;
            host.BackColor = Theme.AppBg;
            host.Margin = new Padding(0, 0, 0, 8);

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.BackColor = Theme.AppBg;
            flow.WrapContents = false;
            flow.FlowDirection = FlowDirection.LeftToRight;

            _btnCheck = new UiButton();
            _btnCheck.Text = "一键检查总装";
            _btnCheck.Style = UiButtonStyle.Primary;
            _btnCheck.Size = new Size(140, 36);
            _btnCheck.Margin = new Padding(0, 2, 10, 0);
            _btnCheck.Click += delegate { RunCheck(); };

            _btnPlan = new UiButton();
            _btnPlan.Text = "生成整理计划";
            _btnPlan.Style = UiButtonStyle.Secondary;
            _btnPlan.Size = new Size(140, 36);
            _btnPlan.Margin = new Padding(0, 2, 10, 0);
            _btnPlan.Click += delegate { GeneratePlan(); };

            _btnRun = new UiButton();
            _btnRun.Text = "开始执行";
            _btnRun.Style = UiButtonStyle.Primary;
            _btnRun.Size = new Size(110, 36);
            _btnRun.Margin = new Padding(0, 2, 10, 0);
            _btnRun.Enabled = false;
            _btnRun.Click += delegate { RunPlan(); };

            _btnCancel = new UiButton();
            _btnCancel.Text = "取消";
            _btnCancel.Style = UiButtonStyle.Ghost;
            _btnCancel.Size = new Size(70, 36);
            _btnCancel.Margin = new Padding(0, 2, 0, 0);
            _btnCancel.Visible = false;
            _btnCancel.Click += delegate
            {
                _cancelRequested = true;
                SetStatus("正在取消…（当前这一步做完就停；移动模式下不会删任何源文件）", false);
            };

            Label hint = new Label();
            hint.Text = "「生成整理计划」里选复制还是移动 · 执行前会再确认一次";
            hint.Font = Theme.Small;
            hint.ForeColor = Theme.TextMuted;
            hint.AutoSize = true;
            hint.Margin = new Padding(6, 14, 0, 0);

            flow.Controls.Add(_btnCheck);
            flow.Controls.Add(_btnPlan);
            flow.Controls.Add(_btnRun);
            flow.Controls.Add(_btnCancel);
            flow.Controls.Add(hint);

            host.Controls.Add(flow);
            return host;
        }

        /// <summary>⑤ 统计卡：六个数字，一眼知道"这事有多大、有多脏"</summary>
        private Control BuildStats()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Theme.AppBg;
            t.ColumnCount = 6;
            t.RowCount = 1;
            t.Margin = new Padding(0, 0, 0, 8);

            for (int i = 0; i < 6; i++)
            {
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100 / 6f));
            }

            _cardTotal = MakeStat("文件总数", Theme.Primary);
            _cardTransfer = MakeStat("将搬运", Theme.Success);
            _cardConflict = MakeStat("冲突", Theme.Danger);
            _cardShared = MakeStat("共享", Theme.Info);
            _cardUncategorized = MakeStat("未分类", Theme.Warning);
            _cardSize = MakeStat("预计体积", Theme.PrimaryDeep);

            // 点统计卡 = 直接筛到那一类，和「配置整理」的交互保持一致
            _cardTotal.Click += delegate { SetFilter(FilterAll); };
            _cardTransfer.Click += delegate { SetFilter(FilterTransfer); };
            _cardConflict.Click += delegate { SetFilter(FilterConflict); };
            _cardShared.Click += delegate { SetFilter(FilterShared); };
            _cardUncategorized.Click += delegate { SetFilter(FilterUncategorized); };

            t.Controls.Add(_cardTotal, 0, 0);
            t.Controls.Add(_cardTransfer, 1, 0);
            t.Controls.Add(_cardConflict, 2, 0);
            t.Controls.Add(_cardShared, 3, 0);
            t.Controls.Add(_cardUncategorized, 4, 0);
            t.Controls.Add(_cardSize, 5, 0);

            return t;
        }

        private StatCard MakeStat(string caption, Color accent)
        {
            StatCard c = new StatCard();
            c.Caption = caption;
            c.Accent = accent;
            c.Value = "0";
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(0, 0, 8, 0);
            return c;
        }

        /// <summary>⑥ 清单：标题 + 筛选胶囊 + 表格</summary>
        private Control BuildListCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 4);
            card.Padding = new Padding(14, 8, 14, 8);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 3;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _listTitle = new Label();
            _listTitle.Text = "整理计划";
            _listTitle.Font = Theme.BodyBold;
            _listTitle.ForeColor = Theme.Text;
            _listTitle.Dock = DockStyle.Fill;
            _listTitle.TextAlign = ContentAlignment.MiddleLeft;

            _listFooter = new Label();
            _listFooter.Text = "";
            _listFooter.Font = Theme.Small;
            _listFooter.ForeColor = Theme.TextMuted;
            _listFooter.Dock = DockStyle.Fill;
            _listFooter.TextAlign = ContentAlignment.MiddleRight;

            _chipPanel = new FlowLayoutPanel();
            _chipPanel.Dock = DockStyle.Fill;
            _chipPanel.BackColor = Color.White;
            _chipPanel.WrapContents = false;
            _chipPanel.FlowDirection = FlowDirection.LeftToRight;

            _grid = BuildGrid();

            _empty = new Label();
            _empty.Text = "还没有计划。点上方「一键检查总装」，检查完再点「生成整理计划」。";
            _empty.Font = Theme.Body;
            _empty.ForeColor = Theme.TextMuted;
            _empty.BackColor = Color.White;
            _empty.Dock = DockStyle.Fill;
            _empty.TextAlign = ContentAlignment.MiddleCenter;

            Panel gridHost = new Panel();
            gridHost.Dock = DockStyle.Fill;
            gridHost.BackColor = Color.White;
            gridHost.Controls.Add(_grid);
            gridHost.Controls.Add(_empty);
            _empty.BringToFront();

            t.Controls.Add(_listTitle, 0, 0);
            t.Controls.Add(_listFooter, 1, 0);
            t.Controls.Add(_chipPanel, 0, 1);
            t.SetColumnSpan(_chipPanel, 2);
            t.Controls.Add(gridHost, 0, 2);
            t.SetColumnSpan(gridHost, 2);

            card.Controls.Add(t);
            return card;
        }

        private DataGridView BuildGrid()
        {
            DataGridView g = new DataGridView();
            g.Dock = DockStyle.Fill;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.None;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.GridColor = Theme.Divider;
            g.RowHeadersVisible = false;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.AllowUserToOrderColumns = true;
            g.ReadOnly = false;             // 「排除」那一列要能勾
            g.MultiSelect = true;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = 32;
            g.EnableHeadersVisualStyles = false;
            g.RowTemplate.Height = 28;
            g.Font = Theme.Body;
            g.ScrollBars = ScrollBars.Vertical;

            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.BodyBold;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);

            g.DefaultCellStyle.BackColor = Color.White;
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            g.AlternatingRowsDefaultCellStyle.BackColor = Theme.RowAlt;

            // 第一列：排除勾选框。放最左边，因为它决定"这一行要不要执行"
            DataGridViewCheckBoxColumn colEx = new DataGridViewCheckBoxColumn();
            colEx.HeaderText = "排除";
            colEx.Width = 46;
            colEx.MinimumWidth = 46;
            colEx.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            colEx.SortMode = DataGridViewColumnSortMode.NotSortable;
            colEx.FlatStyle = FlatStyle.Standard;
            g.Columns.Add(colEx);

            g.Columns.Add(MakeColumn("类型", 9));
            g.Columns.Add(MakeColumn("状态", 9));
            g.Columns.Add(MakeColumn("文件名", 30));
            g.Columns.Add(MakeColumn("目标相对路径", 42));
            g.Columns.Add(MakeColumn("说明", 44));

            // 除了「排除」，其它列一律只读：计划是算出来的，手改等于让计划和磁盘不一致
            for (int i = 1; i < g.Columns.Count; i++)
            {
                g.Columns[i].ReadOnly = true;
            }

            g.CurrentCellDirtyStateChanged += delegate
            {
                // 勾选框不提交的话，用户点一下要等离开单元格才算数，手感很差
                if (g.IsCurrentCellDirty && g.CurrentCell is DataGridViewCheckBoxCell)
                {
                    g.CommitEdit(DataGridViewDataErrorContexts.Commit);
                }
            };

            g.CellValueChanged += GridCellValueChanged;
            g.SelectionChanged += delegate { UpdateFooter(); };
            g.DataError += delegate { };

            return g;
        }

        private DataGridViewTextBoxColumn MakeColumn(string header, int fillWeight)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.HeaderText = header;
            c.FillWeight = fillWeight;
            c.SortMode = DataGridViewColumnSortMode.Automatic;
            c.Resizable = DataGridViewTriState.True;
            c.MinimumWidth = 70;
            return c;
        }

        /// <summary>⑦ 状态栏：进度条 + 一句话 + 两个收尾按钮</summary>
        private Control BuildStatusBar()
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Theme.AppBg;

            Panel barHost = new Panel();
            barHost.Dock = DockStyle.Left;
            barHost.Width = 176;
            barHost.BackColor = Theme.AppBg;

            _bar = new UiProgressBar();
            _bar.Value = 0;
            _bar.Location = new Point(0, 13);
            _bar.Size = new Size(160, 8);
            barHost.Controls.Add(_bar);

            Panel btnHost = new Panel();
            btnHost.Dock = DockStyle.Right;
            btnHost.Width = 250;
            btnHost.BackColor = Theme.AppBg;

            _btnExport = new UiButton();
            _btnExport.Text = "导出日志";
            _btnExport.Style = UiButtonStyle.Ghost;
            _btnExport.Size = new Size(96, 30);
            _btnExport.Location = new Point(0, 2);
            _btnExport.Click += delegate { ExportLog(); };

            _btnOpenTarget = new UiButton();
            _btnOpenTarget.Text = "打开目标文件夹";
            _btnOpenTarget.Style = UiButtonStyle.Ghost;
            _btnOpenTarget.Size = new Size(140, 30);
            _btnOpenTarget.Location = new Point(104, 2);
            _btnOpenTarget.Click += delegate { OpenTargetFolder(); };

            btnHost.Controls.Add(_btnExport);
            btnHost.Controls.Add(_btnOpenTarget);

            _status = new Label();
            _status.Text = "就绪。先点「一键检查总装」。";
            _status.Font = Theme.Small;
            _status.ForeColor = Theme.TextSecondary;
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.AutoEllipsis = true;

            // 先加 Fill，再加 Left / Right：Dock 的布局顺序决定谁先占位
            p.Controls.Add(_status);
            p.Controls.Add(barHost);
            p.Controls.Add(btnHost);
            return p;
        }

        #endregion

        #region 文档信息

        /// <summary>刷新文档卡（同时也是"SolidWorks 连没连上"的冒烟测试）</summary>
        private void RefreshDocument()
        {
            string title = "（未打开文档）";
            string path = "";
            bool isAssembly = false;

            try
            {
                if (_host != null && _host.SwApp != null)
                {
                    object raw = _host.SwApp.ActiveDoc;
                    SolidWorks.Interop.sldworks.IModelDoc2 doc =
                        raw as SolidWorks.Interop.sldworks.IModelDoc2;

                    if (doc != null)
                    {
                        title = doc.GetTitle();
                        path = doc.GetPathName();
                        // 不能用 doc.GetType()（那是 object.GetType()），用接口转换判断
                        isAssembly = (doc as SolidWorks.Interop.sldworks.IAssemblyDoc) != null;
                    }
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 读取当前文档失败：" + ex.Message);
            }

            _docName.Text = title;

            if (!isAssembly)
            {
                _docPath.Text = "本功能针对装配体（.SLDASM）工作，请先打开总装。";
                _docBadge.Text = "非装配体";
                _docBadge.Fill = Theme.WarningSoft;
                _docBadge.TextColor = Theme.Warning;
                _docCount.Text = "";
                SetStatus("未检测到可用的装配体文档。", true);
                return;
            }

            _docPath.Text = string.IsNullOrEmpty(path) ? "（尚未保存到磁盘）" : path;

            // 基准目录 = 总装所在目录（整理从这里开始，总装本体不动）
            if (_lblBaseDir != null)
            {
                string dir = "";
                try { dir = System.IO.Path.GetDirectoryName(path); } catch { dir = ""; }
                _lblBaseDir.Text = string.IsNullOrEmpty(dir) ? "（尚未保存，无法确定）" : dir;
            }

            _docBadge.Text = "总装";
            _docBadge.Fill = Theme.SuccessSoft;
            _docBadge.TextColor = Theme.Success;

            if (_scan != null && _scan.Success)
            {
                _docCount.Text = "零部件 " + _scan.Records.Count + " 个 / 文件 " + _scan.UniqueFileCount + " 个";
            }
            else
            {
                _docCount.Text = "尚未检查";
            }

            if (string.IsNullOrEmpty(path))
            {
                SetStatus("这个总装还没保存过（没有磁盘路径），无法整理。请先「另存为」。", true);
            }
            else if (!_busy)
            {
                SetStatus("就绪。可以先「一键检查总装」看看有没有干扰项。", false);
            }
        }

        #endregion

        #region 目标区

        /// <summary>
        /// 把已经生成的计划作废（目标路径、就地整理这类输入变了的时候调）。
        /// 【为什么直接清空而不是"下次生成时再重算"】表里显示的是**绝对路径**，
        /// 目标一改，整张表都是错的信息，留在屏幕上就是误导。
        /// 清空只是一次纯计算的结果，重做没有代价。
        /// </summary>
        private void InvalidatePlan()
        {
            if (_busy) return;
            if (_plan == null) return;

            _plan = null;

            // 执行记录也一并清掉：它是照着旧目标算出来的结果，
            // 目标都换了还让人导出这份记录，等于给一张对不上账的表。
            _lastRun = null;

            RebuildChips();
            RefreshStats();
            ApplyFilter();
            UpdateActionState();

            SetStatus("目标已改变，之前的计划作废。请重新点「生成整理计划」。", false);
        }

        /// <summary>读界面上的目标区。目标恒等于总装所在目录，不再让用户选。</summary>
        private FileOrgOptions CollectTargetOptions()
        {
            FileOrgOptions opt = new FileOrgOptions();
            opt.InPlace = true;      // 目标恒等于源目录（总装所在文件夹）
            opt.TargetRoot = "";     // 规划器会忽略它，自动取源目录

            // 「图纸目录」这一项已经从界面上删掉了：绝大多数项目的图纸就在模型旁边，
            // 多一个输入框只会让人以为自己应该填点什么。工程图照旧按"同名同目录"匹配，
            // 匹配不到的就在计划里明确标出来（FileOrgOptions.DrawingFolder 留空即跳过该路搜索）。
            opt.DrawingFolder = "";
            return opt;
        }

        #endregion

        #region 检查

        private void RunCheck()
        {
            if (_busy) return;

            _cancelRequested = false;
            _bar.Value = 0;

            SetBusy(true, "正在扫描总装，首次扫描大装配体可能比较慢，请稍候…");

            FileOrgScanResult result = null;

            try
            {
                // 进度回调里必须 DoEvents：SW 的 COM 调用是同步的，
                // 不主动让出消息循环，进度条和"取消"按钮都不会响应。
                result = FileOrgScanner.Scan(_host,
                    delegate (int done, string name)
                    {
                        _bar.Value = (int)(100 - 10000.0 / (done + 100));
                        SetStatus("已扫描 " + done + " 个零部件…（" + name + "）", false);
                        Application.DoEvents();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 检查时异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                result = null;
            }

            SetBusy(false, null);

            if (result == null)
            {
                _bar.Value = 0;
                SetStatus("检查失败（异常已写入日志）。请重试一次；仍然失败请把日志发给开发者。", true);
                return;
            }

            _bar.Value = result.Success ? 100 : 0;

            // 扫描结果变了，旧计划立刻作废 —— 留着它比清空更危险：
            // 用户会以为表里那些路径是对着"现在这个装配体"算的
            _scan = result;
            _plan = null;

            RefreshDocument();
            RebuildChips();
            RefreshStats();
            ApplyFilter();
            UpdateActionState();

            SetStatus(result.Message, !result.Success || result.ErrorCount > 0);

            if (!result.Success) return;

            // 没发现问题就不弹窗了，弹一个空列表只会让人以为程序出错
            if (result.Issues.Count == 0)
            {
                SetStatus(result.Message + " 可以直接「生成整理计划」。", false);
                return;
            }

            // 弹窗本身也要兜住：它只是"报告"，弹不出来不该阻断"生成计划"
            FileCheckAction action = FileCheckAction.Close;
            try
            {
                action = FileCheckForm.ShowResult(OwnerWindow(), _host, result);
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 检查结果弹窗异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                SetStatus(result.Message + " （结果弹窗没能打开，问题详情已写进日志）", result.ErrorCount > 0);
                return;
            }

            // 【为什么回来后不用刷界面】主界面的清单/统计卡/chips 全部来自 `_plan`，
            // 而这时 `_plan` 一定是 null（弹窗只在刚检查完、还没生成计划时弹）。
            // 用户在弹窗里补的零件类型已经写进 `_scan.Records`，下一步生成计划时自然用新值。
            // 只有状态栏那句话要重说一遍 —— 补完类型后"发现 12 条"可能已经变成"发现 4 条"。
            SetStatus(result.Message, !result.Success || result.ErrorCount > 0);

            if (action == FileCheckAction.Continue) GeneratePlan();
            else if (action == FileCheckAction.SaveExternal) RunExternalize(result);
            else if (action == FileCheckAction.Resolve) RunResolve(result);
        }

        /// <summary>
        /// 「一键还原轻化/压缩」。
        ///
        /// 【为什么这个动作不需要强调风险】它只改内存里的加载状态：不写文件、不改引用、不删东西。
        /// 用户不保存就关掉，改动自动消失。所以确认框只说明"要花点时间"，不说"危险"。
        ///
        /// 【做完为什么重扫】还原之后这些件才读得到【零件类型】，计划里的"未分类"会大幅减少。
        /// 不重扫，用户看到的还是旧结论，会以为按钮没生效。
        /// </summary>
        private void RunResolve(FileOrgScanResult scan)
        {
            if (_busy || scan == null) return;

            int lazy = scan.CountOf("轻化") + scan.CountOf("压缩");

            if (lazy == 0)
            {
                SetStatus("没有轻化或压缩的组件，不需要还原。", false);
                return;
            }

            IModelDoc2 top = ActiveAssembly();

            if (top == null)
            {
                SetStatus("当前激活的不是装配体，无法还原。请先切回总装窗口。", true);
                return;
            }

            string msg =
                "将把 " + lazy + " 个轻化 / 压缩的组件逐层还原成「完全还原」状态。\r\n\r\n" +
                "· 只改内存里的加载状态：不写磁盘、不改任何文件、不改引用；\r\n" +
                "· 大装配体可能要等一会儿（每个件都要真正加载进来）；\r\n" +
                "· 还原之后【零件类型】才读得出来，计划里不会掉进「未分类」；\r\n" +
                "· 做完会自动重新检查一次。\r\n\r\n" +
                "继续吗？";

            if (!MessageForm.ShowChoice(OwnerWindow(), "还原轻化 / 压缩", msg, "开始还原", "取消")) return;

            _cancelRequested = false;
            _bar.Value = 0;
            SetBusy(true, "正在还原…");

            FileOrgResolveResult res = null;

            try
            {
                res = FileOrgResolver.Resolve(top,
                    delegate (int percent, string text)
                    {
                        _bar.Value = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
                        SetStatus(text, false);
                        Application.DoEvents();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 还原异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                res = null;
            }

            SetBusy(false, null);

            if (res == null)
            {
                _bar.Value = 0;
                SetStatus("还原过程出错（异常已写进日志）。", true);
                return;
            }

            _bar.Value = 100;
            SetStatus(res.Message, res.CountFailed > 0);

            ShowResolveReport(res);

            if (!res.Cancelled) RunCheck();
        }

        /// <summary>还原结果：说清"还有多少解不开、为什么"</summary>
        private void ShowResolveReport(FileOrgResolveResult res)
        {
            if (res == null) return;

            StringBuilder sb = new StringBuilder();
            sb.Append(res.Message);
            sb.Append("\r\n\r\n");
            sb.Append("组件总数 ").Append(res.CountTotal)
              .Append(" 个 · 已还原 ").Append(res.CountResolved)
              .Append(" 个 · 仍解不开 ").Append(res.CountFailed).Append(" 个");

            for (int i = 0; i < res.Failed.Count && i < 10; i++)
            {
                sb.Append("\r\n· ").Append(res.Failed[i]);
            }

            if (res.CountFailed > 0)
            {
                sb.Append("\r\n\r\n解不开的件通常有两种原因：父级装配体还是压缩状态，或者它的文件已经不在了。" +
                          "前者多还原几次会自己好；后者要先修复缺失的引用。");
            }

            MessageForm.ShowInfo(OwnerWindow(), "还原结果", sb.ToString());
        }

        /// <summary>
        /// 「一键保存虚拟 / Toolbox 文件」。
        ///
        /// 【为什么要弹确认框】这是整个功能里第一个会写用户磁盘、还会改装配体引用的动作：
        /// 虚拟件会在父装配目录里生成 .SLDPRT / .SLDASM；
        /// Toolbox 件会被复制一份，并且装配体从此指向副本、不再随库更新；
        /// 更重的是 Toolbox 那一步必须**先关闭总装、改完引用再重开**（SW 的硬限制）。
        /// 这些代价必须写在按钮按下之前，而不是事后解释。
        ///
        /// 【做完为什么自动重新检查】虚拟件落盘后，原来的"虚拟件"记录就过时了 ——
        /// 不重扫，计划表还会按老数据算出"这些件搬不走"，用户会以为按钮没生效。
        /// </summary>
        private void RunExternalize(FileOrgScanResult scan)
        {
            if (_busy || scan == null) return;

            int virt = scan.CountOf("虚拟件");
            int tbox = scan.CountOf("Toolbox 件");

            if (virt + tbox == 0)
            {
                SetStatus("没有虚拟件或 Toolbox 件，不需要保存。", false);
                return;
            }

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

            if (!MessageForm.ShowChoice(OwnerWindow(), "保存虚拟件 / Toolbox 件", msg, "开始保存", "取消"))
            {
                return;
            }

            _cancelRequested = false;
            _bar.Value = 0;
            SetBusy(true, "正在保存虚拟件 / Toolbox 件…");

            FileOrgExternalizeResult exp = null;

            try
            {
                exp = FileOrgExternalizer.Run(_host, scan,
                    delegate (int done, int total, string name)
                    {
                        _bar.Value = total <= 0 ? 0 : (int)(done * 100.0 / total);
                        SetStatus("正在处理 " + done + "/" + total + "：" + name, false);
                        Application.DoEvents();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 保存虚拟/Toolbox 件异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                exp = null;
            }

            SetBusy(false, null);

            if (exp == null)
            {
                _bar.Value = 0;
                SetStatus("保存过程出错（异常已写进日志）。请检查是否还有 SolidWorks 对话框没关掉。", true);
                return;
            }

            _bar.Value = exp.Cancelled ? 0 : 100;
            SetStatus(exp.Message, exp.CountFailed > 0);

            ShowExternalizeReport(exp);

            // 落盘之后装配体结构变了（虚拟件有了路径、Toolbox 换了引用），必须重扫。
            // Reopened 也要重扫：总装是重新打开的，之前那份 COM 引用全部作废了。
            if (!exp.Cancelled && (exp.CountSaved > 0 || exp.CountCopied > 0 || exp.Reopened))
            {
                RunCheck();
            }
        }

        /// <summary>把保存结果说清楚：成功几个、失败的是哪几个、为什么失败</summary>
        private void ShowExternalizeReport(FileOrgExternalizeResult exp)
        {
            if (exp == null || exp.Items.Count == 0) return;

            StringBuilder sb = new StringBuilder();
            sb.Append(exp.Message);
            sb.Append("\r\n\r\n");

            int shown = 0;

            foreach (FileOrgExternalizeItem it in exp.Items)
            {
                if (it.Success && !it.Skipped) continue;
                if (shown >= 12)
                {
                    sb.Append("…还有 " + (exp.Items.Count - shown) + " 条，详见日志。\r\n");
                    break;
                }

                sb.Append("· " + it.KindText + "「" + it.Name + "」：" + it.Message + "\r\n");
                shown++;
            }

            if (shown == 0) sb.Append("全部成功。\r\n");

            MessageForm.ShowInfo(OwnerWindow(), "保存结果", sb.ToString());
        }

        #endregion

        #region 执行

        /// <summary>
        /// 「开始执行」—— 整个功能里唯一会写用户磁盘的入口。
        ///
        /// 【顺序】确认（说清代价）→ 保存 → 先建好全部文件夹 → 逐份搬迁 → 存总装 → 校验。
        /// 总装全程开着，不关也不重开；搬一个文件失败就停下，已经搬过的不回滚
        /// （它们在正确的位置上、引用也已经对上了，重新执行会自动跳过）。
        ///
        /// 【为什么执行前还要核对一次当前文档】计划是照着上次检查的总装算的。
        /// 用户完全可能在生成计划之后切到另一个装配体上 —— 那时候按旧计划执行，
        /// 等于把 A 项目的文件按 B 项目的结构搬，是最难查的一类事故。
        /// </summary>
        private void RunPlan()
        {
            if (_busy) return;

            if (_plan == null || !_plan.Success)
            {
                SetStatus("还没有可执行的计划。请先「生成整理计划」。", true);
                return;
            }

            IModelDoc2 top = ActiveAssembly();

            if (top == null)
            {
                SetStatus("当前激活的不是装配体。请先切回总装窗口再执行。", true);
                return;
            }

            string topPath = "";
            try { topPath = top.GetPathName(); }
            catch { topPath = ""; }

            if (_scan == null || !_scan.Success || string.IsNullOrEmpty(_scan.DocumentPath))
            {
                SetStatus("检查结果已经失效，请重新「一键检查总装」再生成计划。", true);
                return;
            }

            if (!string.Equals(topPath, _scan.DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("当前激活的装配体不是生成计划时的那个了。为避免搬错项目，请重新检查并生成计划。", true);
                return;
            }

            if (!FileOrgRunForm.Confirm(OwnerWindow(), _plan)) return;

            // 确认框是模态的，但用户仍可能在它弹出前后切换文档。执行前最后一次核对：
            // 拿到的必须还是同一个总装，否则整份计划就是对着别的项目算的。
            top = ActiveAssembly();

            if (top == null)
            {
                SetStatus("切回总装窗口后再执行。", true);
                return;
            }

            string again = "";
            try { again = top.GetPathName(); }
            catch { again = ""; }

            if (!string.Equals(again, _scan.DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("激活的文档变了，已中止（没有动任何文件）。请切回原总装重新执行。", true);
                return;
            }

            _cancelRequested = false;
            _bar.Value = 0;
            _lastRun = null;

            SetBusy(true, "正在执行…");

            FileOrgExecResult run = null;

            try
            {
                run = FileOrgExecutor.Execute(_host.SwApp, top, _plan,
                    delegate (int percent, string text)
                    {
                        _bar.Value = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
                        SetStatus(text, false);
                        Application.DoEvents();
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 执行异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                run = null;
            }

            SetBusy(false, null);

            _lastRun = run;

            if (run == null)
            {
                _bar.Value = 0;
                SetStatus("执行过程出错（异常已写进日志）。请检查是否有 SolidWorks 对话框没关掉，然后重试。", true);
                return;
            }

            _bar.Value = run.Cancelled ? 0 : 100;
            SetStatus(run.Message, !run.Success);

            ShowRunReport(run);

            if (!run.Success)
            {
                // 失败 / 取消：源文件没动，计划仍然成立，改完可以直接重试
                UpdateActionState();
                return;
            }

            // 搬迁就是终态：文件已经在新位置、引用也跟着改了、总装也存过了，
            // 没有"再删一遍源文件"这一步，也没有"关掉重开"这一步。
            FinishRun(run, run.TopSynced
                ? "整理完成。总装没关过，引用已同步到新位置。"
                : "整理完成，但总装里还有组件指向旧位置 —— 先不要保存或关闭总装，把报告发给我看一下。");
        }

        /// <summary>当前激活的装配体（不是就返回 null）</summary>
        private IModelDoc2 ActiveAssembly()
        {
            try
            {
                if (_host == null || _host.SwApp == null) return null;

                IModelDoc2 doc = _host.SwApp.ActiveDoc as IModelDoc2;
                if (doc == null) return null;

                return (doc as IAssemblyDoc) == null ? null : doc;
            }
            catch { return null; }
        }

        /// <summary>执行结果报告：先说结论，再列未成功的条目（最多 10 条，其余指向日志）</summary>
        private void ShowRunReport(FileOrgExecResult run)
        {
            if (run == null) return;

            StringBuilder sb = new StringBuilder();
            sb.Append(run.Message);
            sb.Append("\r\n\r\n");
            sb.Append("已移动 ").Append(run.CountMoved)
              .Append(" 个 · 不用动 ").Append(run.CountSkipped)
              .Append(" 个 · 失败 ").Append(run.CountFailed).Append(" 个");

            int shown = 0;

            foreach (FileOrgExecItem it in run.Items)
            {
                // 「不用动」的那些不是失败，别混进失败清单里刷屏
                if (it.Success || it.Skipped) continue;
                if (shown >= 10)
                {
                    sb.Append("\r\n…还有更多条目，请看日志里的完整清单。");
                    break;
                }

                sb.Append("\r\n· ").Append(it.FileName).Append("：").Append(it.Message);
                shown++;
            }

            MessageForm.ShowInfo(OwnerWindow(), "执行结果", sb.ToString());
        }

        /// <summary>
        /// 收尾：清掉已经过期的计划和检查结果，把总装打开，刷新界面。
        ///
        /// 【为什么必须作废计划】执行完之后表里那些源路径已经指向不存在的地方了，
        /// 留着它，用户会以为"点一下还能再执行一次"。
        /// </summary>
        private void FinishRun(FileOrgExecResult run, string status)
        {
            _plan = null;
            _scan = null;

            bool reopened = run != null && !string.IsNullOrEmpty(run.TopPath) &&
                            FileOrgVerifier.OpenQuietly(_host.SwApp, run.TopPath);

            RefreshDocument();
            RefreshStats();
            RebuildChips();
            ApplyFilter();
            UpdateActionState();

            // 这里**不自动重扫**：刚点完删除，再弹一个检查结果窗只会让人觉得程序没完没了。
            SetStatus(reopened ? status + "（总装已打开）" : status, !reopened);
        }

        private static string FileNameOf(string path)
        {
            try { return System.IO.Path.GetFileName(path); }
            catch { return path; }
        }

        #endregion

        #region 生成计划

        /// <summary>
        /// 生成整理计划（纯计算，不碰磁盘）。
        ///
        /// 【为什么没有"模式选择"】整理只有一种语义：以总装所在目录为基准，
        /// 先把子文件夹建好、再把子件逐份搬进去（引用跟着走）、存总装、校验。
        /// 以前那个"复制整理 / 移动整理"二选一的弹窗已经删了 ——
        /// 它与"总装不动、就地整理"是矛盾的，留着只会让人选出一个跑不通的组合。
        /// </summary>
        private void GeneratePlan()
        {
            if (_busy) return;

            if (_scan == null || !_scan.Success)
            {
                SetStatus("请先点「一键检查总装」—— 计划是按检查结果算的。", true);
                return;
            }

            FileOrgOptions opt = CollectTargetOptions();

            // 目标恒等于总装所在目录，模式统一为移动整理（复制到子文件夹 + 删源），
            // 不再弹窗问"复制还是移动"。
            opt.Mode = FileOrgMode.Move;

            // 这三项不再问用户，直接按唯一正确的做法定死：
            //   · 工程图跟着模型走，没有"带不带"的余地；
            //   · 物料明细表躺在装配体旁边，跟着装配体走；
            //   · Toolbox 库件默认不搬，真要带走走「一键保存虚拟/Toolbox 文件」。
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
                SetStatus("生成计划时出错：" + ex.Message, true);
                return;
            }

            _plan = plan;

            if (plan == null || !plan.Success)
            {
                RefreshStats();
                ApplyFilter();
                SetStatus(plan == null ? "生成计划失败。" : plan.Message, true);
                return;
            }

            // 说明：目标就是总装所在目录，整理会把子件归位到该目录下的子文件夹
            string suffix = "（整理基准就是总装所在目录，点「开始执行」才会动文件）";

            SetStatus(plan.Message + suffix, plan.CountConflict > 0);

            RefreshStats();
            RebuildChips();
            ApplyFilter();
            UpdateActionState();
        }

        #endregion

        #region 清单显示

        private void RebuildChips()
        {
            if (_chipPanel == null) return;

            _chipPanel.SuspendLayout();
            _chipPanel.Controls.Clear();

            int total = _plan == null ? 0 : _plan.Entries.Count;

            AddChip(FilterAll, total, Theme.Primary);
            AddChip(FilterTransfer, CountFilter(FilterTransfer), Theme.Success);
            AddChip(FilterConflict, CountFilter(FilterConflict), Theme.Danger);
            AddChip(FilterShared, CountFilter(FilterShared), Theme.Info);
            AddChip(FilterUncategorized, CountFilter(FilterUncategorized), Theme.Warning);
            AddChip(FilterSkip, CountFilter(FilterSkip), Theme.TextMuted);

            _chipPanel.ResumeLayout();
        }

        private void AddChip(string caption, int count, Color accent)
        {
            FilterChip chip = new FilterChip();
            chip.Caption = caption;
            chip.Count = count;
            chip.Accent = accent;
            chip.Checked = (caption == _filter);
            chip.Margin = new Padding(0, 2, 6, 0);
            chip.Tag = caption;

            chip.Click += delegate { SetFilter(caption); };

            _chipPanel.Controls.Add(chip);
        }

        private void SetFilter(string filter)
        {
            _filter = filter;

            if (_chipPanel != null)
            {
                foreach (Control c in _chipPanel.Controls)
                {
                    FilterChip chip = c as FilterChip;
                    if (chip == null) continue;
                    chip.Checked = ((string)chip.Tag == _filter);
                }
            }

            ApplyFilter();
        }

        private int CountFilter(string filter)
        {
            if (_plan == null) return 0;

            int n = 0;
            foreach (FileOrgEntry e in _plan.Entries)
            {
                if (MatchFilter(e, filter)) n++;
            }
            return n;
        }

        private void ApplyFilter()
        {
            List<FileOrgEntry> view = new List<FileOrgEntry>();

            if (_plan != null && _plan.Success)
            {
                foreach (FileOrgEntry e in _plan.Entries)
                {
                    if (MatchFilter(e, _filter)) view.Add(e);
                }
            }

            BindGrid(view);
        }

        private bool MatchFilter(FileOrgEntry e, string filter)
        {
            if (e == null) return false;

            switch (filter)
            {
                case FilterTransfer:
                    return e.WillTransfer;
                case FilterConflict:
                    return e.EffectiveAction == FileOrgAction.Conflict;
                case FilterShared:
                    return e.EffectiveAction == FileOrgAction.Shared;
                case FilterUncategorized:
                    return e.IsUncategorized;
                case FilterSkip:
                    return e.EffectiveAction == FileOrgAction.Skip;
                default:
                    return true;
            }
        }

        private void BindGrid(List<FileOrgEntry> view)
        {
            _binding = true;
            _grid.SuspendLayout();
            _grid.Rows.Clear();

            foreach (FileOrgEntry e in view)
            {
                int i = _grid.Rows.Add(e.Excluded, e.KindText, e.ActionText, e.FileName,
                                       e.TargetRelative, e.Reason);

                DataGridViewRow row = _grid.Rows[i];
                row.Tag = e;
                StyleRow(row, e);

                // 完整路径放在悬停提示里：表格里显示相对路径才看得清结构，
                // 但排查问题时需要的是完整路径
                row.Cells[3].ToolTipText = e.SourcePath;
                row.Cells[4].ToolTipText = e.TargetPath;
                row.Cells[5].ToolTipText = e.Reason;
            }

            _grid.ClearSelection();
            _grid.ResumeLayout();
            _binding = false;

            _empty.Visible = view.Count == 0;
            if (view.Count == 0)
            {
                _empty.Text = BuildEmptyText();
                _empty.BringToFront();
            }
            else
            {
                _empty.SendToBack();
            }

            UpdateFooter();
        }

        private string BuildEmptyText()
        {
            if (_plan == null || !_plan.Success)
            {
                return "还没有计划。\r\n点上方「一键检查总装」，检查完再点「生成整理计划」。";
            }

            if (_plan.Entries.Count == 0)
            {
                return "这个总装下没有可整理的文件。\r\n（可能装配体是空的，或者所有件都是虚拟件）";
            }

            if (_filter == FilterConflict)
            {
                return "没有冲突项 —— 目标路径没有撞车，也没有同名不同内容的文件。";
            }

            if (_filter == FilterSkip)
            {
                return "没有被跳过的文件。";
            }

            return "当前筛选条件下没有文件。";
        }

        /// <summary>
        /// 按状态给一行的「状态」单元格上色。
        /// 【为什么只染一格而不是整行】整行染色会把"文件名/路径"也染掉，
        /// 那两列恰恰是最需要看清楚的内容。冲突行例外 —— 那是必须一眼找到的。
        /// </summary>
        private void StyleRow(DataGridViewRow row, FileOrgEntry e)
        {
            FileOrgAction action = e.EffectiveAction;

            DataGridViewCell state = row.Cells[2];
            state.Style.Font = null;
            state.Style.ForeColor = Color.Empty;
            row.DefaultCellStyle.BackColor = Color.Empty;

            switch (action)
            {
                case FileOrgAction.Conflict:
                    state.Style.Font = Theme.BodyBold;
                    state.Style.ForeColor = Theme.Danger;
                    row.DefaultCellStyle.BackColor = Theme.DangerSoft;
                    break;

                case FileOrgAction.Shared:
                    state.Style.ForeColor = Theme.Info;
                    break;

                case FileOrgAction.Skip:
                    state.Style.ForeColor = Theme.TextMuted;
                    break;

                case FileOrgAction.Move:
                    state.Style.ForeColor = Theme.Warning;
                    break;

                default:
                    state.Style.ForeColor = Theme.Success;
                    break;
            }

            // 未分类的零件单独提醒：它们整理完还是得人工挪，越早看见越好
            if (e.IsUncategorized && action != FileOrgAction.Conflict)
            {
                row.Cells[1].Style.ForeColor = Theme.Warning;
            }

            if (e.LongPath)
            {
                row.Cells[4].Style.ForeColor = Theme.Danger;
            }
        }

        private void UpdateFooter()
        {
            if (_listFooter == null || _plan == null) return;

            int shown = _grid.Rows.Count;
            int all = _plan.Entries.Count;

            string text = "显示 " + shown + " / 共 " + all + " 条";
            text += " · 待搬 " + _plan.CountTransfer + " 个（" + FileOrgEntry.SizeTextOf(_plan.TotalBytes) + "）";
            if (_plan.CountConflict > 0) text += " · 冲突 " + _plan.CountConflict;

            _listFooter.Text = text;

            if (_listTitle != null)
            {
                _listTitle.Text = _plan.CountConflict > 0
                    ? "整理计划 · 冲突 " + _plan.CountConflict + " 项待处理"
                    : "整理计划";
            }
        }

        /// <summary>勾/取消「排除」：立刻重算统计，让顶上的数字和表里的勾保持一致</summary>
        private void GridCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_binding) return;
            if (e.RowIndex < 0 || e.ColumnIndex != 0) return;

            DataGridViewRow row = _grid.Rows[e.RowIndex];
            FileOrgEntry entry = row.Tag as FileOrgEntry;
            if (entry == null) return;

            object v = row.Cells[0].Value;
            bool excluded = v != null && v != DBNull.Value && Convert.ToBoolean(v);

            if (entry.Excluded == excluded) return;

            entry.Excluded = excluded;
            if (_plan != null) _plan.Recount();

            StyleRow(row, entry);

            // 状态列的文字会从「复制」变「跳过（已排除）」，得重画这一行
            row.Cells[2].Value = entry.ActionText;

            RefreshStats();
            RebuildChips();
            UpdateFooter();

            // 排除到"一个都不剩"时，「开始执行」应该立刻变灰，而不是等点了才提示
            UpdateActionState();

            if (excluded)
            {
                SetStatus("已排除「" + entry.FileName + "」，本次不处理它。再点一次勾可以恢复。", false);
            }
            else
            {
                SetStatus("已恢复「" + entry.FileName + "」。", false);
            }
        }

        #endregion

        #region 统计 / 按钮状态

        private void RefreshStats()
        {
            if (_plan == null || !_plan.Success)
            {
                _cardTotal.Value = "0";
                _cardTransfer.Value = "0";
                _cardConflict.Value = "0";
                _cardShared.Value = "0";
                _cardUncategorized.Value = "0";
                _cardSize.Value = "—";
                return;
            }

            _cardTotal.Value = _plan.CountTotal.ToString();
            _cardTransfer.Value = _plan.CountTransfer.ToString();
            _cardConflict.Value = _plan.CountConflict.ToString();
            _cardShared.Value = _plan.CountShared.ToString();
            _cardUncategorized.Value = _plan.CountUncategorized.ToString();
            _cardSize.Value = FileOrgEntry.SizeTextOf(_plan.TotalBytes);
        }

        /// <summary>
        /// 按钮可用状态。
        /// 【铁律】忙碌时全部禁用，只留「取消」—— 允许重复点击是"同一次操作跑两遍"的根源，
        /// 在会动文件的场景里，那就是两份文件 + 一半成功一半失败。
        /// </summary>
        private void UpdateActionState()
        {
            bool busy = _busy;
            bool hasScan = _scan != null && _scan.Success;
            bool hasPlan = _plan != null && _plan.Success;

            if (_btnCheck != null)
            {
                _btnCheck.Enabled = !busy;
                _btnCheck.Text = busy ? "正在检查…" : "一键检查总装";
            }

            if (_btnPlan != null) _btnPlan.Enabled = !busy;
            if (_btnCancel != null) _btnCancel.Visible = busy;

            // 执行按钮的可用条件，每一条都是"点了会出事"的拦截：
            //   · 没有计划 / 有冲突 → 不能执行；
            //   · 一份要动的文件都没有 → 点了也只是空跑一遍。
            //
            // 【为什么用 CountPending 而不是 CountTransfer】中断后重跑时，文件已经复制过去了，
            // 计划里那些份会被标成"跳过"，CountTransfer 变成 0 —— 但它们的引用还没改。
            // 只看 CountTransfer 会把按钮灰掉，用户就永远修不完了。
            if (_btnRun != null)
            {
                int pending = _plan != null && _plan.Success ? FileOrgExecutor.CountPending(_plan) : 0;

                bool canRun = !busy && hasPlan &&
                              _plan.CountConflict == 0 &&
                              pending > 0;

                _btnRun.Enabled = canRun;
                _btnRun.Text = busy ? "正在执行…" : "开始执行";

                // 整理会删掉原位置的文件，按钮用红色 —— 颜色本身就是一次提醒。
                UiButtonStyle style = _plan != null ? UiButtonStyle.Danger : UiButtonStyle.Primary;

                if (_btnRun.Style != style)
                {
                    _btnRun.Style = style;
                    _btnRun.Invalidate();
                }

                string tip;
                if (_plan == null || !_plan.Success) tip = "先「生成整理计划」，这里才能执行。";
                else if (_plan.CountConflict > 0) tip = "计划里有冲突，先在清单里筛「冲突」处理掉。";
                else if (pending == 0) tip = "计划里没有需要整理的文件。";
                else tip = "先建好子文件夹 → 复制子件 → 改装配体引用 → 校验 → 你确认后才删原位置的旧文件；任何一步失败都会停下。";

                _tip.SetToolTip(_btnRun, tip);
            }

            if (_btnExport != null) _btnExport.Enabled = hasScan || hasPlan || _lastRun != null;
            if (_btnOpenTarget != null) _btnOpenTarget.Enabled = hasPlan || _lastRun != null;
        }

        private void SetBusy(bool busy, string statusText)
        {
            _busy = busy;

            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
            UpdateActionState();

            if (!string.IsNullOrEmpty(statusText)) SetStatus(statusText, false);
        }

        private void SetStatus(string text, bool warn)
        {
            if (_status == null) return;

            _status.Text = text == null ? "" : text;
            _status.ForeColor = warn ? Theme.Danger : Theme.TextSecondary;
        }

        private IWin32Window OwnerWindow()
        {
            return FindForm();
        }

        #endregion

        #region 导出 / 打开目标文件夹

        /// <summary>
        /// 导出 CSV。
        ///
        /// 【为什么优先导执行记录，而不是计划】计划是"打算做什么"，执行记录是"实际做了什么"。
        /// 用户导出这张表的目的基本只有两个：对账（搬了哪些、哪些失败）、交给同事说明处理过程。
        /// 两者都需要实际结果，而不是事前打算。没有执行记录时才退回导计划。
        ///
        /// 【为什么要写 BOM】不写 UTF-8 BOM，Excel 打开中文全是乱码 —— 这是最常见的"导出坏了"。
        /// 用 new UTF8Encoding(true) 明确写 BOM，别指望默认行为。
        /// </summary>
        private void ExportLog()
        {
            bool hasRun = _lastRun != null;
            bool hasPlan = _plan != null && _plan.Success && _plan.Entries.Count > 0;

            if (!hasRun && !hasPlan)
            {
                SetStatus("还没有计划或执行记录可以导出。", true);
                return;
            }

            string initialDir = hasRun ? _lastRun.RootPath : _plan.TargetRoot;
            if (string.IsNullOrEmpty(initialDir) || !System.IO.Directory.Exists(initialDir))
            {
                initialDir = hasPlan ? _plan.SourceRoot : "";
            }

            string defaultName = hasRun
                ? "文件整理执行记录-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv"
                : "文件整理计划-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv";

            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = hasRun ? "导出执行记录" : "导出整理计划";
                dlg.Filter = "CSV 文件（Excel 可打开）|*.csv|文本文件|*.txt";
                dlg.FileName = defaultName;
                if (!string.IsNullOrEmpty(initialDir)) dlg.InitialDirectory = initialDir;

                if (dlg.ShowDialog(OwnerWindow()) != DialogResult.OK) return;

                try
                {
                    int rows = hasRun ? WriteRunCsv(dlg.FileName) : WriteCsv(dlg.FileName);
                    SetStatus("已导出：" + dlg.FileName + "（" + rows + " 行）", false);
                }
                catch (Exception ex)
                {
                    AddinLog.Write("文件整理 · 导出失败：" + ex.Message);
                    SetStatus("导出失败：" + ex.Message, true);
                }
            }
        }

        /// <summary>执行记录：每份文件的实际结果 + 校验结论 + 删源结果</summary>
        private int WriteRunCsv(string file)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("文件名,类型,结果,源路径,目标路径,说明");

            foreach (FileOrgExecItem it in _lastRun.Items)
            {
                sb.Append(Csv(it.FileName)).Append(',');
                sb.Append(Csv(FileOrgEntry.KindTextOf(it.Kind))).Append(',');
                sb.Append(Csv(it.Status)).Append(',');
                sb.Append(Csv(it.SourcePath)).Append(',');
                sb.Append(Csv(it.TargetPath)).Append(',');
                sb.Append(Csv(it.Message));
                sb.AppendLine();
            }

            // 失败清单单独再列一遍：混在明细里时，用户得自己一行行找哪些是红的
            foreach (FileOrgExecItem it in _lastRun.Items)
            {
                if (it.Success) continue;

                sb.AppendLine();
                sb.Append(Csv("失败明细")).Append(',').Append(Csv(it.FileName)).Append(',')
                  .Append(Csv(it.Status)).Append(',').Append(Csv(it.SourcePath)).Append(',')
                  .Append(Csv(it.TargetPath)).Append(',').Append(Csv(it.Message));
            }

            sb.AppendLine();
            sb.AppendLine("汇总," + _lastRun.Message.Replace("\r", " ").Replace("\n", " "));

            if (_lastRun.Verify != null)
            {
                sb.AppendLine("引用校验," + _lastRun.Verify.Message.Replace("\r", " ").Replace("\n", " "));
            }


            System.IO.File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));

            return _lastRun.Items.Count;
        }

        private int WriteCsv(string file)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("类型,状态,文件名,源路径,目标相对路径,目标完整路径,零件类型,引用次数,大小(字节),说明");

            foreach (FileOrgEntry e in _plan.Entries)
            {
                sb.Append(Csv(e.KindText)).Append(',');
                sb.Append(Csv(e.ActionText)).Append(',');
                sb.Append(Csv(e.FileName)).Append(',');
                sb.Append(Csv(e.SourcePath)).Append(',');
                sb.Append(Csv(e.TargetRelative)).Append(',');
                sb.Append(Csv(e.TargetPath)).Append(',');
                sb.Append(Csv(e.PartType)).Append(',');
                sb.Append(e.RefCount).Append(',');
                sb.Append(e.Size).Append(',');
                sb.Append(Csv(e.Reason));
                sb.AppendLine();
            }

            // 末尾补一段汇总：单独打开 CSV 时不用再去别处找"一共多少"
            sb.AppendLine();
            sb.AppendLine("汇总,文件总数," + _plan.CountTotal + ",将搬运," + _plan.CountTransfer +
                          ",冲突," + _plan.CountConflict + ",共享," + _plan.CountShared +
                          ",未分类," + _plan.CountUncategorized +
                          ",预计体积," + FileOrgEntry.SizeTextOf(_plan.TotalBytes));

            System.IO.File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));

            return _plan.Entries.Count;
        }

        /// <summary>CSV 字段转义：有逗号/引号/换行就整体加引号，内部引号翻倍</summary>
        private static string Csv(string value)
        {
            string s = value == null ? "" : value;

            if (s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 ||
                s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0)
            {
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            }

            return s;
        }

        private void OpenTargetFolder()
        {
            string path = "";

            if (_lastRun != null) path = _lastRun.RootPath;
            if (string.IsNullOrEmpty(path) && _plan != null && _plan.Success) path = _plan.TargetRoot;
            if (string.IsNullOrEmpty(path) && _scan != null && _scan.Success) path = _scan.SourceRoot;

            if (string.IsNullOrEmpty(path))
            {
                SetStatus("还没有可打开的目标文件夹。", true);
                return;
            }

            if (!System.IO.Directory.Exists(path))
            {
                SetStatus("目标文件夹还不存在：" + path + "（执行整理时会自动创建）", true);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 打开目标文件夹失败：" + ex.Message);
                SetStatus("打开文件夹失败：" + ex.Message, true);
            }
        }

        #endregion
    }
}
