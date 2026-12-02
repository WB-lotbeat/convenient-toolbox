using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ConvenientToolbox.UI
{
    /// <summary>
    /// 缓动函数（Easing）。
    ///
    /// 【小白说明】动画如果速度均匀（匀速），看起来会很"机械"；
    /// 真实世界里物体加速、减速都有惯性，所以要用一条"曲线"控制进度：
    /// 输入 0~1（时间进度），输出 0~1（位置进度），输出不是直线就叫缓动。
    /// 这里只放最常用的几个，够用且好理解。
    /// </summary>
    public static class Easing
    {
        /// <summary>匀速，无缓动</summary>
        public static double Linear(double t)
        {
            return t;
        }

        /// <summary>先快后慢（最常用：悬停、展开、淡入）</summary>
        public static double OutCubic(double t)
        {
            double u = 1.0 - t;
            return 1.0 - u * u * u;
        }

        /// <summary>先快后慢，收尾更柔和</summary>
        public static double OutQuart(double t)
        {
            double u = 1.0 - t;
            return 1.0 - u * u * u * u;
        }

        /// <summary>两头慢、中间快</summary>
        public static double InOutCubic(double t)
        {
            if (t < 0.5) return 4.0 * t * t * t;

            double u = -2.0 * t + 2.0;
            return 1.0 - (u * u * u) / 2.0;
        }

        /// <summary>冲过头再回弹一点（用于"点击弹一下"这种俏皮效果）</summary>
        public static double OutBack(double t)
        {
            const double c1 = 1.70158;
            const double c3 = c1 + 1.0;
            double u = t - 1.0;
            return 1.0 + c3 * u * u * u + c1 * u * u;
        }
    }

    /// <summary>
    /// 平滑过渡值：把一个数从当前值"追"到目标值。
    ///
    /// 【为什么不用固定时长补间】悬停这种交互，鼠标可能来回快速划入划出。
    /// 固定时长的动画每次都要从头播，看起来很"跳"；
    /// 这种"指数趋近"的写法永远从当前位置继续追，中途改变方向也很自然，
    /// 而且代码只有 3 行，是界面动效里最划算的做法。
    ///
    /// Tau（时间常数）越小追得越快：0.06 很利落，0.12 偏柔和。
    /// </summary>
    public class Smooth
    {
        private double _value;
        private double _target;

        /// <summary>时间常数（秒）。越小越快</summary>
        public double Tau = 0.085;

        /// <summary>收敛阈值：差距小于它就当作已经到位，停止动画（省 CPU）</summary>
        public double Epsilon = 0.0012;

        /// <summary>当前值（绘制时读这个）</summary>
        public double Value
        {
            get { return _value; }
        }

        /// <summary>目标值（交互时改这个）</summary>
        public double Target
        {
            get { return _target; }
            set { _target = value; }
        }

        /// <summary>是否已经停在目标上</summary>
        public bool Settled
        {
            get { return Math.Abs(_target - _value) < Epsilon; }
        }

        /// <summary>
        /// 推进一步。返回 true 表示"还在动，需要继续刷新"。
        /// dt 是这一帧经过的秒数。
        /// </summary>
        public bool Step(double dt)
        {
            if (Settled)
            {
                _value = _target;
                return false;
            }

            double k = 1.0 - Math.Exp(-dt / Math.Max(0.001, Tau));
            _value += (_target - _value) * k;

            if (Math.Abs(_target - _value) < Epsilon)
            {
                _value = _target;
                return false;
            }
            return true;
        }

        /// <summary>直接跳到某个值（不做动画）</summary>
        public void Snap(double v)
        {
            _value = v;
            _target = v;
        }
    }

    /// <summary>
    /// 一次性补间：在固定时长内从 A 走到 B，走完就结束。
    /// 用于"涟漪扩散""数字滚动""扫光"这类有明确开始和结束的动画。
    /// </summary>
    public class Tween
    {
        private double _elapsed;

        /// <summary>总时长（毫秒）</summary>
        public double Duration = 400;

        /// <summary>起点</summary>
        public double From;

        /// <summary>终点</summary>
        public double To;

        /// <summary>线性进度 0~1</summary>
        public double Progress
        {
            get
            {
                if (Duration <= 0) return 1.0;
                double p = _elapsed / Duration;
                if (p < 0) return 0;
                if (p > 1) return 1;
                return p;
            }
        }

        /// <summary>当前值（线性）</summary>
        public double Value
        {
            get { return From + (To - From) * Progress; }
        }

        /// <summary>是否已经播完</summary>
        public bool Done
        {
            get { return _elapsed >= Duration; }
        }

        public Tween()
        {
        }

        public Tween(double from, double to, double durationMs)
        {
            Restart(from, to, durationMs);
        }

        /// <summary>从头开始播</summary>
        public void Restart(double from, double to, double durationMs)
        {
            From = from;
            To = to;
            Duration = durationMs;
            _elapsed = 0;
        }

        /// <summary>推进一步。返回 true 表示还在播</summary>
        public bool Step(double dtMs)
        {
            if (_elapsed >= Duration) return false;

            _elapsed += dtMs;
            if (_elapsed >= Duration)
            {
                _elapsed = Duration;
                return false;      // 这一帧算"最后一帧"，调用方通常还需要重绘一次
            }
            return true;
        }
    }

    /// <summary>
    /// 全局动画驱动。
    ///
    /// 【设计要点】整个程序只用一个 System.Windows.Forms.Timer（约 66 帧/秒），
    /// 所有控件把自己的"推进函数"注册进来，由这一个定时器统一驱动。
    ///
    /// 这么做有三个好处：
    ///   1. 不会有几十个定时器同时跑，SolidWorks 里也不会卡；
    ///   2. 没有动画时定时器自动停掉，完全零开销；
    ///   3. 每个控件只在"自己还在动"的时候才重绘，静止时完全不耗性能。
    ///
    /// 用法（控件内部）：
    ///   Animator.Run(this, StepAnim);
    ///   private bool StepAnim(double dt) { ...; return 还在动; }
    /// 回调返回 false 就自动注销，不用手动清理。控件被 Dispose 时也会自动注销。
    /// </summary>
    public static class Animator
    {
        /// <summary>帧间隔：15ms ≈ 66fps，够顺滑又不会吃满 CPU</summary>
        private const int IntervalMs = 15;

        /// <summary>单帧最大推进时间：万一卡了一下，不要一步跳太远（会闪）</summary>
        private const double MaxStep = 0.05;

        private static readonly Dictionary<Control, Func<double, bool>> _steps =
            new Dictionary<Control, Func<double, bool>>();

        /// <summary>登记顺序（回调里可能增删，遍历用它而不是直接遍历字典）</summary>
        private static readonly List<Control> _order = new List<Control>();

        private static Timer _timer;
        private static double _lastMs;

        /// <summary>总开关：低配机器上可以设 false 关掉全部动画</summary>
        public static bool Enabled = true;

        /// <summary>把一个控件加入动画驱动。同一个控件重复调用只会替换回调。</summary>
        public static void Run(Control owner, Func<double, bool> step)
        {
            if (owner == null || step == null || owner.IsDisposed) return;

            if (!_steps.ContainsKey(owner))
            {
                _order.Add(owner);
                owner.Disposed += OnOwnerDisposed;
            }
            _steps[owner] = step;

            if (Enabled) EnsureTimer();
        }

        /// <summary>注销某个控件的动画</summary>
        public static void Stop(Control owner)
        {
            if (owner == null) return;

            if (_steps.Remove(owner))
            {
                _order.Remove(owner);
                owner.Disposed -= OnOwnerDisposed;
            }
        }

        /// <summary>插件卸载时调用，停掉定时器，避免 SolidWorks 退出时出问题</summary>
        public static void Shutdown()
        {
            _steps.Clear();
            _order.Clear();

            if (_timer != null)
            {
                try { _timer.Stop(); } catch { }
                try { _timer.Dispose(); } catch { }
                _timer = null;
            }
        }

        private static void OnOwnerDisposed(object sender, EventArgs e)
        {
            Control c = sender as Control;
            if (c == null) return;

            _steps.Remove(c);
            _order.Remove(c);

            if (_order.Count == 0 && _timer != null) _timer.Stop();
        }

        private static void EnsureTimer()
        {
            if (_timer == null)
            {
                _timer = new Timer();
                _timer.Interval = IntervalMs;
                _timer.Tick += OnTick;
                _lastMs = NowMs();
                _timer.Start();
                return;
            }

            if (!_timer.Enabled)
            {
                _lastMs = NowMs();     // 重新启动时重置时间基准，否则会算出一个巨大的 dt
                _timer.Start();
            }
        }

        private static double NowMs()
        {
            return DateTime.UtcNow.Ticks / 10000.0;
        }

        private static void OnTick(object sender, EventArgs e)
        {
            double now = NowMs();
            double dt = (now - _lastMs) / 1000.0;
            _lastMs = now;

            if (dt <= 0) return;
            if (dt > MaxStep) dt = MaxStep;

            // 倒序遍历：注册新控件时是追加到末尾，不影响本轮已经取到的下标
            int n = _order.Count;
            for (int i = n - 1; i >= 0; i--)
            {
                if (i >= _order.Count) continue;

                Control c = _order[i];
                if (c == null) { _order.RemoveAt(i); continue; }

                Func<double, bool> step;
                if (!_steps.TryGetValue(c, out step))
                {
                    RemoveAt(i, null);
                    continue;
                }

                bool more;
                if (c.IsDisposed)
                {
                    more = false;
                }
                else
                {
                    try { more = step(dt); }
                    catch { more = false; }     // 单个控件出错不能拖垮整个界面
                }

                if (!more)
                {
                    RemoveAt(i, c);
                    continue;
                }

                if (c.Visible) c.Invalidate();
            }

            if (_order.Count == 0 && _timer != null) _timer.Stop();
        }

        /// <summary>安全删除第 i 项（回调里可能已经改动过列表）</summary>
        private static void RemoveAt(int i, Control expect)
        {
            if (i < 0 || i >= _order.Count) return;

            if (expect == null || ReferenceEquals(_order[i], expect))
            {
                Control c = _order[i];
                _order.RemoveAt(i);
                if (c != null) _steps.Remove(c);
            }
            else
            {
                _order.Remove(expect);
                _steps.Remove(expect);
            }
        }
    }
}
