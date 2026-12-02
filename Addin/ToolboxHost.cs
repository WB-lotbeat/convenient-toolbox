using SolidWorks.Interop.sldworks;
using ConvenientToolbox.UI;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 宿主实现：把主窗口和 SolidWorks 对象打包，交给各功能页面使用。
    ///
    /// 【为什么绕这一层】SolidWorks 的 COM 对象不能到处乱传，
    /// 统一从这里取、统一在这里管生命周期，出问题好排查。
    /// </summary>
    public class ToolboxHost : IToolboxHost
    {
        private readonly ISldWorks _swApp;
        private ShellForm _shell;

        public ToolboxHost(ISldWorks swApp)
        {
            _swApp = swApp;
        }

        public ISldWorks SwApp
        {
            get { return _swApp; }
        }

        /// <summary>窗口创建后把自己登记进来（由 ShellForm 构造函数调用）</summary>
        public void Attach(ShellForm shell)
        {
            _shell = shell;
        }

        public void ShowFeature(string featureKey)
        {
            if (_shell == null || _shell.IsDisposed) return;
            _shell.ShowFeature(featureKey);
            _shell.Activate();
        }
    }
}
