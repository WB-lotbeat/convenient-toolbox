using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ConvenientToolbox.UI2.Preview
{
    /// <summary>
    /// 界面预览渲染器：把真实的 WPF 窗口内容离屏渲染成 PNG。
    ///
    /// 【为什么要这个东西】
    /// 以前每次改界面都要"关 SW → 编译 → 装插件 → 开窗 → 截图"，
    /// 一轮要几分钟，而且截图工具还会只抓到局部。
    /// 现在改成：加载真实 XAML → 排版 → RenderTargetBitmap → PNG，
    /// 两秒钟出图，浅色深色各一张，不需要 SolidWorks 参与。
    ///
    /// 【注意】渲染的是真实 XAML，不是画出来的效果图；样式改错这里会直接崩。
    /// </summary>
    public static class UiPreview
    {
        public static void Render(string outDir)
        {
            if (string.IsNullOrEmpty(outDir)) outDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            RenderOne(outDir, false, "wpf-light.png", "config");
            RenderOne(outDir, true, "wpf-dark.png", "config");
            RenderOne(outDir, true, "wpf-file.png", "file");
            RenderOne(outDir, false, "wpf-draw.png", "draw");
            RenderOne(outDir, true, "wpf-update.png", "update");
        }


        /// <summary>
        /// 诊断：主题字典两套键是否完全一致，以及"运行时换字典"到底有没有生效。
        /// 只在排查"点了深色但界面不变"这类问题时用。
        /// </summary>
        public static void Diag(string outDir)
        {
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            ResourceDictionary light = ThemeManager.NewTheme(false);
            ResourceDictionary dark = ThemeManager.NewTheme(true);

            Console.WriteLine("light 键数=" + KeyCount(light) + "  dark 键数=" + KeyCount(dark));

            foreach (object k in light.Keys)
            {
                if (!dark.Contains(k)) Console.WriteLine("  仅浅色有：" + k);
            }
            foreach (object k in dark.Keys)
            {
                if (!light.Contains(k)) Console.WriteLine("  仅深色有：" + k);
            }

            ShellWindow win = new ShellWindow();
            UIElement content = win.Content as UIElement;
            win.Content = null;

            Border host = new Border { Width = 1180, Height = 760, Background = Brushes.White };
            foreach (ResourceDictionary d in win.Resources.MergedDictionaries)
                host.Resources.MergedDictionaries.Add(d);
            host.Child = content;

            Layout(host, 1180, 760);
            Save(host, Path.Combine(outDir, "diag-swap-before.png"));

            // 走真正的切换路径：整份替换 [0] 号字典
            ThemeManager.Apply(host, true);
            Layout(host, 1180, 760);
            Save(host, Path.Combine(outDir, "diag-swap-after.png"));

            Console.WriteLine("Apply 后 BgGrad = " + Describe(host.TryFindResource("BgGrad")));
        }

        private static int KeyCount(ResourceDictionary d)
        {
            int n = d.Keys.Count;
            foreach (ResourceDictionary m in d.MergedDictionaries) n += KeyCount(m);
            return n;
        }

        private static string Describe(object o)
        {
            if (o == null) return "(null)";
            SolidColorBrush b = o as SolidColorBrush;
            if (b != null) return "SolidColorBrush " + b.Color;
            return o.GetType().Name;
        }

        private static void Layout(FrameworkElement host, double w, double h)
        {
            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();
        }

        private static void Save(FrameworkElement host, string path)
        {
            const double s = 1.5;
            RenderTargetBitmap bmp = new RenderTargetBitmap(
                (int)(host.ActualWidth * s), (int)(host.ActualHeight * s),
                96 * s, 96 * s, PixelFormats.Pbgra32);
            bmp.Render(host);
            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream fs = new FileStream(path, FileMode.Create)) enc.Save(fs);
            Console.WriteLine("已写出 " + path);
        }

        /// <summary>
        /// 渲染页面切换动画的关键帧（0/0.25/0.55/1.0），
        /// 用来在静态图里展示动效。数值与 ShellWindow.PreviewTransition 的曲线一致。
        /// </summary>
        public static void RenderFrames(string outDir)
        {
            if (string.IsNullOrEmpty(outDir)) outDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            const double w = 1180;
            const double h = 760;

            ShellWindow win = new ShellWindow(null, "config");
            UIElement content = win.Content as UIElement;
            win.Content = null;

            var host = new Border { Width = w, Height = h, Background = Brushes.White };
            host.Resources.MergedDictionaries.Add(ThemeManager.NewTheme(true));
            host.Resources.MergedDictionaries.Add(ThemeManager.NewControls());
            host.Child = content;

            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();

            double[] steps = new double[] { 0.10, 0.35, 0.65, 1.00 };
            string[] names = new string[] { "frame-0.png", "frame-1.png", "frame-2.png", "frame-3.png" };

            for (int i = 0; i < steps.Length; i++)
            {
                win.PreviewTransition(steps[i]);
                host.UpdateLayout();

                const double dpi = 144.0;
                var bmp = new RenderTargetBitmap(
                    (int)(w * dpi / 96.0), (int)(h * dpi / 96.0), dpi, dpi, PixelFormats.Pbgra32);
                bmp.Render(host);

                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (FileStream fs = File.Create(Path.Combine(outDir, names[i])))
                {
                    enc.Save(fs);
                }
            }

            win.Close();
        }

        private static void RenderOne(string dir, bool dark, string fileName, string tag)
        {
            const double w = 1180;
            const double h = 760;

            // 单页模式：正式运行时每个功能就是一个独立窗口（没有左侧导航），
            // 预览必须按同样的形态渲染，否则截出来的图和真机不一样。
            ShellWindow win = new ShellWindow(null, string.IsNullOrEmpty(tag) ? "config" : tag);

            // 把窗口内容摘下来单独排版：Window 本身没有 HWND 时不能 Measure/Arrange
            UIElement content = win.Content as UIElement;
            win.Content = null;

            var host = new Border
            {
                Width = w,
                Height = h,
                Background = Brushes.White
            };

            // 用独立实例，避免和窗口共用同一个 ResourceDictionary
            host.Resources.MergedDictionaries.Add(ThemeManager.NewTheme(dark));
            host.Resources.MergedDictionaries.Add(ThemeManager.NewControls());

            host.Child = content;

            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();

            const double dpi = 144.0;
            var bmp = new RenderTargetBitmap(
                (int)(w * dpi / 96.0), (int)(h * dpi / 96.0), dpi, dpi, PixelFormats.Pbgra32);
            bmp.Render(host);

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));

            string path = Path.Combine(dir, fileName);
            using (FileStream fs = File.Create(path))
            {
                enc.Save(fs);
            }

            win.Close();
        }
    }
}