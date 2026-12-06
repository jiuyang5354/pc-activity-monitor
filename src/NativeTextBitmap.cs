using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PcActivityMonitor
{
    internal static class NativeTextBitmap
    {
        public static void PaintOpaque(Bitmap bitmap, Color background, Action<Graphics> paint)
        {
            // TextRenderer uses GDI. Give it the same DC that holds the painted
            // background so Windows can blend the subpixel edges against the actual colors.
            using (Graphics image = Graphics.FromImage(bitmap))
            {
                IntPtr dc = image.GetHdc();
                try
                {
                    using (Graphics canvas = Graphics.FromHdc(dc))
                    {
                        canvas.Clear(background);
                        canvas.SmoothingMode = SmoothingMode.AntiAlias;
                        paint(canvas);
                    }
                }
                finally { image.ReleaseHdc(dc); }
            }
        }

        public static void PaintTransparent(Bitmap layer, Action<Graphics> paint)
        {
            // A native DC supplies RGB, not usable alpha. Rendering over black
            // and white recovers coverage for rounded edges, glows and empty padding.
            // Glyphs on opaque card faces have identical RGB in both passes.
            PaintOpaque(layer, Color.Black, paint);
            using (var white = new Bitmap(layer.Width, layer.Height, PixelFormat.Format32bppRgb))
            {
                PaintOpaque(white, Color.White, paint);
                var bounds = new Rectangle(Point.Empty, layer.Size);
                BitmapData result = layer.LockBits(bounds, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
                try
                {
                    BitmapData light = white.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try { RestoreCoverage(bounds.Size, result, light); }
                    finally { white.UnlockBits(light); }
                }
                finally { layer.UnlockBits(result); }
            }
        }

        private static void RestoreCoverage(Size size, BitmapData result, BitmapData light)
        {
            int[] pixels = new int[size.Width], white = new int[size.Width];
            for (int y = 0; y < size.Height; y++)
            {
                IntPtr dest = IntPtr.Add(result.Scan0, y * result.Stride);
                Marshal.Copy(dest, pixels, 0, size.Width);
                Marshal.Copy(IntPtr.Add(light.Scan0, y * light.Stride), white, 0, size.Width);
                for (int x = 0; x < size.Width; x++)
                {
                    int rgb = pixels[x] & 0xffffff, other = white[x] & 0xffffff;
                    int alpha = 255;
                    if (rgb != other)
                    {
                        int red = (other >> 16) - (rgb >> 16);
                        int green = ((other >> 8) & 255) - ((rgb >> 8) & 255);
                        int blue = (other & 255) - (rgb & 255);
                        alpha -= Math.Max(0, Math.Min(red, Math.Min(green, blue)));
                    }
                    pixels[x] = (alpha << 24) | rgb;
                }
                Marshal.Copy(pixels, 0, dest, size.Width);
            }
        }
    }
}
