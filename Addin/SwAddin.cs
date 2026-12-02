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
    ///   2. 选项卡里给每个功能放一个按钮（「配置整理」「插件更新」）；
    ///   3. 点按钮 → 打开工具箱窗口并直接切到对应功能页。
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
        private ICommandGroup _cmdGroup;
        private BitmapHandler _bmp;
        private int _addinId;

        /// <summary>工具箱窗口（复用一个，关掉再开就是新的）</summary>
        private ShellForm _shell;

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

        public bool DisconnectFromSW()
        {
            // 先扔掉"界面中转控件"：它只为自动更新提示服务，
            // 留着会在窗口销毁后再收到 BeginInvoke，报"控件已释放"
            System.Windows.Forms.Control marshal = _uiMarshal;
            _uiMarshal = null;
            if (marshal != null)
            {
                try { marshal.Dispose(); }
                catch { }
            }

            // 关窗口前先停掉动画定时器：窗口都销毁了还在跑定时器，卸载时容易出问题
            try { ConvenientToolbox.UI.Animator.Shutdown(); }
            catch { }

            // 先关窗口：窗口里还持有 SolidWorks 对象，不关就释放会崩
            ShellForm shell = _shell;
            _shell = null;
            if (shell != null)
            {
                try { shell.Close(); }
                catch { }
                try { shell.Dispose(); }
                catch { }
            }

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

            int cmdGroupErr = 0;

            // 第 6 个参数 ignorePrevious = true：忽略 SolidWorks 缓存在注册表里的旧命令组数据。
            // 我们反复编译、反复加载，缓存里可能存着上一次的旧命令 ID，
            // 新旧 ID 对不上时选项卡会变成空页（官方模板注释原话：the tab will be blank）。
            // 固定传 true 等于每次都重新生成一遍，最省心。
            _cmdGroup = _cmdMgr.CreateCommandGroup2(
                CMD_GROUP_ID,
                CMD_TITLE,
                CMD_TITLE,
                "convenient工具箱：装配体配置整理工具",
                -1,
                true,
                ref cmdGroupErr);

            if (_cmdGroup == null)
            {
                AddinLog.Write("！！CreateCommandGroup2 失败，错误码 " + cmdGroupErr);

                System.Windows.Forms.MessageBox.Show(
                    "创建工具栏失败，错误码：" + cmdGroupErr +
                    "\n\n日志：" + AddinLog.FilePath,
                    "convenient工具箱");
                return;
            }

            AddinLog.Detail("CreateCommandGroup2：成功（返回码 " + cmdGroupErr + "）");

            // 图标：内嵌资源名 = 命名空间.文件名
            string[] icons = new string[6];
            string[] mainIcons = new string[6];

            icons[0] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar20x.png", asm);
            icons[1] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar32x.png", asm);
            icons[2] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar40x.png", asm);
            icons[3] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar64x.png", asm);
            icons[4] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar96x.png", asm);
            icons[5] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.toolbar128x.png", asm);

            mainIcons[0] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_20.png", asm);
            mainIcons[1] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_32.png", asm);
            mainIcons[2] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_40.png", asm);
            mainIcons[3] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_64.png", asm);
            mainIcons[4] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_96.png", asm);
            mainIcons[5] = _bmp.CreateFileFromResourceBitmap("ConvenientToolbox.mainicon_128.png", asm);

            _cmdGroup.MainIconList = mainIcons;
            _cmdGroup.IconList = icons;

            // 【注意】SolidWorks 里每个命令会占 6 个图标槽位（20/32/40/64/96/128 各一张）。
            // 现在只有一个命令，索引 0 就够用。以后加到第 2 个命令时，
            // 如果新按钮显示成空白，把 icons / mainIcons 扩到 12 个，
            // 并让第 2 个命令的图标索引用 6（而不是 0）。

            int menuToolbarOption = (int)(swCommandItemType_e.swMenuItem | swCommandItemType_e.swToolbarItem);

            // ---- 每个功能一个命令按钮 ----
            // 【坑】这里只记 AddCommandItem2 返回的"索引"，
            // 不能立刻调 get_CommandID 去要"命令ID"——命令组还没 Activate，
            // 命令ID 尚未分配，此时拿到的会是 -1。往选项卡里塞 -1 的后果是：
            // 选项卡建出来了但里面是空的，而 SolidWorks 不显示空选项卡，
            // 表现就是"插件勾上了，工具栏里什么都没有"。
            int[] cmdIndexes = new int[_features.Count];
            int[] cmdIds = new int[_features.Count];

            // 有任何一步失败就置 false，最后弹一次提示（否则只能靠翻日志才知道）
            bool allOk = true;

            for (int i = 0; i < _features.Count; i++)
            {
                IToolboxFeature f = _features[i];

                // 参数：名称、位置(-1=末尾)、菜单说明、悬停提示、图标序号、点击回调、可用性回调、自定义ID、显示位置
                cmdIndexes[i] = _cmdGroup.AddCommandItem2(
                    f.Title,
                    -1,
                    f.Description,
                    f.Title,
                    0,
                    f.CommandCallback,
                    "",
                    100 + i,
                    menuToolbarOption);

                AddinLog.Detail("添加按钮「" + f.Title + "」→ 索引=" + cmdIndexes[i]);

                if (cmdIndexes[i] < 0)
                {
                    AddinLog.Write("！！按钮添加失败：回调名 " + f.CommandCallback +
                                   " 在 SwAddin 里找不到对应的 public 方法");
                }
            }

            _cmdGroup.HasToolbar = true;
            _cmdGroup.HasMenu = true;
            _cmdGroup.Activate();

            AddinLog.Detail("HasToolbar/HasMenu 已设置，Activate 完成");

            // ---- 激活之后才能拿到真正的命令 ID ----
            for (int i = 0; i < cmdIndexes.Length; i++)
            {
                if (cmdIndexes[i] < 0) { cmdIds[i] = -1; allOk = false; continue; }

                cmdIds[i] = _cmdGroup.get_CommandID(cmdIndexes[i]);
                AddinLog.Detail("按钮「" + _features[i].Title + "」→ 命令ID=" + cmdIds[i]);

                if (cmdIds[i] < 0)
                {
                    AddinLog.Write("！！命令ID 无效（-1），按钮不会显示在选项卡上");
                    allOk = false;
                }
            }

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
                    // 文字横向显示——这样工具栏上看到的就是「配置整理」四个字
                    textTypes[j] = (int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextHorizontal;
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
                    _cmdMgr.RemoveCommandGroup(CMD_GROUP_ID);
                }
                if (_cmdGroup != null)
                {
                    Marshal.ReleaseComObject(_cmdGroup);
                    _cmdGroup = null;
                }
            }
            catch
            {
                // 卸载阶段忽略异常
            }
        }

        #endregion

        #region 按钮回调（方法名必须与 IToolboxFeature.CommandCallback 一致）

        /// <summary>工具栏按钮「配置整理」</summary>
        public void CmdConfigOrganizer()
        {
            OpenShell("config-organizer");
        }

        /// <summary>工具栏按钮「插件更新」</summary>
        public void CmdUpdater()
        {
            OpenShell("updater");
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
                                UpdateForm.ShowAndRun(null, info);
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

        #region 打开工具箱窗口

        /// <summary>
        /// 打开（或前置）工具箱窗口，并切到指定功能页。
        /// </summary>
        private void OpenShell(string featureKey)
        {
            try
            {
                if (_shell == null || _shell.IsDisposed)
                {
                    if (_features == null) _features = FeatureRegistry.CreateAll();

                    ToolboxHost host = new ToolboxHost(_swApp);
                    ShellForm shell = new ShellForm(host, _features);
                    shell.FormClosed += delegate { _shell = null; };

                    _shell = shell;
                }

                _shell.ShowFeature(featureKey);

                if (!_shell.Visible) _shell.Show();
                if (_shell.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                {
                    _shell.WindowState = System.Windows.Forms.FormWindowState.Normal;
                }

                // SolidWorks 主窗口有时会把新开的窗口压到后面，这里强制提到最前
                _shell.TopMost = true;
                _shell.TopMost = false;
                _shell.Activate();
                _shell.BringToFront();
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    "打开工具箱失败：" + ex.GetType().Name + "\n" + ex.Message,
                    "convenient工具箱");
            }
        }

        #endregion
    }
}
