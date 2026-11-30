using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        private readonly TweenValue[] _procBarTweens = new TweenValue[4];
        private readonly SpringValue _procHoverY = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _procHoverAlpha = new TweenValue(0f, 0.12f, CubicBezier.EaseOutStrong);
        private readonly SpringValue _slotPressScale = SpringValue.ButtonTactile(1f);
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        private readonly List<UsbPort> _connectedPorts = new List<UsbPort>();
        private readonly List<DeviceCardSlot> _slots = new List<DeviceCardSlot>();
        private readonly List<ProcessSample> _topProcesses = new List<ProcessSample>();
        private readonly List<ProcessHitRow> _procRows = new List<ProcessHitRow>();
        private readonly List<TimelineEntry> _recentEvents = new List<TimelineEntry>();

        private Rectangle _pcBounds;
        private Rectangle _ringsCardBounds;
        private Rectangle _procCardBounds;
        private Rectangle _eventsCardBounds;
        private Rectangle _procMoreBounds;
        private Rectangle _eventsMoreBounds;

        private int _stageW;
        private int _mapHeight = 348;
        private bool _narrowMap;
        private PointF _narrowBusHub;
        private int _pcCaptionX;
        private int _pcCaptionW;
        private string _pcStatsLine1 = "";
        private string _pcStatsLine2 = "";

        private int _totalPorts;
        private int _processCount;
        private int _tcpCount;
        private int _udpCount;
        private int _networkTables;
        private double? _cpuPercent;
        private double? _memPercent;
        private double? _gpuPercent;
        private int? _batteryPercent;
        private bool _batteryCharging;
        private bool _hasBattery;
        private string _memSummary = "";
        private string _selectedDeviceKey;
        private int _hoveredSlot = -1;
        private int _focusedSlot = -1;
        private int _pressedSlot = -1;
        private int _pressAnimSlot = -1;
        private int _hoveredProcRow = -1;
        private bool _procHoverHasPos;
        private bool _hoveredProcMore;
        private bool _hoveredEventsMore;
        private float _wirePulsePhase;
        private float _wireCycleTime;
        private bool _wireWasDrawingBeam;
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

            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                BackColor = Theme.Canvas;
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
            AnimationScheduler.Wake();
            InvalidateMapArea();
        }

        public void SetLive(bool live)
        {
            if (_isLive == live) return;
            _isLive = live;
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
            string[] timeArr)
        {
            _connectedPorts.Clear();
            if (usb != null)
            {
                _totalPorts = usb.Ports.Count;
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (usb.Ports[i].Connected) _connectedPorts.Add(usb.Ports[i]);
                }
                // Prioritize peripheral devices (storage, input, audio, camera, wireless) before generic hubs
                _connectedPorts.Sort(delegate(UsbPort a, UsbPort b)
                {
                    int rankA = DevicePriority(a);
                    int rankB = DevicePriority(b);
                    int cmp = rankA.CompareTo(rankB);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.Device, b.Device, StringComparison.CurrentCultureIgnoreCase);
                });
            }
            else
            {
                _totalPorts = 0;
            }

            double[] safeCpuArr = cpuArr ?? new double[0];
            double[] safeReadArr = readArr ?? new double[0];
            double[] safeWriteArr = writeArr ?? new double[0];
            string[] safeTimeArr = timeArr ?? new string[0];

            if (activity != null)
            {
                _processCount = activity.Processes.Count;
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
                int limit = Math.Min(4, topProcesses.Count);
                for (int i = 0; i < limit; i++) _topProcesses.Add(topProcesses[i]);
            }

            double maxProcCpu = 1.0;
            for (int i = 0; i < _topProcesses.Count; i++)
            {
                double c = _topProcesses[i].Cpu ?? 0.0;
                if (c > maxProcCpu) maxProcCpu = c;
            }
            bool procBarsNeedWake = false;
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
                    procBarsNeedWake = true;
                }
                else if (_procBarTweens[i].IsActive)
                {
                    procBarsNeedWake = true;
                }
            }

            _recentEvents.Clear();
            if (recentEvents != null)
            {
                int limit = Math.Min(3, recentEvents.Count);
                for (int i = 0; i < limit; i++) _recentEvents.Add(recentEvents[i]);
            }

            float targetCpu = _cpuPercent.HasValue ? (float)Math.Max(0.0, Math.Min(1.0, _cpuPercent.Value / 100.0)) : 0f;
            float targetMem = _memPercent.HasValue ? (float)Math.Max(0.0, Math.Min(1.0, _memPercent.Value / 100.0)) : 0f;
            float targetUsb = _totalPorts > 0 ? Math.Max(0f, Math.Min(1f, _connectedPorts.Count / (float)_totalPorts)) : 0f;

            bool ringsNeedWake = Math.Abs(_cpuRing.Target - targetCpu) > 0.001f
                || Math.Abs(_memRing.Target - targetMem) > 0.001f
                || Math.Abs(_usbRing.Target - targetUsb) > 0.001f;

            _cpuRing.Target = targetCpu;
            _memRing.Target = targetMem;
            _usbRing.Target = targetUsb;

            LayoutStage();
            TryStartEntrance();

            if (ringsNeedWake || !_cpuRing.IsSettled || !_memRing.IsSettled || !_usbRing.IsSettled
                || procBarsNeedWake || _entranceActive || _hotplugBeamActive || HasActiveWireSlot())
            {
                AnimationScheduler.Wake();
            }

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

        private static int DevicePriority(UsbPort port)
        {
            IconKind kind = DeviceClassifier.Classify(port);
            if (kind == IconKind.Storage) return 0;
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
            if (!Visible || IsDisposed) return false;

            bool anyMoving = false;
            bool mapDirty = false;

            // 1. Resource rings
            bool r1Was = !_cpuRing.IsSettled;
            bool r2Was = !_memRing.IsSettled;
            bool r3Was = !_usbRing.IsSettled;
            bool r1 = _cpuRing.Step(dt);
            bool r2 = _memRing.Step(dt);
            bool r3 = _usbRing.Step(dt);
            if ((r1Was || r2Was || r3Was) && !_ringsCardBounds.IsEmpty)
            {
                Invalidate(_ringsCardBounds);
            }
            if (r1 || r2 || r3) anyMoving = true;

            // 2. Staggered first-paint peripheral card entrance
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
                    anyMoving = true;
                }
                mapDirty = true;
            }

            // 3. Tactile press spring on peripheral cards
            bool pressWas = !_slotPressScale.IsSettled;
            bool pressMoving = _slotPressScale.Step(dt);
            if (pressWas) mapDirty = true;
            if (pressMoving)
            {
                anyMoving = true;
            }
            else if (_pressedSlot < 0 && Math.Abs(_slotPressScale.Value - 1f) < 0.001f)
            {
                _pressAnimSlot = -1;
            }

            // 4. Process bar width tweens and hover glide
            bool procDirty = false;
            for (int i = 0; i < _procBarTweens.Length; i++)
            {
                bool was = _procBarTweens[i].IsActive;
                bool mov = _procBarTweens[i].Step(dt);
                if (was) procDirty = true;
                if (mov) anyMoving = true;
            }
            bool phYWas = !_procHoverY.IsSettled;
            bool phAWas = _procHoverAlpha.IsActive;
            bool phYMov = _procHoverY.Step(dt);
            bool phAMov = _procHoverAlpha.Step(dt);
            if (phYWas || phAWas) procDirty = true;
            if (phYMov || phAMov) anyMoving = true;
            if (!phAMov && _procHoverAlpha.Value <= 0.001f && _hoveredProcRow < 0)
            {
                _procHoverHasPos = false;
            }
            if (procDirty && !_procCardBounds.IsEmpty)
            {
                Invalidate(_procCardBounds);
            }

            // 5. One-shot 900ms hotplug arrival beam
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
                    anyMoving = true;
                }
                mapDirty = true;
            }

            // 6. Active/Hovered Bezier animated beam (1.6s travel + 0.45s quiet pause)
            bool wirePulse = HasActiveWireSlot();
            if (wirePulse)
            {
                _wireCycleTime += dt;
                if (_wireCycleTime >= WireCycleDuration)
                    _wireCycleTime -= WireCycleDuration;

                bool drawingNow = _wireCycleTime <= WireTravelDuration;
                if (drawingNow)
                {
                    _wirePulsePhase = _wireCycleTime / WireTravelDuration;
                    mapDirty = true;
                }
                else if (_wireWasDrawingBeam)
                {
                    _wirePulsePhase = 1f;
                    mapDirty = true;
                }
                _wireWasDrawingBeam = drawingNow;
                anyMoving = true;
            }
            else if (_wireWasDrawingBeam || _wireCycleTime > 0f)
            {
                _wireCycleTime = 0f;
                _wirePulsePhase = 0f;
                _wireWasDrawingBeam = false;
                mapDirty = true;
            }

            if (mapDirty) InvalidateMapArea();
            return anyMoving;
        }

        private int BentoHeight() { return Theme.S(142); }
        private int InsightHeight() { return Theme.S(172); }

        private void BuildWorkstationCaptionLines(int maxCaptionW, out string line1, out string line2)
        {
            string baseStats = "CPU " + FormatPercent(_cpuPercent) + " | 内存 " + FormatPercent(_memPercent);
            string gpuPart = _gpuPercent.HasValue ? (" | GPU " + FormatPercent(_gpuPercent)) : "";
            string batPart = (_hasBattery && _batteryPercent.HasValue)
                ? (" | 电量 " + _batteryPercent.Value + "%")
                : "";

            int safeW = Math.Max(Theme.S(120), maxCaptionW);
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            string full = baseStats + gpuPart + batPart;
            if (TextRenderer.MeasureText(full, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
            {
                line1 = full;
                line2 = "";
                return;
            }

            string withGpu = baseStats + gpuPart;
            if (!string.IsNullOrEmpty(gpuPart) &&
                TextRenderer.MeasureText(withGpu, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
            {
                line1 = withGpu;
                if (!string.IsNullOrEmpty(batPart))
                {
                    string batOnly = "电量 " + _batteryPercent.Value + "%" + (_batteryCharging ? " (充电)" : "");
                    line2 = TextRenderer.MeasureText(batOnly, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW
                        ? batOnly
                        : ("电量 " + _batteryPercent.Value + "%");
                }
                else
                {
                    line2 = "";
                }
                return;
            }

            line1 = baseStats;
            string extra = "";
            if (_gpuPercent.HasValue) extra = "GPU " + FormatPercent(_gpuPercent);
            if (_hasBattery && _batteryPercent.HasValue)
            {
                string bat = "电量 " + _batteryPercent.Value + "%";
                string combined = string.IsNullOrEmpty(extra) ? bat : (extra + " | " + bat);
                if (TextRenderer.MeasureText(combined, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width <= safeW)
                    extra = combined;
                else if (string.IsNullOrEmpty(extra))
                    extra = bat;
            }
            line2 = extra;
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

            // Second pass with final clamped scroll offset so every rectangle matches exact scroll position
            ComputeLayoutPass(_scroll.IsScrollable);
        }

        private int ComputeLayoutPass(bool assumeScrollable)
        {
            int scrollReserve = assumeScrollable ? Theme.S(14) : 0;
            int stageW = Math.Max(Theme.S(240), Width - scrollReserve);
            int padX = stageW < Theme.S(560) ? Theme.S(14) : Theme.S(24);
            int usableW = Math.Max(Theme.S(212), stageW - padX * 2);
            int scrollY = _scroll.ScrollOffset;
            _stageW = stageW;

            _slots.Clear();
            bool needMoreCard = _connectedPorts.Count > 8 || _totalPorts > 8;
            int maxDeviceCards = needMoreCard ? 7 : Math.Min(8, _connectedPorts.Count);
            int cardH = Theme.S(48);

            // Band 1: Spatial Map
            _narrowMap = usableW < Theme.S(540);
            if (_narrowMap)
            {
                int pcW = Math.Min(Theme.S(156), Math.Max(Theme.S(112), usableW - Theme.S(24)));
                int pcH = Theme.S(86);
                int pcX = padX + (usableW - pcW) / 2;
                int pcY = Theme.S(68) - scrollY;
                _pcBounds = new Rectangle(pcX, pcY, pcW, pcH);

                _pcCaptionX = padX;
                _pcCaptionW = usableW;
                BuildWorkstationCaptionLines(_pcCaptionW, out _pcStatsLine1, out _pcStatsLine2);

                int captionH = string.IsNullOrEmpty(_pcStatsLine2) ? Theme.S(44) : Theme.S(58);
                int trunkGap = Theme.S(14);
                int gridTopUnscrolled = Theme.S(68) + pcH + captionH + trunkGap;
                int gridTop = gridTopUnscrolled - scrollY;

                int gridGapX = Theme.S(18);
                int gridGapY = Theme.S(8);
                int col1W = Math.Max(Theme.S(80), (usableW - gridGapX) / 2);
                int col2W = Math.Max(Theme.S(80), usableW - col1W - gridGapX);
                int col1X = padX;
                int col2X = padX + col1W + gridGapX;
                float busX = col1X + col1W + gridGapX * 0.5f;
                float trunkY = gridTop - Theme.S(10);
                _narrowBusHub = new PointF(busX, trunkY);

                int totalCards = maxDeviceCards + (needMoreCard ? 1 : 0);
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
                _mapHeight = gridTopUnscrolled + gridH + Theme.S(16);
            }
            else
            {
                _mapHeight = Theme.S(348);
                bool compact = usableW < Theme.S(760);
                int pcW = compact ? Theme.S(168) : Theme.S(220);
                int pcH = compact ? Theme.S(100) : Theme.S(126);
                int pcX = padX + (usableW - pcW) / 2;
                int pcY = Theme.S(120) - scrollY;
                _pcBounds = new Rectangle(pcX, pcY, pcW, pcH);

                int minWireGap = Theme.S(24);
                int maxCardW = (usableW - pcW - minWireGap * 2) / 2;
                int cardW = Math.Max(Theme.S(120), Math.Min(Theme.S(224), maxCardW));
                int cardGap = Theme.S(10);
                int wireGap = Math.Max(minWireGap, Math.Min(Theme.S(84), (usableW - pcW - cardW * 2) / 2));
                int leftX = pcX - wireGap - cardW;
                int rightX = pcX + pcW + wireGap;
                int slotsTop = Theme.S(86) - scrollY;

                int innerSpan = Math.Max(pcW, (rightX - (leftX + cardW)) - Theme.S(8));
                _pcCaptionW = Math.Min(usableW, innerSpan);
                _pcCaptionX = pcX + (pcW - _pcCaptionW) / 2;
                BuildWorkstationCaptionLines(_pcCaptionW, out _pcStatsLine1, out _pcStatsLine2);

                int leftCount = (maxDeviceCards + 1) / 2;
                int rightCount = maxDeviceCards - leftCount + (needMoreCard ? 1 : 0);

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

            if (_hoveredSlot >= _slots.Count) _hoveredSlot = -1;
            if (_focusedSlot >= _slots.Count) _focusedSlot = _slots.Count - 1;
            if (_pressedSlot >= _slots.Count) { _pressedSlot = -1; _slotPressScale.Target = 1f; }
            if (_pressAnimSlot >= _slots.Count) { _pressAnimSlot = -1; _slotPressScale.Snap(1f); }

            // Band 2: Bento Row (CPU | Disk | 3 Rings)
            int bentoY = _mapHeight + Theme.S(16) - scrollY;
            int bentoH = BentoHeight();
            int gap = Theme.S(12);
            int band2TotalH;

            if (usableW < Theme.S(540))
            {
                int halfW = (usableW - gap) / 2;
                int halfW2 = usableW - halfW - gap;
                int ringsH = Theme.S(134);
                _cpuCard.Bounds = new Rectangle(padX, bentoY, halfW, bentoH);
                _diskCard.Bounds = new Rectangle(padX + halfW + gap, bentoY, halfW2, bentoH);
                _ringsCardBounds = new Rectangle(padX, bentoY + bentoH + gap, usableW, ringsH);
                band2TotalH = bentoH + gap + ringsH;
            }
            else
            {
                int colW = (usableW - gap * 2) / 3;
                int col3W = usableW - colW * 2 - gap * 2;
                _cpuCard.Bounds = new Rectangle(padX, bentoY, colW, bentoH);
                _diskCard.Bounds = new Rectangle(_cpuCard.Right + gap, bentoY, colW, bentoH);
                _ringsCardBounds = new Rectangle(_diskCard.Right + gap, bentoY, col3W, bentoH);
                band2TotalH = bentoH;
            }

            // Band 3: Insight Row (Active Processes | Recent Activity)
            int insightY = bentoY + band2TotalH + gap;
            int insightH = InsightHeight();
            int band3TotalH;

            if (usableW < Theme.S(520))
            {
                _procCardBounds = new Rectangle(padX, insightY, usableW, insightH);
                _eventsCardBounds = new Rectangle(padX, insightY + insightH + gap, usableW, insightH);
                band3TotalH = insightH + gap + insightH;
            }
            else
            {
                int halfW = (usableW - gap) / 2;
                _procCardBounds = new Rectangle(padX, insightY, halfW, insightH);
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
                int py = _procCardBounds.Y + Theme.S(38);
                for (int i = 0; i < _topProcesses.Count; i++)
                {
                    var rowRect = new Rectangle(_procCardBounds.X + Theme.S(8), py, Math.Max(Theme.S(40), _procCardBounds.Width - Theme.S(16)), rowH);
                    _procRows.Add(new ProcessHitRow { Bounds = rowRect, Key = _topProcesses[i].Key });
                    py += rowH + Theme.S(2);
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

            return _mapHeight + Theme.S(16) + band2TotalH + gap + band3TotalH + Theme.S(20);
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
                    LayoutStage();
                    Invalidate();
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll.HandleMouseWheel(e.Delta, Theme.S(48)))
            {
                LayoutStage();
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseMove(e.Location, track))
            {
                LayoutStage();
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

            bool nextProcMore = _procMoreBounds.Contains(e.Location);
            bool nextEvMore = _eventsMoreBounds.Contains(e.Location);
            bool overPc = _pcBounds.Contains(e.Location);

            if (nextSlot != _hoveredSlot || nextProc != _hoveredProcRow ||
                nextProcMore != _hoveredProcMore || nextEvMore != _hoveredEventsMore)
            {
                bool wasActiveWire = HasActiveWireSlot();
                bool procChanged = nextProc != _hoveredProcRow;

                _hoveredSlot = nextSlot;
                _hoveredProcRow = nextProc;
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
                Invalidate();
            }

            Cursor = (nextSlot >= 0 || nextProc >= 0 || nextProcMore || nextEvMore || overPc)
                ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            bool changed = _scroll.HandleMouseLeave();
            if (_pressedSlot >= 0)
            {
                _pressedSlot = -1;
                _slotPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_hoveredSlot != -1 || _hoveredProcRow != -1 || _hoveredProcMore || _hoveredEventsMore)
            {
                bool hadProc = _hoveredProcRow != -1;
                _hoveredSlot = -1;
                _hoveredProcRow = -1;
                _hoveredProcMore = false;
                _hoveredEventsMore = false;
                if (hadProc) UpdateProcHoverHighlight(-1);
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
                LayoutStage();
                Invalidate();
                return;
            }

            for (int i = 0; i < _slots.Count; i++)
            {
                if (_slots[i].Bounds.Contains(e.Location))
                {
                    _focusedSlot = i;
                    _pressedSlot = i;
                    _pressAnimSlot = i;
                    _slotPressScale.Snap(0.975f);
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(Theme.Canvas))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            int stageW = _stageW > 0 ? _stageW : Width;
            int scrollY = _scroll.ScrollOffset;
            int mapH = _mapHeight;

            // Band 1: Spatial Map background + dot grid
            var mapRect = new Rectangle(0, -scrollY, stageW, mapH);
            if (mapRect.Bottom > 0)
            {
                GraphicsState stMap = g.Save();
                g.SetClip(new Rectangle(0, Math.Max(0, mapRect.Y), stageW, Math.Max(0, mapRect.Bottom)));

                int dotStep = Theme.S(20);
                float dotSize = Theme.Sf(1.5f);
                using (var dotBrush = new SolidBrush(Theme.DotGrid))
                {
                    for (int dx = Theme.S(16); dx < stageW; dx += dotStep)
                    {
                        for (int dy = Theme.S(16) - (scrollY % dotStep); dy < mapRect.Bottom - Theme.S(6); dy += dotStep)
                        {
                            if (dy >= 0) g.FillRectangle(dotBrush, dx, dy, dotSize, dotSize);
                        }
                    }
                }
                g.Restore(stMap);

                using (var sepPen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(sepPen, 0, mapRect.Bottom - 1, stageW, mapRect.Bottom - 1);
                }

                // Title & summary
                int titlePad = _narrowMap ? Theme.S(14) : Theme.S(24);
                int titleW = Math.Max(Theme.S(80), stageW - titlePad * 2);
                TextRenderer.DrawText(g, Environment.MachineName, Theme.FontDisplay,
                    new Rectangle(titlePad, Theme.S(_narrowMap ? 12 : 16) - scrollY, titleW, Theme.S(28)),
                    Theme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                string summary = _connectedPorts.Count + " 台已连接设备 | " + _totalPorts + " 个端口 | " + _processCount + " 个活跃进程";
                TextRenderer.DrawText(g, summary, Theme.FontSmall,
                    new Rectangle(titlePad, Theme.S(_narrowMap ? 42 : 46) - scrollY, titleW, Theme.S(20)),
                    Theme.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Bezier wires (drawn behind device cards & PC)
                bool hasAnyWire = false;
                for (int i = 0; i < _slots.Count; i++)
                {
                    DeviceCardSlot slot = _slots[i];
                    if (slot.IsMoreCard || slot.Port == null) continue;
                    hasAnyWire = true;
                    float enterP = GetSlotEntranceProgress(i);
                    if (enterP <= 0.01f) continue;

                    bool selected = slot.Port.Key == _selectedDeviceKey;
                    bool hovered = i == _hoveredSlot;
                    bool isHotplug = _hotplugBeamActive && !string.IsNullOrEmpty(_hotplugBeamKey)
                        && string.Equals(slot.Port.Key, _hotplugBeamKey, StringComparison.OrdinalIgnoreCase);
                    Color beamColor = slot.IsSlow ? Theme.Amber : Theme.Accent;

                    Color wireColor = selected ? Theme.Accent
                        : (slot.IsSlow ? Theme.WireSlow : (hovered ? Theme.HairlineStrong : Theme.WireNormal));
                    if (isHotplug && !selected)
                    {
                        wireColor = Theme.LerpColor(wireColor, beamColor, 0.38f);
                    }
                    if (enterP < 0.999f)
                    {
                        wireColor = Theme.WithAlpha(wireColor, (int)Math.Round(wireColor.A * enterP));
                    }

                    float wireW = (selected || hovered || isHotplug) ? Theme.Sf(2.1f) : Theme.Sf(1.5f);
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
                            DrawAnimatedBeam(g, slot, hpPhase, beamColor);
                        }
                        else if ((selected || hovered) && _wireCycleTime <= WireTravelDuration)
                        {
                            DrawAnimatedBeam(g, slot, _wirePulsePhase, beamColor);
                        }
                    }
                }

                if (_narrowMap && hasAnyWire)
                {
                    float hr = Theme.Sf(3f);
                    using (var hb = new SolidBrush(Theme.HairlineStrong))
                    {
                        g.FillEllipse(hb, _narrowBusHub.X - hr, _narrowBusHub.Y - hr, hr * 2f, hr * 2f);
                    }
                }

                // Central Illustrated Workstation
                DrawWorkstation(g, _pcBounds);

                // Peripheral Cards
                for (int i = 0; i < _slots.Count; i++)
                {
                    DrawDeviceCard(g, _slots[i], i, i == _hoveredSlot, Focused && i == _focusedSlot);
                }
            }

            // Band 2 Card 3: 3 Circular Resource Rings
            DrawRingsCard(g, _ringsCardBounds);

            // Band 3: Active Processes + Recent Activity
            DrawProcessesCard(g, _procCardBounds);
            DrawRecentEventsCard(g, _eventsCardBounds);

            _scroll.Draw(g, _scroll.GetTrackBounds(ClientRectangle));
        }

        private static void DrawAnimatedBeam(Graphics g, DeviceCardSlot slot, float rawPhase, Color beamColor)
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
                    int alpha = (int)Math.Round(235f * u);
                    if (alpha <= 0) continue;

                    segPen.Color = Theme.WithAlpha(beamColor, alpha);
                    segPen.Width = Theme.Sf(1.4f + 1.4f * u);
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
                int headAlpha = (int)Math.Round(250f * edgeFade);
                if (headAlpha > 0)
                {
                    PointF headPt = EvalBezier(slot.WireStart, slot.WireC1, slot.WireC2, slot.WireEnd, headT);
                    float hr = Theme.Sf(2.5f);
                    Color headCore = Theme.IsDark ? Theme.LerpColor(beamColor, Color.White, 0.30f) : beamColor;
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

            // Inner wallpaper screen (Meso misty mountain atmosphere)
            int inset = Theme.S(5);
            var inner = new Rectangle(screenOuter.X + inset, screenOuter.Y + inset, Math.Max(20, screenOuter.Width - inset * 2), Math.Max(20, screenOuter.Height - inset * 2));
            GraphicsState st = g.Save();
            using (GraphicsPath innerPath = Theme.CreateRoundedRect(inner, Theme.Sf(4f)))
            {
                g.SetClip(innerPath);
                using (var sky = new LinearGradientBrush(
                    new Point(inner.X, inner.Y),
                    new Point(inner.X, inner.Bottom),
                    Color.FromArgb(218, 224, 232),
                    Color.FromArgb(166, 178, 192)))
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
                using (var m1 = new SolidBrush(Color.FromArgb(128, 138, 152)))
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
                using (var m2 = new SolidBrush(Color.FromArgb(88, 98, 112)))
                {
                    g.FillPolygon(m2, ridgeFront);
                }

                // Subtle live activity indicator bar at bottom of screen
                int dockW = (int)Math.Round(inner.Width * 0.46);
                int dockH = Theme.S(8);
                var dockRect = new RectangleF(inner.X + (inner.Width - dockW) * 0.5f, inner.Bottom - dockH - Theme.S(4), dockW, dockH);
                using (GraphicsPath dp = Theme.CreateRoundedRect(dockRect, Theme.Sf(3f)))
                using (var db = new SolidBrush(Color.FromArgb(180, 255, 255, 255)))
                {
                    g.FillPath(db, dp);
                }
            }
            g.Restore(st);

            // Power status dot on bottom bezel/base
            Color powerColor = _isLive ? Theme.Emerald : Theme.Amber;
            float pr = Theme.Sf(2.5f);
            using (var pb = new SolidBrush(powerColor))
            {
                g.FillEllipse(pb, bounds.X + bounds.Width * 0.5f - pr, baseRect.Y + (baseRect.Height - pr * 2f) * 0.5f, pr * 2f, pr * 2f);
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

                if (slot.IsMoreCard)
                {
                    Color moreBg = hovered ? Theme.RowHover : Theme.Card;
                    Color moreBorder = focused ? Theme.Accent : (hovered ? Theme.HairlineStrong : Theme.Hairline);
                    Color moreInk = hovered ? Theme.TextPrimary : Theme.TextMuted;
                    Color drawBg = enterP >= 0.999f ? moreBg : Theme.LerpColor(Theme.Canvas, moreBg, enterP);
                    Color drawBorder = enterP >= 0.999f ? moreBorder : Theme.WithAlpha(moreBorder, (int)Math.Round(moreBorder.A * enterP));
                    Color drawInk = enterP >= 0.999f ? moreInk : Theme.LerpColor(drawBg, moreInk, enterP);

                    using (GraphicsPath mp = Theme.CreateRoundedRect(r, Theme.Sf(12f)))
                    using (var bg = new SolidBrush(drawBg))
                    using (var pen = new Pen(drawBorder, focused ? 1.5f : 1.4f))
                    {
                        if (!focused) pen.DashStyle = DashStyle.Dash;
                        g.FillPath(bg, mp);
                        g.DrawPath(pen, mp);
                    }
                    TextRenderer.DrawText(g, slot.MoreLabel, Theme.FontSmall, r,
                        drawInk,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    return;
                }

                UsbPort port = slot.Port;
                bool selected = port != null && port.Key == _selectedDeviceKey;
                bool isWarn = slot.IsSlow || (port != null && port.HasWarning);
                bool hasHint = slot.HasDiagnostic || (port != null && !string.IsNullOrEmpty(port.DiagnosticHint));

                Color fill = selected ? Theme.SelectedRow : Theme.CardSurface;
                Color border = (selected || focused) ? Theme.Accent
                    : (isWarn ? (hovered ? Theme.Amber : Theme.AmberBorder) : (hovered ? Theme.HairlineStrong : Theme.Hairline));
                Color drawFill = enterP >= 0.999f ? fill : Theme.LerpColor(Theme.Canvas, fill, enterP);
                Color drawCardBorder = enterP >= 0.999f ? border : Theme.WithAlpha(border, (int)Math.Round(border.A * enterP));

                var rectF = new RectangleF(r.X, r.Y, r.Width - 1f, r.Height - 1f);
                using (GraphicsPath path = Theme.CreateRoundedRect(rectF, Theme.Sf(12f)))
                using (var bgBrush = new SolidBrush(drawFill))
                using (var borderPen = new Pen(drawCardBorder, (selected || focused) ? 1.5f : 1f))
                {
                    g.FillPath(bgBrush, path);
                    g.DrawPath(borderPen, path);
                }

                int thumbS = Theme.S(34);
                int thumbPad = (r.Height - thumbS) / 2;
                var thumbRect = new Rectangle(r.X + thumbPad, r.Y + thumbPad, thumbS, thumbS);
                Color thumbBg = selected ? Theme.CardSurface : (isWarn ? Theme.AmberFill : Theme.Card);
                Color drawThumbBg = enterP >= 0.999f ? thumbBg : Theme.WithAlpha(thumbBg, (int)Math.Round(thumbBg.A * enterP));
                using (GraphicsPath tp = Theme.CreateRoundedRect(thumbRect, Theme.Sf(8f)))
                using (var tb = new SolidBrush(drawThumbBg))
                {
                    g.FillPath(tb, tp);
                }

                IconKind icon = DeviceClassifier.Classify(port);
                Color iconInk = selected ? Theme.Accent : (isWarn ? Theme.Amber : Theme.TextPrimary);
                Color drawIconInk = enterP >= 0.999f ? iconInk : Theme.WithAlpha(iconInk, (int)Math.Round(iconInk.A * enterP));
                float iconS = Theme.Sf(16f);
                Icons.Draw(g, icon, new RectangleF(thumbRect.X + (thumbS - iconS) * 0.5f, thumbRect.Y + (thumbS - iconS) * 0.5f, iconS, iconS),
                    drawIconInk, Theme.Sf(1.45f));

                int textX = thumbRect.Right + Theme.S(10);
                int rightReserve = hasHint ? Theme.S(22) : Theme.S(10);
                int titleW = Math.Max(Theme.S(36), r.Right - textX - rightReserve);
                int subW = Math.Max(Theme.S(36), r.Right - textX - Theme.S(10));

                Color titleInk = enterP >= 0.999f ? Theme.TextPrimary : Theme.LerpColor(drawFill, Theme.TextPrimary, enterP);
                TextRenderer.DrawText(g, (port != null && !string.IsNullOrEmpty(port.Device)) ? port.Device : "USB 设备", Theme.FontBodyMedium,
                    new Rectangle(textX, r.Y + Theme.S(7), titleW, Theme.S(18)),
                    titleInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (hasHint)
                {
                    float alertS = Theme.Sf(11f);
                    var alertBox = new RectangleF(r.Right - Theme.S(18), r.Y + Theme.S(9), alertS, alertS);
                    Color alertInk = enterP >= 0.999f ? Theme.Amber : Theme.WithAlpha(Theme.Amber, (int)Math.Round(Theme.Amber.A * enterP));
                    Icons.Draw(g, IconKind.Alert, alertBox, alertInk, Theme.Sf(1.4f));
                }

                string sub = FormatDeviceSubtitle(port);
                string spd = DeviceClassifier.ShortSpeed(port);
                Color subInk = isWarn ? Theme.Amber : (spd == "5G" || spd == "10G+" ? Theme.Emerald : Theme.TextMuted);
                Color drawSubInk = enterP >= 0.999f ? subInk : Theme.LerpColor(drawFill, subInk, enterP);
                TextRenderer.DrawText(g, sub, Theme.FontMonoMicro,
                    new Rectangle(textX, r.Y + Theme.S(26), subW, Theme.S(15)),
                    drawSubInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
            finally
            {
                g.Restore(cardState);
            }
        }

        private static string FormatDeviceSubtitle(UsbPort port)
        {
            if (port == null) return "—";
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

            string dev = string.IsNullOrEmpty(port.Device) ? "USB 设备" : port.Device;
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
            Theme.DrawRoundedCard(g, bounds, Theme.Sf(12f), Theme.CardSurface, Theme.Hairline, true);

            int padX = bounds.Width < Theme.S(210) ? Theme.S(10) : Theme.S(16);
            TextRenderer.DrawText(g, "资源占比", Theme.FontCardTitle,
                new Rectangle(padX + bounds.X, bounds.Y + Theme.S(10), Math.Max(Theme.S(40), bounds.Width - padX * 2), Theme.S(20)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            int innerW = Math.Max(Theme.S(90), bounds.Width - padX * 2);
            int colW = innerW / 3;
            int ringSize = Math.Min(Theme.S(50), Math.Max(Theme.S(28), colW - Theme.S(10)));
            int ringY = bounds.Y + Theme.S(36);

            Color cpuColor = _cpuPercent.HasValue ? Theme.PickThresholdColor(_cpuPercent.Value) : Theme.Emerald;
            if (_cpuPercent.HasValue && _cpuPercent.Value < 75.0) cpuColor = Theme.Emerald;
            Color memColor = _memPercent.HasValue ? Theme.PickThresholdColor(_memPercent.Value) : Theme.Accent;

            DrawSingleRing(g, bounds.X + padX, colW, ringY, ringSize, _cpuRing.Value, cpuColor, IconKind.Cpu,
                _cpuPercent.HasValue ? _cpuPercent.Value.ToString("0") + "%" : "—", "CPU");

            DrawSingleRing(g, bounds.X + padX + colW, colW, ringY, ringSize, _memRing.Value, memColor, IconKind.Memory,
                _memPercent.HasValue ? _memPercent.Value.ToString("0") + "%" : "—", string.IsNullOrEmpty(_memSummary) ? "内存" : _memSummary);

            int usbPct = _totalPorts > 0 ? (int)Math.Round(_connectedPorts.Count * 100.0 / _totalPorts) : 0;
            DrawSingleRing(g, bounds.X + padX + colW * 2, colW, ringY, ringSize, _usbRing.Value, Theme.Emerald, IconKind.Usb,
                _totalPorts > 0 ? usbPct + "%" : "—", _connectedPorts.Count + "/" + _totalPorts);
        }

        private static void DrawSingleRing(Graphics g, int colX, int colW, int ringY, int ringSize,
            float fraction, Color arcColor, IconKind icon, string pctText, string subText)
        {
            float cx = colX + colW * 0.5f;
            float rx = cx - ringSize * 0.5f;
            var ringRect = new RectangleF(rx, ringY, ringSize, ringSize);
            float stroke = Theme.Sf(ringSize < Theme.S(40) ? 3.8f : 4.5f);

            using (var trackPen = new Pen(Theme.Field, stroke))
            {
                g.DrawEllipse(trackPen, ringRect);
            }

            float sweep = Math.Max(0f, Math.Min(1f, fraction)) * 360f;
            if (sweep >= 2f)
            {
                using (var arcPen = new Pen(arcColor, stroke))
                {
                    arcPen.StartCap = LineCap.Round;
                    arcPen.EndCap = LineCap.Round;
                    g.DrawArc(arcPen, ringRect, -90f, sweep);
                }
            }

            float iconS = Theme.Sf(ringSize < Theme.S(40) ? 13f : 16f);
            Icons.Draw(g, icon, new RectangleF(cx - iconS * 0.5f, ringY + (ringSize - iconS) * 0.5f, iconS, iconS),
                Theme.TextPrimary, Theme.Sf(1.45f));

            TextRenderer.DrawText(g, pctText, Theme.FontMonoSmall,
                new Rectangle(colX, ringY + ringSize + Theme.S(7), colW, Theme.S(16)),
                Theme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            TextRenderer.DrawText(g, subText, Theme.FontMicro,
                new Rectangle(colX, ringY + ringSize + Theme.S(23), colW, Theme.S(15)),
                Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawProcessesCard(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            Theme.DrawRoundedCard(g, bounds, Theme.Sf(12f), Theme.CardSurface, Theme.Hairline, true);

            int pad = Theme.S(16);
            Icons.Draw(g, IconKind.Process, new RectangleF(bounds.X + pad, bounds.Y + Theme.Sf(13f), Theme.Sf(14f), Theme.Sf(14f)),
                Theme.Accent, Theme.Sf(1.4f));
            TextRenderer.DrawText(g, "活跃进程", Theme.FontCardTitle,
                new Rectangle(bounds.X + Theme.S(36), bounds.Y + Theme.S(10), Theme.S(120), Theme.S(20)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            TextRenderer.DrawText(g, "查看全部", Theme.FontSmall, _procMoreBounds,
                _hoveredProcMore ? Theme.TextPrimary : Theme.Accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            if (_topProcesses.Count == 0 || _procRows.Count == 0)
            {
                TextRenderer.DrawText(g, "正在统计进程占用…", Theme.FontSmall,
                    new Rectangle(bounds.X + pad, bounds.Y + Theme.S(52), Math.Max(Theme.S(40), bounds.Width - pad * 2), Theme.S(24)),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            double maxCpu = 1.0;
            for (int i = 0; i < _topProcesses.Count; i++)
            {
                double c = _topProcesses[i].Cpu ?? 0.0;
                if (c > maxCpu) maxCpu = c;
            }

            int count = Math.Min(_topProcesses.Count, _procRows.Count);
            if (_procHoverAlpha.Value > 0.01f && count > 0)
            {
                Rectangle firstRow = _procRows[0].Bounds;
                Rectangle lastRow = _procRows[count - 1].Bounds;
                var clipRect = new Rectangle(firstRow.X, firstRow.Y, firstRow.Width, Math.Max(firstRow.Height, lastRow.Bottom - firstRow.Y));
                var glideRect = new RectangleF(firstRow.X, bounds.Y + _procHoverY.Value, firstRow.Width, firstRow.Height);
                int hoverAlpha = (int)Math.Round(255f * Math.Max(0f, Math.Min(1f, _procHoverAlpha.Value)));
                GraphicsState hoverState = g.Save();
                try
                {
                    g.SetClip(clipRect, CombineMode.Intersect);
                    using (GraphicsPath rp = Theme.CreateRoundedRect(glideRect, Theme.Sf(6f)))
                    using (var rb = new SolidBrush(Theme.WithAlpha(Theme.RowHover, hoverAlpha)))
                    {
                        g.FillPath(rb, rp);
                    }
                }
                finally
                {
                    g.Restore(hoverState);
                }
            }

            for (int i = 0; i < count; i++)
            {
                ProcessSample p = _topProcesses[i];
                Rectangle rowRect = _procRows[i].Bounds;
                int rowH = rowRect.Height;

                int rightStatsW = Theme.S(112);
                int nameW = Math.Min(Theme.S(145), Math.Max(Theme.S(64), Math.Min((int)Math.Round(rowRect.Width * 0.42), rowRect.Width - rightStatsW - Theme.S(36))));
                TextRenderer.DrawText(g, p.Name, Theme.FontBody,
                    new Rectangle(rowRect.X + Theme.S(8), rowRect.Y, nameW, rowH),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                int barLeft = rowRect.X + Theme.S(12) + nameW;
                int barW = rowRect.Right - rightStatsW - barLeft - Theme.S(8);
                if (barW >= Theme.S(16))
                {
                    float barH = Theme.Sf(5f);
                    var barTrack = new RectangleF(barLeft, rowRect.Y + (rowH - barH) * 0.5f, barW, barH);
                    using (GraphicsPath bt = Theme.CreateRoundedRect(barTrack, barH * 0.5f))
                    using (var tb = new SolidBrush(Theme.Field))
                    {
                        g.FillPath(tb, bt);
                    }

                    double cpu = p.Cpu ?? 0.0;
                    float frac = i < _procBarTweens.Length
                        ? Math.Max(0f, Math.Min(1f, _procBarTweens[i].Value))
                        : (float)Math.Max(0.0, Math.Min(1.0, cpu / maxCpu));
                    if (frac * barW >= 2f)
                    {
                        var fillRect = new RectangleF(barTrack.X, barTrack.Y, Math.Max(Theme.Sf(4f), barW * frac), barH);
                        using (GraphicsPath bf = Theme.CreateRoundedRect(fillRect, barH * 0.5f))
                        using (var fb = new SolidBrush(Theme.PickThresholdColor(cpu)))
                        {
                            g.FillPath(fb, bf);
                        }
                    }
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
            Theme.DrawRoundedCard(g, bounds, Theme.Sf(12f), Theme.CardSurface, Theme.Hairline, true);

            int pad = Theme.S(16);
            Icons.Draw(g, IconKind.Timeline, new RectangleF(bounds.X + pad, bounds.Y + Theme.Sf(13f), Theme.Sf(14f), Theme.Sf(14f)),
                Theme.Accent, Theme.Sf(1.4f));
            TextRenderer.DrawText(g, "最近活动", Theme.FontCardTitle,
                new Rectangle(bounds.X + Theme.S(36), bounds.Y + Theme.S(10), Theme.S(90), Theme.S(20)),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            TextRenderer.DrawText(g, "查看全部", Theme.FontSmall, _eventsMoreBounds,
                _hoveredEventsMore ? Theme.TextPrimary : Theme.Accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            string sockText = _networkTables == 0 ? "网络端点不可读" : ("TCP " + _tcpCount + " | UDP " + _udpCount);
            int sockW = TextRenderer.MeasureText(sockText, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(14);
            var sockRect = new RectangleF(_eventsMoreBounds.Left - Theme.S(10) - sockW, bounds.Y + Theme.Sf(11f), sockW, Theme.Sf(18f));
            if (sockRect.X > bounds.X + Theme.S(110))
            {
                Theme.DrawBadge(g, sockRect, sockText, Theme.FontMonoMicro, Theme.Card, Theme.Hairline, Theme.TextMuted);
            }

            if (_recentEvents.Count == 0)
            {
                TextRenderer.DrawText(g, "等待捕获 USB 插拔或进程变动", Theme.FontSmall,
                    new Rectangle(bounds.X + pad, bounds.Y + Theme.S(58), Math.Max(Theme.S(40), bounds.Width - pad * 2), Theme.S(24)),
                    Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            int rowH = Theme.S(38);
            int y = bounds.Y + Theme.S(40);
            for (int i = 0; i < _recentEvents.Count; i++)
            {
                TimelineEntry ev = _recentEvents[i];
                var rowRect = new Rectangle(bounds.X + Theme.S(12), y, Math.Max(Theme.S(60), bounds.Width - Theme.S(24)), rowH);
                using (GraphicsPath rp = Theme.CreateRoundedRect(rowRect, Theme.Sf(8f)))
                using (var rb = new SolidBrush(Theme.Card))
                {
                    g.FillPath(rb, rp);
                }

                float iconS = Theme.Sf(13f);
                Icons.Draw(g, ev.Icon, new RectangleF(rowRect.X + Theme.Sf(10f), rowRect.Y + (rowH - iconS) * 0.5f, iconS, iconS),
                    ev.Accent, Theme.Sf(1.45f));

                int kindW = TextRenderer.MeasureText(ev.Kind, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(12);
                var kRect = new RectangleF(rowRect.X + Theme.Sf(30f), rowRect.Y + (rowH - Theme.Sf(18f)) * 0.5f, kindW, Theme.Sf(18f));
                Theme.DrawBadge(g, kRect, ev.Kind, Theme.FontMicro,
                    Theme.WithAlpha(ev.Accent, 24), Theme.WithAlpha(ev.Accent, 68), ev.Accent);

                int timeW = Theme.S(64);
                TextRenderer.DrawText(g, ev.Time.ToString("HH:mm:ss"), Theme.FontMonoMicro,
                    new Rectangle(rowRect.Right - timeW - Theme.S(10), rowRect.Y, timeW, rowH),
                    Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                int subX = (int)Math.Round(kRect.Right + Theme.Sf(8f));
                int subW = Math.Max(Theme.S(36), rowRect.Right - timeW - Theme.S(16) - subX);
                TextRenderer.DrawText(g, ev.Subject + "  " + ev.Where, Theme.FontBody,
                    new Rectangle(subX, rowRect.Y, subW, rowH),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                y += rowH + Theme.S(6);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m)) return;
            base.WndProc(ref m);
        }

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
                    LayoutStage();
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
                    LayoutStage();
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
