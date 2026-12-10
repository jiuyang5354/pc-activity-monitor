using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace PcActivityMonitor
{
    internal sealed class HudReadoutInteractionState
    {
        public int ActivePage; // 0=遥测, 1=电量, 2=工具
        public int DockedEdge; // 0=Free, 1=Top, 2=Bottom, 3=Left, 4=Right
        public int HoverTab = -1;
        public Rectangle[] TabRects = new Rectangle[3];
        public Rectangle DotMatrixRect;
        public int HoverDotColumn = -1; // -1 = live, 0..15 = scrubbed column
        public Rectangle[] BtRowRects = new Rectangle[3];
        public string[] BtRowKeys = new string[3];
        public int HoverBtRow = -1;
        public Rectangle PausePillRect;
        public bool HoverPausePill;
        public Rectangle AwakePillRect;
        public bool HoverAwakePill;
        public Rectangle EdgePillRect;
        public bool HoverEdgePill;
        public int ClipPage; // 0..2 (up to 6 entries, 2 per page)
        public Rectangle ClipPrevRect;
        public Rectangle ClipNextRect;
        public bool HoverClipPrev;
        public bool HoverClipNext;
        public Rectangle[] ClipRowRects = new Rectangle[2];
        public int HoverClipRow = -1;
        public string CopiedFeedback = "";
        public KippeFoldProgressLine KippeFold;
    }

    internal static class HudReadout
    {
        private static readonly string[] RateUnits = { "B/s", "KB/s", "MB/s", "GB/s", "TB/s" };
        private static readonly string[] TabLabels = { "遥测", "电量", "工具" };
        private static readonly Dictionary<int, Font> MorphFontCache = new Dictionary<int, Font>();
        private static readonly Dictionary<string, Font> ScaledFontCache = new Dictionary<string, Font>();

        private static Font ScaleFont(Font baseFont, int fontScalePercent)
        {
            if (baseFont == null || fontScalePercent == 100) return baseFont;
            int pct = Math.Max(85, Math.Min(125, fontScalePercent));
            string key = baseFont.Name + "|" + Math.Round(baseFont.Size * 10f) + "|" + (int)baseFont.Style + "|" + pct;
            Font cached;
            if (!ScaledFontCache.TryGetValue(key, out cached))
            {
                if (ScaledFontCache.Count > 64)
                {
                    foreach (Font f in ScaledFontCache.Values) f.Dispose();
                    ScaledFontCache.Clear();
                }
                cached = new Font(baseFont.FontFamily, Math.Max(6f, baseFont.Size * (pct / 100f)), baseFont.Style, baseFont.Unit);
                ScaledFontCache[key] = cached;
            }
            return cached;
        }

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
            Rectangle tweaksRect, bool hoverTweaks, bool tweaksOpen,
            HudReadoutInteractionState uiState = null)
        {
            if (pillBounds.Width <= 0 || pillBounds.Height <= 0) return;
            HudDisplayConfig cfg = displayConfig ?? HudDisplayConfig.CreateDefault();
            float p = (float)Math.Max(0, Math.Min(1, progress));
            bool paused = frame != null && frame.Paused;
            string awakeLabel = frame != null ? (frame.AwakeLabel ?? "") : "";
            IList<double> cpuHistory = frame != null ? frame.CpuHistory : null;
            double? cpu = frame != null ? frame.CpuPercent : (double?)null;
            int activePage = uiState != null ? Math.Max(0, Math.Min(2, uiState.ActivePage)) : 0;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingMode = CompositingMode.SourceOver;
            g.CompositingQuality = highContrast ? CompositingQuality.HighQuality : CompositingQuality.AssumeLinear;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (glass != null)
            {
                glass.Draw(g, canvasSize, pillBounds, p, highContrast, pointerX, pointerY, pointerAlpha);
            }

            // Kora v2.4 Desktop Liquid Glass Palette: Warm Stone / Charcoal + Acid Lime + Signal Orange
            Color ink = highContrast
                ? SystemColors.WindowText
                : (darkBackdrop ? Color.FromArgb(246, 244, 238) : Color.FromArgb(23, 22, 15));
            Color muted = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(182, 178, 168) : Color.FromArgb(94, 90, 80));
            Color teal = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(205, 242, 60) : Color.FromArgb(92, 124, 0));
            Color accent = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(205, 242, 60) : Color.FromArgb(92, 124, 0));
            Color pauseInk = highContrast
                ? ink
                : (darkBackdrop ? Color.FromArgb(255, 106, 43) : Color.FromArgb(232, 84, 15));
            Color halo = highContrast
                ? Color.Empty
                : (darkBackdrop ? Color.FromArgb(148, 12, 11, 9) : Color.FromArgb(116, 250, 249, 245));

            MetricReading hero = MonitorMetricCatalog.Evaluate(cfg.HudHeroMetric, frame, alertPolicy);
            Color heroInk = highContrast ? ink : MonitorMetricCatalog.PickSeverityColor(hero.Severity, ink, darkBackdrop);
            Color traceInk = highContrast ? ink : MonitorMetricCatalog.PickSeverityColor(hero.Severity, teal, darkBackdrop);

            GraphicsState state = g.Save();
            try
            {
                float radius = HudOverlayMargins.GetCornerRadius(p, Math.Min(pillBounds.Width, pillBounds.Height));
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

                    // --- 1. COLLAPSED CAPSULE (Horizontal for Top/Bottom/Free, Vertical Side-Rail for Left/Right) ---
                    float collapsedAlpha = 1f - Reveal(p, 0.18f, 0.52f);
                    if (collapsedAlpha > 0.01f)
                    {
                        Color cInk = Fade(heroInk, collapsedAlpha);
                        Color cMuted = Fade(muted, collapsedAlpha);
                        Color cHalo = Fade(halo, collapsedAlpha);
                        Color cTrace = Fade(traceInk, collapsedAlpha);

                        bool verticalRail = pillBounds.Height > pillBounds.Width + Theme.S(10);
                        int fsPct = cfg.FontScalePercent;
                        string heroShort = cfg.ResolveShortLabel(cfg.HudHeroMetric, hero.ShortLabel);
                        if (verticalRail)
                        {
                            float wDip = pillBounds.Width / Math.Max(1f, Theme.DpiScale);
                            // Kora v2.4: Acid Lime live status dot (with subtle halo; muted grey when paused)
                            float dotD = Theme.Sf(6.5f);
                            float dotX = (pillBounds.Width - dotD) * 0.5f;
                            float dotY = Theme.Sf(5.5f);
                            if (!paused)
                            {
                                using (var haloBr = new SolidBrush(Fade(teal, collapsedAlpha * 0.24f)))
                                    g.FillEllipse(haloBr, dotX - Theme.Sf(2.5f), dotY - Theme.Sf(2.5f), dotD + Theme.Sf(5f), dotD + Theme.Sf(5f));
                            }
                            using (var dotBr = new SolidBrush(Fade(paused ? muted : teal, collapsedAlpha)))
                                g.FillEllipse(dotBr, dotX, dotY, dotD, dotD);

                            MetricReading sec = MonitorMetricCatalog.Evaluate(cfg.HudSecondaryMetric, frame, alertPolicy);
                            string secShort = cfg.ResolveShortLabel(cfg.HudSecondaryMetric, sec.ShortLabel);
                            Color secInk = highContrast ? cInk : Fade(MonitorMetricCatalog.PickSeverityColor(sec.Severity, ink, darkBackdrop), collapsedAlpha);
                            using (StringFormat centerFmt = (StringFormat)format.Clone())
                            {
                                centerFmt.Alignment = StringAlignment.Center;
                                Label(g, heroShort, ScaleFont(Theme.FontMicro, fsPct), cMuted, cHalo, 4, 16f, wDip - 8f, 13, centerFmt);
                                Label(g, hero.CompactValueText, ScaleFont(Theme.FontMonoDisk, fsPct), cInk, cHalo, 2, 29f, wDip - 4f, 22, centerFmt);
                                DrawTrace(g, Rect(9, 57, Math.Max(20f, wDip - 18f), 13), cTrace, cHalo, darkBackdrop, highContrast, cpuHistory, cpu);
                                if (!highContrast)
                                    DrawTaperedDivider(g, Theme.Sf(10f), Theme.Sf(76.5f), Theme.Sf(Math.Max(16f, wDip - 20f)), darkBackdrop, collapsedAlpha * 0.85f);
                                Label(g, secShort, ScaleFont(Theme.FontMicro, fsPct), cMuted, cHalo, 4, 83f, wDip - 8f, 13, centerFmt);
                                Label(g, sec.CompactValueText, ScaleFont(Theme.FontMonoDisk, fsPct), secInk, cHalo, 2, 96f, wDip - 4f, 22, centerFmt);
                            }
                        }
                        else
                        {
                            // Kora v2.4: Acid Lime live status dot on left of horizontal capsule
                            float dotD = Theme.Sf(7f);
                            float dotX = Theme.Sf(11f);
                            float dotY = (pillBounds.Height - dotD) * 0.5f;
                            if (!paused)
                            {
                                using (var haloBr = new SolidBrush(Fade(teal, collapsedAlpha * 0.24f)))
                                    g.FillEllipse(haloBr, dotX - Theme.Sf(2.8f), dotY - Theme.Sf(2.8f), dotD + Theme.Sf(5.6f), dotD + Theme.Sf(5.6f));
                            }
                            using (var dotBr = new SolidBrush(Fade(paused ? muted : teal, collapsedAlpha)))
                                g.FillEllipse(dotBr, dotX, dotY, dotD, dotD);

                            Label(g, heroShort, ScaleFont(Theme.FontMicro, fsPct), cMuted, cHalo, 24, 6f, 44, 14, format);
                            Label(g, hero.CompactValueText, ScaleFont(Theme.FontMonoDisk, fsPct), cInk, cHalo, 23, 17f, 70, 22, format);
                            DrawTrace(g, Rect(88, 13, 68, 20), cTrace, cHalo, darkBackdrop, highContrast, cpuHistory, cpu);

                            if (!string.IsNullOrEmpty(awakeLabel) && pillBounds.Width >= Theme.S(200))
                            {
                                Label(g, "唤醒 " + awakeLabel, ScaleFont(Theme.FontSmall, fsPct), Fade(ink, collapsedAlpha), cHalo, 164, 12, 86, 22, format);
                            }
                        }

                        // Kora v2.4 §6.4: 1.5 DIP dashed LimeInk outline when Ctrl+Alt+L click-through is enabled
                        if (cfg.WidgetClickThrough && !highContrast)
                        {
                            float inset = Theme.Sf(4.5f);
                            var dashRect = new RectangleF(inset, inset, Math.Max(8f, pillBounds.Width - inset * 2f), Math.Max(8f, pillBounds.Height - inset * 2f));
                            float dashRad = Math.Max(Theme.Sf(6f), radius - inset);
                            using (GraphicsPath dp = Theme.CreateRoundedRect(dashRect, dashRad))
                            using (var dpen = new Pen(Fade(teal, collapsedAlpha * 0.85f), Theme.Sf(1.5f)))
                            {
                                dpen.DashStyle = DashStyle.Dash;
                                dpen.DashPattern = new float[] { 4f, 3f };
                                g.DrawPath(dpen, dp);
                            }
                        }
                    }

                    // --- 2. EXPANDED 3-PAGE LIQUID GLASS CONTROL CENTER ---
                    float expAlpha = Reveal(p, 0.38f, 0.96f);
                    if (expAlpha > 0.01f)
                    {
                        float drift = 6f * (1f - p);
                        Color eInk = Fade(ink, expAlpha);
                        Color eMuted = Fade(muted, expAlpha);
                        Color eHalo = Fade(halo, expAlpha);
                        Color eTeal = Fade(teal, expAlpha);
                        Color eAccent = Fade(accent, expAlpha);

                        // Top 3-Page Pill Switcher: [ 遥测 ]  [ 电量 ]  [ 工具 ]
                        DrawPageTabsBar(g, uiState, activePage, expAlpha, drift, darkBackdrop, highContrast, eInk, eMuted, eHalo, eAccent, format);

                        if (!highContrast)
                        {
                            DrawTaperedDivider(g, Theme.Sf(16f), Theme.Sf(38.5f + drift), Theme.Sf(340f), darkBackdrop, expAlpha);
                        }

                        if (activePage == 0)
                        {
                            DrawTelemetryPage(g, uiState, frame, cfg, alertPolicy, hero, heroInk, traceInk, paused, awakeLabel,
                                expAlpha, drift, darkBackdrop, highContrast, eInk, eMuted, eHalo, eTeal, pauseInk, cpuHistory, cpu, format);
                        }
                        else if (activePage == 1)
                        {
                            DrawBatteryPage(g, uiState, frame, cfg, expAlpha, drift, darkBackdrop, highContrast, eInk, eMuted, eHalo, eTeal, format);
                        }
                        else
                        {
                            DrawToolsPage(g, uiState, frame, cfg, paused, awakeLabel, expAlpha, drift, darkBackdrop, highContrast,
                                eInk, eMuted, eHalo, eTeal, eAccent, pauseInk, format);
                        }
                    }

                    // --- 3. TOP-RIGHT GLASS ORB CONTROLS (Tweaks & Hide) ---
                    if (!tweaksRect.IsEmpty && p > .82f)
                    {
                        float opacity = Reveal(p, .82f, 1f);
                        var tr = new RectangleF(tweaksRect.X, tweaksRect.Y, tweaksRect.Width, tweaksRect.Height);
                        if (hoverTweaks || tweaksOpen)
                        {
                            DrawGlassOrbHover(g, tr, opacity, tweaksOpen ? Theme.Accent : (darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42)),
                                tweaksOpen ? 68f : (darkBackdrop ? 46f : 32f), highContrast, ink);
                        }
                        DrawSlidersGlyph(g, tr, Fade(tweaksOpen ? teal : (hoverTweaks ? ink : muted), opacity), Fade(halo, opacity * 0.85f));
                    }
                    if (!closeRect.IsEmpty && p > .82f)
                    {
                        float opacity = Reveal(p, .82f, 1f);
                        var r = new RectangleF(closeRect.X, closeRect.Y, closeRect.Width, closeRect.Height);
                        if (hoverClose)
                        {
                            DrawGlassOrbHover(g, r, opacity, darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42),
                                darkBackdrop ? 46f : 32f, highContrast, ink);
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

        private static void DrawPageTabsBar(
            Graphics g, HudReadoutInteractionState uiState, int activePage, float alpha, float drift,
            bool darkBackdrop, bool highContrast, Color ink, Color muted, Color halo, Color accent, StringFormat format)
        {
            using (StringFormat centerFmt = (StringFormat)format.Clone())
            {
                centerFmt.Alignment = StringAlignment.Center;
                for (int i = 0; i < 3; i++)
                {
                    RectangleF tr = (uiState != null && !uiState.TabRects[i].IsEmpty)
                        ? new RectangleF(uiState.TabRects[i].X, uiState.TabRects[i].Y + Theme.Sf(drift), uiState.TabRects[i].Width, uiState.TabRects[i].Height)
                        : Rect(16 + i * 54, 10 + drift, 48, 22);

                    bool active = (i == activePage);
                    bool hovered = (uiState != null && uiState.HoverTab == i);
                    if (active || hovered)
                    {
                        // Kora v2.4 §1.2: Active glass tab fills solid high-contrast GlassText with inverted ink
                        Color fill = active
                            ? Color.FromArgb((int)Math.Round(alpha * 242f), darkBackdrop ? Color.FromArgb(246, 244, 238) : Color.FromArgb(23, 22, 15))
                            : Color.FromArgb((int)Math.Round(alpha * (darkBackdrop ? 32f : 22f)), darkBackdrop ? Color.White : Color.FromArgb(23, 22, 15));
                        using (GraphicsPath gp = Theme.CreateRoundedRect(tr, tr.Height * 0.5f))
                        using (var br = new SolidBrush(fill))
                        {
                            g.FillPath(br, gp);
                        }
                    }

                    Color tCol = active
                        ? Color.FromArgb((int)Math.Round(alpha * 255f), darkBackdrop ? Color.FromArgb(15, 14, 12) : Color.FromArgb(255, 255, 255))
                        : (hovered ? ink : muted);
                    Font tFont = active ? Theme.FontBodyMedium : Theme.FontMicro;
                    if (!active && !halo.IsEmpty && halo.A > 2)
                    {
                        using (var hb = new SolidBrush(Fade(halo, 0.75f)))
                            g.DrawString(TabLabels[i], tFont, hb, new RectangleF(tr.X, tr.Y + Theme.Sf(0.7f), tr.Width, tr.Height), centerFmt);
                    }
                    using (var tb = new SolidBrush(tCol))
                        g.DrawString(TabLabels[i], tFont, tb, tr, centerFmt);
                }
            }
        }

        private static void DrawTelemetryPage(
            Graphics g, HudReadoutInteractionState uiState, MonitorTelemetryFrame frame, HudDisplayConfig cfg, AlertPolicy alertPolicy,
            MetricReading hero, Color heroInk, Color traceInk, bool paused, string awakeLabel,
            float alpha, float drift, bool darkBackdrop, bool highContrast,
            Color ink, Color muted, Color halo, Color teal, Color pauseInk,
            IList<double> cpuHistory, double? cpu, StringFormat format)
        {
            int fsPct = cfg != null ? cfg.FontScalePercent : 100;
            int hoverCol = uiState != null ? uiState.HoverDotColumn : -1;

            // Resolve scrubbed historical CPU sample when pointer hovers the 4x4 dot-matrix
            string heroTitle = (cfg != null ? cfg.ResolveShortLabel(cfg.HudHeroMetric, hero.Label) : hero.Label) + (paused ? " · 暂停" : "");
            string heroVal = hero.CompactValueText;
            Color heroCol = Fade(heroInk, alpha);
            Color heroTitleCol = paused ? Fade(pauseInk, alpha) : muted;

            if (hoverCol >= 0 && hoverCol < 16 && cpuHistory != null && cpuHistory.Count > 0)
            {
                int srcIdx = cpuHistory.Count - 16 + hoverCol;
                if (srcIdx >= 0 && srcIdx < cpuHistory.Count && Valid(cpuHistory[srcIdx]))
                {
                    string ts = (frame != null && frame.TimeHistory != null && srcIdx < frame.TimeHistory.Count && !string.IsNullOrEmpty(frame.TimeHistory[srcIdx]))
                        ? frame.TimeHistory[srcIdx]
                        : ("-" + ((15 - hoverCol) * 1.5).ToString("0", CultureInfo.InvariantCulture) + "s");
                    heroTitle = "回溯 " + ts;
                    heroVal = ((int)Math.Round(cpuHistory[srcIdx])).ToString(CultureInfo.InvariantCulture) + "%";
                    heroCol = teal;
                    heroTitleCol = teal;
                }
            }

            // Row 1 (y = 44..102): Hero Metric + Interactive 4x4 Dot-Matrix Trend + Secondary Metric
            Label(g, heroTitle, ScaleFont(Theme.FontMicro, fsPct), heroTitleCol, halo, 18, 45 + drift, 108, 15, format);
            Label(g, heroVal, ScaleFont(Theme.FontMonoHero, fsPct), heroCol, halo, 17, 61 + drift, 94, 34, format);

            // 4x4 Vertical Dot-Matrix Telemetry Sparkline with Hover Scrubbing
            DrawDotMatrixTrend(g, Rect(116, 49 + drift, 140, 44), Fade(traceInk, alpha), darkBackdrop, highContrast, cpuHistory, cpu, hoverCol);

            MetricReading sec = MonitorMetricCatalog.Evaluate(cfg.HudSecondaryMetric, frame, alertPolicy);
            Color secCol = highContrast ? ink : Fade(MonitorMetricCatalog.PickSeverityColor(sec.Severity, ink, darkBackdrop), alpha);
            string secTitle = cfg != null ? cfg.ResolveShortLabel(cfg.HudSecondaryMetric, sec.Label) : sec.Label;
            Label(g, secTitle, ScaleFont(Theme.FontMicro, fsPct), muted, halo, 268, 45 + drift, 86, 15, format);
            Label(g, sec.CompactValueText, ScaleFont(Theme.FontMonoHero, fsPct), secCol, halo, 267, 61 + drift, 88, 34, format);

            if (!highContrast)
            {
                DrawTaperedDivider(g, Theme.Sf(16f), Theme.Sf(105.5f + drift), Theme.Sf(340f), darkBackdrop, alpha);
            }

            // Row 2 (y = 112..156): 4 Customizable Metric Slots
            int[] slotX = new int[] { 18, 106, 194, 280 };
            int[] slotW = new int[] { 84, 84, 82, 76 };
            for (int i = 0; i < 4; i++)
            {
                MonitorMetricId mid = (cfg.HudDetailMetrics != null && i < cfg.HudDetailMetrics.Length)
                    ? cfg.HudDetailMetrics[i]
                    : MonitorMetricId.NetDown;
                MetricReading rd = MonitorMetricCatalog.Evaluate(mid, frame, alertPolicy);
                Color mCol = highContrast ? ink : Fade(MonitorMetricCatalog.PickSeverityColor(rd.Severity, ink, darkBackdrop), alpha);
                string slotLbl = cfg != null ? cfg.ResolveShortLabel(mid, rd.Label) : rd.Label;
                Label(g, slotLbl, ScaleFont(Theme.FontMicro, fsPct), muted, halo, slotX[i], 113 + drift, slotW[i], 15, format);
                Label(g, rd.ValueText, ScaleFont(Theme.FontMonoBody, fsPct), mCol, halo, slotX[i], 130 + drift, slotW[i], 20, format);
            }
        }

        private static void DrawBatteryPage(
            Graphics g, HudReadoutInteractionState uiState, MonitorTelemetryFrame frame, HudDisplayConfig cfg, float alpha, float drift,
            bool darkBackdrop, bool highContrast, Color ink, Color muted, Color halo, Color teal, StringFormat format)
        {
            int fsPct = cfg != null ? cfg.FontScalePercent : 100;
            var btList = new List<BluetoothPeripheralInfo>();
            if (frame != null && frame.Bluetooth != null && frame.Bluetooth.Devices != null)
            {
                for (int i = 0; i < frame.Bluetooth.Devices.Count && btList.Count < 3; i++)
                {
                    BluetoothPeripheralInfo b = frame.Bluetooth.Devices[i];
                    if (b != null && b.IsConnected) btList.Add(b);
                }
            }
            if (uiState != null)
            {
                for (int k = 0; k < 3; k++) uiState.BtRowKeys[k] = k < btList.Count ? (btList[k].Key ?? "") : "";
            }

            float curY = 47f + drift;
            if (btList.Count == 0)
            {
                Label(g, "蓝牙无线外设电量", ScaleFont(Theme.FontBodyMedium, fsPct), ink, halo, 18, curY + 8, 220, 20, format);
                Label(g, "当前未检测到支持电量上报的已连接蓝牙外设", ScaleFont(Theme.FontSmall, fsPct), muted, halo, 18, curY + 32, 336, 20, format);
            }
            else
            {
                for (int i = 0; i < btList.Count; i++)
                {
                    BluetoothPeripheralInfo bt = btList[i];
                    float rowY = curY + i * 27f;
                    bool hovered = (uiState != null && uiState.HoverBtRow == i);
                    if (hovered)
                    {
                        RectangleF hrr = Rect(12, rowY - 2f, 348, 24);
                        using (GraphicsPath hp = Theme.CreateRoundedRect(hrr, Theme.Sf(6f)))
                        using (var hbr = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * (darkBackdrop ? 36f : 24f)), darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42))))
                        {
                            g.FillPath(hbr, hp);
                        }
                    }

                    int pct = bt.BatteryPercent ?? -1;
                    Color barCol = pct < 0 ? muted : (pct <= 20 ? Theme.Red : (pct <= 40 ? Theme.Amber : Theme.Emerald));
                    barCol = Fade(barCol, alpha);

                    Label(g, bt.Name, ScaleFont(Theme.FontSmall, fsPct), ink, halo, 18, rowY, 154, 20, format);

                    // Sleek capsule battery bar
                    RectangleF track = Rect(178, rowY + 6f, 110, 8);
                    using (GraphicsPath tp = Theme.CreateRoundedRect(track, track.Height * 0.5f))
                    using (var tb = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * (darkBackdrop ? 38f : 28f)), darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42))))
                    {
                        g.FillPath(tb, tp);
                    }
                    if (pct > 0)
                    {
                        float fw = Math.Max(track.Height, track.Width * Math.Min(100, pct) / 100f);
                        using (GraphicsPath fp = Theme.CreateRoundedRect(new RectangleF(track.X, track.Y, fw, track.Height), track.Height * 0.5f))
                        using (var fb = new SolidBrush(barCol))
                        {
                            g.FillPath(fb, fp);
                        }
                    }

                    string pctText = pct >= 0 ? ((bt.IsCharging ? "⚡" : "") + pct + "%") : "已连";
                    using (StringFormat rightFmt = (StringFormat)format.Clone())
                    {
                        rightFmt.Alignment = StringAlignment.Far;
                        Label(g, hovered ? (pctText + " ›") : pctText, ScaleFont(Theme.FontMonoSmall, fsPct), hovered ? teal : barCol, halo, 294, rowY, 60, 20, rightFmt);
                    }
                }
            }

            if (!highContrast)
            {
                DrawTaperedDivider(g, Theme.Sf(16f), Theme.Sf(130.5f + drift), Theme.Sf(340f), darkBackdrop, alpha);
            }

            // Bottom summary: System power + USB connected count
            MetricReading sysBat = MonitorMetricCatalog.Evaluate(MonitorMetricId.Battery, frame, null);
            string sysText = sysBat.HasValue ? ("本机电量 " + sysBat.ValueText) : "交流电源供电";
            int usbCnt = frame != null ? frame.ConnectedUsb : 0;
            Label(g, sysText, ScaleFont(Theme.FontSmall, fsPct), ink, halo, 18, 136 + drift, 180, 20, format);
            using (StringFormat rightFmt = (StringFormat)format.Clone())
            {
                rightFmt.Alignment = StringAlignment.Far;
                Label(g, "USB 已连接 " + usbCnt + " 台", ScaleFont(Theme.FontMonoMicro, fsPct), teal, halo, 204, 136 + drift, 150, 20, rightFmt);
            }
        }

        private static void DrawToolsPage(
            Graphics g, HudReadoutInteractionState uiState, MonitorTelemetryFrame frame, HudDisplayConfig cfg,
            bool paused, string awakeLabel, float alpha, float drift, bool darkBackdrop, bool highContrast,
            Color ink, Color muted, Color halo, Color teal, Color accent, Color pauseInk, StringFormat format)
        {
            int fsPct = cfg != null ? cfg.FontScalePercent : 100;
            // Row 1 (y = 46..74): 3 interactive glass pills: [暂停/继续] [唤醒] [贴边收纳]
            Rectangle pauseRect = (uiState != null && !uiState.PausePillRect.IsEmpty)
                ? uiState.PausePillRect : Rectangle.Round(Rect(18, 46, 104, 26));
            DrawGlassActionPill(g, pauseRect,
                drift, paused ? "继续监控" : "暂停监控", paused, uiState != null && uiState.HoverPausePill,
                paused ? Fade(pauseInk, alpha) : ink, darkBackdrop, highContrast, alpha, halo, format);

            bool awakeOn = !string.IsNullOrEmpty(awakeLabel);
            Rectangle awakeRect = (uiState != null && !uiState.AwakePillRect.IsEmpty)
                ? uiState.AwakePillRect : Rectangle.Round(Rect(130, 46, 110, 26));
            DrawGlassActionPill(g, awakeRect,
                drift, awakeOn ? ("唤醒 " + awakeLabel) : "保持唤醒", awakeOn, uiState != null && uiState.HoverAwakePill,
                awakeOn ? teal : ink, darkBackdrop, highContrast, alpha, halo, format);

            bool edgeHide = cfg != null && cfg.HudEdgeAutoHide;
            Rectangle edgeRect = (uiState != null && !uiState.EdgePillRect.IsEmpty)
                ? uiState.EdgePillRect : Rectangle.Round(Rect(248, 46, 106, 26));
            DrawGlassActionPill(g, edgeRect,
                drift, edgeHide ? "贴边: 收纳" : "贴边: 常显", edgeHide, uiState != null && uiState.HoverEdgePill,
                edgeHide ? accent : ink, darkBackdrop, highContrast, alpha, halo, format);

            // Kippe Fold Progress Motion waveform (08-kippe-progress-motion)
            if (uiState != null && uiState.KippeFold != null)
            {
                uiState.KippeFold.Draw(g, Rect(18, 78 + drift, 336, 14), Fade(teal, alpha * 0.9f), Fade(pauseInk, alpha * 0.95f));
            }
            else if (!highContrast)
            {
                DrawTaperedDivider(g, Theme.Sf(16f), Theme.Sf(86f + drift), Theme.Sf(340f), darkBackdrop, alpha);
            }

            // Bottom section (y = 95..158): Up to 6 clickable clipboard entries (paged 2 per view cleanly)
            IList<ClipboardHistoryEntry> clips = frame != null ? frame.RecentClipboard : null;
            int totalClips = clips != null ? Math.Min(6, clips.Count) : 0;
            int totalPages = Math.Max(1, (totalClips + 1) / 2);
            int clipPage = uiState != null ? Math.Max(0, Math.Min(totalPages - 1, uiState.ClipPage)) : 0;
            if (uiState != null) uiState.ClipPage = clipPage;

            string clipHeader = (uiState != null && !string.IsNullOrEmpty(uiState.CopiedFeedback))
                ? ("剪贴板 · " + uiState.CopiedFeedback)
                : "最近剪贴板（单击复制）";
            Label(g, clipHeader, ScaleFont(Theme.FontMicro, fsPct),
                (uiState != null && !string.IsNullOrEmpty(uiState.CopiedFeedback)) ? teal : muted,
                halo, 18, 95 + drift, 240, 15, format);

            if (totalPages > 1)
            {
                Rectangle prevR = (uiState != null && !uiState.ClipPrevRect.IsEmpty)
                    ? uiState.ClipPrevRect : Rectangle.Round(Rect(284, 93, 20, 18));
                Rectangle nextR = (uiState != null && !uiState.ClipNextRect.IsEmpty)
                    ? uiState.ClipNextRect : Rectangle.Round(Rect(334, 93, 20, 18));
                using (StringFormat cf = (StringFormat)format.Clone())
                {
                    cf.Alignment = StringAlignment.Center;
                    Color pCol = (uiState != null && uiState.HoverClipPrev) ? ink : muted;
                    Color nCol = (uiState != null && uiState.HoverClipNext) ? ink : muted;
                    using (var pb = new SolidBrush(pCol))
                        g.DrawString("‹", Theme.FontSmall, pb, new RectangleF(prevR.X, prevR.Y + Theme.Sf(drift), prevR.Width, prevR.Height), cf);
                    Label(g, (clipPage + 1) + "/" + totalPages, Theme.FontMicro, muted, halo, 304, 95 + drift, 30, 15, cf);
                    using (var nb = new SolidBrush(nCol))
                        g.DrawString("›", Theme.FontSmall, nb, new RectangleF(nextR.X, nextR.Y + Theme.Sf(drift), nextR.Width, nextR.Height), cf);
                }
            }

            if (totalClips == 0)
            {
                Label(g, "暂无剪贴板记录", ScaleFont(Theme.FontSmall, fsPct), muted, halo, 18, 118 + drift, 336, 22, format);
            }
            else
            {
                int startIdx = clipPage * 2;
                int visibleCount = Math.Min(2, totalClips - startIdx);
                for (int i = 0; i < visibleCount; i++)
                {
                    int entryIdx = startIdx + i;
                    ClipboardHistoryEntry entry = clips[entryIdx];
                    RectangleF rr = (uiState != null && !uiState.ClipRowRects[i].IsEmpty)
                        ? new RectangleF(uiState.ClipRowRects[i].X, uiState.ClipRowRects[i].Y + Theme.Sf(drift), uiState.ClipRowRects[i].Width, uiState.ClipRowRects[i].Height)
                        : Rect(16, 113 + i * 22 + drift, 340, 20);

                    bool hovered = (uiState != null && uiState.HoverClipRow == i);
                    if (hovered)
                    {
                        using (GraphicsPath rp = Theme.CreateRoundedRect(rr, Theme.Sf(5f)))
                        using (var br = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * (darkBackdrop ? 38f : 26f)), darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42))))
                        {
                            g.FillPath(br, rp);
                        }
                    }

                    string preview = (entry.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    if (preview.Length > 42) preview = preview.Substring(0, 42) + "…";
                    Label(g, (entryIdx + 1) + ". " + preview, ScaleFont(Theme.FontSmall, fsPct), hovered ? ink : muted, halo,
                        rr.X / Math.Max(1f, Theme.DpiScale) + 6f, rr.Y / Math.Max(1f, Theme.DpiScale),
                        rr.Width / Math.Max(1f, Theme.DpiScale) - 12f, rr.Height / Math.Max(1f, Theme.DpiScale), format);
                }
            }
        }

        private static void DrawGlassActionPill(
            Graphics g, Rectangle rect, float driftDip, string text, bool active, bool hovered,
            Color ink, bool darkBackdrop, bool highContrast, float alpha, Color halo, StringFormat format)
        {
            if (rect.IsEmpty) return;
            var rf = new RectangleF(rect.X, rect.Y + Theme.Sf(driftDip), rect.Width, rect.Height);
            // Kora v2.4 §6.3: Active tool pills fill solid Acid Lime (#CDF23C) with crisp OnLime dark text
            Color fillCol = active
                ? Color.FromArgb((int)Math.Round(alpha * 242f), Theme.Lime)
                : Color.FromArgb((int)Math.Round(alpha * (hovered ? (darkBackdrop ? 42f : 32f) : (darkBackdrop ? 22f : 16f))),
                    darkBackdrop ? Color.White : Color.FromArgb(23, 22, 15));
            using (GraphicsPath gp = Theme.CreateRoundedRect(rf, rf.Height * 0.5f))
            using (var br = new SolidBrush(fillCol))
            {
                g.FillPath(br, gp);
                if (!active && !highContrast)
                {
                    using (var pen = new Pen(Color.FromArgb((int)Math.Round(alpha * 36f), darkBackdrop ? Color.White : Color.FromArgb(23, 22, 15)), 1f))
                        g.DrawPath(pen, gp);
                }
            }
            using (StringFormat centerFmt = (StringFormat)format.Clone())
            {
                centerFmt.Alignment = StringAlignment.Center;
                Color labelInk = active ? Color.FromArgb((int)Math.Round(alpha * 255f), Theme.OnLime) : ink;
                if (!active && !halo.IsEmpty && halo.A > 2)
                {
                    using (var hb = new SolidBrush(Fade(halo, 0.7f)))
                        g.DrawString(text, Theme.FontMicro, hb, new RectangleF(rf.X, rf.Y + Theme.Sf(0.7f), rf.Width, rf.Height), centerFmt);
                }
                using (var tb = new SolidBrush(labelInk))
                    g.DrawString(text, active ? Theme.FontBodyMedium : Theme.FontMicro, tb, rf, centerFmt);
            }
        }

        private static void DrawDotMatrixTrend(
            Graphics g, RectangleF area, Color ink, bool darkBackdrop, bool highContrast,
            IList<double> history, double? current, int hoverCol)
        {
            int cols = 16;
            int rows = 6;
            float stepX = area.Width / Math.Max(1, cols);
            float stepY = area.Height / Math.Max(1, rows);
            float dotSize = Math.Max(2.2f, Math.Min(Theme.Sf(4f), Math.Min(stepX, stepY) * 0.56f));

            int end = history != null ? history.Count : 0;
            double ceiling = 25.0;
            for (int i = Math.Max(0, end - cols); i < end; i++)
                if (Valid(history[i])) ceiling = Math.Max(ceiling, Math.Min(100.0, Math.Ceiling(history[i] / 25.0) * 25.0));
            if (end == 0 && current.HasValue && Valid(current.Value))
                ceiling = Math.Max(ceiling, Math.Min(100.0, Math.Ceiling(current.Value / 25.0) * 25.0));

            Color dimDot = Color.FromArgb(darkBackdrop ? 32 : 24, darkBackdrop ? Color.White : Color.FromArgb(15, 23, 42));
            bool scrubbing = (hoverCol >= 0 && hoverCol < cols);

            if (scrubbing)
            {
                float cursorX = area.X + hoverCol * stepX + stepX * 0.5f;
                using (var cPen = new Pen(Fade(ink, 0.55f), Math.Max(1f, Theme.Sf(1f))))
                {
                    cPen.DashPattern = new float[] { 2f, 2f };
                    g.DrawLine(cPen, cursorX, area.Y, cursorX, area.Bottom);
                }
            }

            for (int c = 0; c < cols; c++)
            {
                int srcIdx = end - cols + c;
                double val = (srcIdx >= 0 && srcIdx < end && Valid(history[srcIdx]))
                    ? history[srcIdx]
                    : ((c == cols - 1 && current.HasValue && Valid(current.Value)) ? current.Value : 0.0);
                int litRows = (int)Math.Round((Math.Max(0.0, Math.Min(ceiling, val)) / ceiling) * rows);
                if (val > 0.5 && litRows < 1) litRows = 1;

                bool isFocused = scrubbing && (c == hoverCol);
                float colAtten = scrubbing ? (isFocused ? 1.0f : 0.45f) : 1.0f;

                float cx = area.X + c * stepX + (stepX - dotSize) * 0.5f;
                for (int r = 0; r < rows; r++)
                {
                    int fromBottom = rows - 1 - r;
                    float cy = area.Y + r * stepY + (stepY - dotSize) * 0.5f;
                    if (fromBottom < litRows)
                    {
                        float decay = 0.42f + 0.58f * ((fromBottom + 1f) / Math.Max(1f, litRows));
                        float recency = isFocused ? 1.0f : (0.65f + 0.35f * (c / (float)(cols - 1)));
                        Color col = Fade(ink, Math.Min(1f, decay * recency * colAtten));
                        float d = dotSize * (0.78f + 0.22f * decay) * (isFocused ? 1.15f : 1.0f);
                        using (var br = new SolidBrush(col))
                            g.FillEllipse(br, cx + (dotSize - d) * 0.5f, cy + (dotSize - d) * 0.5f, d, d);
                    }
                    else if (!highContrast)
                    {
                        using (var br = new SolidBrush(dimDot))
                            g.FillEllipse(br, cx + dotSize * 0.2f, cy + dotSize * 0.2f, dotSize * 0.6f, dotSize * 0.6f);
                    }
                }
            }
        }

        private static void DrawGlassOrbHover(Graphics g, RectangleF r, float opacity, Color orbColor, float orbAlpha, bool highContrast, Color hcInk)
        {
            if (highContrast)
            {
                using (Brush fill = new SolidBrush(Fade(hcInk, opacity * .18f))) g.FillEllipse(fill, r);
                return;
            }
            using (Brush fill = new SolidBrush(Color.FromArgb((int)Math.Round(opacity * orbAlpha), orbColor)))
                g.FillEllipse(fill, r);
            using (Pen glint = new Pen(Color.FromArgb((int)Math.Round(opacity * 135f), 255, 255, 255), Theme.Sf(0.9f)))
            {
                glint.StartCap = glint.EndCap = LineCap.Round;
                g.DrawArc(glint, r.X + 0.9f, r.Y + 0.9f, r.Width - 1.8f, r.Height - 1.8f, 200f, 92f);
            }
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
            int peak = (int)Math.Round(opacity * (darkBackdrop ? 34f : 26f));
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

        private static bool Valid(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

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
