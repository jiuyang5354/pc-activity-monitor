using System;
using System.Collections.Generic;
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
    /// Dual-threshold hysteresis state machine ported directly from OpenMotion 05-liquid-dock:
    /// smoothK = 24, detachThreshold = 36, snapThreshold = 24, spring stiffness = 360 / damping = 26.
    /// Prevents flicker at the top-edge attach/detach boundary while generating liquid-bridge tension.
    /// </summary>
    internal sealed class LiquidEdgeSnapState
    {
        public bool IsDocked = true;
        public float PullOffsetY;
        public float FreeOffsetX;
        public float FreeOffsetY;
        public float BridgeTension; // 0..1 visual stretch ratio while pulling away from docked edge

        public float UpdateDrag(float dragDx, float dragDy, float detachThreshold, float snapThreshold)
        {
            float detach = Math.Max(16f, detachThreshold);
            float snap = Math.Max(8f, Math.Min(detach - 6f, snapThreshold));

            if (IsDocked)
            {
                float dy = Math.Max(0f, dragDy);
                if (dy >= detach)
                {
                    IsDocked = false;
                    PullOffsetY = 0f;
                    BridgeTension = 0f;
                    FreeOffsetX = dragDx;
                    FreeOffsetY = dy;
                }
                else
                {
                    float ratio = dy / detach;
                    BridgeTension = ratio;
                    // Rubber-band resistance before liquid bridge snaps
                    PullOffsetY = dy * (0.48f + 0.22f * ratio);
                }
            }
            else
            {
                FreeOffsetX = dragDx;
                FreeOffsetY = Math.Max(0f, dragDy);
                if (FreeOffsetY <= snap)
                {
                    IsDocked = true;
                    PullOffsetY = 0f;
                    FreeOffsetX = 0f;
                    FreeOffsetY = 0f;
                    BridgeTension = 0f;
                }
                else
                {
                    BridgeTension = Math.Max(0f, 1f - (FreeOffsetY - snap) / Math.Max(12f, detach));
                }
            }
            return BridgeTension;
        }

        public void ReleaseDrag()
        {
            if (IsDocked)
            {
                PullOffsetY = 0f;
                BridgeTension = 0f;
            }
        }

        public void ForceDock()
        {
            IsDocked = true;
            PullOffsetY = 0f;
            FreeOffsetX = 0f;
            FreeOffsetY = 0f;
            BridgeTension = 0f;
        }
    }

    /// <summary>
    /// Closed-form damped harmonic oscillator &amp; 3-knot folding progress line ported from
    /// OpenMotion 08-kippe-progress-motion (waves at x=-21/0/+21, y=-37/+37/-17 with releaseAnchor).
    /// </summary>
    internal sealed class KippeFoldProgressLine
    {
        private struct SpringState
        {
            public float Value;
            public float Velocity;
        }

        private static readonly float[] KnotX = new float[] { -21f, 0f, 21f };
        private static readonly float[] KnotY = new float[] { -37f, 37f, -17f };
        private static readonly float[] ReleaseRates = new float[] { 18.8f, 20.8f, 23.5f };

        private readonly SpringState[] _knots = new SpringState[3];
        private SpringState _foldCenter = new SpringState { Value = 0f, Velocity = 0f };
        private SpringState _foldWidth = new SpringState { Value = 1f, Velocity = 0f };
        private float _progress = 0.62f;
        private bool _paused;
        private float? _releaseAnchor;

        public bool IsPaused { get { return _paused; } }
        public float Progress { get { return _progress; } }

        public void SetPaused(bool paused, float progressFraction)
        {
            _progress = Math.Max(0.12f, Math.Min(0.95f, progressFraction));
            if (_paused == paused) return;
            _paused = paused;
            if (!paused)
            {
                // Lock midpoint of main crest/trough in track coordinates so crease unfolds in place
                _releaseAnchor = _progress;
            }
            else
            {
                _releaseAnchor = null;
            }
        }

        public bool Step(float dt)
        {
            if (dt <= 0f || dt > 0.1f) dt = 0.016f;
            bool moving = false;
            float targetWidth = _paused ? 1.0f : 0.30f;
            AdvanceClosedFormSpring(ref _foldWidth, targetWidth, dt, 260f, 24f);
            AdvanceClosedFormSpring(ref _foldCenter, _paused ? -12f : 0f, dt, 220f, 22f);

            for (int i = 0; i < 3; i++)
            {
                float target = _paused ? KnotY[i] : 0f;
                float stiff = _paused ? 320f : (ReleaseRates[i] * ReleaseRates[i]);
                float damp = _paused ? 20f : (ReleaseRates[i] * 1.35f);
                AdvanceClosedFormSpring(ref _knots[i], target, dt, stiff, damp);
                if (Math.Abs(_knots[i].Value - target) > 0.15f || Math.Abs(_knots[i].Velocity) > 0.4f)
                    moving = true;
            }
            if (!_paused && !moving) _releaseAnchor = null;
            return moving;
        }

        public void Draw(Graphics g, RectangleF bounds, Color activeColor, Color pausedColor)
        {
            if (bounds.Width < 24f || bounds.Height < 8f) return;
            float midY = bounds.Y + bounds.Height * 0.5f;
            float trackH = Math.Max(2f, bounds.Height * 0.34f);

            // Base hairline track
            using (var trackPen = new Pen(Color.FromArgb(52, 255, 255, 255), Math.Max(1.5f, Theme.Sf(2f))))
            {
                trackPen.StartCap = LineCap.Round;
                trackPen.EndCap = LineCap.Round;
                g.DrawLine(trackPen, bounds.Left, midY, bounds.Right, midY);
            }

            float anchorFrac = _releaseAnchor.HasValue ? _releaseAnchor.Value : _progress;
            float endX = bounds.Left + bounds.Width * _progress;
            float foldOriginX = bounds.Left + bounds.Width * anchorFrac + _foldCenter.Value * Theme.Sf(0.45f);
            float scaleX = Math.Max(0.30f, _foldWidth.Value) * Theme.Sf(0.62f);
            float scaleY = (trackH / 37f);

            bool hasWave = Math.Abs(_knots[0].Value) > 0.25f || Math.Abs(_knots[1].Value) > 0.25f || Math.Abs(_knots[2].Value) > 0.25f;
            Color lineCol = _paused ? pausedColor : activeColor;

            using (var pen = new Pen(lineCol, Math.Max(2f, Theme.Sf(2.4f))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (!hasWave)
                {
                    g.DrawLine(pen, bounds.Left, midY, endX, midY);
                    return;
                }

                float k0x = Math.Max(bounds.Left + 8f, Math.Min(bounds.Right - 14f, foldOriginX + KnotX[0] * scaleX));
                float k1x = Math.Max(k0x + 4f, Math.Min(bounds.Right - 8f, foldOriginX + KnotX[1] * scaleX));
                float k2x = Math.Max(k1x + 4f, Math.Min(bounds.Right - 4f, foldOriginX + KnotX[2] * scaleX));
                float leadX = Math.Max(bounds.Left, k0x - Theme.Sf(10f));
                float tailX = Math.Min(bounds.Right, Math.Max(endX, k2x + Theme.Sf(10f)));

                var pts = new PointF[]
                {
                    new PointF(bounds.Left, midY),
                    new PointF(leadX, midY),
                    new PointF(k0x, midY + _knots[0].Value * scaleY),
                    new PointF(k1x, midY + _knots[1].Value * scaleY),
                    new PointF(k2x, midY + _knots[2].Value * scaleY),
                    new PointF(tailX, midY)
                };
                using (var gp = new GraphicsPath())
                {
                    gp.AddLine(pts[0], pts[1]);
                    gp.AddCurve(new PointF[] { pts[1], pts[2], pts[3], pts[4], pts[5] }, 0.45f);
                    g.DrawPath(pen, gp);
                }
            }
        }

        private static void AdvanceClosedFormSpring(ref SpringState s, float target, float dt, float stiffness, float damping)
        {
            float decay = damping * 0.5f;
            float disc = stiffness - decay * decay;
            float dist = s.Value - target;
            if (disc > 0.001f)
            {
                float omega = (float)Math.Sqrt(disc);
                float env = (float)Math.Exp(-decay * dt);
                float cos = (float)Math.Cos(omega * dt);
                float sinOverW = (float)Math.Sin(omega * dt) / omega;
                float vel = s.Velocity;
                s.Value = target + env * (dist * cos + (vel + decay * dist) * sinOverW);
                s.Velocity = env * (vel * cos - (decay * vel + stiffness * dist) * sinOverW);
            }
            else
            {
                // Critically / over-damped fallback
                float env = (float)Math.Exp(-decay * dt);
                float vel = s.Velocity;
                s.Value = target + env * (dist + (vel + decay * dist) * dt);
                s.Velocity = env * (vel - decay * (vel + decay * dist) * dt);
            }
        }
    }

    /// <summary>
    /// BrimDeck-inspired Top-Edge Liquid Notch / Capsule / Indicator Hub with OpenMotion 05-liquid-dock
    /// edge snap hysteresis and hover/click spring-expanded 3-page control center:
    ///   Page 0: Hardware dot-matrix telemetry (15-run-cadence-telemetry scrubbable chart)
    ///   Page 1: Bluetooth &amp; USB peripheral battery hub
    ///   Page 2: In-memory clipboard quick paste, Keep-Awake &amp; Kippe fold pause control
    /// </summary>
    internal sealed class TopNotchHubForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int GWL_EXSTYLE = -20;

        private readonly Timer _animTimer = new Timer { Interval = 16 };
        private readonly Timer _watchdog = new Timer { Interval = 600 };
        private readonly LiquidEdgeSnapState _snap = new LiquidEdgeSnapState();
        private readonly KippeFoldProgressLine _foldLine = new KippeFoldProgressLine();

        private HudDisplayConfig _config;
        private AlertPolicy _alertPolicy;
        private MonitorTelemetryFrame _frame;
        private ContextMenuStrip _menu;

        // Premultiplied GDI layered surface cache
        private Bitmap _surface;
        private IntPtr _memDc;
        private IntPtr _dib;
        private IntPtr _bits;
        private IntPtr _oldObj;
        private Size _dibSize;

        // Spring expansion state (stiffness=360, damping=26 from 05-liquid-dock)
        private float _expandValue;
        private float _expandVel;
        private float _expandTarget;
        private bool _userVisible;
        private bool _suppressedByFullscreen;
        private bool _pinnedOpen;
        private int _activePage; // 0=Hardware, 1=Devices, 2=Tools
        private int _hoveredTab = -1;
        private int _hoveredAction = -1;
        private int _hoveredClipIdx = -1;
        private int _hoveredDevIdx = -1;
        private int _scrubIndex = -1;

        // Hover timers (180ms open delay, 320ms close delay)
        private bool _pointerInside;
        private DateTime _hoverEnterUtc = DateTime.MinValue;
        private DateTime _hoverLeaveUtc = DateTime.MinValue;
        private DateTime _lastAnimUtc = DateTime.UtcNow;

        // Drag state for 05-liquid-dock edge pull/detach/snap
        private bool _dragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private float _dragStartFreeX;
        private float _dragStartFreeY;

        // Hit rectangles inside current frame
        private RectangleF _pillBounds;
        private readonly RectangleF[] _tabRects = new RectangleF[3];
        private RectangleF _pinRect;
        private RectangleF _openMainRect;
        private RectangleF _configRect;
        private RectangleF _dotChartRect;
        private RectangleF _pauseBtnRect;
        private RectangleF _awakeBtnRect;
        private readonly List<RectangleF> _clipRowRects = new List<RectangleF>();
        private readonly List<string> _clipRowTexts = new List<string>();
        private readonly List<RectangleF> _devRowRects = new List<RectangleF>();
        private readonly List<string> _devRowKeys = new List<string>();
        private string _toastText = "";
        private DateTime _toastUntilUtc = DateTime.MinValue;

        public event EventHandler RestoreMainRequested;
        public event EventHandler OpenConfigRequested;
        public event EventHandler TogglePauseRequested;
        public event EventHandler CycleKeepAwakeRequested;
        public event EventHandler<string> CopyClipboardRequested;
        public event EventHandler<string> InspectDeviceRequested;
        public event Action<TopNotchStyle> NotchStyleChanged;
        public event EventHandler CloseNotchRequested;
        public event EventHandler ExitAppRequested;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (_config != null && _config.WidgetClickThrough)
                    cp.ExStyle |= WS_EX_TRANSPARENT;
                return cp;
            }
        }

        public TopNotchHubForm(HudDisplayConfig config, AlertPolicy alertPolicy)
        {
            _config = config ?? HudDisplayConfig.CreateDefault();
            _alertPolicy = alertPolicy ?? AlertPolicy.CreateDefault();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = BrandAsset.AppName + " 顶边液态刘海";
            AccessibleName = "顶边液态刘海监控中心";
            Cursor = Cursors.Hand;

            _animTimer.Tick += OnAnimTick;
            _watchdog.Tick += OnWatchdogTick;
        }

        public int ActivePage
        {
            get { return _activePage; }
            set
            {
                int clamped = Math.Max(0, Math.Min(2, value));
                if (_activePage == clamped) return;
                _activePage = clamped;
                RenderAndPresent();
            }
        }

        public bool IsExpanded { get { return _expandTarget > 0.5f; } }
        public LiquidEdgeSnapState SnapState { get { return _snap; } }

        public void UpdateConfig(HudDisplayConfig config, AlertPolicy alertPolicy)
        {
            if (config != null) _config = config;
            if (alertPolicy != null) _alertPolicy = alertPolicy;
            ApplyClickThroughStyle();
            if (_userVisible && !IsDisposed)
            {
                RepositionAndPresent();
            }
        }

        public void UpdateTelemetry(MonitorTelemetryFrame frame)
        {
            _frame = frame;
            if (frame != null)
            {
                _foldLine.SetPaused(frame.Paused, frame.Paused ? 0.58f : 0.72f);
            }
            if (!_userVisible || IsDisposed || _suppressedByFullscreen) return;
            RenderAndPresent();
        }

        public void ShowNotch()
        {
            if (IsDisposed) return;
            _userVisible = true;
            _suppressedByFullscreen = _config.NotchAutoHideFullscreen && TaskbarMonitorBar.IsFullscreenActiveStatic();
            if (!_watchdog.Enabled) _watchdog.Start();
            if (!_animTimer.Enabled) _animTimer.Start();
            if (_suppressedByFullscreen)
            {
                if (Visible) Hide();
                return;
            }
            if (!Visible) Show();
            ApplyClickThroughStyle();
            RepositionAndPresent();
            ReassertTopmost();
        }

        private void ReassertTopmost()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        public void HideNotch()
        {
            _userVisible = false;
            _pinnedOpen = false;
            _expandTarget = 0f;
            _expandValue = 0f;
            _expandVel = 0f;
            _watchdog.Stop();
            _animTimer.Stop();
            if (Visible && !IsDisposed) Hide();
        }

        public void SetExpandedForTest(bool expanded, int pageIndex)
        {
            _activePage = Math.Max(0, Math.Min(2, pageIndex));
            _expandTarget = expanded ? 1f : 0f;
            _expandValue = _expandTarget;
            _expandVel = 0f;
        }

        public Bitmap RenderPreviewBitmap(int width, int height)
        {
            int w = Math.Max(120, width);
            int h = Math.Max(28, height);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                PaintSurface(g, w, h);
            }
            return bmp;
        }

        private void ApplyClickThroughStyle()
        {
            if (!IsHandleCreated || IsDisposed) return;
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            bool want = _config != null && _config.WidgetClickThrough;
            int next = want ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            if (next != ex)
            {
                SetWindowLong(Handle, GWL_EXSTYLE, next);
            }
        }

        private Screen ResolveTargetScreen()
        {
            Screen[] all = Screen.AllScreens;
            if (all != null && all.Length > 0 && _config != null && _config.MonitorIndex >= 0 && _config.MonitorIndex < all.Length)
                return all[_config.MonitorIndex];
            return Screen.PrimaryScreen ?? (all != null && all.Length > 0 ? all[0] : null);
        }

        private Size ComputeCollapsedSize()
        {
            float scale = GetScale();
            int count = (_config != null && _config.NotchMetrics != null) ? Math.Max(2, Math.Min(4, _config.NotchMetrics.Count)) : 4;
            int densityPad = _config != null && _config.Density == WidgetDensity.Compact ? -12
                : (_config != null && _config.Density == WidgetDensity.Relaxed ? 16 : 0);

            TopNotchStyle style = _config != null ? _config.NotchStyle : TopNotchStyle.Notch;
            if (style == TopNotchStyle.Indicator)
            {
                int iw = (int)Math.Round((74 * count + 34 + densityPad) * scale);
                int ih = (int)Math.Round(20 * scale);
                return new Size(Math.Max(180, iw), Math.Max(16, ih));
            }
            int w = (int)Math.Round((78 * count + 46 + densityPad) * scale);
            int h = (int)Math.Round((style == TopNotchStyle.Notch ? 30 : 32) * scale);
            return new Size(Math.Max(220, w), Math.Max(26, h));
        }

        private Size ComputeExpandedSize()
        {
            float scale = GetScale();
            int w = (int)Math.Round(444 * scale);
            int h = (int)Math.Round(236 * scale);
            return new Size(w, h);
        }

        private float GetScale()
        {
            float fontScale = (_config != null ? _config.FontScalePercent : 100) / 100f;
            return Theme.DpiScale * fontScale;
        }

        private void RepositionAndPresent()
        {
            if (!_userVisible || IsDisposed || _suppressedByFullscreen) return;
            Screen scr = ResolveTargetScreen();
            if (scr == null) return;

            Size col = ComputeCollapsedSize();
            Size exp = ComputeExpandedSize();
            float t = Math.Max(0f, Math.Min(1.06f, _expandValue));
            int curW = (int)Math.Round(col.Width + (exp.Width - col.Width) * t);
            int curH = (int)Math.Round(col.Height + (exp.Height - col.Height) * t);

            // Reserve extra top/side canvas margin for concave liquid ears & shadow
            int earPad = (int)Math.Round(Math.Max(16, _config != null ? _config.NotchSmoothK : 24) * Theme.DpiScale);
            int shadowBottom = Theme.S(14);
            int topPullPad = _snap.IsDocked ? (int)Math.Round(_snap.PullOffsetY * Theme.DpiScale) : Theme.S(8);
            int topGap = (!_snap.IsDocked) ? 0
                : ((_config != null && _config.NotchStyle == TopNotchStyle.Capsule) ? Theme.S(7) : 0);

            int winW = Math.Max(curW + earPad * 2, Theme.S(240));
            int winH = Math.Max(curH + topGap + topPullPad + shadowBottom, Theme.S(38));

            int x, y;
            if (_snap.IsDocked)
            {
                x = scr.Bounds.Left + (scr.Bounds.Width - winW) / 2;
                y = scr.Bounds.Top;
            }
            else
            {
                x = scr.Bounds.Left + (scr.Bounds.Width - winW) / 2 + (int)Math.Round(_snap.FreeOffsetX);
                y = scr.Bounds.Top + (int)Math.Round(_snap.FreeOffsetY);
                if (x < scr.Bounds.Left - earPad) x = scr.Bounds.Left - earPad;
                if (x + winW > scr.Bounds.Right + earPad) x = scr.Bounds.Right + earPad - winW;
                if (y < scr.Bounds.Top) y = scr.Bounds.Top;
                if (y + winH > scr.WorkingArea.Bottom) y = Math.Max(scr.Bounds.Top, scr.WorkingArea.Bottom - winH);
            }

            if (Bounds.X != x || Bounds.Y != y || Bounds.Width != winW || Bounds.Height != winH)
            {
                SetWindowPos(Handle, new IntPtr(-1), x, y, winW, winH, 0x0010 | 0x0040);
            }
            RenderAndPresent();
        }

        private void OnWatchdogTick(object sender, EventArgs e)
        {
            if (!_userVisible || IsDisposed) return;
            bool shouldHide = _config != null && _config.NotchAutoHideFullscreen && TaskbarMonitorBar.IsFullscreenActiveStatic();
            if (shouldHide != _suppressedByFullscreen)
            {
                _suppressedByFullscreen = shouldHide;
                if (shouldHide)
                {
                    if (Visible) Hide();
                    return;
                }
                if (!Visible) Show();
                RepositionAndPresent();
                ReassertTopmost();
                return;
            }
            if (Visible && !_suppressedByFullscreen)
            {
                ReassertTopmost();
            }
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            if (!_userVisible || IsDisposed || _suppressedByFullscreen) return;
            DateTime now = DateTime.UtcNow;
            float dt = (float)(now - _lastAnimUtc).TotalSeconds;
            _lastAnimUtc = now;
            if (dt <= 0f || dt > 0.08f) dt = 0.016f;

            // Handle 180ms hover-open & 320ms hover-close hysteresis
            if (!_dragging && !_pinnedOpen && _config != null && _config.NotchHoverExpand && !_config.WidgetClickThrough)
            {
                if (_pointerInside && _expandTarget < 0.5f && _hoverEnterUtc != DateTime.MinValue &&
                    (now - _hoverEnterUtc).TotalMilliseconds >= 180)
                {
                    _expandTarget = 1f;
                }
                else if (!_pointerInside && _expandTarget > 0.5f && _hoverLeaveUtc != DateTime.MinValue &&
                    (now - _hoverLeaveUtc).TotalMilliseconds >= 320)
                {
                    _expandTarget = 0f;
                    _scrubIndex = -1;
                }
            }

            // Closed-form spring step (stiffness=360, damping=28 — crisp BrimDeck / OpenMotion feel)
            bool springMoving = false;
            if (Math.Abs(_expandValue - _expandTarget) > 0.002f || Math.Abs(_expandVel) > 0.01f)
            {
                float force = -360f * (_expandValue - _expandTarget) - 28f * _expandVel;
                _expandVel += force * dt;
                _expandValue += _expandVel * dt;
                if (_expandValue < 0f) { _expandValue = 0f; _expandVel = 0f; }
                if (_expandValue > 1.04f) _expandValue = 1.04f;
                springMoving = true;
            }
            else if (_expandValue != _expandTarget)
            {
                _expandValue = _expandTarget;
                _expandVel = 0f;
                springMoving = true;
            }

            bool foldMoving = _foldLine.Step(dt);
            bool toastExpired = !string.IsNullOrEmpty(_toastText) && now > _toastUntilUtc;
            if (toastExpired) _toastText = "";

            if (springMoving || _dragging)
            {
                RepositionAndPresent();
            }
            else if (foldMoving || toastExpired)
            {
                RenderAndPresent();
            }
        }

        private void RenderAndPresent()
        {
            if (!_userVisible || IsDisposed || !IsHandleCreated || !Visible) return;
            int w = Width;
            int h = Height;
            if (w <= 0 || h <= 0) return;

            if (_surface == null || _surface.Width != w || _surface.Height != h)
            {
                if (_surface != null) _surface.Dispose();
                _surface = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            }

            using (Graphics g = Graphics.FromImage(_surface))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                PaintSurface(g, w, h);
            }

            UploadPremultipliedLayered(_surface);
        }

        private void PaintSurface(Graphics g, int canvasW, int canvasH)
        {
            float t = Math.Max(0f, Math.Min(1f, _expandValue));
            TopNotchStyle style = _config != null ? _config.NotchStyle : TopNotchStyle.Notch;
            bool dockedNotch = _snap.IsDocked && style == TopNotchStyle.Notch;
            bool dockedIndicator = _snap.IsDocked && style == TopNotchStyle.Indicator && t < 0.08f;

            float earPad = Math.Max(14f, (_config != null ? _config.NotchSmoothK : 24) * Theme.DpiScale);
            float pillW = Math.Max(160f, canvasW - earPad * 2f);
            float topGap = (!_snap.IsDocked) ? Theme.Sf(6f)
                : (style == TopNotchStyle.Capsule ? Theme.Sf(7f) : 0f);
            float pullY = _snap.IsDocked ? (_snap.PullOffsetY * Theme.DpiScale) : 0f;
            float pillH = Math.Max(16f, canvasH - topGap - pullY - Theme.Sf(12f));
            float pillX = (canvasW - pillW) * 0.5f;
            float pillY = topGap + pullY;

            _pillBounds = new RectangleF(pillX, pillY, pillW, pillH);

            int opacityPct = _config != null ? Math.Max(60, Math.Min(100, _config.WidgetOpacityPercent)) : 96;
            int baseAlpha = (int)Math.Round(244 * (opacityPct / 100.0));
            Color bodyFill = Color.FromArgb(baseAlpha, 12, 15, 22);
            Color rimColor = Color.FromArgb((int)Math.Round(68 * (opacityPct / 100.0)), 255, 255, 255);

            // Soft drop shadow beneath expanded or floating pill
            if (!dockedIndicator)
            {
                float shadowR = dockedNotch ? Theme.Sf(16f) : Math.Min(pillH * 0.5f, Theme.Sf(18f));
                var shadowRect = new RectangleF(pillX + Theme.Sf(1f), pillY + Theme.Sf(3f), pillW - Theme.Sf(2f), pillH + Theme.Sf(3f));
                using (GraphicsPath sp = CreatePillPath(shadowRect, shadowR, dockedNotch && pullY < 2f))
                using (var sb = new SolidBrush(Color.FromArgb(Math.Min(85, 36 + (int)(t * 44)), 0, 0, 0)))
                {
                    g.FillPath(sb, sp);
                }
            }

            // 05-liquid-dock liquid neck bridge when docked and pulling away OR flush notch outer concave fillets!
            if (_snap.IsDocked && (style == TopNotchStyle.Notch || _snap.BridgeTension > 0.02f))
            {
                float k = Math.Max(10f, (_config != null ? _config.NotchSmoothK : 24) * Theme.DpiScale * 0.62f);
                if (pullY > 1f)
                {
                    // Stretched liquid neck connecting top edge (y=0) to pulling pill (y=pillY)
                    float neckHalf = Math.Max(Theme.Sf(14f), pillW * (0.44f - 0.24f * _snap.BridgeTension));
                    float cx = pillX + pillW * 0.5f;
                    using (var bridgePath = new GraphicsPath())
                    {
                        float topSpread = neckHalf + k * (1.25f - 0.35f * _snap.BridgeTension);
                        float midY = pillY * 0.52f;
                        bridgePath.AddLine(cx - topSpread, 0f, cx + topSpread, 0f);
                        bridgePath.AddBezier(cx + topSpread, 0f, cx + neckHalf * 0.92f, midY, cx + neckHalf, pillY, cx + neckHalf + Theme.Sf(6f), pillY + Theme.Sf(6f));
                        bridgePath.AddLine(cx + neckHalf + Theme.Sf(6f), pillY + Theme.Sf(6f), cx - neckHalf - Theme.Sf(6f), pillY + Theme.Sf(6f));
                        bridgePath.AddBezier(cx - neckHalf - Theme.Sf(6f), pillY + Theme.Sf(6f), cx - neckHalf, pillY, cx - neckHalf * 0.92f, midY, cx - topSpread, 0f);
                        bridgePath.CloseFigure();
                        using (var br = new SolidBrush(bodyFill))
                        {
                            g.FillPath(br, bridgePath);
                        }
                    }
                }
                else if (dockedNotch)
                {
                    // Seamless concave Notch ear fillets on left & right shoulders at y = 0
                    float earR = Math.Min(k, pillH * 0.65f);
                    DrawConcaveEarFillet(g, pillX, 0f, earR, true, bodyFill);
                    DrawConcaveEarFillet(g, pillX + pillW, 0f, earR, false, bodyFill);
                }
            }

            float cornerR = dockedIndicator
                ? Theme.Sf(7f)
                : (dockedNotch && pullY < 2f
                    ? Theme.Sf(14f + 4f * t)
                    : Math.Min(pillH * 0.5f, Theme.Sf(16f + 2f * t)));

            using (GraphicsPath bodyPath = CreatePillPath(_pillBounds, cornerR, dockedNotch && pullY < 2f))
            {
                using (var br = new SolidBrush(bodyFill))
                {
                    g.FillPath(br, bodyPath);
                }
                // Subtle obsidian-to-slate vertical gradient glaze
                using (var glaze = new LinearGradientBrush(_pillBounds,
                    Color.FromArgb(24, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(glaze, bodyPath);
                }
                using (var pen = new Pen(rimColor, 1f))
                {
                    g.DrawPath(pen, bodyPath);
                }

                // Clip inner content cleanly to pill geometry
                GraphicsState saved = g.Save();
                try
                {
                    g.SetClip(bodyPath, CombineMode.Intersect);
                    if (t < 0.35f)
                    {
                        PaintCollapsedBar(g, _pillBounds, 1f - t / 0.35f, dockedIndicator);
                    }
                    if (t > 0.20f)
                    {
                        float alpha = Math.Max(0f, Math.Min(1f, (t - 0.20f) / 0.80f));
                        PaintExpandedHub(g, _pillBounds, alpha);
                    }
                }
                finally
                {
                    g.Restore(saved);
                }
            }
        }

        private static void DrawConcaveEarFillet(Graphics g, float x, float y, float r, bool leftSide, Color fill)
        {
            if (r < 2f) return;
            using (var gp = new GraphicsPath())
            {
                if (leftSide)
                {
                    gp.AddLine(x - r, y, x + 1f, y);
                    gp.AddLine(x + 1f, y, x + 1f, y + r);
                    gp.AddArc(x - r * 2f, y, r * 2f, r * 2f, 0f, -90f);
                }
                else
                {
                    gp.AddLine(x - 1f, y, x + r, y);
                    gp.AddArc(x, y, r * 2f, r * 2f, 270f, -90f);
                    gp.AddLine(x - 1f, y + r, x - 1f, y);
                }
                gp.CloseFigure();
                using (var br = new SolidBrush(fill))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        private static GraphicsPath CreatePillPath(RectangleF r, float radius, bool flatTop)
        {
            float rad = Math.Max(2f, Math.Min(radius, Math.Min(r.Width * 0.5f, r.Height * 0.5f)));
            float d = rad * 2f;
            var gp = new GraphicsPath();
            if (flatTop)
            {
                gp.AddLine(r.Left, r.Top, r.Right, r.Top);
                gp.AddLine(r.Right, r.Top, r.Right, r.Bottom - rad);
                gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
                gp.AddArc(r.Left, r.Bottom - d, d, d, 90f, 90f);
                gp.CloseFigure();
            }
            else
            {
                gp.AddArc(r.Left, r.Top, d, d, 180f, 90f);
                gp.AddArc(r.Right - d, r.Top, d, d, 270f, 90f);
                gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
                gp.AddArc(r.Left, r.Bottom - d, d, d, 90f, 90f);
                gp.CloseFigure();
            }
            return gp;
        }

        private void PaintCollapsedBar(Graphics g, RectangleF box, float alpha, bool indicatorMode)
        {
            int a = (int)Math.Round(255 * Math.Max(0f, Math.Min(1f, alpha)));
            if (a <= 4) return;

            List<MonitorMetricId> metrics = (_config != null && _config.NotchMetrics != null && _config.NotchMetrics.Count > 0)
                ? _config.NotchMetrics
                : new List<MonitorMetricId> { MonitorMetricId.CpuUsage, MonitorMetricId.GpuTemp, MonitorMetricId.MemUsage, MonitorMetricId.NetDown };

            float padX = Theme.Sf(12f);
            float dotSize = indicatorMode ? Theme.Sf(5f) : Theme.Sf(6.5f);
            Color statusCol = (_frame != null && _frame.Paused) ? Color.FromArgb(a, 245, 158, 11) : Color.FromArgb(a, 52, 211, 153);
            using (var dotBr = new SolidBrush(statusCol))
            {
                g.FillEllipse(dotBr, box.Left + padX, box.Top + (box.Height - dotSize) * 0.5f, dotSize, dotSize);
            }

            float contentLeft = box.Left + padX + dotSize + Theme.Sf(8f);
            float contentW = Math.Max(40f, box.Right - padX - contentLeft);
            int count = Math.Min(4, metrics.Count);
            float cellW = contentW / Math.Max(1, count);

            float fontScale = (_config != null ? _config.FontScalePercent : 100) / 100f;
            float valPt = (indicatorMode ? 7.8f : 8.6f) * fontScale;
            float lblPt = (indicatorMode ? 7.2f : 7.8f) * fontScale;

            using (var lblFont = new Font(Theme.FontMonoMicro.FontFamily, lblPt, FontStyle.Regular))
            using (var valFont = new Font(Theme.FontMonoMicro.FontFamily, valPt, FontStyle.Bold))
            using (var lblBr = new SolidBrush(Color.FromArgb((int)(a * 0.62f), 203, 213, 225)))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                for (int i = 0; i < count; i++)
                {
                    MetricReading rd = MonitorMetricCatalog.Evaluate(metrics[i], _frame, _alertPolicy);
                    Color valCol = MonitorMetricCatalog.PickSeverityColor(rd.Severity, Color.FromArgb(a, 248, 250, 252), true);
                    valCol = Color.FromArgb(a, valCol.R, valCol.G, valCol.B);

                    float cx = contentLeft + i * cellW;
                    var cellRect = new RectangleF(cx, box.Top, cellW, box.Height);
                    string shortLbl = rd.ShortLabel ?? "";
                    string valText = rd.CompactValueText ?? "—";

                    if (i > 0)
                    {
                        using (var sepPen = new Pen(Color.FromArgb((int)(a * 0.16f), 255, 255, 255), 1f))
                        {
                            g.DrawLine(sepPen, cx, box.Top + box.Height * 0.26f, cx, box.Bottom - box.Height * 0.26f);
                        }
                    }

                    SizeF lSz = g.MeasureString(shortLbl + " ", lblFont);
                    SizeF vSz = g.MeasureString(valText, valFont);
                    float totalTextW = lSz.Width + vSz.Width;
                    float startX = cellRect.Left + Math.Max(2f, (cellRect.Width - totalTextW) * 0.5f);

                    g.DrawString(shortLbl, lblFont, lblBr, new RectangleF(startX, cellRect.Top, lSz.Width + 2f, cellRect.Height),
                        new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });
                    using (var valBr = new SolidBrush(valCol))
                    {
                        g.DrawString(valText, valFont, valBr, new RectangleF(startX + lSz.Width - 2f, cellRect.Top, Math.Max(16f, cellRect.Right - (startX + lSz.Width - 2f)), cellRect.Height),
                            new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });
                    }
                }
            }
        }

        private void PaintExpandedHub(Graphics g, RectangleF box, float alpha)
        {
            int a = (int)Math.Round(255 * Math.Max(0f, Math.Min(1f, alpha)));
            if (a <= 6) return;

            float pad = Theme.Sf(14f);
            float headerY = box.Top + Theme.Sf(10f);
            float headerH = Theme.Sf(26f);

            // 1. Top Segmented 3-Page Navigation + Action Icons
            string[] tabTitles = new string[] { "硬件遥测", "外设电量", "快捷工具" };
            float tabW = Theme.Sf(72f);
            float tabGap = Theme.Sf(4f);
            float tabX = box.Left + pad;

            using (var tabFont = new Font(Theme.FontSmall.FontFamily, 8.5f, FontStyle.Bold))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                for (int i = 0; i < 3; i++)
                {
                    var tr = new RectangleF(tabX + i * (tabW + tabGap), headerY, tabW, headerH);
                    _tabRects[i] = tr;
                    bool active = _activePage == i;
                    bool hov = _hoveredTab == i;
                    if (active || hov)
                    {
                        using (GraphicsPath tp = Theme.CreateRoundedRect(tr, Theme.Sf(7f)))
                        using (var br = new SolidBrush(Color.FromArgb(active ? (int)(a * 0.22f) : (int)(a * 0.10f), 96, 165, 250)))
                        {
                            g.FillPath(br, tp);
                        }
                    }
                    using (var txtBr = new SolidBrush(Color.FromArgb(active ? a : (int)(a * 0.65f), active ? Color.FromArgb(147, 197, 253) : Color.FromArgb(226, 232, 240))))
                    {
                        g.DrawString(tabTitles[i], tabFont, txtBr, tr, fmt);
                    }
                }
            }

            // Right-side header buttons: Pin / Config / Open Main
            float btnH = Theme.Sf(22f);
            float btnY = headerY + (headerH - btnH) * 0.5f;
            float btnW = Theme.Sf(42f);
            _openMainRect = new RectangleF(box.Right - pad - btnW, btnY, btnW, btnH);
            _configRect = new RectangleF(_openMainRect.Left - Theme.Sf(4f) - btnW, btnY, btnW, btnH);
            _pinRect = new RectangleF(_configRect.Left - Theme.Sf(4f) - Theme.Sf(34f), btnY, Theme.Sf(34f), btnH);

            DrawMiniHeaderChip(g, _pinRect, _pinnedOpen ? "已钉" : "钉住", _pinnedOpen, _hoveredAction == 0, a);
            DrawMiniHeaderChip(g, _configRect, "配置", false, _hoveredAction == 1, a);
            DrawMiniHeaderChip(g, _openMainRect, "主窗", false, _hoveredAction == 2, a);

            // Hairline separator
            float bodyTop = headerY + headerH + Theme.Sf(8f);
            using (var div = new Pen(Color.FromArgb((int)(a * 0.14f), 255, 255, 255), 1f))
            {
                g.DrawLine(div, box.Left + pad, bodyTop - Theme.Sf(3f), box.Right - pad, bodyTop - Theme.Sf(3f));
            }

            var bodyRect = new RectangleF(box.Left + pad, bodyTop + Theme.Sf(3f), box.Width - pad * 2f, Math.Max(40f, box.Bottom - bodyTop - Theme.Sf(14f)));

            _clipRowRects.Clear();
            _clipRowTexts.Clear();
            _devRowRects.Clear();
            _devRowKeys.Clear();
            _dotChartRect = RectangleF.Empty;
            _pauseBtnRect = RectangleF.Empty;
            _awakeBtnRect = RectangleF.Empty;

            if (_activePage == 0)
            {
                PaintHardwarePage(g, bodyRect, a);
            }
            else if (_activePage == 1)
            {
                PaintDevicesPage(g, bodyRect, a);
            }
            else
            {
                PaintToolsPage(g, bodyRect, a);
            }

            // Ephemeral toast feedback at bottom right
            if (!string.IsNullOrEmpty(_toastText) && DateTime.UtcNow <= _toastUntilUtc)
            {
                using (var tf = new Font(Theme.FontSmall.FontFamily, 8f, FontStyle.Bold))
                using (var br = new SolidBrush(Color.FromArgb(a, 52, 211, 153)))
                {
                    g.DrawString(_toastText, tf, br, new RectangleF(box.Left + pad, box.Bottom - Theme.Sf(18f), box.Width - pad * 2f, Theme.Sf(16f)),
                        new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
                }
            }
        }

        private static void DrawMiniHeaderChip(Graphics g, RectangleF r, string text, bool active, bool hovered, int a)
        {
            Color bg = active
                ? Color.FromArgb((int)(a * 0.28f), 59, 130, 246)
                : Color.FromArgb(hovered ? (int)(a * 0.18f) : (int)(a * 0.08f), 255, 255, 255);
            using (GraphicsPath gp = Theme.CreateRoundedRect(r, Theme.Sf(6f)))
            using (var br = new SolidBrush(bg))
            {
                g.FillPath(br, gp);
            }
            using (var f = new Font(Theme.FontSmall.FontFamily, 7.6f, active ? FontStyle.Bold : FontStyle.Regular))
            using (var txtBr = new SolidBrush(Color.FromArgb(a, active ? Color.FromArgb(147, 197, 253) : Color.FromArgb(203, 213, 225))))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(text, f, txtBr, r, fmt);
            }
        }

        private void PaintHardwarePage(Graphics g, RectangleF r, int a)
        {
            // Top 4 compact KPI tiles: CPU, GPU, MEM, NET+Daily
            float tileGap = Theme.Sf(6f);
            float tileW = (r.Width - tileGap * 3f) / 4f;
            float tileH = Theme.Sf(50f);

            MetricReading cpuR = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuUsage, _frame, _alertPolicy);
            MetricReading cpuF = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuFreq, _frame, _alertPolicy);
            MetricReading cpuT = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuTemp, _frame, _alertPolicy);
            MetricReading gpuU = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuUsage, _frame, _alertPolicy);
            MetricReading gpuT = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuTemp, _frame, _alertPolicy);
            MetricReading gpuW = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuPower, _frame, _alertPolicy);
            MetricReading memR = MonitorMetricCatalog.Evaluate(MonitorMetricId.MemUsage, _frame, _alertPolicy);
            MetricReading netD = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetDown, _frame, _alertPolicy);
            MetricReading netDaily = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetDailyTotal, _frame, _alertPolicy);

            string cpuSub = cpuT.HasValue ? (cpuF.HasValue ? (cpuF.CompactValueText + " · " + cpuT.ValueText) : cpuT.ValueText)
                : (cpuF.HasValue ? cpuF.ValueText : "实时频率");
            string gpuMain = gpuU.HasValue ? gpuU.ValueText : (gpuT.HasValue ? gpuT.ValueText : "—");
            string gpuSub = gpuT.HasValue && gpuW.HasValue ? (gpuT.ValueText + " · " + gpuW.ValueText)
                : (gpuT.HasValue ? gpuT.ValueText : (gpuW.HasValue ? gpuW.ValueText : "独立显卡"));
            MetricSeverity gpuSev = gpuT.Severity >= gpuU.Severity ? gpuT.Severity : gpuU.Severity;

            string[] titles = { "CPU", "GPU", "内存", "网络 ↓" };
            string[] mains = { cpuR.ValueText, gpuMain, memR.ValueText, netD.CompactValueText };
            string[] subs = { cpuSub, gpuSub, "物理占用", "今日 " + netDaily.CompactValueText };
            MetricSeverity[] sevs = { cpuR.Severity >= cpuT.Severity ? cpuR.Severity : cpuT.Severity, gpuSev, memR.Severity, MetricSeverity.Normal };

            using (var titleF = new Font(Theme.FontSmall.FontFamily, 7.6f, FontStyle.Regular))
            using (var valF = new Font(Theme.FontMonoMicro.FontFamily, 11.2f, FontStyle.Bold))
            using (var subF = new Font(Theme.FontMonoMicro.FontFamily, 7.2f, FontStyle.Regular))
            {
                for (int i = 0; i < 4; i++)
                {
                    var tr = new RectangleF(r.Left + i * (tileW + tileGap), r.Top, tileW, tileH);
                    Color accent = MonitorMetricCatalog.PickSeverityColor(sevs[i], Color.FromArgb(248, 250, 252), true);
                    using (GraphicsPath gp = Theme.CreateRoundedRect(tr, Theme.Sf(8f)))
                    using (var bg = new SolidBrush(Color.FromArgb((int)(a * 0.08f), 255, 255, 255)))
                    {
                        g.FillPath(bg, gp);
                    }
                    using (var tBr = new SolidBrush(Color.FromArgb((int)(a * 0.60f), 148, 163, 184)))
                        g.DrawString(titles[i], titleF, tBr, tr.Left + Theme.Sf(7f), tr.Top + Theme.Sf(4f));
                    using (var vBr = new SolidBrush(Color.FromArgb(a, accent)))
                        g.DrawString(mains[i], valF, vBr, tr.Left + Theme.Sf(7f), tr.Top + Theme.Sf(17f));
                    using (var sBr = new SolidBrush(Color.FromArgb((int)(a * 0.72f), 148, 163, 184)))
                        g.DrawString(subs[i], subF, sBr, new RectangleF(tr.Left + Theme.Sf(7f), tr.Top + Theme.Sf(35f), tr.Width - Theme.Sf(10f), Theme.Sf(14f)),
                            new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
                }
            }

            // Bottom: OpenMotion 15-run-cadence-telemetry 4x4 Dot-Matrix Scrubbable Telemetry Chart
            float chartTop = r.Top + tileH + Theme.Sf(8f);
            float chartH = Math.Max(46f, r.Bottom - chartTop);
            _dotChartRect = new RectangleF(r.Left, chartTop, r.Width, chartH);

            using (GraphicsPath cg = Theme.CreateRoundedRect(_dotChartRect, Theme.Sf(8f)))
            using (var bg = new SolidBrush(Color.FromArgb((int)(a * 0.06f), 255, 255, 255)))
            {
                g.FillPath(bg, cg);
            }

            IList<double> cpuHist = _frame != null ? _frame.CpuHistory : null;
            IList<double> gpuHist = _frame != null ? _frame.GpuHistory : null;
            IList<string> timeHist = _frame != null ? _frame.TimeHistory : null;
            int n = cpuHist != null ? cpuHist.Count : 0;

            float innerPad = Theme.Sf(8f);
            var plot = new RectangleF(_dotChartRect.Left + innerPad, _dotChartRect.Top + Theme.Sf(18f),
                Math.Max(40f, _dotChartRect.Width - innerPad * 2f), Math.Max(22f, _dotChartRect.Height - Theme.Sf(24f)));

            // Header label + live scrub readout
            string scrubHeader = "CPU / GPU 实时点阵遥测 (悬停回溯)";
            if (_scrubIndex >= 0 && _scrubIndex < n)
            {
                string ts = (timeHist != null && _scrubIndex < timeHist.Count) ? timeHist[_scrubIndex] : ("-" + (n - 1 - _scrubIndex) + "s");
                string gVal = (gpuHist != null && _scrubIndex < gpuHist.Count) ? (" · GPU " + gpuHist[_scrubIndex].ToString("0") + "%") : "";
                scrubHeader = ts + "  |  CPU " + cpuHist[_scrubIndex].ToString("0.0") + "%" + gVal;
            }
            using (var hf = new Font(Theme.FontMonoMicro.FontFamily, 7.4f, FontStyle.Regular))
            using (var hbr = new SolidBrush(Color.FromArgb((int)(a * 0.78f), _scrubIndex >= 0 ? Color.FromArgb(147, 197, 253) : Color.FromArgb(148, 163, 184))))
            {
                g.DrawString(scrubHeader, hf, hbr, _dotChartRect.Left + innerPad, _dotChartRect.Top + Theme.Sf(4f));
            }

            // 4x4 DIP dot-matrix pitch with vertical luminance/radius decay & recency highlight
            float pitch = Math.Max(3.5f, Theme.Sf(4.5f));
            int cols = Math.Max(8, (int)Math.Floor(plot.Width / pitch));
            int rows = Math.Max(4, (int)Math.Floor(plot.Height / pitch));
            int focusCol = (_scrubIndex >= 0 && n > 1)
                ? (int)Math.Round((_scrubIndex / (double)(n - 1)) * (cols - 1))
                : (cols - 1);

            for (int c = 0; c < cols; c++)
            {
                double val = 0.0;
                if (n > 0)
                {
                    int idx = n == 1 ? 0 : (int)Math.Round((c / (double)(cols - 1)) * (n - 1));
                    val = Math.Max(0.0, Math.Min(100.0, cpuHist[idx]));
                }
                double levelRows = (val / 100.0) * rows;
                int topRow = Math.Max(0, Math.Min(rows - 1, (int)Math.Ceiling(levelRows) - 1));

                float distToFocus = Math.Abs(c - focusCol);
                float recency = Math.Max(0f, 1f - distToFocus / Math.Max(6f, cols * 0.24f));

                for (int row = 0; row < rows; row++)
                {
                    if (row > topRow && levelRows < 0.5) continue;
                    if (row > topRow) continue;
                    float cx = plot.Left + c * pitch + pitch * 0.5f;
                    float cy = plot.Bottom - row * pitch - pitch * 0.5f;
                    bool isTop = (row == topRow);
                    float depthFrac = topRow > 0 ? (row / (float)topRow) : 1f; // 1 at top contour, 0 at base
                    float vRad = 0.62f + 0.38f * depthFrac;
                    float effRad = (pitch * 0.34f) * vRad * (0.82f + 0.26f * recency) * (isTop ? 1.15f : 0.92f);

                    int rCol = (int)Math.Round(72 + (96 - 72) * recency + (isTop ? 55 : 0));
                    int gCol = (int)Math.Round(88 + (165 - 88) * recency + (isTop ? 55 : 0));
                    int bCol = (int)Math.Round(112 + (250 - 112) * recency + (isTop ? 5 : 0));
                    int dotA = (int)Math.Round(a * (0.28f + 0.52f * depthFrac + 0.20f * recency));
                    dotA = Math.Max(18, Math.Min(a, dotA));

                    using (var db = new SolidBrush(Color.FromArgb(dotA, Math.Min(255, rCol), Math.Min(255, gCol), Math.Min(255, bCol))))
                    {
                        g.FillEllipse(db, cx - effRad, cy - effRad, effRad * 2f, effRad * 2f);
                    }
                }
            }

            // 1px dot every 4px dotted live / scrub cursor hairline
            float curX = plot.Left + focusCol * pitch + pitch * 0.5f;
            using (var curBr = new SolidBrush(Color.FromArgb((int)(a * 0.68f), _scrubIndex >= 0 ? Color.FromArgb(147, 197, 253) : Color.FromArgb(148, 163, 184))))
            {
                for (float py = plot.Top; py <= plot.Bottom; py += Theme.Sf(4f))
                {
                    g.FillRectangle(curBr, curX - 0.5f, py, Theme.Sf(1.2f), Theme.Sf(1.4f));
                }
            }
        }

        private void PaintDevicesPage(Graphics g, RectangleF r, int a)
        {
            var items = new List<UsbPort>();
            if (_frame != null && _frame.Bluetooth != null)
            {
                for (int i = 0; i < _frame.Bluetooth.Devices.Count; i++)
                {
                    BluetoothPeripheralInfo bt = _frame.Bluetooth.Devices[i];
                    if (bt != null && bt.IsConnected) items.Add(bt.ToDisplayPort());
                }
            }
            if (_frame != null && _frame.ConnectedUsbPorts != null)
            {
                for (int i = 0; i < _frame.ConnectedUsbPorts.Count && items.Count < 5; i++)
                {
                    UsbPort u = _frame.ConnectedUsbPorts[i];
                    if (u != null && u.Connected) items.Add(u);
                }
            }

            if (items.Count == 0)
            {
                using (var f = new Font(Theme.FontSmall.FontFamily, 9f, FontStyle.Regular))
                using (var br = new SolidBrush(Color.FromArgb((int)(a * 0.65f), 148, 163, 184)))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("当前未检测到已连接的蓝牙或 USB 外设", f, br, r, fmt);
                }
                return;
            }

            int showCount = Math.Min(5, items.Count);
            float rowGap = Theme.Sf(4f);
            float rowH = Math.Min(Theme.Sf(30f), (r.Height - rowGap * (showCount - 1)) / showCount);

            using (var nameF = new Font(Theme.FontSmall.FontFamily, 8.4f, FontStyle.Bold))
            using (var metaF = new Font(Theme.FontMonoMicro.FontFamily, 7.8f, FontStyle.Regular))
            {
                for (int i = 0; i < showCount; i++)
                {
                    UsbPort dev = items[i];
                    var rowRect = new RectangleF(r.Left, r.Top + i * (rowH + rowGap), r.Width, rowH);
                    _devRowRects.Add(rowRect);
                    _devRowKeys.Add(dev.Key ?? "");

                    bool hov = _hoveredDevIdx == i;
                    using (GraphicsPath gp = Theme.CreateRoundedRect(rowRect, Theme.Sf(7f)))
                    using (var bg = new SolidBrush(Color.FromArgb(hov ? (int)(a * 0.16f) : (int)(a * 0.07f), 255, 255, 255)))
                    {
                        g.FillPath(bg, gp);
                    }

                    string tag = dev.IsBluetooth ? (string.IsNullOrEmpty(dev.ConnectionType) ? "蓝牙" : dev.ConnectionType) : DeviceClassifier.ShortSpeed(dev);
                    Color tagCol = dev.IsBluetooth ? Color.FromArgb(a, 147, 197, 253) : Color.FromArgb(a, 148, 163, 184);

                    using (var nBr = new SolidBrush(Color.FromArgb(a, 241, 245, 249)))
                    {
                        g.DrawString(dev.Device ?? "外设", nameF, nBr,
                            new RectangleF(rowRect.Left + Theme.Sf(10f), rowRect.Top, rowRect.Width * 0.50f, rowRect.Height),
                            new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
                    }

                    if (dev.IsBluetooth && dev.BatteryPercent.HasValue)
                    {
                        int pct = Math.Max(0, Math.Min(100, dev.BatteryPercent.Value));
                        Color batCol = dev.IsCharging ? Color.FromArgb(a, 52, 211, 153)
                            : (pct <= 10 ? Color.FromArgb(a, 248, 113, 113)
                            : (pct <= 20 ? Color.FromArgb(a, 251, 191, 36) : Color.FromArgb(a, 52, 211, 153)));

                        float barW = Theme.Sf(76f);
                        float barH = Theme.Sf(7f);
                        float barX = rowRect.Right - Theme.Sf(54f) - barW;
                        float barY = rowRect.Top + (rowRect.Height - barH) * 0.5f;
                        using (GraphicsPath trackGp = Theme.CreateRoundedRect(new RectangleF(barX, barY, barW, barH), barH * 0.5f))
                        using (var tb = new SolidBrush(Color.FromArgb((int)(a * 0.16f), 255, 255, 255)))
                            g.FillPath(tb, trackGp);
                        float fillW = Math.Max(barH, barW * (pct / 100f));
                        using (GraphicsPath fillGp = Theme.CreateRoundedRect(new RectangleF(barX, barY, fillW, barH), barH * 0.5f))
                        using (var fb = new SolidBrush(batCol))
                            g.FillPath(fb, fillGp);

                        string pctStr = (dev.IsCharging ? "⚡" : "") + pct.ToString(CultureInfo.InvariantCulture) + "%";
                        using (var pBr = new SolidBrush(batCol))
                        {
                            g.DrawString(pctStr, metaF, pBr,
                                new RectangleF(rowRect.Right - Theme.Sf(48f), rowRect.Top, Theme.Sf(40f), rowRect.Height),
                                new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });
                        }
                    }
                    else
                    {
                        using (var tBr = new SolidBrush(tagCol))
                        {
                            g.DrawString(tag, metaF, tBr,
                                new RectangleF(rowRect.Right - Theme.Sf(110f), rowRect.Top, Theme.Sf(100f), rowRect.Height),
                                new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });
                        }
                    }
                }
            }
        }

        private void PaintToolsPage(Graphics g, RectangleF r, int a)
        {
            // Top bar: Kippe fold progress line + Pause & Keep-Awake controls
            float ctrlH = Theme.Sf(34f);
            var topBar = new RectangleF(r.Left, r.Top, r.Width, ctrlH);
            using (GraphicsPath gp = Theme.CreateRoundedRect(topBar, Theme.Sf(8f)))
            using (var bg = new SolidBrush(Color.FromArgb((int)(a * 0.08f), 255, 255, 255)))
            {
                g.FillPath(bg, gp);
            }

            float btnW = Theme.Sf(82f);
            float btnH = Theme.Sf(24f);
            float btnY = topBar.Top + (topBar.Height - btnH) * 0.5f;
            _awakeBtnRect = new RectangleF(topBar.Right - Theme.Sf(6f) - btnW, btnY, btnW, btnH);
            _pauseBtnRect = new RectangleF(_awakeBtnRect.Left - Theme.Sf(6f) - Theme.Sf(68f), btnY, Theme.Sf(68f), btnH);

            bool isPaused = _frame != null && _frame.Paused;
            string awakeText = (_frame != null && !string.IsNullOrEmpty(_frame.AwakeLabel)) ? ("唤醒 " + _frame.AwakeLabel) : "保持唤醒";

            var foldArea = new RectangleF(topBar.Left + Theme.Sf(10f), topBar.Top + Theme.Sf(4f),
                Math.Max(40f, _pauseBtnRect.Left - topBar.Left - Theme.Sf(18f)), topBar.Height - Theme.Sf(8f));
            _foldLine.Draw(g, foldArea, Color.FromArgb(a, 59, 130, 246), Color.FromArgb(a, 245, 158, 11));

            DrawMiniHeaderChip(g, _pauseBtnRect, isPaused ? "继续监控" : "暂停监控", isPaused, _hoveredAction == 3, a);
            DrawMiniHeaderChip(g, _awakeBtnRect, awakeText, _frame != null && !string.IsNullOrEmpty(_frame.AwakeLabel), _hoveredAction == 4, a);

            // Bottom list: In-memory clipboard recent items (click to copy)
            float clipTop = topBar.Bottom + Theme.Sf(8f);
            float clipH = Math.Max(40f, r.Bottom - clipTop);
            List<ClipboardHistoryEntry> clips = _frame != null ? _frame.RecentClipboard : null;
            if (clips == null || clips.Count == 0)
            {
                using (var f = new Font(Theme.FontSmall.FontFamily, 8.5f, FontStyle.Regular))
                using (var br = new SolidBrush(Color.FromArgb((int)(a * 0.60f), 148, 163, 184)))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("纯内存剪贴板暂无记录（复制任意文本后点击此处一键复贴）", f, br, new RectangleF(r.Left, clipTop, r.Width, clipH), fmt);
                }
                return;
            }

            int show = Math.Min(4, clips.Count);
            float gap = Theme.Sf(4f);
            float rh = Math.Min(Theme.Sf(28f), (clipH - gap * (show - 1)) / show);

            using (var catF = new Font(Theme.FontMonoMicro.FontFamily, 7.2f, FontStyle.Bold))
            using (var txtF = new Font(Theme.FontSmall.FontFamily, 8.2f, FontStyle.Regular))
            {
                for (int i = 0; i < show; i++)
                {
                    ClipboardHistoryEntry entry = clips[i];
                    var rowR = new RectangleF(r.Left, clipTop + i * (rh + gap), r.Width, rh);
                    _clipRowRects.Add(rowR);
                    _clipRowTexts.Add(entry.Text ?? "");

                    bool hov = _hoveredClipIdx == i;
                    using (GraphicsPath rg = Theme.CreateRoundedRect(rowR, Theme.Sf(6f)))
                    using (var bg = new SolidBrush(Color.FromArgb(hov ? (int)(a * 0.16f) : (int)(a * 0.06f), 255, 255, 255)))
                        g.FillPath(bg, rg);

                    string cat = string.IsNullOrEmpty(entry.CategoryLabel) ? "文本" : entry.CategoryLabel;
                    var badgeR = new RectangleF(rowR.Left + Theme.Sf(7f), rowR.Top + (rowR.Height - Theme.Sf(16f)) * 0.5f, Theme.Sf(34f), Theme.Sf(16f));
                    using (GraphicsPath bgp = Theme.CreateRoundedRect(badgeR, Theme.Sf(4f)))
                    using (var bb = new SolidBrush(Color.FromArgb((int)(a * 0.20f), 96, 165, 250)))
                        g.FillPath(bb, bgp);
                    using (var cb = new SolidBrush(Color.FromArgb(a, 147, 197, 253)))
                        g.DrawString(cat, catF, cb, badgeR, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });

                    string preview = (entry.Preview ?? "").Replace('\r', ' ').Replace('\n', ' ');
                    using (var tb = new SolidBrush(Color.FromArgb(a, 226, 232, 240)))
                    {
                        g.DrawString(preview, txtF, tb,
                            new RectangleF(badgeR.Right + Theme.Sf(8f), rowR.Top, Math.Max(40f, rowR.Right - badgeR.Right - Theme.Sf(16f)), rowR.Height),
                            new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
                    }
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _pointerInside = true;
            _hoverEnterUtc = DateTime.UtcNow;
            _hoverLeaveUtc = DateTime.MinValue;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _pointerInside = false;
            _hoverLeaveUtc = DateTime.UtcNow;
            _hoveredTab = -1;
            _hoveredAction = -1;
            _hoveredClipIdx = -1;
            _hoveredDevIdx = -1;
            _scrubIndex = -1;
            RenderAndPresent();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                ShowContextMenu(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }

            if (_expandValue > 0.6f)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (_tabRects[i].Contains(e.Location))
                    {
                        _activePage = i;
                        RenderAndPresent();
                        return;
                    }
                }
                if (_pinRect.Contains(e.Location))
                {
                    _pinnedOpen = !_pinnedOpen;
                    _expandTarget = _pinnedOpen ? 1f : 0f;
                    RenderAndPresent();
                    return;
                }
                if (_configRect.Contains(e.Location))
                {
                    if (OpenConfigRequested != null) OpenConfigRequested(this, EventArgs.Empty);
                    return;
                }
                if (_openMainRect.Contains(e.Location))
                {
                    if (RestoreMainRequested != null) RestoreMainRequested(this, EventArgs.Empty);
                    return;
                }
                if (_pauseBtnRect.Contains(e.Location))
                {
                    if (TogglePauseRequested != null) TogglePauseRequested(this, EventArgs.Empty);
                    return;
                }
                if (_awakeBtnRect.Contains(e.Location))
                {
                    if (CycleKeepAwakeRequested != null) CycleKeepAwakeRequested(this, EventArgs.Empty);
                    return;
                }
                for (int i = 0; i < _clipRowRects.Count; i++)
                {
                    if (_clipRowRects[i].Contains(e.Location))
                    {
                        if (CopyClipboardRequested != null) CopyClipboardRequested(this, _clipRowTexts[i]);
                        _toastText = "已复制到剪贴板";
                        _toastUntilUtc = DateTime.UtcNow.AddSeconds(1.8);
                        RenderAndPresent();
                        return;
                    }
                }
                for (int i = 0; i < _devRowRects.Count; i++)
                {
                    if (_devRowRects[i].Contains(e.Location) && !string.IsNullOrEmpty(_devRowKeys[i]))
                    {
                        if (InspectDeviceRequested != null) InspectDeviceRequested(this, _devRowKeys[i]);
                        return;
                    }
                }
            }

            if (_config == null || !_config.WidgetLockPosition)
            {
                _dragging = true;
                _dragMoved = false;
                _dragStartScreen = Cursor.Position;
                _dragStartFreeX = _snap.FreeOffsetX;
                _dragStartFreeY = _snap.FreeOffsetY;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Point cur = Cursor.Position;
                float dx = cur.X - _dragStartScreen.X;
                float dy = cur.Y - _dragStartScreen.Y;
                if (Math.Abs(dx) > 4f || Math.Abs(dy) > 4f) _dragMoved = true;

                float detach = (_config != null ? _config.NotchDetachThreshold : 36) * Theme.DpiScale;
                float snap = (_config != null ? _config.NotchSnapThreshold : 24) * Theme.DpiScale;
                if (_snap.IsDocked)
                {
                    _snap.UpdateDrag(dx, dy, detach, snap);
                }
                else
                {
                    _snap.UpdateDrag(_dragStartFreeX + dx, _dragStartFreeY + dy, detach, snap);
                }
                RepositionAndPresent();
                return;
            }

            if (_expandValue > 0.6f)
            {
                int prevTab = _hoveredTab;
                int prevAct = _hoveredAction;
                int prevClip = _hoveredClipIdx;
                int prevDev = _hoveredDevIdx;
                int prevScrub = _scrubIndex;

                _hoveredTab = -1;
                for (int i = 0; i < 3; i++) if (_tabRects[i].Contains(e.Location)) _hoveredTab = i;

                _hoveredAction = -1;
                if (_pinRect.Contains(e.Location)) _hoveredAction = 0;
                else if (_configRect.Contains(e.Location)) _hoveredAction = 1;
                else if (_openMainRect.Contains(e.Location)) _hoveredAction = 2;
                else if (_pauseBtnRect.Contains(e.Location)) _hoveredAction = 3;
                else if (_awakeBtnRect.Contains(e.Location)) _hoveredAction = 4;

                _hoveredClipIdx = -1;
                for (int i = 0; i < _clipRowRects.Count; i++) if (_clipRowRects[i].Contains(e.Location)) _hoveredClipIdx = i;

                _hoveredDevIdx = -1;
                for (int i = 0; i < _devRowRects.Count; i++) if (_devRowRects[i].Contains(e.Location)) _hoveredDevIdx = i;

                _scrubIndex = -1;
                if (_activePage == 0 && !_dotChartRect.IsEmpty && _dotChartRect.Contains(e.Location) && _frame != null && _frame.CpuHistory != null && _frame.CpuHistory.Count > 1)
                {
                    float frac = Math.Max(0f, Math.Min(1f, (e.X - _dotChartRect.Left) / Math.Max(1f, _dotChartRect.Width)));
                    _scrubIndex = (int)Math.Round(frac * (_frame.CpuHistory.Count - 1));
                }

                if (prevTab != _hoveredTab || prevAct != _hoveredAction || prevClip != _hoveredClipIdx || prevDev != _hoveredDevIdx || prevScrub != _scrubIndex)
                {
                    RenderAndPresent();
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                _snap.ReleaseDrag();
                if (!_dragMoved)
                {
                    // Single click toggles expanded hub cleanly
                    _expandTarget = _expandTarget > 0.5f ? 0f : 1f;
                    if (_expandTarget < 0.5f) _pinnedOpen = false;
                }
                RepositionAndPresent();
            }
            base.OnMouseUp(e);
        }

        private void ShowContextMenu(Point screenPt)
        {
            if (_menu == null)
            {
                _menu = new KoraContextMenuStrip();
                var openItem = new ToolStripMenuItem("显示 Kora 主窗口");
                openItem.Click += delegate { if (RestoreMainRequested != null) RestoreMainRequested(this, EventArgs.Empty); };

                var styleMenu = new ToolStripMenuItem("折叠外观样式");
                var notchItem = new ToolStripMenuItem("顶边刘海 (Notch)");
                notchItem.Click += delegate { if (NotchStyleChanged != null) NotchStyleChanged(TopNotchStyle.Notch); };
                var capItem = new ToolStripMenuItem("悬浮胶囊 (Capsule)");
                capItem.Click += delegate { if (NotchStyleChanged != null) NotchStyleChanged(TopNotchStyle.Capsule); };
                var indItem = new ToolStripMenuItem("极细指示条 (Indicator)");
                indItem.Click += delegate { if (NotchStyleChanged != null) NotchStyleChanged(TopNotchStyle.Indicator); };
                styleMenu.DropDownItems.AddRange(new ToolStripItem[] { notchItem, capItem, indItem });

                var dockItem = new ToolStripMenuItem("吸回顶边居中");
                dockItem.Click += delegate { _snap.ForceDock(); RepositionAndPresent(); };

                var cfgItem = new ToolStripMenuItem("配置显示指标与外观...");
                cfgItem.Click += delegate { if (OpenConfigRequested != null) OpenConfigRequested(this, EventArgs.Empty); };

                var hideItem = new ToolStripMenuItem("隐藏顶边液态刘海");
                hideItem.Click += delegate { if (CloseNotchRequested != null) CloseNotchRequested(this, EventArgs.Empty); };

                var exitItem = new ToolStripMenuItem("退出 Kora");
                exitItem.Click += delegate { if (ExitAppRequested != null) ExitAppRequested(this, EventArgs.Empty); };

                _menu.Items.AddRange(new ToolStripItem[]
                {
                    openItem, styleMenu, dockItem, new ToolStripSeparator(), cfgItem, hideItem, new ToolStripSeparator(), exitItem
                });
            }
            _menu.Show(screenPt);
        }

        private void UploadPremultipliedLayered(Bitmap bmp)
        {
            if (bmp == null || !IsHandleCreated || IsDisposed) return;
            EnsureDib(bmp.Width, bmp.Height);

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int bytes = bd.Stride * bd.Height;
                RtlMoveMemory(_bits, bd.Scan0, (UIntPtr)bytes);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                var src = new POINT { x = 0, y = 0 };
                var dst = new POINT { x = Left, y = Top };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1
                };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void EnsureDib(int w, int h)
        {
            if (_dib != IntPtr.Zero && _dibSize.Width == w && _dibSize.Height == h) return;
            ReleaseDib();
            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(screenDc);
                var bmi = new BITMAPINFO();
                bmi.bmiHeader.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = w;
                bmi.bmiHeader.biHeight = -h;
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0;
                _dib = CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
                _oldObj = SelectObject(_memDc, _dib);
                _dibSize = new Size(w, h);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseDib()
        {
            if (_memDc != IntPtr.Zero)
            {
                if (_oldObj != IntPtr.Zero) { SelectObject(_memDc, _oldObj); _oldObj = IntPtr.Zero; }
                if (_dib != IntPtr.Zero) { DeleteObject(_dib); _dib = IntPtr.Zero; }
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            _bits = IntPtr.Zero;
            _dibSize = Size.Empty;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
                _watchdog.Stop();
                _watchdog.Dispose();
                if (_surface != null) { _surface.Dispose(); _surface = null; }
                if (_menu != null) { _menu.Dispose(); _menu = null; }
            }
            ReleaseDib();
            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x; public int y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx; public int cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp; public byte BlendFlags; public byte SourceConstantAlpha; public byte AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize; public int biWidth; public int biHeight; public short biPlanes; public short biBitCount;
            public int biCompression; public int biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public int biClrUsed; public int biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public int bmiColors; }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, [In] ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("kernel32.dll")] private static extern void RtlMoveMemory(IntPtr dest, IntPtr src, UIntPtr count);
    }
}
