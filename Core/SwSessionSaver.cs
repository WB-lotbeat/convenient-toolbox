using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Core
{
    /// <summary>一次性"保存所有打开文档"的体检/执行结果</summary>
    public class SaveAllReport
    {
        /// <summary>当前打开的文档数</summary>
        public int Total;

        /// <summary>其中「有未保存修改」的个数（体检时统计）</summary>
        public int Dirty;

        /// <summary>这次真正写盘的个数</summary>
        public int Saved;

        /// <summary>
        /// **虚拟件**：数据存在所在装配体内部，本来就没有独立文件。
        ///
        /// 【为什么不把它们当成"从未保存"】虚拟件没有外部路径是用户主动选的方式
        /// （插入 → 零部件 → 新零件，或"保存在内部"），不是漏了另存为。
        /// 它的数据就在宿主装配体里，宿主保存时一起写盘 —— 拿"没有路径"当风险去拦更新，
        /// 等于逼用户把每个虚拟件都另存成外部文件，而他根本不想那样。
        ///
        /// 这里只做记录：确认框里要说明"有 N 个虚拟件会随装配体一起保存"，让用户知道它们去哪了。
        /// </summary>
        public List<string> Virtual;

        /// <summary>
        /// **从未保存过**、且**不是虚拟件**的文档（没有磁盘路径）。
        /// 这类才是真的关掉就没了：新建成零件但一次都没按过保存。
        /// 出现任意一个都必须中止更新，让人先自己另存。
        /// </summary>
        public List<string> NeverSaved;

        /// <summary>保存失败的（只读、被占用、PDM 锁住…）</summary>
        public List<string> Failed;

        /// <summary>保存调用了、返回成功，但回查仍然是"已修改"的（极少见，不能当成功）</summary>
        public List<string> StillDirty;

        public SaveAllReport()
        {
            Virtual = new List<string>();
            NeverSaved = new List<string>();
            Failed = new List<string>();
            StillDirty = new List<string>();
        }

        /// <summary>有没有"关掉就会丢东西"的情况</summary>
        public bool HasRisk
        {
            get { return NeverSaved.Count > 0 || Failed.Count > 0 || StillDirty.Count > 0; }
        }
    }

    /// <summary>
    /// 更新前把 SolidWorks 里打开的文档全部存盘。
    ///
    /// 【为什么更新非要管这件事】
    /// 原来的流程是"你自己保存，然后自己关 SW"。用户点了"立即更新"以后
    /// 很容易以为程序会兜住，结果黑窗口一出现就把 SW 关了 —— 没保存的改动全丢。
    /// 现在改成"程序先存、再关"，那就必须先把"存不了的情况"挡住，否则等于程序帮着丢数据。
    ///
    /// 【只处理 GetDocuments() 里的文档】
    /// 那是"有窗口的文档"（用户真正在编辑的东西）。装配体加载进内存的子零件不在这里，
    /// 它们的修改在保存父装配体时会一起处理；单独去遍历组件反而容易写坏。
    ///
    /// 【绝不弹窗】
    /// 全程用 `swSaveAsOptions_Silent`：静默保存，不弹"是否覆盖""另存为"。
    /// 一旦让 SolidWorks 弹出保存对话框，自动流程就卡在那里等不到人，最后被强杀 —— 比失败更糟。
    /// 存不下去就**如实记失败**，让上层中止更新。
    /// </summary>
    public static class SwSessionSaver
    {
        /// <summary>当前打开的文档（取不到返回空表，调用方按"没有文档"处理）</summary>
        public static List<IModelDoc2> Snapshot(ISldWorks app)
        {
            List<IModelDoc2> list = new List<IModelDoc2>();
            if (app == null) return list;

            object[] docs = null;
            try { docs = app.GetDocuments() as object[]; }
            catch { docs = null; }

            if (docs == null) return list;

            foreach (object o in docs)
            {
                IModelDoc2 d = o as IModelDoc2;
                if (d != null) list.Add(d);
            }

            return list;
        }

        /// <summary>
        /// 只读体检：数一下有几个文档、几个有未保存修改、有没有"从未保存过"的。
        /// 用它在**弹确认框之前**算出准确的话术 —— "当前打开 3 个文档，其中 1 个有未保存的修改"。
        /// </summary>
        public static SaveAllReport Inspect(ISldWorks app)
        {
            SaveAllReport r = new SaveAllReport();

            foreach (IModelDoc2 d in Snapshot(app))
            {
                r.Total++;

                string title = TitleOf(d);
                string path = PathOf(d);

                // 虚拟件先判：它没有路径是正常的，不算"从未保存"
                if (IsVirtualDoc(path, title))
                {
                    r.Virtual.Add(title);
                    continue;
                }

                if (string.IsNullOrEmpty(path))
                {
                    r.NeverSaved.Add(title);
                    continue;
                }

                if (IsDirty(d)) r.Dirty++;
            }

            return r;
        }

        /// <summary>
        /// 真的保存。返回的报告里 Failed / StillDirty / NeverSaved 任何一个非空，调用方都必须中止更新。
        /// </summary>
        public static SaveAllReport SaveAll(ISldWorks app, Action<string> progress)
        {
            SaveAllReport r = Inspect(app);

            foreach (IModelDoc2 d in Snapshot(app))
            {
                string title = TitleOf(d);
                string path = PathOf(d);

                // 【虚拟件不单独存】它的数据属于宿主装配体，宿主保存时会一起写进去。
                // 单独对它调 Save3 没有意义（没有目标文件可写），某些版本还会弹"另存为"。
                if (IsVirtualDoc(path, title)) continue;

                if (string.IsNullOrEmpty(path))
                {
                    // Inspect 已经记过，这里不再重复
                    continue;
                }

                if (!IsDirty(d)) continue;

                if (progress != null)
                {
                    try { progress("正在保存：" + title); } catch { }
                }

                int errs = 0;
                int warns = 0;
                bool ok = false;

                try
                {
                    ok = d.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errs, ref warns);
                }
                catch (Exception ex)
                {
                    r.Failed.Add(title + "：保存时异常（" + ex.Message + "）");
                    continue;
                }

                if (!ok)
                {
                    r.Failed.Add(title + "：保存失败（错误码 " + errs + "，警告码 " + warns + "）");
                    continue;
                }

                r.Saved++;

                // 回查一次：Save3 说成功不等于真的干净（遇到过 PDM 环境下"返回 true 但没写盘"）
                if (IsDirty(d)) r.StillDirty.Add(title);
            }

            // 回查虚拟件：宿主装配体存好之后，它们应该也是干净的了。
            // 还是"已修改"就说明宿主没能保存（很少见，但不能当成功悄悄跳过去）。
            foreach (IModelDoc2 d in Snapshot(app))
            {
                string title = TitleOf(d);

                if (!IsVirtualDoc(PathOf(d), title)) continue;
                if (!IsDirty(d)) continue;

                r.StillDirty.Add(title + "（虚拟件，所在装配体没能保存）");
            }

            UpdateChecker.Log("更新前保存：" + r.Total + " 个文档，写盘 " + r.Saved +
                              " 个，失败 " + r.Failed.Count + "，仍未保存 " + r.StillDirty.Count +
                              "，虚拟件 " + r.Virtual.Count + "，从未保存 " + r.NeverSaved.Count);

            return r;
        }

        #region 小工具（每个都要能容忍失效的 COM 引用）

        private static string TitleOf(IModelDoc2 d)
        {
            try
            {
                string t = d.GetTitle();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            catch { }

            return "(未命名文档)";
        }

        private static string PathOf(IModelDoc2 d)
        {
            try { return d.GetPathName(); }
            catch { return ""; }
        }

        /// <summary>
        /// 判断一个文档是不是"虚拟件"（数据存在装配体内部，没有独立文件）。
        ///
        /// 【为什么用"路径为空 + 标题里有 ^"这两条一起判】
        /// SolidWorks 给虚拟文档的标题固定是「零件名^宿主装配体名」，
        /// 而"新建了但一次都没保存"的文档标题里没有 ^ —— 光看路径为空分不开这两种，
        /// 而它们该走完全相反的路（一个随宿主保存，一个必须拦下来让人另存为）。
        ///
        /// 不用 `IModelDoc2.IsVirtual` 是因为它在不同版本、不同文档类型上行为不一致，
        /// 而标题这条规则十几年没变过。
        /// </summary>
        private static bool IsVirtualDoc(string path, string title)
        {
            if (!string.IsNullOrEmpty(path)) return false;
            if (string.IsNullOrEmpty(title)) return false;

            return title.IndexOf('^') > 0;
        }

        private static bool IsDirty(IModelDoc2 d)
        {
            try { return d.GetSaveFlag(); }
            catch { return false; }   // 读不到就当"没改动"，不要因此拦住更新
        }

        #endregion
    }
}
