using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>用户在检查结果弹窗里选了什么</summary>
    public enum FileCheckAction
    {
        /// <summary>关掉弹窗，什么都不做</summary>
        Close,

        /// <summary>带着这些问题继续，去生成整理计划</summary>
        Continue,

        /// <summary>先把虚拟件 / Toolbox 件存成外部文件（会写磁盘、会改装配体引用）</summary>
        SaveExternal,

        /// <summary>把轻化/压缩的组件逐层还原（只改文档状态，不写磁盘）</summary>
        Resolve
    }

    /// <summary>
    /// 「一键检查总装」的结果弹窗。
    ///
    /// 【为什么单独做一个弹窗，而不是把问题刷到主界面】检查出来的东西是"动手之前的体检报告"：
    /// 有几件轻化、几件虚拟、几个文件丢了、几个类型没填。这些必须在生成计划**之前**看完，
    /// 因为计划是照着这份报告算的 —— 报告里说"有 30 个没填类型"，
    /// 计划里就会有 30 个进「未分类」，用户提前知道，就不会觉得是程序放错了。
    ///
    /// 【这一版修过两个真问题，别改回去】
    ///   1. 按钮曾用「绝对坐标 + Anchor=Right」摆放。WinForms 在 Controls.Add 那一刻
    ///      是按父面板的**默认尺寸**（Panel 是 200×100）算锚定距离的，等面板真撑到 800 多像素，
    ///      按钮被推到窗口右边外面 —— 表现出来就是"弹窗关不掉"。
    ///      现在全部改成 TableLayoutPanel 按行/列分配，一个绝对坐标都不用，也没有 Anchor。
    ///   2. 说明文字原来是单行、超长被截断，用户看不懂"这到底是什么问题"。
    ///      现在说明列自动换行，并且标题下面按「级别 + 类别」列出条数
    ///      （例如"必处理 22 条：打开状态 22"），一眼知道问题属于哪一类、有没有异常。
    ///
    /// 【底部五个按钮分别是什么】
    ///   · 一键还原轻化/压缩 —— 逐层把组件还原成完全还原状态，只改文档状态、不写磁盘；
    ///   · 填写零件类型 —— 把"没填/填错类型"的零件列出来，就地写进自定义属性并保存
    ///     （这是用户要求加的：以前只能跳去「配置整理」补，来回两次重扫太麻烦）；
    ///   · 一键保存虚拟/Toolbox 文件 —— 把"没有外部文件、搬不走"的件落盘到父装配体目录，
    ///     这是唯一会改装配体引用的动作，所以只在真有这类件时才可点；
    ///   · 仍然继续（生成计划）—— 带着剩下的问题往下走；
    ///   · 关闭。
    /// 每个按钮在"没得做"时都是灰的，并且鼠标悬停会说明为什么不能点 ——
    /// 摆一个点了没反应的按钮，比什么都不摆更糟。
    /// </summary>
    public class FileCheckForm : UiDialogForm
    {
        private const int Pad = 22;

        /// <summary>表格最多显示多少行。再多就滚，别把弹窗撑到屏幕外面</summary>
        private const int MaxRows = 400;

        private FileCheckAction _action = FileCheckAction.Close;

        /// <summary>提示框要留成字段：局部变量会被 GC 收掉，ToolTip 随之失效</summary>
        private ToolTip _tip;

        private readonly IToolboxHost _host;

        /// <summary>报告数据。补完零件类型后会就地重跑检查、把新结论写回这个对象</summary>
        private readonly FileOrgScanResult _result;

        private Label _lblTitle;
        private Label _lblSummary;
        private Label _lblWarn;
        private DataGridView _grid;
        private UiButton _btnResolve;
        private UiButton _btnSave;
        private UiButton _btnType;

        /// <summary>可填类型的零件总数（按文件去重）—— 为 0 时「填写零件类型」才真的没得做</summary>
        private int _typeTotalCount;

        private FileCheckForm(IToolboxHost host, FileOrgScanResult result)
        {
            _host = host;
            _result = result;

            int rows = result == null ? 0 : result.Issues.Count;

            // 行高按"每条一行、长说明会折成两行"估：30 起步，上限 430，免得超出屏幕
            int gridHeight = rows * 30 + 40;
            if (gridHeight < 190) gridHeight = 190;
            if (gridHeight > 430) gridHeight = 430;

            const int width = 1060;

            // 108 标题区 + 表格 + 34 图例 + 64 按钮行 + 32 内边距/描边
            // 按钮行给 64 而不是贴着 54：上一次 FileOrgPlanForm 就是贴着算，按钮下半截被窗口裁掉
            ClientSize = new Size(width, 110 + gridHeight + 34 + 64 + 32);

            BuildUi(result, gridHeight);
        }

        /// <summary>
        /// 显示检查结果，返回用户选了什么。
        /// owner 允许为 null（页面还没挂到窗口上时）。
        /// </summary>
        public static FileCheckAction ShowResult(IWin32Window owner, IToolboxHost host, FileOrgScanResult result)
        {
            if (result == null) return FileCheckAction.Close;

            using (FileCheckForm f = new FileCheckForm(host, result))
            {
                if (owner != null) f.ShowDialog(owner);
                else f.ShowDialog();

                return f._action;
            }
        }

        /// <summary>
        /// Esc 一律关闭。
        ///
        /// 【为什么不用基类那个 OnKeyDown】无边框弹窗没有系统标题栏的 ✕，
        /// 一旦按钮出任何意外（上一版就是被 Anchor 推到窗口外），用户就没有任何出口，
        /// 只能去任务管理器结束 SolidWorks。这里用 ProcessCmdKey 兜死：
        /// 不管焦点在表格里还是按钮上，Esc 一定关得掉。
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void BuildUi(FileOrgScanResult result, int gridHeight)
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Color.White;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.Padding = new Padding(Pad, 14, Pad, 12);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, gridHeight));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(result), 0, 0);
            root.Controls.Add(BuildGrid(result), 0, 1);
            root.Controls.Add(BuildNote(), 0, 2);
            root.Controls.Add(BuildButtons(result), 0, 3);
        }

        /// <summary>标题 + 按级别分类的条数 + 右上角关闭叉</summary>
        private Control BuildHeader(FileOrgScanResult result)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));

            // 标题和汇总文字用表格分两行，不用绝对坐标 —— 绝对坐标 + Anchor 会被父容器的
            // "默认尺寸"坑到（见类注释第 1 条）
            TableLayoutPanel textHost = new TableLayoutPanel();
            textHost.Dock = DockStyle.Fill;
            textHost.BackColor = Color.White;
            textHost.ColumnCount = 1;
            textHost.RowCount = 2;
            textHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            textHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            textHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label();
            _lblTitle = title;
            title.Text = "检查结果：共 " + result.Issues.Count + " 条";
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;

            Label summary = new Label();
            _lblSummary = summary;
            summary.Text = BuildSummary(result);
            summary.Font = Theme.Small;
            summary.ForeColor = Theme.TextSecondary;
            summary.Dock = DockStyle.Fill;
            summary.TextAlign = ContentAlignment.TopLeft;

            textHost.Controls.Add(title, 0, 0);
            textHost.Controls.Add(summary, 0, 1);

            // 关闭叉：无边框窗口没有系统标题栏，必须自己给一个"一眼能找到的出口"。
            // 上一版就是缺了它、加上按钮被挤出窗口，用户只能去任务管理器结束进程。
            Panel closeHost = new Panel();
            closeHost.Dock = DockStyle.Fill;
            closeHost.BackColor = Color.White;

            UiButton btnX = new UiButton();
            btnX.Text = "×";
            btnX.Style = UiButtonStyle.Ghost;
            btnX.ShowShadow = false;
            btnX.Font = Theme.H2;
            btnX.Dock = DockStyle.Top;
            btnX.Height = 28;
            btnX.Click += delegate { Close(); };

            closeHost.Controls.Add(btnX);

            t.Controls.Add(textHost, 0, 0);
            t.Controls.Add(closeHost, 1, 0);

            return t;
        }

        private Control BuildGrid(FileOrgScanResult result)
        {
            DataGridView g = new DataGridView();
            _grid = g;
            g.Dock = DockStyle.Fill;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.None;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.GridColor = Theme.Divider;
            g.RowHeadersVisible = false;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.ReadOnly = true;
            g.MultiSelect = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = 30;
            g.EnableHeadersVisualStyles = false;
            g.RowTemplate.Height = 26;
            g.Font = Theme.Body;
            g.ScrollBars = ScrollBars.Vertical;

            // 说明列必须整段看得见：这是用户唯一能读懂"这到底是什么问题"的地方。
            // 之前是单行截断，长句变成"…移动/复制…"，等于什么都没说。
            g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
            g.DefaultCellStyle.WrapMode = DataGridViewTriState.True;

            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.BodyBold;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.TableHead;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextSecondary;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;

            g.DefaultCellStyle.BackColor = Color.White;
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Padding = new Padding(6, 4, 4, 4);
            g.AlternatingRowsDefaultCellStyle.BackColor = Theme.RowAlt;

            g.Columns.Add(MakeColumn("级别", 7));
            g.Columns.Add(MakeColumn("类别", 12));
            g.Columns.Add(MakeColumn("对象", 26));
            g.Columns.Add(MakeColumn("说明与建议", 55));

            g.DataError += delegate { };

            FillGrid(g, result);
            return g;
        }

        private DataGridViewTextBoxColumn MakeColumn(string header, int fillWeight)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.HeaderText = header;
            c.FillWeight = fillWeight;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.Resizable = DataGridViewTriState.True;
            c.MinimumWidth = 56;
            return c;
        }

        /// <summary>一行图例：三种级别各自什么意思，先把话说明白；右侧留一格给"有必处理项"的提醒</summary>
        private Control BuildNote()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));

            Label note = new Label();
            // 【措辞要准】「一键还原轻化/压缩」只改内存状态、不写盘，不能笼统写成"按钮都会写磁盘"。
            // 会写盘的只有两个：填写零件类型（改自定义属性）、一键保存虚拟/Toolbox 文件（生成外部文件改引用）。
            note.Text = "必处理 = 不解决会搬坏文件 ｜ 提醒 = 可以先继续 ｜ 提示 = 仅告知　·　" +
                        "「填写零件类型」「一键保存虚拟/Toolbox 文件」会写磁盘，点了还会再确认一次。";
            note.Font = Theme.Small;
            note.ForeColor = Theme.TextMuted;
            note.Dock = DockStyle.Fill;
            note.TextAlign = ContentAlignment.MiddleLeft;
            note.AutoEllipsis = true;
            note.Margin = new Padding(0);

            // 必处理项的提醒从按钮行挪到这里：按钮行要放五个按钮，再挤一格文字就只剩几十像素了
            _lblWarn = new Label();
            _lblWarn.Text = "";
            _lblWarn.Font = Theme.Small;
            _lblWarn.ForeColor = Theme.Danger;
            _lblWarn.Dock = DockStyle.Fill;
            _lblWarn.TextAlign = ContentAlignment.MiddleRight;
            _lblWarn.AutoEllipsis = true;
            _lblWarn.Margin = new Padding(0);

            t.Controls.Add(note, 0, 0);
            t.Controls.Add(_lblWarn, 1, 0);

            RefreshWarn();
            return t;
        }

        /// <summary>标题下的"有 N 条必须先处理"随手上的数据刷新</summary>
        private void RefreshWarn()
        {
            if (_lblWarn == null) return;

            int errors = _result == null ? 0 : _result.ErrorCount;

            _lblWarn.Text = errors > 0
                ? "有 " + errors + " 条必须先处理，现在继续多半会整理出坏结果"
                : "";
        }

        /// <summary>底部按钮：按列分配宽度，不用绝对坐标（绝对坐标 + Anchor 会把按钮摆到窗口外）</summary>
        private Control BuildButtons(FileOrgScanResult result)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 6;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));

            if (_tip == null) _tip = new ToolTip();

            // 还原轻化/压缩：只改文档状态，不碰磁盘，所以放在最左边
            _btnResolve = new UiButton();
            _btnResolve.Text = "一键还原轻化/压缩";
            _btnResolve.Style = UiButtonStyle.Secondary;
            _btnResolve.Anchor = AnchorStyles.None;
            _btnResolve.Size = new Size(156, 40);
            _btnResolve.Margin = new Padding(0, 0, 10, 0);
            _btnResolve.Click += delegate
            {
                _action = FileCheckAction.Resolve;
                Close();
            };

            // 填零件类型：用户要求就地补，不再跳「配置整理」
            _btnType = new UiButton();
            _btnType.Text = "填写零件类型";
            _btnType.Style = UiButtonStyle.Secondary;
            _btnType.Anchor = AnchorStyles.None;
            _btnType.Size = new Size(166, 40);
            _btnType.Margin = new Padding(0, 0, 10, 0);
            _btnType.Click += delegate { EditPartTypes(); };

            _btnSave = new UiButton();
            _btnSave.Text = "一键保存虚拟/Toolbox 文件";
            _btnSave.Style = UiButtonStyle.Secondary;
            // 固定尺寸 + 居中：格子被算窄时只会露白，不会把文字切掉
            _btnSave.Anchor = AnchorStyles.None;
            _btnSave.Size = new Size(228, 40);
            _btnSave.Margin = new Padding(0, 0, 10, 0);
            _btnSave.Click += delegate
            {
                _action = FileCheckAction.SaveExternal;
                Close();
            };

            UiButton btnGo = new UiButton();
            btnGo.Text = "仍然继续（生成计划）";
            btnGo.Style = UiButtonStyle.Primary;
            btnGo.Anchor = AnchorStyles.None;
            btnGo.Size = new Size(180, 40);
            btnGo.Margin = new Padding(0, 0, 10, 0);
            btnGo.Click += delegate
            {
                _action = FileCheckAction.Continue;
                Close();
            };

            UiButton btnClose = new UiButton();
            btnClose.Text = "关闭";
            btnClose.Style = UiButtonStyle.Secondary;
            btnClose.Anchor = AnchorStyles.None;
            btnClose.Size = new Size(90, 40);
            btnClose.Margin = new Padding(10, 0, 0, 0);
            btnClose.Click += delegate { Close(); };

            t.Controls.Add(new Panel(), 0, 0);
            t.Controls.Add(_btnResolve, 1, 0);
            t.Controls.Add(_btnType, 2, 0);
            t.Controls.Add(_btnSave, 3, 0);
            t.Controls.Add(btnGo, 4, 0);
            t.Controls.Add(btnClose, 5, 0);

            UpdateActionButtons();
            return t;
        }

        /// <summary>
        /// 三个"修"按钮的可用状态 + 悬停说明。
        ///
        /// 【为什么要单独一个方法】补完零件类型后这份报告会就地刷新，
        /// "没填类型的件"可能从 12 变成 0 —— 按钮得跟着灰掉，不能还亮着等人点。
        /// </summary>
        private void UpdateActionButtons()
        {
            if (_result == null || _tip == null) return;

            int savable = _result.CountOf("虚拟件") + _result.CountOf("Toolbox 件");
            int lazy = _result.CountOf("轻化") + _result.CountOf("压缩");
            int typeCount = PendingTypeCount();

            _typeTotalCount = CountAllTypes();

            if (_btnResolve != null)
            {
                _btnResolve.Enabled = lazy > 0;
                _tip.SetToolTip(_btnResolve, lazy > 0
                    ? "把 " + lazy + " 个轻化/压缩的组件逐层还原成完全还原状态。\r\n" +
                      "只改内存里的文档状态，不写磁盘、不改文件。\r\n" +
                      "还原后这些件的【零件类型】才读得出来，计划里不会掉进「未分类」。"
                    : "没有轻化或压缩的组件，不需要还原。");
            }

            if (_btnType != null)
            {
                // 【为什么"全部填好了"也让它亮着】用户可能想把某个已经填了类型的零件改成另一类
                // （加工件 → 钣金件）。灰掉就等于"没问题就不能改"，反而要多跑一趟「配置整理」。
                // 只有"一个可填的零件都没有"时才是真的没得做。
                int typeAll = _typeTotalCount;

                _btnType.Text = typeCount > 0 ? "填写零件类型（" + typeCount + "）" : "填写零件类型";
                _btnType.Enabled = typeAll > 0;

                if (typeAll == 0)
                {
                    _tip.SetToolTip(_btnType,
                        "这份装配体里没有可以填类型的零件（装配体、虚拟件、Toolbox 库件都不在里面）。");
                }
                else if (typeCount > 0)
                {
                    _tip.SetToolTip(_btnType,
                        "有 " + typeCount + " 个零件没填好类型（没填 / 不在合法清单 / 零件填成「装配体」）。\r\n" +
                        "点开可以逐个或批量填写，也可以顺手改已经填过的（共 " + typeAll + " 个零件）。\r\n" +
                        "值会直接写进零件的自定义属性【零件类型】并保存文件；写完这份报告就地刷新。");
                }
                else
                {
                    _tip.SetToolTip(_btnType,
                        "所有零件都已填好类型。点开可以再改（共 " + typeAll + " 个零件），\r\n" +
                        "改动会直接写进自定义属性【零件类型】并保存文件。");
                }
            }

            if (_btnSave != null)
            {
                _btnSave.Enabled = savable > 0;

                // 没得存的时候要说清楚为什么不能点，否则又是一个"点了没反应"的按钮
                _tip.SetToolTip(_btnSave, savable > 0
                    ? "把 " + savable + " 个虚拟件 / Toolbox 件另存到各自父装配体所在目录。\r\n" +
                      "虚拟件会直接落盘；Toolbox 件会复制一份并改掉装配体引用。\r\n" +
                      "Toolbox 件那一步需要先关闭再重开总装，确认后才会执行。"
                    : "没有虚拟件或 Toolbox 件，不需要保存。");
            }
        }

        /// <summary>有多少个零件需要补类型（按文件去重，口径和检查报告一致）</summary>
        private int PendingTypeCount()
        {
            if (_result == null) return 0;

            try
            {
                return FileCheckPartType.CollectPending(_result.Records, _result.Whitelist).Count;
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 统计待填类型数量失败：" + ex.Message);
                return 0;
            }
        }

        /// <summary>有多少个零件可以填类型（含已填好的，按文件去重）</summary>
        private int CountAllTypes()
        {
            if (_result == null) return 0;

            try
            {
                return FileCheckPartType.CollectAll(_result.Records).Count;
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 统计可填类型零件数失败：" + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// 打开「填写零件类型」。写成功了就地把这份报告重跑一遍 ——
        /// 用户能立刻看到"零件类型未填"那几条少下去，不用关掉重来。
        /// </summary>
        private void EditPartTypes()
        {
            bool changed = false;

            try
            {
                changed = FilePartTypeForm.Show(this, _host, _result);
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 填写零件类型窗口异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                MessageForm.ShowInfo(this, "窗口没能打开",
                    "填写零件类型的窗口出错了，详细信息已写进日志：\r\n" + ex.Message);
                return;
            }

            if (!changed) return;

            try
            {
                // 只重跑检查项，不重新扫描装配体：记录和组件引用都还在，
                // 变的只是【零件类型】这一个值，重跑一遍几毫秒
                FileOrgScanner.Recheck(_host, _result);
                RefreshReport();
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 补完类型后重跑检查异常：" + ex.GetType().Name + " - " + ex.Message);
                MessageForm.ShowInfo(this, "报告没能刷新",
                    "类型已经写进文件了，但这份报告刷新时出错：\r\n" + ex.Message +
                    "\r\n\r\n可以关掉弹窗，重新点一次「一键检查总装」。");
            }
        }

        /// <summary>把新的检查结论刷到界面上（标题、汇总、表格、按钮）</summary>
        private void RefreshReport()
        {
            if (_result == null) return;

            if (_lblTitle != null) _lblTitle.Text = "检查结果：共 " + _result.Issues.Count + " 条";
            if (_lblSummary != null) _lblSummary.Text = BuildSummary(_result);

            if (_grid != null) FillGrid(_grid, _result);

            UpdateActionButtons();
            RefreshWarn();
        }

        private void FillGrid(DataGridView grid, FileOrgScanResult result)
        {
            if (result == null) return;

            // 会重填：补完零件类型后要就地刷新，不清空就会在旧行后面又追加一遍
            if (grid.Rows.Count > 0) grid.Rows.Clear();

            List<FileCheckIssue> sorted = new List<FileCheckIssue>(result.Issues);
            sorted.Sort(CompareIssue);

            int shown = 0;

            foreach (FileCheckIssue it in sorted)
            {
                if (shown >= MaxRows) break;

                string text = it.Message;
                if (!string.IsNullOrEmpty(it.FixHint)) text += "（建议：" + it.FixHint + "）";

                int i = grid.Rows.Add(SeverityText(it.Severity), it.Category, it.Target, text);
                DataGridViewRow row = grid.Rows[i];

                if (it.Severity == FileCheckSeverity.Error)
                {
                    row.Cells[0].Style.ForeColor = Theme.Danger;
                    row.Cells[0].Style.Font = Theme.BodyBold;
                }
                else if (it.Severity == FileCheckSeverity.Warn)
                {
                    row.Cells[0].Style.ForeColor = Theme.Warning;
                }
                else
                {
                    row.Cells[0].Style.ForeColor = Theme.TextMuted;
                }

                row.Cells[2].ToolTipText = it.FilePath;
                row.Cells[3].ToolTipText = text;

                shown++;
            }

            if (sorted.Count > MaxRows)
            {
                int i = grid.Rows.Add("", "…", "还有 " + (sorted.Count - MaxRows) + " 条",
                    "列表只显示前 " + MaxRows + " 条。完整的计划表和导出的日志里有全部信息。");
                grid.Rows[i].Cells[0].Style.ForeColor = Theme.TextMuted;
            }

            grid.ClearSelection();
        }

        /// <summary>排序：Error → Warn → Info；同级别按类别名排（同类问题挨在一起好读）</summary>
        private static int CompareIssue(FileCheckIssue a, FileCheckIssue b)
        {
            int sa = (int)a.Severity;
            int sb = (int)b.Severity;

            // 枚举值是 Info=0 / Warn=1 / Error=2，要让"必处理"排最前面就得倒着比
            if (sa != sb) return sb.CompareTo(sa);

            return string.Compare(a.Category, b.Category, StringComparison.Ordinal);
        }

        private static string SeverityText(FileCheckSeverity s)
        {
            switch (s)
            {
                case FileCheckSeverity.Error: return "必处理";
                case FileCheckSeverity.Warn: return "提醒";
                default: return "提示";
            }
        }

        /// <summary>
        /// 标题下面那几行：先给总量，再按级别列出"是哪几类问题、各有几条"。
        ///
        /// 【为什么要按类别列】用户看到 22 条"打开状态"的原始反应是"这是什么意思、是不是你查错了"。
        /// 把"必处理 22 条：打开状态 22"直接摆在最上面，他立刻知道：这 22 条是同一类问题、
        /// 而且数量和总文件数几乎一样多 —— 那就该怀疑检查逻辑，而不是逐行去读。
        /// 这一次就是靠这行字暴露出「把装配体里加载着的零件当成已打开文档」这个误报的。
        /// </summary>
        private static string BuildSummary(FileOrgScanResult result)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("共 " + result.Records.Count + " 个零部件实例（" + result.UniqueFileCount + " 个文件）");

            // 把"这两类专门查过、结果是几个"直接摆在标题下。
            // 【为什么值得占这行字】用户报过"虚拟件/Toolbox 件没被检查出来"，
            // 而这两种情况在界面上都是"一条都没有"，看不出到底是"没查"还是"真没有"。
            // 写明个数，至少能把"查了，0 个"和"根本没查"区分开。
            sb.Append("　虚拟件 " + result.CountOf("虚拟件") + " 个 · Toolbox 件 " + result.CountOf("Toolbox 件") + " 个");

            AppendLevelLine(sb, "必处理", FileCheckSeverity.Error, result);
            AppendLevelLine(sb, "提醒", FileCheckSeverity.Warn, result);
            AppendLevelLine(sb, "提示", FileCheckSeverity.Info, result);

            return sb.ToString();
        }

        private static void AppendLevelLine(StringBuilder sb, string label, FileCheckSeverity severity,
                                            FileOrgScanResult result)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            int total = 0;

            foreach (FileCheckIssue it in result.Issues)
            {
                if (it.Severity != severity) continue;

                total++;

                string c = string.IsNullOrEmpty(it.Category) ? "其它" : it.Category;
                if (!counts.ContainsKey(c))
                {
                    counts[c] = 0;
                    order.Add(c);
                }
                counts[c] = counts[c] + 1;
            }

            if (total == 0) return;

            // 按条数从多到少排，最多列 5 类 —— 再多这行就没法看了
            order.Sort(delegate (string a, string b) { return counts[b].CompareTo(counts[a]); });

            StringBuilder line = new StringBuilder();
            int listed = 0;

            foreach (string c in order)
            {
                if (listed >= 5)
                {
                    line.Append("、…");
                    break;
                }

                if (line.Length > 0) line.Append("、");
                line.Append(c).Append(" ").Append(counts[c]);
                listed++;
            }

            sb.Append("\r\n" + label + " " + total + " 条：" + line.ToString());
        }
    }
}
