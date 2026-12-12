using System;
using System.Collections.Generic;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// M3b · 按“零件画像”的标注计划，把标注真正建到工程图上。
    ///
    /// 关键坐标结论（2026-12-10 实测，docs/26）：
    ///   CreateLinearDim4 等 API 的坐标参数是 **模型坐标**（米），
    ///   SolidWorks 会自己按视图位置/旋转/比例投影到图纸；
    ///   而 IAnnotation.GetPosition / SetPosition2 用的是 **图纸坐标**。
    ///   两者之间用 IView.ModelToViewTransform 换算（矩阵取 ArrayData 的 16 个值）。
    ///
    /// 所以本类的做法是：先在图纸坐标里排好“尺寸应该在哪一层、哪个 x”，
    /// 再用矩阵逆变换回模型坐标去建尺寸。这样既精确又不依赖猜测方向。
    /// </summary>
    internal static class AnnotateBuilder
    {
        private const double TextHeight = 0.0035;   // 3.5 mm，GB 常用
        private const double RowStep = 0.0072;     // 同侧相邻尺寸层间距 7.2 mm
        private const double FirstRow = 0.008;      // 第一层离视图外框 8 mm
        private const double LeadGap = 0.003;       // 尺寸线到轮廓的留白 3 mm

        public sealed class Result
        {
            public int DimensionCount;
            public int NoteCount;
            public int FailedCount;
            public int ReservedRows;    // 需要给标注让出的层数（供布局避让）
            public List<string> Notes = new List<string>();
        }

        /// <summary>主视标注需要让出的高度（米）：从视图外框下沿到底部最后一条尺寸。</summary>
        public static double MainBandHeight(PartAuditResult audit, double scale)
        {
            int rows = CountMainRows(audit, scale);
            if (rows <= 0) return 0;
            return FirstRow + RowStep * (rows - 1) + 0.006;
        }

        /// <summary>
        /// 主视需要几层。不是“一条一行”：相邻且不重叠的尺寸并到同一层，
        /// 和你图纸里 46.25 与 25 并排是同一个做法。按区间贪心打包。
        /// </summary>
        public static int CountMainRows(PartAuditResult audit, double scale)
        {
            int[] rows;
            int n = AssignRows(audit, scale, out rows);
            int maxRow = -1;
            for (int i = 0; i < n; i++) if (rows[i] > maxRow) maxRow = rows[i];
            return maxRow + 1;
        }

        /// <summary>把主视线性尺寸按区间贪心分配到行；返回条数，行号写入 rowOf。</summary>
        private static int AssignRows(PartAuditResult audit, double scale, out int[] rowOf)
        {
            rowOf = new int[0];
            if (audit == null || audit.Portrait == null) return 0;

            List<AnnotationSuggestion> list = new List<AnnotationSuggestion>();
            foreach (AnnotationSuggestion s in audit.Portrait.Suggestions)
            {
                if (s.Form == "Linear" && s.TargetView == "主视") list.Add(s);
            }
            if (list.Count == 0) return 0;

            // 按起点排序（稳定：先短后长影响不大，这里只按起点）
            list.Sort(delegate(AnnotationSuggestion x, AnnotationSuggestion y)
            {
                double ax = Math.Min(x.AnchorStart, x.AnchorEnd);
                double ay = Math.Min(y.AnchorStart, y.AnchorEnd);
                return ax.CompareTo(ay);
            });

            // 同一行里，两段区间允许首尾相接（链式尺寸共用界线），
            // 但文字中心之间至少留 14mm 纸面空隙，避免文字叠在一起。
            double textGap = scale > 1e-9 ? 0.014 / scale : 0.014;
            List<double> rowEnd = new List<double>();
            List<double> rowMid = new List<double>();

            rowOf = new int[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                AnnotationSuggestion s = list[i];
                double a = Math.Min(s.AnchorStart, s.AnchorEnd);
                double b = Math.Max(s.AnchorStart, s.AnchorEnd);
                double mid = (a + b) / 2.0;

                int put = -1;
                for (int k = 0; k < rowEnd.Count; k++)
                {
                    if (a >= rowEnd[k] - 1e-9 && Math.Abs(mid - rowMid[k]) >= textGap)
                    {
                        put = k;
                        break;
                    }
                }
                if (put < 0)
                {
                    rowEnd.Add(b);
                    rowMid.Add(mid);
                    put = rowEnd.Count - 1;
                }
                else
                {
                    rowEnd[put] = b;
                    rowMid[put] = mid;
                }
                rowOf[i] = put;
            }
            return list.Count;
        }

        public static Result Build(
            ISldWorks app,
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            PartAuditResult audit,
            IView mainView,
            IView endView,
            IView sectionView,
            double scale,
            double areaY1)
        {
            Result r = new Result();
            if (app == null || drawing == null || drawingDoc == null || audit == null || mainView == null)
            {
                r.Notes.Add("缺少视图或文档，跳过标注");
                return r;
            }

            PartPortrait p = audit.Portrait;
            if (p == null || p.Suggestions.Count == 0)
            {
                r.Notes.Add("没有零件画像，跳过标注");
                return r;
            }

            double[] mm;
            if (!TryGetMatrix(mainView, out mm))
            {
                r.Notes.Add("主视图变换矩阵读不到，跳过标注");
                return r;
            }

            double[] ob = mainView.GetOutline() as double[];
            if (ob == null || ob.Length < 4)
            {
                r.Notes.Add("主视图外框读不到，跳过标注");
                return r;
            }

            try { drawing.ActivateView(mainView.GetName2()); } catch { }

            // —— 1. 主视：线性尺寸，按层堆在视图下方 ——
            // 先把“站点 → 图纸 x”标定出来：取轴向最小端与最大端两个模型点投影。
            double stationX0 = 0, stationX1 = 0;
            bool xOk = TryStationToSheetX(mm, p, 0.0, out stationX0) &&
                       TryStationToSheetX(mm, p, p.AxisLength, out stationX1);
            if (!xOk || Math.Abs(stationX1 - stationX0) < 1e-6)
            {
                r.Notes.Add("轴向方向标定失败，跳过主视尺寸");
            }
            else
            {
                double xAtPerStation = (stationX1 - stationX0) / p.AxisLength;

                // 锚点统一放在“外圆母线”上：两点的径向位置完全一致，
                // 尺寸才是纯轴向长度；同时投影正好压在外轮廓上，引线不悬空。
                // 已验证的做法（docs/28）：
                //   把站点换算成图纸 x → 在视图可见实体里找 x 最接近的边 → 选两条边 → AddDimension2
                // 这样尺寸由 SolidWorks 原生附着到真实边，引线贴着轮廓，数值也可自检。
                double[] axisCenter = LateralCenter(app, audit, p);

                List<AnnotationSuggestion> linearList = new List<AnnotationSuggestion>();
                foreach (AnnotationSuggestion s2 in p.Suggestions)
                {
                    if (s2.Form == "Linear" && s2.TargetView == "主视") linearList.Add(s2);
                }

                // 行的分配：按图纸 x 区间打包，同行相邻至少留 18mm
                List<double> rowRight = new List<double>();
                List<int> rows = new List<int>();
                List<double> xaList = new List<double>();
                List<double> xbList = new List<double>();

                // 先按左端排序，再从左到右装行；这样相邻的短尺寸能并排在同一行
                //（用户图纸里 25 与 46.25 并排就是这个效果）。
                List<int> order2 = new List<int>();
                for (int i = 0; i < linearList.Count; i++)
                {
                    double a2 = Math.Min(linearList[i].AnchorStart, linearList[i].AnchorEnd);
                    double b2 = Math.Max(linearList[i].AnchorStart, linearList[i].AnchorEnd);
                    xaList.Add(StationToSheetX(mm, p, a2, axisCenter));
                    xbList.Add(StationToSheetX(mm, p, b2, axisCenter));
                    order2.Add(i);
                }
                order2.Sort(delegate(int i, int j)
                {
                    return Math.Min(xaList[i], xbList[i]).CompareTo(Math.Min(xaList[j], xbList[j]));
                });

                for (int i = 0; i < linearList.Count; i++) rows.Add(0);

                foreach (int idx in order2)
                {
                    double lo2 = Math.Min(xaList[idx], xbList[idx]);
                    double hi2 = Math.Max(xaList[idx], xbList[idx]);

                    int put = -1;
                    for (int k = 0; k < rowRight.Count; k++)
                    {
                        if (lo2 >= rowRight[k] + 0.006) { put = k; break; }
                    }
                    if (put < 0) { rowRight.Add(hi2); put = rowRight.Count - 1; }
                    else rowRight[put] = hi2;

                    rows[idx] = put;
                }

                // 按“跨度”排序层次：短尺寸贴着图形，总长放最外层（用户图纸的习惯）。
                int rowCount = rowRight.Count;
                double[] rowSpan = new double[rowCount];
                for (int i = 0; i < linearList.Count; i++)
                {
                    double span = Math.Abs(xbList[i] - xaList[i]);
                    int r0 = rows[i];
                    if (span > rowSpan[r0]) rowSpan[r0] = span;
                }
                int[] rank = new int[rowCount];
                for (int i = 0; i < rowCount; i++) rank[i] = i;
                for (int i = 0; i < rowCount; i++)
                {
                    for (int j = i + 1; j < rowCount; j++)
                    {
                        if (rowSpan[rank[j]] < rowSpan[rank[i]])
                        {
                            int tmp = rank[i]; rank[i] = rank[j]; rank[j] = tmp;
                        }
                    }
                }
                int[] remap = new int[rowCount];
                for (int i = 0; i < rowCount; i++) remap[rank[i]] = i;
                for (int i = 0; i < rows.Count; i++) rows[i] = remap[rows[i]];

                int maxRow = 0;
                for (int li = 0; li < linearList.Count; li++)
                {
                    AnnotationSuggestion s2 = linearList[li];
                    double a2 = Math.Min(s2.AnchorStart, s2.AnchorEnd);
                    double b2 = Math.Max(s2.AnchorStart, s2.AnchorEnd);
                    if (b2 - a2 < 1e-6) continue;

                    int thisRow = rows[li];
                    if (thisRow > maxRow) maxRow = thisRow;

                    double yText = ob[1] - FirstRow - RowStep * thisRow;
                    if (yText < areaY1 + 0.004)
                    {
                        r.Notes.Add("主视尺寸层数超过可用区，剩余 " + (linearList.Count - li) + " 条未标");
                        break;
                    }

                    if (TryDimBySheetX(drawingDoc, mainView, xaList[li], xbList[li], yText, b2 - a2, out string why))
                    {
                        r.DimensionCount++;
                    }
                    else
                    {
                        r.FailedCount++;
                        AddinLog.Write("AnnotateBuilder: 主视尺寸失败（" + s2.What + "）：" + why);
                    }
                }

                r.ReservedRows = maxRow + 1;
            }

            double yMinModel = p.AxisMinModel;
            // —— 2. 端视外径 + 3. 特征标注：**全部用工程图专用标注工具**
            // 用户要求（2026-12-10）：工程图里不允许用注释（InsertNote）表达标注，
            // 尺寸用尺寸工具、孔用孔标注工具、倒角用尺寸工具，标完再校验文字。
            //
            // 已实测（docs/32）：
            //   · AddDimension2（选中边再点）→ 线性/直径尺寸，数值正确、原生附着
            //   · AddHoleCallout2（选中孔的圆边）→ 孔标注，端视里成功、剖视里返回 null
            //   · AddChamferDim / InsertThreadCallout / InsertModelAnnotations3(孔标注)
            //     在本机 SW2018 上均返回 null 或无效 → 倒角/外螺纹改用“尺寸 + 文字校正”
            if (p.IsRevolution && p.AxisLength > 1e-9)
            {
                // 2.1 外径 Ø25（端视，真实直径尺寸，天生带 Ø 符号与正确引线）
                if (endView != null)
                {
                    Edge hitD = FindOuterCircle(endView);
                    if (hitD != null)
                    {
                        double[] vp = endView.Position as double[];
                        double px = (vp != null ? vp[0] : 0.1) + 0.026;
                        double py = (vp != null ? vp[1] : 0.1) + 0.018;
                        DisplayDimension dd = DimOnEdge(drawing, drawingDoc, endView, hitD, px, py, out string wd);
                        if (dd != null)
                        {
                            // Ø 用折线引线（水平段 + 斜段），文字靠近圆周，避免一条长斜线穿图
                            try
                            {
                                IAnnotation an = dd.GetAnnotation() as IAnnotation;
                                if (an != null)
                                {
                                    an.SetLeader(true, (int)swLeaderStyle_e.swBENT, false, true);
                                    an.SetPosition2(px, py, 0);
                                }
                            }
                            catch (Exception ex) { AddinLog.Write("AnnotateBuilder: 外径折线引线设置失败：" + ex.Message); }
                            r.DimensionCount++;
                            AddinLog.Write("AnnotateBuilder: 外径直径尺寸 OK");
                        }
                        else { r.FailedCount++; AddinLog.Write("AnnotateBuilder: 外径直径尺寸失败：" + wd); }
                    }
                }

                // 2.2 倒角：对倒角边建尺寸，再把文字改成 GB 形式 `2-C1` / `C1`
                foreach (PortraitSegment seg in p.Segments)
                {
                    if (seg.Kind != "倒角" || seg.ChamferSize <= 1e-9) continue;
                    if (seg.ChamferSize < 0.0005 && seg.Instances < 2) continue;
                    double rMm = (seg.Diameter / 2.0 - seg.ChamferSize) * 1000.0;
                    if (rMm <= 0) continue;

                    // 锚到较大直径那一端的倒角（示例零件为右端），标注跟特征走，不跨到另一边
                    Edge hit = FindCirclePick(mainView, rMm, 0.1, 1, 0, yMinModel);
                    if (hit == null) { AddinLog.Write("AnnotateBuilder: 倒角圆未找到 r=" + rMm.ToString("0.#")); continue; }

                    double sx, sy;
                    ToSheet(hit, mainView, mm, out sx, out sy);
                    string text = (seg.Instances > 1 ? seg.Instances + "-" : "") +
                                  "C" + (seg.ChamferSize * 1000.0).ToString("0.##");
                    DisplayDimension dd = DimOnEdge(drawing, drawingDoc, mainView, hit, sx + 0.010, sy + 0.016, out string why);
                    if (dd == null) { r.FailedCount++; AddinLog.Write("AnnotateBuilder: 倒角尺寸失败（" + text + "）：" + why); continue; }
                    SetDimText(dd, text);
                    r.DimensionCount++;
                    AddinLog.Write("AnnotateBuilder: 倒角尺寸 OK（" + text + "）");
                }

                // 2.3 内螺纹孔：优先进孔标注（专用工具），失败则用直径尺寸 + 文字校正
                foreach (PortraitSegment seg in p.Segments)
                {
                    bool isHole = seg.Kind == "孔";
                    bool isInnerThread = !string.IsNullOrEmpty(seg.ThreadText) && seg.Kind != "螺纹" &&
                                         seg.Diameter > 1e-9 && seg.Diameter < p.SizeX * 0.7;
                    if (!isHole && !isInnerThread) continue;

                    string spec = string.IsNullOrEmpty(seg.ThreadText)
                        ? "<MOD-DIAM>" + (seg.Diameter * 1000.0).ToString("0.##")
                        : ThreadMark(seg.ThreadText);
                    string text = spec + (seg.Depth > 1e-9 ? " 深" + (seg.Depth * 1000.0).ToString("0.###") : "");

                    double dNom = ParseSpecDiameter(seg.ThreadText);
                    if (dNom <= 0) dNom = seg.Diameter * 1000.0;
                    double rMm = dNom / 2.0 - 0.6;

                    IView tv = sectionView;
                    Edge hitS = FindCirclePick(sectionView, rMm, 0.1, -1, 0, yMinModel);
                    if (hitS == null && endView != null)
                    {
                        hitS = FindCirclePick(endView, rMm, 0.1, -1, 0, yMinModel);
                        if (hitS != null) tv = endView;
                    }
                    if (hitS == null || tv == null) { AddinLog.Write("AnnotateBuilder: 内孔口未找到 r=" + rMm.ToString("0.#")); continue; }

                    double sx, sy;
                    ToSheet(hitS, tv, mm, out sx, out sy);
                    // 文字落点：孔口正上方 12mm（与下方倒角标注错开，引线仍短）
                    double px = sx + 0.004;
                    double py = sy + 0.012;

                    DisplayDimension callout = null;
                    if (tv == endView)
                    {
                        // 孔标注（专用工具）实测只在“孔呈圆形的视图”里成立，剖视恒为 null
                        try
                        {
                            drawing.ActivateView(tv.GetName2());
                            drawingDoc.ClearSelection2(true);
                            if (((IEntity)hitS).Select4(false, null)) callout = drawing.AddHoleCallout2(px, py, 0) as DisplayDimension;
                        }
                        catch (Exception ex) { AddinLog.Write("AnnotateBuilder: AddHoleCallout2 ex " + ex.Message); }
                    }

                    if (callout != null)
                    {
                        SetDimText(callout, text);
                        r.DimensionCount++;
                        AddinLog.Write("AnnotateBuilder: 内孔孔标注 OK（" + text + "）");
                    }
                    else
                    {
                        DisplayDimension dd = DimOnEdge(drawing, drawingDoc, tv, hitS, px, py, out string why);
                        if (dd != null)
                        {
                            SetDimText(dd, text);
                            r.DimensionCount++;
                            AddinLog.Write("AnnotateBuilder: 内孔尺寸 OK（" + text + "）");
                        }
                        else { r.FailedCount++; AddinLog.Write("AnnotateBuilder: 内孔标注失败：" + why); }
                    }
                }

                // 2.4 外螺纹：GB 4.2 允许螺纹标记注在大径尺寸线上 → 大径直径尺寸 + 文字校正
                foreach (PortraitSegment seg in p.Segments)
                {
                    if (string.IsNullOrEmpty(seg.ThreadText) || seg.Kind != "螺纹") continue;
                    double dNom = ParseSpecDiameter(seg.ThreadText);
                    if (dNom <= 0) continue;
                    // 优先用“螺纹大径母线”（沿轴线的那条粗线）：尺寸线就压在大径上，
                    // 符合 GB/T 4459.1 4.2「标记直接注在大径的尺寸线上」。
                    Edge hitO = FindThreadLine(mainView, dNom / 2.0);
                    if (hitO == null)
                    {
                        hitO = FindCirclePick(mainView, dNom / 2.0, 0.1, 1, 0, yMinModel);
                    }
                    if (hitO == null) { AddinLog.Write("AnnotateBuilder: 外螺纹边未找到 r=" + (dNom / 2.0).ToString("0.#")); continue; }

                    double sx, sy;
                    ToSheet(hitO, mainView, mm, out sx, out sy);
                    DisplayDimension dd = DimOnEdge(drawing, drawingDoc, mainView, hitO, sx + 0.008, sy + 0.032, out string why);
                    if (dd == null) { r.FailedCount++; AddinLog.Write("AnnotateBuilder: 外螺纹尺寸失败：" + why); continue; }
                    SetDimText(dd, ThreadMark(seg.ThreadText));
                    r.DimensionCount++;
                    AddinLog.Write("AnnotateBuilder: 外螺纹尺寸 OK（" + seg.ThreadText + "）");
                }

                // 2.5 扁位对边（剖视两条水平线，线性尺寸）
                double flatVal; string wf;
                if (TryFlatWidthDim(drawing, drawingDoc, sectionView, p, yMinModel, out flatVal, out wf))
                {
                    AddinLog.Write("AnnotateBuilder: 扁位对边 OK（" + flatVal.ToString("0.###") + "）");
                    r.DimensionCount++;
                }
                else if (!string.IsNullOrEmpty(wf))
                {
                    AddinLog.Write("AnnotateBuilder: 扁位对边未标：" + wf);
                }
            }

            // —— 4. 文字校验：读回每条标注的文字，纠正不规范处（用户要求） ——
            string vReport = AnnotateValidator.Validate(drawing, mainView, endView, sectionView, audit, p);
            if (!string.IsNullOrEmpty(vReport)) r.Notes.Add(vReport);

            // —— 4.1 布局校验：防重叠外推 + 悬空检测（移植自商业插件做法） ——
            string lReport = AnnotateValidator.ValidateLayout(mainView, endView, sectionView, RowStep);
            if (!string.IsNullOrEmpty(lReport)) r.Notes.Add(lReport);

            try { drawingDoc.EditRebuild3(); } catch { }
            r.Notes.Add("尺寸 " + r.DimensionCount + " 条、文字标注 " + r.NoteCount + " 条" +
                        (r.FailedCount > 0 ? "，失败 " + r.FailedCount + " 条（详见日志）" : ""));
            return r;
        }

        /// <summary>选中一条边，用尺寸工具建一条尺寸（原生附着，不产生注释）。</summary>
        /// <summary>找螺纹大径母线：两端径向都≈r、且沿轴向有一段长度的直线边。</summary>
        /// <summary>
        /// 螺纹标记（GB/T 4459.1）：粗牙不注螺距，细牙才注。
        /// 模型给的是 M8x1.25，而 1.25 正是 M8 的粗牙螺距 → 标记应为 M8。
        /// </summary>
        private static string ThreadMark(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;

            System.Text.RegularExpressions.Match m =
                System.Text.RegularExpressions.Regex.Match(raw.Trim(), @"^M\s*(\d+(?:\.\d+)?)\s*[x\u00D7*]\s*(\d+(?:\.\d+)?)");
            if (!m.Success)
            {
                return raw.Replace("x", "\u00D7");
            }

            double dia = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double pitch = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double coarse = CoarsePitch(dia);

            // 粗牙（或读不到标准值时保留原螺距，宁可多写也不漏）
            if (coarse > 0 && Math.Abs(pitch - coarse) < 1e-6)
            {
                return "M" + m.Groups[1].Value;
            }
            return "M" + m.Groups[1].Value + "\u00D7" + m.Groups[2].Value;
        }

        /// <summary>GB/T 193 粗牙系列常用规格的螺距（mm）。</summary>
        private static double CoarsePitch(double dia)
        {
            switch ((int)Math.Round(dia))
            {
                case 3: return 0.5;
                case 4: return 0.7;
                case 5: return 0.8;
                case 6: return 1.0;
                case 8: return 1.25;
                case 10: return 1.5;
                case 12: return 1.75;
                case 14: return 2.0;
                case 16: return 2.0;
                case 18: return 2.5;
                case 20: return 2.5;
                case 24: return 3.0;
                case 30: return 3.5;
                default: return 0;
            }
        }

        private static Edge FindThreadLine(IView view, double rmm)
        {
            if (view == null) return null;
            object oo = null;
            try { oo = view.GetVisibleEntities2(null, (int)swViewEntityType_e.swViewEntityType_Edge); } catch { }
            Array arr = oo as Array;
            if (arr == null) return null;

            Edge best = null;
            double bestErr = 1e9;
            for (int i = 0; i < arr.Length; i++)
            {
                Edge e = arr.GetValue(i) as Edge;
                if (e == null) continue;
                Curve c = null;
                try { c = e.GetCurve() as Curve; } catch { }
                if (c == null || !c.IsLine()) continue;

                Vertex v1 = null, v2 = null;
                try { v1 = e.GetStartVertex() as Vertex; v2 = e.GetEndVertex() as Vertex; } catch { }
                if (v1 == null || v2 == null) continue;
                double[] p1 = v1.GetPoint() as double[];
                double[] p2 = v2.GetPoint() as double[];
                if (p1 == null || p2 == null) continue;

                double r1 = Math.Sqrt(p1[0] * p1[0] + p1[2] * p1[2]) * 1000.0;
                double r2 = Math.Sqrt(p2[0] * p2[0] + p2[2] * p2[2]) * 1000.0;
                double span = Math.Abs(p2[1] - p1[1]) * 1000.0;
                if (span < 5 || span > 40) continue;
                double err = Math.Abs(r1 - rmm) + Math.Abs(r2 - rmm);
                if (err < bestErr && err < 0.6)
                {
                    bestErr = err;
                    best = e;
                }
            }
            return best;
        }

        private static DisplayDimension DimOnEdge(
            IDrawingDoc drawing, IModelDoc2 doc, IView view, Edge e, double px, double py, out string why)
        {
            why = "";
            // 实测：同一视图里接连建多个尺寸时，偶尔第一次返回空（选择状态未清干净）。
            // 因此清选择 → 选边 → 建尺寸，失败就换个落点重试，最多 3 次。
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { doc.ClearSelection2(true); } catch { }
                try { drawing.ActivateView(view.GetName2()); } catch { }
                try { doc.ClearSelection2(true); } catch { }

                if (!((IEntity)e).Select4(false, null)) { why = "选边失败"; continue; }

                object o = null;
                try { o = doc.AddDimension2(px + attempt * 0.004, py + attempt * 0.004, 0); }
                catch (Exception ex) { why = ex.Message; continue; }

                DisplayDimension dd = o as DisplayDimension;
                if (dd != null) { why = ""; return dd; }
                why = "AddDimension2 返回空";
            }
            return null;
        }

        /// <summary>改尺寸文字（GB 形式：2-C1、M8×1.25、M8 深16）。</summary>
        private static bool SetDimText(DisplayDimension dd, string text)
        {
            if (dd == null || string.IsNullOrEmpty(text)) return false;
            try
            {
                // 先隐藏尺寸自身的数值，再写文字：否则会变成 “2-C1C23”“M8×1.258” 这种拼接
                try { dd.ShowDimensionValue = false; } catch { }
                dd.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix, text);
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateBuilder: SetText 失败（" + text + "）：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 用两个真实模型点建线性尺寸：P0/P1 是零件上的锚点，P2/P3/P4 沿 dirDown 外移 offset。
        /// 这样引线从零件轮廓长出来，而不是悬在半空（上一版的致命缺陷）。
        /// </summary>
        private static bool TryCreateLinearOnPoints(
            IModelDoc2 doc, double[] pa, double[] pb, double[] dirDown,
            double offset, double expected, out string why)
        {
            why = "";

            double[] p2 = new double[] { pa[0] + dirDown[0] * offset, pa[1] + dirDown[1] * offset, pa[2] + dirDown[2] * offset };
            double[] p3 = new double[] { pb[0] + dirDown[0] * offset, pb[1] + dirDown[1] * offset, pb[2] + dirDown[2] * offset };
            double[] p4 = new double[] { (p2[0] + p3[0]) / 2, (p2[1] + p3[1]) / 2, (p2[2] + p3[2]) / 2 };

            object obj = null;
            try
            {
                // Val 以米为单位；读回 GetDimension2().Value 是毫米。
                obj = ((IDrawingDoc)doc).CreateLinearDim4(pa, pb, p2, p3, p4, p4, expected, 0, TextHeight);
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return false;
            }

            DisplayDimension dd = obj as DisplayDimension;
            if (dd == null) { why = "返回空"; return false; }

            double got = 0;
            try { got = dd.GetDimension2(0).Value; } catch { }
            double want = expected * 1000.0;

            if (Math.Abs(got - want) <= Math.Max(0.05, want * 0.001))
            {
                return true;
            }

            try
            {
                IAnnotation an = dd.GetAnnotation() as IAnnotation;
                if (an != null) { an.Select(false); doc.EditDelete(); }
            }
            catch { }

            why = "读回 " + got.ToString("0.###") + " ≠ " + want.ToString("0.###");
            return false;
        }

        /// <summary>
        /// 站点 anchors：轴向位置 = AxisMin + station；
        /// 径向固定在“图纸向下”那条母线上，半径取该站点处的外半径。
        /// 这样两个锚点径向一致 → 尺寸是纯轴向长度，且落在轮廓线上。
        /// </summary>
        private static double[] AnchorPoint(
            PartPortrait p, double station, double[] dirDown, double[] axisCenter)
        {
            if (p == null || dirDown == null || axisCenter == null) return null;

            int axis = AxisIndex(p.AxisName);
            double r = RadiusAtStation(p, station);
            if (r <= 1e-9) return null;

            double[] pt = new double[] { axisCenter[0], axisCenter[1], axisCenter[2] };
            pt[axis] = p.AxisMinModel + station;
            for (int i = 0; i < 3; i++) pt[i] += dirDown[i] * r;
            return pt;
        }

        /// <summary>该站点处的外半径（米）：取覆盖它、且不是孔/内腔的片段。</summary>
        private static double RadiusAtStation(PartPortrait p, double station)
        {
            double best = 0;
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "孔" || s.Kind == "槽/腔（非回转）") continue;
                if (s.Diameter <= 1e-9) continue;

                bool covers = station >= s.Start - 0.002 && station <= s.End + 0.002;
                if (!covers) continue;
                if (s.Diameter / 2.0 > best) best = s.Diameter / 2.0;
            }
            if (best <= 1e-9)
            {
                foreach (PortraitSegment s in p.Segments)
                {
                    if (s.Kind == "孔" || s.Kind == "槽/腔（非回转）") continue;
                    if (s.Diameter / 2.0 > best) best = s.Diameter / 2.0;
                }
            }
            return best;
        }

        /// <summary>轴线横向位置：所有顶点在垂直于主轴的平面上的重心（对称件即轴心）。</summary>
        private static double[] LateralCenter(ISldWorks app, PartAuditResult audit, PartPortrait p)
        {
            double[] center = new double[] { 0, 0, 0 };
            try
            {
                IModelDoc2 part = null;
                try { part = app.GetOpenDocumentByName(audit.ModelPath) as IModelDoc2; } catch { }
                if (part == null) part = app.ActiveDoc as IModelDoc2;
                if (part == null) return center;

                IPartDoc pd = part as IPartDoc;
                if (pd == null) return center;

                object bo = pd.GetBodies2((int)swBodyType_e.swSolidBody, false);
                Array bodies = bo as Array;
                if (bodies == null) return center;

                int axis = AxisIndex(p.AxisName);
                double sx = 0, sy = 0, sz = 0;
                int n = 0;

                for (int b = 0; b < bodies.Length; b++)
                {
                    Body2 body = bodies.GetValue(b) as Body2;
                    if (body == null) continue;
                    Array es = body.GetEdges() as Array;
                    if (es == null) continue;

                    for (int k = 0; k < es.Length; k++)
                    {
                        Edge e = es.GetValue(k) as Edge;
                        if (e == null) continue;
                        for (int w = 0; w < 2; w++)
                        {
                            IVertex vt = w == 0 ? (e.GetStartVertex() as IVertex) : (e.GetEndVertex() as IVertex);
                            if (vt == null) continue;
                            double[] pp = vt.GetPoint() as double[];
                            if (pp == null) continue;
                            sx += pp[0]; sy += pp[1]; sz += pp[2]; n++;
                        }
                    }
                }

                if (n > 0)
                {
                    center[0] = sx / n;
                    center[1] = sy / n;
                    center[2] = sz / n;
                    center[axis] = 0;
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateBuilder: 求轴心失败：" + ex.Message);
            }
            return center;
        }

        /// <summary>一条边的定位信息：轴向站点、半径、边上一个点（模型坐标）。</summary>
        private sealed class EdgeInfo
        {
            public double Station;
            public double Radius;
            public double[] Point;
        }

        /// <summary>采集零件所有边的“站点/半径/代表点”，供选边建尺寸用。</summary>
        private static List<EdgeInfo> CollectEdgeInfos(ISldWorks app, PartAuditResult audit, PartPortrait p)
        {
            List<EdgeInfo> list = new List<EdgeInfo>();
            try
            {
                IModelDoc2 part = null;
                try { part = app.GetOpenDocumentByName(audit.ModelPath) as IModelDoc2; } catch { }
                if (part == null) part = app.ActiveDoc as IModelDoc2;
                if (part == null) return list;

                IPartDoc pd = part as IPartDoc;
                if (pd == null) return list;

                object bo = pd.GetBodies2((int)swBodyType_e.swSolidBody, false);
                Array bodies = bo as Array;
                if (bodies == null) return list;

                int axis = AxisIndex(p.AxisName);
                for (int b = 0; b < bodies.Length; b++)
                {
                    Body2 body = bodies.GetValue(b) as Body2;
                    if (body == null) continue;
                    Array es = body.GetEdges() as Array;
                    if (es == null) continue;

                    for (int k = 0; k < es.Length; k++)
                    {
                        Edge e = es.GetValue(k) as Edge;
                        if (e == null) continue;

                        ICurve c = null;
                        try { c = e.GetCurve() as ICurve; } catch { }
                        if (c == null) continue;

                        EdgeInfo info = new EdgeInfo();

                        bool isCircle = false;
                        try { isCircle = c.IsCircle(); } catch { }

                        if (isCircle)
                        {
                            double[] cp = null;
                            try { cp = c.CircleParams as double[]; } catch { }
                            if (cp == null || cp.Length < 7) continue;

                            double rc = cp[6];
                            info.Radius = rc;
                            info.Station = cp[axis] - p.AxisMinModel;

                            // 圆上任取一点：圆心 + r * (垂直于圆轴的任意单位向量)
                            double[] ax = new double[] { cp[3], cp[4], cp[5] };
                            double[] u = Perp(ax);
                            info.Point = new double[] {
                                cp[0] + rc * u[0], cp[1] + rc * u[1], cp[2] + rc * u[2] };
                        }
                        else
                        {
                            IVertex v1 = null, v2 = null;
                            try { v1 = e.GetStartVertex() as IVertex; } catch { }
                            try { v2 = e.GetEndVertex() as IVertex; } catch { }
                            if (v1 == null || v2 == null) continue;

                            double[] q1 = v1.GetPoint() as double[];
                            double[] q2 = v2.GetPoint() as double[];
                            if (q1 == null || q2 == null) continue;

                            // 只收“横向边”（垂直于主轴），它们才是台阶/端面的界线
                            if (Math.Abs(q1[axis] - q2[axis]) > 0.0005) continue;

                            double r1 = 0;
                            for (int i = 0; i < 3; i++) if (i != axis) r1 += q1[i] * q1[i];
                            info.Radius = Math.Sqrt(r1);
                            info.Station = (q1[axis] + q2[axis]) / 2.0 - p.AxisMinModel;
                            info.Point = new double[] { q1[0], q1[1], q1[2] };
                        }

                        list.Add(info);
                    }
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("AnnotateBuilder: 采边失败：" + ex.Message);
            }
            return list;
        }

        private static double[] Perp(double[] v)
        {
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12) return new double[] { 1, 0, 0 };
            double[] a = new double[] { v[0] / len, v[1] / len, v[2] / len };

            double[] t = Math.Abs(a[2]) < 0.9 ? new double[] { 0, 0, 1 } : new double[] { 1, 0, 0 };
            double[] u = new double[] {
                a[1]*t[2] - a[2]*t[1],
                a[2]*t[0] - a[0]*t[2],
                a[0]*t[1] - a[1]*t[0] };
            double ul = Math.Sqrt(u[0]*u[0] + u[1]*u[1] + u[2]*u[2]);
            if (ul < 1e-12) return new double[] { 1, 0, 0 };
            return new double[] { u[0]/ul, u[1]/ul, u[2]/ul };
        }

        /// <summary>站点（沿主轴，米）→ 图纸 x（米）。</summary>
        private static double StationToSheetX(double[] mm, PartPortrait p, double station, double[] axisCenter)
        {
            int axis = AxisIndex(p.AxisName);
            double[] pt = new double[] { axisCenter[0], axisCenter[1], axisCenter[2] };
            pt[axis] = p.AxisMinModel + station;
            double sx, sy;
            ModelToSheet(mm, pt, out sx, out sy);
            return sx;
        }

        /// <summary>
        /// 在两个图纸 x 位置各找一条视图边，选中后注尺寸（已验证可用，见 docs/28）。
        /// 用视图自己的可见实体来选，保证命中；数值读回自检，不符就删掉。
        /// </summary>
        private static bool TryDimBySheetX(
            IModelDoc2 doc, IView view, double sxA, double sxB, double yText,
            double expected, out string why)
        {
            why = "";

            double[] mm = null;
            try { mm = (view.ModelToViewTransform as MathTransform).ArrayData as double[]; } catch { }
            if (mm == null || mm.Length < 13) { why = "变换矩阵读不到"; return false; }

            Array arr = null;
            try
            {
                arr = view.GetVisibleEntities2(null, (int)swViewEntityType_e.swViewEntityType_Edge) as Array;
            }
            catch { }
            if (arr == null) { why = "取不到视图实体"; return false; }

            Edge ea = null, eb = null;
            double da = 0.003, db = 0.003;

            for (int i = 0; i < arr.Length; i++)
            {
                Edge e = arr.GetValue(i) as Edge;
                if (e == null) continue;

                double x = EdgeSheetX(mm, e);
                if (double.IsNaN(x)) continue;

                double d1 = Math.Abs(x - sxA);
                if (d1 < da) { da = d1; ea = e; }
                double d2 = Math.Abs(x - sxB);
                if (d2 < db) { db = d2; eb = e; }
            }

            if (ea == null || eb == null)
            {
                why = "边上没找到对应位置（a=" + (ea == null ? "miss" : "ok") + "，b=" + (eb == null ? "miss" : "ok") + "）";
                return false;
            }

            doc.ClearSelection2(true);
            bool s1 = false, s2 = false;
            try
            {
                s1 = ((IEntity)ea).Select4(false, null);
                s2 = ((IEntity)eb).Select4(true, null);
            }
            catch (Exception ex) { why = "选边异常：" + ex.Message; return false; }

            if (!s1 || !s2) { why = "选边失败"; return false; }

            object obj = null;
            try { obj = doc.AddDimension2((sxA + sxB) / 2.0, yText, 0); }
            catch (Exception ex) { why = "注尺寸异常：" + ex.Message; doc.ClearSelection2(true); return false; }

            DisplayDimension dd = obj as DisplayDimension;
            if (dd == null) { why = "返回空"; doc.ClearSelection2(true); return false; }

            double got = 0;
            try { got = dd.GetDimension2(0).Value; } catch { }
            double want = expected * 1000.0;

            if (Math.Abs(got - want) <= Math.Max(0.08, want * 0.002))
            {
                doc.ClearSelection2(true);
                return true;
            }

            try
            {
                IAnnotation an = dd.GetAnnotation() as IAnnotation;
                if (an != null) { an.Select(false); doc.EditDelete(); }
            }
            catch { }
            doc.ClearSelection2(true);

            why = "读回 " + got.ToString("0.###") + " ≠ " + want.ToString("0.###");
            return false;
        }

        /// <summary>一条边在图纸上的 x：圆取圆心，直线取“横向边”的端点（同 x 才算）。</summary>
        private static double EdgeSheetX(double[] mm, Edge e)
        {
            try
            {
                ICurve c = e.GetCurve() as ICurve;
                if (c == null) return double.NaN;

                if (c.IsCircle())
                {
                    double[] cp = c.CircleParams as double[];
                    if (cp == null || cp.Length < 7) return double.NaN;
                    double sx, sy;
                    ModelToSheet(mm, new double[] { cp[0], cp[1], cp[2] }, out sx, out sy);
                    return sx;
                }

                IVertex v1 = e.GetStartVertex() as IVertex;
                IVertex v2 = e.GetEndVertex() as IVertex;
                if (v1 == null || v2 == null) return double.NaN;
                double[] p1 = v1.GetPoint() as double[];
                double[] p2 = v2.GetPoint() as double[];
                if (p1 == null || p2 == null) return double.NaN;

                double x1, y1, x2, y2;
                ModelToSheet(mm, p1, out x1, out y1);
                ModelToSheet(mm, p2, out x2, out y2);
                if (Math.Abs(x1 - x2) > 0.0005) return double.NaN;   // 斜线不参与台阶定位
                return (x1 + x2) / 2.0;
            }
            catch { }
            return double.NaN;
        }

        /// <summary>取站点最接近、半径最大的那条边（台阶/端面的外轮廓）。</summary>
        private static EdgeInfo NearestEdge(List<EdgeInfo> edges, double station)
        {
            EdgeInfo best = null;
            double bestD = 0.0015;
            foreach (EdgeInfo e in edges)
            {
                double d = Math.Abs(e.Station - station);
                if (d > bestD) continue;
                if (best == null || e.Radius > best.Radius) { best = e; bestD = d; }
            }
            return best;
        }

        /// <summary>
        /// 整理视图里已有的模型尺寸：
        /// 1) 删掉“螺纹小径/旋合长度/倒角角度/倒角边长”这类不该出现在图上的尺寸
        ///    （1.25、0.3125、0.676582、60、45、0.2 等），倒角改由 `2-C1` 一条注释表达；
        /// 2) 保留的有效尺寸按 x 位置分到不同的行，y 统一压到视图下方，
        ///    这样既保持 SolidWorks 原生附着（引线贴着零件），又不再挤成一团。
        /// </summary>
        private static void TidyModelDimensions(
            IModelDoc2 doc, IView view, double viewBottom, double areaY1,
            out int kept, out int removed, out string note)
        {
            kept = 0;
            removed = 0;
            note = "";

            List<DisplayDimension> dims = new List<DisplayDimension>();
            List<double> vals = new List<double>();
            List<double> xs = new List<double>();
            List<string> names = new List<string>();

            try
            {
                DisplayDimension d = view.GetFirstDisplayDimension() as DisplayDimension;
                int guard = 0;
                while (d != null && guard++ < 200)
                {
                    double v = 0;
                    try { v = d.GetDimension2(0).Value; } catch { }
                    double x = 0;
                    try
                    {
                        IAnnotation an = d.GetAnnotation() as IAnnotation;
                        double[] pos = an.GetPosition() as double[];
                        if (pos != null) x = pos[0];
                    }
                    catch { }

                    string nm = "";
                    try { nm = ((IAnnotation)d.GetAnnotation()).GetName(); } catch { }
                    dims.Add(d);
                    vals.Add(v);
                    xs.Add(x);
                    names.Add(nm ?? "");
                    d = d.GetNext5() as DisplayDimension;
                }
            }
            catch (Exception ex)
            {
                note = "枚举尺寸失败：" + ex.Message;
                return;
            }

            // 要删的：角度尺寸（倒角角度）、螺纹小径/螺距/旋合长度、倒角边长
            bool[] drop = new bool[dims.Count];
            for (int i = 0; i < vals.Count; i++)
            {
                double v = vals[i];
                if (Math.Abs(v - 1.25) < 1e-3) drop[i] = true;          // 螺距
                else if (Math.Abs(v - 0.3125) < 1e-3) drop[i] = true;   // 旋合长度
                else if (Math.Abs(v - 0.676582) < 1e-3) drop[i] = true; // 螺纹小径
                else if (Math.Abs(v - 60.0) < 1e-3) drop[i] = true;     // 螺纹角度
                else if (Math.Abs(v - 45.0) < 1e-3) drop[i] = true;     // 倒角角度
                else if (Math.Abs(v - 0.2) < 1e-3) drop[i] = true;      // 倒角边长 C0.2
                else
                {
                    // 角度尺寸（45° 倒角角）：数值在 0~360 且不属于已知的线值，直接按“读值≈45”剔除
                    if (Math.Abs(v - 45.0) < 0.5) drop[i] = true;
                }
            }

            for (int i = 0; i < dims.Count; i++)
            {
                if (!drop[i]) continue;
                try
                {
                    IAnnotation an = dims[i].GetAnnotation() as IAnnotation;
                    if (an == null) continue;
                    doc.ClearSelection2(true);
                    an.Select(false);
                    doc.EditDelete();
                    removed++;
                }
                catch { }
            }
            doc.ClearSelection2(true);

            // 保留的：按 x 排序，分到不同的行（同行相邻文字中心至少 18mm）
            List<int> order = new List<int>();
            for (int i = 0; i < dims.Count; i++) if (!drop[i]) order.Add(i);
            order.Sort(delegate(int i, int j) { return xs[i].CompareTo(xs[j]); });

            List<double> rowX = new List<double>();
            double minY = areaY1 + 0.006;

            foreach (int i in order)
            {
                int row = -1;
                for (int k = 0; k < rowX.Count; k++)
                {
                    if (Math.Abs(xs[i] - rowX[k]) >= 0.018) { row = k; break; }
                }
                if (row < 0)
                {
                    rowX.Add(xs[i]);
                    row = rowX.Count - 1;
                }
                else
                {
                    rowX[row] = xs[i];
                }

                double y = viewBottom - FirstRow - RowStep * row;
                if (y < minY) y = minY;

                try
                {
                    IAnnotation an = dims[i].GetAnnotation() as IAnnotation;
                    if (an != null) an.SetPosition2(xs[i], y, 0);
                    kept++;
                }
                catch { }
            }
        }

        /// <summary>模型点 → 图纸坐标（米）。用视图变换矩阵，投影方向的分量自动丢弃。</summary>
        private static void ModelToSheet(double[] m, double[] p, out double sx, out double sy)
        {
            double a = m[0] * p[0] + m[3] * p[1] + m[6] * p[2];
            double b = m[1] * p[0] + m[4] * p[1] + m[7] * p[2];
            sx = m[9] + m[12] * a;
            sy = m[10] + m[12] * b;
        }

        /// <summary>求“图纸向下”在模型坐标里的方向（单位向量）。</summary>
        private static double[] DirForSheetDown(double[] m)
        {
            double sc = Math.Abs(m[12]) < 1e-12 ? 1.0 : m[12];
            double dx = 0;
            double dy = -1.0 / sc;

            double a = m[0], b = m[3], c = m[1], d = m[4];
            double det = a * d - b * c;
            if (Math.Abs(det) > 1e-9)
            {
                double px = (d * dx - b * dy) / det;
                double py = (-c * dx + a * dy) / det;
                double len = Math.Sqrt(px * px + py * py);
                if (len > 1e-12) return new double[] { px / len, py / len, 0 };
            }

            double a2 = m[0], b2 = m[6], c2 = m[1], d2 = m[7];
            double det2 = a2 * d2 - b2 * c2;
            if (Math.Abs(det2) > 1e-9)
            {
                double px = (d2 * dx - b2 * dy) / det2;
                double pz = (-c2 * dx + a2 * dy) / det2;
                double len = Math.Sqrt(px * px + pz * pz);
                if (len > 1e-12) return new double[] { px / len, 0, pz / len };
            }

            return new double[] { 0, 0, -1 };
        }

        // —— 坐标系换算 ——
        // IView.ModelToViewTransform 的 ArrayData 是 16 个 double：
        //   [0..8]  3x3 旋转（按列存）
        //   [9..11] 平移（图纸坐标，米）
        //   [12]    比例
        // 实测（docs/26）：sheet = 平移 + 比例 * R * 模型点。

        private static bool TryGetMatrix(IView view, out double[] m)
        {
            m = null;
            try
            {
                MathTransform mt = view.ModelToViewTransform as MathTransform;
                if (mt == null) return false;
                double[] arr = mt.ArrayData as double[];
                if (arr == null || arr.Length < 13) return false;
                m = arr;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool SheetToModel(double[] m, double sx, double sy, out double[] p)
        {
            p = new double[] { 0, 0, 0 };

            double sc = m[12];
            if (Math.Abs(sc) < 1e-12) return false;

            double dx = (sx - m[9]) / sc;
            double dy = (sy - m[10]) / sc;

            // 依次尝试 (x,y)、(x,z)、(y,z) 三对基底，取第一对行列式非零的。
            double a = m[0], b = m[3], c = m[1], d = m[4];
            double det = a * d - b * c;
            if (Math.Abs(det) > 1e-9)
            {
                p[0] = (d * dx - b * dy) / det;
                p[1] = (-c * dx + a * dy) / det;
                p[2] = 0;
                return true;
            }

            a = m[0]; b = m[6]; c = m[1]; d = m[7];
            det = a * d - b * c;
            if (Math.Abs(det) > 1e-9)
            {
                p[0] = (d * dx - b * dy) / det;
                p[2] = (-c * dx + a * dy) / det;
                p[1] = 0;
                return true;
            }

            a = m[3]; b = m[6]; c = m[4]; d = m[7];
            det = a * d - b * c;
            if (Math.Abs(det) > 1e-9)
            {
                p[1] = (d * dx - b * dy) / det;
                p[2] = (-c * dx + a * dy) / det;
                p[0] = 0;
                return true;
            }

            return false;
        }

        /// <summary>把“沿主轴的站点（0..长）”换算成图纸 x。</summary>
        private static bool TryStationToSheetX(double[] m, PartPortrait p, double station, out double sx)
        {
            sx = 0;
            double[] pt = new double[] { 0, 0, 0 };
            int axis = AxisIndex(p.AxisName);
            pt[axis] = p.AxisMinModel + station;

            double a = m[0] * pt[0] + m[3] * pt[1] + m[6] * pt[2];
            double b = m[1] * pt[0] + m[4] * pt[1] + m[7] * pt[2];
            sx = m[9] + m[12] * a;
            double sy = m[10] + m[12] * b;
            return Math.Abs(sx) > 1e-9 || Math.Abs(sy) > 1e-9;
        }

        private static int AxisIndex(string name)
        {
            if (string.Equals(name, "X", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(name, "Z", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }

        /// <summary>端视图上选中指定直径的圆边，建直径尺寸。</summary>
        private static bool TryCreateDiameter(
            IDrawingDoc drawing, IModelDoc2 doc, IView view, double diameter, out string why)
        {
            why = "";
            try { drawing.ActivateView(view.GetName2()); } catch { }

            object oo = view.GetVisibleEntities2(
                null, (int)swViewEntityType_e.swViewEntityType_Edge);
            Array arr = oo as Array;
            if (arr == null) { why = "取不到边"; return false; }

            Edge hit = null;
            for (int i = 0; i < arr.Length; i++)
            {
                Edge e = arr.GetValue(i) as Edge;
                if (e == null) continue;

                try
                {
                    ICurve c = e.GetCurve() as ICurve;
                    if (c == null || !c.IsCircle()) continue;
                    double[] cp = c.CircleParams as double[];
                    if (cp != null && Math.Abs(cp[6] - diameter / 2.0) < 0.0008) { hit = e; break; }
                }
                catch { }
            }

            if (hit == null) { why = "视图里没有 Ø" + (diameter * 1000).ToString("0.##") + " 的圆边"; return false; }

            doc.ClearSelection2(true);
            if (!((IEntity)hit).Select4(false, null)) { why = "选不中圆边"; return false; }

            double[] ob = view.GetOutline() as double[];
            object obj = null;
            try
            {
                // 引线放在圆的右上斜上方，箭头才会落在外圆上（用户图纸的习惯位置）。
            obj = doc.AddDimension2(ob[2] + 0.010, ob[3] - 0.008, 0);
            }
            catch (Exception ex) { why = ex.Message; return false; }

            DisplayDimension dd = obj as DisplayDimension;
            if (dd == null) { why = "返回空"; return false; }

            double got = 0;
            try { got = dd.GetDimension2(0).Value; } catch { }
            if (Math.Abs(got - diameter * 1000.0) > 0.05)
            {
                why = "读回 " + got.ToString("0.###");
                try
                {
                    IAnnotation an = dd.GetAnnotation() as IAnnotation;
                    if (an != null) { an.Select(false); doc.EditDelete(); }
                }
                catch { }
                return false;
            }

            return true;
        }

        /// <summary>在图纸上放一条文字注释（无引线；坐标为图纸坐标）。</summary>
        private static bool TryCreateNote(IModelDoc2 doc, string text, double x, double y, out string why)
        {
            why = "";
            if (string.IsNullOrEmpty(text)) { why = "空文本"; return false; }

            try
            {
                Note note = doc.InsertNote(text) as Note;
                if (note == null) { why = "InsertNote 返回空"; return false; }

                IAnnotation an = note.GetAnnotation() as IAnnotation;
                if (an != null) an.SetPosition2(x, y, 0);
                return true;
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 建一条带引线的注释：先按特征类型在视图里挑一条边选中，再 InsertNote，
        /// 然后用 SetPosition2 把文字摆到指定位置。
        /// </summary>
        // ===== 辅助：按真实圆/边定位（docs/29） =====

        /// <summary>
        /// 在视图里找半径≈rMm 的圆边。
        /// pickY: -1 选 y 最小（模型小端）、+1 选 y 最大（模型大端）、0 选与 station 最近。
        /// 实测：轴类零件在主视图里“y 小的一端”显示在图纸左，直接用 y 极值最可靠，
        /// 不依赖 AxisMinModel 归一化（曾因此选错端）。
        /// </summary>
        private static Edge FindCircleOnView(IView view, double rMm, double stationMm, double yMinModel, double tolMm)
        {
            return FindCirclePick(view, rMm, tolMm, 0, stationMm, yMinModel);
        }

        private static Edge FindCirclePick(IView view, double rMm, double tolMm, int pickY,
                                           double stationMm, double yMinModel)
        {
            if (view == null) return null;
            try
            {
                object oo = view.GetVisibleEntities2(null,
                    (int)swViewEntityType_e.swViewEntityType_Edge);
                Array arr = oo as Array;
                if (arr == null) return null;

                Edge best = null;
                double bestScore = double.MaxValue;
                for (int i = 0; i < arr.Length; i++)
                {
                    Edge e = arr.GetValue(i) as Edge;
                    if (e == null) continue;
                    Curve c = e.GetCurve() as Curve;
                    if (c == null || !c.IsCircle()) continue;
                    double[] cp = c.CircleParams as double[];
                    if (cp == null || cp.Length < 7) continue;
                    double r = cp[6] * 1000.0;
                    if (Math.Abs(r - rMm) > tolMm) continue;

                    double score;
                    if (pickY < 0) score = cp[1];                     // 取最小 y
                    else if (pickY > 0) score = -cp[1];               // 取最大 y
                    else score = Math.Abs((cp[1] - yMinModel) * 1000.0 - stationMm);

                    if (score < bestScore) { bestScore = score; best = e; }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>视图里半径最大的圆（外径）。</summary>
        private static Edge FindOuterCircle(IView view)
        {
            if (view == null) return null;
            try
            {
                object oo = view.GetVisibleEntities2(null,
                    (int)swViewEntityType_e.swViewEntityType_Edge);
                Array arr = oo as Array;
                if (arr == null) return null;
                double bestR = -1;
                Edge best = null;
                for (int i = 0; i < arr.Length; i++)
                {
                    Edge e = arr.GetValue(i) as Edge;
                    if (e == null) continue;
                    Curve c = e.GetCurve() as Curve;
                    if (c == null || !c.IsCircle()) continue;
                    double[] cp = c.CircleParams as double[];
                    if (cp == null || cp.Length < 7) continue;
                    if (cp[6] > bestR) { bestR = cp[6]; best = e; }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>把圆边圆心的模型坐标换算成图纸坐标（用视图变换矩阵：sheet = T + scale*R*model）。</summary>
        private static void ToSheet(Edge e, IView view, double[] mm, out double sx, out double sy)
        {
            sx = 0; sy = 0;
            try
            {
                Curve c = e.GetCurve() as Curve;
                double[] cp = c == null ? null : c.CircleParams as double[];
                if (cp == null || cp.Length < 7) return;
                double[] m = mm;
                if (m == null || m.Length < 13)
                    m = (view.ModelToViewTransform as MathTransform).ArrayData as double[];
                if (m == null || m.Length < 13) return;
                double x = cp[0], y = cp[1], z = cp[2];
                double sc = m[12];
                sx = m[9] + sc * (m[0] * x + m[1] * y + m[2] * z);
                sy = m[10] + sc * (m[3] * x + m[4] * y + m[5] * z);
            }
            catch { }
        }

        private static double ViewTop(IView view)
        {
            try
            {
                double[] tb = view.GetOutline() as double[];
                if (tb != null && tb.Length >= 4) return tb[3];
            }
            catch { }
            return 0;
        }

        /// <summary>选中一条边 → 插入注释（自动带引线）→ 定文字位置。</summary>
        private static bool TryNote(IDrawingDoc drawing, IModelDoc2 doc, IView view, Edge e,
                                    string text, double tx, double ty, out string why, out IAnnotation an)
        {
            return TryNoteEx(drawing, doc, view, e, text, tx, ty, false, false, false, 0, out why, out an);
        }

        /// <summary>
        /// 插注释。vertical=竖排文字；bent=折线引线；aboveOffset>0 时把文字放到“引线锚点正上方”该距离，
        /// 使引线竖直（docs/30：用户要求螺纹/孔标注竖排 + 垂直引线）。
        /// </summary>
        private static bool TryNoteEx(IDrawingDoc drawing, IModelDoc2 doc, IView view, Edge e,
                                    string text, double tx, double ty, bool forceMove,
                                    bool vertical, bool bent, double aboveOffset,
                                    out string why, out IAnnotation an)
        {
            why = ""; an = null;
            if (view == null || e == null) { why = "视图或边为空"; return false; }
            try
            {
                drawing.ActivateView(view.GetName2());
                doc.ClearSelection2(true);
                try
                {
                    Curve cc = e.GetCurve() as Curve;
                    double[] ccp = cc == null ? null : cc.CircleParams as double[];
                    if (ccp != null && ccp.Length >= 7)
                        AddinLog.Write("  TryNote[" + text + "] circle r=" + (ccp[6] * 1000).ToString("0.#") +
                                       " cy=" + (ccp[1] * 1000).ToString("0.##") + "  paper=(" + (tx * 1000).ToString("0.#") + "," + (ty * 1000).ToString("0.#") + ")");
                }
                catch { }
                if (!((IEntity)e).Select4(false, null)) { why = "选边失败"; return false; }
                Note n = doc.InsertNote(text) as Note;
                if (n == null) { why = "InsertNote 返回 null"; return false; }
                an = n.GetAnnotation() as IAnnotation;

                // 竖排文字（用户图纸：螺纹/孔标注文字竖直）
                // 用户要求：文字保持水平，只改引线形式（折线），不旋转文字

                // 折线引线（用户图纸：Ø25 斜线 + 水平短线）
                if (bent && an != null)
                {
                    // GB/T 4459.1 第 4.2 条：螺纹标记注在大径尺寸线或其引出线上。
                    // SolidWorks 对应样式 = 下划线引出（swUNDERLINED）：文字带落脚线，引线由落脚线引出。
                    try { an.SetLeader3(3, 0, false, false, false, false); }
                    catch (Exception ex) { AddinLog.Write("AnnotateBuilder: SetLeader3 失败 " + ex.Message); }
                }

                if (an != null)
                {
                    try
                    {
                        if (bent || aboveOffset > 1e-9)
                        {
                            double[] lp = an.GetLeaderPointsAtIndex(0) as double[];
                            if (lp != null && lp.Length >= 2)
                            {
                                if (bent)
                                    an.SetPosition2(lp[0] + 0.012, lp[1] + 0.018, 0);
                                else
                                    an.SetPosition2(lp[0], lp[1] + aboveOffset, 0);
                            }
                        }
                        else if (Math.Abs(tx) > 1e-9 && Math.Abs(ty) > 1e-9 && forceMove)
                        {
                            an.SetPosition2(tx, ty, 0);
                        }
                    }
                    catch { }
                }
                return true;
            }
            catch (Exception ex) { why = ex.Message; return false; }
        }

        /// <summary>从 "M8x1.25" / "M8 深16" 里取出公称直径 8。</summary>
        private static double ParseSpecDiameter(string spec)
        {
            if (string.IsNullOrEmpty(spec)) return 0;
            int i = spec.IndexOf('M');
            if (i < 0) i = spec.IndexOf('m');
            if (i < 0) return 0;
            int j = i + 1;
            string num = "";
            while (j < spec.Length && (char.IsDigit(spec[j]) || spec[j] == '.'))
            {
                num += spec[j]; j++;
            }
            double v;
            if (double.TryParse(num, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            return 0;
        }

        /// <summary>扁位对边尺寸：剖视里 z=±h 的两条长水平线之间加尺寸。</summary>
        private static bool TryFlatWidthDim(IDrawingDoc drawing, IModelDoc2 doc, IView view,
                                            PartPortrait p, double yMinModel, out double val, out string why)
        {
            val = 0; why = "";
            if (view == null) { why = "没有剖视"; return false; }

            double stA = -1, stB = -1;
            foreach (PortraitSegment seg in p.Segments)
            {
                if (seg.Kind == "槽/腔（非回转）")
                {
                    stA = Math.Min(seg.Start, seg.End) * 1000.0;
                    stB = Math.Max(seg.Start, seg.End) * 1000.0;
                }
            }
            if (stA < 0) { why = "画像里没有槽段"; return false; }

            Edge up = null, down = null;
            double upZ = 0, downZ = 0;
            try
            {
                object oo = view.GetVisibleEntities2(null,
                    (int)swViewEntityType_e.swViewEntityType_Edge);
                Array arr = oo as Array;
                if (arr == null) { why = "取不到剖视边"; return false; }
                for (int i = 0; i < arr.Length; i++)
                {
                    Edge e = arr.GetValue(i) as Edge;
                    if (e == null) continue;
                    Vertex v1 = e.GetStartVertex() as Vertex;
                    Vertex v2 = e.GetEndVertex() as Vertex;
                    double[] p1 = v1 == null ? null : v1.GetPoint() as double[];
                    double[] p2 = v2 == null ? null : v2.GetPoint() as double[];
                    if (p1 == null || p2 == null) continue;
                    double z1 = p1[2] * 1000.0, z2 = p2[2] * 1000.0;
                    double y1 = p1[1] * 1000.0, y2 = p2[1] * 1000.0;
                    if (Math.Abs(z1 - z2) > 0.4) continue;      // 必须 z 恒定（水平线）
                    if (Math.Abs(z1) < 5) continue;             // 排除轴心
                    if (Math.Abs(y2 - y1) < 2) continue;        // 必须是长线
                    double stMid = (y1 + y2) / 2.0 - yMinModel * 1000.0;
                    if (stMid < stA - 2 || stMid > stB + 2) continue;
                    if (z1 > 0 && (up == null || z1 > upZ)) { up = e; upZ = z1; }
                    if (z1 < 0 && (down == null || z1 < downZ)) { down = e; downZ = z1; }
                }
            }
            catch { }

            if (up == null || down == null) { why = "没找到上下两条扁位线"; return false; }

            try
            {
                drawing.ActivateView(view.GetName2());
                doc.ClearSelection2(true);
                if (!((IEntity)up).Select4(false, null)) { why = "选上线失败"; return false; }
                if (!((IEntity)down).Select4(true, null)) { why = "选下线失败"; return false; }
                double[] tb = view.GetOutline() as double[];
                double lx = tb == null ? 0.02 : tb[0] - 0.018;
                double ly = tb == null ? 0.10 : (tb[1] + tb[3]) / 2.0;
                object d = doc.AddDimension2(lx, ly, 0);
                if (d == null) { why = "AddDimension2 返回 null"; return false; }
                DisplayDimension dd = d as DisplayDimension;
                if (dd != null)
                {
                    Dimension dm = dd.GetDimension2(0);
                    if (dm != null) val = dm.Value;
                }
                return true;
            }
            catch (Exception ex) { why = ex.Message; return false; }
        }

        private static bool TryCreateLeaderNote(
            IDrawingDoc drawing, IModelDoc2 doc, IView view,
            AnnotationSuggestion s, double[] mm, double[] tb,
            double fallbackX, double y, out string why)
        {
            why = "";
            try { drawing.ActivateView(view.GetName2()); } catch { }

            Edge pick = null;
            double[] edgeMid = null;
            if (!TryPickEdgeForSuggestion(view, s, out pick, out edgeMid))
            {
                why = "视图里找不到对应边";
                return false;
            }

            doc.ClearSelection2(true);
            if (!((IEntity)pick).Select4(false, null)) { why = "选边失败"; return false; }

            Note note = doc.InsertNote(s.Text) as Note;
            if (note == null) { why = "InsertNote 返回空"; return false; }

            IAnnotation an = note.GetAnnotation() as IAnnotation;
            if (an == null) { why = "注释无 Annotation"; return false; }

            // 文字摆在“被引用的边”附近：引线才不会横穿整张图。
            double x = fallbackX;
            if (edgeMid != null)
            {
                double ex = mm[9] + mm[12] * (mm[0] * edgeMid[0] + mm[3] * edgeMid[1] + mm[6] * edgeMid[2]);
                double ey = mm[10] + mm[12] * (mm[1] * edgeMid[0] + mm[4] * edgeMid[1] + mm[7] * edgeMid[2]);
                double lo = tb[0] + 0.010;
                double hi = tb[2] + 0.060;
                x = ex < lo ? lo : (ex > hi ? hi : ex);
                if (Math.Abs(ey - y) < 0.002) y = y + 0.010;
            }

            try { an.SetPosition2(x, y, 0); } catch (Exception ex) { why = "定位失败：" + ex.Message; return false; }

            doc.ClearSelection2(true);
            return true;
        }

        /// <summary>按特征类型挑一条边：倒角找 45° 短斜线，孔找对应半径的圆，螺纹找靠端部的圆/线。</summary>
        private static bool TryPickEdgeForSuggestion(
            IView view, AnnotationSuggestion s, out Edge pick, out double[] mid)
        {
            pick = null;
            mid = null;

            object oo = null;
            try
            {
                oo = view.GetVisibleEntities2(null, (int)swViewEntityType_e.swViewEntityType_Edge);
            }
            catch { }
            Array arr = oo as Array;
            if (arr == null || arr.Length == 0) return false;

            double bestScore = double.MaxValue;
            double[] ob = view.GetOutline() as double[];

            for (int i = 0; i < arr.Length; i++)
            {
                Edge e = arr.GetValue(i) as Edge;
                if (e == null) continue;

                ICurve c = null;
                try { c = e.GetCurve() as ICurve; } catch { }
                if (c == null) continue;

                bool isCircle = false;
                try { isCircle = c.IsCircle(); } catch { }
                double radius = 0;
                if (isCircle)
                {
                    try
                    {
                        double[] cp = c.CircleParams as double[];
                        if (cp != null && cp.Length >= 7) radius = cp[6];
                    }
                    catch { }
                }

                // 注意：ICurve.LineParams 给的是“根点 + 方向”，不是两个端点，
                // 算长度必须用边的两个顶点，否则倒角长度永远是错的（实测）。
                double len = 0;
                if (!isCircle)
                {
                    try
                    {
                        IVertex v1 = e.GetStartVertex() as IVertex;
                        IVertex v2 = e.GetEndVertex() as IVertex;
                        if (v1 != null && v2 != null)
                        {
                            double[] p1 = v1.GetPoint() as double[];
                            double[] p2 = v2.GetPoint() as double[];
                            if (p1 != null && p2 != null)
                            {
                                len = Math.Sqrt(
                                    (p1[0] - p2[0]) * (p1[0] - p2[0]) +
                                    (p1[1] - p2[1]) * (p1[1] - p2[1]) +
                                    (p1[2] - p2[2]) * (p1[2] - p2[2]));
                            }
                        }
                    }
                    catch { }
                }

                double score = double.MaxValue;

                if (s.Form == "ChamferCallout")
                {
                    // 45° 倒角面：长度 ≈ C×√2。取最接近的斜线。
                    double target = s.ChamferSize > 1e-9 ? s.ChamferSize * 1.4142 : 0.0014;
                    if (isCircle) continue;
                    if (len <= 1e-6) continue;
                    double rel = Math.Abs(len - target) / target;
                    if (rel > 0.45) continue;
                    score = rel;
                }
                else if (s.Form == "ThreadCallout" || s.Form == "HoleCallout")
                {
                    // 螺纹/孔：优先取半径和直径匹配的圆（剖视里就是孔的截面圆）。
                    double dia = s.AnchorDiameter > 1e-9 ? s.AnchorDiameter : 0;
                    if (isCircle && dia > 1e-9)
                    {
                        double rel = Math.Abs(radius * 2.0 - dia) / Math.Max(dia, 1e-6);
                        if (rel < 0.3) score = rel;
                    }
                    if (score == double.MaxValue && isCircle) score = 2.0 + Math.Abs(radius);
                    if (score == double.MaxValue && !isCircle && len > 1e-6) score = 5.0;
                }
                else
                {
                    if (isCircle) score = 1.0 + Math.Abs(radius);
                    else if (len > 1e-6) score = 3.0;
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    pick = e;
                }
            }

            if (pick == null && s.Form == "ChamferCallout")
            {
                // 兜底：有些零件的倒角在视图里不是 45° 斜线（是锥面投影），
                // 这时取“离端部最近的一条边”做引线目标，至少能指到那个端面。
                double best = double.MaxValue;
                for (int i = 0; i < arr.Length; i++)
                {
                    Edge e2 = arr.GetValue(i) as Edge;
                    if (e2 == null) continue;
                    try
                    {
                        ICurve c2 = e2.GetCurve() as ICurve;
                        if (c2 == null) continue;
                        double[] cp2 = c2.IsCircle() ? (c2.CircleParams as double[]) : null;
                        double ax = 0;
                        if (cp2 != null) ax = cp2[0];
                        else
                        {
                            IVertex va = e2.GetStartVertex() as IVertex;
                            if (va == null) continue;
                            double[] pp = va.GetPoint() as double[];
                            if (pp == null) continue;
                            ax = pp[0];
                        }
                        if (Math.Abs(ax) < best) { best = Math.Abs(ax); pick = e2; }
                    }
                    catch { }
                }
            }

            if (pick == null) return false;

            // 边的代表点：圆用圆心，直线用两端点中点（模型坐标，米）
            try
            {
                ICurve pc = pick.GetCurve() as ICurve;
                if (pc != null && pc.IsCircle())
                {
                    double[] cp = pc.CircleParams as double[];
                    if (cp != null && cp.Length >= 3) mid = new double[] { cp[0], cp[1], cp[2] };
                }
                else
                {
                    IVertex a = pick.GetStartVertex() as IVertex;
                    IVertex b = pick.GetEndVertex() as IVertex;
                    if (a != null && b != null)
                    {
                        double[] pa = a.GetPoint() as double[];
                        double[] pb = b.GetPoint() as double[];
                        if (pa != null && pb != null)
                            mid = new double[] { (pa[0]+pb[0])/2, (pa[1]+pb[1])/2, (pa[2]+pb[2])/2 };
                    }
                }
            }
            catch { }

            return true;
        }

        private static double ParseValue(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            string digits = "";
            foreach (char c in text)
            {
                if (char.IsDigit(c) || c == '.') digits += c;
                else if (digits.Length > 0) break;
            }

            double v;
            if (double.TryParse(digits, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v))
            {
                return v / 1000.0;   // 文本里是毫米，API 用米
            }
            return 0;
        }
    }
}
