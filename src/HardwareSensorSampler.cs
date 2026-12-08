using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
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
        public bool HwInfoActive;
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
    ///  - AMD GPU best-effort telemetry via atiadlxx.dll
    ///  - NVMe/SATA disk temperature via IOCTL_STORAGE_QUERY_PROPERTY (no-admin best effort)
    ///  - Optional zero-driver HWiNFO Shared Memory bridge (Global\HWiNFO_SENS_SM2) for CPU temp/watts & board fans
    /// </summary>
    internal sealed class HardwareSensorSampler : IDisposable
    {
        private readonly object _lock = new object();
        private readonly NvmlProbe _nvml = new NvmlProbe();
        private readonly CpuFrequencyProbe _cpuFreq = new CpuFrequencyProbe();
        private readonly DiskTempProbe _diskTemp = new DiskTempProbe();
        private readonly HwInfoShmProbe _hwInfo = new HwInfoShmProbe();
        private bool _disposed;
        private long _lastDiskTempTick;
        private double? _cachedDiskTemp;

        public HardwareSensorSnapshot Capture(double? fallbackGpuPercent)
        {
            lock (_lock)
            {
                if (_disposed) return new HardwareSensorSnapshot { CapturedAt = DateTime.Now, SourceSummary = "已停止" };

                var snap = new HardwareSensorSnapshot
                {
                    CapturedAt = DateTime.Now,
                    GpuUsagePercent = fallbackGpuPercent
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

                // 3. Disk temperature (refreshed every 10s, zero-admin best effort)
                long nowTick = Stopwatch.GetTimestamp();
                if (_lastDiskTempTick == 0 || (nowTick - _lastDiskTempTick) / (double)Stopwatch.Frequency >= 10.0)
                {
                    _cachedDiskTemp = _diskTemp.SamplePrimaryDiskTempC();
                    _lastDiskTempTick = nowTick;
                }
                snap.DiskTempC = _cachedDiskTemp;

                // 4. Optional zero-driver HWiNFO Shared Memory enrichment (CPU temp, CPU watts, board fans, AMD GPU)
                if (_hwInfo.TryEnrich(snap))
                {
                    snap.HwInfoActive = true;
                }

                // Compose concise honest source summary
                var sources = new List<string>();
                if (snap.CpuFreqGhz.HasValue) sources.Add("CPU 频率");
                if (snap.NvmlActive) sources.Add("NVML");
                if (snap.DiskTempC.HasValue) sources.Add("SMART");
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

        // ----------------------------------------------------------- CPU Frequency Probe
        private sealed class CpuFrequencyProbe : IDisposable
        {
            private IntPtr _pdhQuery;
            private IntPtr _pdhCounter;
            private bool _pdhInitAttempted;
            private bool _pdhReady;
            private bool _primed;

            public void Sample(out double? currentGhz, out double? maxGhz)
            {
                currentGhz = null;
                maxGhz = null;

                double baseMaxMhz = 0.0;
                double fallbackCurMhz = 0.0;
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

                if (baseMaxMhz <= 0.0) return;
                maxGhz = Math.Round(baseMaxMhz / 1000.0, 2);

                double? perfPct = SamplePdhProcessorPerformance();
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
                        val.CStatus == 0 && !double.IsNaN(val.doubleValue) && !double.IsInfinity(val.doubleValue))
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
                    return _primaryDevice != IntPtr.Zero;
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

        // ----------------------------------------------------------- Disk Temp Probe (Zero-Admin Best Effort)
        private sealed class DiskTempProbe
        {
            private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
            private const uint StorageDeviceTemperatureProperty = 54;
            private const uint PropertyStandardQuery = 0;

            public double? SamplePrimaryDiskTempC()
            {
                double? hottest = null;
                for (int driveIdx = 0; driveIdx < 4; driveIdx++)
                {
                    double? t = QueryDriveTemp(@"\\.\PhysicalDrive" + driveIdx);
                    if (t.HasValue && (!hottest.HasValue || t.Value > hottest.Value))
                    {
                        hottest = t.Value;
                    }
                }
                return hottest;
            }

            private static double? QueryDriveTemp(string devicePath)
            {
                try
                {
                    using (SafeFileHandle handle = CreateFileW(devicePath, 0, 3 /* FILE_SHARE_READ | FILE_SHARE_WRITE */,
                        IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero))
                    {
                        if (handle.IsInvalid) return null;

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
                        // [0..3] Version, [4..7] Size, [8..9] CriticalTemp, [10..11] WarningTemp,
                        // [12..13] InfoCount, [14..15] Reserved0, [16..23] Reserved1,
                        // [24..] STORAGE_TEMPERATURE_INFO[0]: [24..25] Index, [26..27] Temperature (signed short, Celsius)
                        if (returned < 32) return null;
                        ushort infoCount = BitConverter.ToUInt16(outBuf, 12);
                        if (infoCount == 0) return null;
                        short tempC = BitConverter.ToInt16(outBuf, 26);
                        if (tempC >= 5 && tempC <= 125) return (double)tempC;
                    }
                }
                catch (Exception) { }
                return null;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share,
                IntPtr security, uint creationDisposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode,
                byte[] inBuffer, uint inBufferSize, byte[] outBuffer, uint outBufferSize,
                out uint bytesReturned, IntPtr overlapped);
        }

        // ----------------------------------------------------------- Optional Zero-Driver HWiNFO Shared Memory Bridge
        private sealed class HwInfoShmProbe
        {
            private const uint HwInfoSignature = 0x53695748u; // 'HWiS'
            private const uint ReadingTemp = 1;
            private const uint ReadingFan = 3;
            private const uint ReadingPower = 5;

            public bool TryEnrich(HardwareSensorSnapshot snap)
            {
                try
                {
                    using (MemoryMappedFile mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read))
                    using (MemoryMappedViewAccessor view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                    {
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
                catch (FileNotFoundException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (Exception) { return false; }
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
