using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ConvenientToolbox.UI2.Controls
{
    /// <summary>
    /// 按钮视觉的"归位"工具。
    ///
    /// 【为什么需要它】
    /// 按钮的悬停 / 按下效果是用 Trigger 里的 Storyboard 做的，动画默认 HoldEnd ——
    /// 结束时的值会一直保持。而它们的"退出动画"在下面这些场景里**并不保证执行**：
    ///   · 点了按钮立刻弹出 WinForms 对话框，鼠标被对话框抢走（WPF 收不到 MouseLeave）；
    ///   · 弹出 WPF 遮罩层，鼠标被遮罩接走；
    ///   · SolidWorks 宿主里的窗口激活状态变化。
    /// 结果就是按钮永久停在"按下"的样子：放大 1.05、盖着一层柔光，看着像灰掉了。
    ///
    /// 【为什么用"动画回位"而不是清空动画】
    /// BeginAnimation(..., null) 能把值立刻设回去，但它会连带摘掉 Trigger 挂着的动画链条，
    /// 万一 Trigger 之后不再重发，hover 就永久失灵 —— 修好一个弄坏一个。
    /// 用一条新的短动画回位，天然能被后续 Trigger 覆盖，无损。
    /// </summary>
    internal static class ButtonVisualReset
    {
        /// <summary>回位动画时长。要短：用户点了按钮，视觉该马上"松开"。</summary>
        private const int ResetMs = 120;

        /// <summary>点完按钮后延迟多久做"定音"复位。要覆盖最长的退出动画（0.22s）。</summary>
        public const int SettleMs = 280;

        /// <summary>把一个按钮的缩放 / 柔光放回常态。</summary>
        public static void One(Button b)
        {
            if (b == null) return;

            try
            {
                TimeSpan dur = TimeSpan.FromMilliseconds(ResetMs);

                ScaleTransform sc = b.Template == null ? null : b.Template.FindName("sc", b) as ScaleTransform;
                if (sc != null)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, dur));
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, dur));
                }

                Border glow = b.Template == null ? null : b.Template.FindName("glow", b) as Border;
                if (glow != null)
                    glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, dur));
            }
            catch { }
        }

        /// <summary>把一棵视觉树里所有按钮都放回常态。</summary>
        public static void All(DependencyObject root)
        {
            foreach (Button b in Buttons(root))
                One(b);
        }

        /// <summary>
        /// 复位一个按钮，并在 <see cref="SettleMs"/> 之后再复位一次定音。
        ///
        /// 【为什么要两次】点完按钮后，Trigger 的退出动画会在随后几十~几百毫秒内才跑完，
        /// 并且可能把值再写回去一次（实测：复位成 0 后又被写回 0.16）。
        /// 立即一次防闪现，延时一次定音。
        /// </summary>
        public static void OneSoon(Button b)
        {
            if (b == null) return;

            One(b);

            DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SettleMs) };
            t.Tick += delegate
            {
                t.Stop();
                One(b);
            };
            t.Start();
        }

        public static void AllSoon(DependencyObject root)
        {
            All(root);

            DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SettleMs) };
            t.Tick += delegate
            {
                t.Stop();
                All(root);
            };
            t.Start();
        }

        private static IEnumerable<Button> Buttons(DependencyObject root)
        {
            if (root == null) yield break;

            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);

                Button b = c as Button;
                if (b != null) yield return b;

                foreach (Button inner in Buttons(c))
                    yield return inner;
            }
        }
    }
}