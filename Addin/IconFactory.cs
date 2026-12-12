using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 工具栏图标工厂 —— 按功能各画一套，六档尺寸分别从矢量重绘。
    ///
    /// 【为什么不用 png 资源文件】
    ///   1. SolidWorks 的图标挂在 CommandGroup 上、按"图标序号"取。
    ///      一个功能要占 6 个槽（20/32/40/64/96/128），三个功能就是 18 张图。
    ///      维护 18 个二进制文件，改一笔颜色要重做 18 次，不现实。
    ///   2. 图标必须"每个尺寸单独出图"，不能用 128 缩到 20 —— 缩出来的 20px 一定糊。
    ///      代码画就天然满足：每档都是按该尺寸重新光栅化。
    ///
    /// 【图标的画法】32×32 的逻辑画布，按 size/32 缩放后绘制。
    ///   GDI+ 会把笔宽一起缩放，所以逻辑线宽写 1.6~2.4 即可，
    ///   20px 那档再额外加粗 25%，因为 1px 的线在小图标上会"消失"。
    ///
    /// 【配色】三个功能三种色相，远看靠颜色分、近看靠形状分：
    ///   配置整理 = 黄（品牌色）  插件更新 = 绿（升级）  文件整理 = 蓝（归档）
    ///   黄底必须用深色符号 —— 白符号在黄底上对比度只有 1.9:1，糊成一片。
    /// </summary>
    internal static class IconFactory
    {
        /// <summary>六档尺寸，顺序必须和 SolidWorks 期望的一致</summary>
        public static readonly int[] Sizes = new int[] { 20, 32, 40, 64, 96, 128 };

        /// <summary>一个功能占 6 个图标槽</summary>
        public const int SlotsPerFeature = 6;

        public enum Glyph
        {
            Config,
            Update,
            Files,

            /// <summary>自动出图：图纸 + 尺寸线。原来它和「文件整理」共用 Files，按钮上两张图一模一样。</summary>
            AutoDrawing,

            Shell
        }

        /// <summary>
        /// 生成全部图标，返回文件路径数组。
        /// 顺序：功能 0 的 20/32/40/64/96/128，功能 1 的 20/32/…，以此类推。
        /// 调用方拿到后直接赋给 ICommandGroup.IconList。
        /// </summary>
        public static string[] BuildAll(Glyph[] glyphs, string stamp)
        {
            if (glyphs == null || glyphs.Length == 0) return null;

            string dir = Path.Combine(Path.GetTempPath(), "ConvenientToolbox", "icons", stamp);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                AddinLog.Write("创建图标目录失败：" + ex.Message);
                return null;
            }

            List<string> list = new List<string>(glyphs.Length * Sizes.Length);

            foreach (Glyph gl in glyphs)
            {
                foreach (int size in Sizes)
                {
                    string path = Path.Combine(dir,
                        gl.ToString().ToLowerInvariant() + "_" + size + ".png");

                    // 同一版本内反复启动不重复画：文件已在就直接用
                    if (!File.Exists(path))
                    {
                        try
                        {
                            Draw(gl, size, path);
                        }
                        catch (Exception ex)
                        {
                            AddinLog.Write("画图标失败（" + gl + " " + size + "px）：" + ex.Message);
                            return null;
                        }
                    }

                    list.Add(path);
                }
            }

            return list.ToArray();
        }

        #region 绘制

        private static void Draw(Glyph gl, int size, string path)
        {
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                // 逻辑坐标 32×32 → 实际像素
                float k = size / 32f;
                g.ScaleTransform(k, k);

                // 小图标把笔画整体加粗：20px 时 1.6 逻辑宽只剩 1.0 像素，会"断"
                float boost = size <= 24 ? 1.28f : (size <= 40 ? 1.10f : 1.0f);

                // 小尺寸把底块内缩 0.4：抗锯齿的边缘会吃掉最外一圈像素
                float inset = size <= 24 ? 0.4f : 0f;

                Color bg, fg;
                switch (gl)
                {
                    case Glyph.Config:
                        bg = Color.FromArgb(240, 168, 0);     // 黄
                        fg = Color.FromArgb(23, 26, 31);      // 深色符号
                        break;

                    case Glyph.Update:
                        bg = Color.FromArgb(14, 159, 110);    // 绿
                        fg = Color.White;
                        break;

                    case Glyph.AutoDrawing:
                        bg = Color.FromArgb(0, 158, 190);     // 青（"画图"的冷色调，和蓝/绿/黄都区分得开）
                        fg = Color.White;
                        break;

                    case Glyph.Shell:
                        bg = Color.FromArgb(124, 92, 255);    // 紫（实验性入口，和三个正式功能区分开）
                        fg = Color.White;
                        break;

                    default:
                        bg = Color.FromArgb(47, 111, 237);    // 蓝
                        fg = Color.White;
                        break;
                }

                RectangleF box = new RectangleF(inset, inset, 32f - inset * 2, 32f - inset * 2);

                using (GraphicsPath plate = RoundRect(box, 7f))
                {
                    using (SolidBrush b = new SolidBrush(bg))
                    {
                        g.FillPath(b, plate);
                    }
                }

                switch (gl)
                {
                    case Glyph.Config: DrawConfig(g, bg, fg, boost); break;
                    case Glyph.Update: DrawUpdate(g, fg, boost); break;
                    case Glyph.AutoDrawing: DrawDrawing(g, fg, boost); break;
                    case Glyph.Shell: DrawShell(g, fg, boost); break;
                    default: DrawFiles(g, fg, boost); break;
                }

                bmp.Save(path, ImageFormat.Png);
            }
        }

        /// <summary>
        /// 配置整理：两张叠起来的卡片 + 一个勾。
        /// 后卡只描边、前卡填实，形成"层叠"；勾用底色画在前卡上。
        /// </summary>
        private static void DrawConfig(Graphics g, Color bg, Color fg, float boost)
        {
            using (GraphicsPath back = RoundRect(new RectangleF(8.2f, 6.2f, 13f, 15f), 2.4f))
            using (Pen p = new Pen(fg, 1.5f * boost))
            {
                g.DrawPath(p, back);
            }

            using (GraphicsPath front = RoundRect(new RectangleF(11.4f, 10.4f, 13f, 15f), 2.4f))
            using (SolidBrush b = new SolidBrush(fg))
            {
                g.FillPath(b, front);
            }

            using (Pen p = new Pen(bg, 1.9f * boost))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                g.DrawLines(p, new PointF[]
                {
                    new PointF(15.4f, 17.4f),
                    new PointF(17.7f, 19.8f),
                    new PointF(21.0f, 15.6f)
                });
            }
        }

        /// <summary>插件更新：向下箭头 + 底部托盘（下载并落地新版本）</summary>
        private static void DrawUpdate(Graphics g, Color fg, float boost)
        {
            using (Pen p = new Pen(fg, 2.4f * boost))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                g.DrawLine(p, 16f, 7f, 16f, 19.4f);
                g.DrawLines(p, new PointF[]
                {
                    new PointF(11.6f, 15.0f),
                    new PointF(16f, 19.4f),
                    new PointF(20.4f, 15.0f)
                });

                g.DrawLine(p, 8.6f, 23.6f, 23.4f, 23.6f);
            }
        }

        /// <summary>
        /// 自动出图：一张图纸，里面画了零件轮廓和一条尺寸线。
        ///
        /// 【为什么不是铅笔/尺子】这种"工具图标"放在工具栏里跟别的制图软件撞脸，
        /// 而且看不出这个功能到底产出什么。用"图纸 + 尺寸"直接对应它的产物：工程图。
        /// 20px 下只保留三样东西：纸边、中心轮廓、一条带两端端线的尺寸 —— 再多就糊成一团。
        /// </summary>
        private static void DrawDrawing(Graphics g, Color fg, float boost)
        {
            float w = 1.5f * boost;

            using (Pen p = new Pen(fg, w))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                // 图纸外框
                using (GraphicsPath sheet = RoundRect(new RectangleF(4.6f, 5.4f, 22.8f, 21.2f), 2.2f))
                {
                    g.DrawPath(p, sheet);
                }

                // 零件轮廓（俯视图）
                using (GraphicsPath part = RoundRect(new RectangleF(9.4f, 9.0f, 13.2f, 8.4f), 1.2f))
                {
                    g.DrawPath(p, part);
                }

                // 尺寸线：两端端线 + 中间横线
                g.DrawLine(p, 10.6f, 20.0f, 10.6f, 23.0f);
                g.DrawLine(p, 21.4f, 20.0f, 21.4f, 23.0f);
                g.DrawLine(p, 10.6f, 21.5f, 21.4f, 21.5f);
            }
        }

        /// <summary>
        /// 文件整理：一根节点 + 两个子节点的层级树。
        /// 这是"按装配层级归档"最直观的图形 —— 一个装配体带两个子件。
        /// </summary>
        private static void DrawFiles(Graphics g, Color fg, float boost)
        {
            float w = 1.6f * boost;

            using (SolidBrush b = new SolidBrush(fg))
            using (Pen p = new Pen(fg, w))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                // 连线先画，节点后画 —— 否则线会盖在方块上，接缝处出现毛刺
                g.DrawLine(p, 12.4f, 16.5f, 15.5f, 16.5f);
                g.DrawLine(p, 15.5f, 9.5f, 15.5f, 23.5f);
                g.DrawLine(p, 15.5f, 9.5f, 19.6f, 9.5f);
                g.DrawLine(p, 15.5f, 23.5f, 19.6f, 23.5f);

                using (GraphicsPath root = RoundRect(new RectangleF(4.4f, 13f, 8f, 7f), 1.6f))
                    g.FillPath(b, root);

                using (GraphicsPath c1 = RoundRect(new RectangleF(19.6f, 6f, 8f, 7f), 1.6f))
                    g.FillPath(b, c1);

                using (GraphicsPath c2 = RoundRect(new RectangleF(19.6f, 20f, 8f, 7f), 1.6f))
                    g.FillPath(b, c2);
            }
        }

        /// <summary>
        /// 新版界面：一个应用窗口 —— 顶部标题条 + 左侧导航条 + 右侧两块内容。
        /// 和它的实际形态对得上（左边一条导航、右边工作区），不玩抽象符号。
        /// </summary>
        private static void DrawShell(Graphics g, Color fg, float boost)
        {
            float w = 1.6f * boost;

            using (Pen p = new Pen(fg, w))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                // 外框
                using (GraphicsPath frame = RoundRect(new RectangleF(4.6f, 6.2f, 22.8f, 19.6f), 3f))
                    g.DrawPath(p, frame);

                // 标题横条：把窗口分成"头 + 身子"
                g.DrawLine(p, 5.4f, 12.2f, 26.6f, 12.2f);
            }

            using (SolidBrush b = new SolidBrush(fg))
            {
                // 左侧导航条（填实，代表那一条玻璃导航）
                using (GraphicsPath nav = RoundRect(new RectangleF(8f, 15f, 3.4f, 8f), 1.2f))
                    g.FillPath(b, nav);

                // 右侧两行内容
                using (GraphicsPath l1 = RoundRect(new RectangleF(14.2f, 15.4f, 9.4f, 2.6f), 1.1f))
                    g.FillPath(b, l1);

                using (GraphicsPath l2 = RoundRect(new RectangleF(14.2f, 20.2f, 6.4f, 2.6f), 1.1f))
                    g.FillPath(b, l2);
            }
        }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();

            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;

            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }

        #endregion
    }
}
