using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 只读零件扫描器：读取实体、特征树、特征定义参数，生成“特征参数台账”。
    ///
    /// 本阶段只做三件事：
    /// 1. 预检：是不是零件、有没有实体、模型有没有错误；
    /// 2. 遍历特征树：识别拉伸、旋转、切除、孔、圆角、倒角、阵列等；
    /// 3. 把每个可读参数记进台账，并给出“尺寸/注释/派生/待确认”的建议。
    ///
    /// 不创建工程图、不保存、不修改模型。
    /// </summary>
    public static class PartAuditor
    {
        /// <summary>扫描器版本标记：报告里会显示，用来确认 SolidWorks 加载的是哪一版 DLL。</summary>
        public const string ScannerVersion = "P0-B 2026-12-09 r6";

        private const int MaxFeatureCount = 20000;

        /// <summary>从插件宿主入口扫描当前活动零件。</summary>
        public static PartAuditResult Audit(IToolboxHost host)
        {
            if (host == null || host.SwApp == null)
            {
                throw new AuditException(
                    "AD-AUD-001", "读取 SolidWorks", "未连接到 SolidWorks。", null);
            }

            IModelDoc2 doc;
            try
            {
                doc = host.SwApp.ActiveDoc as IModelDoc2;
            }
            catch (COMException ex)
            {
                throw new AuditException(
                    "AD-AUD-002", "读取活动文档", "读取当前文档时 SolidWorks COM 调用失败。", ex);
            }

            return Audit(host.SwApp, doc);
        }

        /// <summary>核心入口。所有 SolidWorks COM 异常都会转成 AuditException。</summary>
        public static PartAuditResult Audit(ISldWorks app, IModelDoc2 doc)
        {
            try
            {
                if (app == null)
                {
                    throw new AuditException(
                        "AD-AUD-001", "读取 SolidWorks", "SolidWorks 应用对象为空。", null);
                }

                if (doc == null)
                {
                    throw new AuditException(
                        "AD-AUD-003", "读取活动文档",
                        "当前没有打开的文档。请先打开一个 .SLDPRT 零件。", null);
                }

                IPartDoc part = doc as IPartDoc;
                if (part == null)
                {
                    throw new AuditException(
                        "AD-AUD-006", "检查文档类型",
                        "当前文档不是零件，本模块只扫描 .SLDPRT。", null);
                }

                return Scan(app, part, doc);
            }
            catch (AuditException)
            {
                throw;
            }
            catch (COMException ex)
            {
                throw new AuditException(
                    "AD-AUD-098", "SolidWorks COM 调用",
                    "SolidWorks API 调用失败，HResult=0x" + ex.HResult.ToString("X8"), ex);
            }
            catch (Exception ex)
            {
                throw new AuditException(
                    "AD-AUD-099", "零件扫描",
                    "扫描过程中发生未预期错误：" + ex.Message, ex);
            }
        }

        private static PartAuditResult Scan(ISldWorks app, IPartDoc part, IModelDoc2 doc)
        {
            PartAuditResult result = new PartAuditResult();
            result.ScannerVersion = ScannerVersion;
            result.DocumentTitle = SafeTitle(doc);
            result.ModelPath = SafePath(doc);
            result.SolidWorksRevision = SafeRevision(app);
            result.ConfigurationCount = CountArray(SafeConfigurationNames(doc));

            if (string.IsNullOrEmpty(result.ModelPath))
            {
                result.Warnings.Add(
                    "当前零件尚未保存到磁盘。只读扫描可以继续；后续生成工程图前必须先保存。");
            }

            if (result.ConfigurationCount > 1)
            {
                result.Warnings.Add(
                    "零件有 " + result.ConfigurationCount +
                    " 个配置，本次只扫描当前活动配置；出图前需确认使用哪个配置。");
            }

            int wrongCount = SafeWrongCount(doc);
            if (wrongCount > 0)
            {
                result.Warnings.Add(
                    "模型有 " + wrongCount + " 个错误或警告，特征和参数读取可能不完整。");
            }

            ScanBodies(part, result);
            ScanFeatures(doc, result);

            try
            {
                result.ViewPlan = ViewPlanner.Build(result);

                // 读设计树特征后先“看懂零件”：类型、轴向结构、语义角色、标注建议。
                result.Portrait = PartSemantics.Build(result);
            }
            catch (Exception ex)
            {
                result.Warnings.Add("视图规划失败：" + ex.Message);
            }

            if (result.Features.Count == 0)
            {
                result.Warnings.Add("没有识别到可记录的加工特征；请检查模型是否为纯曲面/导入网格/空零件。");
            }

            return result;
        }

        private static void ScanBodies(IPartDoc part, PartAuditResult result)
        {
            object[] bodies;
            try
            {
                bodies = ToObjectArray(part.GetBodies2((int)swBodyType_e.swSolidBody, false));
            }
            catch (COMException ex)
            {
                throw new AuditException(
                    "AD-AUD-004", "读取实体", "读取零件实体失败。", ex);
            }

            if (bodies == null || bodies.Length == 0)
            {
                throw new AuditException(
                    "AD-AUD-005", "读取实体",
                    "零件中没有有效的实体，无法扫描特征和参数。", null);
            }

            result.BodyCount = bodies.Length;

            bool hasBox = false;
            double minX = 0, minY = 0, minZ = 0;
            double maxX = 0, maxY = 0, maxZ = 0;

            foreach (object obj in bodies)
            {
                IBody2 body = obj as IBody2;
                if (body == null) continue;

                try
                {
                    object[] faces = ToObjectArray(body.GetFaces());
                    if (faces != null) result.FaceCount += faces.Length;
                }
                catch (COMException)
                {
                    result.Warnings.Add("读取实体表面失败，表面总数可能不完整。");
                }

                try
                {
                    double[] box = ToDoubleArray(body.GetBodyBox());
                    if (box != null && box.Length >= 6)
                    {
                        if (!hasBox)
                        {
                            minX = box[0]; minY = box[1]; minZ = box[2];
                            maxX = box[3]; maxY = box[4]; maxZ = box[5];
                            hasBox = true;
                        }
                        else
                        {
                            minX = Math.Min(minX, box[0]);
                            minY = Math.Min(minY, box[1]);
                            minZ = Math.Min(minZ, box[2]);
                            maxX = Math.Max(maxX, box[3]);
                            maxY = Math.Max(maxY, box[4]);
                            maxZ = Math.Max(maxZ, box[5]);
                        }
                    }
                }
                catch (COMException)
                {
                    result.Warnings.Add("读取实体包围盒失败，外形尺寸可能不完整。");
                }
            }

            if (hasBox)
            {
                result.SizeX = Math.Max(0, maxX - minX);
                result.SizeY = Math.Max(0, maxY - minY);
                result.SizeZ = Math.Max(0, maxZ - minZ);
            }
            else
            {
                result.Warnings.Add("没有取得有效包围盒，无法报告零件外形尺寸。");
            }
        }

        private static void ScanFeatures(IModelDoc2 doc, PartAuditResult result)
        {
            IFeature feature;
            try
            {
                feature = doc.FirstFeature() as IFeature;
            }
            catch (COMException ex)
            {
                throw new AuditException(
                    "AD-AUD-010", "遍历特征树", "读取 FeatureManager 第一个特征失败。", ex);
            }

            int guard = 0;
            while (feature != null)
            {
                guard++;
                if (guard > MaxFeatureCount)
                {
                    throw new AuditException(
                        "AD-AUD-011", "遍历特征树",
                        "特征数量超过安全上限 " + MaxFeatureCount + "，疑似特征树异常。", null);
                }

                string name = SafeName(feature);
                AuditedFeature audited = null;

                try
                {
                    audited = ReadFeature(feature);
                }
                catch (COMException ex)
                {
                    result.Warnings.Add(
                        "特征「" + name + "」读取时 SolidWorks COM 异常：" + ex.Message);
                }
                catch (Exception ex)
                {
                    result.Warnings.Add(
                        "特征「" + name + "」读取失败：" + ex.Message);
                }

                if (audited != null)
                {
                    result.Features.Add(audited);
                }
                else
                {
                    result.SkippedFeatureCount++;
                }

                try
                {
                    feature = feature.GetNextFeature() as IFeature;
                }
                catch (COMException ex)
                {
                    throw new AuditException(
                        "AD-AUD-012", "遍历特征树",
                        "读取下一个特征时 SolidWorks COM 调用失败。", ex);
                }
            }
        }

        private static AuditedFeature ReadFeature(IFeature feature)
        {
            string typeName = SafeTypeName(feature);
            if (IsNonManufacturing(typeName)) return null;

            AuditedFeature audited = new AuditedFeature();
            audited.Name = SafeName(feature);
            audited.TypeName = typeName;
            audited.Suppressed = ReadSuppressed(feature);
            audited.IsBaseFeature = SafeIsBase(feature);

            bool isWarning = false;
            try
            {
                audited.ErrorCode = feature.GetErrorCode2(out isWarning);
            }
            catch (COMException)
            {
                audited.ErrorCode = 0;
                isWarning = false;
            }

            if (audited.ErrorCode != 0 && !isWarning)
            {
                audited.Warnings.Add(
                    "特征存在错误码 " + audited.ErrorCode + "，参数可能不完整，需人工确认。");
            }

            object definition = null;
            try
            {
                definition = feature.GetDefinition();
            }
            catch (COMException ex)
            {
                audited.Warnings.Add("读取特征定义失败：" + ex.Message);
            }

            IExtrudeFeatureData2 extrudeData = definition as IExtrudeFeatureData2;
            IRevolveFeatureData2 revolveData = definition as IRevolveFeatureData2;
            IWizardHoleFeatureData2 holeData = definition as IWizardHoleFeatureData2;
            ISimpleFilletFeatureData2 filletData = definition as ISimpleFilletFeatureData2;
            IChamferFeatureData2 chamferData = definition as IChamferFeatureData2;
            ILinearPatternFeatureData linearPatternData = definition as ILinearPatternFeatureData;
            ICircularPatternFeatureData circularPatternData = definition as ICircularPatternFeatureData;
            IThreadFeatureData threadData = definition as IThreadFeatureData;
            ICosmeticThreadFeatureData cosmeticThreadData = definition as ICosmeticThreadFeatureData;

            ReadFaces(feature, audited);
            ReadFeatureBox(feature, audited);

            string upper = typeName.ToUpperInvariant();
            bool isHole = upper.Contains("HOLE") || holeData != null;
            bool isExtrude = upper.Contains("EXTRUS") || extrudeData != null;
            bool isRevolve = upper.Contains("REVOLV") || revolveData != null;
            bool isCut = upper.Contains("CUT") && !upper.Contains("CUTLIST");
            bool isPattern = upper.Contains("PATTERN") || linearPatternData != null ||
                             circularPatternData != null;
            bool isFillet = upper.Contains("FILLET");
            bool isChamfer = upper.Contains("CHAMFER");
            bool isSheetMetal = upper.Contains("SHEETMETAL") ||
                                upper.Contains("BASEFLANGE") ||
                                upper.Contains("EDGEFLANGE") ||
                                upper.Contains("MITERFLANGE");
            bool isBend = upper.Contains("BEND") || upper.Contains("CROSSBREAK");
            bool isThread = upper.Contains("THREAD") || threadData != null ||
                            cosmeticThreadData != null;

            if (isThread)
            {
                audited.Kind = AuditFeatureKind.Thread;
            }
            else if (isPattern)
            {
                audited.Kind = AuditFeatureKind.Pattern;
            }
            else if (isFillet)
            {
                audited.Kind = AuditFeatureKind.Fillet;
            }
            else if (isChamfer)
            {
                audited.Kind = AuditFeatureKind.Chamfer;
            }
            else if (isBend)
            {
                audited.Kind = AuditFeatureKind.SheetMetalBend;
            }
            else if (isSheetMetal)
            {
                audited.Kind = AuditFeatureKind.SheetMetal;
            }
            else
            {
                if (extrudeData != null)
                {
                    try
                    {
                        bool boss = extrudeData.IsBossFeature();
                        // IsBossFeature=false 表示切除；但基础拉伸在部分版本也可能返回 false，
                        // 所以必须结合 IsBase2 排除“基础实体拉伸”。
                        if (!boss && !audited.IsBaseFeature) isCut = true;
                    }
                    catch (COMException ex)
                    {
                        audited.Warnings.Add("无法判断拉伸是凸台还是切除：" + ex.Message);
                    }
                }

                if (revolveData != null)
                {
                    try
                    {
                        bool boss = revolveData.IsBossFeature();
                        if (!boss) isCut = true;
                    }
                    catch (COMException ex)
                    {
                        audited.Warnings.Add("无法判断旋转是凸台还是切除：" + ex.Message);
                    }
                }

                if (isHole || (isCut && audited.CylindricalFaceCount > 0))
                {
                    audited.Kind = AuditFeatureKind.CutHole;
                }
                else if (isCut && audited.FaceCount >= 3)
                {
                    audited.Kind = AuditFeatureKind.Cavity;
                }
                else if (isCut)
                {
                    audited.Kind = AuditFeatureKind.Cut;
                }
                else if (isRevolve)
                {
                    audited.Kind = AuditFeatureKind.Revolve;
                }
                else if (isExtrude)
                {
                    audited.Kind = AuditFeatureKind.Extrude;
                }
                else
                {
                    audited.Kind = AuditFeatureKind.Other;
                }
            }

            if (isThread)
            {
                if (threadData != null)
                {
                    ExtractThreadParameters(audited, threadData);
                }
                else if (cosmeticThreadData != null)
                {
                    ExtractCosmeticThreadParameters(audited, cosmeticThreadData);
                }
            }

            if (isHole)
            {
                ExtractHoleParameters(audited, holeData);
            }

            if (extrudeData != null)
            {
                ExtractExtrudeParameters(audited, extrudeData);
            }

            if (revolveData != null)
            {
                ExtractRevolveParameters(audited, revolveData);
            }

            if (isPattern)
            {
                ExtractPatternParameters(audited, linearPatternData, circularPatternData);
            }

            if (isFillet)
            {
                ExtractFilletParameters(audited, filletData);
            }

            if (isChamfer)
            {
                ExtractChamferParameters(audited, chamferData);
            }

            if (audited.Kind == AuditFeatureKind.CutHole ||
                audited.Kind == AuditFeatureKind.Extrude ||
                audited.Kind == AuditFeatureKind.Revolve)
            {
                AddCylinderDiameterParameters(audited);
            }

            if (audited.Kind == AuditFeatureKind.Cut ||
                audited.Kind == AuditFeatureKind.Cavity ||
                audited.Kind == AuditFeatureKind.Extrude ||
                audited.Kind == AuditFeatureKind.Revolve)
            {
                ReadProfile(feature, audited);
            }

            // 轮廓尺寸来自父草图包围盒；读不到时才继续留在待确认清单里。
            if (audited.Kind == AuditFeatureKind.Cut ||
                audited.Kind == AuditFeatureKind.Cavity)
            {
                AddProfileParameters(audited, "轮廓");
            }
            else if (audited.Kind == AuditFeatureKind.Extrude &&
                     audited.CylinderRadii.Count == 0)
            {
                AddProfileParameters(audited, "轮廓");
            }
            else if (audited.Kind == AuditFeatureKind.Revolve)
            {
                AddProfileParameters(audited, "旋转截面");
            }

            if (isSheetMetal || isBend)
            {
                AddParameter(
                    audited, "钣金/折弯参数", "需人工确认", "", LedgerAction.Unknown,
                    "首版只扫描实体零件，不自动出钣金展开图。");
            }

            if (audited.Parameters.Count == 0)
            {
                AddParameter(
                    audited, "特征参数", "未提取", "", LedgerAction.Unknown,
                    "当前版本未提取该特征的参数，需人工确认尺寸方案。");
            }

            return audited;
        }

        private static void ReadFaces(IFeature feature, AuditedFeature audited)
        {
            try
            {
                object[] faces = ToObjectArray(feature.GetFaces());
                if (faces == null) return;

                audited.FaceCount = faces.Length;

                foreach (object obj in faces)
                {
                    IFace2 face = obj as IFace2;
                    if (face == null) continue;

                    try
                    {
                        ISurface surface = face.GetSurface() as ISurface;
                        if (surface != null && surface.IsCylinder())
                        {
                            audited.CylindricalFaceCount++;

                            try
                            {
                                double[] cylinderParams = ToDoubleArray(surface.CylinderParams);
                                if (cylinderParams != null && cylinderParams.Length >= 7)
                                {
                                    double radius = Math.Abs(cylinderParams[6]);
                                    AddUniqueRadius(audited.CylinderRadii, radius);

                                    if (radius > 1e-9)
                                    {
                                        AuditAxis axis = new AuditAxis();
                                        axis.OriginX = cylinderParams[0];
                                        axis.OriginY = cylinderParams[1];
                                        axis.OriginZ = cylinderParams[2];
                                        axis.DirectionX = cylinderParams[3];
                                        axis.DirectionY = cylinderParams[4];
                                        axis.DirectionZ = cylinderParams[5];
                                        axis.Radius = radius;
                                        audited.CylinderAxes.Add(axis);
                                    }
                                }
                            }
                            catch (COMException)
                            {
                                // 单个面的圆柱参数读不出来时跳过。
                            }
                        }
                    }
                    catch (COMException)
                    {
                        // 单个面的类型读不出来时跳过，不影响整个特征的台账。
                    }
                }
            }
            catch (COMException ex)
            {
                audited.Warnings.Add("读取特征表面失败：" + ex.Message);
            }
        }

        private static void ReadFeatureBox(IFeature feature, AuditedFeature audited)
        {
            try
            {
                object boxObject = null;
                if (feature.GetBox(ref boxObject))
                {
                    double[] box = ToDoubleArray(boxObject);
                    if (box != null && box.Length >= 6)
                    {
                        audited.Box = box;
                    }
                }
            }
            catch (COMException ex)
            {
                audited.Warnings.Add("读取特征包围盒失败：" + ex.Message);
            }
        }

        private static ISketch FindParentSketch(IFeature feature)
        {
            try
            {
                object[] parents = ToObjectArray(feature.GetParents());
                if (parents == null) return null;

                foreach (object obj in parents)
                {
                    IFeature parent = obj as IFeature;
                    if (parent == null) continue;

                    try
                    {
                        ISketch sketch = parent.GetSpecificFeature2() as ISketch;
                        if (sketch != null) return sketch;
                    }
                    catch (COMException)
                    {
                        // 某个父特征不是草图时继续找。
                    }
                }
            }
            catch (COMException)
            {
                // 父特征读不到时由调用方记“未找到父草图”。
            }

            return null;
        }

        private static void ReadProfile(IFeature feature, AuditedFeature audited)
        {
            AuditProfile profile = new AuditProfile();
            audited.Profile = profile;

            ISketch sketch = FindParentSketch(feature);
            if (sketch == null)
            {
                profile.Note = "未找到父草图（可能使用面/轮廓选择），需人工确认。";
                return;
            }

            object[] segments;
            try
            {
                segments = ToObjectArray(sketch.GetSketchSegments());
            }
            catch (COMException ex)
            {
                profile.Note = "读取父草图线段失败：" + ex.Message;
                return;
            }

            if (segments == null || segments.Length == 0)
            {
                profile.Note = "父草图没有线段。";
                return;
            }

            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;
            bool any = false;

            foreach (object obj in segments)
            {
                ISketchSegment segment = obj as ISketchSegment;
                if (segment == null) continue;

                bool construction = false;
                try
                {
                    construction = segment.ConstructionGeometry;
                }
                catch (COMException)
                {
                }

                if (construction) continue;

                profile.SegmentCount++;

                int segmentType = -1;
                try
                {
                    segmentType = segment.GetType();
                }
                catch (COMException)
                {
                }

                switch ((swSketchSegments_e)segmentType)
                {
                    case swSketchSegments_e.swSketchLINE:
                        profile.LineCount++;
                        ISketchLine line = segment as ISketchLine;
                        if (line != null)
                        {
                            IncludePoint(line.IGetStartPoint2(), ref minX, ref minY, ref maxX, ref maxY, ref any);
                            IncludePoint(line.IGetEndPoint2(), ref minX, ref minY, ref maxX, ref maxY, ref any);
                        }
                        break;

                    case swSketchSegments_e.swSketchARC:
                        profile.ArcCount++;
                        ISketchArc arc = segment as ISketchArc;
                        if (arc != null)
                        {
                            ISketchPoint center = arc.IGetCenterPoint2();
                            IncludePoint(center, ref minX, ref minY, ref maxX, ref maxY, ref any);
                            IncludePoint(arc.IGetStartPoint2(), ref minX, ref minY, ref maxX, ref maxY, ref any);
                            IncludePoint(arc.IGetEndPoint2(), ref minX, ref minY, ref maxX, ref maxY, ref any);

                            double radius = 0;
                            try
                            {
                                radius = arc.GetRadius();
                            }
                            catch (COMException)
                            {
                            }

                            if (center != null && radius > 0)
                            {
                                double cx;
                                double cy;
                                try
                                {
                                    cx = center.X;
                                    cy = center.Y;
                                }
                                catch (COMException)
                                {
                                    cx = 0;
                                    cy = 0;
                                }

                                IncludeXY(cx - radius, cy - radius, ref minX, ref minY, ref maxX, ref maxY, ref any);
                                IncludeXY(cx + radius, cy + radius, ref minX, ref minY, ref maxX, ref maxY, ref any);
                            }
                        }
                        break;

                    case swSketchSegments_e.swSketchSPLINE:
                        profile.SplineCount++;
                        ISketchSpline spline = segment as ISketchSpline;
                        if (spline != null)
                        {
                            object[] splinePoints = ToObjectArray(spline.GetPoints2());
                            if (splinePoints != null)
                            {
                                foreach (object pointObject in splinePoints)
                                {
                                    IncludePoint(pointObject as ISketchPoint,
                                        ref minX, ref minY, ref maxX, ref maxY, ref any);
                                }
                            }
                        }
                        break;

                    default:
                        profile.UnsupportedCount++;
                        break;
                }
            }

            if (!any)
            {
                profile.Note = "父草图没有可解析的轮廓线段。";
                return;
            }

            profile.MinX = minX;
            profile.MinY = minY;
            profile.MaxX = maxX;
            profile.MaxY = maxY;
            profile.Width = maxX - minX;
            profile.Height = maxY - minY;
            profile.CenterX = (minX + maxX) / 2.0;
            profile.CenterY = (minY + maxY) / 2.0;
            profile.HasProfile = profile.Width > 1e-9 && profile.Height > 1e-9;
            profile.Note = profile.HasProfile
                ? "从父草图读取；宽高为草图坐标系包围盒，圆弧按外接框估算。"
                : "父草图轮廓退化，没有有效宽高。";
        }

        private static void IncludePoint(ISketchPoint point,
                                         ref double minX, ref double minY,
                                         ref double maxX, ref double maxY,
                                         ref bool any)
        {
            if (point == null) return;

            try
            {
                IncludeXY(point.X, point.Y, ref minX, ref minY, ref maxX, ref maxY, ref any);
            }
            catch (COMException)
            {
                // 单个草图点读不出来时跳过。
            }
        }

        private static void IncludeXY(double x, double y,
                                      ref double minX, ref double minY,
                                      ref double maxX, ref double maxY,
                                      ref bool any)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
            any = true;
        }

        private static void AddProfileParameters(AuditedFeature feature, string prefix)
        {
            AuditProfile profile = feature.Profile;
            if (profile == null || !profile.HasProfile)
            {
                string note = profile == null || string.IsNullOrEmpty(profile.Note)
                    ? "未读取父草图轮廓，需人工确认。"
                    : profile.Note;
                AddParameter(feature, prefix + "尺寸", "未提取", "", LedgerAction.Unknown, note);
                return;
            }

            AddParameter(feature, prefix + "宽度", Mm(profile.Width), "mm",
                LedgerAction.Dimension, "由父草图轮廓包围盒读取。");
            AddParameter(feature, prefix + "高度", Mm(profile.Height), "mm",
                LedgerAction.Dimension, "由父草图轮廓包围盒读取。");
            AddParameter(feature, prefix + "中心",
                "(" + Mm(profile.CenterX) + ", " + Mm(profile.CenterY) + ")", "mm",
                LedgerAction.Note, "草图坐标系；位置需结合草图基准面确认。");
            AddParameter(feature, prefix + "段数",
                profile.SegmentCount.ToString(CultureInfo.InvariantCulture), "",
                LedgerAction.Note,
                "直线 " + profile.LineCount + " / 圆弧 " + profile.ArcCount +
                " / 样条 " + profile.SplineCount +
                (profile.UnsupportedCount > 0
                    ? " / 未解析 " + profile.UnsupportedCount
                    : ""));
        }

        private static void ExtractExtrudeParameters(AuditedFeature feature,
                                                     IExtrudeFeatureData2 data)
        {
            int endCondition = -1;
            try
            {
                endCondition = data.GetEndCondition(true);
            }
            catch (COMException)
            {
                AddParameter(feature, "终止条件", "未读取", "", LedgerAction.Unknown,
                    "SolidWorks 未返回拉伸终止条件。");
            }

            if (endCondition >= 0)
            {
                AddParameter(feature, "终止条件", EndConditionText(endCondition), "",
                    LedgerAction.Note, "由拉伸终止条件决定。");

                if (endCondition == (int)swEndConditions_e.swEndCondBlind ||
                    endCondition == (int)swEndConditions_e.swEndCondMidPlane)
                {
                    double depth = SafeExtrudeDepth(data, true);
                    if (depth > 0)
                    {
                        AddParameter(feature, "深度", Mm(depth), "mm",
                            LedgerAction.Dimension,
                            endCondition == (int)swEndConditions_e.swEndCondMidPlane
                                ? "两侧对称拉伸；SolidWorks 该值通常为总深度。"
                                : "");
                    }
                    else
                    {
                        AddParameter(feature, "深度", "未读取", "", LedgerAction.Unknown,
                            "终止条件需要深度，但 SolidWorks 没有返回值。");
                    }
                }
            }

            bool bothDirections = false;
            try
            {
                bothDirections = data.BothDirections;
            }
            catch (COMException)
            {
            }

            if (bothDirections)
            {
                int reverseEnd = -1;
                try
                {
                    reverseEnd = data.GetEndCondition(false);
                }
                catch (COMException)
                {
                }

                if (reverseEnd >= 0)
                {
                    AddParameter(feature, "反向终止条件", EndConditionText(reverseEnd), "",
                        LedgerAction.Note, "双向拉伸的反向条件。");
                }

                if (reverseEnd == (int)swEndConditions_e.swEndCondBlind)
                {
                    double reverseDepth = SafeExtrudeDepth(data, false);
                    if (reverseDepth > 0)
                    {
                        AddParameter(feature, "反向深度", Mm(reverseDepth), "mm",
                            LedgerAction.Dimension, "");
                    }
                }
            }
        }

        private static void ExtractRevolveParameters(AuditedFeature feature,
                                                     IRevolveFeatureData2 data)
        {
            double angle;
            try
            {
                angle = data.GetRevolutionAngle(true);
            }
            catch (COMException)
            {
                AddParameter(feature, "旋转角度", "未读取", "", LedgerAction.Unknown,
                    "SolidWorks 未返回旋转角度。");
                return;
            }

            double degrees = NormalizeAngleDegrees(angle);
            if (Math.Abs(degrees - 360.0) < 0.01)
            {
                AddParameter(feature, "旋转角度", "360", "°", LedgerAction.Note,
                    "整周旋转，可由特征类型表达。");
            }
            else
            {
                AddParameter(feature, "旋转角度", Number(degrees), "°",
                    LedgerAction.Dimension, "非整周旋转需要标注角度。");
            }
        }

        private static void ExtractHoleParameters(AuditedFeature feature,
                                                  IWizardHoleFeatureData2 data)
        {
            if (data == null)
            {
                AddParameter(feature, "孔参数", "未读取", "", LedgerAction.Unknown,
                    "特征名包含 HOLE，但不是孔向导定义。");
                return;
            }

            bool threaded = false;
            string threadSize = "";
            string holeStandard = "";

            // 先读规格：M8 这类螺纹孔的 HoleDiameter/HoleDepth 通常是 0，
            // 真正要读的是 FastenerSize / ThreadDiameter / ThreadDepth。
            try
            {
                string fastenerSize = data.FastenerSize;
                if (!string.IsNullOrEmpty(fastenerSize))
                {
                    AddParameter(feature, "规格", fastenerSize, "", LedgerAction.Note,
                        "螺纹/紧固件规格，可直接写进孔标注。");
                    threadSize = fastenerSize;
                    threaded = true;
                }
            }
            catch (COMException)
            {
            }

            try
            {
                string standard = data.Standard;
                if (!string.IsNullOrEmpty(standard))
                {
                    holeStandard = standard;
                    AddParameter(feature, "孔标准", standard, "", LedgerAction.Note,
                        "孔向导使用的标准。");
                }
            }
            catch (COMException)
            {
            }

            try
            {
                string threadClass = data.ThreadClass;
                if (!string.IsNullOrEmpty(threadClass))
                {
                    bool imperialClass = string.Equals(threadClass, "1B", StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(threadClass, "2B", StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(threadClass, "3B", StringComparison.OrdinalIgnoreCase);
                    bool gbStandard = holeStandard.IndexOf("GB", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (imperialClass && gbStandard)
                    {
                        AddParameter(feature, "螺纹精度", "6H", "", LedgerAction.Note,
                            "按用户确认采用 GB 常用 6H；SolidWorks 原始值 " + threadClass +
                            " 为英制等级，与 GB 不符。");
                    }
                    else
                    {
                        AddParameter(feature, "螺纹精度", threadClass, "", LedgerAction.Unknown,
                            "SolidWorks 原始值；请按 GB 确认精度等级（例如 6H）。");
                    }
                }
            }
            catch (COMException)
            {
            }

            double threadDiameter = 0;
            try
            {
                threadDiameter = data.ThreadDiameter;
            }
            catch (COMException)
            {
            }

            if (threadDiameter > 0)
            {
                if (string.IsNullOrEmpty(threadSize))
                {
                    AddParameter(feature, "螺纹直径", Mm(threadDiameter), "mm",
                        LedgerAction.Note,
                        "规格为空时单独记录螺纹大径。");
                }
                threaded = true;
            }

            if (threaded)
            {
                feature.Threaded = true;

                int threadEnd = -1;
                try
                {
                    threadEnd = data.ThreadEndCondition;
                }
                catch (COMException)
                {
                }

                if (threadEnd == (int)swWzdHoleThreadEndCondition_e.swEndThreadTypeTHROUGH_ALL)
                {
                    AddParameter(feature, "螺纹深度", "通孔", "", LedgerAction.Note,
                        "通孔螺纹不标深度。");
                }
                else if (threadEnd ==
                         (int)swWzdHoleThreadEndCondition_e.swEndThreadTypeTHROUGH_NEXT)
                {
                    AddParameter(feature, "螺纹深度", "成形到下一面", "", LedgerAction.Note,
                        "由终止面决定，不标深度。");
                }
                else
                {
                    double threadDepth = 0;
                    try
                    {
                        threadDepth = data.ThreadDepth;
                    }
                    catch (COMException)
                    {
                    }

                    if (threadDepth > 0)
                    {
                        AddParameter(feature, "螺纹深度", Mm(threadDepth), "mm",
                            LedgerAction.Dimension, "");
                    }
                    else
                    {
                        double holeDepth = 0;
                        try
                        {
                            holeDepth = data.HoleDepth;
                        }
                        catch (COMException)
                        {
                        }

                        if (holeDepth > 0)
                        {
                            AddParameter(feature, "螺纹深度", Mm(holeDepth), "mm",
                                LedgerAction.Dimension, "由孔深回退读取。");
                        }
                        else
                        {
                            AddParameter(feature, "螺纹深度", "未读取", "",
                                LedgerAction.Unknown, "螺纹孔深度未返回，需人工确认。");
                        }
                    }
                }
            }
            else
            {
                try
                {
                    double diameter = data.HoleDiameter;
                    if (diameter > 0)
                    {
                        AddParameter(feature, "孔径", Mm(diameter), "mm",
                            LedgerAction.Dimension, "");
                    }
                    else
                    {
                        AddParameter(feature, "孔径", "未读取", "", LedgerAction.Unknown,
                            "孔向导直径返回 0。");
                    }
                }
                catch (COMException)
                {
                    AddParameter(feature, "孔径", "未读取", "", LedgerAction.Unknown,
                        "SolidWorks 未返回孔向导直径。");
                }

                try
                {
                    int endCondition = data.EndCondition;
                    if (endCondition == (int)swEndConditions_e.swEndCondThroughAll ||
                        endCondition == (int)swEndConditions_e.swEndCondThroughAllBoth)
                    {
                        AddParameter(feature, "孔深", "通孔", "", LedgerAction.Note,
                            "通孔不标深度。");
                    }
                    else
                    {
                        double depth = data.HoleDepth;
                        if (depth > 0)
                        {
                            AddParameter(feature, "孔深", Mm(depth), "mm",
                                LedgerAction.Dimension, "");
                        }
                        else
                        {
                            AddParameter(feature, "孔深", "未读取", "", LedgerAction.Unknown,
                                "孔向导深度返回 0。");
                        }
                    }
                }
                catch (COMException)
                {
                    AddParameter(feature, "孔深", "未读取", "", LedgerAction.Unknown,
                        "SolidWorks 未返回孔向导深度。");
                }
            }

            try
            {
                double counterBoreDiameter = data.CounterBoreDiameter;
                if (counterBoreDiameter > 0)
                {
                    AddParameter(feature, "沉孔直径", Mm(counterBoreDiameter), "mm",
                        LedgerAction.Dimension, "");
                    AddParameter(feature, "沉孔深度", Mm(data.CounterBoreDepth), "mm",
                        LedgerAction.Dimension, "");
                }
            }
            catch (COMException)
            {
            }

            try
            {
                double counterSinkDiameter = data.CounterSinkDiameter;
                if (counterSinkDiameter > 0)
                {
                    AddParameter(feature, "锥沉孔直径", Mm(counterSinkDiameter), "mm",
                        LedgerAction.Dimension, "");
                    double angle = data.CounterSinkAngle;
                    if (angle > 0)
                    {
                        AddParameter(feature, "锥沉孔角度", Number(NormalizeAngleDegrees(angle)),
                            "°", LedgerAction.Note, "");
                    }
                }
            }
            catch (COMException)
            {
            }

            AddParameter(feature, "孔位置", "待视图规划", "", LedgerAction.Note,
                "由孔表或坐标尺寸表达，视图规划阶段确认。");
        }

        private static void ExtractThreadParameters(AuditedFeature feature,
                                                    IThreadFeatureData data)
        {
            string size = "";
            try
            {
                size = data.Size;
            }
            catch (COMException)
            {
            }

            if (!string.IsNullOrEmpty(size))
            {
                AddParameter(feature, "螺纹规格", size, "", LedgerAction.Note,
                    "直接写进螺纹标注。");
            }

            double diameter = 0;
            try
            {
                diameter = data.Diameter;
            }
            catch (COMException)
            {
            }

            if (diameter > 0)
            {
                AddParameter(feature, "螺纹直径", Mm(diameter), "mm", LedgerAction.Note,
                    "规格已含直径时，直径通常由规格决定；如需单独标大径再确认。");
            }

            double pitch = 0;
            try
            {
                pitch = data.Pitch;
            }
            catch (COMException)
            {
            }

            if (pitch > 0 && string.IsNullOrEmpty(size))
            {
                AddParameter(feature, "螺距", Mm(pitch), "mm", LedgerAction.Unknown,
                    "SolidWorks 原始值；规格为空，需确认是否为标准螺距。");
            }

            int endCondition = -1;
            try
            {
                endCondition = data.EndCondition;
            }
            catch (COMException)
            {
            }

            if (endCondition == (int)swThreadEndCondition_e.swThreadEndCondition_Blind)
            {
                double depth = 0;
                try
                {
                    depth = data.BlindDepth;
                }
                catch (COMException)
                {
                }

                if (depth > 0)
                {
                    AddParameter(feature, "螺纹长度", Mm(depth), "mm",
                        LedgerAction.Dimension, "盲端螺纹。");
                }
                else
                {
                    AddParameter(feature, "螺纹长度", "未读取", "", LedgerAction.Unknown,
                        "螺纹为盲端，但没有读到长度。");
                }
            }
            else if (endCondition ==
                     (int)swThreadEndCondition_e.swThreadEndCondition_Revolutions)
            {
                double revolutions = 0;
                try
                {
                    revolutions = data.Revolutions;
                }
                catch (COMException)
                {
                }

                if (revolutions > 0)
                {
                    AddParameter(feature, "螺纹长度", "按 " + Number(revolutions) + " 圈定义",
                        "", LedgerAction.Unknown,
                        "圈数不能直接作为图纸长度，需换算或人工确认。");
                }
                else
                {
                    AddParameter(feature, "螺纹长度", "未读取", "", LedgerAction.Unknown,
                        "按圈数定义，但圈数未返回。");
                }
            }
            else if (endCondition ==
                     (int)swThreadEndCondition_e.swThreadEndCondition_UpToSelection)
            {
                AddParameter(feature, "螺纹长度", "成形到选定项", "", LedgerAction.Note,
                    "由终止面决定，不标长度。");
            }
            else
            {
                double depth = 0;
                try
                {
                    depth = data.BlindDepth;
                }
                catch (COMException)
                {
                }

                if (depth > 0)
                {
                    AddParameter(feature, "螺纹长度", Mm(depth), "mm",
                        LedgerAction.Dimension, "由螺纹特征的盲端深度读取。");
                }
                else
                {
                    AddParameter(feature, "螺纹长度", "未读取", "", LedgerAction.Unknown,
                        "螺纹终止条件未识别，需人工确认。");
                }
            }

            bool rightHanded = true;
            try
            {
                rightHanded = data.RightHanded;
            }
            catch (COMException)
            {
            }

            AddParameter(feature, "旋向", rightHanded ? "右旋" : "左旋", "",
                LedgerAction.Note, "右旋为默认，可省略；左旋必须注明。");

            if (feature.Parameters.Count == 0)
            {
                AddParameter(feature, "螺纹参数", "未读取", "", LedgerAction.Unknown,
                    "SolidWorks 未返回螺纹规格/直径/螺距，需人工确认。");
            }
        }

        private static void ExtractCosmeticThreadParameters(
            AuditedFeature feature, ICosmeticThreadFeatureData data)
        {
            string callout = "";
            try
            {
                callout = data.ThreadCallout;
            }
            catch (COMException)
            {
            }

            if (string.IsNullOrEmpty(callout))
            {
                try
                {
                    callout = data.Size;
                }
                catch (COMException)
                {
                }
            }

            if (!string.IsNullOrEmpty(callout))
            {
                AddParameter(feature, "螺纹规格", callout, "", LedgerAction.Note,
                    "装饰螺纹标注，可直接写进图纸。");
            }

            double diameter = 0;
            try
            {
                diameter = data.Diameter;
            }
            catch (COMException)
            {
            }

            if (diameter > 0)
            {
                AddParameter(feature, "螺纹直径", Mm(diameter), "mm", LedgerAction.Note,
                    "规格已含直径时，直径通常由规格决定。");
            }

            int endCondition = -1;
            try
            {
                endCondition = data.EndCondition;
            }
            catch (COMException)
            {
            }

            if (endCondition == (int)swThreadEndCondition_e.swThreadEndCondition_Blind)
            {
                double depth = 0;
                try
                {
                    depth = data.BlindDepth;
                }
                catch (COMException)
                {
                }

                if (depth > 0)
                {
                    AddParameter(feature, "螺纹长度", Mm(depth), "mm",
                        LedgerAction.Dimension, "盲端装饰螺纹。");
                }
                else
                {
                    AddParameter(feature, "螺纹长度", "未读取", "", LedgerAction.Unknown,
                        "装饰螺纹为盲端，但没有读到长度。");
                }
            }
            else
            {
                AddParameter(feature, "螺纹长度", "按特征定义", "", LedgerAction.Note,
                    "装饰螺纹不是实体几何，长度以特征定义为准。");
            }

            if (feature.Parameters.Count == 0)
            {
                AddParameter(feature, "螺纹参数", "未读取", "", LedgerAction.Unknown,
                    "SolidWorks 未返回装饰螺纹参数，需人工确认。");
            }
        }

        private static void ExtractFilletParameters(AuditedFeature feature,
                                                    ISimpleFilletFeatureData2 data)
        {
            if (data == null)
            {
                AddParameter(feature, "圆角半径", "未读取", "", LedgerAction.Unknown,
                    "不是标准等半径圆角，可能为变半径圆角，需人工确认。");
                return;
            }

            try
            {
                double radius = data.DefaultRadius;
                if (radius > 0)
                {
                    AddParameter(feature, "圆角半径", Mm(radius), "mm",
                        LedgerAction.Note,
                        "未注圆角可合并为技术要求；关键圆角需改为尺寸。");
                }
                else
                {
                    AddParameter(feature, "圆角半径", "未读取", "", LedgerAction.Unknown,
                        "等半径圆角的默认半径为 0，可能为变半径圆角。");
                }
            }
            catch (COMException)
            {
                AddParameter(feature, "圆角半径", "未读取", "", LedgerAction.Unknown,
                    "SolidWorks 未返回圆角半径。");
            }
        }

        private static void ExtractChamferParameters(AuditedFeature feature,
                                                     IChamferFeatureData2 data)
        {
            if (data == null)
            {
                AddParameter(feature, "倒角", "未读取", "", LedgerAction.Unknown,
                    "不是标准倒角定义，需人工确认。");
                return;
            }

            double d1 = 0;
            double d2 = 0;
            bool hasDistance = false;

            try
            {
                d1 = data.GetEdgeChamferDistance(0);
                d2 = data.GetEdgeChamferDistance(1);
                hasDistance = d1 > 0 || d2 > 0;
            }
            catch (COMException)
            {
            }

            if (hasDistance)
            {
                bool equalDistance = false;
                try
                {
                    equalDistance = data.EqualDistance;
                }
                catch (COMException)
                {
                }

                double angle = 0;
                try
                {
                    angle = data.EdgeChamferAngle;
                }
                catch (COMException)
                {
                }

                double primary = d1 > 0 ? d1 : d2;
                double angleDegrees = NormalizeAngleDegrees(angle);
                string text;

                if (equalDistance || (d2 <= 0 && angle <= 0) ||
                    Math.Abs(d1 - d2) < 1e-9 ||
                    (d2 <= 0 && Math.Abs(angleDegrees - 45.0) < 0.01))
                {
                    text = "C" + Mm(primary);
                }
                else if (d2 > 0)
                {
                    text = Mm(d1) + " × " + Mm(d2);
                }
                else
                {
                    text = Mm(d1) + " × " + Number(angleDegrees) + "°";
                }

                AddParameter(feature, "倒角", text, "",
                    LedgerAction.Note,
                    "未注倒角可合并为技术要求；关键倒角需改为尺寸。");
                return;
            }

            try
            {
                double angle = data.EdgeChamferAngle;
                if (angle > 0)
                {
                    AddParameter(feature, "倒角角度", Number(NormalizeAngleDegrees(angle)),
                        "°", LedgerAction.Note, "角度倒角。");
                    return;
                }
            }
            catch (COMException)
            {
            }

            AddParameter(feature, "倒角", "未读取", "", LedgerAction.Unknown,
                "SolidWorks 未返回倒角距离或角度。");
        }

        private static void ExtractPatternParameters(AuditedFeature feature,
                                                     ILinearPatternFeatureData linearData,
                                                     ICircularPatternFeatureData circularData)
        {
            if (linearData != null)
            {
                int count = 0;
                try
                {
                    count = linearData.D1TotalInstances;
                }
                catch (COMException)
                {
                }

                if (count > 0)
                {
                    AddParameter(feature, "阵列数量", count.ToString(),
                        "个", LedgerAction.Note, "含种子实例，可用孔表/数量注释表达。");
                }

                double spacing = 0;
                try
                {
                    spacing = linearData.D1Spacing;
                }
                catch (COMException)
                {
                }

                if (count > 1 && spacing > 0)
                {
                    AddParameter(feature, "阵列间距", Mm(spacing), "mm",
                        LedgerAction.Dimension, "方向 1。");
                }

                int count2 = 0;
                try
                {
                    count2 = linearData.D2TotalInstances;
                }
                catch (COMException)
                {
                }

                if (count2 > 1)
                {
                    AddParameter(feature, "第二方向数量", count2.ToString(),
                        "个", LedgerAction.Note, "含种子实例。");

                    double spacing2 = 0;
                    try
                    {
                        spacing2 = linearData.D2Spacing;
                    }
                    catch (COMException)
                    {
                    }

                    if (spacing2 > 0)
                    {
                        AddParameter(feature, "第二方向间距", Mm(spacing2), "mm",
                            LedgerAction.Dimension, "方向 2。");
                    }
                }
            }

            if (circularData != null)
            {
                int count = 0;
                try
                {
                    count = circularData.TotalInstances;
                }
                catch (COMException)
                {
                }

                if (count > 0)
                {
                    AddParameter(feature, "阵列数量", count.ToString(),
                        "个", LedgerAction.Note, "含种子实例。");
                }

                double spacing = 0;
                try
                {
                    spacing = circularData.Spacing;
                }
                catch (COMException)
                {
                }

                if (count > 1 && spacing > 0)
                {
                    AddParameter(feature, "阵列角度", Number(NormalizeAngleDegrees(spacing)),
                        "°", LedgerAction.Dimension, "圆周等分角度。");
                }

                try
                {
                    bool equalSpacing = circularData.EqualSpacing;
                    if (equalSpacing)
                    {
                        AddParameter(feature, "等分", "是", "", LedgerAction.Note,
                            "圆周等分，可只标角度和数量。");
                    }
                }
                catch (COMException)
                {
                }
            }

            if (linearData == null && circularData == null)
            {
                AddParameter(feature, "阵列参数", "未读取", "", LedgerAction.Unknown,
                    "特征名包含 PATTERN，但不是线性/圆周阵列定义。");
            }

            AddParameter(feature, "阵列位置", "待视图规划", "", LedgerAction.Note,
                "由孔表或坐标尺寸表达，视图规划阶段确认。");
        }

        private static void AddCylinderDiameterParameters(AuditedFeature feature)
        {
            if (feature.CylinderRadii.Count == 0) return;

            bool hasDiameterParameter = false;
            foreach (AuditParameter parameter in feature.Parameters)
            {
                if (parameter.Name == "圆柱面直径")
                {
                    hasDiameterParameter = true;
                    break;
                }

                if (parameter.Name == "孔径" &&
                    !string.IsNullOrEmpty(parameter.Value) &&
                    parameter.Value != "未读取")
                {
                    hasDiameterParameter = true;
                    break;
                }
            }
            if (hasDiameterParameter) return;

            List<double> radii = new List<double>(feature.CylinderRadii);
            radii.Sort();

            int shown = 0;
            foreach (double radius in radii)
            {
                if (radius <= 1e-9) continue;

                AddParameter(feature, "圆柱面直径", Mm(radius * 2.0), "mm",
                    feature.Threaded ? LedgerAction.Note : LedgerAction.Dimension,
                    feature.Threaded
                        ? "螺纹底孔/大径，仅参考；图纸以螺纹规格为准。"
                        : "由圆柱面半径反推；请确认是外形还是孔。");
                shown++;

                if (shown >= 8) break;
            }

            if (radii.Count > shown)
            {
                AddParameter(feature, "其它圆柱面", "共 " + radii.Count + " 个不同半径",
                    "", LedgerAction.Note, "超过 8 个未逐条列出。");
            }
        }

        private static void AddUniqueRadius(List<double> radii, double radius)
        {
            if (radius <= 1e-9) return;

            foreach (double existing in radii)
            {
                if (Math.Abs(existing - radius) <= 1e-6) return;
            }

            radii.Add(radius);
        }

        private static void AddParameter(AuditedFeature feature, string name, string value,
                                         string unit, LedgerAction action, string note)
        {
            AuditParameter parameter = new AuditParameter();
            parameter.FeatureName = feature.Name;
            parameter.Name = name;
            parameter.Value = value;
            parameter.Unit = unit;
            parameter.Action = action;
            parameter.Note = note;
            feature.Parameters.Add(parameter);
        }

        private static double SafeExtrudeDepth(IExtrudeFeatureData2 data, bool forward)
        {
            try
            {
                return data.GetDepth(forward);
            }
            catch (COMException)
            {
                return 0;
            }
        }

        private static string EndConditionText(int endCondition)
        {
            switch ((swEndConditions_e)endCondition)
            {
                case swEndConditions_e.swEndCondBlind:
                    return "给定深度";
                case swEndConditions_e.swEndCondThroughAll:
                    return "完全贯穿";
                case swEndConditions_e.swEndCondThroughNext:
                    return "成形到下一面";
                case swEndConditions_e.swEndCondUpToVertex:
                    return "成形到顶点";
                case swEndConditions_e.swEndCondUpToSurface:
                    return "成形到面";
                case swEndConditions_e.swEndCondOffsetFromSurface:
                    return "到离指定面指定距离";
                case swEndConditions_e.swEndCondMidPlane:
                    return "两侧对称";
                case swEndConditions_e.swEndCondUpToBody:
                    return "成形到实体";
                case swEndConditions_e.swEndCondThroughAllBoth:
                    return "完全贯穿两者";
                case swEndConditions_e.swEndCondUpToSelection:
                    return "成形到选定项";
                case swEndConditions_e.swEndCondUpToNext:
                    return "成形到下一项";
                default:
                    return "未知终止条件(" + endCondition + ")";
            }
        }

        private static bool IsNonManufacturing(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return true;

            string upper = typeName.ToUpperInvariant();

            return upper.Contains("PROFILEFEATURE") ||
                   upper.Contains("REFPLANE") ||
                   upper.Contains("ORIGINPROFILEFEATURE") ||
                   upper.Contains("COORDSYS") ||
                   upper.Contains("REFAXIS") ||
                   upper.Contains("REFPOINT") ||
                   upper.Contains("FOLDER") ||
                   upper.Contains("SENSOR") ||
                   upper.Contains("COMMENT") ||
                   upper.Contains("FAVORITE") ||
                   upper.Contains("HISTORY") ||
                   upper.Contains("MATERIAL") ||
                   upper.Contains("DETAILCABINET") ||
                   upper.Contains("ANNOTATION") ||
                   upper.Contains("CUTLIST") ||
                   upper.Contains("BOM") ||
                   upper.Contains("MATE") ||
                   upper.Contains("COMPONENT") ||
                   upper.Contains("SKETCH") ||
                   upper.Contains("SURFACE") ||
                   upper.Contains("WELD");
        }

        private static bool ReadSuppressed(IFeature feature)
        {
            object value;
            try
            {
                value = feature.IsSuppressed2(
                    (int)swInConfigurationOpts_e.swThisConfiguration, null);
            }
            catch
            {
                return false;
            }

            if (value is bool) return (bool)value;

            bool[] booleans = value as bool[];
            if (booleans != null && booleans.Length > 0) return booleans[0];

            object[] values = value as object[];
            if (values != null && values.Length > 0 && values[0] is bool)
            {
                return (bool)values[0];
            }

            return false;
        }

        private static bool SafeIsBase(IFeature feature)
        {
            try
            {
                return feature.IsBase2();
            }
            catch
            {
                return false;
            }
        }

        private static string SafeName(IFeature feature)
        {
            try
            {
                return feature.Name == null ? "" : feature.Name;
            }
            catch
            {
                return "";
            }
        }

        private static string SafeTypeName(IFeature feature)
        {
            try
            {
                string typeName = feature.GetTypeName2();
                return typeName == null ? "" : typeName;
            }
            catch
            {
                return "";
            }
        }

        private static string SafeTitle(IModelDoc2 doc)
        {
            try
            {
                return doc.GetTitle();
            }
            catch
            {
                return "";
            }
        }

        private static string SafePath(IModelDoc2 doc)
        {
            try
            {
                return doc.GetPathName();
            }
            catch
            {
                return "";
            }
        }

        private static string SafeRevision(ISldWorks app)
        {
            try
            {
                return app.RevisionNumber();
            }
            catch
            {
                return "";
            }
        }

        private static object SafeConfigurationNames(IModelDoc2 doc)
        {
            try
            {
                return doc.GetConfigurationNames();
            }
            catch
            {
                return null;
            }
        }

        private static int SafeWrongCount(IModelDoc2 doc)
        {
            try
            {
                return doc.Extension.GetWhatsWrongCount();
            }
            catch
            {
                return 0;
            }
        }

        private static int CountArray(object value)
        {
            if (value == null) return 0;

            System.Array array = value as System.Array;
            if (array != null) return array.Length;

            object[] objects = value as object[];
            if (objects != null) return objects.Length;

            return 0;
        }

        private static object[] ToObjectArray(object value)
        {
            if (value == null) return null;

            object[] objects = value as object[];
            if (objects != null) return objects;

            System.Array array = value as System.Array;
            if (array == null) return null;

            object[] result = new object[array.Length];
            array.CopyTo(result, 0);
            return result;
        }

        private static double[] ToDoubleArray(object value)
        {
            if (value == null) return null;

            double[] doubles = value as double[];
            if (doubles != null) return doubles;

            object[] objects = ToObjectArray(value);
            if (objects == null) return null;

            double[] result = new double[objects.Length];
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] is double)
                {
                    result[i] = (double)objects[i];
                }
                else if (objects[i] is float)
                {
                    result[i] = (float)objects[i];
                }
                else
                {
                    return null;
                }
            }
            return result;
        }

        private static string Mm(double meters)
        {
            return (meters * 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 把 API 返回的角度统一成“度”。
        /// SolidWorks 的角度一般用弧度；这里同时兼容少数直接返回度的情况：
        /// 大于 2π 且不超过 360 的值按度处理，否则按弧度转度。
        /// </summary>
        private static double NormalizeAngleDegrees(double value)
        {
            double abs = Math.Abs(value);
            if (abs > 2.0 * Math.PI + 0.05 && abs <= 360.0 + 1e-6)
            {
                return abs;
            }
            return abs * 180.0 / Math.PI;
        }
    }
}
