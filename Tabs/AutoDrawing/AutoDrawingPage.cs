using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using ConvenientToolbox.Addin;
using ConvenientToolbox.UI;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 自动出图的第一阶段页面：只读扫描当前零件，列出特征和参数台账。
    /// 本页不创建工程图、不保存、不修改模型。
    /// </summary>
    public class AutoDrawingPage : UserControl
    {
        private const int MaxReportFeatures = 300;
        private const int MaxReviewItems = 100;

        private readonly IToolboxHost _host;

        private UiButton _btnScan;
        private UiButton _btnPreview;
        private Label _lblStatus;
        private TextBox _txtResult;
        private PartAuditResult _lastResult;
        private bool _running;

        public AutoDrawingPage(IToolboxHost host)
        {
            _host = host;
            DoubleBuffered = true;
            BackColor = Theme.AppBg;
            Font = Theme.Body;
            BuildLayout();
        }

        private void BuildLayout()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Theme.AppBg;
            root.Padding = new Padding(22, 16, 22, 12);
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            TableLayoutPanel header = new TableLayoutPanel();
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0);
            header.ColumnCount = 3;
            header.RowCount = 1;
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            TableLayoutPanel titleBlock = new TableLayoutPanel();
            titleBlock.Dock = DockStyle.Fill;
            titleBlock.Margin = new Padding(0);
            titleBlock.ColumnCount = 1;
            titleBlock.RowCount = 2;
            titleBlock.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            titleBlock.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label();
            title.Text = "自动出图 · 扫描与主视图预览";
            title.Dock = DockStyle.Fill;
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.TextAlign = ContentAlignment.MiddleLeft;

            Label hint = new Label();
            hint.Text = "先扫描特征和参数；需要时生成一张临时主视图检查方向。临时工程图不会自动保存，也不修改模型。";
            hint.Dock = DockStyle.Fill;
            hint.Font = Theme.Body;
            hint.ForeColor = Theme.TextSecondary;
            hint.TextAlign = ContentAlignment.TopLeft;

            titleBlock.Controls.Add(title, 0, 0);
            titleBlock.Controls.Add(hint, 0, 1);

            _btnScan = new UiButton();
            _btnScan.Text = "扫描当前零件";
            _btnScan.Style = UiButtonStyle.Primary;
            _btnScan.Size = new Size(142, 36);
            _btnScan.Anchor = AnchorStyles.Right;
            _btnScan.Margin = new Padding(12, 10, 8, 0);
            _btnScan.Click += delegate { RunAudit(); };

            _btnPreview = new UiButton();
            _btnPreview.Text = "生成临时主视图";
            _btnPreview.Style = UiButtonStyle.Secondary;
            _btnPreview.Size = new Size(160, 36);
            _btnPreview.Anchor = AnchorStyles.Right;
            _btnPreview.Margin = new Padding(0, 10, 0, 0);
            _btnPreview.Enabled = false;
            _btnPreview.Click += delegate { RunPreview(); };

            header.Controls.Add(titleBlock, 0, 0);
            header.Controls.Add(_btnScan, 1, 0);
            header.Controls.Add(_btnPreview, 2, 0);

            _lblStatus = new Label();
            _lblStatus.Dock = DockStyle.Fill;
            _lblStatus.Font = Theme.BodyBold;
            _lblStatus.ForeColor = Theme.TextMuted;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.Text = "请先打开一个 .SLDPRT，然后点击「扫描当前零件」；扫描成功后才能生成临时主视图。";

            _txtResult = new TextBox();
            _txtResult.Dock = DockStyle.Fill;
            _txtResult.Multiline = true;
            _txtResult.ReadOnly = true;
            _txtResult.ScrollBars = ScrollBars.Both;
            _txtResult.WordWrap = false;
            _txtResult.BorderStyle = BorderStyle.FixedSingle;
            _txtResult.BackColor = Color.White;
            _txtResult.ForeColor = Theme.Text;
            _txtResult.Font = Theme.Body;

            root.Controls.Add(header, 0, 0);
            root.Controls.Add(_lblStatus, 0, 1);
            root.Controls.Add(_txtResult, 0, 2);
            Controls.Add(root);
        }

        private void RunAudit()
        {
            if (_running) return;

            _running = true;
            _lastResult = null;
            _btnScan.Enabled = false;
            _btnPreview.Enabled = false;
            _btnScan.Text = "正在扫描…";
            _lblStatus.Text = "正在读取实体、特征树和特征参数，请稍候…";
            _lblStatus.ForeColor = Theme.TextSecondary;
            Cursor = Cursors.WaitCursor;
            Application.DoEvents();

            try
            {
                PartAuditResult result = PartAuditor.Audit(_host);
                int unknownCount = CountUnknown(result);
                int parameterCount = CountParameters(result);

                string report = BuildReport(result);
                string summary = BuildSummary(result);
                _txtResult.Text = report;
                _txtResult.Select(0, 0);
                _lastResult = result;
                _btnPreview.Enabled = result.Features.Count > 0;

                string saveError;
                bool saved = TrySaveReport(report, summary, out saveError);

                _lblStatus.Text = "扫描完成：" + result.Features.Count + " 个特征，" +
                                  parameterCount + " 个参数，待确认 " + unknownCount + " 个。" +
                                  (saved
                                      ? " 报告已自动保存；可点「生成临时主视图」检查方向。"
                                      : " 报告保存失败：" + saveError);
                _lblStatus.ForeColor = unknownCount > 0 || result.Features.Count == 0
                    ? Theme.Danger
                    : (result.Warnings.Count > 0 || !saved
                        ? Theme.TextSecondary
                        : Theme.Success);
            }
            catch (AuditException ex)
            {
                AddinLog.Write("自动出图 · 零件扫描异常：" + ex.Message);
                AddinLog.Detail(ex.ToString());

                _lblStatus.Text = "扫描已终止：" + ex.ChineseMessage;
                _lblStatus.ForeColor = Theme.Danger;
                MessageBox.Show(
                    FindForm(),
                    ex.ChineseMessage +
                    "\r\n\r\n错误码：" + ex.Code +
                    "\r\n阶段：" + ex.Stage +
                    "\r\n\r\n日志：" + AddinLog.FilePath,
                    "自动出图 · 零件扫描",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                AddinLog.Write("自动出图 · 未预期异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.ToString());

                _lblStatus.Text = "扫描已终止：发生未预期错误。";
                _lblStatus.ForeColor = Theme.Danger;
                MessageBox.Show(
                    FindForm(),
                    "扫描过程中发生未预期错误：" + ex.Message +
                    "\r\n\r\n详细信息已写入：" + AddinLog.FilePath,
                    "自动出图 · 零件扫描",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
                _btnScan.Text = "扫描当前零件";
                _btnScan.Enabled = true;
                _btnPreview.Enabled = _lastResult != null;
                _running = false;
            }
        }

        private void RunPreview()
        {
            if (_running || _lastResult == null) return;

            _running = true;
            _btnScan.Enabled = false;
            _btnPreview.Enabled = false;
            _btnPreview.Text = "正在生成…";
            _lblStatus.Text = "正在新建临时工程图并插入主视图，请稍候…";
            _lblStatus.ForeColor = Theme.TextSecondary;
            Cursor = Cursors.WaitCursor;
            Application.DoEvents();

            try
            {
                DrawingPreviewResult preview = DrawingBuilder.CreateMainView(_host.SwApp, _lastResult);

                _lblStatus.Text = preview.Message + " 工程图没有保存，看完直接关闭即可。";
                _lblStatus.ForeColor = Theme.Success;

                MessageBox.Show(
                    FindForm(),
                    preview.Message + "\r\n\r\n" +
                    "请检查：\r\n" +
                    "1. 支撑杆是不是横着放；\r\n" +
                    "2. 轴线是不是水平。\r\n\r\n" +
                    "这张工程图没有保存，看完不要点保存，直接关闭工程图窗口。",
                    "自动出图 · 临时主视图",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (AuditException ex)
            {
                AddinLog.Write("自动出图 · 生成临时主视图异常：" + ex.Message);
                AddinLog.Detail(ex.ToString());

                _lblStatus.Text = "生成主视图已终止：" + ex.ChineseMessage;
                _lblStatus.ForeColor = Theme.Danger;
                MessageBox.Show(
                    FindForm(),
                    ex.ChineseMessage +
                    "\r\n\r\n错误码：" + ex.Code +
                    "\r\n阶段：" + ex.Stage +
                    "\r\n\r\n日志：" + AddinLog.FilePath,
                    "自动出图 · 临时主视图",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                AddinLog.Write("自动出图 · 生成临时主视图未预期异常：" +
                               ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.ToString());

                _lblStatus.Text = "生成主视图已终止：发生未预期错误。";
                _lblStatus.ForeColor = Theme.Danger;
                MessageBox.Show(
                    FindForm(),
                    "生成临时主视图时发生未预期错误：" + ex.Message +
                    "\r\n\r\n详细信息已写入：" + AddinLog.FilePath,
                    "自动出图 · 临时主视图",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
                _btnPreview.Text = "生成临时主视图";
                _btnScan.Enabled = true;
                _btnPreview.Enabled = _lastResult != null;
                _running = false;
            }
        }

        private static string BuildSummary(PartAuditResult result)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("=== 扫描摘要 ===");
            sb.AppendLine("扫描器版本：" + SafeText(result.ScannerVersion));
            sb.AppendLine("零件：" + SafeText(result.DocumentTitle));
            sb.AppendLine("路径：" + (string.IsNullOrEmpty(result.ModelPath)
                ? "（尚未保存）"
                : result.ModelPath));
            sb.AppendLine("特征：" + result.Features.Count +
                          "，参数：" + CountParameters(result) +
                          "，待确认：" + CountUnknown(result));
            sb.AppendLine();

            AppendFeatureSummary(sb, result);
            sb.AppendLine();

            AppendViewPlanSummary(sb, result);
            sb.AppendLine();

            sb.AppendLine();
            sb.AppendLine();
            sb.Append(result.Portrait == null ? "=== 零件画像 ===（未生成）" : result.Portrait.ToText());
            AppendUnknownList(sb, result);

            return sb.ToString();
        }

        private static bool TrySaveReport(string report, string summary, out string error)
        {
            error = "";

            try
            {
                string folder = AddinLog.Folder;
                File.WriteAllText(
                    Path.Combine(folder, "auto-drawing-report.txt"),
                    report, new UTF8Encoding(false));
                File.WriteAllText(
                    Path.Combine(folder, "auto-drawing-summary.txt"),
                    summary, new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                AddinLog.Write("自动出图 · 保存扫描报告失败：" + ex.Message);
                return false;
            }
        }

        private static string BuildReport(PartAuditResult result)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("=== 零件信息 ===");
            sb.AppendLine("文档标题：" + SafeText(result.DocumentTitle));
            sb.AppendLine("扫描器版本：" + SafeText(result.ScannerVersion));
            sb.AppendLine("文件路径：" + (string.IsNullOrEmpty(result.ModelPath)
                ? "（尚未保存）"
                : result.ModelPath));
            sb.AppendLine("SolidWorks 版本：" + SafeText(result.SolidWorksRevision));
            sb.AppendLine("配置数量：" + result.ConfigurationCount +
                          (result.ConfigurationCount > 1 ? "（只扫描当前活动配置）" : ""));
            sb.AppendLine("实体数量：" + result.BodyCount);
            sb.AppendLine("表面总数：" + result.FaceCount);
            sb.AppendLine("外形尺寸：" + Mm(result.SizeX) + " × " + Mm(result.SizeY) +
                          " × " + Mm(result.SizeZ) + " mm");
            sb.AppendLine();

            AppendFeatureSummary(sb, result);
            sb.AppendLine();

            sb.AppendLine("=== 特征与参数台账 ===");
            if (result.Features.Count == 0)
            {
                sb.AppendLine("没有识别到可记录的加工特征。");
            }
            else
            {
                int shown = Math.Min(MaxReportFeatures, result.Features.Count);
                for (int i = 0; i < shown; i++)
                {
                    AuditedFeature feature = result.Features[i];

                    sb.AppendLine(
                        (i + 1) + ". " + SafeText(feature.Name) +
                        " | " + FeatureKindText(feature.Kind) +
                        " | 类型=" + SafeText(feature.TypeName) +
                        " | 面=" + feature.FaceCount +
                        " | 圆柱面=" + feature.CylindricalFaceCount +
                        (feature.IsBaseFeature ? " | 基础特征" : "") +
                        (feature.Suppressed ? " | 已压缩" : "") +
                        (feature.ErrorCode != 0 ? " | 错误码=" + feature.ErrorCode : ""));

                    foreach (string warning in feature.Warnings)
                    {
                        sb.AppendLine("   ! " + warning);
                    }

                    if (feature.Parameters.Count == 0)
                    {
                        sb.AppendLine("   （没有参数记录）");
                    }
                    else
                    {
                        foreach (AuditParameter parameter in feature.Parameters)
                        {
                            string unit = string.IsNullOrEmpty(parameter.Unit)
                                ? ""
                                : " " + parameter.Unit;
                            string note = string.IsNullOrEmpty(parameter.Note)
                                ? ""
                                : "  // " + parameter.Note;

                            sb.AppendLine(
                                "   · " + parameter.Name + " = " +
                                SafeText(parameter.Value) + unit +
                                " [" + ActionText(parameter.Action) + "]" + note);
                        }
                    }
                }

                if (result.Features.Count > shown)
                {
                    sb.AppendLine("……其余 " + (result.Features.Count - shown) + " 个特征未显示。");
                }
            }
            sb.AppendLine();

            AppendViewPlan(sb, result);
            sb.AppendLine();

            // 用户反馈：画像只写进了 summary，主报告里看不到。
            // 画像必须和扫描报告放在一起，否则「先看懂零件再标注」走不到人眼前。
            sb.Append(result.Portrait == null
                ? "=== 零件画像 ===（未生成：扫描器没有回填 Portrait）" + Environment.NewLine
                : result.Portrait.ToText());
            sb.AppendLine();

            AppendLedgerSummary(sb, result);
            sb.AppendLine();

            AppendUnknownList(sb, result);
            sb.AppendLine();

            sb.AppendLine("=== 提醒 ===");
            if (result.Warnings.Count == 0)
            {
                sb.AppendLine("无。");
            }
            else
            {
                foreach (string warning in result.Warnings)
                {
                    sb.AppendLine("· " + warning);
                }
            }
            sb.AppendLine();

            sb.AppendLine("=== 说明 ===");
            sb.AppendLine("尺寸 = 需要在工程图上标尺寸；注释 = 可用技术要求/孔表/规格表达；");
            sb.AppendLine("派生 = 可由其它尺寸推导；待确认 = 当前版本无法判断，必须人工确认。");
            sb.AppendLine("特征分类是基于类型名和几何的近似结果，最终以人工确认为准。");
            sb.AppendLine("扫描只读取模型；「生成临时主视图」会新建一张不保存的临时工程图，不修改模型。");

            return sb.ToString();
        }

        private static void AppendFeatureSummary(StringBuilder sb, PartAuditResult result)
        {
            int extrude = 0;
            int revolve = 0;
            int cut = 0;
            int cutHole = 0;
            int cavity = 0;
            int fillet = 0;
            int chamfer = 0;
            int pattern = 0;
            int thread = 0;
            int sheetMetal = 0;
            int bend = 0;
            int other = 0;

            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) continue;

                switch (feature.Kind)
                {
                    case AuditFeatureKind.Extrude: extrude++; break;
                    case AuditFeatureKind.Revolve: revolve++; break;
                    case AuditFeatureKind.Cut: cut++; break;
                    case AuditFeatureKind.CutHole: cutHole++; break;
                    case AuditFeatureKind.Cavity: cavity++; break;
                    case AuditFeatureKind.Fillet: fillet++; break;
                    case AuditFeatureKind.Chamfer: chamfer++; break;
                    case AuditFeatureKind.Pattern: pattern++; break;
                    case AuditFeatureKind.Thread: thread++; break;
                    case AuditFeatureKind.SheetMetal: sheetMetal++; break;
                    case AuditFeatureKind.SheetMetalBend: bend++; break;
                    default: other++; break;
                }
            }

            sb.AppendLine("=== 特征统计 ===");
            sb.AppendLine("识别特征：" + result.Features.Count +
                          "（已压缩 " + CountSuppressed(result) + "）");
            sb.AppendLine("跳过（草图/基准/文件夹等）：" + result.SkippedFeatureCount);
            sb.AppendLine("拉伸：" + extrude + "　旋转：" + revolve + "　切除：" + cut +
                          "　切除孔：" + cutHole + "　腔体：" + cavity);
            sb.AppendLine("圆角：" + fillet + "　倒角：" + chamfer + "　螺纹：" + thread +
                          "　阵列：" + pattern + "　钣金：" + sheetMetal +
                          "　折弯：" + bend + "　其它：" + other);
        }

        private static void AppendViewPlanSummary(StringBuilder sb, PartAuditResult result)
        {
            sb.AppendLine("=== 视图规划摘要 ===");

            AuditViewPlan plan = result.ViewPlan;
            if (plan == null)
            {
                sb.AppendLine("未生成。");
                return;
            }

            sb.AppendLine("轴向：" + plan.AxisName + "（" + Mm(plan.AxisLength) +
                          " mm），轴类：" + (plan.IsShaft ? "是" : "否"));
            sb.AppendLine("推荐视图：" + RecommendedText(plan));

            if (plan.Gaps.Count == 0)
            {
                sb.AppendLine("覆盖缺口：无");
            }
            else
            {
                sb.AppendLine("覆盖缺口：" + string.Join("、", plan.Gaps.ToArray()));
            }
        }

        private static void AppendViewPlan(StringBuilder sb, PartAuditResult result)
        {
            sb.AppendLine("=== 视图规划（只读） ===");

            AuditViewPlan plan = result.ViewPlan;
            if (plan == null)
            {
                sb.AppendLine("未生成视图规划。");
                return;
            }

            sb.AppendLine("零件轴向：" + plan.AxisName + "，长度 " +
                          Mm(plan.AxisLength) + " mm；判断：" +
                          (plan.IsShaft ? "轴类/回转件" : "板类/一般零件"));
            sb.AppendLine();

            sb.AppendLine("候选视图：");
            foreach (AuditViewCandidate view in plan.Views)
            {
                string line = "· " + view.Key + " " + view.Name +
                              " | 视线 " + ViewPlanner.DirectionText(view.DirX, view.DirY, view.DirZ) +
                              "，上方向 " + ViewPlanner.DirectionText(view.UpX, view.UpY, view.UpZ);

                if (view.IsSection)
                {
                    line += " | 剖切面法向 " +
                            ViewPlanner.DirectionText(view.NormalX, view.NormalY, view.NormalZ) +
                            "，过点 (" + Mm(view.PointX) + ", " + Mm(view.PointY) +
                            ", " + Mm(view.PointZ) + ")";
                }

                line += " | " + view.Purpose;
                sb.AppendLine(line);
            }

            sb.AppendLine();
            sb.AppendLine("推荐组合：" + RecommendedText(plan));
            sb.AppendLine();

            sb.AppendLine("覆盖矩阵：");
            sb.Append("特征");
            foreach (AuditViewCandidate view in plan.Views)
            {
                sb.Append(" | " + view.Key);
            }
            sb.AppendLine();

            foreach (AuditFeatureViewRow row in plan.Rows)
            {
                sb.Append(TrimFeatureName(row.FeatureName));

                foreach (AuditViewCoverage cell in row.Cells)
                {
                    sb.Append(" | " + CoverageSymbol(cell.Coverage));
                }

                sb.AppendLine();
            }

            sb.AppendLine("图例：● 可见  ○ 虚线/隐藏  ◐ 剖视  ◎ 引出/局部  — 不覆盖");
            sb.AppendLine();

            if (plan.Gaps.Count > 0)
            {
                sb.AppendLine("覆盖缺口：" + string.Join("、", plan.Gaps.ToArray()));
            }
            else
            {
                sb.AppendLine("覆盖缺口：无。");
            }

            sb.AppendLine("说明：");
            foreach (string note in plan.Notes)
            {
                sb.AppendLine("· " + note);
            }
        }

        private static string RecommendedText(AuditViewPlan plan)
        {
            List<string> names = new List<string>();

            foreach (string key in plan.Recommended)
            {
                string name = ViewName(plan, key);
                if (!string.IsNullOrEmpty(name))
                {
                    names.Add(name);
                }
            }

            return names.Count == 0 ? "无" : string.Join(" + ", names.ToArray());
        }

        private static string ViewName(AuditViewPlan plan, string key)
        {
            foreach (AuditViewCandidate view in plan.Views)
            {
                if (string.Equals(view.Key, key, StringComparison.Ordinal))
                {
                    return view.Name;
                }
            }

            return key;
        }

        private static string CoverageSymbol(ViewCoverage coverage)
        {
            switch (coverage)
            {
                case ViewCoverage.Visible: return "●";
                case ViewCoverage.Hidden: return "○";
                case ViewCoverage.Section: return "◐";
                case ViewCoverage.Callout: return "◎";
                default: return "—";
            }
        }

        private static string TrimFeatureName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            return name.Length <= 18 ? name : name.Substring(0, 18) + "…";
        }

        private static void AppendLedgerSummary(StringBuilder sb, PartAuditResult result)
        {
            int dimension = 0;
            int note = 0;
            int derived = 0;
            int unknown = 0;

            foreach (AuditedFeature feature in result.Features)
            {
                foreach (AuditParameter parameter in feature.Parameters)
                {
                    switch (parameter.Action)
                    {
                        case LedgerAction.Dimension: dimension++; break;
                        case LedgerAction.Note: note++; break;
                        case LedgerAction.Derived: derived++; break;
                        default: unknown++; break;
                    }
                }
            }

            sb.AppendLine("=== 台账汇总 ===");
            sb.AppendLine("需要尺寸：" + dimension + " 项");
            sb.AppendLine("可用注释/孔表/规格：" + note + " 项");
            sb.AppendLine("可由其它尺寸推导：" + derived + " 项");
            sb.AppendLine("待人工确认：" + unknown + " 项");
        }

        private static void AppendUnknownList(StringBuilder sb, PartAuditResult result)
        {
            sb.AppendLine("=== 待确认清单 ===");

            int total = 0;
            int shown = 0;

            foreach (AuditedFeature feature in result.Features)
            {
                foreach (AuditParameter parameter in feature.Parameters)
                {
                    if (parameter.Action != LedgerAction.Unknown) continue;

                    total++;
                    if (shown >= MaxReviewItems) continue;

                    sb.AppendLine("· " + SafeText(feature.Name) + " / " +
                                  parameter.Name + "：" +
                                  SafeText(parameter.Note));
                    shown++;
                }
            }

            if (total == 0)
            {
                sb.AppendLine("没有待确认项；当前版本能读到的参数都已给出处理建议。");
            }
            else
            {
                if (total > shown)
                {
                    sb.AppendLine("……其余 " + (total - shown) + " 项未显示。");
                }

                sb.AppendLine();
                sb.AppendLine("注意：这份清单只覆盖“扫描层能判断的参数”；");
                sb.AppendLine("“视图有没有表达、尺寸有没有标全”要到下一阶段用覆盖校验器检查。");
            }
        }

        private static int CountParameters(PartAuditResult result)
        {
            int count = 0;
            foreach (AuditedFeature feature in result.Features)
            {
                count += feature.Parameters.Count;
            }
            return count;
        }

        private static int CountUnknown(PartAuditResult result)
        {
            int count = 0;
            foreach (AuditedFeature feature in result.Features)
            {
                foreach (AuditParameter parameter in feature.Parameters)
                {
                    if (parameter.Action == LedgerAction.Unknown) count++;
                }
            }
            return count;
        }

        private static int CountSuppressed(PartAuditResult result)
        {
            int count = 0;
            foreach (AuditedFeature feature in result.Features)
            {
                if (feature.Suppressed) count++;
            }
            return count;
        }

        private static string FeatureKindText(AuditFeatureKind kind)
        {
            switch (kind)
            {
                case AuditFeatureKind.Extrude: return "拉伸";
                case AuditFeatureKind.Revolve: return "旋转";
                case AuditFeatureKind.Cut: return "切除";
                case AuditFeatureKind.CutHole: return "切除孔/圆柱切除";
                case AuditFeatureKind.Cavity: return "腔体";
                case AuditFeatureKind.Fillet: return "圆角";
                case AuditFeatureKind.Chamfer: return "倒角";
                case AuditFeatureKind.Pattern: return "阵列/镜像";
                case AuditFeatureKind.Thread: return "螺纹";
                case AuditFeatureKind.SheetMetal: return "钣金";
                case AuditFeatureKind.SheetMetalBend: return "钣金折弯";
                default: return "其它";
            }
        }

        private static string ActionText(LedgerAction action)
        {
            switch (action)
            {
                case LedgerAction.Dimension: return "尺寸";
                case LedgerAction.Note: return "注释";
                case LedgerAction.Derived: return "派生";
                default: return "待确认";
            }
        }

        private static string Mm(double meters)
        {
            return (meters * 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string SafeText(string value)
        {
            return string.IsNullOrEmpty(value) ? "—" : value;
        }
    }
}
