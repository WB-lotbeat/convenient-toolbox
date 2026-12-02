using System;
using System.Collections.Generic;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 属性写入服务：把「零件类型」写进零部件的自定义属性，并保存回文件。
    ///
    /// 【写到哪里 —— 这是之前"写了没生效"的根因】
    /// SolidWorks 的自定义属性分两个地方存：
    ///   · 文档级  —— 属性对话框「自定义」选项卡，所有配置共用；
    ///   · 配置特定 —— 属性对话框「配置特定」选项卡，只属于某一个配置。
    /// 旧版一律往「组件引用的那个配置」里写（配置特定），于是：
    ///   · 如果零件原来是在「自定义」选项卡里维护【零件类型】的，
    ///     新值会写进「配置特定」，用户在「自定义」里看到的还是旧值 → "没写入"；
    ///   · 如果配置名对不上（压缩件、虚拟件、配置被改名），写入直接落空。
    /// 现在的规则：
    ///   1. 属性已经在哪个作用域存在 → 就写到那个作用域（两个都有就都写，保持两边一致）；
    ///   2. 都没有 → 新建到**文档级**（「自定义」选项卡），对所有配置生效；
    ///   3. 写完立刻读回校验，读不回同样的值就算失败，绝不谎报成功。
    ///
    /// 【必须保存】SolidWorks 写属性只改内存，不落盘。必须再调用 Save3，
    /// 否则关掉 SW 全部丢失。同一个文件只存一次（阵列/镜像件指向同一个文件）。
    /// </summary>
    public static class PropertyWriter
    {
        /// <summary>swCustomInfoType_e.swCustomInfoText 的数值（文本型属性）</summary>
        private const int CustomInfoText = 30;

        /// <summary>
        /// 批量写入 + 保存。
        /// </summary>
        public static void Write(IToolboxHost host, IList<PartRecord> records,
                                 string propertyName, string typeValue,
                                 out int okCount, out int failCount, out List<string> errors)
        {
            WriteEach(host, records, propertyName,
                delegate (PartRecord r) { return typeValue; },
                out okCount, out failCount, out errors);
        }

        /// <summary>
        /// 批量写入，但**每个零部件写自己的值**。
        /// 用于"在清单里逐个改了类型，然后一次性写入"这种场景。
        /// </summary>
        public static void WriteEach(IToolboxHost host, IList<PartRecord> records,
                                     string propertyName, Func<PartRecord, string> valueOf,
                                     out int okCount, out int failCount, out List<string> errors)
        {
            okCount = 0;
            failCount = 0;
            errors = new List<string>();

            if (records == null || records.Count == 0) return;
            if (valueOf == null) return;

            // 写诊断：每一步的返回码、读回值、保存结果都记下来。
            // "写了没进属性"这类问题只看界面永远查不出来，必须看 API 原始返回。
            StringBuilder log = new StringBuilder();
            log.AppendLine("=== ConvenientToolbox 写入诊断 ===");
            log.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            log.AppendLine("属性名: " + propertyName);
            log.AppendLine("待写零件数: " + records.Count);
            log.AppendLine();

            // 扫描时缓存的 IComponent2 有可能已经作废（用户重新打开文档、删/换了零件、
            // SW 内部重建过装配树）。所以先按"组件实例路径"在当前装配体里建一张索引表，
            // 写每个零件时用路径重新定位 —— 比抱着旧指针硬写可靠得多。
            IModelDoc2 topDoc = GetTopDoc(host);
            Dictionary<string, IComponent2> index = ComponentLocator.BuildMap(topDoc);

            log.AppendLine("顶层文档: " + SafePath(topDoc));
            log.AppendLine("组件索引条目: " + index.Count);
            log.AppendLine();

            // 同一个零件文件可能被多个组件引用（阵列实例、镜像件、多配置引用），
            // 用路径做键去重，最后每个文件只保存一次。
            Dictionary<string, IModelDoc2> dirty =
                new Dictionary<string, IModelDoc2>(StringComparer.OrdinalIgnoreCase);

            foreach (PartRecord rec in records)
            {
                string value = valueOf(rec);
                value = value == null ? "" : value.Trim();

                if (value.Length == 0)
                {
                    failCount++;
                    if (errors.Count < 20) errors.Add(rec.Name + "：要写入的类型是空的");
                    log.AppendLine("[跳过] " + rec.Name + " —— 要写入的值是空的");
                    continue;
                }

                string error;
                IModelDoc2 written;
                bool stale;

                IComponent2 comp = ComponentLocator.Resolve(index, rec);
                bool ok = WriteOne(comp, rec, propertyName, value, out written, out error, out stale, log);

                // 引用失效 —— 说明装配体在这期间被动过了，重建索引再试一次
                if (!ok && stale)
                {
                    log.AppendLine("    → 组件引用失效，重建索引后重试");
                    index = ComponentLocator.BuildMap(topDoc);
                    comp = ComponentLocator.Resolve(index, rec);
                    ok = WriteOne(comp, rec, propertyName, value, out written, out error, out stale, log);
                }

                if (ok)
                {
                    okCount++;
                    rec.PartType = value;          // 同步更新内存里的数据，界面立刻反映
                    rec.EditedType = null;         // 已经落盘，不再是"待写入"

                    // 写完以后这些结论都不成立了，不更新的话「说明」列会一直挂着旧提示
                    rec.PropertyExists = true;
                    rec.ProbeInfo = "";
                    rec.ReadFailed = false;

                    log.AppendLine("    → 结果: 成功，值=" + value);

                    string path = SafePath(written);
                    if (!string.IsNullOrEmpty(path) && !dirty.ContainsKey(path))
                        dirty.Add(path, written);
                }
                else
                {
                    failCount++;
                    if (errors.Count < 20) errors.Add(rec.Name + "：" + error);
                    log.AppendLine("    → 结果: 失败，" + error);
                }

                log.AppendLine();
            }

            // ---- 统一保存：把内存里的修改落盘 ----
            log.AppendLine("=== 保存 ===");
            foreach (KeyValuePair<string, IModelDoc2> kv in dirty)
            {
                string saveError = SaveModel(kv.Key, kv.Value);
                if (saveError == null)
                {
                    log.AppendLine("[保存成功] " + kv.Key);
                }
                else
                {
                    log.AppendLine("[保存失败] " + kv.Key + " —— " + saveError);
                    if (errors.Count < 25)
                        errors.Add(System.IO.Path.GetFileName(kv.Key) + "：属性已写入，但保存失败 - " + saveError);
                }
            }
            log.AppendLine("成功 " + okCount + " 个，失败 " + failCount + " 个，保存文件 " + dirty.Count + " 个");

            WriteLogFile("ConvenientToolbox-写入诊断.txt", log);
        }

        /// <summary>把诊断写到桌面（写不进去就静默放弃，不能影响主流程）</summary>
        private static void WriteLogFile(string fileName, StringBuilder content)
        {
            try
            {
                // 必须写全 System.Environment：SolidWorks.Interop.sldworks 里有同名类型，会报 CS0104
                string dir = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory);
                if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir))
                    dir = System.IO.Path.GetTempPath();

                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, fileName),
                                            content.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// 写单个零部件。成功时通过 model 参数返回被写入的模型文档，供外部保存。
        /// stale = true 表示"这个组件引用已经失效"，调用方可以重建索引后重试。
        /// </summary>
        private static bool WriteOne(IComponent2 comp, PartRecord rec, string propertyName, string typeValue,
                                     out IModelDoc2 model, out string error, out bool stale, StringBuilder log)
        {
            error = "";
            model = null;
            stale = false;

            if (comp == null)
            {
                error = "在当前装配体里找不到这个零部件（可能已被删除或替换），请重新扫描";
                log.AppendLine("[找不到组件] " + rec.Name + " 路径=" + (rec.ComponentPath == null ? "" : rec.ComponentPath));
                return false;
            }

            // 探活：失效的 COM 对象一读属性就会抛异常。
            try
            {
                string alive = comp.Name2;
                if (alive == null) alive = "";
            }
            catch
            {
                stale = true;
                error = "组件引用已失效，请重新扫描";
                log.AppendLine("[引用失效] " + rec.Name);
                return false;
            }

            try { model = comp.GetModelDoc2() as IModelDoc2; }
            catch { }

            if (model == null)
            {
                // 轻化件先还原，否则写不进去
                try
                {
                    comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                    model = comp.GetModelDoc2() as IModelDoc2;
                }
                catch { }
            }

            if (model == null)
            {
                error = "模型未加载（轻化/压缩），请在 SolidWorks 里还原该零件后再试";
                log.AppendLine("[模型未加载] " + rec.Name + " 文件=" + (rec.FilePath == null ? "" : rec.FilePath));
                return false;
            }

            // 只读文件提前拦住，给一句人能看懂的话，而不是等 SW 抛异常
            string filePath = SafePath(model);
            if (IsReadOnlyFile(filePath))
            {
                error = "文件是只读的，请去掉只读属性后重试（" + System.IO.Path.GetFileName(filePath) + "）";
                log.AppendLine("[文件只读] " + filePath);
                return false;
            }

            // ---- 只写文档级（属性对话框里的「自定义」选项卡） ----
            // 【规则】用户明确要求：零件类型只写在「自定义」里，
            // **完全不要往「配置特定」里写任何东西**。
            //
            // 以前为了"两个选项卡都能看到"会同时写配置特定，结果同一个属性在文件里出现两份，
            // 值还可能不同 —— 判定和用户核对永远对不上。现在只有一个写入目标。
            log.AppendLine("[" + rec.Name + "] " + filePath);
            log.AppendLine("    写入目标: 文档级「自定义」（不写「配置特定」）");

            string oneError;
            bool ok = WriteScope(model, "", propertyName, typeValue, out oneError);
            log.AppendLine("    写 文档级「自定义」 → " + (ok ? "成功" : "失败：" + oneError));

            if (!ok)
            {
                error = oneError;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 往一个作用域写属性，并**立刻读回校验**。
        /// 返回 true 只代表"读回来的值确实等于要写的值"，不靠 API 返回码自说自话。
        /// </summary>
        /// <param name="scope">"" = 文档级；否则是配置名</param>
        private static bool WriteScope(IModelDoc2 model, string scope, string propertyName,
                                       string value, out string error)
        {
            error = "";

            ICustomPropertyManager cpm = null;
            try
            {
                IModelDocExtension ext = model.Extension;
                if (ext == null) { error = "模型扩展接口不可用"; return false; }
                cpm = ext.get_CustomPropertyManager(scope == null ? "" : scope);
            }
            catch (Exception ex)
            {
                error = "取属性管理器失败：" + ex.Message;
                return false;
            }

            if (cpm == null)
            {
                error = "取不到属性管理器（作用域：" + ScopeText(scope) + "）";
                return false;
            }

            int addRet = -1;
            try
            {
                // Add3 的第 4 个参数 Overwrite = 1：属性已存在就覆盖，不存在就新建。
                // 一个调用同时满足"新增或覆盖"，不必先判断是否存在。
                addRet = cpm.Add3(propertyName, CustomInfoText, value, 1);
            }
            catch (Exception ex)
            {
                error = "Add3 抛异常：" + ex.Message + "（作用域：" + ScopeText(scope) + "）";
                // 不直接返回，下面再用 Set2 试一次
            }

            if (addRet != 0)
            {
                // 兜底：个别情况下 Add3 对已存在的属性会失败，改用 Set2 覆盖
                try
                {
                    int setRet = cpm.Set2(propertyName, value);
                    if (setRet != 0 && !Verify(model, scope, propertyName, value))
                    {
                        error = "写入失败（Add3=" + addRet + "，Set2=" + setRet +
                                "，作用域：" + ScopeText(scope) + "）";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    if (!Verify(model, scope, propertyName, value))
                    {
                        error = "写入失败（Add3=" + addRet + "，Set2 抛异常：" + ex.Message +
                                "，作用域：" + ScopeText(scope) + "）";
                        return false;
                    }
                }
            }

            // ---- 读回校验：写没写进去，以读回来为准 ----
            if (Verify(model, scope, propertyName, value)) return true;

            error = "已执行写入，但读回的值不是「" + value + "」（作用域：" + ScopeText(scope) + "）";
            return false;
        }

        /// <summary>读回校验：这个作用域里的属性值是不是刚好等于 val</summary>
        private static bool Verify(IModelDoc2 model, string scope, string propertyName, string val)
        {
            string back = ReadValue(model, scope, propertyName);
            return TextEq(back, val);
        }

        /// <summary>读某个作用域下的属性值；读不到返回空字符串</summary>
        private static string ReadValue(IModelDoc2 model, string scope, string propertyName)
        {
            try
            {
                IModelDocExtension ext = model.Extension;
                if (ext == null) return "";

                ICustomPropertyManager cpm = ext.get_CustomPropertyManager(scope == null ? "" : scope);
                if (cpm == null) return "";

                string a = "";
                string b = "";

                // UseCached=false 取最新值；刚写完时缓存可能还没刷新，再读一次缓存值
                if (cpm.Get4(propertyName, false, out a, out b) && a != null && a.Trim().Length > 0)
                    return a.Trim();

                a = "";
                b = "";
                if (cpm.Get4(propertyName, true, out a, out b) && a != null)
                    return a.Trim();
            }
            catch { }

            return "";
        }

        /// <summary>保存单个模型文档，返回 null 表示成功，否则返回错误信息</summary>
        private static string SaveModel(string path, IModelDoc2 model)
        {
            try
            {
                int errs = 0;
                int warns = 0;

                // swSaveAsOptions_Silent = 不弹"是否覆盖"对话框，静默保存
                bool ok = model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errs, ref warns);

                if (ok) return null;

                // 静默模式失败时再试一次默认保存（有些加密/PDM 环境不认静默模式）
                errs = 0;
                warns = 0;
                ok = model.Save3(0, ref errs, ref warns);

                if (ok) return null;

                return "Save3 返回失败（错误码 " + errs + "，警告码 " + warns + "）";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>取当前活动文档（顶层装配体）</summary>
        private static IModelDoc2 GetTopDoc(IToolboxHost host)
        {
            try
            {
                if (host == null || host.SwApp == null) return null;
                return host.SwApp.ActiveDoc as IModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        private static string SafePath(IModelDoc2 model)
        {
            try
            {
                if (model == null) return "";
                return model.GetPathName();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>判断磁盘上的文件是不是只读（.NET 文件属性，不依赖 SW 接口）</summary>
        private static bool IsReadOnlyFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return false;
                System.IO.FileAttributes attr = System.IO.File.GetAttributes(path);
                return (attr & System.IO.FileAttributes.ReadOnly) == System.IO.FileAttributes.ReadOnly;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>作用域的中文说法，用于报错信息</summary>
        private static string ScopeText(string scope)
        {
            return string.IsNullOrEmpty(scope) ? "文档级「自定义」" : ("配置「" + scope + "」");
        }

        private static bool Contains(string[] list, string value)
        {
            if (list == null || value == null) return false;
            foreach (string s in list)
            {
                if (TextEq(s, value)) return true;
            }
            return false;
        }

        private static bool TextEq(string a, string b)
        {
            return string.Equals((a == null ? "" : a.Trim()),
                                 (b == null ? "" : b.Trim()),
                                 StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// SolidWorks 的好几个 API 声明成返回 object（Variant 数组），
        /// 运行时究竟是 string[] 还是 object[] 跟版本有关，两种都认。
        /// </summary>
        private static string[] ToStringArray(object value)
        {
            if (value == null) return null;

            string[] strs = value as string[];
            if (strs != null) return strs;

            object[] objs = value as object[];
            if (objs == null) return null;

            List<string> list = new List<string>(objs.Length);
            foreach (object o in objs)
            {
                string s = o as string;
                if (s != null) list.Add(s);
            }
            return list.ToArray();
        }
    }
}
