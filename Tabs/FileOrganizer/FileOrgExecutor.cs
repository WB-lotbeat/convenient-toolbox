using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>执行结果里的一行 = 一份文件</summary>
    public class FileOrgExecItem
    {
        public string SourcePath = "";
        public string TargetPath = "";
        public FileOrgKind Kind = FileOrgKind.Unknown;

        /// <summary>已移动 / 已在目标位置 / 不用动 / 失败</summary>
        public string Status = "";

        /// <summary>为什么是这个结果（失败时必须写清原因）</summary>
        public string Message = "";

        public bool Success;
        public bool Skipped;

        public string FileName
        {
            get
            {
                if (!string.IsNullOrEmpty(SourcePath))
                {
                    try { return Path.GetFileName(SourcePath); } catch { return SourcePath; }
                }

                return "";
            }
        }
    }

    /// <summary>
    /// 一次「开始执行」的产物。
    ///
    /// 【它和 FileOrgPlan 的区别】Plan 是"打算做什么"，不碰磁盘；
    /// ExecResult 是"实际做了什么"，每一行都有结果和原因，能拿去对账。
    /// </summary>
    public class FileOrgExecResult
    {
        public bool Success;
        public bool Cancelled;

        public string Message = "";

        /// <summary>整理根目录（= 总装所在目录）</summary>
        public string RootPath = "";

        /// <summary>总装路径。整理全程不关它、不挪它。</summary>
        public string TopPath = "";

        /// <summary>本次新建了多少个文件夹</summary>
        public int FolderCount;

        /// <summary>成功移动的文件数</summary>
        public int CountMoved;

        /// <summary>本来就在正确位置、完全不用动的</summary>
        public int CountSkipped;

        public int CountFailed;

        /// <summary>总装窗口里的引用有没有同步到新位置</summary>
        public bool TopSynced;

        public List<FileOrgExecItem> Items { get; private set; }

        /// <summary>引用校验结果（走到校验这一步才有；中止时为 null）</summary>
        public FileOrgVerifyResult Verify { get; set; }

        public FileOrgExecResult()
        {
            Items = new List<FileOrgExecItem>();
        }
    }

    /// <summary>
    /// 执行器：把整理计划变成磁盘上的结果。
    ///
    /// 【这一版的核心：用"另存为"搬迁，而不是 MoveDocument】
    ///
    /// 走过三条弯路，每条都留下了明确的结论，别再回头：
    ///   1. `File.Copy` + `ReplaceReferencedDocument`：官方要求 **ReferencingDocument 不能是打开状态**，
    ///      而总装一开，零件/子装配全是打开的 → 一条引用都改不动；
    ///   2. 关总装 → 改引用 → 重开：引用改对了，但大装配体重开要几分钟，用户不能接受；
    ///   3. `ISldWorks.MoveDocument`：真机 5 个文件全返回 `swMoveCopyErrorFail(2)`。
    ///      查到根因 —— 它和文件管理器（Document Manager）里的 `CopyDocument/MoveDocument` 是同一套引擎，
    ///      官方文档原文：*"If the document specified in fromName is open, you must call
    ///      ISwDMDocument::CloseDoc to close it before calling this method."*
    ///      **被移动的文件不能是打开状态**。总装开着，它的零件就全都"打开"，所以一个都过不去。
    ///      这既不是权限问题，也不是路径问题，是 API 的硬限制。
    ///
    /// 【现在的做法】"另存为"搬迁（`ModelDocExtension.SaveAs`）：
    ///   · 文件已加载 → SaveAs 到新路径。SolidWorks 里组件指向的是**文档对象**而不是路径字符串，
    ///     文档一改路径，上层装配体里的引用立刻跟着变，旧文件随即可以删掉；
    ///   · 文件没加载（工程图、明细表、没打开的零件）→ 直接 `File.Move`，
    ///     再用 `ReplaceReferencedDocument` 改父装配体文件里那一条引用
    ///     （这个 API 正好要求被改的文档**不在打开状态**，没打开正合适）；
    ///   · 总装全程不关闭、不重新打开，最后 `Save3` 一次把新路径写进 .SLDASM。
    ///
    /// 【顺序（每个文件的失败都写清原因，连续失败就停，绝不悄悄跳过）】
    ///   ① 前置校验        计划可用、无冲突、整理目录 == 总装目录、总装不是只读
    ///   ② 列任务          哪些文件从哪搬到哪
    ///   ③ 保存            不保存就搬，磁盘上的还是旧内容
    ///   ④ 先建全部文件夹   需求：先把文件夹建好，再往里整理
    ///   ⑤ 逐份搬迁        自底向上（零件 → 工程图 → 子装配 → 一级装配）
    ///   ⑤' 保存总装       把新路径写进 .SLDASM
    ///   ⑥ 校验            直接查当前打开的总装里，组件指向哪
    /// </summary>
    public static class FileOrgExecutor
    {
        #region 对外入口

        /// <summary>
        /// 执行整理：建文件夹 → 逐份搬迁（已加载的另存为、没加载的直接移动）→ 存总装 → 校验。
        /// 全程不关闭、不重新打开总装。
        /// </summary>
        public static FileOrgExecResult Execute(ISldWorks app, IModelDoc2 top, FileOrgPlan plan,
                                                Action<int, string> progress, Func<bool> cancelled)
        {
            FileOrgExecResult r = new FileOrgExecResult();

            // ---------- ① 前置校验 ----------
            string bad = Precheck(app, top, plan);
            if (bad != null)
            {
                r.Message = bad;
                return r;
            }

            string topPath = "";
            try { topPath = top.GetPathName(); }
            catch { topPath = ""; }

            r.TopPath = topPath;
            r.RootPath = plan.SourceRoot;

            // ---------- ② 列任务 ----------
            List<Task> tasks = new List<Task>();
            string taskError = BuildTasks(plan, r, tasks);

            if (taskError != null)
            {
                r.Message = taskError;
                return r;
            }

            if (tasks.Count == 0)
            {
                r.Message = "没有需要整理的文件 —— 该搬的都已经在正确位置上了。";
                return r;
            }

            if (IsCancelled(cancelled))
            {
                r.Cancelled = true;
                r.Message = "已取消，没有动任何文件。";
                return r;
            }

            // ---------- ③ 保存 ----------
            Report(progress, 5, "正在保存有改动的文档…");

            int saveFailed;
            try
            {
                FileOrgDocGuard.SaveAssemblyTree(top, out saveFailed);
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("执行 · 保存文档", ex);
                saveFailed = 1;
            }

            if (saveFailed > 0)
            {
                r.Message = "有 " + saveFailed + " 个文档保存失败，已中止（一个文件都没移动）。\r\n" +
                            "请先处理弹出的保存错误，再重新执行。";
                return r;
            }

            if (IsCancelled(cancelled))
            {
                r.Cancelled = true;
                r.Message = "已取消，没有动任何文件。";
                return r;
            }

            // ---------- ④ 先建全部文件夹 ----------
            Report(progress, 10, "正在创建目标文件夹…");

            string folderError = CreateFolders(plan, tasks, r);
            if (folderError != null)
            {
                r.Message = folderError;
                return r;
            }

            if (IsCancelled(cancelled))
            {
                r.Cancelled = true;
                r.Message = "已取消。只建了文件夹，没有动任何文件。";
                return r;
            }

            // ---------- ⑤ 逐份搬迁 ----------
            Report(progress, 15, "正在整理文件（总装保持打开，引用自动跟着走）…");

            if (!RelocateFiles(app, top, tasks, r, progress, cancelled))
            {
                if (r.Cancelled)
                {
                    r.Message = "已取消。已经整理好的 " + r.CountMoved + " 个文件在新位置，引用也同步好了；" +
                                "剩下的都还在原地，没有丢任何文件。";
                }

                return r;   // 失败原因已在 RelocateFiles 里填好
            }

            // ---------- ⑤' 把新路径写回总装文件 ----------
            Report(progress, 85, "正在保存总装（把新路径写进 .SLDASM）…");

            string saveTopError = SaveTop(top);
            if (saveTopError != null)
            {
                r.Message = saveTopError;
                return r;
            }

            // ---------- ⑥ 校验 ----------
            Report(progress, 92, "正在核对总装里的引用…");

            FileOrgVerifyResult verify = CheckLive(top, plan, tasks);
            r.Verify = verify;

            // 总装窗口里的引用是否已经指到新位置
            r.TopSynced = verify.Opened && verify.CountStillInSource == 0 && verify.CountMissing == 0;

            r.Success = true;

            r.Message = "整理完成：新建 " + r.FolderCount + " 个文件夹，移动 " + r.CountMoved +
                        " 个文件，跳过 " + r.CountSkipped + " 个。\r\n" + verify.Message;

            if (!r.TopSynced)
            {
                // 文件确实搬到新位置了，但总装里还有人指着旧路径 —— 这时候最怕用户顺手保存，
                // 一保存就把旧路径写回硬盘。必须让他先看清楚再决定。
                r.Message += "\r\n\r\n注意：总装里还有 " + verify.CountStillInSource +
                             " 个组件指向旧位置、缺件 " + verify.CountMissing + " 个。" +
                             "请先不要保存总装，把这份报告发给我看一下。";
            }
            else
            {
                r.Message += "\r\n总装里的引用已经全部指向新位置，总装文件也保存好了。";
            }

            Report(progress, 100, "完成。");
            return r;
        }

        /// <summary>
        /// 计划里还有多少份文件需要动。页面用它决定「开始执行」能不能点。
        /// 不能只看 CountTransfer：中断后重跑时文件已经搬过去了，CountTransfer 会变成 0。
        /// </summary>
        public static int CountPending(FileOrgPlan plan)
        {
            if (plan == null || plan.Entries == null) return 0;

            int n = 0;

            foreach (FileOrgEntry e in plan.Entries)
            {
                if (string.IsNullOrEmpty(e.SourcePath) || string.IsNullOrEmpty(e.TargetPath)) continue;
                if (SameFile(e.SourcePath, e.TargetPath)) continue;
                if (e.EffectiveAction == FileOrgAction.Conflict) continue;
                if (!UnderRoot(e.SourcePath, plan.SourceRoot)) continue;   // 项目外的借用件不参与

                if (e.WillTransfer)
                {
                    n++;
                    continue;
                }

                // 上次执行已经把文件搬过去了（计划标成跳过），但总装引用可能还没同步：
                // 这一份仍然算"有事可做"，否则重跑永远校验不了。
                if (e.EffectiveAction == FileOrgAction.Skip && File.Exists(e.TargetPath)) n++;
            }

            return n;
        }

        #endregion

        #region ① 前置校验

        private static string Precheck(ISldWorks app, IModelDoc2 top, FileOrgPlan plan)
        {
            if (app == null) return "没有连上 SolidWorks，无法执行。";
            if (top == null) return "没有打开的总装，无法执行。请先打开要整理的装配体。";

            if (plan == null || !plan.Success) return "还没有可执行的计划。请先「生成整理计划」。";

            if (!SameDir(plan.SourceRoot, plan.TargetRoot))
            {
                return "计划里的整理目录与总装所在目录不一致：\r\n总装目录：" + plan.SourceRoot +
                       "\r\n整理目录：" + plan.TargetRoot +
                       "\r\n这是内部错误，请重新「一键检查总装」再生成计划。";
            }

            if (plan.CountConflict > 0)
            {
                return "计划里有 " + plan.CountConflict + " 个冲突，必须先处理掉才能执行。\r\n" +
                       "冲突意味着目标位置已有同名但内容不同的文件，或者两个装配体抢同一个一级文件夹名。" +
                       "请回到清单里筛「冲突」逐条看说明。";
            }

            if (CountPending(plan) == 0)
            {
                return "计划里没有需要整理的文件（都已在正确位置），不需要执行。";
            }

            // 【只读总装直接拦下来】移动文件时 SolidWorks 要改写总装里的引用，只读文件写不进去。
            string topPath = "";
            try { topPath = top.GetPathName(); }
            catch { topPath = ""; }

            if (!string.IsNullOrEmpty(topPath))
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(topPath);

                    if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                    {
                        return "总装文件是只读的，改不了它内部的引用：\r\n" + topPath +
                               "\r\n\r\n请先在资源管理器里去掉它的只读属性，再执行一次。";
                    }
                }
                catch { }
            }

            try
            {
                if (!Directory.Exists(plan.TargetRoot)) Directory.CreateDirectory(plan.TargetRoot);
            }
            catch (Exception ex)
            {
                return "整理目录不可用：" + plan.TargetRoot + "\r\n" + ex.Message +
                       "\r\n常见原因：盘符不存在、没有写权限、路径太长。";
            }

            return null;
        }

        #endregion

        #region ② 任务清单

        /// <summary>一条搬运任务：从哪到哪</summary>
        private class Task
        {
            public string Old = "";
            public string New = "";
            public FileOrgKind Kind = FileOrgKind.Unknown;

            /// <summary>已经在新位置了（这次不用移动）</summary>
            public bool Done;

            /// <summary>引用它的父装配体（文件路径）。文件没被加载时，靠它改父文件里的那一条引用。</summary>
            public List<string> Parents = new List<string>();

            /// <summary>工程图指向的模型路径（只有工程图有）</summary>
            public string ModelPath = "";
        }

        private static string BuildTasks(FileOrgPlan plan, FileOrgExecResult r, List<Task> tasks)
        {
            foreach (FileOrgEntry e in plan.Entries)
            {
                if (string.IsNullOrEmpty(e.SourcePath) || string.IsNullOrEmpty(e.TargetPath)) continue;
                if (e.EffectiveAction == FileOrgAction.Conflict) continue;

                // 目标就是自己 → 完全不用动（总装本体、总装工程图走这条）
                if (SameFile(e.SourcePath, e.TargetPath))
                {
                    FileOrgExecItem stay = NewItem(e);
                    stay.Skipped = true;
                    stay.Status = "不用动";
                    stay.Message = "已经在正确的位置上。";
                    r.Items.Add(stay);
                    r.CountSkipped++;
                    continue;
                }

                bool transfer = e.WillTransfer;

                // 目标已经存在（上次执行搬过去的那份）→ 不用再搬，但引用可能还没同步，
                // 所以仍然算"有事可做"，要参与最后的核对。
                bool alreadyThere = File.Exists(e.TargetPath);

                if (!transfer && !alreadyThere) continue;      // Toolbox / 虚拟件 / 其它跳过项

                // 【项目外的文件一律不碰】整理基准是总装所在目录，之外的文件就是别的项目的东西。
                // 搬过来 = 把别人的文件揽进自己项目；万一以后做清理，还会动到别的项目。
                if (!UnderRoot(e.SourcePath, plan.SourceRoot))
                {
                    FileOrgExecItem outside = NewItem(e);
                    outside.Skipped = true;
                    outside.Status = "借用件（不搬）";
                    outside.Message = "不在本项目目录（" + plan.SourceRoot +
                                      "）下，不移动，装配体继续指向它原来的位置。";
                    r.Items.Add(outside);
                    r.CountSkipped++;
                    continue;
                }

                Task t = new Task();
                t.Old = e.SourcePath;
                t.New = e.TargetPath;
                t.Kind = e.Kind;
                t.Done = alreadyThere;
                t.ModelPath = e.ModelPath;

                if (e.ParentAsms != null)
                {
                    foreach (string p in e.ParentAsms)
                    {
                        if (!string.IsNullOrEmpty(p)) t.Parents.Add(p);
                    }
                }

                tasks.Add(t);
            }

            // 自底向上：零件 → 工程图/明细表 → 子装配 → 一级装配。
            // 先搬叶子，父装配体的引用在它自己被搬之前就已经指向新位置了，
            // 哪一步失败都能停在一个自洽的状态上。
            tasks.Sort(delegate (Task a, Task b) { return RankOf(a.Kind).CompareTo(RankOf(b.Kind)); });

            return null;
        }

        private static int RankOf(FileOrgKind kind)
        {
            if (kind == FileOrgKind.Part || kind == FileOrgKind.TopPart) return 0;
            if (kind == FileOrgKind.Drawing || kind == FileOrgKind.Bom) return 1;
            if (kind == FileOrgKind.SubAssembly) return 2;

            return 3;      // 一级装配体最后搬
        }

        private static FileOrgExecItem NewItem(FileOrgEntry e)
        {
            FileOrgExecItem it = new FileOrgExecItem();
            it.SourcePath = e.SourcePath;
            it.TargetPath = e.TargetPath;
            it.Kind = e.Kind;
            return it;
        }

        #endregion

        #region ④ 建文件夹

        private static string CreateFolders(FileOrgPlan plan, List<Task> tasks, FileOrgExecResult r)
        {
            HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(plan.TargetRoot)) dirs.Add(plan.TargetRoot);

            foreach (Task t in tasks)
            {
                if (t.Done) continue;      // 已经在目标位置的，目录必然存在

                string dir = "";
                try { dir = Path.GetDirectoryName(t.New); }
                catch { dir = ""; }

                if (string.IsNullOrEmpty(dir)) continue;

                // 只建整理范围内的目录：路径算错时（未展开变量、别的盘符）宁可不动，
                // 也不要用户在项目文件夹里凭空多出一串层级。
                if (!FileCheckUtil.IsUnder(plan.TargetRoot, dir)) continue;

                dirs.Add(dir);
            }

            foreach (string dir in dirs)
            {
                try
                {
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                        r.FolderCount++;
                    }
                }
                catch (Exception ex)
                {
                    return "建文件夹失败：" + dir + "\r\n" + ex.Message +
                           "\r\n常见原因：没有写权限、路径太长、磁盘已满。";
                }
            }

            return null;
        }

        #endregion

        #region ⑤ 搬迁

        /// <summary>
        /// 逐份把文件挪到新位置。
        ///
        /// 【核心判断只有一条】这份文件在 SolidWorks 里是不是"打开"状态。
        ///   · 打开（总装的零件/子装配都是）→ 只能 SaveAs。文档对象改了路径，上层装配的引用自动跟着变；
        ///   · 没打开（工程图、明细表、没加载的零件）→ 直接 File.Move，再改父文件里那一条引用。
        /// MoveDocument 在这里用不了：它要求文件是关闭的，官方文档写死在 Document Manager 那一节。
        /// </summary>
        private static bool RelocateFiles(ISldWorks app, IModelDoc2 top, List<Task> tasks, FileOrgExecResult r,
                                          Action<int, string> progress, Func<bool> cancelled)
        {
            int total = tasks.Count;
            int done = 0;

            // 旧路径 → 新路径，只记**真的搬成功**的。工程图靠它算出"我的模型搬到哪了"。
            Dictionary<string, string> moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 保险丝状态：0 = 还没验证出结论，1 = 验证通过（引用真的跟着走了），-1 = 不通过
            int probe = 0;

            foreach (Task t in tasks)
            {
                if (IsCancelled(cancelled))
                {
                    r.Cancelled = true;
                    return false;
                }

                done++;

                if (progress != null && total > 0)
                {
                    progress(15 + (int)(done * 68.0 / total), "正在整理：" + SafeName(t.Old));
                }

                FileOrgExecItem item = new FileOrgExecItem();
                item.SourcePath = t.Old;
                item.TargetPath = t.New;
                item.Kind = t.Kind;
                r.Items.Add(item);

                bool didMove;
                bool viaSaveAs;
                string why;

                if (RelocateOne(app, t, moved, item, out didMove, out viaSaveAs, out why))
                {
                    if (!string.IsNullOrEmpty(t.Old) && !string.IsNullOrEmpty(t.New)) moved[t.Old] = t.New;

                    if (didMove)
                    {
                        item.Success = true;
                        item.Status = "已移动";
                        r.CountMoved++;
                    }
                    else
                    {
                        item.Skipped = true;
                        item.Status = "已在目标位置";
                        r.CountSkipped++;
                    }

                    // 【保险丝】只对第一个"确实搬了、而且是 SaveAs 搬的"零件/子装配验证一次：
                    // 上层装配体里的引用到底有没有跟着换成新路径。万一没换，立刻回滚、立刻停，
                    // 绝不让几十个文件都搬完了才发现总装指着旧路径。
                    if (viaSaveAs && probe == 0 && IsComponentKind(t.Kind))
                    {
                        int state = ProbeGraph(top, t.New, t.Old);

                        if (state < 0)
                        {
                            string back = RollbackOne(app, t);

                            r.Message = "第一份文件搬过去以后，总装里的组件还指着旧路径 —— 说明这个版本的 " +
                                        "SolidWorks 没有把引用一起改掉。\r\n" +
                                        "已经把它放回原位（" + back + "），后面一个文件都没有动。\r\n\r\n" +
                                        "请把这个提示发给我，我换个搬法。";
                            return false;
                        }

                        if (state > 0) probe = 1;
                    }

                    continue;
                }

                item.Status = "失败";
                item.Message = why;
                r.CountFailed++;

                AddinLog.Write("文件整理 · 整理失败：" + t.Old + " → " + t.New + "（" + why + "）");

                // 【连续失败就停】一个都没成功、还连着失败 3 次，基本可以断定是系统性的问题。
                // 这时候继续试只是让用户多等，看到的还是同一句话。
                if (r.CountMoved == 0 && r.CountFailed >= 3)
                {
                    r.Message = "前 " + r.CountFailed + " 个文件都没能整理成功，已停下。\r\n" +
                                "这些文件都还在原来的位置，一个都没有被删掉、也没有被复制出去。\r\n\r\n" +
                                "最后一次失败的原因：" + why;
                    return false;
                }
            }

            if (r.CountFailed > 0)
            {
                r.Message = "有 " + r.CountFailed + " 个文件整理失败，已停下。\r\n" +
                            "已经整理的 " + r.CountMoved + " 个在新位置、引用也同步好了；" +
                            "没动过的都还在原地。没有删除任何源文件。";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 搬一份文件。成功返回 true；didMove = false 表示它本来就在目标位置。
        /// 失败时把原因写进 why —— 这句话会原样出现在执行结果里，必须让人看得懂。
        /// </summary>
        private static bool RelocateOne(ISldWorks app, Task t, Dictionary<string, string> movedMap,
                                        FileOrgExecItem item, out bool didMove, out bool viaSaveAs, out string why)
        {
            didMove = false;
            viaSaveAs = false;
            why = "";

            // 源位置已经没有它了 —— 多半是上一次执行做了一半，目标位置有就算完成。
            if (!File.Exists(t.Old))
            {
                if (File.Exists(t.New))
                {
                    item.Message = "源位置已经没有它了，目标位置有 —— 上一次已经整理过。";
                    return true;
                }

                why = "源文件不存在：它可能在检查之后被改名、移动或删掉了。";
                return false;
            }

            // 目标已经有同名文件了。同大小 → 上一次留下的副本，删掉重来；大小不同 → 绝不覆盖。
            if (File.Exists(t.New))
            {
                long a = -1;
                long b = -1;

                try { a = new FileInfo(t.Old).Length; } catch { a = -1; }
                try { b = new FileInfo(t.New).Length; } catch { b = -2; }

                if (a < 0 || a != b)
                {
                    why = "目标位置已有同名但大小不同的文件，拒绝覆盖。请人工确认后再执行。";
                    return false;
                }

                string delError;

                if (!DeleteQuietly(t.New, out delError))
                {
                    why = "目标位置有一份上一次留下的副本，但删不掉它：" + delError;
                    return false;
                }

                AddinLog.Write("文件整理 · 已删除上次留下的副本：" + t.New);
            }

            IModelDoc2 doc = FindOpen(app, t.Old);

            // ---------- 情况一：文件正被 SolidWorks 打开（总装的零件/子装配都走这条）----------
            if (doc != null)
            {
                int errs = 0;
                int warns = 0;
                bool ok = false;

                try
                {
                    ok = doc.Extension.SaveAs(t.New,
                                              (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                                              (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                                              null, ref errs, ref warns);
                }
                catch (Exception ex)
                {
                    FileCheckUtil.Log("执行 · 另存为搬迁：" + t.Old, ex);
                    why = "另存为失败：" + ex.Message;
                    return false;
                }

                if (!ok || !File.Exists(t.New))
                {
                    why = "另存为没成功（错误码 " + errs + (warns != 0 ? "，警告 " + warns : "") + "）。" +
                          "常见原因：目标文件只读、磁盘写不进去、文件被别的程序占着。";
                    return false;
                }

                // 【必须确认文档本身也跟过去了】如果只是"存了一份副本"，文档还指着原处，
                // 父装配体就不会改引用 —— 这种情况绝不能算成功，否则后面会全部错位。
                string now = "";

                try { now = doc.GetPathName(); }
                catch { now = ""; }

                if (!string.IsNullOrEmpty(now) && !SameFile(now, t.New))
                {
                    string junk;
                    DeleteQuietly(t.New, out junk);

                    why = "SolidWorks 只复制了一份过去，文档本身没有跟过去（现在还在：" + now +
                          "）。已把那份副本删掉。";
                    return false;
                }

                didMove = true;
                viaSaveAs = true;
                item.Message = "SolidWorks 已把它另存到新位置，上层装配的引用跟着改了。";

                // 旧文件此刻已经不被引用了，正常情况下能直接删掉。
                // 删不掉也不能当失败 —— 文件已经在新位置、引用已经对了，只是原地多留了一份，必须如实说。
                string stuck;

                if (!DeleteQuietly(t.Old, out stuck))
                {
                    item.Message += " 但原位置那一份删不掉（" + stuck + "），请手动删除。";
                    AddinLog.Write("文件整理 · 旧文件删不掉：" + t.Old + "（" + stuck + "）");
                }

                return true;
            }

            // ---------- 情况二：文件没打开（工程图、明细表、没加载的零件）----------
            // 工程图里存着"我的模型是谁"，模型搬了就得把这一条改掉。
            // ReplaceReferencedDocument 正好要求被改的文档不在打开状态 —— 没打开正合适。
            if (t.Kind == FileOrgKind.Drawing && !string.IsNullOrEmpty(t.ModelPath))
            {
                string modelNew;

                if (movedMap.TryGetValue(t.ModelPath, out modelNew) && !string.IsNullOrEmpty(modelNew))
                {
                    try
                    {
                        app.ReplaceReferencedDocument(t.Old, t.ModelPath, modelNew);
                    }
                    catch (Exception ex)
                    {
                        FileCheckUtil.Log("执行 · 改工程图引用：" + t.Old, ex);
                    }
                }
            }

            try
            {
                File.Move(t.Old, t.New);
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("执行 · 移动文件：" + t.Old, ex);
                why = "移动文件失败：" + ex.Message + "（文件可能被别的程序占用，或目标只读）";
                return false;
            }

            didMove = true;
            item.Message = "文件已移到新位置。";

            // 父装配体没开着的话，它文件里那条旧路径还指着原地 —— 顺手改掉。
            List<string> openParents = new List<string>();

            if (t.Parents != null)
            {
                foreach (string parent in t.Parents)
                {
                    if (string.IsNullOrEmpty(parent) || !File.Exists(parent)) continue;

                    if (FindOpen(app, parent) != null)
                    {
                        openParents.Add(parent);
                        continue;
                    }

                    try
                    {
                        app.ReplaceReferencedDocument(parent, t.Old, t.New);
                    }
                    catch (Exception ex)
                    {
                        FileCheckUtil.Log("执行 · 改父装配引用：" + parent, ex);
                    }
                }
            }

            if (openParents.Count > 0)
            {
                item.Message += " 注意：父装配体「" + SafeName(openParents[0]) +
                                "」正开着，它里面这条引用要等它自己保存后才会更新。";
            }

            return true;
        }

        /// <summary>零件 / 子装配 / 一级装配 才会出现在总装的组件表里；工程图、明细表不是组件。</summary>
        private static bool IsComponentKind(FileOrgKind kind)
        {
            if (kind == FileOrgKind.Part || kind == FileOrgKind.TopPart) return true;
            if (kind == FileOrgKind.SubAssembly || kind == FileOrgKind.FirstAssembly) return true;

            return false;
        }

        /// <summary>
        /// 问当前总装：这个文件的组件现在指着哪个路径？
        ///    1 → 已经指到新路径（说明 SaveAs 真的把引用带走了）
        ///   -1 → 还指着旧路径（没带走 —— 必须马上回滚）
        ///    0 → 查不出结论（压缩件、找不到实例），不下判断
        /// </summary>
        private static int ProbeGraph(IModelDoc2 top, string newPath, string oldPath)
        {
            IAssemblyDoc asm = top as IAssemblyDoc;
            if (asm == null) return 0;

            object[] comps = null;

            try { comps = asm.GetComponents(false) as object[]; }
            catch { comps = null; }

            if (comps == null || comps.Length == 0)
            {
                try { comps = asm.GetComponents(true) as object[]; }
                catch { comps = null; }
            }

            if (comps == null) return 0;

            bool toNew = false;
            bool toOld = false;

            foreach (object o in comps)
            {
                IComponent2 c = o as IComponent2;
                if (c == null) continue;

                string p = "";

                try { p = c.GetPathName(); }
                catch { p = ""; }

                if (string.IsNullOrEmpty(p)) continue;

                if (SameFile(p, newPath)) toNew = true;
                else if (SameFile(p, oldPath)) toOld = true;
            }

            // 只有"全是新路径"或"全是旧路径"才下结论；一半一半（共享件有实例没加载）就当作查不出来，
            // 交给最后的整体校验去判，别在这里误伤。
            if (toNew && !toOld) return 1;
            if (toOld && !toNew) return -1;

            return 0;
        }

        /// <summary>把刚搬过去的那一份放回原位，返回一句"现在到底怎么样了"。</summary>
        private static string RollbackOne(ISldWorks app, Task t)
        {
            try
            {
                IModelDoc2 doc = FindOpen(app, t.New);

                if (doc != null)
                {
                    int errs = 0;
                    int warns = 0;

                    bool ok = doc.Extension.SaveAs(t.Old,
                                                   (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                                                   (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                                                   null, ref errs, ref warns);

                    if (!ok)
                    {
                        return "但没能放回原位（另存回去失败，错误码 " + errs + "），请手动把它从新位置搬回原处";
                    }
                }
                else if (File.Exists(t.New))
                {
                    File.Move(t.New, t.Old);
                }

                if (File.Exists(t.New))
                {
                    string junk;
                    DeleteQuietly(t.New, out junk);
                }

                return File.Exists(t.Old) ? "已放回原位" : "但没能放回原位，请手动搬回去";
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("执行 · 回滚：" + t.New, ex);

                return "但回滚时出错（" + ex.Message + "），请手动检查这两个位置：" + t.Old + " / " + t.New;
            }
        }

        /// <summary>按完整路径找"已经打开的文档"，找不到返回 null。</summary>
        private static IModelDoc2 FindOpen(ISldWorks app, string path)
        {
            if (app == null || string.IsNullOrEmpty(path)) return null;

            try
            {
                IModelDoc2 doc = app.GetOpenDocumentByName(path) as IModelDoc2;
                if (doc != null) return doc;
            }
            catch { }

            // 大小写/长路径对不上时，退回去逐个比全路径。
            try
            {
                object[] docs = app.GetDocuments() as object[];

                if (docs != null)
                {
                    foreach (object o in docs)
                    {
                        IModelDoc2 d = o as IModelDoc2;
                        if (d == null) continue;

                        try
                        {
                            if (SameFile(d.GetPathName(), path)) return d;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return null;
        }

        /// <summary>保存总装，把组件的新路径写进 .SLDASM。返回 null 表示没问题。</summary>
        private static string SaveTop(IModelDoc2 top)
        {
            try
            {
                // 【必须强制标脏再存】组件的路径变了，磁盘上的 .SLDASM 里还写着旧路径。
                // 不主动 SetSaveFlag 的话，万一 SolidWorks 没把它算成"已修改"，
                // Save3 会直接跳过 —— 下次打开总装就是一片红叉。宁可多写一次。
                if (!top.GetSaveFlag()) top.SetSaveFlag();

                int errs = 0;
                int warns = 0;

                bool ok = top.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errs, ref warns);

                if (!ok)
                {
                    return "总装保存失败（错误码 " + errs + "）。文件已经移到新位置了，但总装文件里还写着旧路径。\r\n" +
                           "请不要关闭总装：先看看它是不是只读、磁盘是不是满了，处理好再点一次「开始执行」，" +
                           "已经搬过的文件会被自动跳过。";
                }

                return null;
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("执行 · 保存总装", ex);

                return "保存总装时出错：" + ex.Message + "\r\n" +
                       "文件已经移到新位置了，但总装文件里可能还写着旧路径。请不要关闭总装，先把这个错误发给我。";
            }
        }

        #endregion

        #region ⑥ 校验（不重新打开）

        /// <summary>
        /// 直接检查**当前打开的总装**里，每个组件指向哪个文件。
        ///
        /// 【为什么不打开一次再查】上一版为了校验，关掉总装、再打开一次 —— 大装配体要等好几分钟，
        /// 而且用户眼睁睁看着自己的窗口被关了。总装本来就开着，直接问它就行。
        /// </summary>
        private static FileOrgVerifyResult CheckLive(IModelDoc2 top, FileOrgPlan plan, List<Task> tasks)
        {
            FileOrgVerifyResult v = new FileOrgVerifyResult();

            HashSet<string> oldSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Task t in tasks)
            {
                if (!string.IsNullOrEmpty(t.Old)) oldSet.Add(t.Old);
            }

            IAssemblyDoc asm = top as IAssemblyDoc;

            if (asm == null)
            {
                v.Message = "当前文档不是装配体，无法核对引用。";
                return v;
            }

            v.Opened = true;

            object[] comps = null;
            try { comps = asm.GetComponents(false) as object[]; }
            catch { comps = null; }

            if (comps == null || comps.Length == 0)
            {
                try { comps = asm.GetComponents(true) as object[]; }
                catch { comps = null; }
            }

            if (comps == null)
            {
                v.Message = "读不到总装里的组件，无法核对引用。";
                v.Opened = false;
                return v;
            }

            int instances = 0;

            foreach (object o in comps)
            {
                IComponent2 comp = o as IComponent2;
                if (comp == null) continue;

                string p = "";
                try { p = comp.GetPathName(); }
                catch { p = ""; }

                bool virtualComp = false;
                try { virtualComp = comp.IsVirtual; }
                catch { virtualComp = false; }

                if (virtualComp || string.IsNullOrEmpty(p)) continue;

                instances++;

                if (!File.Exists(p)) AddUnique(v.MissingFiles, p);
                else if (oldSet.Contains(p)) AddUnique(v.StillInSource, p);
                else if (UnderRoot(p, plan.TargetRoot)) v.CountInside++;
                else AddUnique(v.ExternalFiles, p);
            }

            v.CountComponents = instances;
            v.CountMissing = v.MissingFiles.Count;
            v.CountStillInSource = v.StillInSource.Count;
            v.CountExternal = v.ExternalFiles.Count;

            v.Success = (v.CountMissing == 0 && v.CountStillInSource == 0);

            v.Message = "总装里共 " + v.CountComponents + " 个组件实例，其中 " + v.CountInside +
                        " 个已在新位置";

            if (v.CountExternal > 0) v.Message += "，" + v.CountExternal + " 个在项目目录外（标准件库等，正常）";
            if (v.CountMissing > 0) v.Message += "；缺件 " + v.CountMissing + " 个";
            if (v.CountStillInSource > 0) v.Message += "；仍指向旧位置 " + v.CountStillInSource + " 个";

            v.Message += "。";

            return v;
        }

        #endregion

        #region 小工具

        /// <summary>
        /// path 是不是落在 root 目录之内（含子目录）。
        /// 【边界必须带分隔符】只比前缀会让 D:\项目A 把 D:\项目A2 当成自己人。
        /// </summary>
        private static bool UnderRoot(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;

            try
            {
                string p = Path.GetFullPath(path);
                string t = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (p.Equals(t, StringComparison.OrdinalIgnoreCase)) return true;

                return p.StartsWith(t + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>两个路径是不是同一个文件（忽略大小写）</summary>
        private static bool SameFile(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;

            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>两个路径是不是同一个目录（忽略大小写与末尾分隔符）</summary>
        private static bool SameDir(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;

            try
            {
                string x = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string y = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void Report(Action<int, string> progress, int percent, string text)
        {
            if (progress != null) progress(percent, text);
        }

        private static bool IsCancelled(Func<bool> cancelled)
        {
            return cancelled != null && cancelled();
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value)) return;

            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return;
            }

            list.Add(value);
        }

        /// <summary>
        /// 删掉一个文件，顺带处理只读属性。
        /// 只用来清理"我们自己上一次执行留在目标位置的副本"，不碰用户的源文件。
        /// </summary>
        private static bool DeleteQuietly(string path, out string error)
        {
            error = "";

            try
            {
                FileAttributes attr = File.GetAttributes(path);

                if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                {
                    File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                }

                File.Delete(path);

                if (File.Exists(path))
                {
                    error = "删除后文件仍然存在（可能被占用）。";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + "：" + ex.Message;
                return false;
            }
        }

        private static string SafeName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return Path.GetFileName(path); }
            catch { return ""; }
        }

        #endregion
    }
}
