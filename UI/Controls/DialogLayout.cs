using System;
using System.Drawing;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 弹窗布局公约 —— 所有弹窗共用同一套边距、行高、标题栏和按钮栏。
    ///
    /// 【为什么要有这个文件】
    /// 改之前七个弹窗各写一套：左内边距有的 22、有的 24；标题有的 15 号、有的 11 号；
    /// 按钮有的 36 高、有的 40 高，个别地方还写了 Point(Pad + 1, ...) 这种 1px 补偿。
    /// 单看一个窗口没问题，连着开三个弹窗就会觉得"每个都不太一样"——
    /// 工业软件的专业感，靠的就是这种"完全一致"，而不是某个窗口特别花哨。
    ///
    /// 【这里只放"骨架"，不放业务】
    /// 所有方法都只返回容器/标签，不碰任何业务对象，也不持有窗体引用
    /// （唯一的例外是右上角的 ×，它必须知道该关哪个窗口）。
    ///
    /// 【尺寸为什么是这些数】
    /// 全部是 4 的倍数：8（同组间距）、16（跨组间距）、18/24（内边距）、36（按钮高度）。
    /// 4px 栅格是桌面软件最省事的公约 —— 任何两个数相加都还能落在半像素之外，
    /// 不会出现"这一行比上一行高 1px"的错位。
    /// </summary>
    public static class DialogLayout
    {
        // ---------------- 间距 ----------------

        /// <summary>左右安全边距</summary>
        public const int PadX = 24;

        /// <summary>上下安全边距</summary>
        public const int PadY = 18;

        /// <summary>同一组内相邻控件（标签与输入框之间）</summary>
        public const int Gap = 8;

        /// <summary>不同组之间（标题与正文、正文与按钮栏）</summary>
        public const int GapLg = 16;

        /// <summary>单行正文行高</summary>
        public const int RowH = 22;

        /// <summary>标题行高</summary>
        public const int TitleH = 28;

        /// <summary>弹窗按钮统一高度。全程序只有这一个值，别再写 30/34/40</summary>
        public const int BtnH = 36;

        /// <summary>按钮栏高度（= 按钮高度，上下留白由 root 的内边距和上一行的 Margin 提供）</summary>
        public const int FooterH = BtnH;

        /// <summary>次要按钮基准宽度</summary>
        public const int BtnW = 96;

        /// <summary>右上角关闭叉的格子宽度</summary>
        public const int CloseW = 32;

        // ---------------- 量算 ----------------

        /// <summary>
        /// 按钮宽度按文字算。
        /// 【为什么不能写死】"我已保存，开始更新"这种 8 字按钮，写死 104 会被切掉一半，
        /// 而这句恰好是整个更新流程里最重要的一句承诺。
        /// </summary>
        public static int ButtonWidth(string text, int min)
        {
            if (string.IsNullOrEmpty(text)) return min;

            int w = TextRenderer.MeasureText(text, Theme.Button9).Width + 30;
            return w < min ? min : w;
        }

        /// <summary>
        /// 标题栏高度：标题行 + 说明行数 × 17。
        /// 说明行数要按最长那句的实际折行数给（宁可多给一行，也不要让第二行被裁掉）。
        /// </summary>
        public static int HeaderH(int subLines)
        {
            if (subLines <= 0) return TitleH;
            return TitleH + subLines * 17 + 4;
        }

        /// <summary>
        /// 把算出来的高度压进屏幕。
        ///
        /// 【为什么必须有这一步】弹窗高度是按内容算的：文档多、说明长，高度就往上长。
        /// 1080p 笔记本开 150% 缩放，可用高度只有 720 左右，
        /// 一个 760 高的弹窗会把底部按钮推到屏幕外面 —— 用户就只能去任务管理器结束 SolidWorks。
        /// 这里统一压到工作区的 86%，多出来的内容由中间的表格/文本框自己滚动。
        /// </summary>
        public static int Fit(int height)
        {
            int max = 0;

            try
            {
                Screen sc = Screen.PrimaryScreen;
                if (sc != null) max = (int)(sc.WorkingArea.Height * 0.86);
            }
            catch { }

            if (max > 0 && height > max) return max;
            return height;
        }

        // ---------------- 骨架 ----------------

        /// <summary>
        /// 铺好弹窗的根容器：单列、圆角内缩后的可用区、统一内边距。
        /// 返回的 TableLayoutPanel 由调用方按行填内容（RowStyles 自己加）。
        /// </summary>
        public static TableLayoutPanel Root(Form form, int width, int height)
        {
            form.ClientSize = new Size(width, Fit(height));

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Color.White;
            root.ColumnCount = 1;
            root.Padding = new Padding(PadX, PadY, PadX, PadY);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            form.Controls.Add(root);

            return root;
        }

        /// <summary>追加一行固定高度（按调用顺序从上到下）</summary>
        public static void Add(TableLayoutPanel root, Control c, int height)
        {
            int row = root.RowStyles.Count;
            root.RowCount = row + 1;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            root.Controls.Add(c, 0, row);
        }

        /// <summary>追加一行"吃掉剩余空间"的行（表格 / 说明正文放这里，缩窗时先缩它）</summary>
        public static void AddFill(TableLayoutPanel root, Control c)
        {
            int row = root.RowStyles.Count;
            root.RowCount = row + 1;
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(c, 0, row);
        }

        /// <summary>一段空气：用来在两组之间撑出节奏，别再用 Margin 凑（Margin 是在格子里挤，不是行间距）</summary>
        public static Panel Spacer(int height)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Color.White;
            p.Margin = new Padding(0);
            p.Height = height;
            return p;
        }

        /// <summary>
        /// 标题栏：左边标题（可带说明），右边一个 ×。
        ///
        /// 【× 不是装饰】这些弹窗是无边框的，没有系统标题栏，也就没有右上角那个关闭按钮。
        /// 只留 Esc 当出口是"看不见的出口"：用户不知道能按，就以为窗口卡住了
        /// （这件事真发生过 —— 按钮被挤出窗口，用户只能结束进程）。
        /// </summary>
        public static TableLayoutPanel Header(string title, string sub, Form closeTo)
        {
            Label a, b;
            return Header(title, sub, closeTo, out a, out b);
        }

        /// <summary>
        /// 同上，额外把标题 / 说明这两个 Label 交出去 ——
        /// 有些窗体的标题和汇总是"活的"（补完类型后要就地改文字），得留着引用。
        /// </summary>
        public static TableLayoutPanel Header(string title, string sub, Form closeTo,
                                              out Label titleLabel, out Label subLabel)
        {
            titleLabel = null;
            subLabel = null;

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.ColumnCount = 2;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CloseW));

            TableLayoutPanel text = new TableLayoutPanel();
            text.Dock = DockStyle.Fill;
            text.BackColor = Color.White;
            text.ColumnCount = 1;
            text.RowCount = string.IsNullOrEmpty(sub) ? 1 : 2;
            text.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            text.RowStyles.Add(new RowStyle(SizeType.Absolute, TitleH));

            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = Theme.DialogTitle;
            lbl.ForeColor = Theme.Text;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Margin = new Padding(0);
            text.Controls.Add(lbl, 0, 0);
            titleLabel = lbl;

            if (!string.IsNullOrEmpty(sub))
            {
                Label s = new Label();
                s.Text = sub;
                s.Font = Theme.Small;
                s.ForeColor = Theme.TextSecondary;
                s.Dock = DockStyle.Fill;
                s.TextAlign = ContentAlignment.TopLeft;
                s.Margin = new Padding(0);
                text.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                text.Controls.Add(s, 0, 1);
                subLabel = s;
            }

            t.Controls.Add(text, 0, 0);

            if (closeTo != null)
            {
                Panel host = new Panel();
                host.Dock = DockStyle.Fill;
                host.BackColor = Color.White;

                UiButton btnX = new UiButton();
                btnX.Text = "×";
                btnX.Style = UiButtonStyle.Ghost;
                btnX.ShowShadow = false;
                btnX.Font = Theme.H2;
                btnX.TabStop = false;          // Tab 不该先跳到关闭叉上
                btnX.Dock = DockStyle.Top;
                btnX.Height = TitleH;
                btnX.Click += delegate { closeTo.Close(); };

                host.Controls.Add(btnX);
                t.Controls.Add(host, 1, 0);
            }

            return t;
        }

        /// <summary>
        /// 按钮栏：整体靠右，按钮之间 12px，所有按钮高度统一。
        /// 传进来的按钮只需设 Width，高度由这里强制对齐（避免 34/36/40 混着用）。
        /// </summary>
        public static TableLayoutPanel Footer(params Control[] buttons)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.RowCount = 1;
            t.ColumnCount = 1 + (buttons == null ? 0 : buttons.Length);
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            if (buttons == null || buttons.Length == 0) return t;

            int col = 1;

            for (int i = 0; i < buttons.Length; i++)
            {
                Control b = buttons[i];
                if (b == null) continue;

                int w = b.Width > 0 ? b.Width : BtnW;

                t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, w + (col == 1 ? 0 : 12)));

                b.Anchor = AnchorStyles.Right;              // 右对齐 + 垂直居中（固定尺寸不会被切字）
                b.Height = BtnH;
                b.Margin = new Padding(col == 1 ? 0 : 12, 0, 0, 0);

                t.Controls.Add(b, col, 0);
                col++;
            }

            return t;
        }

        // ---------------- 文字 ----------------

        /// <summary>正文（9pt，深色）</summary>
        public static Label Body(string text)
        {
            return MakeLabel(text, Theme.Body, Theme.Text, ContentAlignment.MiddleLeft);
        }

        /// <summary>次要说明（8.25pt，灰）—— 用来解释"这是什么"，不抢正文</summary>
        public static Label Sub(string text)
        {
            return MakeLabel(text, Theme.Small, Theme.TextSecondary, ContentAlignment.TopLeft);
        }

        /// <summary>小节标签（8.25pt 加粗，灰）—— 分组标题，靠字重而不是字号拉层级</summary>
        public static Label Caption(string text)
        {
            return MakeLabel(text, Theme.Caption, Theme.TextSecondary, ContentAlignment.BottomLeft);
        }

        /// <summary>字段名（9pt，浅灰）—— 和值成对出现时用，和值同一基线</summary>
        public static Label Field(string text)
        {
            return MakeLabel(text, Theme.Small, Theme.TextMuted, ContentAlignment.MiddleLeft);
        }

        private static Label MakeLabel(string text, Font font, Color color, ContentAlignment align)
        {
            Label lbl = new Label();
            lbl.Text = text == null ? "" : text;
            lbl.Font = font;
            lbl.ForeColor = color;
            lbl.AutoSize = false;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = align;
            lbl.Margin = new Padding(0);
            lbl.AutoEllipsis = true;
            return lbl;
        }
    }
}
