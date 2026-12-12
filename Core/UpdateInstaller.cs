using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ConvenientToolbox.Core
{
    /// <summary>
    /// 一次准备好的更新：包已经下载好、解压好、校验过了，就等替换文件。
    /// </summary>
    public class UpdatePlan
    {
        public bool Ok;
        public string Error = "";

        /// <summary>解压后的新文件所在目录（里面应该有 ConvenientToolbox.dll）</summary>
        public string StageDir = "";

        /// <summary>插件当前所在的安装目录（要被覆盖的那个）</summary>
        public string TargetDir = "";

        /// <summary>旧文件备份目录（替换失败时用来还原）</summary>
        public string BackupDir = "";

        /// <summary>要更新到的版本，例如 "1.1.1"</summary>
        public string VersionText = "";
    }

    /// <summary>
    /// 更新安装器：下载 zip → 解压 → 校验版本 → 生成替换脚本 → 提权启动脚本。
    ///
    /// ============================================================
    /// 【为什么不能直接 File.Copy 覆盖 DLL —— 这是整个功能最核心的坑】
    /// ============================================================
    /// DLL 一旦被 SolidWorks 通过 COM 加载，就被**进程锁住**了：
    ///   · 文件句柄没释放，任何写入都会抛 IOException「另一个程序正在使用此文件」；
    ///   · 就算 Write 成功，插件也已经把代码加载进内存，不重启不生效，
    ///     而"重启"就意味着 DLL 会先被卸载 —— 一卸载文件句柄又回来了，等于白改。
    ///
    /// 所以唯一可靠的做法是「**让另一个进程在我退出之后替换我**」：
    ///   1. 插件只负责把新文件下载、解压到临时目录（这一步不碰旧 DLL）；
    ///   2. 生成一个 .bat，它先循环等 SLDWORKS.exe 消失；
    ///   3. 用户关掉 SolidWorks（插件随之卸载、文件解锁）；
    ///   4. .bat 这时才复制文件、调 RegAsm 重新注册；
    ///   5. 用户重新打开 SolidWorks，加载的就是新 DLL。
    ///
    /// 这个 .bat 需要管理员权限（RegAsm 要写 HKLM 注册表，覆盖 Program Files 也要），
    /// 所以用 runas 启动 —— 用户会看到一次 UAC 弹窗，这是正常的。
    /// ============================================================
    /// </summary>
    public static class UpdateInstaller
    {
        /// <summary>临时工作目录：%LocalAppData%\ConvenientToolbox\update</summary>
        public static string WorkDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ConvenientToolbox", "update");
            }
        }

        /// <summary>插件当前所在的目录（DLL 就放在这里，替换也是替换这里）</summary>
        public static string InstallDir
        {
            get
            {
                try
                {
                    string p = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(p)) return Path.GetDirectoryName(p);
                }
                catch { }

                return "";
            }
        }

        #region 准备（下载 + 解压 + 校验）

        /// <summary>
        /// 把更新包准备好。**只写临时目录，绝不碰正在运行的 DLL。**
        /// progress 会收到 (百分比, 说明文字)，由调用方决定怎么显示（跨线程要自己 Invoke）。
        /// </summary>
        public static UpdatePlan Prepare(UpdateInfo info, Action<int, string> progress,
                                         CancellationToken cancel)
        {
            UpdatePlan plan = new UpdatePlan();
            plan.VersionText = info == null ? "" : info.VersionText;
            plan.TargetDir = InstallDir;

            if (info == null || info.AssetUrl.Length == 0)
            {
                plan.Error = "这个版本没有提供 zip 安装包，无法自动更新。";
                return plan;
            }

            if (string.IsNullOrEmpty(plan.TargetDir) || !Directory.Exists(plan.TargetDir))
            {
                plan.Error = "找不到插件自己的安装目录，无法自动更新。";
                return plan;
            }

            try
            {
                // ---- 0. 清掉上一次的残留 ----
                // 清不掉也不致命（可能被上次的更新脚本占着），继续往下走；
                // 真要用到同名文件时，解压那一步会给出明确的错误。
                try
                {
                    if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, true);
                }
                catch { }
                Directory.CreateDirectory(WorkDir);

                string zipPath = Path.Combine(WorkDir, "update.zip");
                string stageRoot = Path.Combine(WorkDir, "stage");

                // ---- 1. 下载 ----
                Report(progress, 0, "正在连接 GitHub…");
                string err;
                if (!Download(info.AssetUrl, zipPath, progress, cancel, out err))
                {
                    plan.Error = err;
                    return plan;
                }

                if (cancel.IsCancellationRequested)
                {
                    plan.Error = "已取消。";
                    return plan;
                }

                // ---- 2. 解压 ----
                Report(progress, 92, "正在解压更新包…");
                Directory.CreateDirectory(stageRoot);
                ZipFile.ExtractToDirectory(zipPath, stageRoot);

                // ---- 3. 找到真正放 DLL 的那一层 ----
                // 打包时可能把文件平铺在 zip 根目录，也可能套了一层文件夹，
                // 两种都得认。判据就是「哪一层有 ConvenientToolbox.dll」。
                string dll = FindMainDll(stageRoot);
                if (dll.Length == 0)
                {
                    plan.Error = "更新包里没有 ConvenientToolbox.dll，这个包不完整，已放弃更新。";
                    UpdateChecker.Log("更新包校验失败：没找到主 DLL");
                    return plan;
                }

                plan.StageDir = Path.GetDirectoryName(dll);

                // ---- 4. 校验包里 DLL 的版本号 ----
                // 这一步能挡掉"拿旧包当新包发"这类事故：
                // 如果 zip 里 DLL 的版本和 Release 上写的版本对不上，宁可不更新。
                string dllVer;
                if (TryReadDllVersion(dll, out dllVer))
                {
                    if (!SameVersion(dllVer, info.Version))
                    {
                        plan.Error = "更新包里的程序版本（" + dllVer + "）与发布版本（" +
                                     info.VersionText + "）不一致，为安全起见已放弃更新。\r\n" +
                                     "请联系发布者确认这个 Release 的 zip 是不是漏了重新编译。";
                        UpdateChecker.Log("版本不一致：包内 " + dllVer + "，发布 " + info.VersionText);
                        return plan;
                    }
                }
                else
                {
                    // 读不出来不阻断（比如被安全软件锁了），只记日志
                    UpdateChecker.Log("提示：读不出包内 DLL 的版本号，跳过这一步校验");
                }

                // ---- 5. 备份目录 ----
                plan.BackupDir = Path.Combine(WorkDir,
                    "backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

                Report(progress, 100, "更新包已准备好");
                plan.Ok = true;
                return plan;
            }
            catch (Exception ex)
            {
                plan.Error = "准备更新失败：" + ex.Message;
                UpdateChecker.Log("准备更新异常：" + ex.GetType().Name + " - " + ex.Message);
                return plan;
            }
        }

        /// <summary>下载 zip。带进度回调，最长等 5 分钟。</summary>
        private static bool Download(string url, string dest, Action<int, string> progress,
                                     CancellationToken cancel, out string error)
        {
            error = "";

            try
            {
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "ConvenientToolbox-Updater");

                    Exception failed = null;
                    bool finished = false;

                    using (ManualResetEventSlim done = new ManualResetEventSlim(false))
                    {
                        wc.DownloadProgressChanged += delegate (object s, DownloadProgressChangedEventArgs e)
                        {
                            // 0~90 留给下载，后面 10 给解压
                            int pct = (int)(e.ProgressPercentage * 0.9);
                            string mb = (e.BytesReceived / 1024.0 / 1024.0).ToString("0.0") + " MB";
                            Report(progress, pct, "正在下载更新包… " + e.ProgressPercentage + "%（" + mb + "）");
                        };

                        wc.DownloadFileCompleted += delegate (object s, AsyncCompletedEventArgs e)
                        {
                            failed = e.Error;
                            finished = true;
                            done.Set();
                        };

                        wc.DownloadFileAsync(new Uri(url), dest);

                        // 每 200ms 醒一次，好让"取消"能立刻生效
                        while (!done.Wait(200))
                        {
                            if (cancel.IsCancellationRequested)
                            {
                                try { wc.CancelAsync(); } catch { }
                                error = "已取消。";
                                return false;
                            }
                        }
                    }

                    if (failed != null)
                    {
                        error = "下载失败：" + failed.Message + "（网络中断或被安全软件拦截）";
                        UpdateChecker.Log(error);
                        return false;
                    }

                    if (!finished || !File.Exists(dest) || new FileInfo(dest).Length == 0)
                    {
                        error = "下载完成后文件不存在或为空。";
                        return false;
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "下载异常：" + ex.Message;
                UpdateChecker.Log(error);
                return false;
            }
        }

        /// <summary>在解压目录里找主 DLL（允许平铺，也允许套一层文件夹）</summary>
        private static string FindMainDll(string root)
        {
            try
            {
                string direct = Path.Combine(root, "ConvenientToolbox.dll");
                if (File.Exists(direct)) return direct;

                string[] found = Directory.GetFiles(root, "ConvenientToolbox.dll", SearchOption.AllDirectories);
                if (found.Length > 0) return found[0];
            }
            catch { }

            return "";
        }

        /// <summary>读取某个 DLL 文件属性里的版本号（不加载进当前进程）</summary>
        private static bool TryReadDllVersion(string dllPath, out string version)
        {
            version = "";
            try
            {
                AssemblyName name = AssemblyName.GetAssemblyName(dllPath);
                if (name == null || name.Version == null) return false;
                version = name.Version.ToString();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>只比前三段（1.1.0 和 1.1.0.0 算同一个版本）</summary>
        private static bool SameVersion(string dllVersion, Version remote)
        {
            if (remote == null) return true;

            Version v;
            if (!AppVersion.TryParse(dllVersion, out v)) return true;   // 解析不了就不拦

            return v.Major == remote.Major && v.Minor == remote.Minor && v.Build == remote.Build;
        }

        #endregion

        #region 生成替换脚本并启动

        /// <summary>
        /// 启动"更新执行器"。
        ///
        /// 【为什么不再用 .bat】以前的做法是生成一个 apply-update.bat 并正常窗口启动，
        /// 用户看到的是一个黑窗口在滚命令、最后还要按任意键。它确实能干活，
        /// 但对用户来说是"程序跑到外面去了"：进度看不见、结果看不懂、还挡在屏幕中间。
        /// 现在改成启动一个带界面的小程序（UpdateRunner.exe，随安装包一起分发）：
        /// 同样在 SolidWorks 退出后干活，但每一步做什么、做到哪儿、成没成，全在窗口里写清楚。
        ///
        /// 【第一次更新的兼容】老版本安装目录里没有 UpdateRunner.exe，
        /// 但**新版本的压缩包里带**（解压在 StageDir）。所以直接从 StageDir 启动它，
        /// 第一次升级就能用上新执行器。万一包里也没有，才回退到旧的 bat（隐藏窗口运行）。
        /// </summary>
        public static bool Launch(UpdatePlan plan, string swExe, out string error)
        {
            error = "";

            if (plan == null || !plan.Ok)
            {
                error = "更新包还没准备好。";
                return false;
            }

            // ---------- 首选：带界面的执行器 ----------
            try
            {
                string runner = Path.Combine(plan.StageDir, "UpdateRunner.exe");

                if (File.Exists(runner))
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = runner;
                    psi.WorkingDirectory = plan.StageDir;
                    psi.Arguments = "--update"
                                    + " --target " + Quote(plan.TargetDir)
                                    + " --stage " + Quote(plan.StageDir)
                                    + " --backup " + Quote(plan.BackupDir)
                                    + " --sw " + Quote(swExe ?? "")
                                    + " --from " + Quote(AppVersion.Value)
                                    + " --to " + Quote(plan.VersionText);
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";                 // 需要管理员权限；manifest 里也声明了
                    psi.WindowStyle = ProcessWindowStyle.Normal;

                    Process.Start(psi);

                    UpdateChecker.Log("已启动更新执行器（带界面）：" + runner);
                    return true;
                }

                UpdateChecker.Log("更新包里没有 UpdateRunner.exe，回退到脚本方式");
            }
            catch (Win32Exception we)
            {
                if (we.NativeErrorCode == 1223)
                {
                    error = "你取消了权限请求，更新没有开始。";
                    UpdateChecker.Log("用户取消 UAC：" + error);
                    return false;
                }

                UpdateChecker.Log("启动更新执行器失败，尝试回退：" + we.Message);
            }
            catch (Exception ex)
            {
                UpdateChecker.Log("启动更新执行器异常，尝试回退：" + ex.Message);
            }

            // ---------- 回退：旧脚本，但隐藏窗口、不等待按键 ----------
            try
            {
                string cmdPath = Path.Combine(WorkDir, "apply-update.bat");
                File.WriteAllText(cmdPath, BuildBatch(plan), Encoding.Default);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = cmdPath;
                psi.WorkingDirectory = WorkDir;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                Process.Start(psi);

                UpdateChecker.Log("已启动回退脚本（隐藏窗口）：" + cmdPath);
                return true;
            }
            catch (Win32Exception we)
            {
                error = we.NativeErrorCode == 1223
                    ? "你取消了权限请求，更新没有开始。"
                    : "启动更新程序失败：" + we.Message;
                UpdateChecker.Log("启动更新脚本失败：" + error);
                return false;
            }
            catch (Exception ex)
            {
                error = "启动更新程序失败：" + ex.Message;
                UpdateChecker.Log("启动更新脚本异常：" + ex.Message);
                return false;
            }
        }

        private static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.TrimEnd('\\') + "\"";
        }

        /// <summary>
        /// 拼出替换脚本。
        ///
        /// 【为什么要这么长】它要在 SolidWorks 退出之后独立完成四件事：
        ///   等进程退出（超时就强杀）→ 备份旧文件 → 覆盖新文件 → 重新注册；
        /// 任何一步失败都要能回滚，并把话说清楚（用户看不懂日志，只能看懂窗口里的字）。
        /// </summary>
        private static string BuildBatch(UpdatePlan plan)
        {
            string target = TrimSlash(plan.TargetDir);
            string stage = TrimSlash(plan.StageDir);
            string backup = TrimSlash(plan.BackupDir);
            string newVer = plan.VersionText;

            StringBuilder sb = new StringBuilder();

            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 936 >nul");
            sb.AppendLine("setlocal");
            sb.AppendLine("title convenient工具箱 更新程序");
            sb.AppendLine("set \"TARGET=" + target + "\"");
            sb.AppendLine("set \"STAGE=" + stage + "\"");
            sb.AppendLine("set \"BAK=" + backup + "\"");
            sb.AppendLine("");
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("echo    convenient工具箱 更新程序");
            sb.AppendLine("echo    本地版本 " + AppVersion.Value + "  -^>  新版本 " + newVer);
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("echo.");
            sb.AppendLine("echo   [1/4] 正在关闭 SolidWorks");
            sb.AppendLine("echo         插件那边已经确认过保存了，这里直接结束 SolidWorks 进程，不再保存任何文件。");
            sb.AppendLine("echo         如果屏幕上弹出「是否保存」，不用管它 —— 几秒后会自动结束。");
            sb.AppendLine("echo.");
            sb.AppendLine("");
            // 先礼貌地等它自己退（插件调了 ExitApp）；等不到再强杀。
            // 6 轮 x 2 秒 = 12 秒：不保存任何文件，退出本身很快；
            // 超过 12 秒基本就是被「是否保存」对话框挡住了，直接强杀（反正用户已经确认过不要保存）。
            sb.AppendLine("set /a WAITED=0");
            sb.AppendLine(":wait_sw");
            sb.AppendLine("\"%SystemRoot%\\System32\\tasklist.exe\" /fi \"imagename eq SLDWORKS.exe\" /nh 2>nul | \"%SystemRoot%\\System32\\findstr.exe\" /i \"SLDWORKS\" >nul");
            sb.AppendLine("if errorlevel 1 goto sw_gone");
            sb.AppendLine("set /a WAITED+=1");
            sb.AppendLine("if %WAITED% GEQ 6 goto force_kill");
            sb.AppendLine("\"%SystemRoot%\\System32\\ping.exe\" -n 3 127.0.0.1 >nul");
            sb.AppendLine("goto wait_sw");
            sb.AppendLine("");
            sb.AppendLine(":force_kill");
            sb.AppendLine("echo         等待超时，正在强制结束 SolidWorks（连同子进程）…");
            sb.AppendLine("\"%SystemRoot%\\System32\\taskkill.exe\" /f /t /im SLDWORKS.exe >nul 2>&1");
            sb.AppendLine("\"%SystemRoot%\\System32\\ping.exe\" -n 4 127.0.0.1 >nul");
            sb.AppendLine("");
            sb.AppendLine(":sw_gone");
            sb.AppendLine("echo         已关闭。");
            sb.AppendLine("");
            sb.AppendLine("echo   [2/4] 正在备份旧文件");
            sb.AppendLine("if not exist \"%BAK%\" mkdir \"%BAK%\" >nul 2>&1");
            sb.AppendLine("copy /y \"%TARGET%\\*.dll\" \"%BAK%\\\" >nul 2>&1");
            sb.AppendLine("echo         备份目录：%BAK%");
            sb.AppendLine("echo   [3/4] 正在替换文件");
            sb.AppendLine("xcopy /y /e /i \"%STAGE%\\*.*\" \"%TARGET%\\\" >nul 2>&1");
            sb.AppendLine("if errorlevel 1 goto failed");
            sb.AppendLine("echo         已替换。");
            sb.AppendLine("echo   [4/4] 正在重新注册插件");
            sb.AppendLine("\"%SystemRoot%\\Microsoft.NET\\Framework64\\v4.0.30319\\RegAsm.exe\" \"%TARGET%\\ConvenientToolbox.dll\" /codebase /nologo");
            sb.AppendLine("if errorlevel 1 (");
            sb.AppendLine("    echo.");
            sb.AppendLine("    echo   [提示] 自动注册没成功。更新已经完成，");
            sb.AppendLine("    echo          但需要你手动右键「注册插件.bat」并选择「以管理员身份运行」一次。");
            sb.AppendLine(")");
            sb.AppendLine("rd /s /q \"%STAGE%\" >nul 2>&1");
            sb.AppendLine("echo.");
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("echo    更新完成：v" + newVer);
            sb.AppendLine("echo    现在可以重新打开 SolidWorks 了。");
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("echo.");
            sb.AppendLine("timeout /t 3 >nul");
            sb.AppendLine("exit /b 0");
            sb.AppendLine("");
            sb.AppendLine(":failed");
            sb.AppendLine("echo.");
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("echo    替换文件失败，正在还原旧版本…");
            sb.AppendLine("echo ==========================================================");
            sb.AppendLine("copy /y \"%BAK%\\*.*\" \"%TARGET%\\\" >nul 2>&1");
            sb.AppendLine("echo    已尝试还原。若 SolidWorks 里插件消失，请手动运行「注册插件.bat」。");
            sb.AppendLine("echo    常见原因：文件夹是只读的、被安全软件锁住、安装目录在 Program Files 下而没给权限。");
            sb.AppendLine("echo.");
            sb.AppendLine("timeout /t 8 >nul");
            sb.AppendLine("exit /b 1");

            return sb.ToString();
        }

        private static string TrimSlash(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return path.TrimEnd('\\', '/');
        }

        private static void Report(Action<int, string> progress, int pct, string text)
        {
            if (progress == null) return;
            try { progress(pct, text); } catch { }
        }

        #endregion
    }
}
