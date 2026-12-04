using System;
using System.Collections.Generic;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 一份文件在整理计划里"是什么身份"。
    ///
    /// 【为什么要分这么细】界面上的「类型」列、统计卡的「未分类」、
    /// 以及目标路径的算法，全都由这个身份决定：
    ///   · 装配体 → 进一级文件夹，永远不进"零件类型"文件夹；
    ///   · 零件   → 按【零件类型】进二级文件夹；
    ///   · 工程图 → 跟着它的模型走，目标目录 = 模型的目标目录。
    /// 用字符串到处判断（path.EndsWith(".SLDASM")）迟早会漏，所以先归类再算路径。
    /// </summary>
    public enum FileOrgKind
    {
        /// <summary>当前总装本体</summary>
        TopAssembly,

        /// <summary>总装自己的工程图</summary>
        TopDrawing,

        /// <summary>一级装配体（总装的直接子装配）</summary>
        FirstAssembly,

        /// <summary>二级及以下的子装配体，全部平铺在一级文件夹里</summary>
        SubAssembly,

        /// <summary>存在于一级文件夹里的零件</summary>
        Part,

        /// <summary>总装下直接挂的零件，单独进 _顶层零件</summary>
        TopPart,

        /// <summary>工程图（跟随它的模型）</summary>
        Drawing,

        /// <summary>物料明细表 xlsx（跟随所属装配体）</summary>
        Bom,

        /// <summary>虚拟件（皮带/链条/内嵌），没有磁盘文件</summary>
        Virtual,

        /// <summary>归属判定不了的（极少数，递归没覆盖到的情况）</summary>
        Unknown
    }

    /// <summary>
    /// 计划里对一份文件要做什么。
    ///
    /// 【为什么把「共享」也做成一种动作】共享件不是"跳过"，它确实要复制一份，
    /// 只是**只放一处**，其余引用位置靠装配体内部的路径去指。
    /// 如果按普通文件处理，用户会以为它被复制了好几份；按跳过处理，
    /// 又会被统计成"不搬"，两个都不对。所以单独一类，界面上单独一个颜色。
    /// </summary>
    public enum FileOrgAction
    {
        /// <summary>复制到目标（源文件不动）</summary>
        Copy,

        /// <summary>移动到目标（执行阶段仍需"先复制校验再删源"）</summary>
        Move,

        /// <summary>不处理：Toolbox 件、虚拟件、目标已存在、归属不明</summary>
        Skip,

        /// <summary>冲突：目标路径撞车，或目标已有同名不同内容，绝不覆盖</summary>
        Conflict,

        /// <summary>共享件：复制一份到"第一个引用它的装配体"目录，其余位置保留跨文件夹引用</summary>
        Shared
    }

    /// <summary>
    /// 两种整理模式（点「生成整理计划」时二选一）。
    ///
    /// 【为什么没有「仅检查」】最初有三种，后来去掉了：这个功能**本身**从不读不写用户文件以外的
    /// 任何东西（生成计划是纯计算），所以"只检查"和"复制整理"在预览阶段的表现完全一样 ——
    /// 多一个选项只会让人以为选了它会少做点什么。真正动文件的动作在「开始执行」那一步，
    /// 由模式和确认框把关，不需要第三种模式来表达"我还没想好"。
    /// </summary>
    public enum FileOrgMode
    {
        /// <summary>复制整理：源文件不动，只把文件复制到目标</summary>
        Copy,

        /// <summary>移动整理：先复制 → 校验 → 用户确认后才删源</summary>
        Move
    }

    /// <summary>
    /// 整理计划里的一行 = 一份文件。
    ///
    /// 【为什么一行是"文件"而不是"组件实例"】同一个零件被 10 个阵列实例引用，
    /// 磁盘上只有一个 .SLDPRT。计划表要是按实例列，就会出现 10 行指向同一个目标路径，
    /// 用户根本没法判断要搬几个文件。所以按**完整路径去重**，引用次数单独记在 RefCount 里。
    /// </summary>
    public class FileOrgEntry
    {
        /// <summary>身份：总装 / 一级装配 / 子装配 / 零件 / 工程图 / 明细表 ……</summary>
        public FileOrgKind Kind { get; set; }

        /// <summary>计划动作</summary>
        public FileOrgAction Action { get; set; }

        /// <summary>源文件完整路径（虚拟件为空）</summary>
        public string SourcePath { get; set; }

        /// <summary>目标文件完整路径（虚拟件/跳过项可能为空）</summary>
        public string TargetPath { get; set; }

        /// <summary>目标路径相对于目标顶层文件夹的部分，界面上只显示这个，省地方</summary>
        public string TargetRelative { get; set; }

        /// <summary>该零件的【零件类型】原值（装配体/工程图为空）</summary>
        public string PartType { get; set; }

        /// <summary>给人看的一句话：为什么这么放 / 为什么不动它</summary>
        public string Reason { get; set; }

        /// <summary>文件大小（字节）。取不到时为 0，界面上显示"—"</summary>
        public long Size { get; set; }

        /// <summary>这份文件被几个组件实例引用（1 = 只被引用一次）</summary>
        public int RefCount { get; set; }

        /// <summary>
        /// 引用它的装配体（一级文件夹名，已去重）。
        /// 共享件靠它告诉用户"被哪几个装配体引用"，只写个数说服力不够。
        /// </summary>
        public List<string> RefOwners { get; private set; }

        /// <summary>
        /// 直接引用这份文件的父装配体**文件路径**（已去重）。
        /// 执行阶段的 ReplaceReferencedDocument(父装配, 旧路径, 新路径) 需要它：
        /// 对顶层零件和一级装配体，父是总装；对子装配下的子件，父是那一层子装配。
        /// 共享件被多个父引用时，这里会有多个路径。
        /// </summary>
        public List<string> ParentAsms { get; private set; }

        /// <summary>
        /// 工程图对应的模型源路径（只有 Kind = Drawing 用得到）。
        /// 【为什么要单独存】工程图的引用方向是反的：图引用模型。
        /// 模型搬了家，要改的是「图」里指向模型的路径 —— 靠名字猜容易错，规划时记下来最准。
        /// </summary>
        public string ModelPath { get; set; }

        /// <summary>用户在清单里手工排除了这一行：不计入统计，执行时也不会搬它（取消勾选可恢复）</summary>
        public bool Excluded { get; set; }

        /// <summary>目标路径超过 240 字符 —— 执行阶段要用 \\?\ 前缀，单独提示</summary>
        public bool LongPath { get; set; }

        /// <summary>
        /// 没有磁盘文件时（虚拟件）用它显示名字。
        /// 【为什么需要】虚拟件的 SourcePath 是空的，若还按路径取名字，
        /// 清单里会出现一排一模一样的"（虚拟件）"，用户根本不知道是哪一个。
        /// </summary>
        public string DisplayName { get; set; }

        public FileOrgEntry()
        {
            SourcePath = "";
            TargetPath = "";
            TargetRelative = "";
            PartType = "";
            Reason = "";
            DisplayName = "";
            ModelPath = "";
            RefCount = 1;
            RefOwners = new List<string>();
            ParentAsms = new List<string>();
        }

        /// <summary>文件名（列表里显示用；没有磁盘文件时用 DisplayName）</summary>
        public string FileName
        {
            get
            {
                if (string.IsNullOrEmpty(SourcePath))
                {
                    return string.IsNullOrEmpty(DisplayName) ? "（虚拟件）" : DisplayName;
                }

                try { return System.IO.Path.GetFileName(SourcePath); }
                catch { return SourcePath; }
            }
        }

        /// <summary>实际生效的动作：被排除的一律当跳过</summary>
        public FileOrgAction EffectiveAction
        {
            get { return Excluded ? FileOrgAction.Skip : Action; }
        }

        /// <summary>这一行会不会往目标写文件（共享件也要写，只是只写一处）</summary>
        public bool WillTransfer
        {
            get
            {
                FileOrgAction a = EffectiveAction;
                return a == FileOrgAction.Copy || a == FileOrgAction.Move || a == FileOrgAction.Shared;
            }
        }

        /// <summary>「类型」列的文字</summary>
        public string KindText
        {
            get { return KindTextOf(Kind); }
        }

        /// <summary>「状态」列的文字</summary>
        public string ActionText
        {
            get
            {
                if (Excluded) return "跳过（已排除）";

                return ActionTextOf(Action);
            }
        }

        /// <summary>是不是"没分类"的零件 —— 统计卡和筛选都按这个口径</summary>
        public bool IsUncategorized
        {
            get
            {
                if (Kind != FileOrgKind.Part && Kind != FileOrgKind.TopPart) return false;
                return string.IsNullOrEmpty(PartType) || PartType == UncategorizedFolder;
            }
        }

        #region 文案

        /// <summary>「未分类」文件夹名。写死在这里，规划器和界面共用，避免两边写不一样</summary>
        public const string UncategorizedFolder = "未分类";

        public static string KindTextOf(FileOrgKind kind)
        {
            switch (kind)
            {
                case FileOrgKind.TopAssembly: return "总装";
                case FileOrgKind.TopDrawing: return "总装工程图";
                case FileOrgKind.FirstAssembly: return "一级装配";
                case FileOrgKind.SubAssembly: return "子装配";
                case FileOrgKind.Part: return "零件";
                case FileOrgKind.TopPart: return "顶层零件";
                case FileOrgKind.Drawing: return "工程图";
                case FileOrgKind.Bom: return "明细表";
                case FileOrgKind.Virtual: return "虚拟件";
                default: return "未确认";
            }
        }

        public static string ActionTextOf(FileOrgAction action)
        {
            switch (action)
            {
                case FileOrgAction.Copy: return "复制";
                case FileOrgAction.Move: return "移动";
                case FileOrgAction.Skip: return "跳过";
                case FileOrgAction.Conflict: return "冲突";
                case FileOrgAction.Shared: return "共享";
                default: return "—";
            }
        }

        /// <summary>体积转成人话：1.2 MB / 340 KB / 512 B</summary>
        public static string SizeTextOf(long bytes)
        {
            if (bytes <= 0) return "—";
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.##") + " GB";
        }

        #endregion
    }

    /// <summary>
    /// 一次「生成整理计划」的产物。
    ///
    /// 【它不碰磁盘】除了读文件大小、判断目标是否已存在之外，规划过程不写任何东西。
    /// 这是刻意的：规则对不对，看这张表就能验证；表错了改规则，没有任何代价。
    /// </summary>
    public class FileOrgPlan
    {
        public bool Success { get; set; }

        /// <summary>失败或提示文字（成功时是"计划生成完成，共 N 个文件"这类概述）</summary>
        public string Message { get; set; }

        /// <summary>当前总装文件名（不含扩展名）</summary>
        public string TopName { get; set; }

        /// <summary>源目录 = 总装所在目录</summary>
        public string SourceRoot { get; set; }

        /// <summary>目标顶层文件夹</summary>
        public string TargetRoot { get; set; }

        public FileOrgMode Mode { get; set; }

        /// <summary>是否"就地整理"（目标 = 源目录）</summary>
        public bool InPlace { get; set; }

        public List<FileOrgEntry> Entries { get; private set; }

        // ---- 下面这些统计都**不含**被用户排除的行，界面数字和表里能搬的行必须对得上 ----

        /// <summary>文件总数（含跳过、冲突，直观反映"这个总装牵扯多少文件"）</summary>
        public int CountTotal { get; set; }

        /// <summary>将搬运（复制/移动/共享）</summary>
        public int CountTransfer { get; set; }

        /// <summary>冲突</summary>
        public int CountConflict { get; set; }

        /// <summary>共享件</summary>
        public int CountShared { get; set; }

        /// <summary>未分类零件</summary>
        public int CountUncategorized { get; set; }

        /// <summary>将搬运的总体积（字节）</summary>
        public long TotalBytes { get; set; }

        public FileOrgPlan()
        {
            Entries = new List<FileOrgEntry>();
            Message = "";
            TopName = "";
            SourceRoot = "";
            TargetRoot = "";
        }

        /// <summary>按当前（可能已被排除的）动作重算统计。排除/取消排除后必须调它</summary>
        public void Recount()
        {
            CountTotal = 0;
            CountTransfer = 0;
            CountConflict = 0;
            CountShared = 0;
            CountUncategorized = 0;
            TotalBytes = 0;

            foreach (FileOrgEntry e in Entries)
            {
                if (e.Excluded) continue;

                CountTotal++;

                if (e.EffectiveAction == FileOrgAction.Conflict) CountConflict++;
                if (e.EffectiveAction == FileOrgAction.Shared) CountShared++;
                if (e.IsUncategorized) CountUncategorized++;

                if (e.WillTransfer)
                {
                    CountTransfer++;
                    TotalBytes += e.Size;
                }
            }
        }
    }
}
