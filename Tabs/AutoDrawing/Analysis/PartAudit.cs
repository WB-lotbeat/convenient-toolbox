using System.Collections.Generic;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>扫描阶段识别出的特征类别。只用于台账和后续出图规划，不直接生成图纸。</summary>
    public enum AuditFeatureKind
    {
        Extrude,
        Revolve,
        Cut,
        CutHole,
        Cavity,
        Fillet,
        Chamfer,
        Pattern,
        Thread,
        SheetMetal,
        SheetMetalBend,
        Other
    }

    /// <summary>台账里每个参数建议的处理方式。</summary>
    public enum LedgerAction
    {
        /// <summary>需要在工程图上标尺寸。</summary>
        Dimension,

        /// <summary>可以用技术要求、孔表、规格注释表达。</summary>
        Note,

        /// <summary>可以由其它尺寸推导，不单独标注。</summary>
        Derived,

        /// <summary>当前版本无法判断，必须人工确认。</summary>
        Unknown
    }

    /// <summary>台账里的一行：一个特征参数及其建议处理方式。</summary>
    public sealed class AuditParameter
    {
        public string FeatureName { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
        public string Unit { get; set; }
        public LedgerAction Action { get; set; }
        public string Note { get; set; }

        public AuditParameter()
        {
            FeatureName = "";
            Name = "";
            Value = "";
            Unit = "";
            Note = "";
        }
    }

    /// <summary>扫描到的一个加工特征。</summary>
    public sealed class AuditedFeature
    {
        public string Name { get; set; }
        public string TypeName { get; set; }
        public AuditFeatureKind Kind { get; set; }
        public int FaceCount { get; set; }
        public int CylindricalFaceCount { get; set; }

        /// <summary>该特征上读到的圆柱面半径（米），用于反推外形/孔的直径。</summary>
        public List<double> CylinderRadii { get; private set; }

        /// <summary>该特征是否带螺纹；带螺纹时圆柱面直径只作参考，不作为图纸尺寸。</summary>
        public bool Threaded { get; set; }
        public bool Suppressed { get; set; }
        public int ErrorCode { get; set; }
        public bool IsBaseFeature { get; set; }

        /// <summary>该特征的包围盒（米），顺序为 minX/minY/minZ/maxX/maxY/maxZ；读不到时为 null。</summary>
        public double[] Box { get; set; }

        /// <summary>该特征上读到的圆柱面轴线（原点、方向、半径），用于视图规划。</summary>
        public List<AuditAxis> CylinderAxes { get; private set; }

        /// <summary>该特征父草图的轮廓包围盒；没有父草图或读不到时为 null。</summary>
        public AuditProfile Profile { get; set; }

        public List<AuditParameter> Parameters { get; private set; }
        public List<string> Warnings { get; private set; }

        public AuditedFeature()
        {
            Name = "";
            TypeName = "";
            Parameters = new List<AuditParameter>();
            Warnings = new List<string>();
            CylinderRadii = new List<double>();
            CylinderAxes = new List<AuditAxis>();
        }
    }

    /// <summary>只读扫描的完整结果。这里不包含任何 SolidWorks COM 对象。</summary>
    public sealed class PartAuditResult
    {
        public string ModelPath { get; set; }
        public string DocumentTitle { get; set; }
        public string ScannerVersion { get; set; }
        public string SolidWorksRevision { get; set; }
        public int ConfigurationCount { get; set; }
        public int BodyCount { get; set; }
        public int FaceCount { get; set; }
        public int SkippedFeatureCount { get; set; }
        public double SizeX { get; set; }
        public double SizeY { get; set; }
        public double SizeZ { get; set; }
        public List<AuditedFeature> Features { get; private set; }
        public List<string> Warnings { get; private set; }
        public AuditViewPlan ViewPlan { get; set; }

        /// <summary>零件画像：类型判断、轴向结构、语义角色与标注建议。只读扫描阶段生成。</summary>
        public PartPortrait Portrait { get; set; }

        public PartAuditResult()
        {
            ModelPath = "";
            DocumentTitle = "";
            ScannerVersion = "";
            SolidWorksRevision = "";
            Features = new List<AuditedFeature>();
            Warnings = new List<string>();
        }
    }

    /// <summary>一个圆柱面的轴线，用于判断孔/螺纹/回转特征的方向。</summary>
    public sealed class AuditAxis
    {
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double OriginZ { get; set; }
        public double DirectionX { get; set; }
        public double DirectionY { get; set; }
        public double DirectionZ { get; set; }
        public double Radius { get; set; }
    }

    /// <summary>父草图轮廓的包围盒与线段统计，坐标在草图坐标系中。</summary>
    public sealed class AuditProfile
    {
        public bool HasProfile { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public int SegmentCount { get; set; }
        public int LineCount { get; set; }
        public int ArcCount { get; set; }
        public int SplineCount { get; set; }
        public int UnsupportedCount { get; set; }
        public string Note { get; set; }

        public AuditProfile()
        {
            Note = "";
        }
    }

    /// <summary>特征在某个候选视图里的表达方式。</summary>
    public enum ViewCoverage
    {
        NotCovered,
        Visible,
        Hidden,
        Section,
        Callout
    }

    /// <summary>一个候选视图：主视图、端视图、剖视或局部放大。</summary>
    public sealed class AuditViewCandidate
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Purpose { get; set; }
        public string TargetFeature { get; set; }

        /// <summary>视线方向（从模型指向观察者）。</summary>
        public double DirX { get; set; }
        public double DirY { get; set; }
        public double DirZ { get; set; }

        /// <summary>视图的向上方向。</summary>
        public double UpX { get; set; }
        public double UpY { get; set; }
        public double UpZ { get; set; }

        public bool IsSection { get; set; }
        public bool IsDetail { get; set; }

        /// <summary>剖切面法向与过点；非剖视时为零。</summary>
        public double NormalX { get; set; }
        public double NormalY { get; set; }
        public double NormalZ { get; set; }
        public double PointX { get; set; }
        public double PointY { get; set; }
        public double PointZ { get; set; }

        public AuditViewCandidate()
        {
            Key = "";
            Name = "";
            Kind = "";
            Purpose = "";
            TargetFeature = "";
        }
    }

    /// <summary>一个特征在一个视图里的覆盖结论。</summary>
    public sealed class AuditViewCoverage
    {
        public string ViewKey { get; set; }
        public ViewCoverage Coverage { get; set; }
        public string Reason { get; set; }

        public AuditViewCoverage()
        {
            ViewKey = "";
            Reason = "";
        }
    }

    /// <summary>覆盖矩阵的一行：一个特征在各候选视图里的表达方式。</summary>
    public sealed class AuditFeatureViewRow
    {
        public string FeatureName { get; set; }
        public AuditFeatureKind Kind { get; set; }
        public List<AuditViewCoverage> Cells { get; private set; }

        public AuditFeatureViewRow()
        {
            FeatureName = "";
            Cells = new List<AuditViewCoverage>();
        }
    }

    /// <summary>只读视图规划结果；不包含任何工程图对象。</summary>
    public sealed class AuditViewPlan
    {
        public string AxisName { get; set; }
        public double AxisLength { get; set; }
        public bool IsShaft { get; set; }
        public List<AuditViewCandidate> Views { get; private set; }
        public List<AuditFeatureViewRow> Rows { get; private set; }
        public List<string> Recommended { get; private set; }
        public List<string> Gaps { get; private set; }
        public List<string> Notes { get; private set; }

        public AuditViewPlan()
        {
            AxisName = "";
            Views = new List<AuditViewCandidate>();
            Rows = new List<AuditFeatureViewRow>();
            Recommended = new List<string>();
            Gaps = new List<string>();
            Notes = new List<string>();
        }
    }
}
