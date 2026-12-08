using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PcActivityMonitor
{
    internal enum DesktopWidgetMode
    {
        Off = 0,
        FloatingIsland = 1,
        TaskbarBar = 2,
        Both = 3
    }

    internal sealed class HudDisplayConfig
    {
        public DesktopWidgetMode Mode = DesktopWidgetMode.Off;
        public DesktopWidgetMode PreferredMode = DesktopWidgetMode.FloatingIsland;

        // Floating Island customizable slots
        public MonitorMetricId HudHeroMetric = MonitorMetricId.CpuUsage;
        public MonitorMetricId HudSecondaryMetric = MonitorMetricId.MemUsage;
        public MonitorMetricId[] HudDetailMetrics = new MonitorMetricId[]
        {
            MonitorMetricId.NetDown,
            MonitorMetricId.NetUp,
            MonitorMetricId.GpuTemp,
            MonitorMetricId.Battery
        };

        // Taskbar Monitor Bar customizable slots (2..5 items)
        public List<MonitorMetricId> TaskbarMetrics = new List<MonitorMetricId>
        {
            MonitorMetricId.CpuUsage,
            MonitorMetricId.MemUsage,
            MonitorMetricId.NetDown,
            MonitorMetricId.GpuTemp
        };

        public bool TaskbarTwoLine = true;
        public bool TaskbarAutoHideFullscreen = true;
        public int TaskbarOffsetX;

        public bool WantsFloatingIsland
        {
            get { return Mode == DesktopWidgetMode.FloatingIsland || Mode == DesktopWidgetMode.Both; }
        }

        public bool WantsTaskbarBar
        {
            get { return Mode == DesktopWidgetMode.TaskbarBar || Mode == DesktopWidgetMode.Both; }
        }

        public static HudDisplayConfig CreateDefault()
        {
            return new HudDisplayConfig();
        }

        public HudDisplayConfig Clone()
        {
            var copy = new HudDisplayConfig
            {
                Mode = Mode,
                PreferredMode = PreferredMode,
                HudHeroMetric = HudHeroMetric,
                HudSecondaryMetric = HudSecondaryMetric,
                HudDetailMetrics = (MonitorMetricId[])HudDetailMetrics.Clone(),
                TaskbarMetrics = new List<MonitorMetricId>(TaskbarMetrics),
                TaskbarTwoLine = TaskbarTwoLine,
                TaskbarAutoHideFullscreen = TaskbarAutoHideFullscreen,
                TaskbarOffsetX = TaskbarOffsetX
            };
            copy.Normalize();
            return copy;
        }

        public void Normalize()
        {
            if (PreferredMode == DesktopWidgetMode.Off)
                PreferredMode = DesktopWidgetMode.FloatingIsland;

            if (HudDetailMetrics == null || HudDetailMetrics.Length != 4)
            {
                HudDetailMetrics = new MonitorMetricId[]
                {
                    MonitorMetricId.NetDown,
                    MonitorMetricId.NetUp,
                    MonitorMetricId.GpuTemp,
                    MonitorMetricId.Battery
                };
            }

            if (TaskbarMetrics == null || TaskbarMetrics.Count == 0)
            {
                TaskbarMetrics = new List<MonitorMetricId>
                {
                    MonitorMetricId.CpuUsage,
                    MonitorMetricId.MemUsage,
                    MonitorMetricId.NetDown,
                    MonitorMetricId.GpuTemp
                };
            }
            else if (TaskbarMetrics.Count > 5)
            {
                TaskbarMetrics.RemoveRange(5, TaskbarMetrics.Count - 5);
            }

            if (TaskbarOffsetX < -2400) TaskbarOffsetX = -2400;
            if (TaskbarOffsetX > 2400) TaskbarOffsetX = 2400;
        }

        private static string GetSettingsPath()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                    return Path.Combine(Path.Combine(local, "Kora"), "hud_display.ini");
            }
            catch (Exception) { }
            return Path.Combine(Program.GetAppDataDirectory(), "hud_display.ini");
        }

        public static HudDisplayConfig LoadFromDisk()
        {
            HudDisplayConfig cfg = CreateDefault();
            try
            {
                string path = GetSettingsPath();
                if (!File.Exists(path)) return cfg;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    bool bVal;
                    int iVal;
                    MonitorMetricId mId;

                    if (key == "Mode")
                    {
                        cfg.Mode = ParseMode(val, cfg.Mode);
                    }
                    else if (key == "PreferredMode")
                    {
                        DesktopWidgetMode pm = ParseMode(val, DesktopWidgetMode.FloatingIsland);
                        if (pm != DesktopWidgetMode.Off) cfg.PreferredMode = pm;
                    }
                    else if (key == "HudHeroMetric" && MonitorMetricCatalog.TryParseId(val, out mId))
                    {
                        cfg.HudHeroMetric = mId;
                    }
                    else if (key == "HudSecondaryMetric" && MonitorMetricCatalog.TryParseId(val, out mId))
                    {
                        cfg.HudSecondaryMetric = mId;
                    }
                    else if (key == "HudDetailMetrics")
                    {
                        string[] parts = val.Split(',');
                        if (parts.Length >= 4)
                        {
                            MonitorMetricId[] parsed = new MonitorMetricId[4];
                            bool allOk = true;
                            for (int k = 0; k < 4; k++)
                            {
                                if (!MonitorMetricCatalog.TryParseId(parts[k], out parsed[k]))
                                {
                                    allOk = false;
                                    break;
                                }
                            }
                            if (allOk) cfg.HudDetailMetrics = parsed;
                        }
                    }
                    else if (key == "TaskbarMetrics")
                    {
                        string[] parts = val.Split(',');
                        var list = new List<MonitorMetricId>();
                        for (int k = 0; k < parts.Length && list.Count < 5; k++)
                        {
                            MonitorMetricId item;
                            if (MonitorMetricCatalog.TryParseId(parts[k], out item) && !list.Contains(item))
                                list.Add(item);
                        }
                        if (list.Count > 0) cfg.TaskbarMetrics = list;
                    }
                    else if (key == "TaskbarTwoLine" && bool.TryParse(val, out bVal))
                    {
                        cfg.TaskbarTwoLine = bVal;
                    }
                    else if (key == "TaskbarAutoHideFullscreen" && bool.TryParse(val, out bVal))
                    {
                        cfg.TaskbarAutoHideFullscreen = bVal;
                    }
                    else if (key == "TaskbarOffsetX" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal))
                    {
                        cfg.TaskbarOffsetX = iVal;
                    }
                }
                cfg.Normalize();
            }
            catch (Exception) { }
            return cfg;
        }

        public void SaveToDisk()
        {
            try
            {
                Normalize();
                string path = GetSettingsPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("Mode=" + Mode.ToString());
                sb.AppendLine("PreferredMode=" + PreferredMode.ToString());
                sb.AppendLine("HudHeroMetric=" + HudHeroMetric.ToString());
                sb.AppendLine("HudSecondaryMetric=" + HudSecondaryMetric.ToString());
                sb.Append("HudDetailMetrics=");
                for (int i = 0; i < HudDetailMetrics.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(HudDetailMetrics[i].ToString());
                }
                sb.AppendLine();
                sb.Append("TaskbarMetrics=");
                for (int i = 0; i < TaskbarMetrics.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(TaskbarMetrics[i].ToString());
                }
                sb.AppendLine();
                sb.AppendLine("TaskbarTwoLine=" + TaskbarTwoLine.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("TaskbarAutoHideFullscreen=" + TaskbarAutoHideFullscreen.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("TaskbarOffsetX=" + TaskbarOffsetX.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        private static DesktopWidgetMode ParseMode(string text, DesktopWidgetMode fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            try
            {
                return (DesktopWidgetMode)Enum.Parse(typeof(DesktopWidgetMode), text.Trim(), true);
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}
