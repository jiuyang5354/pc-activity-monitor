using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Floating Liquid Glass Presets + Fine-Tuning Tweaks Panel for Kora Mini HUD.
    /// Follows Kora's Observability Hairline Lattice styling in both Light and Dark themes.
    /// </summary>
    internal sealed class HudGlassTweaksForm : Form
    {
        private sealed class SliderDef
        {
            public string Label;
            public float Min;
            public float Max;
            public Func<HudGlassSettings, float> Getter;
            public Action<HudGlassSettings, float> Setter;
            public Func<float, string> Formatter;
            public Rectangle RowRect;
            public Rectangle TrackRect;
        }

        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        private readonly EventHandler _themeHandler;
        private readonly SliderDef[] _sliders;
        private readonly Rectangle[] _presetRects = new Rectangle[3];
        private readonly HudGlassPreset[] _presetKinds = new HudGlassPreset[]
        {
            HudGlassPreset.AppleClear,
            HudGlassPreset.PrismLens,
            HudGlassPreset.FrostedDrop
        };

        private HudGlassSettings _settings;
        private bool _pinExpanded;
        private Rectangle _headerRect;
        private Rectangle _pinRect;
        private Rectangle _resetRect;
        private Rectangle _closeRect;

        private int _hoverPreset = -1;
        private int _hoverSlider = -1;
        private int _dragSlider = -1;
        private bool _hoverPin;
        private bool _hoverReset;
        private bool _hoverClose;
        private bool _draggingForm;
        private Point _dragStartScreen;
        private Point _dragStartLoc;

        public event Action<HudGlassSettings, bool> SettingsChanged;
        public event Action<bool> PinExpandedChanged;

        public bool PinExpanded
        {
            get { return _pinExpanded; }
            set
            {
                if (_pinExpanded == value) return;
                _pinExpanded = value;
                Invalidate();
            }
        }

        public HudGlassTweaksForm(HudGlassSettings initial)
        {
            _settings = initial != null ? initial.Clone() : HudGlassSettings.CreatePreset(HudGlassPreset.AppleClear);

            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Text = BrandAsset.AppName + " 液态玻璃微调";
            AccessibleName = "悬浮岛液态玻璃微调面板";
            BackColor = Theme.Card;

            _sliders = new SliderDef[]
            {
                new SliderDef
                {
                    Label = "折射强度", Min = 0f, Max = 56f,
                    Getter = delegate(HudGlassSettings s) { return s.RefractStrength; },
                    Setter = delegate(HudGlassSettings s, float v) { s.RefractStrength = (float)Math.Round(v); },
                    Formatter = delegate(float v) { return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + " px"; }
                },
                new SliderDef
                {
                    Label = "倒角宽度", Min = 4f, Max = 24f,
                    Getter = delegate(HudGlassSettings s) { return s.BevelWidth; },
                    Setter = delegate(HudGlassSettings s, float v) { s.BevelWidth = (float)Math.Round(v * 2f) * 0.5f; },
                    Formatter = delegate(float v) { return v.ToString("0.#", CultureInfo.InvariantCulture) + " px"; }
                },
                new SliderDef
                {
                    Label = "RGB 色散", Min = 0f, Max = 0.55f,
                    Getter = delegate(HudGlassSettings s) { return s.Chromatic; },
                    Setter = delegate(HudGlassSettings s, float v) { s.Chromatic = (float)Math.Round(v, 2); },
                    Formatter = delegate(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
                },
                new SliderDef
                {
                    Label = "微磨砂度", Min = 0f, Max = 3.0f,
                    Getter = delegate(HudGlassSettings s) { return s.Frost; },
                    Setter = delegate(HudGlassSettings s, float v) { s.Frost = (float)Math.Round(v * 20f) / 20f; },
                    Formatter = delegate(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
                },
                new SliderDef
                {
                    Label = "局部细高光", Min = 0f, Max = 1.40f,
                    Getter = delegate(HudGlassSettings s) { return s.Specular; },
                    Setter = delegate(HudGlassSettings s, float v) { s.Specular = (float)Math.Round(v, 2); },
                    Formatter = delegate(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
                },
                new SliderDef
                {
                    Label = "玻璃通透", Min = 0.04f, Max = 0.40f,
                    Getter = delegate(HudGlassSettings s) { return s.BodyTint; },
                    Setter = delegate(HudGlassSettings s, float v) { s.BodyTint = (float)Math.Round(v, 2); },
                    Formatter = delegate(float v) { return ((int)Math.Round(v * 100f)).ToString(CultureInfo.InvariantCulture) + "%"; }
                }
            };

            Size = Theme.SSize(348, 336);
            RebuildLayout();

            _themeHandler = delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.Card;
                Size = Theme.SSize(348, 336);
                RebuildLayout();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch (Exception) { }
            UpdateRoundedRegion();
        }

        public void SyncSettings(HudGlassSettings settings)
        {
            if (settings == null) return;
            _settings = settings.Clone();
            Invalidate();
        }

        public void AnchorNear(Rectangle hudBounds)
        {
            Screen scr = Screen.FromRectangle(hudBounds);
            Rectangle wa = scr != null ? scr.WorkingArea : Screen.PrimaryScreen.WorkingArea;
            int gap = Theme.S(12);
            int pad = Theme.S(8);
            int x = hudBounds.Left + (hudBounds.Width - Width) / 2;
            int y = hudBounds.Bottom + gap;
            if (y + Height > wa.Bottom - pad)
            {
                y = hudBounds.Top - Height - gap;
            }
            x = Math.Max(wa.Left + pad, Math.Min(wa.Right - Width - pad, x));
            y = Math.Max(wa.Top + pad, Math.Min(wa.Bottom - Height - pad, y));
            Location = new Point(x, y);
        }

        private void RebuildLayout()
        {
            int pad = Theme.S(14);
            int w = ClientSize.Width;
            int headerH = Theme.S(40);
            _headerRect = new Rectangle(0, 0, w, headerH);

            int closeSz = Theme.S(24);
            _closeRect = new Rectangle(w - pad - closeSz, (headerH - closeSz) / 2, closeSz, closeSz);
            int resetW = Theme.S(44);
            int btnH = Theme.S(24);
            _resetRect = new Rectangle(_closeRect.Left - Theme.S(6) - resetW, (headerH - btnH) / 2, resetW, btnH);
            int pinW = Theme.S(68);
            _pinRect = new Rectangle(_resetRect.Left - Theme.S(6) - pinW, (headerH - btnH) / 2, pinW, btnH);

            // 3 Preset cards row
            int presetY = headerH + Theme.S(10);
            int presetH = Theme.S(34);
            int gap = Theme.S(6);
            int usableW = w - pad * 2;
            int itemW = (usableW - gap * 2) / 3;
            for (int i = 0; i < 3; i++)
            {
                int px = pad + i * (itemW + gap);
                int pw = (i == 2) ? (w - pad - px) : itemW;
                _presetRects[i] = new Rectangle(px, presetY, pw, presetH);
            }

            // 6 Fine-tuning sliders
            int y = presetY + presetH + Theme.S(14);
            int rowH = Theme.S(36);
            for (int i = 0; i < _sliders.Length; i++)
            {
                _sliders[i].RowRect = new Rectangle(pad, y, usableW, rowH);
                int trackY = y + Theme.S(23);
                _sliders[i].TrackRect = new Rectangle(pad, trackY, usableW, Theme.S(6));
                y += rowH;
            }
            UpdateRoundedRegion();
        }

        private void UpdateRoundedRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            using (GraphicsPath path = Theme.CreateRoundedRect(ClientRectangle, Theme.Sf(12f)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_sliders != null) RebuildLayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle rc = ClientRectangle;
            float rad = Theme.Sf(12f);

            using (SolidBrush bg = new SolidBrush(Theme.Card))
                g.FillRectangle(bg, rc);

            // Header subtle tint band + crisp hairline separator
            using (SolidBrush hdrBg = new SolidBrush(Theme.Chrome))
                g.FillRectangle(hdrBg, _headerRect);
            using (Pen sep = new Pen(Theme.Hairline, 1f))
                g.DrawLine(sep, 0, _headerRect.Bottom - 1, rc.Width, _headerRect.Bottom - 1);

            int pad = Theme.S(14);
            using (StringFormat sfLeft = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (StringFormat sfCenter = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (StringFormat sfRight = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sfLeft.LineAlignment = StringAlignment.Center;
                sfLeft.FormatFlags |= StringFormatFlags.NoWrap;
                sfCenter.Alignment = StringAlignment.Center;
                sfCenter.LineAlignment = StringAlignment.Center;
                sfCenter.FormatFlags |= StringFormatFlags.NoWrap;
                sfRight.Alignment = StringAlignment.Far;
                sfRight.LineAlignment = StringAlignment.Center;
                sfRight.FormatFlags |= StringFormatFlags.NoWrap;

                // Title
                using (Brush titleInk = new SolidBrush(Theme.TextPrimary))
                {
                    g.DrawString("液态玻璃微调", Theme.FontCardTitle, titleInk,
                        new RectangleF(pad, 0, _pinRect.Left - pad - Theme.S(6), _headerRect.Height), sfLeft);
                }

                // Header action pills: Lock Expanded + Reset + Close
                DrawActionPill(g, _pinRect, _pinExpanded ? "已锁展开" : "锁定展开", _pinExpanded, _hoverPin, sfCenter);
                DrawActionPill(g, _resetRect, "重置", false, _hoverReset, sfCenter);

                if (_hoverClose)
                {
                    using (GraphicsPath cp = Theme.CreateRoundedRect(_closeRect, Theme.Sf(6f)))
                    using (Brush hb = new SolidBrush(Theme.RaisedHover))
                        g.FillPath(hb, cp);
                }
                float cx = _closeRect.X + _closeRect.Width * 0.5f;
                float cy = _closeRect.Y + _closeRect.Height * 0.5f;
                float cr = Theme.Sf(3.8f);
                using (Pen xp = new Pen(_hoverClose ? Theme.TextPrimary : Theme.TextMuted, Theme.Sf(1.4f)))
                {
                    xp.StartCap = xp.EndCap = LineCap.Round;
                    g.DrawLine(xp, cx - cr, cy - cr, cx + cr, cy + cr);
                    g.DrawLine(xp, cx + cr, cy - cr, cx - cr, cy + cr);
                }

                // 3 Preset cards
                for (int i = 0; i < 3; i++)
                {
                    Rectangle pr = _presetRects[i];
                    bool active = _settings.Preset == _presetKinds[i];
                    bool hover = _hoverPreset == i;
                    Color fill = active ? Theme.AccentFill : (hover ? Theme.RaisedHover : Theme.Well);
                    Color border = active ? Theme.AccentBorder : Theme.Hairline;
                    Color fg = active ? Theme.Accent : (hover ? Theme.TextPrimary : Theme.TextSecondary);

                    using (GraphicsPath pp = Theme.CreateRoundedRect(pr, Theme.Sf(8f)))
                    using (Brush fb = new SolidBrush(fill))
                    using (Pen bp = new Pen(border, 1f))
                    {
                        g.FillPath(fb, pp);
                        g.DrawPath(bp, pp);
                    }
                    using (Brush tb = new SolidBrush(fg))
                        g.DrawString(HudGlassSettings.GetPresetTitle(_presetKinds[i]), active ? Theme.FontBodyMedium : Theme.FontSmall, tb, pr, sfCenter);
                }

                // 6 Sliders
                for (int i = 0; i < _sliders.Length; i++)
                {
                    DrawSlider(g, _sliders[i], _hoverSlider == i || _dragSlider == i, _dragSlider == i, sfLeft, sfRight);
                }
            }

            // Crisp outer 1px panel frame
            using (GraphicsPath outer = Theme.CreateRoundedRect(new RectangleF(0.5f, 0.5f, rc.Width - 1f, rc.Height - 1f), rad))
            using (Pen framePen = new Pen(Theme.HairlineStrong, 1f))
            {
                g.DrawPath(framePen, outer);
            }
        }

        private static void DrawActionPill(Graphics g, Rectangle rect, string text, bool active, bool hover, StringFormat sf)
        {
            Color fill = active ? Theme.AccentFill : (hover ? Theme.RaisedHover : Theme.Well);
            Color border = active ? Theme.AccentBorder : Theme.Hairline;
            Color fg = active ? Theme.Accent : (hover ? Theme.TextPrimary : Theme.TextSecondary);
            using (GraphicsPath p = Theme.CreateRoundedRect(rect, Theme.Sf(6f)))
            using (Brush b = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            using (Brush tb = new SolidBrush(fg))
                g.DrawString(text, Theme.FontMicro, tb, rect, sf);
        }

        private void DrawSlider(Graphics g, SliderDef def, bool active, bool dragging, StringFormat sfLeft, StringFormat sfRight)
        {
            float val = def.Getter(_settings);
            float t = (def.Max > def.Min) ? Math.Max(0f, Math.Min(1f, (val - def.Min) / (def.Max - def.Min))) : 0f;

            RectangleF labelRect = new RectangleF(def.RowRect.X, def.RowRect.Y, def.RowRect.Width * 0.58f, Theme.Sf(17f));
            RectangleF valRect = new RectangleF(def.RowRect.X + def.RowRect.Width * 0.58f, def.RowRect.Y, def.RowRect.Width * 0.42f, Theme.Sf(17f));

            using (Brush lb = new SolidBrush(active ? Theme.TextPrimary : Theme.TextSecondary))
                g.DrawString(def.Label, Theme.FontSmall, lb, labelRect, sfLeft);
            using (Brush vb = new SolidBrush(active ? Theme.Accent : Theme.TextPrimary))
                g.DrawString(def.Formatter(val), Theme.FontMonoSmall, vb, valRect, sfRight);

            float trackH = Theme.Sf(4f);
            float trackY = def.TrackRect.Y + (def.TrackRect.Height - trackH) * 0.5f;
            RectangleF fullTrack = new RectangleF(def.TrackRect.X, trackY, def.TrackRect.Width, trackH);
            float fillW = Math.Max(trackH, fullTrack.Width * t);
            RectangleF activeTrack = new RectangleF(fullTrack.X, trackY, fillW, trackH);

            using (GraphicsPath tp = Theme.CreateRoundedRect(fullTrack, trackH * 0.5f))
            using (Brush tb = new SolidBrush(Theme.Well))
                g.FillPath(tb, tp);

            using (GraphicsPath ap = Theme.CreateRoundedRect(activeTrack, trackH * 0.5f))
            using (Brush ab = new SolidBrush(Theme.Accent))
                g.FillPath(ab, ap);

            float thumbX = fullTrack.X + fullTrack.Width * t;
            float thumbY = trackY + trackH * 0.5f;
            float thumbR = Theme.Sf(dragging ? 6.5f : (active ? 6.0f : 5.2f));
            RectangleF thumbRect = new RectangleF(thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);

            if (active)
            {
                float haloR = thumbR + Theme.Sf(2.8f);
                using (Brush hb = new SolidBrush(Color.FromArgb(Theme.IsDark ? 55 : 38, Theme.Accent)))
                    g.FillEllipse(hb, thumbX - haloR, thumbY - haloR, haloR * 2f, haloR * 2f);
            }
            using (Brush tb = new SolidBrush(Theme.IsDark ? Color.FromArgb(248, 250, 252) : Color.White))
            using (Pen tp = new Pen(Theme.Accent, Theme.Sf(1.6f)))
            {
                g.FillEllipse(tb, thumbRect);
                g.DrawEllipse(tp, thumbRect);
            }
        }

        private int HitSlider(Point pt)
        {
            for (int i = 0; i < _sliders.Length; i++)
            {
                Rectangle hit = Rectangle.Inflate(_sliders[i].TrackRect, Theme.S(6), Theme.S(8));
                if (hit.Contains(pt) || _sliders[i].RowRect.Contains(pt)) return i;
            }
            return -1;
        }

        private void ApplySliderAtX(int index, int mouseX, bool persist)
        {
            if (index < 0 || index >= _sliders.Length) return;
            SliderDef def = _sliders[index];
            float t = (float)(mouseX - def.TrackRect.X) / Math.Max(1, def.TrackRect.Width);
            t = Math.Max(0f, Math.Min(1f, t));
            float nextVal = def.Min + (def.Max - def.Min) * t;
            float prevVal = def.Getter(_settings);
            def.Setter(_settings, nextVal);
            float appliedVal = def.Getter(_settings);
            if (Math.Abs(appliedVal - prevVal) > 1e-4f || persist)
            {
                _settings.Preset = HudGlassPreset.Custom;
                _settings.Clamp();
                Invalidate();
                FireChanged(persist);
            }
        }

        private void FireChanged(bool persist)
        {
            Action<HudGlassSettings, bool> h = SettingsChanged;
            if (h != null) h(_settings.Clone(), persist);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (_closeRect.Contains(e.Location))
            {
                Hide();
                return;
            }
            if (_pinRect.Contains(e.Location))
            {
                _pinExpanded = !_pinExpanded;
                Invalidate();
                Action<bool> ph = PinExpandedChanged;
                if (ph != null) ph(_pinExpanded);
                return;
            }
            if (_resetRect.Contains(e.Location))
            {
                HudGlassPreset target = _settings.Preset == HudGlassPreset.Custom
                    ? HudGlassPreset.AppleClear
                    : _settings.Preset;
                _settings = HudGlassSettings.CreatePreset(target);
                Invalidate();
                FireChanged(true);
                return;
            }
            for (int i = 0; i < 3; i++)
            {
                if (_presetRects[i].Contains(e.Location))
                {
                    _settings = HudGlassSettings.CreatePreset(_presetKinds[i]);
                    Invalidate();
                    FireChanged(true);
                    return;
                }
            }

            int sIdx = HitSlider(e.Location);
            if (sIdx >= 0)
            {
                _dragSlider = sIdx;
                Capture = true;
                ApplySliderAtX(sIdx, e.X, false);
                return;
            }

            if (_headerRect.Contains(e.Location))
            {
                _draggingForm = true;
                _dragStartScreen = Cursor.Position;
                _dragStartLoc = Location;
                Capture = true;
                Cursor = Cursors.SizeAll;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragSlider >= 0)
            {
                ApplySliderAtX(_dragSlider, e.X, false);
                return;
            }
            if (_draggingForm)
            {
                Point cur = Cursor.Position;
                Location = new Point(_dragStartLoc.X + (cur.X - _dragStartScreen.X), _dragStartLoc.Y + (cur.Y - _dragStartScreen.Y));
                return;
            }

            int nextPreset = -1;
            for (int i = 0; i < 3; i++)
            {
                if (_presetRects[i].Contains(e.Location)) { nextPreset = i; break; }
            }
            int nextSlider = HitSlider(e.Location);
            bool nextPin = _pinRect.Contains(e.Location);
            bool nextReset = _resetRect.Contains(e.Location);
            bool nextClose = _closeRect.Contains(e.Location);

            if (nextPreset != _hoverPreset || nextSlider != _hoverSlider ||
                nextPin != _hoverPin || nextReset != _hoverReset || nextClose != _hoverClose)
            {
                _hoverPreset = nextPreset;
                _hoverSlider = nextSlider;
                _hoverPin = nextPin;
                _hoverReset = nextReset;
                _hoverClose = nextClose;
                Cursor = (nextPreset >= 0 || nextSlider >= 0 || nextPin || nextReset || nextClose)
                    ? Cursors.Hand
                    : (_headerRect.Contains(e.Location) ? Cursors.SizeAll : Cursors.Default);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragSlider >= 0)
            {
                int idx = _dragSlider;
                _dragSlider = -1;
                if (Capture) Capture = false;
                ApplySliderAtX(idx, e.X, true);
                return;
            }
            if (_draggingForm)
            {
                _draggingForm = false;
                if (Capture) Capture = false;
                Cursor = Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_dragSlider < 0 && !_draggingForm)
            {
                _hoverPreset = -1;
                _hoverSlider = -1;
                _hoverPin = _hoverReset = _hoverClose = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Hide();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.ThemeChanged -= _themeHandler;
                Region old = Region;
                if (old != null)
                {
                    Region = null;
                    old.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }
}
