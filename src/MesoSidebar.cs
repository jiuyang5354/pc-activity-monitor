using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class MesoSidebar : Control, IAnimatable
    {
        private sealed class NavItem
        {
            public string Label;
            public IconKind Icon;
            public string CountText;
            public string ShortcutText;
        }

        private readonly List<NavItem> _navItems = new List<NavItem>();
        private readonly List<UsbPort> _devices = new List<UsbPort>();
        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly ToolTip _tip = new ToolTip();
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaHost;

        private const float PulseDuration = 0.55f;
        private const float HoverFadeDuration = 0.13f;
        private const float ActiveFadeDuration = 0.14f;

        private readonly SpringValue _navHoverY;
        private readonly SpringValue _navHoverH;
        private readonly TweenValue _navHoverAlpha;
        private readonly SpringValue _activeNavY;
        private readonly TweenValue _activeNavAlpha;
        private readonly SpringValue _navPressSpring;

        private readonly SpringValue _devHoverY;
        private readonly TweenValue _devHoverAlpha;
        private readonly SpringValue _activeDevY;
        private readonly TweenValue _activeDevAlpha;
        private readonly SpringValue _devPressSpring;
        private readonly GridBeamField _railBeam = new GridBeamField();
        private readonly PulseWaveList _pulses = new PulseWaveList();

        private int _selectedPage;
        private string _selectedDeviceKey;
        private string _cpuText = "—";
        private double? _cpuValue;
        private StatusPillControl.StatusTone _statusTone = StatusPillControl.StatusTone.Paused;
        private string _statusLabel = "等待采集";
        private bool _pulseActive;
        private float _pingPhase;
        private float _lastPaintedPhase = -1f;
        private float _railBeamAccum;

        private int _hoveredNav = -1;
        private bool _hoveredPc;
        private int _hoveredDev = -1;
        private bool _devTipShown;
        private int _pressedNav = -1;
        private bool _pressedPc;
        private int _pressedDev = -1;
        private int _lastPressedNav = -1;
        private bool _lastPressedPc;
        private int _lastPressedDev = -1;
        private bool _snapNextSelection;
        private int _focusedIndex = -1;
        private bool _initialized;
        private bool _compactMode;
        private bool _hoveredToggle;
        private bool _pressedToggle;
        private bool _hoveredUpdateBadge;
        private bool _pressedUpdateBadge;
        private string _availableUpdateVersion;
        private string _lastTipText;

        public event EventHandler<int> PageSelected;
        public event EventHandler<string> DeviceSelected;
        public event EventHandler PcSelected;
        public event EventHandler ToggleCompactRequested;
        public event EventHandler UpdateBadgeClicked;

        public void SetAvailableUpdateVersion(string version)
        {
            string next = string.IsNullOrEmpty(version) ? null : version.Trim();
            if (_availableUpdateVersion == next) return;
            _availableUpdateVersion = next;
            Invalidate(new Rectangle(0, 0, Width, BrandHeight()));
        }

        public MesoSidebar()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "侧边导航栏";

            // Initialize navigation before sizing and resize hooks.
            _navItems.Add(new NavItem { Label = "首页", Icon = IconKind.Home, CountText = "", ShortcutText = "^1" });
            _navItems.Add(new NavItem { Label = "硬件与电源", Icon = IconKind.Battery, CountText = "AC", ShortcutText = "^2" });
            _navItems.Add(new NavItem { Label = "USB 拓扑", Icon = IconKind.Usb, CountText = "0", ShortcutText = "^3" });
            _navItems.Add(new NavItem { Label = "后台进程", Icon = IconKind.Process, CountText = "0", ShortcutText = "^4" });
            _navItems.Add(new NavItem { Label = "剪贴板", Icon = IconKind.Clipboard, CountText = "", ShortcutText = "^5" });
            _navItems.Add(new NavItem { Label = "活动记录", Icon = IconKind.Timeline, CountText = "0", ShortcutText = "^6" });
            _navItems.Add(new NavItem { Label = "时间分布", Icon = IconKind.Clock, CountText = "", ShortcutText = "^7" });

            _navHoverY = SpringValue.SidebarGlide(NavStartY());
            _navHoverH = SpringValue.SidebarGlide(NavRowH());
            _navHoverAlpha = new TweenValue(0f, HoverFadeDuration, CubicBezier.EaseOutStrong);
            _activeNavY = SpringValue.SidebarGlide(NavStartY());
            _activeNavAlpha = new TweenValue(1f, ActiveFadeDuration, CubicBezier.EaseOutStrong);
            _navPressSpring = SpringValue.ButtonTactile(0f);

            _devHoverY = SpringValue.SidebarGlide(0f);
            _devHoverAlpha = new TweenValue(0f, HoverFadeDuration, CubicBezier.EaseOutStrong);
            _activeDevY = SpringValue.SidebarGlide(0f);
            _activeDevAlpha = new TweenValue(0f, ActiveFadeDuration, CubicBezier.EaseOutStrong);
            _devPressSpring = SpringValue.ButtonTactile(0f);

            _uiaHost = new UiaHostRoot(this, "侧边导航栏", ControlType.Group.Id, BuildUiaNodes);
            _initialized = true;

            BackColor = Theme.Chrome;
            Width = Theme.S(244);

            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.Chrome;
                UpdateDeviceScrollMetrics();
                SnapGeometryToCurrentState();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public int SelectedPage
        {
            get { return _selectedPage; }
            set
            {
                int clamped = value < 0 ? 0 : (value >= _navItems.Count ? _navItems.Count - 1 : value);
                if (_selectedPage == clamped) return;
                _selectedPage = clamped;
                bool instant = ShouldSnapSelection();
                UpdateActiveTargets(instant);
                Invalidate(NavAndPcRegion());
            }
        }

        public int ActivePage
        {
            get { return SelectedPage; }
            set { SelectedPage = value; }
        }

        public bool CompactMode
        {
            get { return _compactMode; }
            set
            {
                if (_compactMode == value) return;
                _compactMode = value;
                _hoveredToggle = false;
                _pressedToggle = false;
                UpdateTip(null);
                UpdateDeviceScrollMetrics();
                SnapGeometryToCurrentState();
                Invalidate();
            }
        }

        private void UpdateTip(string text)
        {
            string safe = text ?? "";
            if (_lastTipText == safe) return;
            _lastTipText = safe;
            if (!IsDisposed) _tip.SetToolTip(this, safe);
        }

        public string SelectedDeviceKey
        {
            get { return _selectedDeviceKey; }
            set
            {
                if (_selectedDeviceKey == value) return;
                _selectedDeviceKey = value;
                bool instant = ShouldSnapSelection();
                UpdateActiveTargets(instant);
                Invalidate(NavAndPcRegion());
                Invalidate(DeviceListViewport());
            }
        }

        public void UpdateData(
            int connectedUsb,
            int totalUsb,
            int processCount,
            int eventCount,
            double? cpuPercent,
            List<UsbPort> connectedPorts,
            bool paused,
            DateTime? lastUpdated,
            int? batteryPercent = null,
            int clipboardCount = 0)
        {
            string powerBadge = batteryPercent.HasValue
                ? (batteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%")
                : "AC";
            string usbBadge = totalUsb > 0
                ? (connectedUsb.ToString(CultureInfo.InvariantCulture) + "/" + totalUsb.ToString(CultureInfo.InvariantCulture))
                : connectedUsb.ToString(CultureInfo.InvariantCulture);
            string procBadge = Math.Max(0, processCount).ToString(CultureInfo.InvariantCulture);
            string clipBadge = clipboardCount > 0 ? clipboardCount.ToString(CultureInfo.InvariantCulture) : "";
            string eventBadge = Math.Max(0, eventCount).ToString(CultureInfo.InvariantCulture);

            SetCounts(powerBadge, usbBadge, procBadge, clipBadge, eventBadge);
            SetSystemCpu(cpuPercent);
            SetDevices(connectedPorts);

            string timePart = lastUpdated.HasValue
                ? (" | " + lastUpdated.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture))
                : "";
            if (paused)
            {
                SetStatus(StatusPillControl.StatusTone.Paused, "已暂停" + timePart);
            }
            else if (!lastUpdated.HasValue)
            {
                SetStatus(StatusPillControl.StatusTone.Paused, "等待采集");
            }
            else
            {
                SetStatus(StatusPillControl.StatusTone.Live, "实时监控" + timePart);
            }
        }

        public void SetCounts(string usbCount, string procCount, string histCount)
        {
            bool dirty = false;
            string u = usbCount ?? "0";
            string p = procCount ?? "0";
            string h = histCount ?? "0";
            if (_navItems.Count > 2 && _navItems[2].CountText != u) { _navItems[2].CountText = u; dirty = true; }
            if (_navItems.Count > 3 && _navItems[3].CountText != p) { _navItems[3].CountText = p; dirty = true; }
            if (_navItems.Count > 5 && _navItems[5].CountText != h) { _navItems[5].CountText = h; dirty = true; }
            if (dirty) Invalidate(new Rectangle(0, NavStartY(), Width, NavBlockHeight()));
        }

        public void SetCounts(string powerText, string usbCount, string procCount, string clipboardText, string histCount)
        {
            bool dirty = false;
            string pw = powerText ?? "AC";
            string u = usbCount ?? "0";
            string p = procCount ?? "0";
            string c = clipboardText ?? "";
            string h = histCount ?? "0";
            if (_navItems.Count > 1 && _navItems[1].CountText != pw) { _navItems[1].CountText = pw; dirty = true; }
            if (_navItems.Count > 2 && _navItems[2].CountText != u) { _navItems[2].CountText = u; dirty = true; }
            if (_navItems.Count > 3 && _navItems[3].CountText != p) { _navItems[3].CountText = p; dirty = true; }
            if (_navItems.Count > 4 && _navItems[4].CountText != c) { _navItems[4].CountText = c; dirty = true; }
            if (_navItems.Count > 5 && _navItems[5].CountText != h) { _navItems[5].CountText = h; dirty = true; }
            if (dirty) Invalidate(new Rectangle(0, NavStartY(), Width, NavBlockHeight()));
        }

        public void SetSystemCpu(double? cpu)
        {
            _cpuValue = cpu;
            string next = cpu.HasValue ? cpu.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
            if (_cpuText != next)
            {
                _cpuText = next;
                Invalidate(PcRowRect());
            }
        }

        public void SetDevices(List<UsbPort> connectedPorts)
        {
            int nextCount = connectedPorts == null ? 0 : connectedPorts.Count;
            bool unchanged = nextCount == _devices.Count;
            if (unchanged)
            {
                for (int i = 0; i < nextCount; i++)
                {
                    UsbPort a = _devices[i];
                    UsbPort b = connectedPorts[i];
                    if (a == null || b == null ||
                        a.Key != b.Key ||
                        a.Device != b.Device ||
                        a.ProductName != b.ProductName ||
                        a.DeviceClass != b.DeviceClass ||
                        a.Speed != b.Speed ||
                        a.HasWarning != b.HasWarning ||
                        a.DiagnosticHint != b.DiagnosticHint ||
                        a.IsBluetooth != b.IsBluetooth ||
                        a.BatteryPercent != b.BatteryPercent ||
                        a.IsCharging != b.IsCharging)
                    {
                        unchanged = false;
                        break;
                    }
                }
            }

            _devices.Clear();
            if (connectedPorts != null) _devices.AddRange(connectedPorts);
            int total = TotalInteractiveCount();
            if (_focusedIndex >= total) _focusedIndex = total - 1;
            if (!unchanged)
            {
                UpdateDeviceScrollMetrics();
                if (_hoveredDev >= _devices.Count)
                {
                    _hoveredDev = -1;
                    if (_devices.Count == 0) _devHoverAlpha.Snap(0f);
                    else AnimateTweenTo(_devHoverAlpha, 0f, HoverFadeDuration);
                }
                if (_pressedDev >= _devices.Count)
                {
                    _pressedDev = -1;
                    _devPressSpring.Target = 0f;
                }
                if (_lastPressedDev >= _devices.Count)
                {
                    _lastPressedDev = -1;
                    _devPressSpring.Snap(0f);
                }
                UpdateActiveTargets(!IsHandleCreated || !Visible);
                Invalidate();
            }
        }

        public void PulseDataTick()
        {
            if (_statusTone != StatusPillControl.StatusTone.Live || !Visible || IsDisposed) return;
            _pulseActive = true;
            _pingPhase = 0f;
            _lastPaintedPhase = -1f;
            AnimationScheduler.Wake();
            Invalidate(StatusDotRect());
        }

        public void SetStatus(StatusPillControl.StatusTone tone, string label)
        {
            string safeLabel = label ?? "";
            bool changed = _statusTone != tone || _statusLabel != safeLabel;
            _statusTone = tone;
            _statusLabel = safeLabel;

            if (_statusTone == StatusPillControl.StatusTone.Live)
            {
                if (changed)
                {
                    _pulseActive = true;
                    _pingPhase = 0f;
                    _lastPaintedPhase = -1f;
                    AnimationScheduler.Wake();
                }
            }
            else
            {
                _pulseActive = false;
                _pingPhase = 0f;
                _lastPaintedPhase = -1f;
            }

            if (changed) Invalidate(StatusBarRect());
        }

        public bool Advance(float dt)
        {
            if (!_initialized || !AnimationScheduler.CanAnimate(this))
            {
                if (_initialized) SnapAllToTargets();
                _pulseActive = false;
                return false;
            }

            bool navDirty = false;
            bool devDirty = _scroll.StepWheel(dt);
            if (devDirty && _hoveredDev >= 0)
            {
                Point pointer = PointToClient(Cursor.Position);
                int next = HitDeviceIndex(pointer);
                if (_hoveredDev != next) { _hoveredDev = next; UpdateDeviceHoverTarget(); }
            }
            bool d;

            StepPixelSpring(_navHoverY, dt, out d);
            if (d) navDirty = true;
            StepPixelSpring(_navHoverH, dt, out d);
            if (d) navDirty = true;
            StepTween(_navHoverAlpha, dt, out d);
            if (d) navDirty = true;

            StepPixelSpring(_activeNavY, dt, out d);
            if (d) navDirty = true;
            StepTween(_activeNavAlpha, dt, out d);
            if (d) navDirty = true;

            StepUnitSpring(_navPressSpring, dt, out d);
            if (d) navDirty = true;
            if (_navPressSpring.IsSettled && _navPressSpring.Value <= 0.001f && _pressedNav < 0 && !_pressedPc)
            {
                _lastPressedNav = -1;
                _lastPressedPc = false;
            }

            StepPixelSpring(_devHoverY, dt, out d);
            if (d) devDirty = true;
            StepTween(_devHoverAlpha, dt, out d);
            if (d) devDirty = true;

            StepPixelSpring(_activeDevY, dt, out d);
            if (d) devDirty = true;
            StepTween(_activeDevAlpha, dt, out d);
            if (d) devDirty = true;

            StepUnitSpring(_devPressSpring, dt, out d);
            if (d) devDirty = true;
            if (_devPressSpring.IsSettled && _devPressSpring.Value <= 0.001f && _pressedDev < 0)
            {
                _lastPressedDev = -1;
            }

            if (_pulseActive && _statusTone == StatusPillControl.StatusTone.Live)
            {
                _pingPhase += dt / PulseDuration;
                if (_pingPhase >= 1f)
                {
                    _pingPhase = 0f;
                    _lastPaintedPhase = -1f;
                    _pulseActive = false;
                    Invalidate(StatusDotRect());
                }
                else
                {
                    if (Math.Abs(_pingPhase - _lastPaintedPhase) >= 0.06f)
                    {
                        _lastPaintedPhase = _pingPhase;
                        Invalidate(StatusDotRect());
                    }
                }
            }
            else
            {
                _pulseActive = false;
            }

            bool railActive = _railBeam.Step(dt);
            bool pulseWave = _pulses.Step(dt);
            if (pulseWave)
            {
                _railBeamAccum = 0f;
                Invalidate();
            }
            else if (railActive)
            {
                _railBeamAccum += dt;
                if (_railBeamAccum >= 0.033f)
                {
                    _railBeamAccum = 0f;
                    Invalidate(new Rectangle(Math.Max(0, Width - Theme.S(7)), 0, Theme.S(7), Height));
                }
            }

            if (navDirty) Invalidate(NavAndPcRegion());
            if (devDirty) Invalidate(DeviceListViewport());

            return navDirty || devDirty || _pulseActive || pulseWave || railActive;
        }

        private static bool StepPixelSpring(SpringValue spring, float dt, out bool dirty)
        {
            if (spring.IsSettled)
            {
                dirty = false;
                return false;
            }
            bool moving = spring.Step(dt);
            if (moving && Math.Abs(spring.Target - spring.Value) <= 0.08f && Math.Abs(spring.Velocity) <= 0.5f)
            {
                spring.Snap(spring.Target);
                moving = false;
            }
            dirty = true;
            return moving;
        }

        private static bool StepUnitSpring(SpringValue spring, float dt, out bool dirty)
        {
            if (spring.IsSettled)
            {
                dirty = false;
                return false;
            }
            bool moving = spring.Step(dt);
            if (moving && Math.Abs(spring.Target - spring.Value) <= 0.004f && Math.Abs(spring.Velocity) <= 0.02f)
            {
                spring.Snap(spring.Target);
                moving = false;
            }
            dirty = true;
            return moving;
        }

        private static bool StepTween(TweenValue tween, float dt, out bool dirty)
        {
            if (!tween.IsActive)
            {
                dirty = false;
                return false;
            }
            bool moving = tween.Step(dt);
            dirty = true;
            return moving;
        }

        private static void AnimateTweenTo(TweenValue tween, float target, float durationSeconds)
        {
            if (Math.Abs(tween.Target - target) <= 0.0001f && (tween.IsActive || Math.Abs(tween.Value - target) <= 0.0001f))
                return;
            tween.AnimateTo(target, durationSeconds, CubicBezier.EaseOutStrong);
        }

        private static float Clamp01(float value)
        {
            return value < 0f ? 0f : (value > 1f ? 1f : value);
        }

        private bool ShouldSnapSelection()
        {
            if (!IsHandleCreated || !Visible) return true;
            if (_snapNextSelection) return true;
            if ((ModifierKeys & Keys.Control) != 0 && _pressedNav < 0 && _pressedDev < 0 && !_pressedPc) return true;
            return false;
        }

        private bool HasActiveMotion()
        {
            if (!_initialized) return false;
            return !_navHoverY.IsSettled || !_navHoverH.IsSettled || _navHoverAlpha.IsActive
                || !_activeNavY.IsSettled || _activeNavAlpha.IsActive || !_navPressSpring.IsSettled
                || !_devHoverY.IsSettled || _devHoverAlpha.IsActive
                || !_activeDevY.IsSettled || _activeDevAlpha.IsActive || !_devPressSpring.IsSettled
                || (_pulseActive && _statusTone == StatusPillControl.StatusTone.Live);
        }

        private int FindSelectedDeviceIndex()
        {
            if (string.IsNullOrEmpty(_selectedDeviceKey)) return -1;
            for (int i = 0; i < _devices.Count; i++)
            {
                if (_devices[i].Key == _selectedDeviceKey) return i;
            }
            return -1;
        }

        private void UpdateActiveTargets(bool instant)
        {
            if (!_initialized) return;
            bool navSelected = string.IsNullOrEmpty(_selectedDeviceKey);
            int devIdx = navSelected ? -1 : FindSelectedDeviceIndex();

            if (navSelected)
            {
                float navTargetY = NavRowRect(_selectedPage).Y;
                if (instant || _activeNavAlpha.Value < 0.05f)
                    _activeNavY.Snap(navTargetY);
                else
                    _activeNavY.Target = navTargetY;

                if (instant)
                    _activeNavAlpha.Snap(1f);
                else
                    AnimateTweenTo(_activeNavAlpha, 1f, ActiveFadeDuration);
            }
            else
            {
                if (instant)
                {
                    _activeNavY.Snap(NavRowRect(_selectedPage).Y);
                    _activeNavAlpha.Snap(0f);
                }
                else
                {
                    AnimateTweenTo(_activeNavAlpha, 0f, ActiveFadeDuration);
                }
            }

            if (devIdx >= 0)
            {
                float devTargetY = devIdx * DeviceRowH();
                if (instant || _activeDevAlpha.Value < 0.05f)
                    _activeDevY.Snap(devTargetY);
                else
                    _activeDevY.Target = devTargetY;

                if (instant)
                    _activeDevAlpha.Snap(1f);
                else
                    AnimateTweenTo(_activeDevAlpha, 1f, ActiveFadeDuration);
            }
            else
            {
                if (instant || _devices.Count == 0)
                    _activeDevAlpha.Snap(0f);
                else
                    AnimateTweenTo(_activeDevAlpha, 0f, ActiveFadeDuration);
            }

            if (!instant && HasActiveMotion())
            {
                AnimationScheduler.Wake();
            }
        }

        private void UpdateNavHoverTarget()
        {
            if (!_initialized) return;
            if (_hoveredNav >= 0 && _hoveredNav < _navItems.Count)
            {
                Rectangle targetRect = NavRowRect(_hoveredNav);
                if (_navHoverAlpha.Value < 0.05f)
                {
                    _navHoverY.Snap(targetRect.Y);
                    _navHoverH.Snap(targetRect.Height);
                }
                else
                {
                    _navHoverY.Target = targetRect.Y;
                    _navHoverH.Target = targetRect.Height;
                }
                AnimateTweenTo(_navHoverAlpha, 1f, HoverFadeDuration);
            }
            else if (_hoveredPc)
            {
                Rectangle targetRect = PcRowRect();
                if (_navHoverAlpha.Value < 0.05f)
                {
                    _navHoverY.Snap(targetRect.Y);
                    _navHoverH.Snap(targetRect.Height);
                }
                else
                {
                    _navHoverY.Target = targetRect.Y;
                    _navHoverH.Target = targetRect.Height;
                }
                AnimateTweenTo(_navHoverAlpha, 1f, HoverFadeDuration);
            }
            else
            {
                AnimateTweenTo(_navHoverAlpha, 0f, HoverFadeDuration);
            }
        }

        private void UpdateDeviceHoverTarget()
        {
            if (!_initialized) return;
            if (_hoveredDev >= 0 && _hoveredDev < _devices.Count)
            {
                float targetContentY = _hoveredDev * DeviceRowH();
                if (_devHoverAlpha.Value < 0.05f)
                    _devHoverY.Snap(targetContentY);
                else
                    _devHoverY.Target = targetContentY;
                AnimateTweenTo(_devHoverAlpha, 1f, HoverFadeDuration);
            }
            else
            {
                if (_devices.Count == 0)
                    _devHoverAlpha.Snap(0f);
                else
                    AnimateTweenTo(_devHoverAlpha, 0f, HoverFadeDuration);
            }
        }

        private void SnapAllToTargets()
        {
            if (!_initialized) return;
            _navHoverY.Snap(_navHoverY.Target);
            _navHoverH.Snap(_navHoverH.Target);
            _navHoverAlpha.Snap(_navHoverAlpha.Target);
            _activeNavY.Snap(_activeNavY.Target);
            _activeNavAlpha.Snap(_activeNavAlpha.Target);
            _navPressSpring.Snap(_navPressSpring.Target);
            _devHoverY.Snap(_devHoverY.Target);
            _devHoverAlpha.Snap(_devHoverAlpha.Target);
            _activeDevY.Snap(_activeDevY.Target);
            _activeDevAlpha.Snap(_activeDevAlpha.Target);
            _devPressSpring.Snap(_devPressSpring.Target);
            if (_pressedNav < 0 && !_pressedPc) { _lastPressedNav = -1; _lastPressedPc = false; }
            if (_pressedDev < 0) { _lastPressedDev = -1; }
        }

        private void SnapGeometryToCurrentState()
        {
            if (!_initialized) return;
            _activeNavY.Snap(NavRowRect(_selectedPage).Y);
            bool navSelected = string.IsNullOrEmpty(_selectedDeviceKey);
            _activeNavAlpha.Snap(navSelected ? 1f : 0f);

            int devIdx = navSelected ? -1 : FindSelectedDeviceIndex();
            if (devIdx >= 0)
            {
                _activeDevY.Snap(devIdx * DeviceRowH());
                _activeDevAlpha.Snap(1f);
            }
            else
            {
                _activeDevY.Snap(0f);
                _activeDevAlpha.Snap(0f);
            }

            if (_hoveredNav >= 0 && _hoveredNav < _navItems.Count)
            {
                Rectangle nr = NavRowRect(_hoveredNav);
                _navHoverY.Snap(nr.Y);
                _navHoverH.Snap(nr.Height);
                _navHoverAlpha.Snap(1f);
            }
            else if (_hoveredPc)
            {
                Rectangle pr = PcRowRect();
                _navHoverY.Snap(pr.Y);
                _navHoverH.Snap(pr.Height);
                _navHoverAlpha.Snap(1f);
            }
            else
            {
                _navHoverY.Snap(NavStartY());
                _navHoverH.Snap(NavRowH());
                _navHoverAlpha.Snap(0f);
            }

            if (_hoveredDev >= 0 && _hoveredDev < _devices.Count)
            {
                _devHoverY.Snap(_hoveredDev * DeviceRowH());
                _devHoverAlpha.Snap(1f);
            }
            else
            {
                _devHoverY.Snap(0f);
                _devHoverAlpha.Snap(0f);
            }

            _navPressSpring.Snap((_pressedNav >= 0 || _pressedPc) ? 1f : 0f);
            _devPressSpring.Snap(_pressedDev >= 0 ? 1f : 0f);
        }

        private int BrandHeight() { return Theme.S(58); }
        private int NavStartY() { return BrandHeight() + Theme.S(10); }
        private int NavRowH() { return Theme.S(32); }
        private int NavGap() { return Theme.S(2); }
        private int NavBlockHeight() { return _navItems.Count * (NavRowH() + NavGap()); }
        private int DevicesHeaderY() { return NavStartY() + NavBlockHeight() + (_compactMode ? Theme.S(10) : Theme.S(14)); }
        private int FooterHeight() { return _compactMode ? Theme.S(64) : Theme.S(42); }

        private Rectangle VersionBadgeRect()
        {
            if (_compactMode) return Rectangle.Empty;
            int brandH = BrandHeight();
            string label = !string.IsNullOrEmpty(_availableUpdateVersion)
                ? ("↑ v" + _availableUpdateVersion)
                : ("v" + Program.AppVersion);
            int textW = TextRenderer.MeasureText(label, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int w = Math.Max(Theme.S(42), textW + Theme.S(12));
            int h = Theme.S(18);
            int rightPad = Theme.S(10);
            int x = Math.Max(Theme.S(102), Width - rightPad - w);
            int y = (brandH - Theme.S(33)) / 2;
            return new Rectangle(x, y, Math.Min(w, Math.Max(Theme.S(36), Width - x - rightPad)), h);
        }

        private Rectangle ToggleButtonRect()
        {
            int btnW = Theme.S(26);
            int btnH = Theme.S(26);
            Rectangle sb = StatusBarRect();
            if (_compactMode)
            {
                return new Rectangle((Width - btnW) / 2, sb.Y + Theme.S(6), btnW, btnH);
            }
            return new Rectangle(Math.Max(Theme.S(8), Width - Theme.S(10) - btnW), sb.Y + (sb.Height - btnH) / 2, btnW, btnH);
        }

        private Rectangle PcRowRect()
        {
            if (_compactMode)
            {
                int w = Math.Max(Theme.S(34), Width - Theme.S(16));
                return new Rectangle((Width - w) / 2, DevicesHeaderY() + Theme.S(4), w, Theme.S(30));
            }
            return new Rectangle(Theme.S(10), DevicesHeaderY() + Theme.S(22), Math.Max(0, Width - Theme.S(20)), Theme.S(30));
        }

        private int TreeGuideX() { return _compactMode ? Theme.S(8) : Theme.S(25); }
        private int DeviceRowLeft() { return _compactMode ? Theme.S(8) : (TreeGuideX() + Theme.S(8)); }
        private int DeviceRowWidth()
        {
            if (_compactMode)
            {
                return Math.Max(Theme.S(34), Width - Theme.S(16));
            }
            int rightReserve = (_scroll != null && _scroll.IsScrollable) ? Theme.S(14) : Theme.S(10);
            return Math.Max(Theme.S(40), Width - DeviceRowLeft() - rightReserve);
        }

        private Rectangle NavAndPcRegion()
        {
            int top = BrandHeight();
            int bottom = PcRowRect().Bottom + Theme.S(2);
            int maxBottom = Math.Max(top, Height - FooterHeight() - Theme.S(2));
            if (bottom > maxBottom) bottom = maxBottom;
            return new Rectangle(0, top, Math.Max(0, Width - 1), Math.Max(0, bottom - top));
        }

        private Rectangle DeviceListViewport()
        {
            int top = PcRowRect().Bottom + Theme.S(2);
            int bottom = Height - FooterHeight() - Theme.S(2);
            return new Rectangle(0, top, Math.Max(0, Width - 1), Math.Max(0, bottom - top));
        }

        private Rectangle StatusBarRect() { int fh = FooterHeight(); return new Rectangle(0, Height - fh, Width, fh); }
        private Rectangle StatusDotRect()
        {
            Rectangle sb = StatusBarRect();
            if (_compactMode) return new Rectangle(0, sb.Y + Theme.S(34), Width, Math.Max(Theme.S(16), sb.Height - Theme.S(34)));
            return new Rectangle(0, sb.Y, Theme.S(29), sb.Height);
        }
        private int DeviceRowH() { return Theme.S(30); }

        private int TotalInteractiveCount()
        {
            return _navItems.Count + 1 + _devices.Count;
        }

        private Rectangle NavRowRect(int index)
        {
            int step = NavRowH() + NavGap();
            if (_compactMode)
            {
                int w = Math.Max(Theme.S(34), Width - Theme.S(16));
                return new Rectangle((Width - w) / 2, NavStartY() + index * step, w, NavRowH());
            }
            return new Rectangle(Theme.S(10), NavStartY() + index * step, Math.Max(0, Width - Theme.S(20)), NavRowH());
        }

        private Rectangle DeviceRowRect(int deviceIndex)
        {
            Rectangle vp = DeviceListViewport();
            int y = vp.Y + deviceIndex * DeviceRowH() - (_scroll == null ? 0 : _scroll.ScrollOffset);
            return new Rectangle(DeviceRowLeft(), y, DeviceRowWidth(), DeviceRowH());
        }

        private void EnsureDeviceVisible(int deviceIndex)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count || _scroll == null) return;
            UpdateDeviceScrollMetrics();
            int rowH = DeviceRowH();
            _scroll.EnsureVisible(deviceIndex * rowH, (deviceIndex + 1) * rowH);
        }

        private int GetSelectedInteractiveIndex()
        {
            if (!string.IsNullOrEmpty(_selectedDeviceKey))
            {
                for (int i = 0; i < _devices.Count; i++)
                {
                    if (_devices[i].Key == _selectedDeviceKey)
                        return _navItems.Count + 1 + i;
                }
            }
            if (_selectedPage >= 0 && _selectedPage < _navItems.Count) return _selectedPage;
            return 0;
        }

        private bool IsInteractiveItemSelected(int index)
        {
            if (index >= 0 && index < _navItems.Count)
                return index == _selectedPage && string.IsNullOrEmpty(_selectedDeviceKey);
            if (index == _navItems.Count)
                return _selectedPage == 0 && string.IsNullOrEmpty(_selectedDeviceKey);
            int devIdx = index - _navItems.Count - 1;
            if (devIdx >= 0 && devIdx < _devices.Count)
                return _devices[devIdx].Key == _selectedDeviceKey;
            return false;
        }

        private void ActivateInteractiveIndex(int index)
        {
            if (IsDisposed || index < 0 || index >= TotalInteractiveCount()) return;
            _focusedIndex = index;
            if (index < _navItems.Count)
            {
                Invalidate();
                if (PageSelected != null) PageSelected(this, index);
                return;
            }
            if (index == _navItems.Count)
            {
                Invalidate();
                if (PcSelected != null) PcSelected(this, EventArgs.Empty);
                return;
            }
            int devIdx = index - _navItems.Count - 1;
            if (devIdx >= 0 && devIdx < _devices.Count)
            {
                EnsureDeviceVisible(devIdx);
                string key = _devices[devIdx].Key;
                Invalidate();
                if (DeviceSelected != null) DeviceSelected(this, key);
            }
        }

        private void ActivateDeviceByKey(string portKey)
        {
            if (IsDisposed || string.IsNullOrEmpty(portKey)) return;
            for (int i = 0; i < _devices.Count; i++)
            {
                if (_devices[i].Key == portKey)
                {
                    _focusedIndex = _navItems.Count + 1 + i;
                    EnsureDeviceVisible(i);
                    break;
                }
            }
            Invalidate();
            if (DeviceSelected != null) DeviceSelected(this, portKey);
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaHost != null && _uiaHost.TryHandleWmGetObject(ref m))
                return;
            base.WndProc(ref m);
        }

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>();
            if (IsDisposed || !Visible) return nodes;

            for (int i = 0; i < _navItems.Count; i++)
            {
                int tabIndex = i;
                NavItem item = _navItems[i];
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "nav:" + tabIndex,
                    Name = item.Label,
                    ControlTypeId = ControlType.TabItem.Id,
                    ClientBounds = NavRowRect(tabIndex),
                    IsSelected = tabIndex == _selectedPage && string.IsNullOrEmpty(_selectedDeviceKey),
                    IsOffscreen = false,
                    InvokeAction = delegate { ActivateInteractiveIndex(tabIndex); }
                });
            }

            nodes.Add(new UiaVirtualNode
            {
                StableId = "pc",
                Name = "本机 " + Environment.MachineName + " CPU " + _cpuText,
                ControlTypeId = ControlType.ListItem.Id,
                ClientBounds = PcRowRect(),
                IsSelected = _selectedPage == 0 && string.IsNullOrEmpty(_selectedDeviceKey),
                IsOffscreen = false,
                InvokeAction = delegate { ActivateInteractiveIndex(_navItems.Count); }
            });

            Rectangle vp = DeviceListViewport();
            for (int i = 0; i < _devices.Count; i++)
            {
                UsbPort port = _devices[i];
                Rectangle row = DeviceRowRect(i);
                Rectangle vis = Rectangle.Intersect(row, vp);
                if (vis.Width <= 0 || vis.Height <= 0) continue;

                string capturedKey = port.Key;
                string devName = string.IsNullOrEmpty(port.Device) ? "USB 设备" : port.Device;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "dev:" + (string.IsNullOrEmpty(capturedKey) ? i.ToString(CultureInfo.InvariantCulture) : capturedKey),
                    Name = devName + " " + DeviceClassifier.ShortSpeed(port),
                    ControlTypeId = ControlType.ListItem.Id,
                    ClientBounds = vis,
                    IsSelected = capturedKey == _selectedDeviceKey,
                    IsOffscreen = false,
                    InvokeAction = delegate { ActivateDeviceByKey(capturedKey); }
                });
            }

            Rectangle toggleRect = ToggleButtonRect();
            if (toggleRect.Width > 0 && toggleRect.Height > 0)
            {
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "sidebar:toggle",
                    Name = _compactMode ? "展开侧边栏" : "收起侧边栏",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = toggleRect,
                    IsSelected = false,
                    IsOffscreen = false,
                    InvokeAction = delegate
                    {
                        if (!IsDisposed && ToggleCompactRequested != null) ToggleCompactRequested(this, EventArgs.Empty);
                    }
                });
            }

            return nodes;
        }

        private void InvokeInteractiveIndexSafe(int index)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed) ActivateInteractiveIndex(index);
                });
                return;
            }
            ActivateInteractiveIndex(index);
        }

        private void FocusInteractiveIndexSafe(int index)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed) FocusInteractiveIndex(index);
                });
                return;
            }
            FocusInteractiveIndex(index);
        }

        private void FocusInteractiveIndex(int index)
        {
            if (index < 0 || index >= TotalInteractiveCount()) return;
            Focus();
            _focusedIndex = index;
            if (index > _navItems.Count)
                EnsureDeviceVisible(index - _navItems.Count - 1);
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, index);
        }

        private void UpdateDeviceScrollMetrics()
        {
            if (_scroll == null || _navItems == null || _devices == null) return;
            Rectangle vp = DeviceListViewport();
            _scroll.UpdateMetrics(_devices.Count * DeviceRowH() + Theme.S(8), vp.Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_initialized) return;
            UpdateDeviceScrollMetrics();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Rectangle vp = DeviceListViewport();
            if (_scroll != null && vp.Contains(e.Location) && _scroll.HandleMouseWheel(e.Delta, DeviceRowH() * 2))
            {
                Rectangle track = _scroll.GetTrackBounds(vp);
                int nextDev = (_scroll.IsScrollable && track.Contains(e.Location)) ? -1 : HitDeviceIndex(e.Location);
                if (nextDev != _hoveredDev)
                {
                    _hoveredDev = nextDev;
                    UpdateDeviceHoverTarget();
                    Cursor = (_hoveredNav >= 0 || _hoveredPc || _hoveredDev >= 0) ? Cursors.Hand : Cursors.Default;
                    if (HasActiveMotion()) AnimationScheduler.Wake();
                }
                Invalidate(vp);
            }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Up || code == Keys.Down || code == Keys.Home || code == Keys.End ||
                code == Keys.Enter || code == Keys.Space)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            if (_focusedIndex < 0 || _focusedIndex >= TotalInteractiveCount())
                _focusedIndex = GetSelectedInteractiveIndex();
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            if (_pressedNav >= 0 || _pressedPc || _pressedDev >= 0)
            {
                _pressedNav = -1;
                _pressedPc = false;
                _pressedDev = -1;
                _navPressSpring.Target = 0f;
                _devPressSpring.Target = 0f;
                if (HasActiveMotion()) AnimationScheduler.Wake();
            }
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int total = TotalInteractiveCount();
            if (total > 0)
            {
                if (_focusedIndex < 0 || _focusedIndex >= total)
                    _focusedIndex = GetSelectedInteractiveIndex();

                if (e.KeyCode == Keys.Up)
                {
                    int next = Math.Max(0, _focusedIndex - 1);
                    if (next != _focusedIndex)
                    {
                        _focusedIndex = next;
                        if (_focusedIndex > _navItems.Count)
                            EnsureDeviceVisible(_focusedIndex - _navItems.Count - 1);
                        Invalidate();
                        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedIndex);
                    }
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Down)
                {
                    int next = Math.Min(total - 1, _focusedIndex + 1);
                    if (next != _focusedIndex)
                    {
                        _focusedIndex = next;
                        if (_focusedIndex > _navItems.Count)
                            EnsureDeviceVisible(_focusedIndex - _navItems.Count - 1);
                        Invalidate();
                        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedIndex);
                    }
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Home)
                {
                    _focusedIndex = 0;
                    Invalidate();
                    if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedIndex);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.End)
                {
                    _focusedIndex = total - 1;
                    if (_focusedIndex > _navItems.Count)
                        EnsureDeviceVisible(_focusedIndex - _navItems.Count - 1);
                    Invalidate();
                    if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedIndex);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                {
                    _snapNextSelection = true;
                    try
                    {
                        ActivateInteractiveIndex(_focusedIndex);
                    }
                    finally
                    {
                        _snapNextSelection = false;
                    }
                    e.Handled = true;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }

            Focus();
            if (ToggleButtonRect().Contains(e.Location))
            {
                _pressedToggle = true;
                Invalidate(StatusBarRect());
                return;
            }
            if (VersionBadgeRect().Contains(e.Location))
            {
                _pressedUpdateBadge = true;
                Invalidate(new Rectangle(0, 0, Width, BrandHeight()));
                return;
            }

            Rectangle vp = DeviceListViewport();
            Rectangle track = _scroll.GetTrackBounds(vp);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                if (_hoveredDev != -1)
                {
                    _hoveredDev = -1;
                    UpdateDeviceHoverTarget();
                    if (HasActiveMotion()) AnimationScheduler.Wake();
                }
                Invalidate(vp);
                return;
            }

            int navHit = HitNavIndex(e.Location);
            if (navHit >= 0)
            {
                _pressedNav = navHit;
                _pressedPc = false;
                _pulses.Spawn(e.X, e.Y, Math.Max(Theme.Sf(72f), Width * 0.55f), Theme.Accent, 0.42f);
                _railBeam.TriggerBurst(1.10f);
                _lastPressedNav = navHit;
                _lastPressedPc = false;
                _navPressSpring.Target = 1f;
                _focusedIndex = navHit;
                AnimationScheduler.Wake();
                Invalidate(NavAndPcRegion());
                if (PageSelected != null) PageSelected(this, navHit);
                return;
            }

            if (PcRowRect().Contains(e.Location))
            {
                _pressedNav = -1;
                _pressedPc = true;
                _lastPressedNav = -1;
                _lastPressedPc = true;
                _navPressSpring.Target = 1f;
                _focusedIndex = _navItems.Count;
                AnimationScheduler.Wake();
                Invalidate(NavAndPcRegion());
                if (PcSelected != null) PcSelected(this, EventArgs.Empty);
                return;
            }

            int devHit = HitDeviceIndex(e.Location);
            if (devHit >= 0 && devHit < _devices.Count)
            {
                _pressedDev = devHit;
                _lastPressedDev = devHit;
                _devPressSpring.Target = 1f;
                _focusedIndex = _navItems.Count + 1 + devHit;
                AnimationScheduler.Wake();
                Invalidate(vp);
                if (DeviceSelected != null) DeviceSelected(this, _devices[devHit].Key);
                return;
            }

            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle vp = DeviceListViewport();
            Rectangle track = _scroll.GetTrackBounds(vp);
            if (_scroll.HandleMouseMove(e.Location, track)) Invalidate(vp);
            if (_scroll.IsDragging) return;

            int nextNav = HitNavIndex(e.Location);
            bool nextPc = PcRowRect().Contains(e.Location);
            int nextDev = (_scroll.IsScrollable && track.Contains(e.Location)) ? -1 : HitDeviceIndex(e.Location);
            bool nextToggle = ToggleButtonRect().Contains(e.Location);
            bool nextBadge = VersionBadgeRect().Contains(e.Location);

            bool navChanged = nextNav != _hoveredNav || nextPc != _hoveredPc;
            bool devChanged = nextDev != _hoveredDev;
            bool toggleChanged = nextToggle != _hoveredToggle;
            bool badgeChanged = nextBadge != _hoveredUpdateBadge;

            if (_pressedToggle && !nextToggle)
            {
                _pressedToggle = false;
                toggleChanged = true;
            }
            if (_pressedUpdateBadge && !nextBadge)
            {
                _pressedUpdateBadge = false;
                badgeChanged = true;
            }
            if (_pressedNav >= 0 && nextNav != _pressedNav)
            {
                _pressedNav = -1;
                _navPressSpring.Target = 0f;
                navChanged = true;
            }
            if (_pressedPc && !nextPc)
            {
                _pressedPc = false;
                _navPressSpring.Target = 0f;
                navChanged = true;
            }
            if (_pressedDev >= 0 && nextDev != _pressedDev)
            {
                _pressedDev = -1;
                _devPressSpring.Target = 0f;
                devChanged = true;
            }

            if (navChanged)
            {
                _hoveredNav = nextNav;
                _hoveredPc = nextPc;
                UpdateNavHoverTarget();
                Invalidate(NavAndPcRegion());
            }
            if (devChanged)
            {
                _hoveredDev = nextDev;
                UpdateDeviceHoverTarget();
                if (_hoveredDev >= 0 && _hoveredDev < _devices.Count)
                {
                    var hp = _devices[_hoveredDev];
                    UpdateTip(hp == null ? null : (hp.Device ?? (hp.IsBluetooth ? "蓝牙外设" : "USB 设备")));
                    _devTipShown = true;
                }
                else if (_devTipShown)
                {
                    UpdateTip(null);
                    _devTipShown = false;
                }
                Invalidate(vp);
            }
            if (toggleChanged)
            {
                _hoveredToggle = nextToggle;
                Invalidate(StatusBarRect());
            }
            if (badgeChanged)
            {
                _hoveredUpdateBadge = nextBadge;
                Invalidate(new Rectangle(0, 0, Width, BrandHeight()));
            }

            // Contextual tooltip in CompactMode (and for the collapse/expand button in both modes)
            if (nextBadge)
            {
                UpdateTip(!string.IsNullOrEmpty(_availableUpdateVersion)
                    ? ("发现新版本 v" + _availableUpdateVersion + " — 点击查看公告并自动更新")
                    : ("Kora v" + Program.AppVersion + " — 点击查看更新公告或检查更新"));
            }
            else if (nextToggle)
            {
                UpdateTip(_compactMode ? "展开侧边栏 (Ctrl+B)" : "收起侧边栏 (Ctrl+B)");
            }
            else if (_compactMode)
            {
                if (nextNav >= 0 && nextNav < _navItems.Count)
                {
                    NavItem ni = _navItems[nextNav];
                    string tip = string.IsNullOrEmpty(ni.CountText) ? ni.Label : (ni.Label + " (" + ni.CountText + ")");
                    UpdateTip(tip);
                }
                else if (nextPc)
                {
                    UpdateTip("本机 " + Environment.MachineName + " | CPU " + _cpuText);
                }
                else if (nextDev >= 0 && nextDev < _devices.Count)
                {
                    UsbPort dp = _devices[nextDev];
                    string devName = string.IsNullOrEmpty(dp.Device) ? "USB 设备" : dp.Device;
                    string spd = DeviceClassifier.ShortSpeed(dp);
                    UpdateTip(spd == "—" ? devName : (devName + " | " + spd));
                }
                else if (StatusDotRect().Contains(e.Location))
                {
                    UpdateTip(_statusLabel);
                }
                else if (e.Y < BrandHeight())
                {
                    UpdateTip(BrandAsset.AppName + " | " + BrandAsset.AppSubtitle);
                }
                else
                {
                    UpdateTip(null);
                }
            }
            else
            {
                UpdateTip(null);
            }

            if (navChanged || devChanged || toggleChanged || badgeChanged)
            {
                Cursor = (nextNav >= 0 || nextPc || nextDev >= 0 || nextToggle || nextBadge) ? Cursors.Hand : Cursors.Default;
                if (HasActiveMotion()) AnimationScheduler.Wake();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_pressedUpdateBadge)
            {
                _pressedUpdateBadge = false;
                Invalidate(new Rectangle(0, 0, Width, BrandHeight()));
                if (e.Button == MouseButtons.Left && VersionBadgeRect().Contains(e.Location))
                {
                    if (UpdateBadgeClicked != null) UpdateBadgeClicked(this, EventArgs.Empty);
                }
            }
            if (_pressedToggle)
            {
                _pressedToggle = false;
                Invalidate(StatusBarRect());
                if (e.Button == MouseButtons.Left && ToggleButtonRect().Contains(e.Location))
                {
                    if (ToggleCompactRequested != null) ToggleCompactRequested(this, EventArgs.Empty);
                }
            }
            bool navReleased = _pressedNav >= 0 || _pressedPc;
            bool devReleased = _pressedDev >= 0;

            if (navReleased)
            {
                _pressedNav = -1;
                _pressedPc = false;
                _navPressSpring.Target = 0f;
                Invalidate(NavAndPcRegion());
            }
            if (devReleased)
            {
                _pressedDev = -1;
                _devPressSpring.Target = 0f;
                Invalidate(DeviceListViewport());
            }
            if ((navReleased || devReleased) && HasActiveMotion())
            {
                AnimationScheduler.Wake();
            }
            if (_scroll.HandleMouseUp()) Invalidate(DeviceListViewport());
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            bool scrollChanged = _scroll.HandleMouseLeave();
            bool navChanged = _hoveredNav != -1 || _hoveredPc || _pressedNav >= 0 || _pressedPc;
            bool devChanged = _hoveredDev != -1 || _pressedDev >= 0;
            bool toggleChanged = _hoveredToggle || _pressedToggle;
            bool badgeChanged = _hoveredUpdateBadge || _pressedUpdateBadge;

            if (badgeChanged)
            {
                _hoveredUpdateBadge = false;
                _pressedUpdateBadge = false;
                Invalidate(new Rectangle(0, 0, Width, BrandHeight()));
            }
            if (toggleChanged)
            {
                _hoveredToggle = false;
                _pressedToggle = false;
                Invalidate(StatusBarRect());
            }
            UpdateTip(null);

            if (navChanged)
            {
                _hoveredNav = -1;
                _hoveredPc = false;
                _pressedNav = -1;
                _pressedPc = false;
                UpdateNavHoverTarget();
                _navPressSpring.Target = 0f;
                Invalidate(NavAndPcRegion());
            }
            if (devChanged || scrollChanged)
            {
                _hoveredDev = -1;
                _pressedDev = -1;
                UpdateDeviceHoverTarget();
                _devPressSpring.Target = 0f;
                Invalidate(DeviceListViewport());
            }
            if ((navChanged || devChanged) && HasActiveMotion())
            {
                AnimationScheduler.Wake();
            }
            Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        private int HitNavIndex(Point pt)
        {
            for (int i = 0; i < _navItems.Count; i++)
            {
                if (NavRowRect(i).Contains(pt)) return i;
            }
            return -1;
        }

        private int HitDeviceIndex(Point pt)
        {
            Rectangle vp = DeviceListViewport();
            if (!vp.Contains(pt)) return -1;
            int idx = (pt.Y - vp.Y + _scroll.ScrollOffset) / DeviceRowH();
            if (idx < 0 || idx >= _devices.Count) return -1;
            Rectangle row = DeviceRowRect(idx);
            if (_compactMode) return row.Contains(pt) ? idx : -1;
            return (pt.X >= TreeGuideX() && pt.X <= row.Right) ? idx : -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle sb = StatusBarRect();
            Rectangle clip = e.ClipRectangle;
            if (sb.Top > 0 && clip.Width > 0 && clip.Height > 0 && clip.Top >= sb.Top && clip.Bottom <= Height)
            {
                DrawStatusBar(g, sb, clip);
                return;
            }
            if (clip.Width <= 0 || clip.Height <= 0)
            {
                clip = ClientRectangle;
            }

            using (var bg = new SolidBrush(Theme.Chrome))
            {
                g.FillRectangle(bg, clip);
            }
            if (clip.Right >= Width - Theme.S(7))
            {
                using (var rightPen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(rightPen, Width - 1, clip.Top, Width - 1, clip.Bottom);
                }
                _railBeam.DrawBeamsOnLines(g, new RectangleF(Width - Theme.Sf(6f), 0f, Theme.Sf(6f), Height),
                    null, new float[] { Width - 1f }, Theme.IsDark ? 0.85f : 0.62f);
                LatticeChrome.DrawCrosshair(g, Width - 1f, BrandHeight() - 1f, Theme.Sf(3.4f), Theme.Crosshair, Theme.Sf(1f), 0f);
                if (clip.Left >= Width - Theme.S(7) && !_pulses.HasActive) return;
            }
            if (_pulses.HasActive)
            {
                _pulses.Draw(g, ClientRectangle);
            }

            bool drawFocus = Focused && ShowFocusCues;
            float rowRadius = Math.Max(Theme.Sf(10f), NavRowH() * 0.5f);

            // Kora v2.4 high-contrast capsule pill selection (TextPrimary fill + Canvas inverted ink)
            Color selectedNavFill = Theme.IsDark ? Theme.Picked : Theme.TextPrimary; // Kora creative v9: raised dark plate in dark theme
            Color hoverNavFill = Theme.IsDark ? Color.FromArgb(20, 243, 241, 234) : Color.FromArgb(14, 23, 22, 15);

            // 1. Architectural Workspace Header (58 DIP)
            int brandH = BrandHeight();
            Rectangle brandRect = new Rectangle(0, 0, Width, brandH);
            if (clip.IntersectsWith(brandRect))
            {
                float markS = Theme.Sf(30f);
                float markY = (brandH - markS) * 0.5f;
                if (_compactMode)
                {
                    float markX = (Width - 1 - markS) * 0.5f;
                    BrandAsset.DrawLogo(g, new RectangleF(markX, markY, markS, markS), Theme.IsDark);
                }
                else
                {
                    int padX = Theme.S(14);
                    BrandAsset.DrawLogo(g, new RectangleF(padX, markY, markS, markS), Theme.IsDark);

                    Rectangle badgeRect = VersionBadgeRect();
                    int tx = padX + Theme.S(39);
                    int tw = Math.Max(Theme.S(40), (badgeRect.IsEmpty ? (Width - Theme.S(12)) : (badgeRect.Left - Theme.S(6))) - tx);
                    int subW = Math.Max(Theme.S(40), Width - tx - Theme.S(12));
                    int topTextY = (brandH - Theme.S(33)) / 2;
                    TextRenderer.DrawText(g, BrandAsset.AppName, Theme.FontSection,
                        new Rectangle(tx, topTextY, tw, Theme.S(18)),
                        Theme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    if (!badgeRect.IsEmpty)
                    {
                        bool hasUpd = !string.IsNullOrEmpty(_availableUpdateVersion);
                        string badgeLabel = hasUpd ? ("↑ v" + _availableUpdateVersion) : ("v" + Program.AppVersion);
                        Color bFill = hasUpd
                            ? (_hoveredUpdateBadge ? Theme.Signal : Theme.SignalSoft)
                            : (_hoveredUpdateBadge ? Theme.RaisedHover : Theme.Well);
                        Color bBorder = hasUpd ? Theme.AmberBorder : Theme.Hairline;
                        Color bInk = hasUpd
                            ? (_hoveredUpdateBadge ? Theme.OnSignal : Theme.Signal)
                            : (_hoveredUpdateBadge ? Theme.TextPrimary : Theme.TextMuted);
                        using (GraphicsPath bp = KoraChrome.Chamfer(badgeRect, Theme.Sf(4f)))
                        using (var bb = new SolidBrush(bFill))
                        using (var bpen = new Pen(bBorder, 1f))
                        {
                            g.FillPath(bb, bp);
                            g.DrawPath(bpen, bp);
                        }
                        TextRenderer.DrawText(g, badgeLabel, Theme.FontMonoMicro, badgeRect, bInk,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    }

                    TextRenderer.DrawText(g, BrandAsset.AppSubtitle, Theme.FontMicro,
                        new Rectangle(tx, topTextY + Theme.S(18), subW, Theme.S(15)),
                        Theme.TextMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                using (var headerSep = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(headerSep, 0, brandH - 1, Width - 1, brandH - 1);
                }
            }

            // 2. Primary navigation and host workstation row
            Rectangle navPcRect = NavAndPcRegion();
            if (clip.IntersectsWith(navPcRect))
            {
                Rectangle sampleNav = NavRowRect(0);
                int navX = sampleNav.X;
                int navW = sampleNav.Width;
                int navY = NavStartY();
                int rowH = NavRowH();
                int step = rowH + NavGap();

                GraphicsState navPillState = g.Save();
                try
                {
                    g.SetClip(navPcRect, CombineMode.Intersect);

                    // Spring-gliding hover fill across nav rows and PC row
                    if (_navHoverAlpha.Value > 0.005f)
                    {
                        int ha = (int)Math.Round(hoverNavFill.A * Clamp01(_navHoverAlpha.Value));
                        if (ha > 1)
                        {
                            var hoverRect = new RectangleF(navX, _navHoverY.Value, navW, _navHoverH.Value);
                            using (GraphicsPath hp = KoraChrome.Chamfer(hoverRect, Theme.Sf(6f)))
                            using (var hb = new SolidBrush(Color.FromArgb(ha, hoverNavFill.R, hoverNavFill.G, hoverNavFill.B)))
                            {
                                g.FillPath(hb, hp);
                            }
                        }
                    }

                    // Spring-gliding active nav fill
                    RectangleF activeNavRect = RectangleF.Empty;
                    float activeNavAlpha = Clamp01(_activeNavAlpha.Value);
                    if (activeNavAlpha > 0.005f)
                    {
                        int aa = (int)Math.Round(selectedNavFill.A * activeNavAlpha);
                        if (aa > 1)
                        {
                            float insetX = 0f;
                            float insetY = 0f;
                            if (_lastPressedNav == _selectedPage && string.IsNullOrEmpty(_selectedDeviceKey) && _navPressSpring.Value > 0.005f)
                            {
                                float p = Math.Max(0f, _navPressSpring.Value);
                                insetX = p * Theme.Sf(1.0f);
                                insetY = p * Theme.Sf(0.5f);
                            }
                            activeNavRect = new RectangleF(navX + insetX, _activeNavY.Value + insetY, navW - insetX * 2f, rowH - insetY * 2f);
                            // Kora creative v7: chamfered active nav plate + lime signal edge
                            float navC = Theme.Sf(6f);
                            using (GraphicsPath ap = KoraChrome.Chamfer(activeNavRect, navC))
                            using (var ab = new SolidBrush(Color.FromArgb(aa, selectedNavFill.R, selectedNavFill.G, selectedNavFill.B)))
                            {
                                g.FillPath(ab, ap);
                            }
                            if (!_compactMode)
                            {
                                using (var lb = new SolidBrush(Theme.WithAlpha(Theme.Lime, aa)))
                                {
                                    g.FillRectangle(lb, activeNavRect.X, activeNavRect.Y + navC, Theme.Sf(2.5f), Math.Max(1f, activeNavRect.Height - navC * 2f));
                                }
                            }
                        }
                    }

                    // Subtle tactile press tint
                    if (_navPressSpring.Value > 0.005f)
                    {
                        Rectangle pressTarget = Rectangle.Empty;
                        if (_lastPressedNav >= 0 && _lastPressedNav < _navItems.Count)
                            pressTarget = NavRowRect(_lastPressedNav);
                        else if (_lastPressedPc)
                            pressTarget = PcRowRect();

                        if (pressTarget.Width > 0 && pressTarget.Height > 0)
                        {
                            float p = Clamp01(_navPressSpring.Value);
                            int pa = (int)Math.Round((Theme.IsDark ? 36f : 14f) * p);
                            if (pa > 1)
                            {
                                var pressRect = new RectangleF(pressTarget.X, pressTarget.Y, pressTarget.Width, pressTarget.Height);
                                using (GraphicsPath pp = KoraChrome.Chamfer(pressRect, Theme.Sf(6f)))
                                using (var pb = new SolidBrush(Theme.WithAlpha(Color.Black, pa)))
                                {
                                    g.FillPath(pb, pp);
                                }
                            }
                        }
                    }

                    // Kora v2.4 active capsule uses full solid TextPrimary fill (no extra left accent bar needed)
                    if (activeNavRect.Width > 0f && activeNavRect.Height > 0f && _compactMode)
                    {
                        DrawVerticalAccentBar(g, activeNavRect, activeNavAlpha);
                    }
                }
                finally
                {
                    g.Restore(navPillState);
                }

                // Draw nav items
                for (int i = 0; i < _navItems.Count; i++)
                {
                    NavItem item = _navItems[i];
                    var rowRect = new Rectangle(navX, navY + i * step, navW, rowH);
                    bool selected = i == _selectedPage && string.IsNullOrEmpty(_selectedDeviceKey);
                    bool hovered = i == _hoveredNav;

                    if (drawFocus && _focusedIndex == i)
                    {
                        DrawFocusRing(g, rowRect);
                    }

                    Color iconInk = selected ? (Theme.IsDark ? Theme.Lime : Theme.Canvas) : (hovered ? Theme.TextPrimary : Theme.TextSecondary);
                    Color textInk = selected ? (Theme.IsDark ? Theme.TextPrimary : Theme.Canvas) : (hovered ? Theme.TextPrimary : Theme.TextSecondary);
                    float iconS = Theme.Sf(_compactMode ? 16f : 15f);
                    if (_compactMode)
                    {
                        Icons.Draw(g, item.Icon,
                            new RectangleF(rowRect.X + (rowRect.Width - iconS) * 0.5f, rowRect.Y + (rowH - iconS) * 0.5f, iconS, iconS),
                            iconInk, Theme.Sf(1.5f));
                        continue;
                    }
                    Icons.Draw(g, item.Icon,
                        new RectangleF(rowRect.X + Theme.Sf(10f), rowRect.Y + (rowH - iconS) * 0.5f, iconS, iconS),
                        iconInk, Theme.Sf(1.45f));

                    int labelX = rowRect.X + Theme.S(32);
                    int rightEdge = rowRect.Right - Theme.S(6);
                    int rightUsed = 0;

                    bool hasBadge = !string.IsNullOrEmpty(item.CountText);
                    bool showKbd = hovered && !selected && !string.IsNullOrEmpty(item.ShortcutText);
                    int badgeW = 0;
                    if (hasBadge)
                    {
                        int tw = TextRenderer.MeasureText(item.CountText, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                        badgeW = Math.Max(Theme.S(20), tw + Theme.S(10));
                    }
                    int kbdW = showKbd ? Theme.MeasureKbdWidth(item.ShortcutText) : 0;

                    Font labelFont = selected ? Theme.FontBodyMedium : Theme.FontBody;
                    int labelNatW = TextRenderer.MeasureText(item.Label, labelFont, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(4);

                    int pillH = Theme.S(18);
                    int pillY = rowRect.Y + (rowH - pillH) / 2;

                    if (showKbd)
                    {
                        int bothNeed = kbdW + (hasBadge ? (Theme.S(5) + badgeW) : 0);
                        bool fitBoth = hasBadge && (labelX + labelNatW + Theme.S(6) + bothNeed <= rightEdge);

                        if (fitBoth)
                        {
                            // Draw badge on far right, kbd cap cleanly to its left
                            var badgeRect = new RectangleF(rightEdge - badgeW, pillY, badgeW, pillH);
                            DrawNavBadge(g, badgeRect, item.CountText, selected);
                            var kbdRect = new RectangleF(rightEdge - badgeW - Theme.S(5) - kbdW, pillY, kbdW, pillH);
                            Theme.DrawKbdCap(g, kbdRect, item.ShortcutText, Theme.TextSecondary);
                            rightUsed = bothNeed + Theme.S(6);
                        }
                        else
                        {
                            // Replace badge cleanly with kbd cap on hover so text never collides
                            var kbdRect = new RectangleF(rightEdge - kbdW, pillY, kbdW, pillH);
                            Theme.DrawKbdCap(g, kbdRect, item.ShortcutText, Theme.TextSecondary);
                            rightUsed = kbdW + Theme.S(6);
                        }
                    }
                    else if (hasBadge)
                    {
                        var badgeRect = new RectangleF(rightEdge - badgeW, pillY, badgeW, pillH);
                        DrawNavBadge(g, badgeRect, item.CountText, selected);
                        rightUsed = badgeW + Theme.S(6);
                    }

                    int labelW = Math.Max(Theme.S(36), rightEdge - labelX - rightUsed);
                    TextRenderer.DrawText(g, item.Label, labelFont,
                        new Rectangle(labelX, rowRect.Y, labelW, rowH), textInk,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                // Divider & Devices micro-header
                int divY = DevicesHeaderY() - (_compactMode ? Theme.S(3) : Theme.S(7));
                using (var sepPen = new Pen(Theme.Hairline, 1f))
                {
                    int sepPad = _compactMode ? Theme.S(10) : Theme.S(14);
                    g.DrawLine(sepPen, sepPad, divY, Width - sepPad, divY);
                }

                if (!_compactMode)
                {
                    int devHeaderY = DevicesHeaderY();
                    TextRenderer.DrawText(g, "设备", Theme.FontMicro,
                        new Rectangle(Theme.S(16), devHeaderY, Theme.S(80), Theme.S(18)),
                        Theme.TextMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    if (_devices.Count > 0)
                    {
                        string devCountText = _devices.Count.ToString(CultureInfo.InvariantCulture) + " 台";
                        TextRenderer.DrawText(g, devCountText, Theme.FontMonoMicro,
                            new Rectangle(Width - Theme.S(60), devHeaderY, Theme.S(46), Theme.S(18)),
                            Theme.TextMuted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    }
                }

                // Host Workstation Row (Tree Root)
                Rectangle pcRect = PcRowRect();
                bool pcSelected = _selectedPage == 0 && string.IsNullOrEmpty(_selectedDeviceKey);
                if (drawFocus && _focusedIndex == _navItems.Count)
                {
                    DrawFocusRing(g, pcRect);
                }
                float pcIconS = Theme.Sf(_compactMode ? 15f : 14f);
                if (_compactMode)
                {
                    Icons.Draw(g, IconKind.PcWorkstation,
                        new RectangleF(pcRect.X + (pcRect.Width - pcIconS) * 0.5f, pcRect.Y + (pcRect.Height - pcIconS) * 0.5f, pcIconS, pcIconS),
                        pcSelected ? Theme.Accent : (_hoveredPc ? Theme.TextPrimary : Theme.TextSecondary), Theme.Sf(1.45f));
                }
                else
                {
                    Icons.Draw(g, IconKind.PcWorkstation,
                        new RectangleF(pcRect.X + Theme.Sf(8f), pcRect.Y + (pcRect.Height - pcIconS) * 0.5f, pcIconS, pcIconS),
                        pcSelected ? Theme.Accent : (_hoveredPc ? Theme.TextPrimary : Theme.TextSecondary), Theme.Sf(1.4f));

                    Color cpuInk = _cpuValue.HasValue ? Theme.PickThresholdColor(_cpuValue.Value) : Theme.TextMuted;
                    if (_cpuValue.HasValue && _cpuValue.Value < 75.0) cpuInk = Theme.TextMuted;
                    TextRenderer.DrawText(g, _cpuText, Theme.FontMonoMicro,
                        new Rectangle(pcRect.Right - Theme.S(42), pcRect.Y, Theme.S(36), pcRect.Height),
                        cpuInk,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    TextRenderer.DrawText(g, Environment.MachineName, Theme.FontBody,
                        new Rectangle(pcRect.X + Theme.S(29), pcRect.Y, Math.Max(Theme.S(40), pcRect.Width - Theme.S(74)), pcRect.Height),
                        Theme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }
            }

            // 3. Scrollable Connected USB Device Tree with #14941 1px vertical architectural tree rail
            Rectangle vp = DeviceListViewport();
            if (vp.Width > 0 && vp.Height > 0 && clip.IntersectsWith(vp))
            {
                UpdateDeviceScrollMetrics();

                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(vp, CombineMode.Intersect);

                    int devRowH = DeviceRowH();
                    int devX = DeviceRowLeft();
                    int devW = DeviceRowWidth();
                    int guideX = TreeGuideX();

                    // Draw 1px architectural vertical tree guide line (#14941 border-l rail)
                    if (!_compactMode && _devices.Count > 0)
                    {
                        int lastBottom = vp.Y + _devices.Count * devRowH - _scroll.ScrollOffset - Theme.S(6);
                        int railEnd = Math.Min(vp.Bottom - Theme.S(4), lastBottom);
                        if (railEnd > vp.Top)
                        {
                            using (var railPen = new Pen(Theme.Hairline, 1f))
                            {
                                g.DrawLine(railPen, guideX, vp.Top, guideX, railEnd);
                            }
                        }
                    }

                    int first = Math.Max(0, _scroll.ScrollOffset / devRowH);
                    int last = Math.Min(_devices.Count - 1, (_scroll.ScrollOffset + vp.Height) / devRowH + 1);

                    // Clipped spring-gliding device hover fill
                    if (_devices.Count > 0 && _devHoverAlpha.Value > 0.005f)
                    {
                        int ha = (int)Math.Round(hoverNavFill.A * Clamp01(_devHoverAlpha.Value));
                        if (ha > 1)
                        {
                            float hy = vp.Y + _devHoverY.Value - _scroll.ScrollOffset;
                            var dHoverRect = new RectangleF(devX, hy, devW, devRowH);
                            if (dHoverRect.Bottom > vp.Top && dHoverRect.Top < vp.Bottom)
                            {
                                using (GraphicsPath hp = KoraChrome.Chamfer(dHoverRect, rowRadius))
                                using (var hb = new SolidBrush(Color.FromArgb(ha, hoverNavFill.R, hoverNavFill.G, hoverNavFill.B)))
                                {
                                    g.FillPath(hb, hp);
                                }
                            }
                        }
                    }

                    // Clipped spring-gliding active USB device fill
                    RectangleF activeDevRect = RectangleF.Empty;
                    float activeDevAlpha = Clamp01(_activeDevAlpha.Value);
                    if (_devices.Count > 0 && activeDevAlpha > 0.005f)
                    {
                        int aa = (int)Math.Round(255f * activeDevAlpha);
                        if (aa > 2)
                        {
                            float ay = vp.Y + _activeDevY.Value - _scroll.ScrollOffset;
                            var candidate = new RectangleF(devX, ay, devW, devRowH);
                            if (candidate.Bottom > vp.Top && candidate.Top < vp.Bottom)
                            {
                                activeDevRect = candidate;
                                using (GraphicsPath ap = KoraChrome.Chamfer(activeDevRect, Theme.Sf(4f))) // Kora creative v9: chamfered active device
                                using (var ab = new SolidBrush(Theme.WithAlpha(Theme.SelectedRow, aa)))
                                {
                                    g.FillPath(ab, ap);
                                }
                            }
                        }
                    }

                    // Subtle tactile press tint for device rows
                    if (_devPressSpring.Value > 0.005f && _lastPressedDev >= 0 && _lastPressedDev < _devices.Count)
                    {
                        float p = Clamp01(_devPressSpring.Value);
                        int pa = (int)Math.Round((Theme.IsDark ? 36f : 14f) * p);
                        if (pa > 1)
                        {
                            float py = vp.Y + _lastPressedDev * devRowH - _scroll.ScrollOffset;
                            var dPressRect = new RectangleF(devX, py, devW, devRowH);
                            if (dPressRect.Bottom > vp.Top && dPressRect.Top < vp.Bottom)
                            {
                                using (GraphicsPath pp = KoraChrome.Chamfer(dPressRect, rowRadius))
                                using (var pb = new SolidBrush(Theme.WithAlpha(Color.Black, pa)))
                                {
                                    g.FillPath(pb, pp);
                                }
                            }
                        }
                    }

                    if (activeDevRect.Width > 0f && activeDevRect.Height > 0f)
                    {
                        DrawVerticalAccentBar(g, activeDevRect, activeDevAlpha, Theme.Sf(4f));
                    }

                    for (int i = first; i <= last; i++)
                    {
                        UsbPort port = _devices[i];
                        int y = vp.Y + i * devRowH - _scroll.ScrollOffset;
                        var dRect = new Rectangle(devX, y, devW, devRowH);
                        bool selected = port.Key == _selectedDeviceKey;
                        bool hovered = i == _hoveredDev;

                        if (drawFocus && _focusedIndex == _navItems.Count + 1 + i)
                        {
                            DrawFocusRing(g, dRect);
                        }

                        bool hasWarning = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
                        IconKind devIcon = DeviceClassifier.Classify(port);
                        Color dIconInk = hasWarning ? Theme.Amber : (selected ? Theme.Accent : (hovered ? Theme.TextPrimary : Theme.TextSecondary));
                        float dIconS = Theme.Sf(_compactMode ? 14f : 13f);
                        if (_compactMode)
                        {
                            Icons.Draw(g, devIcon,
                                new RectangleF(dRect.X + (dRect.Width - dIconS) * 0.5f, dRect.Y + (devRowH - dIconS) * 0.5f, dIconS, dIconS),
                                dIconInk, Theme.Sf(1.4f));
                            if (hasWarning)
                            {
                                float wd = Theme.Sf(5f);
                                using (var wb = new SolidBrush(Theme.Amber))
                                {
                                    g.FillEllipse(wb, dRect.Right - wd - Theme.Sf(5f), dRect.Y + Theme.Sf(5f), wd, wd);
                                }
                            }
                            continue;
                        }
                        Icons.Draw(g, devIcon,
                            new RectangleF(dRect.X + Theme.Sf(8f), dRect.Y + (devRowH - dIconS) * 0.5f, dIconS, dIconS),
                            dIconInk, Theme.Sf(1.35f));

                        string spd = DeviceClassifier.ShortSpeed(port);
                        Color spdInk;
                        if (port.IsBluetooth && port.BatteryPercent.HasValue)
                        {
                            int btPct = port.BatteryPercent.Value;
                            spdInk = port.IsCharging
                                ? Theme.Emerald
                                : (btPct <= 10 ? Theme.Red : (btPct <= 20 ? Theme.Amber : Theme.Emerald));
                        }
                        else
                        {
                            spdInk = hasWarning ? Theme.Amber : Theme.TextMuted;
                        }
                        int spdW = port.IsBluetooth ? Theme.S(34) : Theme.S(28);
                        TextRenderer.DrawText(g, spd, Theme.FontMonoMicro,
                            new Rectangle(dRect.Right - spdW - Theme.S(4), dRect.Y, spdW, devRowH),
                            spdInk,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                        TextRenderer.DrawText(g, port.Device ?? (port.IsBluetooth ? "蓝牙外设" : "USB 设备"), selected ? Theme.FontBodyMedium : Theme.FontBody,
                            new Rectangle(dRect.X + Theme.S(26), dRect.Y, Math.Max(Theme.S(36), dRect.Width - Theme.S(30) - spdW), devRowH),
                            (selected || hasWarning || hovered) ? Theme.TextPrimary : Theme.TextSecondary,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    }
                }
                finally
                {
                    g.Restore(st);
                }

                _scroll.Draw(g, _scroll.GetTrackBounds(vp));
            }

            // 4. Bottom Live Status Footer
            if (clip.IntersectsWith(sb))
            {
                DrawStatusBar(g, sb, Rectangle.Empty);
            }
        }

        private static void DrawNavBadge(Graphics g, RectangleF rect, string text, bool active)
        {
            // Kora creative v9: dark theme active badge reads as lime signal on the raised plate
            bool darkActive = active && Theme.IsDark;
            Color fill = darkActive ? Theme.WithAlpha(Theme.Lime, 30) : (active ? Theme.WithAlpha(Theme.Canvas, 44) : Theme.Well);
            Color border = darkActive ? Theme.WithAlpha(Theme.Lime, 96) : (active ? Color.Transparent : Theme.Hairline);
            Color ink = darkActive ? Theme.Lime : (active ? Theme.Canvas : Theme.TextMuted);
            using (GraphicsPath bp = KoraChrome.Chamfer(rect, Theme.Sf(4f)))
            using (var bb = new SolidBrush(fill))
            {
                g.FillPath(bb, bp);
                if (border.A > 0)
                {
                    using (var pen = new Pen(border, 1f))
                    {
                        g.DrawPath(pen, bp);
                    }
                }
            }
            TextRenderer.DrawText(g, text, Theme.FontMonoMicro, Rectangle.Round(rect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private static void DrawVerticalAccentBar(Graphics g, RectangleF pillRect, float alpha, float chamfer = -1f)
        {
            int a = (int)Math.Round(255f * Clamp01(alpha));
            if (a <= 2) return;
            float barW = Theme.Sf(2.5f);
            // Kora creative v9: when the row is chamfered, the bar spans exactly its straight left edge
            float insetY = chamfer >= 0f ? chamfer : Theme.Sf(6f);
            float barH = Math.Max(Theme.Sf(6f), pillRect.Height - insetY * 2f);
            float barY = pillRect.Y + (pillRect.Height - barH) * 0.5f;
            var barRect = new RectangleF(pillRect.X, barY, barW, barH);
            using (GraphicsPath bp = KoraChrome.Flat(barRect))
            using (var bb = new SolidBrush(Theme.WithAlpha(Theme.Accent, a)))
            {
                g.FillPath(bb, bp);
            }
        }

        private static void DrawFocusRing(Graphics g, Rectangle rect)
        {
            var focusRect = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f);
            using (GraphicsPath fp = KoraChrome.Chamfer(focusRect, Theme.Sf(5f)))
            using (var focusPen = new Pen(Theme.AccentBorder, 1.5f))
            {
                g.DrawPath(focusPen, fp);
            }
        }

        private void DrawStatusBar(Graphics g, Rectangle sb, Rectangle clip)
        {
            using (var sbg = new SolidBrush(Theme.Chrome))
            {
                g.FillRectangle(sbg, 0, sb.Y, Width, sb.Height);
            }
            if (clip.IsEmpty || clip.Right >= Width - 1)
            {
                using (var rightPen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(rightPen, Width - 1, sb.Y, Width - 1, Height);
                }
            }
            using (var topPen = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(topPen, 0, sb.Y, Width - 1, sb.Y);
            }

            Color dotColor = _statusTone == StatusPillControl.StatusTone.Live ? (Theme.IsDark ? Theme.Lime : Theme.LimeInk)
                : (_statusTone == StatusPillControl.StatusTone.Error ? Theme.Red : Theme.Amber);
            float dotCx = _compactMode ? ((Width - 1) * 0.5f) : Theme.Sf(18f);
            float dotCy = _compactMode ? (sb.Y + Theme.Sf(48f)) : (sb.Y + sb.Height * 0.5f);
            float dotR = Theme.Sf(3f);

            if (_statusTone == StatusPillControl.StatusTone.Live && _pulseActive)
            {
                float p = CubicBezier.EaseOut(_pingPhase);
                float ringR = dotR + p * Theme.Sf(5.5f);
                int alpha = (int)Math.Round((1f - p) * 140f);
                if (alpha > 4)
                {
                    using (var rp = new Pen(Theme.WithAlpha(dotColor, alpha), Theme.Sf(1.2f)))
                    {
                        g.DrawPolygon(rp, KoraChrome.Diamond(dotCx, dotCy, ringR * 1.25f));
                    }
                }
            }
            using (var db = new SolidBrush(dotColor))
            {
                g.FillPolygon(db, KoraChrome.Diamond(dotCx, dotCy, dotR * 1.45f));
            }

            Rectangle toggleRect = ToggleButtonRect();
            if (!_compactMode && (clip.IsEmpty || clip.Right > Theme.S(29)))
            {
                int labelRight = Math.Max(Theme.S(60), toggleRect.Left - Theme.S(6));
                TextRenderer.DrawText(g, _statusLabel, Theme.FontSmall,
                    new Rectangle(Theme.S(30), sb.Y, Math.Max(Theme.S(30), labelRight - Theme.S(30)), sb.Height),
                    Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }

            if (clip.IsEmpty || clip.IntersectsWith(toggleRect))
            {
                if (_hoveredToggle || _pressedToggle)
                {
                    Color tFill = _pressedToggle ? Theme.Picked : Theme.RaisedHover;
                    using (GraphicsPath tp = KoraChrome.Chamfer(toggleRect, Theme.Sf(4f)))
                    using (var tb = new SolidBrush(tFill))
                    {
                        g.FillPath(tb, tp);
                    }
                }
                float ti = Theme.Sf(14f);
                Icons.Draw(g, _compactMode ? IconKind.SidebarExpand : IconKind.SidebarCollapse,
                    new RectangleF(toggleRect.X + (toggleRect.Width - ti) * 0.5f, toggleRect.Y + (toggleRect.Height - ti) * 0.5f, ti, ti),
                    (_hoveredToggle || _pressedToggle) ? Theme.TextPrimary : Theme.TextMuted, Theme.Sf(1.4f));
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new MesoSidebarAccessibleObject(this);
        }

        private sealed class MesoSidebarAccessibleObject : ControlAccessibleObject
        {
            private readonly MesoSidebar _owner;

            public MesoSidebarAccessibleObject(MesoSidebar owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Grouping; }
            }

            public override string Name
            {
                get { return "侧边导航栏"; }
            }

            public override int GetChildCount()
            {
                if (_owner.IsDisposed) return 0;
                return _owner.TotalInteractiveCount();
            }

            public override AccessibleObject GetChild(int index)
            {
                if (_owner.IsDisposed || index < 0 || index >= _owner.TotalInteractiveCount())
                    return null;
                return new SidebarItemAccessibleObject(_owner, this, index);
            }

            public override AccessibleObject HitTest(int x, int y)
            {
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return base.HitTest(x, y);
                Point pt = _owner.PointToClient(new Point(x, y));
                int navHit = _owner.HitNavIndex(pt);
                if (navHit >= 0) return GetChild(navHit);
                if (_owner.PcRowRect().Contains(pt)) return GetChild(_owner._navItems.Count);
                int devHit = _owner.HitDeviceIndex(pt);
                if (devHit >= 0 && devHit < _owner._devices.Count) return GetChild(_owner._navItems.Count + 1 + devHit);
                return base.HitTest(x, y);
            }

            public override AccessibleObject GetFocused()
            {
                if (_owner.Focused && _owner._focusedIndex >= 0 && _owner._focusedIndex < GetChildCount())
                    return GetChild(_owner._focusedIndex);
                return base.GetFocused();
            }

            public override AccessibleObject GetSelected()
            {
                int idx = _owner.GetSelectedInteractiveIndex();
                return idx >= 0 && idx < GetChildCount() ? GetChild(idx) : null;
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int count = GetChildCount();
                if (navdir == AccessibleNavigation.FirstChild) return count > 0 ? GetChild(0) : null;
                if (navdir == AccessibleNavigation.LastChild) return count > 0 ? GetChild(count - 1) : null;
                return base.Navigate(navdir);
            }
        }

        private sealed class SidebarItemAccessibleObject : AccessibleObject
        {
            private readonly MesoSidebar _owner;
            private readonly MesoSidebarAccessibleObject _parent;
            private readonly int _index;

            public SidebarItemAccessibleObject(MesoSidebar owner, MesoSidebarAccessibleObject parent, int index)
            {
                _owner = owner;
                _parent = parent;
                _index = index;
            }

            public override AccessibleObject Parent
            {
                get { return _parent; }
            }

            public override AccessibleRole Role
            {
                get
                {
                    if (_index < _owner._navItems.Count) return AccessibleRole.PageTab;
                    return AccessibleRole.ListItem;
                }
            }

            public override string Name
            {
                get
                {
                    if (_owner.IsDisposed) return "";
                    if (_index >= 0 && _index < _owner._navItems.Count)
                        return _owner._navItems[_index].Label;
                    if (_index == _owner._navItems.Count)
                        return "本机 " + Environment.MachineName + " CPU " + _owner._cpuText;
                    int devIdx = _index - _owner._navItems.Count - 1;
                    if (devIdx >= 0 && devIdx < _owner._devices.Count)
                    {
                        UsbPort port = _owner._devices[devIdx];
                        string devName = string.IsNullOrEmpty(port.Device) ? "USB 设备" : port.Device;
                        return devName + " " + DeviceClassifier.ShortSpeed(port);
                    }
                    return "";
                }
            }

            public override string Value
            {
                get
                {
                    if (_owner.IsDisposed) return "";
                    if (_index >= 0 && _index < _owner._navItems.Count)
                        return _owner._navItems[_index].CountText;
                    if (_index == _owner._navItems.Count)
                        return _owner._cpuText;
                    int devIdx = _index - _owner._navItems.Count - 1;
                    if (devIdx >= 0 && devIdx < _owner._devices.Count)
                    {
                        UsbPort port = _owner._devices[devIdx];
                        if (port.HasWarning && !string.IsNullOrEmpty(port.DiagnosticHint))
                            return port.DiagnosticHint;
                        return port.Speed ?? "";
                    }
                    return "";
                }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated) return Rectangle.Empty;
                    Rectangle clientRect;
                    if (_index >= 0 && _index < _owner._navItems.Count)
                    {
                        clientRect = _owner.NavRowRect(_index);
                    }
                    else if (_index == _owner._navItems.Count)
                    {
                        clientRect = _owner.PcRowRect();
                    }
                    else
                    {
                        int devIdx = _index - _owner._navItems.Count - 1;
                        if (devIdx < 0 || devIdx >= _owner._devices.Count) return Rectangle.Empty;
                        Rectangle row = _owner.DeviceRowRect(devIdx);
                        clientRect = Rectangle.Intersect(row, _owner.DeviceListViewport());
                    }
                    if (clientRect.Width <= 0 || clientRect.Height <= 0) return Rectangle.Empty;
                    return _owner.RectangleToScreen(clientRect);
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = AccessibleStates.Focusable | AccessibleStates.Selectable;
                    if (_owner.IsDisposed) return state;
                    if (_owner.IsInteractiveItemSelected(_index)) state |= AccessibleStates.Selected;
                    if (_owner.Focused && _owner._focusedIndex == _index) state |= AccessibleStates.Focused;
                    if (_index > _owner._navItems.Count)
                    {
                        int devIdx = _index - _owner._navItems.Count - 1;
                        if (devIdx >= 0 && devIdx < _owner._devices.Count)
                        {
                            Rectangle vis = Rectangle.Intersect(_owner.DeviceRowRect(devIdx), _owner.DeviceListViewport());
                            if (vis.Width <= 0 || vis.Height <= 0) state |= AccessibleStates.Offscreen;
                        }
                    }
                    return state;
                }
            }

            public override string DefaultAction
            {
                get { return _index < _owner._navItems.Count ? "切换" : "选择"; }
            }

            public override void DoDefaultAction()
            {
                _owner.InvokeInteractiveIndexSafe(_index);
            }

            public override void Select(AccessibleSelection flags)
            {
                if ((flags & AccessibleSelection.TakeFocus) != 0)
                    _owner.FocusInteractiveIndexSafe(_index);
                if ((flags & (AccessibleSelection.TakeSelection | AccessibleSelection.AddSelection)) != 0)
                    _owner.InvokeInteractiveIndexSafe(_index);
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int count = _parent.GetChildCount();
                if (navdir == AccessibleNavigation.Next || navdir == AccessibleNavigation.Down)
                    return _index + 1 < count ? _parent.GetChild(_index + 1) : null;
                if (navdir == AccessibleNavigation.Previous || navdir == AccessibleNavigation.Up)
                    return _index - 1 >= 0 ? _parent.GetChild(_index - 1) : null;
                return null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tip.Dispose();
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }
}
