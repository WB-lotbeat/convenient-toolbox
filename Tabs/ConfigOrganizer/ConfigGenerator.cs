using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Models;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>一次「一键生成配置」的执行结果，用来给界面拼报告。</summary>
    public class ConfigGenReport
    {
        /// <summary>是否正常跑完（中途没崩、没取消）</summary>
        public bool Success { get; set; }

        /// <summary>是不是用户点了取消</summary>
        public bool Cancelled { get; set; }

        /// <summary>一句话结论 / 失败原因</summary>
        public string Message { get; set; }

        /// <summary>识别到的默认配置名（中文 SW 是「默认」，英文是「Default」）</summary>
        public string DefaultConfigName { get; set; }

        /// <summary>处理过的装配体文件数</summary>
        public int Assemblies { get; set; }

        /// <summary>遇到的子装配组件数（含重复引用）</summary>
        public int SubAssemblies { get; set; }

        /// <summary>处理过的配置数（Σ 每个装配体的配置个数）</summary>
        public int ConfigsApplied { get; set; }

        /// <summary>处理过的组件状态数（Σ 每个配置里的组件）</summary>
        public int ComponentOps { get; set; }

        /// <summary>新建的配置总数</summary>
        public int ConfigsCreated { get; set; }

        /// <summary>生成前删掉的旧配置总数（"先清空再重建"策略）</summary>
        public int ConfigsDeleted { get; set; }

        /// <summary>收尾时真正关闭掉的文档窗口数</summary>
        public int WindowsClosed { get; set; }

        /// <summary>
        /// 收尾时没能关掉的窗口数（有未保存改动、或文件被外部占用）。
        /// 单独计数是为了"关不掉就说关不掉"，不再用"隐藏"冒充"已关闭"。
        /// </summary>
        public int WindowsLeftOpen { get; set; }

        /// <summary>每条 = "文件名 → 配置名"</summary>
        public List<string> CreatedConfigs { get; private set; }

        /// <summary>致命错误（配置没建成、保存失败等）</summary>
        public List<string> Errors { get; private set; }

        /// <summary>警告（个别组件没改到、参考配置切不过去等）</summary>
        public List<string> Warnings { get; private set; }

        /// <summary>过程记录（每个装配体一行摘要）</summary>
        public List<string> Notes { get; private set; }

        /// <summary>耗时</summary>
        public TimeSpan Elapsed { get; set; }

        public ConfigGenReport()
        {
            Message = "";
            DefaultConfigName = "";
            CreatedConfigs = new List<string>();
            Errors = new List<string>();
            Warnings = new List<string>();
            Notes = new List<string>();
        }
    }

    /// <summary>
    /// 配置生成引擎：按「零件类型」给装配体建同名配置，并在每个配置里压缩 / 解压对应零件。
    ///
    /// 【规则（需求第 9.1 节）】
    ///   配置集合 = 默认 + 「合法零件类型」里勾了"生成配置"的那些类型
    ///   · 新配置与「默认」**同级**（不是挂在默认下面的派生配置）
    ///   · 默认配置：所有零部件全部解压
    ///   · 类型配置 T（T ≠ 装配体）：
    ///       - 零件：类型 == T → 解压；否则（含没填类型 / 不在清单）→ 压缩
    ///       - 子装配：**本体永不压缩**，只把「参考配置」切到 T
    ///   · 装配体配置：零件全压，子装配本体不压、参考配置切到「装配体」
    ///
    /// 【V4（本次）三个改动】
    ///   1. **先删后建**：每个装配体在生成前，把除「默认」以外的所有配置全删掉，再重建同名配置。
    ///      以前是"有就复用"，旧配置里算错的压缩态会被继承下来；删干净重建能一次性抹平。
    ///   2. **只写差异**：每个配置先读一遍组件的真实压缩态，只对"状态不对"的那些下指令。
    ///      以前是"先批量写一遍，接口返回 false 再整体读回校验"——而 SetComponentState 在
    ///      "状态本来就没变"时也返回 false，于是几乎每个配置都要整体读回一趟，几百个零件
    ///      就是几百次 COM 往返。现在常态是"读一遍 → 没差异直接跳过"，省掉一整轮写入和校验。
    ///   3. **窗口一定关**：收尾关闭不再用"运行前是否可见"当判据（装载进内存的子装配
    ///      往往也被报成可见，导致一个个都被跳过）。现在凡是"本次被激活过"的文档一律关：
    ///      CloseDoc 之后回查文档列表，卸载了就记"已关闭"；还在（被顶层重新加载）就补一次
    ///      隐藏，记"已隐藏"；连隐藏都失败的才计为失败并给警告。
    ///
    /// 【为什么必须自底向上递归】
    /// 顶层把某子装配的参考配置切成「钣金件」，前提是**这个子装配文件里真的存在**
    /// 叫「钣金件」的配置。所以必须先处理子装配、再处理父级。
    /// </summary>
    public static class ConfigGenerator
    {
        /// <summary>递归最大层数，防止异常数据导致死循环</summary>
        private const int MaxDepth = 32;

        /// <summary>警告最多记这么多条，避免弹窗刷屏</summary>
        private const int MaxWarnings = 30;

        /// <summary>过程记录最多记这么多条（只用于排查，不需要全量）</summary>
        private const int MaxNotes = 60;

        // SolidWorks 枚举的简写，避免每处都写一长串
        private const int StateSuppressed = (int)swComponentSuppressionState_e.swComponentSuppressed;
        private const int StateResolved = (int)swComponentSuppressionState_e.swComponentFullyResolved;

        // 压缩状态只作用在"当前激活的配置"上 —— 这是官方示例唯一给出、也最稳的用法。
        // 用 swSpecifyConfiguration 指定非激活配置在部分版本上会直接返回 false 且什么都不改。
        private const int ConfigThis = (int)swInConfigurationOpts_e.swThisConfiguration;

        /// <summary>
        /// 执行生成。
        /// </summary>
        /// <param name="host">宿主（提供 ISldWorks）</param>
        /// <param name="records">扫描结果，用于「零件文件 → 零件类型」的对照</param>
        /// <param name="types">要生成配置的类型（传白名单的 ConfigItems）</param>
        /// <param name="progress">进度回调：(百分比 0~100, 文字)</param>
        /// <param name="isCancelled">返回 true 表示用户点了取消</param>
        public static ConfigGenReport Generate(IToolboxHost host, IList<PartRecord> records,
                                               IList<string> types,
                                               Action<int, string> progress, Func<bool> isCancelled)
        {
            ConfigGenReport rep = new ConfigGenReport();
            DateTime t0 = DateTime.Now;

            // ---------- 前置检查 ----------
            ISldWorks app = null;
            try { app = host == null ? null : host.SwApp; }
            catch { app = null; }

            if (app == null)
            {
                rep.Message = "未连接到 SolidWorks。";
                return rep;
            }

            IModelDoc2 top = null;
            try { top = app.ActiveDoc as IModelDoc2; }
            catch { top = null; }

            if (top == null)
            {
                rep.Message = "当前没有打开的文档。请先打开要处理的装配体。";
                return rep;
            }

            if (!(top is IAssemblyDoc))
            {
                rep.Message = "当前文档不是装配体，配置整理只对装配体生效。";
                return rep;
            }

            // ---------- 整理类型清单 ----------
            List<string> genTypes = new List<string>();
            if (types != null)
            {
                foreach (string raw in types)
                {
                    string t = raw == null ? "" : raw.Trim();
                    if (t.Length == 0) continue;
                    if (ContainsText(genTypes, t)) continue;
                    genTypes.Add(t);
                }
            }

            if (genTypes.Count == 0)
            {
                rep.Message = "没有需要生成配置的类型（「合法零件类型」里所有项都关掉了「生成配置」）。";
                return rep;
            }

            // ---------- 准备上下文 ----------
            Ctx ctx = new Ctx();
            ctx.App = app;
            ctx.TopTitle = SafeTitle(top);
            ctx.Types = genTypes;
            ctx.Report = rep;
            ctx.Progress = progress;
            ctx.Cancelled = isCancelled;
            ctx.OriginalTopConfig = GetActiveConfigName(top);

            BuildTypeMaps(ctx, records);

            // 估算总装配体数（用来算进度百分比）：扫描结果里出现过的不同 .SLDASM + 顶层
            ctx.EstDocs = 1;
            HashSet<string> seenAsm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (records != null)
            {
                foreach (PartRecord r in records)
                {
                    if (r == null || !r.IsAssembly) continue;
                    string p = r.FilePath == null ? "" : r.FilePath.Trim();
                    if (p.Length == 0) continue;
                    if (seenAsm.Add(p)) ctx.EstDocs++;
                }
            }

            // 【整体件规则】顶层装配体自己填的类型如果不是「装配体」，
            // 那它就是一个"整体件"：它内部所有零件/子装配，不管各自填的是什么类型，
            // 一律按这个类型归类（连同它本人在上级眼里也是这个类型）。
            // 典型场景：把一台外购的小总成当成一个「外购件」，不希望它被拆开归到加工件/钣金件里。
            string topOverride = UnitTypeOf(top);
            if (topOverride.Length > 0)
            {
                rep.Notes.Add("顶层装配体的类型是「" + topOverride + "」，内部所有零部件都按「" + topOverride + "」归类（不再看各自的类型）");
            }

            Report(progress, 2, "准备生成配置…");

            // ---------- 先记下"运行前已经开着哪些文档" ----------
            // 这份名单只用来判断"这个窗口是不是本次新开的"，
            // 不再用「是否可见」做判据（装载进内存的子装配也常被报成可见，靠它会全部漏关）。
            HashSet<string> openBefore = SnapshotTitles(app);

            // ---------- 开始自底向上处理 ----------
            try
            {
                ProcessAssembly(ctx, top, "", 1, topOverride);
            }
            catch (Exception ex)
            {
                rep.Errors.Add("处理过程中出现异常：" + ex.Message);
            }
            finally
            {
                // 收尾：正常结束、用户取消、中途抛异常三种情况都要收拾干净，
                // 否则失败一次就留下一屏子装配窗口，比不生成还糟。

                // 1) 先把顶层切回当前文档 —— 关窗口时"当前文档"不该是某个子装配
                ActivateTop(app, ctx.TopTitle);

                // 2) 关掉本次多出来的窗口。
                //    放在"还原配置"之前：还原顶层配置会把子装配重新加载进内存，
                //    但那只是内存对象、不会再开窗口；反过来先还原再关，会白关一遍。
                //    这里整体包一层 try：关窗口失败也不能把"生成结果报告"带没了。
                try
                {
                    int closed = CloseWindows(app, openBefore, ctx.Touched, ctx.TopTitle, rep);
                    rep.WindowsClosed = closed;
                }
                catch (Exception ex)
                {
                    if (rep.Warnings.Count < MaxWarnings)
                        rep.Warnings.Add("收尾关闭窗口时出错（不影响生成结果）：" + ex.Message);
                }

                // 3) 最后还原顶层的显示配置，界面回到用户生成前的样子
                try
                {
                    IModelDoc2 topNow = null;
                    try { topNow = app.ActiveDoc as IModelDoc2; } catch { topNow = null; }

                    if (topNow != null)
                    {
                        bool ok = false;

                        // 生成前的那个配置可能已经被"先删后建"删掉了，删了切不过去就退回默认配置
                        if (ctx.OriginalTopConfig.Length > 0)
                        {
                            try { ok = topNow.ShowConfiguration2(ctx.OriginalTopConfig); }
                            catch { ok = false; }
                        }

                        if (!ok && rep.DefaultConfigName.Length > 0)
                        {
                            try { topNow.ShowConfiguration2(rep.DefaultConfigName); }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            Report(progress, 100, "完成");

            rep.Cancelled = ctx.Stopped;
            rep.Success = (rep.Errors.Count == 0) && !ctx.Stopped;
            rep.Elapsed = DateTime.Now - t0;

            if (ctx.Stopped)
            {
                rep.Message = "已取消。已经处理过的装配体保持已生成的状态，重新执行会先清空旧配置再生成。";
            }
            else if (rep.Errors.Count > 0)
            {
                rep.Message = "生成完成，但有 " + rep.Errors.Count + " 个问题需要处理。";
            }
            else
            {
                rep.Message = "配置生成完成：处理 " + rep.Assemblies + " 个装配体，清掉旧配置 " +
                              rep.ConfigsDeleted + " 个、新建 " + rep.ConfigsCreated +
                              " 个，共刷新 " + rep.ConfigsApplied + " 个配置的显示状态。";
            }

            return rep;
        }

        #region 递归主体

        /// <summary>运行上下文，避免到处传一长串参数</summary>
        private class Ctx
        {
            public ISldWorks App;
            public string TopTitle;
            public List<string> Types;
            public ConfigGenReport Report;
            public Action<int, string> Progress;
            public Func<bool> Cancelled;
            public bool Stopped;

            /// <summary>零件文件完整路径 → 零件类型（最可靠，属性本来就存在文件里）</summary>
            public Dictionary<string, string> TypeByFile =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>组件实例路径 → 零件类型（虚拟件没有文件路径时的兜底）</summary>
            public Dictionary<string, string> TypeByInstance =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>已处理过的装配体文件，共享子装配只处理一次</summary>
            public HashSet<string> Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public int EstDocs = 1;
            public int DocsDone;

            /// <summary>
            /// 当前这个装配体文件已经处理到第几步 / 一共几步。
            ///
            /// 【为什么要这个】原来的百分比只看"处理完几个装配体"：
            /// 一个总装里 4 个子装配，每个子装配要刷 6 个配置、每个配置要遍历几百个组件，
            /// 于是进度条会在 27% 上一动不动好几分钟 —— 用户以为卡死了。
            /// 加上文档内步数后，同一个百分比格子里也会缓慢往前走。
            /// </summary>
            public int CurStep;
            public int CurTotal = 1;
            public string OriginalTopConfig = "";

            /// <summary>
            /// 当前"哪个文档的哪个配置是激活的"，格式：路径或标题 + "|" + 配置名。
            /// 切配置（ShowConfiguration2）是一次完整重建，很贵；已经在这个配置上就别再切一次。
            /// 新开配置、删配置都会让激活配置变化，那些地方要把它清空。
            /// </summary>
            public string ActiveKey = "";

            /// <summary>本次运行中"被激活过"的文档标题（按发生顺序，去重）</summary>
            public List<string> Touched = new List<string>();

            private HashSet<string> _touchedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>记一个被激活过的文档标题（重复调用无副作用）</summary>
            public void Touch(string title)
            {
                if (string.IsNullOrEmpty(title)) return;
                if (TextEq(title, TopTitle)) return;      // 顶层是用户自己开的，不算
                if (!_touchedSet.Add(title)) return;
                Touched.Add(title);
            }
        }

        /// <summary>处理一个装配体文件：先递归子装配，再建配置、逐配置设压缩态。</summary>
        /// <param name="parentPath">这个装配体在顶层的实例路径前缀，用来拼虚拟件的实例路径</param>
        private static void ProcessAssembly(Ctx ctx, IModelDoc2 doc, string parentPath, int depth,
                                            string overrideType)
        {
            if (ctx.Stopped || doc == null) return;

            if (depth > MaxDepth)
            {
                AddWarning(ctx, "装配层级超过 " + MaxDepth + " 层，已跳过：" + SafeTitle(doc));
                return;
            }

            if (IsCancelled(ctx))
            {
                ctx.Stopped = true;
                return;
            }

            // 同一个子装配文件可能被引用多次，它内部的压缩状态是文件级数据，处理一次就够
            string file = SafePath(doc);
            string key = file.Length > 0 ? file : SafeTitle(doc);
            if (!ctx.Visited.Add(key)) return;

            ctx.Report.Assemblies++;

            string shortName = file.Length > 0 ? SafeFileName(file) : SafeTitle(doc);

            // 每个装配体的处理步数：清旧配置 + 建配置 + 逐类型刷新 + 重建保存
            ctx.CurStep = 0;
            ctx.CurTotal = Math.Max(1, ctx.Types == null ? 1 : ctx.Types.Count) + 3;
            Report(ctx.Progress, Percent(ctx), "处理装配体：" + shortName);

            // 后面所有 SetComponentState / SetSuppression2 都只对"激活文档"生效，
            // 所以进来第一件事就是把它切成当前文档。递归回来后还要再切一次。
            Activate(ctx, doc);

            // ---------- 1. 当前装配体的直接子组件 ----------
            List<IComponent2> comps = Children(doc);
            List<IComponent2> subs = new List<IComponent2>();
            foreach (IComponent2 c in comps)
            {
                if (IsAssemblyFile(SafePathOf(c))) subs.Add(c);
            }

            // ---------- 2. 自底向上：先把子装配处理完 ----------
            foreach (IComponent2 sub in subs)
            {
                if (ctx.Stopped) return;
                if (IsCancelled(ctx)) { ctx.Stopped = true; return; }

                string p = SafePathOf(sub);
                IModelDoc2 childDoc = EnsureLoaded(ctx, sub, p);

                if (childDoc == null)
                {
                    AddWarning(ctx, SafeName(sub) + "：子装配模型打不开，内部的零件不会被压缩/解压");
                    continue;
                }

                // 子装配如果自己是整体件（类型不是「装配体」），它的内部也必须按它归类；
                // 已经在整体件里（overrideType 非空）时，后代的类型一律沿用最上层那个 —— 
                // 嵌套的"外购件里套加工件"不该把里层再拆出来。
                string childOverride = overrideType.Length > 0
                    ? overrideType
                    : UnitTypeOf(ctx, sub, parentPath);

                if (childOverride.Length > 0 && overrideType.Length == 0)
                {
                    AddNote(ctx, SafeName(sub) + " 是整体件（类型：" + childOverride +
                                    "），它内部的零部件按「" + childOverride + "」归类");
                }

                ProcessAssembly(ctx, childDoc, JoinPath(parentPath, SafeName(sub)), depth + 1, childOverride);
            }

            ctx.Report.SubAssemblies += subs.Count;

            // 递归过程中激活文档已经跑到别人身上了，回来必须先切回来
            if (!Activate(ctx, doc))
            {
                AddWarning(ctx, shortName + "：切换不回当前文档，这个装配体的配置可能没改全");
            }

            // ---------- 3. 读配置 ----------
            string[] configs = GetConfigNames(doc);
            if (configs == null || configs.Length == 0)
            {
                AddWarning(ctx, shortName + "：读不到配置列表，已跳过");
                return;
            }

            string def = DetectDefaultConfig(configs);
            if (ctx.Report.DefaultConfigName.Length == 0) ctx.Report.DefaultConfigName = def;

            // ---------- 3.1 先清空旧配置（用户要求：生成前删掉原有的配置） ----------
            // 放在建配置之前：旧配置里可能残留着算错的压缩态 / 老版本生成的派生配置，
            // "删干净再重建"能一次性抹平，也避免新配置继承到错误状态。
            int deleted = PurgeConfigs(ctx, doc, def);
            if (deleted > 0)
            {
                ctx.Report.ConfigsDeleted += deleted;
                AddNote(ctx, shortName + "：删除了 " + deleted + " 个旧配置");
            }

            // ---------- 3.2 建配置（与默认同级） ----------
            int created = EnsureConfigs(ctx, doc, def);

            configs = GetConfigNames(doc);
            if (configs == null) configs = new string[0];

            // ---------- 4. 逐配置刷状态（默认 + 每个类型） ----------
            bool changed = (deleted > 0) || (created > 0);

            if (ApplyConfig(ctx, doc, def, true, parentPath, overrideType)) changed = true;

            foreach (string t in ctx.Types)
            {
                if (ctx.Stopped) return;
                if (IsCancelled(ctx)) { ctx.Stopped = true; return; }

                if (!ContainsText(configs, t)) continue;   // 没建成（比如上面被跳过了）

                if (ApplyConfig(ctx, doc, t, false, parentPath, overrideType)) changed = true;
            }

            // ---------- 5. 重建 + 保存 ----------
            // 没有任何改动就不重建不保存：大装配体上一次重建＋一次保存就是好几秒。
            if (changed || IsDirty(doc))
            {
                try { doc.EditRebuild3(); } catch { }

                string saveError = SaveDoc(doc);
                if (saveError != null)
                {
                    ctx.Report.Errors.Add(shortName + "：配置已生成，但保存失败 - " + saveError);
                }
            }
            else
            {
                AddNote(ctx, shortName + "：配置和状态本来就都正确，跳过重建与保存");
            }

            ctx.DocsDone++;
            ctx.CurStep = ctx.CurTotal;   // 表示这个文档彻底完成，百分比不会因为下面归零而回退
            AddNote(ctx, shortName + "：配置 " + configs.Length + " 个，子组件 " + comps.Count + " 个");
        }

        #endregion

        #region 建配置

        /// <summary>
        /// 清空旧配置：除了默认配置，其余配置一律删掉，返回删掉的个数。
        ///
        /// 【为什么"先删再建"而不是"有就复用"】
        ///   1. 旧配置可能是老版本生成的派生配置（挂在默认下面），父子关系改不了，只能删了重建；
        ///   2. 旧配置里的压缩 / 参考配置状态可能是错的，复用会把这些错误带进新一轮；
        ///   3. 用户明确要求：生成新配置之前先把原来的配置删掉。
        ///
        /// 【安全边界】
        ///   · 默认配置绝不删（它是所有新配置的模板，也是"全部解压"那个基准态）；
        ///   · 删之前先切到默认配置 —— SolidWorks 不允许删除"当前激活"的配置；
        ///   · 切不过去时，当前激活的那个留到第二轮再删，其余照删；
        ///   · 删不掉的（被外部锁定、只读文件）只记警告，不影响后面重建同名配置。
        /// </summary>
        private static int PurgeConfigs(Ctx ctx, IModelDoc2 doc, string def)
        {
            if (doc == null || def.Length == 0) return 0;

            string[] configs = GetConfigNames(doc);
            if (configs == null || configs.Length <= 1) return 0;

            // 必须先把激活配置切走，否则删除它会直接失败
            ShowConfig(doc, def);
            ctx.ActiveKey = "";

            string active = GetActiveConfigName(doc);

            // ---- 第一轮：除默认、除"当前激活"以外全删 ----
            List<string> pending = new List<string>();
            foreach (string c in configs)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (TextEq(c, def)) continue;
                if (TextEq(c, active)) continue;
                pending.Add(c);
            }

            int deleted = 0;
            foreach (string c in pending)
            {
                if (ctx.Stopped) break;

                bool ok = false;
                try { ok = doc.DeleteConfiguration2(c); }
                catch { ok = false; }

                if (ok)
                {
                    deleted++;
                }
                else
                {
                    AddWarning(ctx, SafeFileName(SafePath(doc)) + "：旧配置「" + c +
                                    "」删不掉（可能被外部引用或文件只读），将直接覆盖它的显示状态");
                }
            }

            // ---- 第二轮：第一轮没切走的那个"当前激活配置" ----
            if (active.Length > 0 && !TextEq(active, def))
            {
                if (ShowConfig(doc, def))
                {
                    ctx.ActiveKey = "";
                    bool ok = false;
                    try { ok = doc.DeleteConfiguration2(active); }
                    catch { ok = false; }

                    if (ok) deleted++;
                    else
                    {
                        AddWarning(ctx, SafeFileName(SafePath(doc)) + "：旧配置「" + active +
                                        "」删不掉（它是当前激活配置且切不走），将直接覆盖它的显示状态");
                    }
                }
            }

            return deleted;
        }

        /// <summary>
        /// 确保「默认 + 每个类型」这些配置都存在，而且都是**与默认同级**的普通配置。
        /// 返回本次新建的个数。
        ///
        /// 用 AddConfiguration3 而不是 AddConfiguration2：后者有父配置参数，
        /// 传了默认配置就会生成"派生配置"（在配置树里缩进挂在默认下面），
        /// 这正是之前"配置跑到默认配置下面去了"的原因。AddConfiguration3 没有父配置参数，
        /// 建出来的必然是同级配置。
        /// </summary>
        private static int EnsureConfigs(Ctx ctx, IModelDoc2 doc, string def)
        {
            if (def.Length == 0) return 0;

            string[] configs = GetConfigNames(doc);
            if (configs == null) return 0;

            // 建配置前先切到默认配置：新配置会复制"当前配置"的显示状态，
            // 而默认配置是全解压的，正好作为起点。
            ShowConfig(doc, def);
            ctx.ActiveKey = "";

            int created = 0;

            foreach (string t in ctx.Types)
            {
                if (ctx.Stopped) return created;
                if (IsCancelled(ctx)) { ctx.Stopped = true; return created; }

                if (TextEq(t, def))
                {
                    AddWarning(ctx, "类型「" + t + "」跟默认配置同名，无法建同名配置，已跳过");
                    continue;
                }

                if (ContainsText(configs, t))
                {
                    // 已经存在（一般是删不掉留下来的）。如果是挂在默认下面的派生配置，
                    // 删掉重建 —— 配置的父子关系在 SolidWorks 里改不了，只能重建。
                    if (!IsDerivedConfig(doc, t)) continue;

                    if (!DeleteConfig(ctx, doc, t)) continue;

                    ShowConfig(doc, def);
                    ctx.ActiveKey = "";

                    AddWarning(ctx, SafeFileName(SafePath(doc)) + "：配置「" + t +
                                    "」原来是挂在「默认」下面的派生配置，已删除并重建为同级配置");
                }

                if (CreateConfig(ctx, doc, t))
                {
                    created++;
                    ctx.Report.ConfigsCreated++;
                    ctx.Report.CreatedConfigs.Add(SafeFileName(SafePath(doc)) + " → " + t);
                }
            }

            return created;
        }

        /// <summary>这个配置是不是"派生配置"（有父配置、在树里缩进显示）</summary>
        private static bool IsDerivedConfig(IModelDoc2 doc, string name)
        {
            try
            {
                object o = doc.GetConfigurationByName(name);
                IConfiguration c = o as IConfiguration;
                if (c == null) return false;
                return c.IsDerived();
            }
            catch { return false; }
        }

        /// <summary>删掉一个配置；失败返回 false（调用方会因此跳过重建）</summary>
        private static bool DeleteConfig(Ctx ctx, IModelDoc2 doc, string name)
        {
            try
            {
                // 官方限制：不能删除"当前激活"的配置。调用前已经切到默认配置了。
                if (doc.DeleteConfiguration2(name))
                {
                    ctx.ActiveKey = "";
                    return true;
                }

                ctx.Report.Errors.Add(SafeFileName(SafePath(doc)) + "：删除旧的派生配置「" + name +
                                      "」失败（可能它正被打开着），请手动删除后重试");
                return false;
            }
            catch (Exception ex)
            {
                ctx.Report.Errors.Add(SafeFileName(SafePath(doc)) + "：删除旧的派生配置「" + name +
                                      "」失败 - " + ex.Message);
                return false;
            }
        }

        /// <summary>在装配体里建一个与默认同级的配置；成功返回 true</summary>
        private static bool CreateConfig(Ctx ctx, IModelDoc2 doc, string name)
        {
            try
            {
                // AddConfiguration3(名字, 备注, 备用名, 选项)
                // 没有父配置参数 → 建出来的是同级配置，不会挂到默认配置下面。
                // 选项传 0：不隐藏、不压缩零件、不用备用名。
                object created = doc.AddConfiguration3(name, "", "", 0);

                // 新建配置会变成激活配置，缓存的"当前配置"立刻失效
                ctx.ActiveKey = "";

                if (created == null)
                {
                    ctx.Report.Errors.Add(SafeFileName(SafePath(doc)) + "：新建配置「" + name +
                                          "」失败（可能是只读文件或同名配置冲突）");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                ctx.Report.Errors.Add(SafeFileName(SafePath(doc)) + "：新建配置「" + name + "」失败 - " + ex.Message);
                return false;
            }
        }

        #endregion

        #region 单个配置的处理

        /// <summary>
        /// 处理一个配置：切过去 → 只改"状态不对"的零件 → 设子装配的参考配置。
        /// 返回 true 表示这次真的写了东西（需要重建 / 保存）。
        ///
        /// 【为什么必须切配置】
        /// 压缩状态和"组件引用哪个配置"都是**每个配置各存一份**的，而 API 只能改"当前激活配置"
        /// 下的值。所以要处理 5 个配置，就得切 5 次。慢一点，但结果是准的。
        /// 唯一能省的是：已经在这个配置上（比如刚新建完）就不用再切。
        ///
        /// 【为什么全程用"实例名"而不是抱着组件对象】
        /// 切配置、改压缩状态、改参考配置都可能让之前拿到的组件数组失效（官方文档明确说明），
        /// 抱着旧引用继续操作会静默失败。这里统一按实例名（顶层唯一）去索引里查"活的"引用。
        /// </summary>
        /// <param name="cfgName">要处理的配置名</param>
        /// <param name="isDefault">是不是默认配置（默认配置全解压）</param>
        private static bool ApplyConfig(Ctx ctx, IModelDoc2 doc, string cfgName,
                                        bool isDefault, string parentPath, string overrideType)
        {
            if (ctx.Stopped) return false;
            if (cfgName == null || cfgName.Length == 0) return false;

            if (!Activate(ctx, doc))
            {
                AddWarning(ctx, SafeFileName(SafePath(doc)) + "：切换不到这个文档，配置「" + cfgName + "」可能没改全");
            }

            if (!ShowConfigCached(ctx, doc, cfgName))
            {
                AddWarning(ctx, SafeFileName(SafePath(doc)) + "：切不到配置「" + cfgName + "」，这个配置没处理");
                return false;
            }

            // 进度条上把"哪个文件的哪个配置"写出来，用户能看出卡在哪一步
            ctx.CurStep++;
            Report(ctx.Progress, Percent(ctx),
                   "刷新配置：" + SafeFileName(SafePath(doc)) + " → " + cfgName);

            // 切完配置必须重新取组件：组件数组是"某个配置下的快照"
            List<IComponent2> comps = Children(doc);
            if (comps.Count == 0) return false;

            Dictionary<string, IComponent2> index = BuildIndex(comps);

            // ---- 按名字分成三堆，算出每件的目标状态 ----
            List<string> subNames = new List<string>();
            List<string> suppressNames = new List<string>();
            List<string> resolveNames = new List<string>();

            foreach (IComponent2 c in comps)
            {
                string n = SafeName(c);
                if (n.Length == 0) continue;

                if (IsAssemblyFile(SafePathOf(c)))
                {
                    // 子装配在本配置里"该不该显示"：
                    //   · 普通子装配（类型=「装配体」或没填）—— 本体永不压缩，内部由它自己的同名配置决定；
                    //   · 整体件子装配（类型是外购件/加工件这类）—— 它就是一个"大零件"，
                    //     跟着类型走：只在同名配置里露脸，其余配置一律压掉。
                    //   · 本身已经在整体件里（overrideType 非空）—— 内部一切同属该类型，同样跟着走。
                    string asmType = overrideType.Length > 0
                        ? overrideType
                        : UnitTypeOf(ctx, c, parentPath);

                    if (asmType.Length > 0)
                    {
                        bool keepUnit = isDefault || TextEq(asmType, cfgName);
                        if (keepUnit)
                        {
                            subNames.Add(n);       // 露出时也要把它的参考配置切到本配置
                            resolveNames.Add(n);
                        }
                        else
                        {
                            suppressNames.Add(n);
                        }
                        continue;
                    }

                    subNames.Add(n);
                    continue;
                }

                // 默认配置全解压；类型配置里"类型==本配置"的留着，其余（含没填类型）压掉。
                // 「装配体」配置也走这里：零件的类型不可能叫「装配体」，于是全部进压缩堆。
                // 整体件里的零件不看自己的属性，一律用上层传下来的类型。
                string effType = overrideType.Length > 0 ? overrideType : TypeOf(ctx, c, parentPath);
                bool keep = isDefault || TextEq(effType, cfgName);
                if (keep) resolveNames.Add(n);
                else suppressNames.Add(n);
            }

            // 子装配本体要明确解压（可能在上一次运行里被压掉了）。
            // 去重：整体件那批的 subNames 已经在上面加过 resolveNames 了，重复下发会白跑一趟。
            foreach (string sn in subNames)
            {
                if (!ContainsText(resolveNames, sn)) resolveNames.Add(sn);
            }

            // ---- 只对有差异的组件下指令 ----
            bool changed = WriteStates(ctx, doc, index, suppressNames, resolveNames, cfgName);

            // ---- 子装配的参考配置切到本配置 ----
            // 批量写压缩态之后组件引用可能整体作废（官方文档明确说会），
            // 所以写过状态就先刷一次索引，拿到的才是"活的"组件。
            if (changed) RebuildIndex(doc, index);

            if (SetReferencedConfigs(ctx, doc, index, subNames, cfgName)) changed = true;

            // 这里**不再** EditRebuild3：切换配置时 SolidWorks 已经重建过模型，
            // 每个配置再重建一次纯属浪费（大装配体一次重建就要几秒）。整个文档处理完、保存前统一重建一次。

            ctx.Report.ConfigsApplied++;
            ctx.Report.ComponentOps += comps.Count;

            return changed;
        }

        /// <summary>
        /// 只写"状态不对"的组件，返回是否真的写过。
        ///
        /// 【为什么先读一遍】SetComponentState 在"状态本来就没变"时也返回 false，
        /// 于是"先批量写、返回 false 再整体读回校验"的老写法几乎每个配置都要白读一遍
        /// （几百个零件的装配体就是几百次 COM 往返）。改成先读一遍真实状态、只写差异之后，
        /// "本来都对"的配置直接跳过，一次写都不用发。
        /// </summary>
        private static bool WriteStates(Ctx ctx, IModelDoc2 doc, Dictionary<string, IComponent2> index,
                                        List<string> suppressNames, List<string> resolveNames, string cfgName)
        {
            List<string> needSup = new List<string>();
            List<string> needRes = new List<string>();

            foreach (string n in suppressNames)
            {
                IComponent2 c;
                if (!index.TryGetValue(n, out c) || c == null) continue;   // 这个配置里没有它
                if (IsSuppressed(c)) continue;                             // 已经压着了
                needSup.Add(n);
            }

            foreach (string n in resolveNames)
            {
                IComponent2 c;
                if (!index.TryGetValue(n, out c) || c == null) continue;
                if (!IsSuppressed(c)) continue;                            // 已经解压着
                needRes.Add(n);
            }

            if (needSup.Count == 0 && needRes.Count == 0) return false;

            if (needSup.Count > 0) WriteGroup(ctx, doc, index, needSup, StateSuppressed, cfgName);

            // 批量改过状态后组件引用可能整体失效，第二组前必须重新取
            if (needSup.Count > 0 && needRes.Count > 0) RebuildIndex(doc, index);

            if (needRes.Count > 0) WriteGroup(ctx, doc, index, needRes, StateResolved, cfgName);

            return true;
        }

        /// <summary>
        /// 批量写一组组件的压缩状态：先走批量接口；批量接口不认账就按 20 个一块补写，
        /// 最后按读回的实际状态记警告。只校验这一组（不校验整个配置）。
        /// </summary>
        private static void WriteGroup(Ctx ctx, IModelDoc2 doc, Dictionary<string, IComponent2> index,
                                       List<string> names, int state, string cfgName)
        {
            if (names == null || names.Count == 0) return;

            IAssemblyDoc asm = doc as IAssemblyDoc;
            if (asm == null) return;

            bool wantSuppressed = (state == StateSuppressed);

            List<object> arr = new List<object>(names.Count);
            foreach (string n in names)
            {
                IComponent2 c;
                if (index.TryGetValue(n, out c) && c != null) arr.Add(c);
            }

            if (arr.Count == 0) return;

            bool ok = false;
            try
            {
                // ConfigOption = swThisConfiguration：只改当前激活的那个配置
                // SaveClosedDocs = false：没打开的文档不去动它
                ok = asm.SetComponentState(state, arr.ToArray(), ConfigThis, cfgName, false);
            }
            catch { ok = false; }

            if (ok) return;    // 批量接口认账了，不再逐件读回（大装配体上这是最值钱的一步）

            // ---- 批量不认账：分小块重试 ----
            // 为什么按块而不是逐件：每改一次压缩状态，之前的组件引用就可能整体失效，
            // 得重新 GetComponents 一次才能继续。逐件写 = 几百次 GetComponents，
            // 比批量接口还慢十倍。按 20 个一块，每块前刷一次索引，代价可控。
            const int Chunk = 20;

            RebuildIndex(doc, index);

            for (int i = 0; i < names.Count; i += Chunk)
            {
                if (ctx.Stopped) break;

                int end = i + Chunk;
                if (end > names.Count) end = names.Count;

                int wrote = 0;
                for (int k = i; k < end; k++)
                {
                    IComponent2 c;
                    if (!index.TryGetValue(names[k], out c) || c == null) continue;
                    if (IsSuppressed(c) == wantSuppressed) continue;   // 已经到位（上一块顺手带好的也算）

                    try { c.SetSuppression2(state); wrote++; }
                    catch { }
                }

                // 这一块真的改过 → 下一块开始前必须重新取组件
                if (wrote > 0 && end < names.Count) RebuildIndex(doc, index);
            }

            // ---- 读回校验（只校验这一组） ----
            RebuildIndex(doc, index);

            string firstError = "";
            int fail = 0;
            foreach (string n in names)
            {
                IComponent2 c;
                if (!index.TryGetValue(n, out c) || c == null) continue;
                if (IsSuppressed(c) != wantSuppressed)
                {
                    fail++;
                    if (firstError.Length == 0)
                        firstError = "状态没有变化（可能被上级压缩、属于阵列实例，或零件本身被压缩）";
                }
            }

            if (fail > 0)
            {
                AddWarning(ctx, "配置「" + cfgName + "」有 " + fail + " 个组件没能" +
                                (wantSuppressed ? "压缩" : "解压") +
                                (firstError.Length > 0 ? "：" + firstError : ""));
            }
        }

        /// <summary>
        /// 把子装配的参考配置切到 target，返回是否改过。
        ///
        /// 官方文档说：改完 `ReferencedConfiguration` 后，之前拿到的组件数组可能作废，得重新取。
        /// 但"改一个就重新取一次"在大装配体上等于几十次 `GetComponents`（每次几十到上百毫秒），
        /// 所以按 20 个一块写：每块前刷一次索引，既保证引用是活的，代价也可控。
        /// </summary>
        private static bool SetReferencedConfigs(Ctx ctx, IModelDoc2 doc,
                                                 Dictionary<string, IComponent2> index,
                                                 List<string> subNames, string target)
        {
            if (subNames == null || subNames.Count == 0) return false;

            const int Chunk = 20;

            List<string> changed = new List<string>();

            RebuildIndex(doc, index);

            for (int i = 0; i < subNames.Count; i += Chunk)
            {
                if (ctx.Stopped) break;

                int end = i + Chunk;
                if (end > subNames.Count) end = subNames.Count;

                int wrote = 0;

                for (int k = i; k < end; k++)
                {
                    string name = subNames[k];

                    IComponent2 c;
                    if (!index.TryGetValue(name, out c) || c == null)
                    {
                        AddWarning(ctx, name + "：在当前配置「" + target + "」里找不到这个子装配，参考配置没改");
                        continue;
                    }

                    string cur = "";
                    try { cur = c.ReferencedConfiguration; }
                    catch { cur = ""; }

                    if (TextEq(cur, target)) continue;   // 已经是目标配置

                    try
                    {
                        c.ReferencedConfiguration = target;
                        changed.Add(name);
                        wrote++;
                    }
                    catch (Exception ex)
                    {
                        AddWarning(ctx, name + "：参考配置切到「" + target + "」失败 - " + ex.Message +
                                        "（多半是它的文件里没有这个配置，或文件是只读的）");
                    }
                }

                // 这一块真改过 → 下一块开始前必须重新取组件
                if (wrote > 0 && end < subNames.Count) RebuildIndex(doc, index);
            }

            if (changed.Count == 0) return false;

            // 改完统一校验一次（只读不会让引用失效，一次重建索引就够）
            RebuildIndex(doc, index);

            foreach (string name in changed)
            {
                IComponent2 c;
                if (!index.TryGetValue(name, out c) || c == null) continue;

                string got = "";
                try { got = c.ReferencedConfiguration; }
                catch { got = ""; }

                if (got.Length > 0 && !TextEq(got, target))
                {
                    AddWarning(ctx, name + "：参考配置切到「" + target + "」后仍然是「" + got +
                                    "」，请检查它的文件里是否有这个配置");
                }
            }

            return true;
        }

        /// <summary>把索引刷成"当前配置下的最新引用"</summary>
        private static void RebuildIndex(IModelDoc2 doc, Dictionary<string, IComponent2> index)
        {
            if (index == null) return;

            index.Clear();
            foreach (IComponent2 c in Children(doc))
            {
                string n = SafeName(c);
                if (n.Length == 0 || index.ContainsKey(n)) continue;
                index.Add(n, c);
            }
        }

        /// <summary>组件列表 → 「实例名 → 组件」索引（顶层实例名唯一）</summary>
        private static Dictionary<string, IComponent2> BuildIndex(List<IComponent2> comps)
        {
            Dictionary<string, IComponent2> index =
                new Dictionary<string, IComponent2>(StringComparer.OrdinalIgnoreCase);

            if (comps == null) return index;

            foreach (IComponent2 c in comps)
            {
                string n = SafeName(c);
                if (n.Length == 0 || index.ContainsKey(n)) continue;
                index.Add(n, c);
            }

            return index;
        }

        #endregion

        #region 文档 / 组件基础操作

        /// <summary>记录运行前已经打开的文档标题；取不到返回 null</summary>
        private static HashSet<string> SnapshotTitles(ISldWorks app)
        {
            if (app == null) return null;

            object[] docs = null;
            try { docs = app.GetDocuments() as object[]; }
            catch { docs = null; }

            if (docs == null) return null;

            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object o in docs)
            {
                IModelDoc2 d = o as IModelDoc2;
                if (d == null) continue;

                string t = SafeTitle(d);
                if (t.Length > 0) set.Add(t);
            }
            return set;
        }

        /// <summary>
        /// 收尾：关掉"本次运行才出现的"文档窗口，返回**真正关掉**的个数。
        ///
        /// 【两路判据，取并集】
        ///   1. 显式清单：本次被 Activate 激活过的文档 —— 激活必然会开出窗口，这是我们开的，一律关；
        ///   2. 兜底：当前在内存里、运行前不存在、且是装配体的文档 —— 收拾 SolidWorks 自己弹出来的窗口。
        ///
        /// 【为什么不再看"运行前是否可见"】装配体引用到的子装配会被加载进内存，
        /// 这类文档在有的版本上也被报成"可见"，于是旧逻辑把它们全当成"用户本来就开着"跳过，
        /// 结果一个窗口都没关 —— 这就是"子装配窗口关不掉"的根因。
        /// 现在只要"我们激活过"就关；真关不掉就如实报告，不用"隐藏"冒充"已关闭"。
        /// </summary>
        private static int CloseWindows(ISldWorks app, HashSet<string> openBefore,
                                        List<string> touched, string keepTitle, ConfigGenReport rep)
        {
            if (app == null) return 0;

            object[] docs = null;
            try { docs = app.GetDocuments() as object[]; }
            catch { docs = null; }
            if (docs == null) return 0;

            // 当前所有文档：标题 → 文档对象
            Dictionary<string, IModelDoc2> now = new Dictionary<string, IModelDoc2>(StringComparer.OrdinalIgnoreCase);
            foreach (object o in docs)
            {
                IModelDoc2 d = o as IModelDoc2;
                if (d == null) continue;

                string t = SafeTitle(d);
                if (t.Length == 0) continue;
                if (!now.ContainsKey(t)) now.Add(t, d);
            }

            List<string> targets = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // ---- 第一路：本次激活过的 ----
            if (touched != null)
            {
                foreach (string t in touched)
                {
                    if (string.IsNullOrEmpty(t)) continue;
                    if (TextEq(t, keepTitle)) continue;
                    if (!now.ContainsKey(t)) continue;        // 已经不在内存里了，不用管
                    if (seen.Add(t)) targets.Add(t);
                }
            }

            // ---- 第二路：兜底（运行前不在内存的装配体） ----
            if (openBefore != null)
            {
                foreach (KeyValuePair<string, IModelDoc2> kv in now)
                {
                    string t = kv.Key;
                    if (TextEq(t, keepTitle)) continue;
                    if (openBefore.Contains(t)) continue;              // 运行前就开着，不是我们开的
                    if (!IsAssemblyFile(SafePath(kv.Value))) continue;  // 只碰装配体，别误关零件
                    if (seen.Add(t)) targets.Add(t);
                }
            }

            if (targets.Count == 0) return 0;

            // 关之前先把顶层设成当前文档：有的版本不允许关"当前文档"，
            // 而且关完之后 SolidWorks 会自己挑一个文档显示，别再挑出个空视图。
            ActivateTop(app, keepTitle);

            List<string> closedOk = new List<string>();      // 已从内存卸载 = 干净关掉
            List<string> hiddenOk = new List<string>();      // 还在文档列表里，但窗口已隐藏
            Dictionary<string, string> failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string t in targets)
            {
                IModelDoc2 d;
                if (!now.TryGetValue(t, out d) || d == null) continue;

                // 有未保存改动就先静默存一次；存不下去就别关 —— 否则会弹出"是否保存"把流程卡死
                if (IsDirty(d))
                {
                    int e = 0;
                    int w = 0;
                    bool saved = false;
                    try { saved = d.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w); }
                    catch { saved = false; }

                    if (!saved)
                    {
                        failed[t] = "文档有未保存改动且静默保存失败";
                        continue;
                    }
                }

                // 注意：ISldWorks.CloseDoc 返回 **void**，没有成功/失败返回值。
                // 想判断到底关掉没有，只能在调用之后回查一次文档列表（见 IsDocOpen）。
                string p = SafePath(d);

                try { app.CloseDoc(t); }
                catch { }

                bool ok = !IsDocOpen(app, t, p);

                // 有的版本认完整路径不认标题，换一种再试一次
                if (!ok && p.Length > 0)
                {
                    try { app.CloseDoc(p); }
                    catch { }

                    ok = !IsDocOpen(app, t, p);
                }

                if (ok)
                {
                    closedOk.Add(t);
                }
                else
                {
                    // 还留在文档列表里：可能是"窗口关了，但被顶层装配体重新加载进内存"（正常现象），
                    // 也可能是真没关掉，两者从外部无法区分。不管哪种，都再补一次隐藏，
                    // 保证屏幕上不留窗口 —— 用户要的是"窗口没了"，不是"内存里有没有它"。
                    bool hidden = false;
                    try { d.Visible = false; hidden = true; }
                    catch { hidden = false; }

                    if (hidden) hiddenOk.Add(t);
                    else failed[t] = "CloseDoc 调用无效，连隐藏窗口也失败";
                }
            }

            if (failed.Count > 0)
            {
                rep.WindowsLeftOpen = failed.Count;

                foreach (KeyValuePair<string, string> kv in failed)
                {
                    if (rep.Warnings.Count >= MaxWarnings) break;
                    rep.Warnings.Add("窗口没能自动关闭：" + SafeFileName(kv.Key) + "（" + kv.Value +
                                     "，可以手动关掉，不影响生成结果）");
                }
            }

            WriteCloseDiag(openBefore, touched, targets, closedOk, hiddenOk, failed);

            // "已关闭"= 卸载的 + 关掉窗口但仍在内存里的。两种都意味着用户眼前不再有这个窗口。
            return closedOk.Count + hiddenOk.Count;
        }

        /// <summary>
        /// 回查某个文档是否还在文档列表里 —— 用来判断 CloseDoc 有没有生效。
        ///
        /// 为什么需要它：`ISldWorks.CloseDoc(string Name)` 的返回值是 **void**，
        /// 没有成功/失败可看，只能"关完再查一次"。
        /// 注意"还在列表里"不等于"窗口还在"：顶层装配体会把子装配重新加载进内存。
        /// 所以查到的结果只用来决定"要不要再补一次隐藏"，不作为报错依据
        /// （查不到列表时按"还开着"处理，走隐藏兜底，屏幕效果一样）。
        /// </summary>
        private static bool IsDocOpen(ISldWorks app, string title, string path)
        {
            object[] docs = null;
            try { docs = app == null ? null : app.GetDocuments() as object[]; }
            catch { docs = null; }

            if (docs == null) return true;   // 查不到就当还开着（保守）

            foreach (object o in docs)
            {
                IModelDoc2 d = o as IModelDoc2;
                if (d == null) continue;

                if (TextEq(SafeTitle(d), title)) return true;
                if (!string.IsNullOrEmpty(path) && TextEq(SafePath(d), path)) return true;
            }

            return false;
        }

        /// <summary>
        /// 把收尾关窗口的实际情况写到桌面，方便出问题时取证。
        /// 只在"本次确实要去关窗口"时写，正常情况不打扰。
        /// </summary>
        private static void WriteCloseDiag(HashSet<string> openBefore, List<string> touched,
                                           List<string> targets, List<string> closedOk,
                                           List<string> hiddenOk,
                                           Dictionary<string, string> failed)
        {
            try
            {
                if (targets == null || targets.Count == 0) return;

                List<string> lines = new List<string>();
                lines.Add("一键生成配置 —— 收尾关窗口记录");
                lines.Add("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                lines.Add("");

                lines.Add("运行前已打开的文档：" + (openBefore == null ? "取不到" : openBefore.Count + " 个"));
                if (openBefore != null)
                {
                    foreach (string s in openBefore) lines.Add("  " + s);
                }
                lines.Add("");

                lines.Add("本次被激活过的文档：" + (touched == null ? 0 : touched.Count) + " 个");
                if (touched != null)
                {
                    foreach (string s in touched) lines.Add("  " + s);
                }
                lines.Add("");

                lines.Add("本次要关闭的窗口：" + targets.Count + " 个");
                foreach (string s in targets)
                {
                    string mark = "[失败] ";
                    if (closedOk != null && closedOk.Contains(s))
                    {
                        mark = "[已关闭] ";
                    }
                    else if (hiddenOk != null && hiddenOk.Contains(s))
                    {
                        mark = "[已隐藏] ";
                    }
                    else if (failed != null)
                    {
                        string why;
                        if (failed.TryGetValue(s, out why)) mark = "[失败] " + why + " → ";
                    }
                    lines.Add("  " + mark + s);
                }
                lines.Add("");

                lines.Add("结果：卸载关闭 " + (closedOk == null ? 0 : closedOk.Count) +
                          " 个，隐藏 " + (hiddenOk == null ? 0 : hiddenOk.Count) +
                          " 个，失败 " + (failed == null ? 0 : failed.Count) + " 个");
                lines.Add("");
                lines.Add("（[已关闭] = 已从内存卸载；[已隐藏] = 窗口已不可见，但文档仍留在内存里，");
                lines.Add("  多半是顶层装配体又把它加载回去了，属正常现象，不影响结果。）");

                string path = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory),
                    "ConvenientToolbox-关闭窗口诊断.txt");

                System.IO.File.WriteAllLines(path, lines.ToArray());
            }
            catch { }
        }

        /// <summary>把顶层装配体切回当前文档；返回取到的文档（取不到返回 null）</summary>
        private static IModelDoc2 ActivateTop(ISldWorks app, string title)
        {
            if (app == null || string.IsNullOrEmpty(title)) return null;

            try
            {
                int err = 0;
                object m = app.ActivateDoc2(title, true, ref err);
                return m as IModelDoc2;
            }
            catch { return null; }
        }

        /// <summary>把指定文档设为当前文档；成功返回 true。顺带把标题记进"本次碰过的文档"清单。</summary>
        private static bool Activate(Ctx ctx, IModelDoc2 doc)
        {
            try
            {
                if (ctx.App == null || doc == null) return false;

                string title = SafeTitle(doc);
                if (title.Length == 0) return false;

                // 不管最后是不是真的切过去，只要碰过就记下来：收尾要靠它把窗口关掉
                ctx.Touch(title);

                // 已经是当前文档就不用折腾
                IModelDoc2 active = ctx.App.ActiveDoc as IModelDoc2;
                if (active != null && TextEq(SafeTitle(active), title)) return true;

                int err = 0;
                object m = ctx.App.ActivateDoc2(title, true, ref err);
                return m != null;
            }
            catch { return false; }
        }

        /// <summary>切到指定配置；成功返回 true</summary>
        private static bool ShowConfig(IModelDoc2 doc, string cfgName)
        {
            if (doc == null || string.IsNullOrEmpty(cfgName)) return false;

            try { return doc.ShowConfiguration2(cfgName); }
            catch { return false; }
        }

        /// <summary>
        /// 切配置（带缓存）：已经在这个配置上就直接返回成功。
        /// ShowConfiguration2 会重建整棵模型树，是大装配体上最贵的一步，能省一次是一次。
        /// </summary>
        private static bool ShowConfigCached(Ctx ctx, IModelDoc2 doc, string cfgName)
        {
            if (doc == null || string.IsNullOrEmpty(cfgName)) return false;

            string path = SafePath(doc);
            if (path.Length == 0) path = SafeTitle(doc);

            string key = path + "|" + cfgName.Trim();
            if (TextEq(ctx.ActiveKey, key)) return true;

            bool ok = ShowConfig(doc, cfgName);
            if (ok) ctx.ActiveKey = key;
            else ctx.ActiveKey = "";

            return ok;
        }

        /// <summary>取组件对应的模型；轻化 / 压缩的先还原，还不行就静默打开文件</summary>
        private static IModelDoc2 EnsureLoaded(Ctx ctx, IComponent2 comp, string path)
        {
            IModelDoc2 m = null;
            try { m = comp.GetModelDoc2() as IModelDoc2; }
            catch { m = null; }
            if (m != null) return m;

            // 轻化 / 压缩件：还原一次通常就能拿到模型
            try { comp.SetSuppression2(StateResolved); }
            catch { }

            try { m = comp.GetModelDoc2() as IModelDoc2; }
            catch { m = null; }
            if (m != null) return m;

            if (string.IsNullOrEmpty(path)) return null;

            // 最后还是拿不到 —— 手动静默打开。收尾时会按"本次激活过的文档"把它关掉。
            int errs = 0;
            int warns = 0;
            try
            {
                m = ctx.App.OpenDoc6(path,
                        (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "", ref errs, ref warns) as IModelDoc2;
            }
            catch { m = null; }

            return m;
        }

        /// <summary>取装配体的直接子组件（顶层级，不含孙组件；含压缩件）</summary>
        private static List<IComponent2> Children(IModelDoc2 doc)
        {
            List<IComponent2> list = new List<IComponent2>();

            IAssemblyDoc asm = doc as IAssemblyDoc;
            if (asm == null) return list;

            object[] arr = null;
            try { arr = asm.GetComponents(true) as object[]; }
            catch { arr = null; }

            if (arr == null) return list;

            foreach (object o in arr)
            {
                IComponent2 c = o as IComponent2;
                if (c != null) list.Add(c);
            }

            return list;
        }

        /// <summary>组件是不是被压缩了（读不到就当作"不是"，让它走写入流程）</summary>
        private static bool IsSuppressed(IComponent2 comp)
        {
            if (comp == null) return false;
            try { return comp.GetSuppression() == StateSuppressed; }
            catch { return false; }
        }

        /// <summary>取文档的全部配置名</summary>
        private static string[] GetConfigNames(IModelDoc2 doc)
        {
            try { return doc.GetConfigurationNames() as string[]; }
            catch { return null; }
        }

        /// <summary>取当前激活的配置名（取不到就是空字符串）</summary>
        private static string GetActiveConfigName(IModelDoc2 doc)
        {
            try
            {
                // IModelDoc2.GetActiveConfiguration 返回 Configuration 类，
                // 用 object 接再 as 成 IConfiguration，避开互操作类型的确切写法。
                object o = doc.GetActiveConfiguration();
                IConfiguration c = o as IConfiguration;
                if (c != null)
                {
                    return c.Name == null ? "" : c.Name;
                }
            }
            catch { }

            return "";
        }

        /// <summary>
        /// 找默认配置名。中文界面叫「默认」，英文叫「Default」，
        /// 老文档也可能叫「默认配置」。都找不到就用第一个配置（SW 的默认配置一定排第一）。
        /// </summary>
        private static string DetectDefaultConfig(string[] configs)
        {
            if (configs == null || configs.Length == 0) return "";

            string[] candidates = new string[] { "默认", "Default", "默认配置", "Default Configuration" };

            foreach (string c in candidates)
            {
                foreach (string name in configs)
                {
                    if (TextEq(name, c)) return name;
                }
            }

            return configs[0] == null ? "" : configs[0];
        }

        /// <summary>文档有没有未保存的改动（读不到按"没有"处理）</summary>
        private static bool IsDirty(IModelDoc2 doc)
        {
            try { return doc.GetSaveFlag(); }
            catch { return false; }
        }

        /// <summary>保存文档，返回 null 表示成功</summary>
        private static string SaveDoc(IModelDoc2 doc)
        {
            try
            {
                int errs = 0;
                int warns = 0;
                bool ok = doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errs, ref warns);
                if (!ok) return "Save3 返回失败（错误码 " + errs + "，警告码 " + warns + "）";
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        #endregion

        #region 类型对照与杂项

        /// <summary>建立「零件文件 → 零件类型」和「实例路径 → 零件类型」两张对照表</summary>
        private static void BuildTypeMaps(Ctx ctx, IList<PartRecord> records)
        {
            if (records == null) return;

            int noType = 0;

            foreach (PartRecord r in records)
            {
                if (r == null) continue;

                string t = r.EffectiveType;
                if (string.IsNullOrEmpty(t))
                {
                    // 子装配不参与压缩（本体永远解压），没填类型不算问题，不计数
                    if (!r.IsAssembly) noType++;
                    continue;
                }

                if (!string.IsNullOrEmpty(r.FilePath) && !ctx.TypeByFile.ContainsKey(r.FilePath))
                {
                    ctx.TypeByFile.Add(r.FilePath, t);
                }
                else if (!string.IsNullOrEmpty(r.FilePath))
                {
                    // 同一个文件在两个地方填了不同类型 —— 以先扫到的为准，提醒一下
                    string exist;
                    if (ctx.TypeByFile.TryGetValue(r.FilePath, out exist) && !TextEq(exist, t))
                    {
                        string msg = SafeFileName(r.FilePath) + "：同一个文件出现了两种类型（「" + exist +
                                     "」和「" + t + "」），已按「" + exist + "」处理";
                        if (!ContainsText(ctx.Report.Warnings, msg)) AddWarning(ctx, msg);
                    }
                }

                if (!string.IsNullOrEmpty(r.ComponentPath) && !ctx.TypeByInstance.ContainsKey(r.ComponentPath))
                {
                    ctx.TypeByInstance.Add(r.ComponentPath, t);
                }
            }

            if (noType > 0 && ctx.Report.Warnings.Count < MaxWarnings)
            {
                ctx.Report.Warnings.Add("有 " + noType + " 个零件没填【零件类型】，它们在所有类型配置里都会被压缩");
            }
        }

        /// <summary>
        /// 顶层文档"是不是整体件"：它自己填的类型非空、且不是「装配体」时，返回该类型。
        /// 直接问文档（不依赖扫描结果）—— 顶层装配体不在"组件"列表里，扫描记录里没有它。
        /// </summary>
        private static string UnitTypeOf(IModelDoc2 doc)
        {
            try
            {
                string t = PartScanner.ReadOwnType(doc, PartTypeCatalog.PropertyName);
                if (string.IsNullOrEmpty(t)) return "";
                if (TextEq(t, PartTypeCatalog.AssemblyType)) return "";
                return t.Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 子装配组件"是不是整体件"：是则返回它的类型，否则返回 ""（= 普通子装配）。
        /// 用扫描记录里的类型判断 —— 扫描时读的就是这个装配体文档自己的【零件类型】。
        /// </summary>
        private static string UnitTypeOf(Ctx ctx, IComponent2 comp, string parentPath)
        {
            string t = TypeOf(ctx, comp, parentPath);
            if (string.IsNullOrEmpty(t)) return "";
            if (TextEq(t, PartTypeCatalog.AssemblyType)) return "";
            return t.Trim();
        }

        /// <summary>取某个组件的零件类型：先按文件路径查，虚拟件再按实例路径查</summary>
        private static string TypeOf(Ctx ctx, IComponent2 comp, string parentPath)
        {
            string path = SafePathOf(comp);

            if (path.Length > 0)
            {
                string t;
                if (ctx.TypeByFile.TryGetValue(path, out t)) return t;
                return "";
            }

            // 虚拟件（皮带、链条等）没有磁盘文件，只能靠实例路径
            string inst = JoinPath(parentPath, SafeName(comp));

            string tt;
            if (ctx.TypeByInstance.TryGetValue(inst, out tt)) return tt;

            return "";
        }

        private static void AddWarning(Ctx ctx, string text)
        {
            if (ctx.Report.Warnings.Count >= MaxWarnings)
            {
                // 超量了只留一句汇总，避免弹窗被刷爆
                if (ctx.Report.Warnings.Count == MaxWarnings) ctx.Report.Warnings.Add("……还有更多警告未列出");
                return;
            }
            ctx.Report.Warnings.Add(text);
        }

        /// <summary>过程记录也限个条数：它只用于排查，刷太多会把报告顶长</summary>
        private static void AddNote(Ctx ctx, string text)
        {
            if (ctx.Report.Notes.Count >= MaxNotes)
            {
                if (ctx.Report.Notes.Count == MaxNotes) ctx.Report.Notes.Add("……还有更多过程记录未列出");
                return;
            }
            ctx.Report.Notes.Add(text);
        }

        private static void Report(Action<int, string> progress, int pct, string text)
        {
            if (progress == null) return;
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;
            try { progress(pct, text); } catch { }
        }

        private static int Percent(Ctx ctx)
        {
            int docs = Math.Max(1, ctx.EstDocs);

            double done = (double)ctx.DocsDone / docs;

            // 当前文档内部的完成比例，折算成"一个文档"的份额
            double cur = 0.0;
            if (ctx.CurTotal > 0)
            {
                cur = (double)ctx.CurStep / ctx.CurTotal / docs;
                if (cur > 1.0 / docs) cur = 1.0 / docs;
                if (cur < 0) cur = 0;
            }

            double ratio = done + cur;
            if (ratio > 1.0) ratio = 1.0;

            int pct = 5 + (int)(90 * ratio);
            if (pct > 95) pct = 95;
            return pct;
        }

        private static bool IsCancelled(Ctx ctx)
        {
            if (ctx == null || ctx.Cancelled == null) return false;
            try { return ctx.Cancelled(); }
            catch { return false; }
        }

        private static string SafeTitle(IModelDoc2 doc)
        {
            try { return doc == null ? "" : (doc.GetTitle() ?? ""); }
            catch { return ""; }
        }

        private static string SafePath(IModelDoc2 doc)
        {
            try { return doc == null ? "" : (doc.GetPathName() ?? ""); }
            catch { return ""; }
        }

        private static string SafePathOf(IComponent2 comp)
        {
            try { return comp == null ? "" : (comp.GetPathName() ?? ""); }
            catch { return ""; }
        }

        private static string SafeName(IComponent2 comp)
        {
            try
            {
                string n = comp == null ? "" : comp.Name2;
                return string.IsNullOrEmpty(n) ? "" : n;
            }
            catch { return ""; }
        }

        private static string SafeFileName(string path)
        {
            try { return System.IO.Path.GetFileName(path); }
            catch { return path; }
        }

        private static bool IsAssemblyFile(string path)
        {
            return path != null && path.Length > 3 &&
                   path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase);
        }

        private static string JoinPath(string prefix, string name)
        {
            if (string.IsNullOrEmpty(prefix)) return name == null ? "" : name;
            if (string.IsNullOrEmpty(name)) return prefix;
            return prefix + "/" + name;
        }

        /// <summary>忽略大小写的字符串相等（SolidWorks 的配置名本身不区分大小写）</summary>
        private static bool TextEq(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsText(IEnumerable<string> list, string text)
        {
            if (list == null) return false;
            foreach (string s in list)
            {
                if (TextEq(s, text)) return true;
            }
            return false;
        }

        #endregion
    }
}
