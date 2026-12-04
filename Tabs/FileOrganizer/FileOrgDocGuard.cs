using System;
using System.Collections.Generic;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 文档守卫：保存 / 关闭正在 SolidWorks 里开着的文档。
    ///
    /// 【它存在的唯一理由：解决"搬完文件，一存盘又写回旧路径"】
    /// 用户本来就是开着总装来检查、整理的（这很正常，甚至是唯一方便的做法）。
    /// 但文件被搬走之后，内存里那个文档还认为自己在旧路径上：
    ///   · 用户一按保存 → SolidWorks 把内容写回**旧路径**（目录已经不存在就报错，
    ///     目录还在就直接在旧位置生出一份新文件）；
    ///   · 结果就是磁盘上出现两份同名文件，一份是搬过去的那份，一份是刚写回去的旧位置副本。
    /// 这不是"检查阶段能提示掉"的问题 —— 提示了用户也未必照做，而且每次都得提示一遍。
    /// 真正的解法是在**动手搬之前**把内存里的文档收干净：先保存，再关闭。
    /// 搬完之后目标文件才是唯一的真相，用户重新打开目标总装即可。
    ///
    /// 【所以检查清单里去掉了"打开状态"】它不再是"问题"，而是执行阶段的既定动作。
    /// 检查阶段只回答"文件本身有没有毛病"，不回答"你该不该关文档"。
    ///
    /// 【谁在用】
    ///   · FileOrgExternalizer：改 Toolbox 引用前必须关总装（API 硬限制），关之前先存；
    ///   · FileOrgExecutor：执行前保存整棵树；改引用场景下关闭相关文档。
    /// </summary>
    public static class FileOrgDocGuard
    {
        /// <summary>沿窗口链最多走多少个文档（防止异常数据导致死循环）</summary>
        private const int MaxDocs = 500;

        /// <summary>保存一个文档（有改动才真正写盘）。返回是否成功</summary>
        public static bool Save(IModelDoc2 doc)
        {
            string ignored;
            return Save(doc, out ignored);
        }

        /// <summary>保存一个文档，失败时通过 message 带回错误码</summary>
        public static bool Save(IModelDoc2 doc, out string message)
        {
            message = "";

            if (doc == null)
            {
                message = "文档为空";
                return false;
            }

            int errs = 0;
            int warns = 0;

            try
            {
                // Silent：不弹"是否覆盖/是否重建"这类对话框，否则整条流程会卡在模态框上
                bool ok = doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errs, ref warns);

                if (!ok) message = "错误码 " + errs + "，警告码 " + warns;
                return ok;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                FileCheckUtil.Log("保存文档", ex);
                return false;
            }
        }

        /// <summary>把当前打开的所有文档里有改动的都存一遍，返回成功保存的个数</summary>
        public static int SaveAllOpenDocs(ISldWorks app, out int failed)
        {
            failed = 0;
            if (app == null) return 0;

            int saved = 0;

            IModelDoc2 doc = null;
            try { doc = app.GetFirstDocument() as IModelDoc2; }
            catch { doc = null; }

            int guard = 0;

            while (doc != null && guard++ < MaxDocs)
            {
                // 先把"下一个"取到手：保存过程中文档可能被卸载/重载，链条会变
                IModelDoc2 next = null;
                try { next = doc.GetNext() as IModelDoc2; }
                catch { next = null; }

                bool dirty = false;
                try { dirty = doc.GetSaveFlag(); }
                catch { dirty = false; }

                if (dirty)
                {
                    string msg;
                    if (Save(doc, out msg)) saved++;
                    else
                    {
                        failed++;
                        string p = "";
                        try { p = doc.GetPathName(); } catch { p = ""; }
                        AddinLog.Write("文件整理 · 保存文档失败：" + p + "（" + msg + "）");
                    }
                }

                doc = next;
            }

            return saved;
        }

        /// <summary>
        /// 把一整个装配树里有改动的文档都存一遍，返回成功保存的个数。
        ///
        /// 【为什么不能只 Save 总装】ISldWorks.CloseDoc 关掉总装时，**不会**替你保存零件。
        /// 用户改过某个零件但没按保存，关窗口就等于把这些改动丢了 —— 那是不可接受的事故。
        /// 所以关之前沿着装配树逐个问"你脏吗"，脏的就存。
        /// 只存有改动的：没改动的调 Save3 纯属浪费时间（大装配上每份都要重建）。
        /// </summary>
        public static int SaveAssemblyTree(IModelDoc2 top, out int failed)
        {
            failed = 0;

            IAssemblyDoc asm = top as IAssemblyDoc;
            if (asm == null) return Save(top) ? 1 : 0;

            object[] comps = null;
            try { comps = asm.GetComponents(false) as object[]; }
            catch { comps = null; }

            int saved = 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (comps != null)
            {
                foreach (object o in comps)
                {
                    IComponent2 c = o as IComponent2;
                    if (c == null) continue;

                    IModelDoc2 doc = null;
                    try { doc = c.GetModelDoc2() as IModelDoc2; }
                    catch { doc = null; }

                    if (doc == null) continue;

                    string p = "";
                    try { p = doc.GetPathName(); }
                    catch { p = ""; }

                    if (string.IsNullOrEmpty(p)) continue;      // 虚拟件没有磁盘文件，存不了
                    if (!seen.Add(p)) continue;                 // 同一个零件被引用多次，只存一遍

                    bool dirty = false;
                    try { dirty = doc.GetSaveFlag(); }
                    catch { dirty = false; }

                    if (!dirty) continue;

                    string msg;
                    if (Save(doc, out msg)) saved++;
                    else
                    {
                        failed++;
                        AddinLog.Write("文件整理 · 保存零件失败：" + p + "（" + msg + "）");
                    }
                }
            }

            // 总装自己也存一次（引用关系就在它身上）
            string topMsg;
            if (Save(top, out topMsg)) saved++;
            else
            {
                failed++;
                AddinLog.Write("文件整理 · 保存总装失败：" + topMsg);
            }

            return saved;
        }

        /// <summary>
        /// 执行整理之前的"卸车"：把清单里涉及的、正开着的文档先保存再关闭。
        ///
        /// 【顺序不能反】先关后存 = 丢修改；不存就关 = 可能被"是否保存"的模态框卡住。
        ///
        /// 【关闭失败怎么办】不强行继续。调用方拿到 failed &gt; 0 时应当中止整理 ——
        /// 关不掉的文档，搬完之后一定会把内容写回旧路径，那正是我们要避免的事。
        ///
        /// 【为什么"抓快照再逐个关"是错的（真机打回来 53 条假失败）】
        /// 第一版先遍历窗口链建一张 `路径 → IModelDoc2` 的表，然后挨个 Save3 + CloseDoc。
        /// 结果 53 个文件齐刷刷报：
        ///
        ///     保存失败：被调用的对象已与其客户端断开连接。
        ///     (Exception from HRESULT: 0x80010108 (RPC_E_DISCONNECTED))
        ///
        /// 原因很简单：关掉一个装配体，会把挂在它下面的子文档**连同 COM 对象一起**卸载。
        /// 快照里那些对象立刻变成死代理，再拿它们调 Save3 必然抛 RPC_E_DISCONNECTED。
        /// 这 53 个文件其实早就跟着总装关掉了 —— 报告的全是假失败，还挡住了整条流程。
        ///
        /// 现在的做法：
        ///   1. **每轮重新查窗口链**，手里永远是新鲜对象；
        ///   2. **先关零件、再关工程图、最后关装配体** —— 先关叶子，关总装时才不会带走一堆对象；
        ///   3. 保存前先问 `GetSaveFlag()`，没改动的不存（大装配里省掉几百次 COM 调用）；
        ///   4. 保存抛异常后**回查一次**：如果它已经不在打开列表里了，算关闭成功，不记失败。
        /// </summary>
        /// <param name="paths">计划里要复制/移动的文件路径</param>
        /// <param name="closed">成功关闭的路径</param>
        /// <param name="failed">保存或关闭失败的路径</param>
        public static bool DetachForTransfer(ISldWorks app, IEnumerable<string> paths,
                                             out List<string> closed, out List<string> failed)
        {
            closed = new List<string>();
            failed = new List<string>();

            if (app == null || paths == null) return true;

            HashSet<string> wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string p in paths)
            {
                if (!string.IsNullOrEmpty(p)) wanted.Add(p);
            }

            if (wanted.Count == 0) return true;

            // 最多 6 轮。正常情况 2~3 轮就清空（一层装配体一轮）；6 轮是保险丝。
            for (int round = 0; round < 6; round++)
            {
                // 每轮重新算失败清单：上一轮拿到的死对象，这一轮可能压根不需要处理了
                failed.Clear();

                List<KeyValuePair<string, IModelDoc2>> open = SnapshotOpen(app, wanted);

                if (open.Count == 0) break;

                // 先叶子后根：零件 → 工程图 → 装配体。
                // 反过来的话，关总装会一次性带走所有子件，后面的对象全部失效。
                open.Sort(delegate (KeyValuePair<string, IModelDoc2> a, KeyValuePair<string, IModelDoc2> b)
                {
                    return RankOf(a.Key).CompareTo(RankOf(b.Key));
                });

                foreach (KeyValuePair<string, IModelDoc2> kv in open)
                {
                    string path = kv.Key;
                    IModelDoc2 doc = kv.Value;

                    // 没改动就不保存 —— 大装配里这一条能省掉上百次跨进程调用
                    bool dirty = false;
                    try { dirty = doc.GetSaveFlag(); }
                    catch { dirty = false; }

                    if (dirty)
                    {
                        string msg;

                        if (!Save(doc, out msg))
                        {
                            // 【假失败判定】对象失效，多半是"上一份文档关掉时把它一起带走了"。
                            // 回查一次：真的不在打开列表里了，就算关闭成功。
                            if (!IsDocOpen(app, path))
                            {
                                closed.Add(path);
                                continue;
                            }

                            failed.Add(path + "（保存失败：" + msg + "）");
                            AddinLog.Write("文件整理 · 搬前保存失败：" + path + "（" + msg + "）");
                            continue;
                        }
                    }

                    CloseByPathThenTitle(app, doc, path);

                    if (IsDocOpen(app, path))
                    {
                        failed.Add(path + "（关不掉，可能被其它命令占用）");
                        AddinLog.Write("文件整理 · 搬前关闭文档失败：" + path);
                    }
                    else
                    {
                        closed.Add(path);
                    }
                }
            }

            return failed.Count == 0;
        }

        /// <summary>
        /// 查"清单里还有哪些文档开着"。每轮都重新调 —— 手里必须是新鲜对象，
        /// 拿着上一轮的对象去 Save3 会得到 RPC_E_DISCONNECTED（见 DetachForTransfer 注释）。
        /// </summary>
        private static List<KeyValuePair<string, IModelDoc2>> SnapshotOpen(ISldWorks app, HashSet<string> wanted)
        {
            List<KeyValuePair<string, IModelDoc2>> list =
                new List<KeyValuePair<string, IModelDoc2>>();

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IModelDoc2 doc = null;
            try { doc = app.GetFirstDocument() as IModelDoc2; }
            catch { doc = null; }

            int guard = 0;

            while (doc != null && guard++ < MaxDocs)
            {
                // 先取"下一个"：拿完再判断，避免任何意外的重载把链条打断
                IModelDoc2 next = null;
                try { next = doc.GetNext() as IModelDoc2; }
                catch { next = null; }

                string p = "";
                try { p = doc.GetPathName(); }
                catch { p = ""; }

                if (!string.IsNullOrEmpty(p) && wanted.Contains(p) && seen.Add(p))
                {
                    list.Add(new KeyValuePair<string, IModelDoc2>(p, doc));
                }

                doc = next;
            }

            return list;
        }

        /// <summary>
        /// 关一个文档：先按完整路径试，不行再按标题试**一次**。
        ///
        /// 【为什么只试一次标题】两个同名文档同时开着时，按标题关掉哪一个是不确定的。
        /// 只试一次，避免"先关了源、又关了目标"。
        /// </summary>
        private static void CloseByPathThenTitle(ISldWorks app, IModelDoc2 doc, string path)
        {
            try { app.CloseDoc(path); }
            catch { }

            if (!IsDocOpen(app, path)) return;

            string title = "";
            try { title = doc.GetTitle(); }
            catch { title = ""; }

            if (string.IsNullOrEmpty(title)) return;

            try { app.CloseDoc(title); }
            catch { }
        }

        /// <summary>关闭顺序的权重：零件 0、工程图 1、装配体 2（越小越先关）</summary>
        private static int RankOf(string path)
        {
            string ext = "";

            try { ext = System.IO.Path.GetExtension(path); }
            catch { ext = ""; }

            if (string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(ext, ".slddrw", StringComparison.OrdinalIgnoreCase)) return 1;

            return 2;      // .sldasm 最后关
        }

        /// <summary>沿窗口链回查：这个路径还在打开列表里吗</summary>
        public static bool IsDocOpen(ISldWorks app, string path)
        {
            if (app == null || string.IsNullOrEmpty(path)) return false;

            IModelDoc2 doc = null;
            try { doc = app.GetFirstDocument() as IModelDoc2; }
            catch { doc = null; }

            int guard = 0;

            while (doc != null && guard++ < MaxDocs)
            {
                string p = "";
                try { p = doc.GetPathName(); }
                catch { p = ""; }

                if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;

                IModelDoc2 next = null;
                try { next = doc.GetNext() as IModelDoc2; }
                catch { next = null; }

                doc = next;
            }

            return false;
        }
    }
}
