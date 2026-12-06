using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal enum HudGlassPreset
    {
        AppleClear = 0,
        PrismLens = 1,
        FrostedDrop = 2,
        Custom = 3
    }

    internal sealed class HudGlassSettings
    {
        public HudGlassPreset Preset;
        public float RefractStrength; // 0 .. 56
        public float BevelWidth;      // 4 .. 24 DIP
        public float Chromatic;       // 0.00 .. 0.55
        public float Frost;           // 0.00 .. 3.00
        public float Specular;        // 0.00 .. 1.40
        public float BodyTint;        // 0.04 .. 0.40
        public float MergeRadius;     // 0 .. 36 DIP (smin liquid bridge radius)

        public static HudGlassSettings CreatePreset(HudGlassPreset preset)
        {
            switch (preset)
            {
                case HudGlassPreset.PrismLens:
                    return new HudGlassSettings
                    {
                        Preset = HudGlassPreset.PrismLens,
                        RefractStrength = 48f,
                        BevelWidth = 17f,
                        Chromatic = 0.44f,
                        Frost = 0.15f,
                        Specular = 1.22f,
                        BodyTint = 0.13f,
                        MergeRadius = 24f
                    };
                case HudGlassPreset.FrostedDrop:
                    return new HudGlassSettings
                    {
                        Preset = HudGlassPreset.FrostedDrop,
                        RefractStrength = 18f,
                        BevelWidth = 13f,
                        Chromatic = 0.12f,
                        Frost = 2.15f,
                        Specular = 0.78f,
                        BodyTint = 0.30f,
                        MergeRadius = 20f
                    };
                case HudGlassPreset.AppleClear:
                default:
                    return new HudGlassSettings
                    {
                        Preset = HudGlassPreset.AppleClear,
                        RefractStrength = 24f,
                        BevelWidth = 10f,
                        Chromatic = 0.18f,
                        Frost = 0.35f,
                        Specular = 0.95f,
                        BodyTint = 0.17f,
                        MergeRadius = 16f
                    };
            }
        }

        public static string GetPresetTitle(HudGlassPreset preset)
        {
            switch (preset)
            {
                case HudGlassPreset.AppleClear: return "Apple 极清";
                case HudGlassPreset.PrismLens: return "强折射棱镜";
                case HudGlassPreset.FrostedDrop: return "轻磨砂水滴";
                default: return "自定义";
            }
        }

        public HudGlassSettings Clone()
        {
            return new HudGlassSettings
            {
                Preset = Preset,
                RefractStrength = RefractStrength,
                BevelWidth = BevelWidth,
                Chromatic = Chromatic,
                Frost = Frost,
                Specular = Specular,
                BodyTint = BodyTint,
                MergeRadius = MergeRadius
            };
        }

        public void Clamp()
        {
            RefractStrength = ClampF(RefractStrength, 0f, 56f);
            BevelWidth = ClampF(BevelWidth, 4f, 24f);
            Chromatic = ClampF(Chromatic, 0f, 0.55f);
            Frost = ClampF(Frost, 0f, 3.0f);
            Specular = ClampF(Specular, 0f, 1.4f);
            BodyTint = ClampF(BodyTint, 0.04f, 0.40f);
            MergeRadius = ClampF(MergeRadius, 0f, 36f);
        }

        public int ComputeHash()
        {
            unchecked
            {
                int h = 23;
                h = h * 31 + (int)Math.Round(RefractStrength * 2f);
                h = h * 31 + (int)Math.Round(BevelWidth * 4f);
                h = h * 31 + (int)Math.Round(Chromatic * 100f);
                h = h * 31 + (int)Math.Round(Frost * 40f);
                h = h * 31 + (int)Math.Round(Specular * 50f);
                h = h * 31 + (int)Math.Round(BodyTint * 100f);
                h = h * 31 + (int)Math.Round(MergeRadius * 2f);
                return h;
            }
        }

        private static string GetSettingsPath()
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(Path.Combine(baseDir, "Kora"), "hud_glass.ini");
        }

        public static HudGlassSettings LoadFromDisk()
        {
            HudGlassSettings s = CreatePreset(HudGlassPreset.AppleClear);
            try
            {
                string path = GetSettingsPath();
                if (!File.Exists(path)) return s;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    float parsed;
                    if (key == "Preset")
                    {
                        if (val == "PrismLens") s.Preset = HudGlassPreset.PrismLens;
                        else if (val == "FrostedDrop") s.Preset = HudGlassPreset.FrostedDrop;
                        else if (val == "Custom") s.Preset = HudGlassPreset.Custom;
                        else s.Preset = HudGlassPreset.AppleClear;
                    }
                    else if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    {
                        if (key == "RefractStrength") s.RefractStrength = parsed;
                        else if (key == "BevelWidth") s.BevelWidth = parsed;
                        else if (key == "Chromatic") s.Chromatic = parsed;
                        else if (key == "Frost") s.Frost = parsed;
                        else if (key == "Specular") s.Specular = parsed;
                        else if (key == "BodyTint") s.BodyTint = parsed;
                        else if (key == "MergeRadius") s.MergeRadius = parsed;
                    }
                }
                s.Clamp();
            }
            catch (Exception) { }
            return s;
        }

        public void SaveToDisk()
        {
            try
            {
                Clamp();
                string path = GetSettingsPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("Preset=" + Preset.ToString());
                sb.AppendLine("RefractStrength=" + RefractStrength.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("BevelWidth=" + BevelWidth.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("Chromatic=" + Chromatic.ToString("0.###", CultureInfo.InvariantCulture));
                sb.AppendLine("Frost=" + Frost.ToString("0.###", CultureInfo.InvariantCulture));
                sb.AppendLine("Specular=" + Specular.ToString("0.###", CultureInfo.InvariantCulture));
                sb.AppendLine("BodyTint=" + BodyTint.ToString("0.###", CultureInfo.InvariantCulture));
                sb.AppendLine("MergeRadius=" + MergeRadius.ToString("0.##", CultureInfo.InvariantCulture));
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception) { }
        }

        private static float ClampF(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }
    }

    internal struct HudOverlayMargins
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public static HudOverlayMargins Current()
        {
            HudOverlayMargins m;
            // Full 24 DIP headroom for 22 DIP ambient shadow + 5 DIP drop offset + 1.14x jelly stretch.
            m.Left = Theme.S(24);
            m.Top = Theme.S(16);
            m.Right = Theme.S(24);
            m.Bottom = Theme.S(24);
            return m;
        }

        public Rectangle Inflate(Rectangle pillBounds)
        {
            return new Rectangle(
                pillBounds.X - Left,
                pillBounds.Y - Top,
                pillBounds.Width + Left + Right,
                pillBounds.Height + Top + Bottom);
        }

        public Point ToOverlayLocation(Point pillLocation)
        {
            return new Point(pillLocation.X - Left, pillLocation.Y - Top);
        }

        public static float GetCornerRadius(float expansion, float pillHeight)
        {
            float p = Math.Max(0f, Math.Min(1f, expansion));
            // Exact 1:1 parity with index.html: 23 DIP collapsed pill -> 26 DIP expanded card
            float target = Theme.Sf(23f + 3f * p);
            return Math.Min(target, pillHeight * 0.5f);
        }
    }

    internal sealed class HudBackdropSample
    {
        public const int HorizontalBins = 32;
        public const int VerticalBins = 16;

        public float Luminance;
        public bool Valid;
        public int Signature;

        public readonly float[] TopR = new float[HorizontalBins];
        public readonly float[] TopG = new float[HorizontalBins];
        public readonly float[] TopB = new float[HorizontalBins];

        public readonly float[] BottomR = new float[HorizontalBins];
        public readonly float[] BottomG = new float[HorizontalBins];
        public readonly float[] BottomB = new float[HorizontalBins];

        public readonly float[] LeftR = new float[VerticalBins];
        public readonly float[] LeftG = new float[VerticalBins];
        public readonly float[] LeftB = new float[VerticalBins];

        public readonly float[] RightR = new float[VerticalBins];
        public readonly float[] RightG = new float[VerticalBins];
        public readonly float[] RightB = new float[VerticalBins];

        public void SetFallback(bool darkTheme)
        {
            float baseLuma = darkTheme ? 0.08f : 0.94f;
            float r = darkTheme ? 0.06f : 0.94f;
            float g = darkTheme ? 0.08f : 0.96f;
            float b = darkTheme ? 0.11f : 0.98f;
            Luminance = baseLuma;
            Valid = false;
            FillEdge(TopR, TopG, TopB, r, g, b);
            FillEdge(BottomR, BottomG, BottomB, r, g, b);
            FillEdge(LeftR, LeftG, LeftB, r, g, b);
            FillEdge(RightR, RightG, RightB, r, g, b);
            Signature = darkTheme ? 1 : 2;
        }

        public bool CaptureAround(Rectangle overlayBounds, bool darkFallback, Rectangle excludedRect)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            if (vs.Width <= 4 || vs.Height <= 4 || overlayBounds.Width <= 4 || overlayBounds.Height <= 4)
            {
                SetFallback(darkFallback);
                return false;
            }

            const int gap = 3;
            int topY = overlayBounds.Top - gap;
            int bottomY = overlayBounds.Bottom + gap;
            int leftX = overlayBounds.Left - gap;
            int rightX = overlayBounds.Right + gap;

            bool hasTop = topY >= vs.Top && topY < vs.Bottom &&
                (excludedRect.IsEmpty || topY < excludedRect.Top - 2 || topY > excludedRect.Bottom + 2);
            bool hasBottom = bottomY >= vs.Top && bottomY < vs.Bottom &&
                (excludedRect.IsEmpty || bottomY < excludedRect.Top - 2 || bottomY > excludedRect.Bottom + 2);
            bool hasLeft = leftX >= vs.Left && leftX < vs.Right;
            bool hasRight = rightX >= vs.Left && rightX < vs.Right;

            int hStart = Math.Max(vs.Left, Math.Min(vs.Right - 1, overlayBounds.Left));
            int hEnd = Math.Max(hStart + 1, Math.Min(vs.Right, overlayBounds.Right));
            int hSpan = hEnd - hStart;

            int vStart = Math.Max(vs.Top, Math.Min(vs.Bottom - 1, overlayBounds.Top));
            int vEnd = Math.Max(vStart + 1, Math.Min(vs.Bottom, overlayBounds.Bottom));
            int vSpan = vEnd - vStart;

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                {
                    SetFallback(darkFallback);
                    return false;
                }
                memDc = CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero)
                {
                    SetFallback(darkFallback);
                    return false;
                }

                float[] lumaSamples = new float[(HorizontalBins * 2) + (VerticalBins * 2)];
                int lumaCount = 0;

                if (hasTop)
                    hasTop = CaptureHorizontalStrip(screenDc, memDc, hStart, topY, hSpan, TopR, TopG, TopB, lumaSamples, ref lumaCount);
                if (hasBottom)
                    hasBottom = CaptureHorizontalStrip(screenDc, memDc, hStart, bottomY, hSpan, BottomR, BottomG, BottomB, lumaSamples, ref lumaCount);
                if (hasLeft)
                    hasLeft = CaptureVerticalStrip(screenDc, memDc, leftX, vStart, vSpan, LeftR, LeftG, LeftB, lumaSamples, ref lumaCount);
                if (hasRight)
                    hasRight = CaptureVerticalStrip(screenDc, memDc, rightX, vStart, vSpan, RightR, RightG, RightB, lumaSamples, ref lumaCount);

                if (lumaCount == 0)
                {
                    SetFallback(darkFallback);
                    return false;
                }

                if (!hasTop && hasBottom) CopyEdge(BottomR, BottomG, BottomB, TopR, TopG, TopB);
                else if (!hasBottom && hasTop) CopyEdge(TopR, TopG, TopB, BottomR, BottomG, BottomB);

                if (!hasLeft && hasRight) CopyEdge(RightR, RightG, RightB, LeftR, LeftG, LeftB);
                else if (!hasRight && hasLeft) CopyEdge(LeftR, LeftG, LeftB, RightR, RightG, RightB);

                if (!hasTop && !hasBottom)
                {
                    float avgR, avgG, avgB;
                    AverageEdge(hasLeft ? LeftR : RightR, hasLeft ? LeftG : RightG, hasLeft ? LeftB : RightB, out avgR, out avgG, out avgB);
                    FillEdge(TopR, TopG, TopB, avgR, avgG, avgB);
                    FillEdge(BottomR, BottomG, BottomB, avgR, avgG, avgB);
                }
                if (!hasLeft && !hasRight)
                {
                    float avgR, avgG, avgB;
                    AverageEdge(hasTop ? TopR : BottomR, hasTop ? TopG : BottomG, hasTop ? TopB : BottomB, out avgR, out avgG, out avgB);
                    FillEdge(LeftR, LeftG, LeftB, avgR, avgG, avgB);
                    FillEdge(RightR, RightG, RightB, avgR, avgG, avgB);
                }

                SmoothStrip(TopR, TopG, TopB);
                SmoothStrip(BottomR, BottomG, BottomB);
                SmoothStrip(LeftR, LeftG, LeftB);
                SmoothStrip(RightR, RightG, RightB);

                // Use upper-quartile-biased trimmed mean (30%..85%) so dark headline glyphs on white paper
                // don't pull surface luminance down into dark-mode ink.
                Array.Sort(lumaSamples, 0, lumaCount);
                int start = (lumaCount * 3) / 10;
                int end = Math.Max(start + 1, (lumaCount * 17) / 20);
                float sum = 0f;
                for (int i = start; i < end; i++) sum += lumaSamples[i];
                Luminance = Math.Max(0f, Math.Min(1f, sum / (end - start)));
                Valid = true;
                Signature = ComputeSignature();
                return true;
            }
            catch (Exception)
            {
                SetFallback(darkFallback);
                return false;
            }
            finally
            {
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static bool CaptureHorizontalStrip(
            IntPtr screenDc, IntPtr memDc, int x, int y, int width,
            float[] dstR, float[] dstG, float[] dstB,
            float[] lumaSamples, ref int lumaCount)
        {
            byte[] raw = ReadStripBytes(screenDc, memDc, x, y, width, 1);
            if (raw == null || raw.Length < width * 4) return false;
            int bins = dstR.Length;
            for (int i = 0; i < bins; i++)
            {
                int px = (int)((long)i * (width - 1) / Math.Max(1, bins - 1));
                int off = px * 4;
                float b = raw[off] / 255f;
                float g = raw[off + 1] / 255f;
                float r = raw[off + 2] / 255f;
                dstR[i] = r;
                dstG[i] = g;
                dstB[i] = b;
                if (lumaCount < lumaSamples.Length)
                    lumaSamples[lumaCount++] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            }
            return true;
        }

        private static bool CaptureVerticalStrip(
            IntPtr screenDc, IntPtr memDc, int x, int y, int height,
            float[] dstR, float[] dstG, float[] dstB,
            float[] lumaSamples, ref int lumaCount)
        {
            byte[] raw = ReadStripBytes(screenDc, memDc, x, y, 1, height);
            if (raw == null || raw.Length < height * 4) return false;
            int bins = dstR.Length;
            for (int i = 0; i < bins; i++)
            {
                int py = (int)((long)i * (height - 1) / Math.Max(1, bins - 1));
                int off = py * 4;
                float b = raw[off] / 255f;
                float g = raw[off + 1] / 255f;
                float r = raw[off + 2] / 255f;
                dstR[i] = r;
                dstG[i] = g;
                dstB[i] = b;
                if (lumaCount < lumaSamples.Length)
                    lumaSamples[lumaCount++] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            }
            return true;
        }

        private static byte[] ReadStripBytes(IntPtr screenDc, IntPtr memDc, int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            IntPtr dib = IntPtr.Zero;
            IntPtr prev = IntPtr.Zero;
            try
            {
                BitmapInfoHeader bih = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf(typeof(BitmapInfoHeader)),
                    Width = w,
                    Height = -h,
                    Planes = 1,
                    BitCount = 32
                };
                IntPtr bits;
                dib = CreateDIBSection(memDc, ref bih, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
                prev = SelectObject(memDc, dib);
                if (prev == IntPtr.Zero || prev == new IntPtr(-1)) return null;
                if (!BitBlt(memDc, 0, 0, w, h, screenDc, x, y, 0x00CC0020 /* SRCCOPY */)) return null;
                int len = w * h * 4;
                byte[] buffer = new byte[len];
                Marshal.Copy(bits, buffer, 0, len);
                return buffer;
            }
            finally
            {
                if (prev != IntPtr.Zero && prev != new IntPtr(-1)) SelectObject(memDc, prev);
                if (dib != IntPtr.Zero) DeleteObject(dib);
            }
        }

        private static void FillEdge(float[] r, float[] g, float[] b, float rv, float gv, float bv)
        {
            for (int i = 0; i < r.Length; i++) { r[i] = rv; g[i] = gv; b[i] = bv; }
        }

        private static void CopyEdge(float[] sr, float[] sg, float[] sb, float[] dr, float[] dg, float[] db)
        {
            Array.Copy(sr, dr, Math.Min(sr.Length, dr.Length));
            Array.Copy(sg, dg, Math.Min(sg.Length, dg.Length));
            Array.Copy(sb, db, Math.Min(sb.Length, db.Length));
        }

        private static void AverageEdge(float[] r, float[] g, float[] b, out float ar, out float ag, out float ab)
        {
            ar = ag = ab = 0f;
            int n = r.Length;
            if (n == 0) return;
            for (int i = 0; i < n; i++) { ar += r[i]; ag += g[i]; ab += b[i]; }
            ar /= n; ag /= n; ab /= n;
        }

        private static void SmoothStrip(float[] r, float[] g, float[] b)
        {
            int n = r.Length;
            if (n < 3) return;
            float[] tr = new float[n];
            float[] tg = new float[n];
            float[] tb = new float[n];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    int i0 = i > 0 ? i - 1 : 0;
                    int i2 = i < n - 1 ? i + 1 : n - 1;
                    tr[i] = 0.25f * r[i0] + 0.50f * r[i] + 0.25f * r[i2];
                    tg[i] = 0.25f * g[i0] + 0.50f * g[i] + 0.25f * g[i2];
                    tb[i] = 0.25f * b[i0] + 0.50f * b[i] + 0.25f * b[i2];
                }
                Array.Copy(tr, r, n);
                Array.Copy(tg, g, n);
                Array.Copy(tb, b, n);
            }
        }

        private int ComputeSignature()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (int)Math.Round(Luminance * 24f);
                for (int i = 0; i < HorizontalBins; i += 4)
                {
                    hash = hash * 31 + ((int)(TopR[i] * 12f) << 8 | (int)(TopG[i] * 12f) << 4 | (int)(TopB[i] * 12f));
                    hash = hash * 31 + ((int)(BottomR[i] * 12f) << 8 | (int)(BottomG[i] * 12f) << 4 | (int)(BottomB[i] * 12f));
                }
                for (int i = 0; i < VerticalBins; i += 4)
                {
                    hash = hash * 31 + ((int)(LeftR[i] * 12f) << 8 | (int)(LeftG[i] * 12f) << 4 | (int)(LeftB[i] * 12f));
                    hash = hash * 31 + ((int)(RightR[i] * 12f) << 8 | (int)(RightG[i] * 12f) << 4 | (int)(RightB[i] * 12f));
                }
                return hash;
            }
        }

        public void SamplePerimeter(float uX, float uY, float nx, float ny, out float r, out float g, out float b)
        {
            float ax = Math.Abs(nx);
            float ay = Math.Abs(ny);
            float wx = ax * ax;
            float wy = ay * ay;
            float wSum = wx + wy;
            if (wSum < 1e-5f) { wx = 0.5f; wy = 0.5f; wSum = 1f; }
            wx /= wSum;
            wy /= wSum;

            float hr, hg, hb;
            if (ny < 0f) SampleArray(TopR, TopG, TopB, uX, out hr, out hg, out hb);
            else SampleArray(BottomR, BottomG, BottomB, uX, out hr, out hg, out hb);

            float vr, vg, vb;
            if (nx < 0f) SampleArray(LeftR, LeftG, LeftB, uY, out vr, out vg, out vb);
            else SampleArray(RightR, RightG, RightB, uY, out vr, out vg, out vb);

            r = hr * wy + vr * wx;
            g = hg * wy + vg * wx;
            b = hb * wy + vb * wx;
        }

        private static void SampleArray(float[] arrR, float[] arrG, float[] arrB, float t, out float r, out float g, out float b)
        {
            int last = arrR.Length - 1;
            float f = Math.Max(0f, Math.Min(1f, t)) * last;
            int i0 = (int)f;
            int i1 = i0 < last ? i0 + 1 : last;
            float frac = f - i0;
            float inv = 1f - frac;
            r = arrR[i0] * inv + arrR[i1] * frac;
            g = arrG[i0] * inv + arrG[i1] * frac;
            b = arrB[i0] * inv + arrB[i1] * frac;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, SizeImage;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint ClrUsed, ClrImportant;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr reference);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info,
            uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h,
            IntPtr src, int sx, int sy, uint rop);
    }

    /// <summary>
    /// 4-in-1 Liquid Glass renderer for Kora Mini HUD (21st.dev #44445 + #47153 + #43059 + #47128):
    /// - Parameterized presets (AppleClear, PrismLens, FrostedDrop) + live Tweaks parameters
    /// - Squircle-dome Snell's-law rim bevel (n=1.5) refracting live perimeter colors with tunable RGB dispersion
    /// - Strictly localized 135-deg diagonal razor-thin specular catchlights (zero continuous thick border)
    /// - Soft feathered outer contact shadow, pointer-reactive liquid sheen, and expanding water ripples.
    /// </summary>
    internal sealed class HudLiquidGlassRenderer : IDisposable
    {
        private sealed class WaterRipple
        {
            public float LocalX;
            public float LocalY;
            public float Age;
            public float Duration;
        }

        private const int LutSize = 64;
        private static readonly float[] BendLut = BuildBendLut();

        private readonly HudBackdropSample _sample = new HudBackdropSample();
        private readonly List<WaterRipple> _ripples = new List<WaterRipple>();
        private HudGlassSettings _settings = HudGlassSettings.CreatePreset(HudGlassPreset.AppleClear);

        private float _targetLightness;
        private float _smoothLightness;
        private bool _isLightBackdrop;
        private bool _initialized;

        private Bitmap _cachedGlass;
        private byte[] _pixelScratch;
        private int _cacheW;
        private int _cacheH;
        private Rectangle _cachePill;
        private int _cacheRadiusKey;
        private int _cacheLightKey;
        private int _cacheSampleSig;
        private int _cacheSettingsHash;
        private int _cacheSampleStep;

        public bool IsLightBackdrop { get { return _isLightBackdrop; } }
        public float SurfaceLightness { get { return _smoothLightness; } }
        public HudGlassSettings Settings { get { return _settings; } }
        public bool HasActiveRipples { get { return _ripples.Count > 0; } }
        private HudNativeGlassBackdrop _nativeBackdrop;
        public bool UseNativeBackdrop { get { return _nativeBackdrop != null && _nativeBackdrop.IsAvailable; } }

        public void AttachNativeBackdrop(HudNativeGlassBackdrop backdrop)
        {
            _nativeBackdrop = backdrop;
            if (backdrop != null)
            {
                backdrop.SetOpticalParams(_settings);
                backdrop.SetLightness(_smoothLightness);
            }
        }

        public void ApplySettings(HudGlassSettings settings)
        {
            if (settings == null) return;
            _settings = settings.Clone();
            _settings.Clamp();
            if (_nativeBackdrop != null) _nativeBackdrop.SetOpticalParams(_settings);
        }

        public void SpawnRipple(float localX, float localY)
        {
            if (SystemInformation.HighContrast) return;
            if (UseNativeBackdrop)
            {
                // GPU shader renders pure optical refraction ripples + caustic sparkle natively.
                _nativeBackdrop.SpawnRipple(localX, localY);
                return;
            }
            if (_ripples.Count >= 4) _ripples.RemoveAt(0);
            _ripples.Add(new WaterRipple
            {
                LocalX = localX,
                LocalY = localY,
                Age = 0f,
                Duration = 0.72f
            });
            AnimationScheduler.Wake();
        }

        public void SyncInitialPolarity(bool darkTheme)
        {
            if (_initialized) return;
            _initialized = true;
            _sample.SetFallback(darkTheme);
            _targetLightness = _sample.Luminance;
            _smoothLightness = _targetLightness;
            _isLightBackdrop = !darkTheme;
        }

        public bool SampleBackdrop(Rectangle overlayBounds, bool darkTheme, bool snap, Rectangle excludedRect)
        {
            // When native GPU glass is active, NEVER block the UI thread with GDI BitBlt(GetDC(NULL))
            // (67+ ms freeze on 4K HDR!). Read the lock-free HDR-normalized GPU luminance instead.
            if (UseNativeBackdrop)
            {
                float gpuLuma;
                if (_nativeBackdrop.TryGetLuminance(out gpuLuma))
                {
                    _initialized = true;
                    bool prevLight = _isLightBackdrop;
                    bool lumaChanged = Math.Abs(gpuLuma - _targetLightness) > 0.015f;
                    _targetLightness = gpuLuma;
                    if (snap)
                    {
                        _smoothLightness = gpuLuma;
                        _isLightBackdrop = gpuLuma >= 0.56f;
                        _nativeBackdrop.SetLightness(_smoothLightness);
                    }
                    else
                    {
                        UpdatePolarityFromLightness(_smoothLightness);
                        if (Math.Abs(_targetLightness - _smoothLightness) > 0.008f)
                            AnimationScheduler.Wake();
                    }
                    return lumaChanged || prevLight != _isLightBackdrop;
                }
                // First frame not probed yet; wake animation clock so it picks up gpuLuma next tick.
                AnimationScheduler.Wake();
                return false;
            }

            bool captured = _sample.CaptureAround(overlayBounds, darkTheme, excludedRect);
            _initialized = true;
            float nextLuma = captured ? _sample.Luminance : (darkTheme ? 0.08f : 0.94f);
            bool changed = Math.Abs(nextLuma - _targetLightness) > 0.015f || _sample.Signature != _cacheSampleSig;
            _targetLightness = nextLuma;

            if (snap)
            {
                _smoothLightness = nextLuma;
                _isLightBackdrop = nextLuma >= 0.60f;
                if (_nativeBackdrop != null) _nativeBackdrop.SetLightness(_smoothLightness);
            }
            else
            {
                UpdatePolarityFromLightness(_smoothLightness);
                if (Math.Abs(_targetLightness - _smoothLightness) > 0.008f)
                    AnimationScheduler.Wake();
            }
            return changed;
        }

        public bool PollNativeLuminance()
        {
            if (!UseNativeBackdrop) return false;
            float gpuLuma;
            if (!_nativeBackdrop.TryGetLuminance(out gpuLuma)) return false;
            if (Math.Abs(gpuLuma - _targetLightness) > 0.012f)
            {
                _targetLightness = gpuLuma;
                AnimationScheduler.Wake();
                return true;
            }
            return false;
        }

        public bool Step(float dt)
        {
            bool moving = false;

            if (UseNativeBackdrop)
            {
                float gpuLuma;
                if (_nativeBackdrop.TryGetLuminance(out gpuLuma) && Math.Abs(gpuLuma - _targetLightness) > 0.012f)
                {
                    _targetLightness = gpuLuma;
                }
            }

            if (_ripples.Count > 0)
            {
                for (int i = _ripples.Count - 1; i >= 0; i--)
                {
                    _ripples[i].Age += dt;
                    if (_ripples[i].Age >= _ripples[i].Duration)
                        _ripples.RemoveAt(i);
                }
                moving = true;
            }

            float diff = _targetLightness - _smoothLightness;
            if (Math.Abs(diff) <= 0.004f)
            {
                if (_smoothLightness != _targetLightness)
                {
                    _smoothLightness = _targetLightness;
                    UpdatePolarityFromLightness(_smoothLightness);
                    if (_nativeBackdrop != null) _nativeBackdrop.SetLightness(_smoothLightness);
                }
            }
            else
            {
                float alpha = 1f - (float)Math.Exp(-dt * 12.0f);
                _smoothLightness += diff * alpha;
                UpdatePolarityFromLightness(_smoothLightness);
                if (_nativeBackdrop != null) _nativeBackdrop.SetLightness(_smoothLightness);
                moving = true;
            }

            return moving;
        }

        private void UpdatePolarityFromLightness(float luma)
        {
            if (_isLightBackdrop)
            {
                if (luma < 0.56f) _isLightBackdrop = false;
            }
            else
            {
                if (luma > 0.64f) _isLightBackdrop = true;
            }
        }

        public void Draw(
            Graphics g,
            Size canvasSize,
            Rectangle pillRect,
            float expansion,
            bool highContrast,
            float pointerX,
            float pointerY,
            float pointerAlpha)
        {
            if (canvasSize.Width <= 0 || canvasSize.Height <= 0 || pillRect.Width <= 0 || pillRect.Height <= 0) return;

            float radius = HudOverlayMargins.GetCornerRadius(expansion, pillRect.Height);

            if (highContrast)
            {
                using (GraphicsPath path = Theme.CreateRoundedRect(pillRect, radius))
                using (SolidBrush bg = new SolidBrush(SystemColors.Window))
                using (Pen pen = new Pen(SystemColors.WindowText, Theme.Sf(1.25f)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(pen, path);
                }
                return;
            }

            if (!UseNativeBackdrop)
            {
                // Interpolate the straight bevel while the HWND resizes. The curved
                // catchlights always get physical pixels.
                int sampleStep = expansion > 0.01f && expansion < 0.99f ? Math.Max(2, Theme.S(6)) : 1;
                EnsureGlassCache(canvasSize, pillRect, radius, expansion, sampleStep);
                g.DrawImageUnscaledAndClipped(_cachedGlass, new Rectangle(Point.Empty, canvasSize));

                if (pointerAlpha > 0.01f)
                {
                    DrawPointerLiquidSheen(g, pillRect, radius, pointerX, pointerY, pointerAlpha);
                }

                if (_ripples.Count > 0)
                {
                    DrawWaterRipples(g, pillRect, radius);
                }
            }
        }

        private void DrawWaterRipples(Graphics g, Rectangle pillRect, float radius)
        {
            GraphicsState st = g.Save();
            try
            {
                using (GraphicsPath clipPath = Theme.CreateRoundedRect(pillRect, radius))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float maxR = Math.Max(pillRect.Width * 0.72f, Theme.Sf(90f));
                    float specGain = Math.Max(0.45f, _settings.Specular);
                    float chrom = _settings.Chromatic;

                    for (int i = 0; i < _ripples.Count; i++)
                    {
                        WaterRipple rp = _ripples[i];
                        float t = Clamp01(rp.Age / rp.Duration);
                        float eased = 1f - (1f - t) * (1f - t) * (1f - t);
                        float r = Math.Max(Theme.Sf(5f), eased * maxR);
                        float fade = (1f - t) * (1f - t);

                        float cx = pillRect.X + rp.LocalX;
                        float cy = pillRect.Y + rp.LocalY;

                        int mainA = ClampByte(fade * 108f * specGain);
                        if (mainA > 2)
                        {
                            using (Pen p = new Pen(Color.FromArgb(mainA, 255, 255, 255), Theme.Sf(1.45f)))
                            {
                                g.DrawEllipse(p, cx - r, cy - r, r * 2f, r * 2f);
                            }
                        }

                        // Subtle chromatic trailing refraction wave (scales with Chromatic setting)
                        if (chrom > 0.06f && r > Theme.Sf(10f))
                        {
                            float r2 = r - Theme.Sf(2.8f + chrom * 4f);
                            int cA = ClampByte(fade * (45f + chrom * 115f));
                            if (cA > 2 && r2 > 2f)
                            {
                                using (Pen cp = new Pen(Color.FromArgb(cA, 125, 211, 252), Theme.Sf(1.1f)))
                                {
                                    g.DrawEllipse(cp, cx - r2, cy - r2, r2 * 2f, r2 * 2f);
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }
        }

        private void DrawPointerLiquidSheen(
            Graphics g, Rectangle pillRect, float radius,
            float localX, float localY, float pointerAlpha)
        {
            float cx = pillRect.X + Math.Max(0f, Math.Min(pillRect.Width, localX));
            float cy = pillRect.Y + Math.Max(0f, Math.Min(pillRect.Height, localY));
            float spotR = Math.Max(Theme.Sf(44f), Math.Max(pillRect.Width * 0.34f, pillRect.Height * 0.95f));
            float specMul = Math.Max(0.25f, Math.Min(1.35f, _settings.Specular));

            GraphicsState st = g.Save();
            try
            {
                using (GraphicsPath clipPath = Theme.CreateRoundedRect(pillRect, radius))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    g.SmoothingMode = SmoothingMode.AntiAlias;

                    float lightBlend = _smoothLightness;
                    int coreAlpha = (int)Math.Round(pointerAlpha * (24f + 14f * lightBlend) * specMul);
                    int midAlpha = (int)Math.Round(pointerAlpha * (8f + 5f * lightBlend) * specMul);

                    if (coreAlpha > 1)
                    {
                        var ellipse = new RectangleF(cx - spotR, cy - spotR, spotR * 2f, spotR * 2f);
                        using (var p = new GraphicsPath())
                        {
                            p.AddEllipse(ellipse);
                            using (var pgb = new PathGradientBrush(p))
                            {
                                pgb.CenterPoint = new PointF(cx, cy);
                                pgb.CenterColor = Color.FromArgb(Math.Min(120, coreAlpha), 255, 255, 255);
                                pgb.SurroundColors = new Color[] { Color.FromArgb(0, 224, 242, 254) };
                                ColorBlend cb = new ColorBlend(3);
                                cb.Positions = new float[] { 0f, 0.58f, 1f };
                                cb.Colors = new Color[]
                                {
                                    Color.FromArgb(0, 224, 242, 254),
                                    Color.FromArgb(Math.Min(70, midAlpha), 244, 250, 255),
                                    Color.FromArgb(Math.Min(120, coreAlpha), 255, 255, 255)
                                };
                                pgb.InterpolationColors = cb;
                                g.FillEllipse(pgb, ellipse);
                            }
                        }
                    }

                    float edgeR = Math.Max(Theme.Sf(30f), pillRect.Height * 0.65f);
                    int rimAlpha = (int)Math.Round(pointerAlpha * (lightBlend > 0.5f ? 88f : 108f) * specMul);
                    if (rimAlpha > 3)
                    {
                        RectangleF inner = new RectangleF(
                            pillRect.X + 0.6f, pillRect.Y + 0.6f,
                            pillRect.Width - 1.2f, pillRect.Height - 1.2f);
                        using (GraphicsPath rimPath = Theme.CreateRoundedRect(inner, Math.Max(2f, radius - 0.6f)))
                        using (GraphicsPath glowDisk = new GraphicsPath())
                        {
                            glowDisk.AddEllipse(cx - edgeR, cy - edgeR, edgeR * 2f, edgeR * 2f);
                            using (PathGradientBrush rimBrush = new PathGradientBrush(glowDisk))
                            {
                                rimBrush.CenterPoint = new PointF(cx, cy);
                                rimBrush.CenterColor = Color.FromArgb(Math.Min(210, rimAlpha), 255, 255, 255);
                                rimBrush.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                                using (Pen rimPen = new Pen(rimBrush, Theme.Sf(1.05f)))
                                {
                                    g.DrawPath(rimPen, rimPath);
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }
        }

        private void EnsureGlassCache(Size canvasSize, Rectangle pillRect, float radius, float expansion, int sampleStep)
        {
            int radiusKey = (int)Math.Round(radius * 4f);
            int lightKey = (int)Math.Round(_smoothLightness * 40f);
            int settingsHash = _settings.ComputeHash();
            if (_cachedGlass != null &&
                _cacheSampleStep == sampleStep &&
                _cacheW == canvasSize.Width &&
                _cacheH == canvasSize.Height &&
                _cachePill == pillRect &&
                _cacheRadiusKey == radiusKey &&
                _cacheLightKey == lightKey &&
                _cacheSampleSig == _sample.Signature &&
                _cacheSettingsHash == settingsHash)
            {
                return;
            }

            if (_cachedGlass == null || _cachedGlass.Width < canvasSize.Width || _cachedGlass.Height < canvasSize.Height)
            {
                Size capacity = HudLayeredWindow.BufferCapacity(_cachedGlass == null ? Size.Empty : _cachedGlass.Size, canvasSize);
                if (_cachedGlass != null) _cachedGlass.Dispose();
                _cachedGlass = new Bitmap(capacity.Width, capacity.Height, PixelFormat.Format32bppPArgb);
            }

            RenderGlassSurface(_cachedGlass, canvasSize, pillRect, radius, expansion, _smoothLightness, _settings, sampleStep);

            _cacheSampleStep = sampleStep;
            _cacheW = canvasSize.Width;
            _cacheH = canvasSize.Height;
            _cachePill = pillRect;
            _cacheRadiusKey = radiusKey;
            _cacheLightKey = lightKey;
            _cacheSampleSig = _sample.Signature;
            _cacheSettingsHash = settingsHash;
        }

        private void RenderGlassSurface(
            Bitmap target, Size canvasSize, Rectangle pillRect, float radius,
            float expansion, float lightness, HudGlassSettings cfg, int sampleStep)
        {
            int w = canvasSize.Width;
            int h = canvasSize.Height;
            int needed = w * h * 4;
            if (_pixelScratch == null || _pixelScratch.Length < needed)
                _pixelScratch = new byte[Math.Max(needed, _pixelScratch == null ? 0 : _pixelScratch.Length * 2)];
            else
                Array.Clear(_pixelScratch, 0, needed);

            float halfW = pillRect.Width * 0.5f;
            float halfH = pillRect.Height * 0.5f;
            float centerX = pillRect.X + halfW;
            float centerY = pillRect.Y + halfH;
            float r = Math.Min(radius, Math.Min(halfW, halfH));
            float innerHalfW = halfW - r;
            float innerHalfH = halfH - r;

            // User-tunable curved bevel width (scaled cleanly to pill height)
            float bevelDip = cfg.BevelWidth * (0.58f + 0.16f * expansion);
            float bevel = Math.Max(3.5f, Math.Min(Theme.Sf(bevelDip), Math.Min(halfW, halfH) * 0.46f));
            float invBevel = 1f / bevel;
            float invPillW = 1f / Math.Max(1f, pillRect.Width);
            float invPillH = 1f / Math.Max(1f, pillRect.Height);

            const float lx = -0.5432f;
            const float ly = -0.8396f;

            // Soft downward outer shadow
            float shadowOffY = Theme.Sf(3.5f + 1.5f * expansion);
            float shadowInset = Theme.Sf(0.75f);
            float shadowBlur = Theme.Sf(10.5f + 2.2f * expansion);
            float contactBlur = Theme.Sf(2.6f);
            float frostNorm = Clamp01(cfg.Frost / 3.0f);
            float shadowMaxAlpha = Lerp(0.28f, 0.145f, lightness) * (0.94f + 0.16f * frostNorm);
            float contactMaxAlpha = Lerp(0.16f, 0.085f, lightness);
            float shadowR = Lerp(0.008f, 0.055f, lightness);
            float shadowG = Lerp(0.015f, 0.090f, lightness);
            float shadowB = Lerp(0.032f, 0.165f, lightness);

            // Tunable glass body translucency + frost veil
            // AppleClear (~0.17 tint, 0.35 frost) stays razor-clear; FrostedDrop (~0.30 tint, 2.15 frost) feels soft milky-droplet.
            float baseBody = cfg.BodyTint;
            float frostVeil = frostNorm * 0.22f;
            float bodyTopA = Math.Min(0.64f, baseBody * Lerp(1.08f, 1.45f, lightness) + frostVeil * 1.15f);
            float bodyMidA = Math.Min(0.58f, baseBody * Lerp(0.95f, 1.05f, lightness) + frostVeil);
            float bodyBotA = Math.Min(0.62f, baseBody * Lerp(1.24f, 1.22f, lightness) + frostVeil * 0.92f);

            float bodyTopR = Lerp(0.11f + frostNorm * 0.16f, 1.00f, lightness);
            float bodyTopG = Lerp(0.15f + frostNorm * 0.18f, 1.00f, lightness);
            float bodyTopB = Lerp(0.22f + frostNorm * 0.20f, 1.00f, lightness);

            float bodyMidR = Lerp(0.055f + frostNorm * 0.12f, 0.965f, lightness);
            float bodyMidG = Lerp(0.078f + frostNorm * 0.14f, 0.980f, lightness);
            float bodyMidB = Lerp(0.120f + frostNorm * 0.16f, 0.996f, lightness);

            float bodyBotR = Lerp(0.030f + frostNorm * 0.08f, 0.875f, lightness);
            float bodyBotG = Lerp(0.048f + frostNorm * 0.10f, 0.915f, lightness);
            float bodyBotB = Lerp(0.085f + frostNorm * 0.12f, 0.965f, lightness);

            // Tunable localized 135-deg razor-thin specular arcs (strictly zero full-perimeter border!)
            float dpiScale = Math.Max(1f, Theme.DpiScale);
            float specGain = cfg.Specular;
            float spec1Peak = Lerp(0.84f, 0.94f, lightness) * specGain;
            float spec2Peak = Lerp(0.46f, 0.62f, lightness) * specGain;
            float rimWidthPx = Math.Max(0.54f, (0.46f + frostNorm * 0.22f) * dpiScale);
            float rimCenterPx = Math.Max(0.55f, 0.50f * dpiScale);
            float invRimW = 1f / rimWidthPx;

            float refrNorm = cfg.RefractStrength / 24f;
            float chrom = cfg.Chromatic;
            float meniscusStrength = Lerp(0.11f, 0.115f, lightness) * (0.72f + 0.34f * Math.Min(1.8f, refrNorm));
            float refrStrength = Lerp(0.30f, 0.26f, lightness) * Math.Min(2.15f, refrNorm);
            float prismStrength = (0.045f + chrom * 0.42f) * Math.Min(1.6f, 0.55f + 0.5f * refrNorm);
            float lightSubEdge = lightness * (0.135f * Math.Min(1.3f, 0.6f + 0.5f * specGain));
            float grainAmp = frostNorm > 0.22f ? (frostNorm - 0.22f) * 0.042f : 0f;

            const float aaHalf = 0.55f;
            byte[] buf = _pixelScratch;
            int flatLeft = (int)Math.Ceiling(pillRect.Left + r);
            int flatRight = (int)Math.Floor(pillRect.Right - r) - 1;

            for (int y = 0; y < h; y++)
            {
                float sampleY = y + 0.5f;
                float py = sampleY - centerY;
                float absPy = py < 0f ? -py : py;
                float qy = absPy - innerHalfH;
                float uY = (sampleY - pillRect.Y) * invPillH;

                float spy = py - shadowOffY;
                float absSpy = spy < 0f ? -spy : spy;
                float sqy = absSpy - (innerHalfH - shadowInset);
                float maxSqy = sqy > 0f ? sqy : 0f;

                int rowOff = y * w * 4;

                int previousX = -1;
                for (int x = 0; x < w; )
                {
                    float sampleX = x + 0.5f;
                    float px = sampleX - centerX;
                    float absPx = px < 0f ? -px : px;
                    float qx = absPx - innerHalfW;

                    float mx = qx > 0f ? qx : 0f;
                    float my = qy > 0f ? qy : 0f;
                    float outLen = (mx > 0f && my > 0f) ? (float)Math.Sqrt(mx * mx + my * my) : (mx + my);
                    float maxQ = qx > qy ? qx : qy;
                    float d = (maxQ < 0f ? maxQ : 0f) + outLen - r;

                    float pr = 0f, pg = 0f, pb = 0f, pa = 0f;

                    // 1. Feathered ambient + underside contact shadow outside glass
                    if (d > -aaHalf)
                    {
                        float sqx = absPx - (innerHalfW - shadowInset);
                        float maxSqx = sqx > 0f ? sqx : 0f;
                        float sOutLen = (maxSqx > 0f && maxSqy > 0f)
                            ? (float)Math.Sqrt(maxSqx * maxSqx + maxSqy * maxSqy)
                            : (maxSqx + maxSqy);
                        float maxSq = sqx > sqy ? sqx : sqy;
                        float dShadow = (maxSq < 0f ? maxSq : 0f) + sOutLen - r;

                        if (dShadow < shadowBlur)
                        {
                            float outsideMask = Clamp01((d + aaHalf) / (2f * aaHalf));
                            if (outsideMask > 0.001f)
                            {
                                float sa = 0f;
                                if (dShadow > 0f)
                                {
                                    float t = dShadow / shadowBlur;
                                    float falloff = (float)Math.Exp(-3.3f * t * t) * (1f - t);
                                    sa += shadowMaxAlpha * falloff;
                                }
                                else
                                {
                                    sa += shadowMaxAlpha * 0.92f;
                                }

                                if (py > 0f && d > -aaHalf && d < contactBlur)
                                {
                                    float ct = Math.Max(0f, d) / contactBlur;
                                    float cFall = (1f - ct) * (1f - ct);
                                    sa += contactMaxAlpha * cFall * Clamp01(py / Math.Max(1f, halfH));
                                }

                                sa *= outsideMask;
                                if (sa > 0.001f)
                                {
                                    pr = shadowR * sa;
                                    pg = shadowG * sa;
                                    pb = shadowB * sa;
                                    pa = sa;
                                }
                            }
                        }
                    }

                    // 2. Interior Liquid Glass Optics
                    if (d < aaHalf)
                    {
                        float cov = Clamp01((aaHalf - d) / (2f * aaHalf));
                        float edgeDepth = d < 0f ? -d : 0f;
                        float uX = (sampleX - pillRect.X) * invPillW;
                        float uXC = Clamp01(uX);
                        float yClamped = Clamp01(uY);

                        float gr = 0f, gg = 0f, gb = 0f, ga = 0f;

                        // Layer A: Crystal-clear or softly frosted body wash
                        float vr, vg, vb, va;
                        if (yClamped < 0.45f)
                        {
                            float t = yClamped / 0.45f;
                            float smooth = t * t * (3f - 2f * t);
                            vr = Lerp(bodyTopR, bodyMidR, smooth);
                            vg = Lerp(bodyTopG, bodyMidG, smooth);
                            vb = Lerp(bodyTopB, bodyMidB, smooth);
                            va = Lerp(bodyTopA, bodyMidA, smooth);
                        }
                        else
                        {
                            float t = (yClamped - 0.45f) / 0.55f;
                            float smooth = t * t * (3f - 2f * t);
                            vr = Lerp(bodyMidR, bodyBotR, smooth);
                            vg = Lerp(bodyMidG, bodyBotG, smooth);
                            vb = Lerp(bodyMidB, bodyBotB, smooth);
                            va = Lerp(bodyMidA, bodyBotA, smooth);
                        }

                        // Subtle deterministic frost micro-diffusion for FrostedDrop preset
                        if (grainAmp > 0.001f)
                        {
                            int nHash = (x * 374761393 + y * 668265263) ^ ((x + y) * 1274126177);
                            nHash = (nHash ^ (nHash >> 13)) * 1274126177;
                            float noise = (((nHash >> 16) & 255) / 255f) - 0.5f;
                            va = Clamp01(va + noise * grainAmp);
                        }
                        Over(ref gr, ref gg, ref gb, ref ga, vr, vg, vb, va);

                        // Localized upper-left soft dome gloss (grows gently in FrostedDrop, stays subtle in AppleClear)
                        if (yClamped < 0.40f && uXC < 0.76f)
                        {
                            float hEnv = Clamp01(1f - (uXC / 0.76f));
                            float vEnv = 1f - (yClamped / 0.40f);
                            float dome = vEnv * vEnv * hEnv * hEnv * (0.040f + 0.085f * lightness + 0.055f * frostNorm) * Math.Min(1.25f, 0.5f + 0.5f * specGain);
                            if (dome > 0.002f)
                                Over(ref gr, ref gg, ref gb, ref ga, 1f, 1f, 1f, dome);
                        }

                        // Layer B..D: Snell's-law curved bevel refraction + prismatic dispersion + localized specular arcs
                        if (edgeDepth < bevel)
                        {
                            float nx, ny;
                            if (qx > 0f && qy > 0f && outLen > 1e-5f)
                            {
                                float invL = 1f / outLen;
                                nx = (px < 0f ? -mx : mx) * invL;
                                ny = (py < 0f ? -my : my) * invL;
                            }
                            else if (qx > qy)
                            {
                                nx = px < 0f ? -1f : 1f;
                                ny = 0f;
                            }
                            else
                            {
                                nx = 0f;
                                ny = py < 0f ? -1f : 1f;
                            }

                            float u = edgeDepth * invBevel;
                            float oneMinusU = 1f - u;
                            float fresnel = oneMinusU * oneMinusU * (0.45f + 0.55f * oneMinusU);
                            float bend = SampleBend(u);
                            float ndotl = nx * lx + ny * ly;

                            float diagTL = Clamp01((1f - uXC) * 0.68f + (1f - yClamped) * 0.32f);
                            float diagBR = Clamp01(uXC * 0.68f + yClamped * 0.32f);

                            // Layer B: Live perimeter color refraction with tunable R/G/B dispersion
                            if (bend > 0.004f && refrStrength > 0.005f)
                            {
                                float shiftBase = bend * (0.08f + 0.06f * Math.Min(2.2f, refrNorm));
                                float rMul = 1f + chrom * 0.9f;
                                float bMul = Math.Max(0.25f, 1f - chrom * 0.9f);
                                float rSR, rSG, rSB, gSR, gSG, gSB, bSR, bSG, bSB;

                                _sample.SamplePerimeter(
                                    Clamp01(uXC + nx * shiftBase * rMul),
                                    Clamp01(yClamped + ny * shiftBase * rMul),
                                    nx, ny, out rSR, out rSG, out rSB);
                                _sample.SamplePerimeter(
                                    Clamp01(uXC + nx * shiftBase),
                                    Clamp01(yClamped + ny * shiftBase),
                                    nx, ny, out gSR, out gSG, out gSB);
                                _sample.SamplePerimeter(
                                    Clamp01(uXC + nx * shiftBase * bMul),
                                    Clamp01(yClamped + ny * shiftBase * bMul),
                                    nx, ny, out bSR, out bSG, out bSB);

                                float rr = rSR, rg = gSG, rb = bSB;
                                float avg = (rr + rg + rb) * 0.3333f;
                                float satBoost = 1.25f + 0.28f * Math.Min(1.8f, refrNorm);
                                rr = Clamp01(avg + (rr - avg) * satBoost + 0.02f);
                                rg = Clamp01(avg + (rg - avg) * satBoost + 0.025f);
                                rb = Clamp01(avg + (rb - avg) * satBoost + 0.04f);

                                float refrA = fresnel * bend * refrStrength * 1.45f;
                                if (refrA > 0.002f)
                                    Over(ref gr, ref gg, ref gb, ref ga, rr, rg, rb, Math.Min(0.42f, refrA));
                            }

                            // Tunable optical prismatic caustics along lit curved bevels (prominent in PrismLens!)
                            float causticEnv = u * oneMinusU * oneMinusU * 6.75f;
                            if (prismStrength > 0.004f)
                            {
                                if (ndotl > 0.08f && diagTL > 0.32f)
                                {
                                    float litAng = (ndotl - 0.08f) / 0.92f;
                                    float litPos = (diagTL - 0.32f) / 0.68f;
                                    float litCaustic = litAng * litPos * litPos * causticEnv * prismStrength;
                                    if (litCaustic > 0.002f)
                                    {
                                        // Ice-cyan / blue optical dispersion band
                                        Over(ref gr, ref gg, ref gb, ref ga, 0.45f, 0.86f, 1.00f, Math.Min(0.42f, litCaustic));
                                    }
                                }
                                else if (ndotl < -0.14f && diagBR > 0.34f)
                                {
                                    float oppAng = (-ndotl - 0.14f) / 0.86f;
                                    float oppPos = (diagBR - 0.34f) / 0.66f;
                                    float oppCaustic = oppAng * oppPos * oppPos * causticEnv * (prismStrength * 0.90f);
                                    if (oppCaustic > 0.002f)
                                    {
                                        // Soft prism violet-indigo counter-dispersion on bottom-right bevel
                                        Over(ref gr, ref gg, ref gb, ref ga, 0.72f, 0.76f, 1.00f, Math.Min(0.36f, oppCaustic));
                                    }
                                }
                            }

                            // Layer C: Soft localized lower-lip meniscus
                            if (ny > 0.25f && u < 0.48f)
                            {
                                float mDepth = 1f - (u / 0.48f);
                                float mAngle = (ny - 0.25f) / 0.75f;
                                float menA = mDepth * mDepth * mAngle * meniscusStrength * (0.55f + 0.45f * diagBR);
                                if (menA > 0.002f)
                                    Over(ref gr, ref gg, ref gb, ref ga, 0.05f, 0.09f, 0.16f, menA);
                            }

                            // Whisper-thin localized cool edge ONLY behind top-left specular on pure white surfaces
                            if (lightSubEdge > 0.005f && edgeDepth < (2.0f * dpiScale) && ndotl > 0.10f && diagTL > 0.34f)
                            {
                                float subT = (edgeDepth - (0.95f * dpiScale)) / (0.85f * dpiScale);
                                float subBand = (float)Math.Exp(-subT * subT);
                                float subAng = Clamp01((ndotl - 0.10f) / 0.90f);
                                float subPos = Clamp01((diagTL - 0.34f) / 0.66f);
                                float subA = subBand * subAng * subPos * lightSubEdge;
                                if (subA > 0.002f)
                                    Over(ref gr, ref gg, ref gb, ref ga, 0.14f, 0.24f, 0.38f, subA);
                            }

                            // Layer D: STRICTLY LOCALIZED RAZOR-THIN 135-DEG SPECULAR CATCHLIGHTS
                            if (specGain > 0.01f)
                            {
                                float rimDelta = (edgeDepth - rimCenterPx) * invRimW;
                                float rimFilament = (float)Math.Exp(-rimDelta * rimDelta);

                                if (ndotl > 0.12f && diagTL > 0.34f && rimFilament > 0.004f)
                                {
                                    float ang1 = (ndotl - 0.12f) / 0.88f;
                                    float pos1 = (diagTL - 0.34f) / 0.66f;
                                    float arc1 = (float)Math.Sqrt(ang1) * pos1 * pos1;
                                    float spec1A = rimFilament * arc1 * spec1Peak;
                                    if (spec1A > 0.002f)
                                        Over(ref gr, ref gg, ref gb, ref ga, 1.00f, 1.00f, 1.00f, Math.Min(0.96f, spec1A));
                                }

                                if (ndotl < -0.18f && diagBR > 0.40f && rimFilament > 0.004f)
                                {
                                    float ang2 = (-ndotl - 0.18f) / 0.82f;
                                    float pos2 = (diagBR - 0.40f) / 0.60f;
                                    float arc2 = ang2 * pos2 * pos2;
                                    float spec2A = rimFilament * arc2 * spec2Peak;
                                    if (spec2A > 0.002f)
                                        Over(ref gr, ref gg, ref gb, ref ga, 0.88f, 0.96f, 1.00f, Math.Min(0.78f, spec2A));
                                }
                            }
                        }

                        if (cov < 0.999f)
                        {
                            gr *= cov;
                            gg *= cov;
                            gb *= cov;
                            ga *= cov;
                        }
                        float invGa = 1f - ga;
                        pr = gr + pr * invGa;
                        pg = gg + pg * invGa;
                        pb = gb + pb * invGa;
                        pa = ga + pa * invGa;
                    }

                    if (pa > 0.001f)
                    {
                        int aByte = ClampByte(pa * 255f);
                        if (aByte > 0)
                        {
                            int bByte = Math.Min(aByte, ClampByte(pb * 255f));
                            int gByte = Math.Min(aByte, ClampByte(pg * 255f));
                            int rByte = Math.Min(aByte, ClampByte(pr * 255f));
                            int idx = rowOff + x * 4;
                            buf[idx] = (byte)bByte;
                            buf[idx + 1] = (byte)gByte;
                            buf[idx + 2] = (byte)rByte;
                            buf[idx + 3] = (byte)aByte;
                        }
                    }
                    if (x > previousX + 1)
                        FillSampleSpan(buf, rowOff + previousX * 4, x - previousX);
                    previousX = x;
                    x += x >= flatLeft && x < flatRight ? Math.Min(sampleStep, flatRight - x) : 1;
                }
            }

            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData data = target.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = w * 4;
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(buf, 0, data.Scan0, needed);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(buf, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                target.UnlockBits(data);
            }
        }

        private static float[] BuildBendLut()
        {
            float[] lut = new float[LutSize + 1];
            for (int i = 0; i <= LutSize; i++)
            {
                double x = (double)i / LutSize;
                double u = 1.0 - x;
                double u2 = u * u;
                double u4 = u2 * u2;
                double denom = Math.Pow(Math.Max(0.0, 1.0 - u4), 0.75);
                if (denom < 1e-5)
                {
                    lut[i] = 0.52f;
                    continue;
                }
                double slope = Math.Min((u2 * u) / denom, 8.0);
                double thetaI = Math.Atan(slope);
                double sinT = Math.Sin(thetaI) / 1.5;
                double bend = sinT >= 1.0 ? Math.Sin(thetaI) : Math.Sin(thetaI - Math.Asin(sinT));
                lut[i] = (float)Math.Max(0.0, Math.Min(1.0, bend));
            }
            return lut;
        }

        private static float SampleBend(float u)
        {
            if (u <= 0f) return BendLut[0];
            if (u >= 1f) return 0f;
            float f = u * LutSize;
            int idx = (int)f;
            float frac = f - idx;
            return BendLut[idx] * (1f - frac) + BendLut[idx + 1] * frac;
        }

        private static void FillSampleSpan(byte[] pixels, int start, int count)
        {
            int end = start + count * 4;
            if (pixels[start + 3] == 0 && pixels[end + 3] == 0) return;
            for (int channel = 0; channel < 4; channel++)
            {
                int value = (pixels[start + channel] << 8) + 128;
                int delta = ((pixels[end + channel] - pixels[start + channel]) << 8) / count;
                for (int index = start + 4 + channel; index < end; index += 4)
                {
                    value += delta;
                    pixels[index] = (byte)(value >> 8);
                }
            }
        }

        private static void Over(ref float dr, ref float dg, ref float db, ref float da, float sr, float sg, float sb, float sa)
        {
            float inv = 1f - sa;
            dr = sr * sa + dr * inv;
            dg = sg * sa + dg * inv;
            db = sb * sa + db * inv;
            da = sa + da * inv;
        }

        private static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        private static float Clamp01(float v)
        {
            return v <= 0f ? 0f : (v >= 1f ? 1f : v);
        }

        private static int ClampByte(float v)
        {
            int i = (int)(v + 0.5f);
            return i <= 0 ? 0 : (i >= 255 ? 255 : i);
        }

        public void Dispose()
        {
            if (_cachedGlass != null)
            {
                _cachedGlass.Dispose();
                _cachedGlass = null;
            }
            _pixelScratch = null;
        }
    }
}
