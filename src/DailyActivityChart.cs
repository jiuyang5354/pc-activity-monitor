using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class DailyActivityChart : Control
    {
        private sealed class Hit
        {
            public Rectangle Bounds;
            public string Text;
        }

        private readonly bool hourly;
        private readonly ToolTip tip = new ToolTip();
        private readonly List<Hit> hits = new List<Hit>();
        private string hoverText;
        private DailyActivitySnapshot snapshot;
        public int? FocusScore;

        public DailyActivityChart(bool hourly)
        {
            this.hourly = hourly;
            DoubleBuffered = true;
            ResizeRedraw = true;
            AccessibleName = hourly ? "每小时活跃时长与专注评分" : "应用时间轴";
            AccessibleRole = AccessibleRole.Chart;
        }

        private int PeakHour()
        {
            int peak = -1;
            if (snapshot != null)
                for (int i = 0; i < snapshot.HourlyActiveSeconds.Length; i++)
                    if (snapshot.HourlyActiveSeconds[i] > 0 &&
                        (peak < 0 || snapshot.HourlyActiveSeconds[i] > snapshot.HourlyActiveSeconds[peak])) peak = i;
            return peak;
        }

        private string PeakLabel()
        {
            int peak = PeakHour();
            return peak < 0 ? "" : "高峰 " + peak.ToString("00") + ":00–" + (peak + 1).ToString("00") +
                ":00 | " + DailyActivityView.FormatDuration(TimeSpan.FromSeconds(snapshot.HourlyActiveSeconds[peak]));
        }

        public void UpdateSnapshot(DailyActivitySnapshot data)
        {
            snapshot = data;
            AccessibleDescription = hourly ? PeakLabel() + "  专注评分 " + (FocusScore.HasValue ? FocusScore.Value + "/100" : "尚无评分")
                : (data == null ? 0 : data.Sessions.Count) + " 段前台应用活动";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            hits.Clear();
            if (Width <= 0 || Height <= 0) return;
            Graphics g = e.Graphics;
            g.Clear(Theme.Canvas);
            if (hourly) DrawHours(g); else DrawTimeline(g);
        }

        private static void DrawText(Graphics g, string text, Rectangle bounds, Font font, Color ink, TextFormatFlags alignment)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text, font, bounds, ink, alignment | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        private static void Fill(Graphics g, Rectangle r, Color color)
        {
            if (r.Width > 0 && r.Height > 0)
                using (Brush brush = new SolidBrush(color)) g.FillRectangle(brush, r);
        }

        internal static Color AppColor(string app)
        {
            uint index = 0;
            if (!string.IsNullOrEmpty(app))
                foreach (char c in app) index = unchecked(index * 31 + c);
            switch (index % 6)
            {
                case 0: return Theme.IsDark ? Color.FromArgb(182, 214, 52) : Color.FromArgb(106, 138, 12);   // Acid Olive
                case 1: return Theme.IsDark ? Color.FromArgb(245, 118, 56) : Color.FromArgb(216, 86, 28);    // Signal Orange
                case 2: return Theme.IsDark ? Color.FromArgb(228, 174, 58) : Color.FromArgb(186, 124, 18);   // Warm Amber
                case 3: return Theme.IsDark ? Color.FromArgb(128, 184, 134) : Color.FromArgb(72, 128, 86);   // Warm Sage
                case 4: return Theme.IsDark ? Color.FromArgb(186, 136, 98) : Color.FromArgb(148, 98, 62);    // Terracotta
                default: return Theme.IsDark ? Color.FromArgb(158, 152, 138) : Color.FromArgb(118, 112, 98); // Warm Stone
            }
        }

        private void DrawTimeline(Graphics g)
        {
            int inset = Theme.S(12);
            // Kora creative v9: chamfer corners show the parent canvas, not the card color
            using (var cornerBg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(cornerBg, ClientRectangle);
            LatticeChrome.DrawLatticeCard(g, ClientRectangle, Theme.CardSurface, Theme.Hairline, null, Theme.Accent, false, true, 4f);
            DrawText(g, "应用时间轴", new Rectangle(inset, Theme.S(4), Width - 2 * inset, Theme.S(24)),
                Theme.FontSection, Theme.TextPrimary, TextFormatFlags.Left);
            int first = DateTime.Now.Hour, last = first + 1;
            if (snapshot != null && snapshot.Sessions.Count > 0)
            {
                first = 23;
                last = 1;
                foreach (DailyActivitySession s in snapshot.Sessions)
                {
                    first = Math.Min(first, s.Start.Hour);
                    last = Math.Max(last, (int)Math.Ceiling((s.End - snapshot.Date).TotalHours));
                }
                last = Math.Min(24, Math.Max(first + 1, last));
            }
            int w = Math.Max(1, Width - 2 * inset);
            int span = last - first;
            int step = Math.Max(1, (int)Math.Ceiling(span / (double)Math.Max(1, w / Theme.S(72))));
            for (int hour = first; hour <= last; hour++)
            {
                if (hour != last && ((hour - first) % step != 0 || (hour > first && last - hour < step))) continue;
                int x = inset + w * (hour - first) / span;
                int labelW = Theme.S(48);
                int labelX = Math.Max(inset, Math.Min(x - labelW / 2, inset + w - labelW));
                DrawText(g, hour.ToString("00") + ":00", new Rectangle(labelX, Theme.S(27), labelW, Theme.S(18)),
                    Theme.FontMonoMicro, Theme.TextMuted, hour == first ? TextFormatFlags.Left :
                    (hour == last ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter));
            }
            Rectangle track = new Rectangle(inset, Theme.S(48), w, Theme.S(25));
            Fill(g, track, Theme.Field);
            if (snapshot == null || snapshot.Sessions.Count == 0) return;
            foreach (DailyActivitySession s in snapshot.Sessions)
            {
                double start = (s.Start - snapshot.Date).TotalHours;
                double end = (s.End - snapshot.Date).TotalHours;
                int x = Math.Max(track.Left, track.Left + (int)((start - first) * w / span));
                int right = Math.Min(track.Right, Math.Max(x + 1, track.Left + (int)Math.Ceiling((end - first) * w / span)));
                if (right <= x) continue;
                Rectangle block = new Rectangle(x, track.Y, right - x, track.Height);
                Fill(g, block, AppColor(s.App));
                if (block.Width >= Theme.S(40))
                    DrawText(g, s.App, Rectangle.Inflate(block, -Theme.S(4), 0), Theme.FontSmall, Color.White, TextFormatFlags.HorizontalCenter);
                hits.Add(new Hit { Bounds = block, Text = s.Start.ToString("HH:mm:ss") + "–" + s.End.ToString("HH:mm:ss") +
                    "  " + s.App + (string.IsNullOrEmpty(s.Title) ? "" : "\n" + s.Title) });
            }
        }

        private void DrawHours(Graphics g)
        {
            int inset = Theme.S(12);
            int scoreWidth = Width < Theme.S(460) ? Theme.S(86) : Theme.S(110);
            int w = Math.Max(1, Width - scoreWidth - 2 * inset);
            // Kora creative v9: chamfer corners show the parent canvas, not the card color
            using (var cornerBg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(cornerBg, ClientRectangle);
            LatticeChrome.DrawLatticeCard(g, ClientRectangle, Theme.CardSurface, Theme.Hairline, null, Theme.Accent, false, true, 4f);
            int headingW = Theme.S(112), headingH = Theme.S(25);
            DrawText(g, "每小时活跃时长", new Rectangle(inset, 0, Math.Min(headingW, w), headingH), Theme.FontSection,
                Theme.TextPrimary, TextFormatFlags.Left);
            if (w > headingW + Theme.S(40))
            {
                DrawText(g, PeakLabel(), new Rectangle(inset + headingW, 0, w - headingW, headingH),
                    Theme.FontSmall, Theme.TextMuted, TextFormatFlags.Right);
            }
            int bottom = Height - Theme.S(23), available = Math.Max(1, bottom - headingH - Theme.S(6));
            int peak = PeakHour();
            double max = peak < 0 ? 1 : snapshot.HourlyActiveSeconds[peak];
            int labelStep = w < Theme.S(260) ? 6 : (w < Theme.S(360) ? 4 : 3);
            int labelBoxW = Theme.S(22);
            for (int h = 0; h < 24; h++)
            {
                int x = inset + h * w / 24, width = Math.Max(1, inset + (h + 1) * w / 24 - x - Theme.S(2));
                double seconds = snapshot == null ? 0 : snapshot.HourlyActiveSeconds[h];
                int height = Math.Max(Theme.S(2), (int)Math.Round(available * seconds / max));
                Rectangle bar = new Rectangle(x, bottom - height, width, height);
                Fill(g, bar, seconds > 0 ? (h == peak ? Theme.Emerald : Theme.LerpColor(Theme.CardSurface, Theme.Emerald, 0.67f)) : Theme.HairlineStrong);
                if (h % labelStep == 0) DrawText(g, h.ToString("00"), new Rectangle(x, bottom, Math.Max(labelBoxW, width * 2), Theme.S(20)),
                    Theme.FontMonoMicro, Theme.TextMuted, TextFormatFlags.Left);
                hits.Add(new Hit { Bounds = new Rectangle(x, headingH, width, Math.Max(1, Height - headingH)),
                    Text = h.ToString("00") + ":00–" + (h + 1).ToString("00") + ":00  " + DailyActivityView.FormatDuration(TimeSpan.FromSeconds(seconds)) });
            }
            Rectangle score = new Rectangle(Width - scoreWidth, inset, scoreWidth - inset, Height - inset * 2);
            DrawText(g, "专注评分", new Rectangle(score.X, score.Y, score.Width, Theme.S(23)), Theme.FontSmall, Theme.TextMuted, TextFormatFlags.Right);
            string scoreText = FocusScore.HasValue ? FocusScore.Value + "/100" : "—";
            Font scoreFont = Theme.PickFittedMonoHeadlineFont(g, scoreText, Math.Max(Theme.S(40), score.Width), false);
            DrawText(g, scoreText,
                new Rectangle(score.X, score.Y + Theme.S(22), score.Width, Math.Max(1, score.Height - Theme.S(22))),
                scoreFont, Theme.TextPrimary, TextFormatFlags.Right);
            hits.Add(new Hit { Bounds = score, Text = "按已评分项目的活跃时长加权平均。可在项目视图中设置评分。" });
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string text = null;
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].Bounds.Contains(e.Location)) { text = hits[i].Text; break; }
            if (text != hoverText) { tip.SetToolTip(this, text); hoverText = text; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
