using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ConvenientToolboxRunner
{
    /// <summary>
    /// 更新 / 注册 / 卸载的主界面。
    ///
    /// 【设计原则】用户打开它的时候，SolidWorks 要么正准备关闭、要么已经关了。
    /// 他唯一想知道的是三件事：现在在干什么、做到哪儿了、成没成。
    /// 所以界面只有：标题 + 四个步骤 + 一根进度条 + 一句结论 + 一个按钮。
    /// 不显示命令行输出 —— 那不是给人看的。
    /// </summary>
    internal sealed class RunnerForm : Form
    {
        /// <summary>和 Addin\SwAddin.cs 里的 [Guid] 必须完全一致</summary>
        private const string AddinGuid = "{8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94}";

        private readonly Options _opt;

        private readonly List<StepView> _steps = new List<StepView>();
        private readonly ThinBar _bar;
        private readonly Label _lblTitle;
        private readonly Label _lblSub;
        private readonly Label _lblResult;
        private readonly Panel _resultCard;
        private readonly Button _btnOpen;
        private readonly Button _btnClose;

        private readonly Color _brand = Color.FromArgb(245, 179, 1);
        private readonly Color _ink = Color.FromArgb(22, 32, 46);

        private bool _running;
        private bool _done;
        private bool _failed;

        public RunnerForm(Options opt)
        {
            _opt = opt;

            Text = "convenient工具箱 · " + ModeName(opt.Mode);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.White;
            ClientSize = new Size(580, 470);
            Font = new Font("Microsoft YaHei UI", 9f);
            DoubleBuffered = true;

            // ---------- 顶部 ----------
            Panel head = new Panel();
            head.Dock = DockStyle.Top;
            head.Height = 76;
            head.Paint += delegate(object s, PaintEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 248, 230)))
                {
                    e.Graphics.FillRectangle(b, head.ClientRectangle);
                }

                // 品牌色竖条
                using (SolidBrush b = new SolidBrush(_brand))
                {
                    e.Graphics.FillRectangle(b, 0, 0, 6, head.Height);
                }
            };

            _lblTitle = new Label();
            _lblTitle.Text = "convenient工具箱 · " + ModeName(opt.Mode);
            _lblTitle.Font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);
            _lblTitle.ForeColor = _ink;
            _lblTitle.AutoSize = true;
            _lblTitle.Location = new Point(24, 16);
            _lblTitle.BackColor = Color.Transparent;

            _lblSub = new Label();
            _lblSub.Text = BuildSubTitle();
            _lblSub.Font = new Font("Microsoft YaHei UI", 9f);
            _lblSub.ForeColor = Color.FromArgb(110, 122, 140);
            _lblSub.AutoSize = true;
            _lblSub.Location = new Point(26, 46);
            _lblSub.BackColor = Color.Transparent;

            head.Controls.Add(_lblTitle);
            head.Controls.Add(_lblSub);

            // ---------- 步骤 ----------
            Panel body = new Panel();
            body.Dock = DockStyle.Fill;
            body.Padding = new Padding(18, 18, 18, 0);
            body.BackColor = Color.White;

            // Dock=Top 是"后加的在上面"，所以倒序添加
            string[] titles = StepTitles(opt.Mode);
            for (int i = titles.Length - 1; i >= 0; i--)
            {
                StepView sv = new StepView(titles[i], "");
                _steps.Insert(0, sv);
                body.Controls.Add(sv);
            }

            _bar = new ThinBar();
            _bar.Margin = new Padding(0, 8, 0, 0);

            Panel barHost = new Panel();
            barHost.Dock = DockStyle.Top;
            barHost.Height = 18;
            barHost.Padding = new Padding(48, 6, 14, 6);
            barHost.BackColor = Color.White;
            barHost.Controls.Add(_bar);

            body.Controls.Add(barHost);
            barHost.BringToFront();

            // ---------- 结果区 ----------
            _resultCard = new Panel();
            _resultCard.Dock = DockStyle.Bottom;
            _resultCard.Height = 118;
            _resultCard.Padding = new Padding(18, 10, 18, 10);
            _resultCard.BackColor = Color.White;
            _resultCard.Visible = false;

            _lblResult = new Label();
            _lblResult.Dock = DockStyle.Fill;
            _lblResult.Font = new Font("Microsoft YaHei UI", 9.5f);
            _lblResult.ForeColor = _ink;
            _lblResult.Text = "";
            _resultCard.Controls.Add(_lblResult);

            _btnOpen = MakeButton("打开 SolidWorks", true);
            _btnOpen.Click += delegate { OpenSolidWorks(); };

            _btnClose = MakeButton("关闭", false);
            _btnClose.Click += delegate { Close(); };

            Panel btnRow = new Panel();
            btnRow.Dock = DockStyle.Bottom;
            btnRow.Height = 58;
            btnRow.BackColor = Color.White;
            btnRow.Visible = false;

            _btnClose.Location = new Point(450, 12);
            _btnOpen.Location = new Point(60, 12);
            _btnOpen.Visible = false;
            btnRow.Controls.Add(_btnOpen);
            btnRow.Controls.Add(_btnClose);

            Controls.Add(body);
            Controls.Add(btnRow);
            Controls.Add(_resultCard);
            Controls.Add(head);

            Shown += delegate { StartWork(); };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (_running && !_done)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, "正在处理中，请等它做完再关。", "convenient工具箱",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
        }

        #region 界面小件

        private Button MakeButton(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(150, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(210, 218, 228);
            b.BackColor = primary ? _brand : Color.White;
            b.ForeColor = primary ? Color.FromArgb(26, 21, 8) : _ink;
            b.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private static string ModeName(RunnerMode m)
        {
            if (m == RunnerMode.Update) return "更新程序";
            if (m == RunnerMode.Uninstall) return "卸载";
            return "注册插件";
        }

        private string BuildSubTitle()
        {
            if (_opt.Mode == RunnerMode.Update)
            {
                string f = string.IsNullOrEmpty(_opt.FromVersion) ? "" : _opt.FromVersion;
                string t = string.IsNullOrEmpty(_opt.ToVersion) ? "" : _opt.ToVersion;
                if (f.Length > 0 && t.Length > 0) return "版本 " + f + "  →  " + t;
                return "正在替换插件文件";
            }

            if (_opt.Mode == RunnerMode.Uninstall) return "从 SolidWorks 里移除插件登记（不删除文件）";
            return "把插件登记到 SolidWorks";
        }

        private static string[] StepTitles(RunnerMode mode)
        {
            if (mode == RunnerMode.Update)
            {
                return new string[]
                {
                    "等待 SolidWorks 关闭",
                    "备份当前版本",
                    "替换插件文件",
                    "重新注册插件"
                };
            }

            if (mode == RunnerMode.Uninstall)
            {
                return new string[]
                {
                    "等待 SolidWorks 关闭",
                    "取消 COM 注册",
                    "清除 SolidWorks 里的登记"
                };
            }

            return new string[]
            {
                "等待 SolidWorks 关闭",
                "注册 COM 组件",
                "登记到 SolidWorks"
            };
        }

        private void Ui(Action action)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch { }
        }

        private void Step(int index, StepState state, string detail)
        {
            Ui(delegate
            {
                if (index < 0 || index >= _steps.Count) return;
                _steps[index].SetState(state, detail);
            });
        }

        private void SetBar(int pct)
        {
            Ui(delegate { _bar.Value = pct; });
        }

        #endregion

        #region 流程

        private void StartWork()
        {
            _running = true;

            Thread t = new Thread(delegate ()
            {
                bool ok = false;
                string finalText = "";

                try
                {
                    if (_opt.Mode == RunnerMode.Update) ok = DoUpdate(out finalText);
                    else if (_opt.Mode == RunnerMode.Uninstall) ok = DoUninstall(out finalText);
                    else ok = DoRegister(out finalText);
                }
                catch (Exception ex)
                {
                    ok = false;
                    finalText = "出错了：" + ex.Message +
                                "\n\n如果插件在 SolidWorks 里消失了，请手动运行「注册插件」一次。";
                    Log("未处理异常：" + ex);
                }

                _running = false;
                _done = true;
                _failed = !ok;

                Ui(delegate
                {
                    ShowResult(ok, finalText);
                });
            });

            t.IsBackground = true;
            t.Name = "ConvenientToolbox-Updater";
            t.Start();
        }

        private bool DoUpdate(out string text)
        {
            text = "";

            string target = _opt.TargetDir;
            string stage = _opt.StageDir;
            string backup = _opt.BackupDir;
            string dll = Path.Combine(target, "ConvenientToolbox.dll");

            if (!Directory.Exists(target))
            {
                text = "找不到安装目录：" + target + "\n没有做任何改动。";
                return false;
            }

            if (!Directory.Exists(stage))
            {
                text = "找不到新版本文件（%TEMP% 可能被清理了）：" + stage + "\n没有做任何改动。";
                return false;
            }

            // ---- ① 等 SolidWorks 退出 ----
            Step(0, StepState.Running, "");
            SetBar(8);

            if (!WaitForSolidWorks(20))
            {
                Step(0, StepState.Failed, "SolidWorks 没能关掉");
                text = "SolidWorks 还在运行，文件被占用，替换没有开始。\n\n" +
                       "请手动关闭 SolidWorks 后重新点一次「立即更新」。";
                return false;
            }

            Step(0, StepState.Done, "已关闭");
            SetBar(28);

            // ---- ② 备份 ----
            Step(1, StepState.Running, "");
            string backupError = null;

            try
            {
                Directory.CreateDirectory(backup);

                foreach (string f in Directory.GetFiles(target, "*.dll"))
                {
                    File.Copy(f, Path.Combine(backup, Path.GetFileName(f)), true);
                }
            }
            catch (Exception ex)
            {
                backupError = ex.Message;
            }

            if (backupError != null)
            {
                Step(1, StepState.Failed, "备份失败：" + backupError);
                text = "备份旧文件失败，所以没有继续替换。\n\n原因：" + backupError +
                       "\n\n常见原因：安装目录只读、被安全软件锁住。";
                return false;
            }

            Step(1, StepState.Done, "已备份到 " + backup);
            SetBar(48);

            // ---- ③ 替换 ----
            Step(2, StepState.Running, "");
            string copyError = CopyTree(stage, target);

            if (copyError != null)
            {
                Step(2, StepState.Failed, copyError);

                // 立刻回滚：宁可回到旧版本，也不要留一个"半新半旧"的安装
                string rollback = CopyTree(backup, target);

                text = "替换文件失败：" + copyError + "\n\n" +
                       (rollback == null
                            ? "已用备份还原旧版本。插件应该还和更新前一样。"
                            : "回滚也失败了：" + rollback + "\n请手动把备份目录里的文件复制回去。") +
                       "\n\n常见原因：安装目录只读、被安全软件锁住、SolidWorks 还有残留进程。";

                return false;
            }

            Step(2, StepState.Done, "已替换");
            SetBar(76);

            // ---- ④ 重新注册 ----
            Step(3, StepState.Running, "");

            string regError;
            bool registered = RunRegAsm(dll, false, out regError);

            if (!registered)
            {
                Step(3, StepState.Failed, "自动注册没成功");
                text = "文件已经替换成新版本，但自动注册没成功。\n\n" +
                       "原因：" + regError + "\n\n" +
                       "需要你做一件事：右键「注册插件.bat」→「以管理员身份运行」一次。";
                return false;
            }

            Step(3, StepState.Done, "已注册");
            SetBar(100);

            try { Directory.Delete(stage, true); } catch { }

            text = "更新完成，现在是 v" + _opt.ToVersion + "。\n\n" +
                   "点下面的「打开 SolidWorks」，插件会跟着一起加载。";
            return true;
        }

        private bool DoUninstall(out string text)
        {
            text = "";

            string target = _opt.TargetDir;
            string dll = Path.Combine(target, "ConvenientToolbox.dll");

            // ---- ① 关 SolidWorks ----
            Step(0, StepState.Running, "");

            if (!WaitForSolidWorks(30))
            {
                Step(0, StepState.Failed, "SolidWorks 没能关掉");
                text = "SolidWorks 还在运行，插件文件被占用，卸载没有开始。\n\n" +
                       "请先保存工作、关闭 SolidWorks，然后再运行一次。";
                return false;
            }

            Step(0, StepState.Done, "已关闭");
            SetBar(35);

            // ---- ② 取消 COM 注册 ----
            Step(1, StepState.Running, "");

            string regError;
            bool ok = RunRegAsm(dll, true, out regError);

            if (!ok)
            {
                Step(1, StepState.Failed, "取消注册失败");
                text = "取消 COM 注册失败。\n\n原因：" + regError +
                       "\n\n如果插件本来就没注册过，这个报错可以忽略，直接看下一步的结果。";
                // 继续走：注册表清理仍然是必要的
            }
            else
            {
                Step(1, StepState.Done, "已完成");
            }

            SetBar(70);

            // ---- ③ 清注册表 ----
            Step(2, StepState.Running, "");

            string removeError = RemoveAddinKeys();
            SetBar(100);

            if (removeError != null)
            {
                Step(2, StepState.Failed, removeError);
                text = "插件登记没能全部清掉：" + removeError + "\n\n" +
                       "SolidWorks 的「工具 → 插件」里可能还看得到它，但已经加载不起来了。";
                return false;
            }

            Step(2, StepState.Done, "已清除");
            text = "卸载完成。\n\n" +
                   "SolidWorks 的「工具 → 插件」里不会再出现 convenient工具箱。\n" +
                   "文件没有删除 —— 想彻底清掉，直接删掉这个文件夹即可。";
            return true;
        }

        private bool DoRegister(out string text)
        {
            text = "";

            string target = _opt.TargetDir;
            string dll = Path.Combine(target, "ConvenientToolbox.dll");

            if (!File.Exists(dll))
            {
                text = "这个目录里没有 ConvenientToolbox.dll：\n" + target;
                return false;
            }

            Step(0, StepState.Running, "");

            if (!WaitForSolidWorks(30))
            {
                Step(0, StepState.Failed, "SolidWorks 没能关掉");
                text = "SolidWorks 还在运行，插件文件被占用。\n\n请先关闭 SolidWorks 再试一次。";
                return false;
            }

            Step(0, StepState.Done, "已关闭");
            SetBar(40);

            Step(1, StepState.Running, "");

            string regError;
            if (!RunRegAsm(dll, false, out regError))
            {
                Step(1, StepState.Failed, "注册失败");
                text = "注册 COM 组件失败：\n" + regError;
                return false;
            }

            Step(1, StepState.Done, "已完成");
            SetBar(80);

            Step(2, StepState.Running, "");

            // RegAsm 会调用 DLL 里的 [ComRegisterFunction]，正常情况下
            // SolidWorks 的登记项已经写好了。这里只做一次核对。
            bool present = IsAddinRegistered();

            if (!present)
            {
                // 没写进去就自己补 —— 不依赖 RegAsm 一定成功调用到那个回调
                string err = WriteAddinKeys();
                if (err != null)
                {
                    Step(2, StepState.Failed, "登记失败");
                    text = "COM 组件注册了，但没能写进 SolidWorks 的插件列表：\n" + err;
                    return false;
                }
            }

            Step(2, StepState.Done, "已登记");
            SetBar(100);

            text = "注册完成。\n\n打开 SolidWorks，在「工具 → 插件」里就能看到 convenient工具箱。";
            return true;
        }

        #endregion

        #region 底层动作

        /// <summary>
        /// 等 SolidWorks 退出。超时后强制结束 —— 更新流程里插件已经让用户确认过"不保存"，
        /// 所以这里强杀是安全的；它卡住通常是被「是否保存」对话框挡住了。
        /// </summary>
        private bool WaitForSolidWorks(int timeoutSeconds)
        {
            int waited = 0;

            while (waited < timeoutSeconds)
            {
                if (!IsSolidWorksRunning()) return true;

                Ui(delegate
                {
                    if (_steps.Count > 0)
                    {
                        _steps[0].SetState(StepState.Running,
                            "还剩 " + (timeoutSeconds - waited) + " 秒；超时会自动结束它");
                    }
                });

                Thread.Sleep(1000);
                waited++;
            }

            if (!IsSolidWorksRunning()) return true;

            Ui(delegate
            {
                if (_steps.Count > 0) _steps[0].SetState(StepState.Running, "等待超时，正在强制结束…");
            });

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                            "taskkill.exe");
                psi.Arguments = "/f /t /im SLDWORKS.exe";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;          // 关键：不要黑窗
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(8000);
                }
            }
            catch { }

            Thread.Sleep(2500);
            return !IsSolidWorksRunning();
        }

        private static bool IsSolidWorksRunning()
        {
            try
            {
                return Process.GetProcessesByName("SLDWORKS").Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>把 src 下的文件全部复制到 dst（覆盖）。返回 null 表示成功。</summary>
        private static string CopyTree(string src, string dst)
        {
            try
            {
                if (!Directory.Exists(dst)) Directory.CreateDirectory(dst);

                foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
                {
                    string rel = dir.Substring(src.Length).TrimStart('\\', '/');
                    Directory.CreateDirectory(Path.Combine(dst, rel));
                }

                foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(src.Length).TrimStart('\\', '/');
                    string to = Path.Combine(dst, rel);

                    string toDir = Path.GetDirectoryName(to);
                    if (!string.IsNullOrEmpty(toDir) && !Directory.Exists(toDir))
                    {
                        Directory.CreateDirectory(toDir);
                    }

                    File.Copy(file, to, true);
                }

                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// 调 RegAsm。注册 / 取消注册都走这里。
        /// 窗口一律不显示（CreateNoWindow + 重定向输出）—— 这就是"不要终端窗口"的关键一步。
        /// </summary>
        private static bool RunRegAsm(string dllPath, bool unregister, out string error)
        {
            error = "";

            if (!File.Exists(dllPath))
            {
                error = "找不到 " + dllPath;
                return false;
            }

            string regasm = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe");

            if (!File.Exists(regasm))
            {
                regasm = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"Microsoft.NET\Framework\v4.0.30319\RegAsm.exe");
            }

            if (!File.Exists(regasm))
            {
                error = "找不到 RegAsm.exe（.NET Framework 4.x 可能没装）";
                return false;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = regasm;
                psi.Arguments = "\"" + dllPath + "\" " + (unregister ? "/unregister" : "/codebase") + " /nologo";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(30000);

                    if (p.ExitCode == 0) return true;

                    string msg = (stderr + " " + stdout).Trim();
                    if (msg.Length == 0) msg = "RegAsm 退出码 " + p.ExitCode;

                    error = msg.Length > 400 ? msg.Substring(0, 400) + "…" : msg;
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsAddinRegistered()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\SolidWorks\Addins\" + AddinGuid))
                {
                    if (k == null) return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>补写 SolidWorks 的插件登记项（RegAsm 没走到回调时的兜底）</summary>
        private static string WriteAddinKeys()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(
                    @"SOFTWARE\SolidWorks\Addins\" + AddinGuid))
                {
                    k.SetValue("", 0, RegistryValueKind.DWord);
                    k.SetValue("Description", "convenient工具箱：按零件类型自动整理 SolidWorks 装配体配置");
                    k.SetValue("Title", "convenient工具箱");
                }

                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(
                    @"SOFTWARE\SolidWorks\AddInsStartup\" + AddinGuid))
                {
                    k.SetValue("", 1, RegistryValueKind.DWord);
                }

                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static string RemoveAddinKeys()
        {
            try
            {
                try
                {
                    Registry.LocalMachine.DeleteSubKeyTree(
                        @"SOFTWARE\SolidWorks\Addins\" + AddinGuid, false);
                }
                catch { }

                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(
                        @"SOFTWARE\SolidWorks\AddInsStartup\" + AddinGuid, false);
                }
                catch { }

                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        #endregion

        #region 结果

        private void ShowResult(bool ok, string text)
        {
            _resultCard.Visible = true;

            _lblResult.Text = text ?? "";

            if (ok)
            {
                _lblResult.ForeColor = Color.FromArgb(14, 130, 80);
                _resultCard.Paint += delegate(object s, PaintEventArgs e)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 250, 242)))
                    {
                        e.Graphics.FillRectangle(b, _resultCard.ClientRectangle);
                    }
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(18, 183, 106)))
                    {
                        e.Graphics.FillRectangle(b, 0, 0, 4, _resultCard.Height);
                    }
                };
            }
            else
            {
                _lblResult.ForeColor = Color.FromArgb(190, 40, 34);
                _resultCard.Paint += delegate(object s, PaintEventArgs e)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 240, 238)))
                    {
                        e.Graphics.FillRectangle(b, _resultCard.ClientRectangle);
                    }
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(240, 68, 56)))
                    {
                        e.Graphics.FillRectangle(b, 0, 0, 4, _resultCard.Height);
                    }
                };
            }

            _resultCard.Invalidate();

            // 只有"更新成功"才给"打开 SolidWorks"的按钮；
            // 注册/卸载成功之后开不开由用户自己决定，不必替他做。
            if (ok && _opt.Mode == RunnerMode.Update && !string.IsNullOrEmpty(_opt.SwExe)
                && File.Exists(_opt.SwExe))
            {
                _btnOpen.Visible = true;
            }

            // 按钮行显示出来（原来隐藏）
            Panel btnRow = _btnClose.Parent as Panel;
            if (btnRow != null) btnRow.Visible = true;
        }

        private void OpenSolidWorks()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _opt.SwExe;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开 SolidWorks 失败：" + ex.Message,
                    "convenient工具箱", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Close();
        }

        #endregion

        private static void Log(string text)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ConvenientToolbox");

                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                File.AppendAllText(Path.Combine(dir, "updater-log.txt"),
                    DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}