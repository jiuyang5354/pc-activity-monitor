using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class SpatialOverviewView : Control, IAnimatable
    {
        private sealed class DeviceCardSlot
        {
            public Rectangle Bounds;
            public UsbPort Port;
            public bool IsMoreCard;
            public string MoreLabel;
            public bool LeftSide;
            public PointF WireStart;
            public PointF WireC1;
            public PointF WireC2;
            public PointF WireEnd;
            public bool IsSlow;
            public bool HasDiagnostic;
        }

        private sealed class ProcessHitRow
        {
            public Rectangle Bounds;
            public string Key;
        }

        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly TelemetryCardControl _cpuCard = new TelemetryCardControl
        {
            Title = "CPU 占用",
            Icon = IconKind.Cpu,
            BarChartMode = true,
            ShowBar = false
        };
        private readonly TelemetryCardControl _diskCard = new TelemetryCardControl
        {
            Title = "磁盘吞吐",
            Icon = IconKind.Disk,
            DualSeries = true,
            PrimarySeriesLabel = "读",
            SecondarySeriesLabel = "写"
        };

        private const float WireTravelDuration = 1.60f;
        private const float WirePauseDuration = 0.45f;
        private const float WireCycleDuration = WireTravelDuration + WirePauseDuration;
        private const float WirePulseLength = 0.32f;
        private const float HotplugBeamDuration = 0.90f;
        private const float EntranceStagger = 0.035f;
        private const float EntranceDuration = 0.220f;

        private readonly SpringValue _cpuRing = SpringValue.Smooth(0f);
        private readonly SpringValue _memRing = SpringValue.Smooth(0f);
        private readonly SpringValue _usbRing = SpringValue.Smooth(0f);
        private readonly TweenValue[] _procBarTweens = new TweenValue[8];
        private readonly SpringValue _procHoverY = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _procHoverAlpha = new TweenValue(0f, 0.12f, CubicBezier.EaseOutStrong);
        private readonly SpringValue _evHoverY = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _evHoverAlpha = new TweenValue(0f, 0.12f, CubicBezier.EaseOutStrong);
        private readonly SpringValue _slotPressScale = SpringValue.ButtonTactile(1f);
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly GridBeamField _gridBeam = new GridBeamField();
        private readonly PulseWaveList _pulses = new PulseWaveList();
        private readonly KippeFoldProgressLine _workstationFold = new KippeFoldProgressLine();
        private readonly RollingNumberAnimator[] _kpiRollers = new RollingNumberAnimator[4];
        private readonly Bitmap[] _deviceFaces = new Bitmap[8];
        private readonly int[] _faceStates = new int[8];
        private readonly bool[] _faceDirty = new bool[8];
        private readonly Rectangle[] _kpiCells = new Rectangle[4];
        private readonly List<Rectangle> _evRowBounds = new List<Rectangle>();
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        private readonly List<UsbPort> _connectedPorts = new List<UsbPort>();
        private readonly List<DeviceCardSlot> _slots = new List<DeviceCardSlot>();
        private readonly List<ProcessSample> _topProcesses = new List<ProcessSample>();
        private readonly List<ProcessHitRow> _procRows = new List<ProcessHitRow>();
        private readonly List<TimelineEntry> _recentEvents = new List<TimelineEntry>();

        private Rectangle _kpiStripBounds;
        private Rectangle _mapFrameBounds;
        private Rectangle _pcBounds;
        private Rectangle _ringsCardBounds;
        private Rectangle _procCardBounds;
        private Rectangle _eventsCardBounds;
        private Rectangle _procMoreBounds;
        private Rectangle _eventsMoreBounds;

        private int _stageW;
        private int _layoutScrollOffset;
        private int _contentX;
        private int _contentW;
        private int _kpiStripHeight;
        private int _mapTopUnscrolled;
        private int _mapHeight = 348;
        private bool _narrowMap;
        private bool _kpiTwoByTwo;
        private PointF _narrowBusHub;
        private int _pcCaptionX;
        private int _pcCaptionW;
        private string _pcStatsLine1 = "";
        private string _pcStatsLine2 = "";

        private double[] _cpuHistArr = new double[0];
        private double[] _gpuHistArr = new double[0];
        private double[] _memHistArr = new double[0];
        private double[] _netDownHistArr = new double[0];

        private HardwareSensorSnapshot _sensors;
        private AlertPolicy _alertPolicy;
        private int _totalPorts;
        private int _connectedUsbCount;
        private int _connectedBtCount;
        private int _processCount;
        private int _tcpCount;
        private int _udpCount;
        private int _networkTables;
        private double? _cpuPercent;
        private double? _cpuFreqGhz;
        private double? _cpuTempC;
        private double? _memPercent;
        private double? _gpuPercent;
        private double? _gpuTempC;
        private double? _gpuPowerW;
        private double? _gpuVramPct;
        private double? _diskTempC;
        private double _netDownBps;
        private double _netUpBps;
        private int? _batteryPercent;
        private bool _batteryCharging;
        private bool _hasBattery;
        private string _memSummary = "";
        private string _selectedDeviceKey;
        private int _hoveredKpi = -1;
        private int _hoveredSlot = -1;
        private int _focusedSlot = -1;
        private int _pressedSlot = -1;
        private int _pressAnimSlot = -1;
        private int _hoveredProcRow = -1;
        private bool _procHoverHasPos;
        private int _hoveredEvRow = -1;
        private bool _evHoverHasPos;
        private bool _hoveredProcMore;
        private bool _hoveredEventsMore;
        private float _wirePulsePhase;
        private float _wireCycleTime;
        private bool _wireWasDrawingBeam;
        private float _ambientClock;
        private float _ambientRedrawAccum;
        private Bitmap _mapLayer, _kpiLayer, _headerBadges, _screenLayer;
        private bool _mapLayerDirty = true, _kpiLayerDirty = true, _badgeLayerDirty = true, _screenLayerDirty = true;
        private int _layerHoveredKpi = -2;
        private Bitmap _ringFace, _ringValues;
        private bool _ringFaceDirty = true, _ringValuesDirty = true;
        private float _drawnCpuRing, _drawnMemRing, _drawnUsbRing;
        private int _ringInsightWidth;
        private Bitmap _procFace, _procHoverFace, _eventFace, _eventHoverFace;
        private bool _procFaceDirty = true, _procHoverFaceDirty = true, _eventFaceDirty = true, _eventHoverFaceDirty = true;
        private Bitmap _dotTileBmp;
        private readonly List<Rectangle> _canvasGaps = new List<Rectangle>(24);
        private Region _paintRegion;
        private Color _dotTileColor;
        private float _dotTileDpi;
        private string _hotplugBeamKey;
        private float _hotplugBeamElapsed;
        private bool _hotplugBeamActive;
        private bool _entranceStarted;
        private bool _entranceActive;
        private float _entranceElapsed;
        private int _entranceSlotCount;
        private bool _isLive;

        public event EventHandler<UsbPort> DeviceClicked;
        public event EventHandler PcClicked;
        public event EventHandler OpenHardwareRequested;
        public event EventHandler OpenUsbRequested;
        public event EventHandler<string> ProcessClicked;
        public event EventHandler OpenProcessesRequested;
        public event EventHandler OpenActivityRequested;

        public SpatialOverviewView()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "空间工作站总览";
            BackColor = Theme.Canvas;
            _uiaRoot = new UiaHostRoot(this, "空间工作站总览", ControlType.Group.Id, BuildUiaNodes);

            Controls.Add(_cpuCard);
            Controls.Add(_diskCard);

            for (int i = 0; i < _procBarTweens.Length; i++)
            {
                _procBarTweens[i] = new TweenValue(0f, 0.22f, CubicBezier.EaseTweenly);
            }
            for (int i = 0; i < _kpiRollers.Length; i++)
            {
                _kpiRollers[i] = new RollingNumberAnimator();
                _kpiRollers[i].Snap("—");
            }

            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                BackColor = Theme.Canvas;
                _mapLayerDirty = _kpiLayerDirty = _badgeLayerDirty = _screenLayerDirty = true;
                _ringFaceDirty = _ringValuesDirty = true;
                _procFaceDirty = _procHoverFaceDirty = _eventFaceDirty = _eventHoverFaceDirty = true;
                for (int i = 0; i < _faceDirty.Length; i++) _faceDirty[i] = true;
                LayoutStage();
                if (_hoveredProcRow >= 0 && _hoveredProcRow < _procRows.Count)
                {
                    _procHoverY.Snap(_procRows[_hoveredProcRow].Bounds.Y - _procCardBounds.Y);
                }
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public string SelectedDeviceKey
        {
            get { return _selectedDeviceKey; }
            set
            {
                if (_selectedDeviceKey == value) return;
                bool wasActive = HasActiveWireSlot();
                _selectedDeviceKey = value;
                bool nowActive = HasActiveWireSlot();
                if (nowActive)
                {
                    if (!wasActive)
                    {
                        _wireCycleTime = 0f;
                        _wirePulsePhase = 0f;
                        _wireWasDrawingBeam = false;
                    }
                    AnimationScheduler.Wake();
                }
                else
                {
                    _wireCycleTime = 0f;
                    _wirePulsePhase = 0f;
                    _wireWasDrawingBeam = false;
                }
                Invalidate();
            }
        }

        public void TriggerHotplugBeam(string deviceKey)
        {
            if (IsDisposed || string.IsNullOrEmpty(deviceKey)) return;
            _hotplugBeamKey = deviceKey;
            _hotplugBeamElapsed = 0f;
            _hotplugBeamActive = true;
            _gridBeam.TriggerBurst(1.35f);
            AnimationScheduler.Wake();
            InvalidateMapArea();
        }

        public void PlayEntrance()
        {
            if (IsDisposed) return;
            _entranceStarted = true;
            _entranceActive = true;
            _entranceElapsed = 0f;
            _entranceSlotCount = Math.Max(4, _slots.Count);
            _gridBeam.TriggerBurst(1.25f);
            _cpuCard.TriggerScanSweep();
            _diskCard.TriggerScanSweep();
            AnimationScheduler.Wake();
            Invalidate();
        }

        public void TriggerTelemetryPulse()
        {
            if (IsDisposed) return;
            _gridBeam.TriggerBurst(1.30f);
            _cpuCard.TriggerScanSweep();
            _diskCard.TriggerScanSweep();
            if (!_pcBounds.IsEmpty)
            {
                _pulses.Spawn(_pcBounds.X + _pcBounds.Width * 0.5f, _pcBounds.Y + _pcBounds.Height * 0.5f,
                    Math.Max(Theme.Sf(140f), _mapFrameBounds.Width * 0.35f), Theme.Accent, 0.68f);
            }
            AnimationScheduler.Wake();
            Invalidate();
        }

        public void SetLive(bool live)
        {
            if (_isLive == live) return;
            _isLive = live;
            _workstationFold.SetPaused(!live, live ? 0.78f : 0.58f);
            _screenLayerDirty = true;
            AnimationScheduler.Wake();
            Invalidate();
        }

        public void UpdateData(
            ActivitySnapshot activity,
            UsbSnapshot usb,
            List<ProcessSample> topProcesses,
            List<TimelineEntry> recentEvents,
            double[] cpuArr,
            double[] readArr,
            double[] writeArr,
            string[] timeArr,
            double netDownBps = 0.0,
            double netUpBps = 0.0,
            double[] memArr = null,
            double[] netDownArr = null,
            HardwareSensorSnapshot sensors = null,
            BluetoothSnapshot bluetooth = null,
            AlertPolicy alertPolicy = null,
            double[] gpuArr = null)
        {
            _netDownBps = (netDownBps > 0.0 && !double.IsNaN(netDownBps) && !double.IsInfinity(netDownBps)) ? netDownBps : 0.0;
            _netUpBps = (netUpBps > 0.0 && !double.IsNaN(netUpBps) && !double.IsInfinity(netUpBps)) ? netUpBps : 0.0;
            _cpuHistArr = cpuArr ?? new double[0];
            _gpuHistArr = gpuArr ?? new double[0];
            _memHistArr = memArr ?? new double[0];
            _netDownHistArr = netDownArr ?? new double[0];
            _sensors = sensors;
            _alertPolicy = alertPolicy;

            _connectedPorts.Clear();
            _connectedUsbCount = 0;
            _connectedBtCount = 0;
            if (usb != null && usb.Ports != null)
            {
                _totalPorts = usb.Ports.Count;
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (usb.Ports[i] != null && usb.Ports[i].Connected)
                    {
                        _connectedPorts.Add(usb.Ports[i]);
                        _connectedUsbCount++;
                    }
                }
            }
            else
            {
                _totalPorts = 0;
            }

            if (bluetooth != null && bluetooth.Devices != null)
            {
                for (int i = 0; i < bluetooth.Devices.Count; i++)
                {
                    BluetoothPeripheralInfo bt = bluetooth.Devices[i];
                    if (bt != null && bt.IsConnected)
                    {
                        _connectedPorts.Add(bt.ToDisplayPort());
                        _connectedBtCount++;
                    }
                }
            }

            // Prioritize wireless battery peripherals & user devices before generic hubs
            if (_connectedPorts.Count > 1)
            {
                _connectedPorts.Sort(delegate(UsbPort a, UsbPort b)
                {
                    int rankA = DevicePriority(a);
                    int rankB = DevicePriority(b);
                    int cmp = rankA.CompareTo(rankB);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.Device, b.Device, StringComparison.CurrentCultureIgnoreCase);
                });
            }

            double[] safeCpuArr = cpuArr ?? new double[0];
            double[] safeReadArr = readArr ?? new double[0];
            double[] safeWriteArr = writeArr ?? new double[0];
            string[] safeTimeArr = timeArr ?? new string[0];

            if (activity != null)
            {
                _processCount = activity.Processes != null ? activity.Processes.Count : 0;
                _tcpCount = activity.TcpCount;
                _udpCount = activity.UdpCount;
                _networkTables = activity.NetworkTables;
                _cpuPercent = activity.Cpu;
                _memPercent = activity.Memory;
                _gpuPercent = activity.GpuPercent;
                _batteryPercent = activity.BatteryPercent;
                _batteryCharging = activity.BatteryCharging;
                _hasBattery = activity.HasBattery;

                if (activity.MemoryUsedBytes.HasValue && activity.MemoryTotalBytes.HasValue)
                    _memSummary = ShortGigabytes(activity.MemoryUsedBytes.Value) + "/" + ShortGigabytes(activity.MemoryTotalBytes.Value);
                else
                    _memSummary = "";

                double maxCpu = 0.0;
                for (int i = 0; i < safeCpuArr.Length; i++) if (safeCpuArr[i] > maxCpu) maxCpu = safeCpuArr[i];
                string cpuSub = safeCpuArr.Length > 1
                    ? "峰值 " + maxCpu.ToString("0.0") + "% | 最近 " + safeCpuArr.Length + " 次采样"
                    : "正在计算处理器基准";
                _cpuCard.UpdateSingle(FormatPercent(activity.Cpu), cpuSub, activity.Cpu, safeCpuArr, safeTimeArr,
                    v => v.ToString("0.0") + "%");

                double maxRead = 0.0;
                double maxWrite = 0.0;
                for (int i = 0; i < safeReadArr.Length; i++) if (safeReadArr[i] > maxRead) maxRead = safeReadArr[i];
                for (int i = 0; i < safeWriteArr.Length; i++) if (safeWriteArr[i] > maxWrite) maxWrite = safeWriteArr[i];
                string diskText = FormatRate(activity.DiskRead) + " / " + FormatRate(activity.DiskWrite);
                string diskSub = activity.DiskRead.HasValue
                    ? "读峰值 " + FormatBytes(maxRead) + "/s | 写峰值 " + FormatBytes(maxWrite) + "/s"
                    : "等待物理磁盘计数器";
                _diskCard.UpdateDual(diskText, diskSub, safeReadArr, safeWriteArr, safeTimeArr,
                    (r, w) => FormatBytes(r) + "/s / " + FormatBytes(w) + "/s");
            }

            _topProcesses.Clear();
            if (topProcesses != null)
            {
                int limit = Math.Min(8, topProcesses.Count);
                for (int i = 0; i < limit; i++) _topProcesses.Add(topProcesses[i]);
            }

            double maxProcCpu = 1.0;
            for (int i = 0; i < _topProcesses.Count; i++)
            {
                double c = _topProcesses[i].Cpu ?? 0.0;
                if (c > maxProcCpu) maxProcCpu = c;
            }
            for (int i = 0; i < _procBarTweens.Length; i++)
            {
                float targetFrac = 0f;
                if (i < _topProcesses.Count)
                {
                    double c = _topProcesses[i].Cpu ?? 0.0;
                    targetFrac = (float)Math.Max(0.0, Math.Min(1.0, c / maxProcCpu));
                }
                if (Math.Abs(_procBarTweens[i].Target - targetFrac) > 0.002f)
                {
                    _procBarTweens[i].AnimateTo(targetFrac, 0.22f, CubicBezier.EaseTweenly);
                }
            }

            _recentEvents.Clear();
            if (recentEvents != null)
            {
                int limit = Math.Min(7, recentEvents.Count);
                for (int i = 0; i < limit; i++) _recentEvents.Add(recentEvents[i]);
            }

            _cpuFreqGhz = _sensors != null ? _sensors.CpuFreqGhz : (double?)null;
            _cpuTempC = _sensors != null ? _sensors.CpuTempC : (double?)null;
            _gpuTempC = _sensors != null ? _sensors.GpuTempC : (double?)null;
            _gpuPowerW = _sensors != null ? _sensors.GpuPowerWatts : (double?)null;
            _gpuVramPct = _sensors != null ? _sensors.GpuVramPercent : (double?)null;
            _diskTempC = _sensors != null ? _sensors.DiskTempC : (double?)null;
            if (_sensors != null && _sensors.GpuUsagePercent.HasValue)
            {
                _gpuPercent = _sensors.GpuUsagePercent;
            }

            float targetCpu = _cpuPercent.HasValue ? (float)Math.Max(0.0, Math.Min(1.0, _cpuPercent.Value / 100.0)) : 0f;
            float targetMem = _memPercent.HasValue ? (float)Math.Max(0.0, Math.Min(1.0, _memPercent.Value / 100.0)) : 0f;
            float targetUsb = _totalPorts > 0 ? Math.Max(0f, Math.Min(1f, _connectedUsbCount / (float)_totalPorts)) : (_connectedPorts.Count > 0 ? 1f : 0f);

            bool ringsNeedWake = Math.Abs(_cpuRing.Target - targetCpu) > 0.001f
                || Math.Abs(_memRing.Target - targetMem) > 0.001f
                || Math.Abs(_usbRing.Target - targetUsb) > 0.001f;

            _cpuRing.Target = targetCpu;
            _memRing.Target = targetMem;
            _usbRing.Target = targetUsb;

            string gpuMainVal = _gpuPercent.HasValue
                ? FormatPercent(_gpuPercent)
                : (_gpuTempC.HasValue ? (_gpuTempC.Value.ToString("0") + "°C") : "—");
            _kpiRollers[0].SetValue(FormatPercent(_cpuPercent), 0);
            _kpiRollers[1].SetValue(gpuMainVal, 0);
            _kpiRollers[2].SetValue(FormatPercent(_memPercent), 0);
            _kpiRollers[3].SetValue("↓ " + FormatShortRate(_netDownBps), 0);

            if (ringsNeedWake)
            {
                _gridBeam.TriggerBurst(0.42f);
            }

            _kpiLayerDirty = _badgeLayerDirty = true;
            _ringFaceDirty = _ringValuesDirty = true;
            _procFaceDirty = _procHoverFaceDirty = _eventFaceDirty = _eventHoverFaceDirty = true;
            for (int i = 0; i < _faceDirty.Length; i++) _faceDirty[i] = true;
            LayoutStage();
            TryStartEntrance();

            AnimationScheduler.Wake();
            Invalidate();
        }

        private void TryStartEntrance()
        {
            if (!_entranceStarted && _slots.Count > 0)
            {
                _entranceStarted = true;
                _entranceActive = true;
                _entranceElapsed = 0f;
                _entranceSlotCount = _slots.Count;
            }
        }

        private float GetSlotEntranceProgress(int slotIndex)
        {
            if (!_entranceActive) return 1f;
            float localT = (_entranceElapsed - slotIndex * EntranceStagger) / EntranceDuration;
            if (localT <= 0f) return 0f;
            if (localT >= 1f) return 1f;
            return CubicBezier.EaseOutStrong(localT);
        }

        private void InvalidateMapArea()
        {
            int visBottom = Math.Min(Height, _mapHeight - _scroll.ScrollOffset);
            if (visBottom > 0 && Width > 0)
            {
                Invalidate(new Rectangle(0, 0, Width, visBottom));
            }
        }

        private void UpdateProcHoverHighlight(int nextProc)
        {
            if (nextProc >= 0 && nextProc < _procRows.Count)
            {
                float targetRelY = _procRows[nextProc].Bounds.Y - _procCardBounds.Y;
                if (!_procHoverHasPos || _procHoverAlpha.Value <= 0.02f)
                {
                    _procHoverY.Snap(targetRelY);
                    _procHoverHasPos = true;
                }
                else
                {
                    _procHoverY.Target = targetRelY;
                }
                if (Math.Abs(_procHoverAlpha.Target - 1f) > 0.001f)
                {
                    _procHoverAlpha.AnimateTo(1f, 0.12f, CubicBezier.EaseOutStrong);
                }
                AnimationScheduler.Wake();
            }
            else
            {
                if (_procHoverAlpha.Target > 0f)
                {
                    _procHoverAlpha.AnimateTo(0f, 0.12f, CubicBezier.EaseOutStrong);
                    AnimationScheduler.Wake();
                }
            }
        }

        private void UpdateEvHoverHighlight(int nextEv)
        {
            if (nextEv >= 0 && nextEv < _evRowBounds.Count)
            {
                float targetRelY = _evRowBounds[nextEv].Y - _eventsCardBounds.Y;
                if (!_evHoverHasPos || _evHoverAlpha.Value <= 0.02f)
                {
                    _evHoverY.Snap(targetRelY);
                    _evHoverHasPos = true;
                }
                else
                {
                    _evHoverY.Target = targetRelY;
                }
                if (Math.Abs(_evHoverAlpha.Target - 1f) > 0.001f)
                {
                    _evHoverAlpha.AnimateTo(1f, 0.12f, CubicBezier.EaseOutStrong);
                }
                AnimationScheduler.Wake();
            }
            else
            {
                if (_evHoverAlpha.Target > 0f)
                {
                    _evHoverAlpha.AnimateTo(0f, 0.12f, CubicBezier.EaseOutStrong);
                    AnimationScheduler.Wake();
                }
            }
        }

        private static int DevicePriority(UsbPort port)
        {
            if (port != null && port.IsBluetooth)
            {
                return port.BatteryPercent.HasValue ? 0 : 2;
            }
            IconKind kind = DeviceClassifier.Classify(port);
            if (kind == IconKind.Storage) return 1;
            if (kind == IconKind.Mouse || kind == IconKind.Keyboard) return 1;
            if (kind == IconKind.Audio || kind == IconKind.Camera) return 2;
            if (kind == IconKind.Wireless) return 3;
            if (kind == IconKind.Usb) return 4;
            return 5; // Hub last
        }

        private bool HasActiveWireSlot()
        {
            if (_hoveredSlot >= 0 && _hoveredSlot < _slots.Count && !_slots[_hoveredSlot].IsMoreCard && _slots[_hoveredSlot].Port != null)
                return true;
            if (!string.IsNullOrEmpty(_selectedDeviceKey))
            {
                for (int i = 0; i < _slots.Count; i++)
                {
                    if (!_slots[i].IsMoreCard && _slots[i].Port != null && _slots[i].Port.Key == _selectedDeviceKey)
                        return true;
                }
            }
            return false;
        }

        public bool Advance(float dt)
        {
            if (!AnimationScheduler.CanAnimate(this)) return false;
            if (_scroll.StepWheel(dt))
            {
                ApplyScrollOffset();
                Invalidate();
            }

            // 0. Always-alive observability kinetic clock + GridBeam (#18024) + Pointer Spotlight (#47560/#1652)
            _ambientClock += dt;
            if (_ambientClock > 3600f) _ambientClock -= 3600f;
            _gridBeam.Step(dt);
            Rectangle oldSpot = _spotlight.PaintBounds;
            bool spotMoved = _spotlight.Step(dt);
            bool pulseMoved = _pulses.Step(dt);
            bool foldMoved = _workstationFold.Step(dt);
            if (foldMoved) InvalidateMapArea();
            bool kpiRolling = false;
            for (int i = 0; i < _kpiRollers.Length; i++)
            {
                if (_kpiRollers[i].Step(dt)) kpiRolling = true;
            }

            // 1. Resource rings
            bool r1 = _cpuRing.Step(dt);
            bool r2 = _memRing.Step(dt);
            bool r3 = _usbRing.Step(dt);

            // 2. Staggered peripheral card entrance
            bool entranceMoving = false;
            if (_entranceActive)
            {
                _entranceElapsed += dt;
                int count = Math.Max(1, Math.Max(_entranceSlotCount, _slots.Count));
                float totalDur = (count - 1) * EntranceStagger + EntranceDuration;
                if (_entranceElapsed >= totalDur)
                {
                    _entranceElapsed = totalDur;
                    _entranceActive = false;
                }
                else
                {
                    entranceMoving = true;
                }
            }

            // 3. Tactile press spring on peripheral cards
            bool pressMoving = _slotPressScale.Step(dt);
            if (!pressMoving && _pressedSlot < 0 && Math.Abs(_slotPressScale.Value - 1f) < 0.001f)
            {
                _pressAnimSlot = -1;
            }

            // 4. Process bar width tweens and hover glides
            bool procMoving = false;
            for (int i = 0; i < _procBarTweens.Length; i++)
            {
                if (_procBarTweens[i].Step(dt)) procMoving = true;
            }
            if (_procHoverY.Step(dt)) procMoving = true;
            bool phAMov = _procHoverAlpha.Step(dt);
            if (phAMov) procMoving = true;
            if (!phAMov && _procHoverAlpha.Value <= 0.001f && _hoveredProcRow < 0)
            {
                _procHoverHasPos = false;
            }
            bool evMoving = _evHoverY.Step(dt);
            bool evAMov = _evHoverAlpha.Step(dt);
            if (evAMov) evMoving = true;
            if (!evAMov && _evHoverAlpha.Value <= 0.001f && _hoveredEvRow < 0)
            {
                _evHoverHasPos = false;
            }

            // 5. One-shot 900ms hotplug arrival beam
            bool hotplugMoving = false;
            if (_hotplugBeamActive)
            {
                _hotplugBeamElapsed += dt;
                if (_hotplugBeamElapsed >= HotplugBeamDuration)
                {
                    _hotplugBeamElapsed = HotplugBeamDuration;
                    _hotplugBeamActive = false;
                    _hotplugBeamKey = null;
                }
                else
                {
                    hotplugMoving = true;
                }
            }

            // 6. Active/Hovered Bezier animated beam (1.6s travel + 0.45s quiet pause)
            bool wirePulse = HasActiveWireSlot();
            bool activeWireMoving = false;
            if (wirePulse)
            {
                _wireCycleTime += dt;
                if (_wireCycleTime >= WireCycleDuration)
                    _wireCycleTime -= WireCycleDuration;

                bool drawingNow = _wireCycleTime <= WireTravelDuration;
                if (drawingNow)
                {
                    _wirePulsePhase = _wireCycleTime / WireTravelDuration;
                    activeWireMoving = true;
                }
                else if (_wireWasDrawingBeam)
                {
                    _wirePulsePhase = 1f;
                    activeWireMoving = true;
                }
                _wireWasDrawingBeam = drawingNow;
            }
            else if (_wireWasDrawingBeam || _wireCycleTime > 0f)
            {
                _wireCycleTime = 0f;
                _wirePulsePhase = 0f;
                _wireWasDrawingBeam = false;
                activeWireMoving = true;
            }

            bool burstActive = _gridBeam.BurstStrength > 0.05f;
            float ambientInterval = burstActive ? 0.033f : 0.050f;
            _ambientRedrawAccum += dt;
            bool ambientDue = _ambientRedrawAccum >= ambientInterval;
            if (ambientDue) _ambientRedrawAccum = 0f;

            if (pulseMoved)
            {
                _ambientRedrawAccum = 0f;
                Invalidate();
            }
            else
            {
                if (spotMoved)
                {
                    InvalidateVisible(oldSpot);
                    InvalidateVisible(_spotlight.PaintBounds);
                }
                if (entranceMoving || pressMoving || hotplugMoving || activeWireMoving) InvalidateMapArea();
                if (r1 || r2 || r3) InvalidateVisible(_ringsCardBounds);
                if (procMoving) InvalidateVisible(_procCardBounds);
                if (evMoving) InvalidateVisible(_eventsCardBounds);
                if (kpiRolling) InvalidateVisible(_kpiStripBounds);
                // Throttle always-on decorative traces/beams/waveforms to ~20-30 FPS instead of
                // repainting the full 4K GDI+ canvas at 165 FPS and saturating a CPU core.
                if (ambientDue)
                {
                    if (!kpiRolling) InvalidateVisible(_kpiStripBounds);
                    if (!(entranceMoving || pressMoving || hotplugMoving || activeWireMoving))
                        InvalidateVisible(_mapFrameBounds);
                    if (!_eventsCardBounds.IsEmpty)
                    {
                        int x = _procCardBounds.Top == _eventsCardBounds.Top ? _procCardBounds.Right - Theme.S(3) : _eventsCardBounds.Left + Theme.S(12);
                        InvalidateVisible(new Rectangle(x, _eventsCardBounds.Top, Math.Max(1, _eventsCardBounds.Left + Theme.S(39) - x), _eventsCardBounds.Height));
                    }
                }
            }
            return true;
        }

        private void InvalidateVisible(Rectangle area)
        {
            area.Intersect(ClientRectangle);
            if (area.Width > 0 && area.Height > 0) Invalidate(area);
        }

        private int BentoHeight()
        {
            int extra = Height > Theme.S(820) ? Math.Min(Theme.S(76), (Height - Theme.S(820)) / 5) : 0;
            return Theme.S(154) + extra;
        }

        private int InsightHeight()
        {
            int extra = Height > Theme.S(820) ? Math.Min(Theme.S(156), (Height - Theme.S(820)) / 3) : 0;
            return Theme.S(172) + extra;
        }

        private void BuildWorkstationCaptionLines(int maxCaptionW, out string line1, out string line2)
        {
            string cpuPart = _cpuFreqGhz.HasValue
                ? ("CPU " + _cpuFreqGhz.Value.ToString("0.0") + "G" + (_cpuTempC.HasValue ? (" " + _cpuTempC.Value.ToString("0") + "°C") : ""))
                : ("CPU " + FormatPercent(_cpuPercent));
            string gpuPart = "";
            if (_gpuTempC.HasValue || _gpuPowerW.HasValue)
            {
                gpuPart = "GPU "
                    + (_gpuTempC.HasValue ? (_gpuTempC.Value.ToString("0") + "°C") : FormatPercent(_gpuPercent))
                    + (_gpuPowerW.HasValue ? (" " + _gpuPowerW.Value.ToString("0") + "W") : "");
            }
            else if (_gpuPercent.HasValue)
            {
                gpuPart = "GPU " + FormatPercent(_gpuPercent);
            }
            string diskPart = _diskTempC.HasValue ? ("SSD " + _diskTempC.Value.ToString("0") + "°C") : "";
            string batPart = (_hasBattery && _batteryPercent.HasValue)
                ? ("电量 " + _batteryPercent.Value + "%" + (_batteryCharging ? " ⚡" : ""))
                : "";
            string memPart = "内存 " + FormatPercent(_memPercent);

            int safeW = Math.Max(Theme.S(120), maxCaptionW);
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            string primary = string.IsNullOrEmpty(gpuPart) ? (cpuPart + " | " + memPart) : (cpuPart + " | " + gpuPart);
            string secondary = "";
            if (!string.IsNullOrEmpty(diskPart) && !string.IsNullOrEmpty(batPart))
                secondary = diskPart + " | " + batPart;
            else if (!string.IsNullOrEmpty(diskPart))
                secondary = diskPart;
            else if (!string.IsNullOrEmpty(batPart))
                secondary = batPart;

            string full = string.IsNullOrEmpty(secondary) ? primary : (primary + " | " + secondary);
            if (TextRenderer.MeasureText(full, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
            {
                line1 = full;
                line2 = "";
                return;
            }

            if (TextRenderer.MeasureText(primary, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
            {
                line1 = primary;
                if (!string.IsNullOrEmpty(secondary) &&
                    TextRenderer.MeasureText(secondary, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
                {
                    line2 = secondary;
                }
                else
                {
                    line2 = !string.IsNullOrEmpty(batPart) ? batPart : diskPart;
                }
                return;
            }

            line1 = cpuPart;
            line2 = !string.IsNullOrEmpty(gpuPart) ? gpuPart : (!string.IsNullOrEmpty(batPart) ? batPart : memPart);
        }

        private void LayoutStage()
        {
            if (Width <= 0 || Height <= 0) return;

            bool prevScrollable = _scroll.IsScrollable;
            int contentH = ComputeLayoutPass(prevScrollable);
            _scroll.UpdateMetrics(contentH, Height);

            if (_scroll.IsScrollable != prevScrollable)
            {
                contentH = ComputeLayoutPass(_scroll.IsScrollable);
                _scroll.UpdateMetrics(contentH, Height);
            }

            ApplyScrollOffset();
        }

        // Layout is stored in client coordinates for paint, accessibility and hit testing.
        // Scrolling translates those coordinates together without measuring text or rebuilding slots.
        private void ApplyScrollOffset()
        {
            int offset = _scroll.ScrollOffset;
            int dy = _layoutScrollOffset - offset;
            if (dy == 0) return;
            _layoutScrollOffset = offset;
            _kpiStripBounds.Offset(0, dy);
            for (int i = 0; i < _kpiCells.Length; i++) _kpiCells[i].Offset(0, dy);
            _mapFrameBounds.Offset(0, dy);
            _pcBounds.Offset(0, dy);
            _narrowBusHub.Y += dy;
            foreach (DeviceCardSlot slot in _slots)
            {
                slot.Bounds.Offset(0, dy);
                slot.WireStart.Y += dy;
                slot.WireC1.Y += dy;
                slot.WireC2.Y += dy;
                slot.WireEnd.Y += dy;
            }
            _ringsCardBounds.Offset(0, dy);
            _procCardBounds.Offset(0, dy);
            _eventsCardBounds.Offset(0, dy);
            _procMoreBounds.Offset(0, dy);
            _eventsMoreBounds.Offset(0, dy);
            foreach (ProcessHitRow row in _procRows) row.Bounds.Offset(0, dy);
            for (int i = 0; i < _evRowBounds.Count; i++)
            {
                Rectangle r = _evRowBounds[i];
                r.Offset(0, dy);
                _evRowBounds[i] = r;
            }
            _cpuCard.Top += dy;
            _diskCard.Top += dy;
        }

        private int ComputeLayoutPass(bool assumeScrollable)
        {
            int scrollReserve = assumeScrollable ? Theme.S(14) : 0;
            int stageW = Math.Max(Theme.S(240), Width - scrollReserve);
            int padX = stageW < Theme.S(560) ? Theme.S(12) : Theme.S(20);
            int maxContentW = Theme.S(1840);
            int rawUsableW = Math.Max(Theme.S(212), stageW - padX * 2);
            int usableW = Math.Min(rawUsableW, maxContentW);
            int contentX = (stageW - usableW) / 2;
            int scrollY = _scroll.ScrollOffset;
            _layoutScrollOffset = scrollY;
            int gutter = Theme.S(6);
            _stageW = stageW;
            _contentX = contentX;
            _contentW = usableW;

            // Band 0: Dashboard 10 (#1604) 4-Cell Gapless Hairline KPI Strip
            int topPad = Theme.S(12);
            _kpiTwoByTwo = usableW < Theme.S(680);
            int kpiCellH = Theme.S(76);
            _kpiStripHeight = _kpiTwoByTwo ? (kpiCellH * 2) : kpiCellH;
            _kpiStripBounds = new Rectangle(contentX, topPad - scrollY, usableW, _kpiStripHeight);
            if (_kpiTwoByTwo)
            {
                int w0 = usableW / 2;
                int w1 = usableW - w0;
                _kpiCells[0] = new Rectangle(contentX, topPad - scrollY, w0, kpiCellH);
                _kpiCells[1] = new Rectangle(contentX + w0, topPad - scrollY, w1, kpiCellH);
                _kpiCells[2] = new Rectangle(contentX, topPad + kpiCellH - scrollY, w0, kpiCellH);
                _kpiCells[3] = new Rectangle(contentX + w0, topPad + kpiCellH - scrollY, w1, kpiCellH);
            }
            else
            {
                int cw = usableW / 4;
                int xAcc = contentX;
                for (int i = 0; i < 4; i++)
                {
                    int wThis = (i == 3) ? (contentX + usableW - xAcc) : cw;
                    _kpiCells[i] = new Rectangle(xAcc, topPad - scrollY, wThis, kpiCellH);
                    xAcc += wThis;
                }
            }

            _mapTopUnscrolled = topPad + _kpiStripHeight + gutter;

            _slots.Clear();
            bool needMoreCard = _connectedPorts.Count > 8 || _totalPorts > 8;
            int maxDeviceCards = Math.Min(needMoreCard ? 7 : 8, _connectedPorts.Count);
            int cardH = Theme.S(48);

            // Band 1: Spatial Map inside Architectural Lattice Frame
            int mapPadX = Theme.S(14);
            int innerLeft = contentX + mapPadX;
            int innerW = Math.Max(Theme.S(180), usableW - mapPadX * 2);
            int mapInnerH;
            _narrowMap = usableW < Theme.S(580);
            if (_narrowMap)
            {
                int pcW = Math.Min(Theme.S(156), Math.Max(Theme.S(112), innerW - Theme.S(24)));
                int pcH = Theme.S(86);
                int pcX = innerLeft + (innerW - pcW) / 2;
                int pcYUnscrolled = _mapTopUnscrolled + Theme.S(68);
                int pcY = pcYUnscrolled - scrollY;
                _pcBounds = new Rectangle(pcX, pcY, pcW, pcH);

                _pcCaptionX = innerLeft;
                _pcCaptionW = innerW;
                BuildWorkstationCaptionLines(_pcCaptionW, out _pcStatsLine1, out _pcStatsLine2);

                int captionH = string.IsNullOrEmpty(_pcStatsLine2) ? Theme.S(44) : Theme.S(58);
                int trunkGap = Theme.S(14);
                int gridTopUnscrolled = pcYUnscrolled + pcH + captionH + trunkGap;
                int gridTop = gridTopUnscrolled - scrollY;

                int gridGapY = Theme.S(8);
                int totalCards = maxDeviceCards + (needMoreCard ? 1 : 0);
                bool singleColNarrow = innerW < Theme.S(400);
                float trunkY = gridTop - Theme.S(10);

                if (singleColNarrow)
                {
                    float busX = innerLeft + innerW * 0.5f;
                    _narrowBusHub = new PointF(busX, trunkY);
                    for (int i = 0; i < maxDeviceCards; i++)
                    {
                        UsbPort port = _connectedPorts[i];
                        int cy = gridTop + i * (cardH + gridGapY);
                        var bounds = new Rectangle(innerLeft, cy, innerW, cardH);
                        var start = new PointF(busX, bounds.Y);
                        var end = new PointF(busX, trunkY);
                        bool isWarn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
                        _slots.Add(new DeviceCardSlot
                        {
                            Bounds = bounds,
                            Port = port,
                            LeftSide = true,
                            WireStart = start,
                            WireC1 = start,
                            WireC2 = end,
                            WireEnd = end,
                            IsSlow = isWarn,
                            HasDiagnostic = !string.IsNullOrEmpty(port.DiagnosticHint)
                        });
                    }
                    if (needMoreCard)
                    {
                        int cy = gridTop + maxDeviceCards * (cardH + gridGapY);
                        _slots.Add(new DeviceCardSlot
                        {
                            Bounds = new Rectangle(innerLeft, cy, innerW, cardH),
                            IsMoreCard = true,
                            MoreLabel = "查看全部 " + _totalPorts + " 个端口",
                            LeftSide = true
                        });
                    }
                    int gridH = totalCards > 0 ? (totalCards * cardH + (totalCards - 1) * gridGapY) : Theme.S(8);
                    mapInnerH = (gridTopUnscrolled - _mapTopUnscrolled) + gridH + Theme.S(14);
                }
                else
                {
                    int gridGapX = Theme.S(18);
                    int col1W = Math.Max(Theme.S(80), (innerW - gridGapX) / 2);
                    int col2W = Math.Max(Theme.S(80), innerW - col1W - gridGapX);
                    int col1X = innerLeft;
                    int col2X = innerLeft + col1W + gridGapX;
                    float busX = col1X + col1W + gridGapX * 0.5f;
                    _narrowBusHub = new PointF(busX, trunkY);

                    for (int i = 0; i < maxDeviceCards; i++)
                    {
                        UsbPort port = _connectedPorts[i];
                        int row = i / 2;
                        bool isLeft = (i % 2) == 0;
                        int cx = isLeft ? col1X : col2X;
                        int cw = isLeft ? col1W : col2W;
                        int cy = gridTop + row * (cardH + gridGapY);
                        var bounds = new Rectangle(cx, cy, cw, cardH);

                        var start = new PointF(isLeft ? bounds.Right : bounds.Left, bounds.Y + cardH * 0.5f);
                        var end = new PointF(busX, trunkY);
                        float c2Y = start.Y - (start.Y - end.Y) * 0.65f;
                        bool isWarn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);

                        _slots.Add(new DeviceCardSlot
                        {
                            Bounds = bounds,
                            Port = port,
                            LeftSide = isLeft,
                            WireStart = start,
                            WireC1 = new PointF(busX, start.Y),
                            WireC2 = new PointF(busX, c2Y),
                            WireEnd = end,
                            IsSlow = isWarn,
                            HasDiagnostic = !string.IsNullOrEmpty(port.DiagnosticHint)
                        });
                    }

                    if (needMoreCard)
                    {
                        int idx = maxDeviceCards;
                        int row = idx / 2;
                        bool isLeft = (idx % 2) == 0;
                        int cx = isLeft ? col1X : col2X;
                        int cw = isLeft ? col1W : col2W;
                        int cy = gridTop + row * (cardH + gridGapY);
                        _slots.Add(new DeviceCardSlot
                        {
                            Bounds = new Rectangle(cx, cy, cw, cardH),
                            IsMoreCard = true,
                            MoreLabel = "查看全部 " + _totalPorts + " 个端口",
                            LeftSide = isLeft
                        });
                    }

                    int rows = totalCards > 0 ? (totalCards + 1) / 2 : 0;
                    int gridH = rows > 0 ? (rows * cardH + (rows - 1) * gridGapY) : Theme.S(8);
                    mapInnerH = (gridTopUnscrolled - _mapTopUnscrolled) + gridH + Theme.S(14);
                }
            }
            else
            {
                int leftCount = (maxDeviceCards + 1) / 2;
                int rightCount = maxDeviceCards - leftCount + (needMoreCard ? 1 : 0);
                int maxSideRows = Math.Max(leftCount, rightCount);
                bool compactH = Height > 0 && Height < Theme.S(760) && maxSideRows <= 3;
                bool tallStage = Height > Theme.S(980) && usableW >= Theme.S(1120);

                mapInnerH = compactH ? Theme.S(276) : (tallStage ? Theme.S(348) : Theme.S(316));
                bool compact = innerW < Theme.S(760);
                int pcW = compact ? Theme.S(164) : (tallStage ? Theme.S(244) : Theme.S(212));
                int pcH = compact ? Theme.S(94) : (compactH ? Theme.S(106) : (tallStage ? Theme.S(136) : Theme.S(120)));
                int pcX = innerLeft + (innerW - pcW) / 2;
                int pcY = _mapTopUnscrolled + (compactH ? Theme.S(82) : (tallStage ? Theme.S(112) : Theme.S(98))) - scrollY;
                _pcBounds = new Rectangle(pcX, pcY, pcW, pcH);

                int minWireGap = Theme.S(24);
                int maxCardW = (innerW - pcW - minWireGap * 2) / 2;
                int cardW = Math.Max(Theme.S(120), Math.Min(Theme.S(tallStage ? 286 : 244), maxCardW));
                int cardGap = compactH ? Theme.S(8) : (tallStage ? Theme.S(12) : Theme.S(9));
                int wireGap = Math.Max(minWireGap, Math.Min(Theme.S(tallStage ? 120 : 90), (innerW - pcW - cardW * 2) / 2));
                int leftX = pcX - wireGap - cardW;
                int rightX = pcX + pcW + wireGap;
                int slotsTop = _mapTopUnscrolled + (compactH ? Theme.S(68) : (tallStage ? Theme.S(84) : Theme.S(74))) - scrollY;

                int innerSpan = Math.Max(pcW, (rightX - (leftX + cardW)) - Theme.S(8));
                _pcCaptionW = Math.Min(innerW, innerSpan);
                _pcCaptionX = pcX + (pcW - _pcCaptionW) / 2;
                BuildWorkstationCaptionLines(_pcCaptionW, out _pcStatsLine1, out _pcStatsLine2);

                for (int i = 0; i < leftCount; i++)
                {
                    UsbPort port = _connectedPorts[i];
                    var bounds = new Rectangle(leftX, slotsTop + i * (cardH + cardGap), cardW, cardH);
                    float endY = pcY + pcH * (0.28f + (i + 0.5f) / Math.Max(1, leftCount) * 0.48f);
                    var start = new PointF(bounds.Right, bounds.Y + cardH * 0.5f);
                    var end = new PointF(pcX, endY);
                    float dx = (end.X - start.X) * 0.52f;
                    bool isWarn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
                    _slots.Add(new DeviceCardSlot
                    {
                        Bounds = bounds,
                        Port = port,
                        LeftSide = true,
                        WireStart = start,
                        WireC1 = new PointF(start.X + dx, start.Y),
                        WireC2 = new PointF(end.X - dx, end.Y),
                        WireEnd = end,
                        IsSlow = isWarn,
                        HasDiagnostic = !string.IsNullOrEmpty(port.DiagnosticHint)
                    });
                }

                int rightIdx = 0;
                for (int i = leftCount; i < maxDeviceCards; i++)
                {
                    UsbPort port = _connectedPorts[i];
                    var bounds = new Rectangle(rightX, slotsTop + rightIdx * (cardH + cardGap), cardW, cardH);
                    float endY = pcY + pcH * (0.28f + (rightIdx + 0.5f) / Math.Max(1, rightCount) * 0.48f);
                    var start = new PointF(bounds.Left, bounds.Y + cardH * 0.5f);
                    var end = new PointF(pcX + pcW, endY);
                    float dx = (start.X - end.X) * 0.52f;
                    bool isWarn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
                    _slots.Add(new DeviceCardSlot
                    {
                        Bounds = bounds,
                        Port = port,
                        LeftSide = false,
                        WireStart = start,
                        WireC1 = new PointF(start.X - dx, start.Y),
                        WireC2 = new PointF(end.X + dx, end.Y),
                        WireEnd = end,
                        IsSlow = isWarn,
                        HasDiagnostic = !string.IsNullOrEmpty(port.DiagnosticHint)
                    });
                    rightIdx++;
                }

                if (needMoreCard)
                {
                    var bounds = new Rectangle(rightX, slotsTop + rightIdx * (cardH + cardGap), cardW, cardH);
                    _slots.Add(new DeviceCardSlot
                    {
                        Bounds = bounds,
                        IsMoreCard = true,
                        MoreLabel = "查看全部 " + _totalPorts + " 个端口",
                        LeftSide = false
                    });
                }
            }

            _mapFrameBounds = new Rectangle(contentX, _mapTopUnscrolled - scrollY, usableW, mapInnerH);
            _mapHeight = _mapTopUnscrolled + mapInnerH;

            if (_hoveredSlot >= _slots.Count) _hoveredSlot = -1;
            if (_focusedSlot >= _slots.Count) _focusedSlot = _slots.Count - 1;
            if (_pressedSlot >= _slots.Count) { _pressedSlot = -1; _slotPressScale.Target = 1f; }
            if (_pressAnimSlot >= _slots.Count) { _pressAnimSlot = -1; _slotPressScale.Snap(1f); }

            // Band 2: Joined Telemetry Lattice Row (3-tier responsive, tight 6 DIP double-line gutter)
            int bentoY = _mapHeight + gutter - scrollY;
            int bentoH = BentoHeight();
            int gap = gutter;
            int band2TotalH;

            if (usableW < Theme.S(500))
            {
                int ringsH = Theme.S(142);
                _cpuCard.Bounds = new Rectangle(contentX, bentoY, usableW, bentoH);
                _diskCard.Bounds = new Rectangle(contentX, bentoY + bentoH + gap, usableW, bentoH);
                _ringsCardBounds = new Rectangle(contentX, bentoY + (bentoH + gap) * 2, usableW, ringsH);
                band2TotalH = bentoH * 2 + ringsH + gap * 2;
            }
            else if (usableW < Theme.S(760))
            {
                int halfW = (usableW - gap) / 2;
                int halfW2 = usableW - halfW - gap;
                int ringsH = Theme.S(142);
                _cpuCard.Bounds = new Rectangle(contentX, bentoY, halfW, bentoH);
                _diskCard.Bounds = new Rectangle(contentX + halfW + gap, bentoY, halfW2, bentoH);
                _ringsCardBounds = new Rectangle(contentX, bentoY + bentoH + gap, usableW, ringsH);
                band2TotalH = bentoH + gap + ringsH;
            }
            else
            {
                int colW = (usableW - gap * 2) / 3;
                int col3W = usableW - colW * 2 - gap * 2;
                _cpuCard.Bounds = new Rectangle(contentX, bentoY, colW, bentoH);
                _diskCard.Bounds = new Rectangle(_cpuCard.Right + gap, bentoY, colW, bentoH);
                _ringsCardBounds = new Rectangle(_diskCard.Right + gap, bentoY, col3W, bentoH);
                band2TotalH = bentoH;
            }

            // Band 3: Insight Row (Active Processes | Recent Activity)
            int insightY = bentoY + band2TotalH + gap;
            int insightH = InsightHeight();
            int band3TotalH;

            if (usableW < Theme.S(600))
            {
                _procCardBounds = new Rectangle(contentX, insightY, usableW, insightH);
                _eventsCardBounds = new Rectangle(contentX, insightY + insightH + gap, usableW, insightH);
                band3TotalH = insightH + gap + insightH;
            }
            else
            {
                int halfW = (usableW - gap) / 2;
                _procCardBounds = new Rectangle(contentX, insightY, halfW, insightH);
                _eventsCardBounds = new Rectangle(_procCardBounds.Right + gap, insightY, usableW - halfW - gap, insightH);
                band3TotalH = insightH;
            }

            // Precompute Band 3 hit targets (eliminates paint-time state mutation)
            int cardPad = Theme.S(16);
            _procMoreBounds = new Rectangle(_procCardBounds.Right - cardPad - Theme.S(64), _procCardBounds.Y + Theme.S(10), Theme.S(64), Theme.S(20));
            _eventsMoreBounds = new Rectangle(_eventsCardBounds.Right - cardPad - Theme.S(64), _eventsCardBounds.Y + Theme.S(10), Theme.S(64), Theme.S(20));

            _procRows.Clear();
            if (_topProcesses.Count > 0)
            {
                int rowH = Theme.S(30);
                int rowGap = Theme.S(2);
                int stepY = rowH + rowGap;
                int py = _procCardBounds.Y + Theme.S(38);
                int availH = Math.Max(rowH, _procCardBounds.Bottom - Theme.S(6) - py);
                int maxVisible = Math.Max(1, Math.Min(_topProcesses.Count, (availH + rowGap) / stepY));
                for (int i = 0; i < maxVisible; i++)
                {
                    var rowRect = new Rectangle(_procCardBounds.X + Theme.S(8), py, Math.Max(Theme.S(40), _procCardBounds.Width - Theme.S(16)), rowH);
                    _procRows.Add(new ProcessHitRow { Bounds = rowRect, Key = _topProcesses[i].Key });
                    py += stepY;
                }
            }
            if (_hoveredProcRow >= _procRows.Count)
            {
                _hoveredProcRow = -1;
                UpdateProcHoverHighlight(-1);
            }
            else if (_hoveredProcRow >= 0)
            {
                _procHoverY.Target = _procRows[_hoveredProcRow].Bounds.Y - _procCardBounds.Y;
            }

            _evRowBounds.Clear();
            if (_recentEvents.Count > 0)
            {
                int evRowH = Theme.S(38);
                int evRowGap = Theme.S(4);
                int evStartY = _eventsCardBounds.Y + Theme.S(40);
                int availEvH = Math.Max(evRowH, _eventsCardBounds.Bottom - Theme.S(10) - evStartY);
                int visibleEv = Math.Max(1, Math.Min(_recentEvents.Count, (availEvH + evRowGap) / (evRowH + evRowGap)));
                for (int i = 0; i < visibleEv; i++)
                {
                    _evRowBounds.Add(new Rectangle(
                        _eventsCardBounds.X + Theme.S(8),
                        evStartY + i * (evRowH + evRowGap),
                        Math.Max(Theme.S(40), _eventsCardBounds.Width - Theme.S(16)),
                        evRowH));
                }
            }
            if (_hoveredEvRow >= _evRowBounds.Count)
            {
                _hoveredEvRow = -1;
                UpdateEvHoverHighlight(-1);
            }
            else if (_hoveredEvRow >= 0)
            {
                _evHoverY.Target = _evRowBounds[_hoveredEvRow].Y - _eventsCardBounds.Y;
            }

            return _mapHeight + gutter + band2TotalH + gutter + band3TotalH + Theme.S(16);
        }

        private void ActivateSlot(DeviceCardSlot slot)
        {
            if (slot == null) return;
            if (slot.IsMoreCard)
            {
                if (OpenUsbRequested != null) OpenUsbRequested(this, EventArgs.Empty);
            }
            else if (slot.Port != null)
            {
                if (DeviceClicked != null) DeviceClicked(this, slot.Port);
            }
        }

        private void EnsureSlotVisible(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _slots.Count) return;
            Rectangle r = _slots[slotIndex].Bounds;
            int topDoc = r.Top + _scroll.ScrollOffset;
            int bottomDoc = r.Bottom + _scroll.ScrollOffset;
            _scroll.EnsureVisible(Math.Max(0, topDoc - Theme.S(12)), bottomDoc + Theme.S(12));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutStage();
            if (!_entranceStarted && _slots.Count > 0)
            {
                TryStartEntrance();
                if (_entranceActive && Visible) AnimationScheduler.Wake();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hoveredSlot = -1;
                _pressedSlot = -1;
                _pressAnimSlot = -1;
                _slotPressScale.Snap(1f);
                _hoveredProcRow = -1;
                _procHoverAlpha.Snap(0f);
                _procHoverHasPos = false;
                _wireCycleTime = 0f;
                _wirePulsePhase = 0f;
                _wireWasDrawingBeam = false;
            }
            else
            {
                if (_entranceActive || _hotplugBeamActive || HasActiveWireSlot()
                    || !_cpuRing.IsSettled || !_memRing.IsSettled || !_usbRing.IsSettled)
                {
                    AnimationScheduler.Wake();
                }
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (_focusedSlot < 0 && _slots.Count > 0) _focusedSlot = 0;
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up ||
                keyData == Keys.Down || keyData == Keys.Home || keyData == Keys.End ||
                keyData == Keys.Enter || keyData == Keys.Space)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_slots.Count > 0)
            {
                int next = _focusedSlot;
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Right)
                {
                    next = next < 0 ? 0 : Math.Min(_slots.Count - 1, next + 1);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Left)
                {
                    next = next <= 0 ? 0 : next - 1;
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Home)
                {
                    next = 0;
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.End)
                {
                    next = _slots.Count - 1;
                    e.Handled = true;
                }
                else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && _focusedSlot >= 0 && _focusedSlot < _slots.Count)
                {
                    ActivateSlot(_slots[_focusedSlot]);
                    e.Handled = true;
                    base.OnKeyDown(e);
                    return;
                }

                if (next != _focusedSlot)
                {
                    _focusedSlot = next;
                    EnsureSlotVisible(_focusedSlot);
                    ApplyScrollOffset();
                    Invalidate();
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll.HandleMouseWheel(e.Delta, Theme.S(48)))
            {
                ApplyScrollOffset();
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _spotlight.OnMove(e.Location);
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseMove(e.Location, track))
            {
                ApplyScrollOffset();
                Invalidate();
            }
            if (_scroll.IsDragging) return;

            if (_pressedSlot >= 0 && _pressedSlot < _slots.Count)
            {
                bool insidePressed = _slots[_pressedSlot].Bounds.Contains(e.Location);
                float targetScale = insidePressed ? 0.975f : 1f;
                if (Math.Abs(_slotPressScale.Target - targetScale) > 0.001f)
                {
                    _slotPressScale.Target = targetScale;
                    AnimationScheduler.Wake();
                }
            }

            int nextKpi = -1;
            for (int i = 0; i < 4; i++)
            {
                if (_kpiCells[i].Contains(e.Location))
                {
                    nextKpi = i;
                    break;
                }
            }

            int nextSlot = -1;
            for (int i = 0; i < _slots.Count; i++)
            {
                if (_slots[i].Bounds.Contains(e.Location))
                {
                    nextSlot = i;
                    break;
                }
            }

            int nextProc = -1;
            for (int i = 0; i < _procRows.Count; i++)
            {
                if (_procRows[i].Bounds.Contains(e.Location))
                {
                    nextProc = i;
                    break;
                }
            }

            int nextEv = -1;
            for (int i = 0; i < _evRowBounds.Count; i++)
            {
                if (_evRowBounds[i].Contains(e.Location))
                {
                    nextEv = i;
                    break;
                }
            }

            bool nextProcMore = _procMoreBounds.Contains(e.Location);
            bool nextEvMore = _eventsMoreBounds.Contains(e.Location);
            bool overPc = _pcBounds.Contains(e.Location);

            if (nextKpi != _hoveredKpi || nextSlot != _hoveredSlot || nextProc != _hoveredProcRow ||
                nextEv != _hoveredEvRow || nextProcMore != _hoveredProcMore || nextEvMore != _hoveredEventsMore)
            {
                bool wasActiveWire = HasActiveWireSlot();
                bool procChanged = nextProc != _hoveredProcRow;
                bool evChanged = nextEv != _hoveredEvRow;

                _hoveredKpi = nextKpi;
                _hoveredSlot = nextSlot;
                _hoveredProcRow = nextProc;
                _hoveredEvRow = nextEv;
                _hoveredProcMore = nextProcMore;
                _hoveredEventsMore = nextEvMore;

                bool nowActiveWire = HasActiveWireSlot();
                if (nowActiveWire)
                {
                    if (!wasActiveWire)
                    {
                        _wireCycleTime = 0f;
                        _wirePulsePhase = 0f;
                        _wireWasDrawingBeam = false;
                    }
                    AnimationScheduler.Wake();
                }
                else if (wasActiveWire)
                {
                    _wireCycleTime = 0f;
                    _wirePulsePhase = 0f;
                    _wireWasDrawingBeam = false;
                }

                if (procChanged) UpdateProcHoverHighlight(nextProc);
                if (evChanged) UpdateEvHoverHighlight(nextEv);
                Invalidate();
            }

            Cursor = (nextKpi >= 0 || nextSlot >= 0 || nextProc >= 0 || nextEv >= 0 || nextProcMore || nextEvMore || overPc)
                ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _spotlight.OnLeave();
            bool changed = _scroll.HandleMouseLeave();
            if (_pressedSlot >= 0)
            {
                _pressedSlot = -1;
                _slotPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_hoveredKpi != -1 || _hoveredSlot != -1 || _hoveredProcRow != -1 || _hoveredEvRow != -1 || _hoveredProcMore || _hoveredEventsMore)
            {
                bool hadProc = _hoveredProcRow != -1;
                bool hadEv = _hoveredEvRow != -1;
                _hoveredKpi = -1;
                _hoveredSlot = -1;
                _hoveredProcRow = -1;
                _hoveredEvRow = -1;
                _hoveredProcMore = false;
                _hoveredEventsMore = false;
                if (hadProc) UpdateProcHoverHighlight(-1);
                if (hadEv) UpdateEvHoverHighlight(-1);
                if (!HasActiveWireSlot())
                {
                    _wireCycleTime = 0f;
                    _wirePulsePhase = 0f;
                    _wireWasDrawingBeam = false;
                }
                changed = true;
            }
            Cursor = Cursors.Default;
            if (changed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_pressedSlot >= 0)
            {
                _pressedSlot = -1;
                _slotPressScale.Target = 1f;
                AnimationScheduler.Wake();
                InvalidateMapArea();
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
            Focus();

            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                ApplyScrollOffset();
                Invalidate();
                return;
            }

            for (int i = 0; i < 4; i++)
            {
                if (_kpiCells[i].Contains(e.Location))
                {
                    _pulses.Spawn(e.X, e.Y, Math.Max(_kpiCells[i].Width, _kpiCells[i].Height) * 0.72f, Theme.Accent, 0.50f);
                    _gridBeam.TriggerBurst(0.95f);
                    if (i == 0 && OpenProcessesRequested != null) OpenProcessesRequested(this, EventArgs.Empty);
                    else if ((i == 1 || i == 2 || i == 3) && OpenHardwareRequested != null) OpenHardwareRequested(this, EventArgs.Empty);
                    return;
                }
            }

            for (int i = 0; i < _slots.Count; i++)
            {
                if (_slots[i].Bounds.Contains(e.Location))
                {
                    _focusedSlot = i;
                    _pressedSlot = i;
                    _pressAnimSlot = i;
                    _slotPressScale.Snap(0.975f);
                    _pulses.Spawn(e.X, e.Y, Math.Max(_slots[i].Bounds.Width, _slots[i].Bounds.Height) * 0.65f, Theme.Accent, 0.48f);
                    _gridBeam.TriggerBurst(0.85f);
                    InvalidateMapArea();
                    return;
                }
            }

            if (_procMoreBounds.Contains(e.Location))
            {
                if (OpenProcessesRequested != null) OpenProcessesRequested(this, EventArgs.Empty);
                return;
            }

            if (_eventsMoreBounds.Contains(e.Location))
            {
                if (OpenActivityRequested != null) OpenActivityRequested(this, EventArgs.Empty);
                return;
            }

            for (int i = 0; i < _procRows.Count; i++)
            {
                if (_procRows[i].Bounds.Contains(e.Location))
                {
                    if (ProcessClicked != null) ProcessClicked(this, _procRows[i].Key);
                    return;
                }
            }

            if (_eventsCardBounds.Contains(e.Location))
            {
                if (OpenActivityRequested != null) OpenActivityRequested(this, EventArgs.Empty);
                return;
            }

            if (_pcBounds.Contains(e.Location) || e.Y < _mapHeight - _scroll.ScrollOffset)
            {
                if (PcClicked != null) PcClicked(this, EventArgs.Empty);
                return;
            }

            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_scroll.HandleMouseUp()) Invalidate();
            if (_pressedSlot >= 0)
            {
                int idx = _pressedSlot;
                _pressedSlot = -1;
                _slotPressScale.Target = 1f;
                AnimationScheduler.Wake();
                InvalidateMapArea();
                if (e.Button == MouseButtons.Left && idx < _slots.Count && _slots[idx].Bounds.Contains(e.Location))
                {
                    ActivateSlot(_slots[idx]);
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Each card paints its own opaque face. Only the margins, gutters
            // and rounded corners need a fresh copy of the canvas behind them.
            int inset = Theme.S(8);
            if (_paintRegion != null) e.Graphics.SetClip(_paintRegion, CombineMode.Intersect);
            _canvasGaps.Clear();
            _canvasGaps.Add(e.ClipRectangle);
            ExcludeCardInterior(_mapFrameBounds, inset);
            ExcludeCardInterior(_kpiStripBounds, inset);
            ExcludeCardInterior(_ringsCardBounds, inset);
            ExcludeCardInterior(_procCardBounds, inset);
            ExcludeCardInterior(_eventsCardBounds, inset);
            using (var brush = new SolidBrush(BackColor))
            {
                foreach (Rectangle gap in _canvasGaps) e.Graphics.FillRectangle(brush, gap);
            }
        }

        private void ExcludeCardInterior(Rectangle bounds, int inset)
        {
            bounds.Inflate(-inset, -inset);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            for (int i = _canvasGaps.Count - 1; i >= 0; i--)
            {
                Rectangle gap = _canvasGaps[i], cut = Rectangle.Intersect(gap, bounds);
                if (cut.Width <= 0 || cut.Height <= 0) continue;
                _canvasGaps.RemoveAt(i);
                if (gap.Top < cut.Top) _canvasGaps.Add(Rectangle.FromLTRB(gap.Left, gap.Top, gap.Right, cut.Top));
                if (cut.Bottom < gap.Bottom) _canvasGaps.Add(Rectangle.FromLTRB(gap.Left, cut.Bottom, gap.Right, gap.Bottom));
                if (gap.Left < cut.Left) _canvasGaps.Add(Rectangle.FromLTRB(gap.Left, cut.Top, cut.Left, cut.Bottom));
                if (cut.Right < gap.Right) _canvasGaps.Add(Rectangle.FromLTRB(cut.Right, cut.Top, gap.Right, cut.Bottom));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (_paintRegion != null) g.SetClip(_paintRegion, CombineMode.Intersect);
            if (!SystemInformation.HighContrast) g.CompositingQuality = CompositingQuality.AssumeLinear;

            Rectangle clip = e.ClipRectangle;
            int margin = Theme.S(6);

            g.SmoothingMode = SmoothingMode.AntiAlias;

            int stageW = _stageW > 0 ? _stageW : Width;
            int scrollY = _scroll.ScrollOffset;
            int gutter = Theme.S(6);

            // Band 0: Dashboard 10 (#1604) 4-Cell Gapless Hairline KPI Strip
            if (!_kpiStripBounds.IsEmpty && clip.IntersectsWith(Rectangle.Inflate(_kpiStripBounds, margin, margin)))
            {
                DrawKpiStrip(g);
            }

            // Double-line gutter between Band 0 and Band 1
            if (!_kpiStripBounds.IsEmpty && !_mapFrameBounds.IsEmpty)
            {
                float gy0 = (_kpiStripBounds.Bottom + _mapFrameBounds.Top) * 0.5f;
                LatticeChrome.DrawDoubleGutterH(g, _contentX, _contentX + _contentW - 1, gy0, Math.Max(2f, Theme.Sf(3f)));
            }

            // Band 1: Spatial Workstation Topology inside Architectural Lattice Frame
            if (!_mapFrameBounds.IsEmpty && clip.IntersectsWith(Rectangle.Inflate(_mapFrameBounds, margin, margin)))
            {
                DrawBandLayer(g, _mapFrameBounds, ref _mapLayer, ref _mapLayerDirty, PaintMapLayer);
                LatticeChrome.DrawCardLight(g, _mapFrameBounds, _spotlight, Theme.Accent, true, 4f);

                // Cursor-reactive architectural dot grid + subtle GridBeam rails inside Band 1
                Rectangle innerMap = Rectangle.Inflate(_mapFrameBounds, -1, -1);
                Rectangle dotRegion = Rectangle.Intersect(clip, innerMap);
                if (!dotRegion.IsEmpty)
                {
                    GraphicsState stMap = g.Save();
                    try
                    {
                        g.SetClip(dotRegion, CombineMode.Intersect);

                        float midX = _mapFrameBounds.X + _mapFrameBounds.Width * 0.5f;
                        float midY = _mapFrameBounds.Y + _mapFrameBounds.Height * 0.54f;
                        int dotStep = Math.Max(12, Theme.S(22));
                        float baseDot = Theme.Sf(1.5f);
                        if (_spotlight.Alpha > 0.02f)
                        {
                            float spotX = _spotlight.X;
                            float spotY = _spotlight.Y;
                            float spotA = _spotlight.Alpha;
                            float spotR = Theme.Sf(148f);
                            float spotR2 = spotR * spotR;

                            int originX = _mapFrameBounds.X + Theme.S(16);
                            int originY = _mapFrameBounds.Y + Theme.S(16);
                            int minX = Math.Max(originX, (int)Math.Floor((spotX - spotR - originX) / dotStep) * dotStep + originX);
                            int maxX = Math.Min(_mapFrameBounds.Right - Theme.S(8), (int)Math.Ceiling(spotX + spotR));
                            int minY = Math.Max(originY, (int)Math.Floor((spotY - spotR - originY) / dotStep) * dotStep + originY);
                            int maxY = Math.Min(_mapFrameBounds.Bottom - Theme.S(8), (int)Math.Ceiling(spotY + spotR));

                            using (var hotBrush = new SolidBrush(Theme.Accent))
                            {
                                for (int dx = minX; dx <= maxX; dx += dotStep)
                                {
                                    for (int dy = minY; dy <= maxY; dy += dotStep)
                                    {
                                        float rx = dx - spotX;
                                        float ry = dy - spotY;
                                        float d2 = rx * rx + ry * ry;
                                        if (d2 < spotR2)
                                        {
                                            float fall = 1f - (float)Math.Sqrt(d2) / spotR;
                                            float k = fall * fall * spotA;
                                            hotBrush.Color = Theme.LerpColor(Theme.DotGrid, Theme.AccentBright, Math.Min(1f, k * 1.2f));
                                            float sz = baseDot + Theme.Sf(1.7f) * k;
                                            float off = (sz - baseDot) * 0.5f;
                                            g.FillRectangle(hotBrush, dx - off, dy - off, sz, sz);
                                        }
                                    }
                                }
                            }
                        }

                        // Traveling cult-ui GridBeam (#18024) along Band 1 architectural rails
                        float[] hRails = new float[] { _mapFrameBounds.Top + 1f, midY, _mapFrameBounds.Bottom - 2f };
                        float[] vRails = new float[] { _mapFrameBounds.Left + 1f, midX, _mapFrameBounds.Right - 2f };
                        _gridBeam.DrawBeamsOnLines(g, _mapFrameBounds, hRails, vRails, Theme.IsDark ? 0.88f : 0.72f);

                        // Interactive click ripples inside Band 1
                        if (_pulses.HasActive)
                        {
                            _pulses.Draw(g, innerMap);
                        }
                    }
                    finally
                    {
                        g.Restore(stMap);
                    }
                }

                int headerX = _mapFrameBounds.X + Theme.S(14);
                int headerW = Math.Max(Theme.S(80), _mapFrameBounds.Width - Theme.S(28));
                int headerY = _mapFrameBounds.Y + Theme.S(_narrowMap ? 10 : 12);
                if (clip.IntersectsWith(new Rectangle(headerX, headerY, headerW, Theme.S(52))))
                {
                    TextRenderer.DrawText(g, Environment.MachineName, Theme.FontDisplay, new Rectangle(headerX, headerY, headerW, Theme.S(24)),
                        Theme.TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    var badgeBounds = new Rectangle(headerX, headerY + Theme.S(27), headerW, Theme.S(23));
                    DrawBandLayer(g, badgeBounds, ref _headerBadges, ref _badgeLayerDirty, PaintHeaderBadges, hasNativeText: true);
                }

                // Bezier wires (drawn behind device cards & PC) + Always-Alive Ambient Data Stream
                bool hasAnyWire = false;
                for (int i = 0; i < _slots.Count; i++)
                {
                    DeviceCardSlot slot = _slots[i];
                    if (slot.IsMoreCard || slot.Port == null) continue;
                    hasAnyWire = true;
                    float enterP = GetSlotEntranceProgress(i);
                    if (enterP <= 0.01f) continue;

                    float wMinX = Math.Min(Math.Min(slot.WireStart.X, slot.WireEnd.X), Math.Min(slot.WireC1.X, slot.WireC2.X));
                    float wMaxX = Math.Max(Math.Max(slot.WireStart.X, slot.WireEnd.X), Math.Max(slot.WireC1.X, slot.WireC2.X));
                    float wMinY = Math.Min(Math.Min(slot.WireStart.Y, slot.WireEnd.Y), Math.Min(slot.WireC1.Y, slot.WireC2.Y));
                    float wMaxY = Math.Max(Math.Max(slot.WireStart.Y, slot.WireEnd.Y), Math.Max(slot.WireC1.Y, slot.WireC2.Y));
                    Rectangle wireBox = Rectangle.Inflate(
                        new Rectangle((int)Math.Floor(wMinX), (int)Math.Floor(wMinY),
                            Math.Max(1, (int)Math.Ceiling(wMaxX - wMinX)), Math.Max(1, (int)Math.Ceiling(wMaxY - wMinY))),
                        margin + Theme.S(4), margin + Theme.S(4));
                    if (!clip.IntersectsWith(wireBox)) continue;

                    bool selected = slot.Port.Key == _selectedDeviceKey;
                    bool hovered = i == _hoveredSlot;
                    bool isHotplug = _hotplugBeamActive && !string.IsNullOrEmpty(_hotplugBeamKey)
                        && string.Equals(slot.Port.Key, _hotplugBeamKey, StringComparison.OrdinalIgnoreCase);

                    // Link-aware semantics (OpenMotion 11-anuar-node-connections):
                    // SuperSpeed 5G/10G+ = fast emerald flow, Slow/Warn = amber pulse, BT = calm cobalt pulse
                    string spdShort = DeviceClassifier.ShortSpeed(slot.Port);
                    bool isSuper = !slot.Port.IsBluetooth && (spdShort == "5G" || spdShort == "10G+");
                    bool isBtCrit = slot.Port.IsBluetooth && slot.Port.BatteryPercent.HasValue && slot.Port.BatteryPercent.Value <= 10 && !slot.Port.IsCharging;
                    Color beamColor = isBtCrit ? Theme.Red
                        : (slot.IsSlow ? Theme.Amber
                        : (isSuper ? Theme.Emerald : Theme.Accent));
                    float ambientSpeed = isSuper ? 0.52f : (slot.IsSlow ? 0.24f : (slot.Port.IsBluetooth ? 0.28f : 0.36f));

                    Color wireColor = selected ? Theme.Accent
                        : (isBtCrit ? Theme.Red : (slot.IsSlow ? Theme.WireSlow : (hovered ? Theme.HairlineStrong : Theme.WireNormal)));
                    if (isHotplug && !selected)
                    {
                        wireColor = Theme.LerpColor(wireColor, beamColor, 0.42f);
                    }
                    if (enterP < 0.999f)
                    {
                        wireColor = Theme.WithAlpha(wireColor, (int)Math.Round(wireColor.A * enterP));
                    }

                    float wireW = (selected || hovered || isHotplug) ? Theme.Sf(2.1f) : Theme.Sf(1.4f);
                    if (wireColor.A > 0)
                    {
                        using (var wp = new Pen(wireColor, wireW))
                        {
                            g.DrawBezier(wp, slot.WireStart, slot.WireC1, slot.WireC2, slot.WireEnd);
                        }
                    }

                    if (enterP >= 0.5f)
                    {
                        if (isHotplug)
                        {
                            float hpPhase = Math.Max(0f, Math.Min(1f, _hotplugBeamElapsed / HotplugBeamDuration));
                            // OpenMotion 11-anuar-node-connections cubic port-latch falloff: 0.31 + 0.24*t + 0.45*t^3
                            float latchDecay = 1f - hpPhase;
                            float nearSocket = Math.Max(0f, Math.Min(1f, 1f - hpPhase));
                            float latchIntensity = latchDecay * (0.31f + 0.24f * nearSocket + 0.45f * nearSocket * nearSocket * nearSocket);
                            if (latchIntensity > 0.04f)
                            {
                                float sr = Theme.Sf(4.5f + 5.0f * latchIntensity);
                                using (var sb = new SolidBrush(Theme.WithAlpha(beamColor, (int)Math.Round(180f * latchIntensity))))
                                {
                                    g.FillEllipse(sb, slot.WireStart.X - sr, slot.WireStart.Y - sr, sr * 2f, sr * 2f);
                                }
                            }
                            DrawAnimatedBeam(g, slot, hpPhase, beamColor, 1.0f);
                        }
                        else if ((selected || hovered) && _wireCycleTime <= WireTravelDuration)
                        {
                            DrawAnimatedBeam(g, slot, _wirePulsePhase, beamColor, 1.0f);
                        }
                        else if (_isLive)
                        {
                            // Continuous ambient telemetry packet whose cadence reflects link speed / state
                            float cycle = (_ambientClock * ambientSpeed + i * 0.23f) % 1.45f;
                            if (cycle <= 1.0f)
                            {
                                DrawAnimatedBeam(g, slot, cycle, beamColor, Theme.IsDark ? 0.56f : 0.44f);
                            }
                        }
                    }
                }

                if (_narrowMap && hasAnyWire)
                {
                    float hr = Theme.Sf(3f);
                    var hubBox = new Rectangle((int)Math.Floor(_narrowBusHub.X - hr) - 2, (int)Math.Floor(_narrowBusHub.Y - hr) - 2,
                        (int)Math.Ceiling(hr * 2f) + 4, (int)Math.Ceiling(hr * 2f) + 4);
                    if (clip.IntersectsWith(hubBox))
                    {
                        using (var hb = new SolidBrush(Theme.Accent))
                        {
                            g.FillEllipse(hb, _narrowBusHub.X - hr, _narrowBusHub.Y - hr, hr * 2f, hr * 2f);
                        }
                    }
                }

                // Central Illustrated Workstation
                int pcCapX = _pcCaptionW > 0 ? _pcCaptionX : (_pcBounds.X - Theme.S(30));
                int pcCapW = _pcCaptionW > 0 ? _pcCaptionW : (_pcBounds.Width + Theme.S(60));
                int wsLeft = Math.Min(_pcBounds.X, pcCapX);
                int wsRight = Math.Max(_pcBounds.Right, pcCapX + pcCapW);
                var wsTotalBounds = new Rectangle(wsLeft - Theme.S(24), _pcBounds.Y - Theme.S(24),
                    Math.Max(1, wsRight - wsLeft) + Theme.S(48), _pcBounds.Height + Theme.S(96));
                if (clip.IntersectsWith(wsTotalBounds))
                {
                    DrawWorkstation(g, _pcBounds);
                }

                // Peripheral Cards
                int cardMargin = Theme.S(8);
                for (int i = 0; i < _slots.Count; i++)
                {
                    if (clip.IntersectsWith(Rectangle.Inflate(_slots[i].Bounds, cardMargin, cardMargin)))
                    {
                        DrawDeviceCard(g, _slots[i], i, i == _hoveredSlot, Focused && i == _focusedSlot);
                    }
                }
            }

            // Double-line gutter between Band 1 and Band 2
            if (!_mapFrameBounds.IsEmpty && !_cpuCard.Bounds.IsEmpty)
            {
                float gy1 = (_mapFrameBounds.Bottom + _cpuCard.Bounds.Top) * 0.5f;
                LatticeChrome.DrawDoubleGutterH(g, _contentX, _contentX + _contentW - 1, gy1, Math.Max(2f, Theme.Sf(3f)));
            }

            // Band 2 Card 3: Dashboard 10 Live Insight + Segmented Distribution + 3 Radial Rings
            if (!_ringsCardBounds.IsEmpty && g.IsVisible(Rectangle.Inflate(_ringsCardBounds, margin, margin)))
            {
                DrawRingsCard(g, _ringsCardBounds);
            }

            // Double-line gutter between Band 2 and Band 3
            if (!_ringsCardBounds.IsEmpty && !_procCardBounds.IsEmpty)
            {
                float gy2 = (Math.Max(_ringsCardBounds.Bottom, _cpuCard.Bounds.Bottom) + _procCardBounds.Top) * 0.5f;
                LatticeChrome.DrawDoubleGutterH(g, _contentX, _contentX + _contentW - 1, gy2, Math.Max(2f, Theme.Sf(3f)));
            }

            // Band 3: Active Processes + Recent Activity
            if (!_procCardBounds.IsEmpty && g.IsVisible(Rectangle.Inflate(_procCardBounds, margin, margin)))
            {
                DrawProcessesCard(g, _procCardBounds);
            }
            if (!_eventsCardBounds.IsEmpty && g.IsVisible(Rectangle.Inflate(_eventsCardBounds, margin, margin)))
            {
                DrawRecentEventsCard(g, _eventsCardBounds);
            }

            // Center vertical GridBeam seam between Processes and Events in wide mode
            if (!_procCardBounds.IsEmpty && !_eventsCardBounds.IsEmpty && _procCardBounds.Top == _eventsCardBounds.Top)
            {
                float seamX = (_procCardBounds.Right + _eventsCardBounds.Left) * 0.5f;
                var seamBox = new RectangleF(seamX - Theme.Sf(8f), _procCardBounds.Top, Theme.Sf(16f), _procCardBounds.Height);
                _gridBeam.DrawBeamsOnLines(g, seamBox, null, new float[] { seamX }, 0.85f);
            }

            if (_scroll.IsScrollable)
            {
                Rectangle scrollTrack = _scroll.GetTrackBounds(ClientRectangle);
                if (clip.IntersectsWith(scrollTrack))
                {
                    _scroll.Draw(g, scrollTrack);
                }
            }
        }

        private void DrawBandLayer(Graphics g, Rectangle bounds, ref Bitmap layer, ref bool dirty, Action<Graphics, Rectangle> paint,
            float opacity = 1f, bool hasNativeText = false)
        {
            int pad = Theme.S(5);
            Size size = new Size(bounds.Width + 2 * pad, bounds.Height + 2 * pad);
            if (size.Width < 1 || size.Height < 1) return;
            // Oversize windows can still be painted directly without retaining a giant bitmap.
            if ((long)size.Width * size.Height > 6000000)
            {
                paint(g, bounds);
                return;
            }
            if (layer == null || layer.Size != size)
            {
                if (layer != null) layer.Dispose();
                layer = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                dirty = true;
            }
            if (dirty)
            {
                Rectangle local = new Rectangle(pad, pad, bounds.Width, bounds.Height);
                if (hasNativeText)
                    NativeTextBitmap.PaintTransparent(layer, delegate(Graphics target) { paint(target, local); });
                else using (Graphics sg = Graphics.FromImage(layer))
                {
                    sg.Clear(Color.Transparent);
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    paint(sg, local);
                }
                dirty = false;
            }
            int left = bounds.X - pad, top = bounds.Y - pad;
            if (opacity >= .998f)
            {
                g.DrawImageUnscaled(layer, left, top);
                return;
            }
            Rectangle slice = Rectangle.Intersect(new Rectangle(left, top, size.Width, size.Height), Rectangle.Ceiling(g.ClipBounds));
            if (slice.Width <= 0 || slice.Height <= 0) return;
            using (var fade = new System.Drawing.Imaging.ImageAttributes())
            {
                var matrix = new System.Drawing.Imaging.ColorMatrix();
                matrix.Matrix33 = Math.Max(0f, opacity);
                fade.SetColorMatrix(matrix);
                g.DrawImage(layer, slice, slice.X - left, slice.Y - top, slice.Width, slice.Height, GraphicsUnit.Pixel, fade);
            }
        }

        private void PaintMapLayer(Graphics g, Rectangle box)
        {
            LatticeChrome.DrawLatticeCard(g, box, Theme.Card, Theme.Hairline, null, Theme.Accent, false, true, 4f);
            var inner = Rectangle.Inflate(box, -1, -1);
            float midX = box.X + box.Width * .5f, midY = box.Y + box.Height * .54f;
            using (var axisPen = new Pen(Theme.WithAlpha(Theme.Hairline, Theme.IsDark ? 155 : 130), 1f))
            {
                g.DrawLine(axisPen, inner.Left, midY, inner.Right - 1, midY);
                g.DrawLine(axisPen, midX, inner.Top, midX, inner.Bottom - 1);
            }
            Bitmap tile = GetDotGridTile(Math.Max(12, Theme.S(22)), Theme.Sf(1.5f), Theme.DotGrid);
            using (var dots = new TextureBrush(tile, WrapMode.Tile))
            {
                dots.TranslateTransform(box.X + Theme.S(16), box.Y + Theme.S(16));
                g.FillRectangle(dots, inner);
            }
        }

        private void PaintHeaderBadges(Graphics g, Rectangle box)
        {
            DrawHostHeaderBadges(g, box.X, box.Y, box.Width);
        }

        private Rectangle LocalCell(int i, Rectangle layerBounds)
        {
            Rectangle cell = _kpiCells[i];
            cell.Offset(layerBounds.X - _kpiStripBounds.X, layerBounds.Y - _kpiStripBounds.Y);
            return cell;
        }

        private MetricSeverity KpiSeverity(int i)
        {
            if (_alertPolicy == null || !_alertPolicy.ColorHighlightEnabled) return MetricSeverity.Normal;
            if (i == 0)
            {
                MetricSeverity s1 = _alertPolicy.EvaluateSeverity(MonitorMetricId.CpuUsage, _cpuPercent);
                MetricSeverity s2 = _alertPolicy.EvaluateSeverity(MonitorMetricId.CpuTemp, _cpuTempC);
                return s1 >= s2 ? s1 : s2;
            }
            if (i == 1)
            {
                MetricSeverity s1 = _alertPolicy.EvaluateSeverity(MonitorMetricId.GpuTemp, _gpuTempC);
                MetricSeverity s2 = _alertPolicy.EvaluateSeverity(MonitorMetricId.GpuUsage, _gpuPercent);
                MetricSeverity s3 = _alertPolicy.EvaluateSeverity(MonitorMetricId.GpuVram, _gpuVramPct);
                MetricSeverity m = s1 >= s2 ? s1 : s2;
                return m >= s3 ? m : s3;
            }
            if (i == 2)
            {
                return _alertPolicy.EvaluateSeverity(MonitorMetricId.MemUsage, _memPercent);
            }
            return MetricSeverity.Normal;
        }

        private Color KpiAccent(int i)
        {
            MetricSeverity sev = KpiSeverity(i);
            if (sev == MetricSeverity.Critical) return Theme.Red;
            if (sev == MetricSeverity.Warning) return Theme.Amber;
            if (i == 0 && _cpuPercent.HasValue) return Theme.PickThresholdColor(_cpuPercent.Value);
            if (i == 1) return _gpuPercent.HasValue ? Theme.PickThresholdColor(_gpuPercent.Value) : Theme.Emerald;
            if (i == 2 && _memPercent.HasValue) return Theme.PickThresholdColor(_memPercent.Value);
            return Theme.Accent;
        }

        private void DrawKpiStrip(Graphics g)
        {
            if (_kpiStripBounds.Width < 40 || _kpiStripBounds.Height < 24) return;
            if (_layerHoveredKpi != _hoveredKpi)
            {
                _layerHoveredKpi = _hoveredKpi;
                _kpiLayerDirty = true;
            }
            DrawBandLayer(g, _kpiStripBounds, ref _kpiLayer, ref _kpiLayerDirty, PaintKpiLabels, hasNativeText: true);
            LatticeChrome.DrawCardLight(g, _kpiStripBounds, _spotlight, Theme.Accent, true, 4f);
            // Cult-ui GridBeam (#18024) gliding across KPI lattice dividers
            if (_kpiTwoByTwo)
            {
                _gridBeam.DrawBeamsOnLines(g, _kpiStripBounds,
                    new float[] { _kpiStripBounds.Top + 1f, _kpiCells[0].Bottom, _kpiStripBounds.Bottom - 2f },
                    new float[] { _kpiStripBounds.Left + 1f, _kpiCells[0].Right, _kpiStripBounds.Right - 2f },
                    0.95f);
            }
            else
            {
                _gridBeam.DrawBeamsOnLines(g, _kpiStripBounds,
                    new float[] { _kpiStripBounds.Top + 1f, _kpiStripBounds.Bottom - 2f },
                    new float[] { _kpiCells[1].Left, _kpiCells[2].Left, _kpiCells[3].Left },
                    0.95f);
            }

            if (_pulses.HasActive) _pulses.Draw(g, _kpiStripBounds);
            float pulsePhase = (_ambientClock * 0.52f) % 1f;
            for (int i = 0; i < 4; i++)
            {
                Rectangle cell = _kpiCells[i];
                if (cell.Width < 36 || cell.Height < 24) continue;
                int padX = Theme.S(12);
                // Left rolling odometer KPI + Right Dashboard 10 micro-spike sparkline
                int valTop = cell.Y + Theme.S(30);
                int valH = Math.Max(Theme.S(24), cell.Bottom - valTop - Theme.S(8));
                bool showSpark = cell.Width >= Theme.S(158);
                int sparkW = showSpark ? Math.Min(Theme.S(86), Math.Max(Theme.S(52), (int)Math.Round(cell.Width * 0.36))) : 0;
                int valW = Math.Max(Theme.S(48), cell.Width - padX * 2 - (showSpark ? (sparkW + Theme.S(8)) : 0));
                var valRect = new RectangleF(cell.X + padX, valTop, valW, valH);
                string rollText = string.IsNullOrEmpty(_kpiRollers[i].CurrentText) ? "—" : _kpiRollers[i].CurrentText;
                Font kpiFont = Theme.PickFittedMonoHeadlineFont(g, rollText, valRect.Width, true);
                MetricSeverity cellSev = KpiSeverity(i);
                // Kora v2.4 3-level state rule: Critical fills entire cell in Signal Orange with OnSignal inverted ink
                Color valInk = cellSev == MetricSeverity.Critical ? Theme.OnSignal
                    : (cellSev == MetricSeverity.Warning ? Theme.Signal : Theme.TextPrimary);
                _kpiRollers[i].Draw(g, valRect, kpiFont, valInk, ContentAlignment.MiddleLeft);

                if (showSpark)
                {
                    var sparkRect = new RectangleF(cell.Right - padX - sparkW, cell.Y + Theme.S(33), sparkW, Math.Max(Theme.S(22), cell.Height - Theme.S(43)));
                    Color sparkInk = cellSev == MetricSeverity.Critical ? Theme.OnSignal : KpiAccent(i);
                    if (i == 0)
                    {
                        LatticeChrome.DrawMicroSpikeSparkline(g, sparkRect, _cpuHistArr, 100.0, sparkInk, pulsePhase);
                    }
                    else if (i == 1)
                    {
                        if (_gpuHistArr != null && _gpuHistArr.Length >= 2)
                        {
                            LatticeChrome.DrawMicroSpikeSparkline(g, sparkRect, _gpuHistArr, 100.0, sparkInk, (pulsePhase + 0.18f) % 1f);
                        }
                        else
                        {
                            int gpuPctInt = (int)Math.Round(_gpuPercent ?? (_gpuTempC ?? 0.0));
                            DrawSegmentedUsbBar(g, sparkRect, Math.Max(0, Math.Min(100, gpuPctInt)), 100, sparkInk, (pulsePhase + 0.18f) % 1f);
                        }
                    }
                    else if (i == 2)
                    {
                        // Kora v2.4 signature 40-dot Memory Matrix (10 cols x 4 rows, each dot = 2.5% RAM)
                        DrawMemoryDotMatrix40(g, sparkRect, _memPercent ?? 0.0, cellSev);
                    }
                    else
                    {
                        LatticeChrome.DrawMicroSpikeSparkline(g, sparkRect, _netDownHistArr, 0.0, sparkInk, (pulsePhase + 0.50f) % 1f);
                    }
                }
            }
        }

        private void PaintKpiLabels(Graphics g, Rectangle box)
        {
            // Outer Dashboard 10 joined hairline lattice container
            LatticeChrome.DrawLatticeCard(g, box, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, _hoveredKpi >= 0, true, 4f);

            // Inner 1px cell dividers
            using (var divPen = new Pen(Theme.Hairline, 1f))
            {
                if (_kpiTwoByTwo)
                {
                    int mx = LocalCell(0, box).Right;
                    int my = LocalCell(0, box).Bottom;
                    g.DrawLine(divPen, mx, box.Top + 1, mx, box.Bottom - 2);
                    g.DrawLine(divPen, box.Left + 1, my, box.Right - 2, my);
                }
                else
                {
                    for (int i = 1; i < 4; i++)
                    {
                        int x = LocalCell(i, box).Left;
                        g.DrawLine(divPen, x, box.Top + 1, x, box.Bottom - 2);
                    }
                }
            }

            // Clean Bento KPI strip: omit legacy + crosshairs on rounded container dividers

            // Hardware-first KPI tags with real-time frequency / thermal / power telemetry
            string cpuTag;
            if (_cpuFreqGhz.HasValue && _cpuTempC.HasValue)
                cpuTag = _cpuFreqGhz.Value.ToString("0.0") + "G · " + _cpuTempC.Value.ToString("0") + "°C";
            else if (_cpuFreqGhz.HasValue)
                cpuTag = _cpuFreqGhz.Value.ToString("0.00") + " GHz";
            else if (_cpuTempC.HasValue)
                cpuTag = _cpuTempC.Value.ToString("0") + "°C";
            else
                cpuTag = ComputeTrendTag(_cpuHistArr, "%");

            string gpuTag;
            if (_gpuTempC.HasValue && _gpuPowerW.HasValue)
                gpuTag = _gpuTempC.Value.ToString("0") + "°C · " + _gpuPowerW.Value.ToString("0") + "W";
            else if (_gpuTempC.HasValue)
                gpuTag = _gpuTempC.Value.ToString("0") + "°C";
            else if (_gpuVramPct.HasValue)
                gpuTag = "VRAM " + _gpuVramPct.Value.ToString("0") + "%";
            else if (_gpuPowerW.HasValue)
                gpuTag = _gpuPowerW.Value.ToString("0") + "W";
            else
                gpuTag = "实时采样";

            string memTag = string.IsNullOrEmpty(_memSummary) ? "物理内存" : _memSummary;
            string netTag = "↑ " + FormatShortRate(_netUpBps);

            string[] titles = new string[] { "CPU 负载", "GPU 状态", "内存占用", "网络吞吐" };
            IconKind[] icons = new IconKind[] { IconKind.Cpu, IconKind.Display, IconKind.Memory, IconKind.Network };
            string[] tags = new string[] { cpuTag, gpuTag, memTag, netTag };
            Color[] accents = new Color[]
            {
                KpiAccent(0),
                KpiAccent(1),
                KpiAccent(2),
                KpiAccent(3)
            };

            for (int i = 0; i < 4; i++)
            {
                Rectangle cell = LocalCell(i, box);
                if (cell.Width < 36 || cell.Height < 24) continue;
                bool hovered = _hoveredKpi == i;
                MetricSeverity sev = KpiSeverity(i);

                bool isCrit = sev == MetricSeverity.Critical;
                if (isCrit)
                {
                    // Kora v2.4: Critical state fills entire KPI cell in solid Signal Orange
                    using (var cb = new SolidBrush(Theme.Signal))
                    using (GraphicsPath cp = Theme.CreateRoundedRect(new RectangleF(cell.X + 2f, cell.Y + 2f, Math.Max(2f, cell.Width - 4f), Math.Max(2f, cell.Height - 4f)), Theme.Sf(12f)))
                    {
                        g.FillPath(cb, cp);
                    }
                }
                else if (hovered)
                {
                    using (var hb = new SolidBrush(Theme.WithAlpha(Theme.RowHover, Theme.IsDark ? 185 : 155)))
                    {
                        g.FillRectangle(hb, cell.X + 1, cell.Y + 1, Math.Max(1, cell.Width - 2), Math.Max(1, cell.Height - 2));
                    }
                }
                else if (sev == MetricSeverity.Warning)
                {
                    using (var ab = new SolidBrush(Theme.WithAlpha(Theme.Signal, Theme.IsDark ? 22 : 16)))
                    {
                        g.FillRectangle(ab, cell.X + 1, cell.Y + 1, Math.Max(1, cell.Width - 2), Math.Max(1, cell.Height - 2));
                    }
                }
                if ((hovered || sev == MetricSeverity.Warning) && !isCrit)
                {
                    using (var topPen = new Pen(accents[i], Theme.Sf(1.8f)))
                    {
                        g.DrawLine(topPen, cell.X + Theme.S(10), cell.Y + 1, cell.Right - Theme.S(10), cell.Y + 1);
                    }
                }

                int padX = Theme.S(12);
                int topY = cell.Y + Theme.S(9);
                float iconS = Theme.Sf(12.5f);
                Icons.Draw(g, icons[i], new RectangleF(cell.X + padX, topY + Theme.Sf(1.5f), iconS, iconS),
                    isCrit ? Theme.OnSignal : ((hovered || sev != MetricSeverity.Normal) ? accents[i] : Theme.TextMuted), Theme.Sf(1.35f));

                int tagMaxW = Math.Max(Theme.S(36), cell.Width / 2 - padX);
                TextRenderer.DrawText(g, titles[i], Theme.FontSmall,
                    new Rectangle(cell.X + padX + Theme.S(17), topY, Math.Max(Theme.S(40), cell.Width - padX * 2 - Theme.S(17) - tagMaxW), Theme.S(16)),
                    isCrit ? Theme.OnSignal : Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                Color tagColor = isCrit ? Theme.WithAlpha(Theme.OnSignal, 225)
                    : (sev == MetricSeverity.Warning ? Theme.Signal
                    : ((i == 0 && cpuTag.StartsWith("↑")) ? Theme.Signal
                    : ((i == 0 && cpuTag.StartsWith("↓")) ? Theme.LimeInk : Theme.TextMuted)));
                TextRenderer.DrawText(g, tags[i], Theme.FontMonoMicro,
                    new Rectangle(cell.Right - padX - tagMaxW, topY, tagMaxW, Theme.S(16)),
                    tagColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            }
        }

        private static string ComputeTrendTag(double[] arr, string suffix)
        {
            if (arr == null || arr.Length < 4) return "实时采样";
            double earlier = 0.0;
            for (int i = 0; i < arr.Length - 1; i++) earlier += arr[i];
            earlier /= (arr.Length - 1);
            double diff = arr[arr.Length - 1] - earlier;
            if (Math.Abs(diff) < 0.4) return "平稳 0.0" + suffix;
            return (diff > 0 ? "↑ " : "↓ ") + Math.Abs(diff).ToString("0.0") + suffix;
        }

        private static void DrawMemoryDotMatrix40(Graphics g, RectangleF rect, double memPercent, MetricSeverity sev)
        {
            // Kora v2.4: 40-dot matrix (10 cols x 4 rows, each dot = 2.5% memory)
            const int cols = 10;
            const int rows = 4;
            int lit = (int)Math.Round(Math.Max(0.0, Math.Min(100.0, memPercent)) / 2.5);
            float gapX = Theme.Sf(2.2f);
            float gapY = Theme.Sf(2.2f);
            float cellW = (rect.Width - gapX * (cols - 1)) / cols;
            float cellH = (rect.Height - gapY * (rows - 1)) / rows;
            float d = Math.Max(Theme.Sf(2.8f), Math.Min(cellW, cellH));
            float totalW = cols * d + (cols - 1) * gapX;
            float totalH = rows * d + (rows - 1) * gapY;
            float startX = rect.Right - totalW;
            float startY = rect.Top + (rect.Height - totalH) * 0.5f;

            Color onColor = sev == MetricSeverity.Critical ? Theme.OnSignal
                : (sev == MetricSeverity.Warning ? Theme.Signal : Theme.TextPrimary);
            Color offColor = sev == MetricSeverity.Critical
                ? Theme.WithAlpha(Theme.OnSignal, 56)
                : (Theme.IsDark ? Color.FromArgb(46, 43, 38) : Color.FromArgb(228, 224, 214));

            using (var onBrush = new SolidBrush(onColor))
            using (var offBrush = new SolidBrush(offColor))
            {
                int idx = 0;
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        float x = startX + c * (d + gapX);
                        float y = startY + r * (d + gapY);
                        g.FillEllipse(idx < lit ? onBrush : offBrush, x, y, d, d);
                        idx++;
                    }
                }
            }
        }

        private static void DrawSegmentedUsbBar(Graphics g, RectangleF rect, int activeCount, int totalCount, Color color, float phase)
        {
            int segs = Math.Max(6, Math.Min(14, totalCount));
            int lit = (int)Math.Round((activeCount / (double)Math.Max(1, totalCount)) * segs);
            float gap = Theme.Sf(2.2f);
            float segW = Math.Max(Theme.Sf(2.5f), (rect.Width - gap * (segs - 1)) / segs);
            float barH = Math.Min(Theme.Sf(14f), rect.Height * 0.52f);
            float y = rect.Bottom - barH - Theme.Sf(2f);
            int scanIdx = lit > 0 ? ((int)Math.Floor(phase * lit)) % lit : -1;

            for (int s = 0; s < segs; s++)
            {
                float x = rect.Left + s * (segW + gap);
                bool on = s < lit;
                bool scanHot = on && s == scanIdx;
                Color c = scanHot
                    ? Theme.LerpColor(color, Color.White, Theme.IsDark ? 0.45f : 0.25f)
                    : (on ? color : Theme.WithAlpha(Theme.HairlineStrong, Theme.IsDark ? 120 : 140));
                float hThis = scanHot ? (barH + Theme.Sf(2f)) : barH;
                float yThis = y - (hThis - barH);
                using (var br = new SolidBrush(c))
                using (GraphicsPath gp = Theme.CreateRoundedRect(new RectangleF(x, yThis, segW, hThis), Theme.Sf(1.5f)))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        private void DrawHostHeaderBadges(Graphics g, int areaX, int y, int areaW)
        {
            if (areaW < Theme.S(80)) return;

            string devVal = _connectedBtCount > 0
                ? (_connectedUsbCount + " USB + " + _connectedBtCount + " 蓝牙")
                : _connectedPorts.Count.ToString();
            string[] labels = new string[] { "外设在线", "USB 端口", "活跃进程", "网络" };
            string netVal = "↓" + FormatShortRate(_netDownBps) + " ↑" + FormatShortRate(_netUpBps);
            string[] values = new string[]
            {
                devVal,
                _totalPorts.ToString(),
                _processCount.ToString(),
                netVal
            };
            Color[] valueColors = new Color[]
            {
                Theme.TextPrimary,
                Theme.TextPrimary,
                Theme.TextPrimary,
                Theme.Accent
            };
            Color?[] dotColors = new Color?[]
            {
                Theme.Emerald,
                null,
                null,
                null
            };

            int[] widths = new int[4];
            for (int i = 0; i < 4; i++)
            {
                widths[i] = Theme.MeasureSplitBadgeWidth(labels[i], values[i], dotColors[i].HasValue) + (i == 3 ? Theme.S(2) : 0);
            }

            int gap = Theme.S(8);
            int countToDraw = 4;
            int totalW = widths[0] + widths[1] + widths[2] + widths[3] + gap * 3;
            if (totalW > areaW)
            {
                countToDraw = 3;
                totalW = widths[0] + widths[1] + widths[2] + gap * 2;
            }
            if (totalW > areaW)
            {
                countToDraw = 2;
                totalW = widths[0] + widths[1] + gap;
            }
            if (totalW > areaW)
            {
                countToDraw = 1;
                totalW = Math.Min(widths[0], areaW);
            }

            float bx = areaX + Math.Max(0f, (areaW - totalW) * 0.5f);
            float bh = Theme.Sf(22f);
            for (int i = 0; i < countToDraw; i++)
            {
                float bw = countToDraw == 1 ? totalW : widths[i];
                Theme.DrawSplitBadge(g, new RectangleF(bx, y, bw, bh), labels[i], values[i], valueColors[i], dotColors[i]);
                bx += bw + gap;
            }
        }

        private static void DrawAnimatedBeam(Graphics g, DeviceCardSlot slot, float rawPhase, Color beamColor, float intensity = 1.0f)
        {
            float clampedPhase = rawPhase < 0f ? 0f : (rawPhase > 1f ? 1f : rawPhase);
            float eased = CubicBezier.EaseInOutCubic(clampedPhase);
            float headT = eased * (1f + WirePulseLength);
            float tailT = headT - WirePulseLength;

            const int Segments = 10;
            using (var segPen = new Pen(beamColor, Theme.Sf(1.4f)))
            {
                segPen.StartCap = LineCap.Round;
                segPen.EndCap = LineCap.Round;
                for (int s = 0; s < Segments; s++)
                {
                    float f0 = s / (float)Segments;
                    float f1 = (s + 1) / (float)Segments;
                    float t0 = tailT + WirePulseLength * f0;
                    float t1 = tailT + WirePulseLength * f1;
                    if (t1 <= 0f || t0 >= 1f) continue;
                    if (t0 < 0f) t0 = 0f;
                    if (t1 > 1f) t1 = 1f;
                    if (t1 - t0 < 0.0005f) continue;

                    float u = (f0 + f1) * 0.5f;
                    int alpha = (int)Math.Round(235f * u * intensity);
                    if (alpha <= 2) continue;

                    segPen.Color = Theme.WithAlpha(beamColor, alpha);
                    segPen.Width = Theme.Sf(1.3f + 1.5f * u * intensity);
                    PointF p0 = EvalBezier(slot.WireStart, slot.WireC1, slot.WireC2, slot.WireEnd, t0);
                    PointF p1 = EvalBezier(slot.WireStart, slot.WireC1, slot.WireC2, slot.WireEnd, t1);
                    g.DrawLine(segPen, p0, p1);
                }
            }

            if (headT >= 0f && headT <= 1f)
            {
                float edgeFade = 1f;
                if (headT < 0.04f) edgeFade = headT / 0.04f;
                else if (headT > 0.96f) edgeFade = (1f - headT) / 0.04f;
                int headAlpha = (int)Math.Round(250f * edgeFade * intensity);
                if (headAlpha > 2)
                {
                    PointF headPt = EvalBezier(slot.WireStart, slot.WireC1, slot.WireC2, slot.WireEnd, headT);
                    float hr = Theme.Sf(2.2f + 0.6f * intensity);
                    Color headCore = Theme.IsDark ? Theme.LerpColor(beamColor, Color.White, 0.35f) : beamColor;
                    using (var headBrush = new SolidBrush(Theme.WithAlpha(headCore, headAlpha)))
                    {
                        g.FillEllipse(headBrush, headPt.X - hr, headPt.Y - hr, hr * 2f, hr * 2f);
                    }
                }
            }
        }

        private void DrawWorkstation(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            // Live concentric telemetry heartbeat radar rings behind workstation
            if (_isLive)
            {
                float rcx = bounds.X + bounds.Width * 0.5f;
                float rcy = bounds.Y + bounds.Height * 0.42f;
                float baseR = Math.Max(bounds.Width, bounds.Height) * 0.46f;
                for (int ring = 0; ring < 2; ring++)
                {
                    float phase = (_ambientClock * 0.36f + ring * 0.5f) % 1f;
                    float rad = baseR + phase * Theme.Sf(34f);
                    int alpha = (int)Math.Round((1f - phase) * (1f - phase) * (Theme.IsDark ? 68f : 44f));
                    if (alpha > 2)
                    {
                        using (var rp = new Pen(Theme.WithAlpha(Theme.Accent, alpha), Theme.Sf(1.1f)))
                        {
                            g.DrawEllipse(rp, rcx - rad, rcy - rad * 0.68f, rad * 2f, rad * 1.36f);
                        }
                    }
                }
            }

            DrawBandLayer(g, bounds, ref _screenLayer, ref _screenLayerDirty, PaintScreen);
            int screenH = (int)Math.Round(bounds.Height * .78);
            int inset = Theme.S(5);
            var inner = new Rectangle(bounds.X + inset, bounds.Y + inset, Math.Max(20, bounds.Width - inset * 2), Math.Max(20, screenH - inset * 2));
            // Subtle live telemetry waveform bars OR 08-kippe-progress-motion fold line when paused
            int barCount = 12;
            float barsPad = Theme.Sf(10f);
            float barsW = Math.Max(16f, inner.Width - barsPad * 2f);
            float bGap = Theme.Sf(3f);
            float bw = Math.Max(Theme.Sf(2f), (barsW - bGap * (barCount - 1)) / barCount);
            float baseLineY = inner.Bottom - Theme.Sf(16f);
            float maxBarH = Math.Max(Theme.Sf(6f), inner.Height * 0.28f);
            float cpuSeed = _cpuPercent.HasValue ? (float)Math.Max(0.18, Math.Min(1.0, _cpuPercent.Value / 100.0)) : 0.32f;
            if (!_isLive)
            {
                var foldRect = new RectangleF(inner.X + barsPad, baseLineY - maxBarH, barsW, maxBarH);
                _workstationFold.Draw(g, foldRect, Theme.Accent, Theme.Amber);
            }
            else
            {
                using (var main = new SolidBrush(Theme.WithAlpha(Theme.Accent, Theme.IsDark ? 165 : 140)))
                using (var tip = new SolidBrush(Theme.AccentBright))
                for (int b = 0; b < barCount; b++)
                {
                    float wave = 0.55f + 0.45f * (float)Math.Sin(_ambientClock * 2.8f + b * 0.72f);
                    float h = Math.Max(Theme.Sf(3f), maxBarH * (0.28f + 0.72f * cpuSeed) * wave);
                    float bx = inner.X + barsPad + b * (bw + bGap);
                    g.FillRectangle(b == barCount - 1 ? tip : main, bx, baseLineY - h, bw, h);
                }
            }

            // Caption below workstation
            int capX = _pcCaptionW > 0 ? _pcCaptionX : (bounds.X - Theme.S(30));
            int capW = _pcCaptionW > 0 ? _pcCaptionW : (bounds.Width + Theme.S(60));
            int titleTop = bounds.Bottom + Theme.S(_narrowMap ? 6 : 8);

            TextRenderer.DrawText(g, "本机工作站", Theme.FontBodyMedium,
                new Rectangle(capX, titleTop, capW, Theme.S(18)),
                Theme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            string statsLine1 = string.IsNullOrEmpty(_pcStatsLine1)
                ? ("CPU " + FormatPercent(_cpuPercent) + " | 内存 " + FormatPercent(_memPercent))
                : _pcStatsLine1;

            TextRenderer.DrawText(g, statsLine1, Theme.FontMonoMicro,
                new Rectangle(capX, titleTop + Theme.S(18), capW, Theme.S(16)),
                Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            if (!string.IsNullOrEmpty(_pcStatsLine2))
            {
                TextRenderer.DrawText(g, _pcStatsLine2, Theme.FontMonoMicro,
                    new Rectangle(capX, titleTop + Theme.S(33), capW, Theme.S(15)),
                    Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        private void PaintScreen(Graphics g, Rectangle bounds)
        {
            // Display stand & base below screen
            int screenH = (int)Math.Round(bounds.Height * 0.78);
            var screenOuter = new Rectangle(bounds.X, bounds.Y, bounds.Width, screenH);
            int standW = Theme.S(26);
            int standH = bounds.Height - screenH;
            var standRect = new Rectangle(bounds.X + (bounds.Width - standW) / 2, screenOuter.Bottom - 1, standW, Math.Max(Theme.S(10), standH - Theme.S(6)));
            int baseW = Math.Max(Theme.S(76), (int)Math.Round(bounds.Width * 0.42));
            var baseRect = new Rectangle(bounds.X + (bounds.Width - baseW) / 2, bounds.Bottom - Theme.S(6), baseW, Theme.S(6));

            Color metal = Theme.IsDark ? Color.FromArgb(62, 65, 72) : Color.FromArgb(206, 209, 216);
            Color metalBorder = Theme.IsDark ? Color.FromArgb(84, 88, 96) : Color.FromArgb(182, 185, 194);
            using (var standBrush = new SolidBrush(metal))
            using (var standPen = new Pen(metalBorder, 1f))
            {
                g.FillRectangle(standBrush, standRect);
                using (GraphicsPath bp = Theme.CreateRoundedRect(baseRect, Theme.Sf(3f)))
                {
                    g.FillPath(standBrush, bp);
                    g.DrawPath(standPen, bp);
                }
            }

            // Screen bezel
            using (GraphicsPath bezel = Theme.CreateRoundedRect(screenOuter, Theme.Sf(8f)))
            using (var bezelBrush = new SolidBrush(Color.FromArgb(22, 23, 26)))
            using (var bezelPen = new Pen(Theme.IsDark ? Color.FromArgb(72, 74, 82) : Color.FromArgb(52, 54, 60), 1.2f))
            {
                g.FillPath(bezelBrush, bezel);
                g.DrawPath(bezelPen, bezel);
            }

            // Inner wallpaper screen (pure-flat architectural mountain silhouette)
            int inset = Theme.S(5);
            var inner = new Rectangle(screenOuter.X + inset, screenOuter.Y + inset, Math.Max(20, screenOuter.Width - inset * 2), Math.Max(20, screenOuter.Height - inset * 2));
            GraphicsState st = g.Save();
            try
            {
                using (GraphicsPath innerPath = Theme.CreateRoundedRect(inner, Theme.Sf(4f)))
                {
                    g.SetClip(innerPath, CombineMode.Intersect);
                    Color skyColor = Theme.IsDark ? Color.FromArgb(42, 47, 56) : Color.FromArgb(224, 230, 238);
                    using (var sky = new SolidBrush(skyColor))
                    {
                        g.FillRectangle(sky, inner);
                    }

                    // Back mountain silhouette
                    var ridgeBack = new[]
                    {
                        new PointF(inner.X, inner.Bottom),
                        new PointF(inner.X, inner.Y + inner.Height * 0.62f),
                        new PointF(inner.X + inner.Width * 0.24f, inner.Y + inner.Height * 0.44f),
                        new PointF(inner.X + inner.Width * 0.52f, inner.Y + inner.Height * 0.58f),
                        new PointF(inner.X + inner.Width * 0.78f, inner.Y + inner.Height * 0.36f),
                        new PointF(inner.Right, inner.Y + inner.Height * 0.52f),
                        new PointF(inner.Right, inner.Bottom)
                    };
                    using (var m1 = new SolidBrush(Theme.IsDark ? Color.FromArgb(62, 70, 84) : Color.FromArgb(148, 160, 176)))
                    {
                        g.FillPolygon(m1, ridgeBack);
                    }

                    // Front mountain silhouette
                    var ridgeFront = new[]
                    {
                        new PointF(inner.X, inner.Bottom),
                        new PointF(inner.X, inner.Y + inner.Height * 0.76f),
                        new PointF(inner.X + inner.Width * 0.32f, inner.Y + inner.Height * 0.60f),
                        new PointF(inner.X + inner.Width * 0.66f, inner.Y + inner.Height * 0.74f),
                        new PointF(inner.Right, inner.Y + inner.Height * 0.64f),
                        new PointF(inner.Right, inner.Bottom)
                    };
                    using (var m2 = new SolidBrush(Theme.IsDark ? Color.FromArgb(84, 94, 110) : Color.FromArgb(96, 108, 124)))
                    {
                        g.FillPolygon(m2, ridgeFront);
                    }

                    // Subtle live activity indicator bar at bottom of screen
                    int dockW = (int)Math.Round(inner.Width * 0.46);
                    int dockH = Theme.S(6);
                    var dockRect = new RectangleF(inner.X + (inner.Width - dockW) * 0.5f, inner.Bottom - dockH - Theme.S(4), dockW, dockH);
                    using (GraphicsPath dp = Theme.CreateRoundedRect(dockRect, Theme.Sf(3f)))
                    using (var db = new SolidBrush(Color.FromArgb(175, 255, 255, 255)))
                    {
                        g.FillPath(db, dp);
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }

            // Power status dot on bottom bezel/base
            Color powerColor = _isLive ? Theme.Emerald : Theme.Amber;
            float pr = Theme.Sf(2.5f);
            using (var pb = new SolidBrush(powerColor))
            {
                g.FillEllipse(pb, bounds.X + bounds.Width * 0.5f - pr, baseRect.Y + (baseRect.Height - pr * 2f) * 0.5f, pr * 2f, pr * 2f);
            }

        }

        private void DrawDeviceCard(Graphics g, DeviceCardSlot slot, int slotIndex, bool hovered, bool focused)
        {
            float enterP = GetSlotEntranceProgress(slotIndex);
            if (enterP <= 0.01f) return;

            int dy = enterP >= 0.999f ? 0 : (int)Math.Round((1f - enterP) * Theme.Sf(8f));
            Rectangle r = dy == 0
                ? slot.Bounds
                : new Rectangle(slot.Bounds.X, slot.Bounds.Y + dy, slot.Bounds.Width, slot.Bounds.Height);

            float pressScale = (slotIndex == _pressAnimSlot) ? _slotPressScale.Value : 1f;
            bool hasScale = Math.Abs(pressScale - 1f) > 0.0005f;

            GraphicsState cardState = g.Save();
            try
            {
                if (hasScale)
                {
                    float cx = r.X + r.Width * 0.5f;
                    float cy = r.Y + r.Height * 0.5f;
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(pressScale, pressScale);
                    g.TranslateTransform(-cx, -cy);
                }

                int state = (hovered ? 1 : 0) | (focused ? 2 : 0) |
                    (slot.Port != null && slot.Port.Key == _selectedDeviceKey ? 4 : 0);
                if (slotIndex < 0 || slotIndex >= _deviceFaces.Length)
                {
                    PaintDeviceFace(g, r, slot, hovered, focused);
                    return;
                }
                if (_faceStates[slotIndex] != state)
                {
                    _faceStates[slotIndex] = state;
                    _faceDirty[slotIndex] = true;
                }
                int pad = Theme.S(5);
                Bitmap face = _deviceFaces[slotIndex];
                if (face == null || face.Width != r.Width + 2 * pad || face.Height != r.Height + 2 * pad || _faceDirty[slotIndex])
                {
                    if (face == null || face.Width != r.Width + 2 * pad || face.Height != r.Height + 2 * pad)
                    {
                        if (face != null) face.Dispose();
                        face = _deviceFaces[slotIndex] = new Bitmap(r.Width + pad * 2, r.Height + pad * 2, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    }
                    NativeTextBitmap.PaintTransparent(face, delegate(Graphics target)
                    {
                        PaintDeviceFace(target, new Rectangle(pad, pad, r.Width, r.Height), slot, hovered, focused);
                    });
                    _faceDirty[slotIndex] = false;
                }
                int x = r.X - pad, y = r.Y - pad;
                if (enterP >= .999f)
                {
                    g.DrawImageUnscaled(face, x, y);
                    if (!slot.IsMoreCard)
                        LatticeChrome.DrawCardLight(g, r, _spotlight, slot.IsSlow ? Theme.Amber : Theme.Accent, hovered && !focused && (state & 4) == 0, 4f);
                }
                else
                {
                    using (var attributes = new System.Drawing.Imaging.ImageAttributes())
                    {
                        var matrix = new System.Drawing.Imaging.ColorMatrix();
                        matrix.Matrix33 = enterP;
                        attributes.SetColorMatrix(matrix);
                        g.DrawImage(face, new Rectangle(x, y, face.Width, face.Height), 0, 0, face.Width, face.Height, GraphicsUnit.Pixel, attributes);
                    }
                }
            }
            finally { g.Restore(cardState); }
        }

        private void PaintDeviceFace(Graphics g, Rectangle r, DeviceCardSlot slot, bool hovered, bool focused)
        {
            if (slot.IsMoreCard)
            {
                Color moreBg = hovered ? Theme.RowHover : Theme.Card;
                Color moreBorder = focused ? Theme.Accent : (hovered ? Theme.HairlineStrong : Theme.Hairline);
                Color moreInk = hovered ? Theme.TextPrimary : Theme.TextMuted;

                using (GraphicsPath mp = Theme.CreateRoundedRect(r, Theme.Sf(10f)))
                using (var bg = new SolidBrush(moreBg))
                using (var pen = new Pen(moreBorder, focused ? 1.5f : 1.4f))
                {
                    if (!focused) pen.DashStyle = DashStyle.Dash;
                    g.FillPath(bg, mp);
                    g.DrawPath(pen, mp);
                }
                TextRenderer.DrawText(g, slot.MoreLabel, Theme.FontSmall, r,
                    moreInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            UsbPort port = slot.Port;
            bool selected = port != null && port.Key == _selectedDeviceKey;
            bool isBt = port != null && port.IsBluetooth;
            bool btHasBattery = isBt && port.BatteryPercent.HasValue;
            bool isCrit = btHasBattery && port.BatteryPercent.Value <= 10 && !port.IsCharging;
            bool isWarn = isCrit || slot.IsSlow || (port != null && port.HasWarning);
            bool hasHint = slot.HasDiagnostic || (port != null && !string.IsNullOrEmpty(port.DiagnosticHint));
            Color warnAccent = isCrit ? Theme.Red : Theme.Amber;

            Color fill = selected ? Theme.SelectedRow : Theme.CardSurface;
            Color border = (selected || focused) ? Theme.Accent
                : (isCrit ? Theme.Red : (isWarn ? (hovered ? Theme.Amber : Theme.AmberBorder) : (hovered ? Theme.HairlineStrong : Theme.Hairline)));
            LatticeChrome.DrawLatticeCard(g, r, fill, border, null, isWarn ? warnAccent : Theme.Accent,
                selected || focused, selected || hovered || focused, 4f);

            int thumbS = Theme.S(34);
            int thumbPad = (r.Height - thumbS) / 2;
            var thumbRect = new Rectangle(r.X + thumbPad, r.Y + thumbPad, thumbS, thumbS);
            Color thumbBg = selected ? Theme.CardSurface : (isCrit ? Theme.WithAlpha(Theme.Red, Theme.IsDark ? 42 : 28) : (isWarn ? Theme.AmberFill : Theme.Well));
            using (GraphicsPath tp = Theme.CreateRoundedRect(thumbRect, Theme.Sf(6f)))
            using (var tb = new SolidBrush(thumbBg))
            {
                g.FillPath(tb, tp);
            }

            IconKind icon = DeviceClassifier.Classify(port);
            Color iconInk = selected ? Theme.Accent : (isWarn ? warnAccent : (isBt ? Theme.Accent : Theme.TextPrimary));
            float iconS = Theme.Sf(16f);
            Icons.Draw(g, icon, new RectangleF(thumbRect.X + (thumbS - iconS) * 0.5f, thumbRect.Y + (thumbS - iconS) * 0.5f, iconS, iconS),
                iconInk, Theme.Sf(1.45f));

            int textX = thumbRect.Right + Theme.S(10);
            int rightReserve = btHasBattery ? Theme.S(50) : (hasHint ? Theme.S(22) : Theme.S(10));
            int titleW = Math.Max(Theme.S(36), r.Right - textX - rightReserve);
            int subW = Math.Max(Theme.S(36), r.Right - textX - (btHasBattery ? Theme.S(50) : Theme.S(10)));

            TextRenderer.DrawText(g, (port != null && !string.IsNullOrEmpty(port.Device)) ? port.Device : (isBt ? "蓝牙外设" : "USB 设备"), Theme.FontBodyMedium,
                new Rectangle(textX, r.Y + Theme.S(7), titleW, Theme.S(18)),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            if (btHasBattery)
            {
                int pct = Math.Max(0, Math.Min(100, port.BatteryPercent.Value));
                Color batColor = port.IsCharging
                    ? Theme.Emerald
                    : (pct <= 10 ? Theme.Red : (pct <= 20 ? Theme.Amber : Theme.Emerald));
                string batLabel = (port.IsCharging ? "⚡" : "") + pct.ToString() + "%";
                TextRenderer.DrawText(g, batLabel, Theme.FontMonoMicro,
                    new Rectangle(r.Right - Theme.S(48), r.Y + Theme.S(7), Theme.S(40), Theme.S(16)),
                    batColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Crisp mini battery capsule + fill bar aligned beneath the percentage
                float capW = Theme.Sf(24f);
                float capH = Theme.Sf(9f);
                float nubW = Theme.Sf(2f);
                float capX = r.Right - Theme.Sf(8f) - nubW - capW;
                float capY = r.Y + Theme.Sf(28f);
                var bodyRect = new RectangleF(capX, capY, capW, capH);
                using (var borderPen = new Pen(Theme.WithAlpha(batColor, Theme.IsDark ? 190 : 175), 1f))
                using (GraphicsPath bp = Theme.CreateRoundedRect(bodyRect, Theme.Sf(2f)))
                {
                    g.DrawPath(borderPen, bp);
                }
                using (var nubBrush = new SolidBrush(Theme.WithAlpha(batColor, Theme.IsDark ? 190 : 175)))
                {
                    g.FillRectangle(nubBrush, capX + capW + 0.5f, capY + capH * 0.25f, nubW, capH * 0.5f);
                }
                float innerPad = Theme.Sf(1.6f);
                float fillMaxW = Math.Max(1f, capW - innerPad * 2f);
                float fillW = Math.Max(Theme.Sf(2f), fillMaxW * (pct / 100f));
                using (var fillBrush = new SolidBrush(batColor))
                {
                    g.FillRectangle(fillBrush, capX + innerPad, capY + innerPad, fillW, Math.Max(1f, capH - innerPad * 2f));
                }
            }
            else if (hasHint)
            {
                float alertS = Theme.Sf(11f);
                var alertBox = new RectangleF(r.Right - Theme.S(18), r.Y + Theme.S(9), alertS, alertS);
                Icons.Draw(g, IconKind.Alert, alertBox, Theme.Amber, Theme.Sf(1.4f));
            }

            string sub = FormatDeviceSubtitle(port);
            string spd = DeviceClassifier.ShortSpeed(port);
            Color subInk = isCrit ? Theme.Red
                : (isWarn ? Theme.Amber
                : ((isBt && port.IsCharging) || spd == "5G" || spd == "10G+" ? Theme.Emerald : Theme.TextMuted));
            TextRenderer.DrawText(g, sub, Theme.FontMonoMicro,
                new Rectangle(textX, r.Y + Theme.S(26), subW, Theme.S(15)),
                subInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private static string FormatDeviceSubtitle(UsbPort port)
        {
            if (port == null) return "—";
            if (port.IsBluetooth)
            {
                string conn = string.IsNullOrEmpty(port.ConnectionType) ? "蓝牙" : port.ConnectionType;
                if (port.BatteryPercent.HasValue)
                {
                    if (port.IsCharging) return conn + " | 充电中";
                    if (port.BatteryPercent.Value <= 10) return conn + " | 电量危急";
                    if (port.BatteryPercent.Value <= 20) return conn + " | 电量偏低";
                    return conn + " | 无线已连接";
                }
                return conn + " | 已连接";
            }
            string spd = DeviceClassifier.ShortSpeed(port);
            string speedPart = (spd == "—") ? (port.Status ?? "—") : spd;
            string portTag = !string.IsNullOrEmpty(port.ShortPortTag)
                ? port.ShortPortTag
                : (port.Number > 0 ? "端口 " + port.Number : "");

            string sub = speedPart;
            if (!string.IsNullOrEmpty(portTag)) sub += " | " + portTag;
            if (port.IsTypeC) sub += " | Type-C";
            return sub;
        }

        private static string BuildSlotAccessibleName(DeviceCardSlot slot)
        {
            if (slot == null) return "USB 端口";
            if (slot.IsMoreCard) return string.IsNullOrEmpty(slot.MoreLabel) ? "查看全部端口" : slot.MoreLabel;
            UsbPort port = slot.Port;
            if (port == null) return "USB 设备";

            string dev = string.IsNullOrEmpty(port.Device) ? (port.IsBluetooth ? "蓝牙外设" : "USB 设备") : port.Device;
            if (port.IsBluetooth)
            {
                string btDesc = dev + " " + (string.IsNullOrEmpty(port.ConnectionType) ? "蓝牙" : port.ConnectionType);
                if (port.BatteryPercent.HasValue)
                {
                    btDesc += " 电量 " + port.BatteryPercent.Value + "%" + (port.IsCharging ? " 充电中" : "");
                }
                return btDesc;
            }
            string spd = DeviceClassifier.ShortSpeed(port);
            string tag = !string.IsNullOrEmpty(port.ShortPortTag)
                ? port.ShortPortTag
                : (port.Number > 0 ? "端口 " + port.Number : "");

            string name = dev;
            if (!string.IsNullOrEmpty(spd) && spd != "—") name += " " + spd;
            if (!string.IsNullOrEmpty(tag)) name += " " + tag;
            return name;
        }

        private void DrawRingsCard(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            DrawBandLayer(g, bounds, ref _ringFace, ref _ringFaceDirty, PaintRingFace, hasNativeText: true);
            if (_drawnCpuRing != _cpuRing.Value || _drawnMemRing != _memRing.Value || _drawnUsbRing != _usbRing.Value)
            {
                _drawnCpuRing = _cpuRing.Value;
                _drawnMemRing = _memRing.Value;
                _drawnUsbRing = _usbRing.Value;
                _ringValuesDirty = true;
            }
            DrawBandLayer(g, bounds, ref _ringValues, ref _ringValuesDirty, PaintRingValues);
            LatticeChrome.DrawCardLight(g, bounds, _spotlight, Theme.Accent, true, 3f);
            if (bounds.Width <= Theme.S(155)) return;
            int padX = bounds.Width < Theme.S(220) ? Theme.S(10) : Theme.S(14);
            bool highLoad = (_cpuPercent.HasValue && _cpuPercent.Value >= 80.0) || (_memPercent.HasValue && _memPercent.Value >= 85.0);
            Color insightCol = highLoad ? Theme.Amber : Theme.Emerald;
            float dotR = Theme.Sf(2.8f);
            float dotX = bounds.Right - padX - _ringInsightWidth + Theme.Sf(4f);
            float dotY = bounds.Y + Theme.Sf(18f);
            float sonar = (_ambientClock * 0.55f) % 1f;
            float sr = dotR + sonar * Theme.Sf(4.2f);
            int sa = (int)Math.Round((1f - sonar) * (1f - sonar) * 145f);
            if (sa > 4)
            {
                using (var sp = new Pen(Color.FromArgb(sa, insightCol), Theme.Sf(1f)))
                {
                    g.DrawEllipse(sp, dotX - sr, dotY - sr, sr * 2f, sr * 2f);
                }
            }
            using (var db = new SolidBrush(insightCol))
            {
                g.FillEllipse(db, dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f);
            }
        }

        private void PaintRingFace(Graphics g, Rectangle bounds)
        {
            LatticeChrome.DrawLatticeCard(g, bounds, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 3f);
            int padX = bounds.Width < Theme.S(220) ? Theme.S(10) : Theme.S(14);
            TextRenderer.DrawText(g, "资源分布", Theme.FontCardTitle,
                new Rectangle(bounds.X + padX, bounds.Y + Theme.S(9), Theme.S(80), Theme.S(18)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            bool highLoad = (_cpuPercent.HasValue && _cpuPercent.Value >= 80.0) || (_memPercent.HasValue && _memPercent.Value >= 85.0);
            string insight = highLoad ? "负载偏高" : "运行平稳";
            Color insightCol = highLoad ? Theme.Amber : Theme.Emerald;
            int insightW = _ringInsightWidth = TextRenderer.MeasureText(insight, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(14);
            if (bounds.Width > Theme.S(155))
            {
                TextRenderer.DrawText(g, insight, Theme.FontMicro,
                    new Rectangle(bounds.Right - padX - insightW + Theme.S(10), bounds.Y + Theme.S(9), insightW - Theme.S(10), Theme.S(18)),
                    insightCol,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
            PaintRingGauges(g, bounds, true);
        }

        private void PaintRingValues(Graphics g, Rectangle bounds)
        {
            PaintRingGauges(g, bounds, false);
        }

        private void PaintRingGauges(Graphics g, Rectangle bounds, bool face)
        {
            int padX = bounds.Width < Theme.S(220) ? Theme.S(10) : Theme.S(14);
            // Dashboard 10 (#1604) Segmented Horizontal Distribution Bar (CPU | Memory | USB proportional load strip)
            int segTop = bounds.Y + Theme.S(31);
            int innerW = Math.Max(Theme.S(90), bounds.Width - padX * 2);
            bool showSegBar = bounds.Height >= Theme.S(126);
            int gaugeTop = bounds.Y + Theme.S(34);
            if (showSegBar && !face)
            {
                float barH = Theme.Sf(7f);
                float cVal = Math.Max(0.06f, _cpuRing.Value);
                float mVal = Math.Max(0.06f, _memRing.Value);
                float uVal = Math.Max(0.06f, _usbRing.Value);
                float sum = cVal + mVal + uVal;
                float gap = Theme.Sf(3f);
                float availW = Math.Max(Theme.Sf(30f), innerW - gap * 2f);
                float w0 = Math.Max(Theme.Sf(10f), availW * (cVal / sum));
                float w1 = Math.Max(Theme.Sf(10f), availW * (mVal / sum));
                float w2 = Math.Max(Theme.Sf(8f), availW - w0 - w1);

                Color c0 = _cpuPercent.HasValue ? Theme.PickThresholdColor(_cpuPercent.Value) : Theme.Emerald;
                if (_cpuPercent.HasValue && _cpuPercent.Value < 75.0) c0 = Theme.Emerald;
                Color c1 = Theme.Accent;
                Color c2 = Theme.IsDark ? Color.FromArgb(100, 112, 134) : Color.FromArgb(132, 144, 162);

                float bx = bounds.X + padX;
                using (GraphicsPath p0 = Theme.CreateRoundedRect(new RectangleF(bx, segTop, w0, barH), barH * 0.5f))
                using (var b0 = new SolidBrush(c0)) { g.FillPath(b0, p0); }
                bx += w0 + gap;
                using (GraphicsPath p1 = Theme.CreateRoundedRect(new RectangleF(bx, segTop, w1, barH), barH * 0.5f))
                using (var b1 = new SolidBrush(c1)) { g.FillPath(b1, p1); }
                bx += w1 + gap;
                using (GraphicsPath p2 = Theme.CreateRoundedRect(new RectangleF(bx, segTop, w2, barH), barH * 0.5f))
                using (var b2 = new SolidBrush(c2)) { g.FillPath(b2, p2); }

            }
            if (showSegBar) gaugeTop = segTop + Theme.S(14);

            int colW = innerW / 3;
            int maxOuterH = Math.Max(Theme.S(34), bounds.Bottom - gaugeTop - Theme.S(34));
            int maxOuterW = Math.Max(Theme.S(34), colW - Theme.S(4));
            int outerDiam = Math.Min(Theme.S(94), Math.Min(maxOuterW, maxOuterH));

            Color cpuColor = _cpuPercent.HasValue ? Theme.PickThresholdColor(_cpuPercent.Value) : Theme.Emerald;
            if (_cpuPercent.HasValue && _cpuPercent.Value < 75.0) cpuColor = Theme.Emerald;
            Color memColor = _memPercent.HasValue ? Theme.PickThresholdColor(_memPercent.Value) : Theme.Accent;

            string cpuPctText = _cpuPercent.HasValue ? ((int)Math.Round(_cpuPercent.Value) + "%") : "—";
            string cpuDetail = _gpuPercent.HasValue ? ("GPU " + ((int)Math.Round(_gpuPercent.Value)) + "%") : "实时负载";
            DrawSingleRing(g, bounds.X + padX, colW, gaugeTop, outerDiam, _cpuRing.Value, cpuColor, cpuPctText, "CPU", cpuDetail, face);

            string memPctText = _memPercent.HasValue ? ((int)Math.Round(_memPercent.Value) + "%") : "—";
            string memDetail = string.IsNullOrEmpty(_memSummary) ? "物理内存" : _memSummary;
            DrawSingleRing(g, bounds.X + padX + colW, colW, gaugeTop, outerDiam, _memRing.Value, memColor, memPctText, "内存", memDetail, face);

            int usbPct = _totalPorts > 0 ? (int)Math.Round(_connectedPorts.Count * 100.0 / _totalPorts) : 0;
            string usbPctText = _totalPorts > 0 ? (usbPct + "%") : "—";
            string usbDetail = _connectedPorts.Count + "/" + _totalPorts;
            DrawSingleRing(g, bounds.X + padX + colW * 2, colW, gaugeTop, outerDiam, _usbRing.Value, Theme.Emerald, usbPctText, "USB", usbDetail, face);
        }

        // 21st.dev #47563 Radial Progress (infiniterraetincelle): precision 36-tick radial gauge
        private static void DrawSingleRing(Graphics g, int colX, int colW, int gaugeTop, int outerDiam,
            float fraction, Color arcColor, string pctText, string titleText, string detailText, bool face)
        {
            bool compact = outerDiam < Theme.S(54);
            float strokeW = Theme.Sf(compact ? 3.5f : 4.2f);
            float tickGap = Theme.Sf(compact ? 1.8f : 2.2f);
            float majorLen = Theme.Sf(compact ? 3.2f : 4.2f);
            float minorLen = Theme.Sf(compact ? 1.7f : 2.2f);
            float tickExpand = strokeW * 0.5f + tickGap + majorLen;
            float ringDiam = Math.Max(Theme.Sf(20f), outerDiam - tickExpand * 2f);
            float r = ringDiam * 0.5f;

            float cx = colX + colW * 0.5f;
            float cy = gaugeTop + outerDiam * 0.5f;
            var ringRect = new RectangleF(cx - r, cy - r, ringDiam, ringDiam);

            Color trackColor = Theme.WithAlpha(arcColor, Theme.IsDark ? 36 : 26);
            if (face)
            using (var trackPen = new Pen(trackColor, strokeW))
            {
                g.DrawEllipse(trackPen, ringRect);
            }

            float clampedFrac = Math.Max(0f, Math.Min(1f, fraction));
            float sweep = clampedFrac * 360f;
            if (!face && sweep >= 1.5f)
            {
                using (var arcPen = new Pen(arcColor, strokeW))
                {
                    arcPen.StartCap = LineCap.Round;
                    arcPen.EndCap = LineCap.Round;
                    g.DrawArc(arcPen, ringRect, -90f, sweep);
                }
            }

            float innerTickR = r + strokeW * 0.5f + tickGap;
            Color activeTickColor = Theme.WithAlpha(arcColor, Theme.IsDark ? 175 : 155);
            Color inactiveTickColor = Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 42 : 34);
            float majorW = Theme.Sf(1.4f);
            float minorW = Theme.Sf(1.0f);
            using (var activeMajorPen = new Pen(activeTickColor, majorW))
            using (var activeMinorPen = new Pen(activeTickColor, minorW))
            using (var inactiveMajorPen = new Pen(inactiveTickColor, majorW))
            using (var inactiveMinorPen = new Pen(inactiveTickColor, minorW))
            {
                activeMajorPen.StartCap = LineCap.Round;
                activeMajorPen.EndCap = LineCap.Round;
                activeMinorPen.StartCap = LineCap.Round;
                activeMinorPen.EndCap = LineCap.Round;
                inactiveMajorPen.StartCap = LineCap.Round;
                inactiveMajorPen.EndCap = LineCap.Round;
                inactiveMinorPen.StartCap = LineCap.Round;
                inactiveMinorPen.EndCap = LineCap.Round;

                for (int idx = 0; idx < 36; idx++)
                {
                    bool major = (idx % 6) == 0;
                    bool active = !face && clampedFrac > 0.005f && (idx / 36f) <= clampedFrac;
                    if (!face && !active) continue;
                    double angleRad = (-90.0 + idx * 10.0) * (Math.PI / 180.0);
                    float cos = (float)Math.Cos(angleRad);
                    float sin = (float)Math.Sin(angleRad);
                    float outerTickR = innerTickR + (major ? majorLen : minorLen);
                    Pen p = active ? (major ? activeMajorPen : activeMinorPen)
                                   : (major ? inactiveMajorPen : inactiveMinorPen);
                    g.DrawLine(p,
                        cx + cos * innerTickR, cy + sin * innerTickR,
                        cx + cos * outerTickR, cy + sin * outerTickR);
                }
            }

            if (!face) return;
            float innerClear = Math.Max(Theme.Sf(12f), ringDiam - strokeW - Theme.Sf(2f));
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            Font pctFont = Theme.FontBodyMedium;
            if (TextRenderer.MeasureText(pctText, pctFont, new Size(int.MaxValue, int.MaxValue), measureFlags).Width > innerClear)
            {
                pctFont = Theme.FontMonoSmall;
                if (TextRenderer.MeasureText(pctText, pctFont, new Size(int.MaxValue, int.MaxValue), measureFlags).Width > innerClear)
                {
                    pctFont = Theme.FontMonoMicro;
                }
            }
            TextRenderer.DrawText(g, pctText, pctFont,
                Rectangle.Round(new RectangleF(cx - r, cy - r, ringDiam, ringDiam)),
                Theme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            int labelTop = (int)Math.Round(cy + outerDiam * 0.5f) + Theme.S(4);
            TextRenderer.DrawText(g, titleText, Theme.FontMicro,
                new Rectangle(colX, labelTop, colW, Theme.S(14)),
                Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            TextRenderer.DrawText(g, detailText, Theme.FontMonoMicro,
                new Rectangle(colX, labelTop + Theme.S(14), colW, Theme.S(14)),
                Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawListLight(Graphics g, Rectangle bounds, bool active)
        {
            if (active)
            {
                var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                using (GraphicsPath path = Theme.CreateRoundedRect(rect, Theme.Sf(3)))
                using (var border = new Pen(Theme.Hairline, Theme.Sf(1.25f)))
                    g.DrawPath(border, path);
                LatticeChrome.DrawCornerCrosshairs(g, rect, Theme.Sf(3), Theme.AccentBright, .55f);
            }
            LatticeChrome.DrawCardLight(g, bounds, _spotlight, Theme.Accent, !active, 3f);
        }

        private static void DrawListLink(Graphics g, Rectangle bounds, bool hovered)
        {
            TextRenderer.DrawText(g, "查看全部", Theme.FontSmall, bounds, hovered ? Theme.TextPrimary : Theme.Accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawListHover(Graphics g, Rectangle bounds, Rectangle first, Rectangle last, float y, float alpha,
            int indicatorPad, ref Bitmap layer, ref bool dirty, Action<Graphics, Rectangle> paint)
        {
            var rows = Rectangle.FromLTRB(first.X, first.Y, first.Right, last.Bottom);
            var glide = new RectangleF(first.X, bounds.Y + y, first.Width, first.Height);
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(rows, CombineMode.Intersect);
                using (GraphicsPath shape = Theme.CreateRoundedRect(glide, Theme.Sf(4)))
                    g.SetClip(shape, CombineMode.Intersect);
                DrawBandLayer(g, bounds, ref layer, ref dirty, paint, alpha, hasNativeText: true);
                float pad = Theme.Sf(indicatorPad);
                var bar = new RectangleF(glide.X + Theme.Sf(1), glide.Y + pad, Theme.Sf(2.2f), Math.Max(4f, glide.Height - 2 * pad));
                using (GraphicsPath line = Theme.CreateRoundedRect(bar, Theme.Sf(1.1f)))
                using (var ink = new SolidBrush(Theme.WithAlpha(Theme.Accent, (int)Math.Round(Math.Min(1f, alpha) * 255))))
                    g.FillPath(ink, line);
            }
            finally { g.Restore(state); }
        }

        private static RectangleF ProcessBarBounds(Rectangle row, out int nameWidth)
        {
            int rightStats = Theme.S(112);
            nameWidth = Math.Min(Theme.S(145), Math.Max(Theme.S(64),
                Math.Min((int)Math.Round(row.Width * .42), row.Width - rightStats - Theme.S(36))));
            int left = row.X + Theme.S(12) + nameWidth;
            int width = row.Right - rightStats - left - Theme.S(8);
            float height = Theme.Sf(5);
            return width >= Theme.S(16) ? new RectangleF(left, row.Y + (row.Height - height) * .5f, width, height) : RectangleF.Empty;
        }

        private void DrawProcessBars(Graphics g)
        {
            int count = Math.Min(_procRows.Count, Math.Min(_topProcesses.Count, _procBarTweens.Length));
            for (int i = 0; i < count; i++)
            {
                int nameWidth;
                RectangleF track = ProcessBarBounds(_procRows[i].Bounds, out nameWidth);
                float width = track.Width * Math.Max(0f, Math.Min(1f, _procBarTweens[i].Value));
                if (width < 2f || !g.IsVisible(track)) continue;
                var fill = new RectangleF(track.X, track.Y, Math.Max(Theme.Sf(4), width), track.Height);
                // Kora v2.4: Rank #1 process bar uses LimeInk (or Signal if hot), remaining bars stay calm monochrome
                double procCpu = _topProcesses[i].Cpu ?? 0.0;
                Color barColor = procCpu >= 75.0 ? Theme.Signal
                    : (i == 0 ? Theme.LimeInk : (Theme.IsDark ? Color.FromArgb(128, 122, 112) : Color.FromArgb(148, 143, 132)));
                using (GraphicsPath path = Theme.CreateRoundedRect(fill, track.Height * .5f))
                using (var brush = new SolidBrush(barColor))
                    g.FillPath(brush, path);
            }
        }

        private void DrawEventPacket(Graphics g, Rectangle bounds)
        {
            if (_evRowBounds.Count < 2) return;
            int rowH = Theme.S(38), rowGap = Theme.S(4);
            float spineX = bounds.X + Theme.Sf(24), markerR = Theme.Sf(10) + .5f;
            float firstCenterY = bounds.Y + Theme.S(40) + rowH * .5f;
            float lastCenterY = firstCenterY + (_evRowBounds.Count - 1) * (rowH + rowGap);
            // Animated cobalt light packet gliding down the vertical timeline spine
            float spineLen = Math.Max(12f, lastCenterY - firstCenterY);
            float pktPhase = (_ambientClock * 0.42f) % 1.35f;
            if (pktPhase <= 1f)
            {
                float py = firstCenterY + CubicBezier.EaseInOutCubic(pktPhase) * spineLen;
                float segHalf = Theme.Sf(14f);
                float y1 = Math.Max(firstCenterY, py - segHalf);
                float y2 = Math.Min(lastCenterY, py + segHalf);
                if (y2 - y1 > 2f)
                {
                    using (var lg = new LinearGradientBrush(new PointF(spineX, y1), new PointF(spineX, y2), Color.Transparent, Color.Transparent))
                    {
                        var cb = new ColorBlend(3);
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb(0, Theme.Accent),
                            Color.FromArgb(Theme.IsDark ? 220 : 185, Theme.IsDark ? Theme.AccentBright : Theme.Accent),
                            Color.FromArgb(0, Theme.Accent)
                        };
                        lg.InterpolationColors = cb;
                        using (var pp = new Pen(lg, Theme.Sf(1.8f)))
                        {
                            // The original spine runs behind each opaque event marker.
                            for (int row = 0; row < _evRowBounds.Count - 1; row++)
                            {
                                float cy = firstCenterY + row * (rowH + rowGap);
                                float from = Math.Max(y1, cy + markerR);
                                float to = Math.Min(y2, cy + rowH + rowGap - markerR);
                                if (to > from) g.DrawLine(pp, spineX, from, spineX, to);
                            }
                        }
                    }
                }
            }
        }

        private void DrawProcessesCard(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            DrawBandLayer(g, bounds, ref _procFace, ref _procFaceDirty, PaintProcessFace, hasNativeText: true);
            int count = _procRows.Count;
            if (count > 0 && _procHoverAlpha.Value > .01f)
            {
                Rectangle first = _procRows[0].Bounds;
                Rectangle last = _procRows[count - 1].Bounds;
                DrawListHover(g, bounds, first, last, _procHoverY.Value, _procHoverAlpha.Value, 5,
                    ref _procHoverFace, ref _procHoverFaceDirty, PaintProcessHoverFace);
            }
            DrawListLight(g, bounds, _hoveredProcRow >= 0);
            DrawProcessBars(g);
            DrawListLink(g, _procMoreBounds, _hoveredProcMore);
        }

        private void PaintProcessFace(Graphics g, Rectangle bounds)
        {
            PaintProcessContent(g, bounds, false);
        }

        private void PaintProcessHoverFace(Graphics g, Rectangle bounds)
        {
            PaintProcessContent(g, bounds, true);
        }

        private void PaintProcessContent(Graphics g, Rectangle bounds, bool highlighted)
        {
            if (highlighted)
            {
                using (var fill = new SolidBrush(Theme.RowHover)) g.FillRectangle(fill, bounds);
            }
            else
            {
                LatticeChrome.DrawLatticeCard(g, bounds, Theme.CardSurface, Theme.Hairline, null, Theme.Accent, false, true, 3f);
            }            using (var hSep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(hSep, bounds.X + 1, bounds.Y + Theme.S(34), bounds.Right - 2, bounds.Y + Theme.S(34));
            }

            int pad = Theme.S(16);
            Icons.Draw(g, IconKind.Process, new RectangleF(bounds.X + pad, bounds.Y + Theme.Sf(13f), Theme.Sf(14f), Theme.Sf(14f)),
                Theme.Accent, Theme.Sf(1.4f));
            TextRenderer.DrawText(g, "活跃进程", Theme.FontCardTitle,
                new Rectangle(bounds.X + Theme.S(36), bounds.Y + Theme.S(10), Theme.S(120), Theme.S(20)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            if (_topProcesses.Count == 0 || _procRows.Count == 0)
            {
                TextRenderer.DrawText(g, "正在统计进程占用…", Theme.FontSmall,
                    new Rectangle(bounds.X + pad, bounds.Y + Theme.S(52), Math.Max(Theme.S(40), bounds.Width - pad * 2), Theme.S(24)),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            int count = Math.Min(_topProcesses.Count, _procRows.Count);
            for (int i = 0; i < count; i++)
            {
                ProcessSample p = _topProcesses[i];
                Rectangle rowRect = _procRows[i].Bounds;
                rowRect.Offset(bounds.X - _procCardBounds.X, bounds.Y - _procCardBounds.Y);
                int rowH = rowRect.Height;

                int nameW;
                RectangleF barTrack = ProcessBarBounds(rowRect, out nameW);
                TextRenderer.DrawText(g, p.Name, Theme.FontBody,
                    new Rectangle(rowRect.X + Theme.S(8), rowRect.Y, nameW, rowH),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (!barTrack.IsEmpty)
                {
                    using (GraphicsPath bt = Theme.CreateRoundedRect(barTrack, barTrack.Height * .5f))
                    using (var tb = new SolidBrush(Theme.Field))
                        g.FillPath(tb, bt);
                }

                TextRenderer.DrawText(g, FormatPercent(p.Cpu), Theme.FontMonoSmall,
                    new Rectangle(rowRect.Right - Theme.S(112), rowRect.Y, Theme.S(48), rowH),
                    Theme.TextPrimary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                TextRenderer.DrawText(g, FormatBytes(p.WorkingSet), Theme.FontMonoMicro,
                    new Rectangle(rowRect.Right - Theme.S(60), rowRect.Y, Theme.S(52), rowH),
                    Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        private void DrawRecentEventsCard(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            DrawBandLayer(g, bounds, ref _eventFace, ref _eventFaceDirty, PaintEventFace, hasNativeText: true);
            int count = _evRowBounds.Count;
            if (count > 0 && _evHoverAlpha.Value > .01f)
            {
                Rectangle first = _evRowBounds[0];
                Rectangle last = _evRowBounds[count - 1];
                DrawListHover(g, bounds, first, last, _evHoverY.Value, _evHoverAlpha.Value, 6,
                    ref _eventHoverFace, ref _eventHoverFaceDirty, PaintEventHoverFace);
            }
            DrawListLight(g, bounds, _hoveredEvRow >= 0);
            DrawEventPacket(g, bounds);
            DrawListLink(g, _eventsMoreBounds, _hoveredEventsMore);
        }

        private void PaintEventFace(Graphics g, Rectangle bounds)
        {
            PaintEventContent(g, bounds, false);
        }

        private void PaintEventHoverFace(Graphics g, Rectangle bounds)
        {
            PaintEventContent(g, bounds, true);
        }

        private void PaintEventContent(Graphics g, Rectangle bounds, bool highlighted)
        {
            if (highlighted)
            {
                using (var fill = new SolidBrush(Theme.RowHover)) g.FillRectangle(fill, bounds);
            }
            else
            {
                LatticeChrome.DrawLatticeCard(g, bounds, Theme.CardSurface, Theme.Hairline, null, Theme.Accent, false, true, 3f);
            }            using (var hSep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(hSep, bounds.X + 1, bounds.Y + Theme.S(34), bounds.Right - 2, bounds.Y + Theme.S(34));
            }

            int pad = Theme.S(16);
            Icons.Draw(g, IconKind.Timeline, new RectangleF(bounds.X + pad, bounds.Y + Theme.Sf(13f), Theme.Sf(14f), Theme.Sf(14f)),
                Theme.Accent, Theme.Sf(1.4f));
            TextRenderer.DrawText(g, "最近活动", Theme.FontCardTitle,
                new Rectangle(bounds.X + Theme.S(36), bounds.Y + Theme.S(10), Theme.S(76), Theme.S(20)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            // Top-right #518 Split Badges: TCP | count and UDP | count
            int badgeLeftLimit = bounds.X + Theme.S(104);
            int badgeRightLimit = bounds.X + (_eventsMoreBounds.Left - _eventsCardBounds.X) - Theme.S(8);
            int availBadgeW = badgeRightLimit - badgeLeftLimit;
            float badgeH = Theme.Sf(20f);
            float badgeY = bounds.Y + Theme.Sf(10f);
            if (_networkTables == 0)
            {
                int naW = Theme.MeasureSplitBadgeWidth("网络", "不可读", false);
                if (naW <= availBadgeW)
                {
                    Theme.DrawSplitBadge(g, new RectangleF(badgeRightLimit - naW, badgeY, naW, badgeH), "网络", "不可读", Theme.TextMuted, null);
                }
            }
            else
            {
                string tcpVal = _tcpCount.ToString();
                string udpVal = _udpCount.ToString();
                int tcpW = Theme.MeasureSplitBadgeWidth("TCP", tcpVal, false);
                int udpW = Theme.MeasureSplitBadgeWidth("UDP", udpVal, false);
                int badgeGap = Theme.S(6);
                if (tcpW + badgeGap + udpW <= availBadgeW)
                {
                    float udpX = badgeRightLimit - udpW;
                    float tcpX = udpX - badgeGap - tcpW;
                    Theme.DrawSplitBadge(g, new RectangleF(tcpX, badgeY, tcpW, badgeH), "TCP", tcpVal, Theme.Accent, null);
                    Theme.DrawSplitBadge(g, new RectangleF(udpX, badgeY, udpW, badgeH), "UDP", udpVal, Theme.TextSecondary, null);
                }
                else if (tcpW <= availBadgeW)
                {
                    Theme.DrawSplitBadge(g, new RectangleF(badgeRightLimit - tcpW, badgeY, tcpW, badgeH), "TCP", tcpVal, Theme.Accent, null);
                }
            }

            if (_recentEvents.Count == 0)
            {
                TextRenderer.DrawText(g, "等待捕获 USB 插拔或进程变动", Theme.FontSmall,
                    new Rectangle(bounds.X + pad, bounds.Y + Theme.S(58), Math.Max(Theme.S(40), bounds.Width - pad * 2), Theme.S(24)),
                    Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            // 21st.dev #35051 Timeline: continuous 1px vertical spine + circular semantic markers
            int rowH = Theme.S(38);
            int rowGap = Theme.S(4);
            int startY = bounds.Y + Theme.S(40);
            int availEvH = Math.Max(rowH, bounds.Bottom - Theme.S(10) - startY);
            int visibleEvents = Math.Max(1, Math.Min(_recentEvents.Count, (availEvH + rowGap) / (rowH + rowGap)));
            float spineX = bounds.X + Theme.Sf(24f);
            float markerD = Theme.Sf(20f);
            float markerR = markerD * 0.5f;

            if (visibleEvents > 1)
            {
                float firstCenterY = startY + rowH * 0.5f;
                float lastCenterY = startY + (visibleEvents - 1) * (rowH + rowGap) + rowH * 0.5f;
                using (var spinePen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(spinePen, spineX, firstCenterY, spineX, lastCenterY);
                }

            }

            int contentX = bounds.X + Theme.S(42);
            int contentRight = bounds.Right - Theme.S(14);
            int contentW = Math.Max(Theme.S(60), contentRight - contentX);
            int timeW = Theme.S(54);
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            int y = startY;
            for (int i = 0; i < visibleEvents; i++)
            {
                TimelineEntry ev = _recentEvents[i];
                float centerY = y + rowH * 0.5f;

                Color mFill = Theme.Well;
                Color mBorder = Theme.HairlineStrong;
                Color mInk = Theme.TextMuted;
                if (ev.Icon == IconKind.UsbIn)
                {
                    mFill = Theme.EmeraldFill;
                    mBorder = Theme.EmeraldBorder;
                    mInk = Theme.Emerald;
                }
                else if (ev.Icon == IconKind.UsbOut)
                {
                    mFill = Theme.AmberFill;
                    mBorder = Theme.AmberBorder;
                    mInk = Theme.Amber;
                }
                else if (ev.Icon == IconKind.ProcStart)
                {
                    mFill = Theme.AccentFill;
                    mBorder = Theme.AccentBorder;
                    mInk = Theme.Accent;
                }

                var markerRect = new RectangleF(spineX - markerR, centerY - markerR, markerD, markerD);
                using (var baseBg = new SolidBrush(Theme.CardSurface))
                using (var tintBg = new SolidBrush(mFill))
                using (var mPen = new Pen(mBorder, 1f))
                {
                    g.FillEllipse(baseBg, markerRect);
                    g.FillEllipse(tintBg, markerRect);
                    g.DrawEllipse(mPen, markerRect);
                }
                float iconS = Theme.Sf(11f);
                Icons.Draw(g, ev.Icon, new RectangleF(spineX - iconS * 0.5f, centerY - iconS * 0.5f, iconS, iconS),
                    mInk, Theme.Sf(1.35f));

                TextRenderer.DrawText(g, ev.Time.ToString("HH:mm:ss"), Theme.FontMonoMicro,
                    new Rectangle(contentRight - timeW, y + Theme.S(3), timeW, Theme.S(17)),
                    Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                string kindText = ev.Kind ?? "";
                int tagW = string.IsNullOrEmpty(kindText)
                    ? 0
                    : TextRenderer.MeasureText(kindText, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(10);
                int availTopW = Math.Max(Theme.S(36), contentW - timeW - Theme.S(6));
                int maxTitleW = tagW > 0 ? Math.Max(Theme.S(28), availTopW - tagW - Theme.S(6)) : availTopW;
                string subjectText = string.IsNullOrEmpty(ev.Subject) ? "—" : ev.Subject;
                int naturalTitleW = TextRenderer.MeasureText(subjectText, Theme.FontBodyMedium, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(2);
                int drawTitleW = Math.Min(naturalTitleW, maxTitleW);

                TextRenderer.DrawText(g, subjectText, Theme.FontBodyMedium,
                    new Rectangle(contentX, y + Theme.S(2), drawTitleW, Theme.S(18)),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (tagW > 0 && contentX + drawTitleW + Theme.S(6) + tagW <= contentRight - timeW - Theme.S(4))
                {
                    var tagRect = new RectangleF(contentX + drawTitleW + Theme.Sf(6f), y + Theme.Sf(3f), tagW, Theme.Sf(16f));
                    using (GraphicsPath tp = Theme.CreateRoundedRect(tagRect, Theme.Sf(4f)))
                    using (var tb = new SolidBrush(mFill))
                    using (var tPen = new Pen(mBorder, 1f))
                    {
                        g.FillPath(tb, tp);
                        g.DrawPath(tPen, tp);
                    }
                    TextRenderer.DrawText(g, kindText, Theme.FontMicro, Rectangle.Round(tagRect), mInk,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                string whereText = string.IsNullOrEmpty(ev.Where) ? "—" : ev.Where;
                TextRenderer.DrawText(g, whereText, Theme.FontMonoMicro,
                    new Rectangle(contentX, y + Theme.S(21), contentW, Theme.S(15)),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (i < visibleEvents - 1)
                {
                    int sepY = y + rowH + rowGap / 2;
                    using (var rowSep = new Pen(Theme.Hairline, 1f))
                    {
                        g.DrawLine(rowSep, contentX, sepY, contentRight, sepY);
                    }
                }

                y += rowH + rowGap;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m)) return;
            const int WmPaint = 0x000F, WmPrint = 0x0317, WmPrintClient = 0x0318;
            if (m.Msg != WmPaint && m.Msg != WmPrint && m.Msg != WmPrintClient) { base.WndProc(ref m); return; }
            Region previous = _paintRegion;
            _paintRegion = null;
            try
            {
                if (m.Msg == WmPaint && m.WParam == IntPtr.Zero)
                {
                    // A moving beam and a distant hover can damage disjoint areas.
                    // WinForms exposes their enclosing rectangle to its back buffer.
                    IntPtr region = CreateRectRgn(0, 0, 0, 0);
                    if (region != IntPtr.Zero)
                    {
                        try { if (GetUpdateRgn(m.HWnd, region, false) == 3) _paintRegion = Region.FromHrgn(region); }
                        finally { DeleteObject(region); }
                    }
                }
                base.WndProc(ref m);
            }
            finally
            {
                if (_paintRegion != null) _paintRegion.Dispose();
                _paintRegion = previous;
            }
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("user32.dll")] private static extern int GetUpdateRgn(IntPtr window, IntPtr region, bool erase);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr gdiObject);

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>(_slots.Count + 2);
            if (IsDisposed) return nodes;

            Rectangle client = ClientRectangle;
            for (int i = 0; i < _slots.Count; i++)
            {
                DeviceCardSlot slot = _slots[i];
                if (slot.IsMoreCard)
                {
                    Rectangle bounds = slot.Bounds;
                    nodes.Add(new UiaVirtualNode
                    {
                        StableId = "card:more",
                        Name = string.IsNullOrEmpty(slot.MoreLabel) ? "查看全部端口" : slot.MoreLabel,
                        ControlTypeId = ControlType.Button.Id,
                        ClientBounds = bounds,
                        IsSelected = false,
                        IsOffscreen = bounds.IsEmpty || !client.IntersectsWith(bounds),
                        InvokeAction = delegate
                        {
                            if (!IsDisposed && OpenUsbRequested != null) OpenUsbRequested(this, EventArgs.Empty);
                        }
                    });
                }
                else if (slot.Port != null)
                {
                    string key = slot.Port.Key ?? "";
                    string stableKey = string.IsNullOrEmpty(key) ? ("slot:" + i) : key;
                    string dev = string.IsNullOrEmpty(slot.Port.Device) ? "USB 设备" : slot.Port.Device;
                    string sub = FormatDeviceSubtitle(slot.Port);
                    Rectangle bounds = slot.Bounds;
                    nodes.Add(new UiaVirtualNode
                    {
                        StableId = "card:" + stableKey,
                        Name = string.IsNullOrEmpty(sub) ? dev : (dev + " " + sub),
                        ControlTypeId = ControlType.Button.Id,
                        ClientBounds = bounds,
                        IsSelected = !string.IsNullOrEmpty(key) && string.Equals(key, _selectedDeviceKey, StringComparison.OrdinalIgnoreCase),
                        IsOffscreen = bounds.IsEmpty || !client.IntersectsWith(bounds),
                        InvokeAction = delegate { TriggerDeviceByKey(key); }
                    });
                }
            }

            if (!_procMoreBounds.IsEmpty)
            {
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "btn:more-processes",
                    Name = "查看全部活跃进程",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = _procMoreBounds,
                    IsSelected = false,
                    IsOffscreen = !client.IntersectsWith(_procMoreBounds),
                    InvokeAction = delegate
                    {
                        if (!IsDisposed && OpenProcessesRequested != null) OpenProcessesRequested(this, EventArgs.Empty);
                    }
                });
            }

            if (!_eventsMoreBounds.IsEmpty)
            {
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "btn:more-activity",
                    Name = "查看全部最近活动",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = _eventsMoreBounds,
                    IsSelected = false,
                    IsOffscreen = !client.IntersectsWith(_eventsMoreBounds),
                    InvokeAction = delegate
                    {
                        if (!IsDisposed && OpenActivityRequested != null) OpenActivityRequested(this, EventArgs.Empty);
                    }
                });
            }

            return nodes;
        }

        private void TriggerDeviceByKey(string key)
        {
            if (IsDisposed || string.IsNullOrEmpty(key)) return;
            for (int i = 0; i < _slots.Count; i++)
            {
                DeviceCardSlot s = _slots[i];
                if (!s.IsMoreCard && s.Port != null && string.Equals(s.Port.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _focusedSlot = i;
                    EnsureSlotVisible(i);
                    ApplyScrollOffset();
                    ActivateSlot(s);
                    Invalidate();
                    return;
                }
            }
            for (int i = 0; i < _connectedPorts.Count; i++)
            {
                if (string.Equals(_connectedPorts[i].Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    if (DeviceClicked != null) DeviceClicked(this, _connectedPorts[i]);
                    return;
                }
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SpatialOverviewAccessibleObject(this);
        }

        private void InvokeFromAccessibility(Action action)
        {
            if (IsDisposed || action == null) return;
            if (InvokeRequired)
            {
                try { Invoke(action); } catch (Exception) { }
            }
            else
            {
                action();
            }
        }

        private void TriggerSlotFromAccessibility(int slotIndex)
        {
            InvokeFromAccessibility(delegate
            {
                if (slotIndex >= 0 && slotIndex < _slots.Count)
                {
                    _focusedSlot = slotIndex;
                    EnsureSlotVisible(slotIndex);
                    ApplyScrollOffset();
                    ActivateSlot(_slots[slotIndex]);
                    Invalidate();
                }
            });
        }

        private void TriggerOpenProcessesFromAccessibility()
        {
            InvokeFromAccessibility(delegate
            {
                if (OpenProcessesRequested != null) OpenProcessesRequested(this, EventArgs.Empty);
            });
        }

        private void TriggerOpenActivityFromAccessibility()
        {
            InvokeFromAccessibility(delegate
            {
                if (OpenActivityRequested != null) OpenActivityRequested(this, EventArgs.Empty);
            });
        }

        private sealed class SpatialOverviewAccessibleObject : ControlAccessibleObject
        {
            private readonly SpatialOverviewView _owner;

            public SpatialOverviewAccessibleObject(SpatialOverviewView owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Grouping; }
            }

            public override string Name
            {
                get { return "空间工作站总览"; }
            }

            public override int GetChildCount()
            {
                if (_owner.IsDisposed) return 0;
                return _owner._slots.Count + 2;
            }

            public override AccessibleObject GetChild(int index)
            {
                int slotCount = _owner._slots.Count;
                if (index < 0 || index >= slotCount + 2) return null;
                return new SpatialActionAccessibleObject(this, _owner, index);
            }

            public override AccessibleObject HitTest(int x, int y)
            {
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return base.HitTest(x, y);
                Point clientPt = _owner.PointToClient(new Point(x, y));
                for (int i = 0; i < _owner._slots.Count; i++)
                {
                    if (_owner._slots[i].Bounds.Contains(clientPt))
                        return GetChild(i);
                }
                Rectangle procMore = _owner._procMoreBounds;
                if (procMore.Contains(clientPt))
                    return GetChild(_owner._slots.Count);
                Rectangle eventsMore = _owner._eventsMoreBounds;
                if (eventsMore.Contains(clientPt))
                    return GetChild(_owner._slots.Count + 1);
                return base.HitTest(x, y);
            }
        }

        private sealed class SpatialActionAccessibleObject : AccessibleObject
        {
            private readonly SpatialOverviewAccessibleObject _parent;
            private readonly SpatialOverviewView _owner;
            private readonly int _index;

            public SpatialActionAccessibleObject(SpatialOverviewAccessibleObject parent, SpatialOverviewView owner, int index)
            {
                _parent = parent;
                _owner = owner;
                _index = index;
            }

            public override AccessibleObject Parent
            {
                get { return _parent; }
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.PushButton; }
            }

            public override string Name
            {
                get
                {
                    int slotCount = _owner._slots.Count;
                    if (_index >= 0 && _index < slotCount) return BuildSlotAccessibleName(_owner._slots[_index]);
                    if (_index == slotCount) return "查看全部活跃进程";
                    if (_index == slotCount + 1) return "查看全部最近活动";
                    return "";
                }
            }

            public override string DefaultAction
            {
                get { return "按下"; }
            }

            private Rectangle ClientBounds()
            {
                int slotCount = _owner._slots.Count;
                if (_index >= 0 && _index < slotCount) return _owner._slots[_index].Bounds;
                if (_index == slotCount) return _owner._procMoreBounds;
                if (_index == slotCount + 1) return _owner._eventsMoreBounds;
                return Rectangle.Empty;
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated) return Rectangle.Empty;
                    Rectangle r = ClientBounds();
                    if (r.IsEmpty) return Rectangle.Empty;
                    return _owner.RectangleToScreen(r);
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates st = AccessibleStates.Focusable;
                    Rectangle r = ClientBounds();
                    if (r.IsEmpty || !_owner.ClientRectangle.IntersectsWith(r))
                        st |= AccessibleStates.Offscreen;
                    int slotCount = _owner._slots.Count;
                    if (_index >= 0 && _index < slotCount)
                    {
                        DeviceCardSlot slot = _owner._slots[_index];
                        if (!slot.IsMoreCard && slot.Port != null && slot.Port.Key == _owner._selectedDeviceKey)
                            st |= AccessibleStates.Selected;
                        if (_owner.Focused && _index == _owner._focusedSlot)
                            st |= AccessibleStates.Focused;
                    }
                    return st;
                }
            }

            public override void DoDefaultAction()
            {
                int slotCount = _owner._slots.Count;
                if (_index >= 0 && _index < slotCount)
                    _owner.TriggerSlotFromAccessibility(_index);
                else if (_index == slotCount)
                    _owner.TriggerOpenProcessesFromAccessibility();
                else if (_index == slotCount + 1)
                    _owner.TriggerOpenActivityFromAccessibility();
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int total = _parent.GetChildCount();
                if (navdir == AccessibleNavigation.Next && _index + 1 < total)
                    return _parent.GetChild(_index + 1);
                if (navdir == AccessibleNavigation.Previous && _index - 1 >= 0)
                    return _parent.GetChild(_index - 1);
                return null;
            }
        }

        private static PointF EvalBezier(PointF p0, PointF p1, PointF p2, PointF p3, float t)
        {
            float u = 1f - t;
            float tt = t * t;
            float uu = u * u;
            float uuu = uu * u;
            float ttt = tt * t;
            return new PointF(
                uuu * p0.X + 3f * uu * t * p1.X + 3f * u * tt * p2.X + ttt * p3.X,
                uuu * p0.Y + 3f * uu * t * p1.Y + 3f * u * tt * p2.Y + ttt * p3.Y);
        }

        private static string FormatPercent(double? v) { return v.HasValue ? v.Value.ToString("0.0") + "%" : "—"; }
        private static string FormatRate(double? v) { return v.HasValue ? FormatBytes(v) + "/s" : "—"; }
        private static string FormatShortRate(double bps)
        {
            if (bps <= 0.5 || double.IsNaN(bps) || double.IsInfinity(bps)) return "0B/s";
            if (bps < 1024.0) return ((int)Math.Round(bps)) + "B/s";
            double kb = bps / 1024.0;
            if (kb < 1024.0) return (kb >= 100.0 ? kb.ToString("0") : kb.ToString("0.0")) + "K/s";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return (mb >= 100.0 ? mb.ToString("0") : mb.ToString("0.0")) + "M/s";
            double gb = mb / 1024.0;
            return gb.ToString("0.0") + "G/s";
        }
        private static string FormatBytes(double? v)
        {
            if (!v.HasValue) return "—";
            double amount = v.Value;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int u = 0;
            while (amount >= 1024 && u < units.Length - 1) { amount /= 1024; u++; }
            return amount.ToString(u == 0 ? "0" : "0.0") + " " + units[u];
        }
        private static string ShortGigabytes(ulong bytes)
        {
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb.ToString("0.0") + "G";
        }

        private Bitmap GetDotGridTile(int step, float dotSize, Color color)
        {
            float dpi = Theme.DpiScale;
            if (_dotTileBmp != null && _dotTileBmp.Width == step && _dotTileColor == color && Math.Abs(_dotTileDpi - dpi) < 0.01f)
            {
                return _dotTileBmp;
            }
            if (_dotTileBmp != null)
            {
                _dotTileBmp.Dispose();
                _dotTileBmp = null;
            }
            var bmp = new Bitmap(step, step, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics tg = Graphics.FromImage(bmp))
            {
                tg.Clear(Color.Transparent);
                using (var br = new SolidBrush(color))
                {
                    tg.FillRectangle(br, 0f, 0f, dotSize, dotSize);
                }
            }
            _dotTileBmp = bmp;
            _dotTileColor = color;
            _dotTileDpi = dpi;
            return _dotTileBmp;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (Bitmap face in _deviceFaces) if (face != null) face.Dispose();
                if (_mapLayer != null) _mapLayer.Dispose();
                if (_kpiLayer != null) _kpiLayer.Dispose();
                if (_headerBadges != null) _headerBadges.Dispose();
                if (_screenLayer != null) _screenLayer.Dispose();
                if (_ringFace != null) _ringFace.Dispose();
                if (_ringValues != null) _ringValues.Dispose();
                if (_procFace != null) _procFace.Dispose();
                if (_procHoverFace != null) _procHoverFace.Dispose();
                if (_eventFace != null) _eventFace.Dispose();
                if (_eventHoverFace != null) _eventHoverFace.Dispose();
                if (_dotTileBmp != null)
                {
                    _dotTileBmp.Dispose();
                    _dotTileBmp = null;
                }
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }
}
