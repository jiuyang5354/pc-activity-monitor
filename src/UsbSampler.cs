using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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

        public int HubIndex { get; set; }
        public byte DeviceClass { get; set; }
        public ushort BcdUsb { get; set; }
        public string Manufacturer { get; set; }
        public string ProductName { get; set; }
        public bool IsTypeC { get; set; }
        public int CompanionPortNumber { get; set; }
        public bool HasWarning { get; set; }
        public string DiagnosticHint { get; set; }
        public bool IsBluetooth { get; set; }
        public int? BatteryPercent { get; set; }
        public bool IsCharging { get; set; }
        public string ConnectionType { get; set; }
        public string ShortPortTag
        {
            get
            {
                if (IsBluetooth) return string.IsNullOrEmpty(ConnectionType) ? "蓝牙" : ConnectionType;
                return HubIndex > 0
                    ? ("Hub #" + HubIndex + " / 端口 " + Number)
                    : (Number > 0 ? "端口 " + Number : "");
            }
        }

        public UsbPort()
        {
            Manufacturer = "";
            ProductName = "";
            DiagnosticHint = "";
        }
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
        private static readonly DevPropKey KeyBusReportedDeviceDesc = new DevPropKey
        {
            FmtId = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"),
            Pid = 4
        };
        private static readonly Regex PortLocation = new Regex(@"Port_#(\d+)\.Hub_#(\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex VendorProduct = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        private static readonly Regex InfraredWord = new Regex(@"\bir\b", RegexOptions.IgnoreCase);
        private static readonly string[] SpeedNames = { "低速 1.5 Mb/s", "全速 12 Mb/s", "高速 480 Mb/s", "SuperSpeed 5 Gb/s" };
        private static readonly string[] ConnectionStates = { "空闲", "已连接", "枚举失败", "设备故障", "过流", "供电不足",
            "带宽不足", "集线器层数过多", "集线器不兼容", "识别中", "重置中" };

        private static readonly string[] GenericDeviceNames =
        {
            "USB Composite Device",
            "USB 复合设备",
            "Composite Device",
            "USB Input Device",
            "USB 输入设备",
            "USB Device",
            "USB 设备",
            "Unknown Device",
            "未知设备",
            "HID-compliant device",
            "符合 HID 标准的设备"
        };

        private static readonly string[] StrongWireless24GKeywords =
        {
            "2.4g",
            "2.4ghz",
            "2.4 g",
            "lightspeed",
            "unifying",
            "logi bolt",
            "bolt receiver",
            "hyperspeed",
            "slipstream",
            "wireless receiver",
            "nano receiver",
            "nano transceiver",
            "rf receiver",
            "无线接收器",
            "无线鼠标接收器",
            "无线键盘接收器"
        };

        private static readonly string[] GenericReceiverTokens =
        {
            "receiver",
            "dongle",
            "transceiver",
            "接收器"
        };

        private static readonly string[] WirelessContextTokens =
        {
            "wireless",
            "无线",
            "mouse",
            "鼠标",
            "keyboard",
            "键盘",
            "headset",
            "耳机",
            "gamepad",
            "logitech",
            "razer",
            "corsair",
            "steelseries",
            "hyperx",
            "rapoo",
            "keychron",
            "nuphy"
        };

        private static readonly string[] InfraredExcludeTokens =
        {
            "infrared",
            "红外",
            "ir receiver",
            "ir transceiver",
            "ir blaster",
            "ehome"
        };

        private static readonly string[] StorageKeywords =
        {
            "mass storage",
            "大容量存储",
            "usb flash",
            "flash drive",
            "external hdd",
            "hard drive",
            "card reader",
            "读卡器",
            "ssd",
            "nvme",
            "u盘",
            "u 盘"
        };

        public static UsbSnapshot Capture()
        {
            var result = new UsbSnapshot();
            var metas = new List<PortMeta>();
            List<PnpDevice> devices = ReadPnpDevices();
            var driverKeys = devices.Where(device => !string.IsNullOrEmpty(device.DriverKey))
                .ToLookup(device => device.DriverKey, StringComparer.OrdinalIgnoreCase);
            var childByVidPid = devices.Where(device => !string.IsNullOrEmpty(device.VidPid) &&
                device.Id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToLookup(device => device.VidPid, StringComparer.OrdinalIgnoreCase);

            Guid hubGuid = HubInterface;
            IntPtr set = GetHubDeviceSet(ref hubGuid, null, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1))
            {
                if (devices.Count == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            else
            {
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
                        if (!ReadHub(set, ref entry, result.HubCount, driverKeys, childByVidPid, result, metas))
                            result.UnreadableHubs++;
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }

            if (result.Ports.Count == 0 && devices.Count != 0)
            {
                result.UsedFallback = true;
                foreach (PnpDevice device in devices.Where(device => VendorProduct.IsMatch(device.Id) &&
                    device.Id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0))
                {
                    Match location = PortLocation.Match(device.Location);
                    Match id = VendorProduct.Match(device.Id);
                    int hubIdx = 0;
                    int portNum = 0;
                    if (location.Success)
                    {
                        int.TryParse(location.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hubIdx);
                        int.TryParse(location.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out portNum);
                    }
                    string vidPid = id.Groups[1].Value.ToUpperInvariant() + ":" + id.Groups[2].Value.ToUpperInvariant();
                    List<PnpDevice> children = FindMatchingChildren(device, vidPid, childByVidPid);

                    string prodName = ResolveProductName(null, device, children);
                    string mfgName = ResolveManufacturer(null, device, children);
                    string displayName = ResolveDisplayName(device.Name, prodName, false);
                    byte effectiveClass = ResolveInterfaceClass(0, device, children);

                    var port = new UsbPort
                    {
                        Key = device.Id,
                        Hub = location.Success ? "集线器 " + hubIdx : "未知集线器",
                        HubIndex = hubIdx,
                        Number = portNum,
                        Device = displayName,
                        ProductName = prodName,
                        Manufacturer = mfgName,
                        DeviceClass = effectiveClass,
                        Connected = true,
                        Status = "已连接",
                        Speed = "—",
                        HardwareId = vidPid,
                        InstanceId = device.Id,
                        Location = device.Path ?? device.Location
                    };
                    result.Ports.Add(port);
                }
            }
            else if (metas.Count > 0)
            {
                ApplyDiagnostics(metas);
            }

            result.Ports.Sort((left, right) =>
            {
                int group = StringComparer.CurrentCulture.Compare(left.Hub, right.Hub);
                return group != 0 ? group : left.Number.CompareTo(right.Number);
            });
            return result;
        }

        private static bool ReadHub(IntPtr set, ref InterfaceData entry, int hubIndex,
            ILookup<string, PnpDevice> driverKeys, ILookup<string, PnpDevice> childByVidPid,
            UsbSnapshot result, List<PortMeta> metas)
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
                string name = SanitizeText(DeviceName(set, ref hub)) + " #" + hubIndex;
                string hubPath = Property(set, ref hub, 35);
                string normHubPath = NormalizeHubPath(path);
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
                        PortMeta meta = ReadPort(handle, path, normHubPath, name, hubIndex, hubPath, port,
                            driverKeys, childByVidPid);
                        if (meta == null) result.UnreadablePorts++;
                        else
                        {
                            result.Ports.Add(meta.Port);
                            metas.Add(meta);
                        }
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

        private static PortMeta ReadPort(SafeFileHandle handle, string path, string normHubPath, string hub,
            int hubIndex, string hubPath, int port, ILookup<string, PnpDevice> driverKeys,
            ILookup<string, PnpDevice> childByVidPid)
        {
            var data = new byte[1024];
            WriteNumber(data, 0, port);
            uint count;
            // usbioctl.h packs the connection header to one byte. Pipe records follow the 35-byte header.
            if (!Query(handle, 274, data, out count) || count < 35) return null;
            int state = BitConverter.ToInt32(data, 31);
            int vendor = BitConverter.ToUInt16(data, 12);
            int product = BitConverter.ToUInt16(data, 14);
            bool isHub = data[24] != 0;

            bool isTypeC;
            int companionPort;
            string companionHub;
            ReadPortConnectorProperties(handle, port, out isTypeC, out companionPort, out companionHub);

            var row = new UsbPort
            {
                Key = path + ":" + port,
                Hub = hub,
                HubIndex = hubIndex,
                Number = port,
                Status = state >= 0 && state < ConnectionStates.Length ? ConnectionStates[state] : "状态 " + state,
                Connected = state == 1,
                IsTypeC = isTypeC,
                CompanionPortNumber = companionPort,
                Location = string.IsNullOrEmpty(hubPath) ? null : hubPath + "#USB(" + port + ")"
            };

            var meta = new PortMeta
            {
                Port = row,
                NormalizedHubPath = normHubPath,
                CompanionHubPath = NormalizeHubPath(companionHub),
                ConnectionStatus = state,
                DeviceIsHub = isHub,
                EffectiveSpeedCode = -1
            };

            if (state != 0)
            {
                bool hasDescriptor = data[4] >= 18 && data[5] == 1;
                ushort bcdUsb = BitConverter.ToUInt16(data, 6);
                byte rawDeviceClass = data[8];
                byte iManufacturer = hasDescriptor ? data[18] : (byte)0;
                byte iProduct = hasDescriptor ? data[19] : (byte)0;

                row.BcdUsb = bcdUsb;
                row.DeviceClass = rawDeviceClass;
                row.HardwareId = vendor == 0 && product == 0 ? null : vendor.ToString("X4") + ":" + product.ToString("X4");

                if (state == 1)
                {
                    bool isSuperSpeed;
                    bool isSuperSpeedCapable;
                    int effectiveSpeedCode;
                    row.Speed = ReadSpeed(handle, port, data[23], out isSuperSpeed, out isSuperSpeedCapable, out effectiveSpeedCode);
                    meta.IsSuperSpeed = isSuperSpeed;
                    meta.IsSuperSpeedCapable = isSuperSpeedCapable;
                    meta.EffectiveSpeedCode = effectiveSpeedCode;
                }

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

                List<PnpDevice> children = FindMatchingChildren(device, row.HardwareId, childByVidPid);

                string descMfg = null;
                string descProd = null;
                if (state == 1 && (iManufacturer > 0 || iProduct > 0))
                {
                    string descCacheKey = (row.Key ?? "") + "|" + (row.HardwareId ?? "") + "|" +
                        iManufacturer.ToString(CultureInfo.InvariantCulture) + "|" + iProduct.ToString(CultureInfo.InvariantCulture);
                    CachedStringDescriptors cachedDesc;
                    lock (StringDescCacheLock)
                    {
                        StringDescCache.TryGetValue(descCacheKey, out cachedDesc);
                    }
                    if (cachedDesc != null)
                    {
                        descProd = cachedDesc.Product;
                        descMfg = cachedDesc.Manufacturer;
                    }
                    else
                    {
                        ushort langId = 0x0409;
                        if (iProduct > 0) descProd = ReadStringDescriptor(handle, port, iProduct, ref langId);
                        if (iManufacturer > 0) descMfg = ReadStringDescriptor(handle, port, iManufacturer, ref langId);
                        lock (StringDescCacheLock)
                        {
                            if (StringDescCache.Count >= 128) StringDescCache.Clear();
                            StringDescCache[descCacheKey] = new CachedStringDescriptors
                            {
                                Product = descProd,
                                Manufacturer = descMfg
                            };
                        }
                    }
                }

                string prodName = ResolveProductName(descProd, device, children);
                string mfgName = ResolveManufacturer(descMfg, device, children);
                string rawPnpName = device != null ? device.Name : (isHub ? "USB 集线器" : "USB 设备");

                row.ProductName = prodName;
                row.Manufacturer = mfgName;
                row.Device = ResolveDisplayName(rawPnpName, prodName, isHub);
                row.DeviceClass = ResolveInterfaceClass(rawDeviceClass, device, children);

                if (device != null)
                {
                    row.InstanceId = device.Id;
                    row.Location = device.Path ?? row.Location ?? device.Location;
                }

                meta.IsStorage = DetectStorage(row, device, children);
                meta.IsWireless24GReceiver = DetectWireless24GReceiver(row, isHub);
            }

            return meta;
        }

        private static void ReadPortConnectorProperties(SafeFileHandle handle, int port,
            out bool isTypeC, out int companionPort, out string companionHub)
        {
            isTypeC = false;
            companionPort = 0;
            companionHub = "";

            // IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES (function 278 in usbiodef.h)
            // USB_PORT_CONNECTOR_PROPERTIES:
            //   0..3:   ULONG ConnectionIndex
            //   4..7:   ULONG ActualLength
            //   8..11:  USB_PORT_PROPERTIES (bit 3 / 0x08 = PortConnectorIsTypeC)
            //   12..13: USHORT CompanionIndex
            //   14..15: USHORT CompanionPortNumber
            //   16..:   WCHAR CompanionHubSymbolicLinkName[1]
            var buffer = new byte[512];
            WriteNumber(buffer, 0, port);
            uint returned;
            if (!Query(handle, 278, buffer, out returned) || returned < 16) return;

            uint actualLength = BitConverter.ToUInt32(buffer, 4);
            if (actualLength < 16) return;

            if (actualLength > (uint)buffer.Length)
            {
                int retrySize = (int)Math.Min(actualLength, 4096u);
                var larger = new byte[retrySize];
                WriteNumber(larger, 0, port);
                uint retryReturned;
                if (Query(handle, 278, larger, out retryReturned) && retryReturned >= 16)
                {
                    uint retryActual = BitConverter.ToUInt32(larger, 4);
                    if (retryActual >= 16)
                    {
                        buffer = larger;
                        returned = retryReturned;
                        actualLength = retryActual;
                    }
                }
            }

            uint portProperties = BitConverter.ToUInt32(buffer, 8);
            isTypeC = (portProperties & 0x08u) != 0;
            companionPort = BitConverter.ToUInt16(buffer, 14);

            int nameLimit = Math.Min((int)returned, (int)Math.Min(actualLength, (uint)buffer.Length));
            if (nameLimit > 16)
            {
                int byteLen = (nameLimit - 16) & ~1;
                if (byteLen > 0)
                {
                    companionHub = Encoding.Unicode.GetString(buffer, 16, byteLen).Split('\0')[0].Trim();
                }
            }
        }

        private static string ReadSpeed(SafeFileHandle handle, int port, int speed,
            out bool isSuperSpeed, out bool isSuperSpeedCapable, out int effectiveSpeedCode)
        {
            isSuperSpeed = speed >= 3;
            isSuperSpeedCapable = speed >= 3;
            effectiveSpeedCode = speed;

            var data = new byte[16];
            WriteNumber(data, 0, port);
            WriteNumber(data, 4, data.Length);
            WriteNumber(data, 8, 4);
            uint size;
            if (Query(handle, 279, data, out size) && size >= 16)
            {
                int flags = BitConverter.ToInt32(data, 12);
                if ((flags & 0x0A) != 0) isSuperSpeedCapable = true;
                if ((flags & 4) != 0)
                {
                    isSuperSpeed = true;
                    isSuperSpeedCapable = true;
                    effectiveSpeedCode = 4;
                    return "SuperSpeedPlus (≥10 Gb/s)";
                }
                if ((flags & 1) != 0)
                {
                    isSuperSpeed = true;
                    isSuperSpeedCapable = true;
                    effectiveSpeedCode = 3;
                    return SpeedNames[3];
                }
            }
            return speed >= 0 && speed < SpeedNames.Length ? SpeedNames[speed] : null;
        }

        private static string ReadStringDescriptor(SafeFileHandle handle, int port, byte stringIndex, ref ushort langId)
        {
            if (stringIndex == 0) return null;
            string value = TryReadStringDescriptor(handle, port, stringIndex, langId);
            if (value != null) return value;

            // Fall back to querying LANGID table (index 0) once if default 0x0409 failed.
            if (langId == 0x0409)
            {
                ushort detectedLang = ReadPrimaryLangId(handle, port);
                if (detectedLang != 0 && detectedLang != langId)
                {
                    langId = detectedLang;
                    return TryReadStringDescriptor(handle, port, stringIndex, langId);
                }
            }
            return null;
        }

        private static ushort ReadPrimaryLangId(SafeFileHandle handle, int port)
        {
            var buf = new byte[64];
            WriteDescriptorRequest(buf, port, 0, 0);
            uint returned;
            if (!Query(handle, 260, buf, out returned) || returned < 16) return 0;
            if (buf[13] != 3 || buf[12] < 4) return 0;
            return BitConverter.ToUInt16(buf, 14);
        }

        private static string TryReadStringDescriptor(SafeFileHandle handle, int port, byte stringIndex, ushort langId)
        {
            var buf = new byte[268];
            WriteDescriptorRequest(buf, port, stringIndex, langId);
            uint returned;
            if (!Query(handle, 260, buf, out returned) || returned < 14) return null;
            int bLength = buf[12];
            if (buf[13] != 3 || bLength < 2) return null;
            int byteCount = Math.Min(bLength - 2, (int)returned - 14);
            if (byteCount <= 0) return null;
            string raw = Encoding.Unicode.GetString(buf, 14, byteCount & ~1);
            string cleaned = SanitizeText(raw);
            return cleaned.Length == 0 ? null : cleaned;
        }

        private static void WriteDescriptorRequest(byte[] buf, int port, byte stringIndex, ushort langId)
        {
            // USB_DESCRIPTOR_REQUEST (packed to 1 byte):
            // 0..3: ConnectionIndex, 4: bmRequest, 5: bRequest, 6..7: wValue, 8..9: wIndex, 10..11: wLength
            WriteNumber(buf, 0, port);
            buf[4] = 0x80;
            buf[5] = 0x06;
            buf[6] = stringIndex;
            buf[7] = 0x03; // USB_STRING_DESCRIPTOR_TYPE
            buf[8] = (byte)(langId & 0xFF);
            buf[9] = (byte)((langId >> 8) & 0xFF);
            ushort dataLen = (ushort)(buf.Length - 12);
            buf[10] = (byte)(dataLen & 0xFF);
            buf[11] = (byte)((dataLen >> 8) & 0xFF);
        }

        private static void ApplyDiagnostics(List<PortMeta> metas)
        {
            var byNormPort = new Dictionary<string, PortMeta>(StringComparer.OrdinalIgnoreCase);
            var superSpeedHubIndices = new HashSet<int>();
            var superSpeedHubPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < metas.Count; i++)
            {
                PortMeta meta = metas[i];
                if (!string.IsNullOrEmpty(meta.NormalizedHubPath))
                {
                    byNormPort[meta.NormalizedHubPath + ":" + meta.Port.Number] = meta;
                }
                if (meta.Port.Connected && meta.IsSuperSpeed)
                {
                    superSpeedHubIndices.Add(meta.Port.HubIndex);
                    if (!string.IsNullOrEmpty(meta.NormalizedHubPath))
                        superSpeedHubPaths.Add(meta.NormalizedHubPath);
                }
            }

            for (int i = 0; i < metas.Count; i++)
            {
                PortMeta meta = metas[i];
                UsbPort port = meta.Port;

                // 1. Real port hardware / enumeration fault (documented failure states 2..8 only;
                //    0=NoDeviceConnected, 1=DeviceConnected, 9=DeviceEnumerating, 10=DeviceReset are non-faults)
                if (!port.Connected)
                {
                    if (meta.ConnectionStatus >= 2 && meta.ConnectionStatus <= 8)
                    {
                        port.HasWarning = true;
                        port.DiagnosticHint = FaultHintForStatus(port.Status);
                    }
                    continue;
                }

                // 2. Genuine USB 3.x capability downgrade (ONLY when device/hub advertises USB 3.x or SuperSpeed capability)
                if (!meta.IsSuperSpeed && meta.EffectiveSpeedCode >= 0 && meta.EffectiveSpeedCode <= 2 &&
                    (port.BcdUsb >= 0x0300 || meta.IsSuperSpeedCapable))
                {
                    string shortSpeed = ShortSpeedLabel(meta.EffectiveSpeedCode, port.Speed);
                    if (meta.DeviceIsHub)
                    {
                        bool hasActiveSuperSpeedCompanion = false;
                        if (port.CompanionPortNumber > 0 && !string.IsNullOrEmpty(meta.CompanionHubPath))
                        {
                            PortMeta companion;
                            if (byNormPort.TryGetValue(meta.CompanionHubPath + ":" + port.CompanionPortNumber, out companion))
                            {
                                hasActiveSuperSpeedCompanion = companion.Port.Connected &&
                                    companion.DeviceIsHub && companion.IsSuperSpeed;
                            }
                        }

                        if (port.BcdUsb >= 0x0300 || !hasActiveSuperSpeedCompanion)
                        {
                            port.HasWarning = true;
                            port.DiagnosticHint = "USB 3.x 集线器当前降速至 " + shortSpeed + "，请检查上行数据线或改插 USB 3.0+ 接口";
                            continue;
                        }
                    }
                    else
                    {
                        port.HasWarning = true;
                        port.DiagnosticHint = meta.IsStorage
                            ? ("支持 USB 3.x 的存储设备当前降速至 " + shortSpeed + "，建议更换高速数据线或改插主板 USB 3.0+ 接口")
                            : ("支持 USB 3.x 的设备当前降速至 " + shortSpeed + "，请更换高速数据线或改插主板 USB 3.0+ 接口");
                        continue;
                    }
                }

                // 3. 2.4GHz wireless receiver sharing a hub with an active SuperSpeed 5G/10G+ device
                if (meta.IsWireless24GReceiver)
                {
                    bool coLocatedSuperSpeed = false;
                    if (superSpeedHubIndices.Contains(port.HubIndex))
                    {
                        for (int j = 0; j < metas.Count; j++)
                        {
                            PortMeta other = metas[j];
                            if (other != meta && other.Port.Connected && other.IsSuperSpeed &&
                                other.Port.HubIndex == port.HubIndex)
                            {
                                coLocatedSuperSpeed = true;
                                break;
                            }
                        }
                    }
                    if (!coLocatedSuperSpeed && !string.IsNullOrEmpty(meta.CompanionHubPath) &&
                        superSpeedHubPaths.Contains(meta.CompanionHubPath))
                    {
                        for (int j = 0; j < metas.Count; j++)
                        {
                            PortMeta other = metas[j];
                            if (other != meta && other.Port.Connected && other.IsSuperSpeed &&
                                !other.DeviceIsHub &&
                                string.Equals(other.NormalizedHubPath, meta.CompanionHubPath, StringComparison.OrdinalIgnoreCase))
                            {
                                coLocatedSuperSpeed = true;
                                break;
                            }
                        }
                    }

                    if (coLocatedSuperSpeed)
                    {
                        port.HasWarning = true;
                        port.DiagnosticHint = "2.4GHz 无线接收器与 SuperSpeed (5G/10G+) 设备共用集线器，可能引发射频干扰与卡顿，建议移至独立 USB 2.0 端口或使用延长线";
                    }
                }
            }
        }

        private static string FaultHintForStatus(string status)
        {
            if (status == "过流")
                return "端口触发过流保护，请立即拔出设备并检查线缆或外设供电";
            if (status == "供电不足")
                return "端口供电不足，建议改插主板直出接口或使用外接独立供电集线器";
            if (status == "带宽不足")
                return "USB 控制器带宽不足，建议将高带宽设备分散连接到不同控制器接口";
            if (status == "集线器层数过多")
                return "集线器级联层数超出 USB 规范上限，请减少中间扩展坞或转接器";
            if (status == "集线器不兼容")
                return "集线器协议不兼容，建议更换兼容的 USB 集线器或直连主板端口";
            return "端口通信或枚举异常（" + status + "），建议重新插拔、更换接口或检查驱动";
        }

        private static string ShortSpeedLabel(int speedCode, string fallback)
        {
            if (speedCode == 0) return "1.5 Mb/s";
            if (speedCode == 1) return "12 Mb/s";
            if (speedCode == 2) return "480 Mb/s";
            return string.IsNullOrEmpty(fallback) ? "低速" : fallback;
        }

        private static List<PnpDevice> FindMatchingChildren(PnpDevice parent, string hardwareId,
            ILookup<string, PnpDevice> childByVidPid)
        {
            var matched = new List<PnpDevice>();
            string vidPid = hardwareId;
            if (string.IsNullOrEmpty(vidPid) && parent != null) vidPid = parent.VidPid;
            if (string.IsNullOrEmpty(vidPid)) return matched;

            var candidates = childByVidPid[vidPid].ToList();
            if (candidates.Count == 0) return matched;

            // 1. Prefer exact LocationPath prefix match (e.g., parent #USB(8) vs child #USB(8)#USBMI(0))
            if (parent != null && !string.IsNullOrEmpty(parent.Path))
            {
                string pathPrefix = parent.Path + "#";
                for (int i = 0; i < candidates.Count; i++)
                {
                    PnpDevice child = candidates[i];
                    if (!string.IsNullOrEmpty(child.Path) &&
                        child.Path.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        matched.Add(child);
                    }
                }
                if (matched.Count > 0) return matched;
            }

            // 2. Next prefer matching Location string when present
            if (parent != null && !string.IsNullOrEmpty(parent.Location))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    PnpDevice child = candidates[i];
                    if (!string.IsNullOrEmpty(child.Location) &&
                        child.Location.IndexOf(parent.Location, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matched.Add(child);
                    }
                }
                if (matched.Count > 0) return matched;
            }

            // 3. Fallback to all children sharing the exact VID:PID
            return candidates;
        }

        private static string ResolveProductName(string descriptorProduct, PnpDevice parent, List<PnpDevice> children)
        {
            if (IsMeaningfulName(descriptorProduct)) return descriptorProduct;
            if (parent != null && IsMeaningfulName(parent.BusReportedDesc)) return parent.BusReportedDesc;

            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (IsMeaningfulName(children[i].FriendlyName)) return children[i].FriendlyName;
                }
                for (int i = 0; i < children.Count; i++)
                {
                    if (IsMeaningfulName(children[i].BusReportedDesc)) return children[i].BusReportedDesc;
                }
                for (int i = 0; i < children.Count; i++)
                {
                    if (IsMeaningfulName(children[i].DeviceDesc)) return children[i].DeviceDesc;
                }
            }

            if (parent != null && IsMeaningfulName(parent.FriendlyName)) return parent.FriendlyName;
            if (parent != null && IsMeaningfulName(parent.DeviceDesc)) return parent.DeviceDesc;
            return "";
        }

        private static string ResolveManufacturer(string descriptorMfg, PnpDevice parent, List<PnpDevice> children)
        {
            if (IsMeaningfulManufacturer(descriptorMfg)) return descriptorMfg;
            if (parent != null && IsMeaningfulManufacturer(parent.Manufacturer)) return parent.Manufacturer;

            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (IsMeaningfulManufacturer(children[i].Manufacturer)) return children[i].Manufacturer;
                }
            }
            return "";
        }

        private static string ResolveDisplayName(string rawPnpName, string productName, bool isHub)
        {
            string cleanRaw = SanitizeText(rawPnpName);
            if (!string.IsNullOrEmpty(productName) && IsGenericDeviceName(cleanRaw))
            {
                return productName;
            }
            if (!string.IsNullOrEmpty(cleanRaw)) return cleanRaw;
            if (!string.IsNullOrEmpty(productName)) return productName;
            return isHub ? "USB 集线器" : "USB 设备";
        }

        private static byte ResolveInterfaceClass(byte rawDeviceClass, PnpDevice parent, List<PnpDevice> children)
        {
            // Keep explicit device-level USB classes (e.g. 0x09 Hub, 0xE0 Wireless, 0x11 Billboard, 0x02 CDC)
            if (rawDeviceClass != 0 && rawDeviceClass != 0xEF) return rawDeviceClass;

            // For interface-defined (0x00) or IAD composite (0xEF) devices, promote Storage/Camera/Audio/Wireless
            // while leaving pure HID as 0x00 so name-based Mouse vs Keyboard classification stays accurate.
            byte found = 0;
            CheckPnpClassCandidate(parent, ref found);
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    CheckPnpClassCandidate(children[i], ref found);
                }
            }
            return found != 0 ? found : rawDeviceClass;
        }

        private static void CheckPnpClassCandidate(PnpDevice device, ref byte best)
        {
            if (device == null) return;
            byte candidate = InferClassFromPnp(device);
            if (candidate == 0) return;
            if (ClassPriority(candidate) > ClassPriority(best)) best = candidate;
        }

        private static int ClassPriority(byte usbClass)
        {
            if (usbClass == 0x08) return 4; // Mass Storage
            if (usbClass == 0x0E) return 3; // Video / Camera
            if (usbClass == 0x01) return 2; // Audio
            if (usbClass == 0xE0) return 1; // Wireless
            return 0;
        }

        private static byte InferClassFromPnp(PnpDevice device)
        {
            if (device.CompatibleIds != null)
            {
                for (int i = 0; i < device.CompatibleIds.Count; i++)
                {
                    string cid = device.CompatibleIds[i];
                    if (cid.IndexOf("USB\\Class_08", StringComparison.OrdinalIgnoreCase) >= 0) return 0x08;
                    if (cid.IndexOf("USB\\Class_0E", StringComparison.OrdinalIgnoreCase) >= 0) return 0x0E;
                    if (cid.IndexOf("USB\\Class_01", StringComparison.OrdinalIgnoreCase) >= 0) return 0x01;
                    if (cid.IndexOf("USB\\Class_E0", StringComparison.OrdinalIgnoreCase) >= 0) return 0xE0;
                }
            }

            string cls = device.DeviceClass ?? "";
            if (string.Equals(cls, "DiskDrive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "USBSTOR", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "SCSIAdapter", StringComparison.OrdinalIgnoreCase))
                return 0x08;
            if (string.Equals(cls, "Camera", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "Image", StringComparison.OrdinalIgnoreCase))
                return 0x0E;
            if (string.Equals(cls, "MEDIA", StringComparison.OrdinalIgnoreCase))
                return 0x01;
            if (string.Equals(cls, "Bluetooth", StringComparison.OrdinalIgnoreCase))
                return 0xE0;
            return 0;
        }

        private static bool DetectStorage(UsbPort port, PnpDevice parent, List<PnpDevice> children)
        {
            if (port.DeviceClass == 0x08) return true;
            if (parent != null && InferClassFromPnp(parent) == 0x08) return true;
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (InferClassFromPnp(children[i]) == 0x08) return true;
                }
            }
            string text = ((port.Device ?? "") + " " + (port.ProductName ?? "")).ToLowerInvariant();
            for (int i = 0; i < StorageKeywords.Length; i++)
            {
                if (text.IndexOf(StorageKeywords[i], StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static bool DetectWireless24GReceiver(UsbPort port, bool isHub)
        {
            if (isHub || port.DeviceClass == 0x09 || port.DeviceClass == 0xE0 ||
                port.DeviceClass == 0x08 || port.DeviceClass == 0x0E)
                return false;

            string text = ((port.Device ?? "") + " " + (port.ProductName ?? "") + " " + (port.Manufacturer ?? "")).ToLowerInvariant();
            if (text.Trim().Length == 0) return false;

            // Explicitly exclude infrared (IR) receivers
            if (InfraredWord.IsMatch(text)) return false;
            for (int i = 0; i < InfraredExcludeTokens.Length; i++)
            {
                if (text.IndexOf(InfraredExcludeTokens[i], StringComparison.Ordinal) >= 0) return false;
            }

            // Strong explicit 2.4GHz / proprietary wireless receiver signatures
            for (int i = 0; i < StrongWireless24GKeywords.Length; i++)
            {
                if (text.IndexOf(StrongWireless24GKeywords[i], StringComparison.Ordinal) >= 0) return true;
            }

            // Exclude Bluetooth-only devices unless matched by explicit 2.4GHz signature above
            if (text.IndexOf("bluetooth", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("蓝牙", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            // Require BOTH a receiver/dongle token AND wireless/peripheral/brand evidence (never bare "receiver"/"dongle")
            bool hasReceiverToken = false;
            for (int i = 0; i < GenericReceiverTokens.Length; i++)
            {
                if (text.IndexOf(GenericReceiverTokens[i], StringComparison.Ordinal) >= 0)
                {
                    hasReceiverToken = true;
                    break;
                }
            }
            if (!hasReceiverToken) return false;

            for (int i = 0; i < WirelessContextTokens.Length; i++)
            {
                if (text.IndexOf(WirelessContextTokens[i], StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static bool IsGenericDeviceName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            for (int i = 0; i < GenericDeviceNames.Length; i++)
            {
                if (string.Equals(name, GenericDeviceNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsMeaningfulName(string name)
        {
            return !string.IsNullOrEmpty(name) && !IsGenericDeviceName(name);
        }

        private static bool IsMeaningfulManufacturer(string mfg)
        {
            if (string.IsNullOrEmpty(mfg)) return false;
            if (mfg.StartsWith("(", StringComparison.Ordinal) && mfg.EndsWith(")", StringComparison.Ordinal))
                return false;
            if (string.Equals(mfg, "Generic", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mfg, "WinUsb Device", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mfg, "标准系统设备", StringComparison.Ordinal))
                return false;
            return true;
        }

        private static string NormalizeHubPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string trimmed = path.Trim();
            if (trimmed.StartsWith("\\\\?\\", StringComparison.Ordinal))
                trimmed = trimmed.Substring(4);
            return trimmed;
        }

        private static string SanitizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\0') break;
                if (ch == '\u00B7') ch = ' ';
                if (ch >= 0x20 || ch == '\t') sb.Append(ch);
            }
            return sb.ToString().Trim();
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

        private sealed class CachedStringDescriptors
        {
            public string Product;
            public string Manufacturer;
        }

        private static readonly object StringDescCacheLock = new object();
        private static readonly Dictionary<string, CachedStringDescriptors> StringDescCache =
            new Dictionary<string, CachedStringDescriptors>(StringComparer.OrdinalIgnoreCase);

        private static List<PnpDevice> ReadPnpDevices()
        {
            var devices = new List<PnpDevice>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, 6);
            if (set == new IntPtr(-1)) return devices;
            try
            {
                var idBuilder = new StringBuilder(512);
                var propBuf = new byte[2048];
                for (uint index = 0; ; index++)
                {
                    var data = new DeviceData { Size = (uint)Marshal.SizeOf(typeof(DeviceData)) };
                    if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
                    idBuilder.Length = 0;
                    if (!SetupDiGetDeviceInstanceId(set, ref data, idBuilder, idBuilder.Capacity, IntPtr.Zero)) continue;
                    string id = idBuilder.ToString();
                    string friendly = SanitizeText(Property(set, ref data, 12, propBuf));
                    string desc = SanitizeText(Property(set, ref data, 0, propBuf));
                    string busDesc = SanitizeText(BusReportedDeviceDesc(set, ref data, propBuf));
                    string mfg = SanitizeText(Property(set, ref data, 11, propBuf));
                    string devClass = SanitizeText(Property(set, ref data, 7, propBuf));
                    Match vp = VendorProduct.Match(id);
                    string vidPid = vp.Success
                        ? (vp.Groups[1].Value.ToUpperInvariant() + ":" + vp.Groups[2].Value.ToUpperInvariant())
                        : "";

                    devices.Add(new PnpDevice
                    {
                        Id = id,
                        VidPid = vidPid,
                        Name = !string.IsNullOrEmpty(friendly) ? friendly : (!string.IsNullOrEmpty(desc) ? desc : "USB 设备"),
                        FriendlyName = friendly,
                        DeviceDesc = desc,
                        BusReportedDesc = busDesc,
                        Manufacturer = mfg,
                        DeviceClass = devClass,
                        CompatibleIds = MultiProperty(set, ref data, 2, propBuf),
                        DriverKey = Property(set, ref data, 9, propBuf),
                        Location = Property(set, ref data, 13, propBuf) ?? "",
                        Path = Property(set, ref data, 35, propBuf)
                    });
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return devices;
        }

        private static string DeviceName(IntPtr set, ref DeviceData data)
        {
            var buf = new byte[2048];
            return Property(set, ref data, 12, buf) ?? Property(set, ref data, 0, buf) ?? "USB 设备";
        }

        private static string BusReportedDeviceDesc(IntPtr set, ref DeviceData data, byte[] bytes)
        {
            uint propType, required;
            DevPropKey key = KeyBusReportedDeviceDesc;
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out propType, bytes, (uint)bytes.Length, out required, 0))
                return null;
            if (required < 2) return null;
            int len = Math.Min((int)required, bytes.Length) & ~1;
            string value = Encoding.Unicode.GetString(bytes, 0, len).Split('\0')[0].Trim();
            return value.Length == 0 ? null : value;
        }

        private static string Property(IntPtr set, ref DeviceData data, uint property)
        {
            return Property(set, ref data, property, new byte[2048]);
        }

        private static string Property(IntPtr set, ref DeviceData data, uint property, byte[] bytes)
        {
            uint type, used;
            if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out type, bytes, (uint)bytes.Length, out used))
                return null;
            int len = Math.Min((int)used, bytes.Length) & ~1;
            if (len <= 0) return null;
            string value = Encoding.Unicode.GetString(bytes, 0, len).Split('\0')[0].Trim();
            return value.Length == 0 ? null : value;
        }

        private static List<string> MultiProperty(IntPtr set, ref DeviceData data, uint property, byte[] bytes)
        {
            var list = new List<string>();
            uint type, used;
            if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out type, bytes, (uint)bytes.Length, out used))
                return list;
            int len = Math.Min((int)used, bytes.Length) & ~1;
            if (len <= 0) return list;
            string[] parts = Encoding.Unicode.GetString(bytes, 0, len).Split('\0');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length > 0) list.Add(part);
            }
            return list;
        }

        private sealed class PortMeta
        {
            public UsbPort Port;
            public string NormalizedHubPath;
            public string CompanionHubPath;
            public int ConnectionStatus;
            public bool DeviceIsHub;
            public bool IsSuperSpeed;
            public bool IsSuperSpeedCapable;
            public int EffectiveSpeedCode;
            public bool IsStorage;
            public bool IsWireless24GReceiver;
        }

        private sealed class PnpDevice
        {
            public string Id, VidPid, Name, FriendlyName, DeviceDesc, BusReportedDesc, Manufacturer, DeviceClass;
            public string DriverKey, Location, Path;
            public List<string> CompatibleIds;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevPropKey
        {
            public Guid FmtId;
            public uint Pid;
        }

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
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DeviceData data, ref DevPropKey key,
            out uint propertyType, [Out] byte[] buffer, uint size, out uint requiredSize, uint flags);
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
