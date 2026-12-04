using System;
using System.Collections.Generic;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 检查项④：轻化 / 压缩的组件。
    ///
    /// 【为什么要单独查这个】状态本身**不阻碍移动**（轻化/压缩件的文件好好躺在磁盘上，
    /// 路径和引用都没变，照样能搬）。它影响的是"我们看清楚装配体里到底有什么"：
    ///   · 轻化件的模型没加载 → 属性读不到。但扫描器为读属性已经临时还原过它，
    ///     所以实际上类型是读得到的，这条只做告知（Info）；
    ///   · 压缩件在装配树里是"灰的"，有些遍历接口会直接跳过它和它的子件 →
    ///     整棵子树可能根本没进扫描结果，计划会漏件。这条才需要处理（Warn）。
    ///
    /// 【为什么查的是快照，不是现场】见 FileCheckContext.SuppressionSnapshot 的注释 ——
    /// 扫描器为了读属性已经把轻化件还原了，现场查永远是 0。
    /// </summary>
    public class FileCheckSuppression : IFileCheck
    {
        public string Name
        {
            get { return "轻化/压缩"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            int light = (int)swComponentSuppressionState_e.swComponentLightweight;
            int supp = (int)swComponentSuppressionState_e.swComponentSuppressed;

            try
            {
                foreach (PartRecord r in ctx.Records)
                {
                    int state = -1;

                    // 先查扫描前的快照，快照里没有（极少数补扫出来的组件）再问现场
                    if (!string.IsNullOrEmpty(r.ComponentPath) &&
                        ctx.SuppressionSnapshot != null &&
                        ctx.SuppressionSnapshot.ContainsKey(r.ComponentPath))
                    {
                        state = ctx.SuppressionSnapshot[r.ComponentPath];
                    }
                    else
                    {
                        state = LiveState(r);
                    }

                    if (state != light && state != supp) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Category = state == light ? "轻化" : "压缩";
                    it.Target = r.Name;
                    it.FilePath = r.FilePath == null ? "" : r.FilePath;

                    if (state == light)
                    {
                        // 轻化不影响搬运：文件好好躺在磁盘上，位置和引用都没变。
                        // 扫描时 PartScanner 已经为了读属性把它临时还原过，所以类型读得到、计划也正常。
                        // 这条只作告知，不需要用户做任何事 —— 所以是 Info 而不是 Warn，
                        // 给一个"必须处理"的级别只会让人白白去找那个已经不存在的按钮。
                        it.Severity = FileCheckSeverity.Info;
                        it.Message = "这个组件是轻化状态。它不影响移动：文件在磁盘上的位置、装配体里存的引用都没变，" +
                                     "扫描时也已经临时还原过它，【零件类型】读得到，计划里按正常零件处理。";
                        it.FixHint = "无需处理";
                    }
                    else
                    {
                        // 压缩是另一回事：它自己、尤其是它内部的零件可能整棵子树都没进扫描结果，
                        // 计划会漏掉它们。文件本身照样能搬，问题是"压根没被看见"。
                        it.Severity = FileCheckSeverity.Warn;
                        it.Message = "这个组件被压缩了。文件本身一样能搬，但它（以及它内部的零件）可能没被扫描到，" +
                                     "计划里会漏掉它们。想让它们一起参与整理，先在装配树上解除压缩，再重新检查一次。";
                        it.FixHint = "在装配树上解除压缩";
                    }
                    issues.Add(it);
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }

        /// <summary>现场问一次抑制状态；拿不到返回 -1（当成"正常"，不误报）</summary>
        private static int LiveState(PartRecord r)
        {
            try
            {
                IComponent2 comp = r.Component as IComponent2;
                if (comp == null) return -1;

                return comp.GetSuppression();
            }
            catch
            {
                return -1;
            }
        }
    }

    /// <summary>
    /// 检查项⑤：Toolbox 标准件。
    ///
    /// 【为什么默认不搬】Toolbox 件（螺栓、轴承、型材）的文件不属于这个项目，
    /// 它们在 SolidWorks 的公共库里，几百个项目共用同一份。
    /// 一旦被复制进项目目录，会出现两个问题：
    ///   · 别人打开你的项目，这些件变成了"项目内文件"，改一个尺寸会影响一堆项目；
    ///   · Pack and Go 时会连带复制几十上百个标准件，目录立刻臃肿。
    ///
    /// 【所以要给一条"主动带走"的路】项目要整体发给别人、或者要归档时，标准件必须跟着走。
    /// 这件事不能自动做（会把公共库的东西复制得到处都是），只能由用户在检查结果里点
    /// 「一键保存虚拟/Toolbox 文件」显式要求 —— 那时候才复制到父装配体目录并改引用。
    /// </summary>
    public class FileCheckToolbox : IFileCheck
    {
        public string Name
        {
            get { return "Toolbox 件"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            try
            {
                HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (PartRecord r in ctx.Records)
                {
                    string path = r.FilePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!reported.Add(path)) continue;

                    bool isToolbox = DetectToolbox(ctx, r, path);

                    // 结论存进公共缓存：规划器决定"搬不搬"、保存动作决定"复制不复制"都读它。
                    // 三个地方各判一次、判法还不一样，是前几版最典型的自相矛盾来源。
                    FileCheckUtil.RememberToolbox(path, isToolbox);

                    if (!isToolbox) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Severity = FileCheckSeverity.Info;
                    it.Category = "Toolbox 件";
                    it.Target = FileCheckUtil.FileNameOf(path);
                    it.FilePath = path;
                    it.Message = "这是 Toolbox 标准件。按默认规则整理时会跳过它（不复制、不移动），" +
                                 "装配体继续指向 Toolbox 库。如果这个项目要整体交给别人、" +
                                 "希望标准件也跟着走，点下方「一键保存虚拟/Toolbox 文件」" +
                                 "把它复制到父装配体目录并改掉引用。";
                    it.FixHint = "";
                    issues.Add(it);
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }

        /// <summary>
        /// 判定一个文件是不是 Toolbox 标准件。
        ///
        /// 【第一判据是 SolidWorks 自己】`IModelDocExtension.ToolboxPartType` 返回
        /// `swToolBoxPartType_e`：0 不是、1 标准件、2 从 Toolbox 复制出来的件。
        ///
        /// 【为什么必须用 API，不能只看路径】老版本用路径特征（含 `\Toolbox\`、`\SOLIDWORKS Data\`）
        /// 判断，结果用户把库装在 `D:\标准件库\GB\` 这种自定义目录时，一件都查不出来。
        /// Toolbox 的安装位置是用户随便填的，只有 SolidWorks 自己知道哪个文件属于库。
        ///
        /// 【2 号（复制件）不算】那类文件已经被用户复制到项目里、可能改过尺寸，
        /// 属于项目文件，应该跟着项目一起搬 —— 把它当库件跳过，用户会丢件。
        ///
        /// 【读不到才退回路径特征】轻化/压缩件没加载，API 拿不到；这时候路径判断仍有价值。
        /// </summary>
        private static bool DetectToolbox(FileCheckContext ctx, PartRecord r, string path)
        {
            int type = ReadToolboxType(ctx, r, path);

            if (type == (int)swToolBoxPartType_e.swToolboxStandardPart) return true;

            // API 给了明确答案（0 = 不是，2 = 复制件）就信它，不再拿路径去猜
            if (type >= 0) return false;

            return FileCheckUtil.LooksLikeToolbox(path);
        }

        /// <summary>
        /// 读一个文件的 ToolboxPartType，读不到返回 -1。
        ///
        /// 【为什么要两次尝试】轻化件的 `IComponent2.GetModelDoc2()` 可能返回 null，
        /// 但这个文件其实已经在内存里（被装配体加载着）。这时候按路径向 ISldWorks 再要一次文档，
        /// 往往还能拿到 —— 少一次误判，就少一件标准件被误搬进项目目录。
        /// </summary>
        private static int ReadToolboxType(FileCheckContext ctx, PartRecord r, string path)
        {
            IModelDoc2 model = null;

            try
            {
                IComponent2 comp = r.Component as IComponent2;
                if (comp != null) model = comp.GetModelDoc2() as IModelDoc2;
            }
            catch
            {
                model = null;
            }

            if (model == null && ctx.App != null)
            {
                try { model = ctx.App.GetOpenDocumentByName(path) as IModelDoc2; }
                catch { model = null; }
            }

            if (model == null) return -1;

            try
            {
                // 走接口变量而不是具体类：互操作程序集里 ModelDocExtension 是 coclass，
                // 直接 .ToolboxPartType 有时会落到类上而不是接口上，编译/运行都不稳。
                IModelDocExtension ext = model.Extension;
                if (ext == null) return -1;

                return ext.ToolboxPartType;
            }
            catch
            {
                return -1;
            }
        }
    }

    /// <summary>
    /// 检查项⑥：只读文件。
    ///
    /// 【为什么提前说】整理本身不改文件内容，只读不会挡住复制；
    /// 但如果是移动模式（要删源），只读文件删不掉，会卡在最后一步 ——
    /// 那时候已经复制了一大堆文件，进退两难。提前报出来，让用户先去掉只读。
    /// </summary>
    public class FileCheckReadOnly : IFileCheck
    {
        public string Name
        {
            get { return "只读"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            try
            {
                HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (PartRecord r in ctx.Records)
                {
                    string path = r.FilePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!reported.Add(path)) continue;
                    if (!FileCheckUtil.Exists(path)) continue;      // 缺文件的由②报

                    bool readOnly = false;
                    try
                    {
                        System.IO.FileAttributes attr = System.IO.File.GetAttributes(path);
                        readOnly = (attr & System.IO.FileAttributes.ReadOnly) == System.IO.FileAttributes.ReadOnly;
                    }
                    catch { continue; }                              // 读不到属性就别猜

                    if (!readOnly) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Severity = FileCheckSeverity.Warn;
                    it.Category = "只读";
                    it.Target = FileCheckUtil.FileNameOf(path);
                    it.FilePath = path;
                    it.Message = "这个文件是只读的。复制不受影响，但移动模式下删源会失败。" +
                                 "如果打算用移动模式，请先去掉只读属性。";
                    it.FixHint = "去掉只读";
                    issues.Add(it);
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }
    }

    /// <summary>
    /// 检查项⑦：外部参考（上下文参考 / 派生件）。
    ///
    /// 【为什么这条要"尽力而为"】SolidWorks 没有"谁引用了这个零件"的可靠反向查询，
    /// 能用的只有 GetDocumentDependencies2（查**一个文件**依赖了谁）。
    /// 它会把装配体、派生零件、镜像件的外部引用都列出来，但也会列出一些
    /// 我们并不关心的依赖。所以这里只统计"除了它自己以外还有几个依赖"，
    /// 报成 Info 让用户知道"这一件带着上下文关系，动它之前想一下"，
    /// **不**给结论、**不**影响任何动作。
    ///
    /// 【宁可不报，不可瞎报】查不到（接口异常、返回空）就什么都不说。
    /// 一条假警告会让用户对整个检查清单失去信任。
    /// </summary>
    public class FileCheckExternalRef : IFileCheck
    {
        /// <summary>
        /// 最多查多少个文件。超过就整体跳过 —— 每个文件一次 COM 调用，
        /// 实测一个文件几毫秒到十几毫秒，300 个件就是 1~4 秒，用户会以为程序卡死。
        /// </summary>
        private const int MaxProbe = 200;

        public string Name
        {
            get { return "外部参考"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            ISldWorks app = ctx.App;
            if (app == null) return;

            try
            {
                if (ctx.Records.Count > MaxProbe)
                {
                    FileCheckIssue skip = new FileCheckIssue();
                    skip.Severity = FileCheckSeverity.Info;
                    skip.Category = "外部参考";
                    skip.Target = "";
                    skip.FilePath = "";
                    skip.Message = "零部件超过 " + MaxProbe + " 个，为避免卡顿，本次跳过了外部参考检查。" +
                                   "其它检查项不受影响，整理计划也不受它影响（这条只是告知）。";
                    skip.FixHint = "";
                    issues.Add(skip);
                    return;
                }

                HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int hits = 0;

                foreach (PartRecord r in ctx.Records)
                {
                    string path = r.FilePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!reported.Add(path)) continue;
                    if (!FileCheckUtil.Exists(path)) continue;

                    string[] deps = DependenciesOf(app, path);
                    if (deps == null || deps.Length == 0) continue;

                    // 第一个元素通常是文件自己，去掉它再数
                    List<string> others = new List<string>();
                    foreach (string d in deps)
                    {
                        if (string.IsNullOrEmpty(d)) continue;
                        if (string.Equals(d, path, StringComparison.OrdinalIgnoreCase)) continue;
                        others.Add(d);
                    }

                    if (others.Count == 0) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Severity = FileCheckSeverity.Info;
                    it.Category = "外部参考";
                    it.Target = FileCheckUtil.FileNameOf(path);
                    it.FilePath = path;
                    it.Message = "这一件在磁盘上还依赖另外 " + others.Count + " 个文件（上下文参考/派生件）。" +
                                 "整理后这些关系仍然有效，但如果要单独把这一件发给别人，记得连依赖一起打包。";
                    it.FixHint = "";
                    issues.Add(it);

                    // 最多报 30 条：再多就变成噪音，反而盖住真正要处理的问题
                    if (++hits >= 30) break;
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }

        /// <summary>
        /// 查一个文件的依赖清单。
        /// 参数：Traverse=false（只看直接依赖）、Search=false（不去搜索缺失的引用）、
        /// AddReadOnlyInfo=false（不要"路径/只读标志"成对返回，只要路径）。
        /// </summary>
        private static string[] DependenciesOf(ISldWorks app, string path)
        {
            try
            {
                object raw = app.GetDocumentDependencies2(path, false, false, false);
                if (raw == null) return null;

                string[] direct = raw as string[];
                if (direct != null) return direct;

                object[] loose = raw as object[];
                if (loose == null) return null;

                string[] result = new string[loose.Length];
                for (int i = 0; i < loose.Length; i++)
                {
                    result[i] = loose[i] == null ? "" : loose[i].ToString();
                }
                return result;
            }
            catch
            {
                // 查不到就当"没有信息"，绝不猜
                return null;
            }
        }
    }
}
