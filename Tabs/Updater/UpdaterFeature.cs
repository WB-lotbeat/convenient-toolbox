using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.Updater
{
    /// <summary>
    /// 「插件更新」功能描述。和 ConfigOrganizerFeature 一样，只负责自我介绍：
    /// 叫什么、什么颜色、界面由谁创建。
    ///
    /// 真正的检查逻辑在 Core\UpdateChecker.cs，
    /// 下载/替换在 Core\UpdateInstaller.cs，
    /// 界面在 UpdaterPage.cs。
    /// </summary>
    public class UpdaterFeature : IToolboxFeature
    {
        public string Key
        {
            get { return "updater"; }
        }

        public string Title
        {
            get { return "插件更新"; }
        }

        public string Description
        {
            get { return "检查 GitHub 上的新版本并一键更新"; }
        }

        /// <summary>必须与 SwAddin 里的 public 方法同名</summary>
        public string CommandCallback
        {
            get { return "CmdUpdater"; }
        }

        public Color Accent
        {
            get { return Color.FromArgb(18, 183, 106); }
        }

        /// <summary>默认窗口大小。内容不多，不用占太大地方</summary>
        public Size PreferredSize
        {
            get { return new Size(940, 680); }
        }

        /// <summary>最小窗口大小</summary>
        public Size MinimumWindowSize
        {
            get { return new Size(820, 580); }
        }

        public Control CreatePage(IToolboxHost host)
        {
            return new UpdaterPage(host);
        }
    }
}
