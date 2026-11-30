using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    // Only the readout pixels are drawn here. Mouse input passes to the
    // unpainted owner, including in the gaps between completely transparent pixels.
    internal sealed class HudLayeredWindow : Form
    {
        private Bitmap currentFrame;
        private bool colorKeyMode;

        public HudLayeredWindow(Form owner)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Owner = owner;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                const int Layered = 0x80000, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
                cp.ExStyle |= Layered | Transparent | ToolWindow | NoActivate;
                return cp;
            }
        }

        public void Present(Rectangle bounds, Bitmap frame)
        {
            currentFrame = frame;
            if (!colorKeyMode)
            {
                if (!Visible)
                {
                    if (Bounds != bounds) Bounds = bounds;
                    if (!Upload(Handle, bounds.Location, frame))
                    {
                        SwitchToColorKeyFallback(bounds);
                    }
                    if (!Visible) Show();
                }
                else
                {
                    if (!Upload(Handle, bounds.Location, frame))
                    {
                        SwitchToColorKeyFallback(bounds);
                    }
                }
            }
            else
            {
                if (Bounds != bounds) Bounds = bounds;
                if (!Visible) Show();
            }
            if (colorKeyMode) Invalidate();
        }

        public void MoveOverlayTo(Point location)
        {
            if (!Visible || IsDisposed || !IsHandleCreated) return;
            if (!colorKeyMode)
            {
                const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
                SetWindowPos(Handle, IntPtr.Zero, location.X, location.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            else if (Location != location)
            {
                Location = location;
            }
        }

        private void SwitchToColorKeyFallback(Rectangle bounds)
        {
            // A color-keyed presenter also leaves all the empty space transparent.
            // The key is close to the glyph shadow to avoid a bright fringe.
            colorKeyMode = true;
            BackColor = Theme.IsDark ? Color.FromArgb(8, 9, 10) : Color.FromArgb(248, 249, 250);
            TransparencyKey = BackColor;
            if (Bounds != bounds) Bounds = bounds;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (colorKeyMode && currentFrame != null)
            {
                e.Graphics.Clear(TransparencyKey);
                e.Graphics.DrawImageUnscaled(currentFrame, Point.Empty);
            }
        }

        private static bool Upload(IntPtr window, Point destination, Bitmap premultipliedFrame)
        {
            // A screen-compatible memory DC is enough. The destination uses the default screen palette.
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr dib = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                Size size = premultipliedFrame.Size;
                var header = new BitmapInfoHeader {
                    Size = (uint)Marshal.SizeOf(typeof(BitmapInfoHeader)), Width = size.Width, Height = -size.Height,
                    Planes = 1, BitCount = 32
                };
                IntPtr bits;
                dib = CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero) return false;
                CopyFrame(premultipliedFrame, bits);

                previous = SelectObject(dc, dib);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return false;
                var origin = Point.Empty;
                var blend = new BlendFunction { ConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
                return UpdateLayeredWindow(window, IntPtr.Zero, ref destination, ref size, dc,
                    ref origin, 0, ref blend, 2); // ULW_ALPHA; atomically updates location, size, and pixels.
            }
            catch (ExternalException) { return false; }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
                DeleteDC(dc);
                if (dib != IntPtr.Zero) DeleteObject(dib);
            }
        }

        private static void CopyFrame(Bitmap frame, IntPtr bits)
        {
            // The negative DIB height makes row zero the top row. PArgb already has premultiplied BGRA bytes.
            var rect = new Rectangle(Point.Empty, frame.Size);
            BitmapData data = frame.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = checked(frame.Width * 4);
                if (data.Stride == rowBytes)
                {
                    MoveMemory(bits, data.Scan0, new UIntPtr(checked((uint)((long)rowBytes * frame.Height))));
                }
                else
                {
                    for (int y = 0; y < frame.Height; y++)
                        MoveMemory(IntPtr.Add(bits, checked(y * rowBytes)), IntPtr.Add(data.Scan0, checked(y * data.Stride)), (UIntPtr)(uint)rowBytes);
                }
            }
            finally { frame.UnlockBits(data); }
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

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction { public byte Op, Flags, ConstantAlpha, AlphaFormat; }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr reference);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info,
            uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void MoveMemory(IntPtr dest, IntPtr src, UIntPtr length);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screenDC,
            ref Point destination, ref Size size, IntPtr sourceDC, ref Point source, uint colorKey, ref BlendFunction blend, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
            int x, int y, int cx, int cy, uint flags);
    }
}
