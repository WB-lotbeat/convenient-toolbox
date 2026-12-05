using System;
using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 通用提示弹窗（替代系统 MessageBox，外观与主窗口一致）。
    ///
    /// 两种用法：
    ///   MessageForm.ShowInfo(owner, "标题", "内容");                 // 只有一个"知道了"
    ///   MessageForm.ShowChoice(owner, "标题", "内容", "继续", "取消"); // 两个按钮
    /// </summary>
    public class MessageForm : UiDialogForm
    {
        private DialogResult _result = DialogResult.Cancel;

        public DialogResult Result
        {
            get { return _result; }
        }

        private MessageForm(string title, string message, string okText, string cancelText)
        {
            // 【顺序很重要】先算按钮宽度 → 再定窗口宽度 → 最后按这个宽度测量文字。
            // 反过来的话（先量文字、后加宽窗口）会出现"窗口宽了但文字区还是窄的"，
            // 右边空一大块，长句还在不该断的地方断行。
            int okW = DialogLayout.ButtonWidth(okText, 104);
            int cancelW = string.IsNullOrEmpty(cancelText) ? 0 : DialogLayout.ButtonWidth(cancelText, 104);

            int width = 540;
            int btnNeed = DialogLayout.PadX * 2 + okW + (cancelW > 0 ? cancelW + 12 : 0) + 2;
            if (btnNeed > width) width = btnNeed;

            // 窗口有 1px 描边内缩，两侧再各留一个 PadX
            int textWidth = width - 2 - DialogLayout.PadX * 2;

            // 按实际文字行数算高度，避免固定高度导致文字被切掉或留一大片空白
            Size measured = TextRenderer.MeasureText(message, Theme.Body,
                new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak);

            int bodyH = measured.Height + 4;

            // 固定部分：上内边距 + 标题 + 标题下间距 + 正文下间距 + 按钮 + 下内边距 + 描边
            int height = DialogLayout.PadY + DialogLayout.TitleH + DialogLayout.GapLg
                       + bodyH + 20 + DialogLayout.BtnH + DialogLayout.PadY + 2;

            TableLayoutPanel root = DialogLayout.Root(this, width, height);

            DialogLayout.Add(root, DialogLayout.Header(title, null, this), DialogLayout.TitleH);
            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.GapLg), DialogLayout.GapLg);

            // 正文放进可滚动面板：更新确认那种"列 8 个文档 + 三条编号说明"的长文案，
            // 在小屏上会被 Fit() 压高度 —— 压的是这个面板，不是底部按钮。
            Panel body = new Panel();
            body.Dock = DockStyle.Fill;
            body.BackColor = Color.White;
            body.AutoScroll = true;
            body.Margin = new Padding(0);

            Label lblMsg = new Label();
            lblMsg.Text = message;
            lblMsg.Font = Theme.Body;
            lblMsg.ForeColor = Theme.TextSecondary;
            lblMsg.AutoSize = false;
            lblMsg.Dock = DockStyle.Top;
            lblMsg.Height = bodyH;
            lblMsg.TextAlign = ContentAlignment.TopLeft;
            lblMsg.AutoEllipsis = false;
            lblMsg.Margin = new Padding(0);
            body.Controls.Add(lblMsg);

            DialogLayout.AddFill(root, body);
            DialogLayout.Add(root, DialogLayout.Spacer(20), 20);

            UiButton btnOk = new UiButton();
            btnOk.Text = okText;
            btnOk.Style = UiButtonStyle.Primary;
            btnOk.Size = new Size(okW, DialogLayout.BtnH);
            btnOk.Click += delegate
            {
                _result = DialogResult.OK;
                Close();
            };

            UiButton btnCancel = null;
            if (!string.IsNullOrEmpty(cancelText))
            {
                btnCancel = new UiButton();
                btnCancel.Text = cancelText;
                btnCancel.Style = UiButtonStyle.Secondary;
                btnCancel.Size = new Size(cancelW, DialogLayout.BtnH);
                btnCancel.Click += delegate
                {
                    _result = DialogResult.Cancel;
                    Close();
                };
            }

            // 左"取消"右"确定"：Windows 习惯，也是"默认动作在右下"的手感
            DialogLayout.Add(root, btnCancel == null
                ? DialogLayout.Footer(btnOk)
                : DialogLayout.Footer(btnCancel, btnOk), DialogLayout.BtnH);

            AcceptButton = btnOk;
        }

        /// <summary>单按钮提示</summary>
        public static void ShowInfo(IWin32Window owner, string title, string message)
        {
            using (MessageForm f = new MessageForm(title, message, "知道了", null))
            {
                if (owner != null) f.ShowDialog(owner);
                else f.ShowDialog();
            }
        }

        /// <summary>双按钮选择，返回 true 表示用户点了左边那个（确定/继续）</summary>
        public static bool ShowChoice(IWin32Window owner, string title, string message, string okText, string cancelText)
        {
            using (MessageForm f = new MessageForm(title, message, okText, cancelText))
            {
                if (owner != null) f.ShowDialog(owner);
                else f.ShowDialog();
                return f._result == DialogResult.OK;
            }
        }
    }
}
