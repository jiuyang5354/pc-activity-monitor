using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace PcActivityMonitor
{
    internal enum MonitorMetricId
    {
        CpuUsage = 0,
        CpuFreq = 1,
        CpuTemp = 2,
        CpuPower = 3,
        GpuUsage = 4,
        GpuTemp = 5,
        GpuPower = 6,
        GpuVram = 7,
        GpuFan = 8,
        MemUsage = 9,
        NetDown = 10,
        NetUp = 11,
        DiskTemp = 12,
        Battery = 13,
        UsbCount = 14,
        FanRpm = 15,
        BtPrimaryBattery = 16
    }

    internal enum MetricSeverity
    {
        Normal = 0,
        Warning = 1,
        Critical = 2
    }

    internal sealed class MetricDefinition
    {
        public MonitorMetricId Id;
        public string DisplayName;
        public string ShortLabel;
        public string Unit;
        public bool Alertable;
        public bool LowerIsWorse;
        public double DefaultWarning;
        public double DefaultCritical;
        public double MinThreshold;
        public double MaxThreshold;
    }

    internal sealed class MetricReading
    {
        public MonitorMetricId Id;
        public string Label;
        public string ShortLabel;
        public string ValueText;
        public string CompactValueText;
        public double? NumericValue;
        public MetricSeverity Severity;
        public bool HasValue;
    }

    internal sealed class MonitorTelemetryFrame
    {
        public ActivitySnapshot Activity;
        public SystemHardwareSnapshot Hardware;
        public HardwareSensorSnapshot Sensors;
        public BluetoothSnapshot Bluetooth;
        public int ConnectedUsb;
        public int TotalUsb;
        public bool Paused;
        public string AwakeLabel;
        public IList<double> CpuHistory;

        public double? CpuPercent { get { return Activity != null ? Activity.Cpu : (double?)null; } }
        public double? MemPercent { get { return Activity != null ? Activity.Memory : (double?)null; } }
        public double DownBps { get { return Hardware != null && Hardware.TotalDownloadBps > 0 ? Hardware.TotalDownloadBps : 0.0; } }
        public double UpBps { get { return Hardware != null && Hardware.TotalUploadBps > 0 ? Hardware.TotalUploadBps : 0.0; } }

        public int? BatteryPercent
        {
            get
            {
                if (Hardware != null && Hardware.Power != null && Hardware.Power.HasBattery)
                    return Hardware.Power.Percent;
                if (Activity != null && Activity.HasBattery)
                    return Activity.BatteryPercent;
                return null;
            }
        }

        public bool BatteryCharging
        {
            get
            {
                if (Hardware != null && Hardware.Power != null && Hardware.Power.HasBattery)
                    return Hardware.Power.IsCharging;
                return Activity != null && Activity.BatteryCharging;
            }
        }

        public bool HasBattery
        {
            get
            {
                if (Hardware != null && Hardware.Power != null) return Hardware.Power.HasBattery;
                return Activity != null && Activity.HasBattery;
            }
        }
    }

    internal static class MonitorMetricCatalog
    {
        private static readonly string[] RateUnits = { "B/s", "KB/s", "MB/s", "GB/s", "TB/s" };
        private static readonly string[] CompactRateUnits = { "B", "K", "M", "G", "T" };

        private static readonly MetricDefinition[] AllDefinitions = new MetricDefinition[]
        {
            new MetricDefinition { Id = MonitorMetricId.CpuUsage, DisplayName = "CPU 占用", ShortLabel = "CPU", Unit = "%", Alertable = true, DefaultWarning = 80, DefaultCritical = 95, MinThreshold = 10, MaxThreshold = 100 },
            new MetricDefinition { Id = MonitorMetricId.CpuFreq, DisplayName = "CPU 频率", ShortLabel = "FREQ", Unit = "GHz", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.CpuTemp, DisplayName = "CPU 温度", ShortLabel = "CPU℃", Unit = "°C", Alertable = true, DefaultWarning = 80, DefaultCritical = 92, MinThreshold = 40, MaxThreshold = 115 },
            new MetricDefinition { Id = MonitorMetricId.CpuPower, DisplayName = "CPU 功耗", ShortLabel = "CPUW", Unit = "W", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.GpuUsage, DisplayName = "GPU 占用", ShortLabel = "GPU", Unit = "%", Alertable = true, DefaultWarning = 85, DefaultCritical = 98, MinThreshold = 10, MaxThreshold = 100 },
            new MetricDefinition { Id = MonitorMetricId.GpuTemp, DisplayName = "GPU 温度", ShortLabel = "GPU℃", Unit = "°C", Alertable = true, DefaultWarning = 78, DefaultCritical = 90, MinThreshold = 40, MaxThreshold = 110 },
            new MetricDefinition { Id = MonitorMetricId.GpuPower, DisplayName = "GPU 功耗", ShortLabel = "GPUW", Unit = "W", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.GpuVram, DisplayName = "显存占用", ShortLabel = "VRAM", Unit = "%", Alertable = true, DefaultWarning = 85, DefaultCritical = 95, MinThreshold = 20, MaxThreshold = 100 },
            new MetricDefinition { Id = MonitorMetricId.GpuFan, DisplayName = "GPU 风扇", ShortLabel = "FAN", Unit = "%", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.MemUsage, DisplayName = "内存占用", ShortLabel = "MEM", Unit = "%", Alertable = true, DefaultWarning = 82, DefaultCritical = 94, MinThreshold = 20, MaxThreshold = 100 },
            new MetricDefinition { Id = MonitorMetricId.NetDown, DisplayName = "下行网速", ShortLabel = "↓", Unit = "B/s", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.NetUp, DisplayName = "上行网速", ShortLabel = "↑", Unit = "B/s", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.DiskTemp, DisplayName = "硬盘温度", ShortLabel = "SSD℃", Unit = "°C", Alertable = true, DefaultWarning = 60, DefaultCritical = 72, MinThreshold = 35, MaxThreshold = 95 },
            new MetricDefinition { Id = MonitorMetricId.Battery, DisplayName = "电池电量", ShortLabel = "BAT", Unit = "%", Alertable = true, LowerIsWorse = true, DefaultWarning = 20, DefaultCritical = 10, MinThreshold = 5, MaxThreshold = 60 },
            new MetricDefinition { Id = MonitorMetricId.UsbCount, DisplayName = "USB 外设", ShortLabel = "USB", Unit = "个", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.FanRpm, DisplayName = "主板风扇", ShortLabel = "RPM", Unit = "RPM", Alertable = false },
            new MetricDefinition { Id = MonitorMetricId.BtPrimaryBattery, DisplayName = "蓝牙外设电量", ShortLabel = "BT", Unit = "%", Alertable = true, LowerIsWorse = true, DefaultWarning = 20, DefaultCritical = 10, MinThreshold = 5, MaxThreshold = 50 }
        };

        private static readonly Dictionary<MonitorMetricId, MetricDefinition> ById = BuildLookup();

        private static Dictionary<MonitorMetricId, MetricDefinition> BuildLookup()
        {
            var dict = new Dictionary<MonitorMetricId, MetricDefinition>();
            for (int i = 0; i < AllDefinitions.Length; i++)
                dict[AllDefinitions[i].Id] = AllDefinitions[i];
            return dict;
        }

        public static MetricDefinition[] GetAll()
        {
            return AllDefinitions;
        }

        public static MetricDefinition GetDefinition(MonitorMetricId id)
        {
            MetricDefinition def;
            if (ById.TryGetValue(id, out def)) return def;
            return AllDefinitions[0];
        }

        public static bool TryParseId(string name, out MonitorMetricId id)
        {
            id = MonitorMetricId.CpuUsage;
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                id = (MonitorMetricId)Enum.Parse(typeof(MonitorMetricId), name.Trim(), true);
                return ById.ContainsKey(id);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static MetricReading Evaluate(MonitorMetricId id, MonitorTelemetryFrame frame, AlertPolicy policy)
        {
            MetricDefinition def = GetDefinition(id);
            double? numeric = ExtractNumericValue(id, frame);
            bool hasVal = numeric.HasValue && Valid(numeric.Value);

            string label = def.DisplayName;
            string shortLabel = def.ShortLabel;
            if (id == MonitorMetricId.Battery && frame != null && frame.BatteryCharging && frame.BatteryPercent.HasValue)
            {
                label = "电量 | 充电";
                shortLabel = "BAT⚡";
            }
            else if (id == MonitorMetricId.BtPrimaryBattery && frame != null && frame.Bluetooth != null)
            {
                BluetoothPeripheralInfo bt = frame.Bluetooth.GetLowestBatteryDevice();
                if (bt != null)
                {
                    label = bt.IsCharging ? (bt.Name + " ⚡") : bt.Name;
                    if (label.Length > 10) label = label.Substring(0, 9) + "…";
                    shortLabel = bt.IsCharging ? "BT⚡" : "BT";
                }
            }

            string valueText = FormatValue(id, numeric, false);
            string compactText = FormatValue(id, numeric, true);

            // Never alert on low battery while actively charging
            bool suppressAlert = (id == MonitorMetricId.Battery && frame != null && (frame.BatteryCharging || !frame.HasBattery));
            if (id == MonitorMetricId.BtPrimaryBattery && frame != null && frame.Bluetooth != null)
            {
                BluetoothPeripheralInfo bt = frame.Bluetooth.GetLowestBatteryDevice();
                if (bt == null || bt.IsCharging) suppressAlert = true;
            }
            MetricSeverity severity = (policy != null && !suppressAlert && hasVal)
                ? policy.EvaluateSeverity(id, numeric)
                : MetricSeverity.Normal;

            return new MetricReading
            {
                Id = id,
                Label = label,
                ShortLabel = shortLabel,
                ValueText = valueText,
                CompactValueText = compactText,
                NumericValue = numeric,
                Severity = severity,
                HasValue = hasVal
            };
        }

        public static double? ExtractNumericValue(MonitorMetricId id, MonitorTelemetryFrame frame)
        {
            if (frame == null) return null;
            HardwareSensorSnapshot s = frame.Sensors;
            switch (id)
            {
                case MonitorMetricId.CpuUsage: return frame.CpuPercent;
                case MonitorMetricId.CpuFreq: return s != null ? s.CpuFreqGhz : (double?)null;
                case MonitorMetricId.CpuTemp: return s != null ? s.CpuTempC : (double?)null;
                case MonitorMetricId.CpuPower: return s != null ? s.CpuPowerWatts : (double?)null;
                case MonitorMetricId.GpuUsage:
                    if (s != null && s.GpuUsagePercent.HasValue) return s.GpuUsagePercent;
                    return frame.Activity != null ? frame.Activity.GpuPercent : (double?)null;
                case MonitorMetricId.GpuTemp: return s != null ? s.GpuTempC : (double?)null;
                case MonitorMetricId.GpuPower: return s != null ? s.GpuPowerWatts : (double?)null;
                case MonitorMetricId.GpuVram: return s != null ? s.GpuVramPercent : (double?)null;
                case MonitorMetricId.GpuFan: return s != null && s.GpuFanPercent.HasValue ? (double?)s.GpuFanPercent.Value : null;
                case MonitorMetricId.MemUsage: return frame.MemPercent;
                case MonitorMetricId.NetDown: return frame.DownBps;
                case MonitorMetricId.NetUp: return frame.UpBps;
                case MonitorMetricId.DiskTemp: return s != null ? s.DiskTempC : (double?)null;
                case MonitorMetricId.Battery: return frame.BatteryPercent.HasValue ? (double?)frame.BatteryPercent.Value : null;
                case MonitorMetricId.UsbCount: return (double)Math.Max(0, frame.ConnectedUsb);
                case MonitorMetricId.FanRpm: return s != null && s.SystemFanRpm.HasValue ? (double?)s.SystemFanRpm.Value : null;
                case MonitorMetricId.BtPrimaryBattery:
                    if (frame.Bluetooth != null)
                    {
                        BluetoothPeripheralInfo bt = frame.Bluetooth.GetLowestBatteryDevice();
                        if (bt != null && bt.BatteryPercent.HasValue) return (double)bt.BatteryPercent.Value;
                    }
                    return null;
                default: return null;
            }
        }

        public static string FormatValue(MonitorMetricId id, double? value, bool compact)
        {
            if (!value.HasValue || !Valid(value.Value)) return "—";
            double v = value.Value;
            switch (id)
            {
                case MonitorMetricId.CpuUsage:
                case MonitorMetricId.GpuUsage:
                case MonitorMetricId.GpuVram:
                case MonitorMetricId.GpuFan:
                case MonitorMetricId.MemUsage:
                case MonitorMetricId.Battery:
                case MonitorMetricId.BtPrimaryBattery:
                    return Math.Max(0.0, Math.Min(100.0, v)).ToString("0", CultureInfo.InvariantCulture) + "%";
                case MonitorMetricId.CpuFreq:
                    return v.ToString("0.00", CultureInfo.InvariantCulture) + (compact ? "G" : " GHz");
                case MonitorMetricId.CpuTemp:
                case MonitorMetricId.GpuTemp:
                case MonitorMetricId.DiskTemp:
                    return v.ToString("0", CultureInfo.InvariantCulture) + "°C";
                case MonitorMetricId.CpuPower:
                case MonitorMetricId.GpuPower:
                    return v.ToString(v >= 100.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + "W";
                case MonitorMetricId.NetDown:
                case MonitorMetricId.NetUp:
                    return compact ? FormatCompactRate(v) : FormatRate(v);
                case MonitorMetricId.UsbCount:
                    return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
                case MonitorMetricId.FanRpm:
                    return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + (compact ? "" : " RPM");
                default:
                    return v.ToString("0.#", CultureInfo.InvariantCulture);
            }
        }

        public static Color PickSeverityColor(MetricSeverity severity, Color normalColor, bool darkBackdrop)
        {
            if (severity == MetricSeverity.Critical)
                return darkBackdrop ? Color.FromArgb(252, 129, 129) : Color.FromArgb(220, 38, 38);
            if (severity == MetricSeverity.Warning)
                return darkBackdrop ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6);
            return normalColor;
        }

        public static string FormatRate(double value)
        {
            if (!Valid(value) || value < 0.0) return "—";
            int unit = 0;
            while (value >= 1000.0 && unit < RateUnits.Length - 1) { value /= 1000.0; unit++; }
            return value.ToString(unit == 0 || value >= 100.0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + RateUnits[unit];
        }

        public static string FormatCompactRate(double value)
        {
            if (!Valid(value) || value < 0.0) return "—";
            int unit = 0;
            while (value >= 1000.0 && unit < CompactRateUnits.Length - 1) { value /= 1000.0; unit++; }
            return value.ToString(unit == 0 || value >= 100.0 ? "0" : "0.#", CultureInfo.InvariantCulture) + CompactRateUnits[unit];
        }

        private static bool Valid(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }
    }
}
