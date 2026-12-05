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
        private FileOrgRunForm(FileOrgPlan plan)
        {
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
            const int width = 660;
            const int headerH = 70;      // 标题 28 + 说明两行 34 + 8
            const int summaryH = 132;    // 小节标签 24 + 四行事实 4×26 + 4
            const int warningH = 58;     // 小节标签 24 + 两行警告 34
            const int buttonH = DialogLayout.BtnH;

            int height = DialogLayout.PadY + headerH + DialogLayout.Gap
                       + summaryH + DialogLayout.Gap
                       + warningH + DialogLayout.GapLg
                       + buttonH + DialogLayout.PadY + 2;

            TableLayoutPanel root = DialogLayout.Root(this, width, height);

            // 【行高为什么还写死】这个窗的内容是四行固定事实，没有表格、没有长文本，
            // 不需要"谁吃剩余空间"。全部 Absolute 反而最稳：不会因为某行字号变了去挤别的行。
            DialogLayout.Add(root, BuildHeader(), headerH);
            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.Gap), DialogLayout.Gap);

            DialogLayout.Add(root, BuildSummary(plan), summaryH);
            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.Gap), DialogLayout.Gap);

            DialogLayout.Add(root, BuildWarning(), warningH);
            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.GapLg), DialogLayout.GapLg);

            DialogLayout.Add(root, BuildButtons(), buttonH);
        }

        private Control BuildHeader()
        {
            // 说明两行原来挤在 56px 的格子里（30 标题 + 26），第二行被裁掉半截 —— 现在按行数算高
            return DialogLayout.Header(
                "开始执行 · 就地整理",
                "在总装所在目录里重排：先建好子文件夹 → 把子件搬进去（由 SolidWorks 自己另存，引用跟着走）。\r\n" +
                "总装本体位置不动，执行过程中不会关闭、也不会重新打开总装。",
                this);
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
            UiButton btnGo = new UiButton();
            btnGo.Text = "开始执行";
            btnGo.Style = UiButtonStyle.Primary;
            btnGo.Size = new Size(140, DialogLayout.BtnH);
            btnGo.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };

            UiButton btnCancel = new UiButton();
            btnCancel.Text = "取消";
            btnCancel.Style = UiButtonStyle.Secondary;
            btnCancel.Size = new Size(116, DialogLayout.BtnH);
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            // 左"取消"、右"开始执行"：默认动作永远在最右下角，和程序里其它弹窗一致
            return DialogLayout.Footer(btnCancel, btnGo);
        }

        #endregion

        #region 小工具

        private static Label SectionLabel(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Font = Theme.Caption;      // 和 DialogLayout.Caption 同一档：分组标题靠字重，不靠字号
            lbl.ForeColor = Theme.TextSecondary;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = ContentAlignment.BottomLeft;
            return lbl;
        }

        #endregion
    }
}
