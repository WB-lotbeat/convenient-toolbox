using System;
using System.Collections.Generic;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>一个零件的【零件类型】处在什么状态</summary>
    public enum PartTypeState
    {
        /// <summary>填了，而且在「合法零件类型」清单里</summary>
        Ok,

        /// <summary>属性不存在，或者值是空的</summary>
        Missing,

        /// <summary>填了，但不在「合法零件类型」清单里</summary>
        Illegal,

        /// <summary>这是零件，却填成了「装配体」</summary>
        AssemblyValue
    }

    /// <summary>
    /// 检查项⑧：零件类型没填 / 填了但不在合法清单里。
    ///
    /// 【为什么这一项对"文件整理"是致命的】
    /// 整理规则里，零件进哪个二级文件夹**完全由【零件类型】决定**。
    /// 类型没填 → 只能落「未分类」→ 整理完用户还是得一个个手工挪，
    /// 那这个功能就白做了。所以这一项必须显眼地摆在最前面。
    ///
    /// 【为什么不在整理里顺手把类型补上】补类型是「配置整理」的职责，
    /// 而且"这个件到底算加工件还是钣金件"只有人知道。程序猜错的代价是
    /// 零件被放进错误的文件夹，比放「未分类」糟糕得多。
    ///
    /// 【为什么只报前几条】一个 300 件的总装可能有 200 个没填类型，
    /// 全列出来会把真正要命的问题（缺文件、虚拟件）挤出屏幕。
    /// 这里报前 20 条 + 一条汇总，完整清单在计划表的「未分类」筛选里。
    /// </summary>
    public class FileCheckPartType : IFileCheck
    {
        /// <summary>每一类最多详细列多少条</summary>
        private const int MaxDetail = 20;

        public string Name
        {
            get { return "零件类型"; }
        }

        /// <summary>
        /// 判定一个零件的【零件类型】处在什么状态。
        ///
        /// 【为什么抽成静态方法】检查项（报告"有 12 个没填"）和「填写零件类型」窗口
        /// （列出这 12 个让你改）必须用**同一套**判定。各写一份的结果是：
        /// 窗口里列出 12 个、报告说 15 个，用户只会觉得程序在乱报。
        /// </summary>
        /// <param name="whitelist">null 表示这次没读到清单 —— 此时不判"非法"，宁可少报</param>
        public static PartTypeState Classify(PartRecord r, WhitelistStore whitelist)
        {
            if (r == null) return PartTypeState.Ok;

            string type = r.DisplayType == null ? "" : r.DisplayType.Trim();

            if (type.Length == 0) return PartTypeState.Missing;

            if (string.Equals(type, PartTypeCatalog.AssemblyType, StringComparison.OrdinalIgnoreCase))
                return PartTypeState.AssemblyValue;

            if (whitelist != null && !whitelist.Contains(type)) return PartTypeState.Illegal;

            return PartTypeState.Ok;
        }

        /// <summary>
        /// 这个零部件要不要参与"零件类型"的判断。
        ///
        /// 【三类排除，各有理由】
        ///   · 子装配体 —— 进哪一级由"它在第几级"决定，类型对它没有意义；
        ///   · 虚拟件   —— 没有磁盘文件，属性写不进去，由「一键保存虚拟/Toolbox 文件」负责；
        ///   · Toolbox 库件 —— **整理时根本不搬它**，而且它的属性属于共享库文件，
        ///     写进去等于改了所有人的标准件。让它出现在"待填类型"里，用户一定会去填。
        /// 判据用 `FileCheckUtil.LooksLikeToolbox`，和 Toolbox 检查项、规划器读同一份缓存。
        /// </summary>
        public static bool Participates(PartRecord r)
        {
            if (r == null) return false;
            if (r.IsAssembly) return false;
            if (string.IsNullOrEmpty(r.FilePath)) return false;
            if (FileCheckUtil.LooksLikeToolbox(r.FilePath)) return false;

            return true;
        }

        /// <summary>
        /// 列出"需要补类型"的零件：没填、非法、零件填成装配体。
        ///
        /// 【口径三条，和 Run 完全一致】
        ///   · 装配体 / 虚拟件 / Toolbox 库件都不算（见 Participates）；
        ///   · **按文件去重** —— 同一个零件被引用 5 次只算 1 个，因为属性写在文件里，
        ///     改一次就全改了。不去重的话，用户会以为要填 5 遍。
        /// </summary>
        public static List<PartRecord> CollectPending(IEnumerable<PartRecord> records, WhitelistStore whitelist)
        {
            List<PartRecord> list = new List<PartRecord>();
            if (records == null) return list;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord r in records)
            {
                if (!Participates(r)) continue;
                if (!seen.Add(r.FilePath)) continue;

                if (Classify(r, whitelist) != PartTypeState.Ok) list.Add(r);
            }

            return list;
        }

        /// <summary>列出全部可填类型的零件（含已经填好的），按文件去重，口径同上</summary>
        public static List<PartRecord> CollectAll(IEnumerable<PartRecord> records)
        {
            List<PartRecord> list = new List<PartRecord>();
            if (records == null) return list;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord r in records)
            {
                if (!Participates(r)) continue;
                if (!seen.Add(r.FilePath)) continue;

                list.Add(r);
            }

            return list;
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            try
            {
                List<string> missing = new List<string>();     // 没填
                List<string> illegal = new List<string>();     // 填了但不在清单里
                List<string> asmType = new List<string>();     // 零件却填了「装配体」

                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (PartRecord r in ctx.Records)
                {
                    // 装配体 / 虚拟件 / Toolbox 库件都不参与（见 Participates）
                    if (!Participates(r)) continue;
                    if (!seen.Add(r.FilePath)) continue;              // 同一文件只报一次

                    string type = r.DisplayType == null ? "" : r.DisplayType.Trim();

                    switch (Classify(r, ctx.Whitelist))
                    {
                        case PartTypeState.Missing:
                            missing.Add(r.Name);
                            break;

                        case PartTypeState.AssemblyValue:
                            asmType.Add(r.Name + "（" + type + "）");
                            break;

                        case PartTypeState.Illegal:
                            illegal.Add(r.Name + "（" + type + "）");
                            break;
                    }
                }

                Emit(issues, "零件类型未填", missing,
                    "【零件类型】是空的。整理时这些零件会全部落进「未分类」文件夹。" +
                    "点下面的「填写零件类型」可以直接补上（会写进自定义属性并保存文件）—— " +
                    "不补的话，整理完还得手工挪一遍。",
                    "点「填写零件类型」补上");

                Emit(issues, "零件类型非法", illegal,
                    "【零件类型】的值不在「合法零件类型」清单里。整理时会落进「未分类」。" +
                    "点下面的「填写零件类型」改成清单里的值；如果这种类型本来就该合法，" +
                    "去「配置整理 → 合法零件类型」把它加进清单。",
                    "点「填写零件类型」改掉");

                Emit(issues, "类型填成装配体", asmType,
                    "这是零件，但【零件类型】填的是「装配体」。装配体靠「在哪一级」定位，" +
                    "零件填这个值没有意义，整理时会落进「未分类」。" +
                    "点下面的「填写零件类型」改成真实零件类型。",
                    "改成真实零件类型");
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }

        /// <summary>把一批问题写进清单：前 N 条详细列出，其余折成一条汇总</summary>
        private static void Emit(List<FileCheckIssue> issues, string category, List<string> items,
                                 string message, string fixHint)
        {
            if (items == null || items.Count == 0) return;

            int detail = items.Count > MaxDetail ? MaxDetail : items.Count;

            for (int i = 0; i < detail; i++)
            {
                FileCheckIssue it = new FileCheckIssue();
                it.Severity = FileCheckSeverity.Warn;
                it.Category = category;
                it.Target = items[i];
                it.FilePath = "";
                it.Message = message;
                it.FixHint = fixHint;
                issues.Add(it);
            }

            if (items.Count > MaxDetail)
            {
                FileCheckIssue sum = new FileCheckIssue();
                sum.Severity = FileCheckSeverity.Warn;
                sum.Category = category;
                sum.Target = "（其余 " + (items.Count - MaxDetail) + " 个）";
                sum.FilePath = "";
                sum.Message = "同类问题还有 " + (items.Count - MaxDetail) + " 个没有逐条列出，" +
                              "共 " + items.Count + " 个。完整清单看计划表：筛选「未分类」即可。";
                sum.FixHint = fixHint;
                issues.Add(sum);
            }
        }
    }
}
