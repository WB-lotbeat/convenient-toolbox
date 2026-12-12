using System;
using System.Collections.Generic;
using System.Text;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>零件画像里的一个轴向/结构片段。</summary>
    public sealed class PortraitSegment
    {
        public string Kind;             // 主体 / 台阶 / 外螺纹 / 内螺纹 / 内孔 / 内腔 / 倒角 / 圆角 / 其它
        public string FeatureName;
        public double Start;            // 轴向起（米，沿主轴）
        public double End;              // 轴向止
        public double Diameter;         // 直径（米）；读不到为 0
        public double Depth;            // 深度（米）；不适用为 0
        public double ChamferSize;      // 倒角边长（米）
        public string ThreadText;       // 螺纹规格，如 M8×1.5
        public double ThreadLength;     // 螺纹长度（米）
        public int Instances = 1;       // 同一特征覆盖的边数（倒角按边计数，用户图纸写 2-C1）
        public List<string> Notes = new List<string>();

        public double Span { get { return End - Start; } }
    }

    /// <summary>一条标注建议：标什么、标在哪、第几层、用什么形式。</summary>
    public sealed class AnnotationSuggestion
    {
        public string What;             // 人读的描述，如「总长」「台阶 25」「外径」
        public string Form;             // Linear / Diameter / ChamferCallout / HoleCallout / ThreadCallout / Callout
        public string TargetView;       // 主视 / 剖视 / 端视
        public int Layer;               // 层号，0 为最贴图形，越大越外
        public string Text;             // 建议文字，如 "2-C1"、"Ø8 深20"、"M8×1.5 深15"
        public double AnchorStart;      // 该标注的测量起点（轴向，米）
        public double AnchorEnd;        // 测量终点（轴向，米）
        public string Reason;           // 为什么这样标
        public double ChamferSize;      // 倒角边长（米），挑边用
        public double AnchorDiameter;    // 孔/螺纹的公称直径（米），挑圆用
    }

    /// <summary>
    /// 零件画像：读设计树特征 + 包围盒 + 参数台账，推断「这是个什么东西」，
    /// 再给出每条特征该怎么标。纯数据，不碰 COM，可单独跑、可单测。
    /// </summary>
    public sealed class PartPortrait
    {
        public string PartKind = "未知";
        public string KindReason = "";
        public string AxisName = "Y";
        public double AxisLength;
        public string DatumCandidate = "";
        public double SizeX, SizeY, SizeZ;   // 三向外形（米），板件要用
        public double AxisMinModel;          // 轴向最小端在**模型坐标**里的位置（米）
                                             // 画像里的站点是归一化到 0 的，建尺寸时要加回这个偏移
        public bool IsRevolution;            // 轴/套：才用“Ø”描述；板/块用长宽厚
        public List<PortraitSegment> Segments = new List<PortraitSegment>();
        public List<string> Roles = new List<string>();
        public List<AnnotationSuggestion> Suggestions = new List<AnnotationSuggestion>();
        public List<string> Notes = new List<string>();

        public string ToText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== 零件画像 ===");
            sb.AppendLine("判断：" + PartKind + "（" + KindReason + "）");
            sb.AppendLine("主轴：" + AxisName + "，长度 " + Mm(AxisLength) + "；基准候选：" + DatumCandidate);
            if (!IsRevolution && SizeX > 1e-9)
            {
                sb.AppendLine("外形：长 " + Mm(Math.Max(SizeX, Math.Max(SizeY, SizeZ))) +
                              " × 宽 " + Mm(Middle(SizeX, SizeY, SizeZ)) +
                              " × 厚 " + Mm(Math.Min(SizeX, Math.Min(SizeY, SizeZ))) + " mm");
            }

            sb.AppendLine(IsRevolution ? "轴向结构（从基准端起）：" : "特征分布（沿最长边，从基准端起）：");
            if (Segments.Count == 0)
            {
                sb.AppendLine("  · 没有可用的轴向片段");
            }
            foreach (PortraitSegment s in Segments)
            {
                StringBuilder line = new StringBuilder();
                line.Append("  · ").Append(s.Kind).Append("：");
                line.Append("轴向 ").Append(Mm(s.Start)).Append(" → ").Append(Mm(s.End));
                line.Append("（长 ").Append(Mm(s.Span)).Append("）");
                // 板/块没有“直径”，打印 Ø 会误导（002 实测出现过 Ø360）。
                if (s.Diameter > 1e-9 && IsRevolution) line.Append("，Ø").Append(Mm(s.Diameter));
                if (s.Depth > 1e-9) line.Append("，深 ").Append(Mm(s.Depth));
                if (!string.IsNullOrEmpty(s.ThreadText)) line.Append("，螺纹 ").Append(s.ThreadText);
                if (s.ChamferSize > 1e-9) line.Append("，C").Append(Mm(s.ChamferSize));
                if (!string.IsNullOrEmpty(s.FeatureName)) line.Append("　［").Append(s.FeatureName).Append("］");
                sb.AppendLine(line.ToString());
                foreach (string n in s.Notes)
                {
                    sb.AppendLine("      - " + n);
                }
            }

            sb.AppendLine("语义推断：");
            if (Roles.Count == 0)
            {
                sb.AppendLine("  · 无可推断项");
            }
            foreach (string r in Roles)
            {
                sb.AppendLine("  · " + r);
            }

            sb.AppendLine("标注计划（" + Suggestions.Count + " 条）：");
            foreach (AnnotationSuggestion a in Suggestions)
            {
                sb.AppendLine("  · " + a.TargetView + " / " + a.Form + "：【" + a.Text + "】" +
                              "　层 " + a.Layer + "　（" + a.Reason + "）");
            }
            return sb.ToString();
        }

        private static double Middle(double a, double b, double c)
        {
            return Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
        }

        private static string Mm(double meters)
        {
            return (meters * 1000.0).ToString("0.###");
        }
    }

    /// <summary>从审计结果推零件画像。只做推断与建议，不创建任何工程图内容。</summary>
    public static class PartSemantics
    {
        public static PartPortrait Build(PartAuditResult result)
        {
            PartPortrait p = new PartPortrait();
            if (result == null)
            {
                p.Notes.Add("没有审计结果");
                return p;
            }

            double sx = result.SizeX;
            double sy = result.SizeY;
            double sz = result.SizeZ;

            // 主轴与长度：优先用视图规划器的判断，没有再自己算。
            int axis = 1;
            if (result.ViewPlan != null)
            {
                axis = AxisIndexOf(result.ViewPlan.AxisName);
            }
            else
            {
                axis = LongestAxis(sx, sy, sz);
            }

            p.AxisName = AxisName(axis);
            p.AxisLength = axis == 0 ? sx : (axis == 1 ? sy : sz);
            p.SizeX = sx;
            p.SizeY = sy;
            p.SizeZ = sz;

            // 零件类型：轴类/回转短件/平板件。依据写清楚，便于人工复核。
            bool isShaft = result.ViewPlan != null && result.ViewPlan.IsShaft;
            double radialA = axis == 0 ? Math.Max(sy, sz) : (axis == 1 ? Math.Max(sx, sz) : Math.Max(sx, sy));
            double ratio = radialA > 1e-9 ? p.AxisLength / radialA : 0;

            // 先看设计树里有没有“旋转”：有旋转才是回转体，这是最硬的证据，
            // 不能只看长径比——板类零件被按长度当直径会误判成回转短件（002 实测）。
            int revolveCount = 0, extrudeCount = 0;
            foreach (AuditedFeature f in result.Features)
            {
                if (f.Suppressed) continue;
                if (f.Kind == AuditFeatureKind.Revolve) revolveCount++;
                if (f.Kind == AuditFeatureKind.Extrude) extrudeCount++;
            }

            double thickness = Math.Min(sx, Math.Min(sy, sz));
            double longest = Math.Max(sx, Math.Max(sy, sz));
            bool flat = longest > 1e-9 && thickness / longest < 0.15;

            if (revolveCount > 0 || isShaft)
            {
                if (isShaft || ratio >= 1.5)
                {
                    p.PartKind = "轴类零件";
                    p.KindReason = "长径比 " + ratio.ToString("0.##") + "，主轴方向明显";
                }
                else
                {
                    p.PartKind = "回转短件（套/盘）";
                    p.KindReason = "设计树有 " + revolveCount + " 个旋转特征，长径比 " + ratio.ToString("0.##");
                }
            }
            else if (flat && extrudeCount > 0)
            {
                p.PartKind = "平板/盘类零件";
                p.KindReason = "厚度/最长边 = " + (thickness / longest).ToString("0.##") +
                               "，以拉伸为主（" + extrudeCount + " 个），无旋转特征";
            }
            else
            {
                p.PartKind = "非回转体零件（块/异形）";
                p.KindReason = "无旋转特征，厚度/最长边 = " + (thickness / longest).ToString("0.##");
            }

            // 基准候选：统一取轴向最小端面（用户图纸的做法：长度链从同一端起算）。
            p.IsRevolution = p.PartKind == "轴类零件" || p.PartKind == "回转短件（套/盘）";
            p.DatumCandidate = "轴向最小端面（" + p.AxisName + " = 0）";
            if (result.ViewPlan != null && result.ViewPlan.IsShaft)
            {
                p.Roles.Add("基准端（" + p.DatumCandidate + "）：作为长度链起点，避免尺寸东一条西一条。");
            }

            // 逐特征转片段
            List<PortraitSegment> segs = new List<PortraitSegment>();
            foreach (AuditedFeature f in result.Features)
            {
                if (f.Suppressed) continue;
                PortraitSegment s = ToSegment(f, axis);
                if (s != null) segs.Add(s);
            }

            SortByStart(segs);
            // 归一化前记下模型原点：标注要用“模型坐标”建尺寸，站点必须能映射回去。
            double rawMin = double.MaxValue;
            foreach (PortraitSegment z in segs) { if (z.Start < rawMin) rawMin = z.Start; }
            if (rawMin != double.MaxValue) p.AxisMinModel = rawMin;
            Normalize(segs);
            p.Segments = segs;

            // 语义推断：谁是谁
            InferRoles(p, result);

            // 标注建议
            BuildSuggestions(p, result);

            return p;
        }

        private static PortraitSegment ToSegment(AuditedFeature f, int axis)
        {
            PortraitSegment s = new PortraitSegment();
            s.FeatureName = f.Name;

            double minA = 0, maxA = 0, radial = 0;
            bool hasBox = f.Box != null && f.Box.Length >= 6;
            if (hasBox)
            {
                minA = f.Box[axis];
                maxA = f.Box[axis + 3];
                if (axis == 0) radial = Math.Max(f.Box[4] - f.Box[1], f.Box[5] - f.Box[2]);
                else if (axis == 1) radial = Math.Max(f.Box[3] - f.Box[0], f.Box[5] - f.Box[2]);
                else radial = Math.Max(f.Box[3] - f.Box[0], f.Box[4] - f.Box[1]);
            }

            s.Start = minA;
            s.End = maxA;
            s.Diameter = radial;

            switch (f.Kind)
            {
                case AuditFeatureKind.Extrude:
                case AuditFeatureKind.Revolve:
                    s.Kind = "主体段";
                    break;

                case AuditFeatureKind.Cut:
                    s.Kind = "切除/内腔";
                    break;

                case AuditFeatureKind.Cavity:
                    // 没有圆柱面的“腔”是从外面切进去的槽/缺口。
                    // 它的包围盒径向值等于零件外径（支撑杆实测 25，而槽不是 Ø25），
                    // 拿它当直径会标错，所以单独成一类，不给直径。
                    s.Kind = f.CylindricalFaceCount == 0 ? "槽/腔（非回转）" : "切除/内腔";
                    break;

                case AuditFeatureKind.CutHole:
                    s.Kind = "孔";
                    break;

                case AuditFeatureKind.Thread:
                    s.Kind = "螺纹";
                    break;

                case AuditFeatureKind.Chamfer:
                    s.Kind = "倒角";
                    break;

                case AuditFeatureKind.Fillet:
                    s.Kind = "圆角";
                    break;

                case AuditFeatureKind.Pattern:
                    s.Kind = "阵列";
                    break;

                default:
                    s.Kind = "其它";
                    break;
            }

            if (f.Threaded && s.Kind != "螺纹")
            {
                s.Notes.Add("该特征带螺纹（以装饰螺纹线表达）");
            }

            // 直径：圆柱面半径最可信（2r）。读不到才用包围盒径向尺寸。
            // 外轮廓取最大半径；切出来的内腔/孔取最小半径（那才是内表面）。
            double diaFromCyl = 0;
            bool innerKind = (s.Kind == "孔" || s.Kind == "切除/内腔");
            for (int i = 0; i < f.CylinderRadii.Count; i++)
            {
                double d2 = f.CylinderRadii[i] * 2.0;
                if (diaFromCyl <= 1e-9) { diaFromCyl = d2; continue; }
                if (innerKind ? d2 < diaFromCyl : d2 > diaFromCyl) diaFromCyl = d2;
            }
            if (diaFromCyl > 1e-9) s.Diameter = diaFromCyl;

            // 从参数台账里取深度/螺纹/倒角
            bool depthApplies = (s.Kind == "孔" || s.Kind == "切除/内腔" || s.Kind == "螺纹" || f.Threaded);

            foreach (AuditParameter ap in f.Parameters)
            {
                double v = ParseMm(ap.Value);
                switch (ap.Name)
                {
                    case "螺纹规格":
                    case "规格":
                        if (!string.IsNullOrEmpty(ap.Value)) s.ThreadText = ap.Value;
                        break;
                    case "螺纹深度":
                        if (v > 0) s.Depth = v / 1000.0;
                        break;
                    case "螺纹长度":
                        // 外螺纹标的是“螺纹长度”，不是深度；支撑杆实测 15mm。
                        if (v > 0) s.ThreadLength = v / 1000.0;
                        break;
                    case "孔深":
                        if (v > 0) s.Depth = v / 1000.0;
                        break;
                    case "深度":
                        // 拉伸主体段的“深度”其实就是它的长度，不能当成孔的深度显示。
                        if (v > 0 && depthApplies) s.Depth = v / 1000.0;
                        break;
                    case "孔径":
                        if (v > 0) s.Diameter = v / 1000.0;
                        break;
                    case "圆柱面直径":
                        // 切除特征上读到的是“被切出来的面”，比包围盒可靠。
                        if (v > 0 && (s.Kind == "切除/内腔" || s.Kind == "孔")) s.Diameter = v / 1000.0;
                        break;
                    case "螺纹直径":
                        if (v > 0 && diaFromCyl <= 1e-9) s.Diameter = v / 1000.0;
                        break;
                    case "倒角":
                        if (v > 0) s.ChamferSize = v / 1000.0;
                        break;
                }
            }

            // 倒角边长读不到就留空（标“未读到”），绝不用包围盒跨度冒充——
            // 上一版把 157.5 当成了倒角边长，是错的。
            if (s.Kind == "倒角")
            {
                // 一条倒角特征可能同时作用在多条边上（支撑杆“倒角1”面=2），
                // 图上按边数写成 2-C1；按特征数会少标。
                s.Instances = f.FaceCount > 0 ? f.FaceCount : 1;
            }

            if (s.Kind == "倒角" && s.ChamferSize <= 1e-9)
            {
                s.Notes.Add("倒角边长未从参数读到，需人工确认");
            }

            if (s.Kind == "槽/腔（非回转）")
            {
                // 槽只可信“轴向宽度”；径向深度在参数里没有可信来源，宁可标未知也不编。
                s.Diameter = 0;
                s.Notes.Add("非回转缺口：宽度按轴向给，径向深度需在剖视上实测");
            }

            return s;
        }

        private static void InferRoles(PartPortrait p, PartAuditResult result)
        {
            double maxDia = 0;
            PortraitSegment body = null;
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "主体段" && s.Diameter > maxDia)
                {
                    maxDia = s.Diameter;
                    body = s;
                }
            }

            if (body != null)
            {
                p.Roles.Add("最大圆柱段 Ø" + (maxDia * 1000).ToString("0.###") +
                            " 判为**配合/密封主面**，是外径基准，尺寸只在端视图或主视标一次。");
            }

            int threadOut = 0, threadIn = 0, holes = 0, chamfers = 0, fillets = 0, cavities = 0, slots = 0;
            foreach (PortraitSegment s in p.Segments)
            {
                if (!string.IsNullOrEmpty(s.ThreadText))
                {
                    // 按特征类型分内外，不再靠直径猜：螺纹线特征就是外螺纹，
                    // 孔向导带螺纹才是内螺纹。上一版把 M8x1.25 外螺纹也数成内螺纹了。
                    if (s.Kind == "螺纹") threadOut++; else threadIn++;
                }
                if (s.Kind == "孔" && string.IsNullOrEmpty(s.ThreadText)) holes++;
                if (s.Kind == "倒角") chamfers++;
                if (s.Kind == "圆角") fillets++;
                if (s.Kind == "切除/内腔") cavities++;
                if (s.Kind == "槽/腔（非回转）") slots++;
            }

            if (threadOut > 0) p.Roles.Add("外螺纹段 " + threadOut + " 处：连接端，标 `规格 + 深/长`，并画装饰螺纹线。");
            if (threadIn > 0) p.Roles.Add("内螺纹 " + threadIn + " 处：连接孔，标 `规格 + 深度`，只在剖视标一次。");
            if (holes > 0) p.Roles.Add("孔 " + holes + " 处：按 `Ø直径 深深度` 一条 callout 说完，不拆成两条。");
            if (cavities > 0) p.Roles.Add("内腔 " + cavities + " 处：只有剖视能表达，尺寸放剖视。");
            if (slots > 0) p.Roles.Add("槽/缺口 " + slots + " 处：剖视标宽度与深度，主视标轴向定位。");
            if (chamfers > 0) p.Roles.Add("倒角 " + chamfers + " 处：装配导入/去毛刺，标 `C边长`，同规格合并成 `n-C边长`。");
            if (fillets > 0) p.Roles.Add("圆角 " + fillets + " 处：标 `R半径`，同规格可合并。");

            if (p.Segments.Count == 0)
            {
                p.Roles.Add("设计树里没有可识别的加工特征（可能是导入体），标注只能按包围盒与面积推断。");
            }
        }

        private static void BuildSuggestions(PartPortrait p, PartAuditResult result)
        {
            // 板/块不是回转体，套轴类的“外径 + 台阶 + 槽”会出 Ø360 这种荒唐标注（002 实测），
            // 所以另走一套：长、宽、厚 + 孔 callout + 倒角/圆角。
            if (p.PartKind == "平板/盘类零件" ||
                (p.PartKind != null && p.PartKind.StartsWith("非回转体")))
            {
                BuildPlateSuggestions(p, result);
                return;
            }

            bool hasEnd = p.PartKind == "轴类零件";
            bool hasSection = false;
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "切除/内腔" || !string.IsNullOrEmpty(s.ThreadText))
                {
                    hasSection = true;
                }
            }

            // 1) 总长（最外层）
            p.Suggestions.Add(new AnnotationSuggestion
            {
                What = "总长",
                Form = "Linear",
                TargetView = "主视",
                Layer = 2,
                Text = (p.AxisLength * 1000).ToString("0.###"),
                AnchorStart = 0,
                AnchorEnd = p.AxisLength,
                Reason = "零件总长，放最外层，整张图一眼可读"
            });

            // 2) 轴向尺寸：按用户图纸的写法分三类，不再把所有面串成一条链。
            //    ① 台阶面 → 从基准端“绝对”标（如 157.5，一眼知道台阶在哪儿）
            //    ② 槽/缺口 → 就近“链式”标（定位 46.25 + 宽度 25），贴着图形
            //    ③ 螺纹 → 只标螺纹长度（15），不标整段
            //    上一版把所有面串成一条链，结果出现 85.156 这种既不可读、也不符合车间习惯的碎尺寸。
            double maxOuter = 0;
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "主体段" && s.Diameter > maxOuter) maxOuter = s.Diameter;
            }

            List<double> outer = new List<double>();
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind != "主体段") continue;
                AddFace(outer, s.Start);
                AddFace(outer, s.End);
            }
            SortDoubles(outer);

            // ① 台阶：主体段之间直径变化的位置
            foreach (double station in outer)
            {
                if (station <= 0.002 || station >= p.AxisLength - 0.002) continue;
                if (HasStation(p.Suggestions, station)) continue;

                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "台阶位置",
                    Form = "Linear",
                    TargetView = "主视",
                    Layer = 1,
                    Text = (station * 1000).ToString("0.###"),
                    AnchorStart = 0,
                    AnchorEnd = station,
                    Reason = "台阶面从基准端直接量（0 → " + MmText(station) + "），比链式更容易核对"
                });
            }

            // ② 槽/缺口：定位 + 宽度，两层错开
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind != "槽/腔（非回转）" && s.Kind != "切除/内腔") continue;

                double prev = NearestOuterBefore(outer, s.Start);
                if (s.Start - prev > 0.002 && !HasStation(p.Suggestions, s.Start))
                {
                    p.Suggestions.Add(new AnnotationSuggestion
                    {
                        What = "槽定位",
                        Form = "Linear",
                        TargetView = "主视",
                        Layer = 1,
                        Text = ((s.Start - prev) * 1000).ToString("0.###"),
                        AnchorStart = prev,
                        AnchorEnd = s.Start,
                        Reason = "槽的定位尺寸，从相邻台阶面起算，贴着图形"
                    });
                }

                if (s.Span > 0.002 && !HasStation(p.Suggestions, s.End))
                {
                    p.Suggestions.Add(new AnnotationSuggestion
                    {
                        What = "槽宽",
                        Form = "Linear",
                        TargetView = "主视",
                        Layer = 2,
                        Text = (s.Span * 1000).ToString("0.###"),
                        AnchorStart = s.Start,
                        AnchorEnd = s.End,
                        Reason = "槽宽，紧挨定位尺寸往外套一层"
                    });
                }
            }

            // ③ 螺纹长度
            foreach (PortraitSegment s in p.Segments)
            {
                if (string.IsNullOrEmpty(s.ThreadText)) continue;

                // 只有外螺纹在主视标“螺纹长度”。内螺纹孔的长度由孔 callout 的“深16”表达，
                // 再在主视拉一条 21.793 就是重复标注（上一版就是两条都出了）。
                if (s.Kind != "螺纹") continue;

                double len = s.ThreadLength > 1e-9 ? s.ThreadLength : s.Span;
                if (len <= 0.002) continue;

                double from = s.End - len;
                if (from < 0) from = 0;

                // 不能因“同位置已有台阶尺寸”就跳过：台阶 157.5 从基准端量，
                // 螺纹 15 从端面量，是两个语义，用户图纸里两个都有。
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "螺纹长度",
                    Form = "Linear",
                    TargetView = "主视",
                    Layer = 2,
                    Text = (len * 1000).ToString("0.###"),
                    AnchorStart = from,
                    AnchorEnd = s.End,
                    Reason = "螺纹只标长度，规格由螺纹 callout 说一次，避免重复"
                });
            }

            // 3) 外径（端视）
            double maxDia = 0;
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "主体段" && s.Diameter > maxDia) maxDia = s.Diameter;
            }
            if (maxDia > 1e-9)
            {
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "外径",
                    Form = "Diameter",
                    TargetView = hasEnd ? "端视" : "主视",
                    Layer = 0,
                    Text = "Ø" + (maxDia * 1000).ToString("0.###"),
                    Reason = "最大回转外径，端视图表达最清楚，主视只标一次避免重复"
                });
            }

            // 4) 内腔/内孔/内螺纹 → 剖视
            foreach (PortraitSegment s in p.Segments)
            {
                // 槽走线性尺寸（宽度+定位），不在这里当孔标。
                bool inner = s.Kind == "切除/内腔" || s.Kind == "孔" ||
                             (s.Kind == "螺纹孔" ) ||
                             (!string.IsNullOrEmpty(s.ThreadText) && s.Kind != "螺纹" &&
                              maxDia > 1e-9 && s.Diameter < maxDia * 0.7);
                if (!inner) continue;

                string text;
                if (!string.IsNullOrEmpty(s.ThreadText))
                {
                    text = s.ThreadText + (s.Depth > 1e-9 ? " 深" + (s.Depth * 1000).ToString("0.###") : "");
                }
                else if (s.Diameter > 1e-9)
                {
                    text = "Ø" + (s.Diameter * 1000).ToString("0.###") +
                           (s.Depth > 1e-9 ? " 深" + (s.Depth * 1000).ToString("0.###") : "");
                }
                else
                {
                    text = "内腔（尺寸未读全）";
                }

                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "内腔/孔",
                    Form = string.IsNullOrEmpty(s.ThreadText) ? "HoleCallout" : "ThreadCallout",
                    TargetView = hasSection ? "剖视" : "主视",
                    Layer = 0,
                    Text = text,
                    AnchorStart = s.Start,
                    AnchorEnd = s.End,
                    AnchorDiameter = s.Diameter,
                    Reason = "内部特征只有剖视能表达；一条 callout 说完规格、直径、深度"
                });
            }

            // 5) 倒角：按边长分组，同规格合并成 n-C；只有一处就不加数量前缀。
            //    支撑杆实测是 C1 与 C0.2 两种，不能混成一条。
            List<double> chamferSizes = new List<double>();
            List<int> chamferCounts = new List<int>();
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind != "倒角" || s.ChamferSize <= 1e-9) continue;

                int idx = -1;
                for (int i = 0; i < chamferSizes.Count; i++)
                {
                    if (Math.Abs(chamferSizes[i] - s.ChamferSize) < 1e-6) { idx = i; break; }
                }
                int inst = s.Instances > 0 ? s.Instances : 1;
                if (idx < 0) { chamferSizes.Add(s.ChamferSize); chamferCounts.Add(inst); }
                else chamferCounts[idx] = chamferCounts[idx] + inst;
            }
            for (int i = 0; i < chamferSizes.Count; i++)
            {
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "倒角",
                    Form = "ChamferCallout",
                    TargetView = "主视",
                    Layer = 0,
                    Text = (chamferCounts[i] > 1 ? chamferCounts[i] + "-" : "") +
                           "C" + (chamferSizes[i] * 1000).ToString("0.##"),
                    ChamferSize = chamferSizes[i],
                    Reason = "同规格倒角合并成一条，写 `n-C边长`，不再拆 45° 与边长两条"
                });
            }

            // 6) 外螺纹 callout
            foreach (PortraitSegment s in p.Segments)
            {
                if (string.IsNullOrEmpty(s.ThreadText)) continue;
                if (maxDia > 1e-9 && s.Diameter > 1e-9 && s.Diameter < maxDia * 0.7) continue;
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "外螺纹",
                    Form = "ThreadCallout",
                    TargetView = "主视",
                    Layer = 0,
                    Text = s.ThreadText + (s.ThreadLength > 1e-9
                        ? " 深" + (s.ThreadLength * 1000).ToString("0.###")
                        : (s.Depth > 1e-9 ? " 深" + (s.Depth * 1000).ToString("0.###") : "")),
                    AnchorDiameter = s.Diameter,
                    Reason = "外螺纹一条 callout 说完规格与长度，并画装饰螺纹线"
                });
            }
        }

        /// <summary>板/块类零件的标注建议：长、宽、厚 + 孔 callout + 倒角/圆角，不产生“外径”。</summary>
        private static void BuildPlateSuggestions(PartPortrait p, PartAuditResult result)
        {
            double[] dims = new double[] { p.SizeX, p.SizeY, p.SizeZ };
            string[] names = new string[] { "长", "宽", "厚" };

            // 三条外形按大小排：最长 = 长，次之 = 宽，最短 = 厚
            int ia = 0, ib = 1, ic = 2;
            if (dims[ia] < dims[ib]) { int t = ia; ia = ib; ib = t; }
            if (dims[ib] < dims[ic]) { int t = ib; ib = ic; ic = t; }
            if (dims[ia] < dims[ib]) { int t = ia; ia = ib; ib = t; }

            p.Suggestions.Add(new AnnotationSuggestion
            {
                What = "外形-长",
                Form = "Linear",
                TargetView = "主视",
                Layer = 2,
                Text = (dims[ia] * 1000).ToString("0.###"),
                Reason = "板件最长边，放最外层"
            });
            p.Suggestions.Add(new AnnotationSuggestion
            {
                What = "外形-宽",
                Form = "Linear",
                TargetView = "主视",
                Layer = 1,
                Text = (dims[ib] * 1000).ToString("0.###"),
                Reason = "板件次长边，紧挨长边放一层"
            });
            p.Suggestions.Add(new AnnotationSuggestion
            {
                What = "厚度",
                Form = "Linear",
                TargetView = "剖视",
                Layer = 1,
                Text = (dims[ic] * 1000).ToString("0.###"),
                Reason = "厚度在剖视/侧视表达，主视标不了"
            });

            // 孔/螺纹孔：一条 callout 说完规格与深度；同规格合并成 n-，符合“用最少标注说清”
            List<string> holeTexts = new List<string>();
            List<bool> holeThreaded = new List<bool>();
            List<int> holeCounts = new List<int>();
            List<double> holeDias = new List<double>();
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind == "槽/腔（非回转）") continue;

                bool isHole = s.Kind == "孔" || s.Kind == "切除/内腔" || !string.IsNullOrEmpty(s.ThreadText);
                if (!isHole) continue;

                string text;
                bool threaded = !string.IsNullOrEmpty(s.ThreadText);
                if (threaded)
                {
                    text = s.ThreadText + (s.Depth > 1e-9 ? " 深" + (s.Depth * 1000).ToString("0.###") : "");
                }
                else if (s.Diameter > 1e-9)
                {
                    text = "Ø" + (s.Diameter * 1000).ToString("0.###") +
                           (s.Depth > 1e-9 ? " 深" + (s.Depth * 1000).ToString("0.###") : "");
                }
                else continue;

                int idx = holeTexts.IndexOf(text);
                if (idx < 0) { holeTexts.Add(text); holeThreaded.Add(threaded); holeCounts.Add(1); holeDias.Add(s.Diameter); }
                else holeCounts[idx] = holeCounts[idx] + 1;
            }
            for (int i = 0; i < holeTexts.Count; i++)
            {
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "孔",
                    Form = holeThreaded[i] ? "ThreadCallout" : "HoleCallout",
                    TargetView = "主视",
                    Layer = 0,
                    Text = (holeCounts[i] > 1 ? holeCounts[i] + "-" : "") + holeTexts[i],
                    AnchorDiameter = holeDias.Count > i ? holeDias[i] : 0,
                    Reason = holeCounts[i] > 1
                        ? "同规格孔 " + holeCounts[i] + " 处合并成一条，位置另用坐标尺寸表达"
                        : "一处孔一条 callout，规格/直径/深度一次说完"
                });
            }

            // 倒角/圆角：按规格分组
            List<double> chamferSizes = new List<double>();
            List<int> chamferCounts = new List<int>();
            foreach (PortraitSegment s in p.Segments)
            {
                if (s.Kind != "倒角" || s.ChamferSize <= 1e-9) continue;
                int inst = s.Instances > 0 ? s.Instances : 1;
                int idx = -1;
                for (int i = 0; i < chamferSizes.Count; i++)
                {
                    if (Math.Abs(chamferSizes[i] - s.ChamferSize) < 1e-6) { idx = i; break; }
                }
                if (idx < 0) { chamferSizes.Add(s.ChamferSize); chamferCounts.Add(inst); }
                else chamferCounts[idx] = chamferCounts[idx] + inst;
            }
            for (int i = 0; i < chamferSizes.Count; i++)
            {
                p.Suggestions.Add(new AnnotationSuggestion
                {
                    What = "倒角",
                    Form = "ChamferCallout",
                    TargetView = "主视",
                    Layer = 0,
                    Text = (chamferCounts[i] > 1 ? chamferCounts[i] + "-" : "") +
                           "C" + (chamferSizes[i] * 1000).ToString("0.##"),
                    ChamferSize = chamferSizes[i],
                    Reason = "同规格倒角合并成一条"
                });
            }
        }

        private static int AxisIndexOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return 1;
            switch (name.ToUpperInvariant())
            {
                case "X": return 0;
                case "Z": return 2;
                default: return 1;
            }
        }

        private static string AxisName(int axis)
        {
            return axis == 0 ? "X" : (axis == 1 ? "Y" : "Z");
        }

        private static int LongestAxis(double x, double y, double z)
        {
            if (x >= y && x >= z) return 0;
            if (y >= z) return 1;
            return 2;
        }

        /// <summary>是否已经有以该位置为终点/起点的线性尺寸，避免重复标同一处。</summary>
        private static bool HasStation(List<AnnotationSuggestion> list, double v)
        {
            foreach (AnnotationSuggestion a in list)
            {
                if (a.Form != "Linear") continue;
                if (Math.Abs(a.AnchorEnd - v) < 0.0005 || Math.Abs(a.AnchorStart - v) < 0.0005) return true;
            }
            return false;
        }

        /// <summary>取不晚于 v 的最后一个台阶位置，作为槽的定位基准。</summary>
        private static double NearestOuterBefore(List<double> outer, double v)
        {
            double best = 0;
            foreach (double o in outer)
            {
                if (o <= v + 0.0005 && o > best) best = o;
            }
            return best;
        }

        private static void AddFace(List<double> faces, double v)
        {
            foreach (double f in faces)
            {
                if (Math.Abs(f - v) < 0.0005) return;
            }
            faces.Add(v);
        }

        private static void SortDoubles(List<double> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                double key = list[i];
                int j = i - 1;
                while (j >= 0 && list[j] > key)
                {
                    list[j + 1] = list[j];
                    j--;
                }
                list[j + 1] = key;
            }
        }

        private static string MmText(double meters)
        {
            return (meters * 1000.0).ToString("0.##");
        }

        /// <summary>把轴向坐标平移到以零件最小端为 0，基准候选才名副其实。</summary>
        private static void Normalize(List<PortraitSegment> segs)
        {
            double min = double.MaxValue;
            foreach (PortraitSegment s in segs)
            {
                if (s.Start < min) min = s.Start;
            }
            if (min == double.MaxValue || Math.Abs(min) < 1e-9) return;

            foreach (PortraitSegment s in segs)
            {
                s.Start -= min;
                s.End -= min;
            }
        }

        private static void SortByStart(List<PortraitSegment> segs)
        {
            for (int i = 1; i < segs.Count; i++)
            {
                PortraitSegment key = segs[i];
                int j = i - 1;
                while (j >= 0 && segs[j].Start > key.Start)
                {
                    segs[j + 1] = segs[j];
                    j--;
                }
                segs[j + 1] = key;
            }
        }

        private static double ParseMm(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            string cleaned = text.Replace("mm", "").Replace("°", "").Trim();

            // 倒角参数是 "C1" / "C0.2" 这种写法。不剥掉前缀 C，
            // 倒角边长会永远解析成 0（上一版画像里两条倒角都显示“需人工确认”就是这个原因）。
            if (cleaned.Length > 1 && (cleaned[0] == 'C' || cleaned[0] == 'c'))
            {
                cleaned = cleaned.Substring(1).Trim();
            }

            double v;
            if (double.TryParse(cleaned, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v))
            {
                return v;
            }
            return 0;
        }
    }
}