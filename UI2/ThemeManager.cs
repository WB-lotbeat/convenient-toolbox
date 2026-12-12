using System;
using System.Windows;

namespace ConvenientToolbox.UI2
{
    /// <summary>
    /// 主题管理器：整份替换资源字典，界面里的 DynamicResource 会自动刷新。
    ///
    /// 【为什么整份替换而不是逐个改颜色】
    /// 逐个改要维护一张"谁用了哪个颜色"的表，加一个控件就得记得回来补一行；
    /// 整份替换只要求两套字典的键名一致，漏一个键会在编译期（XAML 加载期）直接报错。
    /// </summary>
    internal static class ThemeManager
    {
        private const string ThemeLightUri = "/ConvenientToolbox;component/UI2/App/Theme.Light.xaml";
        private const string ThemeDarkUri = "/ConvenientToolbox;component/UI2/App/Theme.Dark.xaml";
        private const string ControlsUri = "/ConvenientToolbox;component/UI2/App/Controls.xaml";

        private static bool _dark;
        private static ResourceDictionary _light;
        private static ResourceDictionary _darkDict;
        private static ResourceDictionary _controls;

        public static bool IsDark { get { return _dark; } }

        /// <summary>把主题字典挂到窗口上（只挂一次）。</summary>
        public static void Attach(FrameworkElement root)
        {
            if (root == null) return;

            EnsureLoaded();

            ResourceDictionary theme = _dark ? _darkDict : _light;
            root.Resources.MergedDictionaries.Clear();
            root.Resources.MergedDictionaries.Add(theme);
            root.Resources.MergedDictionaries.Add(_controls);
        }

        /// <summary>切换主题。root 内部所有 DynamicResource 会立即重算。</summary>
        public static void Apply(FrameworkElement root, bool dark)
        {
            if (root == null) return;

            EnsureLoaded();
            _dark = dark;

            ResourceDictionary theme = dark ? _darkDict : _light;
            var sets = root.Resources.MergedDictionaries;

            if (sets.Count == 0)
            {
                sets.Add(theme);
                sets.Add(_controls);
                return;
            }

            sets[0] = theme;
        }

        public static void Toggle(FrameworkElement root)
        {
            Apply(root, !_dark);
        }


        /// <summary>
        /// 取一份"当前主题"的新实例。
        /// 给 Popup / ContextMenu 这类**独立视觉树**用：它们不在窗口的可视树上，
        /// DynamicResource 查不到窗口挂的字典，必须自己带一份进去。
        /// </summary>
        public static ResourceDictionary NewCurrentTheme()
        {
            return Load(_dark ? ThemeDarkUri : ThemeLightUri);
        }

        /// <summary>取一份全新的主题字典实例（渲染预览时用，避免与窗口共用同一实例）。</summary>
        public static ResourceDictionary NewTheme(bool dark)
        {
            return Load(dark ? ThemeDarkUri : ThemeLightUri);
        }

        /// <summary>取一份全新的控件样式字典实例。</summary>
        public static ResourceDictionary NewControls()
        {
            return Load(ControlsUri);
        }

        private static void EnsureLoaded()
        {
            if (_light != null && _darkDict != null && _controls != null) return;

            _light = Load(ThemeLightUri);
            _darkDict = Load(ThemeDarkUri);
            _controls = Load(ControlsUri);
        }

        private static ResourceDictionary Load(string relativeUri)
        {
            // 【为什么不用 Application.LoadComponent】
            // 它按"入口程序集"解析相对路径 —— 装进 SolidWorks 后入口程序集是 SLDWORKS.exe，
            // 找不到本插件的资源会直接抛异常。改成给 Source 赋值：
            // URI 里带了程序集名（/ConvenientToolbox;component/...），跟谁在跑无关。
            ResourceDictionary d = new ResourceDictionary();
            d.Source = new Uri(relativeUri, UriKind.Relative);
            return d;
        }
    }
}