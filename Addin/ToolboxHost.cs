using System;
using System.Collections.Generic;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using ConvenientToolbox.UI;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 宿主 + 窗口管家。
    ///
    /// 干两件事：
    ///   1. 把 SolidWorks 对象交给各功能页面用（页面不自己去找 ISldWorks）；
    ///   2. 记住"哪个功能已经开着窗口"——已经开着就把它提到最前，不再重复开。
    ///
    /// 【为什么要绕这一层】SolidWorks 的 COM 对象不能到处乱传，
    /// 统一从这里取、统一在这里管生命周期，出问题好排查。
    /// </summary>
    public class ToolboxHost : IToolboxHost
    {
        private readonly ISldWorks _swApp;
        private readonly IList<IToolboxFeature> _features;

        /// <summary>功能 Key → 它当前的窗口。窗口关掉就从这里删掉。</summary>
        private readonly Dictionary<string, FeatureForm> _windows = new Dictionary<string, FeatureForm>();

        public ToolboxHost(ISldWorks swApp, IList<IToolboxFeature> features)
        {
            _swApp = swApp;
            _features = features ?? new List<IToolboxFeature>();
        }

        public ISldWorks SwApp
        {
            get { return _swApp; }
        }

        /// <summary>当前开着几个功能窗口（调试用，也方便判断是否还有窗口没关）</summary>
        public int OpenWindowCount
        {
            get { return _windows.Count; }
        }

        /// <summary>
        /// 打开指定功能的窗口。
        /// 已经开着 → 直接提到最前（不会开出第二个一样的窗口）；
        /// 还没开   → 新建一个。
        /// </summary>
        public void Open(string featureKey)
        {
            if (string.IsNullOrEmpty(featureKey)) return;

            FeatureForm form;
            if (_windows.TryGetValue(featureKey, out form) && form != null && !form.IsDisposed)
            {
                BringToFront(form);
                return;
            }

            IToolboxFeature feature = Find(featureKey);
            if (feature == null) return;

            string key = featureKey;          // 闭包安全：不要直接捕获参数
            form = new FeatureForm(this, feature);

            form.FormClosed += delegate
            {
                // 窗口被关掉后把登记删掉，否则下次点按钮会拿到一个已释放的窗口
                FeatureForm f;
                if (_windows.TryGetValue(key, out f) && ReferenceEquals(f, form))
                {
                    _windows.Remove(key);
                }
            };

            _windows[key] = form;

            form.Show();
            BringToFront(form);
        }

        /// <summary>
        /// 页面里调用它跳到另一个功能 —— 现在等同于"打开那个功能的窗口"。
        /// （保留这个方法名，是为了页面代码不用区分自己在哪个窗口里。）
        /// </summary>
        public void ShowFeature(string featureKey)
        {
            Open(featureKey);
        }

        /// <summary>
        /// 关掉所有功能窗口。插件卸载时必须先调它：
        /// 窗口里还持有 SolidWorks 对象，不关就释放会崩。
        /// </summary>
        public void CloseAll()
        {
            if (_windows.Count == 0) return;

            // 先拷一份再关：关闭过程中 FormClosed 会改字典，直接遍历会抛"集合已修改"
            List<FeatureForm> all = new List<FeatureForm>(_windows.Values);
            _windows.Clear();

            foreach (FeatureForm f in all)
            {
                if (f == null || f.IsDisposed) continue;
                try { f.Close(); }
                catch { }
                try { f.Dispose(); }
                catch { }
            }
        }

        /// <summary>提到最前。SolidWorks 主窗口经常把新开的窗口压到后面，必须强硬一点。</summary>
        private static void BringToFront(Form form)
        {
            if (form == null || form.IsDisposed) return;

            try
            {
                if (!form.Visible) form.Show();
                if (form.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                {
                    form.WindowState = System.Windows.Forms.FormWindowState.Normal;
                }

                form.TopMost = true;
                form.TopMost = false;
                form.Activate();
                form.BringToFront();
            }
            catch { }
        }

        private IToolboxFeature Find(string key)
        {
            foreach (IToolboxFeature f in _features)
            {
                if (f != null && f.Key == key) return f;
            }
            return null;
        }
    }
}
