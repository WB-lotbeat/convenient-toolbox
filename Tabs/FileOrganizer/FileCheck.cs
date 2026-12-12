using System;
using System.Collections.Generic;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>问题严重程度（只影响界面上的颜色和排序，不影响"能不能继续"）</summary>
    public enum FileCheckSeverity
    {
        /// <summary>提一句，不影响整理</summary>
        Info,

        /// <summary>要处理，但可以先继续</summary>
        Warn,

        /// <summary>必须先处理，否则整理出来一定是坏的</summary>
        Error
    }

    /// <summary>
    /// 一条检查结果。
    ///
    /// 【为什么单独定义一个类，而不是直接写字符串】界面要按严重程度上色、
    /// 要按类别统计（"虚拟件 3 个、压缩 2 个"）、以后还要支持"只修这一类"。
    /// 全揉成一句话，这些都没法做。
    /// </summary>
    public class FileCheckIssue
    {
        public FileCheckSeverity Severity { get; set; }

        /// <summary>类别，例如「虚拟件」「压缩」「Toolbox 件」。界面统计按它分组</summary>
        public string Category { get; set; }

        /// <summary>对象名（组件名或文件名），方便用户去装配树里找</summary>
        public string Target { get; set; }

        /// <summary>相关文件路径（虚拟件为空）</summary>
        public string FilePath { get; set; }

        /// <summary>一句话说明：是什么问题、会有什么后果</summary>
        public string Message { get; set; }

        /// <summary>
        /// 修复动作的提示文字，例如「在装配树上解除压缩」。
        /// 【它只是提示，不是开关】真正会动手的是检查结果弹窗底部那几个按钮
        /// （填写零件类型、保存虚拟/Toolbox 文件）。这里的作用是告诉用户
        /// "这一条该去哪儿处理"，免得他看完一堆问题还是不知道下一步做什么。
        /// </summary>
        public string FixHint { get; set; }

        public FileCheckIssue()
        {
            Category = "";
            Target = "";
            FilePath = "";
            Message = "";
            FixHint = "";
        }
    }

    /// <summary>
    /// 检查项运行时需要的全部上下文。
    ///
    /// 【为什么要打包成一个对象】检查项会越加越多（以后可能加"文件被占用""路径含非法字符"），
    /// 每加一个都改一次构造函数签名，调用方就得跟着改。打包成上下文后，
    /// 新检查项只读它需要的字段，其它一概不管。
    /// </summary>
    public class FileCheckContext
    {
        public IToolboxHost Host { get; set; }

        /// <summary>当前总装文档（已经确认是装配体）</summary>
        public IModelDoc2 TopDoc { get; set; }

        /// <summary>扫描出来的全部零部件记录（来自 PartScanner，按装配树顺序）</summary>
        public List<PartRecord> Records { get; set; }

        /// <summary>合法零件类型清单（和「配置整理」用的是同一份文件）</summary>
        public WhitelistStore Whitelist { get; set; }

        /// <summary>总装所在目录 —— 判断"文件在不在这批要整理的范围内"用</summary>
        public string SourceRoot { get; set; }

        /// <summary>
        /// 扫描**之前**采到的组件抑制状态：实例路径 → swComponentSuppressionState_e 的值。
        ///
        /// 【为什么必须提前采】PartScanner 遇到轻化件取不到模型时仍会还原一次
        /// （SetSuppression2(FullyResolved)）。等扫描完再去看抑制状态，
        /// 答案可能已经不准了 —— 状态被我们自己改过。
        /// 所以状态必须在扫描之前抄一份，检查项查的是这份快照。
        ///
        /// 压缩件现在**不会被解开了**（那是改用户的装配体），所以压缩那一条查现场也准；
        /// 快照仍然保留 —— 它记录的是"扫描前用户设定的真实状态"，比现场更可信。
        /// </summary>
        public Dictionary<string, int> SuppressionSnapshot { get; set; }

        public FileCheckContext()
        {
            Records = new List<PartRecord>();
            SuppressionSnapshot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>取 ISldWorks（拿不到时返回 null，各检查项要能容忍）</summary>
        public ISldWorks App
        {
            get { return Host == null ? null : Host.SwApp; }
        }
    }

    /// <summary>
    /// 一个检查项。
    ///
    /// 【为什么做成接口】需求里明确写了"只能覆盖固定清单，但要能扩展"。
    /// 做成数组后，加一项 = 写一个类 + 在 FileCheckRegistry 里加一行，
    /// 上面所有调用方（扫描器、界面、统计）都不用动。
    /// </summary>
    public interface IFileCheck
    {
        /// <summary>检查项名称，写日志和统计用</summary>
        string Name { get; }

        /// <summary>跑一遍，把发现的问题追加进 issues</summary>
        void Run(FileCheckContext ctx, List<FileCheckIssue> issues);
    }

    /// <summary>
    /// 检查项清单。
    ///
    /// 【清单是固定的，这是特性不是缺陷】程序没法穷举"未知的干扰项"，
    /// 硬要"全都查一遍"只会得到一堆误报，用户很快就学会无视提示 —— 那比不提示更糟。
    /// 所以只覆盖需求里确认过的那几项，每一项都能说清"为什么判它有问题"。
    /// </summary>
    public static class FileCheckRegistry
    {
        public static IFileCheck[] BuildDefault()
        {
            List<IFileCheck> list = new List<IFileCheck>();

            list.Add(new FileCheckVirtual());        // 虚拟件：没有磁盘文件
            list.Add(new FileCheckMissing());        // 路径有、文件不在
            list.Add(new FileCheckSuppression());    // 压缩（轻化不查：不影响搬运）
            list.Add(new FileCheckToolbox());        // Toolbox 标准件
            list.Add(new FileCheckReadOnly());       // 只读
            list.Add(new FileCheckPartType());       // 零件类型未填 / 非法
            list.Add(new FileCheckExternalRef());    // 外部参考（尽力而为）

            return list.ToArray();
        }
    }

    /// <summary>
    /// 检查项共用的小工具。
    ///
    /// 【为什么集中在这里】"取文件名""这文件在不在""算不算 Toolbox"这几个判断
    /// 好几个检查项都要用。各写一份的话，某天改了口径（比如 Toolbox 目录多一个特征串），
    /// 就会出现"缺文件检查认了、Toolbox 检查不认"的自相矛盾。
    /// </summary>
    internal static class FileCheckUtil
    {
        /// <summary>安全取文件名，绝不抛异常</summary>
        public static string FileNameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return System.IO.Path.GetFileName(path); }
            catch { return path; }
        }

        /// <summary>安全取目录，绝不抛异常</summary>
        public static string DirOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return System.IO.Path.GetDirectoryName(path); }
            catch { return ""; }
        }

        /// <summary>
        /// 展开路径里的环境变量（%SystemDrive% 这类）。
        ///
        /// 【为什么要这一步】路径可能来自 SolidWorks 自己：某些"缓存/参考"路径它给的是
        /// 带 %SystemDrive% 的未展开形式。以前直接拿它拼目标路径，就会在用户目录里
        /// 真的建出一个名叫 "%SystemDrive%" 的文件夹 —— 看着像中毒，实际是没展开。
        /// </summary>
        public static string ExpandEnv(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            string p = path;
            try { p = System.Environment.ExpandEnvironmentVariables(p); }
            catch { p = path; }

            // SystemDrive 在部分宿主进程（含 SolidWorks）里没有定义，
            // ExpandEnvironmentVariables 会原样留着 %SystemDrive%。这里补一条。
            if (p.IndexOf('%') >= 0)
            {
                string drive = "";

                try
                {
                    string win = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows);
                    drive = System.IO.Path.GetPathRoot(win);
                }
                catch { drive = ""; }

                if (!string.IsNullOrEmpty(drive))
                {
                    drive = drive.TrimEnd(new char[] { '\\', '/' });
                    p = ReplaceNoCase(p, "%SystemDrive%", drive);
                    p = ReplaceNoCase(p, "%HOMEDRIVE%", drive);
                }
            }

            return p;
        }

        private static string ReplaceNoCase(string text, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(oldValue)) return text;

            int i = text.IndexOf(oldValue, System.StringComparison.OrdinalIgnoreCase);
            if (i < 0) return text;

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int at = 0;

            while (i >= 0)
            {
                sb.Append(text, at, i - at);
                sb.Append(newValue);
                at = i + oldValue.Length;
                i = text.IndexOf(oldValue, at, System.StringComparison.OrdinalIgnoreCase);
            }

            sb.Append(text, at, text.Length - at);
            return sb.ToString();
        }

        /// <summary>展开之后还留着 %变量% 的，说明这个名字本身不可靠</summary>
        public static bool HasEnvPlaceholder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            string p = ExpandEnv(path);
            return p.IndexOf('%') >= 0;
        }

        /// <summary>path 是不是在 root 里面（不区分大小写，允许等于）</summary>
        public static bool IsUnder(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;

            string r = root.TrimEnd(new char[] { '\\', '/' });
            string p = path.TrimEnd(new char[] { '\\', '/' });

            if (string.Equals(r, p, System.StringComparison.OrdinalIgnoreCase)) return true;

            return p.StartsWith(r + "\\", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>文件在不在。任何异常都当"不在"</summary>
        public static bool Exists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            try { return System.IO.File.Exists(path); }
            catch { return false; }
        }

        /// <summary>文件大小，取不到返回 0</summary>
        public static long SizeOf(string path)
        {
            try
            {
                System.IO.FileInfo fi = new System.IO.FileInfo(path);
                if (!fi.Exists) return 0;
                return fi.Length;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 是不是 Toolbox 库里的文件。
        ///
        /// 【第一判据是 SolidWorks 自己说的】检查阶段会读 `IModelDocExtension.ToolboxPartType`，
        /// 把结论通过 RememberToolbox() 记在这张表里。这才是准的 —— 用户完全可以把 Toolbox 库
        /// 装在 `D:\标准件库\` 这种没有任何特征字样的路径下，光看路径永远判不出来。
        ///
        /// 【路径特征只是兜底】只在"模型没加载、API 读不到"时用。
        /// 判断错的代价不大：判成 Toolbox → 不搬（用户在预览里看得见，可以手工处理）；
        /// 判成普通件 → 被复制一次。宁可少搬，不可乱搬。
        /// </summary>
        public static bool LooksLikeToolbox(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            bool cached;
            lock (ToolboxLock)
            {
                if (ToolboxCache.TryGetValue(path, out cached)) return cached;
            }

            string p = path.Replace('/', '\\');

            if (p.IndexOf("\\Toolbox\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (p.IndexOf("\\SOLIDWORKS Data\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (p.IndexOf("\\SW Toolbox\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            return false;
        }

        /// <summary>缓存"这个文件是不是 Toolbox 件"的结论（检查阶段用 API 判出来之后调）</summary>
        public static void RememberToolbox(string path, bool isToolbox)
        {
            if (string.IsNullOrEmpty(path)) return;

            lock (ToolboxLock)
            {
                ToolboxCache[path] = isToolbox;
            }
        }

        /// <summary>开始一次新检查时清掉上一份装配留下的判断，避免长期使用后缓存无限增长。</summary>
        public static void ResetToolboxCache()
        {
            lock (ToolboxLock)
            {
                ToolboxCache.Clear();
            }
        }

        /// <summary>路径 → 是否 Toolbox 件。检查阶段填，规划器和保存动作都读它</summary>
        private static readonly Dictionary<string, bool> ToolboxCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private static readonly object ToolboxLock = new object();

        /// <summary>
        /// 这个零部件是不是虚拟件。
        ///
        /// 【为什么集中在这里】"虚拟件"这个判断，检查项（虚拟件 / 文件缺失）、规划器、
        /// 保存动作都要用。各写一份的结果就是：一边说是虚拟件、另一边说"文件不存在"，
        /// 同一次运行里两句话互相打脸。
        ///
        /// 【两个判据都看】
        ///   · 路径为空 —— 最直接，没落盘；
        ///   · `IComponent2.IsVirtual` —— 某些版本里虚拟件的 GetPathName() 会返回
        ///     `Part1^总装.SLDASM` 这类临时名，看着像路径、磁盘上根本没有这个文件。
        /// 取并集，宁可多认一个虚拟件，也不要把它当成"文件丢失"去吓用户。
        /// </summary>
        public static bool IsVirtual(PartRecord r)
        {
            if (r == null) return false;
            if (string.IsNullOrEmpty(r.FilePath)) return true;

            try
            {
                IComponent2 comp = r.Component as IComponent2;
                if (comp != null) return comp.IsVirtual;
            }
            catch
            {
                // 取不到就当普通件
            }

            return false;
        }

        /// <summary>扩展名判断（.SLDASM / .SLDDRW …），不区分大小写，path 为空返回 false</summary>
        public static bool HasExt(string path, string ext)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (string.IsNullOrEmpty(ext)) return false;

            return path.EndsWith(ext, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>写一行失败日志。检查阶段不该崩，但真崩了要能查到是谁崩的</summary>
        public static void Log(string checkName, Exception ex)
        {
            AddinLog.Write("文件整理 · 检查项「" + checkName + "」异常：" +
                           (ex == null ? "未知" : ex.GetType().Name + " - " + ex.Message));
        }
    }
}
