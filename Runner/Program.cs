using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ConvenientToolboxRunner
{
    /// <summary>
    /// 更新/卸载执行器的入口。
    ///
    /// 【为什么要有这个独立 exe】
    /// 替换插件 DLL 必须在 SolidWorks 退出之后做 —— 那时插件已经随进程消失了，
    /// 没有任何界面可以显示进度。以前的做法是生成一个 .bat，用户看到的是一个黑窗口，
    /// 里面滚着英文命令、最后还要按任意键 —— 既吓人又看不懂。
    ///
    /// 现在换成这个带界面的小程序：同样在 SolidWorks 退出后干活，但每一
    /// 步做什么、做到哪儿、成没成功，全在窗口里写清楚。
    ///
    /// 【三种用法】
    ///   --update   --target … --stage … --backup … --sw … --from … --to …
    ///   --uninstall --target …
    ///   --register  --target …
    /// 也支持"双击运行"：exe 名字里带「卸载」→ 按卸载处理，否则弹一个选择界面。
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Options opt = Options.Parse(args);

            // 双击运行（没带参数）时，用文件名判断意图：
            // 打包时会复制一份叫「卸载插件.exe」，用户双击它就是在卸载。
            if (opt.Mode == RunnerMode.Unknown)
            {
                string exe = "";
                try { exe = System.IO.Path.GetFileNameWithoutExtension(Application.ExecutablePath); }
                catch { }

                if (exe != null && exe.Contains("卸载")) opt.Mode = RunnerMode.Uninstall;
                else if (exe != null && exe.Contains("注册")) opt.Mode = RunnerMode.Register;
            }

            if (opt.Mode == RunnerMode.Unknown)
            {
                opt = Options.AskByDialog();
                if (opt == null) return 0;
            }

            // 没指定目录时按"本程序所在目录"算 —— 双击卸载时就是这个场景
            if (string.IsNullOrEmpty(opt.TargetDir))
            {
                try { opt.TargetDir = System.IO.Path.GetDirectoryName(Application.ExecutablePath); }
                catch { }
            }

            Application.Run(new RunnerForm(opt));
            return 0;
        }
    }

    internal enum RunnerMode
    {
        Unknown,
        Update,
        Uninstall,
        Register
    }

    internal sealed class Options
    {
        public RunnerMode Mode = RunnerMode.Unknown;

        public string TargetDir = "";
        public string StageDir = "";
        public string BackupDir = "";
        public string SwExe = "";
        public string FromVersion = "";
        public string ToVersion = "";

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            if (args == null || args.Length == 0) return o;

            for (int i = 0; i < args.Length; i++)
            {
                string a = (args[i] ?? "").Trim();
                string v = i + 1 < args.Length ? args[i + 1] : null;

                switch (a.ToLowerInvariant())
                {
                    case "--update": o.Mode = RunnerMode.Update; break;
                    case "--uninstall": o.Mode = RunnerMode.Uninstall; break;
                    case "--register": o.Mode = RunnerMode.Register; break;

                    case "--target": o.TargetDir = v ?? ""; i++; break;
                    case "--stage": o.StageDir = v ?? ""; i++; break;
                    case "--backup": o.BackupDir = v ?? ""; i++; break;
                    case "--sw": o.SwExe = v ?? ""; i++; break;
                    case "--from": o.FromVersion = v ?? ""; i++; break;
                    case "--to": o.ToVersion = v ?? ""; i++; break;
                }
            }

            return o;
        }

        /// <summary>双击运行又判断不出意图时，给一个三选一的界面。</summary>
        public static Options AskByDialog()
        {
            string msg =
                "选择要做的事：\n\n" +
                "· 「注册插件」：把本目录的 ConvenientToolbox.dll 注册到 SolidWorks\n" +
                "· 「卸载插件」：取消注册（不删文件）\n\n" +
                "注意：两个操作都会先要求关闭 SolidWorks。";

            DialogResult r = MessageBox.Show(msg, "convenient工具箱",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);

            // Yes = 注册，No = 卸载，Cancel = 退出
            if (r == DialogResult.Cancel) return null;

            Options o = new Options();
            o.Mode = r == DialogResult.Yes ? RunnerMode.Register : RunnerMode.Uninstall;
            return o;
        }
    }
}