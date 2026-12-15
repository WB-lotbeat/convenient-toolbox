using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ConvenientToolbox.UI2.Controls
{
    /// <summary>
    /// 环形进度。
    ///
    /// 【为什么自绘而不拼 ArcSegment】拼 Geometry 需要三个控件加路径，
    /// 光是"圆头"和"起点角度"就要算半天；这里一次 OnRender 画完，
    /// 数值变化只重画一条弧，代价极低（比一个 DropShadowEffect 便宜得多）。
    ///
    /// 【为什么不用 ProgressBar】长条只能表达"百分比"，环形还能在中间放数字，
    /// 而且在小卡片里环形不占宽度 —— 左侧统计卡本来就只有 370 宽。
    /// </summary>
    public sealed class RingProgress : FrameworkElement
    {
        private double _shown;          // 当前实际画出来的值（动画中间值）

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register("Value", typeof(double), typeof(RingProgress),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged));

        public static readonly DependencyProperty ThicknessProperty =
            DependencyProperty.Register("Thickness", typeof(double), typeof(RingProgress),
                new FrameworkPropertyMetadata(5.0, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>进度弧的颜色</summary>
        public static readonly DependencyProperty TintProperty =
            DependencyProperty.Register("Tint", typeof(Brush), typeof(RingProgress),
                new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>轨道颜色</summary>
        public static readonly DependencyProperty TrackProperty =
            DependencyProperty.Register("Track", typeof(Brush), typeof(RingProgress),
                new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value
        {
            get { return (double)GetValue(ValueProperty); }
            set { SetValue(ValueProperty, value); }
        }

        public double Thickness
        {
            get { return (double)GetValue(ThicknessProperty); }
            set { SetValue(ThicknessProperty, value); }
        }

        public Brush Tint
        {
            get { return (Brush)GetValue(TintProperty); }
            set { SetValue(TintProperty, value); }
        }

        public Brush Track
        {
            get { return (Brush)GetValue(TrackProperty); }
            set { SetValue(TrackProperty, value); }
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            RingProgress r = d as RingProgress;
            if (r == null) return;

            double from = r._shown;
            double to = (double)e.NewValue;

            // 值变化走动画：数字和弧一起长出来，比直接跳变"贵气"得多
            DoubleAnimation a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(650))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            r.BeginAnimation(ShownProperty, a);
        }

        private static readonly DependencyProperty ShownProperty =
            DependencyProperty.Register("Shown", typeof(double), typeof(RingProgress),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnShownChanged));

        private static void OnShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            RingProgress r = d as RingProgress;
            if (r != null) r._shown = (double)e.NewValue;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            double t = Thickness;
            double radius = Math.Min(w, h) / 2 - t / 2;
            if (radius <= 0) return;

            Point c = new Point(w / 2, h / 2);

            // 轨道：整圈淡色
            dc.DrawEllipse(null, new Pen(Track, t), c, radius, radius);

            double pct = Math.Max(0, Math.Min(100, _shown));
            if (pct <= 0.5) return;

            // 进度弧：从 12 点方向顺时针
            double angle = pct / 100.0 * 359.999;   // 满值留一丝缝，避免起终点重合画出毛刺
            Point start = new Point(c.X, c.Y - radius);
            double rad = angle * Math.PI / 180.0;
            Point end = new Point(c.X + radius * Math.Sin(rad), c.Y - radius * Math.Cos(rad));

            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0,
                          angle > 180, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();

            Pen pen = new Pen(Tint, t)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawGeometry(null, pen, g);
        }
    }

    /// <summary>
    /// 滚动的数字。
    ///
    /// 【为什么要自己做一个】统计卡上的数字是"全页最显眼的东西"，
    /// 它从 0 跳到 54 和从 0 滚到 54，给用户的心理感受完全不同 ——
    /// 后者会让"扫描完成了"这件事变得可感知。
    ///
    /// 上下两个 TextBlock 叠在同一格里、整格 ClipToBounds：
    /// 旧值向上滚出、新值从下面滚进来，和老虎机同一个原理。
    /// </summary>
    public sealed class NumberRoll : Grid
    {
        private readonly TextBlock _old;
        private readonly TextBlock _new;
        private bool _ready;

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register("Value", typeof(double), typeof(NumberRoll),
                new FrameworkPropertyMetadata(0.0, OnValueChanged));

        /// <summary>小数位数（统计量都是整数，默认 0）</summary>
        public static readonly DependencyProperty DecimalsProperty =
            DependencyProperty.Register("Decimals", typeof(int), typeof(NumberRoll),
                new FrameworkPropertyMetadata(0));

        public NumberRoll()
        {
            ClipToBounds = true;

            _old = new TextBlock { Opacity = 0, HorizontalAlignment = HorizontalAlignment.Right };
            _new = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };

            _old.RenderTransform = new TranslateTransform();
            _new.RenderTransform = new TranslateTransform();

            Children.Add(_old);
            Children.Add(_new);

            _ready = true;
            Render();
        }

        public double Value
        {
            get { return (double)GetValue(ValueProperty); }
            set { SetValue(ValueProperty, value); }
        }

        public int Decimals
        {
            get { return (int)GetValue(DecimalsProperty); }
            set { SetValue(DecimalsProperty, value); }
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            NumberRoll r = d as NumberRoll;
            if (r == null || !r._ready) return;

            double from = (double)e.OldValue;
            double to = (double)e.NewValue;

            // 第一次赋值（从 0 到真实值）也算一次滚动 —— 打开页面时数字"长出来"，很舒服
            r.Roll(r.Format(from), r.Format(to));
        }

        // ---- 外观：Grid 本身没有 FontSize/Foreground，必须自己传下去 ----
        public static readonly DependencyProperty TextSizeProperty =
            DependencyProperty.Register("TextSize", typeof(double), typeof(NumberRoll),
                new PropertyMetadata(double.NaN, OnLookChanged));

        public static readonly DependencyProperty TextWeightProperty =
            DependencyProperty.Register("TextWeight", typeof(FontWeight), typeof(NumberRoll),
                new PropertyMetadata(FontWeights.Normal, OnLookChanged));

        public static readonly DependencyProperty TintProperty =
            DependencyProperty.Register("Tint", typeof(Brush), typeof(NumberRoll),
                new PropertyMetadata(null, OnLookChanged));

        public double TextSize
        {
            get { return (double)GetValue(TextSizeProperty); }
            set { SetValue(TextSizeProperty, value); }
        }

        public FontWeight TextWeight
        {
            get { return (FontWeight)GetValue(TextWeightProperty); }
            set { SetValue(TextWeightProperty, value); }
        }

        public Brush Tint
        {
            get { return (Brush)GetValue(TintProperty); }
            set { SetValue(TintProperty, value); }
        }

        private static void OnLookChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            NumberRoll r = d as NumberRoll;
            if (r == null || !r._ready) return;

            double fs = r.TextSize;
            if (!double.IsNaN(fs) && fs > 0)
            {
                r._old.FontSize = fs;
                r._new.FontSize = fs;
            }

            r._old.FontWeight = r.TextWeight;
            r._new.FontWeight = r.TextWeight;

            if (r.Tint != null)
            {
                r._old.Foreground = r.Tint;
                r._new.Foreground = r.Tint;
            }
        }

        private string Format(double v)
        {
            int d = Decimals;
            return d <= 0
                ? Math.Round(v).ToString(CultureInfo.InvariantCulture)
                : v.ToString("F" + d, CultureInfo.InvariantCulture);
        }

        private void Roll(string oldText, string newText)
        {
            if (oldText == newText)
            {
                _new.Text = newText;
                return;
            }

            _old.Text = oldText;
            _new.Text = newText;

            // Grid 没有 FontSize（它是 Panel，不是 TextBlock）；
            // 字高从子 TextBlock 的继承值取，取不到就按 12 号字估
            double fs = _new.FontSize;
            if (double.IsNaN(fs) || fs <= 0) fs = 12;
            double h = ActualHeight > 0 ? ActualHeight : fs * 1.7;
            TranslateTransform to = _old.RenderTransform as TranslateTransform;
            TranslateTransform tn = _new.RenderTransform as TranslateTransform;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(320);

            _old.Opacity = 1;
            _new.Opacity = 1;

            if (to != null)
            {
                to.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, -h, dur) { EasingFunction = ease });
            }
            if (tn != null)
            {
                tn.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(h, 0, dur) { EasingFunction = ease });
            }

            DoubleAnimation fade = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
            fade.Completed += delegate { _old.Opacity = 0; };
            _old.BeginAnimation(OpacityProperty, fade);
        }

        private void Render()
        {
            _new.Text = Format(Value);
        }
    }

    /// <summary>命令面板里的一条：标题 + 说明 + 执行动作</summary>
    public sealed class PaletteEntry
    {
        // 【必须是属性，不能是字段】WPF 的 Binding 只认属性 ——
        // 写成 public string Title; 面板里每一行都会渲染成空白，
        // 而且不报错，非常难查（这次就是这么被坑到的）。
        public string Title { get; set; }

        public string Hint { get; set; }

        public Action Run;

        public PaletteEntry() { }

        public PaletteEntry(string title, string hint, Action run)
        {
            Title = title;
            Hint = hint;
            Run = run;
        }
    }

    /// <summary>
    /// 能往命令面板里贡献动作的页面实现这个接口。
    ///
    /// 【为什么要接口而不是写死】每个页面能做的事不一样（配置整理有"生成配置"，
    /// 插件更新有"立即更新"）。Shell 只负责把当前页交上来的清单展示成面板，
    /// 新增功能时不用改 Shell 一行代码。
    /// </summary>
    public interface IPaletteSource
    {
        IEnumerable<PaletteEntry> GetPalette();
    }
}