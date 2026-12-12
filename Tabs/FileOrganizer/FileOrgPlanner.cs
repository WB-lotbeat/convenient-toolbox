using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>「生成整理计划」的输入参数（全是界面上选的东西）</summary>
    public class FileOrgOptions
    {
        /// <summary>目标顶层文件夹（就地整理时忽略，自动取源目录）</summary>
        public string TargetRoot { get; set; }

        /// <summary>就地整理：目标 = 源目录</summary>
        public bool InPlace { get; set; }

        /// <summary>二选一的模式：决定计划里写"复制"还是"移动"，也决定执行完要不要删源</summary>
        public FileOrgMode Mode { get; set; }

        /// <summary>带工程图</summary>
        public bool IncludeDrawings { get; set; }

        /// <summary>带物料明细表</summary>
        public bool IncludeBom { get; set; }

        /// <summary>Toolbox 件不搬（默认开，强烈建议别关）</summary>
        public bool SkipToolbox { get; set; }

        /// <summary>额外的图纸目录（可空）。工程图在别的文件夹时用</summary>
        public string DrawingFolder { get; set; }

        public FileOrgOptions()
        {
            TargetRoot = "";
            DrawingFolder = "";
            IncludeDrawings = true;
            IncludeBom = true;
            SkipToolbox = true;
            Mode = FileOrgMode.Copy;
        }
    }

    /// <summary>
    /// 整理计划器：**纯计算**，只读磁盘（看文件在不在、多大），一个字节都不写。
    ///
    /// 【为什么先做这个】规则对不对，看这张表就能验证；表错了改规则，没有任何代价。
    /// 而"复制整理"一旦规则错，用户拿到的是一个结构混乱、引用还可能断掉的目录，
    /// 那是要收拾半天的。所以这个类必须能单独跑、单独验。
    ///
    /// 【目标结构（唯一标准，不建第三层）】
    /// <code>
    /// T\
    /// ├─ 总装.SLDASM
    /// ├─ 总装.SLDDRW
    /// └─ 一级装配A\            ← 文件夹名 = A 的文件名（去掉扩展名）
    ///    ├─ A.SLDASM
    ///    ├─ A.SLDDRW
    ///    ├─ A 物料明细表.XLSX
    ///    ├─ 所有子孙装配体.SLDASM   ← 全部平铺，不再建子目录
    ///    ├─ 加工件\  ← 零件按【零件类型】进二级文件夹
    ///    ├─ 外购件\  厂标件\  钣金件\
    ///    └─ 未分类\
    /// </code>
    /// </summary>
    public static class FileOrgPlanner
    {
        /// <summary>顶层直属零件专用文件夹（总装下直接挂的零件没有"一级装配"可挂）</summary>
        public const string TopPartFolder = "_顶层零件";

        /// <summary>归属判定不了的零部件落这里（极少数，宁可单独放也不乱塞）</summary>
        public const string UnknownFolder = "_待确认";

        /// <summary>Windows 路径的安全长度。超过就要用 \\?\ 前缀，否则复制会抛异常</summary>
        public const int MaxSafePathLength = 240;

        #region 对外入口

        public static FileOrgPlan Build(FileOrgScanResult scan, FileOrgOptions opt)
        {
            FileOrgPlan plan = new FileOrgPlan();

            if (scan == null || !scan.Success)
            {
                plan.Message = "还没有完成检查，无法生成计划。请先点「一键检查总装」。";
                return plan;
            }

            if (string.IsNullOrEmpty(scan.DocumentPath))
            {
                plan.Message = "当前总装没有磁盘路径（未保存），无法整理。";
                return plan;
            }

            if (opt == null) opt = new FileOrgOptions();

            string sourceRoot = scan.SourceRoot;
            if (string.IsNullOrEmpty(sourceRoot))
            {
                plan.Message = "取不到总装所在目录。";
                return plan;
            }

            // 【目标恒等于源目录】文件整理永远以"总装所在的文件夹"为基准开始，
            // 不再让用户选一个别的目标目录 —— 总装本体原地不动，子件按规则在源目录下
            // 建子文件夹归位。所以 TargetRoot 恒等于 SourceRoot。
            string targetRoot = sourceRoot;
            opt.InPlace = true;

            plan.SourceRoot = sourceRoot;
            plan.TargetRoot = targetRoot;
            plan.Mode = opt.Mode;
            plan.InPlace = true;
            plan.TopName = BaseNameOf(scan.DocumentPath);

            HashSet<string> legalTypes = LoadLegalTypes();
            List<FileOrgEntry> entries = new List<FileOrgEntry>();

            // ---- ① 总装本体 + 它的工程图 ----
            BuildTopEntries(scan, opt, plan, entries, targetRoot);

            // ---- ② 零部件：先按"文件"合并，再决定放哪 ----
            BuildComponentEntries(scan, opt, plan, entries, targetRoot, legalTypes);

            // ---- ③ 工程图 / 明细表（跟着它们的模型走）----
            BuildCompanionEntries(scan, opt, entries, targetRoot);

            // ---- ④ 同一份文件只留一行（工程图可能被两个同名模型匹配到）----
            entries = DedupeBySource(entries);

            // ---- ⑤ 长路径、相对路径、文件大小（必须先算，冲突判定要靠大小比"是不是同一份"）----
            foreach (FileOrgEntry e in entries)
            {
                FinishEntry(e, targetRoot);
            }

            // ---- ⑥ 冲突：目标撞车 / 目标已有不同内容 / 一级文件夹重名 ----
            MarkConflicts(entries);

            plan.Entries.AddRange(entries);
            plan.Recount();
            plan.Success = true;
            plan.Message = BuildMessage(plan);

            return plan;
        }

        #endregion

        #region ① 总装

        private static void BuildTopEntries(FileOrgScanResult scan, FileOrgOptions opt, FileOrgPlan plan,
                                            List<FileOrgEntry> entries, string targetRoot)
        {
            string topPath = scan.DocumentPath;

            // 【总装本体不搬】无论复制还是移动，总装都留在原位（它所在的文件夹）。
            // 执行阶段用 ReplaceReferencedDocument 把总装内部指向子件的引用改到新的子文件夹，
            // 总装文件本身的位置和名字都不变。所以这里 Action = Skip、目标路径 = 源路径本身。
            FileOrgEntry top = NewEntry(FileOrgKind.TopAssembly, topPath, topPath, opt,
                "总装本体，位置不变。执行时只改它内部指向子件的引用（子件会归位到新的子文件夹）。");

            top.Action = FileOrgAction.Skip;
            entries.Add(top);

            if (!opt.IncludeDrawings) return;

            string drawing = DrawingsResolver.FindDrawing(topPath, ExtraFolders(opt, plan.SourceRoot, targetRoot));
            if (drawing.Length == 0) return;

            FileOrgEntry de = NewEntry(FileOrgKind.TopDrawing, drawing, drawing, opt,
                "总装自己的工程图，跟着总装原地不动。");

            de.Action = FileOrgAction.Skip;
            entries.Add(de);
        }

        #endregion

        #region ② 零部件

        /// <summary>同一份文件的多条记录合并后的中间态</summary>
        private class Group
        {
            public string SourcePath = "";
            public bool IsAssembly;
            public int MinDepth = int.MaxValue;
            public string PartType = "";

            /// <summary>引用它的组件实例数（阵列、镜像、多次插入都会让这个数变大）</summary>
            public int RefCount;

            /// <summary>引用它的一级装配体文件夹名（去重后）</summary>
            public List<string> Owners = new List<string>();

            /// <summary>直接引用它的父装配体文件路径（去重后）</summary>
            public List<string> ParentAsms = new List<string>();

            /// <summary>装配体自己的文件名（只有一级装配体用得到）</summary>
            public string AssemblyBaseName = "";
        }

        private static void BuildComponentEntries(FileOrgScanResult scan, FileOrgOptions opt, FileOrgPlan plan,
                                                  List<FileOrgEntry> entries, string targetRoot,
                                                  HashSet<string> legalTypes)
        {
            // 一级装配体索引：实例路径 → 记录。子件靠它反查"我属于哪个一级文件夹"
            Dictionary<string, PartRecord> firstLevel =
                new Dictionary<string, PartRecord>(StringComparer.OrdinalIgnoreCase);

            // 全量索引：实例路径 → 记录。改引用时反查"直接父装配体"的文件路径用
            Dictionary<string, PartRecord> allByPath =
                new Dictionary<string, PartRecord>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord r in scan.Records)
            {
                if (!string.IsNullOrEmpty(r.ComponentPath) && !allByPath.ContainsKey(r.ComponentPath))
                {
                    allByPath[r.ComponentPath] = r;
                }

                if (r.Depth != 1) continue;
                if (!r.IsAssembly) continue;
                if (string.IsNullOrEmpty(r.ComponentPath)) continue;
                if (firstLevel.ContainsKey(r.ComponentPath)) continue;

                firstLevel[r.ComponentPath] = r;
            }

            // ---- 合并同名文件 ----
            List<Group> groups = new List<Group>();
            Dictionary<string, Group> index = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord r in scan.Records)
            {
                string path = r.FilePath == null ? "" : r.FilePath.Trim();

                // 判据和检查项共用 FileCheckUtil.IsVirtual：路径为空，或者组件自己说是虚拟件。
                // 只认"路径为空"的话，那种 GetPathName() 返回 `Part1^总装.SLDASM` 的虚拟件
                // 会被当成真实文件去搬（然后执行时找不到文件）。虚拟件没有源路径，就不该进搬运表。
                if (FileCheckUtil.IsVirtual(r))
                {
                    // 虚拟件：每个实例都是一份独立的"东西"，不能合并
                    entries.Add(NewVirtualEntry(r));
                    continue;
                }

                Group g;
                if (!index.TryGetValue(path, out g))
                {
                    g = new Group();
                    g.SourcePath = path;
                    g.IsAssembly = r.IsAssembly;
                    g.PartType = r.DisplayType == null ? "" : r.DisplayType.Trim();
                    index[path] = g;
                    groups.Add(g);
                }

                g.RefCount++;
                if (r.Depth > 0 && r.Depth < g.MinDepth) g.MinDepth = r.Depth;

                if (!g.IsAssembly && r.IsAssembly) g.IsAssembly = true;

                // 类型取第一个非空的：同一个文件被引用多次时类型必然相同，
                // 但轻化实例可能读不到，所以"先到先得、空的让位"更稳
                if (g.PartType.Length == 0 && !string.IsNullOrEmpty(r.DisplayType))
                {
                    g.PartType = r.DisplayType.Trim();
                }

                // 归属：拿第一个能找到的。同一文件被多处引用时，
                // 只要有一处能定位到一级装配体，就知道该往哪个文件夹放
                string owner = OwnerFolderOf(r, firstLevel);
                if (owner.Length > 0 && !ContainsText(g.Owners, owner)) g.Owners.Add(owner);

                // 直接父装配体路径：改引用（ReplaceReferencedDocument）要用。
                // ComponentPath 去掉最后一段 = 父实例路径，反查它的 FilePath。
                string parentAsm = ParentAssemblyOf(r, allByPath, scan.DocumentPath);
                if (parentAsm.Length > 0 && !ContainsText(g.ParentAsms, parentAsm)) g.ParentAsms.Add(parentAsm);

                if (r.Depth == 1 && r.IsAssembly) g.AssemblyBaseName = BaseNameOf(path);
            }

            // ---- 每个文件决定放哪儿 ----
            foreach (Group g in groups)
            {
                entries.Add(BuildEntryOfGroup(g, opt, targetRoot, legalTypes));
            }
        }

        private static FileOrgEntry BuildEntryOfGroup(Group g, FileOrgOptions opt,
                                                      string targetRoot, HashSet<string> legalTypes)
        {
            string fileName = FileNameOf(g.SourcePath);

            FileOrgKind kind;
            if (g.IsAssembly)
            {
                kind = g.MinDepth == 1 ? FileOrgKind.FirstAssembly : FileOrgKind.SubAssembly;
            }
            else
            {
                kind = g.MinDepth == 1 ? FileOrgKind.TopPart : FileOrgKind.Part;
            }

            string reason;
            string target;
            string partType = "";

            // Toolbox 件：永远不搬。目标路径留空 —— 它本来就不该出现在目标目录里
            if (opt.SkipToolbox && IsToolbox(g.SourcePath))
            {
                FileOrgEntry skip = NewEntry(kind, g.SourcePath, "", opt, "");
                skip.Action = FileOrgAction.Skip;
                skip.RefCount = g.RefCount;
                skip.PartType = g.PartType;
                skip.Reason = "Toolbox 标准件（路径在 Toolbox 库内），永远不搬。" +
                              "装配体会继续指向 Toolbox 库，这是正确行为。";
                FillOwners(skip, g);
                return skip;
            }

            if (kind == FileOrgKind.FirstAssembly)
            {
                // 一级文件夹名 = 它自己的文件名（含编号、含中文），去掉扩展名
                string folder = g.AssemblyBaseName.Length > 0 ? g.AssemblyBaseName : BaseNameOf(g.SourcePath);
                target = Path.Combine(Path.Combine(targetRoot, folder), fileName);
                reason = "一级装配体。它自己就是一级文件夹（文件夹名 = 文件名），本体放在文件夹根部";
            }
            else if (kind == FileOrgKind.SubAssembly)
            {
                string owner = PrimaryOwner(g);
                if (owner.Length == 0)
                {
                    return UnknownEntry(kind, g, opt, targetRoot, "子装配体");
                }

                target = Path.Combine(Path.Combine(targetRoot, owner), fileName);
                reason = "子装配体，平铺在所属一级文件夹里（不再建第三层）";
            }
            else if (kind == FileOrgKind.TopPart)
            {
                string typeFolder = TypeFolderOf(g.PartType, legalTypes, out partType);
                target = Path.Combine(Path.Combine(Path.Combine(targetRoot, TopPartFolder), typeFolder), fileName);
                reason = "总装下直接挂的零件（不属于任何一级装配），单独放 " + TopPartFolder + "\\" + typeFolder;
                reason += TypeReason(g.PartType, typeFolder);
            }
            else
            {
                string owner = PrimaryOwner(g);
                if (owner.Length == 0)
                {
                    return UnknownEntry(kind, g, opt, targetRoot, "零件");
                }

                string typeFolder = TypeFolderOf(g.PartType, legalTypes, out partType);
                target = Path.Combine(Path.Combine(Path.Combine(targetRoot, owner), typeFolder), fileName);
                reason = "零件按【零件类型】进二级文件夹：" + typeFolder;
                reason += TypeReason(g.PartType, typeFolder);
            }

            FileOrgEntry e = NewEntry(kind, g.SourcePath, target, opt, reason);
            e.RefCount = g.RefCount;
            e.PartType = partType;
            FillOwners(e, g);

            // ---- 共享件 ----
            // 判定用"不同的一级装配体数量"：同一个装配体里的 10 个阵列实例不算共享，
            // 那种情况只复制一份，仍然放在本文件夹里，没有跨文件夹引用的问题。
            if (g.Owners.Count > 1)
            {
                e.Action = FileOrgAction.Shared;
                e.Reason += "；该文件被 " + g.Owners.Count + " 个装配体引用（共 " + g.RefCount +
                            " 处），只放这一处，其余位置保留跨文件夹引用";
            }
            else if (g.RefCount > 1)
            {
                e.Reason += "；该文件在本装配体内被引用 " + g.RefCount + " 次，只复制一份";
            }

            return e;
        }

        /// <summary>
        /// 归属不明时的处理：**不猜**，单独放 _待确认 并跳过。
        /// 硬塞进某个一级文件夹的代价是"文件出现在错误的位置"，
        /// 而用户完全看不出这是程序猜的 —— 那种错误最难发现。
        /// </summary>
        private static FileOrgEntry UnknownEntry(FileOrgKind kind, Group g, FileOrgOptions opt,
                                                 string targetRoot, string what)
        {
            FileOrgEntry e = NewEntry(kind, g.SourcePath,
                Path.Combine(Path.Combine(targetRoot, UnknownFolder), FileNameOf(g.SourcePath)), opt, "");

            // 【必须是复制，不是跳过】上面那句理由里写着"不复制的话目标装配体会缺件" ——
            // 如果这里标成跳过，文件根本不会被搬，而原位置的旧文件删掉之后装配体就真的缺件了。
            // 放在 _待确认 里只是位置不理想，至少装配体是完整的。
            e.Action = FileOrgAction.Copy;
            e.RefCount = g.RefCount;
            e.PartType = g.PartType;
            e.Reason = "归属判定失败：这个" + what + "的实例路径取不到，或者它所属的一级装配体没被扫描到。" +
                       "为避免放错位置，不把它塞进任何一级文件夹，执行时会临时放到根目录的 " + UnknownFolder +
                       "（不复制的话目标装配体会缺件）。请重新检查一次；仍然这样就在 SolidWorks 里确认它挂在哪个子装配下。";
            FillOwners(e, g);
            return e;
        }

        private static FileOrgEntry NewVirtualEntry(PartRecord r)
        {
            FileOrgEntry e = new FileOrgEntry();
            e.Kind = FileOrgKind.Virtual;
            e.Action = FileOrgAction.Skip;
            e.SourcePath = "";
            e.TargetPath = "";
            e.TargetRelative = "";
            e.PartType = "";
            e.RefCount = 1;
            e.DisplayName = string.IsNullOrEmpty(r.Name) ? "（虚拟件）" : r.Name;
            e.Reason = "虚拟件（皮带/链条/内嵌件/虚拟子装配），磁盘上没有独立文件，无法复制。" +
                       "先点检查结果里的「一键保存虚拟/Toolbox 文件」把它存成外部文件，再重新生成计划。";

            return e;
        }

        /// <summary>把"被哪些装配体引用"和"直接父装配体路径"抄进条目</summary>
        private static void FillOwners(FileOrgEntry e, Group g)
        {
            if (g == null || e == null) return;

            foreach (string o in g.Owners)
            {
                e.RefOwners.Add(o);
            }

            foreach (string p in g.ParentAsms)
            {
                if (e.ParentAsms.Contains(p)) continue;
                e.ParentAsms.Add(p);
            }
        }

        /// <summary>
        /// 反查"直接引用这个组件的父装配体"的文件路径。
        ///
        /// 【推导方式】ComponentPath 形如 "总装-1/机架-2/底板-1"，去掉最后一段得到父实例路径
        /// "总装-1/机架-2"，在全量索引里反查它的 FilePath。只有一段（顶层）时父是总装本身。
        /// </summary>
        private static string ParentAssemblyOf(PartRecord r, Dictionary<string, PartRecord> allByPath,
                                               string topPath)
        {
            if (r == null) return "";

            string cp = r.ComponentPath == null ? "" : r.ComponentPath.Trim();
            if (cp.Length == 0) return topPath;

            int slash = cp.LastIndexOf('/');
            if (slash < 0) return topPath;   // 顶层零件/一级装配体，父就是总装

            string parentPath = cp.Substring(0, slash);

            PartRecord parent;
            if (allByPath.TryGetValue(parentPath, out parent) && parent != null &&
                !string.IsNullOrEmpty(parent.FilePath))
            {
                return parent.FilePath;
            }

            return topPath;   // 反查不到就退回总装（保守兜底）
        }

        /// <summary>共享件的落点：取第一个（装配树顺序）引用它的装配体</summary>
        private static string PrimaryOwner(Group g)
        {
            if (g == null || g.Owners.Count == 0) return "";
            return g.Owners[0];
        }

        /// <summary>
        /// 反查"这个组件属于哪个一级装配体"。返回一级文件夹名（空 = 判定不了）。
        ///
        /// 【为什么用实例路径的第一段】实例路径形如 "SP200-1/支架-2/底板-1"，
        /// 第一段永远是总装下的那个组件 —— 对子件来说，它就是一级装配体。
        /// 若路径只有一段（"支架-1"），说明这个组件本身就是一级装配体。
        /// </summary>
        private static string OwnerFolderOf(PartRecord rec, Dictionary<string, PartRecord> firstLevel)
        {
            if (rec == null) return "";

            string path = rec.ComponentPath == null ? "" : rec.ComponentPath.Trim();
            if (path.Length == 0) return "";

            int slash = path.IndexOf('/');
            string first = slash < 0 ? path : path.Substring(0, slash);
            if (first.Length == 0) return "";

            // 它自己就是一级装配体
            if (slash < 0)
            {
                if (!rec.IsAssembly) return "";      // 顶层直属零件没有"一级文件夹"可归
                string own = BaseNameOf(rec.FilePath);
                return own;
            }

            PartRecord owner;
            if (!firstLevel.TryGetValue(first, out owner) || owner == null) return "";

            // 一级"装配体"其实是零件（数据异常）时的兜底：按它自己的名字当文件夹
            return BaseNameOf(owner.FilePath);
        }

        #endregion

        #region ③ 工程图 / 明细表

        private static void BuildCompanionEntries(FileOrgScanResult scan, FileOrgOptions opt,
                                                  List<FileOrgEntry> entries, string targetRoot)
        {
            // 先拍一份快照再遍历：遍历过程中会往 entries 里加东西，直接 foreach 会抛"集合已修改"
            List<FileOrgEntry> models = new List<FileOrgEntry>();
            foreach (FileOrgEntry e in entries)
            {
                if (e.Kind == FileOrgKind.TopAssembly || e.Kind == FileOrgKind.FirstAssembly ||
                    e.Kind == FileOrgKind.SubAssembly || e.Kind == FileOrgKind.Part ||
                    e.Kind == FileOrgKind.TopPart)
                {
                    models.Add(e);
                }
            }

            List<string> extras = ExtraFolders(opt, scan.SourceRoot, targetRoot);

            foreach (FileOrgEntry m in models)
            {
                if (!m.WillTransfer) continue;            // 跳过项不用带附件
                if (string.IsNullOrEmpty(m.TargetPath)) continue;

                string modelDir = Path.GetDirectoryName(m.TargetPath);

                // ---- 工程图：跟着模型放同一目录 ----
                if (opt.IncludeDrawings)
                {
                    string drw = DrawingsResolver.FindDrawing(m.SourcePath, extras);
                    if (drw.Length > 0)
                    {
                        FileOrgEntry de = NewEntry(FileOrgKind.Drawing, drw,
                            Path.Combine(modelDir, FileNameOf(drw)), opt,
                            "工程图，跟着它的模型（" + m.FileName + "）放同一目录");

                        // 记下它画的是哪个模型：执行阶段改引用时，要把图里指向模型的路径一起改过去
                        de.ModelPath = m.SourcePath;
                        entries.Add(de);
                    }
                }

                // ---- 物料明细表：只跟着装配体 ----
                if (opt.IncludeBom && (m.Kind == FileOrgKind.TopAssembly ||
                                       m.Kind == FileOrgKind.FirstAssembly ||
                                       m.Kind == FileOrgKind.SubAssembly))
                {
                    List<string> boms = DrawingsResolver.FindBomFiles(m.SourcePath);
                    foreach (string bom in boms)
                    {
                        FileOrgEntry be = NewEntry(FileOrgKind.Bom, bom,
                            Path.Combine(modelDir, FileNameOf(bom)), opt,
                            "物料明细表，跟着所属装配体（" + m.FileName + "）");
                        entries.Add(be);
                    }
                }
            }
        }

        /// <summary>找工程图时要额外搜的目录：源目录、目标目录、用户指定的图纸目录</summary>
        private static List<string> ExtraFolders(FileOrgOptions opt, string sourceRoot, string targetRoot)
        {
            List<string> list = new List<string>();

            if (!string.IsNullOrEmpty(sourceRoot)) list.Add(sourceRoot);
            if (!string.IsNullOrEmpty(targetRoot) && !SamePath(targetRoot, sourceRoot)) list.Add(targetRoot);

            if (opt != null)
            {
                string extra = Trim(opt.DrawingFolder);
                if (extra.Length > 0 && !SamePath(extra, sourceRoot) && !SamePath(extra, targetRoot))
                {
                    list.Add(extra);
                }
            }

            return list;
        }

        #endregion

        #region ④ 去重 / ⑤ 收尾 / ⑥ 冲突

        /// <summary>
        /// 同一份源文件只保留一行。
        /// 典型场景：两个不同目录下都有个 "底板.SLDPRT"，我们按"同目录同名"给它们各找了一张图，
        /// 结果指向同一个 .SLDDRW（都从源目录里找到的）。这时候只排一次，不要排两行。
        /// </summary>
        private static List<FileOrgEntry> DedupeBySource(List<FileOrgEntry> entries)
        {
            List<FileOrgEntry> result = new List<FileOrgEntry>();
            Dictionary<string, FileOrgEntry> seen = new Dictionary<string, FileOrgEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (FileOrgEntry e in entries)
            {
                if (string.IsNullOrEmpty(e.SourcePath))
                {
                    result.Add(e);      // 虚拟件没有路径，各算各的
                    continue;
                }

                FileOrgEntry old;
                if (seen.TryGetValue(e.SourcePath, out old))
                {
                    // 已经排过一次了：把引用次数加起来，其余信息以先到的那行为准
                    if (old.RefCount < 1) old.RefCount = 1;
                    if (e.RefCount > old.RefCount) old.RefCount = e.RefCount;
                    continue;
                }

                seen[e.SourcePath] = e;
                result.Add(e);
            }

            return result;
        }

        private static void MarkConflicts(List<FileOrgEntry> entries)
        {
            // ---- ⑤-1 一级文件夹重名 ----
            // 两个不同的 .SLDASM 都叫 "A.SLDASM"（分处不同目录）→ 目标都算到 T\A\ 里，
            // 两套完全不同的零件会被搅在同一个文件夹里。这种情况不能猜，必须让用户处理。
            Dictionary<string, string> folderSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> badFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (FileOrgEntry e in entries)
            {
                if (e.Kind != FileOrgKind.FirstAssembly) continue;
                if (string.IsNullOrEmpty(e.TargetPath)) continue;

                string folder = Path.GetDirectoryName(e.TargetPath);
                if (string.IsNullOrEmpty(folder)) continue;

                string old;
                if (folderSource.TryGetValue(folder, out old))
                {
                    if (!string.Equals(old, e.SourcePath, StringComparison.OrdinalIgnoreCase))
                    {
                        badFolders.Add(folder);
                    }
                }
                else
                {
                    folderSource[folder] = e.SourcePath;
                }
            }

            // ---- ⑤-2 目标路径撞车（不同源文件 → 同一目标）----
            Dictionary<string, FileOrgEntry> byTarget = new Dictionary<string, FileOrgEntry>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> badTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (FileOrgEntry e in entries)
            {
                if (!e.WillTransfer) continue;
                if (string.IsNullOrEmpty(e.TargetPath)) continue;

                FileOrgEntry old;
                if (byTarget.TryGetValue(e.TargetPath, out old))
                {
                    if (!string.Equals(old.SourcePath, e.SourcePath, StringComparison.OrdinalIgnoreCase))
                    {
                        badTargets.Add(e.TargetPath);
                    }
                }
                else
                {
                    byTarget[e.TargetPath] = e;
                }
            }

            // ---- ⑤-3 统一打标 ----
            foreach (FileOrgEntry e in entries)
            {
                if (string.IsNullOrEmpty(e.TargetPath)) continue;

                if (badTargets.Contains(e.TargetPath))
                {
                    e.Action = FileOrgAction.Conflict;
                    e.Reason = "冲突：两个不同的文件算出了同一个目标路径（" + e.TargetRelative + "）。" +
                               "目标不能覆盖，所以这一份不搬。请改名，或检查两个同名文件的零件类型是否放错了层。";
                    continue;
                }

                if (badFolders.Count > 0 && IsUnderAny(e.TargetPath, badFolders))
                {
                    e.Action = FileOrgAction.Conflict;
                    e.Reason = "冲突：一级文件夹重名 —— 有两个不同的装配体文件都叫同一个名字，" +
                               "目标文件夹会混在一起，无法区分。请先把其中一个改名，再重新生成计划。";
                    continue;
                }

                // ---- 目标已存在 ----
                if (!e.WillTransfer) continue;

                // 目标 == 源，这一份本来就在正确位置，不用动
                if (string.Equals(e.TargetPath, e.SourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    e.Action = FileOrgAction.Skip;

                    // 总装本体位置不变，但它的**内部引用**会在执行时用 ReplaceReferencedDocument
                    // 改到新的子文件夹，所以措辞说清"位置不动、引用会改"。
                    e.Reason = e.Kind == FileOrgKind.TopAssembly
                        ? "总装位置不变，但内部指向子件的引用会在执行时改到新的子文件夹。"
                        : "已经在正确的位置上了，不用动。";

                    continue;
                }

                long existing = ExistingSize(e.TargetPath);
                if (existing < 0) continue;              // 目标不存在

                if (existing == e.Size)
                {
                    e.Action = FileOrgAction.Skip;
                    e.Reason = "目标位置已经有同名、同大小的文件，跳过（重复执行不会产生第二份）。";
                }
                else
                {
                    e.Action = FileOrgAction.Conflict;
                    e.Reason = "冲突：目标位置已存在同名文件，但大小不同（现有 " +
                               FileOrgEntry.SizeTextOf(existing) + "，本次要写 " +
                               FileOrgEntry.SizeTextOf(e.Size) + "）。绝不覆盖，请先手工处理。";
                }
            }
        }

        /// <summary>目标路径是否落在（任何一个）有问题的文件夹里</summary>
        private static bool IsUnderAny(string targetPath, HashSet<string> folders)
        {
            string dir = "";
            try { dir = Path.GetDirectoryName(targetPath); }
            catch { return false; }

            if (string.IsNullOrEmpty(dir)) return false;

            foreach (string f in folders)
            {
                if (string.Equals(dir, f, StringComparison.OrdinalIgnoreCase)) return true;

                string prefix = f.EndsWith("\\", StringComparison.Ordinal) ? f : f + "\\";
                if (dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static void FinishEntry(FileOrgEntry e, string targetRoot)
        {
            // 路径里可能带着 %SystemDrive% 这类未展开的环境变量（SolidWorks 某些缓存/参考
            // 路径就是这么给的）。不展开的话，拼出来的目标目录里会真的多出一个叫
            // "%SystemDrive%" 的文件夹。先展开，再谈别的。
            e.SourcePath = FileCheckUtil.ExpandEnv(e.SourcePath);
            e.TargetPath = FileCheckUtil.ExpandEnv(e.TargetPath);

            if (string.IsNullOrEmpty(e.TargetPath))
            {
                e.TargetRelative = "";
                return;
            }

            string rel = e.TargetPath;
            if (!string.IsNullOrEmpty(targetRoot) &&
                rel.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
            {
                rel = rel.Substring(targetRoot.Length);
            }
            e.TargetRelative = rel.TrimStart('\\', '/');

            // 目标必须落在整理范围内。落在范围外只可能是路径算错了（未展开的变量、
            // 别的盘符、系统缓存目录……），这时绝不能去建目录 —— 用户会在自己的项目
            // 文件夹里看到一串莫名其妙的层级，还得手工删。
            if (!string.IsNullOrEmpty(targetRoot) && !FileCheckUtil.IsUnder(targetRoot, e.TargetPath))
            {
                bool moving = e.Action == FileOrgAction.Copy || e.Action == FileOrgAction.Move ||
                              e.Action == FileOrgAction.Shared;

                if (moving)
                {
                    e.Action = FileOrgAction.Skip;
                    e.Reason += "；目标路径不在整理范围内（" + e.TargetPath + "），已跳过，不会建任何文件夹";
                }
            }

            if (e.TargetPath.Length > MaxSafePathLength)
            {
                e.LongPath = true;
                e.Reason += "；目标路径 " + e.TargetPath.Length + " 字符，超过 " + MaxSafePathLength +
                            "，执行时需要用 \\\\?\\ 前缀（会单独提示）";
            }

            // 源文件不存在就不该搬：这类行几乎都是路径算错了，或者是装配体里残留的
            // 缓存引用（SW 报出来的路径在其系统缓存里，磁盘上根本没这个文件）。
            // 排进计划只会让执行阶段多几条“失败”，不如现在就标清楚。
            bool willMove = e.Action == FileOrgAction.Copy || e.Action == FileOrgAction.Move ||
                            e.Action == FileOrgAction.Shared;

            if (willMove && !string.IsNullOrEmpty(e.SourcePath) && !FileCheckUtil.Exists(e.SourcePath))
            {
                e.Action = FileOrgAction.Skip;
                e.Reason += "；源文件在磁盘上不存在（" + e.SourcePath + "），已跳过";
            }
        }

        /// <summary>目标已存在则返回它的大小，不存在返回 -1</summary>
        private static long ExistingSize(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists) return -1;
                return fi.Length;
            }
            catch
            {
                return -1;
            }
        }

        #endregion

        #region 零件类型 → 文件夹

        /// <summary>
        /// 读「合法零件类型」清单（和「配置整理」共用同一个文件）。
        /// 读不到就用出厂默认值 —— 不能让"清单文件坏了"变成"整理功能不能用"。
        /// </summary>
        private static HashSet<string> LoadLegalTypes()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                WhitelistStore store = new WhitelistStore();
                foreach (string t in store.Items)
                {
                    if (!string.IsNullOrEmpty(t)) set.Add(t.Trim());
                }
            }
            catch
            {
                // 落到下面的默认值
            }

            if (set.Count == 0)
            {
                foreach (string t in PartTypeCatalog.DefaultWhitelist())
                {
                    set.Add(t);
                }
            }

            return set;
        }

        /// <summary>
        /// 零件类型 → 二级文件夹名。
        ///
        /// 三个例外一律进「未分类」：
        ///   · 值为空（没填）；
        ///   · 值不在合法清单里（填错了，或者清单没同步）；
        ///   · 值是「装配体」（这是零件，填装配体没有意义）。
        /// 【为什么不直接用值当文件夹名】一个手滑打出来的"加工件 "（带空格）或
        /// 拼错的"加工建"，会凭空多出一个文件夹，而且里面的零件没人知道该去哪儿找。
        /// </summary>
        private static string TypeFolderOf(string rawType, HashSet<string> legalTypes, out string usedType)
        {
            usedType = FileOrgEntry.UncategorizedFolder;

            string t = rawType == null ? "" : rawType.Trim();
            if (t.Length == 0) return FileOrgEntry.UncategorizedFolder;

            if (string.Equals(t, PartTypeCatalog.AssemblyType, StringComparison.OrdinalIgnoreCase))
                return FileOrgEntry.UncategorizedFolder;

            if (legalTypes != null && !legalTypes.Contains(t))
                return FileOrgEntry.UncategorizedFolder;

            usedType = t;
            return t;
        }

        /// <summary>类型被判成「未分类」时补一句原因，别让用户猜</summary>
        private static string TypeReason(string rawType, string usedFolder)
        {
            if (usedFolder != FileOrgEntry.UncategorizedFolder) return "";

            string t = rawType == null ? "" : rawType.Trim();
            if (t.Length == 0) return "（【零件类型】为空，先按未分类放）";

            return "（类型「" + t + "」不在合法清单里，先按未分类放，建议去「配置整理」补）";
        }

        #endregion

        #region 小工具

        private static FileOrgEntry NewEntry(FileOrgKind kind, string sourcePath, string targetPath,
                                             FileOrgOptions opt, string reason)
        {
            FileOrgEntry e = new FileOrgEntry();
            e.Kind = kind;
            e.SourcePath = sourcePath == null ? "" : sourcePath;
            e.TargetPath = targetPath == null ? "" : targetPath;
            e.Action = opt != null && opt.Mode == FileOrgMode.Move ? FileOrgAction.Move : FileOrgAction.Copy;
            e.Reason = reason == null ? "" : reason;

            // 大小在这里就取好：后面的"目标是否已存在同一份文件"要靠它比对，
            // 不能等到最后一刻才算 —— 那时候冲突已经被判错了。
            e.Size = FileCheckUtil.SizeOf(e.SourcePath);

            return e;
        }

        private static bool IsToolbox(string path)
        {
            return FileCheckUtil.LooksLikeToolbox(path);
        }

        private static string BuildMessage(FileOrgPlan plan)
        {
            StringBuilder sb = new StringBuilder();

            sb.Append("计划生成完成：共 " + plan.Entries.Count + " 个文件，");
            sb.Append("将搬运 " + plan.CountTransfer + " 个（" + FileOrgEntry.SizeTextOf(plan.TotalBytes) + "）");

            if (plan.CountConflict > 0) sb.Append("，冲突 " + plan.CountConflict + " 个");
            if (plan.CountShared > 0) sb.Append("，共享件 " + plan.CountShared + " 个");
            if (plan.CountUncategorized > 0) sb.Append("，未分类 " + plan.CountUncategorized + " 个");

            sb.Append("。");

            if (plan.InPlace)
            {
                sb.Append("目标就是源目录（就地整理）：已经在正确位置的文件会被标成「跳过」。");
            }

            if (plan.CountConflict > 0)
            {
                sb.Append("冲突项不会被执行，请按「说明」列处理后再生成一次。");
            }

            return sb.ToString();
        }

        private static string FileNameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return Path.GetFileName(path); }
            catch { return path; }
        }

        private static string BaseNameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return Path.GetFileNameWithoutExtension(path); }
            catch { return path; }
        }

        private static string Trim(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return path.Trim().TrimEnd('\\', '/');
        }

        private static bool SamePath(string a, string b)
        {
            string x = Trim(a);
            string y = Trim(b);
            if (x.Length == 0 || y.Length == 0) return false;

            return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsText(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        #endregion
    }
}
