using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using ConvenientToolbox.UI.Controls;

namespace ConvenientToolbox.UI.Dialogs
{
    /// <summary>
    /// 「合法零件类型」弹窗：维护合法类型清单。
    ///
    /// 白名单决定三件事：
    ///   1. 哪些零件类型算"合法"（不在白名单里就是异常，生成配置前会被拦住）；
    ///   2. "写入零件类型"下拉框里能选什么；
    ///   3. 生成配置时会建哪些同名配置 —— 每行右侧有「生成配置」开关，
    ///      关掉的类型仍然合法、仍可写入，但不会为它单独建配置。
    ///      典型用法：「装配体」只作类型标识、不需要单独视图时关掉它。
    /// </summary>
    public class WhitelistForm : UiDialogForm
    {
        private readonly WhitelistStore _store;

        private readonly List<string> _items = new List<string>();
        private readonly Dictionary<string, bool> _flags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private ListBox _list;
        private TextBox _input;
        private Label _hint;

        /// <summary>右侧开关区域的宽度（点这个范围才会切换"生成配置"）</summary>
        private const int SwitchZoneW = 118;

        public WhitelistForm(WhitelistStore store)
        {
            _store = store;

            foreach (string t in store.Items)
            {
                _items.Add(t);
                _flags[t] = store.GeneratesConfig(t);
            }

            ClientSize = new Size(520, 604);
            BuildUi();
            RefreshList();
        }

        private void BuildUi()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Color.White;
            root.Padding = new Padding(24, 20, 24, 16);
            Controls.Add(root);

            // ---------- 顶部标题 ----------
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 74;
            header.BackColor = Color.White;

            Label title = new Label();
            title.Text = "合法零件类型";
            title.Font = Theme.H1;
            title.ForeColor = Theme.Text;
            title.AutoSize = false;
            title.Location = new Point(0, 0);
            title.Size = new Size(430, 30);
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "这里维护哪些类型算合法。右侧开关控制「是否生成同名配置」。";
            sub.Font = Theme.Small;
            sub.ForeColor = Theme.TextSecondary;
            sub.AutoSize = false;
            sub.Location = new Point(1, 34);
            sub.Size = new Size(460, 22);
            header.Controls.Add(sub);

            Label sub2 = new Label();
            sub2.Text = "例：把「装配体」关掉，就不会额外生成一个叫「装配体」的配置。";
            sub2.Font = Theme.Small;
            sub2.ForeColor = Theme.TextSecondary;
            sub2.AutoSize = false;
            sub2.Location = new Point(1, 54);
            sub2.Size = new Size(460, 22);
            header.Controls.Add(sub2);

            // ---------- 中间列表 ----------
            _list = new ListBox();
            _list.Dock = DockStyle.Fill;
            _list.Font = new Font("微软雅黑", 10F);
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.IntegralHeight = false;
            _list.BackColor = Color.White;
            _list.DrawMode = DrawMode.OwnerDrawFixed;
            _list.ItemHeight = 30;
            _list.Cursor = Cursors.Hand;

            _list.DrawItem += delegate (object s, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;

                bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

                using (SolidBrush bg = new SolidBrush(selected ? Theme.PrimarySoft : Color.White))
                {
                    e.Graphics.FillRectangle(bg, e.Bounds);
                }

                string name = _list.Items[e.Index] == null ? "" : _list.Items[e.Index].ToString();
                bool gen = IsGenerate(name);

                // 左侧：类型名
                TextRenderer.DrawText(e.Graphics, name, _list.Font,
                    new Rectangle(e.Bounds.X + 12, e.Bounds.Y, e.Bounds.Width - SwitchZoneW - 20, e.Bounds.Height),
                    selected ? Theme.Primary : Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                // 右侧：自绘开关（一个小方框 + 文字）
                DrawSwitch(e.Graphics, e.Bounds, gen);
            };

            // 点右侧开关区域 = 切换，不影响左侧选中逻辑
            _list.MouseDown += delegate (object s, MouseEventArgs e)
            {
                int idx = _list.IndexFromPoint(e.Location);
                if (idx < 0 || idx >= _list.Items.Count) return;

                if (e.X < _list.ClientSize.Width - SwitchZoneW) return;

                string name = _list.Items[idx].ToString();
                _flags[name] = !IsGenerate(name);

                _list.Invalidate();
                UpdateHint();
            };

            // ---------- 新增/删除行 ----------
            Panel addRow = new Panel();
            addRow.Dock = DockStyle.Bottom;
            addRow.Height = 44;
            addRow.BackColor = Color.White;

            TableLayoutPanel addLayout = new TableLayoutPanel();
            addLayout.Dock = DockStyle.Fill;
            addLayout.BackColor = Color.White;
            addLayout.ColumnCount = 3;
            addLayout.RowCount = 1;
            addLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            addLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            addLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));

            _input = new TextBox();
            _input.Dock = DockStyle.Fill;
            _input.Font = Theme.Body;
            _input.BorderStyle = BorderStyle.FixedSingle;
            _input.Margin = new Padding(0, 10, 0, 0);
            _input.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) AddItem();
            };

            UiButton btnAdd = new UiButton();
            btnAdd.Text = "添加";
            btnAdd.Style = UiButtonStyle.Secondary;
            btnAdd.Dock = DockStyle.Fill;
            btnAdd.Margin = new Padding(8, 6, 0, 6);

            UiButton btnDel = new UiButton();
            btnDel.Text = "删除";
            btnDel.Style = UiButtonStyle.Ghost;
            btnDel.Dock = DockStyle.Fill;
            btnDel.Margin = new Padding(4, 6, 0, 6);

            btnAdd.Click += delegate { AddItem(); };
            btnDel.Click += delegate { RemoveItem(); };

            addLayout.Controls.Add(_input, 0, 0);
            addLayout.Controls.Add(btnAdd, 1, 0);
            addLayout.Controls.Add(btnDel, 2, 0);
            addRow.Controls.Add(addLayout);

            // ---------- 底部按钮 ----------
            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 56;
            footer.BackColor = Color.White;

            FlowLayoutPanel footFlow = new FlowLayoutPanel();
            footFlow.Dock = DockStyle.Fill;
            footFlow.BackColor = Color.White;
            footFlow.FlowDirection = FlowDirection.RightToLeft;
            footFlow.WrapContents = false;

            UiButton btnSave = new UiButton();
            btnSave.Text = "保存";
            btnSave.Style = UiButtonStyle.Primary;
            btnSave.Size = new Size(96, 36);
            btnSave.Margin = new Padding(8, 10, 0, 0);
            btnSave.Click += delegate { SaveAndClose(); };

            UiButton btnCancel = new UiButton();
            btnCancel.Text = "取消";
            btnCancel.Style = UiButtonStyle.Secondary;
            btnCancel.Size = new Size(96, 36);
            btnCancel.Margin = new Padding(8, 10, 0, 0);
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            UiButton btnReset = new UiButton();
            btnReset.Text = "恢复默认";
            btnReset.Style = UiButtonStyle.Ghost;
            btnReset.Size = new Size(96, 36);
            btnReset.Margin = new Padding(0, 10, 0, 0);
            btnReset.Click += delegate { ResetItems(); };

            footFlow.Controls.Add(btnSave);
            footFlow.Controls.Add(btnCancel);
            footFlow.Controls.Add(btnReset);
            footer.Controls.Add(footFlow);

            // ---------- 提示文字 ----------
            _hint = new Label();
            _hint.Text = "";
            _hint.Dock = DockStyle.Bottom;
            _hint.Height = 24;
            _hint.Font = Theme.Small;
            _hint.ForeColor = Theme.TextSecondary;

            // ★ 添加顺序：先 Fill，再 Bottom，最后 Top
            root.Controls.Add(_list);
            root.Controls.Add(_hint);
            root.Controls.Add(addRow);
            root.Controls.Add(footer);
            root.Controls.Add(header);
        }

        /// <summary>画右侧那个"生成配置"开关</summary>
        private void DrawSwitch(Graphics g, Rectangle bounds, bool on)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int boxSize = 16;
            int bx = bounds.Right - SwitchZoneW + 4;
            int by = bounds.Y + (bounds.Height - boxSize) / 2;

            Rectangle box = new Rectangle(bx, by, boxSize, boxSize);

            using (GraphicsPath path = RoundedRect(box, 4))
            {
                if (on)
                {
                    using (SolidBrush b = new SolidBrush(Theme.Primary)) g.FillPath(b, path);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(Color.White)) g.FillPath(b, path);
                    using (Pen p = new Pen(Color.FromArgb(190, 199, 212), 1.2f)) g.DrawPath(p, path);
                }
            }

            if (on)
            {
                using (Pen p = new Pen(Color.White, 1.8f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLines(p, new Point[]
                    {
                        new Point(bx + 4, by + 8),
                        new Point(bx + 7, by + 11),
                        new Point(bx + 12, by + 5)
                    });
                }
            }

            TextRenderer.DrawText(g, on ? "生成配置" : "不生成", Theme.Small,
                new Rectangle(bx + 22, bounds.Y, SwitchZoneW - 26, bounds.Height),
                on ? Theme.Text : Color.FromArgb(150, 160, 176),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();

            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }

        private bool IsGenerate(string name)
        {
            bool v;
            if (_flags.TryGetValue(name, out v)) return v;
            return true;
        }

        private void RefreshList()
        {
            _list.Items.Clear();
            foreach (string t in _items) _list.Items.Add(t);
            UpdateHint();
        }

        private void UpdateHint()
        {
            int total = _items.Count;
            int gen = 0;
            foreach (string t in _items)
            {
                if (IsGenerate(t)) gen++;
            }

            _hint.ForeColor = Theme.TextSecondary;
            _hint.Text = "共 " + total + " 种类型，其中 " + gen + " 种会生成配置（加上「默认」共 " + (gen + 1) + " 个配置）。";
        }

        private void AddItem()
        {
            string t = (_input.Text ?? "").Trim();

            if (t.Length == 0)
            {
                _hint.ForeColor = Theme.Danger;
                _hint.Text = "请输入类型名称，例如：标准件。";
                return;
            }

            if (_items.Contains(t))
            {
                _hint.ForeColor = Theme.Warning;
                _hint.Text = "「" + t + "」已经在清单里了。";
                return;
            }

            _items.Add(t);
            _flags[t] = true;
            _input.Text = "";

            _hint.ForeColor = Theme.TextSecondary;
            RefreshList();
        }

        private void RemoveItem()
        {
            if (_list.SelectedIndex < 0)
            {
                _hint.ForeColor = Theme.Warning;
                _hint.Text = "请先在清单中点选要删除的类型。";
                return;
            }

            string name = _list.Items[_list.SelectedIndex].ToString();
            _items.Remove(name);
            _flags.Remove(name);

            RefreshList();
        }

        private void ResetItems()
        {
            _items.Clear();
            _flags.Clear();

            foreach (string t in PartTypeCatalog.DefaultWhitelist())
            {
                _items.Add(t);
                _flags[t] = true;
            }

            _hint.ForeColor = Theme.TextSecondary;
            RefreshList();
        }

        private void SaveAndClose()
        {
            if (_items.Count == 0)
            {
                _hint.ForeColor = Theme.Danger;
                _hint.Text = "合法类型不能为空，至少保留一项。";
                return;
            }

            int gen = 0;
            foreach (string t in _items)
            {
                if (IsGenerate(t)) gen++;
            }

            if (gen == 0)
            {
                _hint.ForeColor = Theme.Danger;
                _hint.Text = "至少要有一项勾选「生成配置」，否则只会剩下默认配置。";
                return;
            }

            _store.ReplaceAll(_items, _flags);

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
