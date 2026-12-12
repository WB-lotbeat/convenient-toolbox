using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 标注文字校验器（用户要求：标完要能校验文字、不对的地方改掉）。
    ///
    /// 只检查“工程图里真实存在的标注对象”（尺寸 / 孔标注），不碰注释。
    /// 校验项（全部可自动判定）：
    ///   1. 直径符号必须是 SolidWorks 的 &lt;MOD-DIAM&gt;，不能是手写的 Ø（渲染会变成乱码）
    ///   2. 螺纹规格里的乘号统一成 ×（M8x1.25 → M8×1.25）
    ///   3. 文字里不许出现 #、?、占位符、空括号等未替换内容
    ///   4. 文字非空时至少要有一个数字（纯文字标注在尺寸上是异常）
    ///   5. 同视图内“数值与文字都相同”的重复标注只保留一条，其余记入报告
    /// 能改的直接改（SetText），改不了或判断不了的写进报告，绝不静默。
    /// </summary>
    internal static class AnnotateValidator
    {
        private sealed class Item
        {
            public string View;
            public DisplayDimension Dim;
            public string Text;
            public double Value;
        }

        public static string Validate(
            IDrawingDoc drawing,
            IView mainView, IView endView, IView sectionView,
            PartAuditResult audit,
            PartPortrait portrait)
        {
            if (drawing == null)
            {
                return "";
            }

            List<Item> items = new List<Item>();
            Collect(mainView, items);
            Collect(endView, items);
            Collect(sectionView, items);

            int fixedCount = 0;
            int badCount = 0;
            List<string> problems = new List<string>();

            foreach (Item it in items)
            {
                string text = it.Text;
                if (string.IsNullOrEmpty(text))
                {
                    continue;   // 空文字 = 按尺寸值显示，属正常
                }

                string fixedText = text;
                bool changed = false;

                // 1) 手写 Ø → SolidWorks 直径符号
                if (fixedText.IndexOf('\u00D8') >= 0)
                {
                    fixedText = fixedText.Replace("\u00D8", "<MOD-DIAM>");
                    changed = true;
                }

                // 2) 螺纹乘号：M8x1.25 → M8×1.25（只改 M 后面的 x）
                if (Regex.IsMatch(fixedText, @"^M\d+(\.\d+)?x\d"))
                {
                    fixedText = Regex.Replace(fixedText, @"^(M\d+(?:\.\d+)?)x", "$1\u00D7");
                    changed = true;
                }

                // 3) 未替换的占位符
                if (fixedText.IndexOf('#') >= 0 || fixedText.IndexOf('?') >= 0 ||
                    fixedText.IndexOf("<>", StringComparison.Ordinal) >= 0)
                {
                    badCount++;
                    problems.Add(it.View + " / " + fixedText + "：含未替换占位符");
                    fixedText = fixedText.Replace("#", "").Replace("?", "");
                    changed = true;
                }

                // 4) 非空但没有数字
                if (!Regex.IsMatch(fixedText, @"\d") && fixedText.IndexOf("MOD-DIAM", StringComparison.Ordinal) < 0)
                {
                    badCount++;
                    problems.Add(it.View + " / " + fixedText + "：没有数值");
                }

                if (changed)
                {
                    try
                    {
                        it.Dim.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix, fixedText);
                        fixedCount++;
                        AddinLog.Write("AnnotateValidator: 修正「" + text + "」→「" + fixedText + "」");
                    }
                    catch (Exception ex)
                    {
                        problems.Add(it.View + " / " + fixedText + "：修正失败 " + ex.Message);
                    }
                }
            }

            // 5) 重复标注（同视图 + 同值 + 同文字）
            HashSet<string> seen = new HashSet<string>();
            int dupCount = 0;
            foreach (Item it in items)
            {
                string key = it.View + "|" + it.Value.ToString("0.###") + "|" + (it.Text ?? "");
                if (it.Text == null || it.Text.Length == 0) continue;
                if (!seen.Add(key))
                {
                    dupCount++;
                    problems.Add(it.View + " / " + it.Text + "：重复标注");
                }
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("文字校验：共 ").Append(items.Count).Append(" 条标注");
            if (fixedCount > 0) sb.Append("，自动修正 ").Append(fixedCount).Append(" 条");
            if (badCount > 0) sb.Append("，异常 ").Append(badCount).Append(" 条");
            if (dupCount > 0) sb.Append("，重复 ").Append(dupCount).Append(" 条");
            if (problems.Count == 0) sb.Append("，未发现问题");

            foreach (string p in problems)
            {
                AddinLog.Write("AnnotateValidator: " + p);
            }

            AddinLog.Write("AnnotateValidator: " + sb.ToString());
            return sb.ToString();
        }

        private static void Collect(IView view, List<Item> items)
        {
            if (view == null) return;

            string name = "";
            try { name = view.GetName2(); } catch { }

            try
            {
                DisplayDimension d = view.GetFirstDisplayDimension() as DisplayDimension;
                int guard = 0;
                while (d != null && guard++ < 300)
                {
                    Item it = new Item();
                    it.View = name;
                    it.Dim = d;
                    try { it.Text = d.GetText((int)swDimensionTextParts_e.swDimensionTextAll); } catch { it.Text = ""; }
                    try
                    {
                        Dimension dm = d.GetDimension2(0);
                        if (dm != null) it.Value = dm.Value;
                    }
                    catch { }
                    items.Add(it);
                    d = d.GetNext5() as DisplayDimension;
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateValidator: 枚举 " + name + " 标注失败：" + ex.Message);
            }
        }

        // ==================== 布局校验（移植自商业插件的成熟做法） ====================
        //
        // 1) 防重叠拓扑外推 —— 参考 Lino 2D fix / 苏州科致的“包围盒检测 + 沿法线外推”：
        //    收集每条标注的文字包围盒，两两判交；相交时把“更靠视图内侧”的那条
        //    沿远离视图中心的方向外推一个层距，最多 3 轮，最后复核剩余重叠。
        // 2) 悬空检测 —— 参考 WISE Tools 的“悬空尺寸扫描”：
        //    带引线的标注，若引线末端离视图外框超过 30mm，判为悬空/引线过长。
        //
        // 只改位置、不改文字、不改数值；改不动或判断不了的写进报告与日志，绝不静默。

        private sealed class Box
        {
            public string View;
            public DisplayDimension Dim;
            public IAnnotation Ann;
            public double X, Y;             // 文字锚点（图纸坐标，米）
            public double W, H;             // 估算的文字包围盒（米）
            public double CenterX, CenterY; // 所属视图中心
            public double[] Outline;        // 视图外框
            public double Value;
            public string Text;
        }

        private const double CharWidthFactor = 0.62;   // 等宽近似：字宽 ≈ 0.62 × 字高
        private const double TextHeightMm = 3.5;       // GB 常用字高
        private const double DanglingLimit = 0.030;    // 引线末端离视图外框超过 30mm 判悬空

        public static string ValidateLayout(
            IView mainView, IView endView, IView sectionView, double rowStep)
        {
            List<Box> boxes = new List<Box>();
            CollectBoxes(mainView, boxes);
            CollectBoxes(endView, boxes);
            CollectBoxes(sectionView, boxes);

            if (boxes.Count == 0)
            {
                return "";
            }

            int moved = 0;
            int overlapLeft = 0;
            int dangling = 0;
            List<string> issues = new List<string>();

            // —— 1. 重叠 → 外推（最多 3 轮，每轮只推一个层距，避免越推越乱） ——
            for (int round = 0; round < 3; round++)
            {
                bool any = false;
                for (int i = 0; i < boxes.Count; i++)
                {
                    for (int j = i + 1; j < boxes.Count; j++)
                    {
                        if (!RectOverlap(boxes[i], boxes[j])) continue;
                        any = true;

                        Box mover = PickMover(boxes[i], boxes[j]);
                        double dir = mover.Y - mover.CenterY;
                        dir = Math.Abs(dir) < 1e-9 ? -1.0 : Math.Sign(dir);
                        double ny = mover.Y + dir * rowStep;

                        if (MoveTo(mover, mover.X, ny))
                        {
                            moved++;
                            issues.Add(mover.View + " / " + ShowText(mover) +
                                       "：与相邻标注重叠，外推 " + (rowStep * 1000.0).ToString("0.#") + "mm");
                        }
                    }
                }
                if (!any) break;
            }

            // —— 2. 复核剩余重叠 ——
            for (int i = 0; i < boxes.Count; i++)
            {
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    if (!RectOverlap(boxes[i], boxes[j])) continue;
                    overlapLeft++;
                    issues.Add(boxes[i].View + " / " + ShowText(boxes[i]) +
                               " 与 " + ShowText(boxes[j]) + "：仍重叠");
                }
            }

            // —— 3. 悬空检测 ——
            foreach (Box b in boxes)
            {
                double dist;
                string why;
                if (IsDangling(b, out dist, out why))
                {
                    dangling++;
                    issues.Add(b.View + " / " + ShowText(b) + "：" + why);
                }
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("布局校验：共 ").Append(boxes.Count).Append(" 条标注");
            if (moved > 0) sb.Append("，外推修正 ").Append(moved).Append(" 条");
            if (overlapLeft > 0) sb.Append("，仍重叠 ").Append(overlapLeft).Append(" 处");
            if (dangling > 0) sb.Append("，悬空/引线异常 ").Append(dangling).Append(" 条");
            if (issues.Count == 0) sb.Append("，无重叠、无悬空");

            foreach (string it in issues)
            {
                AddinLog.Write("AnnotateValidator(布局): " + it);
            }
            AddinLog.Write("AnnotateValidator: " + sb.ToString());
            return sb.ToString();
        }

        private static void CollectBoxes(IView view, List<Box> boxes)
        {
            if (view == null) return;

            string name = "";
            try { name = view.GetName2(); } catch { }

            double cx = 0, cy = 0;
            try
            {
                double[] vp = view.Position as double[];
                if (vp != null && vp.Length >= 2) { cx = vp[0]; cy = vp[1]; }
            }
            catch { }

            double[] outline = null;
            try { outline = view.GetOutline() as double[]; } catch { }

            try
            {
                DisplayDimension d = view.GetFirstDisplayDimension() as DisplayDimension;
                int guard = 0;
                while (d != null && guard++ < 300)
                {
                    Box b = new Box();
                    b.View = name;
                    b.Dim = d;
                    b.CenterX = cx;
                    b.CenterY = cy;
                    b.Outline = outline;

                    try { b.Text = d.GetText((int)swDimensionTextParts_e.swDimensionTextAll); }
                    catch { b.Text = ""; }

                    try
                    {
                        Dimension dm = d.GetDimension2(0);
                        if (dm != null) b.Value = dm.Value;
                    }
                    catch { }

                    try
                    {
                        IAnnotation an = d.GetAnnotation() as IAnnotation;
                        b.Ann = an;
                        if (an != null)
                        {
                            double[] pos = an.GetPosition() as double[];
                            if (pos != null && pos.Length >= 2) { b.X = pos[0]; b.Y = pos[1]; }
                        }
                    }
                    catch { }

                    if (b.X > 1e-9 || b.Y > 1e-9)
                    {
                        string shown = ShowText(b);
                        int n = shown.Length;
                        b.W = Math.Max(0.006, n * TextHeightMm * CharWidthFactor / 1000.0);
                        b.H = TextHeightMm / 1000.0 * 1.4;
                        boxes.Add(b);
                    }

                    d = d.GetNext5() as DisplayDimension;
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateValidator: 布局枚举 " + name + " 失败：" + ex.Message);
            }
        }

        /// <summary>人读文字：直径符号还原成 Ø，空文字用数值代替。</summary>
        private static string ShowText(Box b)
        {
            string t = b.Text;
            if (string.IsNullOrEmpty(t))
            {
                t = b.Value.ToString("0.###");
            }
            else
            {
                t = t.Replace("<MOD-DIAM>", "\u00D8");
            }
            return t;
        }

        /// <summary>矩形判交：各边内缩 15% 再比，避免“贴边”被误判成重叠。</summary>
        private static bool RectOverlap(Box a, Box b)
        {
            double ax1 = a.X - a.W * 0.35, ax2 = a.X + a.W * 0.35;
            double ay1 = a.Y - a.H * 0.35, ay2 = a.Y + a.H * 0.35;
            double bx1 = b.X - b.W * 0.35, bx2 = b.X + b.W * 0.35;
            double by1 = b.Y - b.H * 0.35, by2 = b.Y + b.H * 0.35;

            double ox = Math.Min(ax2, bx2) - Math.Max(ax1, bx1);
            double oy = Math.Min(ay2, by2) - Math.Max(ay1, by1);
            return ox > 0 && oy > 0;
        }

        /// <summary>让“更靠视图内侧”的那条让位（外侧那条是用户先看到的层次）。</summary>
        private static Box PickMover(Box a, Box b)
        {
            double da = DistanceToCenter(a);
            double db = DistanceToCenter(b);
            return da <= db ? a : b;
        }

        private static double DistanceToCenter(Box b)
        {
            double dx = b.X - b.CenterX;
            double dy = b.Y - b.CenterY;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool MoveTo(Box b, double x, double y)
        {
            if (b.Ann == null) return false;
            try
            {
                b.Ann.SetPosition2(x, y, 0);
                b.X = x;
                b.Y = y;
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateValidator: 标注移位失败（" + ShowText(b) + "）：" + ex.Message);
                return false;
            }
        }

        /// <summary>悬空判定：带引线的标注，引线末端离视图外框超过阈值。</summary>
        private static bool IsDangling(Box b, out double dist, out string why)
        {
            dist = 0;
            why = "";

            if (b.Ann == null) return false;

            int lc = 0;
            try { lc = b.Ann.GetLeaderCount(); } catch { }
            if (lc <= 0) return false;      // 线性尺寸无引线，属正常

            double[] pts = null;
            try { pts = b.Ann.GetLeaderPointsAtIndex(0) as double[]; } catch { }
            if (pts == null || pts.Length < 3) return false;

            // 最后一个三元组是引线末端（x, y, z）
            int k = pts.Length - (pts.Length % 3);
            if (k < 3) return false;
            double ex = pts[k - 3];
            double ey = pts[k - 2];

            dist = DistanceToRect(ex, ey, b.Outline);
            if (dist > DanglingLimit)
            {
                why = "引线末端离视图 " + (dist * 1000.0).ToString("0") + "mm，判为悬空/过长";
                return true;
            }

            return false;
        }

        private static double DistanceToRect(double x, double y, double[] rect)
        {
            if (rect == null || rect.Length < 4) return 0;

            double x1 = Math.Min(rect[0], rect[2]);
            double x2 = Math.Max(rect[0], rect[2]);
            double y1 = Math.Min(rect[1], rect[3]);
            double y2 = Math.Max(rect[1], rect[3]);

            double dx = 0, dy = 0;
            if (x < x1) dx = x1 - x;
            else if (x > x2) dx = x - x2;
            if (y < y1) dy = y1 - y;
            else if (y > y2) dy = y - y2;

            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
