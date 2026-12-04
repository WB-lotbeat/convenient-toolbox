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
        private const int Pad = 24;

        private readonly UpdateInfo _info;

        /// <summary>要保存 / 要关闭的那个 SolidWorks。全部流程都在它身上做。</summary>
        private readonly ISldWorks _app;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private Label _lblVersion;
        private TextBox _txtNotes;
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
            // 这句话必须在点按钮之前就看得见：它会保存文件、还会把 SolidWorks 关掉。
            // 用警告色而不是灰色 —— 灰字会被当成"免责声明"直接跳过。
            _lblHint.Text = "确认后会先自动保存所有文件，再关闭 SolidWorks（全部进程），然后替换插件。\r\n" +
                            "你的装配体内容不会被改动；更新完需要你自己重新打开 SolidWorks。";
            _lblHint.Font = Theme.Small;
            _lblHint.ForeColor = Theme.Warning;
            _lblHint.AutoSize = false;
            _lblHint.Location = new Point(Pad + 1, 250);
            _lblHint.Size = new Size(textW, 38);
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

                // 下载完就回到界面线程：接下来要弹确认框、要保存文档、要关 SW，
                // 全是有副作用的动作，而且 COM 是单线程套间，Save3 必须在主线程上做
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
        /// 下载完成 → 检查有没有"存不了"的文档 → 问一次「准备好了吗」→ 保存 → 关闭 SolidWorks。
        ///
        /// 【为什么确认框放在这里，而不是点「立即更新」那一刻】
        /// 点按钮时只是下载，还没有任何不可逆动作。真正的分界线是"开始保存并关闭 SW"。
        /// 确认框贴着这条线，用户此刻清楚自己手上开着哪几个文件、下一步会付出什么代价。
        ///
        /// 【顺序为什么是"先保存、后启动脚本"】
        /// 更新脚本一旦跑起来就会等 SolidWorks 退出，等不到就强杀。所以必须先把文档存干净，
        /// 存不干净就**根本不启动它** —— 否则等于程序帮着把没存的东西杀掉。
        /// 代价是：如果用户在 UAC 弹窗上点了"否"，文件已经被保存了，但更新没开始。
        /// 这个代价可以接受（保存本身不会伤害任何人）。
        /// </summary>
        private void ReadyToApply(UpdatePlan plan)
        {
            if (_updated || IsDisposed) return;

            // ---- ① 体检：有"从未保存过"的文档就停下（关掉就真没了） ----
            SaveAllReport pre;
            try
            {
                pre = SwSessionSaver.Inspect(_app);
            }
            catch (Exception ex)
            {
                AbortUpdate("读取 SolidWorks 里打开的文档失败：" + ex.Message + "\r\n更新没有开始。");
                return;
            }

            if (pre.NeverSaved.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("下面这些文档从来没保存到磁盘，更新时无法自动保存：");
                sb.AppendLine();

                for (int i = 0; i < pre.NeverSaved.Count && i < 10; i++)
                {
                    sb.AppendLine("· " + pre.NeverSaved[i]);
                }

                if (pre.NeverSaved.Count > 10) sb.AppendLine("……");
                sb.AppendLine();
                sb.AppendLine("请先给它们「另存为」一个文件，再回来点「重试」。");
                sb.AppendLine();
                sb.AppendLine("（虚拟件不在此列：它们的数据存在装配体内部，会随装配体一起保存。）");
                sb.AppendLine("（这次更新没有开始，SolidWorks 也没有被关掉。）");

                AbortUpdate("有 " + pre.NeverSaved.Count + " 个文档从未保存，已停止更新。");
                MessageForm.ShowInfo(Owner, "先保存这些文档", sb.ToString());
                return;
            }

            // ---- ② 问这一次 ----
            if (!MessageForm.ShowChoice(Owner, "准备好了吗？",
                                        BuildReadyText(pre, plan), "开始更新", "取消"))
            {
                AbortUpdate("已取消。SolidWorks 没有被动过，文件也没有被保存。");
                return;
            }

            // ---- ③ 保存全部 ----
            SetStatus("正在保存已打开的文档…", Theme.TextSecondary);

            SaveAllReport saved;
            try
            {
                saved = SwSessionSaver.SaveAll(_app, delegate (string text)
                {
                    SetStatus(text, Theme.TextSecondary);
                    Application.DoEvents();     // 大装配体存盘要几秒，不刷界面看起来像卡死
                });
            }
            catch (Exception ex)
            {
                AbortUpdate("保存文档时出错：" + ex.Message + "\r\n更新已停止，SolidWorks 没有被关闭。");
                return;
            }

            if (saved.HasRisk)
            {
                AbortUpdate("有文档没能保存，更新已停止（SolidWorks 没有被关闭）。");
                MessageForm.ShowInfo(Owner, "保存没有全部成功", BuildSaveFailText(saved));
                return;
            }

            // ---- ④ 启动更新脚本（会弹 UAC，需要点「是」） ----
            string err;
            if (!UpdateInstaller.Launch(plan, out err))
            {
                AbortUpdate(err + "\r\n\r\n文件已经保存好了，更新没有开始。");
                return;
            }

            // ---- ⑤ 关掉 SolidWorks ----
            ClosingSoon(plan, saved);
        }

        /// <summary>确认框正文：把"会发生什么"逐条摆出来，而不是一句"确定吗"</summary>
        private string BuildReadyText(SaveAllReport pre, UpdatePlan plan)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("即将从 " + AppVersion.Display + " 更新到 " + plan.VersionText + "。");
            sb.AppendLine();
            sb.AppendLine("确认后，程序会按顺序自动做这几件事：");
            sb.AppendLine();

            if (pre.Total == 0)
            {
                sb.AppendLine("1. 保存文件 —— 现在没有打开的文档，跳过");
            }
            else
            {
                sb.AppendLine("1. 保存所有已打开的文件");
                sb.AppendLine("   开着 " + pre.Total + " 个文档，其中 " + pre.Dirty + " 个有未保存的修改。");
                sb.AppendLine("   只保存、不另存：路径和文件名都不会变。");

                // 虚拟件要说清楚：用户看到"没有文件"会以为存不上，其实数据在装配体里
                if (pre.Virtual.Count > 0)
                {
                    sb.AppendLine("   其中 " + pre.Virtual.Count + " 个是虚拟件，数据存在装配体内部，" +
                                  "会随所在装配体一起保存，不会单独生成文件。");
                }
            }

            sb.AppendLine("2. 关闭 SolidWorks 的全部进程");
            sb.AppendLine("   不会弹「是否保存」，也不需要你手动关窗口。");
            sb.AppendLine("3. 替换插件文件并重新注册");
            sb.AppendLine("4. 更新完成后，需要你自己重新打开 SolidWorks");
            sb.AppendLine();
            sb.AppendLine("确认现在开始吗？");

            return sb.ToString();
        }

        /// <summary>保存失败时把"是哪几个、为什么"说清楚，别让用户对着"失败"两个字发呆</summary>
        private string BuildSaveFailText(SaveAllReport r)
        {
            StringBuilder sb = new StringBuilder();

            if (r.Failed.Count > 0)
            {
                sb.AppendLine("保存失败 " + r.Failed.Count + " 个：");
                for (int i = 0; i < r.Failed.Count && i < 8; i++) sb.AppendLine("· " + r.Failed[i]);
                sb.AppendLine();
            }

            if (r.StillDirty.Count > 0)
            {
                sb.AppendLine("保存后仍显示「已修改」的 " + r.StillDirty.Count + " 个：");
                for (int i = 0; i < r.StillDirty.Count && i < 8; i++) sb.AppendLine("· " + r.StillDirty[i]);
                sb.AppendLine();
            }

            if (r.NeverSaved.Count > 0)
            {
                sb.AppendLine("从未保存过的 " + r.NeverSaved.Count + " 个：");
                for (int i = 0; i < r.NeverSaved.Count && i < 8; i++) sb.AppendLine("· " + r.NeverSaved[i]);
                sb.AppendLine();
            }

            sb.Append("常见原因：文件是只读的、被别的程序占着、PDM 里没有检出。");
            sb.Append("处理完再点「重试」，已经保存成功的不会重复写。");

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
        private void ClosingSoon(UpdatePlan plan, SaveAllReport saved)
        {
            _updated = true;      // 从这一刻起"关窗"不再被拦：SW 要退出，窗口必须能跟着消失
            _busy = true;

            _btnNow.Visible = false;
            _btnLater.Visible = false;
            _bar.Value = 100;

            _lblHint.Text = "正在关闭 SolidWorks（全部进程），请不要操作。";
            _lblHint.ForeColor = Theme.Success;

            SetStatus("已保存 " + saved.Saved + " 个文档。正在关闭 SolidWorks…\r\n" +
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
                    UpdateChecker.Log("更新：保存完成，开始关闭 SolidWorks");
                    if (_app != null) _app.ExitApp();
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
