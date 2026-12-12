using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace ConvenientToolbox.UI
{
    /// <summary>
    /// 质感绘制工具：细颗粒噪点、柔和投影、渐变、顶部高光。
    ///
    /// 【为什么要专门做这个】纯色块看起来"平"，是因为真实材质有颗粒、有光的变化、
    /// 有投影。现代 App（Fluent / Material）表面都会叠一层几乎看不见的噪点和
    /// 极淡的渐变，让界面从"色块拼图"变成"有厚度的面板"。这里就是这个"滤镜库"。
    ///
    /// 【性能提醒】所有效果都做了缓存：噪点图只生成一次，投影按尺寸缓存位图。
    /// 每帧只做 DrawImage，不会因为画阴影而卡。
    /// </summary>
    public static class Texture
    {
        #region 噪点（材质颗粒）

        private static Bitmap _noise;
        private static TextureBrush _noiseBrush;
        private static readonly Random Rnd = new Random(20261201);

        /// <summary>
        /// 128×128 的细颗粒贴图，透明度极低（5~13/255）。
        /// 平铺在色块上就像纸面/阳极氧化铝那种细微的颗粒感，肉眼几乎察觉不到，
        /// 但"有没有"差别很明显——没有会显得像 PPT 里的色块。
        /// </summary>
        public static Bitmap Noise
        {
            get
            {
                if (_noise != null) return _noise;

                Bitmap bmp = new Bitmap(128, 128);
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        int a = Rnd.Next(5, 13);
                        // 偏冷灰的颗粒，放在浅色背景上像纸纹，放在深色上像磨砂
                        bmp.SetPixel(x, y, Color.FromArgb(a, 96, 106, 124));
                    }
                }

                _noise = bmp;
                return _noise;
            }
        }

        /// <summary>在指定矩形内平铺噪点。rect 一般是控件的 ClientRectangle。</summary>
        public static void DrawNoise(Graphics g, Rectangle rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;

            if (_noiseBrush == null)
            {
                _noiseBrush = new TextureBrush(Noise, WrapMode.Tile);
            }

            // 纹理不变，只改平铺起点；复用画刷可以避免每个控件、每一帧都重新创建 GDI+ 对象。
            _noiseBrush.ResetTransform();
            _noiseBrush.TranslateTransform(rect.X, rect.Y);
            g.FillRectangle(_noiseBrush, rect);
        }

        /// <summary>插件卸载时释放静态缓存的位图，避免反复启停插件后仍占着 GDI 位图。</summary>
        public static void Shutdown()
        {
            foreach (Bitmap b in ShadowCache.Values)
            {
                try { b.Dispose(); } catch { }
            }

            ShadowCache.Clear();
            ShadowCacheOrder.Clear();
            ShadowCacheBytes = 0;

            if (_noiseBrush != null)
            {
                try { _noiseBrush.Dispose(); } catch { }
                _noiseBrush = null;
            }

            if (_noise != null)
            {
                try { _noise.Dispose(); } catch { }
                _noise = null;
            }
        }

        #endregion

        #region 柔和投影

        private const long ShadowCacheBudgetBytes = 20L * 1024 * 1024;
        private const int ShadowCacheMaxEntries = 24;

        /// <summary>
        /// 阴影尺寸与参数的组合键。
        /// 用结构体代替拼接字符串，绘制时不再为每个阴影分配一个临时 string。
        /// </summary>
        private struct ShadowKey : IEquatable<ShadowKey>
        {
            private readonly int _width;
            private readonly int _height;
            private readonly int _radius;
            private readonly int _blur;
            private readonly int _alpha;
            private readonly int _shift;

            public ShadowKey(int width, int height, int radius, int blur, int alpha, int shift)
            {
                _width = width;
                _height = height;
                _radius = radius;
                _blur = blur;
                _alpha = alpha;
                _shift = shift;
            }

            public bool Equals(ShadowKey other)
            {
                return _width == other._width &&
                       _height == other._height &&
                       _radius == other._radius &&
                       _blur == other._blur &&
                       _alpha == other._alpha &&
                       _shift == other._shift;
            }

            public override bool Equals(object obj)
            {
                return obj is ShadowKey && Equals((ShadowKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + _width;
                    hash = hash * 31 + _height;
                    hash = hash * 31 + _radius;
                    hash = hash * 31 + _blur;
                    hash = hash * 31 + _alpha;
                    hash = hash * 31 + _shift;
                    return hash;
                }
            }
        }

        private static readonly Dictionary<ShadowKey, Bitmap> ShadowCache =
            new Dictionary<ShadowKey, Bitmap>();
        private static readonly Queue<ShadowKey> ShadowCacheOrder = new Queue<ShadowKey>();
        private static long ShadowCacheBytes;

        /// <summary>
        /// 画一块圆角矩形元素的柔和外投影（像 iOS 卡片那种灰雾）。
        ///
        /// 【原理】GDI+ 没有"高斯模糊"，这里用"由外向内叠若干层半透明圆角矩形"近似：
        /// 外圈层数少、很淡，内圈层数多、叠起来更实，视觉上就是边缘柔化的阴影。
        /// 生成一次后按尺寸缓存，之后每帧只是一次 DrawImage。
        ///
        /// blur：扩散半径（像素），一般 6~10；
        /// alpha：最浓处的不透明度（0~255），浅色界面 18~45 比较自然；
        /// dy：投影整体下移的像素，模拟"光从上方来"。
        /// </summary>
        public static void DrawShadow(Graphics g, Rectangle body, int radius, int blur, int alpha, int dy)
        {
            if (body.Width <= 4 || body.Height <= 4 || blur <= 0 || alpha <= 0) return;

            int shift = dy > 0 ? dy : 0;
            ShadowKey key = new ShadowKey(body.Width, body.Height, radius, blur, alpha, shift);

            Bitmap bmp;
            if (!ShadowCache.TryGetValue(key, out bmp))
            {
                bmp = BuildShadow(body.Width, body.Height, radius, blur, alpha, shift);
                CacheShadow(key, bmp);
            }

            g.DrawImage(bmp, body.X - blur, body.Y - blur);
        }

        /// <summary>
        /// 阴影缓存同时限制"条数"和"估算显存/内存字节数"。
        /// 只按条数限制时，一组大窗口缩放产生的位图仍可能占用上百 MB。
        /// </summary>
        private static void CacheShadow(ShadowKey key, Bitmap bmp)
        {
            long bytes = (long)bmp.Width * bmp.Height * 4L;

            while (ShadowCacheOrder.Count > 0 &&
                   (ShadowCache.Count >= ShadowCacheMaxEntries ||
                    ShadowCacheBytes + bytes > ShadowCacheBudgetBytes))
            {
                ShadowKey oldest = ShadowCacheOrder.Dequeue();
                Bitmap old;
                if (!ShadowCache.TryGetValue(oldest, out old)) continue;

                ShadowCache.Remove(oldest);
                ShadowCacheBytes -= (long)old.Width * old.Height * 4L;
                try { old.Dispose(); } catch { }
            }

            ShadowCache[key] = bmp;
            ShadowCacheOrder.Enqueue(key);
            ShadowCacheBytes += bytes;
        }

        private static Bitmap BuildShadow(int w, int h, int radius, int blur, int alpha, int shift)
        {
            Bitmap bmp = new Bitmap(w + blur * 2, h + blur * 2 + shift);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;

                // 每一层的权重按平方衰减，叠加后边缘的浓度曲线接近三次方，看着自然
                double weightSum = 0;
                for (int i = 1; i <= blur; i++)
                {
                    double f = 1.0 - (double)i / blur;
                    weightSum += f * f;
                }
                if (weightSum < 0.001) weightSum = 1;

                for (int i = blur; i >= 1; i--)
                {
                    double f = 1.0 - (double)i / blur;
                    int a = (int)Math.Round(alpha * (f * f) / weightSum);
                    if (a <= 0) continue;
                    if (a > 200) a = 200;

                    Rectangle r = new Rectangle(blur - i, blur - i + shift, w + i * 2, h + i * 2);
                    using (GraphicsPath p = Theme.RoundedRect(r, radius + i))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 30, 41, 59)))
                    {
                        g.FillPath(b, p);
                    }
                }
            }
            return bmp;
        }

        #endregion

        #region 渐变与高光

        /// <summary>垂直渐变填充圆角矩形（从 top 色到 bottom 色）</summary>
        public static void FillGradient(Graphics g, Rectangle r, int radius, Color top, Color bottom)
        {
            if (r.Width <= 0 || r.Height <= 0) return;

            using (GraphicsPath path = Theme.RoundedRect(r, radius))
            using (LinearGradientBrush lb = new LinearGradientBrush(
                new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)),
                top, bottom, LinearGradientMode.Vertical))
            {
                g.FillPath(lb, path);
            }
        }

        /// <summary>
        /// 顶部内高光：圆角矩形内侧最上面一条 1px 的白色半透明线。
        /// 这是"玻璃/亚克力"质感的关键细节——有了它，色块立刻像"凸起的实体"。
        /// </summary>
        public static void DrawTopHighlight(Graphics g, Rectangle r, int radius, int alpha)
        {
            if (r.Width <= radius * 2 + 4 || alpha <= 0) return;

            using (GraphicsPath path = Theme.RoundedRect(r, radius))
            using (Pen p = new Pen(Color.FromArgb(alpha, 255, 255, 255)))
            {
                GraphicsState st = g.Save();
                g.SetClip(path);
                g.DrawLine(p, r.X + radius, r.Y + 1, r.Right - radius, r.Y + 1);
                g.Restore(st);
            }
        }

        /// <summary>底部内暗边：让卡片有"压住背景"的重量感</summary>
        public static void DrawBottomShade(Graphics g, Rectangle r, int radius, int alpha)
        {
            if (r.Width <= radius * 2 + 4 || alpha <= 0) return;

            using (GraphicsPath path = Theme.RoundedRect(r, radius))
            {
                GraphicsState st = g.Save();
                g.SetClip(path);
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Bottom - 6, r.Width, 6),
                    Color.FromArgb(0, 30, 41, 59), Color.FromArgb(alpha, 30, 41, 59),
                    LinearGradientMode.Vertical))
                {
                    g.FillRectangle(lb, r.X, r.Bottom - 6, r.Width, 6);
                }
                g.Restore(st);
            }
        }

        #endregion
    }
}
