using System;
using System.Collections.Generic;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>一次"还原轻化/压缩"的结果</summary>
    public class FileOrgResolveResult
    {
        public bool Cancelled;

        /// <summary>组件实例总数</summary>
        public int CountTotal;

        /// <summary>现在是完全还原状态的个数（含本来就还原好的）</summary>
        public int CountResolved;

        /// <summary>仍然解不开的个数</summary>
        public int CountFailed;

        /// <summary>解不开的组件（名字 + 状态），最多记 200 条，防止几万个件把内存撑爆</summary>
        public List<string> Failed { get; private set; }

        public string Message = "";

        public FileOrgResolveResult()
        {
            Failed = new List<string>();
        }
    }

    /// <summary>
    /// 「一键还原轻化/压缩」。
    ///
    /// 【为什么这件事值得单独做一个动作】
    /// 轻化（Lightweight）和压缩（Suppressed）的组件，文档根本没加载到内存里，
    /// 于是读不到它的自定义属性【零件类型】—— 计划里这些件会全掉进「未分类」，
    /// 用户看到的现象是"我明明填了零件类型，整理出来全在未分类里"。
    /// 检查阶段报出它们，这里给一个一键还原，比让用户去装配树上一个个右键强得多。
    ///
    /// 【只改文档状态，不写磁盘】这是全部修复动作里最轻的一个：
    /// 不产生文件、不改引用、不删东西。关掉文档不保存，改动就没了 —— 所以风险极低。
    ///
    /// 【为什么要"多轮"】压缩是有层级的：父装配体被压缩时，它的子件根本不在组件列表里，
    /// 你连"它被压缩了"都看不到。解开父级之后子件才出现，下一轮才解得开它们。
    /// 所以按"一轮解一层"的方式反复扫，直到一轮下来一个都没解开为止。
    /// </summary>
    public static class FileOrgResolver
    {
        /// <summary>最多扫几轮。正常装配的层级深度远小于这个数</summary>
        private const int MaxPasses = 6;

        public static FileOrgResolveResult Resolve(IModelDoc2 top,
                                                   Action<int, string> progress,
                                                   Func<bool> cancelled)
        {
            FileOrgResolveResult r = new FileOrgResolveResult();

            IAssemblyDoc asm = top as IAssemblyDoc;

            if (asm == null)
            {
                r.Message = "当前文档不是装配体，无法还原轻化/压缩。";
                return r;
            }

            for (int pass = 0; pass < MaxPasses; pass++)
            {
                object[] comps = SafeComps(asm);
                if (comps == null || comps.Length == 0) break;

                int changed = 0;
                int index = 0;

                foreach (object o in comps)
                {
                    index++;

                    if (cancelled != null && cancelled())
                    {
                        r.Cancelled = true;
                        break;
                    }

                    IComponent2 comp = o as IComponent2;
                    if (comp == null) continue;

                    int state = StateOf(comp);
                    if (IsResolved(state)) continue;

                    try
                    {
                        // 返回值不可靠（不同版本含义不一致），所以下面直接重读状态来判断
                        comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                    }
                    catch (Exception ex)
                    {
                        FileCheckUtil.Log("还原 · SetSuppression2", ex);
                    }

                    if (IsResolved(StateOf(comp))) changed++;

                    if (progress != null && (index % 10 == 0))
                    {
                        int percent = Math.Min(90, index * 90 / Math.Max(1, comps.Length));
                        progress(percent, "正在还原：" + index + " / " + comps.Length);
                    }
                }

                if (r.Cancelled) break;

                // 一轮下来一个都没解开 → 再扫也是同样结果，别耗用户的时间
                if (changed == 0) break;
            }

            Count(asm, r);

            if (progress != null) progress(100, "还原完成。");

            if (r.Cancelled)
            {
                r.Message = "已取消：已还原 " + r.CountResolved + " 个组件（文档状态改动未保存，关掉不保存就恢复原样）。";
            }
            else if (r.CountFailed == 0)
            {
                r.Message = "还原完成：共 " + r.CountTotal + " 个组件，全部已完全还原。";
            }
            else
            {
                r.Message = "共 " + r.CountTotal + " 个组件，已还原 " + r.CountResolved + " 个，" +
                            r.CountFailed + " 个仍然解不开（多半是父级被压缩，或者文件缺失）。";
            }

            AddinLog.Write("文件整理 · 还原轻化/压缩：" + r.Message);

            return r;
        }

        /// <summary>统计最终状态</summary>
        private static void Count(IAssemblyDoc asm, FileOrgResolveResult r)
        {
            object[] comps = SafeComps(asm);
            if (comps == null) return;

            foreach (object o in comps)
            {
                IComponent2 comp = o as IComponent2;
                if (comp == null) continue;

                r.CountTotal++;

                int state = StateOf(comp);

                if (IsResolved(state)) r.CountResolved++;
                else
                {
                    r.CountFailed++;

                    // 只留前 200 条：报告里本来也只展示前几条，剩下的看日志
                    if (r.Failed.Count < 200) r.Failed.Add(NameOf(comp) + "（" + StateText(state) + "）");
                }
            }
        }

        private static object[] SafeComps(IAssemblyDoc asm)
        {
            if (asm == null) return null;

            try { return asm.GetComponents(false) as object[]; }
            catch { return null; }
        }

        private static int StateOf(IComponent2 comp)
        {
            try { return comp.GetSuppression2(); }
            catch { return (int)swComponentSuppressionState_e.swComponentSuppressed; }
        }

        /// <summary>完全还原(2) 和 还原(3) 都算"能读到属性"</summary>
        private static bool IsResolved(int state)
        {
            return state == (int)swComponentSuppressionState_e.swComponentFullyResolved ||
                   state == (int)swComponentSuppressionState_e.swComponentResolved;
        }

        private static string StateText(int state)
        {
            if (state == (int)swComponentSuppressionState_e.swComponentLightweight) return "轻化";
            if (state == (int)swComponentSuppressionState_e.swComponentSuppressed) return "压缩";
            return "状态码 " + state;
        }

        private static string NameOf(IComponent2 comp)
        {
            try { return comp.Name2; }
            catch { return "(读不到名字的组件)"; }
        }
    }
}
