using System;
using System.Collections.Generic;
using System.IO;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>一个被"另存"的对象的结果</summary>
    public class FileOrgExternalizeItem
    {
        /// <summary>组件名 / 文件名（给人看）</summary>
        public string Name { get; set; }

        /// <summary>「虚拟零件」「虚拟装配体」「Toolbox 件」</summary>
        public string KindText { get; set; }

        /// <summary>原来的路径（虚拟件为空）</summary>
        public string OldPath { get; set; }

        /// <summary>落盘后的完整路径</summary>
        public string NewPath { get; set; }

        public bool Success { get; set; }

        /// <summary>跳过（目标已有同名、组件定位不到等），不算失败也不算成功</summary>
        public bool Skipped { get; set; }

        /// <summary>一句话结果，失败时写清原因</summary>
        public string Message { get; set; }

        public FileOrgExternalizeItem()
        {
            Name = "";
            KindText = "";
            OldPath = "";
            NewPath = "";
            Message = "";
        }
    }

    /// <summary>一次「一键保存虚拟 / Toolbox 文件」的结果</summary>
    public class FileOrgExternalizeResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }

        /// <summary>概述文字（界面上直接显示）</summary>
        public string Message { get; set; }

        /// <summary>总装路径（结束后可能要重新扫描，用它确认还是同一个文档）</summary>
        public string TopPath { get; set; }

        /// <summary>装配体是否被关掉又重开了（Toolbox 改指向必须这么做）</summary>
        public bool Reopened { get; set; }

        public List<FileOrgExternalizeItem> Items { get; private set; }

        public int CountSaved { get; set; }
        public int CountCopied { get; set; }
        public int CountFailed { get; set; }
        public int CountSkipped { get; set; }

        public FileOrgExternalizeResult()
        {
            Message = "";
            TopPath = "";
            Items = new List<FileOrgExternalizeItem>();
        }

        internal void Add(FileOrgExternalizeItem it)
        {
            if (it == null) return;
            Items.Add(it);

            if (it.Skipped) CountSkipped++;
            else if (!it.Success) CountFailed++;
            else if (it.KindText == "Toolbox 件") CountCopied++;
            else CountSaved++;
        }
    }

    /// <summary>
    /// 「一键保存虚拟 / Toolbox 文件」。
    ///
    /// 【它解决什么问题】
    /// 虚拟件（皮带、链条、内嵌件）活在装配体文件**内部**，磁盘上没有文件，整理时无从复制；
    /// Toolbox 标准件有文件，但在公共库里、不在项目目录内，整理时会按规则跳过。
    /// 这两种件都会导致"整理完的目标总装缺东西"。
    /// 这个动作把它们**落盘到各自父装配体所在的目录**，从此它们和普通零件一样有文件、能跟着搬。
    ///
    /// 【虚拟件怎么落盘】直接对它的 IModelDoc2 调 SaveAs 存到父装配体目录。
    /// 虚拟文档一旦有了磁盘路径，装配体里的引用就自动变成"指向这个文件"，
    /// 再保存一次总装，引用关系就写进磁盘了 —— 不需要手工替换组件。
    ///
    /// 【Toolbox 件为什么要关文档】SolidWorks 的 ISldWorks.ReplaceReferencedDocument 有硬限制：
    /// **被替换引用的那个装配体不能处于打开状态**。而我们从"打开着的总装"进来，它必然是开着的。
    /// 所以流程只能是：保存 → 关闭总装 → 复制文件并改引用 → 重新打开总装。
    /// 这是唯一能真正把 Toolbox 件"变成项目内文件"的路子；不关文档调它只会返回 false。
    ///
    /// 【为什么先存子件再存父件】虚拟子装配里可能还嵌着虚拟零件。
    /// 倒序处理（Records 是自顶向下的，倒过来就是自底向上）能保证：
    /// 存父件的时候，它的子件已经是外部文件了，不会被一起焊死在父件里。
    /// </summary>
    public static class FileOrgExternalizer
    {
        /// <summary>拷贝 Toolbox 文件时用的缓冲区（1 MB）</summary>
        private const int BufferSize = 1024 * 1024;

        public static FileOrgExternalizeResult Run(IToolboxHost host, FileOrgScanResult scan,
                                                   Action<int, int, string> progress, Func<bool> isCancelled)
        {
            FileOrgExternalizeResult result = new FileOrgExternalizeResult();

            ISldWorks app = host == null ? null : host.SwApp;
            if (app == null)
            {
                result.Message = "未连接到 SolidWorks。";
                return result;
            }

            if (scan == null || !scan.Success)
            {
                result.Message = "请先点「一键检查总装」—— 这一步要用检查结果里的组件清单。";
                return result;
            }

            IModelDoc2 top = null;
            try { top = app.ActiveDoc as IModelDoc2; }
            catch { top = null; }

            if (top == null || !(top is IAssemblyDoc))
            {
                result.Message = "当前激活的文档不是装配体。请先切回刚才检查的那个总装。";
                return result;
            }

            string topPath = "";
            string topTitle = "";

            try
            {
                topPath = top.GetPathName();
                topTitle = top.GetTitle();
            }
            catch
            {
                result.Message = "读取当前文档信息失败，请先按 Esc 退出 SolidWorks 当前命令后重试。";
                return result;
            }

            result.TopPath = topPath;

            if (string.IsNullOrEmpty(topPath))
            {
                result.Message = "这个总装还没有保存过，没有磁盘路径，无法判断文件该放到哪儿。";
                return result;
            }

            // 检查之后用户可能切去看了别的零件，这时候 activeDoc 已经不是那个总装了。
            // 拿错文档去存虚拟件，会把文件存到别人家的目录里 —— 必须拦住。
            if (!string.Equals(topPath, scan.DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                result.Message = "当前激活的是「" + FileCheckUtil.FileNameOf(topPath) +
                                 "」，不是刚才检查的总装「" + FileCheckUtil.FileNameOf(scan.DocumentPath) + "」。" +
                                 "请先切回那个总装，再点这个按钮。";
                return result;
            }

            string sourceRoot = FileCheckUtil.DirOf(topPath);

            // ---- ① 收集目标 ----
            Dictionary<string, IComponent2> map = null;
            try { map = ComponentLocator.BuildMap(top); }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 保存虚拟件时建立组件索引失败：" + ex.Message);
                map = null;
            }

            List<IComponent2> virtualComps = new List<IComponent2>();
            HashSet<string> virtualKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            List<IComponent2> toolboxComps = new List<IComponent2>();
            List<string> toolboxPaths = new List<string>();
            HashSet<string> toolboxKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord r in scan.Records)
            {
                IComponent2 comp = null;
                try { comp = ComponentLocator.Resolve(map, r); }
                catch { comp = null; }

                if (comp == null) continue;

                string path = r.FilePath == null ? "" : r.FilePath;

                // 【判据必须和检查项一致】检查项用 FileCheckUtil.IsVirtual，
                // 这里如果只认"路径为空"，就会出现"检查说有 3 个虚拟件，点了保存一个都没处理"。
                if (FileCheckUtil.IsVirtual(r))
                {
                    // 虚拟件：每个实例都是一份独立的东西，不能按名字合并
                    string key = r.ComponentPath == null ? "" : r.ComponentPath;
                    if (key.Length == 0) key = "virtual#" + virtualComps.Count;

                    if (virtualKeys.Add(key)) virtualComps.Add(comp);
                    continue;
                }

                if (!FileCheckUtil.LooksLikeToolbox(path)) continue;
                if (!toolboxKeys.Add(path)) continue;

                toolboxComps.Add(comp);
                toolboxPaths.Add(path);
            }

            int total = virtualComps.Count + toolboxPaths.Count;
            if (total == 0)
            {
                result.Success = true;
                result.Message = "没有发现虚拟件或 Toolbox 件，不需要保存。";
                return result;
            }

            // ---- ② 虚拟件落盘（倒序：先子后父）----
            int done = 0;
            bool cancelled = false;
            int savedVirtual = 0;

            for (int i = virtualComps.Count - 1; i >= 0; i--)
            {
                if (isCancelled != null && isCancelled())
                {
                    cancelled = true;
                    break;
                }

                IComponent2 comp = virtualComps[i];

                done++;
                if (progress != null)
                {
                    string nm = "";
                    try { nm = comp.Name2; } catch { nm = ""; }
                    progress(done, total, nm);
                }

                FileOrgExternalizeItem it = SaveVirtual(comp, sourceRoot);
                result.Add(it);
                if (it.Success) savedVirtual++;
            }

            // 虚拟件存成外部文件后，装配体里的引用只改在内存里；
            // 不保存总装，下次打开还是"虚拟"，等于白干。
            if (savedVirtual > 0 && !cancelled)
            {
                string saveMsg;
                if (!FileOrgDocGuard.Save(top, out saveMsg))
                {
                    FileOrgExternalizeItem it = new FileOrgExternalizeItem();
                    it.Name = FileCheckUtil.FileNameOf(topPath);
                    it.KindText = "总装";
                    it.OldPath = topPath;
                    it.NewPath = topPath;
                    it.Success = false;
                    it.Message = "虚拟件已经存到磁盘，但总装保存失败：" + saveMsg +
                                 "。请手动保存一次总装，否则下次打开这些件还是虚拟的。";
                    result.Add(it);
                }
            }

            // ---- ③ Toolbox 件：复制 + 改引用 ----
            List<string[]> replacePairs = new List<string[]>();   // [父装配路径, 旧路径, 新路径]

            for (int i = 0; i < toolboxPaths.Count; i++)
            {
                if (cancelled) break;

                if (isCancelled != null && isCancelled())
                {
                    cancelled = true;
                    break;
                }

                done++;
                string src = toolboxPaths[i];

                if (progress != null) progress(done, total, FileCheckUtil.FileNameOf(src));

                IComponent2 comp = toolboxComps[i];
                string parentAsm = ParentAssemblyPath(comp);
                if (parentAsm.Length == 0) parentAsm = topPath;

                string dir = FileCheckUtil.DirOf(parentAsm);

                FileOrgExternalizeItem it = CopyToolbox(src, dir);

                // 复制成功才登记"改引用"。复制失败时去改引用，会让装配体指向一个不存在的文件
                if (it.Success && it.NewPath.Length > 0)
                {
                    replacePairs.Add(new string[] { parentAsm, src, it.NewPath });
                }

                result.Add(it);
            }

            // ---- ④ 关总装 → 改引用 → 重开 ----
            if (replacePairs.Count > 0)
            {
                RebindToolboxReferences(app, top, topPath, topTitle, replacePairs, result);
            }

            result.Cancelled = cancelled;
            result.Success = result.CountFailed == 0;
            result.Message = BuildMessage(result, cancelled);

            AddinLog.Write("文件整理 · 保存虚拟/Toolbox 件：" + result.Message);
            foreach (FileOrgExternalizeItem it in result.Items)
            {
                AddinLog.Detail("  [" + (it.Success ? "成功" : (it.Skipped ? "跳过" : "失败")) + "] " +
                                it.KindText + " " + it.Name + " → " + it.NewPath + "（" + it.Message + "）");
            }

            return result;
        }

        #region 虚拟件

        /// <summary>
        /// 把一个虚拟组件存成外部文件，放在它父装配体所在目录。
        /// </summary>
        private static FileOrgExternalizeItem SaveVirtual(IComponent2 comp, string fallbackDir)
        {
            FileOrgExternalizeItem it = new FileOrgExternalizeItem();
            it.KindText = "虚拟件";

            string name = "";
            try { name = comp.Name2; } catch { name = ""; }
            it.Name = name;

            IModelDoc2 vdoc = null;
            try { vdoc = comp.GetModelDoc2() as IModelDoc2; }
            catch { vdoc = null; }

            if (vdoc == null)
            {
                it.Message = "取不到这个虚拟件的模型（可能被压缩了）。展开装配树让它加载后重试。";
                return it;
            }

            bool isAsm = (vdoc as IAssemblyDoc) != null;
            it.KindText = isAsm ? "虚拟装配体" : "虚拟零件";

            string dir = FileCheckUtil.DirOf(ParentAssemblyPath(comp));
            if (dir.Length == 0) dir = fallbackDir;

            string baseName = BaseNameOf(name);
            string ext = isAsm ? ".SLDASM" : ".SLDPRT";

            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                it.Message = "建不了目录「" + dir + "」：" + ex.Message;
                FileCheckUtil.Log("保存虚拟件", ex);
                return it;
            }

            // 目标已有同名文件不代表就是它 —— 虚拟件没有来源，不覆盖，换个名字
            string target = UniquePath(dir, baseName, ext);

            int errs = 0;
            int warns = 0;
            bool ok = false;

            try
            {
                IModelDocExtension mdExt = vdoc.Extension;
                ok = mdExt.SaveAs(target,
                                  (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                                  (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                                  null, ref errs, ref warns);
            }
            catch (Exception ex)
            {
                it.Message = "另存为失败：" + ex.Message;
                FileCheckUtil.Log("保存虚拟件", ex);
                return it;
            }

            it.NewPath = target;
            it.Success = ok;

            if (ok)
            {
                it.Message = "已存成外部文件，装配体已改为引用它（保存总装后生效）。";
                if (warns != 0) it.Message += " 警告码 " + warns + "。";
            }
            else
            {
                it.Message = "另存为返回失败（错误码 " + errs + "，警告码 " + warns + "）。" +
                             "常见原因：目标目录没有写权限、同名文件被占用、或该件处于压缩状态。";
            }

            return it;
        }

        /// <summary>
        /// 组件名 → 文件名主干。
        /// 组件名形如「零件1-1」（同名实例会自动加 -1 -2），落盘时要把这个实例后缀去掉，
        /// 否则一个虚拟件存出来叫「零件1-1.SLDPRT」，另一个叫「零件1-2.SLDPRT」，
        /// 明明是两个不同的东西，名字却像同一个零件的两份副本。
        /// </summary>
        private static string BaseNameOf(string componentName)
        {
            string s = componentName == null ? "" : componentName.Trim();
            if (s.Length == 0) return "虚拟件";

            int dash = s.LastIndexOf('-');
            if (dash > 0 && dash < s.Length - 1)
            {
                string tail = s.Substring(dash + 1);
                bool allDigits = true;

                foreach (char c in tail)
                {
                    if (!char.IsDigit(c)) { allDigits = false; break; }
                }

                if (allDigits) s = s.Substring(0, dash);
            }

            s = s.Trim();
            return s.Length == 0 ? "虚拟件" : s;
        }

        /// <summary>在目录里找一个不冲突的文件名：base.ext → base-2.ext → base-3.ext …</summary>
        private static string UniquePath(string dir, string baseName, string ext)
        {
            string p = Path.Combine(dir, baseName + ext);
            if (!File.Exists(p)) return p;

            for (int i = 2; i < 100; i++)
            {
                p = Path.Combine(dir, baseName + "-" + i + ext);
                if (!File.Exists(p)) return p;
            }

            // 极端情况下（同一目录上百个同名虚拟件）退回带时间戳的名字，绝不覆盖
            return Path.Combine(dir, baseName + "-" + DateTime.Now.ToString("HHmmss") + ext);
        }

        #endregion

        #region Toolbox

        private static FileOrgExternalizeItem CopyToolbox(string src, string dir)
        {
            FileOrgExternalizeItem it = new FileOrgExternalizeItem();
            it.KindText = "Toolbox 件";
            it.Name = FileCheckUtil.FileNameOf(src);
            it.OldPath = src;

            if (dir.Length == 0)
            {
                it.Message = "找不到它所属的父装配体目录。";
                return it;
            }

            string target = Path.Combine(dir, Path.GetFileName(src));
            it.NewPath = target;

            if (File.Exists(target))
            {
                // 已经有一份了：可能上次就复制过。同一份库文件复制出来的内容必然相同，
                // 复用即可 —— 但绝不覆盖，避免把用户手工改过的副本冲掉。
                it.Success = true;
                it.Skipped = true;
                it.Message = "目录里已经有同名文件，直接沿用它（没有覆盖）。";
                return it;
            }

            try
            {
                Directory.CreateDirectory(dir);

                using (FileStream input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
                using (FileStream output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize))
                {
                    byte[] buffer = new byte[BufferSize];
                    int n;

                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, n);
                    }
                }

                it.Success = true;
                it.Message = "已复制到父装配体目录，接下来会改装配体引用指向这份副本。";
            }
            catch (Exception ex)
            {
                it.Success = false;
                it.Message = "复制失败：" + ex.Message + "（只读文件、被占用、没有写权限都会这样）。";
                FileCheckUtil.Log("复制 Toolbox 件", ex);
            }

            return it;
        }

        /// <summary>
        /// 关闭总装 → 逐条改引用 → 重新打开总装。
        ///
        /// 【为什么必须这么绕】ISldWorks.ReplaceReferencedDocument 要求"被替换引用的装配体
        /// 不能是打开状态"。我们从打开着的总装进来，所以只能先关。关之前已经 Save3 过，
        /// 不会丢修改；重开用 OpenDoc6 + Silent，不弹任何对话框。
        ///
        /// 【中途失败怎么办】引用没改成功的，装配体下次打开仍指向 Toolbox 库 ——
        /// 这不会弄坏文件，只是"这些件还是搬不走"。所以失败只记录，不回滚已复制的副本。
        /// </summary>
        private static void RebindToolboxReferences(ISldWorks app, IModelDoc2 top, string topPath,
                                                    string topTitle, List<string[]> pairs,
                                                    FileOrgExternalizeResult result)
        {
            // 关之前把整棵树存一遍：CloseDoc 不会替你保存零件，用户改过没保存就等于丢改动。
            // 有任何一件存不下去就**不关** —— 宁可这一步不做，也不能把别人的工作弄丢。
            int dirtyFailed = 0;
            FileOrgDocGuard.SaveAssemblyTree(top, out dirtyFailed);

            if (dirtyFailed > 0)
            {
                foreach (string[] pair in pairs)
                {
                    FileOrgExternalizeItem item = FindCopyItem(result, pair[2]);
                    if (item == null) continue;

                    item.Success = false;
                    item.Message = "文件已复制，但有 " + dirtyFailed + " 个文档保存失败，为了不丢修改，" +
                                   "本次没有关闭总装、也没有改引用。请手动保存后重试。";
                }

                result.Message = "有 " + dirtyFailed + " 个文档保存失败，为了不丢修改，已停止改引用。" +
                                 "请手动保存后重新执行。";
                return;
            }

            bool closed = CloseDocument(app, topTitle, topPath);

            if (!closed)
            {
                foreach (string[] pair in pairs)
                {
                    FileOrgExternalizeItem it = FindCopyItem(result, pair[2]);
                    if (it == null) continue;

                    it.Success = false;
                    it.Message = "文件已复制，但总装关不掉，所以没能改引用（" +
                                 "现在装配体仍指向 Toolbox 库）。请手动关闭总装后重试。";
                }

                return;
            }

            foreach (string[] pair in pairs)
            {
                bool ok = false;

                try { ok = app.ReplaceReferencedDocument(pair[0], pair[1], pair[2]); }
                catch (Exception ex) { FileCheckUtil.Log("替换 Toolbox 引用", ex); }

                FileOrgExternalizeItem it = FindCopyItem(result, pair[2]);
                if (it == null) continue;

                if (ok)
                {
                    it.Message = "已复制，并把装配体引用改成这份副本（从此不再随 Toolbox 库更新）。";
                }
                else
                {
                    it.Success = false;
                    it.Message = "已复制，但改引用失败。装配体仍指向 Toolbox 库，" +
                                 "这一件整理时还是会被跳过。可以手动用「替换零部件」处理。";
                }
            }

            // 无论成功几条，都要把总装打开 —— 把用户的窗口弄没了是最不能接受的失败
            IModelDoc2 reopened = null;
            int errs = 0;
            int warns = 0;

            try
            {
                reopened = app.OpenDoc6(topPath,
                                        (int)swDocumentTypes_e.swDocASSEMBLY,
                                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                                        "", ref errs, ref warns) as IModelDoc2;
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("重新打开总装", ex);
                reopened = null;
            }

            if (reopened != null)
            {
                result.Reopened = true;
            }
            else
            {
                AddinLog.Write("文件整理 · 改完 Toolbox 引用后重新打开总装失败：" + topPath +
                               "（错误码 " + errs + "，警告码 " + warns + "）");
                result.Message = "总装已经关闭，但自动重新打开失败（错误码 " + errs + "）。" +
                                 "请手动打开：" + topPath;
            }
        }

        private static FileOrgExternalizeItem FindCopyItem(FileOrgExternalizeResult result, string newPath)
        {
            if (result == null) return null;

            foreach (FileOrgExternalizeItem it in result.Items)
            {
                if (it.KindText != "Toolbox 件") continue;
                if (string.Equals(it.NewPath, newPath, StringComparison.OrdinalIgnoreCase)) return it;
            }

            return null;
        }

        /// <summary>
        /// 关闭一个文档，并回查确实关掉了。
        /// ISldWorks.CloseDoc 返回 void，没有成功/失败 —— 只能关了之后问"它还在不在"。
        /// 有的版本认标题、有的认完整路径，两种都试。
        /// </summary>
        private static bool CloseDocument(ISldWorks app, string title, string path)
        {
            try { app.CloseDoc(title); }
            catch { }

            if (!IsOpen(app, path)) return true;

            try { app.CloseDoc(path); }
            catch { }

            return !IsOpen(app, path);
        }

        /// <summary>沿文档窗口链找一遍，看这个路径还在不在打开列表里</summary>
        private static bool IsOpen(ISldWorks app, string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            IModelDoc2 doc = null;
            try { doc = app.GetFirstDocument() as IModelDoc2; }
            catch { doc = null; }

            int guard = 0;

            while (doc != null && guard++ < 500)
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

        #endregion

        #region 公共小工具

        /// <summary>
        /// 组件所属的父装配体文件路径。
        ///
        /// 【为什么可能为空】顶层组件的 GetParent() 返回 null —— 它的父级就是总装本身，
        /// 而总装不是一个"组件"。虚拟子装配也没有路径。这两种情况都要继续往上找，
        /// 全找完还没有，就由调用方退回总装路径。
        /// </summary>
        private static string ParentAssemblyPath(IComponent2 comp)        {
            if (comp == null) return "";

            IComponent2 cur = null;
            try { cur = comp.GetParent() as IComponent2; }
            catch { cur = null; }

            int guard = 0;

            while (cur != null && guard++ < 64)
            {
                string p = "";
                try { p = cur.GetPathName(); }
                catch { p = ""; }

                if (!string.IsNullOrEmpty(p)) return p;

                try { cur = cur.GetParent() as IComponent2; }
                catch { cur = null; }
            }

            return "";
        }

        private static string BuildMessage(FileOrgExternalizeResult r, bool cancelled)
        {
            List<string> parts = new List<string>();

            if (r.CountSaved > 0) parts.Add("虚拟件存成外部文件 " + r.CountSaved + " 个");
            if (r.CountCopied > 0) parts.Add("Toolbox 件复制并改指向 " + r.CountCopied + " 个");
            if (r.CountSkipped > 0) parts.Add("跳过 " + r.CountSkipped + " 个");
            if (r.CountFailed > 0) parts.Add("失败 " + r.CountFailed + " 个");

            string body = parts.Count == 0 ? "没有处理任何文件" : string.Join("，", parts.ToArray());

            if (cancelled) return "已取消：" + body + "。已经处理的文件保留在磁盘上。";
            if (!string.IsNullOrEmpty(r.Message)) return r.Message;      // 重开失败这类硬错误优先
            if (r.CountFailed == 0) return body + "。建议重新点「一键检查总装」看结果。";

            return body + "。失败的条目在明细里写了原因。";
        }

        #endregion
    }
}
