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
        private bool excludeFromCapture;
        private IntPtr memoryDC, dib, bits, originalBitmap;
        private Size dibCapacity;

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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDisplayAffinity();
        }

        public void SetExcludeFromCapture(bool exclude)
        {
            if (excludeFromCapture == exclude) return;
            excludeFromCapture = exclude;
            ApplyDisplayAffinity();
        }

        private void ApplyDisplayAffinity()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                const uint WdaNone = 0x00000000;
                const uint WdaExcludeFromCapture = 0x00000011;
                SetWindowDisplayAffinity(Handle, excludeFromCapture ? WdaExcludeFromCapture : WdaNone);
            }
            catch (Exception) { }
        }

        public void Present(Rectangle bounds, Bitmap frame)
        {
            currentFrame = frame;
            if (!colorKeyMode)
            {
                if (!Visible)
                {
                    if (Bounds != bounds) Bounds = bounds;
                    if (!Upload(Handle, bounds, frame))
                    {
                        SwitchToColorKeyFallback(bounds);
                    }
                    if (!Visible) Show();
                }
                else
                {
                    if (!Upload(Handle, bounds, frame))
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
            ReleaseUploadSurface();
            BackColor = Theme.IsDark ? Color.FromArgb(8, 9, 10) : Color.FromArgb(248, 249, 250);
            TransparencyKey = BackColor;
            if (Bounds != bounds) Bounds = bounds;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (colorKeyMode && currentFrame != null)
            {
                e.Graphics.Clear(TransparencyKey);
                e.Graphics.DrawImageUnscaledAndClipped(currentFrame, ClientRectangle);
            }
        }

        internal static Size BufferCapacity(Size current, Size needed)
        {
            return new Size(Math.Max(current.Width, ((needed.Width + 63) / 64) * 64),
                Math.Max(current.Height, ((needed.Height + 31) / 32) * 32));
        }

        private bool Upload(IntPtr window, Rectangle bounds, Bitmap premultipliedFrame)
        {
            try
            {
                Size size = bounds.Size;
                Point destination = bounds.Location;
                if (!EnsureUploadSurface(premultipliedFrame.Size)) return false;
                CopyFrame(premultipliedFrame, size);
                var origin = Point.Empty;
                var blend = new BlendFunction { ConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
                return UpdateLayeredWindow(window, IntPtr.Zero, ref destination, ref size, memoryDC,
                    ref origin, 0, ref blend, 2); // ULW_ALPHA; atomically updates location, size, and pixels.
            }
            catch (ExternalException) { return false; }
        }

        private bool EnsureUploadSurface(Size size)
        {
            if (dib != IntPtr.Zero && size.Width <= dibCapacity.Width && size.Height <= dibCapacity.Height)
                return true;
            if (memoryDC == IntPtr.Zero) memoryDC = CreateCompatibleDC(IntPtr.Zero);
            if (memoryDC == IntPtr.Zero) return false;

            // Grow in tiles so the hundreds of intermediate hover sizes can share a DIB.
            Size capacity = BufferCapacity(dibCapacity, size);
            int width = capacity.Width, height = capacity.Height;
            var header = new BitmapInfoHeader {
                Size = (uint)Marshal.SizeOf(typeof(BitmapInfoHeader)), Width = width, Height = -height,
                Planes = 1, BitCount = 32
            };
            IntPtr nextBits;
            IntPtr next = CreateDIBSection(memoryDC, ref header, 0, out nextBits, IntPtr.Zero, 0);
            if (next == IntPtr.Zero) return false;
            IntPtr previous = nextBits == IntPtr.Zero ? IntPtr.Zero : SelectObject(memoryDC, next);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
            {
                DeleteObject(next);
                return false;
            }
            if (dib == IntPtr.Zero) originalBitmap = previous;
            else DeleteObject(dib);
            dib = next;
            bits = nextBits;
            dibCapacity = new Size(width, height);
            return true;
        }

        private void CopyFrame(Bitmap frame, Size size)
        {
            // The negative DIB height makes row zero the top row. PArgb already has premultiplied BGRA bytes.
            var rect = new Rectangle(0, 0, frame.Width, size.Height);
            BitmapData data = frame.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = checked(size.Width * 4);
                int dibStride = checked(dibCapacity.Width * 4);
                if (frame.Width == dibCapacity.Width && data.Stride == dibStride)
                {
                    MoveMemory(bits, data.Scan0, new UIntPtr(checked((uint)((long)dibStride * size.Height))));
                }
                else
                {
                    for (int y = 0; y < size.Height; y++)
                        MoveMemory(IntPtr.Add(bits, checked(y * dibStride)), IntPtr.Add(data.Scan0, checked(y * data.Stride)), (UIntPtr)(uint)rowBytes);
                }
            }
            finally { frame.UnlockBits(data); }
        }

        private void ReleaseUploadSurface()
        {
            if (memoryDC != IntPtr.Zero)
            {
                if (originalBitmap != IntPtr.Zero) SelectObject(memoryDC, originalBitmap);
                DeleteDC(memoryDC);
            }
            if (dib != IntPtr.Zero) DeleteObject(dib);
            memoryDC = dib = bits = originalBitmap = IntPtr.Zero;
            dibCapacity = Size.Empty;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseUploadSurface();
            base.Dispose(disposing);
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
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    }

    /// <summary>
    /// UI-thread DirectComposition host window for the native liquid-glass backdrop.
    /// Owning this HWND on the same UI thread as MiniHudForm and HudLayeredWindow lets
    /// BeginDeferWindowPos move all three windows atomically in one kernel transaction
    /// with zero cross-thread stalls and zero text/glass detachment during 1000 Hz drags.
    /// </summary>
    internal sealed class HudBackdropHostWindow : Form
    {
        private bool _captureExcluded;

        public bool CaptureExclusionSucceeded { get { return _captureExcluded; } }

        public HudBackdropHostWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "";
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                const int NoRedir = 0x00200000;
                const int Layered = 0x00080000;
                const int Transparent = 0x00000020;
                const int ToolWindow = 0x00000080;
                const int NoActivate = 0x08000000;
                const int TopMostStyle = 0x00000008;
                cp.ExStyle |= NoRedir | Layered | Transparent | ToolWindow | NoActivate | TopMostStyle;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                const uint LwaAlpha = 0x00000002;
                SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
                const uint WdaExcludeFromCapture = 0x00000011;
                _captureExcluded = SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture);
            }
            catch (Exception)
            {
                _captureExcluded = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WmEraseBkgnd = 0x0014;
            const int WmNcHitTest = 0x0084;
            const int WmMouseActivate = 0x0021;
            if (m.Msg == WmEraseBkgnd) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WmNcHitTest) { m.Result = (IntPtr)(-1); return; } // HTTRANSPARENT
            if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)3; return; } // MA_NOACTIVATE
            base.WndProc(ref m);
        }

        public void ShowBehind(IntPtr anchorHwnd, Rectangle bounds)
        {
            if (IsDisposed) return;
            IntPtr h = Handle;
            const uint SwpNoActivate = 0x0010, SwpShowWindow = 0x0040;
            IntPtr after = anchorHwnd != IntPtr.Zero ? anchorHwnd : (IntPtr)(-1);
            SetWindowPos(h, after, bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height),
                SwpNoActivate | SwpShowWindow);
            if (!Visible) Show();
            SetWindowPos(h, after, bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height),
                SwpNoActivate);
        }

        /// <summary>
        /// Computes a compact DirectComposition stage rect around the active HUD (collapsed +
        /// expanded + liquid-edge ear fillets) and optional companion Tweaks panel.
        /// Keeping the DComp host window compact (typically ~3% of the monitor) guarantees
        /// Windows 10/11 explorer.exe NEVER classifies it as a fullscreen/rude overlay and
        /// NEVER blocks auto-hide taskbar summoning, while letting the top/left/right edges
        /// reach exact physical pixel 0 for seamless screen-border liquid glass fusion.
        /// </summary>
        public static Rectangle ComputeCompactStageBounds(
            Rectangle pillRect,
            Size expandedPillSize,
            HudOverlayMargins margins,
            int earPadPx,
            Rectangle companionBounds,
            Rectangle monitorBounds)
        {
            Rectangle mon = monitorBounds;
            if (mon.Width < 1 || mon.Height < 1)
                mon = new Rectangle(0, 0, 1920, 1080);

            int padX = margins.Left + margins.Right + earPadPx + Theme.S(24);
            int padY = margins.Top + margins.Bottom + earPadPx + Theme.S(24);
            int maxW = Math.Max(pillRect.Width, expandedPillSize.Width);
            int maxH = Math.Max(pillRect.Height, expandedPillSize.Height);

            int cx = pillRect.X + pillRect.Width / 2;
            int cy = pillRect.Y + pillRect.Height / 2;

            // Cover expansion in ALL 4 directions (down from Top, up from Bottom, right from Left, left from Right)
            int left = Math.Min(pillRect.Left, pillRect.Right - maxW) - padX;
            int right = Math.Max(pillRect.Right, pillRect.Left + maxW) + padX;
            int top = Math.Min(pillRect.Top, pillRect.Bottom - maxH) - padY;
            int bottom = Math.Max(pillRect.Bottom, pillRect.Top + maxH) + padY;

            Rectangle u = Rectangle.FromLTRB(left, top, right, bottom);
            if (!companionBounds.IsEmpty && companionBounds.Width > 0 && companionBounds.Height > 0)
            {
                Rectangle compInflated = Rectangle.Inflate(companionBounds,
                    margins.Left + Theme.S(28),
                    margins.Top + Theme.S(28));
                u = Rectangle.Union(u, compInflated);
            }

            Rectangle clipped = Rectangle.Intersect(u, mon);
            if (clipped.Width < 16 || clipped.Height < 16)
                clipped = new Rectangle(mon.Left, mon.Top, Math.Min(mon.Width, 640), Math.Min(mon.Height, 320));

            // Never allow the host window to span full monitor width AND height (prevents fullscreen detection)
            int minBottomReserve = Math.Max(48, Theme.S(40));
            if (clipped.Width >= mon.Width - 16 && clipped.Height >= mon.Height - minBottomReserve)
            {
                clipped = new Rectangle(clipped.X, clipped.Y, clipped.Width, Math.Max(64, mon.Height - minBottomReserve));
            }
            return clipped;
        }

        /// <summary>
        /// Computes a drag-only DirectComposition stage rect that leaves a safe bottom clearance
        /// so even mid-drag Windows 10/11 explorer.exe never triggers fullscreen taskbar suppression.
        /// </summary>
        public static Rectangle ComputeSafeStageBounds(Rectangle virtualScreenBounds)
        {
            Rectangle target = virtualScreenBounds;
            if (target.Width < 1 || target.Height < 1)
                target = new Rectangle(0, 0, 1920, 1080);
            int bottomClearance = Math.Max(52, Theme.S(44));
            if (target.Width > 32 && target.Height > bottomClearance + 64)
                return new Rectangle(target.X, target.Y, target.Width, target.Height - bottomClearance);
            return target;
        }

        /// <summary>
        /// Sizes this zero-VRAM WS_EX_NOREDIRECTIONBITMAP stage window to the safe stage rect
        /// so the DirectComposition visual moves solely via SetOffsetX/Y + Commit() with zero
        /// SetWindowPos calls during drag, spring glide, or hover expand.
        /// </summary>
        public void SyncToVirtualScreenBehind(IntPtr anchorHwnd, Rectangle stageBounds)
        {
            if (IsDisposed) return;
            Rectangle target = stageBounds;
            if (target.Width < 1 || target.Height < 1)
                target = ComputeSafeStageBounds(SystemInformation.VirtualScreen);
            if (!Visible)
            {
                ShowBehind(anchorHwnd, target);
                return;
            }
            if (Bounds != target)
            {
                SetBoundsBehind(anchorHwnd, target);
            }
            else
            {
                EnsureBehind(anchorHwnd);
            }
        }

        public void SetBoundsBehind(IntPtr anchorHwnd, Rectangle bounds)
        {
            if (IsDisposed || !IsHandleCreated) return;
            const uint SwpNoActivate = 0x0010;
            IntPtr after = anchorHwnd != IntPtr.Zero ? anchorHwnd : (IntPtr)(-1);
            SetWindowPos(Handle, after, bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height),
                SwpNoActivate);
        }

        public void EnsureBehind(IntPtr anchorHwnd)
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            const uint SwpNoMove = 0x0002, SwpNoSize = 0x0001, SwpNoActivate = 0x0010;
            IntPtr after = anchorHwnd != IntPtr.Zero ? anchorHwnd : (IntPtr)(-1);
            SetWindowPos(Handle, after, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }

        public void EnsureBehindAll(IntPtr hwndA, IntPtr hwndB)
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            if (hwndB == IntPtr.Zero) { EnsureBehind(hwndA); return; }
            if (hwndA == IntPtr.Zero) { EnsureBehind(hwndB); return; }
            // Place this stage immediately below whichever of hwndA / hwndB is lower in Z-order
            // so BOTH invisible hit-target forms receive clicks cleanly without fighting each other.
            const uint GwHwndNext = 2;
            IntPtr lower = hwndA;
            IntPtr cur = hwndA;
            for (int i = 0; i < 64 && cur != IntPtr.Zero; i++)
            {
                cur = GetWindow(cur, GwHwndNext);
                if (cur == hwndB) { lower = hwndB; break; }
            }
            EnsureBehind(lower);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
            int x, int y, int cx, int cy, uint flags);
    }

    internal static class HudWindowSync
    {
        public static void MoveHudStackAtomic(
            IntPtr hudHwnd, Point hudLoc,
            IntPtr overlayHwnd, Point overlayLoc,
            IntPtr backdropHwnd)
        {
            const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
            int count = (hudHwnd != IntPtr.Zero ? 1 : 0)
                      + (overlayHwnd != IntPtr.Zero ? 1 : 0)
                      + (backdropHwnd != IntPtr.Zero ? 1 : 0);
            if (count == 0) return;

            IntPtr hdwp = BeginDeferWindowPos(count);
            if (hdwp == IntPtr.Zero) return;

            if (overlayHwnd != IntPtr.Zero)
                hdwp = DeferWindowPos(hdwp, overlayHwnd, IntPtr.Zero, overlayLoc.X, overlayLoc.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            if (hdwp != IntPtr.Zero && hudHwnd != IntPtr.Zero)
                hdwp = DeferWindowPos(hdwp, hudHwnd, IntPtr.Zero, hudLoc.X, hudLoc.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            if (hdwp != IntPtr.Zero && backdropHwnd != IntPtr.Zero)
                hdwp = DeferWindowPos(hdwp, backdropHwnd, IntPtr.Zero, overlayLoc.X, overlayLoc.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

            if (hdwp != IntPtr.Zero)
                EndDeferWindowPos(hdwp);
        }

        [DllImport("user32.dll")] private static extern IntPtr BeginDeferWindowPos(int nNumWindows);
        [DllImport("user32.dll")] private static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);
    }
}
