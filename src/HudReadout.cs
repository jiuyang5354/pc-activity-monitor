using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace PcActivityMonitor
{
    internal static class HudReadout
    {
        private static readonly string[] RateUnits = { "B/s", "KB/s", "MB/s", "GB/s", "TB/s" };
        private static readonly Dictionary<int, Font> MorphFontCache = new Dictionary<int, Font>();

        private static Font GetMorphHeroFont(float fontSizePx)
        {
            int key = Math.Max(16, (int)Math.Round(fontSizePx * 2f));
            Font cached;
            if (!MorphFontCache.TryGetValue(key, out cached))
            {
                if (MorphFontCache.Count > 48)
                {
                    foreach (Font f in MorphFontCache.Values) f.Dispose();
                    MorphFontCache.Clear();
                }
                cached = new Font(Theme.FontMonoDisk.FontFamily, key * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
                MorphFontCache[key] = cached;
            }
            return cached;
        }

        public static void Draw(Graphics g, Size canvasSize, Rectangle pillBounds, HudLiquidGlassRenderer glass,
            bool darkBackdrop, bool highContrast, double progress,
            float pointerX, float pointerY, float pointerAlpha,
            MonitorTelemetryFrame frame, HudDisplayConfig displayConfig, AlertPolicy alertPolicy,
            Rectangle closeRect, bool hoverClose,
            Rectangle tweaksRect, bool hoverTweaks, bool tweaksOpen)
        {
            if (pillBounds.Width <= 0 || pillBounds.Height <= 0) return;
            HudDisplayConfig cfg = displayConfig ?? HudDisplayConfig.CreateDefault();
            float p = (float)Math.Max(0, Math.Min(1, progress));
            bool paused = frame != null && frame.Paused;
            string awakeLabel = frame != null ? (frame.AwakeLabel ?? "") : "";
            IList<double> cpuHistory = frame != null ? frame.CpuHistory : null;
            double? cpu = frame != null ? frame.CpuPercent : (double?)null;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingMode = CompositingMode.SourceOver;
            // All HUD layers already use premultiplied alpha. Gamma-correcting their
            // full surfaces on each pointer frame is particularly costly in GDI+.
            g.CompositingQuality = highContrast ? CompositingQuality.HighQuality : CompositingQuality.AssumeLinear;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (glass != null)
            {
                glass.Draw(g, canvasSize, pillBounds, p, highContrast, pointerX, pointerY, pointerAlpha);
            }

            Color ink = highContrast
                ? SystemColors.WindowText
                : (darkBackdrop ? Color.FromArgb(248, 250, 252) : Color.FromArgb(15, 23, 42));
            Color muted = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(222, 232, 242) : Color.FromArgb(51, 65, 85));
            Color teal = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(94, 234, 212) : Color.FromArgb(13, 116, 109));
            Color pauseInk = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(251, 208, 127) : Color.FromArgb(146, 64, 14));
            Color halo = highContrast
                ? Color.Empty
                : (darkBackdrop ? Color.FromArgb(152, 3, 7, 14) : Color.FromArgb(108, 255, 255, 255));

            MetricReading hero = MonitorMetricCatalog.Evaluate(cfg.HudHeroMetric, frame, alertPolicy);
            Color heroInk = highContrast ? ink : MonitorMetricCatalog.PickSeverityColor(hero.Severity, ink, darkBackdrop);
            Color traceInk = highContrast ? ink : MonitorMetricCatalog.PickSeverityColor(hero.Severity, teal, darkBackdrop);

            GraphicsState state = g.Save();
            try
            {
                float radius = HudOverlayMargins.GetCornerRadius(p, pillBounds.Height);
                using (GraphicsPath clipPath = Theme.CreateRoundedRect(pillBounds, radius))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                }
                g.TranslateTransform(pillBounds.X, pillBounds.Y);

                using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    format.LineAlignment = StringAlignment.Center;
                    format.FormatFlags |= StringFormatFlags.NoWrap;
                    format.Trimming = StringTrimming.EllipsisCharacter;

                    float labelY = 6f + 2f * p;
                    Label(g, hero.ShortLabel, Theme.FontMicro, muted, halo, 18, labelY, 44, 14, format);
                    float numberY = 17f + 4f * p;
                    string heroText = hero.CompactValueText;
                    if (p <= 0f || p >= 1f)
                        Label(g, heroText, p <= 0f ? Theme.FontMonoDisk : Theme.FontMonoHero,
                            heroInk, halo, 17, numberY, 72, 22 + 7 * p, format);
                    else
                    {
                        float fontSize = Theme.FontMonoDisk.Size + (Theme.FontMonoHero.Size - Theme.FontMonoDisk.Size) * p;
                        Label(g, heroText, GetMorphHeroFont(fontSize), heroInk, halo, 17, numberY, 72, 22 + 7 * p, format);
                    }
                    if (paused)
                    {
                        using (var brush = new SolidBrush(pauseInk))
                        {
                            g.FillRectangle(brush, Rect(48, labelY + 4, 2, 6));
                            g.FillRectangle(brush, Rect(52, labelY + 4, 2, 6));
                        }
                        Label(g, "已暂停", Theme.FontMicro, Fade(pauseInk, Reveal(p, .5f, .9f)),
                            Fade(halo, Reveal(p, .5f, .9f)), 58, labelY, 42, 14, format);
                    }
                    DrawTrace(g, Rect(82 + p * 4, 13 + p * 12, 72 + p * 18, 20 + p * 2), traceInk, halo, darkBackdrop, highContrast, cpuHistory, cpu);

                    bool awake = !string.IsNullOrEmpty(awakeLabel);
                    if (awake && p < .45f)
                    {
                        float awakeAlpha = 1f - Reveal(p, 0, .45f);
                        Label(g, "唤醒 " + awakeLabel, Theme.FontSmall, Fade(ink, awakeAlpha), Fade(halo, awakeAlpha),
                            164, 12 + p * 8, 86, 22, format);
                    }

                    float details = Reveal(p, .34f, .98f);
                    if (details > 0)
                    {
                        // Whisper-thin tapered optical divider separating hero strip from telemetry metrics
                        if (!highContrast)
                        {
                            DrawTaperedDivider(g, Theme.Sf(17f), Theme.Sf(54.5f + 5f * (1f - p)),
                                Theme.Sf(322f), darkBackdrop, details);
                        }

                        Color detailInk = Fade(ink, details);
                        Color detailLabel = Fade(muted, details);
                        Color detailHalo = Fade(halo, details);
                        float drift = 5 * (1 - p);

                        MetricReading sec = MonitorMetricCatalog.Evaluate(cfg.HudSecondaryMetric, frame, alertPolicy);
                        Color secColor = highContrast ? detailInk : Fade(MonitorMetricCatalog.PickSeverityColor(sec.Severity, ink, darkBackdrop), details);
                        Label(g, sec.Label, Theme.FontMicro, detailLabel, detailHalo, 184, 8 + drift, 66, 14, format);
                        Label(g, sec.CompactValueText, Theme.FontMonoDisk, secColor, detailHalo, 183, 23 + drift, 68, 26, format);
                        if (awake)
                        {
                            Label(g, "唤醒", Theme.FontMicro, detailLabel, detailHalo, 252, 8 + drift, 36, 14, format);
                            Label(g, awakeLabel, Theme.FontBodyMedium, detailInk, detailHalo, 252, 23 + drift, 64, 26, format);
                        }

                        int[] slotX = new int[] { 18, 104, 188, 264 };
                        int[] slotW = new int[] { 84, 80, 72, 74 };
                        for (int i = 0; i < 4; i++)
                        {
                            MonitorMetricId mid = (cfg.HudDetailMetrics != null && i < cfg.HudDetailMetrics.Length)
                                ? cfg.HudDetailMetrics[i]
                                : MonitorMetricId.NetDown;
                            MetricReading rd = MonitorMetricCatalog.Evaluate(mid, frame, alertPolicy);
                            Color mColor = highContrast ? detailInk : Fade(MonitorMetricCatalog.PickSeverityColor(rd.Severity, ink, darkBackdrop), details);
                            Metric(g, rd.Label, rd.ValueText, slotX[i], slotW[i], drift, detailLabel, mColor, detailHalo, format);
                        }
                    }
                    if (!tweaksRect.IsEmpty && p > .85f)
                    {
                        float opacity = Reveal(p, .85f, 1);
                        var tr = new RectangleF(tweaksRect.X, tweaksRect.Y, tweaksRect.Width, tweaksRect.Height);
                        if (hoverTweaks || tweaksOpen)
                        {
                            if (highContrast)
                            {
                                using (Brush fill = new SolidBrush(Fade(ink, opacity * .18f))) g.FillEllipse(fill, tr);
                            }
                            else
                            {
                                Color orbColor = tweaksOpen
                                    ? Theme.Accent
                                    : (darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42));
                                float orbAlpha = tweaksOpen ? 68f : (darkBackdrop ? 46f : 32f);
                                using (Brush fill = new SolidBrush(Color.FromArgb((int)Math.Round(opacity * orbAlpha), orbColor)))
                                    g.FillEllipse(fill, tr);
                                using (Pen glint = new Pen(Color.FromArgb((int)Math.Round(opacity * 115f), 255, 255, 255), Theme.Sf(0.85f)))
                                {
                                    glint.StartCap = glint.EndCap = LineCap.Round;
                                    g.DrawArc(glint, tr.X + 1.0f, tr.Y + 1.0f, tr.Width - 2.0f, tr.Height - 2.0f, 205f, 88f);
                                }
                            }
                        }
                        DrawSlidersGlyph(g, tr, Fade(tweaksOpen ? teal : (hoverTweaks ? ink : muted), opacity), Fade(halo, opacity * 0.85f));
                    }
                    if (!closeRect.IsEmpty && p > .85f)
                    {
                        float opacity = Reveal(p, .85f, 1);
                        var r = new RectangleF(closeRect.X, closeRect.Y, closeRect.Width, closeRect.Height);
                        if (hoverClose)
                        {
                            if (highContrast)
                            {
                                using (Brush fill = new SolidBrush(Fade(ink, opacity * .18f))) g.FillEllipse(fill, r);
                            }
                            else
                            {
                                // Mini liquid-glass orb highlight on close hover (no continuous thick border)
                                using (Brush fill = new SolidBrush(Color.FromArgb(
                                    (int)Math.Round(opacity * (darkBackdrop ? 46f : 32f)),
                                    darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42))))
                                {
                                    g.FillEllipse(fill, r);
                                }
                                using (Pen glint = new Pen(Color.FromArgb((int)Math.Round(opacity * 165f), 255, 255, 255), Theme.Sf(0.95f)))
                                {
                                    glint.StartCap = glint.EndCap = LineCap.Round;
                                    g.DrawArc(glint, r.X + 0.8f, r.Y + 0.8f, r.Width - 1.6f, r.Height - 1.6f, 200f, 95f);
                                }
                            }
                        }
                        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, glyphR = Theme.Sf(3.1f);
                        if (!halo.IsEmpty)
                        {
                            using (Pen hp = new Pen(Fade(halo, opacity * 0.85f), Theme.Sf(1.65f)))
                            {
                                hp.StartCap = hp.EndCap = LineCap.Round;
                                g.DrawLine(hp, cx - glyphR, cy - glyphR + 0.8f, cx + glyphR, cy + glyphR + 0.8f);
                                g.DrawLine(hp, cx + glyphR, cy - glyphR + 0.8f, cx - glyphR, cy + glyphR + 0.8f);
                            }
                        }
                        using (Pen pen = new Pen(Fade(hoverClose ? ink : muted, opacity), Theme.Sf(1.35f)))
                        {
                            pen.StartCap = pen.EndCap = LineCap.Round;
                            g.DrawLine(pen, cx - glyphR, cy - glyphR, cx + glyphR, cy + glyphR);
                            g.DrawLine(pen, cx + glyphR, cy - glyphR, cx - glyphR, cy + glyphR);
                        }
                    }
                }
            }
            finally { g.Restore(state); }
        }

        private static void DrawSlidersGlyph(Graphics g, RectangleF r, Color color, Color halo)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            float half = Theme.Sf(4.3f);
            float gap = Theme.Sf(3.0f);
            float dotR = Theme.Sf(1.25f);
            float[] ys = new float[] { cy - gap, cy, cy + gap };
            float[] kx = new float[] { cx - Theme.Sf(1.6f), cx + Theme.Sf(1.8f), cx - Theme.Sf(0.6f) };

            if (!halo.IsEmpty && halo.A > 2)
            {
                using (Pen hp = new Pen(halo, Theme.Sf(1.55f)))
                {
                    hp.StartCap = hp.EndCap = LineCap.Round;
                    for (int i = 0; i < 3; i++)
                        g.DrawLine(hp, cx - half, ys[i] + 0.8f, cx + half, ys[i] + 0.8f);
                }
            }

            using (Pen pen = new Pen(color, Theme.Sf(1.2f)))
            using (Brush dot = new SolidBrush(color))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                for (int i = 0; i < 3; i++)
                {
                    g.DrawLine(pen, cx - half, ys[i], cx + half, ys[i]);
                    g.FillEllipse(dot, kx[i] - dotR, ys[i] - dotR, dotR * 2f, dotR * 2f);
                }
            }
        }

        private static void DrawTaperedDivider(Graphics g, float x, float y, float width, bool darkBackdrop, float opacity)
        {
            if (width <= 8f || opacity <= 0.02f) return;
            int peak = (int)Math.Round(opacity * (darkBackdrop ? 32f : 26f));
            if (peak <= 1) return;
            Color c = darkBackdrop ? Color.FromArgb(peak, 255, 255, 255) : Color.FromArgb(peak, 15, 23, 42);
            Color zero = Color.FromArgb(0, c);
            var rect = new RectangleF(x, y, width, Math.Max(1f, Theme.Sf(1f)));
            using (var brush = new LinearGradientBrush(rect, zero, zero, LinearGradientMode.Horizontal))
            {
                ColorBlend cb = new ColorBlend(4);
                cb.Positions = new float[] { 0f, 0.14f, 0.86f, 1f };
                cb.Colors = new Color[] { zero, c, c, zero };
                brush.InterpolationColors = cb;
                g.FillRectangle(brush, rect);
            }
        }

        private static RectangleF Rect(float x, float y, float w, float h)
        {
            return new RectangleF(Theme.Sf(x), Theme.Sf(y), Theme.Sf(w), Theme.Sf(h));
        }

        private static float Reveal(float progress, float start, float end)
        {
            float t = Math.Max(0, Math.Min(1, (progress - start) / (end - start)));
            return t * t * (3 - 2 * t);
        }

        private static Color Fade(Color color, float opacity)
        {
            if (color.IsEmpty) return Color.Empty;
            int a = (int)Math.Round(color.A * Math.Max(0f, Math.Min(1f, opacity)));
            return Color.FromArgb(a, color.R, color.G, color.B);
        }

        private static void Label(Graphics g, string text, Font font, Color color, Color halo,
            float x, float y, float width, float height, StringFormat format)
        {
            if (color.A == 0) return;
            RectangleF rect = Rect(x, y, width, height);
            if (!halo.IsEmpty && halo.A > 2)
            {
                float dy = Math.Max(0.75f, Theme.Sf(0.85f));
                using (Brush hb = new SolidBrush(halo))
                    g.DrawString(text, font, hb, new RectangleF(rect.X, rect.Y + dy, rect.Width, rect.Height), format);
            }
            using (Brush brush = new SolidBrush(color))
                g.DrawString(text, font, brush, rect, format);
        }

        private static void Metric(Graphics g, string label, string value, int x, int width, float drift,
            Color muted, Color ink, Color halo, StringFormat format)
        {
            Label(g, label, Theme.FontMicro, muted, halo, x, 61 + drift, width, 15, format);
            Label(g, value, Theme.FontMonoBody, ink, halo, x, 76 + drift, width, 19, format);
        }

        private static string Percent(double? value)
        {
            if (!value.HasValue || !Valid(value.Value)) return "—";
            return Math.Max(0, Math.Min(100, value.Value)).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        private static bool Valid(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

        private static string Rate(double value)
        {
            if (!Valid(value) || value < 0) return "—";
            int unit = 0;
            while (value >= 1000 && unit < RateUnits.Length - 1) { value /= 1000; unit++; }
            return value.ToString(unit == 0 || value >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + RateUnits[unit];
        }

        private static void DrawTrace(Graphics g, RectangleF area, Color ink, Color halo,
            bool darkBackdrop, bool highContrast, IList<double> history, double? current)
        {
            const int capacity = 24;
            int end = history == null ? 0 : history.Count;
            int start = Math.Max(0, end - capacity);
            double ceiling = 25;
            for (int i = start; i < end; i++)
                if (Valid(history[i])) ceiling = Math.Max(ceiling, Math.Min(100, Math.Ceiling(history[i] / 25) * 25));
            if (end == 0 && current.HasValue && Valid(current.Value))
                ceiling = Math.Max(ceiling, Math.Min(100, Math.Ceiling(current.Value / 25) * 25));

            var points = new List<PointF>(capacity);
            for (int i = start; i < Math.Max(1, end); i++)
            {
                double sample = end == 0 ? current.GetValueOrDefault(double.NaN) : history[i];
                if (!Valid(sample)) continue;
                float x = area.Right - Math.Max(0, end - 1 - i) * area.Width / (capacity - 1);
                float y = area.Bottom - (float)(Math.Max(0, Math.Min(ceiling, sample)) / ceiling) * area.Height;
                points.Add(new PointF(x, y));
            }
            if (points.Count == 0) return;

            // Delicate translucent gradient wash beneath trace (stays airy & see-through)
            if (!highContrast && points.Count >= 2)
            {
                using (var fillPath = new GraphicsPath())
                {
                    fillPath.AddLines(points.ToArray());
                    fillPath.AddLine(points[points.Count - 1], new PointF(points[points.Count - 1].X, area.Bottom));
                    fillPath.AddLine(new PointF(points[points.Count - 1].X, area.Bottom), new PointF(points[0].X, area.Bottom));
                    fillPath.CloseFigure();
                    using (var fillBrush = new LinearGradientBrush(
                        new RectangleF(area.X, area.Y, Math.Max(1f, area.Width), Math.Max(1f, area.Height + 1f)),
                        Color.FromArgb(darkBackdrop ? 42 : 34, ink),
                        Color.FromArgb(0, ink),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(fillBrush, fillPath);
                    }
                }
            }

            // Subtle optical contrast shadow under polyline for crispness over busy desktop content
            if (!halo.IsEmpty && points.Count >= 2)
            {
                PointF[] shifted = new PointF[points.Count];
                float dy = Math.Max(0.8f, Theme.Sf(0.95f));
                for (int i = 0; i < points.Count; i++) shifted[i] = new PointF(points[i].X, points[i].Y + dy);
                using (Pen shadowPen = new Pen(Fade(halo, 0.78f), Theme.Sf(2.2f)))
                {
                    shadowPen.StartCap = shadowPen.EndCap = LineCap.Round;
                    shadowPen.LineJoin = LineJoin.Round;
                    g.DrawLines(shadowPen, shifted);
                }
            }

            using (Pen pen = new Pen(ink, Theme.Sf(1.65f)))
            using (Brush dot = new SolidBrush(ink))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (points.Count >= 2)
                {
                    g.DrawLines(pen, points.ToArray());
                }
                else
                {
                    PointF pt = points[0];
                    g.FillEllipse(dot, pt.X - pen.Width / 2, pt.Y - pen.Width / 2, pen.Width, pen.Width);
                }

                // Live frontier beacon on the newest telemetry sample
                PointF last = points[points.Count - 1];
                if (!highContrast)
                {
                    float glowR = Theme.Sf(3.4f);
                    using (Brush glow = new SolidBrush(Color.FromArgb(darkBackdrop ? 78 : 54, ink)))
                        g.FillEllipse(glow, last.X - glowR, last.Y - glowR, glowR * 2f, glowR * 2f);
                }
                float coreR = Theme.Sf(1.75f);
                g.FillEllipse(dot, last.X - coreR, last.Y - coreR, coreR * 2f, coreR * 2f);
            }
        }
    }
}
