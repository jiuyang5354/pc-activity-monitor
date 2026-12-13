using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Real GPU-Refracted Liquid Glass Presets + Fine-Tuning Tweaks Panel for Kora Mini HUD.
    ///
    /// Shares the single Zero-VRAM DirectComposition stage and HudNativeGlassBackdrop panel
    /// with MiniHudForm so:
    ///  - 100% of the glass refraction, RGB dispersion, 135-deg specular catchlights, pointer
    ///    light pool, click water ripples, and active preset water-drop / satellite droplet lens
    ///    are rendered on the GPU in real time at 160 Hz (live-reacting to its own sliders!).
    ///  - Dragging the Mini HUD and Tweaks Panel near each other melts them seamlessly with a
    ///    true smin(dHud, dTweaks, mergeK) liquid surface-tension bridge.
    ///  - Degrades cleanly to an opaque WinForms card when native GPU glass is unavailable or
    ///    High Contrast mode is enabled.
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
        private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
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

        private readonly bool _useNativeGlass;
        private HudNativeGlassBackdrop _backdrop;
        private HudBackdropHostWindow _stageHost;
        private IntPtr _hudHwnd;
        private Bitmap _overlayFrame;
        private bool _isLightBackdrop;
        private bool _lumaInitialized;
        private bool _pointerInside;
        private Point _lastPointerLocal;

        private HudGlassSettings _settings;
        private bool _pinExpanded;
        private Rectangle _headerRect;
        private Rectangle _presetTrackRect;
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

        public bool IsNativeGlassMode { get { return _useNativeGlass; } }

        public bool PinExpanded
        {
            get { return _pinExpanded; }
            set
            {
                if (_pinExpanded == value) return;
                _pinExpanded = value;
                RefreshVisual();
            }
        }

        public HudGlassTweaksForm(HudGlassSettings initial, HudNativeGlassBackdrop backdrop, HudBackdropHostWindow stageHost, IntPtr hudHwnd)
        {
            _settings = initial != null ? initial.Clone() : HudGlassSettings.CreatePreset(HudGlassPreset.AppleClear);
            _backdrop = backdrop;
            _stageHost = stageHost;
            _hudHwnd = hudHwnd;
            _useNativeGlass = (_backdrop != null && _backdrop.IsAvailable && !SystemInformation.HighContrast);
            _isLightBackdrop = !Theme.IsDark;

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
                },
                new SliderDef
                {
                    Label = "液态融合", Min = 0f, Max = 36f,
                    Getter = delegate(HudGlassSettings s) { return s.MergeRadius; },
                    Setter = delegate(HudGlassSettings s, float v) { s.MergeRadius = (float)Math.Round(v); },
                    Formatter = delegate(float v) { return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + " px"; }
                }
            };

            Size = Theme.SSize(348, 384);
            RebuildLayout();

            _themeHandler = delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.Card;
                Size = Theme.SSize(348, 384);
                RebuildLayout();
                if (Visible) SyncNativeBoundsAndOverlay(true);
                else RefreshVisual();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        private float CardCornerRadiusPx
        {
            get { return _useNativeGlass ? Theme.Sf(20f) : Theme.Sf(12f); }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                if (_useNativeGlass)
                    cp.ExStyle |= WS_EX_NOREDIRECTIONBITMAP;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_useNativeGlass)
            {
                try
                {
                    int pref = DWMWCP_ROUND;
                    DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                }
                catch (Exception) { }
            }
            UpdateRoundedRegion();
        }

        public void AttachStageContext(HudNativeGlassBackdrop backdrop, HudBackdropHostWindow stageHost, IntPtr hudHwnd)
        {
            _backdrop = backdrop;
            _stageHost = stageHost;
            _hudHwnd = hudHwnd;
            if (Visible && _useNativeGlass)
                SyncNativeBoundsAndOverlay(true);
        }

        public void SyncSettings(HudGlassSettings settings)
        {
            if (settings == null) return;
            if (settings.Preset == _settings.Preset && settings.ComputeHash() == _settings.ComputeHash())
                return;
            HudGlassPreset prevPreset = _settings.Preset;
            _settings = settings.Clone();
            if (_useNativeGlass && Visible && prevPreset != _settings.Preset)
                PushPresetDropletToNative(false);
            RefreshVisual();
        }

        public void AnchorNear(Rectangle hudBounds)
        {
            Screen scr = Screen.FromRectangle(hudBounds);
            Rectangle wa = scr != null ? scr.WorkingArea : Screen.PrimaryScreen.WorkingArea;
            // Anchor 28 DIP below the HUD so both glass cards sit cleanly separated initially,
            // and dragging either one slightly closer (or increasing MergeRadius) smoothly bridges them via smin!
            int gap = Theme.S(28);
            int pad = Theme.S(10);
            int x = hudBounds.Left + (hudBounds.Width - Width) / 2;
            int y = hudBounds.Bottom + gap;
            if (y + Height > wa.Bottom - pad)
            {
                y = hudBounds.Top - Height - gap;
            }
            x = Math.Max(wa.Left + pad, Math.Min(wa.Right - Width - pad, x));
            y = Math.Max(wa.Top + pad, Math.Min(wa.Bottom - Height - pad, y));
            Location = new Point(x, y);
            if (Visible && _useNativeGlass)
                SyncNativeConfigOnly();
        }

        public bool PollLuminance()
        {
            if (!_useNativeGlass || !Visible || _backdrop == null || !_backdrop.IsAvailable) return false;
            float luma;
            if (!_backdrop.TryGetDockLuminance(out luma)) return false;

            bool nextLight = _isLightBackdrop;
            if (!_lumaInitialized)
            {
                _lumaInitialized = true;
                nextLight = luma >= 0.54f;
            }
            else if (_isLightBackdrop)
            {
                if (luma <= 0.44f) nextLight = false;
            }
            else
            {
                if (luma >= 0.56f) nextLight = true;
            }

            if (nextLight != _isLightBackdrop)
            {
                _isLightBackdrop = nextLight;
                UploadOverlayToNative();
                return true;
            }
            return false;
        }

        public void DisableNativeSurface()
        {
            if (!_useNativeGlass || _backdrop == null || !_backdrop.IsAvailable) return;
            if (_pointerInside)
            {
                _backdrop.SetDockPointer(_lastPointerLocal.X, _lastPointerLocal.Y, 0f);
                _pointerInside = false;
            }
            _backdrop.SetDockConfig(false, Rectangle.Empty, HudOverlayMargins.Current(), CardCornerRadiusPx, _settings.MergeRadius);
            if (!IsDisposed && Visible) Hide();
        }

        private void SyncNativeConfigOnly()
        {
            if (!_useNativeGlass || !Visible || _backdrop == null || !_backdrop.IsAvailable) return;
            HudOverlayMargins margins = HudOverlayMargins.Current();
            Rectangle overlayBounds = margins.Inflate(Bounds);
            _backdrop.SetDockConfig(true, overlayBounds, margins, CardCornerRadiusPx, _settings.MergeRadius);
        }

        private void SyncNativeBoundsAndOverlay(bool snapDroplet)
        {
            if (!_useNativeGlass || !Visible || _backdrop == null || !_backdrop.IsAvailable) return;
            SyncNativeConfigOnly();
            PushPresetDropletToNative(snapDroplet);
            UploadOverlayToNative();
            EnsureStageBehindBoth();
        }

        private void PushPresetDropletToNative(bool snap)
        {
            if (!_useNativeGlass || _backdrop == null || !_backdrop.IsAvailable) return;
            int activeIdx = -1;
            for (int i = 0; i < _presetKinds.Length; i++)
            {
                if (_settings.Preset == _presetKinds[i]) { activeIdx = i; break; }
            }
            if (activeIdx < 0)
            {
                // Hide water-drop when Custom parameters are active
                _backdrop.SelectDockTab(0f, 0f, 0f, 0f, true);
                return;
            }
            Rectangle pr = _presetRects[activeIdx];
            float cx = pr.X + pr.Width * 0.5f;
            float cy = pr.Y + pr.Height * 0.5f;
            _backdrop.SelectDockTab(cx, cy, Math.Max(Theme.Sf(44f), pr.Width - Theme.Sf(2f)), pr.Height, snap);
        }

        private void EnsureStageBehindBoth()
        {
            if (_stageHost != null && !_stageHost.IsDisposed && IsHandleCreated)
                _stageHost.EnsureBehindAll(_hudHwnd, Handle);
        }

        private void RefreshVisual()
        {
            if (IsDisposed) return;
            if (_useNativeGlass)
            {
                if (Visible) UploadOverlayToNative();
            }
            else
            {
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_sliders == null) return;
            if (Visible)
            {
                if (_useNativeGlass)
                {
                    _lumaInitialized = false;
                    SyncNativeBoundsAndOverlay(true);
                }
            }
            else
            {
                DisableNativeSurface();
                _hoverPreset = _hoverSlider = _dragSlider = -1;
                _hoverPin = _hoverReset = _hoverClose = _draggingForm = false;
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (_useNativeGlass && Visible)
                EnsureStageBehindBoth();
        }

        private void RebuildLayout()
        {
            int pad = Theme.S(16);
            int w = ClientSize.Width;
            int headerH = Theme.S(44);
            _headerRect = new Rectangle(0, 0, w, headerH);

            int closeSz = Theme.S(24);
            _closeRect = new Rectangle(w - pad - closeSz, (headerH - closeSz) / 2, closeSz, closeSz);
            int resetW = Theme.S(44);
            int btnH = Theme.S(24);
            _resetRect = new Rectangle(_closeRect.Left - Theme.S(6) - resetW, (headerH - btnH) / 2, resetW, btnH);
            int pinW = Theme.S(68);
            _pinRect = new Rectangle(_resetRect.Left - Theme.S(6) - pinW, (headerH - btnH) / 2, pinW, btnH);

            // 3 Preset cards inside sleek glass segmented trough
            int presetY = headerH + Theme.S(12);
            int presetH = Theme.S(34);
            int usableW = w - pad * 2;
            _presetTrackRect = new Rectangle(pad, presetY, usableW, presetH);
            int innerPad = Theme.S(3);
            int innerW = Math.Max(1, usableW - innerPad * 2);
            int pillH = presetH - innerPad * 2;
            for (int i = 0; i < 3; i++)
            {
                int left = pad + innerPad + (innerW * i) / 3;
                int right = pad + innerPad + (innerW * (i + 1)) / 3;
                _presetRects[i] = new Rectangle(left, presetY + innerPad, Math.Max(1, right - left), pillH);
            }

            // 7 Fine-tuning sliders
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
            using (GraphicsPath path = Theme.CreateRoundedRect(ClientRectangle, CardCornerRadiusPx))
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

        private void UploadOverlayToNative()
        {
            if (!_useNativeGlass || IsDisposed || !Visible || Width <= 0 || Height <= 0 || _backdrop == null || !_backdrop.IsAvailable)
                return;

            HudOverlayMargins margins = HudOverlayMargins.Current();
            Size frameSize = new Size(Width + margins.Left + margins.Right, Height + margins.Top + margins.Bottom);
            if (_overlayFrame == null || _overlayFrame.Width < frameSize.Width || _overlayFrame.Height < frameSize.Height)
            {
                Size cap = HudLayeredWindow.BufferCapacity(_overlayFrame == null ? Size.Empty : _overlayFrame.Size, frameSize);
                if (_overlayFrame != null) _overlayFrame.Dispose();
                _overlayFrame = new Bitmap(cap.Width, cap.Height, PixelFormat.Format32bppPArgb);
            }

            using (Graphics g = Graphics.FromImage(_overlayFrame))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.CompositingMode = CompositingMode.SourceOver;
                g.CompositingQuality = CompositingQuality.AssumeLinear;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                Rectangle cardRect = new Rectangle(margins.Left, margins.Top, Width, Height);
                using (GraphicsPath clipPath = Theme.CreateRoundedRect(cardRect, CardCornerRadiusPx))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                }
                g.TranslateTransform(margins.Left, margins.Top);
                DrawPanelContents(g, true);
            }

            _backdrop.UploadDockOverlayBitmap(_overlayFrame, frameSize);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_useNativeGlass) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            DrawPanelContents(g, false);
        }

        private void DrawPanelContents(Graphics g, bool nativeGlass)
        {
            Rectangle rc = ClientRectangle;
            bool darkSurface = nativeGlass ? !_isLightBackdrop : Theme.IsDark;

            Color inkPrimary = nativeGlass
                ? (darkSurface ? Color.FromArgb(246, 244, 238) : Color.FromArgb(23, 22, 15))
                : Theme.TextPrimary;
            Color inkSecondary = nativeGlass
                ? (darkSurface ? Color.FromArgb(216, 224, 220, 210) : Color.FromArgb(210, 62, 59, 50))
                : Theme.TextSecondary;
            Color inkMuted = nativeGlass
                ? (darkSurface ? Color.FromArgb(182, 182, 178, 168) : Color.FromArgb(172, 94, 90, 80))
                : Theme.TextMuted;
            Color accent = nativeGlass
                ? (darkSurface ? Color.FromArgb(205, 242, 60) : Color.FromArgb(92, 124, 0))
                : Theme.Accent;
            Color halo = nativeGlass
                ? (darkSurface ? Color.FromArgb(148, 12, 11, 9) : Color.FromArgb(118, 250, 249, 245))
                : Color.Empty;
            Color pillBgIdle = nativeGlass
                ? (darkSurface ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 23, 22, 15))
                : Theme.Well;
            Color pillBgHover = nativeGlass
                ? (darkSurface ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(40, 23, 22, 15))
                : Theme.RaisedHover;
            Color pillBgActive = nativeGlass
                ? (darkSurface ? Color.FromArgb(56, 205, 242, 60) : Color.FromArgb(34, 92, 124, 0))
                : Theme.AccentFill;
            Color pillBorderIdle = nativeGlass
                ? (darkSurface ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(32, 23, 22, 15))
                : Theme.Hairline;
            Color pillBorderActive = nativeGlass
                ? (darkSurface ? Color.FromArgb(140, 205, 242, 60) : Color.FromArgb(120, 92, 124, 0))
                : Theme.AccentBorder;
            Color trackWell = nativeGlass
                ? (darkSurface ? Color.FromArgb(54, 255, 255, 255) : Color.FromArgb(42, 23, 22, 15))
                : Theme.Well;

            if (!nativeGlass)
            {
                using (SolidBrush bg = new SolidBrush(Theme.Card))
                    g.FillRectangle(bg, rc);
                using (SolidBrush hdrBg = new SolidBrush(Theme.Chrome))
                    g.FillRectangle(hdrBg, _headerRect);
                using (Pen sep = new Pen(Theme.Hairline, 1f))
                    g.DrawLine(sep, 0, _headerRect.Bottom - 1, rc.Width, _headerRect.Bottom - 1);
            }
            else
            {
                // Whisper-thin tapered optical divider below header (matches HudReadout aesthetic)
                int padX = Theme.S(16);
                DrawTaperedDivider(g, padX, _headerRect.Bottom - 0.5f, rc.Width - padX * 2, darkSurface);
            }

            int pad = Theme.S(16);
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
                DrawHaloText(g, "液态玻璃微调", Theme.FontBodyMedium, inkPrimary, halo,
                    new RectangleF(pad, 0, _pinRect.Left - pad - Theme.S(6), _headerRect.Height), sfLeft);

                // Header action pills: Lock Expanded + Reset + Close
                DrawActionPill(g, _pinRect, _pinExpanded ? "已锁展开" : "锁定展开",
                    _pinExpanded ? pillBgActive : (_hoverPin ? pillBgHover : pillBgIdle),
                    _pinExpanded ? pillBorderActive : pillBorderIdle,
                    _pinExpanded ? accent : (_hoverPin ? inkPrimary : inkSecondary),
                    halo, sfCenter);
                DrawActionPill(g, _resetRect, "重置",
                    _hoverReset ? pillBgHover : pillBgIdle,
                    pillBorderIdle,
                    _hoverReset ? inkPrimary : inkSecondary,
                    halo, sfCenter);

                if (_hoverClose)
                {
                    using (GraphicsPath cp = Theme.CreateRoundedRect(_closeRect, _closeRect.Height * 0.5f))
                    using (Brush hb = new SolidBrush(pillBgHover))
                        g.FillPath(hb, cp);
                }
                float cx = _closeRect.X + _closeRect.Width * 0.5f;
                float cy = _closeRect.Y + _closeRect.Height * 0.5f;
                float cr = Theme.Sf(3.8f);
                if (halo.A > 0)
                {
                    using (Pen hxp = new Pen(halo, Theme.Sf(1.6f)))
                    {
                        hxp.StartCap = hxp.EndCap = LineCap.Round;
                        g.DrawLine(hxp, cx - cr, cy - cr + Theme.Sf(0.8f), cx + cr, cy + cr + Theme.Sf(0.8f));
                        g.DrawLine(hxp, cx + cr, cy - cr + Theme.Sf(0.8f), cx - cr, cy + cr + Theme.Sf(0.8f));
                    }
                }
                using (Pen xp = new Pen(_hoverClose ? inkPrimary : inkMuted, Theme.Sf(1.45f)))
                {
                    xp.StartCap = xp.EndCap = LineCap.Round;
                    g.DrawLine(xp, cx - cr, cy - cr, cx + cr, cy + cr);
                    g.DrawLine(xp, cx + cr, cy - cr, cx - cr, cy + cr);
                }

                // 3 Preset cards segmented trough (in nativeGlass mode, GPU water-drop lens glides behind active label!)
                using (GraphicsPath troughPath = Theme.CreateRoundedRect(_presetTrackRect, _presetTrackRect.Height * 0.5f))
                using (Brush troughBrush = new SolidBrush(nativeGlass
                    ? (darkSurface ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42))
                    : Theme.Well))
                using (Pen troughPen = new Pen(pillBorderIdle, 1f))
                {
                    g.FillPath(troughBrush, troughPath);
                    g.DrawPath(troughPen, troughPath);
                }

                for (int i = 0; i < 3; i++)
                {
                    Rectangle pr = _presetRects[i];
                    bool active = _settings.Preset == _presetKinds[i];
                    bool hover = _hoverPreset == i;
                    if (!nativeGlass)
                    {
                        if (active || hover)
                        {
                            using (GraphicsPath pp = Theme.CreateRoundedRect(pr, pr.Height * 0.5f))
                            using (Brush fb = new SolidBrush(active ? Theme.AccentFill : Theme.RaisedHover))
                            using (Pen bp = new Pen(active ? Theme.AccentBorder : Theme.Hairline, 1f))
                            {
                                g.FillPath(fb, pp);
                                g.DrawPath(bp, pp);
                            }
                        }
                    }
                    else if (hover && !active)
                    {
                        using (GraphicsPath pp = Theme.CreateRoundedRect(pr, pr.Height * 0.5f))
                        using (Brush hb = new SolidBrush(darkSurface ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42)))
                            g.FillPath(hb, pp);
                    }

                    Color fg = active ? inkPrimary : (hover ? inkPrimary : inkSecondary);
                    DrawHaloText(g, HudGlassSettings.GetPresetTitle(_presetKinds[i]),
                        active ? Theme.FontBodyMedium : Theme.FontSmall, fg, halo, pr, sfCenter);
                }

                // 7 Sliders
                for (int i = 0; i < _sliders.Length; i++)
                {
                    DrawSlider(g, _sliders[i], _hoverSlider == i || _dragSlider == i, _dragSlider == i,
                        inkPrimary, inkSecondary, accent, trackWell, halo, darkSurface, sfLeft, sfRight);
                }
            }

            if (!nativeGlass)
            {
                using (GraphicsPath outer = Theme.CreateRoundedRect(new RectangleF(0.5f, 0.5f, rc.Width - 1f, rc.Height - 1f), CardCornerRadiusPx))
                using (Pen framePen = new Pen(Theme.HairlineStrong, 1f))
                    g.DrawPath(framePen, outer);
            }
        }

        private static void DrawTaperedDivider(Graphics g, float x, float y, float width, bool darkSurface)
        {
            if (width <= 8f) return;
            Color edge = darkSurface ? Color.FromArgb(0, 255, 255, 255) : Color.FromArgb(0, 15, 23, 42);
            Color mid = darkSurface ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(36, 15, 23, 42);
            using (LinearGradientBrush brush = new LinearGradientBrush(
                new PointF(x, y), new PointF(x + width, y), edge, edge))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Colors = new Color[] { edge, mid, mid, edge },
                    Positions = new float[] { 0f, 0.14f, 0.86f, 1f }
                };
                using (Pen pen = new Pen(brush, 1f))
                    g.DrawLine(pen, x, y, x + width, y);
            }
        }

        private static void DrawHaloText(Graphics g, string text, Font font, Color color, Color halo, RectangleF rect, StringFormat sf)
        {
            if (halo.A > 0)
            {
                using (Brush hb = new SolidBrush(halo))
                    g.DrawString(text, font, hb, new RectangleF(rect.X, rect.Y + Theme.Sf(0.8f), rect.Width, rect.Height), sf);
            }
            using (Brush fb = new SolidBrush(color))
                g.DrawString(text, font, fb, rect, sf);
        }

        private static void DrawActionPill(Graphics g, Rectangle rect, string text, Color fill, Color border, Color fg, Color halo, StringFormat sf)
        {
            using (GraphicsPath p = Theme.CreateRoundedRect(rect, rect.Height * 0.5f))
            using (Brush b = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            DrawHaloText(g, text, Theme.FontMicro, fg, halo, rect, sf);
        }

        private void DrawSlider(
            Graphics g, SliderDef def, bool active, bool dragging,
            Color inkPrimary, Color inkSecondary, Color accent, Color trackWell, Color halo, bool darkSurface,
            StringFormat sfLeft, StringFormat sfRight)
        {
            float val = def.Getter(_settings);
            float t = (def.Max > def.Min) ? Math.Max(0f, Math.Min(1f, (val - def.Min) / (def.Max - def.Min))) : 0f;

            RectangleF labelRect = new RectangleF(def.RowRect.X, def.RowRect.Y, def.RowRect.Width * 0.58f, Theme.Sf(17f));
            RectangleF valRect = new RectangleF(def.RowRect.X + def.RowRect.Width * 0.58f, def.RowRect.Y, def.RowRect.Width * 0.42f, Theme.Sf(17f));

            DrawHaloText(g, def.Label, Theme.FontSmall, active ? inkPrimary : inkSecondary, halo, labelRect, sfLeft);
            DrawHaloText(g, def.Formatter(val), Theme.FontMonoSmall, active ? accent : inkPrimary, halo, valRect, sfRight);

            float trackH = Theme.Sf(4.5f);
            float trackY = def.TrackRect.Y + (def.TrackRect.Height - trackH) * 0.5f;
            RectangleF fullTrack = new RectangleF(def.TrackRect.X, trackY, def.TrackRect.Width, trackH);
            float fillW = Math.Max(trackH, fullTrack.Width * t);
            RectangleF activeTrack = new RectangleF(fullTrack.X, trackY, fillW, trackH);

            using (GraphicsPath tp = Theme.CreateRoundedRect(fullTrack, trackH * 0.5f))
            using (Brush tb = new SolidBrush(trackWell))
                g.FillPath(tb, tp);

            using (GraphicsPath ap = Theme.CreateRoundedRect(activeTrack, trackH * 0.5f))
            using (Brush ab = new SolidBrush(accent))
                g.FillPath(ab, ap);

            float thumbX = fullTrack.X + fullTrack.Width * t;
            float thumbY = trackY + trackH * 0.5f;
            float thumbR = Theme.Sf(dragging ? 6.6f : (active ? 6.0f : 5.2f));
            RectangleF thumbRect = new RectangleF(thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);

            // Soft elevation shadow under tactile glass thumb
            float shadR = thumbR + Theme.Sf(1.4f);
            using (Brush sb = new SolidBrush(Color.FromArgb(darkSurface ? 86 : 44, 4, 8, 18)))
                g.FillEllipse(sb, thumbX - shadR, thumbY - shadR + Theme.Sf(1.0f), shadR * 2f, shadR * 2f);

            if (active)
            {
                float haloR = thumbR + Theme.Sf(3.0f);
                using (Brush hb = new SolidBrush(Color.FromArgb(darkSurface ? 68 : 42, accent)))
                    g.FillEllipse(hb, thumbX - haloR, thumbY - haloR, haloR * 2f, haloR * 2f);
            }
            using (Brush tb = new SolidBrush(Color.FromArgb(250, 252, 255)))
            using (Pen tp = new Pen(accent, Theme.Sf(1.6f)))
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
                bool wasPreset = (_settings.Preset != HudGlassPreset.Custom);
                _settings.Preset = HudGlassPreset.Custom;
                _settings.Clamp();
                if (_useNativeGlass && wasPreset)
                    PushPresetDropletToNative(true);
                RefreshVisual();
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

            if (_useNativeGlass && _backdrop != null && _backdrop.IsAvailable)
            {
                EnsureStageBehindBoth();
                _backdrop.SpawnDockRipple(e.X, e.Y);
            }

            if (_closeRect.Contains(e.Location))
            {
                Hide();
                return;
            }
            if (_pinRect.Contains(e.Location))
            {
                _pinExpanded = !_pinExpanded;
                RefreshVisual();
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
                if (_useNativeGlass) PushPresetDropletToNative(false);
                RefreshVisual();
                FireChanged(true);
                return;
            }
            for (int i = 0; i < 3; i++)
            {
                if (_presetRects[i].Contains(e.Location))
                {
                    _settings = HudGlassSettings.CreatePreset(_presetKinds[i]);
                    if (_useNativeGlass) PushPresetDropletToNative(false);
                    RefreshVisual();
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
            if (_useNativeGlass && _backdrop != null && _backdrop.IsAvailable)
            {
                _pointerInside = true;
                _lastPointerLocal = e.Location;
                _backdrop.SetDockPointer(e.X, e.Y, 1.0f);
            }

            if (_dragSlider >= 0)
            {
                ApplySliderAtX(_dragSlider, e.X, false);
                return;
            }
            if (_draggingForm)
            {
                Point cur = Cursor.Position;
                Point nextLoc = new Point(_dragStartLoc.X + (cur.X - _dragStartScreen.X), _dragStartLoc.Y + (cur.Y - _dragStartScreen.Y));
                if (Location != nextLoc)
                {
                    Location = nextLoc;
                    // ZERO GDI+ overlay repaint during drag: only update GPU DComp visual screen coords!
                    if (_useNativeGlass)
                    {
                        SyncNativeConfigOnly();
                        PollLuminance();
                    }
                }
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
                RefreshVisual();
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
                if (_useNativeGlass) EnsureStageBehindBoth();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_useNativeGlass && _backdrop != null && _backdrop.IsAvailable)
            {
                _pointerInside = false;
                _backdrop.SetDockPointer(_lastPointerLocal.X, _lastPointerLocal.Y, 0f);
            }
            if (_dragSlider < 0 && !_draggingForm)
            {
                _hoverPreset = -1;
                _hoverSlider = -1;
                _hoverPin = _hoverReset = _hoverClose = false;
                Cursor = Cursors.Default;
                RefreshVisual();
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
                DisableNativeSurface();
                Theme.ThemeChanged -= _themeHandler;
                if (_overlayFrame != null) { _overlayFrame.Dispose(); _overlayFrame = null; }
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
