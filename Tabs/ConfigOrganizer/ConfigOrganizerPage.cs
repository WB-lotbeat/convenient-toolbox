using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Models;
using ConvenientToolbox.UI;
using ConvenientToolbox.UI.Controls;
using ConvenientToolbox.UI.Dialogs;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 「配置整理」功能页面。
    ///
    /// 界面分五段（从上到下）：
    ///   1. 标题区   —— 功能名 + 一句话说明
    ///   2. 文档卡   —— 当前装配体名称、类型、路径（一眼确认操作对象对不对）
    ///   3. 统计卡   —— 总数 / 已归类 / 未填写 / 类型异常 / 子装配，点一下直接筛选
    ///   4. 操作区   —— 检查（先选范围）、合法类型、生成配置、写入属性、搜索、筛选胶囊
    ///   5. 清单表格 —— 类型 / 名称 / 引用配置 / 层级路径，可多选、可排序
    ///
    /// 【布局原则】全部用 TableLayoutPanel 按行分配高度，
    /// 不写死每个控件的绝对坐标，所以窗口放大缩小、各种分辨率下都不会互相遮挡。
    /// </summary>
    public class ConfigOrganizerPage : UserControl
    {
        #region 字段

        private readonly IToolboxHost _host;
        private readonly WhitelistStore _whitelist = new WhitelistStore();

        /// <summary>全量扫描结果</summary>
        private readonly List<PartRecord> _all = new List<PartRecord>();

        /// <summary>当前筛选后要显示的记录</summary>
        private readonly List<PartRecord> _view = new List<PartRecord>();

        /// <summary>
        /// 本次检查认可的合法类型。
        ///
        /// 默认等于「合法零件类型」清单的全文，但「一键检查」前会弹一个勾选面板，
        /// 用户可以临时只勾一部分 —— 没勾的类型这次就算"不在检查范围内"，
        /// 它的零件会被列进「待处理」。
        /// 这样"检查哪些类型"和"哪些类型合法"就解耦了，不必为了查一次就改配置。
        /// </summary>
        private readonly HashSet<string> _legal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string _filter = PartTypeCatalog.All;
        private string _keyword = "";
        private bool _busy;
        private bool _cancelRequested;

        // 顶部文档卡
        private Label _docName;
        private Label _docPath;
        private UiBadge _docBadge;

        // 统计卡
        private StatCard _cardTotal;
        private StatCard _cardClassified;
        private StatCard _cardNoType;
        private StatCard _cardUnknown;
        private StatCard _cardAsm;

        // 操作区
        private UiButton _btnScan;
        private UiButton _btnWhitelist;
        private UiButton _btnGenerate;
        private UiButton _btnCancel;
        private UiButton _btnWrite;
        private UiButton _btnSaveEdits;
        private UiButton _btnRevert;
        private ComboBox _cmbType;
        private TextBox _txtSearch;
        private FlowLayoutPanel _chipPanel;

        // 清单与状态
        private Label _listTitle;
        private DataGridView _grid;
        private Label _empty;
        private Label _footer;
        private Label _status;
        private UiProgressBar _bar;

        #endregion

        public ConfigOrganizerPage(IToolboxHost host)
        {
            _host = host;

            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.AppBg;
            Font = Theme.Body;
            DoubleBuffered = true;
            Padding = new Padding(22, 14, 22, 8);

            BuildUi();
            ResetLegalTypes();       // 尚未检查时，合法类型 = 「合法零件类型」清单全文
            LoadTypeCombo();
            RebuildChips();
            UpdateStats();
            ApplyFilter();

            // 页面从隐藏变可见时刷新一次文档信息（用户可能中途换了文件）
            VisibleChanged += delegate
            {
                if (Visible) RefreshDocument();
            };

            RefreshDocument();
        }

        #region 界面搭建

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Theme.AppBg;
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));   // 标题
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));  // 文档卡
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));   // 统计卡
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));  // 操作区
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 清单
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));   // 状态栏
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildDocCard(), 0, 1);
            root.Controls.Add(BuildStats(), 0, 2);
            root.Controls.Add(BuildActions(), 0, 3);
            root.Controls.Add(BuildListCard(), 0, 4);
            root.Controls.Add(BuildStatusBar(), 0, 5);
        }

        /// <summary>1. 标题区</summary>
        private Control BuildHeader()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Theme.AppBg;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.Margin = new Padding(0, 0, 0, 4);
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));

            HeroPanel left = new HeroPanel();
            left.Dock = DockStyle.Fill;
            left.BackColor = Theme.AppBg;

            Label title = new Label();
            title.Text = "配置整理";
            title.Font = Theme.H1;
            title.ForeColor = Theme.Text;
            title.AutoSize = true;
            title.BackColor = Color.Transparent;   // 透出下面的光带
            title.Location = new Point(0, 0);
            left.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "递归检查装配体全部零部件，按【零件类型】写入属性并生成同名配置";
            sub.Font = Theme.Body;
            sub.ForeColor = Theme.TextSecondary;
            sub.AutoSize = true;
            sub.BackColor = Color.Transparent;
            sub.Location = new Point(2, 30);
            left.Controls.Add(sub);

            UiButton btnRefresh = new UiButton();
            btnRefresh.Text = "重新读取";
            btnRefresh.Style = UiButtonStyle.Ghost;
            btnRefresh.Dock = DockStyle.Fill;
            btnRefresh.Margin = new Padding(0, 2, 0, 14);
            btnRefresh.Click += delegate { RefreshDocument(); };

            t.Controls.Add(left, 0, 0);
            t.Controls.Add(btnRefresh, 1, 0);
            return t;
        }

        /// <summary>2. 文档卡：当前操作对象是谁，必须一眼看清楚</summary>
        private Control BuildDocCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 12);
            card.Padding = new Padding(18, 12, 18, 12);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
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
            _docBadge.Location = new Point(0, 2);
            badgeHost.Controls.Add(_docBadge);

            _docPath = new Label();
            _docPath.Text = "请先打开一个装配体（.SLDASM）";
            _docPath.Font = Theme.Small;
            _docPath.ForeColor = Theme.TextMuted;
            _docPath.Dock = DockStyle.Fill;
            _docPath.TextAlign = ContentAlignment.MiddleLeft;
            _docPath.AutoEllipsis = true;

            t.Controls.Add(_docName, 0, 0);
            t.Controls.Add(badgeHost, 1, 0);
            t.Controls.Add(_docPath, 0, 1);
            t.SetColumnSpan(_docPath, 2);

            card.Controls.Add(t);
            return card;
        }

        /// <summary>3. 统计卡：五个关键数字，点一下就能筛</summary>
        private Control BuildStats()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Theme.AppBg;   // 统计卡直接放在页面底色上
            t.ColumnCount = 5;
            t.RowCount = 1;
            t.Margin = new Padding(0, 0, 0, 12);

            for (int i = 0; i < 5; i++)
            {
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            }

            _cardTotal = MakeStat("零部件总数", Theme.Primary);
            _cardClassified = MakeStat("已归类", Theme.Success);
            _cardNoType = MakeStat("未填写类型", Theme.Warning);
            _cardUnknown = MakeStat("类型异常", Theme.Danger);
            _cardAsm = MakeStat("子装配体", Theme.Info);

            _cardClassified.Click += delegate { SetFilter(PartTypeCatalog.All); };
            _cardNoType.Click += delegate { SetFilter(PartTypeCatalog.NoType); };
            _cardUnknown.Click += delegate { SetFilter(PartTypeCatalog.UnknownType); };
            _cardAsm.Click += delegate
            {
                SetFilter(PartTypeCatalog.SubAssembly);
                SetStatus("正在显示全部子装配体（" + CountSubAssemblies() + " 个）。子装配本体永远不参与压缩，没填类型只会被算作待处理。", false);
            };

            t.Controls.Add(_cardTotal, 0, 0);
            t.Controls.Add(_cardClassified, 1, 0);
            t.Controls.Add(_cardNoType, 2, 0);
            t.Controls.Add(_cardUnknown, 3, 0);
            t.Controls.Add(_cardAsm, 4, 0);

            return t;
        }

        private StatCard MakeStat(string caption, Color accent)
        {
            StatCard c = new StatCard();
            c.Caption = caption;
            c.Accent = accent;
            c.Value = "0";
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(0, 0, 10, 0);
            return c;
        }

        /// <summary>4. 操作区：检查 / 合法类型 / 生成 + 搜索 + 筛选 + 写入</summary>
        private Control BuildActions()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 12);
            card.Padding = new Padding(16, 10, 16, 8);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 1;
            t.RowCount = 3;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // ---- 第一行：主操作按钮 + 搜索框 ----
            TableLayoutPanel row1 = new TableLayoutPanel();
            row1.Dock = DockStyle.Fill;
            row1.BackColor = Color.White;
            row1.ColumnCount = 2;
            row1.RowCount = 1;
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 236));

            FlowLayoutPanel btnFlow = new FlowLayoutPanel();
            btnFlow.Dock = DockStyle.Fill;
            btnFlow.BackColor = Color.White;
            btnFlow.WrapContents = false;
            btnFlow.FlowDirection = FlowDirection.LeftToRight;

            _btnScan = new UiButton();
            _btnScan.Text = "一键检查零件类型";
            _btnScan.Style = UiButtonStyle.Primary;
            _btnScan.Size = new Size(158, 34);
            _btnScan.Margin = new Padding(0, 2, 8, 0);
            _btnScan.Click += delegate { RunScan(); };

            _btnWhitelist = new UiButton();
            _btnWhitelist.Text = "合法零件类型";
            _btnWhitelist.Style = UiButtonStyle.Secondary;
            _btnWhitelist.Size = new Size(132, 34);
            _btnWhitelist.Margin = new Padding(0, 2, 8, 0);
            _btnWhitelist.Click += delegate { OpenWhitelist(); };

            _btnGenerate = new UiButton();
            _btnGenerate.Text = "一键生成配置";
            _btnGenerate.Style = UiButtonStyle.Secondary;
            _btnGenerate.Size = new Size(126, 34);
            _btnGenerate.Margin = new Padding(0, 2, 8, 0);
            _btnGenerate.Click += delegate { GenerateConfigs(); };

            _btnCancel = new UiButton();
            _btnCancel.Text = "停止";
            _btnCancel.Style = UiButtonStyle.Ghost;
            _btnCancel.Size = new Size(64, 34);
            _btnCancel.Margin = new Padding(0, 2, 0, 0);
            _btnCancel.Visible = false;
            _btnCancel.Click += delegate { _cancelRequested = true; };

            btnFlow.Controls.Add(_btnScan);
            btnFlow.Controls.Add(_btnWhitelist);
            btnFlow.Controls.Add(_btnGenerate);
            btnFlow.Controls.Add(_btnCancel);

            Panel searchHost = new Panel();
            searchHost.Dock = DockStyle.Fill;
            searchHost.BackColor = Color.White;

            Label lblSearch = new Label();
            lblSearch.Text = "搜索";
            lblSearch.Font = Theme.Small;
            lblSearch.ForeColor = Theme.TextSecondary;
            lblSearch.AutoSize = false;
            lblSearch.Dock = DockStyle.Left;
            lblSearch.Width = 34;
            lblSearch.TextAlign = ContentAlignment.MiddleLeft;

            _txtSearch = new TextBox();
            _txtSearch.Dock = DockStyle.Fill;
            _txtSearch.Font = Theme.Body;
            _txtSearch.BorderStyle = BorderStyle.FixedSingle;
            _txtSearch.TextChanged += delegate
            {
                _keyword = _txtSearch.Text;
                ApplyFilter();
            };

            Panel searchBox = new Panel();
            searchBox.Dock = DockStyle.Fill;
            searchBox.BackColor = Color.White;
            searchBox.Padding = new Padding(0, 8, 0, 8);
            searchBox.Controls.Add(_txtSearch);
            searchBox.Controls.Add(lblSearch);

            searchHost.Controls.Add(searchBox);

            row1.Controls.Add(btnFlow, 0, 0);
            row1.Controls.Add(searchHost, 1, 0);

            // ---- 第二行：筛选胶囊 ----
            Panel row2 = new Panel();
            row2.Dock = DockStyle.Fill;
            row2.BackColor = Color.White;

            Label lblFilter = new Label();
            lblFilter.Text = "筛选";
            lblFilter.Font = Theme.Small;
            lblFilter.ForeColor = Theme.TextSecondary;
            lblFilter.AutoSize = false;
            lblFilter.Dock = DockStyle.Left;
            lblFilter.Width = 34;
            lblFilter.TextAlign = ContentAlignment.MiddleLeft;

            _chipPanel = new FlowLayoutPanel();
            _chipPanel.Dock = DockStyle.Fill;
            _chipPanel.BackColor = Color.White;
            _chipPanel.WrapContents = true;      // 类型多了自动换行，不会被裁掉
            _chipPanel.AutoScroll = false;
            _chipPanel.FlowDirection = FlowDirection.LeftToRight;

            row2.Controls.Add(_chipPanel);
            row2.Controls.Add(lblFilter);

            // ---- 第三行：就地修改 + 批量写入 ----
            // 左右两栏用表格切分，而不是一条 FlowLayoutPanel 平铺：
            // 控件多了以后 FlowLayout 会互相挤压、右边界被裁掉，表格不会。
            TableLayoutPanel row3 = new TableLayoutPanel();
            row3.Dock = DockStyle.Fill;
            row3.BackColor = Color.White;
            row3.ColumnCount = 2;
            row3.RowCount = 1;
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));

            // —— 左栏：改完清单后一次性写入 ——
            FlowLayoutPanel editFlow = new FlowLayoutPanel();
            editFlow.Dock = DockStyle.Fill;
            editFlow.BackColor = Color.White;
            editFlow.WrapContents = false;
            editFlow.FlowDirection = FlowDirection.LeftToRight;

            _btnSaveEdits = new UiButton();
            _btnSaveEdits.Text = "写入修改";
            _btnSaveEdits.Style = UiButtonStyle.Primary;
            _btnSaveEdits.Size = new Size(120, 32);
            _btnSaveEdits.Margin = new Padding(0, 5, 8, 0);
            _btnSaveEdits.Enabled = false;
            _btnSaveEdits.Click += delegate { WritePending(); };

            _btnRevert = new UiButton();
            _btnRevert.Text = "撤销";
            _btnRevert.Style = UiButtonStyle.Ghost;
            _btnRevert.Size = new Size(60, 32);
            _btnRevert.Margin = new Padding(0, 5, 8, 0);
            _btnRevert.Enabled = false;
            _btnRevert.Click += delegate { RevertEdits(); };

            Label lblEditTip = new Label();
            lblEditTip.Text = "双击「零件类型」单元格可直接改";
            lblEditTip.Font = Theme.Small;
            lblEditTip.ForeColor = Theme.TextMuted;
            lblEditTip.AutoSize = true;
            lblEditTip.Margin = new Padding(0, 12, 0, 0);

            editFlow.Controls.Add(_btnSaveEdits);
            editFlow.Controls.Add(_btnRevert);
            editFlow.Controls.Add(lblEditTip);

            // —— 右栏：把选中的零件统一刷成某一类 ——
            FlowLayoutPanel writeFlow = new FlowLayoutPanel();
            writeFlow.Dock = DockStyle.Fill;
            writeFlow.BackColor = Color.White;
            writeFlow.WrapContents = false;
            writeFlow.FlowDirection = FlowDirection.LeftToRight;

            Label lblWrite = new Label();
            lblWrite.Text = "选中的零件写成：";
            lblWrite.Font = Theme.Body;
            lblWrite.ForeColor = Theme.TextSecondary;
            lblWrite.AutoSize = true;
            lblWrite.Margin = new Padding(0, 12, 8, 0);

            _cmbType = new ComboBox();
            // DropDown（不是 DropDownList）：既能从白名单里选，也能**直接输入新类型**。
            // 用户要求"可以自己规定写入什么样的零件属性，而不是固定那 4 个"。
            _cmbType.DropDownStyle = ComboBoxStyle.DropDown;
            _cmbType.FlatStyle = FlatStyle.Flat;
            _cmbType.Font = Theme.Body;
            _cmbType.Width = 124;
            _cmbType.Margin = new Padding(0, 8, 8, 0);
            _cmbType.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            _cmbType.AutoCompleteSource = AutoCompleteSource.ListItems;

            _btnWrite = new UiButton();
            _btnWrite.Text = "写入";
            _btnWrite.Style = UiButtonStyle.Secondary;
            _btnWrite.Size = new Size(84, 32);
            _btnWrite.Margin = new Padding(0, 5, 8, 0);
            _btnWrite.Click += delegate { WriteSelected(); };

            Label lblTip = new Label();
            lblTip.Text = "Ctrl / Shift 多选";
            lblTip.Font = Theme.Small;
            lblTip.ForeColor = Theme.TextMuted;
            lblTip.AutoSize = true;
            lblTip.Margin = new Padding(0, 12, 0, 0);

            writeFlow.Controls.Add(lblWrite);
            writeFlow.Controls.Add(_cmbType);
            writeFlow.Controls.Add(_btnWrite);
            writeFlow.Controls.Add(lblTip);

            row3.Controls.Add(editFlow, 0, 0);
            row3.Controls.Add(writeFlow, 1, 0);

            t.Controls.Add(row1, 0, 0);
            t.Controls.Add(row2, 0, 1);
            t.Controls.Add(row3, 0, 2);

            card.Controls.Add(t);
            return card;
        }

        /// <summary>5. 清单区：表头 + 表格 + 空状态提示</summary>
        private Control BuildListCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 8);
            card.Padding = new Padding(14, 8, 14, 10);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label();
            title.Text = "零部件清单";
            title.Font = Theme.BodyBold;
            title.ForeColor = Theme.Text;
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;
            _listTitle = title;

            _footer = new Label();
            _footer.Text = "";
            _footer.Font = Theme.Small;
            _footer.ForeColor = Theme.TextMuted;
            _footer.Dock = DockStyle.Fill;
            _footer.TextAlign = ContentAlignment.MiddleRight;

            _grid = BuildGrid();

            _empty = new Label();
            _empty.Text = "还没有数据。点上方「一键检查零件类型」开始扫描。";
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

            t.Controls.Add(title, 0, 0);
            t.Controls.Add(_footer, 1, 0);
            t.Controls.Add(gridHost, 0, 1);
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
            g.AllowUserToOrderColumns = false;
            // 表格不能整体只读——「零件类型」那一列要能直接改。
            // 但下面会把其它列单独设成只读，防止误改名称/路径。
            g.ReadOnly = false;
            g.MultiSelect = true;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = 34;
            g.EnableHeadersVisualStyles = false;
            g.RowTemplate.Height = 30;
            g.Font = Theme.Body;
            g.ScrollBars = ScrollBars.Vertical;

            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.BodyBold;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 0, 0);

            g.DefaultCellStyle.BackColor = Color.White;
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Padding = new Padding(8, 0, 0, 0);
            g.AlternatingRowsDefaultCellStyle.BackColor = Theme.RowAlt;

            g.Columns.Add(MakeColumn("零件类型", 14));
            g.Columns.Add(MakeColumn("名称", 22));
            g.Columns.Add(MakeColumn("引用配置", 14));
            g.Columns.Add(MakeColumn("层级路径", 30));
            g.Columns.Add(MakeColumn("说明", 20));

            // 只有第 0 列（零件类型）可编辑
            g.Columns[0].ReadOnly = false;
            g.Columns[1].ReadOnly = true;
            g.Columns[2].ReadOnly = true;
            g.Columns[3].ReadOnly = true;
            g.Columns[4].ReadOnly = true;

            g.CellEndEdit += GridCellEndEdit;                   // 改完一行 → 记下"待写入"
            g.CellDoubleClick += GridCellDoubleClick;           // 双击 → 直接进编辑
            g.EditingControlShowing += GridEditingControlShowing; // 编辑框挂上白名单自动补全
            g.DataError += delegate { };                        // 编辑时输入异常不要让窗口崩

            g.SelectionChanged += delegate { UpdateFooter(); };

            return g;
        }

        private DataGridViewTextBoxColumn MakeColumn(string header, int fillWeight)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.HeaderText = header;
            c.FillWeight = fillWeight;
            c.SortMode = DataGridViewColumnSortMode.Automatic;
            c.Resizable = DataGridViewTriState.True;
            c.MinimumWidth = 80;
            return c;
        }

        #region 清单内直接改类型

        /// <summary>
        /// 编辑框出现时挂上自动补全。
        /// 输入会提示白名单里的类型，但**不限制**只能填这些值 ——
        /// 用户可以直接敲一个新类型（比如"标准件"），写完再决定要不要加进白名单。
        /// </summary>
        private void GridEditingControlShowing(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            if (_grid.CurrentCell == null || _grid.CurrentCell.ColumnIndex != 0) return;

            TextBox tb = e.Control as TextBox;
            if (tb == null) return;

            AutoCompleteStringCollection src = new AutoCompleteStringCollection();
            foreach (string t in _whitelist.Items) src.Add(t);

            // 清单里已经出现过的"非白名单类型"也作为候选，避免手打时拼错
            foreach (PartRecord r in _all)
            {
                string t = r.EffectiveType;
                if (t.Length == 0) continue;
                if (_whitelist.Contains(t)) continue;
                if (!src.Contains(t)) src.Add(t);
            }

            tb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            tb.AutoCompleteSource = AutoCompleteSource.CustomSource;
            tb.AutoCompleteCustomSource = src;
        }

        /// <summary>双击类型单元格直接进入编辑（不用先选中再按 F2）</summary>
        private void GridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
            _grid.BeginEdit(true);
        }

        /// <summary>编辑结束：比对原值，标记"待写入"，并立刻更新行样式</summary>
        private void GridCellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0) return;

            DataGridViewRow row = _grid.Rows[e.RowIndex];
            PartRecord r = row.Tag as PartRecord;
            if (r == null) return;

            string text = row.Cells[0].Value == null ? "" : row.Cells[0].Value.ToString().Trim();

            // 没改就退出编辑时，格子里放的是「（未填写）」这个占位符。
            // 它不是真实的类型值，必须当空处理，否则会被当成一种新类型写进属性。
            if (text == PartTypeCatalog.NoTypeDisplay) text = "";

            string origin = r.DisplayType == null ? "" : r.DisplayType.Trim();

            if (text.Length == 0)
            {
                r.RevertEdit();
                StyleTypeCell(row);
                RefreshPendingUi();

                if (origin.Length > 0)
                    SetStatus("零件类型不能留空。要清空请到 SolidWorks 属性管理器里删掉该属性。", true);
                return;
            }

            if (string.Equals(text, origin, StringComparison.OrdinalIgnoreCase))
            {
                r.RevertEdit();          // 改回原值 = 等于没改
            }
            else
            {
                r.EditedType = text;     // 记下"待写入"
            }

            StyleTypeCell(row);
            RefreshPendingUi();

            if (r.IsDirty)
            {
                string hint = _whitelist.Contains(text)
                    ? ""
                    : "（不在合法清单内，写入时会问你要不要加进清单）";
                SetStatus("「" + r.Name + "」改为「" + text + "」" + hint + "，点「写入修改」才会落盘。", false);
            }
        }

        /// <summary>按当前状态给一行上色：改过的=蓝底加粗，没填=橙，不在清单=红</summary>
        private void StyleTypeCell(DataGridViewRow row)
        {
            PartRecord r = row.Tag as PartRecord;
            if (r == null) return;

            DataGridViewCell cell = row.Cells[0];
            cell.Value = DisplayOf(r.EffectiveType);

            // 先复位再染色。单元格样式是链式继承的，不复位会把上一行的颜色带过来。
            cell.Style.Font = null;
            cell.Style.ForeColor = Color.Empty;
            row.DefaultCellStyle.BackColor = Color.Empty;

            if (r.IsDirty)
            {
                cell.Style.Font = Theme.BodyBold;
                cell.Style.ForeColor = Theme.Primary;
                row.DefaultCellStyle.BackColor = Theme.PrimarySoft;
                cell.ToolTipText = "已改，还没写入。原值：" + DisplayOf(r.DisplayType);
                return;
            }

            string t = r.EffectiveType;
            if (t.Length == 0) cell.Style.ForeColor = Theme.Warning;
            else if (!IsLegal(t)) cell.Style.ForeColor = Theme.Danger;

            cell.ToolTipText = "";
        }

        private static string DisplayOf(string type)
        {
            return string.IsNullOrEmpty(type) ? PartTypeCatalog.NoTypeDisplay : type;
        }

        /// <summary>
        /// 「说明」列：把"为什么这一行被列出来"一句话写清楚。
        ///
        /// 加这一列是因为之前两种空值长得一模一样：
        ///   · 自定义属性里根本没有【零件类型】→ 要去属性管理器里"新增"；
        ///   · 属性有、但值是空       → 只要填个值。
        /// 用户分不清就会以为"插件没识别到这个零件"，这一列就是给答案的。
        /// </summary>
        private string ExplainOf(PartRecord r)
        {
            if (r == null) return "";

            StringBuilder sb = new StringBuilder();

            if (r.IsDirty)
            {
                sb.Append("已改，待写入");
            }
            else if (!r.Loaded)
            {
                sb.Append("模型未加载，读不到属性");
            }
            else if (!string.IsNullOrEmpty(r.ProbeInfo) && (r.ReadFailed || !r.HasType))
            {
                // 扫描器已经把"查了哪些作用域、结论是什么"写好了，直接用它，
                // 比笼统的"没有零件类型"更有用 —— 出问题时这是唯一能定位的线索。
                sb.Append(r.ProbeInfo);
            }
            else if (r.ReadFailed)
            {
                sb.Append("属性表读取失败，无法判断有没有【零件类型】");
            }
            else if (!r.PropertyExists)
            {
                sb.Append("自定义属性里没有【零件类型】");
            }
            else if (!r.HasType)
            {
                sb.Append("属性存在，值为空");
            }

            if (string.IsNullOrEmpty(r.FilePath))
            {
                if (sb.Length > 0) sb.Append("；");
                sb.Append("虚拟件");
            }

            // 子装配没能展开 = 它内部的零件这一轮没扫到，必须显眼地说出来，
            // 否则用户会以为"插件漏了零件"却查不出原因。
            if (r.IsAssembly && !string.IsNullOrEmpty(r.Note) &&
                r.Note.IndexOf("子装配未展开", StringComparison.Ordinal) >= 0)
            {
                if (sb.Length > 0) sb.Append("；");
                sb.Append("子装配未展开，内部零件可能没扫到");
            }

            if (sb.Length == 0 && r.HasType && !IsLegal(r.EffectiveType))
            {
                sb.Append("不在本次检查范围");
            }

            return sb.ToString();
        }

        /// <summary>待写入（改过但还没落盘）的条数</summary>
        private int PendingCount()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.IsDirty) n++;
            }
            return n;
        }

        private void RefreshPendingUi()
        {
            int n = PendingCount();

            if (_btnSaveEdits != null)
            {
                _btnSaveEdits.Text = n > 0 ? "写入修改 (" + n + ")" : "写入修改";
                _btnSaveEdits.Enabled = n > 0 && !_busy;
            }
            if (_btnRevert != null) _btnRevert.Enabled = n > 0 && !_busy;

            UpdateFooter();
        }

        /// <summary>撤销全部未写入的修改</summary>
        private void RevertEdits()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.IsDirty)
                {
                    r.RevertEdit();
                    n++;
                }
            }

            if (n == 0) return;

            ApplyFilter();
            RefreshPendingUi();
            SetStatus("已撤销 " + n + " 处未写入的修改。", false);
        }

        /// <summary>把清单里改过的类型一次性写进各自的自定义属性</summary>
        private void WritePending()
        {
            if (_busy) return;

            List<PartRecord> pend = new List<PartRecord>();
            foreach (PartRecord r in _all)
            {
                if (r.IsDirty) pend.Add(r);
            }

            if (pend.Count == 0)
            {
                SetStatus("没有待写入的修改。双击清单里的「零件类型」单元格即可直接改。", true);
                return;
            }

            // 收集清单里没有的新类型，问一次要不要入册
            List<string> outside = new List<string>();
            foreach (PartRecord r in pend)
            {
                string t = r.EffectiveType;
                if (t.Length == 0) continue;
                if (_whitelist.Contains(t)) continue;
                if (!ContainsText(outside, t)) outside.Add(t);
            }

            if (outside.Count > 0)
            {
                StringBuilder q = new StringBuilder();
                q.AppendLine("以下类型不在「合法零件类型」清单里：");
                q.AppendLine();
                foreach (string t in outside) q.AppendLine("· " + t);
                q.AppendLine();
                q.Append("加入清单 → 它们算合法类型，生成配置时自动多出同名配置；");
                q.Append("\r\n不加入  → 只写属性，下次检查仍会标成「类型异常」。");

                bool add = MessageForm.ShowChoice(OwnerWindow(), "出现了新的零件类型", q.ToString(), "加入清单", "只写入");
                if (add)
                {
                    foreach (string t in outside) _whitelist.Add(t);
                    LoadTypeCombo();
                }
            }

            int ok;
            int fail;
            List<string> errors;

            SetBusy(true, "正在写入 " + pend.Count + " 个零部件…（每个零件都要存盘，可能比较慢）");

            PropertyWriter.WriteEach(_host, pend, PartTypeCatalog.PropertyName,
                delegate (PartRecord r) { return r.EditedType; },
                out ok, out fail, out errors);

            SetBusy(false, null);
            RebuildChips();
            UpdateStats();
            ApplyFilter();      // 重绑后按最新状态重画，写入成功的行自动退出"待写入"

            SetStatus("写入完成：成功 " + ok + " 个，失败 " + fail + " 个。属性已保存到文件。", fail > 0);
            ShowWriteErrors(fail, errors);
        }

        private static bool ContainsText(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void ShowWriteErrors(int fail, List<string> errors)
        {
            if (fail <= 0 || errors == null || errors.Count == 0) return;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("以下零部件没能写入：");
            sb.AppendLine();
            foreach (string e in errors) sb.AppendLine("· " + e);
            sb.AppendLine();
            sb.Append("常见原因：模型未加载（轻化/压缩件）、文件是只读的、文件被其它程序占用，\r\n" +
                      "或者扫描之后又在 SolidWorks 里改动过装配体 —— 这种情况重新点一次「一键检查」即可。");

            MessageForm.ShowInfo(OwnerWindow(), "部分零部件写入失败", sb.ToString());
        }

        #endregion

        /// <summary>6. 底部状态栏：进度条 + 文字</summary>
        private Control BuildStatusBar()
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Theme.AppBg;

            // 进度条单独放一个左侧小面板里。
            // 不要直接把进度条叠在 Label 上——Label 是实心的，会把它整个盖住。
            Panel barHost = new Panel();
            barHost.Dock = DockStyle.Left;
            barHost.Width = 176;
            barHost.BackColor = Theme.AppBg;

            _bar = new UiProgressBar();
            _bar.Value = 0;
            _bar.Location = new Point(0, 13);
            _bar.Size = new Size(160, 8);
            barHost.Controls.Add(_bar);

            _status = new Label();
            _status.Text = "就绪。";
            _status.Font = Theme.Small;
            _status.ForeColor = Theme.TextSecondary;
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.AutoEllipsis = true;

            // 先加 Fill，再加 Left，这样 Left 先占位、Fill 拿剩余宽度
            p.Controls.Add(_status);
            p.Controls.Add(barHost);
            return p;
        }

        #endregion

        #region 文档信息

        /// <summary>刷新顶部文档卡（同时充当"SolidWorks 连没连上"的冒烟测试）</summary>
        private void RefreshDocument()
        {
            string title;
            string path;
            string kind;
            bool isAssembly;

            bool ok = SwDocService.Describe(_host, out title, out path, out kind, out isAssembly);

            if (!ok)
            {
                _docName.Text = title;
                _docPath.Text = "本功能针对装配体（.SLDASM）工作，请先打开装配体。";
                _docBadge.Text = kind;
                _docBadge.Fill = Theme.WarningSoft;
                _docBadge.TextColor = Theme.Warning;
                SetStatus("未检测到可用的装配体文档。", true);
                return;
            }

            _docName.Text = title;
            _docPath.Text = path;
            _docBadge.Text = kind;

            if (isAssembly)
            {
                _docBadge.Fill = Theme.SuccessSoft;
                _docBadge.TextColor = Theme.Success;
                SetStatus("已连接，可以开始检查。", false);
            }
            else
            {
                _docBadge.Fill = Theme.WarningSoft;
                _docBadge.TextColor = Theme.Warning;
                SetStatus("当前是" + kind + "，本功能只对装配体生效。", true);
            }
        }

        #endregion

        #region 检查 / 筛选

        private void RunScan()
        {
            if (_busy) return;

            // 重新扫描会重建整个清单，没写入的修改会一并丢掉，先问一句
            int pending = PendingCount();
            if (pending > 0)
            {
                bool go = MessageForm.ShowChoice(OwnerWindow(), "还有修改没写入",
                    "清单里有 " + pending + " 处修改还没有写入零件属性。\r\n" +
                    "重新检查会重建清单，这些修改会丢失。\r\n\r\n要继续吗？",
                    "放弃修改，重新检查", "返回");

                if (!go) return;
            }

            // ---- 第一步：先选"这次要检查哪些类型" ----
            // 勾上的类型算合格；没勾的算"不在检查范围内"，它的零件会被列出来。
            // 弹窗里还能直接新增类型 —— 那些类型会同时进「合法零件类型」清单（见下面 added）。
            List<string> picked;
            List<string> added;
            if (!ScanCheckForm.Pick(OwnerWindow(), _whitelist.Items, _legal, out picked, out added)) return;

            // 把弹窗里新加的类型落到磁盘，否则下次检查它们又变成"不在清单里"的异常项
            string addedNote = "";
            if (added != null && added.Count > 0)
            {
                List<string> reallyAdded = new List<string>();
                foreach (string t in added)
                {
                    if (_whitelist.Add(t)) reallyAdded.Add(t);
                }

                if (reallyAdded.Count > 0)
                {
                    LoadTypeCombo();   // 双击改类型时下拉框里要能选到新类型
                    addedNote = " 本次新增 " + reallyAdded.Count + " 种类型并已记入「合法零件类型」：" +
                                string.Join("、", reallyAdded.ToArray()) + "。";
                }
            }

            SetLegalTypes(picked);

            _all.Clear();
            _view.Clear();
            _bar.Value = 0;

            // 清掉上一次的搜索词。不清的话，新扫出来的零件会被旧关键词过滤掉，
            // 表现为"扫到了但清单里看不到"——比漏扫更容易让人误判。
            _keyword = "";
            if (_txtSearch != null) _txtSearch.Text = "";

            BindGrid();
            RebuildChips();
            UpdateStats();

            SetBusy(true, "正在扫描装配体，首次扫描大装配体可能比较慢，请稍候…");

            ScanResult r;
            try
            {
                r = PartScanner.Scan(_host, PartTypeCatalog.PropertyName,
                    delegate (int done, string name)
                    {
                        _bar.Value = (int)(100 - 10000.0 / (done + 100));
                        SetStatus("已扫描 " + done + " 个零部件…（" + name + "）", false);
                        Application.DoEvents();   // 让进度条和文字实时刷新
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                SetBusy(false, null);
                _bar.Value = 0;
                SetStatus("扫描失败：" + ex.Message, true);
                return;
            }

            _all.AddRange(r.Records);
            _bar.Value = r.Success ? 100 : 0;

            SetBusy(false, null);

            // ---- 第二步：只把"待处理"的零件摆进清单 ----
            // 「待处理」= 没填零件类型 + 填了但不在本次勾选范围内。
            // 完全合格的零件不进清单，避免几十上百行里挑那几个错的。
            int bad = CountOf(PartTypeCatalog.Anomaly);

            if (r.Success)
            {
                _filter = PartTypeCatalog.Anomaly;
            }

            RebuildChips();
            UpdateStats();
            ApplyFilter();
            RefreshPendingUi();

            string msg = r.Message;

            if (r.Success && _all.Count > 0)
            {
                if (bad > 0)
                {
                    int noType = CountOf(PartTypeCatalog.NoType);
                    int unknown = CountOf(PartTypeCatalog.UnknownType);
                    int missingProp = CountMissingProperty();
                    int emptyProp = CountEmptyProperty();
                    int readFail = CountReadFailed();

                    // 判定口径只有一条：看「自定义」选项卡里有什么。
                    msg = "检查完成：共 " + _all.Count + " 个零部件，按本次勾选的 " + _legal.Count + " 种类型校验，" +
                          bad + " 个待处理（未填写 " + noType + " 个，不在勾选范围 " + unknown + " 个），已列在清单中。" +
                          "双击「零件类型」单元格可直接改。";

                    // 把"为什么没填"说清楚：属性根本没有 / 有属性但值是空
                    if (missingProp > 0 || emptyProp > 0)
                    {
                        msg += " 其中属性根本不存在 " + missingProp + " 个、属性存在但值为空 " + emptyProp + " 个" +
                               "（清单「说明」列有标注，属性不存在的写入时会自动新增）。";
                    }

                    if (readFail > 0)
                    {
                        msg += " 另有 " + readFail + " 个零件的属性表没读到，无法判断有没有属性，" +
                               "一般是模型没完全加载 —— 建议先全部还原再重新检查。";
                    }
                }
                else
                {
                    msg = "检查完成：共 " + _all.Count + " 个零部件，全部都在本次勾选的 " + _legal.Count + " 种类型内，没有待处理的零件。";
                }
            }

            SetStatus(msg + addedNote, !r.Success);

            // 把"插件读到的东西"和"界面最后显示的东西"写进同一份诊断文件，
            // 出问题时能直接看出是"没扫到"还是"扫到了但被筛掉了"。
            AppendPageDiag(r.DiagPath);
        }

        /// <summary>
        /// 往扫描器写好的诊断文件里追加一段"界面侧"的统计。
        /// 主要用来对照：扫描器看到的零件数 vs 清单里实际显示的零件数。
        /// </summary>
        private void AppendPageDiag(string path)
        {
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine();
                sb.AppendLine("=== 界面统计 ===");
                sb.AppendLine("扫描记录 _all=" + _all.Count +
                              "   清单可见 _view=" + _view.Count +
                              "   当前筛选=" + _filter);
                sb.AppendLine("搜索框 _keyword=[" + (_keyword == null ? "" : _keyword) + "]");
                sb.AppendLine("本次检查范围 _legal=[" + JoinSet(_legal) + "]");
                sb.AppendLine("待处理=" + CountOf(PartTypeCatalog.Anomaly) +
                              "   无类型=" + CountOf(PartTypeCatalog.NoType) +
                              "   类型异常=" + CountOf(PartTypeCatalog.UnknownType) +
                              "   属性不存在=" + CountMissingProperty() +
                              "   属性表读取失败=" + CountReadFailed());
                sb.AppendLine();
                sb.AppendLine("--- 清单前 60 行 ---");

                int i = 0;
                foreach (PartRecord r in _view)
                {
                    if (i >= 60)
                    {
                        sb.AppendLine("…… 还有 " + (_view.Count - 60) + " 行未列出");
                        break;
                    }
                    i++;
                    sb.AppendLine(i + "\t" + r.Name + "\t" + r.EffectiveType + "\t" + r.ProbeInfo);
                }

                System.IO.File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 写诊断失败不能影响主流程
            }
        }

        /// <summary>把一组字符串拼成逗号分隔的文本</summary>
        private static string JoinSet(IEnumerable<string> set)
        {
            if (set == null) return "";
            List<string> list = new List<string>();
            foreach (string s in set)
            {
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
            return string.Join(",", list.ToArray());
        }

        /// <summary>用「合法零件类型」清单全文重置本次检查范围（还没检查过时的默认值）</summary>
        private void ResetLegalTypes()
        {
            _legal.Clear();
            foreach (string t in _whitelist.Items)
            {
                if (!string.IsNullOrEmpty(t)) _legal.Add(t.Trim());
            }
        }

        /// <summary>设置本次检查认可的合法类型（来自检查前的勾选面板）</summary>
        private void SetLegalTypes(IList<string> types)
        {
            _legal.Clear();
            if (types == null) return;

            foreach (string raw in types)
            {
                string t = raw == null ? "" : raw.Trim();
                if (t.Length > 0) _legal.Add(t);
            }
        }

        /// <summary>某个类型是否在本次检查范围内</summary>
        private bool IsLegal(string type)
        {
            if (string.IsNullOrEmpty(type)) return false;
            return _legal.Contains(type.Trim());
        }

        /// <summary>
        /// 取当前页面所在的窗口，作为弹窗的 owner。
        /// UserControl 本身不是窗口，直接传 this 给 ShowDialog 会编译不过；
        /// 拿不到窗口时返回 null，弹窗会挂到当前活动窗口上。
        /// </summary>
        private IWin32Window OwnerWindow()
        {
            return FindForm();
        }

        /// <summary>切换筛选类别，并同步胶囊的选中态</summary>
        private void SetFilter(string filterName)
        {
            _filter = filterName;

            foreach (Control c in _chipPanel.Controls)
            {
                FilterChip chip = c as FilterChip;
                if (chip == null) continue;
                chip.Checked = ((string)chip.Tag == _filter);
            }

            ApplyFilter();
        }

        private void ApplyFilter()
        {
            _view.Clear();

            string kw = (_keyword ?? "").Trim();

            foreach (PartRecord r in _all)
            {
                if (!MatchFilter(r)) continue;
                if (kw.Length > 0 && !MatchKeyword(r, kw)) continue;
                _view.Add(r);
            }

            BindGrid();

            // 「写入修改 (N)」按钮和底部计数跟着一起刷新
            RefreshPendingUi();
        }

        private bool MatchFilter(PartRecord r)
        {
            if (_filter == PartTypeCatalog.All) return true;

            // 「待处理」= 未填写 + 不在本次检查范围内，两类合并显示
            if (_filter == PartTypeCatalog.Anomaly) return IsAnomaly(r);

            // 「子装配体」按文档类型筛，不看属性里填了什么 ——
            // 统计卡上的数字就是按 IsAssembly 数出来的，两边口径必须一致，
            // 否则会出现"卡片写 11 个、点进去一条都没有"。
            if (_filter == PartTypeCatalog.SubAssembly) return r.IsAssembly;

            return Classify(r) == _filter;
        }

        /// <summary>子装配体个数（和统计卡同一个口径）</summary>
        private int CountSubAssemblies()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.IsAssembly) n++;
            }
            return n;
        }

        private bool MatchKeyword(PartRecord r, string kw)
        {
            if (!string.IsNullOrEmpty(r.Name) && r.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(r.FileName) && r.FileName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(r.Hierarchy) && r.Hierarchy.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // 搜类型时用"当前生效值"，这样刚在清单里改过的也能搜到
            string t = r.EffectiveType;
            if (!string.IsNullOrEmpty(t) && t.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>把记录归入六类之一，用于筛选与统计（读的是"当前生效值"，含手工修改）</summary>
        private string Classify(PartRecord r)
        {
            string t = r.EffectiveType;
            if (string.IsNullOrEmpty(t)) return PartTypeCatalog.NoType;
            if (!IsLegal(t)) return PartTypeCatalog.UnknownType;
            return t;
        }

        private int CountOf(string category)
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (category == PartTypeCatalog.All) n++;
                else if (category == PartTypeCatalog.Anomaly) { if (IsAnomaly(r)) n++; }
                else if (Classify(r) == category) n++;
            }
            return n;
        }

        /// <summary>自定义属性里根本没有【零件类型】的条数（模型已加载、且确实问到了属性表的才数）</summary>
        private int CountMissingProperty()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.Loaded && !r.PropertyExists && !r.ReadFailed) n++;
            }
            return n;
        }

        /// <summary>属性表根本没读到、无法判断有没有属性的条数</summary>
        private int CountReadFailed()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.ReadFailed) n++;
            }
            return n;
        }

        /// <summary>属性存在但值是空的条数</summary>
        private int CountEmptyProperty()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.Loaded && r.PropertyExists && !r.HasType) n++;
            }
            return n;
        }

        #endregion

        #region 界面刷新

        private void BindGrid()
        {
            _grid.SuspendLayout();
            _grid.Rows.Clear();

            foreach (PartRecord r in _view)
            {
                int i = _grid.Rows.Add(DisplayOf(r.EffectiveType), r.Name, r.Config, r.Hierarchy, ExplainOf(r));
                DataGridViewRow row = _grid.Rows[i];
                row.Tag = r;

                // 类型列上色交给统一的方法：改过的=蓝底加粗，没填=橙，不在清单=红
                StyleTypeCell(row);

                string tip = r.FilePath;
                if (!string.IsNullOrEmpty(r.Note)) tip = tip + "\r\n备注：" + r.Note;
                row.Cells[3].ToolTipText = tip;
                row.Cells[4].ToolTipText = ExplainOf(r);
            }

            _grid.ClearSelection();
            _grid.ResumeLayout();

            _empty.Visible = (_view.Count == 0);
            if (_view.Count == 0)
            {
                if (_all.Count == 0)
                {
                    _empty.Text = "还没有数据。点上方「一键检查零件类型」开始扫描。";
                }
                else if (_filter == PartTypeCatalog.Anomaly)
                {
                    // 检查后清单默认只显示待处理的零件；这里空了就是要夸一句
                    _empty.Text = "本次检查没有发现待处理的零部件 ——\r\n所有零件要么类型正确，要么就在本次勾选的检查范围内。";
                }
                else
                {
                    _empty.Text = "当前筛选条件下没有零部件。";
                }
                _empty.BringToFront();
            }
            else
            {
                _empty.SendToBack();
            }

            UpdateFooter();
        }

        private void UpdateFooter()
        {
            if (_footer == null) return;

            int pending = PendingCount();

            string text = "显示 " + _view.Count + " / 共 " + _all.Count + " 条 · 已选 " + _grid.SelectedRows.Count + " 项";
            if (pending > 0) text += " · 待写入 " + pending + " 项";

            _footer.Text = text;

            // 检查完自动停在「待处理」，标题上直接标出条数，让人一眼知道还有几个要改
            if (_listTitle != null)
            {
                _listTitle.Text = (_filter == PartTypeCatalog.Anomaly && _all.Count > 0)
                    ? "零部件清单 · 待处理 " + _view.Count + " 项"
                    : "零部件清单";
            }
        }

        private void UpdateStats()
        {
            int total = _all.Count;
            int classified = 0;
            int noType = 0;
            int unknown = 0;
            int asmCount = 0;

            foreach (PartRecord r in _all)
            {
                string c = Classify(r);
                if (c == PartTypeCatalog.NoType) noType++;
                else if (c == PartTypeCatalog.UnknownType) unknown++;
                else classified++;

                if (r.IsAssembly) asmCount++;
            }

            _cardTotal.Value = total.ToString();
            _cardClassified.Value = classified.ToString();
            _cardNoType.Value = noType.ToString();
            _cardUnknown.Value = unknown.ToString();
            _cardAsm.Value = asmCount.ToString();
        }

        private void RebuildChips()
        {
            _chipPanel.SuspendLayout();
            _chipPanel.Controls.Clear();

            AddChip(PartTypeCatalog.All, _all.Count, PartTypeCatalog.All);

            // 只给"本次勾选范围内"的类型出胶囊。
            // 没勾的类型不作为单独分类 —— 它的零件已经归进「类型异常」里了。
            foreach (string t in _whitelist.Items)
            {
                if (!IsLegal(t)) continue;
                AddChip(t, CountOf(t), t);
            }

            AddChip(PartTypeCatalog.NoType, CountOf(PartTypeCatalog.NoType), PartTypeCatalog.NoType);

            int unknown = CountOf(PartTypeCatalog.UnknownType);
            if (unknown > 0)
            {
                AddChip(PartTypeCatalog.UnknownType, unknown, PartTypeCatalog.UnknownType);
            }

            // 「待处理」= 未填写 + 不在规定清单，红色，点一下只看有问题的
            AddChip(PartTypeCatalog.Anomaly, CountOf(PartTypeCatalog.Anomaly), PartTypeCatalog.Anomaly, Theme.Danger);

            _chipPanel.ResumeLayout();
        }

        private void AddChip(string caption, int count, string filterName)
        {
            AddChip(caption, count, filterName, Color.Empty);
        }

        private void AddChip(string caption, int count, string filterName, Color accent)
        {
            FilterChip chip = new FilterChip();
            chip.Caption = caption;
            chip.Count = count;
            chip.Checked = (_filter == filterName);
            chip.Tag = filterName;
            chip.Height = 28;
            if (!accent.IsEmpty) chip.Accent = accent;
            chip.Margin = new Padding(0, 2, 8, 2);

            chip.Click += delegate { SetFilter(filterName); };

            _chipPanel.Controls.Add(chip);
        }

        private void SetStatus(string text, bool isError)
        {
            if (_status == null) return;
            _status.Text = text ?? "";
            _status.ForeColor = isError ? Theme.Danger : Theme.TextSecondary;
        }

        private void SetBusy(bool busy, string text)
        {
            _busy = busy;
            _cancelRequested = false;

            _btnScan.Enabled = !busy;
            _btnWhitelist.Enabled = !busy;
            _btnGenerate.Enabled = !busy;
            _btnWrite.Enabled = !busy;
            _btnCancel.Visible = busy;

            if (_btnSaveEdits != null) _btnSaveEdits.Enabled = !busy && PendingCount() > 0;
            if (_btnRevert != null) _btnRevert.Enabled = !busy && PendingCount() > 0;

            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;

            if (!string.IsNullOrEmpty(text)) SetStatus(text, false);
        }

        #endregion

        #region 业务动作

        private void LoadTypeCombo()
        {
            _cmbType.Items.Clear();
            foreach (string t in _whitelist.Items)
            {
                _cmbType.Items.Add(t);
            }
            if (_cmbType.Items.Count > 0) _cmbType.SelectedIndex = 0;
        }

        private void OpenWhitelist()
        {
            using (WhitelistForm f = new WhitelistForm(_whitelist))
            {
                Form owner = FindForm();
                DialogResult dr = owner != null ? f.ShowDialog(owner) : f.ShowDialog();
                if (dr != DialogResult.OK) return;

                // 合法类型清单变了，本次检查范围跟着重置成新的全文
                ResetLegalTypes();

                LoadTypeCombo();
                RebuildChips();
                UpdateStats();
                ApplyFilter();

                int genCount = _whitelist.ConfigItems.Count;
                SetStatus("合法类型已保存：共 " + _whitelist.Items.Count + " 项，其中 " + genCount + " 项会生成配置。", false);
            }
        }

        private void WriteSelected()
        {
            if (_busy) return;

            List<PartRecord> selected = new List<PartRecord>();
            foreach (DataGridViewRow row in _grid.SelectedRows)
            {
                PartRecord r = row.Tag as PartRecord;
                if (r != null) selected.Add(r);
            }

            if (selected.Count == 0)
            {
                SetStatus("请先在下方清单中选中零件（按住 Ctrl 或 Shift 可多选，Ctrl+A 全选）。", true);
                return;
            }

            // 允许直接输入白名单以外的类型：用户要能自己定义写什么
            string type = (_cmbType.Text == null ? "" : _cmbType.Text).Trim();

            if (type.Length == 0)
            {
                SetStatus("请先填写或选择要写入的零件类型。", true);
                return;
            }

            if (!_whitelist.Contains(type))
            {
                bool add = MessageForm.ShowChoice(OwnerWindow(), "这个类型不在清单里",
                    "「" + type + "」不在「合法零件类型」清单里。\r\n\r\n" +
                    "加入清单 → 算合法类型，生成配置时会自动多出一个「" + type + "」配置；\r\n" +
                    "只写入   → 属性照写，但下次检查仍会被标成「类型异常」。",
                    "加入清单", "只写入");

                if (add)
                {
                    _whitelist.Add(type);
                    LoadTypeCombo();
                    _cmbType.Text = type;
                }
            }

            int ok;
            int fail;
            List<string> errors;

            SetBusy(true, "正在写入 " + selected.Count + " 个零部件…（每个零件都要存盘，可能比较慢）");
            PropertyWriter.Write(_host, selected, PartTypeCatalog.PropertyName, type, out ok, out fail, out errors);
            SetBusy(false, null);

            RebuildChips();
            UpdateStats();
            ApplyFilter();

            SetStatus("写入完成：成功 " + ok + " 个，失败 " + fail + " 个。属性已保存到文件。", fail > 0);
            ShowWriteErrors(fail, errors);
        }

        private void GenerateConfigs()
        {
            if (_busy) return;

            if (_all.Count == 0)
            {
                bool go = MessageForm.ShowChoice(OwnerWindow(), "还没有检查数据",
                    "生成配置前需要先扫描一遍装配体，统计每个零件的零件类型。\r\n现在开始检查吗？",
                    "开始检查", "取消");

                if (!go) return;

                RunScan();
                if (_all.Count == 0) return;
            }

            // ---- 清单里还有没落盘的修改：必须先说清楚 ----
            // 生成配置读的是"文件里的属性值"，不是界面上看到的字。
            // 不提醒的话，用户改完没写入就生成，会觉得"改了没用"。
            int pending = PendingCount();
            if (pending > 0)
            {
                bool writeNow = MessageForm.ShowChoice(OwnerWindow(), "还有修改没写入",
                    "清单里有 " + pending + " 处修改还没有写入零件属性。\r\n" +
                    "生成配置读的是文件里的属性值，不先写入，这些修改不会生效。\r\n\r\n现在先写入吗？",
                    "先写入", "跳过，直接用现有属性");

                if (writeNow)
                {
                    WritePending();
                    if (PendingCount() > 0) return;   // 还有失败的，先别往下走
                }
            }

            // ---- 校验：找出未填写 / 不在「合法零件类型」清单内的零件 ----
            // 注意这里用的是**长期合法清单**，不是本次检查的临时勾选范围 ——
            // 生成配置只会为合法清单里的类型建同名配置，标准必须跟它一致。
            List<PartRecord> bad = new List<PartRecord>();
            foreach (PartRecord r in _all)
            {
                if (IsAnomalyForConfig(r)) bad.Add(r);
            }

            if (bad.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("发现 " + bad.Count + " 个零部件的类型不在「合法零件类型」清单内，或没有填写【零件类型】：");
                sb.AppendLine();

                int shown = 0;
                foreach (PartRecord r in bad)
                {
                    if (shown >= 12) { sb.AppendLine("· …… 还有 " + (bad.Count - shown) + " 个"); break; }
                    string t = string.IsNullOrEmpty(r.EffectiveType) ? "未填写" : ("「" + r.EffectiveType + "」不在清单");
                    if (r.IsAssembly) t = "子装配体，" + t;
                    sb.AppendLine("· " + r.Name + " —— " + t);
                    shown++;
                }

                sb.AppendLine();
                sb.Append("「返回修改」会把这些零部件筛到清单里，双击类型单元格改完、点「写入修改」即可；\r\n" +
                          "「忽略并继续」则这些零件在所有类型配置里都会被压缩，只在默认配置显示。\r\n" +
                          "（子装配体本体永远不压缩，它没填类型只影响校验，不影响生成结果。）");

                bool back = MessageForm.ShowChoice(OwnerWindow(), "存在待处理的零件", sb.ToString(), "返回修改", "忽略并继续");

                if (back)
                {
                    SetFilter(PartTypeCatalog.Anomaly);
                    SetStatus("已筛出 " + bad.Count + " 个待处理零件，双击「零件类型」单元格改完再点「写入修改」。", true);
                    return;
                }
            }

            // ---- 确认单 + 真正执行 ----
            if (!ConfirmGenerate(bad.Count)) return;

            RunGenerate();
        }

        /// <summary>
        /// 需要处理吗？
        /// 判定只看一件事：**「自定义」选项卡里的【零件类型】是什么**。
        ///   没这一项 → 待处理（要新增属性）
        ///   有但值是空 → 待处理（要填值）
        ///   有值但不在本次勾选的范围 → 待处理（类型不对）
        /// 「配置特定」里的内容一概不看 —— 用户要求过，那里存什么都不影响结果。
        /// </summary>
        private bool IsAnomaly(PartRecord r)
        {
            string t = r.EffectiveType;
            if (string.IsNullOrEmpty(t)) return true;
            return !IsLegal(t);
        }

        /// <summary>
        /// 生成配置前的判定：以「合法零件类型」清单为准。
        /// 和 IsAnomaly 的区别是它不看本次检查的临时勾选 ——
        /// 用户可能为了只核对某几类而缩小了检查范围，那些"没勾但确实合法"的零件
        /// 不该在生成配置时被当成异常。
        /// </summary>
        private bool IsAnomalyForConfig(PartRecord r)
        {
            string t = r.EffectiveType;
            if (string.IsNullOrEmpty(t)) return true;
            return !_whitelist.Contains(t);
        }

        /// <summary>
        /// 生成前的确认单：把"哪些配置会被建、每个配置里会显示什么、哪些类型被跳过"
        /// 一次说清楚。生成会直接改文件并保存，点错要手工改回来，所以必须先过这一关。
        /// 返回 true 表示用户点了「开始生成」。
        /// </summary>
        private bool ConfirmGenerate(int anomalyCount)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("将在装配体和各级子装配里生成 / 更新以下配置：");
            sb.AppendLine();
            sb.AppendLine("· 默认 —— 全部解压（" + _all.Count + " 个零部件全部显示）");

            int subCount = 0;
            foreach (PartRecord r in _all)
            {
                if (r.IsAssembly) subCount++;
            }

            // 只处理"勾了生成配置"的类型
            foreach (string t in _whitelist.ConfigItems)
            {
                int n = CountOf(t);
                if (t == PartTypeCatalog.AssemblyType)
                {
                    sb.AppendLine("· " + t + " —— 所有零件压缩，只留装配结构（" + subCount + " 个子装配定位到该配置）");
                }
                else
                {
                    sb.AppendLine("· " + t + " —— 只显示 " + n + " 个" + t + "，其余压缩");
                }
            }

            // 明确告诉用户哪些类型被"关掉"了，避免以为是漏了
            List<string> skipped = new List<string>();
            foreach (string t in _whitelist.Items)
            {
                if (!_whitelist.GeneratesConfig(t)) skipped.Add(t);
            }

            if (skipped.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("以下类型在「合法零件类型」里关掉了「生成配置」，不会建同名配置：");
                sb.AppendLine("· " + string.Join("、", skipped.ToArray()));
                sb.AppendLine("（它们仍是合法类型、不报异常；这些零件只在默认配置里显示）");
            }

            sb.AppendLine();
            sb.AppendLine("★ 清理策略：生成前会先删除各装配体里除「默认」以外的所有配置，再重新建。");
            sb.AppendLine("  默认配置不动；被删的配置本来就要重算显示状态，删掉重建是为了清掉旧的错误状态。");
            sb.AppendLine("  ⚠ 旧配置里除显示状态以外的设置（尺寸变更、配合等）会随配置一起消失，");
            sb.AppendLine("     第一次跑之前请先备份这几个装配体文件。");
            sb.AppendLine();
            sb.AppendLine("配置位置：新配置与「默认」平级（不会变成挂在默认下面的派生配置）。");
            sb.AppendLine("处理规则：自底向上 —— 先给子装配建同名配置，顶层才能把组件切过去；");
            sb.AppendLine("子装配本体永不压缩，只把它在「每个配置下」的参考配置切到同名配置。");
            if (anomalyCount > 0)
            {
                sb.AppendLine("异常零件 " + anomalyCount + " 个：在所有类型配置里压缩，只在默认配置显示。");
            }

            sb.AppendLine();
            sb.Append("「开始生成」会直接修改文件，并在每个装配体处理完后自动保存。\r\n" +
                      "装配体越大耗时越长，中途可以点「取消」，已处理的部分会保留。");

            return MessageForm.ShowChoice(OwnerWindow(), "确认生成配置", sb.ToString(), "开始生成", "返回修改");
        }

        /// <summary>真正执行生成：调用引擎 + 进度条 + 结果报告</summary>
        private void RunGenerate()
        {
            _bar.Value = 0;
            SetBusy(true, "准备生成配置…");

            ConfigGenReport rep;
            try
            {
                rep = ConfigGenerator.Generate(_host, _all, _whitelist.ConfigItems,
                    delegate (int pct, string text)
                    {
                        _bar.Value = pct;
                        SetStatus(text, false);
                        Application.DoEvents();   // 让进度条和文字实时刷新
                    },
                    delegate { return _cancelRequested; });
            }
            catch (Exception ex)
            {
                SetBusy(false, null);
                _bar.Value = 0;
                SetStatus("生成配置失败：" + ex.Message, true);
                return;
            }

            SetBusy(false, null);
            if (rep.Success) _bar.Value = 100;

            // 压缩状态变了之后，扫描时记下的"是否加载 / 属性值"都可能过期，
            // 所以提醒重新检查一次，别拿着旧清单继续操作。
            SetStatus(rep.Message + " 建议点一次「一键检查零件类型」刷新清单。", !rep.Success);

            ShowGenerateReport(rep);
        }

        /// <summary>生成结果的明细弹窗</summary>
        private void ShowGenerateReport(ConfigGenReport rep)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("处理装配体：" + rep.Assemblies + " 个　　子装配引用：" + rep.SubAssemblies + " 处");
            sb.AppendLine("删除旧配置：" + rep.ConfigsDeleted + " 个　　新建配置：" + rep.ConfigsCreated +
                          " 个　　刷新状态：" + rep.ConfigsApplied + " 个配置");
            sb.AppendLine("组件操作：" + rep.ComponentOps + " 次　　耗时：" +
                          ((int)rep.Elapsed.TotalSeconds) + " 秒");

            // 处理子装配时必须逐个激活，激活就会开出文档窗口；这些窗口由插件收尾时统一关掉。
            // 把数量显示出来，用户就不用怀疑"是不是没关干净"。
            if (rep.WindowsClosed > 0)
            {
                sb.AppendLine("已自动关闭：" + rep.WindowsClosed + " 个过程中打开的文档窗口");
            }

            // 关不掉的单独说清楚（有未保存改动、文件被占用等），不要含糊过去
            if (rep.WindowsLeftOpen > 0)
            {
                sb.AppendLine("有 " + rep.WindowsLeftOpen + " 个窗口没能自动关闭，详见下方提示");
            }

            if (!string.IsNullOrEmpty(rep.DefaultConfigName))
            {
                sb.AppendLine("默认配置名：「" + rep.DefaultConfigName + "」");
            }
            sb.AppendLine();

            if (rep.CreatedConfigs.Count > 0)
            {
                sb.AppendLine("新建的配置：");
                int shown = 0;
                foreach (string s in rep.CreatedConfigs)
                {
                    if (shown++ >= 15)
                    {
                        sb.AppendLine("· …… 还有 " + (rep.CreatedConfigs.Count - 15) + " 条");
                        break;
                    }
                    sb.AppendLine("· " + s);
                }
            }
            else
            {
                sb.AppendLine("所有配置都已存在，本次只更新了压缩状态。");
            }

            if (rep.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("需要注意（" + rep.Warnings.Count + " 条）：");
                int wn = 0;
                foreach (string s in rep.Warnings)
                {
                    // 弹窗高度跟着文字走，条数太多会顶出屏幕，这里只列前 8 条
                    if (wn++ >= 8)
                    {
                        sb.AppendLine("· …… 还有 " + (rep.Warnings.Count - 8) + " 条");
                        break;
                    }
                    sb.AppendLine("· " + s);
                }
            }

            if (rep.Errors.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("失败项（" + rep.Errors.Count + " 条）：");
                int en = 0;
                foreach (string s in rep.Errors)
                {
                    if (en++ >= 8)
                    {
                        sb.AppendLine("· …… 还有 " + (rep.Errors.Count - 8) + " 条");
                        break;
                    }
                    sb.AppendLine("· " + s);
                }
            }

            sb.AppendLine();
            sb.Append("接下来建议：切到各个配置看一眼是否正常。\r\n" +
                      "若某个子装配的参考配置没切过去，通常是它的文件里没建成同名配置（只读或被占用），" +
                      "去掉只读后再生成一次即可。");

            MessageForm.ShowInfo(OwnerWindow(), "配置生成结果", sb.ToString());
        }

        #endregion
    }
}
