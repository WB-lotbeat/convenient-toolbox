using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorks.Interop.swconst;
using SolidWorksTools;
using SolidWorksTools.File;
using ConvenientToolbox.Core;
using ConvenientToolbox.UI;
using ConvenientToolbox.UI.Dialogs;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 插件入口类。SolidWorks 启动时通过注册表找到这个类，调用 ConnectToSW。
    ///
    /// 这个类干三件事：
    ///   1. 在 SolidWorks 里注册一个工具栏选项卡「convenient工具箱」；
    ///   2. 选项卡里给每个功能放一个按钮（「配置整理」「插件更新」「文件整理」）；
    ///   3. 点按钮 → 打开这个功能自己的独立窗口（每个功能一个窗口，互不影响）。
    ///
    /// ★ 新增功能时要改的地方只有两处（其余都是自动的）：
    ///   ① FeatureRegistry.CreateAll() 里加一行；
    ///   ② 本文件下方加一个 public void CmdXxx() 方法（方法名要和功能里的 CommandCallback 一致）。
    /// </summary>
    // 每个插件必须有自己的 GUID（全局唯一）。换 GUID 的方法：VS 菜单 工具 → 创建 GUID。
    [Guid("8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94")]
    [ComVisible(true)]
    [SwAddin(
        Description = "convenient工具箱：按零件类型自动整理 SolidWorks 装配体配置",
        Title = "convenient工具箱",
        LoadAtStartup = true
    )]
    public class SwAddin : ISwAddin
    {
        #region 字段

        private ISldWorks _swApp;
        private ICommandManager _cmdMgr;
        /// <summary>每个功能一个命令组：SolidWorks 的图标挂在组上，一组只能有一套图</summary>
        private ICommandGroup[] _groups;
        private BitmapHandler _bmp;
        private int _addinId;

        /// <summary>
        /// 窗口管家。每个功能一个独立窗口，它记着"哪个功能开着窗口"，
        /// 同一个功能连点几次也只会有一个窗口（已开就提到最前）。
        /// </summary>
        private ToolboxHost _host;

        /// <summary>功能清单（从 FeatureRegistry 拿）</summary>
        private List<IToolboxFeature> _features;

        /// <summary>
        /// 后台线程 → 界面线程的"中转站"。
        ///
        /// 【它是什么】一个从不显示的空控件，唯一作用是提供一个"属于界面线程"的句柄。
        /// 后台线程调它的 BeginInvoke，委托就会被排到 SolidWorks 界面线程的消息队列里执行。
        ///
        /// 【为什么必须有】更新检查要联网，绝不能放在界面线程（会把 SolidWorks 卡死 8 秒）。
        /// 但弹窗又只能在界面线程创建。WinForm 不允许跨线程操作控件，
        /// 这个空控件就是官方推荐的跨线程回投手段。
        /// 【拿不到它会怎样】自动检查不弹窗，其它功能一切正常 —— 属于"降级但不报错"。
        /// </summary>
        private System.Windows.Forms.Control _uiMarshal;

        // 命令组 ID，只要不和其他插件重复就行
        private const int CMD_GROUP_ID = 71;

        // 工具栏选项卡显示名
        private const string CMD_TITLE = "convenient工具箱";

        #endregion

        #region 注册 / 反注册（regasm 调用）

        /// <summary>
        /// 注册时执行（编译后由 RegisterForComInterop 自动调用）。
        /// 往注册表写两处，SolidWorks 的"工具 → 插件"列表里才会出现我们。
        /// 注意：写 HKLM 需要管理员权限，所以 VS 要以管理员身份运行。
        /// </summary>
        [ComRegisterFunction]
        public static void RegisterFunction(Type t)
        {
            SwAddinAttribute attr = null;
            Type type = typeof(SwAddin);

            // 必须写 System.Attribute：SolidWorks.Interop.sldworks 里也有一个 Attribute 类，
            // 直接写 Attribute 会报 CS0104 二义性。
            foreach (System.Attribute a in type.GetCustomAttributes(false))
            {
                if (a is SwAddinAttribute)
                {
                    attr = a as SwAddinAttribute;
                    break;
                }
            }

            try
            {
                Microsoft.Win32.RegistryKey hklm = Microsoft.Win32.Registry.LocalMachine;
                Microsoft.Win32.RegistryKey hkcu = Microsoft.Win32.Registry.CurrentUser;

                string keyName = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                Microsoft.Win32.RegistryKey addinKey = hklm.CreateSubKey(keyName);
                addinKey.SetValue(null, 0);
                addinKey.SetValue("Description", attr.Description);
                addinKey.SetValue("Title", attr.Title);
                addinKey.Close();

                keyName = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                addinKey = hkcu.CreateSubKey(keyName);
                addinKey.SetValue(null, Convert.ToInt32(attr.LoadAtStartup), Microsoft.Win32.RegistryValueKind.DWord);
                addinKey.Close();
            }
            catch (Exception e)
            {
                System.Windows.Forms.MessageBox.Show(
                    "插件注册失败：" + e.Message +
                    "\n\n常见原因：Visual Studio 没有以管理员身份运行。",
                    "convenient工具箱");
            }
        }

        /// <summary>反注册时执行，把注册表里那两条删掉</summary>
        [ComUnregisterFunction]
        public static void UnregisterFunction(Type t)
        {
            try
            {
                Microsoft.Win32.RegistryKey hklm = Microsoft.Win32.Registry.LocalMachine;
                Microsoft.Win32.RegistryKey hkcu = Microsoft.Win32.Registry.CurrentUser;

                string keyName = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                hklm.DeleteSubKey(keyName, false);

                keyName = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                hkcu.DeleteSubKey(keyName, false);
            }
            catch
            {
                // 反注册失败不致命
            }
        }

        #endregion

        #region ISwAddin 实现

        public SwAddin()
        {
        }

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            try
            {
                _swApp = (ISldWorks)ThisSW;
                _addinId = Cookie;

                // 注册回调：工具栏按钮才能按方法名找到 CmdXxx
                _swApp.SetAddinCallbackInfo(0, this, _addinId);

                _cmdMgr = _swApp.GetCommandManager(Cookie);

                if (_cmdMgr == null)
                {
                    AddinLog.Write("GetCommandManager 返回 null，命令行接口拿不到，后面全部无法进行");
                    return false;
                }

                AddCommandMgr();

                // 界面先建好，再做这两件"可有可无"的事。
                // 它们全部包在 try 里：更新功能坏了也绝不能影响插件正常加载。
                InitUiMarshal();
                StartAutoUpdateCheck();
                StartUiSelfTestIfRequested();
                HookCrashLog();

                return true;
            }
            catch (Exception ex)
            {
                AddinLog.Write("！！ConnectToSW 异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.StackTrace);

                System.Windows.Forms.MessageBox.Show(
                    "convenient工具箱加载失败：" + ex.Message +
                    "\n\n日志：" + AddinLog.FilePath);
                return false;
            }
        }

        #region 崩溃日志兜底

        private static bool _crashHooked;

        /// <summary>
        /// 装上"异常脚印"：
        ///   1. AppDomain 未处理异常 —— 进程即将崩，这是最后能写日志的机会；
        ///   2. 后台任务里没人 await 的异常 —— 不会崩，但常常是前兆。
        /// 只记录、不改流程：该崩的还会崩，区别是崩完能查到为什么。
        /// </summary>
        private void HookCrashLog()
        {
            if (_crashHooked) return;
            _crashHooked = true;

            try
            {
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Exception ex = e.ExceptionObject as Exception;
                    AddinLog.Write("！！进程级未处理异常（IsTerminating=" + e.IsTerminating + "）：" +
                                   (ex == null ? e.ExceptionObject.ToString() : ex.ToString()));
                };

                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object s, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
                {
                    AddinLog.Write("！！后台任务异常：" + e.Exception);
                    e.SetObserved();
                };
            }
            catch (Exception ex)
            {
                AddinLog.Write("挂异常日志失败：" + ex.Message);
            }
        }

        #endregion

        #region 新版界面自检（仅环境变量触发）

        /// <summary>
        /// 启动后自动开一次新版界面，用来验证“WPF 窗口能不能在 SolidWorks 主线程上正常起来”。
        ///
        /// 【为什么需要它】WPF 窗口依赖主线程的消息泵。如果它在 SW 里起不来，
        /// 用户看到的现象就是“点了按钮没反应”—— 而这个问题只能在真机上重现。
        /// 用环境变量 CONVENIENTTOOLBOX_UITEST=1 启动 SW 就能自动跑一遍，
        /// 不用手点，也不用改动任何注册表（不设变量时这个函数什么也不做）。
        /// </summary>
        private void StartUiSelfTestIfRequested()
        {
            string flag = System.Environment.GetEnvironmentVariable("CONVENIENTTOOLBOX_UITEST");
            if (flag != "1") return;

            AddinLog.Write("【自检】检测到 CONVENIENTTOOLBOX_UITEST=1，启动后将自动打开新版界面");

            AddinLog.Write("【卸载】开始 DisconnectFromSW");

            System.Windows.Forms.Control marshal = _uiMarshal;
            if (marshal == null)
            {
                AddinLog.Write("【自检】界面中转控件不可用，跳过");
                return;
            }

            // 用 BeginInvoke 排到消息循环里执行：和用户点按钮走的是同一条线程路径
            marshal.BeginInvoke(new Action(delegate
            {
                try
                {
                    AddinLog.Write("【自检】开始创建 WPF 窗口…");
                    ConvenientToolbox.UI2.WpfShell.Show("config-organizer", EnsureHost());
                    AddinLog.Write("【自检】WPF 窗口创建返回，IsOpen=" + ConvenientToolbox.UI2.WpfShell.IsOpen);

                    // 自检可选：再打开一个指定功能的窗口（用来验证"每个功能一个独立窗口"）。
                    // 用法：启动 SolidWorks 前设 CONVENIENTTOOLBOX_UITEST_FEATURE=auto-drawing
                    string want = System.Environment.GetEnvironmentVariable("CONVENIENTTOOLBOX_UITEST_FEATURE");
                    if (!string.IsNullOrEmpty(want))
                    {
                        AddinLog.Write("【自检】再打开一个窗口：" + want);
                        ConvenientToolbox.UI2.WpfShell.Show(want.Trim(), EnsureHost());
                    }

                    System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer();
                    timer.Interval = TimeSpan.FromSeconds(2);
                    int step = 0;
                    timer.Tick += delegate
                    {
                        step++;
                        if (step == 1)
                        {
                            AddinLog.Write("【自检】已开窗口数=" + ConvenientToolbox.UI2.WpfShell.OpenCount);
                        }
                        else
                        {
                            timer.Stop();
                            AddinLog.Write("【自检】页面切换完成");
                        }
                    };
                    timer.Start();
                }
                catch (Exception ex)
                {
                    AddinLog.Write("【自检】WPF 窗口创建失败：" + ex.GetType().Name + " - " + ex.Message);
                    AddinLog.Detail(ex.ToString());
                }
            }));
        }

        #endregion

        public bool DisconnectFromSW()
        {
            // 先扔掉"界面中转控件"：它只为自动更新提示服务，
            // 留着会在窗口销毁后再收到 BeginInvoke，报"控件已释放"
            System.Windows.Forms.Control marshal = _uiMarshal;
            _uiMarshal = null;
            if (marshal != null)
            {
                // 【不能直接 Dispose】WinForms 控件的 Dispose 跨线程会 SyncSendMessage 到
                // 它自己的线程，然后一直等。SolidWorks 退出时那个消息循环正在收尾，
                // 这一等就是几十秒（实测 79 秒），用户看到的现象是"关不掉，要干等一分多钟"。
                // 投递到它自己的消息循环去释放，不等待结果。
                AddinLog.Write("【卸载】投递释放界面中转控件…");
                try
                {
                    marshal.BeginInvoke(new Action(delegate
                    {
                        try { marshal.Dispose(); } catch { }
                    }));
                }
                catch { }
                AddinLog.Write("【卸载】界面中转控件已投递释放");
            }

            // 关窗口前先停掉动画定时器：窗口都销毁了还在跑定时器，卸载时容易出问题
            AddinLog.Write("【卸载】停动画…");
            try { ConvenientToolbox.UI.Animator.Shutdown(); }
            catch { }
            AddinLog.Write("【卸载】动画已停");

            // 先关窗口：窗口里还持有 SolidWorks 对象，不关就释放会崩
            // WPF 窗口要先单独关掉：它不是 ToolboxHost 管的，漏了会留下一个空窗口挂在 SW 上
            AddinLog.Write("【卸载】关闭 WPF 窗口…");
            try { ConvenientToolbox.UI2.WpfShell.Close(); }
            catch { }
            AddinLog.Write("【卸载】WPF 窗口已投递关闭");

            AddinLog.Write("【卸载】关闭 WinForms 功能窗口…");
            ToolboxHost host = _host;
            _host = null;
            if (host != null)
            {
                try { host.CloseAll(); }
                catch { }
            }

            // 窗口都关掉后再释放静态 GDI 缓存，避免插件卸下后还留着阴影位图和噪点图。
            AddinLog.Write("【卸载】释放纹理缓存…");
            try { ConvenientToolbox.UI.Texture.Shutdown(); }
            catch { }
            AddinLog.Write("【卸载】纹理缓存已释放");

            AddinLog.Write("【卸载】清理命令组…");
            RemoveCommandMgr();

            if (_cmdMgr != null)
            {
                Marshal.ReleaseComObject(_cmdMgr);
                _cmdMgr = null;
            }
            if (_swApp != null)
            {
                Marshal.ReleaseComObject(_swApp);
                _swApp = null;
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            return true;
        }

        #endregion

        #region 工具栏 / 命令

        /// <summary>
        /// 创建命令组 + 每个功能一个按钮，并挂到装配体/零件/工程图三种文档的选项卡上。
        /// </summary>
        private void AddCommandMgr()
        {
            // ---- 全过程记日志，出问题时看 %AppData%\ConvenientToolbox\addin-log.txt ----
            AddinLog.Clear();
            AddinLog.Write("==== 插件加载 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");

            System.Reflection.Assembly asm = System.Reflection.Assembly.GetAssembly(GetType());
            AddinLog.Detail("DLL：" + asm.Location);
            AddinLog.Detail("版本：" + asm.GetName().Version);
            AddinLog.Detail("命令组ID：" + CMD_GROUP_ID + "  选项卡名：" + CMD_TITLE);

            _bmp = new BitmapHandler();
            _features = FeatureRegistry.CreateAll();
            AddinLog.Detail("功能数量：" + _features.Count);

            // 上一次会话可能残留同名命令组（来回勾选插件时会出现），
            // 不清理的话 ID 被占用，CreateCommandGroup2 会直接失败。
            try
            {
                _cmdMgr.RemoveCommandGroup(CMD_GROUP_ID);
                AddinLog.Detail("清理旧命令组：已执行");
            }
            catch (Exception ex)
            {
                AddinLog.Detail("清理旧命令组：无残留或失败（" + ex.Message + "）");
            }

            // ---- 每个功能一个 CommandGroup ----
            // 【为什么要拆组】SolidWorks 的图标是挂在 CommandGroup 上的，
            //   一个组只有一套 IconList（6 档尺寸 20/32/40/64/96/128）。同一组里的多个命令
            //   只能共用这套图 —— 这正是「三个按钮长得一模一样」的根因；
            //   也是「后两个没图标」的根因：它们被要求取第 6、12 张，而组里只有 6 张。
            //   拆成三个组，每组自带 6 张、序号固定 0，不可能越界。
            string[] mainIcons = new string[6];
            mainIcons[0] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_20.png", asm);
            mainIcons[1] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_32.png", asm);
            mainIcons[2] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_40.png", asm);
            mainIcons[3] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_64.png", asm);
            mainIcons[4] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_96.png", asm);
            mainIcons[5] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_128.png", asm);

            // 备用图按需加载：正常情况下每功能图标都能生成，这 6 个资源不应在每次启动时白白解包。
            string[] legacyIcons = null;

            int menuToolbarOption = (int)(swCommandItemType_e.swMenuItem | swCommandItemType_e.swToolbarItem);

            int[] cmdIds = new int[_features.Count];
            _groups = new ICommandGroup[_features.Count];

            // 有任何一步失败就置 false，最后弹一次提示（否则只能靠翻日志才知道）
            bool allOk = true;
            int okCount = 0;

            for (int i = 0; i < _features.Count; i++)
            {
                IToolboxFeature f = _features[i];
                int groupId = CMD_GROUP_ID + i;

                // 上次会话可能残留同 ID 的组，不清理的话 CreateCommandGroup2 直接失败
                try { _cmdMgr.RemoveCommandGroup(groupId); }
                catch { }

                int err = 0;
                ICommandGroup g = _cmdMgr.CreateCommandGroup2(
                    groupId,
                    f.Title,
                    f.Title,
                    f.Description,
                    -1,
                    true,
                    ref err);

                if (g == null)
                {
                    AddinLog.Write("！！CreateCommandGroup2 失败（" + f.Title + "），错误码 " + err);
                    allOk = false;
                    continue;
                }

                g.MainIconList = mainIcons;

                // 这个功能自己的 6 张图（每个尺寸单独画，不是缩放）
                string[] set = IconFactory.BuildAll(
                    new IconFactory.Glyph[] { GlyphOf(f.Key) }, AppVersion.Display + "-i2");

                if (set != null && set.Length == IconFactory.SlotsPerFeature)
                {
                    g.IconList = set;
                    AddinLog.Detail("功能「" + f.Title + "」图标：" + set[0]);
                }
                else
                {
                    if (legacyIcons == null) legacyIcons = LoadLegacyIcons(asm);
                    g.IconList = legacyIcons;
                    AddinLog.Write("功能「" + f.Title + "」图标生成失败，改用内置备用图");
                }

                // 参数：名称、位置、菜单文字、悬停提示、图标序号、点击回调、可用性回调、自定义ID、显示位置
                // 图标序号固定 0 —— 这个组里只有一个命令，第一张就是它。
                int idx = g.AddCommandItem2(
                    f.Title,
                    -1,
                    "",          // MenuTxt：菜单里别塞解释，只留命令名
                    f.Title,     // ToolTip：TextBelow 模式下这串字会直接印在图标下方，只放四个字
                    0,
                    f.CommandCallback,
                    "",
                    100 + i,
                    menuToolbarOption);

                if (idx < 0)
                {
                    AddinLog.Write("！！按钮添加失败：回调 " + f.CommandCallback +
                                   " 在 SwAddin 里找不到对应的 public 方法");
                    allOk = false;
                    continue;
                }

                g.HasToolbar = true;
                g.HasMenu = true;
                g.Activate();

                int cid = g.get_CommandID(idx);
                if (cid < 0)
                {
                    AddinLog.Write("！！命令ID 无效（" + f.Title + "），按钮不会出现在选项卡上");
                    allOk = false;
                }

                AddinLog.Detail("按钮「" + f.Title + "」→ 组ID " + groupId + "，命令ID=" + cid);

                cmdIds[i] = cid;
                _groups[i] = g;
                if (cid >= 0) okCount++;
            }

            AddinLog.Detail("命令组创建完成：" + okCount + " / " + _features.Count);

            // ---- 把这些按钮挂到三种文档的「convenient工具箱」选项卡上 ----
            int[] docTypes = new int[]
            {
                (int)swDocumentTypes_e.swDocASSEMBLY,
                (int)swDocumentTypes_e.swDocPART,
                (int)swDocumentTypes_e.swDocDRAWING
            };

            foreach (int docType in docTypes)
            {
                string name = DocTypeName(docType);

                // 上次注册可能残留同名选项卡，先删掉，否则会出现空白页
                try
                {
                    CommandTab existing = _cmdMgr.GetCommandTab(docType, CMD_TITLE);
                    if (existing != null)
                    {
                        bool rm = _cmdMgr.RemoveCommandTab(existing);
                        AddinLog.Detail("[" + name + "] 发现同名旧选项卡，已删除：" + rm);
                    }
                }
                catch (Exception ex)
                {
                    AddinLog.Detail("[" + name + "] 清理旧选项卡时出错：" + ex.Message);
                }

                CommandTab cmdTab = _cmdMgr.AddCommandTab(docType, CMD_TITLE);

                if (cmdTab == null)
                {
                    AddinLog.Write("！！[" + name + "] AddCommandTab 返回 null —— 选项卡没有建出来");
                    allOk = false;
                    continue;
                }

                CommandTabBox cmdBox = cmdTab.AddCommandTabBox();

                if (cmdBox == null)
                {
                    AddinLog.Write("！！[" + name + "] AddCommandTabBox 返回 null");
                    allOk = false;
                    continue;
                }

                int[] textTypes = new int[cmdIds.Length];
                for (int j = 0; j < textTypes.Length; j++)
                {
                    // 文字放在图标下方 = 大按钮（和 iCAN 那种一样：方块图标 + 底下文字）。
                    // 横向（TextHorizontal）会把命令排成一长条"图标 名称 描述"的行，
                    // 那正是之前看到的形态 —— 不是大按钮，也不好看。
                    textTypes[j] = (int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow;
                }

                bool added = cmdBox.AddCommands(cmdIds, textTypes);
                AddinLog.Detail("[" + name + "] 选项卡已建，AddCommands = " + added);

                if (!added) allOk = false;
            }

            // ---- 复核：再查一次这些选项卡到底有没有被 SolidWorks 真正登记 ----
            // 这一步是关键诊断：如果这里查得到，说明选项卡确实存在，只是被挤到了
            // 选项卡栏右侧的 ">>" 溢出菜单里；如果查不到，说明创建真的失败了。
            foreach (int docType in docTypes)
            {
                CommandTab check = null;
                try { check = _cmdMgr.GetCommandTab(docType, CMD_TITLE); }
                catch { }

                AddinLog.Detail("复核 [" + DocTypeName(docType) + "] 选项卡：" +
                                (check == null ? "不存在 ✗" : "存在 ✓"));
            }

            AddinLog.Write("==== 加载结束，日志： " + AddinLog.FilePath + " ====");

            if (!allOk)
            {
                System.Windows.Forms.MessageBox.Show(
                    "工具栏创建过程中有步骤失败，请把下面的日志文件发给开发者：\n" + AddinLog.FilePath,
                    "convenient工具箱");
            }
        }

        /// <summary>
        /// 加载旧版备用图标。只有某个功能图标生成失败时才调用，
        /// 避免正常启动时解包并写入 6 个根本用不到的文件。
        /// </summary>
        private string[] LoadLegacyIcons(System.Reflection.Assembly asm)
        {
            string[] icons = new string[6];
            icons[0] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar20x.png", asm);
            icons[1] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar32x.png", asm);
            icons[2] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar40x.png", asm);
            icons[3] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar64x.png", asm);
            icons[4] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar96x.png", asm);
            icons[5] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar128x.png", asm);
            return icons;
        }

        /// <summary>文档类型 → 中文名，只用于日志</summary>
        private static string DocTypeName(int docType)
        {
            if (docType == (int)swDocumentTypes_e.swDocASSEMBLY) return "装配体";
            if (docType == (int)swDocumentTypes_e.swDocPART) return "零件";
            if (docType == (int)swDocumentTypes_e.swDocDRAWING) return "工程图";
            return "类型" + docType;
        }

        private void RemoveCommandMgr()
        {
            try
            {
                if (_bmp != null)
                {
                    _bmp.Dispose();
                    _bmp = null;
                }
                if (_cmdMgr != null)
                {
                    // 清掉所有可能残留的组：上一版是单组（CMD_GROUP_ID），
                    // 现在是每功能一个（CMD_GROUP_ID + i），两边都要扫到。
                    int scan = (_features == null ? 0 : _features.Count) + 1;
                    for (int k = -1; k <= scan; k++)
                    {
                        try { _cmdMgr.RemoveCommandGroup(CMD_GROUP_ID + k); }
                        catch { }
                    }
                }
                if (_groups != null)
                {
                    foreach (ICommandGroup g in _groups)
                    {
                        if (g != null) Marshal.ReleaseComObject(g);
                    }
                    _groups = null;
                }
            }
            catch
            {
                // 卸载阶段忽略异常
            }
        }

        #endregion

        #region 按钮回调（方法名必须与 IToolboxFeature.CommandCallback 一致）

        /// <summary>工具栏按钮「配置整理」→ 打开它自己的窗口</summary>
        /// <summary>
        /// 功能 Key → 图标种类。
        /// 新增功能时在这里补一行，否则会默认用「文件整理」的那套图标（不会报错，但按钮会撞图）。
        /// </summary>
        private static IconFactory.Glyph GlyphOf(string key)
        {
            if (key == "config-organizer") return IconFactory.Glyph.Config;
            if (key == "updater") return IconFactory.Glyph.Update;
            if (key == "auto-drawing") return IconFactory.Glyph.AutoDrawing;

            return IconFactory.Glyph.Files;
        }

        public void CmdConfigOrganizer()
        {
            // 工具栏按钮 = 功能自己的入口。点它直接打开（或切到）配置整理页，
            // 不再需要一个"新版界面"的总入口。
            ConvenientToolbox.UI2.WpfShell.Show("config-organizer", EnsureHost());
        }

        /// <summary>工具栏按钮「插件更新」→ 打开它自己的窗口</summary>
        public void CmdUpdater()
        {
            ConvenientToolbox.UI2.WpfShell.Show("updater", EnsureHost());
        }

        /// <summary>工具栏按钮「文件整理」→ 打开它自己的窗口</summary>
        public void CmdFileOrganizer()
        {
            ConvenientToolbox.UI2.WpfShell.Show("file-organizer", EnsureHost());
        }

        /// <summary>工具栏按钮「自动出图」→ 打开零件扫描窗口。</summary>
        public void CmdAutoDrawing()
        {
            // 自动出图也换成新版界面了（旧窗口长得和以前一模一样，用户要求差异化）
            ConvenientToolbox.UI2.WpfShell.Show("auto-drawing", EnsureHost());
        }

        #endregion

        #region 自动检查更新（启动时静默跑一次）

        /// <summary>
        /// 建那个"界面线程中转控件"。
        /// 必须在 ConnectToSW 里调用 —— 那一刻我们就在 SolidWorks 的界面线程上，
        /// 在这里 new 出来的控件才"属于"界面线程。
        /// </summary>
        private void InitUiMarshal()
        {
            try
            {
                if (_uiMarshal != null && !_uiMarshal.IsDisposed) return;

                _uiMarshal = new System.Windows.Forms.Control();
                IntPtr h = _uiMarshal.Handle;      // 读一次 Handle 就会真正创建句柄

                if (h == IntPtr.Zero)
                {
                    AddinLog.Write("界面中转控件没拿到句柄，自动更新提示将无法弹出（其它功能不受影响）");
                    _uiMarshal = null;
                    return;
                }

                AddinLog.Detail("界面中转控件已建立，句柄=" + h.ToString());
            }
            catch (Exception ex)
            {
                AddinLog.Write("创建界面中转控件失败，自动更新提示将无法弹出：" + ex.Message);
                _uiMarshal = null;
            }
        }

        /// <summary>
        /// 启动时静默检查一次更新。
        ///
        /// 【四条护栏，缺一不可】
        ///   1. 开关关掉就**一个字节都不发**（不是发了不显示）；
        ///   2. 后台线程执行 + 8 秒超时，SolidWorks 启动不会被网络拖住；
        ///   3. 任何失败只写日志，不弹窗、不报错；
        ///   4. 先等 8 秒再查 —— SolidWorks 刚启动时正忙着加载文档，
        ///      这时候弹个窗会被用户当成"插件出问题了"。
        /// </summary>
        private void StartAutoUpdateCheck()
        {
            try
            {
                // 版本号一致性核对（AppVersion.Value 与 AssemblyInfo 是否一致），只写日志
                AppVersion.CheckConsistency();

                if (!UpdateChecker.AutoCheckEnabled)
                {
                    AddinLog.Detail("自动检查更新：设置里已关闭，跳过");
                    return;
                }

                System.Threading.Thread t = new System.Threading.Thread(delegate ()
                {
                    try
                    {
                        System.Threading.Thread.Sleep(8000);

                        string err;
                        UpdateInfo info = UpdateChecker.Check(out err);

                        if (info == null)
                        {
                            // 没网 / 被墙 / 接口挂了 —— 都属于正常情况，静默跳过
                            AddinLog.Detail("自动检查更新未完成：" + err);
                            return;
                        }

                        if (!info.HasUpdate) return;

                        AddinLog.Write("发现新版本 " + info.Tag + "（本地 " + AppVersion.Value + "），准备提示用户");

                        PostToUi(delegate
                        {
                            try
                            {
                                // owner 传 null：此刻插件窗口还没建，传不了 owner。
                                // 弹窗自己会居中显示并置前。
                                // _swApp 传进去：确认更新后要"保存全部文档 + 关闭 SolidWorks"，
                                // 都靠这个实例；此刻 _host 可能还没建（第一次开功能页才建）
                                UpdateForm.ShowAndRun(null, info, _swApp);
                            }
                            catch (Exception ex)
                            {
                                AddinLog.Write("弹出更新提示失败：" + ex.Message);
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        AddinLog.Write("自动检查更新异常：" + ex.GetType().Name + " - " + ex.Message);
                    }
                });

                t.IsBackground = true;          // SolidWorks 退出时不用等它
                t.Name = "ConvenientToolbox-AutoUpdate";
                t.Start();
            }
            catch (Exception ex)
            {
                // 连线程都开不起来也不许影响插件
                AddinLog.Write("启动自动检查更新失败：" + ex.Message);
            }
        }

        /// <summary>把动作投递回 SolidWorks 界面线程执行</summary>
        private void PostToUi(System.Windows.Forms.MethodInvoker action)
        {
            try
            {
                if (_uiMarshal == null || _uiMarshal.IsDisposed || !_uiMarshal.IsHandleCreated) return;
                _uiMarshal.BeginInvoke(action);
            }
            catch (Exception ex)
            {
                AddinLog.Write("投递界面动作失败：" + ex.Message);
            }
        }

        #endregion

        #region 打开功能窗口

        /// <summary>
        /// 打开指定功能的窗口（已经开着就提到最前）。
        /// 窗口管家只创建一次，之后一直复用，这样"哪个功能开着窗口"才记得住。
        /// </summary>
        /// <summary>
        /// 拿宿主（没有就建一个）。
        /// 旧界面在 OpenFeature 里懒建；新版界面不走 OpenFeature，所以单独抽出来，
        /// 两边共用同一个实例 —— 否则会出现"两个管家各自记着窗口开没开"的怪事。
        /// </summary>
        private ToolboxHost EnsureHost()
        {
            if (_host == null)
            {
                if (_features == null) _features = FeatureRegistry.CreateAll();
                _host = new ToolboxHost(_swApp, _features);
            }
            return _host;
        }

        private void OpenFeature(string featureKey)
        {
            try
            {
                EnsureHost().Open(featureKey);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    "打开窗口失败：" + ex.GetType().Name + "\n" + ex.Message,
                    "convenient工具箱");
            }
        }

        #endregion
    }
}
