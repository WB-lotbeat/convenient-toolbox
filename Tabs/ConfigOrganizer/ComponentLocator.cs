using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 组件定位工具：算"实例路径"，或者把整个装配体的组件按路径建成索引。
    ///
    /// 【为什么需要自己算】
    /// SolidWorks 没有直接给出"组件实例路径"的 API：
    ///   · GetPathName() 返回的是**文件**路径（C:\...\底板.SLDPRT），
    ///     同一个零件被引用 10 次，这 10 个组件返回的值一模一样，没法区分；
    ///   · Name2 只是组件名（"底板-1"），不同子装配里完全可能重名；
    ///   · 想用 GetPath()？没有这个方法，那是 GetPathName 的近似记忆。
    ///
    /// 但 IComponent2 有 GetParent()，可以一路往上找父组件。
    /// 所以从自己开始，把每一级的 Name2 串起来，就得到全局唯一的实例路径：
    ///     总装-1/机架-2/底板-1
    ///
    /// 【用途】写入属性前，用这个路径在当前装配体里重新找到"活着的"组件引用，
    /// 不再依赖扫描时缓存的 COM 指针（那个指针很容易作废）。
    /// </summary>
    public static class ComponentLocator
    {
        /// <summary>向上回溯的最大层数，防止异常数据导致死循环</summary>
        private const int MaxDepth = 64;

        /// <summary>
        /// 算出组件的实例路径，例如 "总装-1/机架-2/底板-1"。
        /// 顶层组件就是它自己的名字。取不到时返回空字符串，调用方要能接受空值。
        /// </summary>
        public static string PathOf(IComponent2 comp)
        {
            if (comp == null) return "";

            try
            {
                List<string> parts = new List<string>();
                IComponent2 cur = comp;
                int guard = 0;

                // 从自己往上走，先按"自己→父级"收集，最后反转成"父级→自己"
                while (cur != null && guard++ < MaxDepth)
                {
                    string n = "";
                    try { n = cur.Name2; } catch { n = ""; }
                    if (string.IsNullOrEmpty(n)) n = "?";

                    parts.Add(n);

                    // 顶层组件的父级是 null，循环自然结束
                    try { cur = cur.GetParent() as IComponent2; }
                    catch { cur = null; }
                }

                if (parts.Count == 0) return "";
                parts.Reverse();
                return string.Join("/", parts);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 把当前装配体里所有组件（含所有子层级）按实例路径建成字典。
        /// 轻化件、压缩件也在里面 —— 它们是装配体里真实存在的节点，
        /// 只是模型没加载，取路径这一步不受影响。
        /// </summary>
        public static Dictionary<string, IComponent2> BuildMap(IModelDoc2 topDoc)
        {
            Dictionary<string, IComponent2> map =
                new Dictionary<string, IComponent2>(StringComparer.OrdinalIgnoreCase);

            if (topDoc == null) return map;

            IAssemblyDoc asm = topDoc as IAssemblyDoc;
            if (asm == null) return map;

            object[] all = null;
            try { all = asm.GetComponents(false) as object[]; }   // false = 所有层级
            catch { return map; }

            if (all == null) return map;

            foreach (object obj in all)
            {
                IComponent2 c = obj as IComponent2;
                if (c == null) continue;

                string p = PathOf(c);
                if (string.IsNullOrEmpty(p)) continue;
                if (!map.ContainsKey(p)) map.Add(p, c);
            }

            return map;
        }

        /// <summary>
        /// 按记录里的实例路径在索引里找组件；找不到再退回记录里缓存的引用（可能已失效）。
        /// </summary>
        public static IComponent2 Resolve(Dictionary<string, IComponent2> map, PartRecord rec)
        {
            if (rec == null) return null;

            string path = rec.ComponentPath == null ? "" : rec.ComponentPath.Trim();

            if (map != null && path.Length > 0)
            {
                IComponent2 comp;
                if (map.TryGetValue(path, out comp) && comp != null) return comp;
            }

            return rec.Component as IComponent2;
        }
    }
}
