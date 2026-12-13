using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class ProjectDialog : Form
    {
        private readonly Button save;
        private static int S(int value) { return Theme.S(value); }

        public ProjectDialog(string caption, int width, int height)
        {
            Text = caption;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(width), S(height));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            BackColor = Theme.CardSurface;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            appIcon = NativeChrome.CreateAppIcon();
            Icon = appIcon;
            HandleCreated += delegate { NativeChrome.Apply(this, Theme.IsDark); };
            var cancel = ButtonAt("取消", width - 172, height - 51);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            save = ButtonAt("保存", width - 91, height - 51);
            save.BackColor = Theme.AccentFill;
            AcceptButton = save;
        }

        public void SetSave(Func<bool> action)
        {
            save.Click += delegate { if (action()) DialogResult = DialogResult.OK; };
        }

        public Button AddLeftButton(string text, EventHandler action)
        {
            var button = MakeButton(text);
            button.SetBounds(S(18), ClientSize.Height - S(51), S(104), S(32));
            button.Click += action;
            Controls.Add(button);
            return button;
        }

        private Button ButtonAt(string text, int x, int y)
        {
            var button = MakeButton(text);
            button.SetBounds(S(x), S(y), S(72), S(32));
            Controls.Add(button);
            return button;
        }

        internal static Button MakeButton(string text)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            StyleButton(button);
            return button;
        }

        internal static void StyleButton(Button button)
        {
            button.Font = Theme.FontBody;
            button.ForeColor = Theme.TextPrimary;
            button.BackColor = Theme.Raised;
            button.FlatAppearance.BorderColor = Theme.HairlineStrong;
            button.FlatAppearance.MouseOverBackColor = Theme.RaisedHover;
        }

        public void Place(Control control, int y)
        {
            control.SetBounds(S(18), S(y), ClientSize.Width - S(36), S(29));
            control.ForeColor = Theme.TextPrimary;
            control.BackColor = control is CheckBox ? Theme.CardSurface : Theme.Field;
            Controls.Add(control);
        }

        public void AddLabel(string text, int y)
        {
            var label = new Label { Text = text, UseMnemonic = false, AutoEllipsis = true, ForeColor = Theme.TextSecondary };
            label.SetBounds(S(18), S(y), ClientSize.Width - S(36), S(24));
            Controls.Add(label);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Screen scr = Screen.FromControl(this);
            if (scr != null)
            {
                Rectangle wa = scr.WorkingArea;
                int nx = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
                int ny = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, Top));
                if (nx != Left || ny != Top) Location = new Point(nx, ny);
            }
            NativeChrome.Apply(this);
            foreach (Control control in Controls)
                if (control is TextBox || control is ComboBox) { control.Select(); break; }
        }

        private Icon appIcon;

        protected override void Dispose(bool disposing)
        {
            if (disposing && appIcon != null)
            {
                Icon = null;
            }
            base.Dispose(disposing);
            if (disposing && appIcon != null)
            {
                appIcon.Dispose();
                appIcon = null;
            }
        }
    }

    internal sealed class ProjectSummaryView : UserControl
    {
        private readonly ProjectRules rules;
        private readonly DataGridView grid = new DataGridView();
        private readonly FlowLayoutPanel actions = new FlowLayoutPanel();
        private readonly Button add = ProjectDialog.MakeButton("新建项目");
        private readonly Button edit = ProjectDialog.MakeButton("编辑项目");
        private readonly Button remove = ProjectDialog.MakeButton("删除");
        private IDictionary<string, TimeSpan> lastTotals = new Dictionary<string, TimeSpan>();
        private TimeSpan lastUnassigned;

        public ProjectSummaryView(ProjectRules rules)
        {
            this.rules = rules;
            AccessibleName = "项目用时";
            AutoScaleMode = AutoScaleMode.None;
            grid.Dock = DockStyle.Fill;
            grid.AccessibleName = "项目用时汇总";
            grid.RowHeadersVisible = grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = false;
            grid.MultiSelect = false;
            grid.ReadOnly = true;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            foreach (string title in new[] { "项目", "活跃时长", "用时占比", "专注评分" })
            {
                var column = new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable };
                column.FillWeight = title == "项目" ? 160 : 100;
                grid.Columns.Add(column);
            }
            grid.SelectionChanged += delegate { edit.Enabled = remove.Enabled = SelectedProject != null; };
            grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0 && SelectedProject != null) rules.EditName(this, SelectedProject); };

            actions.Dock = DockStyle.Top;
            actions.WrapContents = false;
            foreach (Button button in new[] { add, edit, remove })
            {
                button.AutoSize = true;
                actions.Controls.Add(button);
            }
            add.Click += delegate { rules.EditName(this, null); };
            edit.Click += delegate { if (SelectedProject != null) rules.EditName(this, SelectedProject); };
            remove.Click += delegate { if (SelectedProject != null) rules.Delete(this, SelectedProject); };
            Controls.Add(grid);
            Controls.Add(actions);
            ApplyTheme();
            Populate();
            rules.Changed += OnRulesChanged;
            Theme.ThemeChanged += OnThemeChanged;
        }

        private string SelectedProject { get { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as string; } }

        public void SetTotals(IDictionary<string, TimeSpan> totals, TimeSpan unassigned)
        {
            lastTotals = totals ?? new Dictionary<string, TimeSpan>();
            lastUnassigned = unassigned;
            UpdateTimes();
        }

        private void OnRulesChanged(object sender, EventArgs e) { Populate(); }
        private void OnThemeChanged(object sender, EventArgs e) { ApplyTheme(); }

        private void Populate()
        {
            string selected = SelectedProject;
            grid.Rows.Clear();
            foreach (string project in rules.Projects)
            {
                int row = grid.Rows.Add(project);
                grid.Rows[row].Tag = project;
                grid.Rows[row].Cells[0].Style.ForeColor = rules.ColorFor(project);
                int? rating = rules.RatingFor(project);
                grid.Rows[row].Cells[3].Value = rating.HasValue ? rating.Value.ToString() : "未评分";
                if (selected == project) grid.CurrentCell = grid.Rows[row].Cells[0];
            }
            grid.Rows.Add("未归类", null, null, "—");
            edit.Enabled = remove.Enabled = SelectedProject != null;
            UpdateTimes();
        }

        private void UpdateTimes()
        {
            double totalSeconds = lastUnassigned.TotalSeconds + lastTotals.Values.Sum(t => t.TotalSeconds);
            foreach (DataGridViewRow row in grid.Rows)
            {
                string project = row.Tag as string;
                TimeSpan active = lastUnassigned;
                if (project != null) lastTotals.TryGetValue(project, out active);
                row.Cells[1].Value = active.TotalHours >= 1 ? ((int)active.TotalHours) + " 小时 " + active.Minutes + " 分"
                    : active.TotalMinutes >= 1 ? ((int)active.TotalMinutes) + " 分钟" : ((int)active.TotalSeconds) + " 秒";
                row.Cells[2].Value = totalSeconds > 0 ? (active.TotalSeconds / totalSeconds).ToString("P0") : "—";
            }
        }

        private void ApplyTheme()
        {
            Padding = new Padding(Theme.S(12));
            BackColor = actions.BackColor = grid.BackgroundColor = Theme.CardSurface;
            foreach (Button button in actions.Controls)
            {
                ProjectDialog.StyleButton(button);
                button.Margin = new Padding(0, 0, Theme.S(8), 0);
                button.MinimumSize = new Size(Theme.S(64), Theme.S(30));
            }
            actions.Height = Theme.S(46);
            grid.GridColor = Theme.Hairline;
            grid.Font = Theme.FontBody;
            grid.ColumnHeadersHeight = Theme.S(36);
            grid.RowTemplate.Height = Theme.S(38);
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Theme.CardSurface, ForeColor = Theme.TextMuted, Font = Theme.FontSmall,
                Padding = new Padding(Theme.S(8), 0, 0, 0)
            };
            grid.DefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Theme.CardSurface, ForeColor = Theme.TextPrimary, SelectionBackColor = Theme.SelectedRow,
                SelectionForeColor = Theme.TextPrimary, Padding = new Padding(Theme.S(8), 0, 0, 0)
            };
            foreach (DataGridViewRow row in grid.Rows) row.Height = grid.RowTemplate.Height;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                rules.Changed -= OnRulesChanged;
                Theme.ThemeChanged -= OnThemeChanged;
            }
            base.Dispose(disposing);
        }
    }
}
