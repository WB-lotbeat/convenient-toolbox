using System;
using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 「开始执行」前的确认窗：把这次要做什么、有多大、有没有风险，一次性摆清楚。
    ///
    /// 【为什么不在主界面上直接开干】执行是整个功能里唯一会写用户磁盘的动作。
    /// 用户点按钮之前必须知道四件事：在哪个目录里整理、要搬多少、会不会关总装、有没有冲突没处理。
    /// 这些信息在列表里是"散落的"，需要一眼能看全的地方 —— 就是这个窗。
    ///
    /// 【为什么这里不选删除方式】搬一个文件就删一个源，没有"先攒着最后一起删"这回事 ——
    /// 到这儿来选"怎么删"只会让用户在信息最少的时候做一个不可逆的决定。
    /// 所以这里只说清后果。
    /// </summary>
    public class FileOrgRunForm : UiDialogForm
    {
        private const int Pad = 22;

        private FileOrgRunForm(FileOrgPlan plan)
        {
            // 高度 = 描边 2 + 上内边距 16 + 标题 56 + 概要 150 + 提示 56 + 按钮 62 + 下内边距 14
            // 再多留 12px 余量：上一版按理论值贴着算，按钮被窗口下边缘裁掉过。
            ClientSize = new Size(660, 356);
            BuildUi(plan);
        }

        /// <summary>弹出执行确认。返回 true 表示用户点了「开始执行」</summary>
        public static bool Confirm(IWin32Window owner, FileOrgPlan plan)
        {
            if (plan == null) return false;

            using (FileOrgRunForm f = new FileOrgRunForm(plan))
            {
                DialogResult r = owner != null ? f.ShowDialog(owner) : f.ShowDialog();
                return r == DialogResult.OK;
            }
        }

        /// <summary>Esc 一定关得掉（无边框弹窗没有系统 ✕）</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        #region 界面

        private void BuildUi(FileOrgPlan plan)
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Color.White;
            root.ColumnCount = 1;
            root.Padding = new Padding(Pad, 16, Pad, 14);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // 行高必须显式写：不写 RowStyles 的话 TableLayoutPanel 会按内容自动撑高，
            // 窗口高度就白算了，按钮又会掉到窗口外面去。
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));    // 标题
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));   // 概要
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));    // 删除警示
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));    // 按钮

            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildSummary(plan), 0, 1);
            root.Controls.Add(BuildWarning(), 0, 2);
            root.Controls.Add(BuildButtons(), 0, 3);
        }

        private Control BuildHeader()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 1;
            t.RowCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label();
            title.Text = "开始执行 · 就地整理";
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;

            Label sub = new Label();
            sub.Text = "在总装所在目录里重排：先建好子文件夹 → 把子件搬进去（由 SolidWorks 自己另存，引用跟着走）。\r\n" +
                       "总装本体位置不动，执行过程中不会关闭、也不会重新打开总装。";
            sub.Font = Theme.Small;
            sub.ForeColor = Theme.TextSecondary;
            sub.Dock = DockStyle.Fill;
            sub.TextAlign = ContentAlignment.TopLeft;

            t.Controls.Add(title, 0, 0);
            t.Controls.Add(sub, 0, 1);
            return t;
        }

        /// <summary>概要：一行一个事实，左边标签右边值。不堆一大段文字让用户自己找重点</summary>
        private Control BuildSummary(FileOrgPlan plan)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 5;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

            for (int i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));

            Label cap = SectionLabel("这次会做什么");
            t.Controls.Add(cap, 0, 0);
            t.SetColumnSpan(cap, 2);

            AddRow(t, 1, "整理目录", plan.TargetRoot, Theme.Text);
            AddRow(t, 2, "要移动", plan.CountTransfer + " 个文件 · " + FileOrgEntry.SizeTextOf(plan.TotalBytes),
                   Theme.PrimaryDeep);
            AddRow(t, 3, "计划情况",
                   "冲突 " + plan.CountConflict + " · 共享 " + plan.CountShared +
                   " · 未分类 " + plan.CountUncategorized,
                   plan.CountConflict > 0 ? Theme.Danger : Theme.TextSecondary);
            AddRow(t, 4, "清单总数", plan.CountTotal + " 个（含不搬的，不搬的不会复制）", Theme.TextSecondary);

            return t;
        }

        private static void AddRow(TableLayoutPanel t, int row, string caption, string value, Color valueColor)
        {
            Label c = new Label();
            c.Text = caption;
            c.Font = Theme.Small;
            c.ForeColor = Theme.TextMuted;
            c.Dock = DockStyle.Fill;
            c.TextAlign = ContentAlignment.MiddleLeft;

            Label v = new Label();
            v.Text = value == null ? "" : value;
            v.Font = Theme.Body;
            v.ForeColor = valueColor;
            v.Dock = DockStyle.Fill;
            v.TextAlign = ContentAlignment.MiddleLeft;
            v.AutoEllipsis = true;

            t.Controls.Add(c, 0, row);
            t.Controls.Add(v, 1, row);
        }

        private Control BuildWarning()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 1;
            t.RowCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label cap = SectionLabel("要注意的一件事");
            t.Controls.Add(cap, 0, 0);

            Label warn = new Label();
            warn.Text = "这是移动，不是复制：执行完原位置就不再保留这些文件（没有回收站）。" +
                        "总装本身不会被移动。";
            warn.Font = Theme.Small;
            warn.ForeColor = Theme.Warning;
            warn.Dock = DockStyle.Fill;
            warn.TextAlign = ContentAlignment.TopLeft;

            t.Controls.Add(warn, 0, 1);
            return t;
        }

        private Control BuildButtons()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 3;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));

            UiButton btnGo = new UiButton();
            btnGo.Text = "开始执行";
            btnGo.Style = UiButtonStyle.Primary;
            // 固定尺寸 + Anchor=None：格子算小了只会露白，不会把文字切掉
            btnGo.Anchor = AnchorStyles.None;
            btnGo.Size = new Size(140, 40);
            btnGo.Margin = new Padding(0, 0, 10, 0);
            btnGo.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };

            UiButton btnCancel = new UiButton();
            btnCancel.Text = "取消";
            btnCancel.Style = UiButtonStyle.Secondary;
            btnCancel.Anchor = AnchorStyles.None;
            btnCancel.Size = new Size(116, 40);
            btnCancel.Margin = new Padding(10, 0, 0, 0);
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            t.Controls.Add(new Panel(), 0, 0);
            t.Controls.Add(btnGo, 1, 0);
            t.Controls.Add(btnCancel, 2, 0);

            return t;
        }

        #endregion

        #region 小工具

        private static Label SectionLabel(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Font = Theme.BodyBold;
            lbl.ForeColor = Theme.TextSecondary;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = ContentAlignment.BottomLeft;
            return lbl;
        }

        #endregion
    }
}
