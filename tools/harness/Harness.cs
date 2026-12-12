// 自动出图 · 端到端验收测试台（一次性工具，不属于插件本体）
// 作用：附着正在运行的 SolidWorks，调用插件里的 PartAuditor / DrawingBuilder，
//       然后把视图的真实几何（位置、外框、比例、图纸尺寸）原样打出来，
//       用于核实 GetOutline 的返回顺序与 A1/A2/A3 三条硬验收。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using SolidWorks.Interop.sldworks;

internal static class Harness
{
    private static readonly StringBuilder Log = new StringBuilder();

    private static void W(string s) { Log.AppendLine(s); Console.WriteLine(s); }

    private static string F(double v) { return v.ToString("0.000000", CultureInfo.InvariantCulture); }

    [STAThread]
    private static int Main(string[] args)
    {
        string addinDll = args != null && args.Length > 0
            ? args[0]
            : @"D:\SWAddin\_ci_build\ConvenientToolbox.dll";
        string mode = args != null && args.Length > 1 ? args[1] : "full";

        bool cleanMode = mode == "clean";
        bool listMode = mode == "list";
        bool openMode = mode == "open";
        bool cycleMode = mode == "cycle";
        ISldWorks app = null;
        string[] progIds = { "SldWorks.Application.26", "SldWorks.Application", "SldWorks.Application.32" };
        string lastErr = "";
        foreach (string pid in progIds)
        {
            try
            {
                object com = System.Runtime.InteropServices.Marshal.GetActiveObject(pid);
                app = com as ISldWorks;
                if (app != null) { W("attached via : " + pid); break; }
                lastErr = pid + " -> 对象不是 ISldWorks";
            }
            catch (Exception ex)
            {
                lastErr = pid + " -> " + ex.GetType().Name + " / 0x" + ex.HResult.ToString("X8");
            }
        }
        if (app == null) { W("FAIL 附着 SolidWorks：" + lastErr); Flush(); return 2; }

        if (cycleMode)
        {
            string tp2 = System.IO.File.ReadAllText(@"D:\SWAddin\_ci_build\target.txt", Encoding.UTF8).Trim();
            IModelDoc2 od2 = app.GetOpenDocumentByName(tp2) as IModelDoc2;
            if (od2 != null)
            {
                W("closing : " + od2.GetTitle());
                app.CloseDoc(od2.GetTitle());
                System.Threading.Thread.Sleep(1500);
            }
            int e2 = 0, w2 = 0;
            W("reopen   : " + (app.OpenDoc6(tp2, 1, 1, "", ref e2, ref w2) == null ? "fail" : "ok") + " err=" + e2);
            Flush(); return 0;
        }

        if (openMode)
        {
            string tp = System.IO.File.ReadAllText(@"D:\SWAddin\_ci_build\target.txt", Encoding.UTF8).Trim();
            W("target : " + tp);
            int err = 0, warn = 0;
            object od = app.OpenDoc6(tp, 1, 1, "", ref err, ref warn);
            W("OpenDoc6 : err=" + err + " warn=" + warn + " doc=" + (od == null ? "(null)" : "ok"));
            Flush(); return 0;
        }

        if (listMode)
        {
            Array d0 = app.GetDocuments() as Array;
            if (d0 != null) for (int i = 0; i < d0.Length; i++)
            {
                IModelDoc2 d = d0.GetValue(i) as IModelDoc2;
                if (d == null) continue;
                W("doc[" + i + "] type=" + Num(() => d.GetType()) + "  " + SafeStr(() => d.GetTitle()));
            }
            Flush(); return 0;
        }

        if (cleanMode)
        {
            int closed = 0;
            try
            {
                Array docs0 = app.GetDocuments() as Array;
                if (docs0 != null)
                {
                    for (int i = 0; i < docs0.Length; i++)
                    {
                        IModelDoc2 d = docs0.GetValue(i) as IModelDoc2;
                        if (d == null) continue;
                        string pt = "";
                        try { pt = d.GetPathName(); } catch { }
                        string tt = "";
                        try { tt = d.GetTitle(); } catch { }
                        if (string.IsNullOrEmpty(pt) && (tt.Contains("工程图") || tt.ToUpperInvariant().Contains("DRAWING")))
                        {
                            try { app.CloseDoc(tt); closed++; W("closed : " + tt); }
                            catch (Exception ex) { W("close fail " + tt + " : " + ex.Message); }
                        }
                    }
                }
            }
            catch (Exception ex) { W("clean fail: " + ex.Message); }
            W("closed total : " + closed);
            Flush();
            return 0;
        }

        W("=== APP ===");
        W("revision : " + Safe(() => app.RevisionNumber()));
        // 版本号：RevisionNumber 已够用，GetBuildNumbers2 需要 out 参数，这里不取

        IModelDoc2 doc = null;
        string[] targets = { };
        try
        {
            string tf = @"D:\SWAddin\_ci_build\target.txt";
            if (System.IO.File.Exists(tf))
            {
                string tp = System.IO.File.ReadAllText(tf, Encoding.UTF8).Trim();
                if (tp.Length > 0) targets = new[] { tp };
            }
        }
        catch { }

        if (targets.Length > 0)
        {
            try
            {
                doc = app.GetOpenDocumentByName(targets[0]) as IModelDoc2;
                if (doc == null)
                {
                    int e0 = 0, w0 = 0;
                    doc = app.OpenDoc6(targets[0], 1, 1, "", ref e0, ref w0) as IModelDoc2;
                    W("opened target : err=" + e0);
                }
                else { app.ActivateDoc3(doc.GetTitle(), true, 0, 0); }
            }
            catch (Exception ex) { W("open target fail: " + ex.Message); }
        }

        try
        {
            Array docs = app.GetDocuments() as Array;
            if (doc == null && docs != null)
            {
                for (int i = 0; i < docs.Length; i++)
                {
                    IModelDoc2 d = docs.GetValue(i) as IModelDoc2;
                    if (d != null && d.GetType() == 1)
                    {
                        doc = d;
                        break;
                    }
                }
            }
        }
        catch (Exception ex) { W("GetDocuments fail: " + ex.Message); }
        if (doc == null) doc = Safe(() => app.ActiveDoc) as IModelDoc2;
        if (doc == null) { W("FAIL 当前没有打开的文档"); Flush(); return 3; }

        W("=== DOC ===");
        W("title    : " + Safe(() => doc.GetTitle()));
        W("path     : " + Safe(() => doc.GetPathName()));
        W("type     : " + Safe(() => doc.GetType()));

        Assembly asm;
        try { asm = Assembly.LoadFrom(addinDll); }
        catch (Exception ex) { W("FAIL 载入插件 DLL：" + ex.Message); return 4; }
        W("addin    : " + asm.Location);

        Type tAuditor = asm.GetType("ConvenientToolbox.Tabs.AutoDrawing.PartAuditor");
        Type tBuilder = asm.GetType("ConvenientToolbox.Tabs.AutoDrawing.DrawingBuilder");
        if (tAuditor == null || tBuilder == null) { W("FAIL 找不到 PartAuditor / DrawingBuilder"); return 4; }

        // —— 1. 扫描 ——
        object audit = null;
        try
        {
            MethodInfo m = tAuditor.GetMethod("Audit", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(ISldWorks), typeof(IModelDoc2) }, null);
            audit = m.Invoke(null, new object[] { app, doc });
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException;
            Type tEx = inner == null ? null : inner.GetType();
            W("FAIL 扫描抛异常：" + (inner == null ? ex.Message : inner.Message));
            if (tEx != null)
            {
                W("  exType : " + tEx.Name);
                foreach (PropertyInfo p in tEx.GetProperties())
                {
                    try
                    {
                        object v = p.GetValue(inner, null);
                        if (v is string) W("  " + p.Name + " : " + v);
                    }
                    catch { }
                }
            }
            Flush(); return 5;
        }
        if (audit == null) { W("FAIL 扫描返回 null"); return 5; }

        W("=== AUDIT ===");
        DumpProps(audit, "audit");
        object plan = Get(audit, "ViewPlan");
        if (plan != null) DumpProps(plan, "plan");

        if (mode == "audit") { Flush(); return 0; }

        // —— 2. 落图 ——
        object result = null;
        try
        {
            MethodInfo m = tBuilder.GetMethod("CreateMainView", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(ISldWorks), typeof(object) }, null);
            if (m == null)
            {
                m = tBuilder.GetMethod("CreateMainView", BindingFlags.Public | BindingFlags.Static);
            }
            ParameterInfo[] ps = m.GetParameters();
            object[] callArgs = new object[ps.Length];
            callArgs[0] = app;
            if (ps.Length > 1) callArgs[1] = audit;
            for (int i = 2; i < ps.Length; i++) callArgs[i] = null;
            result = m.Invoke(null, callArgs);
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException;
            W("FAIL 落图抛异常：" + (inner == null ? ex.Message : inner.Message));
            Flush(); return 6;
        }

        W("=== BUILD RESULT ===");
        if (result == null) W("(null)");
        else DumpProps(result, "result");

        // —— 3. 视图几何 ——
        IModelDoc2 drawingDoc = Safe(() => app.ActiveDoc) as IModelDoc2;
        if (drawingDoc == null) { W("FAIL 落图后没有活动文档"); Flush(); return 7; }

        W("=== SHEET ===");
        object sheet = Safe(() => ((IDrawingDoc)drawingDoc).GetCurrentSheet());
        if (sheet != null)
        {
            ISheet s = sheet as ISheet;
            if (s != null)
            {
                try
                {
                    double w = 0, h = 0;
                    s.GetSize(ref w, ref h);
                    W("sheet size (m) : " + F(w) + " x " + F(h));
                }
                catch (Exception ex) { W("sheet.GetSize fail: " + ex.Message); }

                // sheet scale 探测在下面 ProbeSheetScale 里做
                try
                {
                    // ISheet.GetProperties2 的完整签名较繁，改用属性探测
                    ProbeSheetScale(s);
                }
                catch (Exception ex) { W("sheet scale probe fail: " + ex.Message); }
            }
        }

        W("=== VIEWS ===");
        var boxes = new List<string[]>();
        try
        {
            View v = ((IDrawingDoc)drawingDoc).GetFirstView() as View;
            int guard = 0;
            while (v != null && guard++ < 60)
            {
                string vn = SafeStr(() => v.GetName2());
                double[] pos = null;
                try { pos = v.Position as double[]; } catch { }
                double scale = Num(() => v.ScaleDecimal);
                int vtype = (int)Num(() => v.Type);
                bool isSheetView = vtype == 1;

                string outlineText = "";
                string[] box = null;
                try
                {
                    object ol = v.GetOutline();
                    if (ol is Array oa && oa.Length >= 4)
                    {
                        double a0 = Convert.ToDouble(oa.GetValue(0));
                        double a1 = Convert.ToDouble(oa.GetValue(1));
                        double a2 = Convert.ToDouble(oa.GetValue(2));
                        double a3 = Convert.ToDouble(oa.GetValue(3));
                        outlineText = "[" + F(a0) + ", " + F(a1) + ", " + F(a2) + ", " + F(a3) + "]";
                        box = new[]
                        {
                            vn,
                            F(Math.Min(a0, a2)), F(Math.Min(a1, a3)),
                            F(Math.Max(a0, a2)), F(Math.Max(a1, a3))
                        };
                        if (!isSheetView) boxes.Add(box);
                    }
                    else outlineText = ol == null ? "(null)" : ol.GetType().Name;
                }
                catch (Exception ex) { outlineText = "FAIL " + ex.Message; }

                W("-- view " + vn + "  type=" + vtype + "  scale=" + F(scale));
                if (pos != null && pos.Length >= 2) W("   position : " + F(pos[0]) + ", " + F(pos[1]));
                W("   outline  : " + outlineText);
                if (box != null)
                    W("   bbox     : x[" + box[1] + ".." + box[3] + "] y[" + box[2] + ".." + box[4] + "]");

                v = v.GetNextView() as View;
            }
        }
        catch (Exception ex) { W("遍历视图失败：" + ex.Message); }

        // —— 4. A1 判：两两重叠 ——
        W("=== CHECK A1 (overlap) ===");
        if (boxes.Count < 2) W("视图不足 2 个，跳过");
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
            {
                double ox = Math.Min(double.Parse(boxes[i][3]), double.Parse(boxes[j][3])) - Math.Max(double.Parse(boxes[i][1]), double.Parse(boxes[j][1]));
                double oy = Math.Min(double.Parse(boxes[i][4]), double.Parse(boxes[j][4])) - Math.Max(double.Parse(boxes[i][2]), double.Parse(boxes[j][2]));
                string verdict = (ox > 0 && oy > 0) ? "重叠 " + F(Math.Max(0, ox) * Math.Max(0, oy)) + " m2" : "不重叠";
                W("  " + boxes[i][0] + " vs " + boxes[j][0] + " : " + verdict);
            }

        Flush();
        return 0;
    }

    private static IModelDoc2 OpenOrActivate(ISldWorks app, string path)
    {
        try
        {
            IModelDoc2 open = app.GetOpenDocumentByName(path) as IModelDoc2;
            if (open != null)
            {
                if (!open.GetPathName().Equals(path, StringComparison.OrdinalIgnoreCase))
                {
                    // 同名不同路径，继续用 ActiveDoc 兜底
                }
                app.ActivateDoc3(open.GetTitle(), true, 0, 0);
                W("activated : " + open.GetTitle());
                return open;
            }
        }
        catch (Exception ex) { W("GetOpenDocumentByName fail: " + ex.Message); }

        try
        {
            int err = 0, warn = 0;
            IModelDoc2 d = app.OpenDoc6(path, 1, 1, "", ref err, ref warn) as IModelDoc2;
            W("opened : err=" + err + " warn=" + warn);
            return d;
        }
        catch (Exception ex) { W("OpenDoc6 fail: " + ex.Message); }
        return null;
    }

    private static void ProbeSheetScale(ISheet s)
    {
        foreach (string name in new[] { "Scale", "GetScale", "ScaleDecimal" })
        {
            MemberInfo[] ms = s.GetType().GetMember(name);
            foreach (MemberInfo mi in ms)
            {
                try
                {
                    if (mi is PropertyInfo p) W("sheet." + name + " = " + p.GetValue(s, null));
                    else if (mi is MethodInfo m && m.GetParameters().Length == 0) W("sheet." + name + "() = " + m.Invoke(s, null));
                }
                catch { }
            }
        }
    }

    private static void DumpProps(object o, string tag)
    {
        if (o == null) { W(tag + " : null"); return; }
        Type t = o.GetType();
        foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            object v;
            try { v = p.GetValue(o, null); } catch { continue; }
            string s;
            if (v == null) s = "(null)";
            else if (v is double d) s = F(d);
            else if (v is Array a) s = "[" + a.Length + " items]";
            else if (v is System.Collections.IEnumerable en && !(v is string))
            {
                int n = 0; foreach (object _ in en) n++;
                s = "[" + n + " items]";
            }
            else s = v.ToString();
            if (s.Length > 200) s = s.Substring(0, 200) + "…";
            W(tag + "." + p.Name + " : " + s);
        }
    }

    private static object Get(object o, string prop)
    {
        if (o == null) return null;
        PropertyInfo p = o.GetType().GetProperty(prop);
        if (p == null) return null;
        try { return p.GetValue(o, null); } catch { return null; }
    }

    private static object TryInvoke(object o, string name)
    {
        if (o == null) return null;
        try { return o.GetType().InvokeMember(name, System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.InvokeMethod | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance, null, o, null); }
        catch { }
        try { return Type.GetTypeFromProgID("__none__") == null ? (object)null : null; } catch { }
        return null;
    }

    private static string DumpArray(object o)
    {
        if (o == null) return "(null)";
        if (o is Array a)
        {
            var parts = new List<string>();
            for (int i = 0; i < a.Length; i++)
                parts.Add(Convert.ToDouble(a.GetValue(i)).ToString("0.000000", CultureInfo.InvariantCulture));
            return "[" + a.Length + "] " + string.Join(", ", parts.ToArray());
        }
        return o.ToString();
    }

    private static string SafeStr(Func<object> f)
    {
        try { object v = f(); return v == null ? "(null)" : v.ToString(); }
        catch (Exception ex) { W("(调用失败: " + ex.Message + ")"); return "(err)"; }
    }

    private static double Num(Func<double> f)
    {
        try { return f(); } catch { return 0; }
    }

    private static object Safe(Func<object> f)
    {
        try { return f(); } catch (Exception ex) { W("(调用失败: " + ex.Message + ")"); return null; }
    }

    private static object Marshal_GetActiveObject(Guid clsid)
    {
        return System.Runtime.InteropServices.Marshal.GetActiveObject(clsid.ToString("B"));
    }

    private static void Flush()
    {
        try
        {
            string dir = @"D:\SWAddin\_ci_build";
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "harness-log.txt"), Log.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}