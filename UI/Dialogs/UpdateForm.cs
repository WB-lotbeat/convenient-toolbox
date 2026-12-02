using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using ConvenientToolbox.Core;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 「发现新版本」弹窗：先给版本信息，点「立即更新」后**同一个窗口**变成进度条，
    /// 下载完再变成"去关 SolidWorks"的提示。
    ///
    /// 【为什么不分成三个弹窗】
    /// 更新是个连续动作，分三步弹三个窗口会让人以为出了三个问题。
    /// 一个窗口原地变化，用户不用重新找焦点，也不会点错。
    ///
    /// 【线程模型】下载、解压都在后台线程；所有界面操作都通过 BeginInvoke 回到
    /// 创建窗口的那个线程执行。WinForm 控件不允许跨线程直接改，硬改会抛
    /// InvalidOperationException 或者界面卡死。
    /// </summary>
    public class UpdateForm : UiDialogForm
    {
        private const int Pad = 24;

        private readonly UpdateInfo _info;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private Label _lblVersion;
        private TextBox _txtNotes;
        private Label _lblHint;
        private Label _lblStatus;
        private UiProgressBar _bar;
        private UiButton _btnNow;
        private UiButton _btnLater;

        private bool _busy;       // 正在下载/解压
        private bool _updated;    // 已经成功启动更新脚本

        private UpdateForm(UpdateInfo info)
        {
            _info = info;

            int width = 560;
            int textW = width - Pad * 2;
            int height = 432;

            ClientSize = new Size(width, height);

            // ---------- 标题 ----------
            Label title = new Label();
            title.Text = "发现新版本";
            title.Font = Theme.H1;
            title.ForeColor = Theme.Text;
            title.AutoSize = false;
            title.Location = new Point(Pad, 18);
            title.Size = new Size(textW, 30);
            title.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(title);

            // ---------- 版本对比 ----------
            _lblVersion = new Label();
            _lblVersion.Text = "本地版本 " + AppVersion.Display + "　→　最新版本 " + info.VersionText;
            _lblVersion.Font = Theme.BodyBold;
            _lblVersion.ForeColor = Theme.Primary;
            _lblVersion.AutoSize = false;
            _lblVersion.Location = new Point(Pad + 1, 52);
            _lblVersion.Size = new Size(textW, 22);
            _lblVersion.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(_lblVersion);

            // ---------- 更新说明 ----------
            Label lblNotesTitle = new Label();
            lblNotesTitle.Text = "这一版改了什么：";
            lblNotesTitle.Font = Theme.Small;
            lblNotesTitle.ForeColor = Theme.TextSecondary;
            lblNotesTitle.AutoSize = false;
            lblNotesTitle.Location = new Point(Pad + 1, 78);
            lblNotesTitle.Size = new Size(textW, 18);
            Controls.Add(lblNotesTitle);

            _txtNotes = new TextBox();
            _txtNotes.Multiline = true;
            _txtNotes.ReadOnly = true;
            _txtNotes.ScrollBars = ScrollBars.Vertical;
            _txtNotes.BorderStyle = BorderStyle.FixedSingle;
            _txtNotes.BackColor = Color.White;
            _txtNotes.ForeColor = Theme.Text;
            _txtNotes.Font = new Font("微软雅黑", 9F);
            _txtNotes.Location = new Point(Pad, 98);
            _txtNotes.Size = new Size(textW, 148);
            _txtNotes.Text = string.IsNullOrEmpty(info.Notes)
                ? "（发布者没有填写更新说明）"
                : info.Notes.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
            Controls.Add(_txtNotes);

            // ---------- 风险提示 ----------
            _lblHint = new Label();
            _lblHint.Text = "更新会替换插件文件，过程中需要关闭 SolidWorks。你的装配体文件、属性数据都不会被动到。";
            _lblHint.Font = Theme.Small;
            _lblHint.ForeColor = Theme.TextMuted;
            _lblHint.AutoSize = false;
            _lblHint.Location = new Point(Pad + 1, 252);
            _lblHint.Size = new Size(textW, 34);
            Controls.Add(_lblHint);

            // ---------- 进度 ----------
            _bar = new UiProgressBar();
            _bar.Location = new Point(Pad, 292);
            _bar.Size = new Size(textW, 8);
            _bar.Value = 0;
            _bar.Visible = false;
            Controls.Add(_bar);

            _lblStatus = new Label();
            _lblStatus.Text = "";
            _lblStatus.Font = Theme.Small;
            _lblStatus.ForeColor = Theme.TextSecondary;
            _lblStatus.AutoSize = false;
            _lblStatus.Location = new Point(Pad + 1, 302);
            _lblStatus.Size = new Size(textW, 66);
            Controls.Add(_lblStatus);

            // ---------- 按钮 ----------
            int btnY = ClientSize.Height - 58;

            _btnNow = new UiButton();
            _btnNow.Text = "立即更新";
            _btnNow.Style = UiButtonStyle.Primary;
            _btnNow.Size = new Size(112, 36);
            _btnNow.Location = new Point(ClientSize.Width - Pad - 112, btnY);
            _btnNow.Click += delegate { StartUpdate(); };
            Controls.Add(_btnNow);

            _btnLater = new UiButton();
            _btnLater.Text = "稍后再说";
            _btnLater.Style = UiButtonStyle.Secondary;
            _btnLater.Size = new Size(100, 36);
            _btnLater.Location = new Point(ClientSize.Width - Pad - 112 - 8 - 100, btnY);
            _btnLater.Click += delegate
            {
                if (_busy) return;      // 下载中不让关，避免留下半个包
                Close();
            };
            Controls.Add(_btnLater);

            AcceptButton = _btnNow;
        }

        /// <summary>
        /// 弹出并处理整个更新流程。
        /// owner 传 null 也安全（启动时自动检查就是没 owner 的）。
        /// </summary>
        public static void ShowAndRun(IWin32Window owner, UpdateInfo info)
        {
            if (info == null || !info.HasUpdate) return;

            using (UpdateForm f = new UpdateForm(info))
            {
                if (owner != null) f.ShowDialog(owner);
                else f.ShowDialog();
            }
        }

        #region 更新动作

        private void StartUpdate()
        {
            if (_busy || _updated) return;

            _busy = true;
            _btnNow.Enabled = false;
            _btnNow.Text = "正在更新…";
            _bar.Visible = true;
            _bar.Value = 0;
            SetStatus("正在准备…", Theme.TextSecondary);

            UpdateInfo info = _info;
            CancellationToken token = _cts.Token;

            Thread t = new Thread(delegate ()
            {
                UpdatePlan plan = UpdateInstaller.Prepare(info, OnProgress, token);

                if (!plan.Ok)
                {
                    Post(delegate { FinishFail(plan.Error); });
                    return;
                }

                string err;
                bool started = UpdateInstaller.Launch(plan, out err);

                if (!started)
                {
                    Post(delegate { FinishFail(err); });
                    return;
                }

                Post(delegate { FinishOk(plan); });
            });

            t.IsBackground = true;
            t.Name = "ConvenientToolbox-Update";
            t.Start();
        }

        /// <summary>后台线程里的进度回调 → 转回界面线程</summary>
        private void OnProgress(int pct, string text)
        {
            Post(delegate
            {
                if (_bar.Visible) _bar.Value = pct < 0 ? 0 : (pct > 100 ? 100 : pct);
                SetStatus(text, Theme.TextSecondary);
            });
        }

        private void FinishOk(UpdatePlan plan)
        {
            _busy = false;
            _updated = true;

            _bar.Value = 100;
            _btnNow.Visible = false;
            _btnLater.Text = "关闭";
            _btnLater.Style = UiButtonStyle.Primary;

            _lblHint.Text = "更新程序已经在后台启动（会弹出一个黑色的命令窗口，那是正常的）。";
            _lblHint.ForeColor = Theme.TextSecondary;

            SetStatus("请现在保存工作，然后关闭 SolidWorks。\r\n" +
                      "关闭后更新程序会自动替换文件并重新注册插件，完成后再打开 SolidWorks 就是 v" +
                      plan.VersionText + " 了。",
                      Theme.Success);
        }

        private void FinishFail(string message)
        {
            _busy = false;

            _btnNow.Enabled = true;
            _btnNow.Text = "重试";

            _bar.Value = 0;
            _bar.Visible = false;

            SetStatus(message, Theme.Danger);

            UpdateChecker.Log("更新失败：" + message);
        }

        private void SetStatus(string text, Color color)
        {
            if (_lblStatus == null) return;
            _lblStatus.Text = text ?? "";
            _lblStatus.ForeColor = color;
        }

        /// <summary>把动作丢回界面线程执行（后台线程不能直接改控件）</summary>
        private void Post(MethodInvoker action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(action);
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                // 下载中强行关窗会留下半个 zip，下一次解压直接报错
                e.Cancel = true;
                return;
            }

            try { _cts.Cancel(); } catch { }
            base.OnFormClosing(e);
        }

        #endregion
    }
}
