using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>「自动出图」功能入口。当前提供只读扫描，以及不保存的临时主视图预览。</summary>
    public class AutoDrawingFeature : IToolboxFeature
    {
        public string Key
        {
            get { return "auto-drawing"; }
        }

        public string Title
        {
            get { return "自动出图"; }
        }

        public string Description
        {
            get { return "扫描零件特征和参数，并生成不保存的临时主视图"; }
        }

        public string CommandCallback
        {
            get { return "CmdAutoDrawing"; }
        }

        public Color Accent
        {
            get { return Color.FromArgb(231, 143, 31); }
        }

        public Size PreferredSize
        {
            get { return new Size(1080, 780); }
        }

        public Size MinimumWindowSize
        {
            get { return new Size(860, 600); }
        }

        public Control CreatePage(IToolboxHost host)
        {
            return new AutoDrawingPage(host);
        }
    }
}
