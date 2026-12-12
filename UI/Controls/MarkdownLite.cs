using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace ConvenientToolbox.UI.Controls
{
    /// <summary>
    /// 把 GitHub Release 正文（markdown）渲染进 RichTextBox。
    ///
    /// 【为什么不直接显示原文】之前用 TextBox 原样显示，用户看到的是
    /// 「## 本次更新」「**把「轻化」从检查项里去掉了。**」——一堆井号和星号，
    /// 完全不像一段人话。而这些标记在 GitHub 网页上是会被渲染掉的，用户自然以为程序坏了。
    ///
    /// 【为什么不用第三方 markdown 库】Release 正文里实际只会出现这几种标记：
    /// 标题、粗体、列表、分隔线、行内代码、链接。写一个百来行的解析器比引一个库省事，
    /// 也不会因为库的版本变化把插件搞崩。
    ///
    /// 【不做的事】图片、嵌套列表、HTML —— Release 说明里极少见，
    /// 遇到就按纯文本输出，至少不会丢内容。
    /// </summary>
    public static class MarkdownLite
    {
        /// <summary>渲染并替换掉控件里原有的内容</summary>
        public static void Render(RichTextBox box, string markdown)
        {
            if (box == null) return;

            box.SuspendLayout();

            try
            {
                box.Clear();

                if (string.IsNullOrEmpty(markdown)) return;

                string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                // “前面已经输出过内容” —— 用来控制标题前要不要空一行，免得开头多出空白
                bool wrote = false;

                bool inCodeFence = false;

                for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                {
                    string raw = lines[lineIndex];
                    string line = (raw == null ? "" : raw).TrimEnd();

                    // 代码块里的竖线不参与表格识别
                    if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        inCodeFence = !inCodeFence;
                    }

                    string[][] table;
                    int nextLine;
                    if (!inCodeFence &&
                        TryReadTable(lines, lineIndex, out table, out nextLine))
                    {
                        if (wrote) NewLine(box);
                        RenderTable(box, table);
                        wrote = true;
                        lineIndex = nextLine - 1;
                        continue;
                    }

                    // 分隔线 ---
                    if (IsRule(line))
                    {
                        if (wrote) NewLine(box);

                        AppendRun(box, new string('─', 30), Theme.Small, Theme.TextMuted);

                        NewLine(box);
                        wrote = true;
                        continue;
                    }

                    // 标题 #、##、###
                    string heading;
                    int level = HeadingLevel(line, out heading);

                    if (level > 0)
                    {
                        if (wrote) NewLine(box);

                        AppendRun(box,
                                  StripInline(heading),
                                  level <= 2 ? Theme.H2 : Theme.BodyBold,
                                  Theme.Text);

                        NewLine(box);
                        wrote = true;
                        continue;
                    }

                    // 列表 - / * / +
                    string text = line;
                    string trimmed = line.TrimStart();

                    if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("+ "))
                    {
                        text = "· " + trimmed.Substring(2);
                    }

                    AppendInline(box, text);
                    NewLine(box);
                    wrote = true;
                }
            }
            finally
            {
                box.ResumeLayout();

                // 只读控件不该把光标留在末尾
                try { box.Select(0, 0); } catch { }
            }
        }

        #region 表格

        /// <summary>
        /// 读取 GitHub 风格表格：表头行 + 分隔行 + 连续数据行。
        /// 只要列数和分隔行不匹配，就按普通正文处理，避免把普通竖线误认成表格。
        /// </summary>
        private static bool TryReadTable(string[] lines, int start,
                                         out string[][] table, out int nextLine)
        {
            table = null;
            nextLine = start;

            string[] header;
            if (!TrySplitTableRow(lines[start], out header) || header.Length < 2)
                return false;

            if (start + 1 >= lines.Length) return false;

            string[] separator;
            if (!TrySplitTableRow(lines[start + 1], out separator) ||
                separator.Length != header.Length)
                return false;

            for (int i = 0; i < separator.Length; i++)
            {
                if (!IsTableSeparator(separator[i])) return false;
            }

            List<string[]> rows = new List<string[]>();
            rows.Add(header);

            int iRow = start + 2;
            while (iRow < lines.Length && !string.IsNullOrWhiteSpace(lines[iRow]))
            {
                string[] cells;
                if (!TrySplitTableRow(lines[iRow], out cells) ||
                    cells.Length != header.Length)
                    break;

                rows.Add(cells);
                iRow++;
            }

            table = rows.ToArray();
            nextLine = iRow;
            return true;
        }

        /// <summary>按未转义的竖线拆一行；首尾竖线可有可无。</summary>
        private static bool TrySplitTableRow(string line, out string[] cells)
        {
            cells = null;
            if (string.IsNullOrEmpty(line)) return false;

            string t = line.Trim();
            if (t.IndexOf('|') < 0) return false;

            if (t.Length > 0 && t[0] == '|') t = t.Substring(1);
            if (t.Length > 0 && t[t.Length - 1] == '|' &&
                (t.Length < 2 || t[t.Length - 2] != '\\'))
            {
                t = t.Substring(0, t.Length - 1);
            }

            List<string> parts = new List<string>();
            StringBuilder cell = new StringBuilder();

            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];

                if (c == '\\' && i + 1 < t.Length && t[i + 1] == '|')
                {
                    cell.Append('|');
                    i++;
                    continue;
                }

                if (c == '|')
                {
                    parts.Add(TableText(cell.ToString()));
                    cell.Length = 0;
                    continue;
                }

                cell.Append(c);
            }

            parts.Add(TableText(cell.ToString()));
            cells = parts.ToArray();
            return cells.Length > 0;
        }

        /// <summary>分隔单元格：:---、---:、:---:，至少三个短横。</summary>
        private static bool IsTableSeparator(string cell)
        {
            string t = (cell == null ? "" : cell).Trim();
            if (t.Length < 3) return false;

            int start = t[0] == ':' ? 1 : 0;
            int end = t[t.Length - 1] == ':' ? t.Length - 1 : t.Length;
            if (end - start < 3) return false;

            for (int i = start; i < end; i++)
            {
                if (t[i] != '-') return false;
            }

            return true;
        }

        /// <summary>
        /// 用 RichTextBox 的制表位排成列。
        /// 表头加粗并使用淡底色，数据行保持原正文颜色；内容不做截断。
        /// </summary>
        private static void RenderTable(RichTextBox box, string[][] table)
        {
            if (table == null || table.Length == 0 || table[0].Length == 0) return;

            int columns = table[0].Length;
            int[] tabs = BuildTableTabs(table, columns);

            for (int row = 0; row < table.Length; row++)
            {
                bool header = row == 0;
                AppendTableLine(box,
                                table[row],
                                tabs,
                                header ? Theme.BodyBold : Theme.Body,
                                header ? Theme.Text : Theme.TextSecondary,
                                header ? Theme.PrimarySoft : Color.Empty);

                if (header)
                {
                    int start = box.TextLength;
                    box.AppendText(new string('─', 36));
                    box.Select(start, 36);
                    box.SelectionFont = Theme.Small;
                    box.SelectionColor = Theme.TextMuted;
                    box.Select(box.TextLength, 0);
                    NewLine(box);
                }
            }

            NewLine(box);
        }

        private static int[] BuildTableTabs(string[][] table, int columns)
        {
            if (columns <= 1) return new int[0];

            int[] tabs = new int[columns - 1];
            int position = 0;

            for (int col = 0; col < columns - 1; col++)
            {
                int widest = 0;
                foreach (string[] row in table)
                {
                    int width = TextRenderer.MeasureText(
                        row[col],
                        Theme.Body,
                        new Size(10000, 200),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

                    if (width > widest) widest = width;
                }

                // 给相邻列留出稳定间距；长列设上限，避免把整行推到窗口外。
                int columnWidth = Math.Max(56, Math.Min(420, widest + 24));
                position += columnWidth;
                tabs[col] = position;
            }

            return tabs;
        }

        private static void AppendTableLine(RichTextBox box, string[] cells, int[] tabs,
                                            Font font, Color color, Color backColor)
        {
            int start = box.TextLength;

            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0) box.AppendText("\t");
                box.AppendText(cells[i] == null ? "" : cells[i]);
            }

            int length = box.TextLength - start;
            box.Select(start, length);

            try
            {
                box.SelectionFont = font;
                box.SelectionColor = color;
                if (tabs != null && tabs.Length > 0) box.SelectionTabs = tabs;
                box.SelectionBackColor = backColor == Color.Empty ? Color.White : backColor;
            }
            catch
            {
                // 单个样式失败不影响文字内容
            }

            box.Select(box.TextLength, 0);
            NewLine(box);
        }

        private static string TableText(string text)
        {
            return StripInline(text == null ? "" : text)
                .Replace("**", "")
                .Trim();
        }

        #endregion

        #region 行内标记

        /// <summary>把一行里的 **粗体** 拆成多段不同样式，其余按正文字体输出</summary>
        private static void AppendInline(RichTextBox box, string text)
        {
            string t = StripInline(text);
            int i = 0;

            while (i < t.Length)
            {
                int start = t.IndexOf("**", i, StringComparison.Ordinal);

                // 没有粗体了 / 只有一个孤零零的 **，剩下的整段按正文输出
                if (start < 0)
                {
                    AppendRun(box, t.Substring(i), Theme.Body, Theme.TextSecondary);
                    return;
                }

                int end = t.IndexOf("**", start + 2, StringComparison.Ordinal);

                if (end < 0)
                {
                    AppendRun(box, t.Substring(i), Theme.Body, Theme.TextSecondary);
                    return;
                }

                if (start > i) AppendRun(box, t.Substring(i, start - i), Theme.Body, Theme.TextSecondary);

                AppendRun(box, t.Substring(start + 2, end - start - 2), Theme.BodyBold, Theme.Text);
                i = end + 2;
            }
        }

        /// <summary>
        /// 去掉行内的标记符号：`代码`、[文字](链接)、~~删除线~~。
        /// 保留 ** —— 它由 AppendInline 单独处理。
        /// </summary>
        private static string StripInline(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            StringBuilder sb = new StringBuilder(s.Length);

            for (int i = 0; i < s.Length; i++)
            {
                // [文字](链接) → 文字
                if (s[i] == '[')
                {
                    int close = s.IndexOf(']', i + 1);

                    if (close > 0 && close + 1 < s.Length && s[close + 1] == '(')
                    {
                        int end = s.IndexOf(')', close + 2);

                        if (end > close)
                        {
                            sb.Append(s.Substring(i + 1, close - i - 1));
                            i = end;
                            continue;
                        }
                    }
                }

                sb.Append(s[i]);
            }

            return sb.ToString().Replace("`", "").Replace("~~", "");
        }

        #endregion

        #region 基础输出

        /// <summary>追加一段文字并按字体/颜色着色（用 Select 而不是 SelectionFont：只读控件上更稳）</summary>
        private static void AppendRun(RichTextBox box, string text, Font font, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;

            int start = box.TextLength;
            box.AppendText(text);
            box.Select(start, text.Length);

            try
            {
                box.SelectionFont = font;
                box.SelectionColor = color;
            }
            catch
            {
                // 字体设置失败就退回默认样式，至少内容还在
            }

            box.Select(box.TextLength, 0);
        }

        private static void NewLine(RichTextBox box)
        {
            int start = box.TextLength;
            box.AppendText("\n");
            box.Select(start, 1);

            try
            {
                box.SelectionFont = Theme.Body;
                box.SelectionColor = Theme.TextSecondary;
            }
            catch { }

            box.Select(box.TextLength, 0);
        }

        #endregion

        #region 语法判断

        /// <summary>是不是 --- 分隔线（至少三个短横，且整行只有短横）</summary>
        private static bool IsRule(string line)
        {
            string t = line == null ? "" : line.Trim();
            if (t.Length < 3) return false;

            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] != '-') return false;
            }

            return true;
        }

        /// <summary># 开头且后面跟空格 → 返回 1~6；不是标题返回 0</summary>
        private static int HeadingLevel(string line, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(line)) return 0;

            int n = 0;
            while (n < line.Length && line[n] == '#') n++;

            if (n == 0 || n > 6) return 0;
            if (n >= line.Length || line[n] != ' ') return 0;

            text = line.Substring(n + 1).Trim();
            return n;
        }

        #endregion
    }
}
