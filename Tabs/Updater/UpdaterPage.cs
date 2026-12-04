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
        private RichTextBox _txtNotes;
        private UiButton _btnCheck;
        private UiButton _btnUpdate;
        private UiButton _btnOpen;
        private ToolTip _tip;

        /// <summary>最近一次检查的结果。没检查过 / 检查失败时是 null。</summary>
        private UpdateInfo _info;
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

            _tip = new ToolTip();
            _tip.SetToolTip(_btnUpdate, "先点「检查更新」。查到比本地新的版本，这个按钮才会亮。");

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
            t.ColumnCount = 4;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // 【检查和执行分成两个按钮】以前"检查更新"查到新版会直接弹更新窗，
            // 页面上就只剩一个按钮 —— 用户看不到"执行更新"在哪：
            // 既不知道它会不会自己开始，也不知道刚才那次弹窗关掉后还能不能再开。
            // 现在检查只负责查，查出新版才把「立即更新」点亮。
            _btnCheck = new UiButton();
            _btnCheck.Text = "检查更新";
            _btnCheck.Style = UiButtonStyle.Secondary;
            _btnCheck.Dock = DockStyle.Fill;
            _btnCheck.Margin = new Padding(0, 0, 10, 0);
            _btnCheck.Click += delegate { CheckNow(); };
            t.Controls.Add(_btnCheck, 0, 0);

            _btnUpdate = new UiButton();
            _btnUpdate.Text = "立即更新";
            _btnUpdate.Style = UiButtonStyle.Primary;
            _btnUpdate.Dock = DockStyle.Fill;
            _btnUpdate.Margin = new Padding(0, 0, 10, 0);
            _btnUpdate.Enabled = false;          // 没查到新版之前不能点
            _btnUpdate.Click += delegate { RunUpdate(); };
            t.Controls.Add(_btnUpdate, 1, 0);

            _btnOpen = new UiButton();
            _btnOpen.Text = "打开发布页";
            _btnOpen.Style = UiButtonStyle.Secondary;
            _btnOpen.Dock = DockStyle.Fill;
            _btnOpen.Margin = new Padding(0, 0, 10, 0);
            _btnOpen.Click += delegate { OpenReleasesPage(); };
            t.Controls.Add(_btnOpen, 2, 0);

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
            t.Controls.Add(_chkAuto, 3, 0);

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

            // 【为什么用 RichTextBox】Release 正文是 markdown：## 是标题、** 是粗体。
            // 用 TextBox 原样显示就是满屏井号和星号，用户只会以为程序坏了。
            // 这里交给 MarkdownLite 渲染成真正的标题和粗体。
            _txtNotes = new RichTextBox();
            _txtNotes.ReadOnly = true;
            _txtNotes.ScrollBars = RichTextBoxScrollBars.Vertical;
            _txtNotes.BorderStyle = BorderStyle.FixedSingle;
            _txtNotes.BackColor = Color.White;
            _txtNotes.ForeColor = Theme.TextSecondary;
            _txtNotes.Font = Theme.Body;
            _txtNotes.Dock = DockStyle.Fill;
            _txtNotes.DetectUrls = false;      // 正文里的路径别变成可点链接
            _txtNotes.WordWrap = true;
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
                MarkdownLite.Render(_txtNotes, CleanNotes(info.Notes));
            }

            _info = info;

            if (info.Parsed && AppVersion.IsNewer(info.Tag))
            {
                _lblState.Text = "有新版本";
                _lblState.ForeColor = Theme.Success;

                // 只点亮按钮，不自动弹窗：让"检查"和"执行"分开，
                // 用户点下去之前还有机会先看下面的更新说明。
                _btnUpdate.Enabled = true;
                _btnUpdate.Text = "立即更新到 " + info.VersionText;
                _tip.SetToolTip(_btnUpdate, "从 " + AppVersion.Display + " 更新到 " + info.VersionText +
                                            "。\r\n过程中会保存全部文档并关闭 SolidWorks，确认前会再说一遍。");

                SetStatus("发现新版本 " + info.VersionText + "（本地 " + AppVersion.Display +
                          "）。看完下面的说明，点右边的「立即更新」开始。", false);
            }
            else
            {
                _lblState.Text = "已是最新";
                _lblState.ForeColor = Theme.TextSecondary;

                _btnUpdate.Enabled = false;
                _btnUpdate.Text = "立即更新";
                _tip.SetToolTip(_btnUpdate, "当前已经是最新版本，没有可更新的内容。");

                SetStatus("已经是最新版本（本地 " + AppVersion.Display + "，GitHub 上 " + info.VersionText + "）。", false);
            }
        }

        /// <summary>
        /// 把 GitHub release 正文里的 HTML 字符引用还原成正常字符。
        ///
        /// 【为什么要这一步】我在 Release 说明里用 `&amp;#8203;` 这种零宽空格把空行"撑"出来，
        /// GitHub 网页上会渲染成空白，但 API 返回的是**原始 markdown** ——
        /// 直接丢进 TextBox 就是满屏 `&amp;#8203;`，用户看到只会以为程序坏了。
        /// </summary>
        private static string CleanNotes(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            string t = s
                .Replace("&#8203;", "")      // 零宽空格
                .Replace("&#8202;", "")      // 窄空格
                .Replace("&nbsp;", " ")
                .Replace("&#160;", " ")
                .Replace("&lt;", "<")
                .Replace("&gt;", ">")
                .Replace("&quot;", "\"")
                .Replace("&amp;", "&");      // 放最后：上面的实体本身可能被转义过

            return t.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        /// <summary>
        /// 「立即更新」—— 打开更新窗（下载 → 确认 → 保存文档 → 关闭 SW → 替换）。
        /// 只有查到比本地新的版本时按钮才是亮的，所以这里不用再判一次"有没有新版"。
        /// </summary>
        private void RunUpdate()
        {
            if (_info == null || !_info.HasUpdate) return;

            UpdateForm.ShowAndRun(FindForm(), _info, _host == null ? null : _host.SwApp);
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
