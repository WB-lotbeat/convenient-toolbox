using System.Drawing;
using System.Windows.Forms;
using ConvenientToolbox.Addin;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 「文件整理」功能描述。
    ///
    /// 和其他两个功能一样，这个类只负责"自我介绍"：叫什么、按钮什么颜色、窗口多大、界面由谁创建。
    /// 真正的界面在 FileOrganizerPage 里，规则算法在同目录的：
    ///   · FileOrgScanner  —— 扫描 + 跑检查项
    ///   · FileOrgPlanner  —— 算目标路径、找共享件和冲突（纯计算）
    ///   · DrawingsResolver—— 按同名匹配工程图和物料明细表
    /// 三者分开的好处：改界面不会碰到算法，改规则也不会碰到界面。
    /// </summary>
    public class FileOrganizerFeature : IToolboxFeature
    {
        public string Key
        {
            get { return "file-organizer"; }
        }

        /// <summary>工具栏按钮和窗口标题上显示的文字</summary>
        public string Title
        {
            get { return "文件整理"; }
        }

        public string Description
        {
            get { return "按装配层级和零件类型把文件整理到标准目录"; }
        }

        /// <summary>必须与 SwAddin 里的 public 方法同名</summary>
        public string CommandCallback
        {
            get { return "CmdFileOrganizer"; }
        }

        /// <summary>
        /// 主题色：暖橙。
        /// 【为什么选它】配置整理是蓝、插件更新是绿，第三个功能必须一眼区别开 ——
        /// 三个窗口同时开着时，标题栏那一点颜色就是唯一的分辨依据。
        /// 橙色还顺带暗示"这个功能会动文件"，比再来一个冷色调更合适。
        /// </summary>
        public Color Accent
        {
            get { return Color.FromArgb(230, 126, 34); }
        }

        /// <summary>默认窗口大小。这一页有 7 段内容 + 一张宽表格，给足空间</summary>
        public Size PreferredSize
        {
            get { return new Size(1240, 880); }
        }

        /// <summary>最小窗口大小。再窄的话「目标相对路径」列就只剩几个字了</summary>
        public Size MinimumWindowSize
        {
            get { return new Size(1000, 700); }
        }

        public Control CreatePage(IToolboxHost host)
        {
            return new FileOrganizerPage(host);
        }
    }
}
