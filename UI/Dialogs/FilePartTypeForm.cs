using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 「填写零件类型」—— 在检查结果弹窗里就地补【零件类型】，不用再跳到「配置整理」。
    ///
    /// 【为什么要有这个窗】
    /// 检查报告说"有 12 个零件没填类型，整理时会全部落进「未分类」"，
    /// 原来的建议是"去「配置整理」补" —— 那等于让用户从文件整理这一页跳走、
    /// 在另一个模块里重新扫一遍同一份装配体、补完再跳回来重新检查。
    /// 用户的原话是"有点麻烦"，实际上是三次重扫 + 两次切页。
    ///
    /// 这里直接把"要补的那几十个零件"摆出来，改完当场写进自定义属性并保存文件。
    ///
    /// 【这里写的是真东西，不是草稿】
    /// 「写入并保存」会把值写进零件的「自定义」属性表并调用保存 —— 落盘、不可撤销
    /// （只能再改一次改回去）。所以：
    ///   · 表格里改完只是"待写入"，蓝底显示，随时可以「撤销」；
    ///   · 真正落盘只发生在点按钮那一刻，并且只有改过的那几个文件会被保存；
    ///   · 写完逐个读回校验，读不回同样的值就算失败，不会谎报成功（见 PropertyWriter）。
    ///
    /// 【为什么不显示装配体】
    /// 子装配体进哪个文件夹由"它在第几级"决定，跟【零件类型】无关。
    /// 把它们列进来，用户会以为"这个也得填"，填了也没用。
    ///
    /// 【为什么按文件去重】
    /// 属性写在文件里。同一个零件被 5 处引用，改一次五处全变。
    /// 不去重的话，用户会以为要填 5 遍，而且写了 5 次同样的值。
    /// </summary>
    public class FilePartTypeForm : UiDialogForm
    {
        private const int Pad = 22;

        private readonly IToolboxHost _host;
        private readonly WhitelistStore _whitelist;

        /// <summary>全部可填类型的零件（已按文件去重）</summary>
        private readonly List<PartRecord> _all;

        /// <summary>当前显示的行（受筛选影响）</summary>
        private readonly List<PartRecord> _shown = new List<PartRecord>();

        private DataGridView _grid;
        private ComboBox _cboFilter;
        private ComboBox _cboBulk;
        private Label _lblStatus;
        private UiButton _btnWrite;
        private UiButton _btnUndo;

        /// <summary>正在重建表格：这期间不要再响应单元格事件，否则会互相打架</summary>
        private bool _building;

        /// <summary>检查时总装的完整路径 —— 写入前用它判断"用户有没有切到别的文档"</summary>
        private readonly string _scanTopPath = "";

        /// <summary>关闭时告诉调用方"有没有真的写进磁盘"</summary>
        public bool Changed { get; private set; }

        private FilePartTypeForm(IToolboxHost host, FileOrgScanResult scan)
        {
            _host = host;
            _whitelist = scan == null ? null : scan.Whitelist;
            _all = scan == null ? new List<PartRecord>() : FileCheckPartType.CollectAll(scan.Records);
            _scanTopPath = scan == null || scan.DocumentPath == null ? "" : scan.DocumentPath;

            int gridHeight = _all.Count * 26 + 40;
            if (gridHeight < 200) gridHeight = 200;
            if (gridHeight > 420) gridHeight = 420;

            // 14 上内边距 + 74 标题 + 44 工具条 + 表格 + 28 状态 + 62 按钮 + 12 下内边距 + 2 描边
            ClientSize = new Size(1000, 14 + 74 + 44 + gridHeight + 28 + 62 + 12 + 2);

            BuildUi(gridHeight);
            Reload(false);
        }

        /// <summary>
        /// 打开窗口。返回 true 表示至少有一个零件真的被写进磁盘并保存了 ——
        /// 调用方（检查结果弹窗）据此决定要不要重跑检查、刷新那份报告。
        /// </summary>
        public static bool Show(IWin32Window owner, IToolboxHost host, FileOrgScanResult scan)
        {
            if (scan == null) return false;

            using (FilePartTypeForm f = new FilePartTypeForm(host, scan))
            {
                if (owner != null) f.ShowDialog(owner);
                else f.ShowDialog();

                return f.Changed;
            }
        }

        /// <summary>Esc 一律关闭（无边框弹窗没有系统标题栏的 ✕，必须给一条退路）</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        #region 界面

        private void BuildUi(int gridHeight)
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Color.White;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.Padding = new Padding(Pad, 14, Pad, 12);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, gridHeight));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildToolbar(), 0, 1);
            root.Controls.Add(BuildGrid(), 0, 2);
            root.Controls.Add(BuildStatus(), 0, 3);
            root.Controls.Add(BuildButtons(), 0, 4);

            Controls.Add(root);
        }

        private Control BuildHeader()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));

            TableLayoutPanel textHost = new TableLayoutPanel();
            textHost.Dock = DockStyle.Fill;
            textHost.BackColor = Color.White;
            textHost.ColumnCount = 1;
            textHost.RowCount = 2;
            textHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            textHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            textHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label();
            title.Text = "填写零件类型";
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;

            Label sub = new Label();
            sub.Text = "改完点「写入并保存」，值会写进零件的自定义属性【零件类型】并保存文件。\r\n" +
                       "整理计划只看这个属性 —— 填对了，整理时这些零件才不会掉进「未分类」。";
            sub.Font = Theme.Small;
            sub.ForeColor = Theme.TextSecondary;
            sub.Dock = DockStyle.Fill;
            sub.TextAlign = ContentAlignment.TopLeft;

            textHost.Controls.Add(title, 0, 0);
            textHost.Controls.Add(sub, 0, 1);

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

        /// <summary>工具条：筛选（只看未分类 / 全部）＋ 统一设为 ＋ 应用 ＋ 撤销</summary>
        private Control BuildToolbar()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.Dock = DockStyle.Fill;
            f.BackColor = Color.White;
            f.WrapContents = false;
            f.FlowDirection = FlowDirection.LeftToRight;

            Label lblFilter = new Label();
            lblFilter.Text = "显示";
            lblFilter.Font = Theme.Body;
            lblFilter.ForeColor = Theme.TextSecondary;
            lblFilter.AutoSize = true;
            lblFilter.Margin = new Padding(0, 8, 8, 0);

            _cboFilter = new ComboBox();
            _cboFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboFilter.Font = Theme.Body;
            _cboFilter.Width = 200;
            _cboFilter.Margin = new Padding(0, 4, 22, 0);
            _cboFilter.SelectedIndexChanged += delegate
            {
                if (_building) return;
                Reload(true);
            };

            Label lblBulk = new Label();
            lblBulk.Text = "统一设为";
            lblBulk.Font = Theme.Body;
            lblBulk.ForeColor = Theme.TextSecondary;
            lblBulk.AutoSize = true;
            lblBulk.Margin = new Padding(0, 8, 8, 0);

            _cboBulk = new ComboBox();
            _cboBulk.DropDownStyle = ComboBoxStyle.DropDown;      // 可编辑：允许写清单里没有的新类型
            _cboBulk.Font = Theme.Body;
            _cboBulk.Width = 150;
            _cboBulk.Margin = new Padding(0, 4, 8, 0);
            _cboBulk.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            _cboBulk.AutoCompleteSource = AutoCompleteSource.ListItems;

            UiButton btnApply = new UiButton();
            btnApply.Text = "应用到上表";
            btnApply.Style = UiButtonStyle.Secondary;
            btnApply.Size = new Size(104, 30);
            btnApply.Margin = new Padding(0, 2, 8, 0);
            btnApply.Click += delegate { ApplyBulk(); };

            _btnUndo = new UiButton();
            _btnUndo.Text = "撤销";
            _btnUndo.Style = UiButtonStyle.Ghost;
            _btnUndo.Size = new Size(64, 30);
            _btnUndo.Margin = new Padding(0, 2, 0, 0);
            _btnUndo.Enabled = false;
            _btnUndo.Click += delegate { UndoEdits(); };

            f.Controls.Add(lblFilter);
            f.Controls.Add(_cboFilter);
            f.Controls.Add(lblBulk);
            f.Controls.Add(_cboBulk);
            f.Controls.Add(btnApply);
            f.Controls.Add(_btnUndo);

            return f;
        }

        private Control BuildGrid()
        {
            _grid = new DataGridView();
            _grid.Dock = DockStyle.Fill;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.None;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.GridColor = Theme.Divider;
            _grid.RowHeadersVisible = false;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.ReadOnly = false;
            _grid.MultiSelect = true;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = 30;
            _grid.EnableHeadersVisualStyles = false;
            _grid.RowTemplate.Height = 26;
            _grid.Font = Theme.Body;
            _grid.ScrollBars = ScrollBars.Vertical;
            _grid.AllowUserToOrderColumns = false;

            _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.TableHead;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextSecondary;
            _grid.ColumnHeadersDefaultCellStyle.Font = Theme.BodyBold;
            _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.TableHead;
            _grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextSecondary;
            _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;

            _grid.DefaultCellStyle.BackColor = Color.White;
            _grid.DefaultCellStyle.ForeColor = Theme.Text;
            _grid.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
            _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
            _grid.DefaultCellStyle.Padding = new Padding(6, 0, 4, 0);
            _grid.AlternatingRowsDefaultCellStyle.BackColor = Theme.RowAlt;

            _grid.Columns.Add(MakeColumn("零件类型", 16));
            _grid.Columns.Add(MakeColumn("名称", 22));
            _grid.Columns.Add(MakeColumn("层级路径", 36));
            _grid.Columns.Add(MakeColumn("说明", 26));

            // 只有第 0 列能改；其它列只是"看"
            _grid.Columns[0].ReadOnly = false;
            for (int i = 1; i < _grid.Columns.Count; i++) _grid.Columns[i].ReadOnly = true;

            _grid.CellEndEdit += GridCellEndEdit;
            _grid.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
                _grid.BeginEdit(true);
            };
            _grid.EditingControlShowing += GridEditingControlShowing;
            _grid.DataError += delegate { };    // 编辑时输入异常不要让窗口崩

            return _grid;
        }

        private DataGridViewTextBoxColumn MakeColumn(string header, int fillWeight)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.HeaderText = header;
            c.FillWeight = fillWeight;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.Resizable = DataGridViewTriState.True;
            c.MinimumWidth = 70;
            return c;
        }

        private Control BuildStatus()
        {
            _lblStatus = new Label();
            _lblStatus.Text = "";
            _lblStatus.Font = Theme.Small;
            _lblStatus.ForeColor = Theme.TextMuted;
            _lblStatus.Dock = DockStyle.Fill;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.AutoEllipsis = true;
            return _lblStatus;
        }

        private Control BuildButtons()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 3;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 166));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));

            _btnWrite = new UiButton();
            _btnWrite.Text = "写入并保存";
            _btnWrite.Style = UiButtonStyle.Primary;
            _btnWrite.Anchor = AnchorStyles.None;
            _btnWrite.Size = new Size(156, 40);
            _btnWrite.Margin = new Padding(0, 0, 10, 0);
            _btnWrite.Enabled = false;
            _btnWrite.Click += delegate { WriteEdits(); };

            UiButton btnClose = new UiButton();
            btnClose.Text = "关闭";
            btnClose.Style = UiButtonStyle.Secondary;
            btnClose.Anchor = AnchorStyles.None;
            btnClose.Size = new Size(100, 40);
            btnClose.Margin = new Padding(10, 0, 0, 0);
            btnClose.Click += delegate { Close(); };

            t.Controls.Add(new Panel(), 0, 0);
            t.Controls.Add(_btnWrite, 1, 0);
            t.Controls.Add(btnClose, 2, 0);

            return t;
        }

        #endregion

        #region 表格内容

        /// <summary>
        /// 重建表格。
        /// </summary>
        /// <param name="keepFilter">true = 保持当前筛选（用户手动切换时），false = 回到默认的「只看未分类」</param>
        private void Reload(bool keepFilter)
        {
            _building = true;

            try
            {
                int pending = CountPending();

                // 没有待处理的件时默认看"全部"：用户点这个按钮往往就是想把某个已填的件改成另一类，
                // 默认停在"只看未分类（0 个）"会给他一张空表，看着像坏了
                int defaultIndex = pending == 0 ? 1 : 0;

                int wantIndex = keepFilter && _cboFilter.SelectedIndex >= 0
                    ? _cboFilter.SelectedIndex
                    : defaultIndex;

                _cboFilter.Items.Clear();
                _cboFilter.Items.Add("只看未分类（" + pending + " 个）");
                _cboFilter.Items.Add("全部零件（" + _all.Count + " 个）");
                _cboFilter.SelectedIndex = wantIndex < _cboFilter.Items.Count ? wantIndex : 0;

                BuildBulkItems();
                FillGrid(_cboFilter.SelectedIndex == 1);
            }
            finally
            {
                _building = false;
            }

            RefreshFooter();
        }

        private int CountPending()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (FileCheckPartType.Classify(r, _whitelist) != PartTypeState.Ok) n++;
            }
            return n;
        }

        /// <summary>
        /// 「统一设为」的候选：合法清单 + 表里已经出现过的其它值。
        /// 只是提示，**不限制**用户输入 —— 想写个清单里没有的新类型也允许，
        /// 写入后会按"类型非法"再看一次，用户自己决定要不要加进清单。
        /// </summary>
        private void BuildBulkItems()
        {
            object keep = _cboBulk.Text;

            _cboBulk.Items.Clear();

            if (_whitelist != null)
            {
                foreach (string t in _whitelist.Items)
                {
                    if (!string.IsNullOrEmpty(t) && !_cboBulk.Items.Contains(t)) _cboBulk.Items.Add(t);
                }
            }

            foreach (PartRecord r in _all)
            {
                string t = r.EffectiveType;
                if (t.Length == 0) continue;
                if (_cboBulk.Items.Contains(t)) continue;
                _cboBulk.Items.Add(t);
            }

            if (keep != null) _cboBulk.Text = keep.ToString();
        }

        private void FillGrid(bool showAll)
        {
            _grid.Rows.Clear();
            _shown.Clear();

            foreach (PartRecord r in _all)
            {
                if (!showAll && FileCheckPartType.Classify(r, _whitelist) == PartTypeState.Ok) continue;

                int i = _grid.Rows.Add(DisplayOf(r.EffectiveType), r.Name, r.Hierarchy, ExplainOf(r));
                DataGridViewRow row = _grid.Rows[i];
                row.Tag = r;

                row.Cells[1].ToolTipText = string.IsNullOrEmpty(r.FilePath) ? "" : r.FilePath;
                row.Cells[2].ToolTipText = r.Hierarchy;

                StyleRow(row);
                _shown.Add(r);
            }

            _grid.ClearSelection();
        }

        private static string DisplayOf(string type)
        {
            return string.IsNullOrEmpty(type) ? PartTypeCatalog.NoTypeDisplay : type;
        }

        private string ExplainOf(PartRecord r)
        {
            if (r == null) return "";

            if (r.IsDirty) return "已改，待写入";

            switch (FileCheckPartType.Classify(r, _whitelist))
            {
                case PartTypeState.Missing:
                    if (!r.Loaded) return "模型未加载，读不到属性";
                    return string.IsNullOrEmpty(r.ProbeInfo) ? "【零件类型】是空的" : r.ProbeInfo;

                case PartTypeState.Illegal:
                    return "不在「合法零件类型」清单里";

                case PartTypeState.AssemblyValue:
                    return "这是零件，却填成了「装配体」";

                default:
                    return "已填";
            }
        }

        /// <summary>给一行上色：改过的=蓝底加粗，没填=橙，不在清单=红</summary>
        private void StyleRow(DataGridViewRow row)
        {
            PartRecord r = row.Tag as PartRecord;
            if (r == null) return;

            DataGridViewCell cell = row.Cells[0];
            cell.Value = DisplayOf(r.EffectiveType);

            // 先复位再染色：单元格样式是链式继承的，不复位会把上一行的颜色带过来
            cell.Style.Font = null;
            cell.Style.ForeColor = Color.Empty;
            row.DefaultCellStyle.BackColor = Color.Empty;
            cell.ToolTipText = "";

            if (r.IsDirty)
            {
                cell.Style.Font = Theme.BodyBold;
                cell.Style.ForeColor = Theme.Primary;
                row.DefaultCellStyle.BackColor = Theme.PrimarySoft;
                cell.ToolTipText = "已改，还没写入。原值：" + DisplayOf(r.DisplayType);
                row.Cells[3].Value = "已改，待写入";
                return;
            }

            switch (FileCheckPartType.Classify(r, _whitelist))
            {
                case PartTypeState.Missing:
                    cell.Style.ForeColor = Theme.Warning;
                    break;

                case PartTypeState.Illegal:
                case PartTypeState.AssemblyValue:
                    cell.Style.ForeColor = Theme.Danger;
                    break;
            }

            row.Cells[3].Value = ExplainOf(r);
        }

        private void RefreshFooter()
        {
            int dirty = CountDirty();
            int pending = CountPending();

            _btnUndo.Enabled = dirty > 0;
            _btnWrite.Enabled = dirty > 0;

            if (dirty > 0)
            {
                SetStatus("已改 " + dirty + " 个，还没写盘 —— 点「写入并保存」才会生效。", false);
            }
            else if (pending == 0)
            {
                SetStatus("全部 " + _all.Count + " 个零件都已填好类型。要改哪一个，直接双击「零件类型」单元格。", false);
            }
            else
            {
                SetStatus("还有 " + pending + " 个零件需要填类型。双击「零件类型」单元格即可修改，也可以先在「统一设为」里选一个类型批量应用。", false);
            }
        }

        private int CountDirty()
        {
            int n = 0;
            foreach (PartRecord r in _all)
            {
                if (r.IsDirty) n++;
            }
            return n;
        }

        /// <summary>提交正在编辑的那一格（没有在编辑就什么都不做）</summary>
        private void EndPendingEdit()
        {
            try
            {
                if (_grid != null && _grid.IsCurrentCellInEditMode) _grid.EndEdit();
            }
            catch { }
        }

        private void SetStatus(string text, bool error)
        {
            _lblStatus.Text = text;
            _lblStatus.ForeColor = error ? Theme.Danger : Theme.TextMuted;
        }

        #endregion

        #region 编辑

        /// <summary>
        /// 编辑框出现时挂上自动补全。
        /// 提示合法类型，但**不限制**只能填这些 —— 用户可以直接敲一个新类型，
        /// 写完会不会被整理时归入「未分类」，取决于它有没有加进合法清单（报告会照实说）。
        /// </summary>
        private void GridEditingControlShowing(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            if (_grid == null || _grid.CurrentCell == null || _grid.CurrentCell.ColumnIndex != 0) return;

            TextBox tb = e.Control as TextBox;
            if (tb == null) return;

            AutoCompleteStringCollection src = new AutoCompleteStringCollection();

            if (_whitelist != null)
            {
                foreach (string t in _whitelist.Items)
                {
                    if (!string.IsNullOrEmpty(t) && !src.Contains(t)) src.Add(t);
                }
            }

            foreach (PartRecord r in _all)
            {
                string t = r.EffectiveType;
                if (t.Length == 0) continue;
                if (!src.Contains(t)) src.Add(t);
            }

            tb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            tb.AutoCompleteSource = AutoCompleteSource.CustomSource;
            tb.AutoCompleteCustomSource = src;
        }

        private void GridCellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (_building) return;
            if (e.RowIndex < 0 || e.ColumnIndex != 0) return;

            DataGridViewRow row = _grid.Rows[e.RowIndex];
            PartRecord r = row.Tag as PartRecord;
            if (r == null) return;

            string text = row.Cells[0].Value == null ? "" : row.Cells[0].Value.ToString().Trim();

            // 占位符「（未填写）」不是真实类型值，必须当空处理
            if (text == PartTypeCatalog.NoTypeDisplay) text = "";

            string origin = r.DisplayType == null ? "" : r.DisplayType.Trim();

            if (text.Length == 0)
            {
                r.RevertEdit();

                if (origin.Length > 0)
                    SetStatus("类型不能留空。要清空请到 SolidWorks 的属性管理器里删掉这一行。", true);
            }
            else if (string.Equals(text, origin, StringComparison.OrdinalIgnoreCase))
            {
                r.RevertEdit();      // 改回原值 = 没改
            }
            else
            {
                r.EditedType = text;
            }

            StyleRow(row);
            RefreshFooter();

            // 改了值就可能不再属于"未分类"，筛选计数要跟着变（但不重建表格，免得抢走焦点）
            UpdateFilterCounts();
        }

        private void ApplyBulk()
        {
            EndPendingEdit();

            string value = _cboBulk.Text == null ? "" : _cboBulk.Text.Trim();

            if (value.Length == 0)
            {
                SetStatus("先在「统一设为」里选一个类型，或者直接敲一个。", true);
                return;
            }

            if (_shown.Count == 0)
            {
                SetStatus("表格里没有可以改的行。", true);
                return;
            }

            _building = true;

            try
            {
                foreach (PartRecord r in _shown)
                {
                    string origin = r.DisplayType == null ? "" : r.DisplayType.Trim();

                    if (string.Equals(value, origin, StringComparison.OrdinalIgnoreCase)) r.RevertEdit();
                    else r.EditedType = value;
                }

                foreach (DataGridViewRow row in _grid.Rows)
                {
                    StyleRow(row);
                }
            }
            finally
            {
                _building = false;
            }

            RefreshFooter();
            UpdateFilterCounts();

            SetStatus("已把表里 " + _shown.Count + " 行设为「" + value + "」，还没写盘。", false);
        }

        private void UndoEdits()
        {
            EndPendingEdit();

            _building = true;

            try
            {
                foreach (PartRecord r in _all) r.RevertEdit();

                foreach (DataGridViewRow row in _grid.Rows) StyleRow(row);
            }
            finally
            {
                _building = false;
            }

            RefreshFooter();
            UpdateFilterCounts();

            SetStatus("已放弃全部未写入的修改，表格回到属性里的原值。", false);
        }

        /// <summary>只刷新筛选里的数字，不动选中行（编辑过程中重建表格会把光标踢走）</summary>
        private void UpdateFilterCounts()
        {
            if (_cboFilter == null || _cboFilter.Items.Count < 2) return;

            _building = true;

            try
            {
                int idx = _cboFilter.SelectedIndex;
                int pending = CountPending();

                _cboFilter.Items[0] = "只看未分类（" + pending + " 个）";
                _cboFilter.Items[1] = "全部零件（" + _all.Count + " 个）";
                _cboFilter.SelectedIndex = idx;
            }
            finally
            {
                _building = false;
            }
        }

        #endregion

        #region 写入

        private void WriteEdits()
        {
            // 光标还停在某个格子里时，那一格的修改还没提交（CellEndEdit 没触发）。
            // 先 EndEdit 把它落进待写入，否则用户"改完直接点保存"会丢掉最后那一格。
            EndPendingEdit();

            List<PartRecord> dirty = new List<PartRecord>();
            foreach (PartRecord r in _all)
            {
                if (r.IsDirty) dirty.Add(r);
            }

            if (dirty.Count == 0)
            {
                SetStatus("没有改动，不需要写入。", true);
                return;
            }

            // 写入靠"在当前激活的装配体里按实例路径找组件"。用户中途切到别的文档就全找不到了，
            // 与其写出一屏"找不到组件"，不如在这里拦住说清楚。
            if (!ActiveIsSameDocument())
            {
                MessageForm.ShowInfo(Owner, "先切回总装",
                    "当前激活的文档已经不是你刚才检查的那个总装了。\r\n\r\n" +
                    "写属性时要在这个总装里按位置找到每个零件，切走了就找不到。\r\n" +
                    "请先切回那个总装窗口，再点「写入并保存」。");
                return;
            }

            // 写进去的新类型如果不在「合法零件类型」清单里，下次检查还会被标成非法，
            // 整理时照样落「未分类」—— 用户会以为自己白填了。所以先问一次要不要入册。
            AskAddToWhitelist(dirty);

            int ok;
            int fail;
            List<string> errors;

            try
            {
                PropertyWriter.WriteEach(_host, dirty, PartTypeCatalog.PropertyName,
                    delegate (PartRecord r) { return r.EditedType; },
                    out ok, out fail, out errors);
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 写零件类型异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                SetStatus("写入过程出错：" + ex.Message, true);
                return;
            }

            if (ok > 0) Changed = true;

            // 成功的那些 PropertyWriter 已经把 PartType 换成了新值、EditedType 清空，
            // 所以这里重建一次表格，"未分类"的行会立刻少下去
            Reload(true);

            if (fail == 0)
            {
                SetStatus("已写入并保存 " + ok + " 个零件。还剩 " + CountPending() + " 个需要填类型。", false);
                return;
            }

            SetStatus("写入 " + ok + " 个，失败 " + fail + " 个（原因见弹出的说明）。", true);

            StringBuilder sb = new StringBuilder();
            sb.Append("成功 ").Append(ok).Append(" 个，失败 ").Append(fail).Append(" 个。\r\n\r\n");

            if (errors != null)
            {
                for (int i = 0; i < errors.Count && i < 12; i++)
                {
                    sb.Append("· ").Append(errors[i]).Append("\r\n");
                }

                if (errors.Count > 12) sb.Append("……还有 ").Append(errors.Count - 12).Append(" 条，见桌面上的「ConvenientToolbox-写入诊断.txt」。");
            }

            sb.Append("\r\n常见原因：文件是只读的、模型没加载（轻化/压缩）、文件被别的程序占着。");
            sb.Append("改完这些再点一次「写入并保存」即可，已经成功的不会重复写。");

            MessageForm.ShowInfo(Owner, "写入结果", sb.ToString());
        }

        /// <summary>
        /// 这次要写的值里，如果有「合法零件类型」清单里没有的，问一次要不要入册。
        ///
        /// 【为什么一定要问】不入册的话属性写进去了，但检查仍判"类型非法"、整理仍落「未分类」，
        /// 用户会觉得"我明明填了"。这个问题在「配置整理」里已经踩过一次。
        /// </summary>
        private void AskAddToWhitelist(List<PartRecord> dirty)
        {
            if (_whitelist == null || dirty == null || dirty.Count == 0) return;

            List<string> outside = new List<string>();

            foreach (PartRecord r in dirty)
            {
                string t = r.EffectiveType;
                if (t.Length == 0) continue;
                if (_whitelist.Contains(t)) continue;
                if (!ContainsText(outside, t)) outside.Add(t);
            }

            if (outside.Count == 0) return;

            StringBuilder q = new StringBuilder();
            q.AppendLine("以下类型不在「合法零件类型」清单里：");
            q.AppendLine();
            foreach (string t in outside) q.AppendLine("· " + t);
            q.AppendLine();
            q.Append("加入清单 → 它们算合法类型，整理时会进各自的文件夹；");
            q.Append("\r\n不加入  → 属性照样写进去，但下次检查仍会标成「类型非法」，整理仍落「未分类」。");

            bool add = MessageForm.ShowChoice(Owner, "出现了新的零件类型", q.ToString(), "加入清单", "只写入");

            if (!add) return;

            foreach (string t in outside) _whitelist.Add(t);

            BuildBulkItems();
        }

        private static bool ContainsText(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>当前激活的文档还是不是刚才检查的那个总装</summary>
        private bool ActiveIsSameDocument()
        {
            try
            {
                if (_host == null || _host.SwApp == null) return false;

                SolidWorks.Interop.sldworks.IModelDoc2 doc =
                    _host.SwApp.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;

                if (doc == null) return false;

                string now = doc.GetPathName();
                string before = _scanTopPath;

                if (string.IsNullOrEmpty(now) || string.IsNullOrEmpty(before)) return false;

                return string.Equals(now, before, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        #endregion
    }
}
