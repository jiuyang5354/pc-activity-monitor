using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal enum IconKind
    {
        None,
        LogoMark,
        Home,
        PcWorkstation,
        Cpu,
        Memory,
        Disk,
        Network,
        Usb,
        Process,
        Timeline,
        Clock,
        Search,
        Refresh,
        Pause,
        Play,
        Copy,
        Check,
        Clear,
        Close,
        SortAsc,
        SortDesc,
        UsbIn,
        UsbOut,
        ProcStart,
        ProcExit,
        Mouse,
        Keyboard,
        Hub,
        Storage,
        Audio,
        Camera,
        Wireless,
        Sun,
        Moon,
        ChevronRight,
        Export,
        Alert,
        Battery,
        Clipboard,
        Display,
        FolderOpen,
        Pin,
        Hud,
        SidebarCollapse,
        SidebarExpand
    }

    internal static class Theme
    {
        // Dynamic Meso Light / Dark Palette Tokens
        public static bool IsDark { get; private set; }
        public static event EventHandler ThemeChanged;

        public static Color Chrome;
        public static Color Canvas;
        public static Color Well;
        public static Color Card;
        public static Color CardSurface;
        public static Color Raised;
        public static Color RaisedHover;
        public static Color SelectedRow;
        public static Color RowHover;
        public static Color Field;
        public static Color Picked;
        public static Color Hairline;
        public static Color HairlineStrong;
        public static Color GutterBg;
        public static Color Crosshair;
        public static Color TopHighlight;
        public static Color DotGrid;

        public static Color TextPrimary;
        public static Color TextSecondary;
        public static Color TextMuted;

        public static Color Accent;
        public static Color AccentBright;
        public static Color AccentSoft;
        public static Color AccentDim;
        public static Color AccentFill;
        public static Color AccentBorder;

        public static Color Emerald;
        public static Color EmeraldFill;
        public static Color EmeraldBorder;

        public static Color Amber;
        public static Color AmberFill;
        public static Color AmberBorder;

        public static Color Red;
        public static Color RedFill;
        public static Color RedBorder;

        // Kora v2.4 Warm Bento + 2-Accent System (Acid Lime + Signal Orange)
        public static Color Lime;
        public static Color OnLime;
        public static Color LimeInk;
        public static Color LimeSoft;
        public static Color LimeArea;
        public static Color Signal;
        public static Color OnSignal;
        public static Color SignalSoft;
        public static Color TileHover;
        public static Color GlassTint;

        public static Color MutedFill;
        public static Color MutedBorder;

        public static Color WireNormal;
        public static Color WireSlow;

        // Typography
        public static float DpiScale { get; private set; }
        public static readonly string UiFamily = ResolveUiFamily();
        public static readonly string MonoFamily = ResolveMonoFamily();
        public static readonly string NumberFamily = ResolveNumberFamily();

        public static Font FontDisplay { get; private set; }
        public static Font FontPageConclusion { get; private set; }
        public static Font FontNumberHero { get; private set; }
        public static Font FontNumberLarge { get; private set; }
        public static Font FontNumberMedium { get; private set; }
        public static Font FontAppTitle { get; private set; }
        public static Font FontCardTitle { get; private set; }
        public static Font FontSection { get; private set; }
        public static Font FontBody { get; private set; }
        public static Font FontBodyMedium { get; private set; }
        public static Font FontSmall { get; private set; }
        public static Font FontMicro { get; private set; }

        public static Font FontMonoHero { get; private set; }
        public static Font FontMonoDisk { get; private set; }
        public static Font FontMonoBody { get; private set; }
        public static Font FontMonoSmall { get; private set; }
        public static Font FontMonoMicro { get; private set; }

        private static Font[] _monoHeadlineSteps;

        static Theme()
        {
            DpiScale = ResolveDpiScale();
            RebuildFonts();
            ApplyMode(false);
        }

        public static bool UpdateDpiScale(float newScale)
        {
            float clamped = newScale < 0.75f ? 0.75f : (newScale > 3.5f ? 3.5f : newScale);
            if (Math.Abs(clamped - DpiScale) <= 0.01f) return false;
            DpiScale = clamped;
            RebuildFonts();
            if (ThemeChanged != null) ThemeChanged(null, EventArgs.Empty);
            return true;
        }

        private static Font MakeFont(string family, float ptSize, FontStyle style)
        {
            float px = Math.Max(6f, ptSize * (96f / 72f) * DpiScale);
            bool isMono = string.Equals(family, MonoFamily, StringComparison.OrdinalIgnoreCase);
            string[] candidates = isMono
                ? new string[] { family, "Consolas", "Courier New", "Segoe UI" }
                : new string[] { family, "Microsoft YaHei", "Segoe UI", "SimSun" };

            for (int i = 0; i < candidates.Length; i++)
            {
                string cand = candidates[i];
                if (string.IsNullOrEmpty(cand)) continue;
                Font created = TryCreateFont(cand, px, style);
                if (created != null) return created;
            }

            try
            {
                FontFamily generic = isMono ? FontFamily.GenericMonospace : FontFamily.GenericSansSerif;
                FontStyle safeStyle = generic.IsStyleAvailable(style) ? style : FontStyle.Regular;
                return new Font(generic, px, safeStyle, GraphicsUnit.Pixel);
            }
            catch (Exception)
            {
                return new Font(SystemFonts.DefaultFont.FontFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
            }
        }

        private static Font TryCreateFont(string familyName, float px, FontStyle style)
        {
            try
            {
                using (var ff = new FontFamily(familyName))
                {
                    if (ff.IsStyleAvailable(style))
                        return new Font(ff, px, style, GraphicsUnit.Pixel);
                    if (style != FontStyle.Regular && ff.IsStyleAvailable(FontStyle.Regular))
                        return new Font(ff, px, FontStyle.Regular, GraphicsUnit.Pixel);
                }
            }
            catch (Exception) { }
            return null;
        }

        private static void RebuildFonts()
        {
            // Swap references atomically without eagerly disposing previous fonts so any
            // in-flight paint frames or Control.Font references remain valid until GC.
            FontDisplay = MakeFont(UiFamily, 15.5f, FontStyle.Bold);
            FontPageConclusion = MakeFont(UiFamily, 16.5f, FontStyle.Bold);
            FontNumberHero = MakeFont(NumberFamily, 30f, FontStyle.Bold);
            FontNumberLarge = MakeFont(NumberFamily, 21f, FontStyle.Bold);
            FontNumberMedium = MakeFont(NumberFamily, 15.5f, FontStyle.Bold);
            FontAppTitle = MakeFont(UiFamily, 12.5f, FontStyle.Bold);
            FontCardTitle = MakeFont(UiFamily, 9.5f, FontStyle.Regular);
            FontSection = MakeFont(UiFamily, 10.5f, FontStyle.Bold);
            FontBody = MakeFont(UiFamily, 9f, FontStyle.Regular);
            FontBodyMedium = MakeFont(UiFamily, 9f, FontStyle.Bold);
            FontSmall = MakeFont(UiFamily, 8.25f, FontStyle.Regular);
            FontMicro = MakeFont(UiFamily, 7.5f, FontStyle.Regular);

            FontMonoHero = MakeFont(MonoFamily, 17f, FontStyle.Bold);
            FontMonoDisk = MakeFont(MonoFamily, 12.5f, FontStyle.Bold);
            FontMonoBody = MakeFont(MonoFamily, 9f, FontStyle.Regular);
            FontMonoSmall = MakeFont(MonoFamily, 8.25f, FontStyle.Regular);
            FontMonoMicro = MakeFont(MonoFamily, 7.5f, FontStyle.Regular);

            _monoHeadlineSteps = new Font[]
            {
                FontMonoHero,
                MakeFont(MonoFamily, 14.5f, FontStyle.Bold),
                FontMonoDisk,
                MakeFont(MonoFamily, 11f, FontStyle.Bold),
                MakeFont(MonoFamily, 9.75f, FontStyle.Bold),
                MakeFont(MonoFamily, 8.75f, FontStyle.Bold),
                MakeFont(MonoFamily, 7.75f, FontStyle.Bold),
                MakeFont(MonoFamily, 7f, FontStyle.Bold)
            };
        }

        public static Font PickFittedMonoHeadlineFont(Graphics g, string text, float maxWidth, bool dualSeries)
        {
            Font[] steps = _monoHeadlineSteps;
            if (steps == null || steps.Length == 0) return dualSeries ? FontMonoDisk : FontMonoHero;
            int startIdx = dualSeries ? 2 : 0;
            if (startIdx >= steps.Length) startIdx = steps.Length - 1;
            if (g == null || string.IsNullOrEmpty(text) || maxWidth <= 0f) return steps[startIdx];

            using (var fmt = StringFormat.GenericTypographic)
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                for (int i = startIdx; i < steps.Length; i++)
                {
                    Font candidate = steps[i];
                    float measured = g.MeasureString(text, candidate, PointF.Empty, fmt).Width * 1.04f;
                    if (measured <= maxWidth) return candidate;
                }
            }
            return steps[steps.Length - 1];
        }

        public static void ApplyMode(bool dark)
        {
            IsDark = dark;
            if (!dark)
            {
                // Kora v2.4 Warm Stone Bento Light Mode (Strictly 2-Accent: Acid Lime + Signal Orange)
                Chrome = Color.FromArgb(246, 244, 239);         // #F6F4EF (Warm Stone sidebar & window)
                Canvas = Color.FromArgb(246, 244, 239);         // #F6F4EF (Warm Stone Bento canvas)
                Well = Color.FromArgb(239, 236, 229);           // #EFECE5 (TileInner / pill track)
                Card = Color.FromArgb(255, 255, 255);           // #FFFFFF
                CardSurface = Color.FromArgb(255, 255, 255);    // #FFFFFF (Crisp Bento tile)
                Raised = Color.FromArgb(255, 255, 255);         // #FFFFFF
                RaisedHover = Color.FromArgb(228, 224, 214);    // #E4E0D6 (Hover)
                TileHover = Color.FromArgb(248, 247, 243);      // #F8F7F3
                SelectedRow = Color.FromArgb(239, 236, 229);    // #EFECE5
                RowHover = Color.FromArgb(244, 241, 235);       // #F4F1EB
                Field = Color.FromArgb(239, 236, 229);          // #EFECE5
                Picked = Color.FromArgb(228, 224, 214);         // #E4E0D6
                Hairline = Color.FromArgb(230, 226, 217);       // #E6E2D9 (Divider)
                HairlineStrong = Color.FromArgb(209, 204, 193); // #D1CCC1
                GutterBg = Color.FromArgb(246, 244, 239);       // #F6F4EF
                Crosshair = Color.FromArgb(182, 177, 166);      // #B6B1A6
                TopHighlight = Color.FromArgb(0, 255, 255, 255);
                DotGrid = Color.FromArgb(222, 218, 209);        // #DEDAD1

                TextPrimary = Color.FromArgb(23, 22, 15);       // #17160F
                TextSecondary = Color.FromArgb(94, 90, 80);     // #5E5A50
                TextMuted = Color.FromArgb(115, 111, 101);      // #736F65 (AA on alabaster)

                Lime = Color.FromArgb(205, 242, 60);            // #CDF23C (Solid fills / primary CTA / active tiles)
                OnLime = Color.FromArgb(21, 23, 5);             // #151705
                LimeInk = Color.FromArgb(92, 124, 0);           // #5C7C00 (High-contrast olive-lime ink on white)
                LimeSoft = Color.FromArgb(31, 124, 160, 0);     // rgba(124,160,0,.12)
                LimeArea = Color.FromArgb(22, 124, 160, 0);     // rgba(124,160,0,.085)

                Signal = Color.FromArgb(232, 84, 15);           // #E8540F (Signal Orange)
                OnSignal = Color.FromArgb(255, 255, 255);       // #FFFFFF
                SignalSoft = Color.FromArgb(36, 232, 84, 15);

                GlassTint = Color.FromArgb(250, 249, 245);

                Accent = LimeInk;                               // #5C7C00
                AccentBright = Color.FromArgb(124, 166, 0);     // #7CA600
                AccentSoft = Color.FromArgb(242, 248, 220);     // #F2F8DC
                AccentDim = Color.FromArgb(205, 242, 60);       // #CDF23C
                AccentFill = LimeSoft;
                AccentBorder = Color.FromArgb(78, 92, 124, 0);

                Emerald = LimeInk;                              // #5C7C00
                EmeraldFill = LimeSoft;
                EmeraldBorder = Color.FromArgb(78, 92, 124, 0);

                Amber = Signal;                                 // #E8540F
                AmberFill = SignalSoft;
                AmberBorder = Color.FromArgb(84, 232, 84, 15);

                Red = Signal;                                   // #E8540F (Unified Signal Orange)
                RedFill = SignalSoft;
                RedBorder = Color.FromArgb(96, 232, 84, 15);

                MutedFill = Color.FromArgb(18, 23, 22, 15);
                MutedBorder = Color.FromArgb(40, 23, 22, 15);

                WireNormal = Color.FromArgb(209, 204, 193);     // #D1CCC1
                WireSlow = Signal;                              // #E8540F
            }
            else
            {
                // Kora v2.4 Warm Charcoal Bento Dark Mode (Strictly 2-Accent: Acid Lime + Signal Orange)
                Chrome = Color.FromArgb(15, 14, 12);            // #0F0E0C (Warm Charcoal window & sidebar)
                Canvas = Color.FromArgb(15, 14, 12);            // #0F0E0C (Warm Charcoal Bento canvas)
                Well = Color.FromArgb(38, 36, 31);              // #26241F (TileInner / pill track)
                Card = Color.FromArgb(27, 26, 23);              // #1B1A17 (Bento tile)
                CardSurface = Color.FromArgb(27, 26, 23);       // #1B1A17 (Bento tile)
                Raised = Color.FromArgb(38, 36, 31);            // #26241F
                RaisedHover = Color.FromArgb(49, 46, 40);       // #312E28 (Hover)
                TileHover = Color.FromArgb(34, 32, 28);         // #22201C
                SelectedRow = Color.FromArgb(44, 42, 36);       // #2C2A24
                RowHover = Color.FromArgb(38, 36, 31);          // #26241F
                Field = Color.FromArgb(38, 36, 31);             // #26241F
                Picked = Color.FromArgb(49, 46, 40);            // #312E28
                Hairline = Color.FromArgb(48, 45, 40);          // #302D28 (Divider)
                HairlineStrong = Color.FromArgb(68, 64, 56);    // #444038
                GutterBg = Color.FromArgb(15, 14, 12);          // #0F0E0C
                Crosshair = Color.FromArgb(78, 74, 66);         // #4E4A42
                TopHighlight = Color.FromArgb(14, 255, 255, 255);
                DotGrid = Color.FromArgb(44, 41, 36);           // #2C2924

                TextPrimary = Color.FromArgb(243, 241, 234);    // #F3F1EA
                TextSecondary = Color.FromArgb(169, 164, 152);  // #A9A498
                TextMuted = Color.FromArgb(146, 141, 130);      // #928D82 (AA on obsidian)

                Lime = Color.FromArgb(205, 242, 60);            // #CDF23C
                OnLime = Color.FromArgb(21, 23, 5);             // #151705
                LimeInk = Color.FromArgb(205, 242, 60);         // #CDF23C
                LimeSoft = Color.FromArgb(34, 205, 242, 60);    // rgba(205,242,60,.13)
                LimeArea = Color.FromArgb(24, 205, 242, 60);    // rgba(205,242,60,.095)

                Signal = Color.FromArgb(255, 106, 43);          // #FF6A2B (Signal Orange)
                OnSignal = Color.FromArgb(28, 10, 2);           // #1C0A02
                SignalSoft = Color.FromArgb(41, 255, 106, 43);  // rgba(255,106,43,.16)

                GlassTint = Color.FromArgb(14, 13, 11);

                Accent = LimeInk;                               // #CDF23C
                AccentBright = Color.FromArgb(222, 250, 102);   // #DEFA66
                AccentSoft = Color.FromArgb(38, 43, 22);        // #262B16
                AccentDim = Color.FromArgb(116, 138, 28);
                AccentFill = LimeSoft;
                AccentBorder = Color.FromArgb(88, 205, 242, 60);

                Emerald = LimeInk;                              // #CDF23C
                EmeraldFill = LimeSoft;
                EmeraldBorder = Color.FromArgb(88, 205, 242, 60);

                Amber = Signal;                                 // #FF6A2B
                AmberFill = SignalSoft;
                AmberBorder = Color.FromArgb(92, 255, 106, 43);

                Red = Signal;                                   // #FF6A2B (Unified Signal Orange)
                RedFill = SignalSoft;
                RedBorder = Color.FromArgb(105, 255, 106, 43);

                MutedFill = Color.FromArgb(26, 169, 164, 152);
                MutedBorder = Color.FromArgb(52, 169, 164, 152);

                WireNormal = Color.FromArgb(62, 58, 50);        // #3E3A32
                WireSlow = Signal;                              // #FF6A2B
            }

            if (ThemeChanged != null) ThemeChanged(null, EventArgs.Empty);
        }

        public static int S(int dip)
        {
            return (int)Math.Round(dip * DpiScale);
        }

        public static float Sf(float dip)
        {
            return dip * DpiScale;
        }

        public static Size SSize(int widthDip, int heightDip)
        {
            return new Size(S(widthDip), S(heightDip));
        }

        private static float ResolveDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float scale = g.DpiX / 96f;
                    return scale < 1f ? 1f : scale;
                }
            }
            catch (Exception)
            {
                return 1f;
            }
        }

        private static string ResolveUiFamily()
        {
            return ResolveFirstInstalledFamily(new string[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" }, "Segoe UI");
        }

        private static string ResolveMonoFamily()
        {
            return ResolveFirstInstalledFamily(new string[] { "Cascadia Mono", "Consolas", "Courier New" }, "Consolas");
        }

        private static string ResolveNumberFamily()
        {
            return ResolveFirstInstalledFamily(new string[] { "Bahnschrift", "Segoe UI", "Microsoft YaHei UI" }, "Segoe UI");
        }

        private static string ResolveFirstInstalledFamily(string[] preferred, string fallback)
        {
            try
            {
                using (var fonts = new InstalledFontCollection())
                {
                    FontFamily[] families = fonts.Families;
                    try
                    {
                        for (int p = 0; p < preferred.Length; p++)
                        {
                            string want = preferred[p];
                            for (int i = 0; i < families.Length; i++)
                            {
                                if (families[i] != null &&
                                    string.Equals(families[i].Name, want, StringComparison.OrdinalIgnoreCase))
                                    return families[i].Name;
                            }
                        }
                    }
                    finally
                    {
                        for (int i = 0; i < families.Length; i++)
                        {
                            if (families[i] != null) families[i].Dispose();
                        }
                    }
                }
            }
            catch (Exception) { }
            return fallback;
        }

        public static Color WithAlpha(Color color, int alpha)
        {
            int clamped = alpha < 0 ? 0 : (alpha > 255 ? 255 : alpha);
            return Color.FromArgb(clamped, color.R, color.G, color.B);
        }

        public static Color LerpColor(Color a, Color b, float t)
        {
            float clamped = t < 0f ? 0f : (t > 1f ? 1f : t);
            int alpha = (int)Math.Round(a.A + (b.A - a.A) * clamped);
            int r = (int)Math.Round(a.R + (b.R - a.R) * clamped);
            int g = (int)Math.Round(a.G + (b.G - a.G) * clamped);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * clamped);
            return Color.FromArgb(alpha, r, g, bl);
        }

        public static Color PickThresholdColor(double percent)
        {
            if (percent >= 90.0) return Red;
            if (percent >= 75.0) return Amber;
            return Accent;
        }

        public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            if (r <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            float d = r * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static void DrawRoundedCard(Graphics g, Rectangle bounds, float radius, Color fill, Color border, bool topHighlight)
        {
            if (g == null || bounds.Width < 2 || bounds.Height < 2) return;
            var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Math.Min(radius, Sf(8f))))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (IsDark && topHighlight && TopHighlight.A > 0)
                {
                    float inset = Math.Max(2f, Math.Min(radius, rect.Width * 0.45f));
                    if (rect.Width > inset * 2f + 1f)
                    {
                        using (var hlPen = new Pen(TopHighlight, 1f))
                        {
                            g.DrawLine(hlPen, rect.X + inset, rect.Y + 1f, rect.Right - inset, rect.Y + 1f);
                        }
                    }
                }
                if (border.A > 0)
                {
                    using (var pen = new Pen(border, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }
        }

        public static void DrawBadge(Graphics g, RectangleF rect, string text, Font font, Color fill, Color border, Color ink)
        {
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Theme.Sf(4f)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                if (border.A > 0) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, font, Rectangle.Round(rect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        // 21st.dev #24911 & #14941: Tactile pure-flat kbd shortcut cap
        public static int MeasureKbdWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int w = TextRenderer.MeasureText(text, FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            return Math.Max(S(18), w + S(10));
        }

        public static void DrawKbdCap(Graphics g, RectangleF rect, string text, Color? fgOverride = null)
        {
            if (string.IsNullOrEmpty(text) || rect.Width < 4f || rect.Height < 4f) return;
            Color fill = IsDark ? Raised : Well;
            Color border = HairlineStrong;
            Color ink = fgOverride.HasValue ? fgOverride.Value : TextMuted;
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Sf(3.5f)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, FontMonoMicro, Rectangle.Round(rect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        // 21st.dev #518 Filter Badge (Tremor-inspired split key | value flat badge)
        public static int MeasureSplitBadgeWidth(string label, string value, bool withDot)
        {
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            int lw = string.IsNullOrEmpty(label) ? 0 : TextRenderer.MeasureText(label, FontMicro, new Size(int.MaxValue, int.MaxValue), f).Width;
            int vw = string.IsNullOrEmpty(value) ? 0 : TextRenderer.MeasureText(value, FontMonoMicro, new Size(int.MaxValue, int.MaxValue), f).Width;
            int dotW = withDot ? S(10) : 0;
            return S(16) + dotW + lw + S(13) + vw;
        }

        public static void DrawSplitBadge(Graphics g, RectangleF rect, string label, string value, Color valueColor, Color? dotColor)
        {
            if (rect.Width < 12f || rect.Height < 10f) return;
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Sf(5f)))
            using (var bg = new SolidBrush(CardSurface))
            using (var borderPen = new Pen(Hairline, 1f))
            {
                g.FillPath(bg, path);
                g.DrawPath(borderPen, path);
            }

            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            int lw = string.IsNullOrEmpty(label) ? 0 : TextRenderer.MeasureText(label, FontMicro, new Size(int.MaxValue, int.MaxValue), f).Width;
            float x = rect.X + Sf(8f);
            if (dotColor.HasValue)
            {
                float ds = Sf(5.5f);
                using (var db = new SolidBrush(dotColor.Value))
                {
                    g.FillEllipse(db, x, rect.Y + (rect.Height - ds) * 0.5f, ds, ds);
                }
                x += Sf(10f);
            }

            var labelRect = new Rectangle((int)Math.Round(x), (int)Math.Round(rect.Y), lw + 2, (int)Math.Round(rect.Height));
            TextRenderer.DrawText(g, label ?? "", FontMicro, labelRect, TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            float divX = x + lw + Sf(6.5f);
            float divPad = Sf(4f);
            using (var divPen = new Pen(Hairline, 1f))
            {
                g.DrawLine(divPen, divX, rect.Y + divPad, divX, rect.Bottom - divPad);
            }

            int valX = (int)Math.Round(divX + Sf(6f));
            int valW = Math.Max(4, (int)Math.Round(rect.Right - Sf(6f)) - valX);
            var valRect = new Rectangle(valX, (int)Math.Round(rect.Y), valW, (int)Math.Round(rect.Height));
            TextRenderer.DrawText(g, value ?? "", FontMonoMicro, valRect, valueColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }
    }

    internal static class DeviceClassifier
    {
        public static IconKind Classify(UsbPort port)
        {
            if (port == null) return IconKind.Usb;
            string name = ((port.Device ?? "") + " " + (port.ProductName ?? "")).ToLowerInvariant();

            if (port.DeviceClass != 0)
            {
                switch (port.DeviceClass)
                {
                    case 0x08: return IconKind.Storage;
                    case 0x09: return IconKind.Hub;
                    case 0x01: return IconKind.Audio;
                    case 0x0E: return IconKind.Camera;
                    case 0xE0: return IconKind.Wireless;
                    case 0x03:
                        if (IsMouseName(name)) return IconKind.Mouse;
                        if (IsKeyboardName(name)) return IconKind.Keyboard;
                        if (IsWirelessName(name)) return IconKind.Wireless;
                        return IconKind.Usb;
                }
            }

            if (IsMouseName(name)) return IconKind.Mouse;
            if (IsKeyboardName(name)) return IconKind.Keyboard;
            if (name.Contains("hub") || name.Contains("集线器"))
                return IconKind.Hub;
            if (name.Contains("disk") || name.Contains("ssd") || name.Contains("nvme") || name.Contains("flash") ||
                name.Contains("storage") || name.Contains("mass") || name.Contains("u盘") || name.Contains("存储") ||
                name.Contains("sandisk") || name.Contains("读卡器") || name.Contains("card reader"))
                return IconKind.Storage;
            if (name.Contains("audio") || name.Contains("headset") || name.Contains("headphone") || name.Contains("airpods") ||
                name.Contains("buds") || name.Contains("earbud") || name.Contains("wh-1000") || name.Contains("wf-1000") ||
                name.Contains("bose") || name.Contains("mic") || name.Contains("speaker") ||
                name.Contains("sound") || name.Contains("dac") || name.Contains("音频") || name.Contains("耳机") ||
                name.Contains("音箱") || name.Contains("声卡") || name.Contains("麦克风"))
                return IconKind.Audio;
            if (name.Contains("camera") || name.Contains("webcam") || name.Contains("video") || name.Contains("摄像头") ||
                name.Contains("uvc"))
                return IconKind.Camera;
            if (IsWirelessName(name))
                return IconKind.Wireless;
            return IconKind.Usb;
        }

        private static bool IsMouseName(string name)
        {
            return name.Contains("mouse") || name.Contains("g502") || name.Contains("mx ") ||
                name.Contains("master") || name.Contains("鼠标") || name.Contains("deathadder") ||
                name.Contains("viper") || name.Contains("basilisk") || name.Contains("superlight");
        }

        private static bool IsKeyboardName(string name)
        {
            return name.Contains("keyboard") || name.Contains("keychron") || name.Contains("键盘") ||
                name.Contains("hhkb") || name.Contains("realforce");
        }

        private static bool IsWirelessName(string name)
        {
            return name.Contains("bluetooth") || name.Contains("wireless") || name.Contains("receiver") ||
                name.Contains("wifi") || name.Contains("wi-fi") || name.Contains("蓝牙") ||
                name.Contains("接收器") || name.Contains("无线") || name.Contains("dongle") ||
                name.Contains("lightspeed") || name.Contains("unifying");
        }

        public static string ShortSpeed(UsbPort port)
        {
            if (port == null) return "—";
            if (port.IsBluetooth)
            {
                if (port.BatteryPercent.HasValue)
                    return (port.IsCharging ? "⚡" : "") + port.BatteryPercent.Value + "%";
                return "BT";
            }
            if (string.IsNullOrEmpty(port.Speed) || port.Speed == "—") return "—";
            string s = port.Speed;
            if (s.IndexOf("10 Gb", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("SuperSpeedPlus", StringComparison.OrdinalIgnoreCase) >= 0) return "10G+";
            if (s.IndexOf("5 Gb", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("SuperSpeed", StringComparison.OrdinalIgnoreCase) >= 0) return "5G";
            if (s.IndexOf("480", StringComparison.OrdinalIgnoreCase) >= 0) return "480M";
            if (s.IndexOf("12", StringComparison.OrdinalIgnoreCase) >= 0) return "12M";
            if (s.IndexOf("1.5", StringComparison.OrdinalIgnoreCase) >= 0) return "1.5M";
            return s;
        }

        public static bool IsSlowOrFault(UsbPort port)
        {
            return port != null && port.HasWarning;
        }
    }

    internal static class Icons
    {
        public static void Draw(Graphics g, IconKind kind, RectangleF box, Color color, float strokeWidth)
        {
            if (kind == IconKind.None) return;

            SmoothingMode oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float s = Math.Min(box.Width, box.Height);
            float ox = box.X + (box.Width - s) * 0.5f;
            float oy = box.Y + (box.Height - s) * 0.5f;
            float u = s / 16f;

            using (var pen = new Pen(color, strokeWidth))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (kind)
                {
                    case IconKind.LogoMark:
                        g.DrawRectangle(pen, ox + 2f * u, oy + 2f * u, 12f * u, 12f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 3.5f * u, oy + 8.5f * u),
                            new PointF(ox + 5.8f * u, oy + 8.5f * u),
                            new PointF(ox + 7.2f * u, oy + 4.8f * u),
                            new PointF(ox + 9.1f * u, oy + 11.2f * u),
                            new PointF(ox + 10.6f * u, oy + 8.5f * u),
                            new PointF(ox + 12.5f * u, oy + 8.5f * u)
                        });
                        break;

                    case IconKind.Home:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 2.2f * u, oy + 7.2f * u),
                            new PointF(ox + 8f * u, oy + 2.4f * u),
                            new PointF(ox + 13.8f * u, oy + 7.2f * u)
                        });
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 3.8f * u, oy + 6.4f * u),
                            new PointF(ox + 3.8f * u, oy + 13.4f * u),
                            new PointF(ox + 12.2f * u, oy + 13.4f * u),
                            new PointF(ox + 12.2f * u, oy + 6.4f * u)
                        });
                        break;

                    case IconKind.PcWorkstation:
                        g.DrawRectangle(pen, ox + 2.2f * u, oy + 2.8f * u, 11.6f * u, 8.0f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 10.8f * u, ox + 8f * u, oy + 13.4f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 13.4f * u, ox + 11f * u, oy + 13.4f * u);
                        break;

                    case IconKind.Cpu:
                        g.DrawRectangle(pen, ox + 4f * u, oy + 4f * u, 8f * u, 8f * u);
                        g.DrawRectangle(pen, ox + 6.5f * u, oy + 6.5f * u, 3f * u, 3f * u);
                        g.DrawLine(pen, ox + 6f * u, oy + 1.8f * u, ox + 6f * u, oy + 4f * u);
                        g.DrawLine(pen, ox + 10f * u, oy + 1.8f * u, ox + 10f * u, oy + 4f * u);
                        g.DrawLine(pen, ox + 6f * u, oy + 12f * u, ox + 6f * u, oy + 14.2f * u);
                        g.DrawLine(pen, ox + 10f * u, oy + 12f * u, ox + 10f * u, oy + 14.2f * u);
                        g.DrawLine(pen, ox + 1.8f * u, oy + 6f * u, ox + 4f * u, oy + 6f * u);
                        g.DrawLine(pen, ox + 1.8f * u, oy + 10f * u, ox + 4f * u, oy + 10f * u);
                        g.DrawLine(pen, ox + 12f * u, oy + 6f * u, ox + 14.2f * u, oy + 6f * u);
                        g.DrawLine(pen, ox + 12f * u, oy + 10f * u, ox + 14.2f * u, oy + 10f * u);
                        break;

                    case IconKind.Memory:
                        g.DrawRectangle(pen, ox + 2f * u, oy + 4.5f * u, 12f * u, 6.5f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 7f * u, ox + 5f * u, oy + 8.5f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 7f * u, ox + 8f * u, oy + 8.5f * u);
                        g.DrawLine(pen, ox + 11f * u, oy + 7f * u, ox + 11f * u, oy + 8.5f * u);
                        g.DrawLine(pen, ox + 4f * u, oy + 11f * u, ox + 4f * u, oy + 13.5f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 11f * u, ox + 8f * u, oy + 13.5f * u);
                        g.DrawLine(pen, ox + 12f * u, oy + 11f * u, ox + 12f * u, oy + 13.5f * u);
                        break;

                    case IconKind.Disk:
                        g.DrawRectangle(pen, ox + 2.2f * u, oy + 3f * u, 11.6f * u, 10f * u);
                        g.DrawLine(pen, ox + 2.2f * u, oy + 9.2f * u, ox + 13.8f * u, oy + 9.2f * u);
                        g.DrawLine(pen, ox + 10.5f * u, oy + 11.1f * u, ox + 11.5f * u, oy + 11.1f * u);
                        break;

                    case IconKind.Network:
                        g.DrawEllipse(pen, ox + 2.2f * u, oy + 2.2f * u, 11.6f * u, 11.6f * u);
                        g.DrawLine(pen, ox + 2.4f * u, oy + 8f * u, ox + 13.6f * u, oy + 8f * u);
                        g.DrawEllipse(pen, ox + 5.5f * u, oy + 2.3f * u, 5f * u, 11.4f * u);
                        break;

                    case IconKind.Usb:
                        g.DrawLine(pen, ox + 8f * u, oy + 2.5f * u, ox + 8f * u, oy + 13.5f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 6.4f * u, oy + 4.3f * u),
                            new PointF(ox + 8f * u, oy + 2.2f * u),
                            new PointF(ox + 9.6f * u, oy + 4.3f * u)
                        });
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 8f * u, oy + 10.5f * u),
                            new PointF(ox + 4.5f * u, oy + 8.5f * u),
                            new PointF(ox + 4.5f * u, oy + 6.3f * u)
                        });
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 8f * u, oy + 9f * u),
                            new PointF(ox + 11.5f * u, oy + 7.2f * u),
                            new PointF(ox + 11.5f * u, oy + 5.4f * u)
                        });
                        g.DrawEllipse(pen, ox + 6.9f * u, oy + 12.2f * u, 2.2f * u, 2.2f * u);
                        break;

                    case IconKind.Process:
                        g.DrawRectangle(pen, ox + 2.2f * u, oy + 2.8f * u, 11.6f * u, 10.4f * u);
                        g.DrawLine(pen, ox + 2.2f * u, oy + 5.6f * u, ox + 13.8f * u, oy + 5.6f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 8.4f * u, ox + 11f * u, oy + 8.4f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 10.8f * u, ox + 9f * u, oy + 10.8f * u);
                        break;

                    case IconKind.Timeline:
                        g.DrawLine(pen, ox + 4.5f * u, oy + 2.5f * u, ox + 4.5f * u, oy + 13.5f * u);
                        g.DrawEllipse(pen, ox + 3.2f * u, oy + 3.2f * u, 2.6f * u, 2.6f * u);
                        g.DrawEllipse(pen, ox + 3.2f * u, oy + 9.8f * u, 2.6f * u, 2.6f * u);
                        g.DrawLine(pen, ox + 7.8f * u, oy + 4.5f * u, ox + 13.5f * u, oy + 4.5f * u);
                        g.DrawLine(pen, ox + 7.8f * u, oy + 11.1f * u, ox + 12.5f * u, oy + 11.1f * u);
                        break;

                    case IconKind.Search:
                        g.DrawEllipse(pen, ox + 2.4f * u, oy + 2.4f * u, 8.2f * u, 8.2f * u);
                        g.DrawLine(pen, ox + 9.6f * u, oy + 9.6f * u, ox + 13.6f * u, oy + 13.6f * u);
                        break;

                    case IconKind.Refresh:
                        g.DrawArc(pen, ox + 2.5f * u, oy + 2.5f * u, 11f * u, 11f * u, -65f, 290f);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 10.5f * u, oy + 2.3f * u),
                            new PointF(ox + 13.4f * u, oy + 3.2f * u),
                            new PointF(ox + 12.3f * u, oy + 6.0f * u)
                        });
                        break;

                    case IconKind.Pause:
                        g.DrawLine(pen, ox + 5.5f * u, oy + 3.2f * u, ox + 5.5f * u, oy + 12.8f * u);
                        g.DrawLine(pen, ox + 10.5f * u, oy + 3.2f * u, ox + 10.5f * u, oy + 12.8f * u);
                        break;

                    case IconKind.Play:
                        g.DrawPolygon(pen, new[]
                        {
                            new PointF(ox + 4.5f * u, oy + 3f * u),
                            new PointF(ox + 12.8f * u, oy + 8f * u),
                            new PointF(ox + 4.5f * u, oy + 13f * u)
                        });
                        break;

                    case IconKind.Copy:
                        g.DrawRectangle(pen, ox + 5.6f * u, oy + 5.6f * u, 7.8f * u, 7.8f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 5.6f * u, oy + 10.4f * u),
                            new PointF(ox + 2.6f * u, oy + 10.4f * u),
                            new PointF(ox + 2.6f * u, oy + 2.6f * u),
                            new PointF(ox + 10.4f * u, oy + 2.6f * u),
                            new PointF(ox + 10.4f * u, oy + 5.6f * u)
                        });
                        break;

                    case IconKind.Check:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 3.2f * u, oy + 8.4f * u),
                            new PointF(ox + 6.6f * u, oy + 11.8f * u),
                            new PointF(ox + 12.8f * u, oy + 4.4f * u)
                        });
                        break;

                    case IconKind.Clear:
                    case IconKind.Close:
                        g.DrawLine(pen, ox + 4f * u, oy + 4f * u, ox + 12f * u, oy + 12f * u);
                        g.DrawLine(pen, ox + 12f * u, oy + 4f * u, ox + 4f * u, oy + 12f * u);
                        break;

                    case IconKind.SortAsc:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 4.2f * u, oy + 10f * u),
                            new PointF(ox + 8f * u, oy + 5.8f * u),
                            new PointF(ox + 11.8f * u, oy + 10f * u)
                        });
                        break;

                    case IconKind.SortDesc:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 4.2f * u, oy + 6f * u),
                            new PointF(ox + 8f * u, oy + 10.2f * u),
                            new PointF(ox + 11.8f * u, oy + 6f * u)
                        });
                        break;

                    case IconKind.UsbIn:
                        g.DrawLine(pen, ox + 8f * u, oy + 2.5f * u, ox + 8f * u, oy + 11.8f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 4.5f * u, oy + 8.4f * u),
                            new PointF(ox + 8f * u, oy + 12f * u),
                            new PointF(ox + 11.5f * u, oy + 8.4f * u)
                        });
                        g.DrawLine(pen, ox + 3.5f * u, oy + 13.8f * u, ox + 12.5f * u, oy + 13.8f * u);
                        break;

                    case IconKind.UsbOut:
                        g.DrawLine(pen, ox + 8f * u, oy + 11.8f * u, ox + 8f * u, oy + 2.5f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 4.5f * u, oy + 5.8f * u),
                            new PointF(ox + 8f * u, oy + 2.2f * u),
                            new PointF(ox + 11.5f * u, oy + 5.8f * u)
                        });
                        g.DrawLine(pen, ox + 3.5f * u, oy + 13.8f * u, ox + 12.5f * u, oy + 13.8f * u);
                        break;

                    case IconKind.ProcStart:
                        g.DrawPolygon(pen, new[]
                        {
                            new PointF(ox + 5f * u, oy + 3.5f * u),
                            new PointF(ox + 12.2f * u, oy + 8f * u),
                            new PointF(ox + 5f * u, oy + 12.5f * u)
                        });
                        break;

                    case IconKind.ProcExit:
                        g.DrawRectangle(pen, ox + 4f * u, oy + 4f * u, 8f * u, 8f * u);
                        break;

                    case IconKind.Mouse:
                        using (GraphicsPath mp = Theme.CreateRoundedRect(new RectangleF(ox + 4.2f * u, oy + 2f * u, 7.6f * u, 12f * u), 3.8f * u))
                        {
                            g.DrawPath(pen, mp);
                        }
                        g.DrawLine(pen, ox + 8f * u, oy + 4.5f * u, ox + 8f * u, oy + 6.8f * u);
                        break;

                    case IconKind.Keyboard:
                        using (GraphicsPath kp = Theme.CreateRoundedRect(new RectangleF(ox + 1.8f * u, oy + 4f * u, 12.4f * u, 8f * u), 2f * u))
                        {
                            g.DrawPath(pen, kp);
                        }
                        g.DrawLine(pen, ox + 4.2f * u, oy + 6.8f * u, ox + 5.4f * u, oy + 6.8f * u);
                        g.DrawLine(pen, ox + 7.4f * u, oy + 6.8f * u, ox + 8.6f * u, oy + 6.8f * u);
                        g.DrawLine(pen, ox + 10.6f * u, oy + 6.8f * u, ox + 11.8f * u, oy + 6.8f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 9.4f * u, ox + 11f * u, oy + 9.4f * u);
                        break;

                    case IconKind.Hub:
                        g.DrawRectangle(pen, ox + 2.4f * u, oy + 5.2f * u, 11.2f * u, 5.6f * u);
                        g.DrawLine(pen, ox + 5f * u, oy + 8f * u, ox + 5.6f * u, oy + 8f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 8f * u, ox + 8.6f * u, oy + 8f * u);
                        g.DrawLine(pen, ox + 11f * u, oy + 8f * u, ox + 11.6f * u, oy + 8f * u);
                        break;

                    case IconKind.Storage:
                        using (GraphicsPath sp = Theme.CreateRoundedRect(new RectangleF(ox + 3f * u, oy + 2.4f * u, 10f * u, 11.2f * u), 2f * u))
                        {
                            g.DrawPath(pen, sp);
                        }
                        g.DrawLine(pen, ox + 3f * u, oy + 10f * u, ox + 13f * u, oy + 10f * u);
                        g.DrawLine(pen, ox + 10.2f * u, oy + 11.8f * u, ox + 11f * u, oy + 11.8f * u);
                        break;

                    case IconKind.Audio:
                        g.DrawArc(pen, ox + 3f * u, oy + 3f * u, 10f * u, 10f * u, 180f, 180f);
                        g.DrawRectangle(pen, ox + 2.5f * u, oy + 8.2f * u, 2.4f * u, 4.4f * u);
                        g.DrawRectangle(pen, ox + 11.1f * u, oy + 8.2f * u, 2.4f * u, 4.4f * u);
                        break;

                    case IconKind.Camera:
                        g.DrawRectangle(pen, ox + 2f * u, oy + 4.4f * u, 8.6f * u, 7.2f * u);
                        g.DrawPolygon(pen, new[]
                        {
                            new PointF(ox + 10.6f * u, oy + 6.6f * u),
                            new PointF(ox + 14f * u, oy + 4.8f * u),
                            new PointF(ox + 14f * u, oy + 11.2f * u),
                            new PointF(ox + 10.6f * u, oy + 9.4f * u)
                        });
                        break;

                    case IconKind.Wireless:
                        g.DrawArc(pen, ox + 2.4f * u, oy + 3.2f * u, 11.2f * u, 11.2f * u, 225f, 90f);
                        g.DrawArc(pen, ox + 4.8f * u, oy + 5.8f * u, 6.4f * u, 6.4f * u, 225f, 90f);
                        g.DrawEllipse(pen, ox + 7.2f * u, oy + 10.6f * u, 1.6f * u, 1.6f * u);
                        break;

                    case IconKind.Sun:
                        g.DrawEllipse(pen, ox + 5.2f * u, oy + 5.2f * u, 5.6f * u, 5.6f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 2f * u, ox + 8f * u, oy + 3.4f * u);
                        g.DrawLine(pen, ox + 8f * u, oy + 12.6f * u, ox + 8f * u, oy + 14f * u);
                        g.DrawLine(pen, ox + 2f * u, oy + 8f * u, ox + 3.4f * u, oy + 8f * u);
                        g.DrawLine(pen, ox + 12.6f * u, oy + 8f * u, ox + 14f * u, oy + 8f * u);
                        g.DrawLine(pen, ox + 3.8f * u, oy + 3.8f * u, ox + 4.8f * u, oy + 4.8f * u);
                        g.DrawLine(pen, ox + 11.2f * u, oy + 11.2f * u, ox + 12.2f * u, oy + 12.2f * u);
                        g.DrawLine(pen, ox + 12.2f * u, oy + 3.8f * u, ox + 11.2f * u, oy + 4.8f * u);
                        g.DrawLine(pen, ox + 4.8f * u, oy + 11.2f * u, ox + 3.8f * u, oy + 12.2f * u);
                        break;

                    case IconKind.Moon:
                        g.DrawArc(pen, ox + 3f * u, oy + 2.6f * u, 10.4f * u, 10.8f * u, 70f, 220f);
                        g.DrawArc(pen, ox + 6.2f * u, oy + 2.8f * u, 7.6f * u, 8.2f * u, 105f, 155f);
                        break;

                    case IconKind.Clock:
                        g.DrawEllipse(pen, ox + 2.4f * u, oy + 2.4f * u, 11.2f * u, 11.2f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 8f * u, oy + 4.8f * u),
                            new PointF(ox + 8f * u, oy + 8.2f * u),
                            new PointF(ox + 10.6f * u, oy + 9.6f * u)
                        });
                        break;

                    case IconKind.ChevronRight:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 6f * u, oy + 4f * u),
                            new PointF(ox + 10f * u, oy + 8f * u),
                            new PointF(ox + 6f * u, oy + 12f * u)
                        });
                        break;

                    case IconKind.Export:
                        g.DrawLine(pen, ox + 8f * u, oy + 2.4f * u, ox + 8f * u, oy + 10.0f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 5.0f * u, oy + 7.2f * u),
                            new PointF(ox + 8f * u, oy + 10.2f * u),
                            new PointF(ox + 11.0f * u, oy + 7.2f * u)
                        });
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 2.8f * u, oy + 10.6f * u),
                            new PointF(ox + 2.8f * u, oy + 13.4f * u),
                            new PointF(ox + 13.2f * u, oy + 13.4f * u),
                            new PointF(ox + 13.2f * u, oy + 10.6f * u)
                        });
                        break;

                    case IconKind.Alert:
                        g.DrawPolygon(pen, new[]
                        {
                            new PointF(ox + 8f * u, oy + 2.4f * u),
                            new PointF(ox + 13.8f * u, oy + 13.0f * u),
                            new PointF(ox + 2.2f * u, oy + 13.0f * u)
                        });
                        g.DrawLine(pen, ox + 8f * u, oy + 6.4f * u, ox + 8f * u, oy + 9.2f * u);
                        using (var dotBrush = new SolidBrush(color))
                        {
                            float dotR = Math.Max(0.8f, strokeWidth * 0.55f);
                            g.FillEllipse(dotBrush, ox + 8f * u - dotR, oy + 11.1f * u - dotR, dotR * 2f, dotR * 2f);
                        }
                        break;

                    case IconKind.Battery:
                        using (GraphicsPath bp = Theme.CreateRoundedRect(new RectangleF(ox + 1.8f * u, oy + 4.4f * u, 11.0f * u, 7.2f * u), 1.6f * u))
                        {
                            g.DrawPath(pen, bp);
                        }
                        g.DrawLine(pen, ox + 14.2f * u, oy + 6.6f * u, ox + 14.2f * u, oy + 9.4f * u);
                        g.DrawLine(pen, ox + 4.4f * u, oy + 6.6f * u, ox + 4.4f * u, oy + 9.4f * u);
                        g.DrawLine(pen, ox + 7.2f * u, oy + 6.6f * u, ox + 7.2f * u, oy + 9.4f * u);
                        break;

                    case IconKind.Clipboard:
                        using (GraphicsPath cp = Theme.CreateRoundedRect(new RectangleF(ox + 3.0f * u, oy + 3.2f * u, 10.0f * u, 11.0f * u), 1.6f * u))
                        {
                            g.DrawPath(pen, cp);
                        }
                        g.DrawRectangle(pen, ox + 5.6f * u, oy + 1.8f * u, 4.8f * u, 2.4f * u);
                        g.DrawLine(pen, ox + 5.4f * u, oy + 7.6f * u, ox + 10.6f * u, oy + 7.6f * u);
                        g.DrawLine(pen, ox + 5.4f * u, oy + 10.4f * u, ox + 9.2f * u, oy + 10.4f * u);
                        break;

                    case IconKind.Display:
                        using (GraphicsPath dp = Theme.CreateRoundedRect(new RectangleF(ox + 1.8f * u, oy + 2.6f * u, 12.4f * u, 8.4f * u), 1.4f * u))
                        {
                            g.DrawPath(pen, dp);
                        }
                        g.DrawLine(pen, ox + 8.0f * u, oy + 11.0f * u, ox + 8.0f * u, oy + 13.6f * u);
                        g.DrawLine(pen, ox + 4.8f * u, oy + 13.6f * u, ox + 11.2f * u, oy + 13.6f * u);
                        break;

                    case IconKind.FolderOpen:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 2.0f * u, oy + 12.6f * u),
                            new PointF(ox + 2.0f * u, oy + 3.8f * u),
                            new PointF(ox + 6.2f * u, oy + 3.8f * u),
                            new PointF(ox + 7.6f * u, oy + 5.4f * u),
                            new PointF(ox + 13.4f * u, oy + 5.4f * u),
                            new PointF(ox + 13.4f * u, oy + 7.4f * u)
                        });
                        g.DrawPolygon(pen, new[]
                        {
                            new PointF(ox + 2.0f * u, oy + 12.6f * u),
                            new PointF(ox + 3.6f * u, oy + 7.6f * u),
                            new PointF(ox + 14.2f * u, oy + 7.6f * u),
                            new PointF(ox + 12.6f * u, oy + 12.6f * u)
                        });
                        break;

                    case IconKind.Pin:
                        g.DrawLine(pen, ox + 5.0f * u, oy + 3.0f * u, ox + 11.0f * u, oy + 3.0f * u);
                        g.DrawLine(pen, ox + 6.0f * u, oy + 3.0f * u, ox + 5.2f * u, oy + 8.6f * u);
                        g.DrawLine(pen, ox + 10.0f * u, oy + 3.0f * u, ox + 10.8f * u, oy + 8.6f * u);
                        g.DrawLine(pen, ox + 3.4f * u, oy + 8.6f * u, ox + 12.6f * u, oy + 8.6f * u);
                        g.DrawLine(pen, ox + 8.0f * u, oy + 8.6f * u, ox + 8.0f * u, oy + 13.8f * u);
                        break;

                    case IconKind.Hud:
                        using (GraphicsPath hp = Theme.CreateRoundedRect(new RectangleF(ox + 1.8f * u, oy + 4.4f * u, 12.4f * u, 7.2f * u), 3.6f * u))
                        {
                            g.DrawPath(pen, hp);
                        }
                        g.DrawLine(pen, ox + 5.0f * u, oy + 8.0f * u, ox + 6.6f * u, oy + 8.0f * u);
                        g.DrawLine(pen, ox + 8.4f * u, oy + 8.0f * u, ox + 11.2f * u, oy + 8.0f * u);
                        break;

                    case IconKind.SidebarCollapse:
                        using (GraphicsPath sbp = Theme.CreateRoundedRect(new RectangleF(ox + 2.0f * u, oy + 2.6f * u, 12.0f * u, 10.8f * u), 1.8f * u))
                        {
                            g.DrawPath(pen, sbp);
                        }
                        g.DrawLine(pen, ox + 6.0f * u, oy + 2.8f * u, ox + 6.0f * u, oy + 13.2f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 10.6f * u, oy + 6.2f * u),
                            new PointF(ox + 8.4f * u, oy + 8.0f * u),
                            new PointF(ox + 10.6f * u, oy + 9.8f * u)
                        });
                        break;

                    case IconKind.SidebarExpand:
                        using (GraphicsPath sep = Theme.CreateRoundedRect(new RectangleF(ox + 2.0f * u, oy + 2.6f * u, 12.0f * u, 10.8f * u), 1.8f * u))
                        {
                            g.DrawPath(pen, sep);
                        }
                        g.DrawLine(pen, ox + 6.0f * u, oy + 2.8f * u, ox + 6.0f * u, oy + 13.2f * u);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ox + 8.6f * u, oy + 6.2f * u),
                            new PointF(ox + 10.8f * u, oy + 8.0f * u),
                            new PointF(ox + 8.6f * u, oy + 9.8f * u)
                        });
                        break;
                }
            }

            g.SmoothingMode = oldSmoothing;
        }
    }

    internal static class NativeChrome
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;

        public static Icon CreateAppIcon()
        {
            return BrandAsset.CreateAppIcon();
        }

        public static void Apply(Form form)
        {
            Apply(form, Theme.IsDark);
        }

        public static void Apply(Form form, bool isDark)
        {
            if (form == null || !form.IsHandleCreated) return;
            IntPtr hwnd = form.Handle;
            try
            {
                int dark = isDark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref dark, sizeof(int));

                int captionColor = ToColorRef(isDark ? Theme.Chrome : Theme.CardSurface);
                int textColor = ToColorRef(Theme.TextPrimary);
                int borderColor = ToColorRef(Theme.Hairline);

                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            }
            catch (Exception) { }
        }

        private static int ToColorRef(Color color)
        {
            return (color.B << 16) | (color.G << 8) | color.R;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }
}
