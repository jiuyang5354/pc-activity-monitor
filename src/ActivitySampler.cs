using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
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
        public int NetworkTables;
        public double? Cpu;
        public double? Memory;
        public ulong? DiskRead, DiskWrite;
    }

    internal sealed class ActivitySampler
    {
        private Dictionary<int, ProcessSample> previous = new Dictionary<int, ProcessSample>();
        private long previousTime;
        private ulong previousIdle, previousTotal;
        private long nextDiskSample;
        private ulong? diskRead, diskWrite;

        public ActivitySnapshot Capture()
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
            var byProcess = connections.ToLookup(connection => connection.ProcessId);
            foreach (ProcessSample process in processes)
                process.Connections = byProcess[process.Id].ToList();

            previous = processes.ToDictionary(process => process.Id);
            previousTime = now;
            if (now >= nextDiskSample)
            {
                ReadDisk();
                nextDiskSample = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4;
            }

            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            return new ActivitySnapshot
            {
                CapturedAt = DateTime.Now,
                Processes = processes,
                SocketCount = connections.Count,
                NetworkTables = tables,
                Cpu = ReadCpu(),
                Memory = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0
                    ? 100.0 * (memory.TotalPhysical - memory.AvailablePhysical) / memory.TotalPhysical : (double?)null,
                DiskRead = diskRead,
                DiskWrite = diskWrite
            };
        }

        public static string ImagePath(int pid, long expectedStart)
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

        private void ReadDisk()
        {
            diskRead = diskWrite = null;
            try
            {
                var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true };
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
                                diskRead = Convert.ToUInt64(row["DiskReadBytesPersec"]);
                                diskWrite = Convert.ToUInt64(row["DiskWriteBytesPersec"]);
                            }
                        }
                        break;
                    }
                }
            }
            catch (ManagementException) { }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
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

        private static string TcpState(int state)
        {
            string[] states = { "绑定", "已关闭", "监听", "发送 SYN", "收到 SYN", "已建立", "FIN 等待 1",
                "FIN 等待 2", "等待关闭", "关闭中", "最后确认", "等待释放", "已删除" };
            return state >= 0 && state < states.Length ? states[state] : "未知";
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
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family,
            int tableClass, uint reserved);
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sorted, int family,
            int tableClass, uint reserved);
    }
}
