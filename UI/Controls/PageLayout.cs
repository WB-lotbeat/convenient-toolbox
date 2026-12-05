using System;
using System.Drawing;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 页面布局公约 —— 三个任务窗格页（文件整理 / 配置整理 / 插件更新）共用。
    ///
    /// 【和 DialogLayout 的区别】弹窗是"独立窗口"，四周可以给 24/18 的宽松内边距；
    /// 页面塞在 SolidWorks 右侧的窄窗格里，只能用 22/14，并且要尽量把高度留给列表。
    /// 两套令牌分开写，但同一个名字在不同层用同一个值 —— 不要在一个文件里同时用两套。
    ///
    /// 【这次到底改了什么】
    /// 改之前三页各自的卡片内边距是 18/10、16/8、14/8、18/14、18/12 五种，
    /// 卡片间距是 10、8、12、4 四种。差别都只有 2~8px，单看一页完全说不出哪里不对，
    /// 但三页来回切就能感觉到"每页的左边线都不一样"——
    /// 那张截图里"文件名 / 整理基准目录 / 整理计划"三条左边缘就差 4px，正是这个原因。
    /// </summary>
    public static class PageLayout
    {
        // ---------------- 页面 ----------------

        /// <summary>页面左右安全边距</summary>
        public const int PadX = 22;

        /// <summary>页面顶部内边距</summary>
        public const int PadY = 14;

        /// <summary>页面底部内边距（比顶部小，因为下面是状态栏，本身有留白）</summary>
        public const int PadBottom = 10;

        // ---------------- 卡片 ----------------

        /// <summary>卡片之间 / 卡片与操作区的间距</summary>
        public const int CardGap = 12;

        /// <summary>卡片左右内边距。**所有卡片都用这一个值**，左边缘才会对齐</summary>
        public const int CardPadX = 18;

        /// <summary>卡片上下内边距</summary>
        public const int CardPadY = 12;

        // ---------------- 控件 ----------------

        /// <summary>页内主按钮高度</summary>
        public const int BtnH = 36;

        /// <summary>底部状态栏高度（三页统一 40；原来 34 和 40 各一版）</summary>
        public const int BarH = 40;

        /// <summary>状态栏里的次要按钮高度</summary>
        public const int BarBtnH = 30;

        /// <summary>状态栏左侧进度条区域宽度</summary>
        public const int BarLeftW = 176;

        /// <summary>
        /// 把卡片的内边距 / 下间距统一。
        /// last = 这一块是最后一块（下面没有卡片了），下间距给 0，由页面底部内边距收尾。
        /// </summary>
        public static T Card<T>(T card, bool last) where T : Control
        {
            card.Padding = new Padding(CardPadX, CardPadY, CardPadX, CardPadY);
            card.Margin = new Padding(0, 0, 0, last ? 0 : CardGap);
            return card;
        }

        /// <summary>
        /// 底部状态栏：左边进度条 / 中间一句话 / 右边收尾按钮，全部垂直居中。
        ///
        /// 【为什么要重写】原来三页各写一套 Panel + Dock.Left/Right，
        /// 进度条写死 Location(0,13)、按钮写死 Location(0,2)：
        /// 一个 8 高的条和 30 高的按钮，中心线差了 11px，看着就是"错开一行"。
        /// 这里三列都交给表格居中，以后改高度不用再手算 Y。
        /// </summary>
        public static Panel StatusBar(Label status, Control left, params Control[] right)
        {
            Panel host = new Panel();
            host.Dock = DockStyle.Fill;
            host.BackColor = Theme.AppBg;

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Theme.AppBg;
            t.ColumnCount = 3;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, left == null ? 0 : BarLeftW));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, RightWidth(right)));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // ---- 左：进度条 ----
            if (left != null)
            {
                TableLayoutPanel lh = new TableLayoutPanel();
                lh.Dock = DockStyle.Fill;
                lh.BackColor = Theme.AppBg;
                lh.ColumnCount = 1;
                lh.RowCount = 1;
                lh.Margin = new Padding(0);
                lh.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                lh.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                left.Dock = DockStyle.None;
                left.Anchor = AnchorStyles.Left;     // 不写 Top/Bottom = 垂直居中
                left.Margin = new Padding(0);

                lh.Controls.Add(left, 0, 0);
                t.Controls.Add(lh, 0, 0);
            }

            // ---- 中：状态文字 ----
            if (status != null)
            {
                status.Dock = DockStyle.Fill;
                status.TextAlign = ContentAlignment.MiddleLeft;
                status.AutoEllipsis = true;
                status.Margin = new Padding(left == null ? 0 : 10, 0, 10, 0);
                t.Controls.Add(status, 1, 0);
            }

            // ---- 右：按钮 ----
            if (right != null && right.Length > 0)
            {
                TableLayoutPanel rh = new TableLayoutPanel();
                rh.Dock = DockStyle.Fill;
                rh.BackColor = Theme.AppBg;
                rh.ColumnCount = 1 + right.Length;
                rh.RowCount = 1;
                rh.Margin = new Padding(0);
                rh.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                rh.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                for (int i = 0; i < right.Length; i++)
                {
                    Control b = right[i];
                    if (b == null) continue;

                    int w = b.Width > 0 ? b.Width : 96;
                    rh.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, w + 12));

                    b.Anchor = AnchorStyles.Right;    // 右对齐 + 垂直居中
                    b.Height = BarBtnH;
                    b.Margin = new Padding(12, 0, 0, 0);

                    rh.Controls.Add(b, i + 1, 0);
                }

                t.Controls.Add(rh, 2, 0);
            }

            host.Controls.Add(t);
            return host;
        }

        private static int RightWidth(Control[] right)
        {
            if (right == null || right.Length == 0) return 0;

            int w = 0;
            foreach (Control c in right)
            {
                if (c == null) continue;
                w += (c.Width > 0 ? c.Width : 96) + 12;
            }
            return w;
        }

        /// <summary>一块"空气"行：页内两组内容之间的间距，别再用 Margin 凑</summary>
        public static Panel Spacer(int height)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Theme.AppBg;
            p.Margin = new Padding(0);
            p.Height = height;
            return p;
        }
    }
}
