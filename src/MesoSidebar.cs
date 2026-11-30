using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        }

        private readonly List<NavItem> _navItems = new List<NavItem>();
        private readonly List<UsbPort> _devices = new List<UsbPort>();
        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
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

        private int _selectedPage;
        private string _selectedDeviceKey;
        private string _cpuText = "—";
        private double? _cpuValue;
        private StatusPillControl.StatusTone _statusTone = StatusPillControl.StatusTone.Paused;
        private string _statusLabel = "等待采集";
        private bool _pulseActive;
        private float _pingPhase;
        private float _lastPaintedPhase = -1f;

        private int _hoveredNav = -1;
        private bool _hoveredPc;
        private int _hoveredDev = -1;
        private int _pressedNav = -1;
        private bool _pressedPc;
        private int _pressedDev = -1;
        private int _lastPressedNav = -1;
        private bool _lastPressedPc;
        private int _lastPressedDev = -1;
        private bool _snapNextSelection;
        private int _focusedIndex = -1;

        public event EventHandler<int> PageSelected;
        public event EventHandler<string> DeviceSelected;
        public event EventHandler PcSelected;

        public MesoSidebar()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "侧边导航栏";
            BackColor = Theme.Chrome;
            Width = Theme.S(224);

            _navItems.Add(new NavItem { Label = "首页", Icon = IconKind.Home, CountText = "" });
            _navItems.Add(new NavItem { Label = "USB 拓扑", Icon = IconKind.Usb, CountText = "0" });
            _navItems.Add(new NavItem { Label = "后台进程", Icon = IconKind.Process, CountText = "0" });
            _navItems.Add(new NavItem { Label = "活动记录", Icon = IconKind.Timeline, CountText = "0" });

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

            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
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

        public void SetCounts(string usbCount, string procCount, string histCount)
        {
            bool dirty = false;
            if (_navItems[1].CountText != (usbCount ?? "0")) { _navItems[1].CountText = usbCount ?? "0"; dirty = true; }
            if (_navItems[2].CountText != (procCount ?? "0")) { _navItems[2].CountText = procCount ?? "0"; dirty = true; }
            if (_navItems[3].CountText != (histCount ?? "0")) { _navItems[3].CountText = histCount ?? "0"; dirty = true; }
            if (dirty) Invalidate(new Rectangle(0, NavStartY(), Width, NavBlockHeight()));
        }

        public void SetSystemCpu(double? cpu)
        {
            _cpuValue = cpu;
            string next = cpu.HasValue ? cpu.Value.ToString("0") + "%" : "—";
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
                    if (a.Key != b.Key ||
                        a.Device != b.Device ||
                        a.ProductName != b.ProductName ||
                        a.DeviceClass != b.DeviceClass ||
                        a.Speed != b.Speed ||
                        a.HasWarning != b.HasWarning ||
                        a.DiagnosticHint != b.DiagnosticHint)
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
            if (!Visible || IsDisposed)
            {
                SnapAllToTargets();
                _pulseActive = false;
                return false;
            }

            bool navMoving = false;
            bool navDirty = false;
            bool devMoving = false;
            bool devDirty = false;
            bool pulseMoving = false;
            bool d;

            if (StepPixelSpring(_navHoverY, dt, out d)) navMoving = true;
            if (d) navDirty = true;
            if (StepPixelSpring(_navHoverH, dt, out d)) navMoving = true;
            if (d) navDirty = true;
            if (StepTween(_navHoverAlpha, dt, out d)) navMoving = true;
            if (d) navDirty = true;

            if (StepPixelSpring(_activeNavY, dt, out d)) navMoving = true;
            if (d) navDirty = true;
            if (StepTween(_activeNavAlpha, dt, out d)) navMoving = true;
            if (d) navDirty = true;

            if (StepUnitSpring(_navPressSpring, dt, out d)) navMoving = true;
            if (d) navDirty = true;
            if (_navPressSpring.IsSettled && _navPressSpring.Value <= 0.001f && _pressedNav < 0 && !_pressedPc)
            {
                _lastPressedNav = -1;
                _lastPressedPc = false;
            }

            if (StepPixelSpring(_devHoverY, dt, out d)) devMoving = true;
            if (d) devDirty = true;
            if (StepTween(_devHoverAlpha, dt, out d)) devMoving = true;
            if (d) devDirty = true;

            if (StepPixelSpring(_activeDevY, dt, out d)) devMoving = true;
            if (d) devDirty = true;
            if (StepTween(_activeDevAlpha, dt, out d)) devMoving = true;
            if (d) devDirty = true;

            if (StepUnitSpring(_devPressSpring, dt, out d)) devMoving = true;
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
                    pulseMoving = true;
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

            if (navDirty) Invalidate(NavAndPcRegion());
            if (devDirty) Invalidate(DeviceListViewport());

            return navMoving || devMoving || pulseMoving;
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

        private int BrandHeight() { return Theme.S(48); }
        private int NavStartY() { return BrandHeight() + Theme.S(4); }
        private int NavRowH() { return Theme.S(34); }
        private int NavGap() { return Theme.S(2); }
        private int NavBlockHeight() { return _navItems.Count * (NavRowH() + NavGap()); }
        private int DevicesHeaderY() { return NavStartY() + NavBlockHeight() + Theme.S(14); }
        private Rectangle PcRowRect() { return new Rectangle(Theme.S(10), DevicesHeaderY() + Theme.S(24), Width - Theme.S(20), Theme.S(32)); }
        private Rectangle NavAndPcRegion()
        {
            int top = BrandHeight();
            int bottom = PcRowRect().Bottom + Theme.S(2);
            int maxBottom = Math.Max(top, Height - Theme.S(44));
            if (bottom > maxBottom) bottom = maxBottom;
            return new Rectangle(0, top, Math.Max(0, Width - 1), Math.Max(0, bottom - top));
        }
        private Rectangle DeviceListViewport()
        {
            int top = PcRowRect().Bottom + Theme.S(2);
            int bottom = Height - Theme.S(44);
            return new Rectangle(0, top, Width - 1, Math.Max(0, bottom - top));
        }
        private Rectangle StatusBarRect() { return new Rectangle(0, Height - Theme.S(42), Width, Theme.S(42)); }
        private Rectangle StatusDotRect() { return new Rectangle(0, Height - Theme.S(42), Theme.S(29), Theme.S(42)); }
        private int DeviceRowH() { return Theme.S(32); }

        private int TotalInteractiveCount()
        {
            return _navItems.Count + 1 + _devices.Count;
        }

        private Rectangle NavRowRect(int index)
        {
            int step = NavRowH() + NavGap();
            return new Rectangle(Theme.S(10), NavStartY() + index * step, Width - Theme.S(20), NavRowH());
        }

        private Rectangle DeviceRowRect(int deviceIndex)
        {
            Rectangle vp = DeviceListViewport();
            int y = vp.Y + deviceIndex * DeviceRowH() - _scroll.ScrollOffset;
            int rightReserve = _scroll.IsScrollable ? Theme.S(14) : Theme.S(10);
            return new Rectangle(Theme.S(10), y, Width - Theme.S(10) - rightReserve, DeviceRowH());
        }

        private void EnsureDeviceVisible(int deviceIndex)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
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
                    StableId = "dev:" + (string.IsNullOrEmpty(capturedKey) ? i.ToString() : capturedKey),
                    Name = devName + " " + DeviceClassifier.ShortSpeed(port),
                    ControlTypeId = ControlType.ListItem.Id,
                    ClientBounds = vis,
                    IsSelected = capturedKey == _selectedDeviceKey,
                    IsOffscreen = false,
                    InvokeAction = delegate { ActivateDeviceByKey(capturedKey); }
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
            Rectangle vp = DeviceListViewport();
            _scroll.UpdateMetrics(_devices.Count * DeviceRowH() + Theme.S(8), vp.Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateDeviceScrollMetrics();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Rectangle vp = DeviceListViewport();
            if (vp.Contains(e.Location) && _scroll.HandleMouseWheel(e.Delta, DeviceRowH() * 2))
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

            bool navChanged = nextNav != _hoveredNav || nextPc != _hoveredPc;
            bool devChanged = nextDev != _hoveredDev;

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
                Invalidate(vp);
            }
            if (navChanged || devChanged)
            {
                Cursor = (nextNav >= 0 || nextPc || nextDev >= 0) ? Cursors.Hand : Cursors.Default;
                if (HasActiveMotion()) AnimationScheduler.Wake();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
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
            int x = Theme.S(10);
            int w = Width - Theme.S(20);
            int y = NavStartY();
            int rowH = NavRowH();
            int step = rowH + NavGap();
            for (int i = 0; i < _navItems.Count; i++)
            {
                var rect = new Rectangle(x, y + i * step, w, rowH);
                if (rect.Contains(pt)) return i;
            }
            return -1;
        }

        private int HitDeviceIndex(Point pt)
        {
            Rectangle vp = DeviceListViewport();
            if (!vp.Contains(pt)) return -1;
            int idx = (pt.Y - vp.Y + _scroll.ScrollOffset) / DeviceRowH();
            return idx >= 0 && idx < _devices.Count ? idx : -1;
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
            if (clip.Right >= Width - 1)
            {
                using (var rightPen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(rightPen, Width - 1, clip.Top, Width - 1, clip.Bottom);
                }
            }

            bool drawFocus = Focused && ShowFocusCues;
            Color hoverBase = Theme.IsDark ? Theme.RowHover : Theme.LerpColor(Theme.Chrome, Theme.Picked, 0.58f);

            // Brand header
            Rectangle brandRect = new Rectangle(0, 0, Width, BrandHeight());
            if (clip.IntersectsWith(brandRect))
            {
                int padX = Theme.S(14);
                float markS = Theme.Sf(20f);
                float markY = (BrandHeight() - markS) * 0.5f;
                using (GraphicsPath mp = Theme.CreateRoundedRect(new RectangleF(padX, markY, markS, markS), Theme.Sf(6f)))
                using (var mb = new SolidBrush(Color.FromArgb(255, 185, 21)))
                {
                    g.FillPath(mb, mp);
                }
                Icons.Draw(g, IconKind.LogoMark, new RectangleF(padX + Theme.Sf(3f), markY + Theme.Sf(3f), markS - Theme.Sf(6f), markS - Theme.Sf(6f)),
                    Color.FromArgb(26, 26, 28), Theme.Sf(1.4f));

                TextRenderer.DrawText(g, "电脑活动监控", Theme.FontAppTitle,
                    new Rectangle(padX + Theme.S(28), 0, Width - padX - Theme.S(36), BrandHeight()),
                    Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }

            // Primary Navigation & Local PC Section
            Rectangle navPcRect = NavAndPcRegion();
            if (clip.IntersectsWith(navPcRect))
            {
                int navX = Theme.S(10);
                int navW = Width - Theme.S(20);
                int navY = NavStartY();
                int rowH = NavRowH();
                int step = rowH + NavGap();

                GraphicsState navPillState = g.Save();
                try
                {
                    g.SetClip(navPcRect, CombineMode.Intersect);

                    // Shared spring-gliding hover pill across nav items and PC row
                    if (_navHoverAlpha.Value > 0.005f)
                    {
                        int ha = (int)Math.Round(255f * Clamp01(_navHoverAlpha.Value));
                        if (ha > 2)
                        {
                            var hoverRect = new RectangleF(navX, _navHoverY.Value, navW, _navHoverH.Value);
                            using (GraphicsPath hp = Theme.CreateRoundedRect(hoverRect, Theme.Sf(8f)))
                            using (var hb = new SolidBrush(Theme.WithAlpha(hoverBase, ha)))
                            {
                                g.FillPath(hb, hp);
                            }
                        }
                    }

                    // Spring-gliding active nav pill
                    RectangleF activeNavRect = RectangleF.Empty;
                    float activeNavAlpha = Clamp01(_activeNavAlpha.Value);
                    if (activeNavAlpha > 0.005f)
                    {
                        int aa = (int)Math.Round(255f * activeNavAlpha);
                        if (aa > 2)
                        {
                            float insetX = 0f;
                            float insetY = 0f;
                            if (_lastPressedNav == _selectedPage && string.IsNullOrEmpty(_selectedDeviceKey) && _navPressSpring.Value > 0.005f)
                            {
                                float p = Math.Max(0f, _navPressSpring.Value);
                                insetX = p * Theme.Sf(1.2f);
                                insetY = p * Theme.Sf(0.6f);
                            }
                            activeNavRect = new RectangleF(navX + insetX, _activeNavY.Value + insetY, navW - insetX * 2f, rowH - insetY * 2f);
                            using (GraphicsPath ap = Theme.CreateRoundedRect(activeNavRect, Theme.Sf(8f)))
                            using (var ab = new SolidBrush(Theme.WithAlpha(Theme.Picked, aa)))
                            {
                                g.FillPath(ab, ap);
                            }
                        }
                    }

                    // Subtle 1px inset tactile press tint for nav items and PC row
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
                            float insetX = Math.Max(0f, _navPressSpring.Value) * Theme.Sf(1.2f);
                            float insetY = Math.Max(0f, _navPressSpring.Value) * Theme.Sf(0.6f);
                            int pa = (int)Math.Round((Theme.IsDark ? 56f : 18f) * p);
                            if (pa > 1)
                            {
                                var pressRect = new RectangleF(pressTarget.X + insetX, pressTarget.Y + insetY, pressTarget.Width - insetX * 2f, pressTarget.Height - insetY * 2f);
                                using (GraphicsPath pp = Theme.CreateRoundedRect(pressRect, Theme.Sf(8f)))
                                using (var pb = new SolidBrush(Theme.WithAlpha(Color.Black, pa)))
                                {
                                    g.FillPath(pb, pp);
                                }
                            }
                        }
                    }

                    // Crisp 3px rounded vertical accent bar on active nav pill
                    if (activeNavRect.Width > 0f && activeNavRect.Height > 0f)
                    {
                        DrawVerticalAccentBar(g, activeNavRect, activeNavAlpha);
                    }
                }
                finally
                {
                    g.Restore(navPillState);
                }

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

                    Color iconInk = selected ? Theme.Accent : (hovered ? Theme.TextPrimary : Theme.TextSecondary);
                    Color textInk = selected ? Theme.TextPrimary : (hovered ? Theme.TextPrimary : Theme.TextSecondary);
                    float iconS = Theme.Sf(15f);
                    Icons.Draw(g, item.Icon, new RectangleF(rowRect.X + Theme.Sf(10f), rowRect.Y + (rowH - iconS) * 0.5f, iconS, iconS),
                        iconInk, Theme.Sf(1.45f));

                    int countW = 0;
                    if (!string.IsNullOrEmpty(item.CountText))
                    {
                        countW = TextRenderer.MeasureText(item.CountText, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(8);
                        TextRenderer.DrawText(g, item.CountText, Theme.FontMonoMicro,
                            new Rectangle(rowRect.Right - countW - Theme.S(6), rowRect.Y, countW, rowH),
                            selected ? Theme.TextPrimary : Theme.TextMuted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    }

                    int labelX = rowRect.X + Theme.S(32);
                    int labelW = Math.Max(Theme.S(40), rowRect.Right - labelX - countW - Theme.S(10));
                    TextRenderer.DrawText(g, item.Label, selected ? Theme.FontBodyMedium : Theme.FontBody,
                        new Rectangle(labelX, rowRect.Y, labelW, rowH), textInk,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                // Divider & Devices header
                int divY = DevicesHeaderY() - Theme.S(7);
                using (var sepPen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(sepPen, Theme.S(14), divY, Width - Theme.S(14), divY);
                }

                TextRenderer.DrawText(g, "设备", Theme.FontSmall,
                    new Rectangle(Theme.S(16), DevicesHeaderY(), Width - Theme.S(32), Theme.S(20)),
                    Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                // Fixed Local PC row
                Rectangle pcRect = PcRowRect();
                bool pcSelected = _selectedPage == 0 && string.IsNullOrEmpty(_selectedDeviceKey);
                if (drawFocus && _focusedIndex == _navItems.Count)
                {
                    DrawFocusRing(g, pcRect);
                }
                float pcIconS = Theme.Sf(14f);
                Icons.Draw(g, IconKind.PcWorkstation,
                    new RectangleF(pcRect.X + Theme.Sf(10f), pcRect.Y + (pcRect.Height - pcIconS) * 0.5f, pcIconS, pcIconS),
                    pcSelected ? Theme.Accent : (_hoveredPc ? Theme.TextPrimary : Theme.TextSecondary), Theme.Sf(1.4f));

                Color cpuInk = _cpuValue.HasValue ? Theme.PickThresholdColor(_cpuValue.Value) : Theme.TextMuted;
                if (_cpuValue.HasValue && _cpuValue.Value < 75.0) cpuInk = Theme.TextMuted;
                TextRenderer.DrawText(g, _cpuText, Theme.FontMonoMicro,
                    new Rectangle(pcRect.Right - Theme.S(44), pcRect.Y, Theme.S(36), pcRect.Height),
                    cpuInk, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                TextRenderer.DrawText(g, Environment.MachineName, Theme.FontBody,
                    new Rectangle(pcRect.X + Theme.S(31), pcRect.Y, Math.Max(Theme.S(40), pcRect.Width - Theme.S(76)), pcRect.Height),
                    Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }

            // Scrollable Connected USB Devices
            Rectangle vp = DeviceListViewport();
            if (vp.Width > 0 && vp.Height > 0 && clip.IntersectsWith(vp))
            {
                UpdateDeviceScrollMetrics();

                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(vp, CombineMode.Intersect);

                    int devRowH = DeviceRowH();
                    int first = Math.Max(0, _scroll.ScrollOffset / devRowH);
                    int last = Math.Min(_devices.Count - 1, (_scroll.ScrollOffset + vp.Height) / devRowH + 1);
                    int rightReserve = _scroll.IsScrollable ? Theme.S(14) : Theme.S(10);
                    int devX = Theme.S(10);
                    int devW = Width - Theme.S(10) - rightReserve;

                    // Clipped spring-gliding device hover pill
                    if (_devices.Count > 0 && _devHoverAlpha.Value > 0.005f)
                    {
                        int ha = (int)Math.Round(255f * Clamp01(_devHoverAlpha.Value));
                        if (ha > 2)
                        {
                            float hy = vp.Y + _devHoverY.Value - _scroll.ScrollOffset;
                            var dHoverRect = new RectangleF(devX, hy, devW, devRowH);
                            if (dHoverRect.Bottom > vp.Top && dHoverRect.Top < vp.Bottom)
                            {
                                using (GraphicsPath hp = Theme.CreateRoundedRect(dHoverRect, Theme.Sf(8f)))
                                using (var hb = new SolidBrush(Theme.WithAlpha(hoverBase, ha)))
                                {
                                    g.FillPath(hb, hp);
                                }
                            }
                        }
                    }

                    // Clipped spring-gliding active USB device pill
                    RectangleF activeDevRect = RectangleF.Empty;
                    float activeDevAlpha = Clamp01(_activeDevAlpha.Value);
                    if (_devices.Count > 0 && activeDevAlpha > 0.005f)
                    {
                        int aa = (int)Math.Round(255f * activeDevAlpha);
                        if (aa > 2)
                        {
                            float ay = vp.Y + _activeDevY.Value - _scroll.ScrollOffset;
                            float insetX = 0f;
                            float insetY = 0f;
                            if (_lastPressedDev >= 0 && _lastPressedDev < _devices.Count
                                && _devices[_lastPressedDev].Key == _selectedDeviceKey
                                && _devPressSpring.Value > 0.005f)
                            {
                                float p = Math.Max(0f, _devPressSpring.Value);
                                insetX = p * Theme.Sf(1.2f);
                                insetY = p * Theme.Sf(0.6f);
                            }
                            var candidate = new RectangleF(devX + insetX, ay + insetY, devW - insetX * 2f, devRowH - insetY * 2f);
                            if (candidate.Bottom > vp.Top && candidate.Top < vp.Bottom)
                            {
                                activeDevRect = candidate;
                                using (GraphicsPath ap = Theme.CreateRoundedRect(activeDevRect, Theme.Sf(8f)))
                                using (var ab = new SolidBrush(Theme.WithAlpha(Theme.SelectedRow, aa)))
                                {
                                    g.FillPath(ab, ap);
                                }
                            }
                        }
                    }

                    // Subtle 1px inset tactile press tint for device rows
                    if (_devPressSpring.Value > 0.005f && _lastPressedDev >= 0 && _lastPressedDev < _devices.Count)
                    {
                        float p = Clamp01(_devPressSpring.Value);
                        float insetX = Math.Max(0f, _devPressSpring.Value) * Theme.Sf(1.2f);
                        float insetY = Math.Max(0f, _devPressSpring.Value) * Theme.Sf(0.6f);
                        int pa = (int)Math.Round((Theme.IsDark ? 56f : 18f) * p);
                        if (pa > 1)
                        {
                            float py = vp.Y + _lastPressedDev * devRowH - _scroll.ScrollOffset;
                            var dPressRect = new RectangleF(devX + insetX, py + insetY, devW - insetX * 2f, devRowH - insetY * 2f);
                            if (dPressRect.Bottom > vp.Top && dPressRect.Top < vp.Bottom)
                            {
                                using (GraphicsPath pp = Theme.CreateRoundedRect(dPressRect, Theme.Sf(8f)))
                                using (var pb = new SolidBrush(Theme.WithAlpha(Color.Black, pa)))
                                {
                                    g.FillPath(pb, pp);
                                }
                            }
                        }
                    }

                    // Crisp 3px rounded vertical accent bar on active USB device row
                    if (activeDevRect.Width > 0f && activeDevRect.Height > 0f)
                    {
                        DrawVerticalAccentBar(g, activeDevRect, activeDevAlpha);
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
                        float dIconS = Theme.Sf(14f);
                        Icons.Draw(g, devIcon, new RectangleF(dRect.X + Theme.Sf(10f), dRect.Y + (devRowH - dIconS) * 0.5f, dIconS, dIconS),
                            dIconInk, Theme.Sf(1.4f));

                        string spd = DeviceClassifier.ShortSpeed(port);
                        Color spdInk = hasWarning ? Theme.Amber : Theme.TextMuted;
                        int spdW = Theme.S(38);
                        TextRenderer.DrawText(g, spd, Theme.FontMonoMicro,
                            new Rectangle(dRect.Right - spdW - Theme.S(8), dRect.Y, spdW, devRowH),
                            spdInk, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                        TextRenderer.DrawText(g, port.Device ?? "USB 设备", selected ? Theme.FontBodyMedium : Theme.FontBody,
                            new Rectangle(dRect.X + Theme.S(31), dRect.Y, Math.Max(Theme.S(40), dRect.Width - Theme.S(78)), devRowH),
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

            // Bottom live status strip
            if (clip.IntersectsWith(sb))
            {
                DrawStatusBar(g, sb, Rectangle.Empty);
            }
        }

        private static void DrawVerticalAccentBar(Graphics g, RectangleF pillRect, float alpha)
        {
            int a = (int)Math.Round(255f * Clamp01(alpha));
            if (a <= 2) return;
            float barW = Theme.Sf(3f);
            float insetY = Theme.Sf(8f);
            float barH = Math.Max(Theme.Sf(6f), pillRect.Height - insetY * 2f);
            float barY = pillRect.Y + (pillRect.Height - barH) * 0.5f;
            var barRect = new RectangleF(pillRect.X, barY, barW, barH);
            using (GraphicsPath bp = Theme.CreateRoundedRect(barRect, barW * 0.5f))
            using (var bb = new SolidBrush(Theme.WithAlpha(Theme.Accent, a)))
            {
                g.FillPath(bb, bp);
            }
        }

        private static void DrawFocusRing(Graphics g, Rectangle rect)
        {
            var focusRect = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f);
            using (GraphicsPath fp = Theme.CreateRoundedRect(focusRect, Theme.Sf(8f)))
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

            Color dotColor = _statusTone == StatusPillControl.StatusTone.Live ? Theme.Emerald
                : (_statusTone == StatusPillControl.StatusTone.Error ? Theme.Red : Theme.Amber);
            float dotCx = Theme.Sf(18f);
            float dotCy = sb.Y + sb.Height * 0.5f;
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
                        g.DrawEllipse(rp, dotCx - ringR, dotCy - ringR, ringR * 2f, ringR * 2f);
                    }
                }
            }
            using (var db = new SolidBrush(dotColor))
            {
                g.FillEllipse(db, dotCx - dotR, dotCy - dotR, dotR * 2f, dotR * 2f);
            }

            if (clip.IsEmpty || clip.Right > Theme.S(29))
            {
                TextRenderer.DrawText(g, _statusLabel, Theme.FontSmall,
                    new Rectangle(Theme.S(30), sb.Y, Math.Max(Theme.S(40), Width - 1 - Theme.S(40)), sb.Height),
                    Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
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
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }
}
