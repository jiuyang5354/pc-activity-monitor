using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PcActivityMonitor
{
    internal sealed class HardwareSensorSnapshot
    {
        public DateTime CapturedAt;
        public double? CpuFreqGhz;
        public double? CpuMaxFreqGhz;
        public double? CpuTempC;
        public double? CpuPowerWatts;

        public string GpuName;
        public double? GpuUsagePercent;
        public double? GpuTempC;
        public double? GpuPowerWatts;
        public int? GpuCoreClockMhz;
        public int? GpuMemClockMhz;
        public ulong? GpuVramUsedBytes;
        public ulong? GpuVramTotalBytes;
        public int? GpuFanPercent;

        public double? DiskTempC;
        public int? SystemFanRpm;

        public bool NvmlActive;
        public bool AcpiThermalActive;
        public bool LibreHmActive;
        public bool HwInfoActive;
        public bool RunningAsAdmin;
        public string SourceSummary;

        public double? GpuVramPercent
        {
            get
            {
                if (!GpuVramUsedBytes.HasValue || !GpuVramTotalBytes.HasValue || GpuVramTotalBytes.Value == 0)
                    return null;
                return Math.Max(0.0, Math.Min(100.0, (GpuVramUsedBytes.Value * 100.0) / GpuVramTotalBytes.Value));
            }
        }
    }

    /// <summary>
    /// Zero-driver, user-mode hardware sensor sampler:
    ///  - CPU real-time frequency via CallNtPowerInformation + PDH % Processor Performance
    ///  - NVIDIA GPU telemetry via driver-bundled nvml.dll (temp, power, clocks, VRAM, fan, usage)
    ///  - Native Windows ACPI CPU Thermal Zone fallback (zero-admin + elevated WMI)
    ///  - NVMe/SATA disk temperature via IOCTL_STORAGE_QUERY_PROPERTY (and elevated WMI/SMART)
    ///  - Optional zero-driver HWiNFO Shared Memory & LibreHardwareMonitor/OpenHardwareMonitor WMI bridges
    /// </summary>
    internal sealed class HardwareSensorSampler : IDisposable
    {
        private readonly object _lock = new object();
        private readonly NvmlProbe _nvml = new NvmlProbe();
        private readonly CpuFrequencyProbe _cpuFreq = new CpuFrequencyProbe();
        private readonly AcpiThermalProbe _acpiThermal = new AcpiThermalProbe();
        private readonly DiskTempProbe _diskTemp = new DiskTempProbe();
        private readonly LibreHmWmiProbe _libreHm = new LibreHmWmiProbe();
        private readonly HwInfoShmProbe _hwInfo = new HwInfoShmProbe();
        private bool _disposed;
        private long _lastDiskTempTick;
        private double? _cachedDiskTemp;
        private static readonly bool CachedIsAdmin = DetectAdministrator();

        public static bool IsRunningAsAdministrator()
        {
            return CachedIsAdmin;
        }

        private static bool DetectAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null) return false;
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public HardwareSensorSnapshot Capture(double? fallbackGpuPercent)
        {
            lock (_lock)
            {
                if (_disposed) return new HardwareSensorSnapshot { CapturedAt = DateTime.Now, SourceSummary = "已停止" };

                var snap = new HardwareSensorSnapshot
                {
                    CapturedAt = DateTime.Now,
                    GpuUsagePercent = fallbackGpuPercent,
                    RunningAsAdmin = CachedIsAdmin
                };

                // 1. CPU real-time frequency (pure user-mode, works on all Windows 10/11)
                double? curGhz, maxGhz;
                _cpuFreq.Sample(out curGhz, out maxGhz);
                snap.CpuFreqGhz = curGhz;
                snap.CpuMaxFreqGhz = maxGhz;

                // 2. NVIDIA GPU via nvml.dll (user-mode, driver-bundled)
                if (_nvml.TrySample(snap))
                {
                    snap.NvmlActive = true;
                }

                // 3. Highest-precision bridges first (HWiNFO SHM, then LibreHardwareMonitor / OpenHardwareMonitor WMI)
                if (_hwInfo.TryEnrich(snap))
                {
                    snap.HwInfoActive = true;
                }
                if (_libreHm.TryEnrich(snap))
                {
                    snap.LibreHmActive = true;
                }

                // 4. Native Windows CPU Thermal Zone fallback (pure user-mode, zero admin / zero driver!)
                if (!snap.CpuTempC.HasValue)
                {
                    double? acpiTemp = _acpiThermal.SampleCpuTempC();
                    if (acpiTemp.HasValue)
                    {
                        snap.CpuTempC = acpiTemp;
                        snap.AcpiThermalActive = true;
                    }
                }

                // 5. Native Disk temperature (IOCTL DeviceTemp + NVMe Health Log + MSFT_StorageReliabilityCounter + SMART WMI)
                bool diskProbeActive = false;
                if (!snap.DiskTempC.HasValue)
                {
                    long nowTick = Stopwatch.GetTimestamp();
                    if (_lastDiskTempTick == 0 || (nowTick - _lastDiskTempTick) / (double)Stopwatch.Frequency >= 10.0)
                    {
                        _cachedDiskTemp = _diskTemp.SamplePrimaryDiskTempC();
                        _lastDiskTempTick = nowTick;
                    }
                    if (_cachedDiskTemp.HasValue)
                    {
                        snap.DiskTempC = _cachedDiskTemp;
                        diskProbeActive = true;
                    }
                }

                // Compose concise honest source summary
                var sources = new List<string>();
                if (snap.CpuFreqGhz.HasValue) sources.Add("CPU 频率");
                if (snap.AcpiThermalActive) sources.Add("ACPI 热区");
                if (snap.NvmlActive) sources.Add("NVML");
                if (diskProbeActive) sources.Add("SMART/NVMe");
                if (snap.LibreHmActive) sources.Add("LibreHM");
                if (snap.HwInfoActive) sources.Add("HWiNFO");
                if (sources.Count == 0 && snap.GpuUsagePercent.HasValue) sources.Add("PDH");
                snap.SourceSummary = sources.Count > 0 ? string.Join(" + ", sources.ToArray()) : "基础遥测";

                return snap;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _nvml.Dispose();
                _cpuFreq.Dispose();
            }
        }

        private static ManagementObjectSearcher CreateBoundedSearcher(string scopePath, string query)
        {
            var opts = new EnumerationOptions
            {
                Timeout = TimeSpan.FromSeconds(2),
                ReturnImmediately = true,
                Rewindable = false
            };
            return new ManagementObjectSearcher(new ManagementScope(scopePath), new ObjectQuery(query), opts);
        }

        // ----------------------------------------------------------- CPU Frequency Probe
        private sealed class CpuFrequencyProbe : IDisposable
        {
            private IntPtr _pdhQuery;
            private IntPtr _pdhCounter;
            private bool _pdhInitAttempted;
            private bool _pdhReady;
            private bool _primed;
            private double _cachedBaseMaxMhz;

            public void Sample(out double? currentGhz, out double? maxGhz)
            {
                currentGhz = null;
                maxGhz = null;

                double? perfPct = SamplePdhProcessorPerformance();
                double baseMaxMhz = _cachedBaseMaxMhz;
                double fallbackCurMhz = 0.0;
                bool needPowerCall = baseMaxMhz <= 0.0 || !(perfPct.HasValue && perfPct.Value > 5.0 && perfPct.Value < 350.0);
                if (needPowerCall)
                {
                    try
                    {
                        int cpuCount = Math.Max(1, Environment.ProcessorCount);
                        int elemSize = Marshal.SizeOf(typeof(PROCESSOR_POWER_INFORMATION));
                        int bufSize = elemSize * cpuCount;
                        IntPtr ptr = Marshal.AllocHGlobal(bufSize);
                        try
                        {
                            uint status = CallNtPowerInformation(11 /* ProcessorInformation */, IntPtr.Zero, 0, ptr, (uint)bufSize);
                            if (status == 0)
                            {
                                double sumCur = 0.0;
                                double sumMax = 0.0;
                                int valid = 0;
                                for (int i = 0; i < cpuCount; i++)
                                {
                                    IntPtr itemPtr = IntPtr.Add(ptr, i * elemSize);
                                    PROCESSOR_POWER_INFORMATION info = (PROCESSOR_POWER_INFORMATION)Marshal.PtrToStructure(itemPtr, typeof(PROCESSOR_POWER_INFORMATION));
                                    if (info.MaxMhz > 0)
                                    {
                                        sumMax += info.MaxMhz;
                                        sumCur += info.CurrentMhz > 0 ? info.CurrentMhz : info.MaxMhz;
                                        valid++;
                                    }
                                }
                                if (valid > 0)
                                {
                                    baseMaxMhz = sumMax / valid;
                                    _cachedBaseMaxMhz = baseMaxMhz;
                                    fallbackCurMhz = sumCur / valid;
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(ptr);
                        }
                    }
                    catch (Exception) { }
                }

                if (baseMaxMhz <= 0.0) return;
                maxGhz = Math.Round(baseMaxMhz / 1000.0, 2);

                if (perfPct.HasValue && perfPct.Value > 5.0 && perfPct.Value < 350.0)
                {
                    currentGhz = Math.Round((baseMaxMhz * (perfPct.Value / 100.0)) / 1000.0, 2);
                }
                else if (fallbackCurMhz > 0.0)
                {
                    currentGhz = Math.Round(fallbackCurMhz / 1000.0, 2);
                }
            }

            private double? SamplePdhProcessorPerformance()
            {
                try
                {
                    if (!_pdhInitAttempted)
                    {
                        _pdhInitAttempted = true;
                        if (PdhOpenQuery(null, IntPtr.Zero, out _pdhQuery) == 0)
                        {
                            if (PdhAddEnglishCounter(_pdhQuery, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _pdhCounter) == 0)
                            {
                                _pdhReady = true;
                                PdhCollectQueryData(_pdhQuery);
                            }
                            else
                            {
                                PdhCloseQuery(_pdhQuery);
                                _pdhQuery = IntPtr.Zero;
                            }
                        }
                    }

                    if (!_pdhReady || _pdhQuery == IntPtr.Zero || _pdhCounter == IntPtr.Zero) return null;
                    if (PdhCollectQueryData(_pdhQuery) != 0) return null;
                    if (!_primed)
                    {
                        _primed = true;
                        return null;
                    }

                    uint type;
                    PDH_FMT_COUNTERVALUE val;
                    if (PdhGetFormattedCounterValue(_pdhCounter, 0x00000200u /* PDH_FMT_DOUBLE */, out type, out val) == 0 &&
                        (val.CStatus == 0 || val.CStatus == 1) && !double.IsNaN(val.doubleValue) && !double.IsInfinity(val.doubleValue))
                    {
                        return val.doubleValue;
                    }
                }
                catch (Exception) { }
                return null;
            }

            public void Dispose()
            {
                if (_pdhQuery != IntPtr.Zero)
                {
                    try { PdhCloseQuery(_pdhQuery); } catch (Exception) { }
                    _pdhQuery = IntPtr.Zero;
                    _pdhCounter = IntPtr.Zero;
                    _pdhReady = false;
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct PROCESSOR_POWER_INFORMATION
            {
                public uint Number;
                public uint MaxMhz;
                public uint CurrentMhz;
                public uint MhzLimit;
                public uint MaxIdleState;
                public uint CurrentIdleState;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct PDH_FMT_COUNTERVALUE
            {
                public uint CStatus;
                public double doubleValue;
            }

            [DllImport("powrprof.dll")]
            private static extern uint CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferLength, IntPtr outputBuffer, uint outputBufferLength);

            [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
            private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

            [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
            private static extern uint PdhAddEnglishCounter(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

            [DllImport("pdh.dll")]
            private static extern uint PdhCollectQueryData(IntPtr query);

            [DllImport("pdh.dll")]
            private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

            [DllImport("pdh.dll")]
            private static extern uint PdhCloseQuery(IntPtr query);
        }

        // ----------------------------------------------------------- NVIDIA NVML Dynamic Probe
        private sealed class NvmlProbe : IDisposable
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlInitFn();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlShutdownFn();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetCountFn(out uint count);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetHandleByIndexFn(uint index, out IntPtr device);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetNameFn(IntPtr device, StringBuilder name, uint length);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetTemperatureFn(IntPtr device, uint sensorType, out uint temp);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetPowerUsageFn(IntPtr device, out uint powerMw);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetClockInfoFn(IntPtr device, uint clockType, out uint clockMhz);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetFanSpeedFn(IntPtr device, out uint speedPercent);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetMemoryInfoFn(IntPtr device, out NvmlMemory memory);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int NvmlDeviceGetUtilizationRatesFn(IntPtr device, out NvmlUtilization util);

            [StructLayout(LayoutKind.Sequential)]
            private struct NvmlMemory
            {
                public ulong Total;
                public ulong Free;
                public ulong Used;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct NvmlUtilization
            {
                public uint Gpu;
                public uint Memory;
            }

            private IntPtr _module;
            private bool _initAttempted;
            private bool _initialized;
            private IntPtr _primaryDevice;
            private string _deviceName;

            private NvmlShutdownFn _shutdown;
            private NvmlDeviceGetTemperatureFn _getTemp;
            private NvmlDeviceGetPowerUsageFn _getPower;
            private NvmlDeviceGetClockInfoFn _getClock;
            private NvmlDeviceGetFanSpeedFn _getFan;
            private NvmlDeviceGetMemoryInfoFn _getMem;
            private NvmlDeviceGetUtilizationRatesFn _getUtil;

            private bool EnsureInitialized()
            {
                if (_initialized) return _primaryDevice != IntPtr.Zero;
                if (_initAttempted) return false;
                _initAttempted = true;

                try
                {
                    _module = LoadLibraryW("nvml.dll");
                    if (_module == IntPtr.Zero)
                    {
                        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                        if (!string.IsNullOrEmpty(pf))
                        {
                            string candidate = Path.Combine(Path.Combine(pf, "NVIDIA Corporation"), Path.Combine("NVSMI", "nvml.dll"));
                            if (File.Exists(candidate)) _module = LoadLibraryW(candidate);
                        }
                    }
                    if (_module == IntPtr.Zero) return false;

                    NvmlInitFn init = GetProc<NvmlInitFn>("nvmlInit_v2") ?? GetProc<NvmlInitFn>("nvmlInit");
                    _shutdown = GetProc<NvmlShutdownFn>("nvmlShutdown");
                    NvmlDeviceGetCountFn getCount = GetProc<NvmlDeviceGetCountFn>("nvmlDeviceGetCount_v2") ?? GetProc<NvmlDeviceGetCountFn>("nvmlDeviceGetCount");
                    NvmlDeviceGetHandleByIndexFn getHandle = GetProc<NvmlDeviceGetHandleByIndexFn>("nvmlDeviceGetHandleByIndex_v2") ?? GetProc<NvmlDeviceGetHandleByIndexFn>("nvmlDeviceGetHandleByIndex");
                    NvmlDeviceGetNameFn getName = GetProc<NvmlDeviceGetNameFn>("nvmlDeviceGetName");
                    _getTemp = GetProc<NvmlDeviceGetTemperatureFn>("nvmlDeviceGetTemperature");
                    _getPower = GetProc<NvmlDeviceGetPowerUsageFn>("nvmlDeviceGetPowerUsage");
                    _getClock = GetProc<NvmlDeviceGetClockInfoFn>("nvmlDeviceGetClockInfo");
                    _getFan = GetProc<NvmlDeviceGetFanSpeedFn>("nvmlDeviceGetFanSpeed");
                    _getMem = GetProc<NvmlDeviceGetMemoryInfoFn>("nvmlDeviceGetMemoryInfo");
                    _getUtil = GetProc<NvmlDeviceGetUtilizationRatesFn>("nvmlDeviceGetUtilizationRates");

                    if (init == null || getCount == null || getHandle == null)
                    {
                        CleanupLibrary();
                        return false;
                    }

                    if (init() != 0)
                    {
                        CleanupLibrary();
                        return false;
                    }
                    _initialized = true;

                    uint count = 0;
                    if (getCount(out count) != 0 || count == 0)
                    {
                        CleanupLibrary();
                        return false;
                    }

                    IntPtr handle;
                    if (getHandle(0, out handle) == 0 && handle != IntPtr.Zero)
                    {
                        _primaryDevice = handle;
                        if (getName != null)
                        {
                            var sb = new StringBuilder(128);
                            if (getName(_primaryDevice, sb, (uint)sb.Capacity) == 0)
                            {
                                _deviceName = sb.ToString().Trim();
                            }
                        }
                    }
                    if (_primaryDevice == IntPtr.Zero)
                    {
                        CleanupLibrary();
                        return false;
                    }
                    return true;
                }
                catch (Exception)
                {
                    CleanupLibrary();
                    return false;
                }
            }

            public bool TrySample(HardwareSensorSnapshot snap)
            {
                if (!EnsureInitialized()) return false;
                try
                {
                    bool any = false;
                    if (!string.IsNullOrEmpty(_deviceName)) snap.GpuName = _deviceName;

                    if (_getTemp != null)
                    {
                        uint temp;
                        if (_getTemp(_primaryDevice, 0 /* NVML_TEMPERATURE_GPU */, out temp) == 0 && temp < 160)
                        {
                            snap.GpuTempC = temp;
                            any = true;
                        }
                    }
                    if (_getPower != null)
                    {
                        uint powerMw;
                        if (_getPower(_primaryDevice, out powerMw) == 0 && powerMw < 2000000)
                        {
                            snap.GpuPowerWatts = Math.Round(powerMw / 1000.0, 1);
                            any = true;
                        }
                    }
                    if (_getClock != null)
                    {
                        uint gfxMhz;
                        if (_getClock(_primaryDevice, 0 /* NVML_CLOCK_GRAPHICS */, out gfxMhz) == 0 && gfxMhz < 10000)
                        {
                            snap.GpuCoreClockMhz = (int)gfxMhz;
                            any = true;
                        }
                        uint memMhz;
                        if (_getClock(_primaryDevice, 2 /* NVML_CLOCK_MEM */, out memMhz) == 0 && memMhz < 30000)
                        {
                            snap.GpuMemClockMhz = (int)memMhz;
                        }
                    }
                    if (_getMem != null)
                    {
                        NvmlMemory mem;
                        if (_getMem(_primaryDevice, out mem) == 0 && mem.Total > 0)
                        {
                            snap.GpuVramUsedBytes = mem.Used;
                            snap.GpuVramTotalBytes = mem.Total;
                            any = true;
                        }
                    }
                    if (_getFan != null)
                    {
                        uint fan;
                        if (_getFan(_primaryDevice, out fan) == 0 && fan <= 100)
                        {
                            snap.GpuFanPercent = (int)fan;
                            any = true;
                        }
                    }
                    if (_getUtil != null)
                    {
                        NvmlUtilization util;
                        if (_getUtil(_primaryDevice, out util) == 0 && util.Gpu <= 100)
                        {
                            snap.GpuUsagePercent = util.Gpu;
                            any = true;
                        }
                    }
                    return any;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            private T GetProc<T>(string name) where T : class
            {
                if (_module == IntPtr.Zero) return null;
                IntPtr ptr = GetProcAddress(_module, name);
                if (ptr == IntPtr.Zero) return null;
                return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
            }

            private void CleanupLibrary()
            {
                if (_initialized && _shutdown != null)
                {
                    try { _shutdown(); } catch (Exception) { }
                }
                _initialized = false;
                _primaryDevice = IntPtr.Zero;
                if (_module != IntPtr.Zero)
                {
                    try { FreeLibrary(_module); } catch (Exception) { }
                    _module = IntPtr.Zero;
                }
            }

            public void Dispose()
            {
                CleanupLibrary();
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr LoadLibraryW(string fileName);

            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
            private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool FreeLibrary(IntPtr hModule);
        }

        // ----------------------------------------------------------- Native Windows ACPI Thermal Zone Probe (Zero-Admin + Admin)
        private sealed class AcpiThermalProbe
        {
            private long _lastSampleTick;
            private double? _cachedTempC;
            private bool _cimUnavailable;
            private bool _wmiUnavailable;

            public double? SampleCpuTempC()
            {
                long now = Stopwatch.GetTimestamp();
                if (_lastSampleTick != 0 && (now - _lastSampleTick) / (double)Stopwatch.Frequency < 2.0)
                    return _cachedTempC;
                _lastSampleTick = now;

                double? result = null;
                if (!_cimUnavailable)
                {
                    result = QueryPerfThermalZones();
                }
                if (!result.HasValue && CachedIsAdmin && !_wmiUnavailable)
                {
                    result = QueryWmiAcpiThermalZones();
                }

                _cachedTempC = result;
                return result;
            }

            private double? QueryPerfThermalZones()
            {
                try
                {
                    double? preferred = null;
                    double? hottest = null;
                    using (var searcher = CreateBoundedSearcher(@"root\cimv2",
                        "SELECT Name, Temperature, HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            try
                            {
                                string name = Convert.ToString(obj["Name"] ?? "").ToLowerInvariant();
                                double? tempC = null;
                                object hpObj = obj["HighPrecisionTemperature"];
                                if (hpObj != null)
                                {
                                    double hp = Convert.ToDouble(hpObj);
                                    if (hp > 2732.0 && hp < 3950.0) tempC = Math.Round((hp / 10.0) - 273.15, 1);
                                }
                                if (!tempC.HasValue)
                                {
                                    object tObj = obj["Temperature"];
                                    if (tObj != null)
                                    {
                                        double tk = Convert.ToDouble(tObj);
                                        if (tk > 273.0 && tk < 395.0) tempC = Math.Round(tk - 273.15, 1);
                                    }
                                }
                                if (!tempC.HasValue || tempC.Value < 15.0 || tempC.Value > 118.0) continue;

                                bool isCpuZone = name.Contains("cpu") || name.Contains("thrm") || name.Contains("tz0") ||
                                                 name.Contains("pkg") || name.Contains("proc") || name.Contains("tzd");
                                if (isCpuZone && (!preferred.HasValue || tempC.Value > preferred.Value))
                                    preferred = tempC.Value;
                                if (!hottest.HasValue || tempC.Value > hottest.Value)
                                    hottest = tempC.Value;
                            }
                            finally
                            {
                                obj.Dispose();
                            }
                        }
                    }
                    return preferred.HasValue ? preferred : hottest;
                }
                catch (ManagementException)
                {
                    _cimUnavailable = true;
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            private double? QueryWmiAcpiThermalZones()
            {
                try
                {
                    double? hottest = null;
                    using (var searcher = CreateBoundedSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            try
                            {
                                object raw = obj["CurrentTemperature"];
                                if (raw == null) continue;
                                double tenthsK = Convert.ToDouble(raw);
                                double c = Math.Round((tenthsK / 10.0) - 273.15, 1);
                                if (c >= 15.0 && c <= 118.0 && (!hottest.HasValue || c > hottest.Value))
                                    hottest = c;
                            }
                            finally
                            {
                                obj.Dispose();
                            }
                        }
                    }
                    return hottest;
                }
                catch (ManagementException)
                {
                    _wmiUnavailable = true;
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        // ----------------------------------------------------------- Disk Temp Probe (Multi-Protocol NVMe/SATA + WMI)
        private sealed class DiskTempProbe
        {
            private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
            private const uint StorageDeviceProtocolSpecificProperty = 49;
            private const uint StorageDeviceTemperatureProperty = 54;
            private const uint PropertyStandardQuery = 0;
            private const uint GENERIC_READ = 0x80000000;
            private const uint GENERIC_WRITE = 0x40000000;

            private bool _storageWmiUnavailable;
            private bool _ataWmiUnavailable;

            public double? SamplePrimaryDiskTempC()
            {
                double? hottest = null;

                // 1. Direct IOCTL probe across PhysicalDrive0..7 (DeviceTemp + NVMe Health Log)
                for (int driveIdx = 0; driveIdx < 8; driveIdx++)
                {
                    double? t = QueryDriveTemp(@"\\.\PhysicalDrive" + driveIdx);
                    if (t.HasValue && (!hottest.HasValue || t.Value > hottest.Value))
                    {
                        hottest = t.Value;
                    }
                }
                if (hottest.HasValue) return hottest;

                if (!CachedIsAdmin) return null;

                // 2. Windows Storage Management WMI (MSFT_StorageReliabilityCounter — NVMe + SATA when elevated)
                if (!_storageWmiUnavailable)
                {
                    hottest = QueryStorageReliabilityWmi();
                    if (hottest.HasValue) return hottest;
                }

                // 3. Classic ATA SMART WMI fallback (MSStorageDriver_ATAPISmartData — SATA SSD/HDD when elevated)
                if (!_ataWmiUnavailable)
                {
                    return QueryAtaSmartWmi();
                }
                return null;
            }

            private static double? QueryDriveTemp(string devicePath)
            {
                // Prefer GENERIC_READ|GENERIC_WRITE when running elevated (required by most Win10/11 NVMe drivers),
                // then fall back to access=0 for zero-admin metadata queries.
                uint[] accessModes = CachedIsAdmin
                    ? new uint[] { GENERIC_READ | GENERIC_WRITE, GENERIC_READ, 0u }
                    : new uint[] { 0u };

                for (int a = 0; a < accessModes.Length; a++)
                {
                    try
                    {
                        using (SafeFileHandle handle = CreateFileW(devicePath, accessModes[a], 3 /* FILE_SHARE_READ | FILE_SHARE_WRITE */,
                            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero))
                        {
                            if (handle.IsInvalid)
                            {
                                int err = Marshal.GetLastWin32Error();
                                if (err == 2 /* ERROR_FILE_NOT_FOUND */ || err == 3 /* ERROR_PATH_NOT_FOUND */) break;
                                continue;
                            }

                            // 1A. StorageDeviceTemperatureProperty (54)
                            double? stdTemp = QueryStandardTemperatureProperty(handle);
                            if (stdTemp.HasValue) return stdTemp;

                            // 1B. NVMe SMART / Health Information Log (Log Page 0x02) via StorageDeviceProtocolSpecificProperty (49)
                            if (accessModes[a] != 0u)
                            {
                                double? nvmeTemp = QueryNvmeHealthLogTemp(handle);
                                if (nvmeTemp.HasValue) return nvmeTemp;
                            }
                        }
                    }
                    catch (Exception) { }
                }
                return null;
            }

            private static double? QueryStandardTemperatureProperty(SafeFileHandle handle)
            {
                byte[] inBuf = new byte[12];
                BitConverter.GetBytes(StorageDeviceTemperatureProperty).CopyTo(inBuf, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(inBuf, 4);

                byte[] outBuf = new byte[512];
                uint returned;
                if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, inBuf, (uint)inBuf.Length,
                    outBuf, (uint)outBuf.Length, out returned, IntPtr.Zero))
                {
                    return null;
                }

                // STORAGE_TEMPERATURE_DATA_DESCRIPTOR:
                // [12..13] InfoCount, [24..] STORAGE_TEMPERATURE_INFO[0]: [26..27] Temperature (signed short, Celsius)
                if (returned < 32) return null;
                ushort infoCount = BitConverter.ToUInt16(outBuf, 12);
                if (infoCount == 0) return null;
                short tempC = BitConverter.ToInt16(outBuf, 26);
                if (tempC >= 5 && tempC <= 125) return (double)tempC;
                return null;
            }

            private static double? QueryNvmeHealthLogTemp(SafeFileHandle handle)
            {
                // STORAGE_PROPERTY_QUERY (8 bytes) + STORAGE_PROTOCOL_SPECIFIC_DATA (40 bytes) + 512 bytes log page payload
                const int headerSize = 8;
                const int protoDataSize = 40;
                const int logPageSize = 512;
                byte[] buf = new byte[headerSize + protoDataSize + logPageSize];

                // STORAGE_PROPERTY_QUERY: PropertyId = 49, QueryType = 0
                BitConverter.GetBytes(StorageDeviceProtocolSpecificProperty).CopyTo(buf, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(buf, 4);

                // STORAGE_PROTOCOL_SPECIFIC_DATA at offset 8:
                // [0] ProtocolType = 3 (Nvme), [4] DataType = 2 (NVMeDataTypeLogPage),
                // [8] ProtocolDataRequestValue = 2 (Health Info Log), [12] SubValue = 0,
                // [16] ProtocolDataOffset = 40, [20] ProtocolDataLength = 512
                BitConverter.GetBytes(3u).CopyTo(buf, headerSize + 0);
                BitConverter.GetBytes(2u).CopyTo(buf, headerSize + 4);
                BitConverter.GetBytes(2u).CopyTo(buf, headerSize + 8);
                BitConverter.GetBytes(0u).CopyTo(buf, headerSize + 12);
                BitConverter.GetBytes((uint)protoDataSize).CopyTo(buf, headerSize + 16);
                BitConverter.GetBytes((uint)logPageSize).CopyTo(buf, headerSize + 20);

                uint returned;
                if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, buf, (uint)buf.Length,
                    buf, (uint)buf.Length, out returned, IntPtr.Zero))
                {
                    return null;
                }

                // Response: STORAGE_PROTOCOL_DATA_DESCRIPTOR (Version=0..3, Size=4..7, STORAGE_PROTOCOL_SPECIFIC_DATA at 8..47, payload at 8+offset)
                if (returned < 64) return null;
                int dataOff = (int)BitConverter.ToUInt32(buf, headerSize + 16);
                int dataLen = (int)BitConverter.ToUInt32(buf, headerSize + 20);
                int payloadStart = headerSize + dataOff;
                int validLen = Math.Min(buf.Length, (int)returned);
                if (dataLen < 4 || payloadStart < headerSize || payloadStart + 3 > validLen) return null;

                // NVMe Health Info Log bytes [1..2] = Composite Temperature in Kelvin (uint16 LE)
                ushort kelvin = BitConverter.ToUInt16(buf, payloadStart + 1);
                if (kelvin >= 278 && kelvin <= 398)
                    return Math.Round(kelvin - 273.15, 0);
                return null;
            }

            private double? QueryStorageReliabilityWmi()
            {
                try
                {
                    double? hottest = null;
                    using (var searcher = CreateBoundedSearcher(@"root\Microsoft\Windows\Storage",
                        "SELECT Temperature FROM MSFT_StorageReliabilityCounter"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            try
                            {
                                object raw = obj["Temperature"];
                                if (raw == null) continue;
                                double t = Convert.ToDouble(raw);
                                if (t >= 5.0 && t <= 125.0 && (!hottest.HasValue || t > hottest.Value))
                                    hottest = Math.Round(t, 0);
                            }
                            finally
                            {
                                obj.Dispose();
                            }
                        }
                    }
                    return hottest;
                }
                catch (ManagementException)
                {
                    _storageWmiUnavailable = true;
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            private double? QueryAtaSmartWmi()
            {
                try
                {
                    double? hottest = null;
                    using (var searcher = CreateBoundedSearcher(@"root\wmi",
                        "SELECT VendorSpecific FROM MSStorageDriver_ATAPISmartData"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            try
                            {
                                byte[] vs = obj["VendorSpecific"] as byte[];
                                if (vs == null || vs.Length < 14) continue;
                                // SMART attributes start at byte offset 2, 12 bytes per entry (max 30 entries)
                                for (int off = 2; off + 11 < vs.Length; off += 12)
                                {
                                    byte attrId = vs[off];
                                    if (attrId == 0) continue;
                                    if (attrId == 194 || attrId == 190) // 0xC2 Temperature_Celsius / 0xBE Airflow
                                    {
                                        int rawC = vs[off + 5]; // low byte of raw value is current temperature in Celsius
                                        if (rawC >= 5 && rawC <= 115 && (!hottest.HasValue || rawC > hottest.Value))
                                            hottest = rawC;
                                    }
                                }
                            }
                            finally
                            {
                                obj.Dispose();
                            }
                        }
                    }
                    return hottest;
                }
                catch (ManagementException)
                {
                    _ataWmiUnavailable = true;
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share,
                IntPtr security, uint creationDisposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode,
                byte[] inBuffer, uint inBufferSize, byte[] outBuffer, uint outBufferSize,
                out uint bytesReturned, IntPtr overlapped);
        }

        // ----------------------------------------------------------- Optional Zero-Config LibreHardwareMonitor / OpenHardwareMonitor WMI Bridge
        private sealed class LibreHmWmiProbe
        {
            private static readonly string[] Namespaces = new string[]
            {
                @"root\LibreHardwareMonitor",
                @"root\OpenHardwareMonitor"
            };

            private string _activeNamespace;
            private long _lastProbeTick;
            private double? _cachedCpuTempC;
            private double? _cachedDiskTempC;
            private double? _cachedGpuTempC;
            private double? _cachedCpuPowerWatts;
            private int? _cachedFanRpm;

            public bool TryEnrich(HardwareSensorSnapshot snap)
            {
                long now = Stopwatch.GetTimestamp();
                double minInterval = string.IsNullOrEmpty(_activeNamespace) ? 15.0 : 1.5;
                if (_lastProbeTick != 0 && (now - _lastProbeTick) / (double)Stopwatch.Frequency < minInterval)
                {
                    if (!string.IsNullOrEmpty(_activeNamespace))
                    {
                        ApplyCached(snap);
                        return true;
                    }
                    return false;
                }
                _lastProbeTick = now;

                if (!string.IsNullOrEmpty(_activeNamespace))
                {
                    if (QueryNamespace(_activeNamespace, snap)) return true;
                    _activeNamespace = null;
                    ClearCache();
                }

                for (int i = 0; i < Namespaces.Length; i++)
                {
                    if (QueryNamespace(Namespaces[i], snap))
                    {
                        _activeNamespace = Namespaces[i];
                        return true;
                    }
                }
                ClearCache();
                return false;
            }

            private void ClearCache()
            {
                _cachedCpuTempC = null;
                _cachedDiskTempC = null;
                _cachedGpuTempC = null;
                _cachedCpuPowerWatts = null;
                _cachedFanRpm = null;
            }

            private void ApplyCached(HardwareSensorSnapshot snap)
            {
                if (!snap.CpuTempC.HasValue && _cachedCpuTempC.HasValue) snap.CpuTempC = _cachedCpuTempC;
                if (!snap.DiskTempC.HasValue && _cachedDiskTempC.HasValue) snap.DiskTempC = _cachedDiskTempC;
                if (!snap.GpuTempC.HasValue && _cachedGpuTempC.HasValue) snap.GpuTempC = _cachedGpuTempC;
                if (!snap.CpuPowerWatts.HasValue && _cachedCpuPowerWatts.HasValue) snap.CpuPowerWatts = _cachedCpuPowerWatts;
                if (!snap.SystemFanRpm.HasValue && _cachedFanRpm.HasValue) snap.SystemFanRpm = _cachedFanRpm;
            }

            private bool QueryNamespace(string ns, HardwareSensorSnapshot snap)
            {
                try
                {
                    bool matched = false;
                    double? cpuTemp = null;
                    double? diskTemp = null;
                    double? gpuTemp = null;
                    double? cpuPower = null;
                    int? fanRpm = null;
                    using (var searcher = CreateBoundedSearcher(ns,
                        "SELECT Name, SensorType, Identifier, Value FROM Sensor WHERE SensorType='Temperature' OR SensorType='Power' OR SensorType='Fan'"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            try
                            {
                                string sType = Convert.ToString(obj["SensorType"] ?? "");
                                string name = Convert.ToString(obj["Name"] ?? "").ToLowerInvariant();
                                string ident = Convert.ToString(obj["Identifier"] ?? "").ToLowerInvariant();
                                object valObj = obj["Value"];
                                if (valObj == null) continue;
                                double val = Convert.ToDouble(valObj);
                                if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                                if (sType == "Temperature" && val >= 5.0 && val <= 135.0)
                                {
                                    if (!cpuTemp.HasValue && (ident.Contains("cpu") || name.Contains("cpu")) &&
                                        (name.Contains("package") || name.Contains("tctl") || name.Contains("tdie") ||
                                         name.Contains("core max") || name.Contains("core average") || name == "cpu total"))
                                    {
                                        cpuTemp = Math.Round(val, 1);
                                        matched = true;
                                    }
                                    else if (ident.Contains("/nvme/") || ident.Contains("/hdd/") || ident.Contains("/ssd/") || ident.Contains("/storage/"))
                                    {
                                        if (!diskTemp.HasValue || val > diskTemp.Value)
                                        {
                                            diskTemp = Math.Round(val, 0);
                                            matched = true;
                                        }
                                    }
                                    else if (!gpuTemp.HasValue && ident.Contains("gpu") && (name.Contains("gpu core") || name.Contains("gpu temperature")))
                                    {
                                        gpuTemp = Math.Round(val, 1);
                                        matched = true;
                                    }
                                }
                                else if (sType == "Power" && val >= 0.0 && val < 1500.0)
                                {
                                    if (!cpuPower.HasValue && ident.Contains("cpu") && (name.Contains("package") || name.Contains("ppt")))
                                    {
                                        cpuPower = Math.Round(val, 1);
                                        matched = true;
                                    }
                                }
                                else if (sType == "Fan" && val > 0.0 && val < 15000.0)
                                {
                                    if (!fanRpm.HasValue)
                                    {
                                        fanRpm = (int)Math.Round(val);
                                        matched = true;
                                    }
                                }
                            }
                            finally
                            {
                                obj.Dispose();
                            }
                        }
                    }
                    if (matched)
                    {
                        _cachedCpuTempC = cpuTemp;
                        _cachedDiskTempC = diskTemp;
                        _cachedGpuTempC = gpuTemp;
                        _cachedCpuPowerWatts = cpuPower;
                        _cachedFanRpm = fanRpm;
                        ApplyCached(snap);
                    }
                    return matched;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        // ----------------------------------------------------------- Optional Zero-Driver HWiNFO Shared Memory Bridge
        private sealed class HwInfoShmProbe
        {
            private const uint HwInfoSignature = 0x53695748u; // 'HWiS'
            private const uint ReadingTemp = 1;
            private const uint ReadingFan = 3;
            private const uint ReadingPower = 5;
            private long _lastMissingTick;

            public bool TryEnrich(HardwareSensorSnapshot snap)
            {
                long now = Stopwatch.GetTimestamp();
                if (_lastMissingTick != 0 && (now - _lastMissingTick) / (double)Stopwatch.Frequency < 15.0)
                    return false;

                try
                {
                    using (MemoryMappedFile mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read))
                    using (MemoryMappedViewAccessor view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                    {
                        _lastMissingTick = 0;
                        long cap = view.Capacity;
                        if (cap < 44) return false;

                        uint sig = view.ReadUInt32(0);
                        if (sig != HwInfoSignature) return false;

                        uint readingOffset = view.ReadUInt32(32);
                        uint readingSize = view.ReadUInt32(36);
                        uint readingCount = view.ReadUInt32(40);
                        if (readingSize < 296 || readingCount == 0 || readingCount > 4096) return false;
                        long endPos = (long)readingOffset + (long)readingSize * readingCount;
                        if (endPos > cap) return false;

                        byte[] labelBuf = new byte[128];
                        byte[] unitBuf = new byte[16];
                        bool matchedAny = false;

                        for (uint i = 0; i < readingCount; i++)
                        {
                            long baseOff = (long)readingOffset + (long)i * readingSize;
                            uint rType = view.ReadUInt32(baseOff);
                            if (rType != ReadingTemp && rType != ReadingFan && rType != ReadingPower) continue;

                            // HWiNFO_SENSORS_READING_ELEMENT:
                            // 0: tReading (4), 4: dwSensorIndex (4), 8: dwReadingID (4),
                            // 12: szLabelOrig[128], 140: szLabelUser[128], 268: szUnit[16], 284: Value (double)
                            view.ReadArray(baseOff + 12, labelBuf, 0, 128);
                            string label = ReadCString(labelBuf).ToLowerInvariant();
                            double val = view.ReadDouble(baseOff + 284);
                            if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                            if (rType == ReadingTemp)
                            {
                                view.ReadArray(baseOff + 268, unitBuf, 0, 16);
                                string unit = ReadCString(unitBuf);
                                if (unit.IndexOf('F') >= 0 || unit.IndexOf('f') >= 0)
                                    val = (val - 32.0) * 5.0 / 9.0;
                            }

                            if (rType == ReadingTemp && val > 5.0 && val < 135.0)
                            {
                                if (!snap.CpuTempC.HasValue &&
                                    (label.Contains("cpu package") || label.Contains("cpu (tctl") || label.Contains("tctl/tdie") ||
                                     label.Contains("core max") || label == "cpu"))
                                {
                                    snap.CpuTempC = Math.Round(val, 1);
                                    matchedAny = true;
                                }
                                else if (!snap.GpuTempC.HasValue && label.Contains("gpu temperature"))
                                {
                                    snap.GpuTempC = Math.Round(val, 1);
                                    matchedAny = true;
                                }
                                else if (label.Contains("drive temperature") || label.Contains("composite temperature") ||
                                         label.Contains("drive airflow") || label.Contains("nvme") || label.Contains("ssd"))
                                {
                                    if (!snap.DiskTempC.HasValue || val > snap.DiskTempC.Value)
                                    {
                                        snap.DiskTempC = Math.Round(val, 0);
                                        matchedAny = true;
                                    }
                                }
                            }
                            else if (rType == ReadingPower && val >= 0.0 && val < 1500.0)
                            {
                                if (!snap.CpuPowerWatts.HasValue &&
                                    (label.Contains("cpu package power") || label.Contains("cpu ppt") || label == "cpu power"))
                                {
                                    snap.CpuPowerWatts = Math.Round(val, 1);
                                    matchedAny = true;
                                }
                                else if (!snap.GpuPowerWatts.HasValue && label.Contains("gpu power"))
                                {
                                    snap.GpuPowerWatts = Math.Round(val, 1);
                                    matchedAny = true;
                                }
                            }
                            else if (rType == ReadingFan && val > 0.0 && val < 15000.0)
                            {
                                if (!snap.SystemFanRpm.HasValue &&
                                    (label.Contains("cpu") || label.Contains("fan") || label.Contains("system")))
                                {
                                    snap.SystemFanRpm = (int)Math.Round(val);
                                    matchedAny = true;
                                }
                            }
                        }

                        return matchedAny;
                    }
                }
                catch (FileNotFoundException) { _lastMissingTick = now; return false; }
                catch (UnauthorizedAccessException) { _lastMissingTick = now; return false; }
                catch (Exception) { _lastMissingTick = now; return false; }
            }

            private static string ReadCString(byte[] buf)
            {
                int len = 0;
                while (len < buf.Length && buf[len] != 0) len++;
                return len == 0 ? "" : Encoding.ASCII.GetString(buf, 0, len).Trim();
            }
        }
    }
}
