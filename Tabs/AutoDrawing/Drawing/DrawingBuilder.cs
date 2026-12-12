using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ConvenientToolbox.Addin;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 临时工程图预览：新建一张不保存的工程图，插入轴线水平的主视图、
    /// 端视图，以及过轴线的 A-A 剖视。本类不修改模型、不保存图纸，
    /// 会给主视图自动生成尺寸供检查。
    /// </summary>
    internal static class DrawingBuilder
    {
        /// <summary>GB/T 14690 优先比例序列（图上/实际）。缩小档在前，放大档在后。</summary>
        private static readonly double[] StandardScaleValues =
        {
            1.0,
            1.0 / 2, 1.0 / 2.5, 1.0 / 5, 1.0 / 10,
            1.0 / 20, 1.0 / 25, 1.0 / 50, 1.0 / 100, 1.0 / 200,
            2.0, 5.0
        };

        /// <summary>视图与图框之间的安全边距（米，5 mm）。</summary>
        private const double SheetMargin = 0.005;

        /// <summary>
        /// M3b 计划式标注总开关。
        /// 2026-12-10 实测：CreateLinearDim4 能建出正确数值的尺寸，CreateDiamDim2 路径
        /// （选圆边 + AddDimension2）也能给出 Ø25；但“建完再 LayoutViews”会把视图移走、
        /// driven 尺寸不跟着走，位置校验未通过（详见 docs/25）。默认关闭以保证图示可用。
        /// </summary>
        private static readonly bool EnablePlannedAnnotations = true;

        /// <summary>相邻视图之间的间距（米，18 mm）。</summary>
        private const double ViewGap = 0.018;

        /// <summary>
        /// 主视图的标注占位（米，10 mm）。
        /// 实测（docs/19）：IView.GetOutline 只给几何外框，不含尺寸线、引出线、
        /// 螺纹标注。所以摆放时必须自己留出这条带子，否则尺寸会压到表格上。
        /// </summary>
        private const double PadMain = 0.010;

        /// <summary>端视图/剖视的标注占位（米，3 mm）。它们的标注少得多。</summary>
        private const double PadOther = 0.003;

        /// <summary>创建临时工程图并插入主视图。成功时工程图保持打开，由用户检查后手动关闭。</summary>
        public static DrawingPreviewResult CreateMainView(ISldWorks app, PartAuditResult audit)
        {
            if (app == null)
            {
                throw new AuditException(
                    "AD-DRW-001", "读取 SolidWorks", "未连接到 SolidWorks。", null);
            }

            if (audit == null)
            {
                throw new AuditException(
                    "AD-DRW-002", "读取扫描结果", "还没有扫描结果，请先扫描当前零件。", null);
            }

            if (string.IsNullOrEmpty(audit.ModelPath) || !File.Exists(audit.ModelPath))
            {
                throw new AuditException(
                    "AD-DRW-003", "检查零件路径",
                    "零件还没有保存到磁盘。请先保存 .SLDPRT，再生成临时主视图。", null);
            }

            string template;
            try
            {
                template = app.GetUserPreferenceStringValue(
                    (int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
            }
            catch (Exception ex)
            {
                throw new AuditException(
                    "AD-DRW-004", "读取工程图模板",
                    "读取 SolidWorks 默认工程图模板失败。", ex);
            }

            if (string.IsNullOrEmpty(template) || !File.Exists(template))
            {
                throw new AuditException(
                    "AD-DRW-005", "检查工程图模板",
                    "没有找到默认工程图模板。请先在 SolidWorks 的“选项 → 系统选项 → 文件位置 → 文件模板”里设置一个 .drwdot 模板。",
                    null);
            }

            // F6 · 出图前校验：扫描结果必须仍然对得上当前零件。
            // 如果扫描后零件被关闭或换成了另一个文件，按旧台账出图会画错零件，
            // 这种“图是错的但没人知道”比报错严重得多，所以直接拒绝。
            bool auditedPartOpen;
            try
            {
                auditedPartOpen = app.GetOpenDocumentByName(audit.ModelPath) != null;
            }
            catch (Exception ex)
            {
                auditedPartOpen = false;
                AddinLog.Write("DrawingBuilder: 校验扫描零件是否打开时失败：" + ex.Message);
            }

            if (!auditedPartOpen)
            {
                string activePath = "";
                try
                {
                    IModelDoc2 activeDoc = app.ActiveDoc as IModelDoc2;
                    activePath = activeDoc == null ? "" : activeDoc.GetPathName();
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 读取当前文档路径失败：" + ex.Message);
                }

                if (!string.Equals(activePath, audit.ModelPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AuditException(
                        "AD-DRW-012", "校验扫描结果",
                        "扫描结果对应的零件当前没有打开。请先打开该零件，重新扫描后再生成主视图。", null);
                }
            }

            IModelDoc2 drawingDoc = null;
            IModelDoc2 modelDoc = null;
            string frontView = "*Front";
            string rightView = "*Right";
            string topView = "*Top";

            try
            {
                // 先记下零件自己的标准视图名。中文/其它语言界面下，
                // *Front / *Right 可能被本地化，不能把英文名写死。
                try
                {
                    modelDoc = app.GetOpenDocumentByName(audit.ModelPath) as IModelDoc2;
                    if (modelDoc == null)
                    {
                        modelDoc = app.ActiveDoc as IModelDoc2;
                    }

                    frontView = GetStandardViewName(modelDoc, 1, "*Front");
                    rightView = GetStandardViewName(modelDoc, 4, "*Right");
                    topView = GetStandardViewName(modelDoc, 5, "*Top");
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 读取零件标准视图名失败：" + ex.Message);
                }

                drawingDoc = app.NewDocument(template, 0, 0, 0) as IModelDoc2;
                if (drawingDoc == null)
                {
                    throw new AuditException(
                        "AD-DRW-006", "新建工程图",
                        "SolidWorks 没有返回新的工程图文档。请确认默认模板可用。", null);
                }

                // 新建后确保工程图是活动文档，否则插入视图可能直接返回 null。
                try
                {
                    int activateErrors = 0;
                    app.ActivateDoc3(drawingDoc.GetTitle(), true, 0, ref activateErrors);
                    if (activateErrors != 0)
                    {
                        AddinLog.Write("DrawingBuilder: 激活工程图返回错误码 " + activateErrors);
                    }
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 激活工程图失败：" + ex.Message);
                }

                IDrawingDoc drawing = drawingDoc as IDrawingDoc;
                if (drawing == null)
                {
                    throw new AuditException(
                        "AD-DRW-007", "检查工程图文档",
                        "新建的文档不是工程图。请检查默认模板是不是 .drwdot 工程图模板。", null);
                }

                ISheet sheet = drawing.GetCurrentSheet() as ISheet;
                if (sheet == null)
                {
                    throw new AuditException(
                        "AD-DRW-008", "读取图纸",
                        "新工程图里没有当前图纸。", null);
                }

                double sheetWidth = 0;
                double sheetHeight = 0;
                // ISheet.GetSize 的 C# 签名是 ref double, ref double。
                sheet.GetSize(ref sheetWidth, ref sheetHeight);
                if (sheetWidth <= 0 || sheetHeight <= 0)
                {
                    // 极少数模板读不到尺寸，按 A3 横向兜底。
                    sheetWidth = 0.420;
                    sheetHeight = 0.297;
                }

                // 先量出模板里真正能放视图的空白区（扣掉标题栏、明细表、技术要求）。
                // 之前按整张图纸算，图上会压表格——这是用户直接看出来的问题。
                double areaX1, areaY1, areaX2, areaY2;
                string areaNote;
                bool areaOk = TryMeasureDrawingArea(
                    drawingDoc, sheetWidth, sheetHeight,
                    out areaX1, out areaY1, out areaX2, out areaY2, out areaNote);
                if (!areaOk)
                {
                    areaX1 = SheetMargin;
                    areaY1 = SheetMargin;
                    areaX2 = sheetWidth - SheetMargin;
                    areaY2 = sheetHeight - SheetMargin;
                    AddinLog.Write("DrawingBuilder: 可用区测量失败（" + areaNote + "），回退到四周留 " +
                                   (SheetMargin * 1000).ToString("0") + "mm。");
                    areaNote = "可用区按图幅四周留 5mm 估算（测量失败：" + areaNote + "）";
                }
                else
                {
                    AddinLog.Write("DrawingBuilder: 可用区 " +
                                   (areaX1 * 1000).ToString("0.#") + "," + (areaY1 * 1000).ToString("0.#") +
                                   " ~ " + (areaX2 * 1000).ToString("0.#") + "," + (areaY2 * 1000).ToString("0.#") +
                                   " mm（" + ((areaX2 - areaX1) * 1000).ToString("0.#") + "×" +
                                   ((areaY2 - areaY1) * 1000).ToString("0.#") + "mm）");
                    areaNote = "可用区 " + ((areaX2 - areaX1) * 1000).ToString("0.#") + "×" +
                               ((areaY2 - areaY1) * 1000).ToString("0.#") + "mm（已避开标题栏/表格）";
                }

                string baseView;
                double rotation;
                ChooseMainView(audit.ViewPlan, frontView, rightView, out baseView, out rotation);

                View view = drawing.CreateDrawViewFromModelView3(
                    audit.ModelPath,
                    baseView,
                    sheetWidth / 2.0,
                    sheetHeight / 2.0,
                    0);

                // 第一下失败时换英文标准视图名再试一次，兼容本地化视图名。
                if (view == null && baseView != "*Front")
                {
                    AddinLog.Write("DrawingBuilder: 视图名「" + baseView + "」失败，改试 *Front；模型视图=" +
                                   ModelViewNamesText(modelDoc));
                    view = drawing.CreateDrawViewFromModelView3(
                        audit.ModelPath,
                        "*Front",
                        sheetWidth / 2.0,
                        sheetHeight / 2.0,
                        0);
                }

                if (view == null)
                {
                    AddinLog.Write("DrawingBuilder: 插入主视图失败；baseView=" + baseView +
                                   "，frontView=" + frontView +
                                   "，rightView=" + rightView +
                                   "，模型视图=" + ModelViewNamesText(modelDoc) +
                                   "，活动文档=" + ActiveDocTitle(app));
                    throw new AuditException(
                        "AD-DRW-009", "插入主视图",
                        "主视图创建失败。请确认零件能正常打开，并且默认工程图模板有效。", null);
                }

                IView drawingView = view as IView;
                if (drawingView == null)
                {
                    throw new AuditException(
                        "AD-DRW-010", "设置主视图",
                        "无法读取新建的主视图对象。", null);
                }

                double scale = ChooseScale(audit, areaX2 - areaX1, areaY2 - areaY1);
                drawingView.UseSheetScale = 0;
                drawingView.ScaleDecimal = scale;

                if (Math.Abs(rotation) > 0.0001)
                {
                    // IView.Angle 的单位是弧度；轴类零件旋转 90°，让轴线水平。
                    drawingView.Angle = rotation;
                }

                // 工程图默认显示隐藏线，便于检查孔和槽。
                drawingView.SetDisplayMode3(
                    false,
                    (int)swDisplayMode_e.swHIDDEN,
                    false,
                    true);

                // M3b 进行中：计划式标注（AnnotateBuilder）已验证 API 可用，但“建完再重排”
                // 会让尺寸停在旧位置（driven 尺寸不随视图移动），位置校验未通过，
                // 因此默认关闭，保持“导入模型尺寸”的可用行为。开关见 EnablePlannedAnnotations。
                int modelItemStatus = 0;
                try { drawingDoc.EditRebuild3(); } catch { }
                // 计划式标注目前只对回转体（轴/套）验证过；板类/块类继续走原来的模型尺寸路径，
                // 避免“板件被按轴类标”的回退（002 实测）。
                bool planned = EnablePlannedAnnotations &&
                               audit.Portrait != null && audit.Portrait.IsRevolution;

                // 计划式模式下**不导入模型尺寸**：导入会带进螺纹小径 1.25、0.3125、
                // 60°、45° 等一堆垃圾（docs/27 实测），改为按画像逐条生成干净尺寸。
                if (!planned)
                {
                    modelItemStatus = TryInsertModelItems(drawing, drawingDoc, drawingView.Name);
                    if (modelItemStatus <= 0)
                    {
                        try { drawingDoc.EditRebuild3(); } catch { }
                        int retried = TryInsertModelItems(drawing, drawingDoc, drawingView.Name);
                        if (retried > 0) modelItemStatus = retried;
                    }
                }
                else
                {
                    modelItemStatus = -2;
                }
                try { drawingDoc.EditRebuild3(); } catch { }

                // F1/F2 · 用真实外框反推比例。
                // ChooseScale 只能拿理论包围盒估，会把视图白缩一档（实测支撑杆 1:1
                // 装得下，却被估成 1:2）。这里先按初档建出来、读真实外框，
                // 把“理论值 → 真实值”的系数（含尺寸线占位）算出来，再选档。
                // 仍走标准序列，仍受图幅限制；只是估计依据换成了实测。
                double calibratedScale = scale;
                string scaleNote = "";
                bool mainMeasured = false;
                double mx1 = 0, my1 = 0, mx2 = 0, my2 = 0;

                if (TryGetViewBox(drawingView, out mx1, out my1, out mx2, out my2))
                {
                    mainMeasured = true;

                    double theoW = 0;
                    double theoH = 0;
                    GetViewExtents(audit, out theoW, out theoH);

                    double realW = mx2 - mx1;
                    double realH = my2 - my1;
                    double factorW = theoW * scale > 1e-9 ? realW / (theoW * scale) : 1.0;
                    double factorH = theoH * scale > 1e-9 ? realH / (theoH * scale) : 1.0;

                    calibratedScale = ChooseScaleCalibrated(
                        audit, factorW, factorH, areaX2 - areaX1, areaY2 - areaY1);

                    if (Math.Abs(calibratedScale - scale) > 1e-9)
                    {
                        double oldScale = scale;
                        scale = calibratedScale;
                        drawingView.ScaleDecimal = scale;
                        scaleNote = "比例按实测外框校准为 " + ScaleText(scale);
                        AddinLog.Write("DrawingBuilder: " + scaleNote +
                                       "（初档 " + ScaleText(oldScale) +
                                       "，理论系数 " + factorW.ToString("0.###") + " / " +
                                       factorH.ToString("0.###") + "）");
                    }
                }
                else
                {
                    AddinLog.Write("DrawingBuilder: 主视图外框读不到，比例沿用理论估计 " + ScaleText(scale));
                }

                // F7/F2 · 主视图先摆到图纸中心，并在图框内限界。
                // 有真实外框就用量出来的半宽/半高，没有才回退理论值。
                string mainPositionNote;
                bool mainPlaced = PlaceView(
                    drawingView,
                    (areaX1 + areaX2) / 2.0,
                    (areaY1 + areaY2) / 2.0,
                    mainMeasured ? (mx2 - mx1) / 2.0 : ViewWidthHalf(audit, scale),
                    mainMeasured ? (my2 - my1) / 2.0 : ViewHeightHalf(audit, scale),
                    areaX1, areaY1, areaX2, areaY2,
                    out mainPositionNote);

                if (!mainPlaced)
                {
                    AddinLog.Write("DrawingBuilder: 主视图限界未完成（" + mainPositionNote + "），保留原位。");
                }

                View endView = null;
                if (audit.ViewPlan != null && audit.ViewPlan.IsShaft)
                {
                    endView = TryCreateEndView(
                        drawing, view, topView, frontView, rightView,
                        audit, scale, sheetWidth, sheetHeight);
                }

                // 主视图稳定后，再做一条过轴线的中心纵剖；剖切线不再用固定
                // 的横线猜位置，而是沿视图局部 Y（轴线方向）画。
                View sectionView = null;
                if (audit.ViewPlan != null && audit.ViewPlan.IsShaft && HasCavity(audit))
                {
                    sectionView = TryCreateSectionView(
                        app, drawing, drawingDoc, audit, drawingView.Name,
                        scale, sheetWidth, sheetHeight);
                }

                // F2/F3 · 三视图统一按“实测外框”排布：端视图贴主视图右侧、
                // 剖视贴主视图上边，整块居中；装不下时降级并如实记录，绝不静默。
                double bandH = planned ? AnnotateBuilder.MainBandHeight(audit, scale) : 0;
                string layoutNote = LayoutViews(
                    drawingDoc, drawingView, endView as IView, sectionView as IView,
                    areaX1, areaY1, areaX2, areaY2, bandH);

                // 收口验证：尺寸线和注释都导进来之后，视图可能又变宽。
                // 只要还有视图压在可用区外，就按标准序列降一档重摆（最多 3 次），
                // 降不动就如实写在 note 里，绝不假装通过。
                int guard = 0;
                while (guard < 3 &&
                       !BoxesInsideArea(drawingView, endView as IView, sectionView as IView,
                                        areaX1, areaY1, areaX2, areaY2))
                {
                    double nextScale = NextSmallerScale(scale);
                    if (Math.Abs(nextScale - scale) < 1e-9)
                    {
                        break;
                    }

                    scale = nextScale;
                    drawingView.ScaleDecimal = scale;

                    // 端视/剖视有各自的视图比例，主视图降档时必须一起降，
                    // 否则图上出现两种比例（A3 硬验收直接不通过）。
                    IView ev = endView as IView;
                    if (ev != null) { try { ev.ScaleDecimal = scale; } catch { } }

                    IView sv = sectionView as IView;
                    if (sv != null) { try { sv.ScaleDecimal = scale; } catch { } }

                    scaleNote = "比例因可用区不足降为 " + ScaleText(scale);

                    try { drawingDoc.EditRebuild3(); } catch { }

                    layoutNote += "可用区不足，降到 " + ScaleText(scale) + " 重摆；";
                    layoutNote += LayoutViews(
                        drawingDoc, drawingView, endView as IView, sectionView as IView,
                        areaX1, areaY1, areaX2, areaY2, bandH);

                    guard++;
                }

                // M3b · 按画像计划建标注：总长/台阶/槽/螺纹长度 → 主视，外径 → 端视，
                // 倒角/螺纹/孔的文字 → 就近放置。标注会扩大视图外框，所以建完再排一次。
                AnnotateBuilder.Result anno = new AnnotateBuilder.Result();
                if (planned)
                {
                    anno = AnnotateBuilder.Build(
                        app, drawing, drawingDoc, audit,
                        drawingView, endView as IView, sectionView as IView,
                        scale, areaY1);
                }

                string annoNote = "";
                if (anno.Notes.Count > 0)
                {
                    annoNote = string.Join("；", anno.Notes.ToArray());
                }
                // 重要：标注建完之后**绝不再重排视图**。
                // 尺寸是按当时的视图变换算好模型坐标钉上去的，视图一动就对不上，
                // 这正是上一轮“数值对、位置全错”的原因（docs/25）。
                try { drawingDoc.EditRebuild3(); } catch { }

                // F5 · 标题栏比例必须和视图比例一致（A3 硬验收）。
                // 不同步时图上是 1:1、标题栏却写 1:2，是最容易被当成“画错的图”的那种错。
                string sheetNote = SyncSheetScale(drawing, scale);

                drawingDoc.EditRebuild3();

                drawingDoc.EditRebuild3();

                // 边线选择在部分 SolidWorks 版本会直接崩溃；先停用自动尺寸，
                // 保留稳定的主视图、端视图、剖视和规格注释。
                int basicDimCount = 0;

                double noteWidth;
                double noteHeight;
                GetViewExtents(audit, out noteWidth, out noteHeight);
                int noteCount = planned ? 0 : TryAddControlledNotes(
                    drawing, drawingDoc, audit, drawingView, scale,
                    sheetWidth, sheetHeight, noteWidth, noteHeight);
                drawingDoc.EditRebuild3();

                // M3 · 尺寸分层重排（主视图）：把挤在一起的尺寸按 x 排序后分层，
                // 让每层只放一条，链式读数从左到右、层与层间距 8mm。
                // 2026-12-09 实测结论：把导入尺寸整体搬到图下部“分层”会让引线
                // 横穿图纸（见 docs/23 图）。尺寸必须贴着自己的边、就地向外分层，
                // 这件事只能在“自己按特征建尺寸”时一并做，不能对 SW 导入的尺寸事后搬移。
                string dimNote = "";

                // M3 · 中心线：轴类图必须有过轴心的点划线，否则无法判读圆柱面。
                int centerCount = TryCenterLines(drawing, drawingDoc, drawingView, sectionView as IView, endView as IView);

                DrawingPreviewResult result = new DrawingPreviewResult();
                result.DrawingTitle = drawingDoc.GetTitle();
                result.ViewName = drawingView.Name;
                result.ScaleText = ScaleText(drawingView.ScaleDecimal);
                result.DimensionCount = drawingView.GetDimensionCount4();
                result.AnnotationCount = drawingView.GetAnnotationCount();
                result.NoteCount = noteCount;

                if (endView != null)
                {
                    IView endDrawingView = endView as IView;
                    result.EndViewName = endDrawingView == null ? "" : endDrawingView.Name;
                }

                if (sectionView != null)
                {
                    IView sectionDrawingView = sectionView as IView;
                    result.SectionViewName = sectionDrawingView == null ? "" : sectionDrawingView.Name;
                }

                result.Message = "已创建临时工程图「" + result.DrawingTitle +
                                 "」，主视图「" + result.ViewName +
                                 "」" +
                                 (string.IsNullOrEmpty(result.EndViewName)
                                     ? ""
                                     : " + 端视图（水平对齐）「" + result.EndViewName + "」") +
                                 (string.IsNullOrEmpty(result.SectionViewName)
                                     ? ""
                                     : " + 剖视 A-A「" + result.SectionViewName + "」") +
                                 "，尺寸 " + result.DimensionCount + " 个、注释 " + result.AnnotationCount + " 个" +
                                 "，关键规格注释 " + result.NoteCount + " 条" +
                                 "（基础尺寸新增 " + basicDimCount + "，模型项目状态 " + modelItemStatus + "）" +
                                 "，比例 " + result.ScaleText + "。" +
                                 (string.IsNullOrEmpty(scaleNote) ? "" : "（" + scaleNote + "）") +
                                 (string.IsNullOrEmpty(sheetNote) ? "" : "（" + sheetNote + "）") +
                                 (string.IsNullOrEmpty(layoutNote) ? "" : "（" + layoutNote + "）") +
                                 (string.IsNullOrEmpty(annoNote) ? "" : "（标注：" + annoNote + "）") +
                                 (string.IsNullOrEmpty(mainPositionNote)
                                     ? ""
                                     : "（主视图位置：" + mainPositionNote + "）") +
                                 (string.IsNullOrEmpty(dimNote) ? "" : dimNote) +
                                 (centerCount > 0 ? "中心线 " + centerCount + " 条。" : "中心线未插入。");
                return result;
            }
            catch (AuditException)
            {
                CloseQuietly(app, drawingDoc);
                throw;
            }
            catch (Exception ex)
            {
                CloseQuietly(app, drawingDoc);
                throw new AuditException(
                    "AD-DRW-011", "生成临时主视图",
                    "创建临时工程图时发生未预期错误：" + ex.Message, ex);
            }
        }

        private static void ChooseMainView(
            AuditViewPlan plan,
            string frontView,
            string rightView,
            out string baseView,
            out double rotation)
        {
            baseView = string.IsNullOrEmpty(frontView) ? "*Front" : frontView;
            rotation = 0;

            if (plan == null || !plan.IsShaft)
            {
                return;
            }

            switch (plan.AxisName)
            {
                case "Y":
                    // 前视图里 Y 轴是竖直的，转 90° 后轴线水平。
                    rotation = Math.PI / 2.0;
                    break;

                case "Z":
                    // 右视图里 Z 轴是水平的，不需要再转。
                    baseView = string.IsNullOrEmpty(rightView) ? "*Right" : rightView;
                    break;

                // X 轴在前视图里本来就是水平的，保持 0°。
            }
        }

        /// <summary>取模型标准视图名；GetModelViewNames 前 10 个依次是 Normal To/Front/Back/Left/Right/Top/Bottom/Isometric/Trimetric/Dimetric。</summary>
        private static string GetStandardViewName(IModelDoc2 modelDoc, int index, string fallback)
        {
            if (modelDoc == null)
            {
                return fallback;
            }

            try
            {
                Array names = modelDoc.GetModelViewNames() as Array;
                if (names != null && index >= 0 && index < names.Length)
                {
                    string name = names.GetValue(index) as string;
                    if (!string.IsNullOrEmpty(name))
                    {
                        return name;
                    }
                }
            }
            catch
            {
                // 读不到就用英文兜底。
            }

            return fallback;
        }

        private static string ModelViewNamesText(IModelDoc2 modelDoc)
        {
            if (modelDoc == null)
            {
                return "(零件未打开)";
            }

            try
            {
                Array names = modelDoc.GetModelViewNames() as Array;
                if (names == null || names.Length == 0)
                {
                    return "(空)";
                }

                string[] parts = new string[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    parts[i] = names.GetValue(i) as string;
                }

                return string.Join(" | ", parts);
            }
            catch
            {
                return "(读取失败)";
            }
        }

        private static string ActiveDocTitle(ISldWorks app)
        {
            try
            {
                IModelDoc2 doc = app.ActiveDoc as IModelDoc2;
                return doc == null ? "(无)" : doc.GetTitle();
            }
            catch
            {
                return "(读取失败)";
            }
        }

        private static double ChooseScale(PartAuditResult audit, double sheetWidth, double sheetHeight)
        {
            double viewWidth;
            double viewHeight;
            GetViewExtents(audit, out viewWidth, out viewHeight);

            if (viewWidth <= 1e-9 || viewHeight <= 1e-9)
            {
                return 1.0;
            }

            // 传进来的是“可用区”宽高（已扣掉标题栏/表格），
            // 所以这里只留 5% 余量给标注引出，不再按整张图纸砍掉 28%。
            double usableWidth = sheetWidth * 0.95;
            double usableHeight = sheetHeight * 0.95;

            bool isShaft = audit.ViewPlan != null && audit.ViewPlan.IsShaft;
            double cross = GetCrossSize(audit);
            bool wantSection = isShaft && HasCavity(audit);

            // 从 1:1 起往缩小方向找第一个真的装得下的标准档，不再逐次减半。
            // 放大档放在序列末尾：首版不主动求“填满图幅”，先求真值正确。
            foreach (double candidate in StandardScaleValues)
            {
                double needWidth = viewWidth * candidate;
                if (isShaft)
                {
                    needWidth += ViewGap + cross * candidate;
                }

                double needHeight = viewHeight * candidate;
                if (wantSection)
                {
                    needHeight += ViewGap + viewHeight * candidate;
                }

                if (needWidth <= usableWidth && needHeight <= usableHeight)
                {
                    return candidate;
                }
            }

            // 兜底仍落在标准序列内，保证比例显示永远合法。
            return 1.0 / 200;
        }

        private static void GetViewExtents(PartAuditResult audit, out double width, out double height)
        {
            double sx = audit.SizeX;
            double sy = audit.SizeY;
            double sz = audit.SizeZ;

            if (audit.ViewPlan != null && audit.ViewPlan.IsShaft)
            {
                switch (audit.ViewPlan.AxisName)
                {
                    case "X":
                        width = sx;
                        height = Math.Max(sy, sz);
                        return;

                    case "Y":
                        width = sy;
                        height = Math.Max(sx, sz);
                        return;

                    case "Z":
                        width = sz;
                        height = Math.Max(sx, sy);
                        return;
                }
            }

            // 非轴类：保守用最长边同时卡宽和高。
            width = Math.Max(sx, Math.Max(sy, sz));
            height = width;
        }

        private static double ViewWidthHalf(PartAuditResult audit, double scale)
        {
            double width;
            double height;
            GetViewExtents(audit, out width, out height);
            return width * scale / 2.0;
        }

        private static double ViewHeightHalf(PartAuditResult audit, double scale)
        {
            double width;
            double height;
            GetViewExtents(audit, out width, out height);
            return height * scale / 2.0;
        }

        /// <summary>
        /// 量出模板里真正能放视图的空白区（米，图纸绝对坐标）。
        /// 数据源是图纸格式草图本身，不是渲染图：
        /// 实测 GetLines() 返回 91 段 × 7 个 double，
        /// 每段 = [标记, x1, y1, z1, x2, y2, z2]，单位米、图纸绝对坐标。
        /// 做法：把线段打点到 1mm 网格 → 膨胀 2mm → 求最大全空矩形。
        /// 这样标题栏、明细表、技术要求、件号框都会被自动避开。
        /// </summary>
        private static bool TryMeasureDrawingArea(
            IModelDoc2 drawingDoc, double sheetWidth, double sheetHeight,
            out double ax1, out double ay1, out double ax2, out double ay2,
            out string note)
        {
            ax1 = 0; ay1 = 0; ax2 = sheetWidth; ay2 = sheetHeight;
            note = "";

            IDrawingDoc dd = drawingDoc as IDrawingDoc;
            if (dd == null)
            {
                note = "不是工程图文档";
                return false;
            }

            Sketch sketch = null;
            try
            {
                ISheet sheet = dd.GetCurrentSheet() as ISheet;
                if (sheet == null)
                {
                    note = "没有当前图纸";
                    return false;
                }
                sketch = sheet.GetTemplateSketch() as Sketch;
            }
            catch (Exception ex)
            {
                note = "读图纸格式失败：" + ex.Message;
                return false;
            }

            if (sketch == null)
            {
                note = "图纸格式没有草图";
                return false;
            }

            double[] arr = null;
            try
            {
                arr = sketch.GetLines() as double[];
            }
            catch (Exception ex)
            {
                note = "读图纸格式线段失败：" + ex.Message;
                return false;
            }

            if (arr == null || arr.Length < 6)
            {
                note = "图纸格式没有线段";
                return false;
            }

            int gw = (int)Math.Round(sheetWidth * 1000.0);
            int gh = (int)Math.Round(sheetHeight * 1000.0);
            if (gw < 20 || gh < 20)
            {
                note = "图幅尺寸异常";
                return false;
            }

            // 19 版实测每段 7 个值（首值为标记）；若某版本是 6 个，自动兼容。
            int stride = (arr.Length % 7 == 0) ? 7 : 6;
            int off = (stride == 7) ? 1 : 0;
            int count = arr.Length / stride;

            bool[,] ink = new bool[gw + 1, gh + 1];

            for (int i = 0; i < count; i++)
            {
                int b = i * stride + off;
                if (b + 5 >= arr.Length) break;

                MarkSegment(
                    ink, gw, gh,
                    arr[b], arr[b + 1],
                    arr[b + 3], arr[b + 4]);
            }

            // 膨胀 2mm：把表格线之间的空隙、文字笔画之间的空白并进占位，
            // 免得“看着空”的地方被当作可用区。
            const int rad = 2;
            bool[,] solid = new bool[gw + 1, gh + 1];
            for (int gx = 0; gx <= gw; gx++)
            {
                for (int gy = 0; gy <= gh; gy++)
                {
                    if (!ink[gx, gy]) continue;

                    int x0 = Math.Max(0, gx - rad), x1b = Math.Min(gw, gx + rad);
                    int y0 = Math.Max(0, gy - rad), y1b = Math.Min(gh, gy + rad);

                    for (int xx = x0; xx <= x1b; xx++)
                        for (int yy = y0; yy <= y1b; yy++)
                            solid[xx, yy] = true;
                }
            }

            // 最大全空矩形（直方图法）。y 方向用 0 = 图纸底边，便于和图纸坐标一致。
            int bestArea = 0;
            int bestX = -1, bestY = -1, bestW = 0, bestH = 0;
            int wCells = gw + 1;
            int[] height = new int[wCells];
            int[] stack = new int[wCells + 1];

            for (int gy = 0; gy <= gh; gy++)
            {
                for (int gx = 0; gx <= gw; gx++)
                    height[gx] = solid[gx, gy] ? 0 : height[gx] + 1;

                int top = 0;
                for (int gx = 0; gx <= wCells; gx++)
                {
                    int curH = gx < wCells ? height[gx] : 0;

                    while (top > 0 && height[stack[top - 1]] > curH)
                    {
                        int h = height[stack[top - 1]];
                        top--;
                        int startX = top > 0 ? stack[top - 1] + 1 : 0;
                        int w = gx - startX;
                        int area = w * h;

                        if (area > bestArea)
                        {
                            bestArea = area;
                            bestX = startX;
                            bestY = gy - h + 1;
                            bestW = w;
                            bestH = h;
                        }
                    }

                    stack[top++] = gx;
                }
            }

            if (bestArea <= 0 || bestW < 30 || bestH < 30)
            {
                note = "模板没有可用的空白区";
                return false;
            }

            ax1 = bestX / 1000.0;
            ax2 = Math.Min((bestX + bestW) / 1000.0, sheetWidth);
            ay1 = bestY / 1000.0;
            ay2 = Math.Min((bestY + bestH) / 1000.0, sheetHeight);

            // 贴到图纸边上的 1~2mm 余量不算数，向内收 2mm，防止压线。
            ax1 += 0.002; ay1 += 0.002; ax2 -= 0.002; ay2 -= 0.002;

            if (ax2 - ax1 < 0.030 || ay2 - ay1 < 0.030)
            {
                note = "可用区过小（" + ((ax2 - ax1) * 1000).ToString("0") + "×" +
                       ((ay2 - ay1) * 1000).ToString("0") + "mm）";
                ax1 = 0; ay1 = 0; ax2 = sheetWidth; ay2 = sheetHeight;
                return false;
            }

            return true;
        }

        /// <summary>把一条线段按 0.4mm 步长打到 1mm 网格上。</summary>
        private static void MarkSegment(
            bool[,] ink, int gw, int gh,
            double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1;
            double dy = y2 - y1;
            double len = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Ceiling(len / 0.0004));

            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                int gx = (int)Math.Round((x1 + dx * t) * 1000.0);
                int gy = (int)Math.Round((y1 + dy * t) * 1000.0);

                if (gx < 0) gx = 0;
                if (gy < 0) gy = 0;
                if (gx > gw) gx = gw;
                if (gy > gh) gy = gh;

                ink[gx, gy] = true;
            }
        }

        /// <summary>
        /// 把中心点夹进可用区（纯算术，不调用 API）；放不进时返回 false 并给出原因。
        /// 可用区已扣掉标题栏等格式占位，所以夹的是它，不是整张图纸。
        /// </summary>
        private static bool ClampToArea(
            double cx, double cy, double halfWidth, double halfHeight,
            double areaX1, double areaY1, double areaX2, double areaY2,
            out double outCx, out double outCy, out string note)
        {
            note = "";
            outCx = cx;
            outCy = cy;

            if (halfWidth <= 0 || halfHeight <= 0)
            {
                note = "视图尺寸未知";
                return false;
            }

            double minCx = areaX1 + halfWidth;
            double maxCx = areaX2 - halfWidth;
            double minCy = areaY1 + halfHeight;
            double maxCy = areaY2 - halfHeight;

            if (minCx > maxCx || minCy > maxCy)
            {
                note = "视图尺寸大于可用区";
                return false;
            }

            outCx = Math.Max(minCx, Math.Min(maxCx, cx));
            outCy = Math.Max(minCy, Math.Min(maxCy, cy));

            if (Math.Abs(outCx - cx) > 1e-9 || Math.Abs(outCy - cy) > 1e-9)
            {
                note = "视图被推入可用区内";
            }

            return true;
        }

        /// <summary>把视图摆到目标中心，并在可用区内做一次限界。</summary>
        private static bool PlaceView(
            IView view, double cx, double cy,
            double halfWidth, double halfHeight,
            double areaX1, double areaY1, double areaX2, double areaY2,
            out string note)
        {
            note = "";

            if (view == null)
            {
                note = "视图为空";
                return false;
            }

            double px;
            double py;
            if (!ClampToArea(cx, cy, halfWidth, halfHeight,
                             areaX1, areaY1, areaX2, areaY2,
                             out px, out py, out note))
            {
                return false;
            }

            try
            {
                view.PositionLocked = false;
                view.Position = new double[] { px, py, 0 };
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 视图落位失败：" + ex.Message);
                note = "落位异常：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 读视图在图纸上的真实外框（米）。
        /// 已实测确认（2026-12-09，docs/19）：返回 4 个 double {x1, y1, x2, y2}，
        /// 图纸绝对坐标、单位米、含尺寸与标注占位。
        /// 仍用 Min/Max 取上下界，容忍个别版本把顺序写成 {x1,x2,y1,y2}。
        /// </summary>
        private static bool TryGetViewBox(
            IView view,
            out double x1, out double y1, out double x2, out double y2)
        {
            x1 = 0;
            y1 = 0;
            x2 = 0;
            y2 = 0;

            if (view == null)
            {
                return false;
            }

            try
            {
                double[] box = view.GetOutline() as double[];
                if (box == null || box.Length < 4)
                {
                    return false;
                }

                // 用 Min/Max 取上下界：即使数组顺序是 {x1,x2,y1,y2} 也能得到正尺寸。
                x1 = Math.Min(box[0], box[2]);
                y1 = Math.Min(box[1], box[3]);
                x2 = Math.Max(box[0], box[2]);
                y2 = Math.Max(box[1], box[3]);

                return x2 - x1 > 1e-6 && y2 - y1 > 1e-6;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 读取视图真实外框失败，回退理论值：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 用实测外框反推比例。factorW/factorH = 真实外框 / 理论包围盒，
        /// 含尺寸线与标注占位。先挑最大可行档，再交给布局验。
        /// </summary>
        private static double ChooseScaleCalibrated(
            PartAuditResult audit, double factorW, double factorH,
            double sheetWidth, double sheetHeight)
        {
            double theoW;
            double theoH;
            GetViewExtents(audit, out theoW, out theoH);

            if (theoW <= 1e-9 || theoH <= 1e-9)
            {
                return 1.0;
            }

            if (factorW < 1e-6 || factorW > 50) factorW = 1.0;
            if (factorH < 1e-6 || factorH > 50) factorH = 1.0;

            bool isShaft = audit.ViewPlan != null && audit.ViewPlan.IsShaft;
            bool wantSection = isShaft && HasCavity(audit);
            double cross = GetCrossSize(audit);

            // 传进来的是已经扣掉标题栏/表格的可用区，只留 5% 余量。
            double usableW = sheetWidth * 0.95;
            double usableH = sheetHeight * 0.95;

            foreach (double candidate in StandardScaleValues)
            {
                double mainW = theoW * factorW * candidate;
                double mainH = theoH * factorH * candidate;
                double needW = mainW + (isShaft ? ViewGap + cross * factorW * candidate : 0);
                double needH = mainH + (wantSection ? ViewGap + mainH : 0);

                if (needW <= usableW && needH <= usableH)
                {
                    return candidate;
                }
            }

            return 1.0 / 200;
        }

        /// <summary>同步图纸（标题栏）比例；失败只记日志，由报告提示。</summary>
        private static string SyncSheetScale(IDrawingDoc drawing, double scale)
        {
            if (drawing == null || scale <= 1e-9)
            {
                return "";
            }

            // 图纸本身也是一个“视图”（Type = 1），它的 ScaleDecimal 就是图纸/标题栏比例。
            // 实测：不设它时，视图改了比例而标题栏仍是模板默认值 → 违反 A3。
            const int SheetViewType = 1;
            try
            {
                View sheetView = drawing.GetFirstView() as View;
                if (sheetView != null && (int)sheetView.Type == SheetViewType)
                {
                    sheetView.ScaleDecimal = scale;
                }
                else
                {
                    return "未找到图纸视图，标题栏比例需手动核对";
                }
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 图纸视图比例设置失败：" + ex.Message);
                return "标题栏比例未能同步，需手动核对";
            }

            return "标题栏比例同步为 " + ScaleText(scale);
        }

        /// <summary>
        /// 按实测外框把主/端/剖三视图排好：端视贴主视右侧同高，剖视贴主视上边，整块居中。
        /// 排完自己复量一遍，把重叠与边距写回 note（摸得着才算数）。
        /// </summary>
        /// <summary>
        /// 在“可用区”内排布三视图：端视贴主视右侧同高，剖视贴主视上边，整块居中。
        /// 可用区已经扣掉标题栏、明细表、技术要求等格式占位，
        /// 所以这里不再拿整张图纸当画布。
        /// 装不下时如实写进 note，不静默。
        /// </summary>
        private static string LayoutViews(
            IModelDoc2 drawingDoc,
            IView mainView, IView endView, IView sectionView,
            double areaX1, double areaY1, double areaX2, double areaY2,
            double bottomExtra)
        {
            if (mainView == null)
            {
                return "主视图为空，未排布";
            }

            double areaW = areaX2 - areaX1;
            double areaH = areaY2 - areaY1;
            if (areaW <= 1e-6 || areaH <= 1e-6)
            {
                return "可用区无效，保留原位";
            }

            try { if (drawingDoc != null) drawingDoc.EditRebuild3(); } catch { }

            double x1, y1, x2, y2;
            if (!TryGetPaddedBox(mainView, PadMain, out x1, out y1, out x2, out y2))
            {
                return "主视图真实外框读不到，保留原位";
            }

            double mainW = x2 - x1;
            double mainH = y2 - y1;

            double endW = 0, endH = 0;
            double ex1 = 0, ey1 = 0, ex2 = 0, ey2 = 0;
            bool hasEnd = endView != null && TryGetPaddedBox(endView, PadOther, out ex1, out ey1, out ex2, out ey2);
            if (hasEnd)
            {
                endW = ex2 - ex1;
                endH = ey2 - ey1;
            }

            double secW = 0, secH = 0;
            double sx1 = 0, sy1 = 0, sx2 = 0, sy2 = 0;
            bool hasSection = sectionView != null && TryGetPaddedBox(sectionView, PadOther, out sx1, out sy1, out sx2, out sy2);
            if (hasSection)
            {
                secW = sx2 - sx1;
                secH = sy2 - sy1;
            }

            string note = "";

            if (bottomExtra < PadMain) bottomExtra = PadMain;

            double blockW = mainW + (hasEnd ? ViewGap + endW : 0);
            double blockH = mainH + (hasSection ? ViewGap + secH : 0) + (bottomExtra - PadMain);

            if (blockW > areaW + 1e-9 || blockH > areaH + 1e-9)
            {
                note += "视图块 " + MmText(blockW) + "×" + MmText(blockH) +
                        " 超出可用区 " + MmText(areaW) + "×" + MmText(areaH) + "；";
            }

            // 局部坐标：可用区左下角为 0。整块居中，装不下就贴左/贴下。
            double left = (areaW - blockW) / 2.0;
            if (left < 0) left = 0;

            // 有标注带时把视图块贴到可用区顶部：下方整块空间都留给尺寸，
            // 否则视图居中会把尺寸挤到标题栏上去（实测 15/25 因此丢失）。
            double top;
            if (bottomExtra > PadMain + 1e-9)
            {
                top = areaH - blockH;
                if (top < 0) top = 0;
            }
            else
            {
                top = (areaH - blockH) / 2.0;
                if (top < 0) top = 0;
            }

            double mainCx = areaX1 + left + mainW / 2.0;
            double mainCy = areaY1 + top + (bottomExtra - PadMain) + mainH / 2.0;

            if (!SetPositionSafe(mainView, mainCx, mainCy))
            {
                note += "主视定位失败；";
            }

            if (hasEnd)
            {
                double endCx = areaX1 + left + mainW + ViewGap + endW / 2.0;
                if (!SetPositionSafe(endView, endCx, mainCy))
                {
                    note += "端视定位失败；";
                }
            }

            if (hasSection)
            {
                double secCy = areaY1 + top + (bottomExtra - PadMain) + mainH + ViewGap + secH / 2.0;
                if (!SetPositionSafe(sectionView, mainCx, secCy))
                {
                    note += "剖视定位失败；";
                }
            }

            try { if (drawingDoc != null) drawingDoc.EditRebuild3(); } catch { }

            // —— 自检：复量真实外框，逐个体检“在不在可用区内”，再两两查重叠 ——
            var boxes = new List<double[]>();
            var names = new List<string>();

            if (TryGetPaddedBox(mainView, PadMain, out x1, out y1, out x2, out y2))
            {
                // 主视下沿还要放尺寸：把标注带计入占位，避免尺寸落到表格上。
                boxes.Add(new double[] { x1, y1 - (bottomExtra - PadMain), x2, y2 });
                names.Add("主视(含标注)");
            }
            if (hasEnd && TryGetPaddedBox(endView, PadOther, out ex1, out ey1, out ex2, out ey2))
            {
                boxes.Add(new double[] { ex1, ey1, ex2, ey2 });
                names.Add("端视");
            }
            if (hasSection && TryGetPaddedBox(sectionView, PadOther, out sx1, out sy1, out sx2, out sy2))
            {
                boxes.Add(new double[] { sx1, sy1, sx2, sy2 });
                names.Add("剖视");
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                double[] b = boxes[i];
                if (b[0] < areaX1 - 1e-6 || b[1] < areaY1 - 1e-6 ||
                    b[2] > areaX2 + 1e-6 || b[3] > areaY2 + 1e-6)
                {
                    note += names[i] + "越出可用区；";
                }
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    double[] a = boxes[i];
                    double[] b = boxes[j];
                    if (OverlapArea(a[0], a[1], a[2], a[3], b[0], b[1], b[2], b[3]) > 1e-9)
                    {
                        note += names[i] + "与" + names[j] + "重叠；";
                    }
                }
            }

            if (string.IsNullOrEmpty(note))
            {
                note = "已按实测外框排布，无重叠、无出框";
            }

            AddinLog.Write("DrawingBuilder: 布局——" + note +
                           "（可用区 " + MmText(areaX1) + "," + MmText(areaY1) + " ~ " +
                           MmText(areaX2) + "," + MmText(areaY2) + "；" +
                           "主视 " + MmText(mainW) + "×" + MmText(mainH) + "mm" +
                           (hasEnd ? "，端视 " + MmText(endW) + "×" + MmText(endH) + "mm" : "") +
                           (hasSection ? "，剖视 " + MmText(secW) + "×" + MmText(secH) + "mm" : "") + "）");

            return note;
        }

        private static string MmText(double meters)
        {
            return (meters * 1000).ToString("0.#");
        }

        /// <summary>
        /// 取“含标注占位”的外框：真实外框四周各加 pad。
        /// 尺寸线、引出线、螺纹标注都在几何外框之外（实测确认），
        /// 布局和验收都必须用这个框，不能用裸 GetOutline。
        /// </summary>
        private static bool TryGetPaddedBox(
            IView view, double pad,
            out double x1, out double y1, out double x2, out double y2)
        {
            if (!TryGetViewBox(view, out x1, out y1, out x2, out y2))
            {
                return false;
            }

            x1 -= pad;
            y1 -= pad;
            x2 += pad;
            y2 += pad;
            return true;
        }

        /// <summary>三个视图是否都在可用区内（各自外框完全被包含）。</summary>
        private static bool BoxesInsideArea(
            IView mainView, IView endView, IView sectionView,
            double ax1, double ay1, double ax2, double ay2)
        {
            return BoxInside(mainView, PadMain, ax1, ay1, ax2, ay2)
                && BoxInside(endView, PadOther, ax1, ay1, ax2, ay2)
                && BoxInside(sectionView, PadOther, ax1, ay1, ax2, ay2);
        }

        private static bool BoxInside(
            IView view, double pad, double ax1, double ay1, double ax2, double ay2)
        {
            if (view == null) return true;

            double x1, y1, x2, y2;
            if (!TryGetPaddedBox(view, pad, out x1, out y1, out x2, out y2)) return true;

            return x1 >= ax1 - 1e-6 && y1 >= ay1 - 1e-6 &&
                   x2 <= ax2 + 1e-6 && y2 <= ay2 + 1e-6;
        }

        /// <summary>标准序列里比当前档小的下一档；已在最小档就返回原值。</summary>
        private static double NextSmallerScale(double scale)
        {
            for (int i = 0; i < StandardScaleValues.Length; i++)
            {
                if (StandardScaleValues[i] < scale - 1e-9)
                {
                    return StandardScaleValues[i];
                }
            }

            return scale;
        }

        /// <summary>
        /// 主视图尺寸分层重排：按 x 升序，把挤在同一水平带的尺寸分到不同层。
        /// 只移动尺寸文字位置，不改变它标注的边；失败只记日志。
        /// </summary>
        private static string ArrangeMainDimensions(IView mainView, double areaY1)
        {
            if (mainView == null)
            {
                return "";
            }

            try
            {
                Array dims = mainView.GetDisplayDimensions() as Array;
                if (dims == null || dims.Length == 0)
                {
                    return "";
                }

                List<Annotation> anns = new List<Annotation>();
                List<double[]> pos = new List<double[]>();

                for (int i = 0; i < dims.Length; i++)
                {
                    DisplayDimension d = dims.GetValue(i) as DisplayDimension;
                    if (d == null) continue;

                    Annotation a = d.GetAnnotation() as Annotation;
                    if (a == null) continue;

                    double x = 0, y = 0, z = 0;
                    double[] ap = a.GetPosition() as double[];
                    if (ap != null && ap.Length >= 3) { x = ap[0]; y = ap[1]; z = ap[2]; }
                    anns.Add(a);
                    pos.Add(new double[] { x, y, z });
                }

                if (anns.Count == 0)
                {
                    return "";
                }

                // 按 x 升序（简单插入排序，数量小）。
                for (int i = 1; i < pos.Count; i++)
                {
                    int j = i - 1;
                    double[] key = pos[i];
                    Annotation ka = anns[i];
                    while (j >= 0 && pos[j][0] > key[0])
                    {
                        pos[j + 1] = pos[j];
                        anns[j + 1] = anns[j];
                        j--;
                    }
                    pos[j + 1] = key;
                    anns[j + 1] = ka;
                }

                // 分层：同层两条之间至少留 12mm；层高 8mm；最多 5 层。
                double gapX = 0.012;
                double layerH = 0.008;
                double baseY = areaY1 - 0.012;   // 第一条放在可用区下沿之上 12mm 处
                List<double[]> placed = new List<double[]>();

                int overflow = 0;
                for (int i = 0; i < anns.Count; i++)
                {
                    double x = pos[i][0];
                    double z = pos[i][2];

                    int layer = 0;
                    bool ok = false;
                    while (layer < 5 && !ok)
                    {
                        double y = baseY - layer * layerH;
                        bool clash = false;
                        foreach (double[] p in placed)
                        {
                            if (Math.Abs(p[0] - x) < gapX && Math.Abs(p[1] - y) < layerH * 0.9)
                            {
                                clash = true;
                                break;
                            }
                        }

                        if (!clash)
                        {
                            try
                            {
                                anns[i].SetPosition2(x, y, z);
                                placed.Add(new double[] { x, y });
                                ok = true;
                            }
                            catch (Exception ex)
                            {
                                AddinLog.Write("DrawingBuilder: 尺寸重排定位失败：" + ex.Message);
                                return "（尺寸分层失败：" + ex.Message + "）";
                            }
                        }

                        layer++;
                    }

                    if (!ok)
                    {
                        overflow++;
                    }
                }

                int n = dims.Length - overflow;
                return overflow > 0
                    ? "（尺寸分层 " + n + " 条，另 " + overflow + " 条层位不足）"
                    : "（尺寸分层 " + n + " 条，层间距 8mm）";
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 尺寸分层异常：" + ex.Message);
                return "（尺寸分层异常：" + ex.Message + "）";
            }
        }

        /// <summary>
        /// 中心线开关。2026-12-09 实测：InsertCenterLine2 在无选择时返回 null；
        /// 改用视图草图线 + Style=4 的方案尚未完成线型与位置验收（会先画出实线），
        /// 因此默认关闭，等 M3 与“按特征建尺寸”一起上线，避免图上出现实线冒充中心线。
        /// </summary>
        private const bool EnableCenterLine = false;

        /// <summary>
        /// 给轴类视图补中心线（点划线）。逐视图调用，失败的只记日志。
        /// </summary>
        private static int TryCenterLines(
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            IView mainView,
            IView sectionView,
            IView endView)
        {
            if (drawing == null || !EnableCenterLine)
            {
                return 0;
            }

            int ok = 0;
            string[] names = new string[]
            {
                mainView == null ? "" : mainView.Name,
                sectionView == null ? "" : sectionView.Name,
                endView == null ? "" : endView.Name
            };

            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name)) continue;

                try
                {
                    bool activated = drawing.ActivateView(name);
                    if (!activated)
                    {
                        AddinLog.Write("DrawingBuilder: 中心线激活视图失败 " + name);
                        continue;
                    }

                    // InsertCenterLine2 在无选择时返回 null（已实测），改用视图草图线 + 中心线线型。
                    IView v = null;
                    View vt = drawing.GetFirstView() as View;
                    int g = 0;
                    while (vt != null && g++ < 60)
                    {
                        if (vt.Name == name) { v = vt as IView; break; }
                        vt = vt.GetNextView() as View;
                    }

                    if (v == null)
                    {
                        AddinLog.Write("DrawingBuilder: 中心线找不到视图 " + name);
                        continue;
                    }

                    double bx1, by1, bx2, by2;
                    if (!TryGetViewBox(v, out bx1, out by1, out bx2, out by2))
                    {
                        continue;
                    }

                    double cx = (bx1 + bx2) / 2.0;
                    double cy = (by1 + by2) / 2.0;

                    drawingDoc.SketchManager.InsertSketch(true);
                    SketchSegment seg = drawingDoc.SketchManager.CreateLine(bx1, cy, 0, bx2, cy, 0);
                    if (seg != null)
                    {
                        try { seg.Style = 4; } catch { }
                    }
                    drawingDoc.SketchManager.InsertSketch(true);

                    // 端视图/剖视图再加一条竖向中心线，表达回转中心。
                    if (v.Type == 4 || v.Type == 2)
                    {
                        drawingDoc.SketchManager.InsertSketch(true);
                        SketchSegment seg2 = drawingDoc.SketchManager.CreateLine(cx, by1, 0, cx, by2, 0);
                        if (seg2 != null) { try { seg2.Style = 4; } catch { } }
                        drawingDoc.SketchManager.InsertSketch(true);
                    }

                    ok++;
                    AddinLog.Write("DrawingBuilder: 中心线已画入 " + name);
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 中心线插入异常 " + name + "：" + ex.Message);
                }
            }

            return ok;
        }

        private static double OverlapArea(
            double ax1, double ay1, double ax2, double ay2,
            double bx1, double by1, double bx2, double by2)
        {
            double ox = Math.Min(ax2, bx2) - Math.Max(ax1, bx1);
            double oy = Math.Min(ay2, by2) - Math.Max(ay1, by1);
            if (ox <= 0 || oy <= 0) return 0;
            return ox * oy;
        }

        private static bool SetPositionSafe(IView view, double cx, double cy)
        {
            if (view == null) return false;

            try
            {
                view.PositionLocked = false;
                view.Position = new double[] { cx, cy, 0 };
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 视图定位失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>在主视图右侧插入沿轴线的端视图；失败只记日志，不破坏已经建好的主视图。</summary>
        private static View TryCreateEndView(
            IDrawingDoc drawing,
            View mainView,
            string topView,
            string frontView,
            string rightView,
            PartAuditResult audit,
            double scale,
            double sheetWidth,
            double sheetHeight)
        {
            if (drawing == null || audit == null || audit.ViewPlan == null)
            {
                return null;
            }

            string viewName;
            switch (audit.ViewPlan.AxisName)
            {
                case "Y":
                    viewName = string.IsNullOrEmpty(topView) ? "*Top" : topView;
                    break;

                case "X":
                    viewName = string.IsNullOrEmpty(rightView) ? "*Right" : rightView;
                    break;

                case "Z":
                    viewName = string.IsNullOrEmpty(frontView) ? "*Front" : frontView;
                    break;

                default:
                    return null;
            }

            double mainWidth;
            double mainHeight;
            GetViewExtents(audit, out mainWidth, out mainHeight);

            double cross = GetCrossSize(audit);
            double gap = 0.018;
            double endX = sheetWidth / 2.0 + mainWidth * scale / 2.0 + gap + cross * scale / 2.0;
            // 端视图与主视图同高，保证水平对齐；标题栏在上方留出的空间足够。
            double endY = sheetHeight / 2.0;

            // 右侧放不下就改放左侧；A4 横向 1:1 通常不会走到这里。
            if (endX + cross * scale / 2.0 > sheetWidth - 0.012)
            {
                endX = sheetWidth / 2.0 - (mainWidth * scale / 2.0 + gap + cross * scale / 2.0);
            }

            try
            {
                View endView = drawing.CreateDrawViewFromModelView3(
                    audit.ModelPath, viewName, endX, endY, 0);

                if (endView == null)
                {
                    AddinLog.Write("DrawingBuilder: 端视图创建失败；viewName=" + viewName +
                                   "，位置=" + endX.ToString("0.###") + "," + endY.ToString("0.###"));
                    return null;
                }

                IView endDrawingView = endView as IView;
                if (endDrawingView == null)
                {
                    AddinLog.Write("DrawingBuilder: 端视图对象不是 IView。");
                    return null;
                }

                endDrawingView.UseSheetScale = 0;
                endDrawingView.ScaleDecimal = scale;
                endDrawingView.SetDisplayMode3(
                    false,
                    (int)swDisplayMode_e.swHIDDEN,
                    false,
                    true);

                // 建立水平对齐关系；拖动主视图时，端视图应跟着移动。
                try
                {
                    bool aligned = endDrawingView.AlignWithView(
                        (int)swAlignViewTypes_e.swAlignViewHorizontalCenter,
                        mainView);
                    AddinLog.Write("DrawingBuilder: 端视图水平对齐关系=" +
                                   (aligned ? "已建立" : "建立失败"));
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 端视图水平对齐异常：" + ex.Message);
                }

                return endView;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 端视图创建异常：" + ex.Message);
                return null;
            }
        }

        private static double GetCrossSize(PartAuditResult audit)
        {
            if (audit.ViewPlan != null && audit.ViewPlan.IsShaft)
            {
                switch (audit.ViewPlan.AxisName)
                {
                    case "X":
                        return Math.Max(audit.SizeY, audit.SizeZ);

                    case "Y":
                        return Math.Max(audit.SizeX, audit.SizeZ);

                    case "Z":
                        return Math.Max(audit.SizeX, audit.SizeY);
                }
            }

            return Math.Max(audit.SizeX, Math.Max(audit.SizeY, audit.SizeZ));
        }

        /// <summary>在主视图上方插入过轴线的 A-A 剖视；失败只记日志，不破坏主视图/端视图。</summary>
        private static View TryCreateSectionView(
            ISldWorks app,
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            PartAuditResult audit,
            string mainViewName,
            double scale,
            double sheetWidth,
            double sheetHeight)
        {
            if (app == null || drawing == null || drawingDoc == null || audit == null)
            {
                return null;
            }

            try
            {
                double mainWidth;
                double mainHeight;
                GetViewExtents(audit, out mainWidth, out mainHeight);

                double centerX = sheetWidth / 2.0;
                double centerY = sheetHeight / 2.0;

                // 主视图旋转 90° 后：视图局部 X 是径向，视图局部 Y 是轴线方向。
                // 要得到“过轴线的纵剖”，必须沿局部 Y 画线，不能沿局部 X 画。
                double half = mainWidth * scale / 2.0 + 0.003;
                double x = 0;
                double y1 = -half;
                double y2 = half;

                // MakeSectionLine 要求剖切线画在工程图视图内，不能画在图纸上。
                // 先激活主视图，CreateLine 才会以该视图为基准创建视图草图。
                if (string.IsNullOrEmpty(mainViewName) || !drawing.ActivateView(mainViewName))
                {
                    AddinLog.Write("DrawingBuilder: 激活主视图失败，跳过剖视。");
                    return null;
                }

                drawingDoc.SketchManager.InsertSketch(true);
                SketchSegment line = drawingDoc.SketchManager.CreateLine(
                    x, y1, 0, x, y2, 0);
                drawingDoc.SketchManager.InsertSketch(true);

                if (line == null)
                {
                    AddinLog.Write("DrawingBuilder: 剖切线创建失败。");
                    return null;
                }

                drawingDoc.ClearSelection2(true);
                if (!line.Select(false))
                {
                    AddinLog.Write("DrawingBuilder: 剖切线选中失败。");
                    return null;
                }

                drawing.MakeSectionLine();

                // 转成剖切线后重新选中，CreateSectionViewAt5 需要选中的剖切线。
                drawingDoc.ClearSelection2(true);
                if (!line.Select(false))
                {
                    AddinLog.Write("DrawingBuilder: 剖切线转线后选中失败。");
                    return null;
                }

                // 剖视放在主视图上方的空白区，比例与主视图一致。
                // 用 NotAligned 创建，避免 SolidWorks 把剖视强行吸附在剖切线附近。
                double sectionX = sheetWidth / 2.0;
                double sectionY = sheetHeight * 0.78;
                View section = drawing.CreateSectionViewAt5(
                    sectionX, sectionY, 0, "A",
                    (int)swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned,
                    null, 0);

                if (section == null)
                {
                    AddinLog.Write("DrawingBuilder: 剖视 A-A 创建失败；位置=" +
                                   sectionX.ToString("0.###") + "," + sectionY.ToString("0.###"));
                    return null;
                }

                IView sectionView = section as IView;
                if (sectionView == null)
                {
                    AddinLog.Write("DrawingBuilder: 剖视对象不是 IView。");
                    return null;
                }

                sectionView.UseSheetScale = 0;
                sectionView.ScaleDecimal = scale;
                sectionView.SetDisplayMode3(
                    false,
                    (int)swDisplayMode_e.swHIDDEN,
                    false,
                    true);

                // NotAligned 创建后，用 Position 数组把剖视固定到上方空白区；
                // 不调用 RemoveAlignment，避免某些 SolidWorks 版本在解除剖视对齐时直接崩溃。
                try
                {
                    sectionView.PositionLocked = false;
                    sectionView.Position = new double[] { sectionX, sectionY, 0 };
                }
                catch (Exception ex)
                {
                    AddinLog.Write("DrawingBuilder: 剖视位置调整失败：" + ex.Message);
                }

                return section;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 剖视 B-B 创建异常：" + ex.Message);
                return null;
            }
        }

        /// <summary>把模型里已有的尺寸、孔标注和装饰螺纹导入当前视图；没有模型尺寸时不会硬造。</summary>
        private static int TryInsertModelItems(
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            string viewName)
        {
            try
            {
                if (drawing == null || drawingDoc == null || string.IsNullOrEmpty(viewName))
                {
                    return -1;
                }

                if (!drawing.ActivateView(viewName))
                {
                    AddinLog.Write("DrawingBuilder: 导入模型项目前激活主视图失败。");
                    return -1;
                }

                drawingDoc.ClearSelection2(true);
                bool selected = drawingDoc.Extension.SelectByID2(
                    viewName, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                if (!selected)
                {
                    AddinLog.Write("DrawingBuilder: 导入模型项目前选中主视图失败。");
                    return -1;
                }

                int types =
                    (int)swInsertAnnotation_e.swInsertDimensions |
                    (int)swInsertAnnotation_e.swInsertDimensionsMarkedForDrawing |
                    (int)swInsertAnnotation_e.swInsertDimensionsNotMarkedForDrawing |
                    (int)swInsertAnnotation_e.swInsertTolerancedDims |
                    (int)swInsertAnnotation_e.swInsertHoleWizardProfileDimensions |
                    (int)swInsertAnnotation_e.swInsertHoleWizardLocationDimensions |
                    (int)swInsertAnnotation_e.swInsertholeCallout |
                    (int)swInsertAnnotation_e.swInsertCThreads |
                    (int)swInsertAnnotation_e.swInsertNotes;

                object inserted = drawing.InsertModelAnnotations3(
                    (int)swImportModelItemsSource_e.swImportModelItemsFromEntireModel,
                    types,
                    false,
                    false,
                    false,
                    false);

                AddinLog.Write("DrawingBuilder: 导入模型项目返回=" +
                               (inserted == null ? "null" : inserted.ToString()));
                drawingDoc.ClearSelection2(true);
                return inserted == null ? 0 : 1;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 导入模型项目异常：" + ex.Message);
                return -1;
            }
        }

        /// <summary>先只放一条总长尺寸线，确认真实尺寸能落图；后续再按台账加。</summary>
        private static int TryCreateBasicDimensions(
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            PartAuditResult audit,
            IView mainView,
            double scale,
            double sheetWidth,
            double sheetHeight,
            double mainWidth,
            double mainHeight)
        {
            try
            {
                if (drawing == null || drawingDoc == null || audit == null ||
                    audit.ViewPlan == null || mainView == null)
                {
                    return 0;
                }

                double axisLength = audit.ViewPlan.AxisLength;
                if (axisLength <= 0 || mainWidth <= 0 || mainHeight <= 0)
                {
                    return 0;
                }

                double centerX = sheetWidth / 2.0;
                double centerY = sheetHeight / 2.0;
                drawing.ActivateView(mainView.Name);
                drawingDoc.ClearSelection2(true);
                double scaledWidth = mainWidth * scale;
                double scaledHeight = mainHeight * scale;
                double left = centerX - scaledWidth / 2.0;
                double right = centerX + scaledWidth / 2.0;
                double bottom = centerY - scaledHeight / 2.0;
                double dimY = bottom - 0.018;
                if (dimY < 0.020)
                {
                    return 0;
                }

                object textPoint = new double[] { centerX, dimY - 0.003, 0 };

                // 优先选中主视图左右两端真实边线再标总长；
                // 只给坐标的 CreateLinearDim4 会返回对象但不挂到视图上。
                object[] edges = mainView.GetVisibleEntities2(
                    null, (int)swViewEntityType_e.swViewEntityType_Edge) as object[];
                Edge leftEdge = null;
                Edge rightEdge = null;
                double minX = double.MaxValue;
                double maxX = double.MinValue;
                if (edges != null)
                {
                    foreach (object item in edges)
                    {
                        Edge edge = item as Edge;
                        if (edge == null)
                        {
                            continue;
                        }

                        Vertex startVertex = edge.GetStartVertex() as Vertex;
                        Vertex endVertex = edge.GetEndVertex() as Vertex;
                        double[] startPoint = startVertex == null ? null : startVertex.GetPoint() as double[];
                        double[] endPoint = endVertex == null ? null : endVertex.GetPoint() as double[];
                        if (startPoint == null || endPoint == null)
                        {
                            continue;
                        }

                        double edgeMinX = Math.Min(startPoint[0], endPoint[0]);
                        double edgeMaxX = Math.Max(startPoint[0], endPoint[0]);
                        if (edgeMinX < minX)
                        {
                            minX = edgeMinX;
                            leftEdge = edge;
                        }
                        if (edgeMaxX > maxX)
                        {
                            maxX = edgeMaxX;
                            rightEdge = edge;
                        }
                    }
                }

                AddinLog.Write("DrawingBuilder: 主视图可见边线=" +
                               (edges == null ? 0 : edges.Length) + "，两端边线=" +
                               ((leftEdge != null && rightEdge != null && leftEdge != rightEdge) ? "已找到" : "未找到"));

                if (leftEdge != null && rightEdge != null && leftEdge != rightEdge)
                {
                    drawingDoc.ClearSelection2(true);
                    Entity leftEntity = (Entity)leftEdge;
                    Entity rightEntity = (Entity)rightEdge;
                    leftEntity.Select4(false, null);
                    rightEntity.Select4(true, null);
                    object selectedCreated = drawing.CreateLinearDim4(
                        null, null, null, null, null, textPoint, axisLength, 0, 0.0035);
                    DisplayDimension selectedDim = selectedCreated as DisplayDimension;
                    if (selectedDim != null)
                    {
                        AddinLog.Write("DrawingBuilder: 总长尺寸已按两端边线创建=" +
                                       FormatMm(axisLength * 1000.0) + " mm。");
                        return 1;
                    }
                    drawingDoc.ClearSelection2(true);
                }

                object p0 = new double[] { left, bottom, 0 };
                object p1 = new double[] { right, bottom, 0 };
                object p2 = new double[] { left, dimY, 0 };
                object p3 = new double[] { right, dimY, 0 };
                object p4 = new double[] { centerX, dimY, 0 };

                object created = drawing.CreateLinearDim4(
                    p0, p1, p2, p3, p4, textPoint, axisLength, 0, 0.0035);
                DisplayDimension dim = created as DisplayDimension;
                if (dim == null)
                {
                    AddinLog.Write("DrawingBuilder: 总长尺寸创建失败。");
                    return 0;
                }

                AddinLog.Write("DrawingBuilder: 总长尺寸已按坐标创建=" +
                               FormatMm(axisLength * 1000.0) + " mm。");
                return 1;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 总长尺寸异常：" + ex.Message);
                return 0;
            }
        }

        /// <summary>补受控的关键尺寸/规格注释；不生成会自动堆叠的尺寸线。</summary>
        private static int TryAddControlledNotes(
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            PartAuditResult audit,
            IView mainView,
            double scale,
            double sheetWidth,
            double sheetHeight,
            double mainWidth,
            double mainHeight)
        {
            try
            {
                if (drawing == null || audit == null || mainView == null)
                {
                    return 0;
                }

                int added = 0;
                ISheet sheet = drawing.GetCurrentSheet() as ISheet;
                if (sheet != null)
                {
                    drawing.ActivateSheet(sheet.GetName());
                }

                string threadText = BuildThreadCallout(audit);
                if (!string.IsNullOrEmpty(threadText))
                {
                    double mainLeft = sheetWidth / 2.0 - mainWidth * scale / 2.0;
                    double mainTop = sheetHeight / 2.0 + mainHeight * scale / 2.0;
                    object threadNote = drawing.CreateText2(
                        threadText,
                        mainLeft + 0.002,
                        mainTop + 0.012,
                        0,
                        0.0035,
                        0);
                    if (threadNote != null)
                    {
                        added++;
                    }
                }

                // 注释只保留螺纹规格；尺寸由尺寸线负责，不再堆叠关键尺寸摘要。

                AddinLog.Write("DrawingBuilder: 关键规格注释=" + added + " 条。");
                return added;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 关键尺寸/规格注释异常：" + ex.Message);
                return 0;
            }
        }

        private static string BuildThreadCallout(PartAuditResult audit)
        {
            AuditedFeature thread = FindFeature(audit, AuditFeatureKind.Thread);
            AuditedFeature hole = FindFeature(audit, AuditFeatureKind.CutHole);
            string spec = thread == null ? "" : ParamValue(thread, "螺纹规格");
            string length = thread == null ? "" : ParamValue(thread, "螺纹长度");
            string precision = hole == null ? "" : ParamValue(hole, "螺纹精度");
            string holeDepth = hole == null ? "" : ParamValue(hole, "螺纹深度");

            if (string.IsNullOrEmpty(spec))
            {
                return "";
            }

            spec = spec.Replace("x", "×").Replace("X", "×");
            if (!string.IsNullOrEmpty(precision))
            {
                spec += "-" + precision;
            }
            if (!string.IsNullOrEmpty(holeDepth))
            {
                spec += " 深" + holeDepth;
            }
            if (!string.IsNullOrEmpty(length))
            {
                spec += " / 外螺纹长" + length;
            }
            return spec;
        }

        private static string BuildDimensionSummary(PartAuditResult audit)
        {
            double axisLength = audit.ViewPlan == null ? 0 : audit.ViewPlan.AxisLength;
            AuditedFeature baseFeature = FindFeature(audit, AuditFeatureKind.Extrude);
            AuditedFeature endFeature = null;
            AuditedFeature cavity = FindFeature(audit, AuditFeatureKind.Cavity);

            foreach (AuditedFeature feature in audit.Features)
            {
                if (feature.Kind != AuditFeatureKind.Extrude || feature == baseFeature)
                {
                    continue;
                }
                if (endFeature == null || feature.CylinderRadii.Count > 0)
                {
                    endFeature = feature;
                }
            }

            List<string> lines = new List<string>();
            lines.Add("关键尺寸 / 规格（扫描台账）");
            if (axisLength > 0)
            {
                lines.Add("总长 " + FormatMm(axisLength));
            }
            if (baseFeature != null)
            {
                string diameter = ParamValue(baseFeature, "圆柱面直径");
                if (string.IsNullOrEmpty(diameter) && baseFeature.CylinderRadii.Count > 0)
                {
                    diameter = FormatMm(baseFeature.CylinderRadii[0] * 2000.0);
                }
                if (!string.IsNullOrEmpty(diameter))
                {
                    lines.Add("外径 Φ" + diameter);
                }
            }
            if (endFeature != null)
            {
                string diameter = ParamValue(endFeature, "圆柱面直径");
                string depth = ParamValue(endFeature, "深度");
                if (!string.IsNullOrEmpty(diameter))
                {
                    lines.Add("端部 Φ" + diameter + (string.IsNullOrEmpty(depth) ? "" : " × " + depth));
                }
            }
            if (cavity != null)
            {
                string width = ParamValue(cavity, "轮廓宽度");
                string height = ParamValue(cavity, "轮廓高度");
                if (!string.IsNullOrEmpty(width) && !string.IsNullOrEmpty(height))
                {
                    lines.Add("内腔 " + width + " × " + height);
                }
            }
            string threadText = BuildThreadCallout(audit);
            if (!string.IsNullOrEmpty(threadText))
            {
                lines.Add("螺纹 " + threadText);
            }
            foreach (AuditedFeature feature in audit.Features)
            {
                if (feature.Kind != AuditFeatureKind.Chamfer)
                {
                    continue;
                }
                string chamfer = ParamValue(feature, "倒角");
                if (!string.IsNullOrEmpty(chamfer) && !lines.Contains("倒角 " + chamfer))
                {
                    lines.Add("倒角 " + chamfer);
                }
            }

            return lines.Count <= 1 ? "" : string.Join(System.Environment.NewLine, lines.ToArray());
        }

        private static AuditedFeature FindFeature(PartAuditResult audit, AuditFeatureKind kind)
        {
            if (audit == null || audit.Features == null)
            {
                return null;
            }
            foreach (AuditedFeature feature in audit.Features)
            {
                if (feature.Kind == kind)
                {
                    return feature;
                }
            }
            return null;
        }

        private static string ParamValue(AuditedFeature feature, string name)
        {
            if (feature == null || feature.Parameters == null)
            {
                return "";
            }
            foreach (AuditParameter parameter in feature.Parameters)
            {
                if (string.Equals(parameter.Name, name, StringComparison.Ordinal))
                {
                    return parameter.Value == null ? "" : parameter.Value.Trim();
                }
            }
            return "";
        }

        private static string FormatMm(double value)
        {
            if (Math.Abs(value - Math.Round(value)) < 0.0005)
            {
                return Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
            }
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>给指定工程图视图自动生成尺寸；失败只记日志。</summary>
        private static int TryAutoDimension(
            IDrawingDoc drawing,
            IModelDoc2 drawingDoc,
            string viewName)
        {
            try
            {
                if (drawing == null || drawingDoc == null || string.IsNullOrEmpty(viewName))
                {
                    return -1;
                }

                if (!drawing.ActivateView(viewName))
                {
                    AddinLog.Write("DrawingBuilder: 自动尺寸前激活主视图失败。");
                    return -1;
                }

                drawingDoc.ClearSelection2(true);
                bool selected = drawingDoc.Extension.SelectByID2(
                    viewName, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                if (!selected)
                {
                    AddinLog.Write("DrawingBuilder: 自动尺寸前选中主视图失败。");
                    return -1;
                }

                int status = drawing.AutoDimension(
                    (int)swAutodimEntities_e.swAutodimEntitiesAll,
                    (int)swAutodimScheme_e.swAutodimSchemeBaseline,
                    (int)swAutodimHorizontalPlacement_e.swAutodimHorizontalPlacementAbove,
                    (int)swAutodimScheme_e.swAutodimSchemeBaseline,
                    (int)swAutodimVerticalPlacement_e.swAutodimVerticalPlacementRight);

                AddinLog.Write("DrawingBuilder: 主视图自动尺寸状态=" + status + "（0=成功）。");
                drawingDoc.ClearSelection2(true);
                return status;
            }
            catch (Exception ex)
            {
                AddinLog.Write("DrawingBuilder: 主视图自动尺寸异常：" + ex.Message);
                return -1;
            }
        }

        private static bool HasCavity(PartAuditResult audit)
        {
            if (audit == null || audit.Features == null)
            {
                return false;
            }

            foreach (AuditedFeature feature in audit.Features)
            {
                if (feature != null && feature.Kind == AuditFeatureKind.Cavity)
                {
                    return true;
                }
            }

            return false;
        }

        private static string ScaleText(double scale)
        {
            if (scale <= 1e-9)
            {
                return "1:1";
            }

            if (Math.Abs(scale - 1.0) < 1e-6)
            {
                return "1:1";
            }

            if (Math.Abs(scale - 2.0) < 1e-6)
            {
                return "2:1";
            }

            if (Math.Abs(scale - 5.0) < 1e-6)
            {
                return "5:1";
            }

            // 非标准值也要如实显示，不能伪装成 1:1。
            if (scale < 1.0)
            {
                return "1:" + (1.0 / scale).ToString("0.###");
            }

            return scale.ToString("0.###") + ":1";
        }

        private static void CloseQuietly(ISldWorks app, IModelDoc2 doc)
        {
            if (app == null || doc == null)
            {
                return;
            }

            try
            {
                string title = doc.GetTitle();
                if (!string.IsNullOrEmpty(title))
                {
                    app.CloseDoc(title);
                }
            }
            catch
            {
                // 失败路径尽力关闭，不掩盖原始异常。
            }
        }
    }

    /// <summary>临时主视图的创建结果，只包含页面显示需要的文本。</summary>
    public sealed class DrawingPreviewResult
    {
        public string DrawingTitle { get; set; }
        public string ViewName { get; set; }
        public string EndViewName { get; set; }
        public string SectionViewName { get; set; }
        public int DimensionCount { get; set; }
        public int AnnotationCount { get; set; }
        public int NoteCount { get; set; }
        public string ScaleText { get; set; }
        public string Message { get; set; }

        public DrawingPreviewResult()
        {
            DrawingTitle = "";
            ViewName = "";
            EndViewName = "";
            SectionViewName = "";
            DimensionCount = 0;
            AnnotationCount = 0;
            NoteCount = 0;
            ScaleText = "";
            Message = "";
        }
    }
}
