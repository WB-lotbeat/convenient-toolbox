using System.Drawing;
using System.Windows.Forms;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 一个功能 = 工具栏上一个按钮 + 一个独立窗口。
    ///
    /// 【怎么加新功能】（四步，框架代码不用动）
    ///   1. 新建类实现本接口，把界面写在 CreatePage 里返回；
    ///   2. 在 FeatureRegistry.CreateAll() 里加一行；
    ///   3. 在 SwAddin 里加一个 public void CmdXxx() 方法（工具栏回调按方法名找）；
    ///   4. 编译。工具栏会自动多出一个按钮，点它打开这个功能自己的窗口。
    /// </summary>
    public interface IToolboxFeature
    {
        /// <summary>唯一标识，用于打开窗口，建议用英文短横线格式，如 "config-organizer"</summary>
        string Key { get; }

        /// <summary>功能名，显示在工具栏按钮和窗口标题栏上，如"配置整理"</summary>
        string Title { get; }

        /// <summary>一句话说明，显示为工具栏提示</summary>
        string Description { get; }

        /// <summary>工具栏回调方法名（必须和 SwAddin 里的 public 方法同名）</summary>
        string CommandCallback { get; }

        /// <summary>该功能的主题色（窗口标题栏上的功能名用它上色）</summary>
        Color Accent { get; }

        /// <summary>
        /// 窗口的默认大小。每个功能自己定：内容多的给宽窗口，内容少的给窄窗口。
        /// 比如配置整理要放表格，用 1180×820；插件更新内容少，940×680 就够。
        /// </summary>
        Size PreferredSize { get; }

        /// <summary>窗口能被拖到的最小尺寸（比这个更小会挤坏布局）</summary>
        Size MinimumWindowSize { get; }

        /// <summary>创建界面。返回的控件会被 Dock 填满窗口内容区</summary>
        Control CreatePage(IToolboxHost host);
    }
}
