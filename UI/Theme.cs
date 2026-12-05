using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace ConvenientToolbox.UI
{
    /// <summary>
    /// 全局视觉规范（配色 / 字体 / 圆角绘制工具）。
    ///
    /// 【小白说明】把所有颜色和字体集中在一个文件里，好处是：
    ///   · 想换主题色，只改这里一处，全窗口跟着变；
    ///   · 各控件不用自己写 Color.FromArgb(...)，避免颜色东一块西一块。
    /// 这里不引用 SolidWorks 的任何类型，纯 UI 代码，可以放心用 System.Drawing。
    /// </summary>
    public static class Theme
    {
        // ---------------- 品牌色 ----------------
        // 【为什么从蓝改成警示黄】工业设备操作面板的标准配色：黄块 + 深字。
        // 黄底上的文字必须用 OnPrimary（近黑），黄底白字的对比度只有 1.7:1，根本看不清。
        // 纯黄只代表「可操作 / 品牌」；需要用户处理的数字仍用 Warning（偏橙），
        // 两者色相拉开 15 度，同屏出现时不会混成一片黄。
        public static readonly Color Primary      = Color.FromArgb(245, 179, 1);    // 主色：按钮、选中态
        public static readonly Color PrimaryHover = Color.FromArgb(217, 154, 0);    // 主色悬停
        public static readonly Color PrimarySoft  = Color.FromArgb(255, 247, 214);  // 主色淡背景
        public static readonly Color PrimaryDeep  = Color.FromArgb(166, 116, 0);    // 深黄：浅底上当黄字用
        public static readonly Color OnPrimary    = Color.FromArgb(23, 26, 31);     // 黄底上的文字

        // ---------------- 表面色 ----------------
        public static readonly Color AppBg        = Color.FromArgb(244, 246, 250);  // 窗口底色
        public static readonly Color Card         = Color.White;                    // 卡片
        public static readonly Color Border       = Color.FromArgb(226, 232, 240);  // 卡片描边
        public static readonly Color Divider      = Color.FromArgb(238, 242, 247);  // 表格分隔线
        public static readonly Color TableHead    = Color.FromArgb(249, 251, 254);  // 表头底色
        public static readonly Color RowAlt       = Color.FromArgb(252, 253, 255);  // 隔行底色
        public static readonly Color HoverSoft    = Color.FromArgb(243, 247, 253);  // 次要按钮悬停

        // ---------------- 侧边栏（深色）----------------
        public static readonly Color SidebarBg        = Color.FromArgb(23, 29, 43);
        public static readonly Color SidebarHover     = Color.FromArgb(33, 42, 60);
        public static readonly Color SidebarActive    = Color.FromArgb(43, 58, 85);
        public static readonly Color SidebarText      = Color.FromArgb(156, 168, 189);
        public static readonly Color SidebarTextOn    = Color.White;
        public static readonly Color SidebarDivider   = Color.FromArgb(38, 47, 66);

        // ---------------- 窗口顶栏（浅色一体化）----------------
        // 原来是深色渐变 + 颗粒，和内容区像两块拼起来的东西。
        // 现在顶栏和内容同属浅色系，只靠一条 1px 分隔线划开，窗口读起来是一整块。
        public static readonly Color HeaderBg         = Color.FromArgb(250, 251, 253);
        public static readonly Color HeaderHover      = Color.FromArgb(234, 238, 244);
        public static readonly Color HeaderDivider    = Color.FromArgb(226, 232, 240);
        public static readonly Color HeaderText       = Color.FromArgb(27, 35, 51);
        public static readonly Color HeaderSub        = Color.FromArgb(107, 118, 136);

        // 窗口外轮廓：浅色顶栏之后，窗口和 SolidWorks 的浅灰界面几乎同色，
        // 必须有一条稍深的线把窗口边界"框"出来，否则像浮在桌面上的一块白纸。
        public static readonly Color WindowBorder     = Color.FromArgb(209, 217, 228);

        // 旧深色顶栏的渐变，保留给还没迁过来的地方用（当前已无引用）
        public static readonly Color ChromeTop        = Color.FromArgb(31, 39, 56);
        public static readonly Color ChromeBottom     = Color.FromArgb(23, 29, 43);

        // ---------------- 文字 ----------------
        public static readonly Color Text          = Color.FromArgb(27, 35, 51);
        public static readonly Color TextSecondary = Color.FromArgb(107, 118, 136);
        public static readonly Color TextMuted     = Color.FromArgb(152, 162, 179);

        // ---------------- 语义色 ----------------
        public static readonly Color Success = Color.FromArgb(18, 183, 106);
        public static readonly Color SuccessSoft = Color.FromArgb(232, 249, 241);
        public static readonly Color Warning = Color.FromArgb(247, 144, 9);
        public static readonly Color WarningSoft = Color.FromArgb(255, 247, 235);
        public static readonly Color Danger  = Color.FromArgb(240, 68, 56);
        public static readonly Color DangerSoft = Color.FromArgb(254, 236, 234);
        public static readonly Color Info    = Color.FromArgb(14, 165, 233);

        // ---------------- 字体 ----------------
        // 统一使用「微软雅黑」，中文界面最接近现代 App 的字形。
        public static readonly Font H1         = new Font("微软雅黑", 15F, FontStyle.Bold);
        public static readonly Font H2         = new Font("微软雅黑", 11F, FontStyle.Bold);

        // 弹窗标题：比页面 H1 小一号。
        // 【为什么要单独一档】以前弹窗标题有的用 H1(15)、有的用 H2(11)，
        // 同一个程序里"标题"两种大小，看起来像两个团队做的。
        public static readonly Font DialogTitle = new Font("微软雅黑", 13F, FontStyle.Bold);

        // 小节标签（"这次会做什么"这类分组标题）：比正文小、比说明重，靠字重拉层级而不是靠放大
        public static readonly Font Caption     = new Font("微软雅黑", 8.25F, FontStyle.Bold);
        public static readonly Font Body       = new Font("微软雅黑", 9F);
        public static readonly Font BodyBold   = new Font("微软雅黑", 9F, FontStyle.Bold);
        public static readonly Font Small      = new Font("微软雅黑", 8.25F);
        public static readonly Font Number     = new Font("微软雅黑", 17F, FontStyle.Bold);
        public static readonly Font Button9    = new Font("微软雅黑", 9F, FontStyle.Bold);

        #region 绘制工具

        /// <summary>
        /// 生成"圆角矩形"路径。
        /// GDI+ 没有现成的圆角矩形，只能用四段圆弧拼出来，这是所有自绘控件的基础。
        /// </summary>
        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();

            if (radius <= 0 || r.Width <= 0 || r.Height <= 0)
            {
                path.AddRectangle(r);
                return path;
            }

            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;

            path.AddArc(r.X, r.Y, d, d, 180, 90);                       // 左上
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);                // 右上
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);         // 右下
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);                // 左下
            path.CloseFigure();
            return path;
        }

        /// <summary>填充一个圆角矩形</summary>
        public static void FillRounded(Graphics g, Color color, Rectangle r, int radius)
        {
            using (GraphicsPath path = RoundedRect(r, radius))
            using (SolidBrush b = new SolidBrush(color))
            {
                g.FillPath(b, path);
            }
        }

        /// <summary>画一个圆角矩形的描边</summary>
        public static void DrawRounded(Graphics g, Color color, Rectangle r, int radius)
        {
            using (GraphicsPath path = RoundedRect(r, radius))
            using (Pen p = new Pen(color))
            {
                g.DrawPath(p, path);
            }
        }

        /// <summary>调暗（factor 0~1，越小越黑）</summary>
        public static Color Shade(Color c, float factor)
        {
            int r = (int)(c.R * factor);
            int g = (int)(c.G * factor);
            int b = (int)(c.B * factor);
            return Color.FromArgb(c.A, Clamp(r), Clamp(g), Clamp(b));
        }

        /// <summary>
        /// 在两个颜色之间做线性插值（t=0 得 a，t=1 得 b）。
        ///
        /// 【用途】动画过程中颜色不能"跳变"，比如按钮从白底渐变到蓝底，
        /// 就要靠这个函数按进度 t 一帧一帧算出中间色。
        /// 【小白理解】把两种颜色当成两个点，在连线上按比例取一个中间点。
        /// </summary>
        public static Color Lerp(Color a, Color b, double t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;

            int r = (int)Math.Round(a.R + (b.R - a.R) * t);
            int g = (int)Math.Round(a.G + (b.G - a.G) * t);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * t);
            int al = (int)Math.Round(a.A + (b.A - a.A) * t);
            return Color.FromArgb(Clamp(al), Clamp(r), Clamp(g), Clamp(bl));
        }

        /// <summary>改透明度，返回同色不同透明度</summary>
        public static Color Alpha(Color c, int a)
        {
            return Color.FromArgb(Clamp(a), c.R, c.G, c.B);
        }

        /// <summary>调亮（往白色方向混合）</summary>
        public static Color Tint(Color c, float ratio)
        {
            int r = (int)(c.R + (255 - c.R) * ratio);
            int g = (int)(c.G + (255 - c.G) * ratio);
            int b = (int)(c.B + (255 - c.B) * ratio);
            return Color.FromArgb(c.A, Clamp(r), Clamp(g), Clamp(b));
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        #endregion
    }
}
