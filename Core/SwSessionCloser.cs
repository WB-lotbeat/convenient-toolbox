using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Core
{
    /// <summary>一个正开着的文档，用来在确认框里让用户逐个核对</summary>
    public class SessionDoc
    {
        /// <summary>窗口标题（含扩展名，虚拟件形如「零件1^总装」）</summary>
        public string Title = "";

        /// <summary>还有未保存的修改</summary>
        public bool Dirty;

        /// <summary>虚拟件：数据存在宿主装配体内部，没有独立文件</summary>
        public bool Virtual;

        /// <summary>从来没有保存到磁盘，也不是虚拟件（新建完一次都没存过）</summary>
        public bool NeverSaved;
    }

    /// <summary>更新前"看一眼现在开着什么"的结果</summary>
    public class SessionReport
    {
        public List<SessionDoc> Docs = new List<SessionDoc>();

        public int Total { get { return Docs.Count; } }

        /// <summary>有未保存修改的个数</summary>
        public int Dirty;

        /// <summary>虚拟件个数（数据在装配体内部，不用单独存）</summary>
        public int Virtual;

        /// <summary>从未保存过的个数（关掉就真没了）</summary>
        public int NeverSaved;

        /// <summary>全部文档都没有未保存的修改</summary>
        public bool AllClean { get { return Dirty == 0 && NeverSaved == 0; } }
    }

    /// <summary>
    /// 更新前"清点现场"，以及**不保存地**关掉 SolidWorks。
    ///
    /// 【这里不再替用户保存】上一版是"程序先逐个 Save3，再关"。实际用下来有两个问题：
    ///   · 保存等于替用户做决定 —— 有些改动他本来就想丢掉（试个尺寸、临时改个结构）；
    ///   · 存盘本身会失败（只读、PDM 没检出、被别的程序占着），一失败就得中止更新，
    ///     而用户根本不知道"只读"这件事，只能干瞪眼。
    ///
    /// 现在改成：**程序一个文件都不保存**。它在确认框里把"当前开着哪几个文档、
    /// 哪几个还有未保存的修改"列出来，由用户自己核对、自己拍板。
    /// 确认之后就当作"他已经存好了"，直接退出 —— 这是他自己按下的确认，责任在他。
    ///
    /// 【这个类只做两件事】
    ///   1. Inspect —— 列清单（只读，不动任何文档）；
    ///   2. CloseNow —— 退出 SolidWorks（不保存）。
    /// 真正的"强制结束进程"在替换脚本里兜底：ExitApp 10 秒没退（多半是被
    /// 「是否保存」对话框挡住了），脚本直接 taskkill 整个进程树。
    /// </summary>
    public static class SwSessionCloser
    {
        /// <summary>
        /// 清点当前打开的文档。只读操作：不改文档状态、不写磁盘、不弹任何窗。
        /// 读不到（COM 失效等）就返回空清单 —— 让用户照常往下走，不因为"查不清"卡住更新。
        /// </summary>
        public static SessionReport Inspect(ISldWorks app)
        {
            SessionReport r = new SessionReport();
            if (app == null) return r;

            object[] docs = null;
            try { docs = app.GetDocuments() as object[]; }
            catch { docs = null; }

            if (docs == null) return r;

            foreach (object o in docs)
            {
                IModelDoc2 d = o as IModelDoc2;
                if (d == null) continue;

                SessionDoc item = new SessionDoc();
                item.Title = TitleOf(d);

                string path = PathOf(d);
                item.Virtual = IsVirtualDoc(path, item.Title);
                item.NeverSaved = !item.Virtual && string.IsNullOrEmpty(path);
                item.Dirty = IsDirty(d);

                if (item.Dirty) r.Dirty++;
                if (item.Virtual) r.Virtual++;
                if (item.NeverSaved) r.NeverSaved++;

                r.Docs.Add(item);
            }

            return r;
        }

        /// <summary>
        /// 退出 SolidWorks。**一个文件都不保存**。
        ///
        /// 【为什么不逐个 CloseDoc】关文档时只要还有未保存的修改，SolidWorks 就会弹
        /// 「是否保存」，自动流程立刻卡住等人点。而用户可能已经打开了十几个文档。
        /// 直接 ExitApp 只弹一次（甚至不弹，如果他真的都存好了），
        /// 剩下的交给脚本兜底 —— 10 秒不退就强杀。
        /// </summary>
        public static void CloseNow(ISldWorks app)
        {
            if (app == null) return;

            UpdateChecker.Log("更新：用户已确认保存完毕，开始关闭 SolidWorks（不保存任何文件）");
            app.ExitApp();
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
        /// 而它们在清单里该显示成完全不同的两种提示。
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
            catch { return false; }   // 读不到就当"没改动"，不要因此吓唬用户
        }

        #endregion
    }
}
