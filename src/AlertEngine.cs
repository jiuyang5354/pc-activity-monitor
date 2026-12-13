using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class MetricAlertRule
    {
        public MonitorMetricId MetricId;
        public bool Enabled;
        public double WarningThreshold;
        public double CriticalThreshold;
        public bool LowerIsWorse;

        public MetricAlertRule Clone()
        {
            return new MetricAlertRule
            {
                MetricId = MetricId,
                Enabled = Enabled,
                WarningThreshold = WarningThreshold,
                CriticalThreshold = CriticalThreshold,
                LowerIsWorse = LowerIsWorse
            };
        }
    }

    internal sealed class AlertPolicy
    {
        public bool ColorHighlightEnabled = true;
        public bool PopupEnabled = true;
        public int CooldownSeconds = 60;
        public int ConsecutiveSamplesRequired = 3;
        public double TempHysteresisC = 3.0;
        public double PercentHysteresis = 4.0;
        public readonly Dictionary<MonitorMetricId, MetricAlertRule> Rules = new Dictionary<MonitorMetricId, MetricAlertRule>();

        public static AlertPolicy CreateDefault()
        {
            var policy = new AlertPolicy();
            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                MetricDefinition d = defs[i];
                if (!d.Alertable) continue;
                policy.Rules[d.Id] = new MetricAlertRule
                {
                    MetricId = d.Id,
                    Enabled = true,
                    WarningThreshold = d.DefaultWarning,
                    CriticalThreshold = d.DefaultCritical,
                    LowerIsWorse = d.LowerIsWorse
                };
            }
            return policy;
        }

        public AlertPolicy Clone()
        {
            var copy = new AlertPolicy
            {
                ColorHighlightEnabled = ColorHighlightEnabled,
                PopupEnabled = PopupEnabled,
                CooldownSeconds = CooldownSeconds,
                ConsecutiveSamplesRequired = ConsecutiveSamplesRequired,
                TempHysteresisC = TempHysteresisC,
                PercentHysteresis = PercentHysteresis
            };
            foreach (KeyValuePair<MonitorMetricId, MetricAlertRule> kv in Rules)
            {
                copy.Rules[kv.Key] = kv.Value.Clone();
            }
            return copy;
        }

        public MetricSeverity EvaluateSeverity(MonitorMetricId id, double? value)
        {
            if (!ColorHighlightEnabled || !value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                return MetricSeverity.Normal;

            MetricAlertRule rule;
            if (!Rules.TryGetValue(id, out rule) || !rule.Enabled)
                return MetricSeverity.Normal;

            double v = value.Value;
            if (rule.LowerIsWorse)
            {
                if (v <= rule.CriticalThreshold) return MetricSeverity.Critical;
                if (v <= rule.WarningThreshold) return MetricSeverity.Warning;
                return MetricSeverity.Normal;
            }

            if (v >= rule.CriticalThreshold) return MetricSeverity.Critical;
            if (v >= rule.WarningThreshold) return MetricSeverity.Warning;
            return MetricSeverity.Normal;
        }

        public double GetHysteresisMargin(MonitorMetricId id)
        {
            if (id == MonitorMetricId.CpuTemp || id == MonitorMetricId.GpuTemp || id == MonitorMetricId.DiskTemp)
                return Math.Max(0.0, TempHysteresisC);
            return Math.Max(0.0, PercentHysteresis);
        }

        /// <summary>
        /// Argus-style hysteresis evaluation: escalates immediately on threshold crossing,
        /// but requires clearing (threshold - margin) before stepping back down to avoid UI flicker.
        /// </summary>
        public MetricSeverity EvaluateSeverityWithHysteresis(MonitorMetricId id, double? value, MetricSeverity previousSeverity)
        {
            if (!ColorHighlightEnabled || !value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                return MetricSeverity.Normal;

            MetricAlertRule rule;
            if (!Rules.TryGetValue(id, out rule) || !rule.Enabled)
                return MetricSeverity.Normal;

            double v = value.Value;
            double margin = GetHysteresisMargin(id);
            if (rule.LowerIsWorse)
            {
                if (v <= rule.CriticalThreshold) return MetricSeverity.Critical;
                if (previousSeverity == MetricSeverity.Critical && v < rule.CriticalThreshold + margin)
                    return MetricSeverity.Critical;
                if (v <= rule.WarningThreshold) return MetricSeverity.Warning;
                if (previousSeverity >= MetricSeverity.Warning && v < rule.WarningThreshold + margin)
                    return MetricSeverity.Warning;
                return MetricSeverity.Normal;
            }

            if (v >= rule.CriticalThreshold) return MetricSeverity.Critical;
            if (previousSeverity == MetricSeverity.Critical && v > rule.CriticalThreshold - margin)
                return MetricSeverity.Critical;
            if (v >= rule.WarningThreshold) return MetricSeverity.Warning;
            if (previousSeverity >= MetricSeverity.Warning && v > rule.WarningThreshold - margin)
                return MetricSeverity.Warning;
            return MetricSeverity.Normal;
        }

        private static string GetPath()
        {
            return Path.Combine(Program.GetAppDataDirectory(), "alerts.ini");
        }

        public static AlertPolicy LoadFromDisk()
        {
            AlertPolicy policy = CreateDefault();
            try
            {
                string path = GetPath();
                if (!File.Exists(path)) return policy;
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
                    if (key == "ColorHighlightEnabled" && bool.TryParse(val, out bVal)) policy.ColorHighlightEnabled = bVal;
                    else if (key == "PopupEnabled" && bool.TryParse(val, out bVal)) policy.PopupEnabled = bVal;
                    else if (key == "CooldownSeconds" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal))
                        policy.CooldownSeconds = Math.Max(10, Math.Min(3600, iVal));
                    else if (key == "ConsecutiveSamplesRequired" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal))
                        policy.ConsecutiveSamplesRequired = Math.Max(1, Math.Min(10, iVal));
                    else if (key == "TempHysteresisC")
                    {
                        double dVal;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal) &&
                            !double.IsNaN(dVal) && !double.IsInfinity(dVal))
                            policy.TempHysteresisC = Math.Max(0.0, Math.Min(15.0, dVal));
                    }
                    else if (key == "PercentHysteresis")
                    {
                        double dVal;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal) &&
                            !double.IsNaN(dVal) && !double.IsInfinity(dVal))
                            policy.PercentHysteresis = Math.Max(0.0, Math.Min(20.0, dVal));
                    }
                    else if (key.StartsWith("Rule.", StringComparison.Ordinal))
                    {
                        string idName = key.Substring(5);
                        MonitorMetricId mid;
                        MetricAlertRule rule;
                        if (MonitorMetricCatalog.TryParseId(idName, out mid) && policy.Rules.TryGetValue(mid, out rule))
                        {
                            string[] parts = val.Split(',');
                            double w, c;
                            bool en;
                            if (parts.Length >= 3 &&
                                bool.TryParse(parts[0].Trim(), out en) &&
                                double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w) &&
                                double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out c) &&
                                !double.IsNaN(w) && !double.IsInfinity(w) &&
                                !double.IsNaN(c) && !double.IsInfinity(c))
                            {
                                MetricDefinition def = MonitorMetricCatalog.GetDefinition(mid);
                                w = Math.Max(def.MinThreshold, Math.Min(def.MaxThreshold, w));
                                c = Math.Max(def.MinThreshold, Math.Min(def.MaxThreshold, c));
                                if (rule.LowerIsWorse)
                                {
                                    if (w < c) { double t = w; w = c; c = t; }
                                }
                                else
                                {
                                    if (w > c) { double t = w; w = c; c = t; }
                                }
                                rule.Enabled = en;
                                rule.WarningThreshold = w;
                                rule.CriticalThreshold = c;
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
            return policy;
        }

        public void SaveToDisk()
        {
            try
            {
                string path = GetPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("ColorHighlightEnabled=" + ColorHighlightEnabled.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("PopupEnabled=" + PopupEnabled.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("CooldownSeconds=" + CooldownSeconds.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("ConsecutiveSamplesRequired=" + ConsecutiveSamplesRequired.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("TempHysteresisC=" + TempHysteresisC.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("PercentHysteresis=" + PercentHysteresis.ToString("0.##", CultureInfo.InvariantCulture));
                foreach (KeyValuePair<MonitorMetricId, MetricAlertRule> kv in Rules)
                {
                    MetricAlertRule r = kv.Value;
                    sb.Append("Rule.").Append(kv.Key.ToString()).Append('=')
                      .Append(r.Enabled.ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(r.WarningThreshold.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                      .Append(r.CriticalThreshold.ToString("0.##", CultureInfo.InvariantCulture)).AppendLine();
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }

    internal sealed class AlertNotification
    {
        public MonitorMetricId MetricId;
        public string Title;
        public string Detail;
        public string CurrentText;
        public string ThresholdText;
        public DateTime TriggeredAtUtc;
    }

    internal sealed class AlertEngine
    {
        private readonly Dictionary<MonitorMetricId, int> _criticalStreak = new Dictionary<MonitorMetricId, int>();
        private readonly Dictionary<MonitorMetricId, DateTime> _lastPopupUtc = new Dictionary<MonitorMetricId, DateTime>();
        private readonly Dictionary<MonitorMetricId, Queue<double>> _thermalWindows = new Dictionary<MonitorMetricId, Queue<double>>();
        private readonly Dictionary<MonitorMetricId, MetricSeverity> _latchedSeverity = new Dictionary<MonitorMetricId, MetricSeverity>();
        public bool SessionPopupsMuted { get; set; }

        public void ResetStreaks()
        {
            _criticalStreak.Clear();
            _thermalWindows.Clear();
            _latchedSeverity.Clear();
        }

        /// <summary>
        /// Applies a 3-sample sliding-window moving average for thermal sensors and tracks
        /// Argus-style hysteresis severity transitions to prevent noisy threshold chatter.
        /// </summary>
        public double? SmoothThermalValue(MonitorMetricId id, double? raw)
        {
            if (!raw.HasValue || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value)) return null;
            bool isTemp = id == MonitorMetricId.CpuTemp || id == MonitorMetricId.GpuTemp || id == MonitorMetricId.DiskTemp;
            if (!isTemp) return raw;
            Queue<double> q;
            if (!_thermalWindows.TryGetValue(id, out q))
            {
                q = new Queue<double>(4);
                _thermalWindows[id] = q;
            }
            q.Enqueue(raw.Value);
            while (q.Count > 3) q.Dequeue();
            double sum = 0.0;
            foreach (double sample in q) sum += sample;
            return sum / q.Count;
        }

        public MetricSeverity EvaluateSmoothedSeverity(MonitorMetricId id, double? raw, AlertPolicy policy)
        {
            if (policy == null) return MetricSeverity.Normal;
            double? smoothed = SmoothThermalValue(id, raw);
            MetricSeverity prev;
            _latchedSeverity.TryGetValue(id, out prev);
            MetricSeverity next = policy.EvaluateSeverityWithHysteresis(id, smoothed, prev);
            _latchedSeverity[id] = next;
            return next;
        }

        public List<AlertNotification> Evaluate(MonitorTelemetryFrame frame, AlertPolicy policy, DateTime nowUtc)
        {
            var notifications = new List<AlertNotification>();
            if (frame == null || policy == null) return notifications;

            foreach (KeyValuePair<MonitorMetricId, MetricAlertRule> kv in policy.Rules)
            {
                MonitorMetricId id = kv.Key;
                MetricAlertRule rule = kv.Value;
                if (!rule.Enabled)
                {
                    _criticalStreak[id] = 0;
                    continue;
                }

                // Evaluate severity with thermal moving-average smoothing + Argus-style hysteresis
                bool suppressBattery = (id == MonitorMetricId.Battery && (frame.BatteryCharging || !frame.HasBattery));
                BluetoothPeripheralInfo lowBt = (id == MonitorMetricId.BtPrimaryBattery && frame.Bluetooth != null)
                    ? frame.Bluetooth.GetLowestDischargingBatteryDevice()
                    : null;
                double? rawInput = id == MonitorMetricId.BtPrimaryBattery
                    ? (lowBt != null && lowBt.BatteryPercent.HasValue ? (double?)lowBt.BatteryPercent.Value : null)
                    : MonitorMetricCatalog.ExtractNumericValue(id, frame);
                if (id == MonitorMetricId.BtPrimaryBattery && lowBt == null)
                {
                    suppressBattery = true;
                }
                double? raw = SmoothThermalValue(id, rawInput);
                MetricSeverity prevSev;
                _latchedSeverity.TryGetValue(id, out prevSev);
                MetricSeverity nextSev = suppressBattery
                    ? MetricSeverity.Normal
                    : policy.EvaluateSeverityWithHysteresis(id, raw, prevSev);
                _latchedSeverity[id] = nextSev;
                bool isCritical = nextSev == MetricSeverity.Critical;

                if (!isCritical)
                {
                    _criticalStreak[id] = 0;
                    continue;
                }

                int streak;
                _criticalStreak.TryGetValue(id, out streak);
                streak++;
                _criticalStreak[id] = streak;

                if (!policy.PopupEnabled || SessionPopupsMuted) continue;
                if (streak < Math.Max(1, policy.ConsecutiveSamplesRequired)) continue;

                DateTime lastUtc;
                if (_lastPopupUtc.TryGetValue(id, out lastUtc) &&
                    (nowUtc - lastUtc).TotalSeconds < Math.Max(10, policy.CooldownSeconds))
                {
                    continue;
                }

                _lastPopupUtc[id] = nowUtc;
                MetricDefinition def = MonitorMetricCatalog.GetDefinition(id);
                string curText = MonitorMetricCatalog.FormatValue(id, raw, false);
                string threshText = MonitorMetricCatalog.FormatValue(id, rule.CriticalThreshold, false);
                string comparator = rule.LowerIsWorse ? "低于" : "达到";
                string subjectName = (id == MonitorMetricId.BtPrimaryBattery && lowBt != null && !string.IsNullOrEmpty(lowBt.Name))
                    ? ("蓝牙设备「" + lowBt.Name + "」电量")
                    : def.DisplayName;
                notifications.Add(new AlertNotification
                {
                    MetricId = id,
                    Title = def.DisplayName + " 严重预警",
                    Detail = subjectName + " 当前为 " + curText + "，已" + comparator + "严重阈值 " + threshText + "。",
                    CurrentText = curText,
                    ThresholdText = threshText,
                    TriggeredAtUtc = nowUtc
                });
            }

            return notifications;
        }
    }

    /// <summary>
    /// Non-stealing critical hardware alert toast/popup anchored cleanly above the taskbar.
    /// Allows users to dismiss, mute for this session, or permanently disable critical popups.
    /// </summary>
    internal sealed class CriticalAlertPopupForm : Form
    {
        private readonly Label _titleLabel = new Label();
        private readonly Label _detailLabel = new Label();
        private readonly Button _dismissBtn = new Button();
        private readonly Button _muteSessionBtn = new Button();
        private readonly Button _disableAllBtn = new Button();
        private readonly Timer _autoCloseTimer = new Timer { Interval = 12000 };

        public event EventHandler MuteSessionRequested;
        public event EventHandler DisableAllPopupsRequested;
        public event EventHandler AlertDismissed;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        public CriticalAlertPopupForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            _titleLabel.AutoSize = false;
            _titleLabel.TextAlign = ContentAlignment.MiddleLeft;
            _detailLabel.AutoSize = false;
            _detailLabel.TextAlign = ContentAlignment.TopLeft;

            StyleBtn(_dismissBtn, "知道了");
            StyleBtn(_muteSessionBtn, "本次静默");
            StyleBtn(_disableAllBtn, "关闭预警弹窗");

            _dismissBtn.Click += delegate
            {
                _autoCloseTimer.Stop();
                Hide();
                if (AlertDismissed != null) AlertDismissed(this, EventArgs.Empty);
            };
            _muteSessionBtn.Click += delegate
            {
                _autoCloseTimer.Stop();
                Hide();
                if (MuteSessionRequested != null) MuteSessionRequested(this, EventArgs.Empty);
            };
            _disableAllBtn.Click += delegate
            {
                _autoCloseTimer.Stop();
                Hide();
                if (DisableAllPopupsRequested != null) DisableAllPopupsRequested(this, EventArgs.Empty);
            };

            Controls.Add(_titleLabel);
            Controls.Add(_detailLabel);
            Controls.Add(_dismissBtn);
            Controls.Add(_muteSessionBtn);
            Controls.Add(_disableAllBtn);

            _autoCloseTimer.Tick += delegate
            {
                _autoCloseTimer.Stop();
                if (!IsDisposed && Visible)
                {
                    Hide();
                    if (AlertDismissed != null) AlertDismissed(this, EventArgs.Empty);
                }
            };

            ApplyThemeAndLayout();
        }

        private static void StyleBtn(Button b, string text)
        {
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.Cursor = Cursors.Hand;
            b.TabStop = false;
        }

        private void ApplyThemeAndLayout()
        {
            // Kora v2.4 Signal Orange full-card critical alert (340 x 146 DIP, rounded 22 DIP)
            Size = Theme.SSize(352, 146);
            BackColor = Theme.Signal;
            ForeColor = Theme.OnSignal;

            int pad = Theme.S(18);
            _titleLabel.Font = Theme.FontSection;
            _titleLabel.ForeColor = Theme.OnSignal;
            _titleLabel.BackColor = Color.Transparent;
            _titleLabel.Bounds = new Rectangle(pad, Theme.S(16), Width - pad * 2 - Theme.S(64), Theme.S(24));

            _detailLabel.Font = Theme.FontBody;
            _detailLabel.ForeColor = Theme.WithAlpha(Theme.OnSignal, 232);
            _detailLabel.BackColor = Color.Transparent;
            _detailLabel.Bounds = new Rectangle(pad, Theme.S(46), Width - pad * 2, Theme.S(46));

            int btnY = Height - Theme.S(44);
            int btnH = Theme.S(30);
            int gap = Theme.S(8);
            int wDisable = Theme.S(102);
            int wMute = Theme.S(80);
            int wOk = Theme.S(76);

            _dismissBtn.Bounds = new Rectangle(pad, btnY, wOk, btnH);
            _muteSessionBtn.Bounds = new Rectangle(_dismissBtn.Right + gap, btnY, wMute, btnH);
            _disableAllBtn.Bounds = new Rectangle(Width - pad - wDisable, btnY, wDisable, btnH);

            Color primaryFill = Theme.IsDark ? Color.FromArgb(24, 20, 16) : Color.FromArgb(23, 22, 15);
            Color primaryInk = Color.FromArgb(246, 244, 238);
            Color secondaryFill = Theme.WithAlpha(Theme.OnSignal, 36);

            Button[] all = { _dismissBtn, _muteSessionBtn, _disableAllBtn };
            for (int i = 0; i < all.Length; i++)
            {
                all[i].Font = i == 0 ? Theme.FontBodyMedium : Theme.FontSmall;
                all[i].BackColor = i == 0 ? primaryFill : secondaryFill;
                all[i].ForeColor = i == 0 ? primaryInk : Theme.OnSignal;
                all[i].FlatAppearance.BorderSize = 0;
            }

            try
            {
                using (var gp = Theme.CreateRoundedRect(new RectangleF(0f, 0f, Width, Height), Theme.Sf(22f)))
                {
                    Region prev = Region;
                    Region = new Region(gp);
                    if (prev != null) prev.Dispose();
                }
            }
            catch (Exception) { }
        }

        public void ShowNotification(AlertNotification note)
        {
            if (note == null || IsDisposed) return;
            ApplyThemeAndLayout();
            _titleLabel.Text = note.Title;
            _detailLabel.Text = note.Detail;

            Rectangle wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1280, 720);
            int margin = Theme.S(16);
            Location = new Point(wa.Right - Width - margin, wa.Top + margin);
            if (!Visible) Show();
            Invalidate();
            _autoCloseTimer.Stop();
            _autoCloseTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Kora v2.4 3-segment debounce indicator bar (top-right of Signal Orange card)
            int segW = Theme.S(16);
            int segH = Theme.S(5);
            int segGap = Theme.S(4);
            int totalW = segW * 3 + segGap * 2;
            int sx = Width - Theme.S(18) - totalW;
            int sy = Theme.S(25);
            using (var segBrush = new SolidBrush(Theme.OnSignal))
            {
                for (int i = 0; i < 3; i++)
                {
                    using (var sp = Theme.CreateRoundedRect(new RectangleF(sx + i * (segW + segGap), sy, segW, segH), segH * 0.5f))
                    {
                        g.FillPath(segBrush, sp);
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _autoCloseTimer.Stop();
                _autoCloseTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
