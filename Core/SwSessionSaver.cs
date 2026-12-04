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
        /// **从未保存过**的文档（没有磁盘路径）。
        /// 这类文档没法"保存"，只能"另存为"——关掉 SolidWorks 就真的没了。
        /// 出现任意一个都必须中止更新，让人先自己另存。
        /// </summary>
        public List<string> NeverSaved;

        /// <summary>保存失败的（只读、被占用、PDM 锁住…）</summary>
        public List<string> Failed;

        /// <summary>保存调用了、返回成功，但回查仍然是"已修改"的（极少见，不能当成功）</summary>
        public List<string> StillDirty;

        public SaveAllReport()
        {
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

            UpdateChecker.Log("更新前保存：" + r.Total + " 个文档，写盘 " + r.Saved +
                              " 个，失败 " + r.Failed.Count + "，仍未保存 " + r.StillDirty.Count +
                              "，从未保存 " + r.NeverSaved.Count);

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

        private static bool IsDirty(IModelDoc2 d)
        {
            try { return d.GetSaveFlag(); }
            catch { return false; }   // 读不到就当"没改动"，不要因此拦住更新
        }

        #endregion
    }
}
