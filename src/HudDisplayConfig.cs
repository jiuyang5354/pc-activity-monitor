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
        Both = 3,
        TopNotch = 4,
        TopNotchAndTaskbar = 5
    }

    internal enum TopNotchStyle
    {
        Notch = 0,
        Capsule = 1,
        Indicator = 2
    }

    internal enum WidgetDensity
    {
        Compact = 0,
        Standard = 1,
        Relaxed = 2
    }

    internal enum NetRateUnitMode
    {
        Auto = 0,
        MegabytesPerSec = 1,
        MegabitsPerSec = 2
    }

    internal enum CaptureCompatMode
    {
        Auto = 0,
        AlwaysCompatible = 1,
        ForceDx11Refraction = 2
    }

    /// <summary>
    /// Detects NVIDIA ShadowPlay / NVIDIA App Overlay so Kora automatically avoids
    /// WDA_EXCLUDEFROMCAPTURE (which causes NVIDIA recording to treat the desktop as
    /// DRM-protected content and block ShadowPlay / Instant Replay recording).
    /// </summary>
    internal static class CaptureCompatDetector
    {
        private static readonly string[] RecorderProcessNames = new string[]
        {
            "NVIDIA Share",
            "NVIDIA Overlay",
            "nvsphelper64"
        };

        private static readonly object CacheLock = new object();
        private static long _lastCheckTick;
        private static bool _cachedDetected;
        private static int _refreshInFlight;

        public static bool IsShadowPlayOverlayRunning()
        {
            return IsShadowPlayOverlayRunning(false);
        }

        public static bool IsShadowPlayOverlayRunning(bool forceRefresh)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool needRefresh;
            bool cached;
            lock (CacheLock)
            {
                cached = _cachedDetected;
                needRefresh = forceRefresh || _lastCheckTick == 0 ||
                    (now - _lastCheckTick) / (double)System.Diagnostics.Stopwatch.Frequency >= 3.0;
            }

            if (!needRefresh) return cached;

            if (forceRefresh)
            {
                bool found = ProbeRecorderProcesses();
                lock (CacheLock)
                {
                    _lastCheckTick = System.Diagnostics.Stopwatch.GetTimestamp();
                    _cachedDetected = found;
                }
                return found;
            }

            if (System.Threading.Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) == 0)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        bool found = ProbeRecorderProcesses();
                        lock (CacheLock)
                        {
                            _lastCheckTick = System.Diagnostics.Stopwatch.GetTimestamp();
                            _cachedDetected = found;
                        }
                    }
                    catch (Exception) { }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref _refreshInFlight, 0);
                    }
                });
            }
            return cached;
        }

        private static bool ProbeRecorderProcesses()
        {
            System.Diagnostics.Process[] all = null;
            try
            {
                all = System.Diagnostics.Process.GetProcesses();
                if (all == null) return false;
                for (int i = 0; i < all.Length; i++)
                {
                    System.Diagnostics.Process p = all[i];
                    if (p == null) continue;
                    string name = null;
                    try { name = p.ProcessName; } catch (Exception) { }
                    if (string.IsNullOrEmpty(name)) continue;
                    for (int r = 0; r < RecorderProcessNames.Length; r++)
                    {
                        if (string.Equals(name, RecorderProcessNames[r], StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        try { if (all[i] != null) all[i].Dispose(); } catch (Exception) { }
                    }
                }
            }
            return false;
        }

        public static bool ShouldAvoidCaptureExclusion(HudDisplayConfig cfg)
        {
            CaptureCompatMode mode = cfg != null ? cfg.CaptureCompat : CaptureCompatMode.Auto;
            if (mode == CaptureCompatMode.AlwaysCompatible) return true;
            if (mode == CaptureCompatMode.ForceDx11Refraction) return false;
            return IsShadowPlayOverlayRunning();
        }
    }

    internal sealed class HudDisplayConfig
    {
        public DesktopWidgetMode Mode = DesktopWidgetMode.Off;
        public DesktopWidgetMode PreferredMode = DesktopWidgetMode.FloatingIsland;

        // Top-Edge Liquid Notch / Capsule (BrimDeck x OpenMotion 05-liquid-dock)
        public TopNotchStyle NotchStyle = TopNotchStyle.Notch;
        public List<MonitorMetricId> NotchMetrics = new List<MonitorMetricId>
        {
            MonitorMetricId.CpuUsage,
            MonitorMetricId.GpuTemp,
            MonitorMetricId.MemUsage,
            MonitorMetricId.NetDown
        };
        public bool NotchHoverExpand = true;
        public bool NotchAutoHideFullscreen = true;
        public int NotchSmoothK = 24;
        public int NotchDetachThreshold = 36;
        public int NotchSnapThreshold = 24;

        // Floating Island customizable slots & LiteMonitor-style low-intrusion edge auto-hide
        public int HudDockedEdge = 1; // 0=Free, 1=Top, 2=Bottom, 3=Left, 4=Right
        public bool HudEdgeAutoHide;
        public bool HudAutoHideFullscreen = true;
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

        // LiteMonitor-inspired granular customization
        public bool WidgetClickThrough;
        public bool WidgetLockPosition;
        public int MonitorIndex = -1; // -1 = primary screen
        public WidgetDensity Density = WidgetDensity.Standard;
        public int WidgetOpacityPercent = 96; // 60..100
        public int FontScalePercent = 100;    // 85..125
        public NetRateUnitMode NetUnitMode = NetRateUnitMode.Auto;
        public CaptureCompatMode CaptureCompat = CaptureCompatMode.Auto;
        public Dictionary<MonitorMetricId, string> CustomShortLabels = new Dictionary<MonitorMetricId, string>();

        public bool WantsTopNotch
        {
            get { return Mode == DesktopWidgetMode.TopNotch || Mode == DesktopWidgetMode.TopNotchAndTaskbar; }
        }

        public bool WantsFloatingIsland
        {
            get { return Mode == DesktopWidgetMode.FloatingIsland || Mode == DesktopWidgetMode.Both; }
        }

        public bool WantsTaskbarBar
        {
            get { return Mode == DesktopWidgetMode.TaskbarBar || Mode == DesktopWidgetMode.Both || Mode == DesktopWidgetMode.TopNotchAndTaskbar; }
        }

        public string ResolveShortLabel(MonitorMetricId id, string fallback)
        {
            if (CustomShortLabels != null)
            {
                string custom;
                if (CustomShortLabels.TryGetValue(id, out custom) && !string.IsNullOrEmpty(custom))
                    return custom;
            }
            return fallback;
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
                NotchStyle = NotchStyle,
                NotchMetrics = new List<MonitorMetricId>(NotchMetrics),
                NotchHoverExpand = NotchHoverExpand,
                NotchAutoHideFullscreen = NotchAutoHideFullscreen,
                NotchSmoothK = NotchSmoothK,
                NotchDetachThreshold = NotchDetachThreshold,
                NotchSnapThreshold = NotchSnapThreshold,
                HudDockedEdge = HudDockedEdge,
                HudEdgeAutoHide = HudEdgeAutoHide,
                HudAutoHideFullscreen = HudAutoHideFullscreen,
                HudHeroMetric = HudHeroMetric,
                HudSecondaryMetric = HudSecondaryMetric,
                HudDetailMetrics = (MonitorMetricId[])HudDetailMetrics.Clone(),
                TaskbarMetrics = new List<MonitorMetricId>(TaskbarMetrics),
                TaskbarTwoLine = TaskbarTwoLine,
                TaskbarAutoHideFullscreen = TaskbarAutoHideFullscreen,
                TaskbarOffsetX = TaskbarOffsetX,
                WidgetClickThrough = WidgetClickThrough,
                WidgetLockPosition = WidgetLockPosition,
                MonitorIndex = MonitorIndex,
                Density = Density,
                WidgetOpacityPercent = WidgetOpacityPercent,
                FontScalePercent = FontScalePercent,
                NetUnitMode = NetUnitMode,
                CaptureCompat = CaptureCompat,
                CustomShortLabels = new Dictionary<MonitorMetricId, string>(CustomShortLabels)
            };
            copy.Normalize();
            return copy;
        }

        public void Normalize()
        {
            // Unify legacy separate dark notch modes into the 3-page DX11 Liquid Glass Floating Island
            if (Mode == DesktopWidgetMode.TopNotch) Mode = DesktopWidgetMode.FloatingIsland;
            else if (Mode == DesktopWidgetMode.TopNotchAndTaskbar) Mode = DesktopWidgetMode.Both;
            if (PreferredMode == DesktopWidgetMode.TopNotch) PreferredMode = DesktopWidgetMode.FloatingIsland;
            else if (PreferredMode == DesktopWidgetMode.TopNotchAndTaskbar) PreferredMode = DesktopWidgetMode.Both;
            if (PreferredMode == DesktopWidgetMode.Off)
                PreferredMode = DesktopWidgetMode.FloatingIsland;

            if (NotchMetrics == null || NotchMetrics.Count == 0)
            {
                NotchMetrics = new List<MonitorMetricId>
                {
                    MonitorMetricId.CpuUsage,
                    MonitorMetricId.GpuTemp,
                    MonitorMetricId.MemUsage,
                    MonitorMetricId.NetDown
                };
            }
            else if (NotchMetrics.Count > 4)
            {
                NotchMetrics.RemoveRange(4, NotchMetrics.Count - 4);
            }

            if (NotchSmoothK < 12) NotchSmoothK = 12;
            if (NotchSmoothK > 44) NotchSmoothK = 44;
            if (NotchDetachThreshold < 24) NotchDetachThreshold = 24;
            if (NotchDetachThreshold > 96) NotchDetachThreshold = 96;
            if (NotchSnapThreshold < 10) NotchSnapThreshold = 10;
            if (NotchSnapThreshold > 56) NotchSnapThreshold = 56;
            if (NotchSnapThreshold >= NotchDetachThreshold)
                NotchSnapThreshold = Math.Max(10, NotchDetachThreshold - 8);

            if (HudDockedEdge < 0 || HudDockedEdge > 4) HudDockedEdge = 1;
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
            if (WidgetOpacityPercent < 60) WidgetOpacityPercent = 60;
            if (WidgetOpacityPercent > 100) WidgetOpacityPercent = 100;
            if (FontScalePercent < 85) FontScalePercent = 85;
            if (FontScalePercent > 125) FontScalePercent = 125;
            if (MonitorIndex < -1) MonitorIndex = -1;
            if (CustomShortLabels == null) CustomShortLabels = new Dictionary<MonitorMetricId, string>();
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
                    else if (key == "HudDockedEdge" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal))
                    {
                        cfg.HudDockedEdge = iVal;
                    }
                    else if (key == "HudEdgeAutoHide" && bool.TryParse(val, out bVal))
                    {
                        cfg.HudEdgeAutoHide = bVal;
                    }
                    else if (key == "HudAutoHideFullscreen" && bool.TryParse(val, out bVal))
                    {
                        cfg.HudAutoHideFullscreen = bVal;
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
                    else if (key == "NotchStyle")
                    {
                        cfg.NotchStyle = ParseEnum(val, cfg.NotchStyle);
                    }
                    else if (key == "NotchMetrics")
                    {
                        string[] parts = val.Split(',');
                        var list = new List<MonitorMetricId>();
                        for (int k = 0; k < parts.Length && list.Count < 4; k++)
                        {
                            MonitorMetricId item;
                            if (MonitorMetricCatalog.TryParseId(parts[k], out item) && !list.Contains(item))
                                list.Add(item);
                        }
                        if (list.Count > 0) cfg.NotchMetrics = list;
                    }
                    else if (key == "NotchHoverExpand" && bool.TryParse(val, out bVal)) cfg.NotchHoverExpand = bVal;
                    else if (key == "NotchAutoHideFullscreen" && bool.TryParse(val, out bVal)) cfg.NotchAutoHideFullscreen = bVal;
                    else if (key == "NotchSmoothK" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.NotchSmoothK = iVal;
                    else if (key == "NotchDetachThreshold" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.NotchDetachThreshold = iVal;
                    else if (key == "NotchSnapThreshold" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.NotchSnapThreshold = iVal;
                    else if (key == "WidgetClickThrough" && bool.TryParse(val, out bVal)) cfg.WidgetClickThrough = bVal;
                    else if (key == "WidgetLockPosition" && bool.TryParse(val, out bVal)) cfg.WidgetLockPosition = bVal;
                    else if (key == "MonitorIndex" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.MonitorIndex = iVal;
                    else if (key == "Density") cfg.Density = ParseEnum(val, cfg.Density);
                    else if (key == "WidgetOpacityPercent" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.WidgetOpacityPercent = iVal;
                    else if (key == "FontScalePercent" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal)) cfg.FontScalePercent = iVal;
                    else if (key == "NetUnitMode") cfg.NetUnitMode = ParseEnum(val, cfg.NetUnitMode);
                    else if (key == "CaptureCompat") cfg.CaptureCompat = ParseEnum(val, cfg.CaptureCompat);
                    else if (key.StartsWith("Label.", StringComparison.Ordinal))
                    {
                        MonitorMetricId lblId;
                        string trimmed = val.Trim();
                        if (MonitorMetricCatalog.TryParseId(key.Substring(6), out lblId) && !string.IsNullOrEmpty(trimmed))
                        {
                            if (trimmed.Length > 8) trimmed = trimmed.Substring(0, 8);
                            cfg.CustomShortLabels[lblId] = trimmed;
                        }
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
                sb.AppendLine("NotchStyle=" + NotchStyle.ToString());
                sb.Append("NotchMetrics=");
                for (int i = 0; i < NotchMetrics.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(NotchMetrics[i].ToString());
                }
                sb.AppendLine();
                sb.AppendLine("NotchHoverExpand=" + NotchHoverExpand.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NotchAutoHideFullscreen=" + NotchAutoHideFullscreen.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NotchSmoothK=" + NotchSmoothK.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NotchDetachThreshold=" + NotchDetachThreshold.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NotchSnapThreshold=" + NotchSnapThreshold.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("HudDockedEdge=" + HudDockedEdge.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("HudEdgeAutoHide=" + HudEdgeAutoHide.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("HudAutoHideFullscreen=" + HudAutoHideFullscreen.ToString(CultureInfo.InvariantCulture));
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
                sb.AppendLine("WidgetClickThrough=" + WidgetClickThrough.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("WidgetLockPosition=" + WidgetLockPosition.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("MonitorIndex=" + MonitorIndex.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("Density=" + Density.ToString());
                sb.AppendLine("WidgetOpacityPercent=" + WidgetOpacityPercent.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("FontScalePercent=" + FontScalePercent.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NetUnitMode=" + NetUnitMode.ToString());
                sb.AppendLine("CaptureCompat=" + CaptureCompat.ToString());
                foreach (KeyValuePair<MonitorMetricId, string> kv in CustomShortLabels)
                {
                    if (!string.IsNullOrEmpty(kv.Value))
                    {
                        sb.Append("Label.").Append(kv.Key.ToString()).Append('=').AppendLine(kv.Value);
                    }
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        private static DesktopWidgetMode ParseMode(string text, DesktopWidgetMode fallback)
        {
            return ParseEnum(text, fallback);
        }

        private static T ParseEnum<T>(string text, T fallback) where T : struct
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            try
            {
                return (T)Enum.Parse(typeof(T), text.Trim(), true);
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}
