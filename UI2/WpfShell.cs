using System;
using System.Collections.Generic;
using System.Windows;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.UI2
{
    /// <summary>
    /// 新版界面（WPF）的入口。
    ///
    /// 【为什么要有这一层】
    /// SolidWorks 的回调方法里直接 new 窗口会出现两个问题：
    ///   1. 点两次按钮开出两个窗口 —— 用户不知道哪个是"当前"的；
    ///   2. 插件卸载时窗口没关，窗口里还挂着 WPF 资源，SW 退出会崩。
    /// 所以统一从这里开：全插件只有一个窗口实例，卸载时由这里负责关掉。
    ///
    /// 【怎么把某个功能切到新版】
    /// 在 WpfPages 里加一行 key → 页面标签；再把 SwAddin 里对应回调改成调本类。
    /// 想回退就把那一行删掉，旧 WinForms 页面一行代码都没动过，随时能退回去。
    /// </summary>
    internal static class WpfShell
    {
        /// <summary>功能 Key → 页面标签。一个功能一个页面，也就是一个功能一个窗口。</summary>
        private static readonly Dictionary<string, string> WpfPages = new Dictionary<string, string>
        {
            { "config-organizer", "config" },
            { "file-organizer", "file" },
            { "updater", "update" },
            { "auto-drawing", "draw" },
        };

        /// <summary>
        /// 每个功能一个独立窗口（Key = 功能 Key）。
        ///
        /// 【为什么从"一个窗口放四页"改成"四个窗口"】用户的要求：
        /// 所有核心功能都要有单独的窗口，不要全放在一个窗口里。
        /// 好处也很实在：可以同时开着「配置文件整理」和「插件更新」并排看，
        /// 而不是切来切去；关掉一个不影响另一个。
        /// </summary>
        private static readonly Dictionary<string, ShellWindow> _windows =
            new Dictionary<string, ShellWindow>(StringComparer.OrdinalIgnoreCase);

        /// <summary>这个功能 Key 是不是已经切到新版界面了</summary>
        public static bool Handles(string featureKey)
        {
            return featureKey != null && WpfPages.ContainsKey(featureKey);
        }

        /// <summary>有没有任何新版窗口开着（插件卸载时用得上）</summary>
        public static bool IsOpen
        {
            get { return _windows.Count > 0; }
        }

        /// <summary>当前开着的窗口数（自检/排查用）</summary>
        public static int OpenCount
        {
            get { return _windows.Count; }
        }

        /// <summary>
        /// 打开（或唤醒）某个功能自己的窗口。
        /// 同一个功能点多次只会有一个窗口，第二次只是提到最前。
        /// </summary>
        public static void Show(string featureKey, IToolboxHost host = null, string pageTag = null)
        {
            if (string.IsNullOrEmpty(featureKey)) return;

            string tag = pageTag;

            if (tag == null)
            {
                WpfPages.TryGetValue(featureKey, out tag);
            }

            if (tag == null) tag = "config";

            ShellWindow existing;
            if (_windows.TryGetValue(featureKey, out existing))
            {
                // 已经在别的线程上调用（比如自动更新跑在后台线程）→ 交回窗口自己的线程
                if (!existing.Dispatcher.CheckAccess())
                {
                    ShellWindow w2 = existing;
                    w2.Dispatcher.BeginInvoke(new Action(delegate { Show(featureKey, host, pageTag); }));
                    return;
                }

                try
                {
                    if (host != null) existing.AttachHost(host);
                    existing.Activate();
                    BringToFront(existing);
                }
                catch (Exception ex)
                {
                    AddinLog.Write("唤醒窗口失败（" + featureKey + "）：" + ex.Message);
                }

                return;
            }

            try
            {
                ShellWindow win = new ShellWindow(host, tag);

                string key = featureKey;

                // 窗口关掉后从字典里删掉，否则下次点击会拿到一个已销毁的窗口
                win.Closed += delegate
                {
                    ShellWindow closed;
                    if (_windows.TryGetValue(key, out closed) && ReferenceEquals(closed, win))
                    {
                        _windows.Remove(key);
                    }
                };

                _windows[key] = win;

                win.Show();
                BringToFront(win);
            }
            catch (Exception ex)
            {
                // WPF 起不来（极少数机器上 SW 主线程的消息泵会被插件占住）：
                // 记日志 + 弹提示，不静默失败，否则用户只会觉得"按钮点了没反应"
                AddinLog.Write("打开窗口失败（" + featureKey + "）：" + ex);
                MessageBox.Show(
                    "界面打开失败：\n" + ex.GetType().Name + "：" + ex.Message +
                    "\n\n日志里有完整堆栈。",
                    "convenient工具箱");
            }
        }

        /// <summary>插件卸载 / SW 退出前调用：把开着的窗口全部真正关掉</summary>
        public static void Close()
        {
            List<ShellWindow> wins = new List<ShellWindow>(_windows.Values);
            _windows.Clear();

            foreach (ShellWindow w in wins)
            {
                if (w == null) continue;

                try
                {
                    // 【绝不能用 Dispatcher.Invoke】它是同步阻塞。
                    // SolidWorks 退出线程在等窗口关、窗口线程又在等 SW，
                    // 交叉等待就是死锁 —— 实机上表现为"界面关了但进程永不退出"，
                    // 只能从任务管理器结束（Responding=False）。
                    // 一律 BeginInvoke：投递完立刻返回，绝不挡卸载流程。
                    if (!w.Dispatcher.CheckAccess())
                    {
                        ShellWindow ww = w;
                        w.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            try { ww.Close(); } catch { }
                        }));
                        continue;
                    }

                    w.Close();
                }
                catch { }
            }
        }
        /// <summary>SolidWorks 主窗口常把新窗口压到后面，必须强硬一点</summary>
        private static void BringToFront(Window w)
        {
            try
            {
                w.Topmost = true;
                w.Topmost = false;
                w.Activate();
            }
            catch { }
        }
    }
}