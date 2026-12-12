using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using ConvenientToolbox.Addin;
using ConvenientToolbox.Tabs.AutoDrawing;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 「自动出图」页的数据与流程（WPF 版）。
    ///
    /// 业务完全复用：扫描用 PartAuditor，主视图用 DrawingBuilder。
    /// 这一版重点是把旧页面那个"一大段文本框"拆成能看懂的层次：
    ///   零件画像（这是什么东西）→ 轴向结构（每一段是什么）→ 标注计划（准备怎么标）。
    /// </summary>
    public sealed class AutoDrawingViewModel : ObservableObject
    {
        private IToolboxHost _host;

        private PartAuditResult _last;
        private bool _busy;

        public AutoDrawingViewModel(IToolboxHost host)
        {
            _host = host;

            Segments = new ObservableCollection<SegmentRow>();
            Suggestions = new ObservableCollection<SuggestionRow>();
            Warnings = new ObservableCollection<string>();

            ScanCommand = new RelayCommand((Action)Scan, (Func<bool>)delegate { return !_busy; });
            PreviewCommand = new RelayCommand((Action)Preview, (Func<bool>)delegate { return !_busy && _last != null; });
            ReportCommand = new RelayCommand((Action)ShowReport, (Func<bool>)delegate { return _last != null; });
            RefreshDocCommand = new RelayCommand(ReadDocumentInfo);
            HelpCommand = new RelayCommand(ShowHelp);

            ReadDocumentInfo();
        }

        #region 页面/宿主对接

        /// <summary>完整报告（旧页面里的那段长文本）。由 View 弹出来。</summary>
        public Action<string> ShowReportDialog;

        /// <summary>生成临时主视图后的提示。由 View 弹出来。</summary>
        public Action<string, bool> PreviewResultDialog;

        public void AttachHost(IToolboxHost host)
        {
            if (host == null) return;
            _host = host;
            ReadDocumentInfo();
        }

        public void RefreshDocInfo() { ReadDocumentInfo(); }

        public IToolboxHost HostForDialogs { get { return _host; } }

        #endregion

        #region 命令

        public RelayCommand ScanCommand { get; private set; }
        public RelayCommand PreviewCommand { get; private set; }
        public RelayCommand ReportCommand { get; private set; }
        public RelayCommand RefreshDocCommand { get; private set; }
        public RelayCommand HelpCommand { get; private set; }

        #endregion

        #region 文档

        private string _docTitle = "没有打开的文档";
        private string _docPath = "请先在 SolidWorks 里打开一个零件（.SLDPRT）";
        private string _docKind = "无文档";

        public string DocTitle { get { return _docTitle; } private set { Set(ref _docTitle, value); } }
        public string DocPath { get { return _docPath; } private set { Set(ref _docPath, value); } }
        public string DocKind { get { return _docKind; } private set { Set(ref _docKind, value); } }

        private void ReadDocumentInfo()
        {
            try
            {
                SolidWorks.Interop.sldworks.ISldWorks app = _host == null ? null : _host.SwApp;
                SolidWorks.Interop.sldworks.IModelDoc2 doc = app == null ? null : app.ActiveDoc as SolidWorks.Interop.sldworks.IModelDoc2;

                if (doc == null)
                {
                    DocTitle = "没有打开的文档";
                    DocPath = "请先在 SolidWorks 里打开一个零件（.SLDPRT）";
                    DocKind = "无文档";
                    return;
                }

                DocTitle = doc.GetTitle();
                DocPath = doc.GetPathName();

                bool part = (doc as SolidWorks.Interop.sldworks.IPartDoc) != null;
                DocKind = part ? "零件" : "非零件";

                if (!part) DocPath = DocPath + "（本功能只处理 .SLDPRT）";
                else if (string.IsNullOrEmpty(DocPath)) DocPath = "（尚未保存）";
            }
            catch (Exception ex)
            {
                DocTitle = "读取文档失败";
                DocPath = ex.Message;
                DocKind = "未知";
            }
        }

        #endregion

        #region 状态

        public bool Busy
        {
            get { return _busy; }
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise("ScanText");
                ScanCommand.Refresh();
                PreviewCommand.Refresh();
            }
        }

        public string ScanText { get { return _busy ? "正在扫描…" : "扫描当前零件"; } }

        private string _statusText = "准备就绪。点「扫描当前零件」读取特征和参数。";

        public string StatusText { get { return _statusText; } private set { Set(ref _statusText, value); } }

        private bool _statusError;

        public bool StatusIsError { get { return _statusError; } private set { Set(ref _statusError, value); } }

        private void Status(string text, bool error)
        {
            StatusText = text;
            StatusIsError = error;
        }

        #endregion

        #region 画像与统计

        public bool Scanned { get { return _last != null; } }

        public bool Step1Done { get { return _last != null; } }

        public string Step1Note
        {
            get
            {
                if (_last == null) return "待执行";
                return "已读 " + _last.Features.Count + " 个特征";
            }
        }

        public bool Step2Done { get { return _last != null && _last.ViewPlan != null; } }

        public string Step2Note
        {
            get
            {
                if (_last == null) return "先扫描";
                if (_last.Portrait == null) return "没有画像";
                return _last.Portrait.PartKind;
            }
        }

        public string PartKind { get { return _last != null && _last.Portrait != null ? _last.Portrait.PartKind : "—"; } }

        public string KindReason
        {
            get
            {
                if (_last == null || _last.Portrait == null) return "";
                return _last.Portrait.KindReason;
            }
        }

        public string AxisText
        {
            get
            {
                if (_last == null || _last.Portrait == null) return "—";
                PartPortrait p = _last.Portrait;
                return p.AxisName + " 轴 · 长 " + Mm(p.AxisLength) + " mm";
            }
        }

        public string ShapeText
        {
            get
            {
                if (_last == null || _last.Portrait == null) return "—";
                PartPortrait p = _last.Portrait;

                if (p.IsRevolution) return "回转体（轴/套类，用 Ø 描述）";

                double a = p.SizeX, b = p.SizeY, c = p.SizeZ;
                double max = Math.Max(a, Math.Max(b, c));
                double min = Math.Min(a, Math.Min(b, c));
                double mid = a + b + c - max - min;

                if (max <= 1e-9) return "—";
                return "长 " + Mm(max) + " × 宽 " + Mm(mid) + " × 厚 " + Mm(min) + " mm";
            }
        }

        public string DatumText
        {
            get
            {
                if (_last == null || _last.Portrait == null) return "—";
                string d = _last.Portrait.DatumCandidate;
                return string.IsNullOrEmpty(d) ? "—" : d;
            }
        }

        public string FeatureCountText { get { return _last == null ? "0" : _last.Features.Count.ToString(); } }

        public string ParameterCountText
        {
            get
            {
                if (_last == null) return "0";
                int n = 0;
                foreach (AuditedFeature f in _last.Features) n += f.Parameters == null ? 0 : f.Parameters.Count;
                return n.ToString();
            }
        }

        public string WarningCountText
        {
            get
            {
                if (_last == null) return "0";
                int n = _last.Warnings.Count;
                if (_last.SkippedFeatureCount > 0) n++;
                return n.ToString();
            }
        }

        public bool HasWarnings { get { return _last != null && (_last.Warnings.Count > 0 || _last.SkippedFeatureCount > 0); } }

        public string BodyCountText { get { return _last == null ? "0" : _last.BodyCount.ToString(); } }

        private static string Mm(double meters)
        {
            return (meters * 1000.0).ToString("0.##");
        }

        #endregion

        #region 列表

        public ObservableCollection<SegmentRow> Segments { get; private set; }
        public ObservableCollection<SuggestionRow> Suggestions { get; private set; }
        public ObservableCollection<string> Warnings { get; private set; }

        public bool HasSegments { get { return Segments.Count > 0; } }
        public bool HasSuggestions { get { return Suggestions.Count > 0; } }

        public string SegmentTitle
        {
            get
            {
                if (_last == null || _last.Portrait == null) return "结构分解";
                return _last.Portrait.IsRevolution ? "轴向结构（从基准端起）" : "特征分布（沿最长边）";
            }
        }

        public string SuggestionTitle
        {
            get { return "标注计划（" + Suggestions.Count + " 条）"; }
        }

        private void RebuildLists()
        {
            Segments.Clear();
            Suggestions.Clear();
            Warnings.Clear();

            if (_last != null)
            {
                if (_last.Portrait != null)
                {
                    bool rev = _last.Portrait.IsRevolution;
                    foreach (PortraitSegment s in _last.Portrait.Segments)
                    {
                        Segments.Add(new SegmentRow(s, rev));
                    }
                }

                if (_last.Portrait != null)
                {
                    foreach (AnnotationSuggestion a in _last.Portrait.Suggestions)
                    {
                        Suggestions.Add(new SuggestionRow(a));
                    }
                }

                foreach (string w in _last.Warnings) Warnings.Add(w);
                if (_last.SkippedFeatureCount > 0)
                {
                    Warnings.Add("有 " + _last.SkippedFeatureCount + " 个特征没读到参数（详情见完整报告）");
                }
            }

            Raise("HasSegments");
            Raise("HasSuggestions");
            Raise("SegmentTitle");
            Raise("SuggestionTitle");
            Raise("Warnings");
            Raise("HasWarnings");
            Raise("WarningCountText");
        }

        #endregion

        #region 流程

        public void Scan()
        {
            if (_busy) return;

            Busy = true;
            Status("正在读取实体、特征树和特征参数，请稍候…", false);
            ReadDocumentInfo();

            PartAuditResult result = null;
            string failTitle = null;
            string failDetail = null;

            try
            {
                result = PartAuditor.Audit(_host);
            }
            catch (AuditException ex)
            {
                AddinLog.Write("自动出图 · 零件扫描异常：" + ex.Message);
                AddinLog.Detail(ex.ToString());
                failTitle = "扫描已终止：" + ex.ChineseMessage;
                failDetail = ex.ChineseMessage + "\n\n错误码：" + ex.Code + "\n阶段：" + ex.Stage +
                             "\n\n日志：" + AddinLog.FilePath;
            }
            catch (Exception ex)
            {
                AddinLog.Write("自动出图 · 未预期异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.ToString());
                failTitle = "扫描已终止：发生未预期错误。";
                failDetail = "扫描过程中发生未预期错误：" + ex.Message +
                             "\n\n详细信息已写入：" + AddinLog.FilePath;
            }

            Busy = false;

            if (failTitle != null)
            {
                Status(failTitle, true);
                NotifyAll();
                if (PreviewResultDialog != null) PreviewResultDialog(failDetail, true);
                return;
            }

            _last = result;

            RebuildLists();
            NotifyAll();

            int unknown = 0;
            if (result.Portrait != null)
            {
                // 画像里没识别出类型的段落数量，等于"需要人再看一眼"的条数
                foreach (PortraitSegment s in result.Portrait.Segments)
                {
                    if (s.Kind == "其它" || s.Kind == "未识别") unknown++;
                }
            }

            Status("扫描完成：" + result.Features.Count + " 个特征，" + ParameterCountText +
                   " 个参数" + (unknown > 0 ? "，其中 " + unknown + " 段没识别出类型" : "") +
                   "。可以点「生成临时主视图」检查方向。",
                   result.Features.Count == 0);
        }

        public void Preview()
        {
            if (_busy || _last == null) return;

            Busy = true;
            Status("正在新建临时工程图并插入主视图，请稍候…", false);

            string message = null;
            bool error = false;

            try
            {
                DrawingPreviewResult preview = DrawingBuilder.CreateMainView(_host.SwApp, _last);
                message = preview.Message +
                          "\n\n请检查：\n1. 零件是不是横着放；\n2. 轴线是不是水平。\n\n" +
                          "这张工程图没有保存，看完不要点保存，直接关闭工程图窗口。";
            }
            catch (AuditException ex)
            {
                AddinLog.Write("自动出图 · 生成临时主视图异常：" + ex.Message);
                AddinLog.Detail(ex.ToString());
                error = true;
                message = ex.ChineseMessage + "\n\n错误码：" + ex.Code + "\n阶段：" + ex.Stage +
                          "\n\n日志：" + AddinLog.FilePath;
            }
            catch (Exception ex)
            {
                AddinLog.Write("自动出图 · 生成临时主视图未预期异常：" + ex.GetType().Name + " - " + ex.Message);
                AddinLog.Detail(ex.ToString());
                error = true;
                message = "生成临时主视图时发生未预期错误：" + ex.Message +
                          "\n\n详细信息已写入：" + AddinLog.FilePath;
            }

            Busy = false;

            Status(error ? "生成主视图失败（详情见提示）" : "临时主视图已生成（工程图没有保存）", error);

            if (PreviewResultDialog != null) PreviewResultDialog(message, error);
        }

        private void ShowReport()
        {
            if (_last == null || ShowReportDialog == null) return;
            ShowReportDialog(BuildReport(_last));
        }

        /// <summary>
        /// 完整报告：给"我要看全"的用户。主界面只展示结论，细节都在这里。
        /// </summary>
        private static string BuildReport(PartAuditResult r)
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("=== 零件扫描报告 ===");
            sb.AppendLine("零件：" + (r.DocumentTitle ?? ""));
            sb.AppendLine("路径：" + (string.IsNullOrEmpty(r.ModelPath) ? "（尚未保存）" : r.ModelPath));
            sb.AppendLine("扫描器：" + r.ScannerVersion + "　SolidWorks：" + r.SolidWorksRevision);
            sb.AppendLine("配置数：" + r.ConfigurationCount + "　实体数：" + r.BodyCount +
                          "　面数：" + r.FaceCount);
            sb.AppendLine("外形（mm）：" + (r.SizeX * 1000).ToString("0.##") + " × " +
                          (r.SizeY * 1000).ToString("0.##") + " × " +
                          (r.SizeZ * 1000).ToString("0.##"));
            sb.AppendLine();

            if (r.Portrait != null)
            {
                sb.AppendLine(r.Portrait.ToText());
            }
            else
            {
                sb.AppendLine("=== 零件画像 ===");
                sb.AppendLine("（未生成）");
            }

            sb.AppendLine();
            sb.AppendLine("=== 特征清单（" + r.Features.Count + "）===");
            int i = 1;
            foreach (AuditedFeature f in r.Features)
            {
                sb.Append(i.ToString()).Append(". ").Append(f.Name)
                  .Append("　[").Append(f.TypeName).Append("]")
                  .Append("　面 ").Append(f.FaceCount);

                if (f.Suppressed) sb.Append("　（压缩）");
                if (f.ErrorCode != 0) sb.Append("　（错误码 ").Append(f.ErrorCode).Append("）");

                sb.AppendLine();

                if (f.Parameters != null)
                {
                    foreach (AuditParameter p in f.Parameters)
                    {
                        sb.AppendLine("     · " + p.Name + " = " + p.Value +
                                      (string.IsNullOrEmpty(p.Unit) ? "" : " " + p.Unit) +
                                      (string.IsNullOrEmpty(p.Note) ? "" : "　（" + p.Note + "）"));
                    }
                }

                i++;
            }

            if (r.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("=== 警告（" + r.Warnings.Count + "）===");
                foreach (string w in r.Warnings) sb.AppendLine("· " + w);
            }

            return sb.ToString();
        }

        private void ShowHelp()
        {
            System.Windows.MessageBox.Show(
                "1. 在 SolidWorks 里打开一个零件（.SLDPRT）；\n" +
                "2. 点「扫描当前零件」：只读特征树和参数，不改模型、不建工程图；\n" +
                "3. 看左边的「零件画像」：这是什么零件、轴在哪、分几段；\n" +
                "4. 看右边的「标注计划」：准备标什么、标在哪、第几层；\n" +
                "5. 需要核对方向时点「生成临时主视图」——它只建临时工程图，不保存。\n\n" +
                "这一阶段只做到「临时主视图」，正式落图（GB 标注、图幅自适应）是下一步。",
                "自动出图 · 使用说明");
        }

        private void NotifyAll()
        {
            Raise("Scanned");
            Raise("Step1Done");
            Raise("Step1Note");
            Raise("Step2Done");
            Raise("Step2Note");
            Raise("PartKind");
            Raise("KindReason");
            Raise("AxisText");
            Raise("ShapeText");
            Raise("DatumText");
            Raise("FeatureCountText");
            Raise("ParameterCountText");
            Raise("WarningCountText");
            Raise("BodyCountText");
            Raise("HasWarnings");
            Raise("HasSegments");
            Raise("HasSuggestions");
            Raise("SegmentTitle");
            Raise("SuggestionTitle");
            PreviewCommand.Refresh();
            ReportCommand.Refresh();
        }

        #endregion

        #region 行模型

        /// <summary>轴向结构/特征分布的一行</summary>
        public sealed class SegmentRow
        {
            private readonly PortraitSegment _s;

            public SegmentRow(PortraitSegment s, bool revolution)
            {
                _s = s;
                ShowDiameter = revolution && s.Diameter > 1e-9;
            }

            public bool ShowDiameter { get; private set; }

            public string Kind { get { return _s.Kind; } }

            public string RangeText
            {
                get { return Mm(_s.Start) + " → " + Mm(_s.End); }
            }

            public string SpanText { get { return "长 " + Mm(_s.Span); } }

            public string DiameterText { get { return ShowDiameter ? "Ø" + Mm(_s.Diameter) : "—"; } }

            public string DetailText
            {
                get
                {
                    StringBuilder sb = new StringBuilder();

                    if (_s.Depth > 1e-9) sb.Append("深 ").Append(Mm(_s.Depth)).Append("　");
                    if (!string.IsNullOrEmpty(_s.ThreadText)) sb.Append(_s.ThreadText).Append("　");
                    if (_s.ChamferSize > 1e-9) sb.Append("C").Append(Mm(_s.ChamferSize));
                    if (_s.Instances > 1) sb.Append("　×").Append(_s.Instances);

                    string t = sb.ToString().Trim();
                    return t.Length == 0 ? "—" : t;
                }
            }

            public string FeatureName { get { return string.IsNullOrEmpty(_s.FeatureName) ? "—" : _s.FeatureName; } }

            public string NotesText
            {
                get
                {
                    if (_s.Notes == null || _s.Notes.Count == 0) return "";
                    StringBuilder sb = new StringBuilder();
                    foreach (string n in _s.Notes) sb.Append("· ").Append(n).Append("  ");
                    return sb.ToString().Trim();
                }
            }

            private static string Mm(double meters)
            {
                return (meters * 1000.0).ToString("0.##");
            }
        }

        /// <summary>标注计划的一行</summary>
        public sealed class SuggestionRow
        {
            private readonly AnnotationSuggestion _a;

            public SuggestionRow(AnnotationSuggestion a) { _a = a; }

            public string Text { get { return _a.Text; } }

            public string What { get { return _a.What; } }

            public string TargetView { get { return _a.TargetView; } }

            public string LayerText { get { return "第 " + _a.Layer + " 层"; } }

            public string Form
            {
                get
                {
                    // 英文枚举翻成人话 —— 界面上一排 Linear/ChamferCallout 没人看得懂
                    switch (_a.Form)
                    {
                        case "Linear": return "线性尺寸";
                        case "Diameter": return "直径";
                        case "ChamferCallout": return "倒角标注";
                        case "HoleCallout": return "孔标注";
                        case "ThreadCallout": return "螺纹标注";
                        case "Callout": return "引线说明";
                        default: return _a.Form ?? "";
                    }
                }
            }

            public string Reason { get { return _a.Reason; } }

            public string Tooltip
            {
                get { return _a.What + "\n" + _a.Reason; }
            }
        }

        #endregion
    }
}