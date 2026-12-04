using System;
using System.Collections.Generic;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 找"跟着模型走"的附属文件：工程图（.SLDDRW）和物料明细表（.XLSX）。
    ///
    /// 【先说实话：这里只能按文件名猜】
    /// SolidWorks 没有"谁引用了这个零件"的反向查询 API。工程图和零件之间
    /// 也没有存在文件里的强引用（工程图引用模型，模型不知道有工程图）。
    /// 所以"给这个零件带上它的工程图"只能靠约定：
    ///   **同一个目录里，和模型同名的 .SLDDRW 就是这个模型的工程图。**
    /// 这是全行业的默认习惯（SolidWorks 自己"从零件/装配体制作工程图"也是这个命名），
    /// 但它不是 100% 可靠 —— 改过名的工程图不会被匹配到。
    /// 界面上必须把这句话写出来，不能让用户以为带图是"全都带上了"。
    ///
    /// 【为什么搜三个地方】实际项目里工程图经常和模型不同目录：
    ///   · 同一个目录（最常见）→ 优先，命中率最高；
    ///   · 源目录（总装所在目录）→ 打包时图纸被一起解压到根目录的情况；
    ///   · 用户指定的图纸目录 → 有些公司图纸统一放 D:\图纸\项目号\。
    /// 只有"同名"才匹配，所以多搜几个目录不会带来误匹配。
    /// </summary>
    public static class DrawingsResolver
    {
        /// <summary>工程图扩展名</summary>
        public const string DrawingExtension = ".SLDDRW";

        /// <summary>物料明细表可能出现的扩展名</summary>
        private static readonly string[] BomExtensions = new string[] { ".XLSX", ".XLS", ".XLSM" };

        /// <summary>
        /// 给一个模型（零件或装配体）找它的工程图。找不到返回空字符串。
        /// </summary>
        /// <param name="modelPath">模型的完整路径</param>
        /// <param name="extraFolders">额外搜索目录（总装目录、用户指定的图纸目录），可为 null</param>
        public static string FindDrawing(string modelPath, IList<string> extraFolders)
        {
            if (string.IsNullOrEmpty(modelPath)) return "";

            string dir = DirOf(modelPath);
            string baseName = BaseNameOf(modelPath);
            if (baseName.Length == 0) return "";

            // ① 同目录优先 —— 这也是需求里那句"同一级目录优先"
            string hit = FindInFolder(dir, baseName);
            if (hit.Length > 0) return hit;

            // ② 其它目录。同一个目录不用再搜一遍
            if (extraFolders == null) return "";

            foreach (string raw in extraFolders)
            {
                string folder = raw == null ? "" : raw.Trim();
                if (folder.Length == 0) continue;
                if (SameDir(folder, dir)) continue;

                hit = FindInFolder(folder, baseName);
                if (hit.Length > 0) return hit;
            }

            return "";
        }

        /// <summary>
        /// 给一个装配体找它的物料明细表（可能不止一份，比如「A 物料明细表.XLSX」+「A.XLSX」）。
        /// </summary>
        /// <remarks>
        /// 【为什么限定"同一个目录"】明细表是跟着装配体一起发的，几乎总在同一个目录。
        /// 去别的目录按名字搜，误匹配的风险远大于收益（比如别的项目的同名明细表）。
        /// </remarks>
        public static List<string> FindBomFiles(string assemblyPath)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrEmpty(assemblyPath)) return result;

            string dir = DirOf(assemblyPath);
            string baseName = BaseNameOf(assemblyPath);
            if (dir.Length == 0 || baseName.Length == 0) return result;

            string[] files = null;

            try
            {
                // 只列一层：*.xls* 一条就同时覆盖 xls / xlsx / xlsm
                files = System.IO.Directory.GetFiles(dir, "*.xls*", System.IO.SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return result;
            }

            if (files == null) return result;

            foreach (string f in files)
            {
                string name = FileNameOf(f);

                // Office 打开文件时会留一个 "~$xxx.xlsx" 锁文件，绝对不能当成明细表搬走
                if (name.StartsWith("~$", StringComparison.Ordinal)) continue;

                if (!HasBomExtension(f)) continue;
                if (!IsBomNameFor(name, baseName)) continue;
                if (Contains(result, f)) continue;

                result.Add(f);
            }

            // 排序一下，保证同样的输入永远得到同样的计划表（免得两次预览行序不同，以为出错了）
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        #region 内部实现

        /// <summary>在指定目录里找"同名 + .SLDDRW"的文件，返回磁盘上的真实文件名</summary>
        /// <remarks>
        /// 【为什么要 Directory.GetFiles 而不是拼路径 + File.Exists】
        /// 拼路径会把扩展名写成大写 .SLDDRW，而磁盘上可能是小写；
        /// Windows 不区分大小写所以能打开，但复制到目标时会**按我们拼的名字**新建一个文件，
        /// 大小写就和用户原来的不一样了。这里是最后一次能保留原名原样的地方。
        /// </remarks>
        private static string FindInFolder(string folder, string baseName)
        {
            if (string.IsNullOrEmpty(folder) || baseName.Length == 0) return "";

            string[] files = null;
            try
            {
                files = System.IO.Directory.GetFiles(folder, baseName + ".*", System.IO.SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return "";
            }

            if (files == null) return "";

            foreach (string f in files)
            {
                string name = FileNameOf(f);
                if (name.StartsWith("~$", StringComparison.Ordinal)) continue;   // 临时锁文件
                if (!f.EndsWith(DrawingExtension, StringComparison.OrdinalIgnoreCase)) continue;

                return f;
            }

            return "";
        }

        /// <summary>
        /// 这个文件名是不是某个装配体的明细表。
        ///
        /// 【判据】两种都认：
        ///   · 完全同名（A.XLSX）—— 有些公司就直接叫装配体的名字；
        ///   · 前缀是装配体名 + 分隔符，且含"物料明细/明细表/BOM"（A 物料明细表.XLSX）。
        /// 【为什么要判分隔符】否则 "SP200-Z-01" 的明细表会把 "SP200-Z-011 物料明细表.XLSX"
        /// 也认成自己的 —— 那个是隔壁子装配的。少带一份，比带错一份安全。
        /// </summary>
        private static bool IsBomNameFor(string fileName, string assemblyBaseName)
        {
            string name = BaseNameOf(fileName);
            if (name.Length == 0) return false;

            if (string.Equals(name, assemblyBaseName, StringComparison.OrdinalIgnoreCase)) return true;

            if (!name.StartsWith(assemblyBaseName, StringComparison.OrdinalIgnoreCase)) return false;

            string rest = name.Substring(assemblyBaseName.Length);
            if (rest.Length == 0) return true;

            // 分隔符：空格、短横、下划线、点、括号、全角括号
            char head = rest[0];
            bool separated = head == ' ' || head == '-' || head == '_' || head == '.' ||
                             head == '（' || head == '(' || head == '·' || head == '　';
            if (!separated) return false;

            if (rest.IndexOf("物料明细", StringComparison.Ordinal) >= 0) return true;
            if (rest.IndexOf("明细表", StringComparison.Ordinal) >= 0) return true;
            if (rest.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            return false;
        }

        private static bool HasBomExtension(string path)
        {
            foreach (string ext in BomExtensions)
            {
                if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool SameDir(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;

            string x = a.TrimEnd('\\', '/');
            string y = b.TrimEnd('\\', '/');
            return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Contains(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string DirOf(string path)
        {
            try { return System.IO.Path.GetDirectoryName(path); }
            catch { return ""; }
        }

        private static string FileNameOf(string path)
        {
            try { return System.IO.Path.GetFileName(path); }
            catch { return ""; }
        }

        private static string BaseNameOf(string path)
        {
            try { return System.IO.Path.GetFileNameWithoutExtension(path); }
            catch { return ""; }
        }

        #endregion
    }
}
