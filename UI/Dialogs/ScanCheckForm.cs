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
        private const int Pad = 22;
        private const int BtnH = 36;

        private CheckedListBox _list;
        private Label _hint;
        private UiButton _btnOk;

        private int _total;

        /// <summary>用户本次勾选的类型（只在 DialogResult.OK 时有意义）</summary>
        public List<string> SelectedTypes { get; private set; }

        private ScanCheckForm(IList<string> legalTypes, ICollection<string> preChecked)
        {
            SelectedTypes = new List<string>();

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

            int width = 476;
            ClientSize = new Size(width, 120 + listHeight + 10 + 26 + 10 + BtnH + 18);

            BuildUi(items, preChecked, listHeight);
            UpdateHint(CountChecked());
        }

        /// <summary>
        /// 弹出选择框。返回 true 表示用户点了「开始检查」，结果在 picked 里。
        /// owner 允许传 null（页面还没挂到窗口上时）。
        /// </summary>
        public static bool Pick(IWin32Window owner, IList<string> legalTypes, ICollection<string> preChecked, out List<string> picked)
        {
            picked = new List<string>();

            using (ScanCheckForm f = new ScanCheckForm(legalTypes, preChecked))
            {
                DialogResult r = owner != null ? f.ShowDialog(owner) : f.ShowDialog();
                if (r != DialogResult.OK) return false;

                picked = f.SelectedTypes;
                return true;
            }
        }

        private void BuildUi(List<string> items, ICollection<string> preChecked, int listHeight)
        {
            // ---------- 标题 ----------
            Label title = new Label();
            title.Text = "选择本次要检查的零件类型";
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.AutoSize = false;
            title.Location = new Point(Pad, 20);
            title.Size = new Size(ClientSize.Width - Pad * 2, 28);
            title.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(title);

            // ---------- 说明 ----------
            Label sub1 = new Label();
            sub1.Text = "勾上的类型算合格，没勾的算「不在检查范围」。";
            sub1.Font = Theme.Body;
            sub1.ForeColor = Theme.TextSecondary;
            sub1.AutoSize = false;
            sub1.Location = new Point(Pad + 1, 54);
            sub1.Size = new Size(ClientSize.Width - Pad * 2, 20);
            sub1.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(sub1);

            Label sub2 = new Label();
            sub2.Text = "检查后只把没填类型、或类型不在勾选范围内的零件列进清单。";
            sub2.Font = Theme.Body;
            sub2.ForeColor = Theme.TextSecondary;
            sub2.AutoSize = false;
            sub2.Location = new Point(Pad + 1, 74);
            sub2.Size = new Size(ClientSize.Width - Pad * 2, 20);
            sub2.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(sub2);

            Label sub3 = new Label();
            sub3.Text = "本次选择只影响这一次检查，不改动「合法零件类型」清单。";
            sub3.Font = Theme.Small;
            sub3.ForeColor = Theme.TextMuted;
            sub3.AutoSize = false;
            sub3.Location = new Point(Pad + 1, 96);
            sub3.Size = new Size(ClientSize.Width - Pad * 2, 20);
            sub3.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(sub3);

            // ---------- 复选列表 ----------
            // 外层 Panel 只干一件事：给列表画一圈 1px 细边框。
            // CheckedListBox 自带的 FixedSingle 边框是 3D 凹陷的，和整体扁平风格不搭。
            Panel box = new Panel();
            box.Location = new Point(Pad, 120);
            box.Size = new Size(ClientSize.Width - Pad * 2, listHeight);
            box.BackColor = Theme.Border;
            box.Padding = new Padding(1);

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
            Controls.Add(box);

            int bottom = 120 + listHeight;

            // ---------- 全选 / 全不选 ----------
            UiButton btnAll = new UiButton();
            btnAll.Text = "全选";
            btnAll.Style = UiButtonStyle.Ghost;
            btnAll.Size = new Size(58, 26);
            btnAll.Location = new Point(Pad, bottom + 10);
            btnAll.Click += delegate { SetAllChecked(true); };
            Controls.Add(btnAll);

            UiButton btnNone = new UiButton();
            btnNone.Text = "全不选";
            btnNone.Style = UiButtonStyle.Ghost;
            btnNone.Size = new Size(70, 26);
            btnNone.Location = new Point(Pad + 62, bottom + 10);
            btnNone.Click += delegate { SetAllChecked(false); };
            Controls.Add(btnNone);

            _hint = new Label();
            _hint.Text = "";
            _hint.Font = Theme.Small;
            _hint.ForeColor = Theme.TextSecondary;
            _hint.AutoSize = false;
            _hint.Location = new Point(Pad + 142, bottom + 10);
            _hint.Size = new Size(ClientSize.Width - Pad * 2 - 142, 26);
            _hint.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(_hint);

            // ---------- 底部按钮 ----------
            int btnY = bottom + 10 + 26 + 10;

            _btnOk = new UiButton();
            _btnOk.Text = "开始检查";
            _btnOk.Style = UiButtonStyle.Primary;
            _btnOk.Size = new Size(104, BtnH);
            _btnOk.Location = new Point(ClientSize.Width - Pad - 104, btnY);
            _btnOk.Click += delegate { Confirm(); };
            Controls.Add(_btnOk);

            UiButton btnCancel = new UiButton();
            btnCancel.Text = "取消";
            btnCancel.Style = UiButtonStyle.Secondary;
            btnCancel.Size = new Size(88, BtnH);
            btnCancel.Location = new Point(ClientSize.Width - Pad - 104 - 8 - 88, btnY);
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(btnCancel);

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
