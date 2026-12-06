$ErrorActionPreference = 'Stop'
$cacheSource = Join-Path $PSScriptRoot '..\src\NativeTextBitmap.cs'
$check = @'
namespace PcActivityMonitor
{
    using System;
    using System.Drawing;
    using System.Drawing.Imaging;
    using System.Windows.Forms;

    public static class NativeTextBitmapChecks
    {
        const string Sample = "\u7535\u6e90 100% 15.9 V";
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        public static void Run()
        {
            foreach (float scale in new[] { 1f, 1.5f, 2f })
            foreach (bool dark in new[] { false, true })
            using (var font = new Font("Microsoft YaHei UI", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                Color face = dark ? Color.FromArgb(40, 42, 48) : Color.FromArgb(233, 234, 237);
                Color ink = dark ? Color.WhiteSmoke : Color.FromArgb(31, 37, 43);
                Color outside = dark ? Color.PaleGreen : Color.Indigo;
                var card = new Rectangle(6, 4, (int)(150 * scale), (int)(25 * scale));
                var size = new Size(card.Width + 12, card.Height + 8);
                Action<Graphics> paint = delegate(Graphics g)
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                    using (var brush = new SolidBrush(face)) g.FillRectangle(brush, card);
                    TextRenderer.DrawText(g, Sample, font, card, ink, Flags);
                };
                using (var expected = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb))
                using (var opaque = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
                using (var transparent = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
                using (var composite = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb))
                {
                    // Supplying the known background explicitly gives GDI an independent reference.
                    using (var g = Graphics.FromImage(expected))
                    using (var brush = new SolidBrush(face))
                    {
                        g.Clear(outside);
                        g.FillRectangle(brush, card);
                        TextRenderer.DrawText(g, Sample, font, card, ink, face, Flags);
                    }
                    NativeTextBitmap.PaintOpaque(opaque, outside, paint);
                    NativeTextBitmap.PaintTransparent(transparent, paint);
                    using (var g = Graphics.FromImage(composite))
                    {
                        g.Clear(outside);
                        g.DrawImageUnscaled(transparent, 0, 0);
                    }
                    int glyphPixels = 0;
                    for (int y = 0; y < size.Height; y++)
                    for (int x = 0; x < size.Width; x++)
                    {
                        int reference = expected.GetPixel(x, y).ToArgb();
                        if (card.Contains(x, y) && reference != face.ToArgb()) glyphPixels++;
                        if (opaque.GetPixel(x, y).ToArgb() != reference || composite.GetPixel(x, y).ToArgb() != reference)
                            throw new Exception(String.Format("Mismatch at ({0},{1}), scale {2}, dark={3}: expected {4:X8}, opaque {5:X8}, composite {6:X8}.",
                                x, y, scale, dark, reference, opaque.GetPixel(x, y).ToArgb(), composite.GetPixel(x, y).ToArgb()));
                    }
                    if (glyphPixels == 0 || transparent.GetPixel(0, 0).A != 0)
                        throw new Exception("Expected visible text and a transparent margin.");
                }
            }
        }
    }
}
'@
Add-Type -TypeDefinition ([IO.File]::ReadAllText($cacheSource) + [Environment]::NewLine + $check) -ReferencedAssemblies System.Drawing,System.Windows.Forms
[PcActivityMonitor.NativeTextBitmapChecks]::Run()
Write-Output 'Native text matches the GDI reference on opaque and transparent caches at 100%, 150% and 200%.'
