using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PcActivityMonitor
{
    internal sealed class BluetoothPeripheralInfo
    {
        public string Key;
        public string ContainerId;
        public string Name;
        public string InstanceId;
        public string ConnectionType; // "蓝牙 BLE" or "蓝牙"
        public int? BatteryPercent;
        public bool IsCharging;
        public bool IsConnected;

        public UsbPort ToDisplayPort()
        {
            bool lowBat = BatteryPercent.HasValue && BatteryPercent.Value <= 20 && !IsCharging;
            string hint = "";
            if (lowBat)
            {
                hint = BatteryPercent.Value <= 10
                    ? ("蓝牙外设电量严重偏低（" + BatteryPercent.Value + "%），建议立即充电。")
                    : ("蓝牙外设电量偏低（" + BatteryPercent.Value + "%），请注意及时充电。");
            }

            string speedText = BatteryPercent.HasValue
                ? ((IsCharging ? "充电中 " : "电量 ") + BatteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%")
                : (string.IsNullOrEmpty(ConnectionType) ? "蓝牙已连接" : ConnectionType);

            return new UsbPort
            {
                Key = Key,
                Hub = string.IsNullOrEmpty(ConnectionType) ? "蓝牙无线" : ConnectionType,
                Number = 0,
                HubIndex = 0,
                Connected = IsConnected,
                Status = IsConnected ? "已连接" : "未连接",
                Device = string.IsNullOrEmpty(Name) ? "蓝牙外设" : Name,
                ProductName = Name ?? "",
                Speed = speedText,
                HardwareId = ContainerId ?? "",
                InstanceId = InstanceId ?? "",
                Location = string.IsNullOrEmpty(ConnectionType) ? "蓝牙无线" : ConnectionType,
                DeviceClass = 0xE0, // Wireless fallback if name doesn't match Mouse/Keyboard/Audio
                HasWarning = lowBat,
                DiagnosticHint = hint,
                IsBluetooth = true,
                BatteryPercent = BatteryPercent,
                IsCharging = IsCharging,
                ConnectionType = string.IsNullOrEmpty(ConnectionType) ? "蓝牙" : ConnectionType
            };
        }
    }

    internal sealed class BluetoothSnapshot
    {
        public DateTime CapturedAt = DateTime.Now;
        public readonly List<BluetoothPeripheralInfo> Devices = new List<BluetoothPeripheralInfo>();

        public BluetoothPeripheralInfo GetLowestBatteryDevice()
        {
            return GetLowestBatteryDevice(false);
        }

        public BluetoothPeripheralInfo GetLowestDischargingBatteryDevice()
        {
            return GetLowestBatteryDevice(true);
        }

        public BluetoothPeripheralInfo GetLowestBatteryDevice(bool excludeCharging)
        {
            BluetoothPeripheralInfo lowest = null;
            for (int i = 0; i < Devices.Count; i++)
            {
                BluetoothPeripheralInfo d = Devices[i];
                if (d == null || !d.IsConnected || !d.BatteryPercent.HasValue) continue;
                if (excludeCharging && d.IsCharging) continue;
                if (lowest == null || d.BatteryPercent.Value < lowest.BatteryPercent.Value)
                    lowest = d;
            }
            return lowest;
        }
    }

    /// <summary>
    /// Zero-driver user-mode Bluetooth peripheral &amp; battery sampler.
    /// Enumerates present Bluetooth PnP nodes (BTHENUM / BTHLE / BTHLEDEVICE), merges sibling
    /// service nodes (HFP / A2DP / GATT Battery / HID) by DEVPKEY_Device_ContainerId, and reads
    /// Windows native DEVPKEY_Bluetooth_Battery ({104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2).
    /// </summary>
    internal static class BluetoothBatterySampler
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DEVPROP_TYPE_BYTE = 0x00000003;
        private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
        private const uint DEVPROP_TYPE_GUID = 0x0000000D;
        private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
        private const uint DEVPROP_TYPE_STRING = 0x00000012;

        private static readonly DEVPROPKEY KeyFriendlyName = new DEVPROPKEY { FmtId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
        private static readonly DEVPROPKEY KeyDeviceDesc = new DEVPROPKEY { FmtId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 2 };
        private static readonly DEVPROPKEY KeyContainerId = new DEVPROPKEY { FmtId = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Pid = 2 };
        private static readonly DEVPROPKEY KeyIsConnected = new DEVPROPKEY { FmtId = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), Pid = 15 };
        private static readonly DEVPROPKEY KeyBtBattery = new DEVPROPKEY { FmtId = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), Pid = 2 };
        // Windows 10/11 optional battery charging state key exposed on some HFP/BLE devices
        private static readonly DEVPROPKEY KeyBtBatteryStatus = new DEVPROPKEY { FmtId = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), Pid = 3 };

        private sealed class MergedBucket
        {
            public string ContainerId;
            public string BestName;
            public int BestNameScore;
            public string InstanceId;
            public bool IsBle;
            public bool AnyConnected;
            public int? BatteryPercent;
            public bool IsCharging;
        }

        private static readonly string[] BtEnumerators = new string[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" };
        private static readonly string[] CleanupSuffixes = new string[]
        {
            " Hands-Free AG", " Hands-Free", " Stereo", " Avrcp Transport",
            " 免提", " 立体声"
        };

        public static BluetoothSnapshot Capture()
        {
            var snap = new BluetoothSnapshot { CapturedAt = DateTime.Now };
            try
            {
                var buckets = new Dictionary<string, MergedBucket>(StringComparer.OrdinalIgnoreCase);
                var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                var idBuf = new StringBuilder(512);

                for (int e = 0; e < BtEnumerators.Length; e++)
                {
                    IntPtr devInfo = IntPtr.Zero;
                    try
                    {
                        devInfo = SetupDiGetClassDevsW(IntPtr.Zero, BtEnumerators[e], IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
                        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1)) continue;

                        for (uint index = 0; SetupDiEnumDeviceInfo(devInfo, index, ref devData); index++)
                        {
                            idBuf.Length = 0;
                            uint reqLen;
                            if (!SetupDiGetDeviceInstanceIdW(devInfo, ref devData, idBuf, (uint)idBuf.Capacity, out reqLen))
                                continue;

                            string instId = idBuf.ToString();
                            if (string.IsNullOrEmpty(instId)) continue;

                            bool isBthLe = e > 0;

                            // Ignore local Bluetooth adapter/service root enumerators (DEV_... or BTHLE\DEV_... are actual remotes)
                            if (instId.IndexOf("LOCALBLUETOOTH", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                            string containerKey = ReadGuidProperty(devInfo, ref devData, KeyContainerId);
                            if (string.IsNullOrEmpty(containerKey) || containerKey == "00000000-0000-0000-0000-000000000000")
                                continue;

                            string friendly = ReadStringProperty(devInfo, ref devData, KeyFriendlyName);
                            string desc = ReadStringProperty(devInfo, ref devData, KeyDeviceDesc);
                            int? bat = ReadByteBatteryProperty(devInfo, ref devData, KeyBtBattery);
                            bool? connFlag = ReadBoolProperty(devInfo, ref devData, KeyIsConnected);
                            bool charging = ReadChargingProperty(devInfo, ref devData, KeyBtBatteryStatus);

                            MergedBucket bucket;
                            if (!buckets.TryGetValue(containerKey, out bucket))
                            {
                                bucket = new MergedBucket { ContainerId = containerKey, InstanceId = instId };
                                buckets[containerKey] = bucket;
                            }

                            if (isBthLe) bucket.IsBle = true;
                            if (connFlag.HasValue && connFlag.Value)
                            {
                                bucket.AnyConnected = true;
                            }
                            if (bat.HasValue)
                            {
                                bucket.BatteryPercent = bat.Value;
                                // On Windows 10/11, present BTHENUM/BTHLE service nodes often leave
                                // DEVPKEY_Device_IsConnected=false even while actively connected and
                                // reporting live DEVPKEY_Bluetooth_Battery.
                                bucket.AnyConnected = true;
                            }
                            if (charging) bucket.IsCharging = true;

                            TryPickBetterName(bucket, friendly, instId, true);
                            TryPickBetterName(bucket, desc, instId, false);
                        }
                    }
                    finally
                    {
                        if (devInfo != IntPtr.Zero && devInfo != new IntPtr(-1))
                        {
                            try { SetupDiDestroyDeviceInfoList(devInfo); } catch (Exception) { }
                        }
                    }
                }

                foreach (MergedBucket b in buckets.Values)
                {
                    if (!b.AnyConnected) continue;
                    string cleanName = CleanPeripheralName(b.BestName);
                    if (string.IsNullOrEmpty(cleanName) || IsGenericServiceNoise(cleanName)) continue;

                    snap.Devices.Add(new BluetoothPeripheralInfo
                    {
                        Key = "BT:" + b.ContainerId,
                        ContainerId = b.ContainerId,
                        Name = cleanName,
                        InstanceId = b.InstanceId,
                        ConnectionType = b.IsBle ? "蓝牙 BLE" : "蓝牙",
                        BatteryPercent = b.BatteryPercent,
                        IsCharging = b.IsCharging,
                        IsConnected = true
                    });
                }

                // Sort: devices with battery readings first (lowest battery first for immediate visibility), then by name
                snap.Devices.Sort(delegate(BluetoothPeripheralInfo a, BluetoothPeripheralInfo b)
                {
                    if (a.BatteryPercent.HasValue != b.BatteryPercent.HasValue)
                        return a.BatteryPercent.HasValue ? -1 : 1;
                    if (a.BatteryPercent.HasValue && b.BatteryPercent.HasValue && a.BatteryPercent.Value != b.BatteryPercent.Value)
                        return a.BatteryPercent.Value.CompareTo(b.BatteryPercent.Value);
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                });
            }
            catch (Exception) { }
            return snap;
        }

        private static void TryPickBetterName(MergedBucket bucket, string candidate, string instId, bool isFriendly)
        {
            if (string.IsNullOrEmpty(candidate)) return;
            string cleaned = CleanPeripheralName(candidate);
            if (string.IsNullOrEmpty(cleaned)) return;

            int score = isFriendly ? 20 : 5;
            if (IsGenericServiceNoise(cleaned)) score -= 25;
            if (instId.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) >= 0) score += 15;
            if (cleaned.Length >= 3 && cleaned.Length <= 42) score += 5;

            if (string.IsNullOrEmpty(bucket.BestName) || score > bucket.BestNameScore)
            {
                bucket.BestName = cleaned;
                bucket.BestNameScore = score;
                if (instId.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) >= 0)
                    bucket.InstanceId = instId;
            }
        }

        private static string CleanPeripheralName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            for (int i = 0; i < CleanupSuffixes.Length; i++)
            {
                if (s.EndsWith(CleanupSuffixes[i], StringComparison.OrdinalIgnoreCase) && s.Length > CleanupSuffixes[i].Length + 2)
                {
                    s = s.Substring(0, s.Length - CleanupSuffixes[i].Length).Trim();
                }
            }
            return s;
        }

        private static bool IsGenericServiceNoise(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("generic attribute") ||
                   lower.Contains("generic access") ||
                   lower.Contains("bluetooth device (rfcomm") ||
                   lower.Contains("microsoft bluetooth") ||
                   lower.Contains("device information service") ||
                   lower.Contains("battery service") ||
                   lower.Contains("avrcp") ||
                   lower == "bluetooth" ||
                   lower == "蓝牙设备";
        }

        private static string ReadStringProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint propType, reqSize;
            byte[] buf = new byte[512];
            if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out propType, buf, (uint)buf.Length, out reqSize, 0))
                return null;
            if (propType != DEVPROP_TYPE_STRING || reqSize < 2) return null;
            return Encoding.Unicode.GetString(buf, 0, (int)Math.Min(reqSize, (uint)buf.Length)).TrimEnd('\0').Trim();
        }

        private static string ReadGuidProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint propType, reqSize;
            byte[] buf = new byte[16];
            if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out propType, buf, 16, out reqSize, 0))
                return null;
            if (propType != DEVPROP_TYPE_GUID || reqSize < 16) return null;
            return new Guid(buf).ToString("D");
        }

        private static int? ReadByteBatteryProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint propType, reqSize;
            byte[] buf = new byte[8];
            if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out propType, buf, (uint)buf.Length, out reqSize, 0))
                return null;
            if (propType == DEVPROP_TYPE_BYTE && reqSize >= 1)
            {
                int v = buf[0];
                if (v >= 0 && v <= 100) return v;
            }
            else if (propType == DEVPROP_TYPE_UINT32 && reqSize >= 4)
            {
                uint v = BitConverter.ToUInt32(buf, 0);
                if (v <= 100) return (int)v;
            }
            return null;
        }

        private static bool? ReadBoolProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint propType, reqSize;
            byte[] buf = new byte[4];
            if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out propType, buf, (uint)buf.Length, out reqSize, 0))
                return null;
            if (propType == DEVPROP_TYPE_BOOLEAN && reqSize >= 1)
                return buf[0] != 0;
            return null;
        }

        private static bool ReadChargingProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint propType, reqSize;
            byte[] buf = new byte[8];
            if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out propType, buf, (uint)buf.Length, out reqSize, 0))
                return false;
            // Some Windows Bluetooth drivers expose charging flag (1 = charging) as byte/uint32 on pid 3
            if (propType == DEVPROP_TYPE_BYTE && reqSize >= 1) return buf[0] == 1;
            if (propType == DEVPROP_TYPE_UINT32 && reqSize >= 4) return BitConverter.ToUInt32(buf, 0) == 1;
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid FmtId;
            public uint Pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            StringBuilder deviceInstanceId, uint deviceInstanceIdSize, out uint requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            ref DEVPROPKEY propertyKey, out uint propertyType, byte[] propertyBuffer, uint propertyBufferSize,
            out uint requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    }
}
