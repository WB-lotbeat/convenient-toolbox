using System;
using System.Collections.Generic;
using System.Text;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>一次「一键检查总装」的结果</summary>
    public class FileOrgScanResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }

        /// <summary>失败原因 / 概述文字</summary>
        public string Message { get; set; }

        /// <summary>当前总装标题（带扩展名，SolidWorks 的原样返回值）</summary>
        public string DocumentTitle { get; set; }

        /// <summary>当前总装完整路径</summary>
        public string DocumentPath { get; set; }

        /// <summary>总装所在目录（= 源目录）</summary>
        public string SourceRoot { get; set; }

        /// <summary>扫描到的全部零部件实例（装配树顺序，来自 PartScanner）</summary>
        public List<PartRecord> Records { get; private set; }

        /// <summary>检查结果（含各检查项的发现）</summary>
        public List<FileCheckIssue> Issues { get; private set; }

        /// <summary>
        /// 这次用的「合法零件类型」清单。
        ///
        /// 【为什么要留在结果里】检查完之后，用户可能就在结果弹窗里补零件类型。
        /// 那个窗口要判断"这个值算不算合法"，必须用**同一次**读到的清单 ——
        /// 当场在别处又 new 一个出来，一旦用户刚改过清单文件，两边结论就会打架。
        /// </summary>
        public WhitelistStore Whitelist { get; set; }

        /// <summary>
        /// 扫描**之前**采到的抑制状态快照（实例路径 → swComponentSuppressionState_e）。
        /// 只有"压缩"检查项还在用它 —— 轻化不查了，但快照照旧采（成本可以忽略，
        /// 也免得以后想查别的状态时又得动扫描流程）。
        /// 留着它是为了「补完类型后重跑检查」时还能用同一份快照 ——
        /// 那时件已经被我们还原过，现场再问一次只会得到"全都正常"。
        /// </summary>
        public Dictionary<string, int> SuppressionSnapshot { get; private set; }

        public FileOrgScanResult()
        {
            Message = "";
            DocumentTitle = "";
            DocumentPath = "";
            SourceRoot = "";
            Records = new List<PartRecord>();
            Issues = new List<FileCheckIssue>();
            SuppressionSnapshot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>按类别数问题条数（界面统计用）</summary>
        public int CountOf(string category)
        {
            int n = 0;
            foreach (FileCheckIssue it in Issues)
            {
                if (it.Category == category) n++;
            }
            return n;
        }

        /// <summary>必须处理（Error）的条数</summary>
        public int ErrorCount
        {
            get
            {
                int n = 0;
                foreach (FileCheckIssue it in Issues)
                {
                    if (it.Severity == FileCheckSeverity.Error) n++;
                }
                return n;
            }
        }

        /// <summary>不同文件数（同一零件被引用多次只算一个文件）</summary>
        public int UniqueFileCount
        {
            get
            {
                HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PartRecord r in Records)
                {
                    if (!string.IsNullOrEmpty(r.FilePath)) set.Add(r.FilePath);
                }
                return set.Count;
            }
        }
    }

    /// <summary>
    /// 「文件整理」的扫描 + 检查。
    ///
    /// 【为什么不自己重写一遍装配体遍历】
    /// PartScanner 里的坑已经用真实项目踩平了（轻化子装配展开失败、补扫去重、
    /// 属性存在但值为空、配置特定的值混进来……），重写一遍等于把这些坑重踩一遍。
    /// 这里只做它不做的事：
    ///   1. 扫描**之前**把组件抑制状态抄一份快照（扫描器会把轻化件还原，之后查不到了）；
    ///   2. 把检查项数组跑一遍，汇总成人能读的问题清单。
    ///
    /// 【扫描必须在 SolidWorks 界面线程上跑】所有 SW COM 调用都是单线程套间的，
    /// 从后台线程碰 IModelDoc2 会直接抛"应用程序调用接口不正确"。
    /// 界面上的"不卡死"靠进度回调里的 Application.DoEvents()，和「配置整理」用的是同一套做法。
    /// </summary>
    public static class FileOrgScanner
    {
        /// <summary>
        /// 扫描当前激活装配体并跑一遍检查。
        /// </summary>
        /// <param name="host">宿主（提供 ISldWorks）</param>
        /// <param name="progress">进度回调：(已扫描数量, 当前名字)</param>
        /// <param name="isCancelled">返回 true 表示用户点了取消</param>
        public static FileOrgScanResult Scan(IToolboxHost host, Action<int, string> progress, Func<bool> isCancelled)
        {
            FileOrgScanResult result = new FileOrgScanResult();

            ISldWorks app = host == null ? null : host.SwApp;
            if (app == null)
            {
                result.Message = "未连接到 SolidWorks。";
                return result;
            }

            IModelDoc2 doc = null;
            try { doc = app.ActiveDoc as IModelDoc2; }
            catch { doc = null; }

            if (doc == null)
            {
                result.Message = "当前没有打开的文档。请先打开一个总装（.SLDASM）。";
                return result;
            }

            // 不能用 doc.GetType() —— 那是 object.GetType()，返回 System.Type。
            // 用接口转换判断文档真实类型，和 PartScanner 的做法一致。
            IAssemblyDoc asm = doc as IAssemblyDoc;
            if (asm == null)
            {
                result.Message = "当前文档不是装配体。文件整理只对装配体生效。";
                return result;
            }

            try
            {
                result.DocumentTitle = doc.GetTitle();
                result.DocumentPath = doc.GetPathName();
                result.SourceRoot = FileCheckUtil.DirOf(result.DocumentPath);
            }
            catch
            {
                result.Message = "读取当前文档信息失败，请先按 Esc 退出 SolidWorks 当前命令后重试。";
                return result;
            }

            if (string.IsNullOrEmpty(result.DocumentPath))
            {
                result.Message = "这个装配体还没有保存过（没有磁盘路径）。" +
                                 "请先「另存为」一个 .SLDASM 文件，再来整理 —— " +
                                 "没有文件就无从复制，也无从判断放在哪里。";
                return result;
            }

            // 每次新检查从空白缓存开始：保留本次检查的复用，同时不让多份历史装配无限累积。
            FileCheckUtil.ResetToolboxCache();

            // ---- 第一步：扫描前的状态快照 ----
            // 顺序不能反：PartScanner 一跑，轻化件就被还原了。
            FileCheckContext ctx = new FileCheckContext();
            ctx.Host = host;
            ctx.TopDoc = doc;
            ctx.SourceRoot = result.SourceRoot;
            ctx.Whitelist = LoadWhitelist();

            SnapshotSuppression(asm, ctx);

            // 把这两样交给结果对象：用户在结果弹窗里补零件类型时，
            // 要照同一份清单判合法性、照同一份快照判轻化，不能当场再采一遍
            result.Whitelist = ctx.Whitelist;
            foreach (KeyValuePair<string, int> kv in ctx.SuppressionSnapshot)
                result.SuppressionSnapshot[kv.Key] = kv.Value;

            // ---- 第二步：扫描（复用「配置整理」的扫描器）----
            ScanResult raw = null;
            try
            {
                raw = PartScanner.Scan(host, PartTypeCatalog.PropertyName, progress, isCancelled);
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 扫描异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);
                result.Message = "扫描装配体时出错：" + ex.Message;
                return result;
            }

            if (raw == null)
            {
                result.Message = "扫描没有返回结果（内部错误），请重试一次。";
                return result;
            }

            result.Cancelled = raw.Cancelled;
            result.Records.AddRange(raw.Records);

            if (!raw.Success)
            {
                result.Message = raw.Message;
                return result;
            }

            ctx.Records = result.Records;

            // ---- 第三步：跑检查项 ----
            // 单个检查项崩了不能拖死整次检查：TryRun 里已经逐个兜住。
            IFileCheck[] checks = FileCheckRegistry.BuildDefault();
            foreach (IFileCheck check in checks)
            {
                TryRun(check, ctx, result.Issues);
            }

            result.Success = true;
            result.Message = BuildMessage(result, raw);

            // 把"这份装配体的文件都放在哪儿"写进日志。
            // 排查"虚拟件/Toolbox 件没被查出来"时，第一步就是要知道零件路径长什么样 ——
            // 只看界面上的条数，永远猜不到用户的库装在了哪个盘。
            LogPathSurvey(result);

            AddinLog.Write("文件整理 · 检查完成：" + result.Records.Count + " 个实例 / " +
                           result.UniqueFileCount + " 个文件，问题 " + result.Issues.Count + " 条（必处理 " +
                           result.ErrorCount + " 条）。");
            if (!string.IsNullOrEmpty(raw.DiagPath))
            {
                AddinLog.Detail("扫描诊断文件（与「配置整理」共用）：" + raw.DiagPath);
            }

            return result;
        }

        /// <summary>
        /// 重跑检查项，**不重新扫描装配体**。
        ///
        /// 【为什么需要它】用户在检查结果弹窗里补完零件类型，理应立刻看到"未填类型"那几条少下去。
        /// 重新 Scan 一遍要重读每个零件的属性表（几百件的装配体要几十秒），
        /// 而这时零部件记录、COM 引用、轻化快照全都还在 —— 变的只是【零件类型】这一个值。
        /// 所以只把检查项重跑一遍就够，几毫秒，结论和重新扫描一致。
        ///
        /// 【没有返回值】就地改 result（清空 Issues 重填），调用方手里的引用照样有效。
        /// </summary>
        public static void Recheck(IToolboxHost host, FileOrgScanResult result)
        {
            if (result == null) return;

            FileCheckContext ctx = new FileCheckContext();
            ctx.Host = host;
            ctx.SourceRoot = result.SourceRoot;
            ctx.Records = result.Records;
            ctx.Whitelist = result.Whitelist;

            try
            {
                ISldWorks app = host == null ? null : host.SwApp;
                if (app != null) ctx.TopDoc = app.ActiveDoc as IModelDoc2;

                // 切走了文档就别拿它当总装用 —— 宁可让个别检查项自己跳过
                if (ctx.TopDoc != null)
                {
                    string nowPath = ctx.TopDoc.GetPathName();
                    if (!string.IsNullOrEmpty(nowPath) && !string.IsNullOrEmpty(result.DocumentPath) &&
                        !string.Equals(nowPath, result.DocumentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.TopDoc = null;
                    }
                }
            }
            catch { ctx.TopDoc = null; }

            foreach (KeyValuePair<string, int> kv in result.SuppressionSnapshot)
                ctx.SuppressionSnapshot[kv.Key] = kv.Value;

            result.Issues.Clear();

            IFileCheck[] checks = FileCheckRegistry.BuildDefault();
            foreach (IFileCheck check in checks)
            {
                TryRun(check, ctx, result.Issues);
            }

            result.Message = BuildMessage(result, null);
        }

        #region 内部实现

        /// <summary>跑一个检查项，异常只记日志不外抛</summary>
        private static void TryRun(IFileCheck check, FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (check == null) return;

            try
            {
                check.Run(ctx, issues);
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(check.Name, ex);
            }
        }

        /// <summary>
        /// 抄一份组件抑制状态。
        ///
        /// 【为什么用 GetComponents(false) 平铺，而不是递归】这里只需要"每个组件的状态"，
        /// 不需要层级关系，也不需要读属性 —— 平铺一次拿到的就是全部组件，
        /// 比递归快得多，而且不会因为某个子装配展开失败而漏。
        /// 键用实例路径，是因为同一个零件被引用多次时状态可能不同（一处轻化、一处压缩）。
        /// </summary>
        private static void SnapshotSuppression(IAssemblyDoc asm, FileCheckContext ctx)
        {
            if (asm == null) return;

            object[] all = null;
            try { all = asm.GetComponents(false) as object[]; }
            catch { all = null; }

            if (all == null || all.Length == 0) return;

            foreach (object o in all)
            {
                IComponent2 comp = o as IComponent2;
                if (comp == null) continue;

                string key = ComponentLocator.PathOf(comp);
                if (string.IsNullOrEmpty(key)) continue;

                try
                {
                    int state = comp.GetSuppression();
                    if (!ctx.SuppressionSnapshot.ContainsKey(key))
                    {
                        ctx.SuppressionSnapshot[key] = state;
                    }
                }
                catch
                {
                    // 单个组件读不到就算了，检查项会退回去问现场
                }
            }
        }

        /// <summary>
        /// 把零部件所在的目录和数量写进日志（前 12 个）。
        ///
        /// 【为什么值得单独写一段】"虚拟件 / Toolbox 件没查出来"这类问题，界面只能显示 0 条，
        /// 而 0 条可能是三种完全不同的事：真没有、模型没加载、判据没命中。
        /// 把目录分布打出来，一眼就能看出用户的 Toolbox 库到底装在哪、有没有非常规路径。
        /// </summary>
        private static void LogPathSurvey(FileOrgScanResult r)
        {
            if (r == null || r.Records == null) return;

            int noPath = 0;
            Dictionary<string, int> dirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();

            foreach (PartRecord rec in r.Records)
            {
                if (string.IsNullOrEmpty(rec.FilePath))
                {
                    noPath++;
                    continue;
                }

                string d = FileCheckUtil.DirOf(rec.FilePath);
                if (d.Length == 0) d = "(根目录)";

                if (!dirs.ContainsKey(d))
                {
                    dirs[d] = 0;
                    order.Add(d);
                }
                dirs[d] = dirs[d] + 1;
            }

            AddinLog.Detail("路径分布：无路径(疑似虚拟件) " + noPath + " 个，文件目录 " + dirs.Count + " 个");

            order.Sort(delegate (string a, string b) { return dirs[b].CompareTo(dirs[a]); });

            int shown = 0;
            foreach (string d in order)
            {
                if (shown++ >= 12) break;
                AddinLog.Detail("    " + dirs[d] + " 个文件 → " + d);
            }
        }

        /// <summary>读合法零件类型清单。读不到就用出厂默认值，不能让检查因此失败</summary>
        private static WhitelistStore LoadWhitelist()
        {
            try
            {
                return new WhitelistStore();
            }
            catch (Exception ex)
            {
                AddinLog.Write("文件整理 · 读取合法零件类型清单失败，本次按默认值判断：" + ex.Message);
                return null;
            }
        }

        /// <summary>把扫描结果和问题条数拼成一句人话</summary>
        private static string BuildMessage(FileOrgScanResult r, ScanResult raw)
        {
            StringBuilder sb = new StringBuilder();

            if (r.Cancelled)
            {
                sb.Append("检查已取消，只查了 " + r.Records.Count + " 个零部件。");
                return sb.ToString();
            }

            sb.Append("检查完成：共 " + r.Records.Count + " 个零部件实例（" + r.UniqueFileCount + " 个文件）。");

            if (r.Issues.Count == 0)
            {
                sb.Append("没有发现需要处理的问题，可以直接生成整理计划。");
                return sb.ToString();
            }

            sb.Append("发现 " + r.Issues.Count + " 条问题");

            if (r.ErrorCount > 0) sb.Append("，其中 " + r.ErrorCount + " 条必须先处理");

            List<string> parts = new List<string>();
            AppendCount(parts, r, "虚拟件");
            AppendCount(parts, r, "压缩");
            AppendCount(parts, r, "文件缺失");
            AppendCount(parts, r, "只读");
            AppendCount(parts, r, "零件类型未填");
            AppendCount(parts, r, "零件类型非法");
            AppendCount(parts, r, "类型填成装配体");
            AppendCount(parts, r, "Toolbox 件");

            if (parts.Count > 0)
            {
                sb.Append("（" + string.Join("、", parts.ToArray()) + "）");
            }

            sb.Append("。");

            if (raw != null && raw.Supplemented > 0)
            {
                sb.Append("另有 " + raw.Supplemented + " 个零部件是靠平铺补扫才找到的（递归下钻没覆盖到）。");
            }

            return sb.ToString();
        }

        private static void AppendCount(List<string> parts, FileOrgScanResult r, string category)
        {
            int n = r.CountOf(category);
            if (n <= 0) return;
            parts.Add(category + " " + n);
        }

        #endregion
    }
}
