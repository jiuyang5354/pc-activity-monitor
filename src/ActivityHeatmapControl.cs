using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class ActivityHeatmapStats
    {
        public int ActiveDays;
        public int LongestStreak;
        public int CurrentStreak;
        public double TotalActiveSeconds;
        public int MaxLevelSeconds;
    }

    /// <summary>
    /// 49-day (7-week) Focus Activity Heatmap Control inspired by OpenMotion 16-activity-grid:
    ///  - Diagonal staggered entrance (delay = col * 14ms + row * 20ms)
    ///  - Dual highlight semantics: hovering/selecting a day highlights its row &amp; column at 100%
    ///    while dimming other cells to 35%; hovering a legend swatch isolates that intensity level
    ///  - Arrow-key cell navigation and click-to-inspect any day's activity breakdown
    ///  - Summary stat cards: Active Days / Total Hours, Longest Streak, Current Streak
    /// </summary>
    internal sealed class ActivityHeatmapControl : Control, IAnimatable
    {
        private sealed class DayCell
        {
            public DateTime Date;
            public int Col;
            public int Row; // 0=Mon .. 6=Sun
            public double ActiveSeconds;
            public int Level; // 0..4
            public Rectangle Bounds;
        }

        private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");
        private static readonly string[] StatTitles = { "近 49 天活跃天数", "最长连续专注", "当前连续专注" };
        private static readonly string[] WkLabels = { "一", "二", "三", "四", "五", "六", "日" };

        private readonly List<DayCell> _cells = new List<DayCell>();
        private readonly Rectangle[] _legendRects = new Rectangle[5];
        private readonly EventHandler _themeHandler;

        private ActivityHeatmapStats _stats = new ActivityHeatmapStats();
        private float _entranceElapsed;
        private bool _entranceActive;
        private int _hoveredIndex = -1;
        private int _selectedIndex = -1;
        private int _hoveredLegend = -1;

        public event EventHandler<DateTime> DateSelected;

        public ActivityHeatmapControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "近七周专注活动热力图";
            BackColor = Theme.Canvas;
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.Canvas;
                LayoutCells();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public ActivityHeatmapStats Stats { get { return _stats; } }

        public static int ComputeIntensityLevel(double activeSeconds)
        {
            if (activeSeconds < 60.0) return 0;          // < 1 min
            if (activeSeconds < 3600.0) return 1;        // 1m .. 1h
            if (activeSeconds < 3.0 * 3600.0) return 2;  // 1h .. 3h
            if (activeSeconds < 6.0 * 3600.0) return 3;  // 3h .. 6h
            return 4;                                    // 6h+
        }

        public static ActivityHeatmapStats ComputeStats(IList<DailyActivitySnapshot> days)
        {
            var stats = new ActivityHeatmapStats();
            if (days == null || days.Count == 0) return stats;

            int run = 0;
            int best = 0;
            for (int i = 0; i < days.Count; i++)
            {
                double sec = days[i] != null ? Math.Max(0.0, days[i].ActiveSeconds) : 0.0;
                stats.TotalActiveSeconds += sec;
                if (sec >= 60.0)
                {
                    stats.ActiveDays++;
                    run++;
                    if (run > best) best = run;
                }
                else
                {
                    run = 0;
                }
                if ((int)sec > stats.MaxLevelSeconds) stats.MaxLevelSeconds = (int)sec;
            }
            stats.LongestStreak = best;

            // Current streak ending at today (or yesterday if today has not started yet)
            int cur = 0;
            int endIdx = days.Count - 1;
            if (endIdx >= 0 && (days[endIdx] == null || days[endIdx].ActiveSeconds < 60.0) && endIdx > 0)
            {
                endIdx--;
            }
            for (int i = endIdx; i >= 0; i--)
            {
                double sec = days[i] != null ? days[i].ActiveSeconds : 0.0;
                if (sec >= 60.0) cur++;
                else break;
            }
            stats.CurrentStreak = cur;
            return stats;
        }

        public void SetDays(IList<DailyActivitySnapshot> days, bool playEntrance)
        {
            _cells.Clear();
            _stats = ComputeStats(days);

            if (days != null && days.Count > 0)
            {
                // Align columns cleanly so Row 0 = Monday .. Row 6 = Sunday
                DateTime first = DateTime.Today.AddDays(-(days.Count - 1));
                for (int i = 0; i < days.Count; i++)
                {
                    if (days[i] != null)
                    {
                        first = days[i].Date.Date.AddDays(-i);
                        break;
                    }
                }
                int firstDow = ((int)first.DayOfWeek + 6) % 7; // Mon=0..Sun=6
                for (int i = 0; i < days.Count; i++)
                {
                    DailyActivitySnapshot d = days[i];
                    DateTime dt = d != null ? d.Date.Date : first.AddDays(i);
                    int offset = firstDow + i;
                    int col = offset / 7;
                    int row = offset % 7;
                    double sec = d != null ? Math.Max(0.0, d.ActiveSeconds) : 0.0;
                    _cells.Add(new DayCell
                    {
                        Date = dt,
                        Col = col,
                        Row = row,
                        ActiveSeconds = sec,
                        Level = ComputeIntensityLevel(sec)
                    });
                }
            }

            if (_selectedIndex >= _cells.Count) _selectedIndex = -1;
            if (_hoveredIndex >= _cells.Count) _hoveredIndex = -1;

            if (playEntrance)
            {
                _entranceElapsed = 0f;
                _entranceActive = true;
                AnimationScheduler.Wake();
            }
            else
            {
                _entranceActive = false;
                _entranceElapsed = 10f;
            }
            LayoutCells();
            Invalidate();
        }

        public bool Advance(float dt)
        {
            if (!_entranceActive || !AnimationScheduler.CanAnimate(this)) return false;
            _entranceElapsed += dt;
            if (_entranceElapsed >= 0.72f)
            {
                _entranceElapsed = 0.72f;
                _entranceActive = false;
            }
            Invalidate();
            return _entranceActive;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCells();
            Invalidate();
        }

        private void LayoutCells()
        {
            if (_cells.Count == 0 || Width <= 0 || Height <= 0) return;

            int pad = Theme.S(16);
            int maxCols = 1;
            for (int i = 0; i < _cells.Count; i++)
                if (_cells[i].Col + 1 > maxCols) maxCols = _cells[i].Col + 1;

            int statsH = Theme.S(78);
            int headerH = Theme.S(26);
            int legendH = Theme.S(30);
            int topGrid = pad + statsH + Theme.S(14) + headerH;
            int availH = Math.Max(Theme.S(90), Height - topGrid - legendH - pad);
            int dayLabelW = Theme.S(34);
            int availW = Math.Max(Theme.S(140), Width - pad * 2 - dayLabelW);

            int gap = Theme.S(5);
            int cellByW = (availW - gap * (maxCols - 1)) / Math.Max(1, maxCols);
            int cellByH = (availH - gap * 6) / 7;
            int cellSize = Math.Max(Theme.S(12), Math.Min(Theme.S(34), Math.Min(cellByW, cellByH)));

            int gridW = maxCols * cellSize + (maxCols - 1) * gap;
            int gridX = pad + dayLabelW + Math.Max(0, (availW - gridW) / 2);

            for (int i = 0; i < _cells.Count; i++)
            {
                DayCell c = _cells[i];
                c.Bounds = new Rectangle(gridX + c.Col * (cellSize + gap), topGrid + c.Row * (cellSize + gap), cellSize, cellSize);
            }

            // Legend swatches bottom-right
            int swatchS = Theme.S(14);
            int swatchGap = Theme.S(5);
            int legTotalW = 5 * swatchS + 4 * swatchGap;
            int legX = Math.Max(pad, gridX + gridW - legTotalW - Theme.S(28));
            int legY = topGrid + 7 * cellSize + 6 * gap + Theme.S(12);
            for (int l = 0; l < 5; l++)
            {
                _legendRects[l] = new Rectangle(legX + l * (swatchS + swatchGap), legY, swatchS, swatchS);
            }
        }

        private Color LevelColor(int level)
        {
            // Kora v2.4 exact 5-level Acid Lime focus heatmap ramp
            if (level <= 0) return Theme.Well;
            if (Theme.IsDark)
            {
                switch (level)
                {
                    case 1: return Color.FromArgb(62, 68, 30);    // rgba(205,242,60,.20) over #1B1A17
                    case 2: return Color.FromArgb(101, 117, 39);  // rgba(205,242,60,.42)
                    case 3: return Color.FromArgb(153, 179, 49);  // rgba(205,242,60,.70)
                    default: return Color.FromArgb(205, 242, 60); // #CDF23C
                }
            }
            switch (level)
            {
                case 1: return Color.FromArgb(238, 246, 200);     // #EEF6C8
                case 2: return Color.FromArgb(221, 239, 138);     // #DDEF8A
                case 3: return Color.FromArgb(205, 242, 60);      // #CDF23C
                default: return Color.FromArgb(143, 179, 0);      // #8FB300
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Canvas);

            if (Width < 80 || Height < 80) return;

            int pad = Theme.S(16);
            int availW = Math.Max(Theme.S(200), Width - pad * 2);

            // 1. Top 3 summary stat cards (Total Active, Longest Streak, Current Streak)
            int statGap = Theme.S(10);
            int cardW = (availW - statGap * 2) / 3;
            int cardH = Theme.S(74);
            string[] statVals =
            {
                _stats.ActiveDays.ToString(CultureInfo.InvariantCulture) + " 天",
                _stats.LongestStreak.ToString(CultureInfo.InvariantCulture) + " 天",
                _stats.CurrentStreak.ToString(CultureInfo.InvariantCulture) + " 天"
            };
            string[] statNotes =
            {
                "累计 " + DailyActivityView.FormatDuration(TimeSpan.FromSeconds(_stats.TotalActiveSeconds)),
                _stats.LongestStreak > 0 ? "连续记录峰值" : "等待开始积累",
                _stats.CurrentStreak > 0 ? "保持专注节奏" : "今日开始第一天"
            };
            Color[] statAccents = { Theme.Accent, Theme.Amber, Theme.Emerald };

            for (int i = 0; i < 3; i++)
            {
                var cr = new Rectangle(pad + i * (cardW + statGap), pad, (i == 2) ? (availW - (cardW + statGap) * 2) : cardW, cardH);
                LatticeChrome.DrawLatticeCard(g, cr, Theme.Card, Theme.Hairline, null, statAccents[i], false, false, 3f);
                TextRenderer.DrawText(g, StatTitles[i], Theme.FontSmall, new Rectangle(cr.X + Theme.S(12), cr.Y + Theme.S(8), cr.Width - Theme.S(24), Theme.S(16)),
                    Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, statVals[i], Theme.FontDisplay, new Rectangle(cr.X + Theme.S(12), cr.Y + Theme.S(26), cr.Width - Theme.S(24), Theme.S(26)),
                    statAccents[i], TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, statNotes[i], Theme.FontMicro, new Rectangle(cr.X + Theme.S(12), cr.Y + Theme.S(52), cr.Width - Theme.S(24), Theme.S(15)),
                    Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }

            if (_cells.Count == 0) return;

            // 2. Heatmap Header & live hovered/selected day readout
            int activeIdx = _hoveredIndex >= 0 ? _hoveredIndex : _selectedIndex;
            string caption = "近 7 周专注活动热力图（悬停查看行列联动，点击日期跳转明细，支持方向键巡航）";
            if (activeIdx >= 0 && activeIdx < _cells.Count)
            {
                DayCell ac = _cells[activeIdx];
                caption = ac.Date.ToString("yyyy年M月d日 dddd", ZhCn)
                    + "  |  活跃 " + DailyActivityView.FormatDuration(TimeSpan.FromSeconds(ac.ActiveSeconds))
                    + "（点击查看当日详情）";
            }
            int gridHeaderY = pad + cardH + Theme.S(14);
            TextRenderer.DrawText(g, caption, Theme.FontSmall,
                new Rectangle(pad, gridHeaderY, availW, Theme.S(22)),
                activeIdx >= 0 ? Theme.Accent : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // Weekday labels (一 / 三 / 五 / 日)
            int firstCellX = _cells[0].Bounds.X;
            for (int r = 0; r < 7; r++)
            {
                DayCell sample = null;
                for (int i = 0; i < _cells.Count; i++) { if (_cells[i].Row == r) { sample = _cells[i]; break; } }
                if (sample == null) continue;
                TextRenderer.DrawText(g, WkLabels[r], Theme.FontMicro,
                    new Rectangle(firstCellX - Theme.S(28), sample.Bounds.Y, Theme.S(22), sample.Bounds.Height),
                    Theme.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }

            // 3. Draw 49-day cells with OpenMotion 16-activity-grid diagonal stagger & 35% dual dimming
            DayCell focusCell = (activeIdx >= 0 && activeIdx < _cells.Count) ? _cells[activeIdx] : null;
            for (int i = 0; i < _cells.Count; i++)
            {
                DayCell cell = _cells[i];
                float delay = cell.Col * 0.014f + cell.Row * 0.020f;
                float enterP = _entranceActive ? Math.Max(0f, Math.Min(1f, (_entranceElapsed - delay) / 0.24f)) : 1f;
                if (enterP <= 0.01f) continue;

                // Dual highlight rule from 16-activity-grid: legend filter OR row/col crosshair -> 1.0 vs 0.35 opacity
                bool lit;
                if (_hoveredLegend >= 0)
                    lit = cell.Level == _hoveredLegend;
                else if (focusCell != null)
                    lit = cell.Col == focusCell.Col || cell.Row == focusCell.Row;
                else
                    lit = true;

                float alphaFactor = (lit ? 1.0f : 0.35f) * CubicBezier.EaseOutStrong(enterP);
                Color baseCol = LevelColor(cell.Level);
                Color drawCol = Theme.LerpColor(Theme.Canvas, baseCol, alphaFactor);

                RectangleF rf = cell.Bounds;
                if (enterP < 0.99f)
                {
                    float s = 0.72f + 0.28f * CubicBezier.EaseOutStrong(enterP);
                    float dx = rf.Width * (1f - s) * 0.5f;
                    float dy = rf.Height * (1f - s) * 0.5f;
                    rf = new RectangleF(rf.X + dx, rf.Y + dy, rf.Width * s, rf.Height * s);
                }

                using (GraphicsPath gp = KoraChrome.Chamfer(rf, Theme.Sf(3f))) // Kora creative v9: chamfered heatmap cell
                using (var br = new SolidBrush(drawCol))
                {
                    g.FillPath(br, gp);
                    bool isFocus = i == activeIdx;
                    bool isToday = cell.Date == DateTime.Today;
                    if (isFocus || isToday)
                    {
                        using (var pen = new Pen(isFocus ? Theme.Accent : Theme.TextSecondary, isFocus ? Theme.Sf(1.8f) : 1f))
                        {
                            g.DrawPath(pen, gp);
                        }
                    }
                }
            }

            // 4. Bottom 5-level interactive legend ("少 [][][][][] 多")
            if (_legendRects[0].Width > 0)
            {
                TextRenderer.DrawText(g, "少", Theme.FontMicro,
                    new Rectangle(_legendRects[0].Left - Theme.S(24), _legendRects[0].Top, Theme.S(20), _legendRects[0].Height),
                    Theme.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

                for (int l = 0; l < 5; l++)
                {
                    using (GraphicsPath lg = KoraChrome.Chamfer(_legendRects[l], Theme.Sf(1.5f)))
                    using (var lb = new SolidBrush(LevelColor(l)))
                    {
                        g.FillPath(lb, lg);
                        if (_hoveredLegend == l)
                        {
                            using (var lp = new Pen(Theme.Accent, Theme.Sf(1.5f)))
                                g.DrawPath(lp, lg);
                        }
                    }
                }

                TextRenderer.DrawText(g, "多", Theme.FontMicro,
                    new Rectangle(_legendRects[4].Right + Theme.S(4), _legendRects[4].Top, Theme.S(20), _legendRects[4].Height),
                    Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int nextCell = -1;
            for (int i = 0; i < _cells.Count; i++)
            {
                if (_cells[i].Bounds.Contains(e.Location)) { nextCell = i; break; }
            }
            int nextLegend = -1;
            for (int l = 0; l < 5; l++)
            {
                if (_legendRects[l].Contains(e.Location)) { nextLegend = l; break; }
            }
            Cursor = (nextCell >= 0 || nextLegend >= 0) ? Cursors.Hand : Cursors.Default;
            if (nextCell != _hoveredIndex || nextLegend != _hoveredLegend)
            {
                _hoveredIndex = nextCell;
                _hoveredLegend = nextLegend;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoveredIndex != -1 || _hoveredLegend != -1)
            {
                _hoveredIndex = -1;
                _hoveredLegend = -1;
                Invalidate();
            }
            Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                for (int i = 0; i < _cells.Count; i++)
                {
                    if (_cells[i].Bounds.Contains(e.Location))
                    {
                        _selectedIndex = i;
                        Invalidate();
                        if (DateSelected != null) DateSelected(this, _cells[i].Date);
                        return;
                    }
                }
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Enter)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_cells.Count > 0)
            {
                int idx = _selectedIndex >= 0 ? _selectedIndex : (_cells.Count - 1);
                if (e.KeyCode == Keys.Left) idx = Math.Max(0, idx - 7);
                else if (e.KeyCode == Keys.Right) idx = Math.Min(_cells.Count - 1, idx + 7);
                else if (e.KeyCode == Keys.Up) idx = Math.Max(0, idx - 1);
                else if (e.KeyCode == Keys.Down) idx = Math.Min(_cells.Count - 1, idx + 1);
                else if (e.KeyCode == Keys.Enter && _selectedIndex >= 0 && _selectedIndex < _cells.Count)
                {
                    if (DateSelected != null) DateSelected(this, _cells[_selectedIndex].Date);
                    e.Handled = true;
                    return;
                }
                else
                {
                    base.OnKeyDown(e);
                    return;
                }
                _selectedIndex = idx;
                e.Handled = true;
                Invalidate();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }
}
