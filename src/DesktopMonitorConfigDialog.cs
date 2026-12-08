using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Modern flat configuration dialog for Desktop Monitor Mode (Floating Island / Taskbar Strip),
    /// customizable metric slots, hardware threshold alerts, and sensor source status.
    /// </summary>
    internal sealed class DesktopMonitorConfigDialog : Form
    {
        private sealed class MetricComboItem
        {
            public MonitorMetricId Id;
            public string Text;
            public override string ToString() { return Text; }
        }

        private sealed class AlertRowUi
        {
            public MonitorMetricId Id;
            public CheckBox EnabledBox;
            public NumericUpDown WarnBox;
            public NumericUpDown CritBox;
        }

        private readonly HudDisplayConfig _workingDisplay;
        private readonly AlertPolicy _workingAlert;
        private readonly HardwareSensorSnapshot _latestSensors;

        private readonly TabControl _tabs = new TabControl();
        private readonly ComboBox _modeCombo = new ComboBox();
        private readonly ComboBox _hudHeroCombo = new ComboBox();
        private readonly ComboBox _hudSecCombo = new ComboBox();
        private readonly ComboBox[] _hudDetailCombos = new ComboBox[4];
        private readonly CheckedListBox _taskbarList = new CheckedListBox();
        private readonly CheckBox _twoLineCheck = new CheckBox();
        private readonly CheckBox _autoHideCheck = new CheckBox();
        private readonly Button _resetOffsetBtn = new Button();

        private readonly CheckBox _colorWarnCheck = new CheckBox();
        private readonly CheckBox _popupEnabledCheck = new CheckBox();
        private readonly NumericUpDown _cooldownBox = new NumericUpDown();
        private readonly List<AlertRowUi> _alertRows = new List<AlertRowUi>();

        public HudDisplayConfig ResultDisplayConfig { get { return _workingDisplay; } }
        public AlertPolicy ResultAlertPolicy { get { return _workingAlert; } }

        public DesktopMonitorConfigDialog(HudDisplayConfig currentDisplay, AlertPolicy currentAlert, HardwareSensorSnapshot latestSensors)
        {
            _workingDisplay = currentDisplay != null ? currentDisplay.Clone() : HudDisplayConfig.CreateDefault();
            _workingAlert = currentAlert != null ? currentAlert.Clone() : AlertPolicy.CreateDefault();
            _latestSensors = latestSensors;

            Text = BrandAsset.AppName + " — 桌面监控与预警配置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = Theme.SSize(560, 520);
            BackColor = Theme.Canvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;

            BuildUi();
            LoadValuesToUi();
        }

        private void BuildUi()
        {
            int pad = Theme.S(16);
            int footerH = Theme.S(48);

            _tabs.Bounds = new Rectangle(pad, pad, ClientSize.Width - pad * 2, ClientSize.Height - pad * 2 - footerH);
            _tabs.Font = Theme.FontBody;

            var tabDisplay = new TabPage("桌面形态与指标") { BackColor = Theme.CardSurface, ForeColor = Theme.TextPrimary, Padding = new Padding(Theme.S(12)) };
            var tabAlerts = new TabPage("阈值变色与预警弹窗") { BackColor = Theme.CardSurface, ForeColor = Theme.TextPrimary, Padding = new Padding(Theme.S(12)) };
            var tabSources = new TabPage("传感器数据源") { BackColor = Theme.CardSurface, ForeColor = Theme.TextPrimary, Padding = new Padding(Theme.S(12)) };

            BuildDisplayTab(tabDisplay);
            BuildAlertsTab(tabAlerts);
            BuildSourcesTab(tabSources);

            _tabs.TabPages.Add(tabDisplay);
            _tabs.TabPages.Add(tabAlerts);
            _tabs.TabPages.Add(tabSources);
            Controls.Add(_tabs);

            // Footer buttons
            int btnY = ClientSize.Height - Theme.S(42);
            int btnH = Theme.S(30);
            var okBtn = MakeActionButton("保存并应用", true);
            okBtn.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(104), btnY, Theme.S(104), btnH);
            okBtn.Click += delegate
            {
                if (CollectUiToWorking())
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };

            var cancelBtn = MakeActionButton("取消", false);
            cancelBtn.Bounds = new Rectangle(okBtn.Left - Theme.S(8) - Theme.S(76), btnY, Theme.S(76), btnH);
            cancelBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };

            var resetBtn = MakeActionButton("恢复默认", false);
            resetBtn.Bounds = new Rectangle(pad, btnY, Theme.S(88), btnH);
            resetBtn.Click += delegate
            {
                HudDisplayConfig defD = HudDisplayConfig.CreateDefault();
                defD.Mode = _workingDisplay.Mode;
                AlertPolicy defA = AlertPolicy.CreateDefault();
                CopyDisplay(defD, _workingDisplay);
                CopyAlert(defA, _workingAlert);
                LoadValuesToUi();
            };

            Controls.Add(okBtn);
            Controls.Add(cancelBtn);
            Controls.Add(resetBtn);
            AcceptButton = okBtn;
            CancelButton = cancelBtn;
        }

        private void BuildDisplayTab(TabPage page)
        {
            int x = Theme.S(14);
            int y = Theme.S(12);
            int w = ClientSize.Width - Theme.S(68);

            AddSectionHeader(page, "常驻形态", x, y);
            y += Theme.S(24);

            AddLabel(page, "桌面监控显示方式：", x, y + Theme.S(3), Theme.S(132));
            _modeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _modeCombo.Bounds = new Rectangle(x + Theme.S(136), y, w - Theme.S(136), Theme.S(24));
            _modeCombo.Items.AddRange(new object[]
            {
                "关闭桌面监控",
                "仅液态玻璃悬浮岛（高颜值交互）",
                "仅极简任务栏监控条（低侵入沉浸）",
                "同时开启悬浮岛 + 任务栏监控条"
            });
            page.Controls.Add(_modeCombo);
            y += Theme.S(36);

            AddSectionHeader(page, "液态玻璃悬浮岛指标槽位", x, y);
            y += Theme.S(24);

            int halfW = (w - Theme.S(12)) / 2;
            AddLabel(page, "折叠主指标：", x, y + Theme.S(3), Theme.S(82));
            SetupMetricCombo(_hudHeroCombo, x + Theme.S(84), y, halfW - Theme.S(84));
            page.Controls.Add(_hudHeroCombo);

            AddLabel(page, "右上副指标：", x + halfW + Theme.S(12), y + Theme.S(3), Theme.S(82));
            SetupMetricCombo(_hudSecCombo, x + halfW + Theme.S(96), y, halfW - Theme.S(84));
            page.Controls.Add(_hudSecCombo);
            y += Theme.S(30);

            for (int i = 0; i < 4; i++)
            {
                int col = i % 2;
                int row = i / 2;
                int rx = col == 0 ? x : (x + halfW + Theme.S(12));
                int ry = y + row * Theme.S(28);
                AddLabel(page, "展开槽位 " + (i + 1) + "：", rx, ry + Theme.S(3), Theme.S(82));
                _hudDetailCombos[i] = new ComboBox();
                SetupMetricCombo(_hudDetailCombos[i], rx + Theme.S(84), ry, halfW - Theme.S(84));
                page.Controls.Add(_hudDetailCombos[i]);
            }
            y += Theme.S(64);

            AddSectionHeader(page, "极简任务栏监控条（最多勾选 5 项，Shift+拖动可微调位置）", x, y);
            y += Theme.S(24);

            _taskbarList.CheckOnClick = true;
            _taskbarList.MultiColumn = true;
            _taskbarList.ColumnWidth = Theme.S(155);
            _taskbarList.Bounds = new Rectangle(x, y, w, Theme.S(112));
            _taskbarList.BackColor = Theme.Well;
            _taskbarList.ForeColor = Theme.TextPrimary;
            _taskbarList.BorderStyle = BorderStyle.FixedSingle;
            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                _taskbarList.Items.Add(new MetricComboItem { Id = defs[i].Id, Text = defs[i].DisplayName });
            }
            _taskbarList.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (e.NewValue == CheckState.Checked && _taskbarList.CheckedItems.Count >= 5)
                {
                    e.NewValue = CheckState.Unchecked;
                }
            };
            page.Controls.Add(_taskbarList);
            y += Theme.S(120);

            _twoLineCheck.Text = "双行紧凑排版";
            _twoLineCheck.AutoSize = true;
            _twoLineCheck.Location = new Point(x, y);
            page.Controls.Add(_twoLineCheck);

            _autoHideCheck.Text = "全屏游戏 / 视频时自动隐藏";
            _autoHideCheck.AutoSize = true;
            _autoHideCheck.Location = new Point(x + Theme.S(136), y);
            page.Controls.Add(_autoHideCheck);

            _resetOffsetBtn.Text = "重置偏移";
            _resetOffsetBtn.FlatStyle = FlatStyle.Flat;
            _resetOffsetBtn.Font = Theme.FontSmall;
            _resetOffsetBtn.Bounds = new Rectangle(x + w - Theme.S(76), y - Theme.S(3), Theme.S(76), Theme.S(24));
            _resetOffsetBtn.Click += delegate { _workingDisplay.TaskbarOffsetX = 0; _resetOffsetBtn.Text = "已归零"; };
            page.Controls.Add(_resetOffsetBtn);
        }

        private void BuildAlertsTab(TabPage page)
        {
            int x = Theme.S(14);
            int y = Theme.S(12);
            int w = ClientSize.Width - Theme.S(68);

            _colorWarnCheck.Text = "达到预警 / 严重数值时自动变色（琥珀 / 红）";
            _colorWarnCheck.AutoSize = true;
            _colorWarnCheck.Location = new Point(x, y);
            page.Controls.Add(_colorWarnCheck);
            y += Theme.S(26);

            _popupEnabledCheck.Text = "达到严重数值时弹出提醒弹窗（可随时关闭）";
            _popupEnabledCheck.AutoSize = true;
            _popupEnabledCheck.Location = new Point(x, y);
            page.Controls.Add(_popupEnabledCheck);
            y += Theme.S(28);

            AddLabel(page, "同一指标弹窗冷却（秒）：", x, y + Theme.S(3), Theme.S(172));
            _cooldownBox.Minimum = 10;
            _cooldownBox.Maximum = 3600;
            _cooldownBox.Increment = 10;
            _cooldownBox.Bounds = new Rectangle(x + Theme.S(176), y, Theme.S(76), Theme.S(22));
            page.Controls.Add(_cooldownBox);
            y += Theme.S(34);

            // Column headers
            AddLabel(page, "启用与指标", x, y, Theme.S(160));
            AddLabel(page, "预警变色阈值", x + Theme.S(174), y, Theme.S(120));
            AddLabel(page, "严重弹窗阈值", x + Theme.S(310), y, Theme.S(120));
            y += Theme.S(22);

            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                MetricDefinition d = defs[i];
                if (!d.Alertable) continue;

                var cb = new CheckBox
                {
                    Text = d.DisplayName + " (" + d.Unit + (d.LowerIsWorse ? " ≤" : " ≥") + ")",
                    Bounds = new Rectangle(x, y + Theme.S(2), Theme.S(166), Theme.S(22)),
                    Font = Theme.FontSmall
                };
                var warn = new NumericUpDown
                {
                    Minimum = (decimal)d.MinThreshold,
                    Maximum = (decimal)d.MaxThreshold,
                    Bounds = new Rectangle(x + Theme.S(174), y, Theme.S(92), Theme.S(22)),
                    Font = Theme.FontMonoSmall
                };
                var crit = new NumericUpDown
                {
                    Minimum = (decimal)d.MinThreshold,
                    Maximum = (decimal)d.MaxThreshold,
                    Bounds = new Rectangle(x + Theme.S(310), y, Theme.S(92), Theme.S(22)),
                    Font = Theme.FontMonoSmall
                };

                page.Controls.Add(cb);
                page.Controls.Add(warn);
                page.Controls.Add(crit);
                _alertRows.Add(new AlertRowUi { Id = d.Id, EnabledBox = cb, WarnBox = warn, CritBox = crit });
                y += Theme.S(30);
            }
        }

        private void BuildSourcesTab(TabPage page)
        {
            int x = Theme.S(14);
            int y = Theme.S(14);
            int w = ClientSize.Width - Theme.S(68);

            AddSectionHeader(page, "当前硬件传感器状态（零驱动纯用户态）", x, y);
            y += Theme.S(28);

            var sb = new System.Text.StringBuilder();
            HardwareSensorSnapshot s = _latestSensors;
            sb.AppendLine("• 当前生效源：" + (s != null && !string.IsNullOrEmpty(s.SourceSummary) ? s.SourceSummary : "等待首次采样"));
            sb.AppendLine("• CPU 实时频率：" + (s != null && s.CpuFreqGhz.HasValue ? (s.CpuFreqGhz.Value.ToString("0.00", CultureInfo.InvariantCulture) + " GHz") : "暂不可用"));
            sb.AppendLine("• NVIDIA NVML：" + (s != null && s.NvmlActive ? ("已连接 (" + (s.GpuName ?? "NVIDIA GPU") + ")") : "未检测到 nvml.dll"));
            sb.AppendLine("• 磁盘 SMART 温度：" + (s != null && s.DiskTempC.HasValue ? (s.DiskTempC.Value.ToString("0", CultureInfo.InvariantCulture) + "°C") : "当前权限或驱动未暴露"));
            sb.AppendLine("• HWiNFO 共享内存：" + (s != null && s.HwInfoActive ? "已连接（已自动补全 CPU 温度/功耗/主板风扇）" : "未检测到运行中的 HWiNFO 共享内存"));
            sb.AppendLine();
            sb.AppendLine("关于 CPU 封装温度与主板风扇转速（RPM）：");
            sb.AppendLine("为保证 Kora 保持零内核驱动、免管理员权限且不触发安全软件/反作弊误报，默认不自带内核驱动。");
            sb.AppendLine("如果你需要读取 CPU 封装温度、CPU 功耗（W）及主板 EC 风扇转速，只需在 HWiNFO 设置中勾选「Shared Memory Support」，Kora 会自动零驱动无感接管并显示在首页、悬浮岛与任务栏条中。");

            var info = new Label
            {
                Text = sb.ToString(),
                Bounds = new Rectangle(x, y, w, Theme.S(300)),
                Font = Theme.FontBody,
                ForeColor = Theme.TextSecondary
            };
            page.Controls.Add(info);
        }

        private void SetupMetricCombo(ComboBox box, int x, int y, int width)
        {
            box.DropDownStyle = ComboBoxStyle.DropDownList;
            box.Bounds = new Rectangle(x, y, width, Theme.S(24));
            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                box.Items.Add(new MetricComboItem { Id = defs[i].Id, Text = defs[i].DisplayName });
            }
        }

        private void LoadValuesToUi()
        {
            _modeCombo.SelectedIndex = Math.Max(0, Math.Min(3, (int)_workingDisplay.Mode));
            SelectMetricCombo(_hudHeroCombo, _workingDisplay.HudHeroMetric);
            SelectMetricCombo(_hudSecCombo, _workingDisplay.HudSecondaryMetric);
            for (int i = 0; i < 4; i++)
            {
                SelectMetricCombo(_hudDetailCombos[i], _workingDisplay.HudDetailMetrics[i]);
            }

            for (int i = 0; i < _taskbarList.Items.Count; i++)
            {
                MetricComboItem item = _taskbarList.Items[i] as MetricComboItem;
                bool isChecked = item != null && _workingDisplay.TaskbarMetrics.Contains(item.Id);
                _taskbarList.SetItemChecked(i, isChecked);
            }
            _twoLineCheck.Checked = _workingDisplay.TaskbarTwoLine;
            _autoHideCheck.Checked = _workingDisplay.TaskbarAutoHideFullscreen;

            _colorWarnCheck.Checked = _workingAlert.ColorHighlightEnabled;
            _popupEnabledCheck.Checked = _workingAlert.PopupEnabled;
            _cooldownBox.Value = Math.Max(_cooldownBox.Minimum, Math.Min(_cooldownBox.Maximum, _workingAlert.CooldownSeconds));

            for (int i = 0; i < _alertRows.Count; i++)
            {
                AlertRowUi row = _alertRows[i];
                MetricAlertRule rule;
                if (_workingAlert.Rules.TryGetValue(row.Id, out rule))
                {
                    row.EnabledBox.Checked = rule.Enabled;
                    row.WarnBox.Value = ClampDec(rule.WarningThreshold, row.WarnBox.Minimum, row.WarnBox.Maximum);
                    row.CritBox.Value = ClampDec(rule.CriticalThreshold, row.CritBox.Minimum, row.CritBox.Maximum);
                }
            }
        }

        private bool CollectUiToWorking()
        {
            _workingDisplay.Mode = (DesktopWidgetMode)Math.Max(0, _modeCombo.SelectedIndex);
            if (_workingDisplay.Mode != DesktopWidgetMode.Off)
                _workingDisplay.PreferredMode = _workingDisplay.Mode;

            _workingDisplay.HudHeroMetric = ReadMetricCombo(_hudHeroCombo, MonitorMetricId.CpuUsage);
            _workingDisplay.HudSecondaryMetric = ReadMetricCombo(_hudSecCombo, MonitorMetricId.MemUsage);
            for (int i = 0; i < 4; i++)
            {
                _workingDisplay.HudDetailMetrics[i] = ReadMetricCombo(_hudDetailCombos[i], _workingDisplay.HudDetailMetrics[i]);
            }

            var selectedBar = new List<MonitorMetricId>();
            for (int i = 0; i < _taskbarList.CheckedItems.Count && selectedBar.Count < 5; i++)
            {
                MetricComboItem item = _taskbarList.CheckedItems[i] as MetricComboItem;
                if (item != null) selectedBar.Add(item.Id);
            }
            if (selectedBar.Count == 0)
            {
                MessageBox.Show(this, "任务栏监控条请至少勾选 1 项指标。", BrandAsset.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            _workingDisplay.TaskbarMetrics = selectedBar;
            _workingDisplay.TaskbarTwoLine = _twoLineCheck.Checked;
            _workingDisplay.TaskbarAutoHideFullscreen = _autoHideCheck.Checked;
            _workingDisplay.Normalize();

            _workingAlert.ColorHighlightEnabled = _colorWarnCheck.Checked;
            _workingAlert.PopupEnabled = _popupEnabledCheck.Checked;
            _workingAlert.CooldownSeconds = (int)_cooldownBox.Value;

            for (int i = 0; i < _alertRows.Count; i++)
            {
                AlertRowUi row = _alertRows[i];
                MetricAlertRule rule;
                if (_workingAlert.Rules.TryGetValue(row.Id, out rule))
                {
                    rule.Enabled = row.EnabledBox.Checked;
                    double w = (double)row.WarnBox.Value;
                    double c = (double)row.CritBox.Value;
                    if (rule.LowerIsWorse)
                    {
                        if (c > w) c = w;
                    }
                    else
                    {
                        if (c < w) c = w;
                    }
                    rule.WarningThreshold = w;
                    rule.CriticalThreshold = c;
                }
            }
            return true;
        }

        private static void SelectMetricCombo(ComboBox box, MonitorMetricId id)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                MetricComboItem item = box.Items[i] as MetricComboItem;
                if (item != null && item.Id == id) { box.SelectedIndex = i; return; }
            }
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }

        private static MonitorMetricId ReadMetricCombo(ComboBox box, MonitorMetricId fallback)
        {
            MetricComboItem item = box.SelectedItem as MetricComboItem;
            return item != null ? item.Id : fallback;
        }

        private static decimal ClampDec(double val, decimal min, decimal max)
        {
            decimal d = (decimal)val;
            if (d < min) return min;
            if (d > max) return max;
            return d;
        }

        private static void AddSectionHeader(Control parent, string text, int x, int y)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                Font = Theme.FontBodyMedium,
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Location = new Point(x, y)
            });
        }

        private static void AddLabel(Control parent, string text, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                Font = Theme.FontSmall,
                ForeColor = Theme.TextSecondary,
                Bounds = new Rectangle(x, y, width, Theme.S(20))
            });
        }

        private static Button MakeActionButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Font = Theme.FontSmall,
                Cursor = Cursors.Hand,
                BackColor = primary ? Theme.Accent : Theme.CardSurface,
                ForeColor = primary ? Color.White : Theme.TextPrimary
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.HairlineStrong;
            return b;
        }

        private static void CopyDisplay(HudDisplayConfig src, HudDisplayConfig dst)
        {
            dst.Mode = src.Mode;
            dst.PreferredMode = src.PreferredMode;
            dst.HudHeroMetric = src.HudHeroMetric;
            dst.HudSecondaryMetric = src.HudSecondaryMetric;
            dst.HudDetailMetrics = (MonitorMetricId[])src.HudDetailMetrics.Clone();
            dst.TaskbarMetrics = new List<MonitorMetricId>(src.TaskbarMetrics);
            dst.TaskbarTwoLine = src.TaskbarTwoLine;
            dst.TaskbarAutoHideFullscreen = src.TaskbarAutoHideFullscreen;
            dst.TaskbarOffsetX = src.TaskbarOffsetX;
        }

        private static void CopyAlert(AlertPolicy src, AlertPolicy dst)
        {
            dst.ColorHighlightEnabled = src.ColorHighlightEnabled;
            dst.PopupEnabled = src.PopupEnabled;
            dst.CooldownSeconds = src.CooldownSeconds;
            dst.ConsecutiveSamplesRequired = src.ConsecutiveSamplesRequired;
            dst.Rules.Clear();
            foreach (KeyValuePair<MonitorMetricId, MetricAlertRule> kv in src.Rules)
                dst.Rules[kv.Key] = kv.Value.Clone();
        }
    }
}
