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
        Alert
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
        public static Color TopHighlight;
        public static Color DotGrid;

        public static Color TextPrimary;
        public static Color TextSecondary;
        public static Color TextMuted;

        public static Color Accent;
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

        public static Color MutedFill;
        public static Color MutedBorder;

        public static Color WireNormal;
        public static Color WireSlow;

        // Typography
        public static float DpiScale { get; private set; }
        public static readonly string UiFamily = "Microsoft YaHei UI";
        public static readonly string MonoFamily = ResolveMonoFamily();

        public static Font FontDisplay { get; private set; }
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
            float px = ptSize * (96f / 72f) * DpiScale;
            return new Font(family, px, style, GraphicsUnit.Pixel);
        }

        private static void RebuildFonts()
        {
            // Swap references atomically without eagerly disposing previous fonts so any
            // in-flight paint frames or Control.Font references remain valid until GC.
            FontDisplay = MakeFont(UiFamily, 15.5f, FontStyle.Bold);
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
                // Meso Light Mode (Default)
                Chrome = Color.FromArgb(244, 244, 243);         // #F4F4F3
                Canvas = Color.FromArgb(255, 255, 255);         // #FFFFFF
                Well = Color.FromArgb(243, 243, 245);           // #F3F3F5
                Card = Color.FromArgb(247, 247, 248);           // #F7F7F8
                CardSurface = Color.FromArgb(255, 255, 255);    // #FFFFFF
                Raised = Color.FromArgb(255, 255, 255);         // #FFFFFF
                RaisedHover = Color.FromArgb(240, 241, 244);    // #F0F1F4
                SelectedRow = Color.FromArgb(232, 241, 255);    // #E8F1FF
                RowHover = Color.FromArgb(244, 245, 248);       // #F4F5F8
                Field = Color.FromArgb(236, 237, 240);          // #ECEDF0
                Picked = Color.FromArgb(232, 232, 234);         // #E8E8EA
                Hairline = Color.FromArgb(229, 230, 234);       // #E5E6EA
                HairlineStrong = Color.FromArgb(204, 206, 214); // #CCCED6
                TopHighlight = Color.FromArgb(0, 255, 255, 255);
                DotGrid = Color.FromArgb(228, 229, 234);        // #E4E5EA

                TextPrimary = Color.FromArgb(26, 26, 28);       // #1A1A1C
                TextSecondary = Color.FromArgb(100, 102, 110);  // #64666E
                TextMuted = Color.FromArgb(118, 120, 128);      // #767880

                Accent = Color.FromArgb(26, 124, 255);          // #1A7CFF
                AccentSoft = Color.FromArgb(232, 241, 255);     // #E8F1FF
                AccentDim = Color.FromArgb(196, 220, 255);
                AccentFill = Color.FromArgb(26, 26, 124, 255);
                AccentBorder = Color.FromArgb(72, 26, 124, 255);

                Emerald = Color.FromArgb(31, 157, 70);          // #1F9D46
                EmeraldFill = Color.FromArgb(24, 31, 157, 70);
                EmeraldBorder = Color.FromArgb(72, 31, 157, 70);

                Amber = Color.FromArgb(201, 134, 16);           // #C98610
                AmberFill = Color.FromArgb(28, 217, 154, 30);
                AmberBorder = Color.FromArgb(78, 217, 154, 30);

                Red = Color.FromArgb(229, 72, 77);              // #E5484D
                RedFill = Color.FromArgb(24, 229, 72, 77);
                RedBorder = Color.FromArgb(72, 229, 72, 77);

                MutedFill = Color.FromArgb(16, 0, 0, 0);
                MutedBorder = Color.FromArgb(38, 0, 0, 0);

                WireNormal = Color.FromArgb(212, 214, 220);     // #D4D6DC
                WireSlow = Color.FromArgb(212, 162, 67);        // #D4A243
            }
            else
            {
                // Meso Dark Mode
                Chrome = Color.FromArgb(35, 36, 38);            // #232426
                Canvas = Color.FromArgb(26, 27, 29);            // #1A1B1D
                Well = Color.FromArgb(20, 21, 23);              // #141517
                Card = Color.FromArgb(34, 35, 38);              // #222326
                CardSurface = Color.FromArgb(38, 39, 43);       // #26272B
                Raised = Color.FromArgb(46, 48, 53);            // #2E3035
                RaisedHover = Color.FromArgb(56, 59, 65);       // #383B41
                SelectedRow = Color.FromArgb(29, 42, 64);       // #1D2A40
                RowHover = Color.FromArgb(41, 43, 47);          // #292B2F
                Field = Color.FromArgb(44, 46, 51);             // #2C2E33
                Picked = Color.FromArgb(51, 53, 58);            // #33353A
                Hairline = Color.FromArgb(50, 52, 57);          // #323439
                HairlineStrong = Color.FromArgb(70, 73, 80);    // #464950
                TopHighlight = Color.FromArgb(18, 255, 255, 255);
                DotGrid = Color.FromArgb(46, 48, 54);           // #2E3036

                TextPrimary = Color.FromArgb(242, 242, 244);    // #F2F2F4
                TextSecondary = Color.FromArgb(161, 161, 166);  // #A1A1A6
                TextMuted = Color.FromArgb(138, 138, 145);      // #8A8A91

                Accent = Color.FromArgb(61, 139, 255);          // #3D8BFF
                AccentSoft = Color.FromArgb(29, 42, 64);        // #1D2A40
                AccentDim = Color.FromArgb(29, 55, 94);
                AccentFill = Color.FromArgb(28, 61, 139, 255);
                AccentBorder = Color.FromArgb(74, 61, 139, 255);

                Emerald = Color.FromArgb(76, 195, 106);         // #4CC36A
                EmeraldFill = Color.FromArgb(26, 76, 195, 106);
                EmeraldBorder = Color.FromArgb(70, 76, 195, 106);

                Amber = Color.FromArgb(232, 179, 65);           // #E8B341
                AmberFill = Color.FromArgb(28, 232, 179, 65);
                AmberBorder = Color.FromArgb(74, 232, 179, 65);

                Red = Color.FromArgb(255, 99, 105);             // #FF6369
                RedFill = Color.FromArgb(28, 255, 99, 105);
                RedBorder = Color.FromArgb(74, 255, 99, 105);

                MutedFill = Color.FromArgb(26, 161, 161, 166);
                MutedBorder = Color.FromArgb(54, 161, 161, 166);

                WireNormal = Color.FromArgb(72, 73, 80);        // #484950
                WireSlow = Color.FromArgb(212, 162, 67);        // #D4A243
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

        private static string ResolveMonoFamily()
        {
            using (var fonts = new InstalledFontCollection())
            {
                FontFamily[] families = fonts.Families;
                try
                {
                    for (int i = 0; i < families.Length; i++)
                    {
                        if (families[i] != null &&
                            string.Equals(families[i].Name, "Cascadia Mono", StringComparison.OrdinalIgnoreCase))
                            return "Cascadia Mono";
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
            return "Consolas";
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
            var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
            using (GraphicsPath path = CreateRoundedRect(rect, radius))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (IsDark && topHighlight && TopHighlight.A > 0)
                {
                    GraphicsState state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (var hlPen = new Pen(TopHighlight, 1f))
                    {
                        g.DrawLine(hlPen, rect.X + radius * 0.5f, rect.Y + 1f, rect.Right - radius * 0.5f, rect.Y + 1f);
                    }
                    g.Restore(state);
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
            using (GraphicsPath path = CreateRoundedRect(rect, rect.Height * 0.5f))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                if (border.A > 0) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, font, Rectangle.Round(rect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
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
            if (name.Contains("audio") || name.Contains("headset") || name.Contains("mic") || name.Contains("speaker") ||
                name.Contains("sound") || name.Contains("dac") || name.Contains("音频") || name.Contains("耳机") ||
                name.Contains("声卡") || name.Contains("麦克风"))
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
            if (port == null || string.IsNullOrEmpty(port.Speed) || port.Speed == "—") return "—";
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
            const int size = 32;
            using (var bmp = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var rect = new RectangleF(1f, 1f, size - 2f, size - 2f);
                using (GraphicsPath path = Theme.CreateRoundedRect(rect, 8f))
                using (var bg = new SolidBrush(Color.FromArgb(255, 185, 21)))
                {
                    g.FillPath(bg, path);
                }
                Icons.Draw(g, IconKind.LogoMark, new RectangleF(5f, 5f, size - 10f, size - 10f), Color.FromArgb(26, 26, 28), 2.1f);
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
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

                int captionColor = ToColorRef(isDark ? Theme.Canvas : Theme.Chrome);
                int textColor = ToColorRef(Theme.TextPrimary);
                int borderColor = ToColorRef(Theme.Hairline);

                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static int ToColorRef(Color color)
        {
            return (color.B << 16) | (color.G << 8) | color.R;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
