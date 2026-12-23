using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    // Kora creative v5: shared brand chrome (VIS chamfer + Signal Core diamond, recorder tape ruler)
    internal static class KoraChrome
    {
        private static Color Band { get { return Theme.IsDark ? Color.FromArgb(10, 10, 9) : Color.FromArgb(20, 20, 19); } }

        public static GraphicsPath Chamfer(RectangleF r, float c)
        {
            c = Math.Max(1f, Math.Min(c, Math.Min(r.Width, r.Height) * 0.3f));
            var p = new GraphicsPath();
            p.AddPolygon(new[]
            {
                new PointF(r.Left + c, r.Top), new PointF(r.Right - c, r.Top), new PointF(r.Right, r.Top + c),
                new PointF(r.Right, r.Bottom - c), new PointF(r.Right - c, r.Bottom), new PointF(r.Left + c, r.Bottom),
                new PointF(r.Left, r.Bottom - c), new PointF(r.Left, r.Top + c)
            });
            return p;
        }

        // Kora creative v9: square-ended path for thin indicator bars and fills
        public static GraphicsPath Flat(RectangleF r)
        {
            var p = new GraphicsPath();
            p.AddRectangle(r);
            return p;
        }

        public static int DrawSectionTab(Graphics g, int x, int y, string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            Font f = Theme.FontCardTitle;
            TextFormatFlags mf = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            int tw = TextRenderer.MeasureText(g, text, f, Size.Empty, mf).Width;
            int h = Theme.S(20), padL = Theme.S(19), padR = Theme.S(10);
            var r = new RectangleF(x, y, tw + padL + padR, h);
            SmoothingMode oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Chamfer(r, Theme.Sf(5f)))
            using (var b = new SolidBrush(Band))
            {
                g.FillPath(b, p);
                if (Theme.IsDark)
                {
                    // Kora creative v9: faint outline keeps the chamfer readable on dark cards
                    using (var op = new Pen(Theme.WithAlpha(Theme.TextMuted, 90), 1f)) g.DrawPath(op, p);
                }
            }
            float d = Theme.Sf(3.2f), dcx = x + Theme.Sf(9.5f), dcy = y + h * 0.5f;
            using (var lb = new SolidBrush(Theme.Lime))
            {
                g.FillPolygon(lb, new[] { new PointF(dcx, dcy - d), new PointF(dcx + d, dcy), new PointF(dcx, dcy + d), new PointF(dcx - d, dcy) });
            }
            g.SmoothingMode = oldSm;
            TextRenderer.DrawText(g, text, f, new Rectangle(x + padL, y, tw + 2, h), Color.FromArgb(244, 243, 238), Band,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            return (int)r.Width;
        }

        public static void DrawTapeRuler(Graphics g, RectangleF plot)
        {
            if (plot.Width < 20f || plot.Height < 10f) return;
            SmoothingMode oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            int dotStep = Math.Max(4, Theme.S(6));
            using (var dot = new SolidBrush(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 135 : 60)))
            {
                for (int k = 1; k <= 3; k++)
                {
                    int gy = (int)Math.Round(plot.Bottom - plot.Height * k / 4f);
                    for (float gx = plot.X; gx < plot.Right; gx += dotStep) g.FillRectangle(dot, (int)gx, gy, 1, 1);
                }
            }
            float by = plot.Bottom - 0.5f;
            using (var basePen = new Pen(Theme.HairlineStrong, 1f))
            {
                g.DrawLine(basePen, plot.X, by, plot.Right, by);
            }
            float step = Theme.Sf(8f);
            int n = (int)(plot.Width / step);
            using (var minor = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 120 : 110), 1f))
            using (var major = new Pen(Theme.TextSecondary, 1f))
            {
                for (int i = 0; i <= n; i++)
                {
                    float tx = (float)Math.Round(plot.Right - i * step) - 0.5f;
                    bool isMajor = i % 5 == 0;
                    g.DrawLine(isMajor ? major : minor, tx, by, tx, by - (isMajor ? Theme.Sf(6f) : Theme.Sf(3f)));
                }
            }
            // Lime "now" head at the right edge of the tape
            using (var head = new SolidBrush(Theme.Lime))
            {
                g.FillRectangle(head, plot.Right - Theme.Sf(2f), by - Theme.Sf(8f), Theme.Sf(2f), Theme.Sf(8f));
            }
            g.SmoothingMode = oldSm;
        }

        // Kora creative v6: discrete cell bars (same cell language as the counter wheels)
        private static int CellCount(RectangleF t) { return Math.Max(8, (int)(t.Width / Theme.Sf(6f))); }

        public static void DrawCellTrack(Graphics g, RectangleF t, Color c)
        {
            if (t.Width < 8f) return;
            int n = CellCount(t); float step = t.Width / n, gap = Math.Max(1f, Theme.Sf(1.5f));
            using (var b = new SolidBrush(c))
                for (int i = 0; i < n; i++) g.FillRectangle(b, t.X + i * step, t.Y, step - gap, t.Height);
        }

        public static PointF[] Diamond(float cx, float cy, float r)
        {
            return new[] { new PointF(cx, cy - r), new PointF(cx + r, cy), new PointF(cx, cy + r), new PointF(cx - r, cy) };
        }

        public static void DrawCellFill(Graphics g, RectangleF t, float frac, Color c)
        {
            if (t.Width < 8f) return;
            int n = CellCount(t); float step = t.Width / n, gap = Math.Max(1f, Theme.Sf(1.5f));
            int lit = Math.Max(1, Math.Min(n, (int)Math.Round(Math.Max(0f, Math.Min(1f, frac)) * n)));
            using (var b = new SolidBrush(c))
                for (int i = 0; i < lit; i++) g.FillRectangle(b, t.X + i * step, t.Y, step - gap, t.Height);
        }
    }
}
