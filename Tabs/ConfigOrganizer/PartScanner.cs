using System;
using System.Collections.Generic;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>一次扫描的结果</summary>
    public class ScanResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }

        /// <summary>失败原因 / 提示文字</summary>
        public string Message { get; set; }

        public string DocumentTitle { get; set; }
        public string DocumentPath { get; set; }

        /// <summary>扫描到的全部零部件（按装配树顺序）</summary>
        public List<PartRecord> Records { get; private set; }

        /// <summary>自定义属性里根本没有【零件类型】的零部件数（含子装配）</summary>
        public int MissingProperty { get; set; }

        /// <summary>属性存在但值为空的零部件数</summary>
        public int EmptyProperty { get; set; }

        /// <summary>模型没加载起来、属性完全读不到的零部件数</summary>
        public int UnloadedParts { get; set; }

        /// <summary>
        /// 属性接口调用失败数 —— 属性表本身取不到（既不能说"有"也不能说"没有"）。
        /// 这种情况**不能**报成"没有零件类型"，否则用户会去加一个已经存在的属性。
        /// </summary>
        public int ReadFailed { get; set; }

        /// <summary>递归遍历没覆盖到、靠平铺列表补扫进来的零部件数</summary>
        public int Supplemented { get; set; }

        /// <summary>
        /// 诊断文件路径。每扫一次都会写一份，内容包含"每个零部件问了哪些作用域、
        /// SolidWorks 到底返回了什么"。现场排查靠它，不靠猜。
        /// </summary>
        public string DiagPath { get; set; }

        public ScanResult()
        {
            Message = "";
            Records = new List<PartRecord>();
        }
    }

    /// <summary>
    /// 装配体递归扫描器。
    ///
    /// 【关键点：不能漏零件】
    /// 网上很多示例用 GetComponents(false) 一把抓平，会漏掉三种东西：
    ///   1. 阵列实例 —— 阵列出来的每个实例都是独立的 Component2，但只在当层出现；
    ///   2. 皮带/链条构件 —— 是"虚拟零件"，没有磁盘文件，路径为空；
    ///   3. 镜像零部件 —— 同样是独立组件，且常被压缩或轻化。
    /// 这里统一用「组件 → GetChildren() 递归」的方式逐层下钻，
    /// 每个组件都是一个真实节点，所以上述三类都能自然覆盖到。
    ///
    /// 【第二轮：补扫】
    /// 递归下钻依赖"这个组件是装配体"这个判断。判断一旦错了（压缩的子装配、
    /// 虚拟子装配、路径读不到），整个子树都会被跳过 —— 表现出来就是
    /// "某些零件/子装配根本没被检查出来"。
    /// 所以递归之后再用 GetComponents(false) 做一次平铺补扫，按实例路径去重，
    /// 只要 SolidWorks 认为它在装配里，就一定会进清单。
    ///
    /// 【压缩零件怎么办 —— 绝对不许解压】压缩组件的模型没加载，读不到属性。
    /// 以前这里会 SetSuppression2(FullyResolved) 把它解开再读，代价是**改了用户的装配体**：
    /// 检查一遍总装，原本压缩的零件全被解压了，一保存就写回硬盘。
    /// 现在压缩件一律不动，改成"单独打开这个文件读属性、读完关掉"：
    /// 文件的属性照样读得到，而装配体里的压缩状态一个都没变。
    ///
    /// 【轻化零件】轻化组件的 GetModelDoc2() 通常直接拿得到（只是几何没加载），
    /// 真拿不到时才会还原一次 —— 轻化只是内存加载状态，用户要的"别动压缩"不包括它。
    /// </summary>
    public static class PartScanner
    {
        /// <summary>
        /// 扫描当前激活装配体。
        /// </summary>
        /// <param name="host">宿主（提供 ISldWorks）</param>
        /// <param name="propertyName">属性名，固定传「零件类型」</param>
        /// <param name="progress">进度回调：(已扫描数量, 当前零件名)</param>
        /// <param name="isCancelled">返回 true 表示用户点了取消</param>
        public static ScanResult Scan(IToolboxHost host, string propertyName,
                                      Action<int, string> progress, Func<bool> isCancelled)
        {
            ScanResult result = new ScanResult();

            ISldWorks app = host == null ? null : host.SwApp;
            if (app == null)
            {
                result.Message = "未连接到 SolidWorks。";
                return result;
            }

            IModelDoc2 doc = app.ActiveDoc as IModelDoc2;
            if (doc == null)
            {
                result.Message = "当前没有打开的文档。请先打开一个装配体（.SLDASM）。";
                return result;
            }

            IAssemblyDoc asm = doc as IAssemblyDoc;
            if (asm == null)
            {
                result.Message = "当前文档不是装配体，本功能只对装配体生效。";
                return result;
            }

            result.DocumentTitle = doc.GetTitle();
            result.DocumentPath = doc.GetPathName();

            // 取顶层组件。GetComponents(true) 的 true = 只要顶层，
            // 子层级由下面的 Walk 逐层 GetChildren 下钻（这样才能记录层级路径）。
            object[] top = null;
            try
            {
                top = asm.GetComponents(true) as object[];
            }
            catch
            {
                top = null;
            }

            // 用的是"平铺列表"当入口吗？是的话就不能再下钻，否则同一个组件会被加两遍
            bool flatOnly = false;

            if (top == null)
            {
                // 顶层取不到（大装配体/轻化模式偶尔会这样）不要立刻放弃：
                // 换成平铺列表还能拿到每一个组件，只是没有层级路径和下钻。
                object[] flat = null;
                try { flat = asm.GetComponents(false) as object[]; }
                catch { flat = null; }

                if (flat == null || flat.Length == 0)
                {
                    result.Message = "读取装配体顶层组件失败。请先按 Esc 退出 SolidWorks 当前命令后重试。";
                    return result;
                }

                top = flat;
                flatOnly = true;
            }

            if (top.Length == 0)
            {
                result.Success = true;
                result.Message = "装配体下没有任何零部件。";
                return result;
            }

            Context ctx = new Context();
            ctx.PropertyName = propertyName;
            ctx.Progress = progress;
            ctx.Cancelled = isCancelled;
            ctx.Result = result;
            ctx.NoDrill = flatOnly;
            ctx.App = app;

            Walk(top, 1, result.DocumentTitle, ctx);

            // ---- 第二轮：平铺补扫 ----
            // 递归漏掉的部分在这里补齐。正常情况下这里加 0 条，
            // 一旦加了，就说明递归下钻的判断出过错 —— 用户能直接从提示里看到。
            if (!result.Cancelled && !flatOnly)
            {
                result.Supplemented = Supplement(asm, result.DocumentTitle, ctx);
            }

            // 为读压缩件属性而单独打开的文件，在这里全部关掉。
            // 不关的话用户会看到装配体旁边凭空多出几个零件窗口，而且它们还是"没保存"的状态。
            CloseTempDocs(ctx);

            result.Success = true;
            if (result.Cancelled)
            {
                result.Message = "扫描已取消，仅显示已扫描到的 " + result.Records.Count + " 个零部件。";
            }
            else
            {
                result.Message = "扫描完成，共 " + result.Records.Count + " 个零部件。";

                if (result.Supplemented > 0)
                {
                    result.Message += "其中 " + result.Supplemented +
                        " 个是补扫补进来的（递归下钻没覆盖到，已自动补齐）。";
                }
            }

            if (ctx.Unloaded > 0)
            {
                result.Message += "其中 " + ctx.Unloaded +
                    " 个模型没能加载，属性读不到（文件打不开或被占用）。" +
                    "压缩件不会被插件解开，读不到时请自己解除压缩后重新扫描。";
            }

            result.MissingProperty = ctx.MissingProp;
            result.EmptyProperty = ctx.EmptyProp;
            result.UnloadedParts = ctx.Unloaded;
            result.ReadFailed = ctx.ReadFailed;

            if (result.MissingProperty > 0)
            {
                result.Message += "其中 " + result.MissingProperty +
                    " 个零部件的自定义属性里没有【零件类型】，已按「未填写」列出。";
            }

            if (result.EmptyProperty > 0)
            {
                result.Message += "另有 " + result.EmptyProperty +
                    " 个零部件的【零件类型】属性存在但值是空的。";
            }

            if (result.ReadFailed > 0)
            {
                result.Message += "另有 " + result.ReadFailed +
                    " 个零部件的属性表读取失败（不是「没有属性」，是接口没问到），清单「说明」列有标注。";
            }

            // 每次都留一份诊断，出问题时不用再猜
            result.DiagPath = WriteDiagFile(result, ctx);

            return result;
        }

        #region 配置枚举与切换

        /// <summary>
        /// 取一个装配体的全部配置名（默认配置通常在最前）。
        ///
        /// 【为什么扫描前要让用户选配置】压缩状态是**跟着配置走**的：
        /// 同一个总装，在「钣金件」配置下有 200 多个件被压缩，在「默认」配置下一个都没有。
        /// 检查结果、以及后面生成的配置，全都基于"当前站在哪个配置上"。
        /// 不先问一句，用户很容易拿着 A 配置的清单去解释 B 配置的现象。
        /// </summary>
        public static string[] GetConfigurationNames(IModelDoc2 doc)
        {
            if (doc == null) return new string[0];

            try
            {
                object raw = doc.GetConfigurationNames();
                object[] arr = raw as object[];
                if (arr == null)
                {
                    string[] direct = raw as string[];
                    return direct == null ? new string[0] : direct;
                }

                List<string> list = new List<string>();
                foreach (object o in arr)
                {
                    string t = o as string;
                    if (t == null) t = o == null ? "" : o.ToString();
                    t = (t ?? "").Trim();
                    if (t.Length > 0) list.Add(t);
                }
                return list.ToArray();
            }
            catch
            {
                return new string[0];
            }
        }

        /// <summary>当前激活的配置名；取不到返回空字符串。</summary>
        public static string GetActiveConfiguration(IModelDoc2 doc)
        {
            if (doc == null) return "";
            try
            {
                ConfigurationManager cm = doc.ConfigurationManager;
                if (cm == null) return "";
                Configuration cfg = cm.ActiveConfiguration;
                if (cfg == null) return "";
                return (cfg.Name ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 把文档切到指定配置。已经在那个配置上就不动（切换 = 一次完整重建，很贵）。
        /// 返回 true 表示"现在确实站在这个配置上"。
        /// </summary>
        public static bool ShowConfiguration(IModelDoc2 doc, string name)
        {
            if (doc == null || string.IsNullOrEmpty(name)) return false;

            string active = GetActiveConfiguration(doc);
            if (string.Equals(active, name, StringComparison.OrdinalIgnoreCase)) return true;

            try
            {
                return doc.ShowConfiguration2(name);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region 内部实现

        /// <summary>
        /// 一次属性表读取的结果。
        /// 现在只用文档级（get_CustomPropertyManager("")），参数里的 scope 恒为空字符串；
        /// 保留这个参数只是为了以后需要时能复用同一套读取/缓存逻辑。
        /// </summary>
        private class ScopeRead
        {
            /// <summary>这次 API 调用到底通没通。false = 连属性表都没拿到，结论无效</summary>
            public bool Accessible;

            /// <summary>属性名在这个作用域里存在（即使值是空的）</summary>
            public bool HasName;

            /// <summary>读到的值（已 Trim），空字符串表示没值</summary>
            public string Value = "";

            /// <summary>这个作用域返回的属性名列表（逗号分隔），只用于诊断文件</summary>
            public string NamesDump = "";
        }

        /// <summary>
        /// 【零件类型】的读取结论 —— **只来自文档级**（「自定义」选项卡）。
        ///
        /// 【规则】用户明确要求：零件类型只认「自定义」里的那一项，
        /// 完全不看「配置特定」选项卡里的任何属性。
        /// 所以这里不再区分"值来自哪个配置"，只有三个事实：
        ///   属性表能不能拿到（Accessible）、有没有这个名字（Exists）、值是什么（Value）。
        /// </summary>
        private class PropProbe
        {
            /// <summary>读到的值（已 Trim）；空字符串表示没值</summary>
            public string Value = "";

            /// <summary>属性名原始列表，只给诊断文件使用</summary>
            public string NamesDump = "";

            /// <summary>「自定义」里有【零件类型】这个名字（即使值是空的）</summary>
            public bool Exists;

            /// <summary>属性表能不能正常访问。false = 连属性管理器都没拿到，结论不可信</summary>
            public bool Accessible;
        }

        private class Context
        {
            public string PropertyName;
            public Action<int, string> Progress;
            public Func<bool> Cancelled;
            public ScanResult Result;
            public int Done;

            /// <summary>属性根本不存在的零部件数</summary>
            public int MissingProp;

            /// <summary>属性存在但值为空的零部件数</summary>
            public int EmptyProp;

            /// <summary>属性表读取失败的零部件数</summary>
            public int ReadFailed;

            /// <summary>模型始终没加载起来的零件数（压缩件不解开、文件打不开的都算这里）</summary>
            public int Unloaded;

            /// <summary>
            /// 按文件路径缓存整份探查结论（当前只读文档级，与组件引用的配置无关）。
            /// 同一个零件被 10 个阵列实例引用时，只需要真正读一次。
            /// </summary>
            public Dictionary<string, PropProbe> ProbeCache =
                new Dictionary<string, PropProbe>(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// 同一个零件文件只查一次配置名列表，供诊断文件复用。
            /// 阵列、镜像和多次插入会重复引用同一文件；这一步能省掉大量重复的 COM 调用。
            /// </summary>
            public Dictionary<string, string> ConfigListCache =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>已经进过清单的组件实例路径，用于递归和补扫之间去重</summary>
            public HashSet<string> Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>诊断文件正文（每个零部件一行）</summary>
            public StringBuilder Diag = new StringBuilder();

            /// <summary>诊断行序号</summary>
            public int DiagNo;

            /// <summary>
            /// 不再下钻。只有在"顶层组件取不到、改用平铺列表当入口"时才为 true ——
            /// 平铺列表里本来就已经有所有层级的组件，再下钻会重复添加。
            /// </summary>
            public bool NoDrill;

            /// <summary>SolidWorks 实例：压缩件要单独打开文件读属性，得靠它</summary>
            public ISldWorks App;

            /// <summary>
            /// 本次扫描为了读属性而"单独打开"的文件路径（压缩件走这条路）。
            /// 扫描结束必须关掉，否则用户眼前会多出几个本来没开的窗口。
            /// 只记我们自己打开的 —— 用户原本就开着的文档一个都不能关。
            /// </summary>
            public List<string> TempDocs = new List<string>();

            /// <summary>
            /// 开临时文档之前，前台是哪个文档（通常就是总装）。
            /// 关掉临时文档后要把前台还回去 —— OpenDoc6 会把新文档顶到前面，
            /// 关掉它之后如果前台变成空，后面"开始执行"就会以为用户切走了、直接拒绝执行。
            /// </summary>
            public string PrevActiveTitle = "";
        }

        /// <summary>递归下钻。depth=1 表示顶层组件。</summary>
        private static void Walk(object[] comps, int depth, string parentHierarchy, Context ctx)
        {
            if (comps == null) return;

            foreach (object obj in comps)
            {
                if (ctx.Cancelled != null && ctx.Cancelled())
                {
                    ctx.Result.Cancelled = true;
                    return;
                }

                IComponent2 comp = obj as IComponent2;
                if (comp == null) continue;

                PartRecord rec;
                try
                {
                    rec = BuildRecord(comp, depth, parentHierarchy, ctx);
                }
                catch (Exception ex)
                {
                    // 单个组件读崩了不能拖死整次扫描，记一条"读取异常"继续往下走。
                    rec = new PartRecord();
                    rec.Depth = depth;
                    rec.Name = "(读取异常的组件)";
                    rec.FileName = "";
                    rec.FilePath = "";
                    rec.Config = "";
                    rec.PartType = "";
                    rec.Hierarchy = parentHierarchy + " / (读取异常的组件)";
                    rec.Loaded = false;
                    rec.ReadFailed = true;
                    rec.Note = "组件读取异常：" + ex.Message;
                }

                ctx.Result.Records.Add(rec);

                // 只登记实例路径，**不在这里去重**。
                // 递归本来就是按树走的，同一棵树不会重复访问；
                // 反而在这里按路径去重有风险：万一 GetParent() 取不到父级，
                // 同一子装配的两个实例下的零件会算出相同路径，被误当成"重复"合并掉，
                // 表现出来就是"有些零件扫不出来"。去重只在补扫那一步做。
                if (!string.IsNullOrEmpty(rec.ComponentPath)) ctx.Visited.Add(rec.ComponentPath);

                ctx.Done++;
                if (ctx.Progress != null && (ctx.Done % 20 == 0 || ctx.Done == 1))
                {
                    ctx.Progress(ctx.Done, rec.Name);
                }

                // ---- 尝试下钻 ----
                // 旧版是 if (rec.IsAssembly) 才取子件，一旦"是不是装配体"判断错了，
                // 整棵子树都会被跳过，用户看到的就是"这些零件根本没被检查出来"。
                // 现在不管三七二十一先取一次子件：零件会立刻返回空，几乎不花时间。
                if (ctx.NoDrill) continue;

                object[] kids = TryGetChildren(comp, rec);
                if (kids != null && kids.Length > 0)
                {
                    rec.IsAssembly = true;   // 有子件，一定是装配体（覆盖所有猜测）
                    Walk(kids, depth + 1, rec.Hierarchy, ctx);
                }
            }
        }

        /// <summary>
        /// 第二遍：用平铺列表补齐递归漏掉的组件。
        /// GetComponents(false) 让 SolidWorks 自己把整棵树摊平，不依赖我们的下钻判断，
        /// 所以它是"漏扫"的最后一道保险。返回补进来的条数。
        /// </summary>
        private static int Supplement(IAssemblyDoc asm, string rootTitle, Context ctx)
        {
            object[] all = null;
            try { all = asm.GetComponents(false) as object[]; }
            catch { return 0; }

            if (all == null || all.Length == 0) return 0;

            // 条数已经对得上（且没有空键的组件），没必要再走一遍
            if (all.Length <= ctx.Result.Records.Count && ctx.Visited.Count == ctx.Result.Records.Count)
                return 0;

            int added = 0;

            foreach (object o in all)
            {
                if (ctx.Cancelled != null && ctx.Cancelled()) break;

                IComponent2 c = o as IComponent2;
                if (c == null) continue;

                string key = KeyOf(c);
                if (key.Length == 0) continue;
                if (AlreadyCovered(ctx, key)) continue;
                ctx.Visited.Add(key);

                try
                {
                    int depth = key.Split('/').Length;
                    PartRecord rec = BuildRecord(c, depth, rootTitle, ctx);
                    AddNote(rec, "补扫：递归遍历没覆盖到，已自动补齐");
                    ctx.Result.Records.Add(rec);
                    added++;
                }
                catch
                {
                    // 补扫失败就算了，不能因为一个怪组件让整次扫描失败
                }
            }

            return added;
        }

        /// <summary>
        /// 补扫时判断"这个组件是不是已经进过清单了"。
        ///
        /// 【为什么要多一层判断】GetComponents(false) 在个别版本里会把子装配里的零件
        /// 当成"没有父级"的独立项返回，这时算出来的 key 只剩零件名（"底板-1"），
        /// 跟递归遍历记下的"机架-1/底板-1"对不上，直接按 key 去重就会把同一个零件列两遍。
        /// 所以对"没有 / 的 key"再用路径尾部匹配兜一次。
        /// </summary>
        private static bool AlreadyCovered(Context ctx, string key)
        {
            if (ctx.Visited.Contains(key)) return true;

            if (key.IndexOf('/') < 0)
            {
                foreach (PartRecord r in ctx.Result.Records)
                {
                    string p = r.ComponentPath;
                    if (string.IsNullOrEmpty(p)) continue;
                    if (string.Equals(p, key, StringComparison.OrdinalIgnoreCase)) return true;
                    if (p.EndsWith("/" + key, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 组件去重键。优先用实例路径（同零件多实例也能区分）；
        /// 路径算不出来时退回"名字 + 文件路径"，至少能挡住最常见的重复。
        /// </summary>
        private static string KeyOf(IComponent2 comp)
        {
            if (comp == null) return "";

            string p = ComponentLocator.PathOf(comp);
            if (!string.IsNullOrEmpty(p)) return p;

            string name = "";
            string file = "";
            try { name = comp.Name2; } catch { }
            try { file = comp.GetPathName(); } catch { }

            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(file)) return "";
            return (name == null ? "" : name) + "|" + (file == null ? "" : file);
        }

        /// <summary>把一个组件翻译成一条可显示的记录</summary>
        private static PartRecord BuildRecord(IComponent2 comp, int depth, string parentHierarchy, Context ctx)
        {
            PartRecord rec = new PartRecord();
            rec.Depth = depth;

            string name = "";
            try { name = comp.Name2; }
            catch { /* 极少数虚拟件取不到名字 */ }
            if (string.IsNullOrEmpty(name)) name = "(未命名组件)";

            string path = "";
            try { path = comp.GetPathName(); }
            catch { }
            if (path == null) path = "";

            string cfg = "";
            try { cfg = comp.ReferencedConfiguration; }
            catch { }
            if (cfg == null) cfg = "";
            cfg = cfg.Trim();

            rec.Name = name;
            rec.FilePath = path;
            rec.Config = cfg;
            rec.Hierarchy = parentHierarchy + " / " + name;

            // ---- 记下"在这个配置下它是不是露出来的" ----
            // 这两个状态是按**当前激活配置**算的：扫描开始时若用户指定了配置，库里就是那个配置。
            // 压缩和隐藏分开记，提示文字里能说清"压缩 3 个、隐藏 5 个"，
            // 用户才知道该去处理哪一类（两者的处理方式在 SolidWorks 里不一样）。
            try
            {
                int st = comp.GetSuppression();
                rec.Suppressed = (st == (int)swComponentSuppressionState_e.swComponentSuppressed);
            }
            catch { }

            try
            {
                // Visible 在 COM 签名里是 int（false=0），C# 转过来也是 int，
                // 直接写 !comp.Visible 编译不过
                rec.Hidden = (comp.Visible == 0);
            }
            catch { }


            // ---- 记住"怎么再找到这个组件"，写入属性时要用 ----
            // SolidWorks 没有直接的"实例路径"方法，用 ComponentLocator 从父级一路串出来：
            // 总装-1/机架-2/底板-1，同零件多实例时也不会混淆。
            try { rec.Component = comp; } catch { }
            rec.ComponentPath = ComponentLocator.PathOf(comp);

            if (path.Length == 0)
            {
                // 皮带 / 链条 / 其它虚拟件：没有磁盘文件
                rec.FileName = name;
                AddNote(rec, "虚拟件");
            }
            else
            {
                rec.FileName = SafeFileName(path);
            }

            // ---- 读取【零件类型】属性 ----
            // 先把模型拿到手：判断"是不是装配体"也要用它，
            // 光看文件扩展名不够——虚拟件没有路径，压缩件的路径也可能读不到。
            IModelDoc2 model = SafeGetModel(comp, path, ctx);

            rec.IsAssembly = IsAssemblyComponent(comp, path, model);

            if (model == null)
            {
                rec.Loaded = false;
                rec.PartType = "";
                rec.PropertyExists = false;
                rec.ProbeInfo = "模型没有加载，属性表取不到";
                AddNote(rec, "模型未加载，无法读取属性");
                ctx.Unloaded++;
                AppendDiag(comp, null, cfg, rec, null, ctx);
                return rec;
            }

            rec.Loaded = true;

            PropProbe probe = ProbeProperty(model, rec.FilePath, ctx.PropertyName, ctx);

            rec.PartType = probe.Value;
            rec.PropertyExists = probe.Exists;
            rec.ProbeInfo = DescribeProbe(probe);

            if (!probe.Accessible)
            {
                // 连属性表都没拿到 —— 这不是"没有属性"，必须单独统计，
                // 否则会误导用户去新增一个本来就有的属性。
                rec.ReadFailed = true;
                ctx.ReadFailed++;
                AddNote(rec, "属性表读取失败，无法判断【零件类型】是否存在");
                AppendDiag(comp, model, cfg, rec, probe, ctx);
                return rec;
            }

            if (!probe.Exists) ctx.MissingProp++;
            else if (probe.Value.Length == 0) ctx.EmptyProp++;

            AppendDiag(comp, model, cfg, rec, probe, ctx);
            return rec;
        }

        #region 诊断文件

        /// <summary>
        /// 记一行诊断：这个零部件到底问了哪些作用域、SolidWorks 返回了什么。
        ///
        /// 【为什么要在插件里写诊断】
        /// "查不出来/写不进去"这类问题，只靠界面上的"未填写"三个字完全无法定位 ——
        /// 是组件没遍历到？模型没加载？属性名不叫这个？属性在哪个配置下？
        /// 把原始返回值全部落成文本，用户点一次就能把现场数据拿出来。
        /// </summary>
        private static void AppendDiag(IComponent2 comp, IModelDoc2 model, string cfg, PartRecord rec,
                                       PropProbe probe, Context ctx)
        {
            // 超大装配体：只保留前 40 万字符，避免诊断文件过大
            if (ctx.Diag.Length > 400000) return;

            ctx.DiagNo++;

            string sup = "?";
            try { sup = comp.GetSuppression().ToString(); }
            catch { }

            // 诊断只输出文档级（「自定义」）的信息 —— 插件现在只认这一个格子，
            // 把「配置特定」的内容也印出来只会让人误以为它还在参考那些值。
            string namesDoc = "<未查>";
            string vDoc = "";

            if (model != null)
            {
                if (probe != null)
                {
                    namesDoc = probe.NamesDump;
                    vDoc = probe.Value;
                }
                else
                {
                    // 正常扫描不会走到这里；保留兜底，保证诊断字段仍然有值。
                    ScopeRead b = ReadScope(model, "", ctx.PropertyName);
                    namesDoc = b.NamesDump;
                    vDoc = b.Value;
                }
            }

            ctx.Diag.Append(ctx.DiagNo).Append('\t')
                .Append(rec.Name).Append('\t')
                .Append(rec.FilePath).Append('\t')
                .Append(cfg).Append('\t')
                .Append(rec.IsAssembly ? "ASM" : "PART").Append('\t')
                .Append("sup=").Append(sup).Append('\t')
                .Append(model == null ? "NO_MODEL" : "model_ok").Append('\t')
                .Append("exists=").Append(probe != null && probe.Exists ? "1" : "0").Append('\t')
                .Append("value=").Append(probe == null ? "" : probe.Value).Append('\t')
                .Append("vDoc=").Append(vDoc).Append('\t')
                .Append("namesDoc=[").Append(namesDoc).Append("]\t")
                .Append("configs=[").Append(ConfigList(rec.FilePath, model, ctx)).Append(']')
                .Append("\r\n");
        }

        /// <summary>
        /// 模型的全部配置名，逗号分隔。
        /// 配置列表取决于磁盘上的模型文件，与组件实例无关，所以按文件路径缓存。
        /// </summary>
        private static string ConfigList(string filePath, IModelDoc2 model, Context ctx)
        {
            if (model == null) return "";

            if (!string.IsNullOrEmpty(filePath))
            {
                string cached;
                if (ctx != null && ctx.ConfigListCache.TryGetValue(filePath, out cached))
                    return cached;
            }

            string result = "";
            try
            {
                string[] names = ToStringArray(model.GetConfigurationNames());
                if (names != null) result = string.Join(",", names);
            }
            catch
            {
                result = "";
            }

            if (!string.IsNullOrEmpty(filePath) && ctx != null)
                ctx.ConfigListCache[filePath] = result;

            return result;
        }

        /// <summary>把诊断写到桌面，返回文件路径（失败返回空字符串）</summary>
        private static string WriteDiagFile(ScanResult result, Context ctx)
        {
            string dir = "";
            // 注意：这里必须写全 System.Environment。
            // SolidWorks.Interop.sldworks 命名空间里也有一个 Environment 类型，
            // 直接写 Environment 会被编译器判成"两个命名空间都有这个名字"，报 CS0104 歧义。
            try { dir = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory); }
            catch { }
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir))
                dir = System.IO.Path.GetTempPath();

            string file = System.IO.Path.Combine(dir, "ConvenientToolbox-诊断.txt");

            try
            {
                // 直接一次性写文件，避免再把整套诊断复制成第二个 StringBuilder 和最终 string。
                // Encoding.UTF8 与原来的 File.WriteAllText(..., Encoding.UTF8) 一致，文件内容不变。
                using (System.IO.StreamWriter writer = new System.IO.StreamWriter(file, false, Encoding.UTF8))
                {
                    writer.WriteLine("=== ConvenientToolbox 扫描诊断 ===");
                    writer.WriteLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    writer.WriteLine("文档: " + result.DocumentTitle);
                    writer.WriteLine("路径: " + result.DocumentPath);
                    writer.WriteLine("零部件总数: " + result.Records.Count + "（补扫 " + result.Supplemented + "）");
                    writer.WriteLine("属性不存在: " + result.MissingProperty +
                                     "   值为空: " + result.EmptyProperty +
                                     "   模型未加载: " + result.UnloadedParts +
                                     "   属性表读取失败: " + result.ReadFailed);
                    writer.WriteLine();
                    writer.WriteLine("说明：插件只读文档级（属性对话框的「自定义」选项卡），不看「配置特定」。");
                    writer.WriteLine("列: 序号\t名称\t文件路径\t引用配置\t类型\t压缩\t模型\texists(自定义里有没有)\tvalue(读到的值)\tvDoc(自定义的值)\tnamesDoc(自定义的属性名列表)\tconfigs");
                    writer.Write(ctx.Diag);
                }
                return file;
            }
            catch
            {
                return "";
            }
        }

        #endregion

        /// <summary>往备注里追加一句话，已有内容则用分号隔开</summary>
        private static void AddNote(PartRecord rec, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            rec.Note = string.IsNullOrEmpty(rec.Note) ? text : rec.Note + "；" + text;
        }

        /// <summary>
        /// 判断一个组件是不是装配体（要不要尝试下钻、要不要还原）。
        ///
        /// 【为什么不能只看扩展名】
        /// 旧版写的是 path.EndsWith(".SLDASM")，一旦路径读不到（压缩件、虚拟子装配、
        /// 某些轻化状态），就会被当成普通零件 → **不再往下钻**，
        /// 它里面几十个零件全部漏扫。所以加了模型类型和"有无子件"两级兜底。
        /// 注意：真正的下钻在 Walk 里是无条件尝试的，这里的结果只用于
        /// "该不该为它强制还原"和界面上的「子装配体」统计。
        /// </summary>
        private static bool IsAssemblyComponent(IComponent2 comp, string path, IModelDoc2 model)
        {
            if (path.Length > 3 && path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase)) return true;

            // 第二级：看模型文档的真实类型。不能用 IModelDoc2.GetType()——
            // 那个在 C# 里会撞上 object.GetType()，返回的是 System.Type。用接口转换最稳。
            if (model != null)
            {
                if (model as IAssemblyDoc != null) return true;
                if (model as IPartDoc != null) return false;
            }

            // 第三级：能取到子组件的一定是装配体
            try
            {
                object[] kids = comp.GetChildren() as object[];
                if (kids != null && kids.Length > 0) return true;
            }
            catch { }

            return false;
        }

        /// <summary>
        /// 取组件对应的模型文档。
        ///
        /// 【压缩件绝不 SetSuppression2】用户报过：检查一遍总装，原本压着的零件全被解压了。
        /// 那是这里"还原一下再读"造成的 —— 省事，但改了用户的装配体，一保存就写回硬盘。
        /// 压缩件改走 OpenAlone：单独打开这个文件读属性，读完关掉，装配体状态一个字节都不动。
        ///
        /// 【轻化件仍然还原一次】只是内存里的加载状态，GetModelDoc2() 一般直接就拿得到；
        /// 真拿不到才走还原这条老路（不会影响压缩件）。
        /// </summary>
        private static IModelDoc2 SafeGetModel(IComponent2 comp, string path, Context ctx)
        {
            IModelDoc2 model = null;
            try { model = comp.GetModelDoc2() as IModelDoc2; }
            catch { }

            if (model != null) return model;

            // ---- 压缩件：一步都不许动装配体 ----
            if (IsSuppressed(comp)) return OpenAlone(path, ctx);

            // ---- 其他原因取不到（典型是轻化）：还原一次再取 ----
            // 注意：即使 SetSuppression2 抛异常，也要再试一次取模型 ——
            // 有些零件已经被别的操作还原了，这一取就能拿到。
            try
            {
                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            }
            catch
            {
            }

            try { model = comp.GetModelDoc2() as IModelDoc2; }
            catch { model = null; }

            if (model != null) return model;

            return OpenAlone(path, ctx);
        }

        /// <summary>组件是不是被压缩了（读不到就当作"不是"，免得本该还原的件读不到属性）</summary>
        private static bool IsSuppressed(IComponent2 comp)
        {
            try
            {
                return comp.GetSuppression() == (int)swComponentSuppressionState_e.swComponentSuppressed;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 单独打开一份文件来读属性 —— 专给压缩件用。
        ///
        /// 【为什么不干脆跳过压缩件】跳过的话它的【零件类型】读不到，计划里会掉进「未分类」，
        /// 用户还得手动去改一份本来就填好的属性。打开文件读一下，两个问题都省了。
        ///
        /// 【为什么不用 comp.SetSuppression2】那是解开压缩，等于改用户的装配体。
        /// OpenDoc6 打开的是同一个磁盘文件，跟装配体里那个组件没有父子关系。
        ///
        /// 【三条纪律】
        ///   1. 用户本来就开着的文档，直接用，**后面绝不去关它**；
        ///   2. 我们自己打开的登记进 TempDocs，扫描结束统一 CloseDoc（见 Scan 末尾），
        ///      关完还要把前台还给原来那个文档；
        ///   2b. 打开前先 `DocumentVisible(false, 类型)`，打开后立刻恢复 ——
        ///      否则用户会看到零件窗口"闪一下"；
        ///   3. 打不开就算了，返回 null 让它走"模型未加载"，绝不为了读属性去改装配体。
        /// </summary>
        private static IModelDoc2 OpenAlone(string path, Context ctx)
        {
            if (ctx == null || ctx.App == null || string.IsNullOrEmpty(path)) return null;

            bool exists = false;
            try { exists = System.IO.File.Exists(path); }
            catch { }
            if (!exists) return null;

            // 子装配不打开：一个压缩的大家伙单独打开，等于把整棵子树再加载一遍，
            // 慢且没有任何收益 —— 装配体进哪个文件夹由"在第几级"决定，不看【零件类型】。
            // 它内部的零件本来就扫不到，检查项会提示用户自己解除压缩。
            if (path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase)) return null;

            // 用户已经自己打开了这个文件：直接用，不登记、不关闭
            try
            {
                IModelDoc2 open = ctx.App.GetOpenDocumentByName(path) as IModelDoc2;
                if (open != null) return open;
            }
            catch { }

            // 记下前台是谁：OpenDoc6 会把新开的文档顶到前面，关掉之后得把前台还回去
            try
            {
                IModelDoc2 prev = ctx.App.ActiveDoc as IModelDoc2;
                if (prev != null) ctx.PrevActiveTitle = prev.GetTitle();
            }
            catch { }

            int errs = 0;
            int warns = 0;
            int docType = DocTypeOf(path);

            IModelDoc2 doc = null;

            // ---- 关键：这一次打开不许弹窗口 ----
            // swOpenDocOptions_Silent 只"不弹对话框"，窗口照样会出现一瞬 ——
            // 用户看到的就是"检查的时候有个零件窗口闪了一下"。
            // DocumentVisible(false, 类型) 是"新文档加载时不显示"的开关，打开前先关掉它。
            //
            // 这是**全局开关**（按文档类型生效），必须在 finally 里恢复：
            // 留着 false，用户之后自己打开零件就会是"看不见"的状态 ——
            // 而且文档明确说了，用 false 打开的文件没法再用 IModelDoc2.Visible 显示回来。
            bool hidden = false;
            try
            {
                try
                {
                    ctx.App.DocumentVisible(false, docType);
                    hidden = true;
                }
                catch { }

                try
                {
                    doc = ctx.App.OpenDoc6(path, docType,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                            "", ref errs, ref warns) as IModelDoc2;
                }
                catch { doc = null; }
            }
            finally
            {
                if (hidden)
                {
                    try { ctx.App.DocumentVisible(true, docType); }
                    catch { }
                }
            }

            if (doc == null) return null;

            // 登记，扫描全部结束后统一关掉（见 Scan 里的 CloseTempDocs）。
            // 不在遍历途中关：关一个文档会让装配体重建，很可能把后面还要用的组件指针弄失效 ——
            // 这个项目在 COM 指针上已经吃过一次大亏。ConfigGenerator 也是"收尾统一关"。
            ctx.TempDocs.Add(path);
            return doc;
        }

        /// <summary>按扩展名判断文档类型（OpenDoc6 必须给对，给错直接失败）</summary>
        private static int DocTypeOf(string path)
        {
            if (path == null) path = "";

            if (path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase))
                return (int)swDocumentTypes_e.swDocASSEMBLY;

            if (path.EndsWith(".SLDDRW", StringComparison.OrdinalIgnoreCase))
                return (int)swDocumentTypes_e.swDocDRAWING;

            return (int)swDocumentTypes_e.swDocPART;
        }

        /// <summary>关掉本次扫描为读属性而单独打开的文件（用户原本开着的不在清单里）</summary>
        private static void CloseTempDocs(Context ctx)
        {
            if (ctx == null || ctx.App == null || ctx.TempDocs.Count == 0) return;

            foreach (string path in ctx.TempDocs)
            {
                try { ctx.App.CloseDoc(path); }
                catch { }
            }

            ctx.TempDocs.Clear();

            // 把前台还给原来那个文档（一般是总装）。
            // 不还的话，某些情况下 ActiveDoc 会变成 null，界面上看着"没打开任何文档"，
            // 后续"生成计划 / 开始执行"都会因为找不到当前文档而拒绝干活。
            if (!string.IsNullOrEmpty(ctx.PrevActiveTitle))
            {
                int err = 0;
                try { ctx.App.ActivateDoc2(ctx.PrevActiveTitle, true, ref err); }
                catch { }

                ctx.PrevActiveTitle = "";
            }
        }

        /// <summary>
        /// 取子组件。轻化子装配常常返回空，这时才还原一次。
        ///
        /// 【重要】只有"已经认定是装配体"的情况下才做强制还原。
        /// 对每个普通零件都去 SetSuppression2，会把整个装配体全部彻底还原，
        /// 既慢又会改动用户原本的轻化状态。
        ///
        /// 【压缩的子装配：一个都不许碰】以前这里也会 SetSuppression2，结果检查一遍总装，
        /// 压缩的子装配连同整棵子树全被解开了。现在压缩件直接返回空，
        /// 只留一条说明 —— 它的内部零件确实数不到，但用户点一下"解除压缩"就能重查，
        /// 而解压这件事不能由插件替他做。
        /// </summary>
        private static object[] TryGetChildren(IComponent2 comp, PartRecord rec)
        {
            object[] kids = null;
            try { kids = comp.GetChildren() as object[]; }
            catch { }

            if (kids != null && kids.Length > 0) return kids;

            if (!rec.IsAssembly) return kids;   // 普通零件没有子件是正常的，不用还原

            // 被压缩的子装配：不解压、不下钻。压缩状态是用户自己设的，
            // 为了"多扫几个零件"就把它解开，代价太大（保存后写回硬盘，用户还不一定发现）。
            if (IsSuppressed(comp))
            {
                AddNote(rec, "子装配被压缩，内部零件没有展开（插件不会替你解压）");
                return kids;
            }

            try
            {
                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                kids = comp.GetChildren() as object[];
            }
            catch
            {
                kids = null;
            }

            if (kids == null || kids.Length == 0) AddNote(rec, "子装配未展开，内部零件可能没扫到");

            return kids;
        }

        /// <summary>
        /// 读取【零件类型】—— **只读文档级**（属性对话框里的「自定义」选项卡）。
        ///
        /// 【规则】用户明确要求：零件类型只认「自定义」里的那一项，
        /// **完全不管「配置特定」里的任何属性**。
        ///
        /// 【为什么这样反而更对】
        /// SolidWorks 的属性有两个格子：文档级（「自定义」）和配置特定（「配置特定」）。
        /// 以前插件两个格子都翻，结果同一份数据可能两处各有一份、值还不一样：
        /// 用户在「自定义」里看到空白，插件却从「配置特定」读到了值，判定"填了"，
        /// 于是不列出来 —— 用户就会说"这个零件明明没填，你查不出来"。
        /// 现在只认一个格子：**「自定义」里有什么就是什么**，看到空白就是没填。
        ///
        /// 读取时用的 API 是 get_CustomPropertyManager("")，空字符串代表文档级。
        /// </summary>
        private static PropProbe ProbeProperty(IModelDoc2 model, string filePath,
                                               string propertyName, Context ctx)
        {
            PropProbe probe = new PropProbe();

            // 缓存键不带配置名：只读文档级，同一个零件文件不管被引用多少次、
            // 引用的配置是什么，结论完全一样。
            string cacheKey = null;
            if (!string.IsNullOrEmpty(filePath))
            {
                cacheKey = filePath;
                PropProbe cached;
                if (ctx.ProbeCache.TryGetValue(cacheKey, out cached)) return cached;
            }

            ScopeRead s = ReadScope(model, "", propertyName);

            probe.Accessible = s.Accessible;
            probe.Exists = s.HasName;
            probe.Value = s.Value;
            probe.NamesDump = s.NamesDump;

            if (cacheKey != null) ctx.ProbeCache[cacheKey] = probe;
            return probe;
        }

        /// <summary>
        /// 只读"这个文档自己"的【零件类型】（文档级）。
        ///
        /// 配置整理要判断"这个装配体是不是整体件"（类型不是「装配体」），
        /// 那需要不经过扫描、直接问文档。复用同一套读取逻辑，避免两处判断口径不一致
        /// （Get4 把属性名当值返回这个坑在 ReadScope 里已经挡过了）。
        /// </summary>
        public static string ReadOwnType(IModelDoc2 doc, string propertyName)
        {
            if (doc == null) return "";

            try
            {
                ScopeRead s = ReadScope(doc, "", propertyName);
                if (!s.HasName) return "";
                return (s.Value == null ? "" : s.Value.Trim());
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 真正调一次 SolidWorks API，读一个作用域。
        ///
        /// 【Get4 的返回值不能当"属性是否存在"用】
        /// 它只代表"这次调用读到没读到"，属性存在但值为空时不同版本返回值并不一致。
        /// 更坑的是：部分版本里属性不存在时会把**属性名本身**当值返回，
        /// 于是"没有零件类型"的零件会读出一个「零件类型」字符串 —— 这里必须挡掉。
        /// 所以值走 Get4，存在性单独走 GetNames 核对属性名列表。
        /// </summary>
        private static ScopeRead ReadScope(IModelDoc2 model, string scope, string propertyName)
        {
            ScopeRead r = new ScopeRead();
            r.Accessible = false;
            r.HasName = false;
            r.Value = "";

            ICustomPropertyManager cpm = null;
            try
            {
                IModelDocExtension ext = model.Extension;
                if (ext == null) return r;

                cpm = ext.get_CustomPropertyManager(scope == null ? "" : scope);
            }
            catch
            {
                return r;
            }

            if (cpm == null) return r;

            r.Accessible = true;     // 属性表拿到了，后面读不到值也能给出可信结论

            // 先取"属性名列表"：这是唯一可靠的"存不存在"判据。
            // 顺便把原始列表抄下来写进诊断文件 —— 出问题时能直接看到 SolidWorks 返回了什么。
            try
            {
                string[] names = ToStringArray(cpm.GetNames());
                if (names != null)
                {
                    r.NamesDump = string.Join(",", names);

                    foreach (string n in names)
                    {
                        if (n == null) continue;
                        if (TextEq(n, propertyName)) { r.HasName = true; break; }
                    }
                }
            }
            catch (Exception ex)
            {
                r.NamesDump = "<GetNames 异常:" + ex.Message + ">";
            }

            string val = "";

            // UseCached=false 取最新值；个别情况（刚改完还没保存）拿不到，再读一次缓存值
            try
            {
                string a = "";
                string b = "";
                if (cpm.Get4(propertyName, false, out a, out b)) val = a;
            }
            catch { }

            if (string.IsNullOrEmpty(val))
            {
                try
                {
                    string a = "";
                    string b = "";
                    if (cpm.Get4(propertyName, true, out a, out b)) val = a;
                }
                catch { }
            }

            val = val == null ? "" : val.Trim();

            // 兜底：有些版本属性不存在时把属性名当值吐回来，必须当成"空"
            if (TextEq(val, propertyName)) val = "";

            if (val.Length > 0)
            {
                r.Value = val;
                r.HasName = true;    // 读到了值，属性必然存在
            }

            return r;
        }

        /// <summary>
        /// 给「说明」列用的一句话：这个零部件的【零件类型】在「自定义」选项卡里到底是什么状态。
        /// 现在只有三种结论，不会再出现"值来自配置 X"这种让人困惑的说法。
        /// </summary>
        private static string DescribeProbe(PropProbe probe)
        {
            if (!probe.Accessible)
                return "属性表读取失败（文档级「自定义」没问到）";

            if (!probe.Exists)
                return "「自定义」里没有【零件类型】这一项";

            if (probe.Value.Length == 0)
                return "「自定义」里有【零件类型】，但值是空的";

            return "";
        }

        /// <summary>
        /// 从完整路径里取文件名。路径为空或取不到时返回空字符串，绝不抛异常。
        /// 界面上只显示文件名，完整路径写到诊断文件里，清单看着才不挤。
        /// </summary>
        private static string SafeFileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try { return System.IO.Path.GetFileName(path); }
            catch { return path; }
        }

        /// <summary>
        /// 把 SolidWorks 返回的"字符串数组"统一转成 string[]。
        /// 【为什么要这么麻烦】Interop 里这类返回值声明成 object（有时是 string[]，
        /// 有时是 object[]），直接强转 string[] 会在某些版本上炸掉，所以两种都试一次。
        /// 返回 null 表示"一个都没拿到"，调用方按"没有属性名"处理。
        /// </summary>
        private static string[] ToStringArray(object value)
        {
            if (value == null) return null;

            string[] direct = value as string[];
            if (direct != null) return direct;

            object[] loose = value as object[];
            if (loose == null) return null;

            string[] result = new string[loose.Length];
            for (int i = 0; i < loose.Length; i++)
            {
                result[i] = loose[i] == null ? null : loose[i].ToString();
            }
            return result;
        }

        /// <summary>
        /// 属性名 / 属性值的比较：忽略大小写与首尾空格。
        /// SolidWorks 的属性名允许中文、允许改大小写，直接 == 比容易漏。
        /// </summary>
        private static bool TextEq(string a, string b)
        {
            if (a == null) a = "";
            if (b == null) b = "";

            // 写全 System.StringComparison：本文件 using 了 SolidWorks.Interop.sldworks，
            // 凡是 .NET 的公共类型名一律全限定，避免再出现 CS0104 那种歧义。
            return string.Compare(a.Trim(), b.Trim(), System.StringComparison.OrdinalIgnoreCase) == 0;
        }

        #endregion
    }
}
