using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Core;
using ConvenientToolbox.UI;
using ConvenientToolbox.UI.Controls;
using ConvenientToolbox.UI.Dialogs;

namespace ConvenientToolbox.Tabs.Updater
{
    /// <summary>
    /// 「插件更新」页面。
    ///
    /// 界面分四段：
    ///   1. 标题区  —— 功能名 + 一句话说明
    ///   2. 版本卡  —— 本地版本 / 最新版本 / 状态
    ///   3. 操作区  —— 检查更新、打开发布页、启动时自动检查开关
    ///   4. 说明区  —— 这个版本的更新说明
    ///
    /// 【设计原则：绝不打扰】检查失败只写在页面底部一行灰字，
    /// 不弹窗、不阻断任何别的功能。用户不想更新就永远不看这一页。
    /// </summary>
    public class UpdaterPage : UserControl
    {
        private Label _lblCurrent;
        private Label _lblLatest;
        private Label _lblState;
        private TextBox _txtNotes;
        private UiButton _btnCheck;
        private UiButton _btnOpen;
        private CheckBox _chkAuto;
        private Label _status;

        private bool _busy;

        /// <summary>宿主：更新前"保存全部文档、关闭 SolidWorks"都要通过它拿 ISldWorks</summary>
        private readonly IToolboxHost _host;

        public UpdaterPage(IToolboxHost host)
        {
            _host = host;

            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.AppBg;
            Font = Theme.Body;
            DoubleBuffered = true;
            Padding = new Padding(22, 14, 22, 8);

            BuildUi();

            _lblCurrent.Text = AppVersion.Display;

            try { _chkAuto.Checked = UpdateChecker.AutoCheckEnabled; }
            catch { _chkAuto.Checked = true; }

            SetStatus("点「检查更新」可以立刻查一次；插件启动时也会自动查（可在下面关掉）。", false);
        }

        #region 界面

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Theme.AppBg;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));    // 标题
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));   // 版本卡
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));    // 操作区
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 说明
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));    // 状态
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildVersionCard(), 0, 1);
            root.Controls.Add(BuildActions(), 0, 2);
            root.Controls.Add(BuildNotes(), 0, 3);
            root.Controls.Add(BuildStatus(), 0, 4);
        }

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
            title.Text = "插件更新";
            title.Font = Theme.H1;
            title.ForeColor = Theme.Text;
            title.AutoSize = true;
            title.BackColor = Color.Transparent;
            title.Location = new Point(0, 0);
            left.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "从 GitHub 的 Release 读取版本号，比本地新就可以一键更新";
            sub.Font = Theme.Body;
            sub.ForeColor = Theme.TextSecondary;
            sub.AutoSize = true;
            sub.BackColor = Color.Transparent;
            sub.Location = new Point(2, 30);
            left.Controls.Add(sub);

            UiButton btnReload = new UiButton();
            btnReload.Text = "刷新版本";
            btnReload.Style = UiButtonStyle.Ghost;
            btnReload.Dock = DockStyle.Fill;
            btnReload.Margin = new Padding(0, 2, 0, 14);
            btnReload.Click += delegate { _lblCurrent.Text = AppVersion.Display; };
            t.Controls.Add(left, 0, 0);
            t.Controls.Add(btnReload, 1, 0);

            return t;
        }

        private Control BuildVersionCard()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 12);
            card.Padding = new Padding(18, 10, 18, 10);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 3;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));

            t.Controls.Add(MakeStat("本地版本（这个 DLL 自己）", out _lblCurrent), 0, 0);
            t.Controls.Add(MakeStat("GitHub 上的最新版本", out _lblLatest), 1, 0);
            t.Controls.Add(MakeStat("检查结果", out _lblState), 2, 0);

            card.Controls.Add(t);
            return card;
        }

        /// <summary>一个小统计块：上面灰字说明，下面大字数值</summary>
        private Control MakeStat(string caption, out Label value)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 1;
            t.RowCount = 2;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label cap = new Label();
            cap.Text = caption;
            cap.Font = Theme.Small;
            cap.ForeColor = Theme.TextMuted;
            cap.Dock = DockStyle.Fill;
            cap.TextAlign = ContentAlignment.BottomLeft;
            t.Controls.Add(cap, 0, 0);

            Label val = new Label();
            val.Text = "—";
            val.Font = Theme.Number;
            val.ForeColor = Theme.Text;
            val.Dock = DockStyle.Fill;
            val.TextAlign = ContentAlignment.TopLeft;
            t.Controls.Add(val, 0, 1);

            value = val;
            return t;
        }

        private Control BuildActions()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 12);
            card.Padding = new Padding(18, 14, 18, 14);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 3;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _btnCheck = new UiButton();
            _btnCheck.Text = "检查更新";
            _btnCheck.Style = UiButtonStyle.Primary;
            _btnCheck.Dock = DockStyle.Fill;
            _btnCheck.Margin = new Padding(0, 0, 10, 0);
            _btnCheck.Click += delegate { CheckNow(); };
            t.Controls.Add(_btnCheck, 0, 0);

            _btnOpen = new UiButton();
            _btnOpen.Text = "打开发布页";
            _btnOpen.Style = UiButtonStyle.Secondary;
            _btnOpen.Dock = DockStyle.Fill;
            _btnOpen.Margin = new Padding(0, 0, 10, 0);
            _btnOpen.Click += delegate { OpenReleasesPage(); };
            t.Controls.Add(_btnOpen, 1, 0);

            _chkAuto = new CheckBox();
            _chkAuto.Text = "启动 SolidWorks 时自动检查更新（关掉后完全不联网）";
            _chkAuto.Font = Theme.Body;
            _chkAuto.ForeColor = Theme.TextSecondary;
            _chkAuto.Dock = DockStyle.Fill;
            _chkAuto.TextAlign = ContentAlignment.MiddleLeft;
            _chkAuto.CheckedChanged += delegate
            {
                UpdateChecker.AutoCheckEnabled = _chkAuto.Checked;
                SetStatus(_chkAuto.Checked ? "已开启：下次启动时会自动检查。" : "已关闭：启动时不会发任何网络请求。", false);
            };
            t.Controls.Add(_chkAuto, 2, 0);

            card.Controls.Add(t);
            return card;
        }

        private Control BuildNotes()
        {
            UiCard card = new UiCard();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, 8);
            card.Padding = new Padding(18, 12, 18, 12);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 1;
            t.RowCount = 2;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label cap = new Label();
            cap.Text = "最新版本的更新说明";
            cap.Font = Theme.BodyBold;
            cap.ForeColor = Theme.Text;
            cap.Dock = DockStyle.Fill;
            cap.TextAlign = ContentAlignment.MiddleLeft;
            t.Controls.Add(cap, 0, 0);

            _txtNotes = new TextBox();
            _txtNotes.Multiline = true;
            _txtNotes.ReadOnly = true;
            _txtNotes.ScrollBars = ScrollBars.Vertical;
            _txtNotes.BorderStyle = BorderStyle.FixedSingle;
            _txtNotes.BackColor = Color.White;
            _txtNotes.ForeColor = Theme.TextSecondary;
            _txtNotes.Font = new Font("微软雅黑", 9F);
            _txtNotes.Dock = DockStyle.Fill;
            _txtNotes.Text = "（还没检查过。点上面的「检查更新」即可读取 GitHub 上最新一版的说明。）";
            t.Controls.Add(_txtNotes, 0, 1);

            card.Controls.Add(t);
            return card;
        }

        private Control BuildStatus()
        {
            _status = new Label();
            _status.Text = "";
            _status.Font = Theme.Small;
            _status.ForeColor = Theme.TextSecondary;
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            return _status;
        }

        #endregion

        #region 动作

        private void CheckNow()
        {
            if (_busy) return;

            _busy = true;
            _btnCheck.Enabled = false;
            _btnCheck.Text = "正在检查…";
            _lblState.Text = "检查中";
            _lblState.ForeColor = Theme.TextMuted;

            SetStatus("正在连接 GitHub，最多等 8 秒…", false);

            Thread t = new Thread(delegate ()
            {
                string err;
                UpdateInfo info = UpdateChecker.Fetch(out err);
                Post(delegate { OnChecked(info, err); });
            });

            t.IsBackground = true;
            t.Name = "ConvenientToolbox-CheckUpdate";
            t.Start();
        }

        private void OnChecked(UpdateInfo info, string error)
        {
            _busy = false;
            _btnCheck.Enabled = true;
            _btnCheck.Text = "检查更新";

            if (info == null)
            {
                _lblState.Text = "检查失败";
                _lblState.ForeColor = Theme.Warning;
                SetStatus("检查失败：" + error + "　（不影响插件其它功能，可以稍后再试）", true);
                return;
            }

            _lblLatest.Text = info.VersionText;
            _lblLatest.ForeColor = Theme.Text;

            if (!string.IsNullOrEmpty(info.Notes))
            {
                _txtNotes.Text = info.Notes.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
            }

            if (info.Parsed && AppVersion.IsNewer(info.Tag))
            {
                _lblState.Text = "有新版本";
                _lblState.ForeColor = Theme.Success;
                SetStatus("发现新版本 " + info.VersionText + "（本地 " + AppVersion.Display + "）。", false);

                // 直接弹更新窗：下载、保存文档、关闭 SW、启动替换脚本都在那个窗口里完成
                UpdateForm.ShowAndRun(FindForm(), info, _host == null ? null : _host.SwApp);

                SetStatus("如果刚才关掉了更新窗口，可以随时再点「检查更新」。", false);
            }
            else
            {
                _lblState.Text = "已是最新";
                _lblState.ForeColor = Theme.TextSecondary;
                SetStatus("已经是最新版本（本地 " + AppVersion.Display + "，GitHub 上 " + info.VersionText + "）。", false);
            }
        }

        private void OpenReleasesPage()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = UpdateChecker.ReleasesUrl;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                SetStatus("打开发布页失败：" + ex.Message, true);
            }
        }

        private void SetStatus(string text, bool isError)
        {
            if (_status == null) return;
            _status.Text = text ?? "";
            _status.ForeColor = isError ? Theme.Danger : Theme.TextSecondary;
        }

        /// <summary>后台线程 → 界面线程</summary>
        private void Post(MethodInvoker action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(action);
            }
            catch { }
        }

        #endregion
    }
}
