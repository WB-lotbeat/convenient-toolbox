using SolidWorks.Interop.sldworks;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 读取"当前激活的是什么文档"。
    ///
    /// 单独拆出来的原因：这既是给用户看的信息（顶部文档卡），
    /// 也是"插件和 SolidWorks 到底通没通"的最快自检——
    /// 如果这里显示不出来，后面所有 API 都不用试了。
    /// </summary>
    public static class SwDocService
    {
        public static bool Describe(IToolboxHost host,
                                    out string title, out string path, out string kind, out bool isAssembly)
        {
            title = "（未打开文档）";
            path = "";
            kind = "无文档";
            isAssembly = false;

            ISldWorks app = host == null ? null : host.SwApp;
            if (app == null)
            {
                title = "未连接到 SolidWorks";
                return false;
            }

            IModelDoc2 doc = null;
            try { doc = app.ActiveDoc as IModelDoc2; }
            catch { }

            if (doc == null)
            {
                title = "当前没有打开的文档";
                return false;
            }

            try { title = doc.GetTitle(); }
            catch { title = "（读取文件名失败）"; }

            try { path = doc.GetPathName(); }
            catch { path = ""; }

            // COM 接口的 is 判断会走 QueryInterface，比拿 GetType() 的整型枚举更直观
            isAssembly = doc is IAssemblyDoc;

            if (isAssembly) kind = "装配体";
            else if (doc is IPartDoc) kind = "零件";
            else if (doc is IDrawingDoc) kind = "工程图";
            else kind = "其它";

            return true;
        }
    }
}
