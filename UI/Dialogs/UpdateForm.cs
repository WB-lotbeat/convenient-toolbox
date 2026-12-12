using System;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ConvenientToolbox.Core;
using ConvenientToolbox.UI.Controls;
using SolidWorks.Interop.sldworks;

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

        private readonly UpdateInfo _info;

        /// <summary>要保存 / 要关闭的那个 SolidWorks。全部流程都在它身上做。</summary>
        private readonly ISldWorks _app;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private Label _lblVersion;
        private RichTextBox _txtNotes;
        private Label _lblHint;
        private Label _lblStatus;
        private UiProgressBar _bar;
        private UiButton _btnNow;
        private UiButton _btnLater;

        private bool _busy;       // 正在下载 / 保存 / 准备关闭
        private bool _updated;    // 已经启动更新脚本、正在收尾（此时允许窗口跟着 SW 一起消失）

        private UpdateForm(UpdateInfo info, ISldWorks app)
        {
            _info = info;
            _app = app;

            const int width = 600;
            const int notesH = 168;      // 更新说明的基准高度；窗口被压缩时先缩它（它自己会滚动）
            const int hintH = 44;        // 两行警告
            const int statusH = 46;      // 两行状态


            int height = DialogLayout.PadY
                       + DialogLayout.TitleH          // 标题
                       + DialogLayout.RowH            // 版本对比行
                       + 14                           // 标题区 → 内容
                       + 20                           // 小节标签
                       + 4
                       + notesH
                       + DialogLayout.GapLg           // 说明 → 风险提示
                       + hintH
                       + DialogLayout.GapLg           // 提示 → 进度
                       + 8 + 8 + statusH              // 进度条 + 状态文字
                       + DialogLayout.GapLg           // 状态 → 按钮
                       + DialogLayout.BtnH
                       + DialogLayout.PadY + 2;

            TableLayoutPanel root = DialogLayout.Root(this, width, height);

            // ---------- 标题 ----------
            DialogLayout.Add(root, DialogLayout.Header("发现新版本", null, this), DialogLayout.TitleH);

            // ---------- 版本对比 ----------
            _lblVersion = DialogLayout.Body("本地版本 " + AppVersion.Display + "　→　最新版本 " + info.VersionText);
            _lblVersion.Font = Theme.BodyBold;
            _lblVersion.ForeColor = Theme.Text;      // 黄字在白底上读不清，靠加粗区分层级
            _lblVersion.AutoEllipsis = true;
            DialogLayout.Add(root, _lblVersion, DialogLayout.RowH);

            DialogLayout.Add(root, DialogLayout.Spacer(14), 14);

            // ---------- 更新说明 ----------
            DialogLayout.Add(root, DialogLayout.Caption("这一版改了什么："), 20);

            DialogLayout.Add(root, DialogLayout.Spacer(4), 4);

            _txtNotes = new RichTextBox();
            _txtNotes.ReadOnly = true;
            _txtNotes.ScrollBars = RichTextBoxScrollBars.Vertical;
            _txtNotes.BorderStyle = BorderStyle.FixedSingle;
            _txtNotes.BackColor = Color.White;
            _txtNotes.ForeColor = Theme.Text;
            _txtNotes.Font = Theme.Body;
            _txtNotes.DetectUrls = false;
            _txtNotes.Dock = DockStyle.Fill;
            _txtNotes.Margin = new Padding(0);

            // 【为什么这里也要渲染 markdown】更新说明是 GitHub Release 正文，写的是 ## 和 **。
            // 「更新」页的说明框早就改成渲染了，这个弹窗原来还在用 TextBox 原样输出，
            // 同一个版本号在两处显示成两种样子 —— 用户看到的是"井号和星号"。
            MarkdownLite.Render(_txtNotes, string.IsNullOrEmpty(info.Notes)
                ? "（发布者没有填写更新说明）"
                : info.Notes);

            DialogLayout.AddFill(root, _txtNotes);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.GapLg), DialogLayout.GapLg);

            // ---------- 风险提示 ----------
            _lblHint = DialogLayout.Sub(
                "程序不会保存任何文件 —— 更新前请先自己存好。\r\n" +
                "确认后会直接关闭 SolidWorks 的全部窗口和进程，再替换插件。");
            // 这句话必须在点按钮之前就看得见：它会保存文件、还会把 SolidWorks 关掉。
            // 用警告色而不是灰色 —— 灰字会被当成"免责声明"直接跳过。
            _lblHint.ForeColor = Theme.Warning;
            _lblHint.AutoEllipsis = false;
            DialogLayout.Add(root, _lblHint, hintH);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.GapLg), DialogLayout.GapLg);

            // ---------- 进度 + 状态 ----------
            TableLayoutPanel progress = new TableLayoutPanel();
            progress.Dock = DockStyle.Fill;
            progress.BackColor = Color.White;
            progress.ColumnCount = 1;
            progress.RowCount = 3;
            progress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progress.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
            progress.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
            progress.RowStyles.Add(new RowStyle(SizeType.Absolute, statusH));

            _bar = new UiProgressBar();
            _bar.Dock = DockStyle.Fill;
            _bar.Margin = new Padding(0);
            _bar.Value = 0;
            _bar.Visible = false;

            _lblStatus = DialogLayout.Sub("");
            _lblStatus.AutoEllipsis = false;

            progress.Controls.Add(_bar, 0, 0);
            progress.Controls.Add(DialogLayout.Spacer(8), 0, 1);
            progress.Controls.Add(_lblStatus, 0, 2);

            DialogLayout.Add(root, progress, 8 + 8 + statusH);

            DialogLayout.Add(root, DialogLayout.Spacer(DialogLayout.GapLg), DialogLayout.GapLg);

            // ---------- 按钮 ----------
            _btnNow = new UiButton();
            _btnNow.Text = "立即更新";
            _btnNow.Style = UiButtonStyle.Primary;
            _btnNow.Size = new Size(112, DialogLayout.BtnH);
            _btnNow.Click += delegate { StartUpdate(); };

            _btnLater = new UiButton();
            _btnLater.Text = "稍后再说";
            _btnLater.Style = UiButtonStyle.Secondary;
            _btnLater.Size = new Size(100, DialogLayout.BtnH);
            _btnLater.Click += delegate
            {
                if (_busy) return;      // 下载中不让关，避免留下半个包
                Close();
            };

            DialogLayout.Add(root, DialogLayout.Footer(_btnLater, _btnNow), DialogLayout.BtnH);

            AcceptButton = _btnNow;
        }

        /// <summary>
        /// 弹出并处理整个更新流程。
        /// owner 传 null 也安全（启动时自动检查就是没 owner 的）。
        /// </summary>
        public static void ShowAndRun(IWin32Window owner, UpdateInfo info, ISldWorks app)
        {
            if (info == null || !info.HasUpdate) return;

            using (UpdateForm f = new UpdateForm(info, app))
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

                // 下载完就回到界面线程：接下来要弹确认框、要关 SW —— COM 是单线程套间，
                // GetDocuments / ExitApp 都必须在主线程上做
                Post(delegate { ReadyToApply(plan); });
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

        /// <summary>
        /// 下载完成 → 列出当前打开的文档 → 让用户自己确认"已经保存好了" → 启动替换脚本 → 关闭 SW。
        ///
        /// 【为什么不再由程序保存】保存等于替用户做决定：他可能故意留着没保存的改动
        /// （试试尺寸、临时改个结构，本来就想丢掉）；而一旦某个文件存不下去
        /// （只读、PDM 没检出、被别的程序占着），整个更新就得中止，用户还看不懂为什么。
        ///
        /// 现在程序**一个文件都不存**：它只把"开着哪几个文档、哪几个还有未保存的修改"列出来，
        /// 由用户自己核对、自己按确认。这个决定本来就该是他的 —— 他按了，就是他的承诺。
        ///
        /// 【顺序为什么是"先起脚本、再关 SW"】脚本一起来就在等 SLDWORKS.exe 消失，
        /// 等不到（多半是被「是否保存」对话框挡住）就直接 taskkill 整个进程树。
        /// 所以必须先让它就位，再关 SW，否则关完就没人替换文件了。
        /// </summary>
        private void ReadyToApply(UpdatePlan plan)
        {
            if (_updated || IsDisposed) return;

            // ---- ① 清点现场（只读：不改文档、不写磁盘、不弹窗） ----
            SessionReport pre;
            try
            {
                pre = SwSessionCloser.Inspect(_app);
            }
            catch (Exception ex)
            {
                // 查不清就不吓唬用户：清单是给他核对用的，不是流程的必需品
                UpdateChecker.Log("更新：清点已打开文档失败（照常继续）：" + ex.Message);
                pre = new SessionReport();
            }

            // ---- ② 让用户自己确认 ----
            if (!MessageForm.ShowChoice(Owner, "准备强制关闭 SolidWorks",
                                        BuildConfirmText(pre, plan),
                                        "我已保存，开始更新", "取消，我先去保存"))
            {
                AbortUpdate("已取消。SolidWorks 没有被动过，也没有保存或关闭任何东西。");
                return;
            }

            // ---- ③ 启动替换脚本（会弹 UAC，需要点「是」） ----
            string err;
            if (!UpdateInstaller.Launch(plan, SafeSwPath(), out err))
            {
                AbortUpdate(err + "\r\n\r\n更新没有开始，SolidWorks 还开着。");
                return;
            }

            // ---- ④ 关掉 SolidWorks（不保存） ----
            ClosingSoon(plan);
        }

        /// <summary>SolidWorks 的 exe 路径 —— 更新完成后执行器要用它重新打开 SolidWorks</summary>
        private string SafeSwPath()
        {
            try
            {
                if (_app == null) return "";
                string p = _app.GetExecutablePath();
                return p ?? "";
            }
            catch { return ""; }
        }

        /// <summary>
        /// 确认框正文：把"现在开着什么、哪几个还没保存"摆出来让用户核对。
        /// 措辞上不写"程序将自动保存"——因为程序根本不保存，写了就是骗人。
        /// </summary>
        private string BuildConfirmText(SessionReport pre, UpdatePlan plan)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("从 " + AppVersion.Display + " 更新到 " + plan.VersionText + "。");
            sb.AppendLine();
            sb.AppendLine("你的文件是否已经保存好了？");
            sb.AppendLine("【程序不会保存任何文件】—— 确认后会直接强制关闭 SolidWorks 的全部窗口和进程。");
            sb.AppendLine();

            if (pre.Total == 0)
            {
                sb.AppendLine("当前没有打开的文档。");
            }
            else
            {
                sb.AppendLine("当前打开 " + pre.Total + " 个文档：");

                int shown = 0;
                foreach (SessionDoc d in pre.Docs)
                {
                    // 最多列 8 条：再多弹窗就比屏幕还高了，看得全比列得全重要
                    if (shown >= 8)
                    {
                        sb.AppendLine("…… 其余 " + (pre.Total - shown) + " 个略");
                        break;
                    }

                    string mark = "";
                    if (d.NeverSaved) mark = "　← 从没保存过，关闭后就没了";
                    else if (d.Dirty) mark = "　← 有未保存的修改";
                    else if (d.Virtual) mark = "　（虚拟件，数据在装配体内部）";

                    sb.AppendLine("· " + d.Title + mark);
                    shown++;
                }

                sb.AppendLine();

                if (pre.Dirty == 0 && pre.NeverSaved == 0)
                {
                    sb.AppendLine("这些文档都没有未保存的修改，可以放心继续。");
                }
                else
                {
                    if (pre.Dirty > 0) sb.AppendLine("有 " + pre.Dirty + " 个文档还有未保存的修改。");
                    if (pre.NeverSaved > 0) sb.AppendLine("有 " + pre.NeverSaved + " 个文档从没保存到磁盘。");

                    sb.AppendLine("确认后这些改动会被直接丢弃，关掉就找不回来。");
                }
            }

            sb.AppendLine();
            sb.AppendLine("确认之后会：");
            sb.AppendLine("1. 关闭 SolidWorks 的全部窗口和进程（不保存任何东西）");
            sb.AppendLine("2. 替换插件文件并重新注册");
            sb.AppendLine("3. 更新完需要你自己重新打开 SolidWorks");
            sb.AppendLine();
            sb.AppendLine("要现在开始吗？");

            return sb.ToString();
        }

        /// <summary>中止更新：把界面恢复成"可以重试"，并说清 SolidWorks 没被动过</summary>
        private void AbortUpdate(string message)
        {
            _busy = false;
            _updated = false;

            _btnNow.Visible = true;
            _btnNow.Enabled = true;
            _btnNow.Text = "重试";

            _btnLater.Visible = true;
            _btnLater.Enabled = true;
            _btnLater.Text = "关闭";
            _btnLater.Style = UiButtonStyle.Secondary;

            _bar.Value = 0;
            _bar.Visible = false;

            SetStatus(message, Theme.Danger);

            UpdateChecker.Log("更新中止：" + (message == null ? "" : message.Replace("\r\n", " ")));
        }

        /// <summary>
        /// 收尾：更新脚本已经在等了，现在把 SolidWorks 关掉。
        ///
        /// 【为什么用定时器延后 700ms】ExitApp() 会让窗口"啪"地消失。
        /// 先把"正在关闭"这句话画出来，用户才知道是程序在干活，不是崩了。
        /// </summary>
        private void ClosingSoon(UpdatePlan plan)
        {
            _updated = true;      // 从这一刻起"关窗"不再被拦：SW 要退出，窗口必须能跟着消失
            _busy = true;

            _btnNow.Visible = false;
            _btnLater.Visible = false;
            _bar.Value = 100;

            _lblHint.Text = "正在关闭 SolidWorks（不保存任何文件），请不要操作。";
            _lblHint.ForeColor = Theme.Success;

            SetStatus("正在关闭 SolidWorks…\r\n" +
                      "关闭后更新程序会自动替换文件并重新注册，完成后再打开 SolidWorks 就是 v" +
                      plan.VersionText + " 了。",
                      Theme.Success);

            // 注意必须写全 System.Windows.Forms.Timer：文件头同时 using 了 System.Threading，
            // 直接写 Timer 会和 System.Threading.Timer 冲突（CS0104）
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 700;
            t.Tick += delegate
            {
                try { t.Stop(); t.Dispose(); } catch { }

                try
                {
                    SwSessionCloser.CloseNow(_app);
                }
                catch (Exception ex)
                {
                    // ExitApp 失败也不要紧：更新脚本等不到进程消失会强制结束它
                    UpdateChecker.Log("ExitApp 失败（交给更新脚本强制关闭）：" + ex.Message);
                }
            };
            t.Start();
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
            // 只在"还没开始收尾"时拦住关窗：下载中关会留下半个 zip，
            // 保存到一半关会让用户以为存好了。
            // 一旦进入收尾（_updated），就必须放行 —— 否则 SW 退出时可能被这个窗口卡住。
            if (_busy && !_updated)
            {
                e.Cancel = true;
                return;
            }

            try { _cts.Cancel(); } catch { }
            base.OnFormClosing(e);
        }

        #endregion
    }
}
