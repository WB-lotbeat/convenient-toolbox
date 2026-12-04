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
        private const int Pad = 24;
        private const int BtnH = 56;
        private DialogResult _result = DialogResult.Cancel;

        /// <summary>
        /// 按钮宽度按文字算。
        /// 【为什么不能写死 104】"我已保存，开始更新" 这种 8 个字的确认按钮，
        /// 写死 104 会被切掉一半 —— 而这句话恰好是整个更新流程里最重要的那句承诺。
        /// </summary>
        private static int ButtonWidth(string text, int min)
        {
            if (string.IsNullOrEmpty(text)) return min;

            int w = TextRenderer.MeasureText(text, Theme.Body).Width + 30;
            return w < min ? min : w;
        }

        public DialogResult Result
        {
            get { return _result; }
        }

        private MessageForm(string title, string message, string okText, string cancelText)
        {
            int width = 540;

            // 【顺序很重要】先算按钮宽度 → 再定窗口宽度 → 最后按这个宽度测量文字。
            // 反过来的话（先量文字、后加宽窗口）会出现"窗口宽了但文字区还是窄的"，
            // 右边空一大块，长句还在不该断的地方断行。
            int okW = ButtonWidth(okText, 104);
            int cancelW = string.IsNullOrEmpty(cancelText) ? 0 : ButtonWidth(cancelText, 104);

            int btnNeed = Pad * 2 + okW + (cancelW > 0 ? cancelW + 8 : 0);
            if (btnNeed > width) width = btnNeed;

            int textWidth = width - Pad * 2 - 2;

            // 按实际文字行数算高度，避免固定高度导致文字被切掉或留一大片空白
            Size measured = TextRenderer.MeasureText(message, Theme.Body,
                new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak);

            int height = 64 + measured.Height + 28 + BtnH;

            ClientSize = new Size(width, height);

            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = Theme.H2;
            lblTitle.ForeColor = Theme.Text;
            lblTitle.AutoSize = false;
            lblTitle.Location = new Point(Pad, 22);
            lblTitle.Size = new Size(textWidth, 28);
            lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblTitle);

            Label lblMsg = new Label();
            lblMsg.Text = message;
            lblMsg.Font = Theme.Body;
            lblMsg.ForeColor = Theme.TextSecondary;
            lblMsg.AutoSize = false;
            lblMsg.Location = new Point(Pad, 60);
            lblMsg.Size = new Size(textWidth, measured.Height + 6);
            Controls.Add(lblMsg);

            UiButton btnOk = new UiButton();
            btnOk.Text = okText;
            btnOk.Style = UiButtonStyle.Primary;
            btnOk.Size = new Size(okW, 36);
            btnOk.Location = new Point(ClientSize.Width - Pad - okW, ClientSize.Height - 56);
            btnOk.Click += delegate
            {
                _result = DialogResult.OK;
                Close();
            };
            Controls.Add(btnOk);

            if (!string.IsNullOrEmpty(cancelText))
            {
                UiButton btnCancel = new UiButton();
                btnCancel.Text = cancelText;
                btnCancel.Style = UiButtonStyle.Secondary;
                btnCancel.Size = new Size(cancelW, 36);
                btnCancel.Location = new Point(ClientSize.Width - Pad - okW - 8 - cancelW, ClientSize.Height - 56);
                btnCancel.Click += delegate
                {
                    _result = DialogResult.Cancel;
                    Close();
                };
                Controls.Add(btnCancel);
            }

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
