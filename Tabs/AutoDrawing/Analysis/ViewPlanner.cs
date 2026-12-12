using System;
using System.Collections.Generic;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 只读视图规划器：根据零件包围盒、特征轴线和特征类别，
    /// 给出候选视图、覆盖矩阵和推荐组合。它不创建工程图。
    /// </summary>
    internal static class ViewPlanner
    {
        public static AuditViewPlan Build(PartAuditResult result)
        {
            AuditViewPlan plan = new AuditViewPlan();

            if (result == null || result.Features.Count == 0)
            {
                plan.Notes.Add("没有特征，无法规划视图。");
                return plan;
            }

            int axisIndex = LargestAxisIndex(result);
            Vec3 mainAxis = UnitAxis(axisIndex);
            double longest = Size(result, axisIndex);
            double second = SecondSize(result, axisIndex);

            plan.AxisName = AxisName(axisIndex);
            plan.AxisLength = longest;
            plan.IsShaft = longest > 1e-9 &&
                            longest >= 1.8 * Math.Max(second, 1e-9);

            Vec3 mainDirection;
            Vec3 up;

            if (plan.IsShaft)
            {
                // 轴类：主视图看侧面，端视图沿轴线看。
                int mainViewAxis = axisIndex == 0 ? 1 : 0;
                int upAxis = 3 - axisIndex - mainViewAxis;
                mainDirection = UnitAxis(mainViewAxis);
                up = UnitAxis(upAxis);

                plan.Views.Add(CreateView(
                    "MAIN", "主视图（轴线水平）", "主视图", mainDirection, up,
                    "表达总长、台阶、外螺纹和倒角；轴线水平。"));

                plan.Views.Add(CreateView(
                    "END", "端视图（沿轴线）", "端视图", mainAxis, up,
                    "表达端面形状，以及孔/槽的角向位置。"));
            }
            else
            {
                // 板类/一般零件：先按主、俯、右三个正交方向规划。
                mainDirection = UnitAxis(2);
                up = UnitAxis(1);

                plan.Views.Add(CreateView(
                    "MAIN", "主视图", "主视图", mainDirection, up,
                    "表达主要轮廓。"));

                plan.Views.Add(CreateView(
                    "TOP", "俯视图", "俯视图", UnitAxis(1), UnitAxis(2),
                    "表达宽度方向特征。"));

                plan.Views.Add(CreateView(
                    "RIGHT", "右视图", "右视图", UnitAxis(0), UnitAxis(2),
                    "表达厚度方向特征。"));
            }

            AuditViewCandidate sectionA = FindCrossHoleSection(result, mainAxis, up);
            if (sectionA != null)
            {
                plan.Views.Add(sectionA);
            }

            AuditViewCandidate sectionB = FindCavitySection(result, mainAxis, up);
            if (sectionB != null && !SameSection(sectionA, sectionB))
            {
                plan.Views.Add(sectionB);
            }

            if (HasDetailFeature(result))
            {
                AuditViewCandidate detail = CreateView(
                    "DETAIL-A", "局部放大（螺纹/倒角）", "局部放大", mainDirection, up,
                    "表达螺纹规格、倒角尺寸和退刀/收尾。");
                detail.IsDetail = true;
                plan.Views.Add(detail);
            }

            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) continue;

                AuditFeatureViewRow row = new AuditFeatureViewRow();
                row.FeatureName = feature.Name;
                row.Kind = feature.Kind;

                foreach (AuditViewCandidate view in plan.Views)
                {
                    row.Cells.Add(Decide(feature, view, mainAxis, result));
                }

                plan.Rows.Add(row);
            }

            AddRecommended(plan, result);

            foreach (AuditFeatureViewRow row in plan.Rows)
            {
                bool covered = false;
                foreach (AuditViewCoverage cell in row.Cells)
                {
                    if (!plan.Recommended.Contains(cell.ViewKey)) continue;
                    if (cell.Coverage != ViewCoverage.NotCovered)
                    {
                        covered = true;
                    }
                }

                if (!covered)
                {
                    plan.Gaps.Add(row.FeatureName);
                }
            }

            AddNotes(plan, result);
            return plan;
        }

        /// <summary>把方向格式化成“+X / -Z / (0.00, 0.00, 1.00)”，用于报告。</summary>
        public static string DirectionText(double x, double y, double z)
        {
            if (Math.Abs(x - 1) < 1e-6 && Math.Abs(y) < 1e-6 && Math.Abs(z) < 1e-6) return "+X";
            if (Math.Abs(x + 1) < 1e-6 && Math.Abs(y) < 1e-6 && Math.Abs(z) < 1e-6) return "-X";
            if (Math.Abs(y - 1) < 1e-6 && Math.Abs(x) < 1e-6 && Math.Abs(z) < 1e-6) return "+Y";
            if (Math.Abs(y + 1) < 1e-6 && Math.Abs(x) < 1e-6 && Math.Abs(z) < 1e-6) return "-Y";
            if (Math.Abs(z - 1) < 1e-6 && Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6) return "+Z";
            if (Math.Abs(z + 1) < 1e-6 && Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6) return "-Z";

            return "(" + x.ToString("0.00") + ", " + y.ToString("0.00") + ", " +
                   z.ToString("0.00") + ")";
        }

        private static void AddRecommended(AuditViewPlan plan, PartAuditResult result)
        {
            plan.Recommended.Add("MAIN");

            if (plan.IsShaft)
            {
                plan.Recommended.Add("END");
            }
            else
            {
                plan.Recommended.Add("TOP");
                plan.Recommended.Add("RIGHT");
            }

            foreach (AuditViewCandidate view in plan.Views)
            {
                if (view.IsSection)
                {
                    plan.Recommended.Add(view.Key);
                }
            }

            if (HasDetailFeature(result))
            {
                plan.Recommended.Add("DETAIL-A");
            }
        }

        private static void AddNotes(AuditViewPlan plan, PartAuditResult result)
        {
            plan.Notes.Add("这是只读规划矩阵，不是最终工程图投影；真正可见性要在下一步临时工程图里校验。");
            plan.Notes.Add("主视图方向按轴线水平规划；落图时可以整体旋转 90°，不改变视图组合。");

            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Kind == AuditFeatureKind.CutHole &&
                    FeatureAxis(feature).Length() > 0)
                {
                    plan.Notes.Add(
                        "孔/螺纹「" + feature.Name +
                        "」：主视图用虚线，剖视表达深度；端视图表达角向位置。");
                }
                else if (feature.Kind == AuditFeatureKind.Cavity)
                {
                    plan.Notes.Add(
                        "槽/腔体「" + feature.Name +
                        "」：用剖视表达轮廓；如果主视图能直接看到轮廓，可省掉该剖视。");
                }
            }

            if (plan.Gaps.Count > 0)
            {
                plan.Notes.Add("以下特征在推荐视图里没有表达，需要补视图或补剖视：");
                foreach (string gap in plan.Gaps)
                {
                    plan.Notes.Add("· " + gap);
                }
            }
            else
            {
                plan.Notes.Add("推荐组合下没有发现完全未覆盖的特征。");
            }
        }

        private static AuditViewCoverage Decide(AuditedFeature feature,
                                                AuditViewCandidate view,
                                                Vec3 mainAxis,
                                                PartAuditResult result)
        {
            AuditViewCoverage cell = new AuditViewCoverage();
            cell.ViewKey = view.Key;

            if (view.IsDetail)
            {
                if (feature.Kind == AuditFeatureKind.Thread ||
                    feature.Kind == AuditFeatureKind.Chamfer)
                {
                    cell.Coverage = ViewCoverage.Callout;
                    cell.Reason = "用局部放大/引出表达螺纹或倒角。";
                }
                else
                {
                    cell.Coverage = ViewCoverage.NotCovered;
                }
                return cell;
            }

            if (view.IsSection)
            {
                if (string.Equals(view.TargetFeature, feature.Name, StringComparison.Ordinal))
                {
                    cell.Coverage = ViewCoverage.Section;
                    cell.Reason = "剖切面直接穿过该特征。";
                }
                else if (SectionIntersects(feature, view))
                {
                    cell.Coverage = ViewCoverage.Section;
                    cell.Reason = "剖切面穿过该特征范围。";
                }
                else
                {
                    cell.Coverage = ViewCoverage.NotCovered;
                }
                return cell;
            }

            Vec3 axis = FeatureAxis(feature);
            bool axisParallel = !axis.IsZero() && Math.Abs(axis.Dot(mainAxis)) > 0.5;
            bool axisPerpendicular = !axis.IsZero() && Math.Abs(axis.Dot(mainAxis)) < 0.3;

            if (view.Key == "MAIN" || view.Key == "TOP" || view.Key == "RIGHT")
            {
                switch (feature.Kind)
                {
                    case AuditFeatureKind.CutHole:
                        cell.Coverage = ViewCoverage.Hidden;
                        cell.Reason = "孔在侧向视图里通常为虚线，深度交给剖视。";
                        break;

                    case AuditFeatureKind.Thread:
                        cell.Coverage = axisPerpendicular
                            ? ViewCoverage.Hidden
                            : ViewCoverage.Visible;
                        cell.Reason = axisPerpendicular
                            ? "横向螺纹孔在侧视图里为虚线。"
                            : "外螺纹/轴向螺纹可见，用规格标注。";
                        break;

                    case AuditFeatureKind.Cavity:
                        cell.Coverage = ViewCoverage.Visible;
                        cell.Reason = "槽/腔体轮廓通常可见。";
                        break;

                    case AuditFeatureKind.Chamfer:
                        cell.Coverage = ViewCoverage.Visible;
                        cell.Reason = "倒角轮廓可见。";
                        break;

                    default:
                        cell.Coverage = ViewCoverage.Visible;
                        cell.Reason = "特征轮廓可见。";
                        break;
                }

                return cell;
            }

            if (view.Key == "END")
            {
                switch (feature.Kind)
                {
                    case AuditFeatureKind.CutHole:
                        cell.Coverage = axisParallel
                            ? ViewCoverage.Visible
                            : ViewCoverage.Hidden;
                        cell.Reason = axisParallel
                            ? "沿轴线看，孔为圆。"
                            : "横向孔在端视图里为虚线。";
                        break;

                    case AuditFeatureKind.Thread:
                        cell.Coverage = axisParallel
                            ? ViewCoverage.Visible
                            : ViewCoverage.Hidden;
                        cell.Reason = axisParallel
                            ? "沿轴线看，螺纹为圆。"
                            : "横向螺纹在端视图里为虚线。";
                        break;

                    case AuditFeatureKind.Cavity:
                        cell.Coverage = ViewCoverage.Hidden;
                        cell.Reason = "槽/腔体在端视图里通常为虚线。";
                        break;

                    case AuditFeatureKind.Chamfer:
                    case AuditFeatureKind.Extrude:
                    case AuditFeatureKind.Revolve:
                        cell.Coverage = ViewCoverage.Visible;
                        cell.Reason = "端面/外轮廓可见。";
                        break;

                    default:
                        cell.Coverage = ViewCoverage.Visible;
                        cell.Reason = "端面可见。";
                        break;
                }

                return cell;
            }

            cell.Coverage = ViewCoverage.NotCovered;
            return cell;
        }

        private static AuditViewCandidate FindCrossHoleSection(PartAuditResult result,
                                                               Vec3 mainAxis,
                                                               Vec3 up)
        {
            AuditedFeature target = null;
            Vec3 targetAxis = Vec3.Zero;
            double bestRadius = -1;

            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) continue;
                if (feature.Kind != AuditFeatureKind.CutHole &&
                    feature.Kind != AuditFeatureKind.Thread)
                {
                    continue;
                }

                Vec3 axis = FeatureAxis(feature);
                if (axis.IsZero()) continue;

                // 只把“横穿主轴”的孔/螺纹作为 A-A 剖视目标；轴向孔留给端视图。
                if (Math.Abs(axis.Dot(mainAxis)) > 0.5) continue;

                double radius = MaxCylinderRadius(feature);
                if (radius > bestRadius)
                {
                    bestRadius = radius;
                    target = feature;
                    targetAxis = axis;
                }
            }

            if (target == null) return null;

            Vec3 normal = mainAxis.Cross(targetAxis).Normalized();
            if (normal.IsZero())
            {
                normal = ThirdAxis(mainAxis);
            }

            Vec3 point = FeatureCenter(target);
            AuditViewCandidate view = CreateView(
                "SEC-A",
                "剖视 A-A（过" + target.Name + "）",
                "剖视图",
                normal,
                up,
                "表达孔/螺纹深度和与外形面的相贯位置。");

            view.IsSection = true;
            view.TargetFeature = target.Name;
            view.NormalX = normal.X;
            view.NormalY = normal.Y;
            view.NormalZ = normal.Z;
            view.PointX = point.X;
            view.PointY = point.Y;
            view.PointZ = point.Z;
            return view;
        }

        private static AuditViewCandidate FindCavitySection(PartAuditResult result,
                                                            Vec3 mainAxis,
                                                            Vec3 up)
        {
            AuditedFeature target = null;

            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) continue;
                if (feature.Kind != AuditFeatureKind.Cavity) continue;
                if (feature.Box == null || feature.Box.Length < 6) continue;
                target = feature;
                break;
            }

            if (target == null) return null;

            Vec3 normal = SmallestBoxAxis(target.Box);
            if (normal.IsZero())
            {
                normal = ThirdAxis(mainAxis);
            }

            Vec3 point = FeatureCenter(target);
            AuditViewCandidate view = CreateView(
                "SEC-B",
                "剖视 B-B（过" + target.Name + "）",
                "剖视图",
                normal,
                up,
                "表达槽/腔体的宽度、深度和底部形状。");

            view.IsSection = true;
            view.TargetFeature = target.Name;
            view.NormalX = normal.X;
            view.NormalY = normal.Y;
            view.NormalZ = normal.Z;
            view.PointX = point.X;
            view.PointY = point.Y;
            view.PointZ = point.Z;
            return view;
        }

        private static bool SameSection(AuditViewCandidate a, AuditViewCandidate b)
        {
            if (a == null || b == null) return false;

            Vec3 normalA = new Vec3(a.NormalX, a.NormalY, a.NormalZ);
            Vec3 normalB = new Vec3(b.NormalX, b.NormalY, b.NormalZ);
            if (Math.Abs(normalA.Normalized().Dot(normalB.Normalized())) < 0.99)
            {
                return false;
            }

            Vec3 pointA = new Vec3(a.PointX, a.PointY, a.PointZ);
            Vec3 pointB = new Vec3(b.PointX, b.PointY, b.PointZ);
            return (pointA - pointB).Length() < 1e-3;
        }

        private static bool SectionIntersects(AuditedFeature feature, AuditViewCandidate view)
        {
            if (feature.Box == null || feature.Box.Length < 6) return false;

            Vec3 normal = new Vec3(view.NormalX, view.NormalY, view.NormalZ).Normalized();
            if (normal.IsZero()) return false;

            Vec3 center = FeatureCenter(feature);
            Vec3 point = new Vec3(view.PointX, view.PointY, view.PointZ);
            double halfExtent = BoxHalfExtentAlong(feature.Box, normal);
            double distance = Math.Abs((center - point).Dot(normal));

            return distance <= halfExtent + 0.001;
        }

        private static bool HasDetailFeature(PartAuditResult result)
        {
            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) continue;
                if (feature.Kind == AuditFeatureKind.Thread ||
                    feature.Kind == AuditFeatureKind.Chamfer)
                {
                    return true;
                }
            }

            return false;
        }

        private static double MaxCylinderRadius(AuditedFeature feature)
        {
            double max = 0;
            foreach (AuditAxis axis in feature.CylinderAxes)
            {
                if (axis.Radius > max) max = axis.Radius;
            }
            return max;
        }

        private static Vec3 FeatureAxis(AuditedFeature feature)
        {
            foreach (AuditAxis axis in feature.CylinderAxes)
            {
                Vec3 direction = new Vec3(axis.DirectionX, axis.DirectionY, axis.DirectionZ);
                if (!direction.IsZero())
                {
                    return direction.Normalized();
                }
            }

            if (feature.Box != null && feature.Box.Length >= 6)
            {
                Vec3 size = BoxSize(feature.Box);
                if (size.X >= size.Y && size.X >= size.Z) return UnitAxis(0);
                if (size.Y >= size.X && size.Y >= size.Z) return UnitAxis(1);
                return UnitAxis(2);
            }

            return Vec3.Zero;
        }

        private static Vec3 FeatureCenter(AuditedFeature feature)
        {
            if (feature.Box != null && feature.Box.Length >= 6)
            {
                return BoxCenter(feature.Box);
            }

            return Vec3.Zero;
        }

        private static Vec3 SmallestBoxAxis(double[] box)
        {
            Vec3 size = BoxSize(box);
            if (size.X <= size.Y && size.X <= size.Z) return UnitAxis(0);
            if (size.Y <= size.X && size.Y <= size.Z) return UnitAxis(1);
            return UnitAxis(2);
        }

        private static double BoxHalfExtentAlong(double[] box, Vec3 normal)
        {
            Vec3 size = BoxSize(box);
            return 0.5 * (Math.Abs(normal.X) * size.X +
                          Math.Abs(normal.Y) * size.Y +
                          Math.Abs(normal.Z) * size.Z);
        }

        private static Vec3 BoxCenter(double[] box)
        {
            return new Vec3(
                (box[0] + box[3]) / 2.0,
                (box[1] + box[4]) / 2.0,
                (box[2] + box[5]) / 2.0);
        }

        private static Vec3 BoxSize(double[] box)
        {
            return new Vec3(
                Math.Abs(box[3] - box[0]),
                Math.Abs(box[4] - box[1]),
                Math.Abs(box[5] - box[2]));
        }

        private static int LargestAxisIndex(PartAuditResult result)
        {
            if (result.SizeX >= result.SizeY && result.SizeX >= result.SizeZ) return 0;
            if (result.SizeY >= result.SizeX && result.SizeY >= result.SizeZ) return 1;
            return 2;
        }

        private static double Size(PartAuditResult result, int axisIndex)
        {
            if (axisIndex == 0) return result.SizeX;
            if (axisIndex == 1) return result.SizeY;
            return result.SizeZ;
        }

        private static double SecondSize(PartAuditResult result, int axisIndex)
        {
            if (axisIndex == 0) return Math.Max(result.SizeY, result.SizeZ);
            if (axisIndex == 1) return Math.Max(result.SizeX, result.SizeZ);
            return Math.Max(result.SizeX, result.SizeY);
        }

        private static string AxisName(int axisIndex)
        {
            if (axisIndex == 0) return "X";
            if (axisIndex == 1) return "Y";
            return "Z";
        }

        private static Vec3 ThirdAxis(Vec3 mainAxis)
        {
            Vec3 best = UnitAxis(0);
            double bestDot = Math.Abs(best.Dot(mainAxis));

            for (int i = 1; i < 3; i++)
            {
                Vec3 candidate = UnitAxis(i);
                double dot = Math.Abs(candidate.Dot(mainAxis));
                if (dot < bestDot)
                {
                    bestDot = dot;
                    best = candidate;
                }
            }

            return best;
        }

        private static Vec3 UnitAxis(int axisIndex)
        {
            if (axisIndex == 0) return new Vec3(1, 0, 0);
            if (axisIndex == 1) return new Vec3(0, 1, 0);
            return new Vec3(0, 0, 1);
        }

        private static AuditViewCandidate CreateView(string key, string name, string kind,
                                                     Vec3 direction, Vec3 up, string purpose)
        {
            AuditViewCandidate view = new AuditViewCandidate();
            view.Key = key;
            view.Name = name;
            view.Kind = kind;
            view.DirX = direction.X;
            view.DirY = direction.Y;
            view.DirZ = direction.Z;
            view.UpX = up.X;
            view.UpY = up.Y;
            view.UpZ = up.Z;
            view.Purpose = purpose;
            return view;
        }

        private struct Vec3
        {
            public double X;
            public double Y;
            public double Z;

            public Vec3(double x, double y, double z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public static Vec3 Zero
            {
                get { return new Vec3(0, 0, 0); }
            }

            public double Dot(Vec3 other)
            {
                return X * other.X + Y * other.Y + Z * other.Z;
            }

            public Vec3 Cross(Vec3 other)
            {
                return new Vec3(
                    Y * other.Z - Z * other.Y,
                    Z * other.X - X * other.Z,
                    X * other.Y - Y * other.X);
            }

            public double Length()
            {
                return Math.Sqrt(X * X + Y * Y + Z * Z);
            }

            public Vec3 Normalized()
            {
                double length = Length();
                if (length < 1e-9) return Zero;
                return new Vec3(X / length, Y / length, Z / length);
            }

            public bool IsZero()
            {
                return Length() < 1e-9;
            }

            public static Vec3 operator -(Vec3 a, Vec3 b)
            {
                return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            }
        }
    }
}
