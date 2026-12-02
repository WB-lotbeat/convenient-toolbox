using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 宿主环境：主窗口提供给各功能页面的公共资源。
    ///
    /// 为什么要这一层？
    /// 功能页面不应该自己去 new 一个 SolidWorks 连接，也不应该知道窗口是怎么创建的。
    /// 它只通过这个接口拿 ISldWorks、发起页面跳转，这样页面可以独立修改、独立替换。
    /// </summary>
    public interface IToolboxHost
    {
        /// <summary>SolidWorks 主程序对象（所有 API 调用的入口）</summary>
        ISldWorks SwApp { get; }

        /// <summary>切换到另一个功能页（例如"发现异常零件 → 跳回检查页修改"）</summary>
        void ShowFeature(string featureKey);
    }
}
