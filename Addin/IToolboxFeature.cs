using System.Drawing;
using System.Windows.Forms;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 一个功能页 = 工具栏上的一个按钮 + 左侧导航的一行 + 一个 WinForm 页面。
    ///
    /// 【怎么加新功能】（四步，框架代码不用动）
    ///   1. 新建类实现本接口，把界面写在 CreatePage 里返回；
    ///   2. 在 FeatureRegistry.CreateAll() 里加一行；
    ///   3. 在 SwAddin 里加一个 public void CmdXxx() 方法（工具栏回调按方法名找）；
    ///   4. 编译。主窗口和导航栏会自动多出一行。
    /// </summary>
    public interface IToolboxFeature
    {
        /// <summary>唯一标识，用于页面跳转，建议用英文短横线格式，如 "config-organizer"</summary>
        string Key { get; }

        /// <summary>功能名，显示在工具栏按钮和左侧导航上，如"配置整理"</summary>
        string Title { get; }

        /// <summary>一句话说明，显示为工具栏提示和页面副标题</summary>
        string Description { get; }

        /// <summary>工具栏回调方法名（必须和 SwAddin 里的 public 方法同名）</summary>
        string CommandCallback { get; }

        /// <summary>该功能的主题色（导航图标、页面强调色）</summary>
        Color Accent { get; }

        /// <summary>创建界面。返回的控件会被 Dock 填满内容区</summary>
        Control CreatePage(IToolboxHost host);
    }
}
