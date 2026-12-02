using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 「配置整理」功能描述。
    ///
    /// 这个类只负责"自我介绍"：叫什么、图标什么颜色、界面由谁创建。
    /// 真正的界面在 ConfigOrganizerPage 里，业务算法在同目录的 PartScanner / PropertyWriter 里。
    /// 三者分开的好处：以后改界面不会碰到算法，改算法也不会碰到界面。
    /// </summary>
    public class ConfigOrganizerFeature : IToolboxFeature
    {
        public string Key
        {
            get { return "config-organizer"; }
        }

        /// <summary>工具栏按钮和左侧导航显示的文字</summary>
        public string Title
        {
            get { return "配置整理"; }
        }

        public string Description
        {
            get { return "按零件类型检查、写入属性并生成装配体配置"; }
        }

        /// <summary>必须与 SwAddin 里的 public 方法同名</summary>
        public string CommandCallback
        {
            get { return "CmdConfigOrganizer"; }
        }

        public Color Accent
        {
            get { return Color.FromArgb(47, 111, 237); }
        }

        public Control CreatePage(IToolboxHost host)
        {
            return new ConfigOrganizerPage(host);
        }
    }
}
