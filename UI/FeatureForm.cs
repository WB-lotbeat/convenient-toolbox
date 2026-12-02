using System;
using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.UI
{
    /// <summary>
    /// 单功能窗口 = 窗口骨架（ShellBase）+ 一个功能页。
    ///
    /// 【为什么这么拆】
    ///   以前所有功能挤在一个窗口里，靠左侧导航切换，导航栏白占 212px；
    ///   现在每个功能开自己的窗口，窗口大小也能各自定（表格宽的给宽窗口，
    ///   内容少的给窄窗口），互不影响，关掉一个不会影响另一个。
    ///
    /// 【怎么加新功能】不用改这个文件。新功能只要实现 IToolboxFeature，
    ///   在 FeatureRegistry 里加一行、在 SwAddin 里加一个 CmdXxx() 就行。
    /// </summary>
    public class FeatureForm : ShellBase
    {
        public FeatureForm(IToolboxHost host, IToolboxFeature feature)
        {
            if (feature == null) throw new ArgumentNullException("feature");

            // ① 标题栏：功能名 + 它自己的强调色
            SetFeatureInfo(feature.Title, feature.Accent);

            // ② 窗口尺寸：由功能自己声明，不同功能可以完全不一样
            Size prefer = feature.PreferredSize;
            Size min = feature.MinimumWindowSize;

            if (prefer.Width > 0 && prefer.Height > 0)
            {
                ClientSize = prefer;
            }
            if (min.Width > 0 && min.Height > 0)
            {
                MinimumSize = min;
            }

            // ③ 内容：功能页整块铺满
            Control page = null;
            try
            {
                page = feature.CreatePage(host);
            }
            catch (Exception ex)
            {
                // 页面崩了不能让用户看到"窗口是空的、还查不出原因"
                AddinLog.Write("创建功能页「" + feature.Title + "」失败：" + ex);

                page = BuildErrorPage(feature.Title, ex);
            }

            if (page == null)
            {
                page = BuildErrorPage(feature.Title, null);
            }

            SetContent(page);
        }

        /// <summary>
        /// 兜底错误页：功能页创建失败时显示这个，而不是一个空白窗口。
        /// 具体异常已经写进日志文件，这里只给用户看得懂的提示。
        /// </summary>
        private static Control BuildErrorPage(string featureTitle, Exception ex)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Theme.AppBg;

            Label title = new Label();
            title.Text = "「" + featureTitle + "」界面加载失败";
            title.Font = Theme.H2;
            title.ForeColor = Theme.Text;
            title.AutoSize = true;
            title.Location = new Point(32, 32);

            Label msg = new Label();
            msg.Text = ex == null
                ? "没有拿到界面对象，请把日志发给开发者。"
                : ex.GetType().Name + "：" + ex.Message + "\n\n详细信息已写入日志文件，可在「插件更新」页里找到路径。";
            msg.Font = Theme.Body;
            msg.ForeColor = Theme.TextSecondary;
            msg.AutoSize = false;
            msg.Location = new Point(34, 68);
            msg.Size = new Size(640, 120);

            p.Controls.Add(title);
            p.Controls.Add(msg);
            return p;
        }
    }
}
