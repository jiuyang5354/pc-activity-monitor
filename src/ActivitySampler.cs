using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PcActivityMonitor
{
    internal sealed class ProcessSample
    {
        public int Id;
        public string Name;
        public long? WorkingSet;
        public long Started;
        public ulong CpuTicks;
        public double? Cpu;
        public bool HasIo;
        public ulong ReadBytes, WriteBytes;
        public double? ReadRate, WriteRate;
        public List<Connection> Connections = new List<Connection>();
        public string Key { get { return Id + ":" + Started; } }
    }

    internal sealed class Connection
    {
        public int ProcessId;
        public string Protocol, Local, Remote, State;
    }

    internal sealed class ActivitySnapshot
    {
        public DateTime CapturedAt;
        public List<ProcessSample> Processes;
        public int SocketCount;
        public int TcpCount;
        public int UdpCount;
        public int NetworkTables;
        public double? Cpu;
        public double? Memory;
        public ulong? MemoryUsedBytes;
        public ulong? MemoryTotalBytes;
        public ulong? DiskRead, DiskWrite;
        public double? GpuPercent { get; set; }
        public int? BatteryPercent { get; set; }
        public bool BatteryCharging { get; set; }
        public bool HasBattery { get; set; }
    }

    internal sealed class ActivitySampler
    {
        private const int ImagePathCacheCapacity = 256;
        private const long StaleSeconds = 15;
        private const long DiskIntervalSeconds = 4;
        private const long GpuIntervalSeconds = 2;
        private const long GpuRetryBackoffSeconds = 60;
        private const uint PdhFmtDouble = 0x00000200u;
        private const uint PdhMoreData = 0x800007D2u;
        private const uint PdhNoData = 0x800007D5u;

        // Shared background WMI disk cache (non-blocking, never stalls Capture)
        private static readonly object diskLock = new object();
        private static ulong? cachedDiskRead, cachedDiskWrite;
        private static long diskUpdatedTick;
        private static long diskNextTriggerTick;
        private static int diskInFlight;

        // Shared background native PDH GPU Engine cache (non-blocking, user-mode only)
        private static readonly object gpuDataLock = new object();
        private static readonly object gpuQueryLock = new object();
        private static double? cachedGpuPercent;
        private static long gpuUpdatedTick;
        private static long gpuNextTriggerTick;
        private static int gpuInFlight;
        private static IntPtr gpuQueryHandle = IntPtr.Zero;
        private static IntPtr gpuCounterHandle = IntPtr.Zero;
        private static bool gpuShutdown;

        // Thread-safe bounded LRU cache for ImagePath(pid, started)
        private static readonly object imagePathLock = new object();
        private static readonly Dictionary<string, LinkedListNode<ImagePathEntry>> imagePathMap =
            new Dictionary<string, LinkedListNode<ImagePathEntry>>(StringComparer.Ordinal);
        private static readonly LinkedList<ImagePathEntry> imagePathOrder = new LinkedList<ImagePathEntry>();

        static ActivitySampler()
        {
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        private readonly object captureLock = new object();
        private Dictionary<int, ProcessSample> previous = new Dictionary<int, ProcessSample>();
        private long previousTime;
        private ulong previousIdle, previousTotal;

        public ActivitySnapshot Capture()
        {
            lock (captureLock)
            {
                long now = Stopwatch.GetTimestamp();
                double seconds = (now - previousTime) / (double)Stopwatch.Frequency;
                var processes = new List<ProcessSample>();
                foreach (Process process in Process.GetProcesses())
                {
                    using (process)
                    {
                        var sample = new ProcessSample { Id = process.Id, Name = process.ProcessName };
                        try { sample.WorkingSet = process.WorkingSet64; }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }

                        using (SafeProcessHandle handle = OpenProcess(0x1000, false, sample.Id))
                        {
                            if (!handle.IsInvalid)
                            {
                                long start, exit;
                                ulong kernel, user;
                                if (GetProcessTimes(handle, out start, out exit, out kernel, out user))
                                {
                                    sample.Started = start;
                                    sample.CpuTicks = kernel + user;
                                }
                                IoCounters io;
                                sample.HasIo = GetProcessIoCounters(handle, out io);
                                sample.ReadBytes = io.ReadBytes;
                                sample.WriteBytes = io.WriteBytes;
                            }
                        }

                        ProcessSample last;
                        if (sample.Started != 0 && seconds > 0 && previous.TryGetValue(sample.Id, out last) &&
                            last.Started == sample.Started)
                        {
                            sample.Cpu = Math.Min(100, Rate(sample.CpuTicks, last.CpuTicks, seconds) /
                                (TimeSpan.TicksPerSecond * (double)Environment.ProcessorCount) * 100);
                            if (sample.HasIo && last.HasIo)
                            {
                                sample.ReadRate = Rate(sample.ReadBytes, last.ReadBytes, seconds);
                                sample.WriteRate = Rate(sample.WriteBytes, last.WriteBytes, seconds);
                            }
                        }
                        processes.Add(sample);
                    }
                }

                int tables;
                var connections = ReadConnections(out tables);
                var byProcess = new Dictionary<int, List<Connection>>();
                for (int i = 0; i < connections.Count; i++)
                {
                    Connection c = connections[i];
                    List<Connection> list;
                    if (!byProcess.TryGetValue(c.ProcessId, out list))
                    {
                        list = new List<Connection>(4);
                        byProcess[c.ProcessId] = list;
                    }
                    list.Add(c);
                }
                for (int i = 0; i < processes.Count; i++)
                {
                    ProcessSample process = processes[i];
                    List<Connection> list;
                    if (byProcess.TryGetValue(process.Id, out list))
                        process.Connections = list;
                }

                int tcpCount = 0;
                int udpCount = 0;
                foreach (Connection connection in connections)
                {
                    if (connection.Protocol != null && connection.Protocol.StartsWith("TCP", StringComparison.Ordinal))
                        tcpCount++;
                    else
                        udpCount++;
                }

                // Duplicate-safe replacement for ToDictionary(p => p.Id)
                var nextPrevious = new Dictionary<int, ProcessSample>(processes.Count);
                for (int i = 0; i < processes.Count; i++)
                {
                    ProcessSample item = processes[i];
                    nextPrevious[item.Id] = item;
                }
                previous = nextPrevious;
                previousTime = now;

                // Trigger non-blocking background refreshes for WMI Disk and PDH GPU Engine
                TriggerDiskRefreshIfDue(now);
                TriggerGpuRefreshIfDue(now);

                ulong? snapDiskRead;
                ulong? snapDiskWrite;
                ReadCachedDisk(now, out snapDiskRead, out snapDiskWrite);
                double? snapGpu = ReadCachedGpu(now);

                bool hasBattery;
                bool batteryCharging;
                int? batteryPercent;
                ReadBatteryStatus(out hasBattery, out batteryPercent, out batteryCharging);

                var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                bool hasMemory = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0;
                ulong? memoryUsed = hasMemory && memory.TotalPhysical >= memory.AvailablePhysical
                    ? (ulong?)(memory.TotalPhysical - memory.AvailablePhysical) : null;
                ulong? memoryTotal = hasMemory ? (ulong?)memory.TotalPhysical : null;

                return new ActivitySnapshot
                {
                    CapturedAt = DateTime.Now,
                    Processes = processes,
                    SocketCount = connections.Count,
                    TcpCount = tcpCount,
                    UdpCount = udpCount,
                    NetworkTables = tables,
                    Cpu = ReadCpu(),
                    Memory = hasMemory
                        ? 100.0 * (memory.TotalPhysical - memory.AvailablePhysical) / memory.TotalPhysical : (double?)null,
                    MemoryUsedBytes = memoryUsed,
                    MemoryTotalBytes = memoryTotal,
                    DiskRead = snapDiskRead,
                    DiskWrite = snapDiskWrite,
                    GpuPercent = snapGpu,
                    BatteryPercent = batteryPercent,
                    BatteryCharging = batteryCharging,
                    HasBattery = hasBattery
                };
            }
        }

        public static string ImagePath(int pid, long expectedStart)
        {
            string cacheKey = expectedStart != 0 ? (pid + ":" + expectedStart) : null;
            if (cacheKey != null)
            {
                lock (imagePathLock)
                {
                    LinkedListNode<ImagePathEntry> node;
                    if (imagePathMap.TryGetValue(cacheKey, out node) && !string.IsNullOrEmpty(node.Value.Path))
                    {
                        if (node != imagePathOrder.First)
                        {
                            imagePathOrder.Remove(node);
                            imagePathOrder.AddFirst(node);
                        }
                        return node.Value.Path;
                    }
                }
            }

            string resolved = QueryImagePathUncached(pid, expectedStart);

            if (cacheKey != null)
            {
                lock (imagePathLock)
                {
                    LinkedListNode<ImagePathEntry> existing;
                    bool hasExisting = imagePathMap.TryGetValue(cacheKey, out existing);
                    if (string.IsNullOrEmpty(resolved))
                    {
                        // Never overwrite a valid cached path with null/empty; return valid cached value if present
                        if (hasExisting && !string.IsNullOrEmpty(existing.Value.Path))
                        {
                            if (existing != imagePathOrder.First)
                            {
                                imagePathOrder.Remove(existing);
                                imagePathOrder.AddFirst(existing);
                            }
                            return existing.Value.Path;
                        }
                        return resolved;
                    }

                    if (hasExisting)
                    {
                        existing.Value.Path = resolved;
                        if (existing != imagePathOrder.First)
                        {
                            imagePathOrder.Remove(existing);
                            imagePathOrder.AddFirst(existing);
                        }
                    }
                    else
                    {
                        var node = new LinkedListNode<ImagePathEntry>(new ImagePathEntry
                        {
                            Key = cacheKey,
                            Path = resolved
                        });
                        imagePathOrder.AddFirst(node);
                        imagePathMap[cacheKey] = node;
                        while (imagePathMap.Count > ImagePathCacheCapacity && imagePathOrder.Last != null)
                        {
                            LinkedListNode<ImagePathEntry> oldest = imagePathOrder.Last;
                            imagePathOrder.RemoveLast();
                            imagePathMap.Remove(oldest.Value.Key);
                        }
                    }
                }
            }

            return resolved;
        }

        private static string QueryImagePathUncached(int pid, long expectedStart)
        {
            using (SafeProcessHandle handle = OpenProcess(0x1000, false, pid))
            {
                if (handle.IsInvalid) return null;
                long start, exit;
                ulong kernel, user;
                if (expectedStart != 0 && (!GetProcessTimes(handle, out start, out exit, out kernel, out user) ||
                    start != expectedStart)) return null;
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
            }
        }

        private double? ReadCpu()
        {
            ulong idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return null;
            ulong total = kernel + user;
            double? usage = previousTotal > 0 && total > previousTotal && idle >= previousIdle
                ? Math.Max(0, Math.Min(100, 100 - (idle - previousIdle) * 100.0 / (total - previousTotal)))
                : (double?)null;
            previousTotal = total;
            previousIdle = idle;
            return usage;
        }

        private static void ReadBatteryStatus(out bool hasBattery, out int? batteryPercent, out bool batteryCharging)
        {
            hasBattery = false;
            batteryPercent = null;
            batteryCharging = false;

            SystemPowerStatus status;
            if (!GetSystemPowerStatus(out status)) return;

            bool noBatteryFlag = (status.BatteryFlag & 128) != 0;
            bool unknownAll = status.BatteryFlag == 255 && status.BatteryLifePercent == 255;
            if (noBatteryFlag || unknownAll) return;

            hasBattery = true;
            if (status.BatteryLifePercent <= 100)
                batteryPercent = status.BatteryLifePercent;
            batteryCharging = (status.BatteryFlag & 8) != 0;
        }

        private static void TriggerDiskRefreshIfDue(long now)
        {
            if (now < Interlocked.Read(ref diskNextTriggerTick)) return;
            if (Interlocked.CompareExchange(ref diskInFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    SampleDiskBackground();
                }
                catch (Exception) { }
                finally
                {
                    long nextTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * DiskIntervalSeconds;
                    Interlocked.Exchange(ref diskNextTriggerTick, nextTick);
                    Interlocked.Exchange(ref diskInFlight, 0);
                }
            });
        }

        private static void ReadCachedDisk(long now, out ulong? readBytes, out ulong? writeBytes)
        {
            long maxAge = Stopwatch.Frequency * StaleSeconds;
            lock (diskLock)
            {
                if (diskUpdatedTick > 0 && (now - diskUpdatedTick) <= maxAge)
                {
                    readBytes = cachedDiskRead;
                    writeBytes = cachedDiskWrite;
                }
                else
                {
                    readBytes = null;
                    writeBytes = null;
                }
            }
        }

        private static void SampleDiskBackground()
        {
            ulong? readVal = null;
            ulong? writeVal = null;
            try
            {
                var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true, Rewindable = false };
                var query = new ObjectQuery("SELECT DiskReadBytesPersec, DiskWriteBytesPersec " +
                    "FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'");
                using (var search = new ManagementObjectSearcher(new ManagementScope(), query, options))
                using (var rows = search.Get())
                {
                    foreach (ManagementBaseObject row in rows)
                    {
                        using (row)
                        {
                            if (row["DiskReadBytesPersec"] != null && row["DiskWriteBytesPersec"] != null)
                            {
                                readVal = Convert.ToUInt64(row["DiskReadBytesPersec"]);
                                writeVal = Convert.ToUInt64(row["DiskWriteBytesPersec"]);
                            }
                        }
                        break;
                    }
                }
            }
            catch (ManagementException) { }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            catch (Exception) { }

            lock (diskLock)
            {
                cachedDiskRead = readVal;
                cachedDiskWrite = writeVal;
                diskUpdatedTick = readVal.HasValue && writeVal.HasValue ? Stopwatch.GetTimestamp() : 0;
            }
        }

        private static void TriggerGpuRefreshIfDue(long now)
        {
            if (now < Interlocked.Read(ref gpuNextTriggerTick)) return;
            if (Interlocked.CompareExchange(ref gpuInFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                long intervalSeconds = GpuIntervalSeconds;
                try
                {
                    if (!SampleGpuBackground())
                        intervalSeconds = GpuRetryBackoffSeconds;
                }
                catch (Exception)
                {
                    intervalSeconds = GpuRetryBackoffSeconds;
                }
                finally
                {
                    long nextTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * intervalSeconds;
                    Interlocked.Exchange(ref gpuNextTriggerTick, nextTick);
                    Interlocked.Exchange(ref gpuInFlight, 0);
                }
            });
        }

        private static double? ReadCachedGpu(long now)
        {
            long maxAge = Stopwatch.Frequency * StaleSeconds;
            lock (gpuDataLock)
            {
                if (gpuUpdatedTick > 0 && (now - gpuUpdatedTick) <= maxAge)
                    return cachedGpuPercent;
                return null;
            }
        }

        private static bool SampleGpuBackground()
        {
            try
            {
                double? reading = null;
                bool available = false;
                bool needsWarmup = false;

                lock (gpuQueryLock)
                {
                    if (gpuShutdown) return false;
                    if (gpuQueryHandle == IntPtr.Zero)
                    {
                        IntPtr query;
                        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0)
                        {
                            ClearCachedGpu();
                            return false;
                        }
                        IntPtr counter;
                        uint addStatus = PdhAddEnglishCounterW(query, "\\GPU Engine(*)\\Utilization Percentage",
                            IntPtr.Zero, out counter);
                        if (addStatus != 0)
                        {
                            PdhCloseQuery(query);
                            ClearCachedGpu();
                            return false;
                        }
                        if (PdhCollectQueryData(query) != 0)
                        {
                            PdhCloseQuery(query);
                            ClearCachedGpu();
                            return false;
                        }
                        gpuQueryHandle = query;
                        gpuCounterHandle = counter;
                        needsWarmup = true;
                    }
                }

                if (needsWarmup)
                {
                    // Short warm-up delta outside lock so ProcessExit is never blocked
                    Thread.Sleep(150);
                }

                lock (gpuQueryLock)
                {
                    if (gpuShutdown || gpuQueryHandle == IntPtr.Zero) return false;

                    uint collectStatus = PdhCollectQueryData(gpuQueryHandle);
                    if (collectStatus != 0)
                    {
                        CloseGpuQueryLocked();
                        ClearCachedGpu();
                        return false;
                    }

                    uint bufferSize = 0;
                    uint itemCount = 0;
                    uint status = PdhGetFormattedCounterArrayW(gpuCounterHandle, PdhFmtDouble,
                        ref bufferSize, ref itemCount, IntPtr.Zero);

                    if (status == PdhNoData || (status == 0 && itemCount == 0))
                    {
                        available = true;
                        reading = 0.0;
                    }
                    else if (status == PdhMoreData && bufferSize > 0 && bufferSize <= 32 * 1024 * 1024)
                    {
                        for (int attempt = 0; attempt < 3 && status == PdhMoreData && bufferSize > 0 && bufferSize <= 32 * 1024 * 1024; attempt++)
                        {
                            uint allocSize = bufferSize + (attempt > 0 ? 4096u : 0u);
                            IntPtr buffer = Marshal.AllocHGlobal((int)allocSize);
                            try
                            {
                                uint cap = allocSize;
                                itemCount = 0;
                                status = PdhGetFormattedCounterArrayW(gpuCounterHandle, PdhFmtDouble,
                                    ref cap, ref itemCount, buffer);
                                if (status == 0)
                                {
                                    available = true;
                                    reading = AggregateGpuEngines(buffer, itemCount);
                                    break;
                                }
                                else if (status == PdhNoData)
                                {
                                    available = true;
                                    reading = 0.0;
                                    break;
                                }
                                else if (status == PdhMoreData)
                                {
                                    bufferSize = cap;
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(buffer);
                            }
                        }
                        if (!available && status == PdhMoreData)
                        {
                            // Transient engine count churn: keep cached GPU reading and retry on next normal interval.
                            return true;
                        }
                    }
                    else
                    {
                        CloseGpuQueryLocked();
                        ClearCachedGpu();
                        return false;
                    }
                }

                if (available)
                {
                    lock (gpuDataLock)
                    {
                        cachedGpuPercent = reading;
                        gpuUpdatedTick = reading.HasValue ? Stopwatch.GetTimestamp() : 0;
                    }
                    return true;
                }

                ClearCachedGpu();
                return false;
            }
            catch (DllNotFoundException)
            {
                ClearCachedGpu();
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                ClearCachedGpu();
                return false;
            }
            catch (SEHException)
            {
                ClearCachedGpu();
                return false;
            }
            catch (Exception)
            {
                ClearCachedGpu();
                return false;
            }
        }

        private static double AggregateGpuEngines(IntPtr buffer, uint itemCount)
        {
            int itemSize = Marshal.SizeOf(typeof(PdhFmtCounterValueItem));
            var byEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            for (uint i = 0; i < itemCount; i++)
            {
                IntPtr ptr = IntPtr.Add(buffer, (int)(i * (uint)itemSize));
                var item = (PdhFmtCounterValueItem)Marshal.PtrToStructure(ptr, typeof(PdhFmtCounterValueItem));
                if (item.FmtValue.CStatus != 0 && item.FmtValue.CStatus != 1) continue;
                double val = item.FmtValue.DoubleValue;
                if (double.IsNaN(val) || double.IsInfinity(val) || val < 0.0) continue;

                string name = item.SzName != IntPtr.Zero ? (Marshal.PtrToStringUni(item.SzName) ?? "") : "";
                int luidPos = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
                string engineKey = luidPos >= 0 ? name.Substring(luidPos + 1) : name;

                double sum;
                byEngine.TryGetValue(engineKey, out sum);
                byEngine[engineKey] = sum + val;
            }

            double maxEngine = 0.0;
            foreach (KeyValuePair<string, double> pair in byEngine)
            {
                double clamped = Math.Max(0.0, Math.Min(100.0, pair.Value));
                if (clamped > maxEngine) maxEngine = clamped;
            }
            return maxEngine;
        }

        private static void ClearCachedGpu()
        {
            lock (gpuDataLock)
            {
                cachedGpuPercent = null;
                gpuUpdatedTick = 0;
            }
        }

        private static void CloseGpuQueryLocked()
        {
            if (gpuQueryHandle != IntPtr.Zero)
            {
                try { PdhCloseQuery(gpuQueryHandle); }
                catch (DllNotFoundException) { }
                gpuQueryHandle = IntPtr.Zero;
                gpuCounterHandle = IntPtr.Zero;
            }
        }

        private static void OnProcessExit(object sender, EventArgs e)
        {
            lock (gpuQueryLock)
            {
                gpuShutdown = true;
                CloseGpuQueryLocked();
            }
        }

        private static double Rate(ulong current, ulong last, double seconds)
        {
            return current >= last ? (current - last) / seconds : 0;
        }

        private static List<Connection> ReadConnections(out int tables)
        {
            var rows = new List<Connection>();
            tables = 0;
            foreach (bool ipv6 in new[] { false, true })
                foreach (bool tcp in new[] { true, false })
                    if (ReadSocketTable(ipv6, tcp, rows)) tables++;
            return rows;
        }

        private static bool ReadSocketTable(bool ipv6, bool tcp, List<Connection> rows)
        {
            int family = ipv6 ? 23 : 2;
            int length = 0;
            if (SocketTable(IntPtr.Zero, ref length, family, tcp) != 122) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (length < 4 || length > 64 * 1024 * 1024) return false;
                int capacity = length;
                IntPtr buffer = Marshal.AllocHGlobal(capacity);
                try
                {
                    uint result = SocketTable(buffer, ref length, family, tcp);
                    if (result == 122) continue;
                    if (result != 0) return false;
                    int size = ipv6 ? (tcp ? 56 : 28) : (tcp ? 24 : 12);
                    int count = Marshal.ReadInt32(buffer);
                    if (count < 0 || count > (capacity - 4) / size) return false;
                    for (int index = 0; index < count; index++)
                        rows.Add(ReadConnection(IntPtr.Add(buffer, 4 + index * size), ipv6, tcp));
                    return true;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return false;
        }

        private static uint SocketTable(IntPtr data, ref int size, int family, bool tcp)
        {
            return tcp ? GetExtendedTcpTable(data, ref size, false, family, 5, 0)
                : GetExtendedUdpTable(data, ref size, false, family, 1, 0);
        }

        private static Connection ReadConnection(IntPtr row, bool ipv6, bool tcp)
        {
            int address = !ipv6 && tcp ? 4 : 0;
            int state = tcp ? Marshal.ReadInt32(row, ipv6 ? 48 : 0) : 0;
            int pidOffset = ipv6 ? (tcp ? 52 : 24) : (tcp ? 20 : 8);
            return new Connection
            {
                ProcessId = Marshal.ReadInt32(row, pidOffset),
                Protocol = (tcp ? "TCP" : "UDP") + (ipv6 ? "6" : "4"),
                Local = ReadEndpoint(IntPtr.Add(row, address), ipv6),
                Remote = tcp && state != 2 ? ReadEndpoint(IntPtr.Add(row, ipv6 ? 24 : 12), ipv6) : "—",
                State = TcpState(state)
            };
        }

        private static string ReadEndpoint(IntPtr pointer, bool ipv6)
        {
            var bytes = new byte[ipv6 ? 16 : 4];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            int offset = ipv6 ? 20 : 4;
            int port = (Marshal.ReadByte(pointer, offset) << 8) | Marshal.ReadByte(pointer, offset + 1);
            var address = ipv6 ? new IPAddress(bytes, (uint)Marshal.ReadInt32(pointer, 16)) : new IPAddress(bytes);
            return new IPEndPoint(address, port).ToString();
        }

        private static readonly string[] TcpStates =
        {
            "绑定", "已关闭", "监听", "发送 SYN", "收到 SYN", "已建立", "FIN 等待 1",
            "FIN 等待 2", "等待关闭", "关闭中", "最后确认", "等待释放", "已删除"
        };

        private static string TcpState(int state)
        {
            return state >= 0 && state < TcpStates.Length ? TcpStates[state] : "未知";
        }

        private sealed class ImagePathEntry
        {
            public string Key;
            public string Path;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
                TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PdhFmtCounterValue
        {
            public uint CStatus;
            public uint Padding;
            public double DoubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PdhFmtCounterValueItem
        {
            public IntPtr SzName;
            public PdhFmtCounterValue FmtValue;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeProcessHandle handle, out long start, out long exit,
            out ulong kernel, out ulong user);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(SafeProcessHandle handle, out IoCounters counters);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags,
            StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family,
            int tableClass, uint reserved);
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sorted, int family,
            int tableClass, uint reserved);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData,
            out IntPtr counter);
        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize,
            ref uint itemCount, IntPtr itemBuffer);
        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
