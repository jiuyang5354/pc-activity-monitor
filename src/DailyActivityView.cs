using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class DailyActivityView : UserControl
    {
        private sealed class ActivityRow
        {
            public string App, Title, Project;
            public TimeSpan Duration;
        }

        private readonly ProjectRules rules;
        private readonly DailyActivityTracker tracker;
        private readonly ProjectSummaryView projects;
        private readonly ActivityHeatmapControl heatmap = new ActivityHeatmapControl();
        private readonly Label heading = new Label();
        private readonly Label summary = new Label();
        private readonly Label empty = new Label();
        private readonly SegmentedTabControl tabs = new SegmentedTabControl();
        private readonly KoraDateStepper datePicker = new KoraDateStepper(); // Kora creative v9
        private readonly ActionButtonControl exportCsv = new ActionButtonControl();
        private readonly DailyActivityChart timeline = new DailyActivityChart(false);
        private readonly DailyActivityChart hours = new DailyActivityChart(true);
        private readonly FlowLayoutPanel chips = new FlowLayoutPanel();
        private readonly ActionButtonControl assign = new ActionButtonControl();
        private readonly DataGridView grid = new DataGridView();
        private readonly ToolTip tip = new ToolTip();
        private List<ActivityRow> rows = new List<ActivityRow>();
        private DailyActivitySnapshot snapshot;
        private DailyActivitySnapshot todaySnapshot;
        private DateTime today = DateTime.Today;
        private List<DailyActivitySnapshot> pastWeek;
        private List<DailyActivitySnapshot> pastHeatmap;
        private Dictionary<string, TimeSpan> pastTotals;
        private bool changingDate;
        private Point dragStart;
        private ActivityRow dragRow;
        private ActivityRow activeDrag;

        public DailyActivityView(ProjectRules rules, DailyActivityTracker tracker)
        {
            this.rules = rules;
            this.tracker = tracker;
            projects = new ProjectSummaryView(rules);
            SuspendLayout();
            AccessibleName = "时间分布";
            AutoScaleMode = AutoScaleMode.None;
            heading.Text = "今日活动";
            heading.TextAlign = ContentAlignment.MiddleLeft;
            summary.AutoEllipsis = true;
            summary.TextAlign = ContentAlignment.MiddleLeft;
            empty.Text = "等待记录前台应用活动";
            empty.TextAlign = ContentAlignment.MiddleCenter;
            tabs.AccessibleName = "时间分布视图";
            tabs.SetItems(new SegmentedTabItem { Label = "活动", Value = "DAY" },
                new SegmentedTabItem { Label = "项目", Value = "PROJECTS" },
                new SegmentedTabItem { Label = "近7天", Value = "WEEK" },
                new SegmentedTabItem { Label = "热力图", Value = "HEATMAP" });
            tabs.SelectedIndexChanged += delegate
            {
                pastWeek = null;
                RefreshSelection(tabs.SelectedIndex == 3);
            };
            heatmap.DateSelected += delegate(object sender, DateTime dt)
            {
                DateTime clamped = dt > today ? today : (dt < datePicker.MinDate ? datePicker.MinDate : dt);
                changingDate = true;
                try { datePicker.Value = clamped; }
                finally { changingDate = false; }
                tabs.SelectedIndex = 0;
                RefreshSelection();
            };
            datePicker.AccessibleName = "选择活动日期";
            datePicker.MaxDate = datePicker.Value = today;
            datePicker.ValueChanged += delegate { if (!changingDate) RefreshSelection(); };
            exportCsv.Text = "导出 CSV";
            exportCsv.Icon = IconKind.Export;
            exportCsv.AccessibleName = "导出当前时段的活动明细 CSV";
            exportCsv.Click += delegate { ExportSelection(); };
            chips.WrapContents = false;
            chips.AutoScroll = true;
            chips.AccessibleName = "拖入活动或点击项目即可归类";
            assign.Text = "归入项目";
            assign.Icon = IconKind.FolderOpen;
            assign.AccessibleName = "将选中的活动归入项目";
            assign.Click += delegate { EditSelected(); };
            ConfigureGrid();
            // Kora creative v9: these controls sit on the canvas, not on a card
            exportCsv.CornerUsesParentBack = true;
            assign.CornerUsesParentBack = true;
            tabs.CornerUsesParentBack = true;
            Controls.AddRange(new Control[] { heading, summary, datePicker, tabs, exportCsv, timeline, chips, assign, grid, empty, hours, projects, heatmap });
            empty.BringToFront();
            rules.Changed += RulesChanged;
            Theme.ThemeChanged += ThemeChanged;
            ThemeChanged(this, EventArgs.Empty);
            UpdateSnapshot(null);
            ResumeLayout(true);
        }

        private void ConfigureGrid()
        {
            grid.AccessibleName = "应用活动明细，双击或按回车归入项目";
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.AllowUserToResizeColumns = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.EnableHeadersVisualStyles = false;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.VirtualMode = true;
            // Kora creative v9: dark scrollbars follow the theme
            grid.HandleCreated += delegate { ApplyGridScrollTheme(); };
            grid.VisibleChanged += delegate { ApplyGridScrollTheme(); };
            string[] headers = { "应用", "窗口标题", "活跃时长", "项目" };
            int[] weights = { 21, 44, 16, 19 };
            for (int i = 0; i < headers.Length; i++)
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = headers[i], FillWeight = weights[i],
                    SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.CellValueNeeded += delegate(object sender, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
                ActivityRow row = rows[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = row.App; break;
                    case 1: e.Value = string.IsNullOrEmpty(row.Title) ? "—" : row.Title; break;
                    case 2: e.Value = FormatDuration(row.Duration); break;
                    case 3: e.Value = row.Project ?? "未归类"; break;
                }
            };
            grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) EditSelected(); };
            grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count || (e.ColumnIndex != 0 && e.ColumnIndex != 3)) return;
                e.Paint(e.ClipBounds, e.PaintParts);
                ActivityRow row = rows[e.RowIndex];
                Color color = e.ColumnIndex == 0 ? DailyActivityChart.AppColor(row.App) : rules.ColorFor(row.Project);
                int size = Theme.S(9);
                // Kora creative v9: chamfered square swatch instead of a round dot
                var swatch = new RectangleF(e.CellBounds.Left + Theme.S(4), e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
                var oldMode = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (System.Drawing.Drawing2D.GraphicsPath sp = KoraChrome.Chamfer(swatch, Theme.Sf(1.5f)))
                using (Brush brush = new SolidBrush(color))
                    e.Graphics.FillPath(brush, sp);
                e.Graphics.SmoothingMode = oldMode;
                e.Handled = true;
            };
            grid.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.F2) { e.SuppressKeyPress = true; EditSelected(); }
            };
            grid.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                int index = grid.HitTest(e.X, e.Y).RowIndex;
                dragRow = e.Button == MouseButtons.Left && index >= 0 && index < rows.Count ? rows[index] : null;
                dragStart = e.Location;
            };
            grid.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || dragRow == null) return;
                Size size = SystemInformation.DragSize;
                if (new Rectangle(dragStart.X - size.Width / 2, dragStart.Y - size.Height / 2, size.Width, size.Height).Contains(e.Location)) return;
                activeDrag = dragRow;
                dragRow = null;
                try { grid.DoDragDrop(new DataObject("Kora.DailyActivityRow", "row"), DragDropEffects.Link); }
                finally { activeDrag = null; }
            };
        }

        private ActivityRow SelectedRow()
        {
            int index = grid.CurrentCell == null ? -1 : grid.CurrentCell.RowIndex;
            return index >= 0 && index < rows.Count ? rows[index] : null;
        }

        private void EditSelected()
        {
            ActivityRow row = SelectedRow();
            if (row != null) rules.EditAssignment(this, row.App, row.Title);
        }

        private void ShowTab()
        {
            bool day = tabs.SelectedIndex == 0;
            bool live = datePicker.Value.Date == today;
            bool week = tabs.SelectedIndex == 2;
            bool heat = tabs.SelectedIndex == 3;
            heading.Text = heat ? "专注热力图" : (week ? "近七天项目" : (live ? "今日" : "当日") + (day ? "活动" : "项目"));
            datePicker.Visible = !week && !heat;
            timeline.Visible = grid.Visible = chips.Visible = assign.Visible = hours.Visible = day;
            empty.Visible = day && rows.Count == 0;
            projects.Visible = !day && !heat;
            heatmap.Visible = heat;
        }

        private void RulesChanged(object sender, EventArgs e)
        {
            BuildChips();
            pastWeek = null;
            RefreshSelection();
        }

        private void BuildChips()
        {
            chips.SuspendLayout();
            while (chips.Controls.Count > 0) chips.Controls[0].Dispose();
            string[] names = rules.Projects;
            chips.Controls.Add(new Label { Text = names.Length == 0 ? "选择一条活动即可创建项目规则" : "拖至项目",
                Font = Theme.FontSmall, ForeColor = Theme.TextMuted, AutoSize = true, Margin = new Padding(0, Theme.S(4), Theme.S(6), 0) });
            foreach (string name in names)
            {
                string project = name;
                Button button = new Button { Text = project, UseMnemonic = false, AutoEllipsis = true, AllowDrop = true,
                    Font = Theme.FontSmall, FlatStyle = FlatStyle.Flat, Height = Theme.S(25),
                    Width = Math.Min(Theme.S(150), TextRenderer.MeasureText(project, Theme.FontSmall).Width + Theme.S(20)),
                    Margin = new Padding(0, 0, Theme.S(5), 0), ForeColor = Theme.TextPrimary, BackColor = Theme.Well,
                    AccessibleName = "归入项目 " + project };
                button.FlatAppearance.BorderColor = rules.ColorFor(project);
                tip.SetToolTip(button, "拖入活动或点击归入「" + project + "」");
                button.Click += delegate { ActivityRow row = SelectedRow(); if (row != null) rules.Assign(this, row.App, row.Title, project); };
                button.DragEnter += delegate(object sender, DragEventArgs e)
                { if (activeDrag != null && e.Data.GetDataPresent("Kora.DailyActivityRow", false)) e.Effect = DragDropEffects.Link; };
                button.DragDrop += delegate(object sender, DragEventArgs e)
                {
                    ActivityRow row = activeDrag;
                    if (row != null) rules.Assign(this, row.App, row.Title, project);
                };
                chips.Controls.Add(button);
            }
            chips.ResumeLayout();
        }

        internal static string FormatDuration(TimeSpan span)
        {
            if (span.TotalHours >= 1) return (int)span.TotalHours + " 小时 " + span.Minutes + " 分";
            if (span.TotalMinutes >= 1) return (int)span.TotalMinutes + " 分";
            return (int)span.TotalSeconds + " 秒";
        }

        public void UpdateSnapshot(DailyActivitySnapshot data)
        {
            DateTime currentDate = data == null ? DateTime.Today : data.Date.Date;
            bool following = datePicker.Value.Date == today;
            todaySnapshot = data;
            if (currentDate != today)
            {
                changingDate = true;
                try
                {
                    today = currentDate;
                    DateTime clamped = currentDate < datePicker.MinDate ? datePicker.MinDate : currentDate;
                    if (datePicker.Value > clamped) datePicker.Value = clamped;
                    datePicker.MaxDate = clamped;
                    if (following) datePicker.Value = clamped;
                    pastWeek = null;
                    pastHeatmap = null;
                }
                finally { changingDate = false; }
            }
            if (tabs.SelectedIndex == 2 || tabs.SelectedIndex == 3 || datePicker.Value.Date == today || snapshot == null) RefreshSelection(false);
        }

        private void RefreshSelection(bool playHeatmapEntrance = false)
        {
            ShowTab();
            if (tabs.SelectedIndex == 3)
            {
                if (pastHeatmap == null)
                    pastHeatmap = tracker.GetRange(today.AddDays(-48), today.AddDays(-1));
                var range = new List<DailyActivitySnapshot>(pastHeatmap.Count + 1);
                range.AddRange(pastHeatmap);
                range.Add(todaySnapshot ?? tracker.GetDay(today));
                heatmap.SetDays(range, playHeatmapEntrance);
                ActivityHeatmapStats hs = heatmap.Stats;
                summary.Text = today.AddDays(-48).ToString("yyyy-MM-dd") + " 至 " + today.ToString("yyyy-MM-dd")
                    + "  |  活跃 " + hs.ActiveDays + " 天  |  当前连续 " + hs.CurrentStreak + " 天";
                exportCsv.Enabled = false;
                return;
            }
            if (tabs.SelectedIndex == 2)
            {
                if (pastWeek == null)
                {
                    pastWeek = tracker.GetRange(today.AddDays(-6), today.AddDays(-1));
                    pastTotals = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
                    foreach (DailyActivitySnapshot day in pastWeek) AddProjectTimes(pastTotals, day);
                }
                var totals = new Dictionary<string, TimeSpan>(pastTotals, StringComparer.OrdinalIgnoreCase);
                AddProjectTimes(totals, todaySnapshot);
                DisplayProjectTotals(totals);
                TimeSpan total = TimeSpan.FromTicks(totals.Values.Sum(t => t.Ticks));
                summary.Text = today.AddDays(-6).ToString("yyyy-MM-dd") + " 至 " + today.ToString("yyyy-MM-dd") +
                    "  |  活跃 " + FormatDuration(total);
                string error = pastWeek.Concat(new[] { todaySnapshot }).Where(d => d != null)
                    .Select(d => d.StorageMessage).FirstOrDefault(m => !string.IsNullOrEmpty(m));
                if (error != null) summary.Text = error + "  |  " + summary.Text;
                exportCsv.Enabled = total > TimeSpan.Zero;
                return;
            }
            RenderDay(datePicker.Value.Date == today ? todaySnapshot : tracker.GetDay(datePicker.Value.Date));
        }

        private void AddProjectTimes(Dictionary<string, TimeSpan> totals, DailyActivitySnapshot day)
        {
            if (day == null) return;
            foreach (DailyActivitySession session in day.Sessions)
            {
                string project = rules.Resolve(session.App, session.Title) ?? "";
                TimeSpan elapsed;
                totals.TryGetValue(project, out elapsed);
                totals[project] = elapsed + (session.End - session.Start);
            }
        }

        private void DisplayProjectTotals(Dictionary<string, TimeSpan> totals)
        {
            TimeSpan unassigned;
            totals.TryGetValue("", out unassigned);
            var named = new Dictionary<string, TimeSpan>(totals, StringComparer.OrdinalIgnoreCase);
            named.Remove("");
            projects.SetTotals(named, unassigned);
        }

        private void RenderDay(DailyActivitySnapshot data)
        {
            ActivityRow selected = SelectedRow();
            snapshot = data;
            rows = data == null ? new List<ActivityRow>() : data.Sessions.GroupBy(s => new { s.App, s.Title })
                .Select(g => new ActivityRow { App = g.Key.App, Title = g.Key.Title, Project = rules.Resolve(g.Key.App, g.Key.Title),
                    Duration = TimeSpan.FromTicks(g.Sum(s => (s.End - s.Start).Ticks)) })
                .OrderByDescending(r => r.Duration).ThenBy(r => r.App).ThenBy(r => r.Title).ToList();
            if (grid.RowCount != rows.Count) grid.RowCount = rows.Count;
            if (selected != null && grid.CurrentCell != null)
            {
                int index = rows.FindIndex(r => r.App == selected.App && r.Title == selected.Title);
                if (index >= 0 && index != grid.CurrentCell.RowIndex) grid.CurrentCell = grid[grid.CurrentCell.ColumnIndex, index];
            }
            grid.Invalidate();
            assign.Enabled = rows.Count > 0;
            exportCsv.Enabled = rows.Count > 0;
            empty.Text = datePicker.Value.Date == today ? "等待记录前台应用活动" : "这一天没有活动记录";
            empty.Visible = tabs.SelectedIndex == 0 && rows.Count == 0;
            DateTime date = data == null ? DateTime.Today : data.Date;
            string first = data != null && data.FirstInput.HasValue ? data.FirstInput.Value.ToString("HH:mm") : "—";
            summary.Text = date.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN")) + "  |  活跃 " +
                FormatDuration(TimeSpan.FromSeconds(data == null ? 0 : data.ActiveSeconds)) + "  |  首次输入 " + first;
            if (data != null && !string.IsNullOrEmpty(data.StorageMessage))
                summary.Text = data.StorageMessage + "  |  " + summary.Text;
            Dictionary<string, TimeSpan> totals = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
            TimeSpan unassigned = TimeSpan.Zero;
            foreach (ActivityRow row in rows)
            {
                if (row.Project == null) { unassigned += row.Duration; continue; }
                TimeSpan total;
                totals.TryGetValue(row.Project, out total);
                totals[row.Project] = total + row.Duration;
            }
            projects.SetTotals(totals, unassigned);
            double ratedSeconds = 0, weightedSum = 0;
            foreach (KeyValuePair<string, TimeSpan> pair in totals)
            {
                int? rating = rules.RatingFor(pair.Key);
                if (!rating.HasValue) continue;
                ratedSeconds += pair.Value.TotalSeconds;
                weightedSum += pair.Value.TotalSeconds * rating.Value;
            }
            hours.FocusScore = ratedSeconds > 0 ? (int?)Math.Round(weightedSum / ratedSeconds) : null;
            timeline.UpdateSnapshot(data);
            hours.UpdateSnapshot(data);
        }

        private void ExportSelection()
        {
            bool week = tabs.SelectedIndex == 2;
            DateTime last = week ? today : datePicker.Value.Date;
            DateTime first = week ? last.AddDays(-6) : last;
            List<DailyActivitySnapshot> days = week && pastWeek != null ? new List<DailyActivitySnapshot>(pastWeek) : new List<DailyActivitySnapshot>();
            DailyActivitySnapshot lastSnapshot = week ? todaySnapshot : snapshot;
            if (lastSnapshot != null) days.Add(lastSnapshot);
            using (var dialog = new SaveFileDialog { Title = "导出活动明细", Filter = "CSV 文件 (*.csv)|*.csv",
                AddExtension = true, DefaultExt = "csv", FileName = "Kora-" + first.ToString("yyyy-MM-dd") +
                    (week ? "_" + last.ToString("yyyy-MM-dd") : "") + ".csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string temp = Path.Combine(Path.GetDirectoryName(dialog.FileName), "." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var writer = new StreamWriter(temp, false, new UTF8Encoding(true))) WriteCsv(writer, days, rules);
                    if (File.Exists(dialog.FileName)) File.Replace(temp, dialog.FileName, null, true);
                    else File.Move(temp, dialog.FileName);
                    exportCsv.TriggerSuccessMorph("已导出");
                }
                catch (IOException ex) { MessageBox.Show(this, ex.Message, "无法导出活动明细"); }
                catch (UnauthorizedAccessException ex) { MessageBox.Show(this, ex.Message, "无权写入活动明细"); }
                finally
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static void WriteCsv(TextWriter writer, IEnumerable<DailyActivitySnapshot> days, ProjectRules rules)
        {
            writer.WriteLine("日期,开始,结束,应用,窗口标题,项目,活跃秒数");
            foreach (DailyActivitySnapshot day in days)
            {
                foreach (DailyActivitySession session in day.Sessions)
                {
                    string project = rules.Resolve(session.App, session.Title) ?? "未归类";
                    writer.WriteLine(string.Join(",", day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        session.Start.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                        session.End.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                        QuoteCsv(session.App), QuoteCsv(session.Title), QuoteCsv(project),
                        (session.End - session.Start).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)));
                }
            }
        }

        private static string QuoteCsv(string field)
        {
            string value = field ?? "";
            // Window titles and project names can start with spreadsheet formula characters.
            string trimmed = value.TrimStart();
            if ((trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) ||
                (value.Length > 0 && "\t\r\n".IndexOf(value[0]) >= 0)) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        // Undocumented uxtheme ordinals (Win10 1809+): without them DarkMode_Explorer is ignored for scrollbars
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", EntryPoint = "#135")]
        private static extern int SetPreferredAppMode(int mode);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", EntryPoint = "#133")]
        private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        private static bool darkModeAllowed;

        private static void ThemeScrollWindow(IntPtr hwnd, bool dark)
        {
            try { AllowDarkModeForWindow(hwnd, dark); } catch (EntryPointNotFoundException) { }
            SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null);
            SendMessage(hwnd, 0x031A, IntPtr.Zero, IntPtr.Zero); // WM_THEMECHANGED
        }

        private void ApplyGridScrollTheme()
        {
            if (!grid.IsHandleCreated) return;
            try
            {
                bool dark = Theme.IsDark;
                if (!darkModeAllowed)
                {
                    darkModeAllowed = true;
                    try { SetPreferredAppMode(1); } catch (EntryPointNotFoundException) { } // AllowDark
                }
                ThemeScrollWindow(grid.Handle, dark);
                // DataGridView hosts its scrollbars as child ScrollBar controls
                foreach (Control child in grid.Controls)
                {
                    if (child is ScrollBar && child.IsHandleCreated)
                    {
                        ThemeScrollWindow(child.Handle, dark);
                        child.Invalidate();
                    }
                }
                grid.Invalidate();
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private void ThemeChanged(object sender, EventArgs e)
        {
            ApplyGridScrollTheme();
            BackColor = Theme.Canvas;
            empty.BackColor = grid.BackgroundColor = Theme.CardSurface;
            heading.Font = Theme.FontDisplay;
            heading.ForeColor = Theme.TextPrimary;
            summary.Font = empty.Font = Theme.FontSmall;
            datePicker.Font = Theme.FontBody;
            datePicker.Invalidate();
            summary.ForeColor = empty.ForeColor = Theme.TextSecondary;
            grid.GridColor = Theme.Hairline;
            grid.DefaultCellStyle.BackColor = Theme.CardSurface;
            grid.DefaultCellStyle.ForeColor = Theme.TextPrimary;
            grid.DefaultCellStyle.SelectionBackColor = Theme.SelectedRow;
            grid.DefaultCellStyle.SelectionForeColor = Theme.TextPrimary;
            grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Well;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextMuted;
            grid.ColumnHeadersDefaultCellStyle.Font = Theme.FontSmall;
            grid.DefaultCellStyle.Font = Theme.FontBody;
            grid.Columns[0].DefaultCellStyle.Padding = grid.Columns[3].DefaultCellStyle.Padding = new Padding(Theme.S(14), 0, 0, 0);
            grid.ColumnHeadersHeight = Theme.S(29);
            grid.RowTemplate.Height = Theme.S(31);
            for (int i = 0; i < grid.RowCount; i++) grid.Rows[i].Height = grid.RowTemplate.Height;
            BuildChips();
            PerformLayout();
            Invalidate(true);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (projects == null || !Controls.Contains(projects)) return;
            int pad = ClientSize.Width < Theme.S(560) ? Theme.S(12) : Theme.S(16);
            int rawW = Math.Max(1, ClientSize.Width - 2 * pad);
            int w = Math.Min(rawW, Theme.S(1760));
            int leftX = (ClientSize.Width - w) / 2;
            bool compactH = Height < Theme.S(540);
            bool tallH = Height > Theme.S(880);

            int gap = Theme.S(6);
            int exportWidth = Math.Min(w, exportCsv.PreferredWidth(90));
            int tabWidth = Math.Min(w, tabs.PreferredWidth());
            int dateWidth = Theme.S(150);
            int rowH = Theme.S(30);
            bool separateRow = w < dateWidth + tabWidth + exportWidth + Theme.S(134);
            exportCsv.SetBounds(leftX + w - exportWidth, pad, exportWidth, rowH);
            int controlsTop = separateRow ? exportCsv.Bottom + Theme.S(2) : pad;
            int tabsRight = separateRow ? leftX + w : exportCsv.Left - gap;
            tabs.SetBounds(tabsRight - tabWidth, controlsTop, tabWidth, rowH);
            datePicker.SetBounds(separateRow ? leftX : tabs.Left - gap - dateWidth,
                controlsTop + (rowH - datePicker.PreferredHeight) / 2, Math.Min(dateWidth, Math.Max(1,tabs.Left - leftX - gap)), datePicker.PreferredHeight);
            int headingRight = separateRow ? exportCsv.Left : ((tabs.SelectedIndex == 2 || tabs.SelectedIndex == 3) ? tabs.Left : datePicker.Left);
            heading.SetBounds(leftX, pad, Math.Max(1, headingRight - leftX - gap), Theme.S(32));
            summary.SetBounds(leftX, Math.Max(heading.Bottom, tabs.Bottom), w, Theme.S(23));
            int top = summary.Bottom + Theme.S(compactH ? 6 : 10);
            projects.SetBounds(leftX, top, w, Math.Max(1, Height - top - pad));
            heatmap.SetBounds(leftX, top, w, Math.Max(1, Height - top - pad));

            int timelineH = Theme.S(compactH ? 72 : 85);
            timeline.SetBounds(leftX, top, w, timelineH);
            int actionWidth = Math.Min(w / 2, assign.PreferredWidth(92));
            assign.SetBounds(leftX + w - actionWidth, timeline.Bottom + Theme.S(6), actionWidth, Theme.S(29));
            chips.SetBounds(leftX, assign.Top + Theme.S(2), Math.Max(1, w - actionWidth - Theme.S(10)), Theme.S(27) + SystemInformation.HorizontalScrollBarHeight);
            int gridTop = chips.Bottom + Theme.S(2);
            int availBelow = Math.Max(0, Height - pad - gridTop);
            int minChartH = Theme.S(compactH ? 66 : (tallH ? 120 : 76));
            int maxChartH = Theme.S(compactH ? 96 : (tallH ? 176 : 120));
            int chartHeight = Math.Min(maxChartH, Math.Max(minChartH, availBelow / 3));
            if (availBelow > Theme.S(140) && availBelow - chartHeight < Theme.S(96))
            {
                chartHeight = Math.Max(Theme.S(60), availBelow - Theme.S(96));
            }
            hours.SetBounds(leftX, Math.Max(gridTop, Height - pad - chartHeight), w, Math.Max(1, chartHeight));
            // Kora creative v9: snap grid height to whole rows so no half row peeks under the chart
            int gridH = Math.Max(1, hours.Top - Theme.S(8) - gridTop);
            int gridRowH = Math.Max(1, grid.RowTemplate.Height);
            int bodyH = gridH - grid.ColumnHeadersHeight - Theme.S(2);
            if (bodyH > gridRowH) gridH = grid.ColumnHeadersHeight + (bodyH / gridRowH) * gridRowH + Theme.S(2);
            grid.SetBounds(leftX, gridTop, w, gridH);
            empty.SetBounds(leftX, gridTop + grid.ColumnHeadersHeight, w, Math.Max(1, grid.Height - grid.ColumnHeadersHeight));
        }

        // Kora creative v9: chamfered date stepper replaces the white system DateTimePicker
        private sealed class KoraDateStepper : Control
        {
            private DateTime _value = DateTime.Today;
            private DateTime _min = new DateTime(1753, 1, 1);
            private DateTime _max = new DateTime(9998, 12, 31);
            private int _hover = -1;
            private ToolStripDropDown _drop;
            public event EventHandler ValueChanged;

            public KoraDateStepper()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                TabStop = true;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.SpinButton;
                AccessibleDescription = _value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            public int PreferredHeight { get { return Theme.S(28); } }
            public DateTime MinDate { get { return _min; } set { _min = value.Date; if (_max < _min) _max = _min; Value = _value; } }
            public DateTime MaxDate { get { return _max; } set { _max = value.Date; if (_min > _max) _min = _max; Value = _value; } }

            public DateTime Value
            {
                get { return _value; }
                set
                {
                    DateTime v = value.Date;
                    if (v < _min) v = _min;
                    if (v > _max) v = _max;
                    if (v == _value) return;
                    _value = v;
                    AccessibleDescription = v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    Invalidate();
                    EventHandler h = ValueChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }

            private RectangleF ArrowRect(bool next)
            {
                float aw = Theme.Sf(22f);
                return next ? new RectangleF(Width - aw, 0f, aw, Height) : new RectangleF(0f, 0f, aw, Height);
            }

            private int HitPart(Point p)
            {
                if (ArrowRect(false).Contains(p)) return 0;
                if (ArrowRect(true).Contains(p)) return 2;
                return 1;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width < 4 || Height < 4) return;
                Graphics g = e.Graphics;
                using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(bg, ClientRectangle);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var rect = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
                using (System.Drawing.Drawing2D.GraphicsPath path = KoraChrome.Chamfer(rect, Theme.Sf(5f)))
                using (var fill = new SolidBrush(_hover == 1 ? Theme.RaisedHover : Theme.Well))
                using (var pen = new Pen(Focused ? Theme.Accent : Theme.Hairline, 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
                RectangleF pr = ArrowRect(false), nr = ArrowRect(true);
                using (var sep = new Pen(Theme.WithAlpha(Theme.TextMuted, 70), 1f))
                {
                    g.DrawLine(sep, pr.Right, Theme.Sf(6f), pr.Right, Height - Theme.Sf(6f));
                    g.DrawLine(sep, nr.Left, Theme.Sf(6f), nr.Left, Height - Theme.Sf(6f));
                }
                DrawChevron(g, pr, false, _value > _min, _hover == 0);
                DrawChevron(g, nr, true, _value < _max, _hover == 2);
                var textRect = Rectangle.Round(new RectangleF(pr.Right, 0f, Math.Max(1f, nr.Left - pr.Right), Height));
                TextRenderer.DrawText(g, _value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Theme.FontMonoSmall, textRect, Theme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (_value == DateTime.Today)
                {
                    float tw = Theme.Sf(18f);
                    using (var lb = new SolidBrush(Theme.IsDark ? Theme.Lime : Theme.LimeInk))
                        g.FillRectangle(lb, textRect.X + (textRect.Width - tw) * 0.5f, Height - Theme.Sf(5f), tw, Theme.Sf(2f));
                }
            }

            private static void DrawChevron(Graphics g, RectangleF r, bool next, bool enabled, bool hot)
            {
                Color ink = !enabled ? Theme.WithAlpha(Theme.TextMuted, 165) : (hot ? Theme.Accent : Theme.TextSecondary);
                float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f, k = Theme.Sf(3.5f);
                float d = next ? 1f : -1f;
                using (var pen = new Pen(ink, Theme.Sf(1.5f)))
                {
                    g.DrawLines(pen, new PointF[] { new PointF(cx - d * k * 0.5f, cy - k), new PointF(cx + d * k * 0.5f, cy), new PointF(cx - d * k * 0.5f, cy + k) });
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int h = HitPart(e.Location);
                if (h != _hover) { _hover = h; Invalidate(); }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _hover = -1;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                Focus();
                int part = HitPart(e.Location);
                if (part == 0) Value = _value.AddDays(-1);
                else if (part == 2) Value = _value.AddDays(1);
                else OpenCalendar();
            }

            protected override bool IsInputKey(Keys keyData)
            {
                Keys k = keyData & Keys.KeyCode;
                return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                switch (e.KeyCode)
                {
                    case Keys.Left: case Keys.Down: Value = _value.AddDays(-1); e.Handled = true; break;
                    case Keys.Right: case Keys.Up: Value = _value.AddDays(1); e.Handled = true; break;
                    case Keys.End: Value = _max; e.Handled = true; break;
                    case Keys.Enter: case Keys.Space: case Keys.F4: OpenCalendar(); e.Handled = true; break;
                }
            }

            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

            private void OpenCalendar()
            {
                if (_drop != null)
                {
                    bool wasOpen = _drop.Visible;
                    _drop.Dispose();
                    _drop = null;
                    if (wasOpen) return;
                }
                var cal = new MonthCalendar { MaxSelectionCount = 1, ShowToday = false };
                cal.MinDate = _min;
                cal.MaxDate = _max;
                cal.SetDate(_value);
                cal.BackColor = Theme.CardSurface;
                cal.ForeColor = Theme.TextPrimary;
                cal.TitleBackColor = Theme.Well;
                cal.TitleForeColor = Theme.TextPrimary;
                cal.TrailingForeColor = Theme.TextMuted;
                var host = new ToolStripControlHost(cal) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = cal.Size };
                var drop = new ToolStripDropDown { Padding = Padding.Empty };
                drop.Items.Add(host);
                cal.DateSelected += delegate(object sender, DateRangeEventArgs ev) { Value = ev.Start; drop.Close(); };
                _drop = drop;
                drop.Show(this, new Point(0, Height));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _drop != null) { _drop.Dispose(); _drop = null; }
                base.Dispose(disposing);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Theme.ThemeChanged -= ThemeChanged; rules.Changed -= RulesChanged; tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
