using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PcActivityMonitor
{
    internal sealed class UsbPort
    {
        public string Key, Hub, Device, Status, Speed, HardwareId, InstanceId, Location;
        public int Number;
        public bool Connected;
    }

    internal sealed class UsbSnapshot
    {
        public readonly List<UsbPort> Ports = new List<UsbPort>();
        public int HubCount, UnreadableHubs, UnreadablePorts;
        public bool UsedFallback;
    }

    internal static class UsbSampler
    {
        private static readonly Guid HubInterface = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        private static readonly Regex PortLocation = new Regex(@"Port_#(\d+)\.Hub_#(\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex VendorProduct = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        private static readonly string[] SpeedNames = { "低速 1.5 Mb/s", "全速 12 Mb/s", "高速 480 Mb/s", "SuperSpeed 5 Gb/s" };
        private static readonly string[] ConnectionStates = { "空闲", "已连接", "枚举失败", "设备故障", "过流", "供电不足",
            "带宽不足", "集线器层数过多", "集线器不兼容", "识别中", "重置中" };

        public static UsbSnapshot Capture()
        {
            var result = new UsbSnapshot();
            List<PnpDevice> devices = ReadPnpDevices();
            var driverKeys = devices.Where(device => !string.IsNullOrEmpty(device.DriverKey))
                .ToLookup(device => device.DriverKey, StringComparer.OrdinalIgnoreCase);
            Guid hubGuid = HubInterface;
            IntPtr set = GetHubDeviceSet(ref hubGuid, null, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                for (uint index = 0; ; index++)
                {
                    var entry = new InterfaceData { Size = (uint)Marshal.SizeOf(typeof(InterfaceData)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hubGuid, index, ref entry))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 259) break;
                        throw new Win32Exception(error);
                    }
                    result.HubCount++;
                    if (!ReadHub(set, ref entry, driverKeys, result)) result.UnreadableHubs++;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }

            if (result.Ports.Count == 0 && devices.Count != 0)
            {
                result.UsedFallback = true;
                foreach (PnpDevice device in devices.Where(device => VendorProduct.IsMatch(device.Id) &&
                    device.Id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0))
                {
                    Match location = PortLocation.Match(device.Location);
                    Match id = VendorProduct.Match(device.Id);
                    result.Ports.Add(new UsbPort
                    {
                        Key = device.Id,
                        Hub = location.Success ? "集线器 " + int.Parse(location.Groups[2].Value) : "未知集线器",
                        Number = location.Success ? int.Parse(location.Groups[1].Value) : 0,
                        Device = device.Name,
                        Connected = true,
                        Status = "已连接",
                        Speed = "—",
                        HardwareId = id.Groups[1].Value + ":" + id.Groups[2].Value,
                        InstanceId = device.Id,
                        Location = device.Path ?? device.Location
                    });
                }
            }
            result.Ports.Sort((left, right) =>
            {
                int group = StringComparer.CurrentCulture.Compare(left.Hub, right.Hub);
                return group != 0 ? group : left.Number.CompareTo(right.Number);
            });
            return result;
        }

        private static bool ReadHub(IntPtr set, ref InterfaceData entry, ILookup<string, PnpDevice> driverKeys, UsbSnapshot result)
        {
            uint size;
            GetInterfaceSize(set, ref entry, IntPtr.Zero, 0, out size, IntPtr.Zero);
            if (size < 6 || size > 65536) return false;
            IntPtr detail = Marshal.AllocHGlobal((int)size);
            try
            {
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                var hub = new DeviceData { Size = (uint)Marshal.SizeOf(typeof(DeviceData)) };
                if (!GetInterfaceDetail(set, ref entry, detail, size, out size, ref hub)) return false;
                string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                string name = DeviceName(set, ref hub) + " #" + result.HubCount;
                string hubPath = Property(set, ref hub, 35);
                using (SafeFileHandle handle = OpenHub(path))
                {
                    if (handle.IsInvalid) return false;
                    var descriptor = new byte[76];
                    uint returned;
                    if (!Query(handle, 258, descriptor, out returned) || returned < 7) return false;
                    // USB_NODE_INFORMATION starts with a four-byte node type, then the hub descriptor.
                    int portCount = descriptor[6];
                    for (int port = 1; port <= portCount; port++)
                    {
                        UsbPort row = ReadPort(handle, path, name, hubPath, port, driverKeys);
                        if (row == null) result.UnreadablePorts++;
                        else result.Ports.Add(row);
                    }
                    return true;
                }
            }
            finally { Marshal.FreeHGlobal(detail); }
        }

        private static SafeFileHandle OpenHub(string path)
        {
            // The device interface is opened for IOCTL access. Every request below only queries state.
            SafeFileHandle handle = CreateFile(path, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!handle.IsInvalid) return handle;
            handle.Dispose();
            return CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        }

        private static UsbPort ReadPort(SafeFileHandle handle, string path, string hub, string hubPath, int port,
            ILookup<string, PnpDevice> driverKeys)
        {
            var data = new byte[1024];
            WriteNumber(data, 0, port);
            uint count;
            // usbioctl.h packs the connection header to one byte. Pipe records follow the 35-byte header.
            if (!Query(handle, 274, data, out count) || count < 35) return null;
            int state = BitConverter.ToInt32(data, 31);
            int vendor = BitConverter.ToUInt16(data, 12);
            int product = BitConverter.ToUInt16(data, 14);
            var row = new UsbPort
            {
                Key = path + ":" + port,
                Hub = hub,
                Number = port,
                Status = state >= 0 && state < ConnectionStates.Length ? ConnectionStates[state] : "状态 " + state,
                Connected = state == 1,
                Location = string.IsNullOrEmpty(hubPath) ? null : hubPath + "#USB(" + port + ")"
            };
            if (state != 0)
            {
                row.HardwareId = vendor == 0 && product == 0 ? null : vendor.ToString("X4") + ":" + product.ToString("X4");
                row.Speed = state == 1 ? Speed(handle, port, data[23]) : null;
                var driver = new byte[4096];
                WriteNumber(driver, 0, port);
                PnpDevice device = null;
                if (Query(handle, 264, driver, out count) && count >= 10)
                {
                    int length = Math.Min((int)count, BitConverter.ToInt32(driver, 4));
                    if (length > 8)
                    {
                        string key = Encoding.Unicode.GetString(driver, 8, (length - 8) & ~1).TrimEnd('\0');
                        device = driverKeys[key].FirstOrDefault();
                    }
                }
                row.Device = device != null ? device.Name : (data[24] != 0 ? "USB 集线器" : "USB 设备");
                if (device != null)
                {
                    row.InstanceId = device.Id;
                    row.Location = device.Path ?? row.Location ?? device.Location;
                }
            }
            return row;
        }

        private static string Speed(SafeFileHandle handle, int port, int speed)
        {
            var data = new byte[16];
            WriteNumber(data, 0, port);
            WriteNumber(data, 4, data.Length);
            WriteNumber(data, 8, 4);
            uint size;
            if (Query(handle, 279, data, out size) && size >= 16)
            {
                int flags = BitConverter.ToInt32(data, 12);
                if ((flags & 4) != 0) return "SuperSpeedPlus (≥10 Gb/s)";
                if ((flags & 1) != 0) return SpeedNames[3];
            }
            return speed >= 0 && speed < SpeedNames.Length ? SpeedNames[speed] : null;
        }

        private static void WriteNumber(byte[] data, int offset, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, data, offset, 4);
        }

        private static bool Query(SafeFileHandle handle, uint function, byte[] buffer, out uint returned)
        {
            const uint fileDeviceUsb = 0x22 << 16;
            return DeviceIoControl(handle, fileDeviceUsb | (function << 2), buffer, (uint)buffer.Length,
                buffer, (uint)buffer.Length, out returned, IntPtr.Zero);
        }

        private static List<PnpDevice> ReadPnpDevices()
        {
            var devices = new List<PnpDevice>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, 6);
            if (set == new IntPtr(-1)) return devices;
            try
            {
                for (uint index = 0; ; index++)
                {
                    var data = new DeviceData { Size = (uint)Marshal.SizeOf(typeof(DeviceData)) };
                    if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
                    var id = new StringBuilder(512);
                    if (!SetupDiGetDeviceInstanceId(set, ref data, id, id.Capacity, IntPtr.Zero)) continue;
                    devices.Add(new PnpDevice
                    {
                        Id = id.ToString(), Name = DeviceName(set, ref data), DriverKey = Property(set, ref data, 9),
                        Location = Property(set, ref data, 13) ?? "", Path = Property(set, ref data, 35)
                    });
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return devices;
        }

        private static string DeviceName(IntPtr set, ref DeviceData data)
        {
            return Property(set, ref data, 12) ?? Property(set, ref data, 0) ?? "USB 设备";
        }

        private static string Property(IntPtr set, ref DeviceData data, uint property)
        {
            var bytes = new byte[2048];
            uint type, used;
            if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out type, bytes, (uint)bytes.Length, out used))
                return null;
            string value = Encoding.Unicode.GetString(bytes, 0, (int)used).Split('\0')[0].Trim();
            return value.Length == 0 ? null : value;
        }

        private sealed class PnpDevice { public string Id, Name, DriverKey, Location, Path; }

        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData { public uint Size; public Guid Class; public uint Flags; public UIntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceData { public uint Size; public Guid Class; public uint Node; public UIntPtr Reserved; }

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetHubDeviceSet(ref Guid guid, string enumerator, IntPtr window, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr guid, string enumerator, IntPtr window, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr data, ref Guid guid, uint index, ref InterfaceData entry);
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
        private static extern bool GetInterfaceSize(IntPtr set, ref InterfaceData entry, IntPtr detail, uint size,
            out uint required, IntPtr data);
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
        private static extern bool GetInterfaceDetail(IntPtr set, ref InterfaceData entry, IntPtr detail, uint size,
            out uint required, ref DeviceData data);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref DeviceData data, uint property,
            out uint type, [Out] byte[] buffer, uint size, out uint used);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref DeviceData data, StringBuilder id, int size, IntPtr used);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
            [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
    }
}
