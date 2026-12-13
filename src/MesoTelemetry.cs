using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class PowerIntelligenceSnapshot
    {
        public bool HasBattery;
        public bool OnAcPower;
        public bool IsCharging;
        public int? Percent;
        public int? RemainingMinutes;
        public int? DesignCapacityMwh;
        public int? FullChargedCapacityMwh;
        public double? HealthPercent;
        public double? PowerWatts; // positive = charging, negative = discharging
        public double? VoltageVolts;
        public string StatusHeadline;
        public string StatusNarrative;
    }

    internal sealed class StorageVolumeInfo
    {
        public string RootPath;
        public string Name;
        public string Label;
        public string DriveTypeText;
        public string FileSystem;
        public bool IsRemovable;
        public long TotalBytes;
        public long FreeBytes;
        public long UsedBytes;
        public double UsedPercent;
        public bool LowSpaceWarning;
    }

    internal sealed class DisplayMonitorInfo
    {
        public string DeviceName;
        public string FriendlyName;
        public bool IsPrimary;
        public int WidthPx;
        public int HeightPx;
        public int RefreshHz;
        public string PositionText;
    }

    internal sealed class NetworkAdapterInfo
    {
        public string Id;
        public string Name;
        public string InterfaceTypeText;
        public string IpAddress;
        public long LinkSpeedBps;
        public double DownloadRateBps;
        public double UploadRateBps;
        public bool IsPrimary;
    }

    internal sealed class SystemHardwareSnapshot
    {
        public DateTime CapturedAt;
        public PowerIntelligenceSnapshot Power;
        public List<StorageVolumeInfo> Volumes = new List<StorageVolumeInfo>();
        public List<DisplayMonitorInfo> Displays = new List<DisplayMonitorInfo>();
        public List<NetworkAdapterInfo> Adapters = new List<NetworkAdapterInfo>();
        public double TotalDownloadBps;
        public double TotalUploadBps;
        public string PrimaryNetName;
        public string PrimaryNetIp;
        public long PrimaryNetSpeedBps;
        public double UptimeSeconds;
    }

    internal sealed class SystemHardwareSampler
    {
        private const int WmiBatteryRefreshSeconds = 10;
        private const int VolumeRefreshSeconds = 6;
        private const int DisplayRefreshSeconds = 8;

        private readonly object _lock = new object();
        private readonly Dictionary<string, long> _prevRx = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _prevTx = new Dictionary<string, long>(StringComparer.Ordinal);
        private long _prevNetTick;

        private List<StorageVolumeInfo> _cachedVolumes = new List<StorageVolumeInfo>();
        private long _volumesUpdatedTick;

        private List<DisplayMonitorInfo> _cachedDisplays = new List<DisplayMonitorInfo>();
        private long _displaysUpdatedTick;

        private readonly object _wmiLock = new object();
        private int? _wmiDesignMwh;
        private int? _wmiFullMwh;
        private double? _wmiPowerWatts;
        private double? _wmiVoltageV;
        private bool _wmiCharging;
        private bool _wmiDischarging;
        private bool _wmiPowerOnline;
        private long _wmiNextTriggerTick;
        private int _wmiInFlight;

        public SystemHardwareSnapshot Capture()
        {
            lock (_lock)
            {
                long nowTick = Stopwatch.GetTimestamp();
                var snap = new SystemHardwareSnapshot
                {
                    CapturedAt = DateTime.Now,
                    UptimeSeconds = GetTickCount64() / 1000.0
                };

                // 1. Battery & Power Intelligence (instant Win32 + non-blocking WMI capacity/wattage)
                SYSTEM_POWER_STATUS sps;
                bool spsOk = GetSystemPowerStatus(out sps);
                bool hasBattery = spsOk && (sps.BatteryFlag & 128) == 0 && !(sps.BatteryFlag == 255 && sps.BatteryLifePercent == 255);
                if (hasBattery)
                {
                    if (_lastAcLineStatus != 255 && sps.ACLineStatus != _lastAcLineStatus)
                    {
                        _wmiNextTriggerTick = 0; // Immediate refresh on AC plug/unplug transition
                    }
                    _lastAcLineStatus = sps.ACLineStatus;
                    TriggerWmiBatteryRefreshIfDue(nowTick);
                }
                snap.Power = CapturePowerSnapshot(spsOk, sps, hasBattery);

                // 2. Storage volumes (refreshed every 6s)
                if (_cachedVolumes.Count == 0 || ElapsedSeconds(_volumesUpdatedTick, nowTick) >= VolumeRefreshSeconds)
                {
                    _cachedVolumes = EnumerateVolumes();
                    _volumesUpdatedTick = nowTick;
                }
                snap.Volumes.AddRange(_cachedVolumes);

                // 3. Connected displays (refreshed every 8s)
                if (_cachedDisplays.Count == 0 || ElapsedSeconds(_displaysUpdatedTick, nowTick) >= DisplayRefreshSeconds)
                {
                    _cachedDisplays = EnumerateDisplays();
                    _displaysUpdatedTick = nowTick;
                }
                snap.Displays.AddRange(_cachedDisplays);

                // 4. Live network interfaces & throughput
                CaptureNetworkAdapters(snap, nowTick);

                return snap;
            }
        }

        private static double ElapsedSeconds(long prevTick, long nowTick)
        {
            if (prevTick <= 0) return 9999.0;
            return (nowTick - prevTick) / (double)Stopwatch.Frequency;
        }

        private byte _lastAcLineStatus = 255;
        private long _wmiFullCapUpdatedTick;

        private static ManagementObjectSearcher CreateBoundedWmiSearcher(string scopePath, string query)
        {
            var opts = new EnumerationOptions
            {
                Timeout = TimeSpan.FromSeconds(2),
                ReturnImmediately = true,
                Rewindable = false
            };
            return new ManagementObjectSearcher(new ManagementScope(scopePath), new ObjectQuery(query), opts);
        }

        private void TriggerWmiBatteryRefreshIfDue(long nowTick)
        {
            if (nowTick < _wmiNextTriggerTick) return;
            if (Interlocked.CompareExchange(ref _wmiInFlight, 1, 0) != 0) return;
            _wmiNextTriggerTick = nowTick + (long)(WmiBatteryRefreshSeconds * Stopwatch.Frequency);
            bool needDesign;
            bool needFull;
            lock (_wmiLock)
            {
                needDesign = !_wmiDesignMwh.HasValue;
                needFull = !_wmiFullMwh.HasValue || ElapsedSeconds(_wmiFullCapUpdatedTick, nowTick) >= 600.0;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    int? designMwh = null;
                    int? fullMwh = null;
                    double? watts = null;
                    double? volts = null;
                    bool charging = false;
                    bool discharging = false;
                    bool powerOnline = false;

                    if (needDesign)
                    {
                        try
                        {
                            using (var s1 = CreateBoundedWmiSearcher(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData"))
                            using (ManagementObjectCollection r1 = s1.Get())
                            {
                                foreach (ManagementBaseObject o in r1)
                                {
                                    using (o)
                                    {
                                        uint v = Convert.ToUInt32(o["DesignedCapacity"]);
                                        if (v > 0 && v < 500000) designMwh = (int)v;
                                        break;
                                    }
                                }
                            }
                        }
                        catch (Exception) { }
                    }

                    if (needFull)
                    {
                        try
                        {
                            using (var s2 = CreateBoundedWmiSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                            using (ManagementObjectCollection r2 = s2.Get())
                            {
                                foreach (ManagementBaseObject o in r2)
                                {
                                    using (o)
                                    {
                                        uint v = Convert.ToUInt32(o["FullChargedCapacity"]);
                                        if (v > 0 && v < 500000) fullMwh = (int)v;
                                        break;
                                    }
                                }
                            }
                        }
                        catch (Exception) { }
                    }

                    try
                    {
                        using (var s3 = CreateBoundedWmiSearcher(@"root\WMI", "SELECT Charging, Discharging, PowerOnline, ChargeRate, DischargeRate, Voltage FROM BatteryStatus"))
                        using (ManagementObjectCollection r3 = s3.Get())
                        {
                            foreach (ManagementBaseObject o in r3)
                            {
                                using (o)
                                {
                                    charging = Convert.ToBoolean(o["Charging"]);
                                    discharging = Convert.ToBoolean(o["Discharging"]);
                                    powerOnline = Convert.ToBoolean(o["PowerOnline"]);
                                    uint cRate = Convert.ToUInt32(o["ChargeRate"]);
                                    uint dRate = Convert.ToUInt32(o["DischargeRate"]);
                                    uint mv = Convert.ToUInt32(o["Voltage"]);
                                    if (mv > 1000 && mv < 60000) volts = mv / 1000.0;
                                    if (charging && cRate > 0 && cRate < 400000) watts = cRate / 1000.0;
                                    else if (discharging && dRate > 0 && dRate < 400000) watts = -(dRate / 1000.0);
                                    else if (powerOnline) watts = 0.0;
                                    break;
                                }
                            }
                        }
                    }
                    catch (Exception) { }

                    lock (_wmiLock)
                    {
                        if (designMwh.HasValue) _wmiDesignMwh = designMwh;
                        if (fullMwh.HasValue)
                        {
                            _wmiFullMwh = fullMwh;
                            _wmiFullCapUpdatedTick = Stopwatch.GetTimestamp();
                        }
                        _wmiPowerWatts = watts;
                        _wmiVoltageV = volts;
                        _wmiCharging = charging;
                        _wmiDischarging = discharging;
                        _wmiPowerOnline = powerOnline;
                    }
                }
                catch (Exception) { }
                finally
                {
                    Interlocked.Exchange(ref _wmiInFlight, 0);
                }
            });
        }

        private PowerIntelligenceSnapshot CapturePowerSnapshot(bool ok, SYSTEM_POWER_STATUS sps, bool hasBattery)
        {
            var p = new PowerIntelligenceSnapshot();
            bool noBattery = !ok || !hasBattery;

            int? designMwh;
            int? fullMwh;
            double? watts;
            double? volts;
            bool wmiCharging;
            bool wmiOnline;
            lock (_wmiLock)
            {
                designMwh = _wmiDesignMwh;
                fullMwh = _wmiFullMwh;
                watts = _wmiPowerWatts;
                volts = _wmiVoltageV;
                wmiCharging = _wmiCharging;
                wmiOnline = _wmiPowerOnline;
            }

            if (noBattery)
            {
                p.HasBattery = false;
                p.OnAcPower = true;
                p.StatusHeadline = "交流电源直供";
                p.StatusNarrative = "当前主机未检测到内置电池，由外部交流电源稳定供电。";
                return p;
            }

            p.HasBattery = true;
            // Trust real-time Win32 ACLineStatus when known (0 or 1); fall back to WMI only if unknown (255).
            p.OnAcPower = sps.ACLineStatus == 1 || (sps.ACLineStatus == 255 && wmiOnline);
            p.IsCharging = p.OnAcPower && (((sps.BatteryFlag & 8) != 0) || wmiCharging);
            if (sps.BatteryLifePercent <= 100) p.Percent = sps.BatteryLifePercent;
            if (sps.BatteryLifeTime != 0xFFFFFFFFu && sps.BatteryLifeTime > 60 && sps.BatteryLifeTime < 86400 * 3)
            {
                p.RemainingMinutes = (int)(sps.BatteryLifeTime / 60u);
            }
            p.DesignCapacityMwh = designMwh;
            p.FullChargedCapacityMwh = fullMwh;
            if (designMwh.HasValue && fullMwh.HasValue && designMwh.Value > 0)
            {
                double health = (fullMwh.Value * 100.0) / designMwh.Value;
                if (health > 100.0) health = 100.0;
                p.HealthPercent = health;
            }
            p.PowerWatts = watts;
            p.VoltageVolts = volts;

            // Meso-style natural-language charging & power state narrative
            int pct = p.Percent ?? 0;
            if (p.IsCharging)
            {
                if (watts.HasValue && watts.Value >= 25.0)
                {
                    p.StatusHeadline = "快充进行中";
                    p.StatusNarrative = "正在高功率充电 (" + watts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " W)，当前电量 " + pct + "%。";
                }
                else if (watts.HasValue && watts.Value > 0.5)
                {
                    p.StatusHeadline = "常规充电中";
                    p.StatusNarrative = "充电功率 " + watts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " W，接近满电时将自动涓流保护。";
                }
                else
                {
                    p.StatusHeadline = "正在充电";
                    p.StatusNarrative = "已接入外部电源并正在为电池补能，当前电量 " + pct + "%。";
                }
            }
            else if (p.OnAcPower)
            {
                if (pct >= 95)
                {
                    p.StatusHeadline = "满电维持保护";
                    p.StatusNarrative = "已接通交流电源，电池处于高电量稳压维持状态，减少循环损耗。";
                }
                else
                {
                    p.StatusHeadline = "已接电源 (未充电)";
                    p.StatusNarrative = "检测到外部电源接入且电量保持在 " + pct + "%，可能启用了电池养护上限。";
                }
            }
            else
            {
                string rem = p.RemainingMinutes.HasValue ? ("预计续航 " + FormatMinutes(p.RemainingMinutes.Value)) : "正在估算剩余续航";
                if (watts.HasValue && watts.Value < -0.5)
                {
                    p.StatusHeadline = "电池放电中";
                    p.StatusNarrative = "当前整机实时功耗 " + Math.Abs(watts.Value).ToString("0.0", CultureInfo.InvariantCulture) + " W，" + rem + "。";
                }
                else
                {
                    p.StatusHeadline = "电池供电";
                    p.StatusNarrative = "当前由内置电池供电 (" + pct + "%)，" + rem + "。";
                }
            }

            return p;
        }

        private static string FormatMinutes(int totalMinutes)
        {
            int h = totalMinutes / 60;
            int m = totalMinutes % 60;
            if (h > 0) return h + "h " + m + "m";
            return m + "m";
        }

        private static List<StorageVolumeInfo> EnumerateVolumes()
        {
            var list = new List<StorageVolumeInfo>();
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int i = 0; i < drives.Length; i++)
                {
                    DriveInfo d = drives[i];
                    try
                    {
                        if (!d.IsReady) continue;
                        long total = d.TotalSize;
                        if (total <= 0) continue;
                        long free = d.AvailableFreeSpace;
                        long used = Math.Max(0L, total - free);
                        double usedPct = (used * 100.0) / total;
                        double freePct = 100.0 - usedPct;
                        bool removable = d.DriveType == DriveType.Removable;
                        string typeText;
                        switch (d.DriveType)
                        {
                            case DriveType.Fixed: typeText = "本地磁盘"; break;
                            case DriveType.Removable: typeText = "外置可移动"; break;
                            case DriveType.Network: typeText = "网络映射"; break;
                            case DriveType.CDRom: typeText = "光驱"; break;
                            default: typeText = "存储卷"; break;
                        }

                        string label = "";
                        try { label = d.VolumeLabel ?? ""; } catch (Exception) { }
                        string fs = "";
                        try { fs = d.DriveFormat ?? ""; } catch (Exception) { }
                        string shortName = d.Name.TrimEnd('\\');
                        if (string.IsNullOrEmpty(label))
                        {
                            label = removable ? "可移动磁盘" : "本地磁盘";
                        }

                        list.Add(new StorageVolumeInfo
                        {
                            RootPath = d.Name,
                            Name = shortName,
                            Label = label,
                            DriveTypeText = typeText,
                            FileSystem = fs,
                            IsRemovable = removable,
                            TotalBytes = total,
                            FreeBytes = free,
                            UsedBytes = used,
                            UsedPercent = usedPct,
                            LowSpaceWarning = freePct < 15.0
                        });
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return list;
        }

        private static List<DisplayMonitorInfo> EnumerateDisplays()
        {
            var list = new List<DisplayMonitorInfo>();
            try
            {
                Screen[] screens = Screen.AllScreens;
                for (int i = 0; i < screens.Length; i++)
                {
                    Screen sc = screens[i];
                    int hz = 60;
                    int widthPx = sc.Bounds.Width;
                    int heightPx = sc.Bounds.Height;
                    DEVMODE dm = new DEVMODE();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                    if (EnumDisplaySettings(sc.DeviceName, -1, ref dm))
                    {
                        if (dm.dmDisplayFrequency > 0) hz = dm.dmDisplayFrequency;
                        if (dm.dmPelsWidth > 0) widthPx = dm.dmPelsWidth;
                        if (dm.dmPelsHeight > 0) heightPx = dm.dmPelsHeight;
                    }

                    string friendly = sc.Primary ? "主显示器" : ("扩展显示器 #" + (i + 1));
                    try
                    {
                        DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                        dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                        if (EnumDisplayDevices(sc.DeviceName, 0, ref dd, 0) && !string.IsNullOrEmpty(dd.DeviceString))
                        {
                            string s = dd.DeviceString.Trim();
                            if (!string.Equals(s, "Generic PnP Monitor", StringComparison.OrdinalIgnoreCase))
                            {
                                friendly = s;
                            }
                        }
                    }
                    catch (Exception) { }

                    list.Add(new DisplayMonitorInfo
                    {
                        DeviceName = sc.DeviceName,
                        FriendlyName = friendly,
                        IsPrimary = sc.Primary,
                        WidthPx = widthPx,
                        HeightPx = heightPx,
                        RefreshHz = hz,
                        PositionText = sc.Bounds.X + ", " + sc.Bounds.Y
                    });
                }
            }
            catch (Exception) { }
            return list;
        }

        private static bool IsVirtualOrTunnelAdapter(NetworkInterface nic, string ip)
        {
            string combined = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
            if (combined.Contains("wintun") || combined.Contains("wireguard") || combined.Contains("tailscale") ||
                combined.Contains("clash") || combined.Contains("mihomo") || combined.Contains("sing-box") ||
                combined.Contains("zerotier") || combined.Contains("tap-") || combined.Contains("openvpn") ||
                combined.Contains("npcap") || combined.Contains("radmin") || combined.Contains("hamachi"))
            {
                return true;
            }
            if (!string.IsNullOrEmpty(ip) && (ip.StartsWith("198.18.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal)))
            {
                return true;
            }
            if (nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet &&
                nic.NetworkInterfaceType != NetworkInterfaceType.FastEthernetT)
            {
                return true;
            }
            return false;
        }

        private void CaptureNetworkAdapters(SystemHardwareSnapshot snap, long nowTick)
        {
            double elapsed = _prevNetTick > 0 ? (nowTick - _prevNetTick) / (double)Stopwatch.Frequency : 0.0;
            bool validDelta = elapsed >= 0.2 && elapsed <= 30.0;
            _prevNetTick = nowTick;

            double physDown = 0.0;
            double physUp = 0.0;
            double allDown = 0.0;
            double allUp = 0.0;
            bool hasPhysical = false;
            var physicalList = new List<NetworkAdapterInfo>();
            var virtualList = new List<NetworkAdapterInfo>();
            NetworkAdapterInfo bestPhysical = null;
            double bestPhysScore = -1.0;
            NetworkAdapterInfo bestVirtual = null;
            double bestVirtScore = -1.0;
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    try
                    {
                        if (nic.OperationalStatus != OperationalStatus.Up) continue;
                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                            nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                        string descLower = (nic.Description ?? "").ToLowerInvariant();
                        bool isKnownTunnel = IsVirtualOrTunnelAdapter(nic, null);
                        if (!isKnownTunnel && (descLower.Contains("virtual") || descLower.Contains("vmware") ||
                            descLower.Contains("hyper-v") || descLower.Contains("bluetooth") ||
                            descLower.Contains("vethernet") || descLower.Contains("loopback")))
                        {
                            continue;
                        }

                        long rx = 0;
                        long tx = 0;
                        try
                        {
                            IPInterfaceStatistics ipStats = nic.GetIPStatistics();
                            rx = ipStats.BytesReceived;
                            tx = ipStats.BytesSent;
                        }
                        catch (Exception)
                        {
                            IPv4InterfaceStatistics stats4 = nic.GetIPv4Statistics();
                            rx = stats4.BytesReceived;
                            tx = stats4.BytesSent;
                        }
                        double downRate = 0.0;
                        double upRate = 0.0;

                        long prevRx;
                        long prevTx;
                        if (validDelta && _prevRx.TryGetValue(nic.Id, out prevRx) && _prevTx.TryGetValue(nic.Id, out prevTx))
                        {
                            if (rx >= prevRx) downRate = (rx - prevRx) / elapsed;
                            if (tx >= prevTx) upRate = (tx - prevTx) / elapsed;
                        }
                        _prevRx[nic.Id] = rx;
                        _prevTx[nic.Id] = tx;
                        seenIds.Add(nic.Id);

                        string ip = "—";
                        IPInterfaceProperties props = nic.GetIPProperties();
                        for (int a = 0; a < props.UnicastAddresses.Count; a++)
                        {
                            if (props.UnicastAddresses[a].Address.AddressFamily == AddressFamily.InterNetwork)
                            {
                                ip = props.UnicastAddresses[a].Address.ToString();
                                break;
                            }
                        }

                        bool isVirt = isKnownTunnel || IsVirtualOrTunnelAdapter(nic, ip);
                        string typeText = isVirt
                            ? "虚拟隧道"
                            : (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "以太网");

                        var info = new NetworkAdapterInfo
                        {
                            Id = nic.Id,
                            Name = string.IsNullOrEmpty(nic.Name) ? nic.Description : nic.Name,
                            InterfaceTypeText = typeText,
                            IpAddress = ip,
                            LinkSpeedBps = nic.Speed,
                            DownloadRateBps = downRate,
                            UploadRateBps = upRate
                        };

                        allDown += downRate;
                        allUp += upRate;

                        double score = (ip != "—" ? 1000.0 : 0.0) + downRate + upRate;
                        if (!isVirt)
                        {
                            hasPhysical = true;
                            physDown += downRate;
                            physUp += upRate;
                            physicalList.Add(info);
                            if (score > bestPhysScore) { bestPhysScore = score; bestPhysical = info; }
                        }
                        else
                        {
                            virtualList.Add(info);
                            if (score > bestVirtScore) { bestVirtScore = score; bestVirtual = info; }
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }

            // Prune disconnected adapter counters to prevent unbounded dictionary growth
            if (_prevRx.Count > seenIds.Count + 8)
            {
                var stale = new List<string>();
                foreach (string id in _prevRx.Keys)
                {
                    if (!seenIds.Contains(id)) stale.Add(id);
                }
                for (int i = 0; i < stale.Count; i++)
                {
                    _prevRx.Remove(stale[i]);
                    _prevTx.Remove(stale[i]);
                }
            }

            NetworkAdapterInfo bestPrimary = bestPhysical ?? bestVirtual;

            for (int i = 0; i < physicalList.Count; i++) snap.Adapters.Add(physicalList[i]);
            for (int i = 0; i < virtualList.Count; i++) snap.Adapters.Add(virtualList[i]);

            snap.TotalDownloadBps = hasPhysical ? physDown : allDown;
            snap.TotalUploadBps = hasPhysical ? physUp : allUp;
            if (bestPrimary != null)
            {
                bestPrimary.IsPrimary = true;
                snap.PrimaryNetName = bestPrimary.Name + " (" + bestPrimary.InterfaceTypeText + ")";
                snap.PrimaryNetIp = bestPrimary.IpAddress;
                snap.PrimaryNetSpeedBps = bestPrimary.LinkSpeedBps;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
    }

    // Meso-inspired local USB Device Connection Memory (%LOCALAPPDATA%\PcActivityMonitor\device_profiles.tsv)
    internal sealed class UsbDeviceProfile
    {
        public string IdentityKey;
        public string DisplayName;
        public DateTime FirstSeenUtc;
        public DateTime LastSeenUtc;
        public int ConnectCount;
        public string BestSpeed;
        public long TotalConnectedSeconds;
    }

    internal sealed class DeviceProfileStore
    {
        private readonly Dictionary<string, UsbDeviceProfile> _profiles = new Dictionary<string, UsbDeviceProfile>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _currentlyConnected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastTickUtc = DateTime.UtcNow;
        private double _accumulatedSeconds;
        private bool _dirty;

        public DeviceProfileStore()
        {
            Load();
        }

        public static string ProfileIdentity(UsbPort port)
        {
            if (port == null) return "";
            if (!string.IsNullOrEmpty(port.InstanceId)) return port.InstanceId.Trim();
            if (!string.IsNullOrEmpty(port.HardwareId) && port.HardwareId != "—") return port.HardwareId + "|" + (port.Device ?? "");
            return port.Key ?? "";
        }

        public UsbDeviceProfile GetProfile(UsbPort port)
        {
            string id = ProfileIdentity(port);
            if (string.IsNullOrEmpty(id)) return null;
            UsbDeviceProfile p;
            return _profiles.TryGetValue(id, out p) ? p : null;
        }

        public void UpdateFromSnapshot(UsbSnapshot snap)
        {
            if (snap == null || snap.Ports == null) return;
            DateTime now = DateTime.UtcNow;
            double deltaSec = (now - _lastTickUtc).TotalSeconds;
            if (deltaSec < 0 || deltaSec > 120) deltaSec = 0;
            _lastTickUtc = now;
            _accumulatedSeconds += deltaSec;
            long wholeSeconds = (long)_accumulatedSeconds;
            if (wholeSeconds >= 1) _accumulatedSeconds -= wholeSeconds;
            else wholeSeconds = 0;

            var seenNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < snap.Ports.Count; i++)
            {
                UsbPort port = snap.Ports[i];
                if (port == null || !port.Connected) continue;
                string id = ProfileIdentity(port);
                if (string.IsNullOrEmpty(id)) continue;
                seenNow.Add(id);

                UsbDeviceProfile prof;
                bool isNewRecord = !_profiles.TryGetValue(id, out prof);
                if (isNewRecord)
                {
                    prof = new UsbDeviceProfile
                    {
                        IdentityKey = id,
                        DisplayName = port.Device ?? "USB 设备",
                        FirstSeenUtc = now,
                        LastSeenUtc = now,
                        ConnectCount = 1,
                        BestSpeed = port.Speed ?? "—",
                        TotalConnectedSeconds = 0
                    };
                    _profiles[id] = prof;
                    _dirty = true;
                }
                else
                {
                    if (!_currentlyConnected.Contains(id))
                    {
                        prof.ConnectCount++;
                        _dirty = true;
                    }
                    if (!string.IsNullOrEmpty(port.Device)) prof.DisplayName = port.Device;
                    prof.LastSeenUtc = now;
                    if (SpeedRank(port.Speed) > SpeedRank(prof.BestSpeed))
                    {
                        prof.BestSpeed = port.Speed;
                        _dirty = true;
                    }
                    if (_currentlyConnected.Contains(id) && wholeSeconds >= 1)
                    {
                        prof.TotalConnectedSeconds += wholeSeconds;
                        _dirty = true;
                    }
                }
            }

            _currentlyConnected.Clear();
            foreach (string id in seenNow) _currentlyConnected.Add(id);
        }

        public void SaveIfDirty()
        {
            if (!_dirty) return;
            try
            {
                string dir = Program.GetAppDataDirectory();
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "device_profiles.tsv");
                string temp = file + ".tmp";
                var sb = new StringBuilder();
                foreach (UsbDeviceProfile p in _profiles.Values)
                {
                    sb.Append(Sanitize(p.IdentityKey)).Append('\t')
                      .Append(Sanitize(p.DisplayName)).Append('\t')
                      .Append(p.FirstSeenUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(p.LastSeenUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(p.ConnectCount.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(Sanitize(p.BestSpeed)).Append('\t')
                      .Append(p.TotalConnectedSeconds.ToString(CultureInfo.InvariantCulture)).AppendLine();
                }
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null, true);
                else File.Move(temp, file);
                _dirty = false;
            }
            catch (Exception) { }
        }

        private void Load()
        {
            try
            {
                string file = Path.Combine(Program.GetAppDataDirectory(), "device_profiles.tsv");
                if (!File.Exists(file)) return;
                string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                long minTicks = DateTime.MinValue.Ticks;
                long maxTicks = DateTime.MaxValue.Ticks;
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] parts = lines[i].Split('\t');
                    if (parts.Length < 7 || string.IsNullOrEmpty(parts[0])) continue;
                    long firstTicks, lastTicks, totalSec;
                    int count;
                    if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out firstTicks) || firstTicks < minTicks || firstTicks > maxTicks) continue;
                    if (!long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out lastTicks) || lastTicks < minTicks || lastTicks > maxTicks) continue;
                    if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) count = 1;
                    if (!long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out totalSec)) totalSec = 0;
                    _profiles[parts[0]] = new UsbDeviceProfile
                    {
                        IdentityKey = parts[0],
                        DisplayName = parts[1],
                        FirstSeenUtc = new DateTime(firstTicks, DateTimeKind.Utc),
                        LastSeenUtc = new DateTime(lastTicks, DateTimeKind.Utc),
                        ConnectCount = Math.Max(1, count),
                        BestSpeed = parts[5],
                        TotalConnectedSeconds = Math.Max(0, totalSec)
                    };
                }
            }
            catch (Exception) { }
        }

        private static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static int SpeedRank(string speed)
        {
            if (string.IsNullOrEmpty(speed)) return 0;
            if (speed.IndexOf("10 Gb", StringComparison.OrdinalIgnoreCase) >= 0 || speed.IndexOf("SuperSpeedPlus", StringComparison.OrdinalIgnoreCase) >= 0) return 5;
            if (speed.IndexOf("5 Gb", StringComparison.OrdinalIgnoreCase) >= 0 || speed.IndexOf("SuperSpeed", StringComparison.OrdinalIgnoreCase) >= 0) return 4;
            if (speed.IndexOf("480", StringComparison.OrdinalIgnoreCase) >= 0) return 3;
            if (speed.IndexOf("12", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            if (speed.IndexOf("1.5", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            return 0;
        }

        public static string FormatDuration(long seconds)
        {
            if (seconds < 60) return seconds + " 秒";
            long mins = seconds / 60;
            if (mins < 60) return mins + " 分钟";
            long hrs = mins / 60;
            long remM = mins % 60;
            if (hrs < 24) return hrs + " 小时 " + remM + " 分";
            long days = hrs / 24;
            long remH = hrs % 24;
            return days + " 天 " + remH + " 小时";
        }
    }

    // Meso-inspired RAM-only local Clipboard History (privacy-first: never writes clipboard text to disk)
    internal sealed class ClipboardHistoryEntry
    {
        public string Id;
        public string Text;
        public string Preview;
        public string Category; // "LINK", "PATH", "CODE", "TEXT"
        public string CategoryLabel;
        public DateTime CapturedAt;
        public bool Pinned;
        public int CharCount;
    }

    internal sealed class ClipboardHistoryStore
    {
        private const int MaxEntries = 100;
        private readonly List<ClipboardHistoryEntry> _entries = new List<ClipboardHistoryEntry>();
        private int _seq;
        public bool Paused { get; set; }

        public int Count { get { return _entries.Count; } }

        public List<ClipboardHistoryEntry> GetEntries(string categoryFilter, string query)
        {
            var result = new List<ClipboardHistoryEntry>();
            string q = (query ?? "").Trim();
            for (int i = 0; i < _entries.Count; i++)
            {
                ClipboardHistoryEntry e = _entries[i];
                if (!string.IsNullOrEmpty(categoryFilter) && categoryFilter != "ALL" &&
                    !string.Equals(e.Category, categoryFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (q.Length > 0 &&
                    e.Text.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    e.CategoryLabel.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                result.Add(e);
            }
            // Pinned first, then most recent
            result.Sort(delegate(ClipboardHistoryEntry a, ClipboardHistoryEntry b)
            {
                if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;
                return b.CapturedAt.CompareTo(a.CapturedAt);
            });
            return result;
        }

        public ClipboardHistoryEntry FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Id == id) return _entries[i];
            }
            return null;
        }

        public bool RecordText(string rawText)
        {
            if (Paused || string.IsNullOrEmpty(rawText)) return false;
            // Truncate BEFORE trimming/classifying so multi-MB copies never stall the UI thread.
            if (rawText.Length > 65536) rawText = rawText.Substring(0, 65536);
            string trimmed = rawText.Trim();
            if (trimmed.Length == 0) return false;

            // Deduplicate: bubble existing identical entry to index 0 preserving pin state
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Text, rawText, StringComparison.Ordinal))
                {
                    ClipboardHistoryEntry existing = _entries[i];
                    existing.CapturedAt = DateTime.Now;
                    if (i > 0)
                    {
                        _entries.RemoveAt(i);
                        _entries.Insert(0, existing);
                    }
                    return true;
                }
            }

            string cat;
            string catLabel;
            string classifySample = trimmed.Length > 4096 ? trimmed.Substring(0, 4096) : trimmed;
            Classify(classifySample, out cat, out catLabel);

            // Single-pass O(140) whitespace collapse for preview
            var previewSb = new StringBuilder(144);
            bool prevSpace = false;
            bool truncated = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                bool isWs = (ch == ' ' || ch == '\r' || ch == '\n' || ch == '\t');
                if (isWs)
                {
                    if (!prevSpace && previewSb.Length > 0)
                    {
                        previewSb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    previewSb.Append(ch);
                    prevSpace = false;
                }
                if (previewSb.Length >= 140)
                {
                    if (i + 1 < trimmed.Length) truncated = true;
                    break;
                }
            }
            string preview = previewSb.ToString().TrimEnd();
            if (truncated) preview += "...";

            _seq++;
            _entries.Insert(0, new ClipboardHistoryEntry
            {
                Id = "clip:" + _seq.ToString(CultureInfo.InvariantCulture),
                Text = rawText,
                Preview = preview,
                Category = cat,
                CategoryLabel = catLabel,
                CapturedAt = DateTime.Now,
                Pinned = false,
                CharCount = rawText.Length
            });

            // Evict oldest unpinned entries beyond cap
            while (_entries.Count > MaxEntries)
            {
                int removeIdx = -1;
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    if (!_entries[i].Pinned) { removeIdx = i; break; }
                }
                if (removeIdx < 0) removeIdx = _entries.Count - 1;
                _entries.RemoveAt(removeIdx);
            }
            return true;
        }

        public bool TogglePin(string id)
        {
            ClipboardHistoryEntry e = FindById(id);
            if (e == null) return false;
            e.Pinned = !e.Pinned;
            return true;
        }

        public bool Remove(string id)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Id == id)
                {
                    _entries.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void ClearUnpinned()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (!_entries[i].Pinned) _entries.RemoveAt(i);
            }
        }

        private static void Classify(string trimmed, out string cat, out string label)
        {
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                cat = "LINK";
                label = "链接";
                return;
            }
            if ((trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/')) ||
                trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
                trimmed.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            {
                cat = "PATH";
                label = "路径";
                return;
            }
            if (trimmed.Contains("{") && trimmed.Contains("}") ||
                trimmed.Contains("=>") ||
                trimmed.StartsWith("git ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("npm ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("powershell", StringComparison.OrdinalIgnoreCase))
            {
                cat = "CODE";
                label = "代码";
                return;
            }
            cat = "TEXT";
            label = "文本";
        }
    }
}
