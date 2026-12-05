using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 「一键检查零件类型」的前置弹窗：让用户勾选**本次要检查哪些类型**。
    ///
    /// 【为什么要多这一步】
    /// 光有一个固定的「合法零件类型」清单不够灵活。实际干活时经常是这样：
    ///   · 这次只想核对钣金件和加工件有没有填错；
    ///   · 或者某个类型这次还不打算管，不想让它的零件刷满整个清单。
    /// 所以每次检查前给一个勾选面板：**勾上的算合格，没勾的算"不在检查范围内"**。
    ///
    /// 【勾选会不会改配置】不会。这里的选择只对"这一次检查"生效，
    /// 要长期增删类型仍然去主界面的「合法零件类型」。
    ///
    /// 【检查结果】点「开始检查」后，只有两种零件会出现在清单里：
    ///   1. 完全没填【零件类型】的；
    ///   2. 填了、但类型不在本次勾选范围内的。
    /// 完全合格的零件不会占用你的视线。
    /// </summary>
    public class ScanCheckForm : UiDialogForm
    {

        private CheckedListBox _list;
        private Label _hint;
        private UiButton _btnOk;
        private TextBox _txtNew;

        private int _total;

        /// <summary>用户本次勾选的类型（只在 DialogResult.OK 时有意义）</summary>
        public List<string> SelectedTypes { get; private set; }

        /// <summary>
        /// 用户在这个弹窗里**新加**的类型（只在 DialogResult.OK 时有意义）。
        ///
        /// 【为什么要单独交出去】新加的type不只是"这次查一下"，它必须同时进入
        /// 「合法零件类型」清单，否则下次检查又变成"不在清单里"的异常项，
        /// 用户会以为加了个假的。所以由调用方（ConfigOrganizerPage）负责落盘。
        /// </summary>
        public List<string> AddedTypes { get; private set; }

        private ScanCheckForm(IList<string> legalTypes, ICollection<string> preChecked)
        {
            SelectedTypes = new List<string>();
            AddedTypes = new List<string>();

            // ---- 去重、去空，顺便保持「合法零件类型」里的原有顺序 ----
            List<string> items = new List<string>();
            if (legalTypes != null)
            {
                foreach (string raw in legalTypes)
                {
                    string t = raw == null ? "" : raw.Trim();
                    if (t.Length == 0) continue;
                    if (ContainsText(items, t)) continue;
                    items.Add(t);
                }
            }
            _total = items.Count;

            // ---- 列表高度跟着条目数走，条目少的时候不要留一大片空白 ----
            int listHeight = _total * 26 + 14;
            if (listHeight < 132) listHeight = 132;
            if (listHeight > 330) listHeight = 330;

            BuildUi(items, preChecked, listHeight);
            UpdateHint(CountChecked());
        }

        /// <summary>
        /// 弹出选择框。返回 true 表示用户点了「开始检查」，结果在 picked 里。
        /// owner 允许传 null（页面还没挂到窗口上时）。
        /// </summary>
        public static bool Pick(IWin32Window owner, IList<string> legalTypes, ICollection<string> preChecked, out List<string> picked)
        {
            List<string> added;
            return Pick(owner, legalTypes, preChecked, out picked, out added);
        }

        /// <summary>
        /// 同上，额外返回「本次新加的类型」。调用方应把它们写进「合法零件类型」清单。
        /// </summary>
        public static bool Pick(IWin32Window owner, IList<string> legalTypes, ICollection<string> preChecked,
                                out List<string> picked, out List<string> added)
        {
            picked = new List<string>();
            added = new List<string>();

            using (ScanCheckForm f = new ScanCheckForm(legalTypes, preChecked))
            {
                DialogResult r = owner != null ? f.ShowDialog(owner) : f.ShowDialog();
                if (r != DialogResult.OK) return false;

                picked = f.SelectedTypes;
                added = f.AddedTypes;
                return true;
            }
        }

        private void BuildUi(List<string> items, ICollection<string> preChecked, int listHeight)
        {
            const int width = 496;
            const int headerH = 86;      // 标题 28 + 两行正文 20+20 + 一行小字 18

            int height = DialogLayout.PadY + headerH + DialogLayout.Gap
                       + 30                            // 新增类型行
                       + DialogLayout.Gap
                       + listHeight
                       + DialogLayout.Gap
                       + 26                            // 全选 / 计数
                       + 12
                       + DialogLayout.BtnH
                       + DialogLayout.PadY + 2;

            TableLayoutPanel root = DialogLayout.Root(this, width, height);

            // ---------- 标题 + 三段说明 ----------
            // 说明分三行、两种字号：前两行是"规则"（正文色），第三行是"副作用提醒"（更小更淡）。
            // 原来四段文字用绝对坐标叠在 20px 的间距上，行距全靠手算，改一个字就挤在一起。
            TableLayoutPanel header = new TableLayoutPanel();
            header.Dock = DockStyle.Fill;
            header.BackColor = Color.White;
            header.ColumnCount = 1;
            header.RowCount = 4;
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, DialogLayout.TitleH));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));

            Label title = new Label();
            title.Text = "选择本次要检查的零件类型";
            title.Font = Theme.DialogTitle;
            title.ForeColor = Theme.Text;
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;
            title.Margin = new Padding(0);

            Label sub1 = DialogLayout.Body("勾上的类型算合格，没勾的算「不在检查范围」。");
            sub1.ForeColor = Theme.TextSecondary;

            Label sub2 = DialogLayout.Body("检查后只把没填类型、或类型不在勾选范围内的零件列进清单。");
            sub2.ForeColor = Theme.TextSecondary;

            Label sub3 = DialogLayout.Sub("勾选只影响这一次检查；在下面新加的类型会同时记进「合法零件类型」清单。");
            sub3.TextAlign = ContentAlignment.MiddleLeft;

            header.Controls.Add(title, 0, 0);
            header.Controls.Add(sub1, 0, 1);
            header.Controls.Add(sub2, 0, 2);
            header.Controls.Add(sub3, 0, 3);

            DialogLayout.Add(root, header, headerH);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.Gap), DialogLayout.Gap);

            // ---------- 新增类型行 ----------
            // 【为什么放这里】用户看到清单里没有自己要的类型时，第一反应是"在这加"。
            // 让他退出弹窗、去主界面「合法零件类型」里加完再回来，多三次点击；
            // 而且他不知道该去哪加。所以直接把入口摆在清单上方。
            // 代价要讲清楚：加进去的不只是"这次查"，它同时进了合法清单（见 sub3 的说明）。
            TableLayoutPanel addRow = new TableLayoutPanel();
            addRow.Dock = DockStyle.Fill;
            addRow.BackColor = Color.White;
            addRow.ColumnCount = 3;
            addRow.RowCount = 1;
            addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
            addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
            addRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label lblAdd = DialogLayout.Body("新增类型：");
            lblAdd.ForeColor = Theme.TextSecondary;

            _txtNew = new TextBox();
            _txtNew.Font = new Font("微软雅黑", 10F);
            _txtNew.BorderStyle = BorderStyle.FixedSingle;
            _txtNew.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _txtNew.Margin = new Padding(0, 0, 8, 0);
            _txtNew.MaxLength = 40;
            // 回车＝点添加。不拦的话 AcceptButton（开始检查）会抢走这一下回车，
            // 用户刚打完字就直接开跑了，加的类型根本没生效。
            _txtNew.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    AddType();
                }
            };

            UiButton btnAdd = new UiButton();
            btnAdd.Text = "添加";
            btnAdd.Style = UiButtonStyle.Secondary;
            btnAdd.Size = new Size(64, 28);
            btnAdd.Anchor = AnchorStyles.Left;
            btnAdd.Margin = new Padding(0, 0, 8, 0);
            btnAdd.Click += delegate { AddType(); };

            addRow.Controls.Add(lblAdd, 0, 0);
            addRow.Controls.Add(_txtNew, 1, 0);
            addRow.Controls.Add(btnAdd, 2, 0);

            DialogLayout.Add(root, addRow, 30);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.Gap), DialogLayout.Gap);

            // ---------- 复选列表 ----------
            // 外层 Panel 只干一件事：给列表画一圈 1px 细边框。
            // CheckedListBox 自带的 FixedSingle 边框是 3D 凹陷的，和整体扁平风格不搭。
            Panel box = new Panel();
            box.Dock = DockStyle.Fill;
            box.BackColor = Theme.Border;
            box.Padding = new Padding(1);
            box.Margin = new Padding(0);

            _list = new CheckedListBox();
            _list.Dock = DockStyle.Fill;
            _list.BorderStyle = BorderStyle.None;
            _list.Font = new Font("微软雅黑", 10F);
            _list.BackColor = Color.White;
            _list.ForeColor = Theme.Text;
            _list.CheckOnClick = true;        // 点文字就勾选，不用非得瞄准那个小方框
            _list.IntegralHeight = false;     // 否则列表会自己"缩高"到整行数，边框就对不齐了
            _list.Cursor = Cursors.Hand;

            // preChecked 参数保留只是为了不改调用方签名，初始勾选状态**不再**由它决定：
            // 一律全选（原因见下面那段注释）。

            foreach (string t in items)
            {
                int i = _list.Items.Add(t);

                // 【默认全选，不再沿用上一次的勾选状态】
                // 以前这里写的是 `pre.Count == 0 || pre.Contains(t)`，也就是"上次勾了什么，
                // 这次还勾什么"。实际踩到的坑：用户上次只勾了 4 种、没勾「装配体」，
                // 于是这次所有子装配体（类型值是「装配体」）统统被判成"类型异常"，
                // 清单一屏全是装配体，看起来像"插件乱报"。
                // 检查范围的默认值应该是"全查"，要缩小范围每次自己点掉。
                _list.SetItemChecked(i, true);
            }

            // ItemCheck 在"勾选状态真正变化之前"就触发了，
            // 所以不能直接读 CheckedItems.Count（那时还是旧值），要自己算上这次的变化量。
            _list.ItemCheck += delegate (object s, ItemCheckEventArgs e)
            {
                int delta = (e.NewValue == CheckState.Checked) ? 1 : -1;
                UpdateHint(CountChecked() + delta);
            };

            box.Controls.Add(_list);

            // 列表吃剩余空间：类型再多也不会把底部按钮顶出窗口
            DialogLayout.AddFill(root, box);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.Gap), DialogLayout.Gap);

            // ---------- 全选 / 全不选 / 计数 ----------
            TableLayoutPanel tools = new TableLayoutPanel();
            tools.Dock = DockStyle.Fill;
            tools.BackColor = Color.White;
            tools.ColumnCount = 3;
            tools.RowCount = 1;
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            UiButton btnAll = new UiButton();
            btnAll.Text = "全选";
            btnAll.Style = UiButtonStyle.Ghost;
            btnAll.Size = new Size(58, 26);
            btnAll.Anchor = AnchorStyles.Left;
            btnAll.Margin = new Padding(0);
            btnAll.Click += delegate { SetAllChecked(true); };

            UiButton btnNone = new UiButton();
            btnNone.Text = "全不选";
            btnNone.Style = UiButtonStyle.Ghost;
            btnNone.Size = new Size(70, 26);
            btnNone.Anchor = AnchorStyles.Left;
            btnNone.Margin = new Padding(0);
            btnNone.Click += delegate { SetAllChecked(false); };

            _hint = new Label();
            _hint.Text = "";
            _hint.Font = Theme.Small;
            _hint.ForeColor = Theme.TextSecondary;
            _hint.AutoSize = false;
            _hint.Dock = DockStyle.Fill;
            _hint.TextAlign = ContentAlignment.MiddleLeft;
            _hint.AutoEllipsis = true;
            _hint.Margin = new Padding(8, 0, 0, 0);

            tools.Controls.Add(btnAll, 0, 0);
            tools.Controls.Add(btnNone, 1, 0);
            tools.Controls.Add(_hint, 2, 0);

            DialogLayout.Add(root, tools, 26);

            DialogLayout.Add(root, DialogLayout.Spacer(12), 12);

            // ---------- 底部按钮 ----------
            _btnOk = new UiButton();
            _btnOk.Text = "开始检查";
            _btnOk.Style = UiButtonStyle.Primary;
            _btnOk.Size = new Size(104, DialogLayout.BtnH);
            _btnOk.Click += delegate { Confirm(); };

            UiButton btnCancel = new UiButton();
            btnCancel.Text = "取消";
            btnCancel.Style = UiButtonStyle.Secondary;
            btnCancel.Size = new Size(88, DialogLayout.BtnH);
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            DialogLayout.Add(root, DialogLayout.Footer(btnCancel, _btnOk), DialogLayout.BtnH);

            AcceptButton = _btnOk;
        }

        private void SetAllChecked(bool value)
        {
            for (int i = 0; i < _list.Items.Count; i++)
            {
                _list.SetItemChecked(i, value);
            }
            UpdateHint(CountChecked());
        }

        /// <summary>
        /// 把输入框里的类型加进清单，并默认勾上。
        ///
        /// 【三条校验，都是踩过的坑】
        ///   1. 空名字：加进去是个空行，检查时匹配不到任何零件，纯属噪音；
        ///   2. 竖线「|」：「合法零件类型」存盘格式是「类型名|1」，名字里带竖线会把文件读坏，
        ///      下次启动整个清单都乱了；
        ///   3. 重名：同一个类型出现两行，勾一行漏一行，用户会以为没生效。
        /// </summary>
        private void AddType()
        {
            if (_txtNew == null || _list == null) return;

            string t = (_txtNew.Text ?? "").Trim();

            if (t.Length == 0)
            {
                Say("先在左边输入一个类型名，例如「标准件」。", Theme.Warning);
                _txtNew.Focus();
                return;
            }

            if (t.IndexOf('|') >= 0)
            {
                Say("类型名里不能有竖线「|」，换个写法。", Theme.Danger);
                _txtNew.Focus();
                return;
            }

            // 已经有了：不重复添加，直接勾上并滚到那一行
            for (int i = 0; i < _list.Items.Count; i++)
            {
                string cur = _list.Items[i] == null ? "" : _list.Items[i].ToString();
                if (string.Equals(cur, t, StringComparison.OrdinalIgnoreCase))
                {
                    _list.SetItemChecked(i, true);
                    _list.TopIndex = i;
                    _txtNew.Text = "";

                    UpdateHint(CountChecked());
                    Say("「" + cur + "」已经在清单里了，已帮你勾上。", Theme.TextSecondary);
                    return;
                }
            }

            int idx = _list.Items.Add(t);
            _list.SetItemChecked(idx, true);
            _list.TopIndex = Math.Max(0, _list.Items.Count - 1);
            _total = _list.Items.Count;

            AddedTypes.Add(t);
            _txtNew.Text = "";
            _txtNew.Focus();

            UpdateHint(CountChecked());
            Say("已添加「" + t + "」。点「开始检查」后它会一起进入「合法零件类型」清单。", Theme.Success);
        }

        /// <summary>只改提示文字，不动勾选统计</summary>
        private void Say(string text, Color color)
        {
            if (_hint == null) return;
            _hint.ForeColor = color;
            _hint.Text = text;
        }

        private int CountChecked()
        {
            int n = 0;
            for (int i = 0; i < _list.Items.Count; i++)
            {
                if (_list.GetItemChecked(i)) n++;
            }
            return n;
        }

        private void UpdateHint(int checkedCount)
        {
            if (_hint == null) return;

            if (checkedCount <= 0)
            {
                _hint.ForeColor = Theme.Danger;
                _hint.Text = "一个都没勾 —— 这样全部零件都会被判为异常。";
                if (_btnOk != null) _btnOk.Enabled = false;
                return;
            }

            if (_btnOk != null) _btnOk.Enabled = true;

            if (checkedCount >= _total)
            {
                _hint.ForeColor = Theme.TextSecondary;
                _hint.Text = "已全选 " + _total + " 种类型。";
            }
            else
            {
                _hint.ForeColor = Theme.Warning;
                _hint.Text = "已选 " + checkedCount + " / " + _total + " 种，其余类型的零件会列进「待处理」。";
            }
        }

        private void Confirm()
        {
            List<string> picked = new List<string>();
            for (int i = 0; i < _list.Items.Count; i++)
            {
                if (_list.GetItemChecked(i)) picked.Add(_list.Items[i].ToString());
            }

            if (picked.Count == 0)
            {
                UpdateHint(0);
                return;
            }

            // 只把"仍然被勾着"的新增类型交出去。
            // 用户加了又取消勾选，意思就是"这次先不管它" —— 但类型本身还是要记进合法清单，
            // 否则下次又会被当成异常。所以这里保留：只要还在清单里就落盘。
            SelectedTypes = picked;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static bool ContainsText(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
