using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Modern, theme-aware (Light + Dark), DPI-scaled ContextMenuStrip matching Kora's
    /// architectural card aesthetic: Win11 hardware DWM rounded corners (with Win10 fallback),
    /// airy 4 DIP outer frame, 6 DIP rounded hover pills, crisp 1.75px vector checkmarks and
    /// chevrons, subtle 1px hairlines, and automatic styling of all nested submenus.
    /// </summary>
    internal sealed class KoraContextMenuStrip : ContextMenuStrip
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        private static readonly KoraMenuRenderer SharedRenderer = new KoraMenuRenderer();

        public KoraContextMenuStrip()
        {
            Renderer = SharedRenderer;
            ShowImageMargin = false;
            ShowCheckMargin = true;
            DropShadowEnabled = true;
            AutoClose = true;
            ApplyKoraThemeMetrics();
        }

        private void ApplyKoraThemeMetrics()
        {
            Font = Theme.FontBody;
            BackColor = GetMenuBackground();
            ForeColor = Theme.TextPrimary;
            Padding = new Padding(0, Theme.S(5), 0, Theme.S(5));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundedDwmFrame(Handle);
        }

        protected override void OnOpening(CancelEventArgs e)
        {
            ApplyKoraThemeMetrics();
            StyleItemsRecursive(Items);
            if (IsHandleCreated) ApplyRoundedDwmFrame(Handle);
            base.OnOpening(e);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ApplyFallbackRoundedRegionIfNeeded(this);
        }

        internal static Color GetMenuBackground()
        {
            return Theme.IsDark ? Color.FromArgb(22, 24, 30) : Color.FromArgb(255, 255, 255);
        }

        internal static Color GetMenuBorderColor()
        {
            return Theme.IsDark ? Color.FromArgb(52, 56, 68) : Color.FromArgb(218, 220, 226);
        }

        internal static bool IsDestructiveItem(ToolStripItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Text)) return false;
            return item.Text.IndexOf("退出", StringComparison.Ordinal) >= 0;
        }

        private static void StyleItemsRecursive(ToolStripItemCollection items)
        {
            if (items == null) return;
            int itemPadH = Theme.S(6);
            int itemPadV = Theme.S(5);
            int minItemH = Theme.S(30);
            int sepH = Theme.S(11);

            for (int i = 0; i < items.Count; i++)
            {
                ToolStripItem raw = items[i];
                if (raw == null) continue;

                var sep = raw as ToolStripSeparator;
                if (sep != null)
                {
                    sep.AutoSize = false;
                    sep.Height = sepH;
                    sep.Margin = new Padding(0);
                    continue;
                }

                var mi = raw as ToolStripMenuItem;
                if (mi != null)
                {
                    mi.Font = mi.Checked ? Theme.FontBodyMedium : Theme.FontBody;
                    mi.ForeColor = IsDestructiveItem(mi) ? Theme.Red : (mi.Checked ? Theme.Accent : Theme.TextPrimary);
                    mi.Padding = new Padding(itemPadH, itemPadV, Theme.S(12), itemPadV);
                    mi.Margin = new Padding(0, Theme.S(1), 0, Theme.S(1));
                    mi.AutoSize = true;
                    if (mi.Height < minItemH) mi.Height = minItemH;

                    if (mi.HasDropDownItems)
                    {
                        var drop = mi.DropDown as ToolStripDropDownMenu;
                        if (drop != null)
                        {
                            StyleNestedDropDown(drop);
                            StyleItemsRecursive(drop.Items);
                        }
                    }
                }
            }
        }

        private static void StyleNestedDropDown(ToolStripDropDownMenu drop)
        {
            if (drop == null) return;
            drop.Renderer = SharedRenderer;
            drop.ShowImageMargin = false;
            drop.ShowCheckMargin = true;
            drop.DropShadowEnabled = true;
            drop.Font = Theme.FontBody;
            drop.BackColor = GetMenuBackground();
            drop.ForeColor = Theme.TextPrimary;
            drop.Padding = new Padding(0, Theme.S(5), 0, Theme.S(5));

            if (!object.Equals(drop.Tag, "KoraStyled"))
            {
                drop.Tag = "KoraStyled";
                drop.Opening += delegate
                {
                    drop.Font = Theme.FontBody;
                    drop.BackColor = GetMenuBackground();
                    drop.ForeColor = Theme.TextPrimary;
                    StyleItemsRecursive(drop.Items);
                    if (drop.IsHandleCreated) ApplyRoundedDwmFrame(drop.Handle);
                };
                drop.HandleCreated += delegate
                {
                    ApplyRoundedDwmFrame(drop.Handle);
                };
                drop.SizeChanged += delegate
                {
                    ApplyFallbackRoundedRegionIfNeeded(drop);
                };
            }
            if (drop.IsHandleCreated) ApplyRoundedDwmFrame(drop.Handle);
        }

        internal static bool IsWindows11OrNewer()
        {
            try
            {
                Version v = Environment.OSVersion.Version;
                return v.Major > 10 || (v.Major == 10 && v.Build >= 22000);
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void ApplyRoundedDwmFrame(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int dark = Theme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                Color b = GetMenuBorderColor();
                int colorRef = b.R | (b.G << 8) | (b.B << 16);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
            }
            catch (Exception) { }
        }

        private static void ApplyFallbackRoundedRegionIfNeeded(Control ctrl)
        {
            if (ctrl == null || ctrl.IsDisposed || ctrl.Width < 12 || ctrl.Height < 12) return;
            if (IsWindows11OrNewer())
            {
                if (ctrl.Region != null)
                {
                    Region old = ctrl.Region;
                    ctrl.Region = null;
                    old.Dispose();
                }
                return;
            }
            try
            {
                using (GraphicsPath path = Theme.CreateRoundedRect(new RectangleF(0f, 0f, ctrl.Width, ctrl.Height), Theme.Sf(8f)))
                {
                    Region prev = ctrl.Region;
                    ctrl.Region = new Region(path);
                    if (prev != null) prev.Dispose();
                }
            }
            catch (Exception) { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }

    internal sealed class KoraMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return KoraContextMenuStrip.GetMenuBackground(); } }
        public override Color ImageMarginGradientBegin { get { return KoraContextMenuStrip.GetMenuBackground(); } }
        public override Color ImageMarginGradientMiddle { get { return KoraContextMenuStrip.GetMenuBackground(); } }
        public override Color ImageMarginGradientEnd { get { return KoraContextMenuStrip.GetMenuBackground(); } }
        public override Color MenuBorder { get { return KoraContextMenuStrip.GetMenuBorderColor(); } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Theme.RowHover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.RowHover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.RowHover; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.Picked; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.Picked; } }
        public override Color SeparatorDark { get { return Theme.Hairline; } }
        public override Color SeparatorLight { get { return Color.Transparent; } }
    }

    internal sealed class KoraMenuRenderer : ToolStripProfessionalRenderer
    {
        public KoraMenuRenderer() : base(new KoraMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var bg = new SolidBrush(KoraContextMenuStrip.GetMenuBackground()))
            {
                g.FillRectangle(bg, e.AffectedBounds);
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // Keep the menu card completely unified with zero legacy grey side gutter.
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // On Windows 11, DWMWA_WINDOW_CORNER_PREFERENCE + DWMWA_BORDER_COLOR renders a crisp
            // hardware-antialiased rounded border; drawing a GDI square rect would leave corner dots.
            if (KoraContextMenuStrip.IsWindows11OrNewer()) return;
            Graphics g = e.Graphics;
            Rectangle r = e.AffectedBounds;
            if (r.Width < 2 || r.Height < 2) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath gp = Theme.CreateRoundedRect(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), Theme.Sf(8f)))
            using (var pen = new Pen(KoraContextMenuStrip.GetMenuBorderColor(), 1f))
            {
                g.DrawPath(pen, gp);
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            if (item == null) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var mi = item as ToolStripMenuItem;
            bool checkedItem = mi != null && mi.Checked;
            bool destructive = KoraContextMenuStrip.IsDestructiveItem(item);
            bool highlighted = item.Enabled && (item.Selected || item.Pressed);

            if (!highlighted && !checkedItem) return;

            float menuLeftLocal = -item.Bounds.Left;
            float menuRightLocal = (e.ToolStrip != null ? e.ToolStrip.Width : item.Width) - item.Bounds.Left;
            float padX = Theme.S(6);
            float padY = Theme.S(1);
            var pill = new RectangleF(
                menuLeftLocal + padX,
                padY,
                Math.Max(8f, (menuRightLocal - menuLeftLocal) - padX * 2f - 1f),
                Math.Max(8f, item.Height - padY * 2f - 1f));
            float radius = Theme.Sf(6f);

            Color fill;
            Color border = Color.Empty;

            if (highlighted)
            {
                if (destructive)
                {
                    fill = Theme.IsDark ? Color.FromArgb(52, 220, 38, 38) : Color.FromArgb(24, 220, 38, 38);
                    border = Theme.IsDark ? Color.FromArgb(95, 248, 113, 113) : Color.FromArgb(64, 220, 38, 38);
                }
                else if (checkedItem)
                {
                    fill = Theme.IsDark ? Color.FromArgb(46, 59, 130, 246) : Color.FromArgb(232, 241, 255);
                    border = Theme.IsDark ? Color.FromArgb(90, 96, 165, 250) : Color.FromArgb(182, 210, 252);
                }
                else
                {
                    fill = Theme.IsDark ? Color.FromArgb(35, 39, 49) : Color.FromArgb(242, 244, 247);
                    border = Theme.IsDark ? Color.FromArgb(54, 60, 74) : Color.FromArgb(228, 231, 236);
                }
            }
            else
            {
                // Subtle resting tint for active checked row so current mode stands out cleanly
                fill = Theme.IsDark ? Color.FromArgb(26, 59, 130, 246) : Color.FromArgb(243, 248, 255);
            }

            using (GraphicsPath gp = Theme.CreateRoundedRect(pill, radius))
            using (var br = new SolidBrush(fill))
            {
                g.FillPath(br, gp);
                if (!border.IsEmpty && border.A > 0)
                {
                    using (var pen = new Pen(border, 1f))
                    {
                        g.DrawPath(pen, gp);
                    }
                }
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle box = e.ImageRectangle;
            float cx = box.X + box.Width * 0.5f + Theme.Sf(2f);
            float cy = box.Y + box.Height * 0.5f;
            float s = Theme.Sf(5.2f);

            // Clean vector checkmark (zero legacy square outline box)
            Color ink = e.Item != null && !e.Item.Enabled ? Theme.TextMuted : Theme.Accent;
            using (var pen = new Pen(ink, Theme.Sf(1.75f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                PointF p1 = new PointF(cx - s * 0.85f, cy + s * 0.05f);
                PointF p2 = new PointF(cx - s * 0.18f, cy + s * 0.72f);
                PointF p3 = new PointF(cx + s * 0.92f, cy - s * 0.62f);
                g.DrawLines(pen, new PointF[] { p1, p2, p3 });
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            if (item == null)
            {
                base.OnRenderItemText(e);
                return;
            }

            var mi = item as ToolStripMenuItem;
            bool checkedItem = mi != null && mi.Checked;
            bool destructive = KoraContextMenuStrip.IsDestructiveItem(item);

            Color ink;
            if (!item.Enabled)
                ink = Theme.TextMuted;
            else if (destructive)
                ink = Theme.Red;
            else if (checkedItem)
                ink = Theme.Accent;
            else
                ink = Theme.TextPrimary;

            Font font = checkedItem ? Theme.FontBodyMedium : Theme.FontBody;
            Rectangle rect = e.TextRectangle;
            rect.Y = 0;
            rect.Height = item.Height;

            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, e.Text, font, rect, ink, flags);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle r = e.ArrowRectangle;
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            float halfH = Theme.Sf(3.8f);
            float halfW = Theme.Sf(2.2f);

            bool highlighted = e.Item != null && e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            Color ink = (e.Item != null && !e.Item.Enabled)
                ? Theme.TextMuted
                : (highlighted ? Theme.TextPrimary : Theme.TextMuted);

            using (var pen = new Pen(ink, Theme.Sf(1.45f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx - halfW, cy - halfH),
                    new PointF(cx + halfW, cy),
                    new PointF(cx - halfW, cy + halfH)
                });
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            int insetX = Theme.S(10);
            int y = e.Item.Height / 2;
            if (e.Item.Width <= insetX * 2 + 2) return;
            using (var pen = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(pen, insetX, y, e.Item.Width - insetX, y);
            }
        }
    }
}
