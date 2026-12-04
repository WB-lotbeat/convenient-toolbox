using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 一次引用校验的结果。
    ///
    /// 【为什么要把"目标外"分成两类】校验最容易犯的错是"不在目标目录里就算失败"。
    /// 但 Toolbox 标准件本来就应该待在公共库里 —— 那是正确状态，报成失败会让用户
    /// 每次整理都被一堆红字吓到。所以分成：
    ///   · StillInSource：还指着**源目录** → 引用根本没被重写，这是真失败，必须中止；
    ///   · External：指着目标目录以外的其它地方（Toolbox 库、共享盘）→ 正常，只记账。
    /// </summary>
    public class FileOrgVerifyResult
    {
        /// <summary>整体是否通过（打开了、没有缺件、没有还指着源目录的）</summary>
        public bool Success { get; set; }

        /// <summary>目标总装有没有成功打开</summary>
        public bool Opened { get; set; }

        /// <summary>
        /// 打开目标总装时，SolidWorks 返回的是**另一份同名文档**（源总装还开着，被当成了同一个）。
        /// 这种情况不是"校验没通过"，而是"根本没能校验"。调用方应当关掉源总装再试一次。
        /// </summary>
        public bool NeedsSourceClosed { get; set; }

        /// <summary>人能读的结论</summary>
        public string Message { get; set; }

        /// <summary>组件实例数（同一个零件装 3 次算 3 个）</summary>
        public int CountComponents { get; set; }

        /// <summary>去重后的文件数</summary>
        public int CountFiles { get; set; }

        /// <summary>路径落在目标目录内的文件数</summary>
        public int CountInside { get; set; }

        /// <summary>路径指向的文件不存在（红叉的来源）</summary>
        public int CountMissing { get; set; }

        /// <summary>路径仍然指向源目录（引用没被重写）</summary>
        public int CountStillInSource { get; set; }

        /// <summary>路径在目标目录之外、但也不在源目录里（Toolbox 库等，正常）</summary>
        public int CountExternal { get; set; }

        public List<string> MissingFiles { get; private set; }
        public List<string> StillInSource { get; private set; }
        public List<string> ExternalFiles { get; private set; }

        public FileOrgVerifyResult()
        {
            Message = "";
            MissingFiles = new List<string>();
            StillInSource = new List<string>();
            ExternalFiles = new List<string>();
        }

        /// <summary>一句话结论，放在报告顶部</summary>
        public string Summary()
        {
            if (!Opened) return Message;

            string s = "目标总装已打开：" + CountComponents + " 个组件实例 / " + CountFiles + " 个文件，" +
                       "其中 " + CountInside + " 个在目标目录内";

            if (CountExternal > 0)
            {
                s += "，" + CountExternal + " 个在目标目录外（标准件库等，正常）";
            }
            if (CountMissing > 0) s += "；缺件 " + CountMissing + " 个";
            if (CountStillInSource > 0) s += "；仍指向源目录 " + CountStillInSource + " 个";

            return s + "。";
        }
    }

    /// <summary>
    /// 引用校验：打开目标总装，逐个组件问"你的文件现在在哪"。
    ///
    /// 【为什么必须真打开一次】Pack and Go 到底有没有把引用改到新路径，
    /// 只有 SolidWorks 自己知道。光看目标目录里文件齐了不代表装配体能打开 ——
    /// 装配体里存的可能是绝对路径，文件搬走了它还指着老地方。
    /// 这条校验是"移动整理敢不敢删源"的唯一依据，所以宁可慢，也必须真开一次。
    /// </summary>
    public static class FileOrgVerifier
    {
        /// <summary>不带"禁止引用"清单的常规校验（复制整理走这条）</summary>
        public static FileOrgVerifyResult Verify(ISldWorks app, string targetTopPath,
                                                 string targetRoot, string sourceRoot, bool keepOpen)
        {
            return Verify(app, targetTopPath, targetRoot, sourceRoot, keepOpen, null);
        }

        /// <summary>
        /// 校验目标总装。
        ///
        /// 【keepOpen = false 时本方法会关掉目标总装】调用方通常紧接着还要关源文档、
        /// 删源文件，桌面上同时开着源和目标两套装配体，用户很容易改错窗口。
        /// </summary>
        /// <param name="targetTopPath">目标总装路径</param>
        /// <param name="targetRoot">目标顶层文件夹（路径前缀判定用）</param>
        /// <param name="sourceRoot">源目录（"还指着源目录"的判定用）</param>
        /// <param name="keepOpen">true = 校验完不关目标总装</param>
        /// <param name="forbidden">
        /// 不允许再被引用的路径（就地整理专用）。
        /// 【为什么需要它】就地整理时目标目录 == 源目录，"在不在目标目录里"这个判据完全失效 ——
        /// 旧路径也在这个目录里。真正要判的是"还有没有引用指着**马上要被删掉的旧位置**"。
        /// 调用方把"会被删掉的源路径"传进来，这里一命中就判失败。
        /// </param>
        public static FileOrgVerifyResult Verify(ISldWorks app, string targetTopPath,
                                                 string targetRoot, string sourceRoot, bool keepOpen,
                                                 IEnumerable<string> forbidden)
        {
            FileOrgVerifyResult r = new FileOrgVerifyResult();

            HashSet<string> forbiddenSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (forbidden != null)
            {
                foreach (string f in forbidden)
                {
                    if (string.IsNullOrEmpty(f)) continue;
                    forbiddenSet.Add(f);
                }
            }

            if (app == null)
            {
                r.Message = "拿不到 SolidWorks 接口，无法校验。";
                return r;
            }

            if (string.IsNullOrEmpty(targetTopPath) || !File.Exists(targetTopPath))
            {
                r.Message = "目标总装文件不存在，无法校验：" + targetTopPath;
                return r;
            }

            int errs = 0;
            int warns = 0;
            IModelDoc2 model = null;

            try
            {
                model = app.OpenDoc6(targetTopPath,
                            (int)swDocumentTypes_e.swDocASSEMBLY,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                            "", ref errs, ref warns) as IModelDoc2;
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("校验 · 打开目标总装", ex);
                model = null;
            }

            if (model == null)
            {
                // 【65536 是"同名文档已打开"，不是"文件坏了"】
                // 目标总装和源总装的文件名完全相同（整理就是复制一份，不改名），
                // 而 SolidWorks 全局只允许存在一份同名文档。源总装还开着时，
                // OpenDoc6 必然失败并返回 swFileWithSameTitleAlreadyOpen —— 这不是错误，
                // 是"顺序不对"：必须先把源关掉，才能打开目标去校验。
                // 上一版把这里写成"被杀毒软件占用"，纯属猜的，害人按错方向排查。
                if ((errs & (int)swFileLoadError_e.swFileWithSameTitleAlreadyOpen) != 0)
                {
                    r.NeedsSourceClosed = true;
                    r.Message = "目标总装没法打开：SolidWorks 里已经有一份同名文档打开着（" +
                                Path.GetFileName(targetTopPath) + "）。\r\n" +
                                "同一个文件名在 SolidWorks 里同时只能开一份，所以要先关掉源总装，" +
                                "才能打开目标那份做校验。";

                    AddinLog.Write("文件整理 · 校验被同名文档挡住（65536）：" + targetTopPath);
                    return r;
                }

                r.Message = "目标总装打不开：" + ErrorText(errs) +
                            (warns != 0 ? "（警告码 " + warns + "）" : "") + "。\r\n" + targetTopPath;

                AddinLog.Write("文件整理 · 校验失败，打不开目标总装：" + targetTopPath +
                               "（错误码 " + errs + "，警告码 " + warns + "）");
                return r;
            }

            // 【必须核对打开的是不是那一份】源总装和目标是**同名**的两个文件。
            // 某些情况下 SolidWorks 会把同名文档当成同一个，OpenDoc6 直接把源总装返回给你 ——
            // 这时候去遍历组件，看到全是源路径，会得出"引用没被重写"的错误结论，
            // 把一次成功的复制说成失败。宁可识别出来、让调用方关掉源再试一次。
            string opened = "";
            try { opened = model.GetPathName(); }
            catch { opened = ""; }

            if (!string.IsNullOrEmpty(opened) &&
                !string.Equals(opened, targetTopPath, StringComparison.OrdinalIgnoreCase))
            {
                r.NeedsSourceClosed = true;
                r.Message = "SolidWorks 打开「" + Path.GetFileName(targetTopPath) + "」时返回的是另一份同名文档：\r\n" +
                            opened + "\r\n" +
                            "同名文档同时开着时无法确认校验的是哪一份。请先关闭源总装，再重试。";

                AddinLog.Write("文件整理 · 校验被同名文档挡住：" + opened);
                return r;      // 注意：不要关它 —— 这不是我们打开的那一份
            }

            r.Opened = true;
            r.CountComponents = 0;
            r.CountMissing = 0;
            r.CountStillInSource = 0;
            r.CountExternal = 0;
            r.CountInside = 0;

            try
            {
                IAssemblyDoc asm = model as IAssemblyDoc;

                int instances;
                List<string> files = Collect(asm, out instances);

                r.CountComponents = instances;
                r.CountFiles = files.Count;

                foreach (string p in files)
                {
                    if (!File.Exists(p)) AddUnique(r.MissingFiles, p);

                    // 【这一条必须在"在不在目标目录内"之前判】就地整理时两者会同时成立：
                    // 旧位置也在目标目录里，先判"在目标内"就永远发现不了"引用还指着旧文件"。
                    else if (forbiddenSet.Contains(p)) AddUnique(r.StillInSource, p);

                    else if (UnderRoot(p, targetRoot)) r.CountInside++;
                    else if (!string.IsNullOrEmpty(sourceRoot) && UnderRoot(p, sourceRoot)) AddUnique(r.StillInSource, p);
                    else AddUnique(r.ExternalFiles, p);
                }

                r.CountMissing = r.MissingFiles.Count;
                r.CountStillInSource = r.StillInSource.Count;
                r.CountExternal = r.ExternalFiles.Count;

                r.Success = (r.CountMissing == 0 && r.CountStillInSource == 0);
                r.Message = r.Summary();
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("校验 · 遍历组件", ex);
                r.Success = false;
                r.Message = "校验过程出错：" + ex.Message + "（详情已写入日志）";
            }
            finally
            {
                if (!keepOpen) CloseQuietly(app, model);
            }

            AddinLog.Write("文件整理 · 引用校验：" + r.Message);

            return r;
        }

        /// <summary>
        /// 把 OpenDoc6 返回的错误码翻成人话。
        ///
        /// 【为什么必须翻译】把"错误码 65536"直接甩给用户，等于什么都没说。他会去搜，
        /// 然后被一堆"重装 SolidWorks""修复注册表"的答案带偏 —— 而 65536 其实只是
        /// "有个同名的文档开着"，把源总装关掉就好。
        ///
        /// 【为什么用按位判断】errors 是 `swFileLoadError_e` 的**位组合**，不是一个枚举值。
        /// 所以只能逐位与，不能 != 比较 —— 用 == 比较永远匹配不上。
        /// </summary>
        public static string ErrorText(int errs)
        {
            if (errs == 0) return "未知原因（SolidWorks 没有返回错误码）";

            // 先具体后笼统：swGenericError 是 1，放在最后，只有别的位都没命中时才会轮到它
            int[] masks = new int[]
            {
                (int)swFileLoadError_e.swFileWithSameTitleAlreadyOpen,
                (int)swFileLoadError_e.swFileNotFoundError,
                (int)swFileLoadError_e.swInvalidFileTypeError,
                (int)swFileLoadError_e.swIdMatchError,
                (int)swFileLoadError_e.swFutureVersion,
                (int)swFileLoadError_e.swSharingViolationWarn,
                (int)swFileLoadError_e.swFileAlreadyOpenWarn,
                (int)swFileLoadError_e.swGenericError
            };

            string[] texts = new string[]
            {
                "SolidWorks 里已经有一份同名文档打开着",
                "文件不存在（目标总装没有复制成功？）",
                "文件类型不对（不是 .SLDASM，或者文件已损坏）",
                "文件内部 ID 与 SolidWorks 的记录不一致（通常是被别的程序改过）",
                "文件由更高版本的 SolidWorks 保存，当前版本打不开",
                "文件被其它程序占用（杀毒软件、网盘同步、另一个 SolidWorks 实例）",
                "文件已经处于打开状态",
                "一般错误（SolidWorks 没给出更具体的原因）"
            };

            StringBuilder sb = new StringBuilder();
            int rest = errs;

            for (int i = 0; i < masks.Length; i++)
            {
                if (masks[i] == 0) continue;
                if ((rest & masks[i]) == 0) continue;

                if (sb.Length > 0) sb.Append("；");
                sb.Append(texts[i]);

                rest &= ~masks[i];
            }

            // 没翻出来的位原样带上数字：宁可写"错误码 131072"，也不要假装知道
            if (rest != 0)
            {
                if (sb.Length > 0) sb.Append("；");
                sb.Append("其它原因（错误码 ").Append(rest).Append("）");
            }

            return sb.Length == 0 ? "错误码 " + errs : sb.ToString();
        }

        /// <summary>
        /// 静默关掉一个文档。
        ///
        /// 【为什么要先试完整路径】目标总装和源总装是**同名**的两份文件
        /// （整理就是复制一份，文件名不变）。两个同名文档同时开着时，
        /// `CloseDoc("总装.SLDASM")` 到底关哪一个是不确定的。
        /// 所以先按完整路径试一次（有的版本认，认了就没有歧义），
        /// 不行再按标题试**一次** —— 只试一次，避免"先关了源、又关了目标"。
        ///
        /// 万一真关错了：这一步之后马上要关源、删源，源文档少一个窗口不会丢数据
        /// （执行前整棵树已经保存过），最终结果仍然安全。
        /// </summary>
        public static void CloseQuietly(ISldWorks app, IModelDoc2 doc)
        {
            if (app == null || doc == null) return;

            string path = "";
            string title = "";

            try { path = doc.GetPathName(); }
            catch { path = ""; }

            try { title = doc.GetTitle(); }
            catch { title = ""; }

            if (!string.IsNullOrEmpty(path))
            {
                try { app.CloseDoc(path); }
                catch { }

                if (!FileOrgDocGuard.IsDocOpen(app, path)) return;
            }

            if (string.IsNullOrEmpty(title)) return;

            try { app.CloseDoc(title); }
            catch { }

            if (!string.IsNullOrEmpty(path) && FileOrgDocGuard.IsDocOpen(app, path))
            {
                AddinLog.Write("文件整理 · 目标总装没关掉（可能存在同名文档）：" + path);
            }
        }

        /// <summary>
        /// 静默打开一个装配体（移动模式删完源之后，把目标总装重新打开给用户）。
        /// 返回是否打开成功。失败不抛异常 —— 打不开只是"用户得自己去双击"，不该让整条流程报错。
        /// </summary>
        public static bool OpenQuietly(ISldWorks app, string path)
        {
            if (app == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

            try
            {
                int errs = 0;
                int warns = 0;

                IModelDoc2 doc = app.OpenDoc6(path,
                        (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "", ref errs, ref warns) as IModelDoc2;

                return doc != null;
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log("校验 · 重新打开目标总装", ex);
                return false;
            }
        }

        #region 遍历

        /// <summary>
        /// 收集组件引用的文件（去重）与实例数。
        ///
        /// 【为什么用 GetComponents(false) 而不是自己递归】它让 SolidWorks 把整棵树摊平，
        /// 不依赖"我判断它是不是装配体"这种猜测 —— 猜错就会整棵子树漏掉。
        /// 只有平铺列表为空（极老的版本或装配体真的没有组件）时，才退回按顶层组件递归。
        ///
        /// 【已知盲区】压缩（Suppressed）子装配的子件不会出现在平铺列表里，
        /// 因为 SolidWorks 根本没加载它们。这不是漏写代码：那些文件本来就不参与显示，
        /// 缺了也不会出现红叉。真需要校验它们，得先把压缩解开再整理。
        /// </summary>
        private static List<string> Collect(IAssemblyDoc asm, out int instances)
        {
            instances = 0;

            List<string> files = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (asm == null) return files;

            object[] comps = null;
            try { comps = asm.GetComponents(false) as object[]; }
            catch { comps = null; }

            if (comps == null || comps.Length == 0)
            {
                comps = null;
                try { comps = asm.GetComponents(true) as object[]; }
                catch { comps = null; }
            }

            if (comps == null) return files;

            foreach (object o in comps)
            {
                IComponent2 comp = o as IComponent2;
                if (comp == null) continue;

                string path = "";
                try { path = comp.GetPathName(); }
                catch { path = ""; }

                // 虚拟件没有磁盘文件，不在校验范围（它们由「一键保存虚拟件」负责）
                bool virtualComp = false;
                try { virtualComp = comp.IsVirtual; }
                catch { virtualComp = false; }

                if (virtualComp || string.IsNullOrEmpty(path)) continue;

                instances++;

                if (seen.Add(path)) files.Add(path);
            }

            return files;
        }

        /// <summary>path 是否落在 root 目录内（按目录边界比，避免 D:\T2 被当成 D:\T 的子目录）</summary>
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
            catch
            {
                return false;
            }
        }

        private static void AddUnique(List<string> list, string value)
        {
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return;
            }

            list.Add(value);
        }

        #endregion
    }
}
