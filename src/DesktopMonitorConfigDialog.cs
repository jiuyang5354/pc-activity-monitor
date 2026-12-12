using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Modern flat configuration dialog for Desktop Monitor Mode (Top-Edge Liquid Notch / Capsule,
    /// Taskbar Strip, Floating Island), LiteMonitor-style granular customization (click-through,
    /// lock position, multi-monitor, density, opacity, font scale, net unit, metric reorder &amp;
    /// custom short labels), Argus-style thermal hysteresis alerts, and sensor source diagnostics.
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

        private static readonly DesktopWidgetMode[] ModeOrder = new DesktopWidgetMode[]
        {
            DesktopWidgetMode.Off,
            DesktopWidgetMode.FloatingIsland,
            DesktopWidgetMode.Both,
            DesktopWidgetMode.TaskbarBar
        };

        private readonly HudDisplayConfig _workingDisplay;
        private readonly AlertPolicy _workingAlert;
        private readonly HardwareSensorSnapshot _latestSensors;

        private readonly SegmentedTabControl _segTabs = new SegmentedTabControl();
        private readonly Panel _cardHost = new Panel();
        private readonly Panel[] _pages = new Panel[4];
        private int _footerTopY;

        // Tab 1: Mode & Liquid Glass 4-Edge Fusion (05-liquid-dock)
        private readonly ComboBox _modeCombo = new ComboBox();
        private readonly ComboBox _dockEdgeCombo = new ComboBox();
        private static readonly int[] DockEdgeOrder = new int[] { 1, 3, 4, 2, 0 };
        private readonly CheckBox _notchHoverCheck = new CheckBox();
        private readonly CheckBox _autoHideCheck = new CheckBox();
        private readonly NumericUpDown _smoothKBox = new NumericUpDown();
        private readonly NumericUpDown _detachBox = new NumericUpDown();
        private readonly NumericUpDown _snapBox = new NumericUpDown();
        private readonly ComboBox _monitorCombo = new ComboBox();
        private readonly CheckBox _clickThroughCheck = new CheckBox();
        private readonly CheckBox _lockPosCheck = new CheckBox();
        private readonly CheckBox _hudEdgeAutoHideCheck = new CheckBox();
        private readonly ComboBox _densityCombo = new ComboBox();
        private readonly ComboBox _netUnitCombo = new ComboBox();
        private readonly NumericUpDown _opacityBox = new NumericUpDown();
        private readonly NumericUpDown _fontScaleBox = new NumericUpDown();

        // Tab 2: Metric Slots, Reorder & Custom Labels
        private readonly ComboBox _hudHeroCombo = new ComboBox();
        private readonly ComboBox _hudSecCombo = new ComboBox();
        private readonly ComboBox[] _hudDetailCombos = new ComboBox[4];
        private readonly CheckedListBox _taskbarList = new CheckedListBox();
        private readonly CheckBox _twoLineCheck = new CheckBox();
        private readonly TextBox _customLabelBox = new TextBox();
        private readonly Button _applyLabelBtn = new Button();
        private readonly Button _resetOffsetBtn = new Button();

        // Tab 3: Alerts & Argus Hysteresis
        private readonly CheckBox _colorWarnCheck = new CheckBox();
        private readonly CheckBox _popupEnabledCheck = new CheckBox();
        private readonly NumericUpDown _cooldownBox = new NumericUpDown();
        private readonly NumericUpDown _tempHystBox = new NumericUpDown();
        private readonly NumericUpDown _pctHystBox = new NumericUpDown();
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
            ClientSize = Theme.SSize(620, 584);
            BackColor = Theme.Canvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            Icon = NativeChrome.CreateAppIcon();
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

            BuildUi();
            LoadValuesToUi();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeChrome.Apply(this, Theme.IsDark);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            NativeChrome.Apply(this, Theme.IsDark);
            AnimationScheduler.Wake();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            // Clean rounded card frame around the active tab page
            var cardBorderRect = new Rectangle(_cardHost.Left - 1, _cardHost.Top - 1, _cardHost.Width + 1, _cardHost.Height + 1);
            Theme.DrawRoundedCard(g, cardBorderRect, Theme.Sf(8f), Theme.CardSurface, Theme.Hairline, false);

            // Architectural footer band matching UpdateDialog & MonitorWindow
            var footerRect = new Rectangle(0, _footerTopY, ClientSize.Width, ClientSize.Height - _footerTopY);
            using (var fBg = new SolidBrush(Theme.CardSurface))
            {
                g.FillRectangle(fBg, footerRect);
            }
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, 0, _footerTopY, ClientSize.Width, _footerTopY);
            }
        }

        private void BuildUi()
        {
            int pad = Theme.S(18);
            int footerH = Theme.S(58);
            _footerTopY = ClientSize.Height - footerH;

            // Modern Kora SegmentedTabControl header (zero bright-white Win32 TabControl strip!)
            int segH = Theme.S(32);
            _segTabs.Bounds = new Rectangle(pad, Theme.S(14), ClientSize.Width - pad * 2, segH);
            _segTabs.SetItems(
                new SegmentedTabItem { Value = "0", Label = "桌面形态与外观", Icon = IconKind.Hud },
                new SegmentedTabItem { Value = "1", Label = "指标与排序", Icon = IconKind.Timeline },
                new SegmentedTabItem { Value = "2", Label = "阈值与防抖", Icon = IconKind.Alert },
                new SegmentedTabItem { Value = "3", Label = "传感器源", Icon = IconKind.Cpu }
            );
            _segTabs.SelectByValue("0", false);
            _segTabs.SelectedIndexChanged += delegate
            {
                int idx = Math.Max(0, Math.Min(_pages.Length - 1, _segTabs.SelectedIndex));
                for (int i = 0; i < _pages.Length; i++)
                {
                    if (_pages[i] != null) _pages[i].Visible = (i == idx);
                }
            };
            Controls.Add(_segTabs);

            int cardTop = _segTabs.Bottom + Theme.S(12);
            int cardH = Math.Max(Theme.S(260), _footerTopY - cardTop - Theme.S(14));
            _cardHost.Bounds = new Rectangle(pad + 1, cardTop + 1, ClientSize.Width - pad * 2 - 2, cardH - 2);
            _cardHost.BackColor = Theme.CardSurface;
            _cardHost.ForeColor = Theme.TextPrimary;
            Controls.Add(_cardHost);

            for (int i = 0; i < _pages.Length; i++)
            {
                var p = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.CardSurface,
                    ForeColor = Theme.TextPrimary,
                    Visible = (i == 0),
                    AutoScroll = true
                };
                _pages[i] = p;
                _cardHost.Controls.Add(p);
            }

            BuildModeAndAppearanceTab(_pages[0]);
            BuildMetricsTab(_pages[1]);
            BuildAlertsTab(_pages[2]);
            BuildSourcesTab(_pages[3]);

            for (int i = 0; i < _pages.Length; i++)
            {
                StyleChildInputsRecursive(_pages[i]);
            }

            int btnH = Theme.S(32);
            int btnY = _footerTopY + (footerH - btnH) / 2;

            var okBtn = new ActionButtonControl
            {
                Text = "保存并应用",
                Icon = IconKind.Check,
                Variant = ActionButtonControl.ButtonVariant.Primary,
                Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(112), btnY, Theme.S(112), btnH)
            };
            okBtn.Click += delegate
            {
                if (CollectUiToWorking())
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };

            var cancelBtn = new ActionButtonControl
            {
                Text = "取消",
                Variant = ActionButtonControl.ButtonVariant.Secondary,
                Bounds = new Rectangle(okBtn.Left - Theme.S(8) - Theme.S(76), btnY, Theme.S(76), btnH)
            };
            cancelBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };

            var resetBtn = new ActionButtonControl
            {
                Text = "恢复默认",
                Icon = IconKind.Refresh,
                Variant = ActionButtonControl.ButtonVariant.Subtle,
                Bounds = new Rectangle(pad, btnY, Theme.S(96), btnH)
            };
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
        }

        private static void StyleChildInputsRecursive(Control root)
        {
            if (root == null) return;
            foreach (Control c in root.Controls)
            {
                if (c is ComboBox)
                {
                    var cb = (ComboBox)c;
                    cb.FlatStyle = FlatStyle.Flat;
                    cb.BackColor = Theme.IsDark ? Theme.Raised : Theme.CardSurface;
                    cb.ForeColor = Theme.TextPrimary;
                }
                else if (c is NumericUpDown)
                {
                    var n = (NumericUpDown)c;
                    n.BorderStyle = BorderStyle.FixedSingle;
                    n.BackColor = Theme.IsDark ? Theme.Raised : Theme.CardSurface;
                    n.ForeColor = Theme.TextPrimary;
                }
                else if (c is TextBox)
                {
                    var tb = (TextBox)c;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    tb.BackColor = Theme.IsDark ? Theme.Raised : Theme.CardSurface;
                    tb.ForeColor = Theme.TextPrimary;
                }
                else if (c is CheckedListBox)
                {
                    var clb = (CheckedListBox)c;
                    clb.BorderStyle = BorderStyle.FixedSingle;
                    clb.BackColor = Theme.IsDark ? Theme.Well : Theme.Card;
                    clb.ForeColor = Theme.TextPrimary;
                }
                else if (c is CheckBox)
                {
                    c.ForeColor = Theme.TextPrimary;
                    c.BackColor = Theme.CardSurface;
                }
                if (c.HasChildren) StyleChildInputsRecursive(c);
            }
        }

        private void BuildModeAndAppearanceTab(Panel page)
        {
            int x = Theme.S(14);
            int y = Theme.S(12);
            int w = ClientSize.Width - Theme.S(68);
            int halfW = (w - Theme.S(14)) / 2;

            AddSectionHeader(page, "桌面常驻形态（液态玻璃三页悬浮岛 / 任务栏快捷监测图标）", x, y);
            y += Theme.S(24);

            AddLabel(page, "显示模式：", x, y + Theme.S(3), Theme.S(84));
            _modeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _modeCombo.Bounds = new Rectangle(x + Theme.S(88), y, w - Theme.S(88), Theme.S(24));
            _modeCombo.Items.AddRange(new object[]
            {
                "关闭桌面监控",
                "液态玻璃悬浮岛（默认贴顶融框 · 3页控制中心）",
                "液态玻璃悬浮岛 + 任务栏快捷图标（推荐）",
                "仅任务栏快捷图标（低侵入 · 点击弹出面板）"
            });
            page.Controls.Add(_modeCombo);
            y += Theme.S(34);

            AddSectionHeader(page, "悬浮岛液化贴边物理与吸附阈值（05-liquid-dock）", x, y);
            y += Theme.S(24);

            AddLabel(page, "贴边位置：", x, y + Theme.S(3), Theme.S(84));
            _dockEdgeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _dockEdgeCombo.Bounds = new Rectangle(x + Theme.S(88), y, halfW - Theme.S(88), Theme.S(24));
            _dockEdgeCombo.Items.AddRange(new object[]
            {
                "融入顶部边框（横向胶囊）",
                "融入左侧边框（竖向侧条）",
                "融入右侧边框（竖向侧条）",
                "融入底部任务栏边缘",
                "自由悬浮（不贴边）"
            });
            page.Controls.Add(_dockEdgeCombo);

            AddLabel(page, "挂载屏幕：", x + halfW + Theme.S(14), y + Theme.S(3), Theme.S(76));
            _monitorCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _monitorCombo.Bounds = new Rectangle(x + halfW + Theme.S(92), y, halfW - Theme.S(78), Theme.S(24));
            _monitorCombo.Items.Add("主显示器（自动）");
            Screen[] screens = Screen.AllScreens;
            if (screens != null)
            {
                for (int i = 0; i < screens.Length; i++)
                {
                    Screen s = screens[i];
                    _monitorCombo.Items.Add("显示器 " + (i + 1) + (s.Primary ? " [主] " : " ") + s.Bounds.Width + "×" + s.Bounds.Height);
                }
            }
            page.Controls.Add(_monitorCombo);
            y += Theme.S(32);

            _notchHoverCheck.Text = "悬停 180ms 自动弹簧展开控制中心";
            _notchHoverCheck.AutoSize = true;
            _notchHoverCheck.Location = new Point(x, y);
            page.Controls.Add(_notchHoverCheck);

            _autoHideCheck.Text = "全屏游戏 / 视频时自动隐藏";
            _autoHideCheck.AutoSize = true;
            _autoHideCheck.Location = new Point(x + halfW + Theme.S(14), y);
            page.Controls.Add(_autoHideCheck);
            y += Theme.S(28);

            // 05-liquid-dock physics tuning row
            int thirdW = (w - Theme.S(16)) / 3;
            AddLabel(page, "融合 k：", x, y + Theme.S(3), Theme.S(54));
            _smoothKBox.Minimum = 12; _smoothKBox.Maximum = 44;
            _smoothKBox.Bounds = new Rectangle(x + Theme.S(56), y, thirdW - Theme.S(60), Theme.S(22));
            page.Controls.Add(_smoothKBox);

            AddLabel(page, "拉断 px：", x + thirdW + Theme.S(8), y + Theme.S(3), Theme.S(60));
            _detachBox.Minimum = 24; _detachBox.Maximum = 96;
            _detachBox.Bounds = new Rectangle(x + thirdW + Theme.S(70), y, thirdW - Theme.S(72), Theme.S(22));
            page.Controls.Add(_detachBox);

            AddLabel(page, "回吸 px：", x + (thirdW + Theme.S(8)) * 2, y + Theme.S(3), Theme.S(60));
            _snapBox.Minimum = 10; _snapBox.Maximum = 56;
            _snapBox.Bounds = new Rectangle(x + (thirdW + Theme.S(8)) * 2 + Theme.S(62), y, thirdW - Theme.S(62), Theme.S(22));
            page.Controls.Add(_snapBox);
            y += Theme.S(36);

            AddSectionHeader(page, "全局精细排版与交互控制（参考 LiteMonitor）", x, y);
            y += Theme.S(24);

            AddLabel(page, "信息密度：", x, y + Theme.S(3), Theme.S(84));
            _densityCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _densityCombo.Bounds = new Rectangle(x + Theme.S(88), y, halfW - Theme.S(88), Theme.S(24));
            _densityCombo.Items.AddRange(new object[] { "紧致 (Compact)", "标准 (Standard)", "宽松 (Relaxed)" });
            page.Controls.Add(_densityCombo);

            AddLabel(page, "网速单位：", x + halfW + Theme.S(14), y + Theme.S(3), Theme.S(76));
            _netUnitCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _netUnitCombo.Bounds = new Rectangle(x + halfW + Theme.S(92), y, halfW - Theme.S(78), Theme.S(24));
            _netUnitCombo.Items.AddRange(new object[] { "自动 (KB/s · MB/s)", "固定 MB/s", "固定 Mbps" });
            page.Controls.Add(_netUnitCombo);
            y += Theme.S(32);

            AddLabel(page, "透明度 %：", x, y + Theme.S(3), Theme.S(84));
            _opacityBox.Minimum = 60; _opacityBox.Maximum = 100; _opacityBox.Increment = 2;
            _opacityBox.Bounds = new Rectangle(x + Theme.S(88), y, Theme.S(78), Theme.S(22));
            page.Controls.Add(_opacityBox);

            AddLabel(page, "字号缩放 %：", x + halfW + Theme.S(14), y + Theme.S(3), Theme.S(84));
            _fontScaleBox.Minimum = 85; _fontScaleBox.Maximum = 125; _fontScaleBox.Increment = 5;
            _fontScaleBox.Bounds = new Rectangle(x + halfW + Theme.S(100), y, Theme.S(78), Theme.S(22));
            page.Controls.Add(_fontScaleBox);
            y += Theme.S(32);

            _clickThroughCheck.Text = "鼠标穿透（不拦截底层点击 · 按 Ctrl+Alt+L 或托盘随时开关）";
            _clickThroughCheck.AutoSize = true;
            _clickThroughCheck.Location = new Point(x, y);
            page.Controls.Add(_clickThroughCheck);
            y += Theme.S(26);

            _lockPosCheck.Text = "锁定桌面组件位置（防止日常误拖偏移）";
            _lockPosCheck.AutoSize = true;
            _lockPosCheck.Location = new Point(x, y);
            page.Controls.Add(_lockPosCheck);
            y += Theme.S(26);

            _hudEdgeAutoHideCheck.Text = "悬浮岛贴边自动收纳（仅留 9px 边缘感应条，悬停滑出，适合全屏软件）";
            _hudEdgeAutoHideCheck.AutoSize = true;
            _hudEdgeAutoHideCheck.Location = new Point(x, y);
            page.Controls.Add(_hudEdgeAutoHideCheck);
        }

        private void BuildMetricsTab(Panel page)
        {
            int x = Theme.S(14);
            int y = Theme.S(10);
            int w = ClientSize.Width - Theme.S(68);
            int halfW = (w - Theme.S(12)) / 2;

            AddSectionHeader(page, "液态玻璃悬浮岛指标（折叠主/副 + 展开遥测页 4 详情槽）", x, y);
            y += Theme.S(24);

            AddLabel(page, "折叠主：", x, y + Theme.S(3), Theme.S(56));
            SetupMetricCombo(_hudHeroCombo, x + Theme.S(58), y, halfW - Theme.S(58));
            page.Controls.Add(_hudHeroCombo);

            AddLabel(page, "侧条/副：", x + halfW + Theme.S(12), y + Theme.S(3), Theme.S(58));
            SetupMetricCombo(_hudSecCombo, x + halfW + Theme.S(72), y, halfW - Theme.S(60));
            page.Controls.Add(_hudSecCombo);
            y += Theme.S(30);

            for (int i = 0; i < 4; i++)
            {
                int col = i % 2;
                int row = i / 2;
                int rx = col == 0 ? x : (x + halfW + Theme.S(12));
                int ry = y + row * Theme.S(28);
                AddLabel(page, "展开 " + (i + 1) + "：", rx, ry + Theme.S(3), Theme.S(56));
                _hudDetailCombos[i] = new ComboBox();
                SetupMetricCombo(_hudDetailCombos[i], rx + Theme.S(58), ry, halfW - Theme.S(58));
                page.Controls.Add(_hudDetailCombos[i]);
            }
            y += Theme.S(64);

            AddSectionHeader(page, "任务栏监控条（勾选 1–5 项 · 支持上下排序与自定义短标签）", x, y);
            y += Theme.S(24);

            int listW = w - Theme.S(126);
            _taskbarList.CheckOnClick = true;
            _taskbarList.Bounds = new Rectangle(x, y, listW, Theme.S(180));
            _taskbarList.BackColor = Theme.Well;
            _taskbarList.ForeColor = Theme.TextPrimary;
            _taskbarList.BorderStyle = BorderStyle.FixedSingle;
            _taskbarList.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (e.NewValue == CheckState.Checked && _taskbarList.CheckedItems.Count >= 5)
                {
                    e.NewValue = CheckState.Unchecked;
                }
            };
            _taskbarList.SelectedIndexChanged += delegate { SyncSelectedMetricCustomLabel(); };
            page.Controls.Add(_taskbarList);

            int sideX = x + listW + Theme.S(10);
            int sideW = Theme.S(116);
            var upBtn = MakeActionButton("↑ 上移顺序", false);
            upBtn.Bounds = new Rectangle(sideX, y, sideW, Theme.S(26));
            upBtn.Click += delegate { MoveSelectedTaskbarItem(-1); };
            page.Controls.Add(upBtn);

            var downBtn = MakeActionButton("↓ 下移顺序", false);
            downBtn.Bounds = new Rectangle(sideX, y + Theme.S(30), sideW, Theme.S(26));
            downBtn.Click += delegate { MoveSelectedTaskbarItem(1); };
            page.Controls.Add(downBtn);

            AddLabel(page, "自定义短标签：", sideX, y + Theme.S(62), sideW);
            _customLabelBox.Bounds = new Rectangle(sideX, y + Theme.S(82), sideW, Theme.S(22));
            _customLabelBox.MaxLength = 8;
            page.Controls.Add(_customLabelBox);

            _applyLabelBtn.Text = "应用标签";
            _applyLabelBtn.FlatStyle = FlatStyle.Flat;
            _applyLabelBtn.Font = Theme.FontSmall;
            _applyLabelBtn.Bounds = new Rectangle(sideX, y + Theme.S(106), sideW, Theme.S(22));
            _applyLabelBtn.Click += delegate { ApplySelectedMetricCustomLabel(); };
            page.Controls.Add(_applyLabelBtn);

            y += Theme.S(136);

            _twoLineCheck.Text = "任务栏双行紧凑排版";
            _twoLineCheck.AutoSize = true;
            _twoLineCheck.Location = new Point(x, y + Theme.S(2));
            page.Controls.Add(_twoLineCheck);

            _resetOffsetBtn.Text = "重置任务栏偏移";
            _resetOffsetBtn.FlatStyle = FlatStyle.Flat;
            _resetOffsetBtn.Font = Theme.FontSmall;
            _resetOffsetBtn.Bounds = new Rectangle(x + w - Theme.S(112), y, Theme.S(112), Theme.S(24));
            _resetOffsetBtn.Click += delegate { _workingDisplay.TaskbarOffsetX = 0; _resetOffsetBtn.Text = "偏移已归零"; };
            page.Controls.Add(_resetOffsetBtn);
        }

        private void BuildAlertsTab(Panel page)
        {
            int x = Theme.S(14);
            int y = Theme.S(10);

            _colorWarnCheck.Text = "达到预警 / 严重数值时自动变色（琥珀 / 红）";
            _colorWarnCheck.AutoSize = true;
            _colorWarnCheck.Location = new Point(x, y);
            page.Controls.Add(_colorWarnCheck);
            y += Theme.S(24);

            _popupEnabledCheck.Text = "达到严重数值时弹出提醒弹窗（可一键静音或关闭）";
            _popupEnabledCheck.AutoSize = true;
            _popupEnabledCheck.Location = new Point(x, y);
            page.Controls.Add(_popupEnabledCheck);
            y += Theme.S(26);

            AddLabel(page, "弹窗冷却(秒)：", x, y + Theme.S(3), Theme.S(96));
            _cooldownBox.Minimum = 10; _cooldownBox.Maximum = 3600; _cooldownBox.Increment = 10;
            _cooldownBox.Bounds = new Rectangle(x + Theme.S(98), y, Theme.S(64), Theme.S(22));
            page.Controls.Add(_cooldownBox);

            AddLabel(page, "温度回差(°C)：", x + Theme.S(178), y + Theme.S(3), Theme.S(94));
            _tempHystBox.Minimum = 0; _tempHystBox.Maximum = 15; _tempHystBox.DecimalPlaces = 0;
            _tempHystBox.Bounds = new Rectangle(x + Theme.S(274), y, Theme.S(54), Theme.S(22));
            page.Controls.Add(_tempHystBox);

            AddLabel(page, "占比回差(%)：", x + Theme.S(344), y + Theme.S(3), Theme.S(90));
            _pctHystBox.Minimum = 0; _pctHystBox.Maximum = 20; _pctHystBox.DecimalPlaces = 0;
            _pctHystBox.Bounds = new Rectangle(x + Theme.S(436), y, Theme.S(54), Theme.S(22));
            page.Controls.Add(_pctHystBox);
            y += Theme.S(32);

            AddLabel(page, "启用与指标", x, y, Theme.S(172));
            AddLabel(page, "预警变色阈值", x + Theme.S(184), y, Theme.S(120));
            AddLabel(page, "严重弹窗阈值", x + Theme.S(320), y, Theme.S(120));
            y += Theme.S(22);

            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                MetricDefinition d = defs[i];
                if (!d.Alertable) continue;

                var cb = new CheckBox
                {
                    Text = d.DisplayName + " (" + d.Unit + (d.LowerIsWorse ? " ≤" : " ≥") + ")",
                    Bounds = new Rectangle(x, y + Theme.S(2), Theme.S(176), Theme.S(22)),
                    Font = Theme.FontSmall
                };
                var warn = new NumericUpDown
                {
                    Minimum = (decimal)d.MinThreshold,
                    Maximum = (decimal)d.MaxThreshold,
                    Bounds = new Rectangle(x + Theme.S(184), y, Theme.S(96), Theme.S(22)),
                    Font = Theme.FontMonoSmall
                };
                var crit = new NumericUpDown
                {
                    Minimum = (decimal)d.MinThreshold,
                    Maximum = (decimal)d.MaxThreshold,
                    Bounds = new Rectangle(x + Theme.S(320), y, Theme.S(96), Theme.S(22)),
                    Font = Theme.FontMonoSmall
                };

                page.Controls.Add(cb);
                page.Controls.Add(warn);
                page.Controls.Add(crit);
                _alertRows.Add(new AlertRowUi { Id = d.Id, EnabledBox = cb, WarnBox = warn, CritBox = crit });
                y += Theme.S(28);
            }
        }

        private void BuildSourcesTab(Panel page)
        {
            int x = Theme.S(14);
            int y = Theme.S(14);
            int w = ClientSize.Width - Theme.S(68);

            AddSectionHeader(page, "当前硬件与无线传感器状态（零驱动纯用户态）", x, y);
            y += Theme.S(28);

            var sb = new System.Text.StringBuilder();
            HardwareSensorSnapshot s = _latestSensors;
            bool isAdmin = HardwareSensorSampler.IsRunningAsAdministrator();
            sb.AppendLine("• 运行权限：" + (isAdmin ? "管理员模式（已解锁完整硬盘 NVMe/SMART 与 ACPI 传感器）" : "标准用户模式（硬盘 SMART 温度与部分主板 ACPI 需管理员权限）"));
            sb.AppendLine("• 当前生效源：" + (s != null && !string.IsNullOrEmpty(s.SourceSummary) ? s.SourceSummary : "等待首次采样"));
            sb.AppendLine("• CPU 实时频率：" + (s != null && s.CpuFreqGhz.HasValue ? (s.CpuFreqGhz.Value.ToString("0.00", CultureInfo.InvariantCulture) + " GHz") : "暂不可用"));
            sb.AppendLine("• CPU 温度：" + (s != null && s.CpuTempC.HasValue ? (s.CpuTempC.Value.ToString("0.0", CultureInfo.InvariantCulture) + "°C" + (s.AcpiThermalActive ? " (ACPI 热区)" : (s.HwInfoActive ? " (HWiNFO)" : (s.LibreHmActive ? " (LibreHM)" : "")))) : "主板未开放 ACPI 热区（可桥接 HWiNFO / LibreHM）"));
            sb.AppendLine("• NVIDIA NVML：" + (s != null && s.NvmlActive ? ("已连接 (" + (s.GpuName ?? "NVIDIA GPU") + ")") : "未检测到 nvml.dll"));
            sb.AppendLine("• 磁盘 NVMe/SMART 温度：" + (s != null && s.DiskTempC.HasValue ? (s.DiskTempC.Value.ToString("0", CultureInfo.InvariantCulture) + "°C") : (isAdmin ? "当前控制器未暴露温度属性" : "需管理员权限读取 NVMe / SMART（可点下方按钮提权重启）")));
            sb.AppendLine("• 蓝牙外设电量：已启用 Windows 原生 PnP 电量读取（DEVPKEY_Bluetooth_Battery，零驱动）");
            sb.AppendLine("• HWiNFO / LibreHM 桥接：" + (s != null && (s.HwInfoActive || s.LibreHmActive) ? "已自动连接并补全传感器" : "未检测到运行中的 HWiNFO 共享内存或 LibreHardwareMonitor WMI"));
            sb.AppendLine();
            sb.AppendLine("说明：为避免触发 Windows 安全中心/内核隔离误报，Kora 坚持不捆绑高危内核驱动（如 WinRing0）；若需读取全核心 CPU 封装温度或被权限拦截的硬盘 SMART，点击下方以管理员身份重启，或后台开启 HWiNFO（Shared Memory）/ LibreHardwareMonitor 即可自动接管。");

            page.Controls.Add(new Label
            {
                Text = sb.ToString(),
                Bounds = new Rectangle(x, y, w, Theme.S(276)),
                Font = Theme.FontBody,
                ForeColor = Theme.TextSecondary
            });

            if (!isAdmin)
            {
                var adminBtn = new ActionButtonControl
                {
                    Text = "以管理员身份重启（解锁完整硬盘 / ACPI 温度）",
                    Icon = IconKind.Cpu,
                    Variant = ActionButtonControl.ButtonVariant.Subtle,
                    Bounds = new Rectangle(x, y + Theme.S(284), Math.Min(w, Theme.S(340)), Theme.S(32))
                };
                adminBtn.Click += delegate
                {
                    try
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = Application.ExecutablePath,
                            Arguments = "--elevated-restart",
                            UseShellExecute = true,
                            Verb = "runas"
                        };
                        System.Diagnostics.Process.Start(psi);
                        Environment.Exit(0);
                    }
                    catch (Exception) { }
                };
                page.Controls.Add(adminBtn);
            }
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

        private void PopulateTaskbarListOrdered()
        {
            _taskbarList.Items.Clear();
            var added = new HashSet<MonitorMetricId>();
            // First add user's currently selected items in their exact saved order
            for (int i = 0; i < _workingDisplay.TaskbarMetrics.Count; i++)
            {
                MonitorMetricId id = _workingDisplay.TaskbarMetrics[i];
                if (added.Add(id))
                {
                    MetricDefinition d = MonitorMetricCatalog.GetDefinition(id);
                    int idx = _taskbarList.Items.Add(new MetricComboItem { Id = id, Text = FormatMetricListCaption(d) });
                    _taskbarList.SetItemChecked(idx, true);
                }
            }
            // Then append remaining metrics unchecked
            MetricDefinition[] defs = MonitorMetricCatalog.GetAll();
            for (int i = 0; i < defs.Length; i++)
            {
                if (added.Add(defs[i].Id))
                {
                    _taskbarList.Items.Add(new MetricComboItem { Id = defs[i].Id, Text = FormatMetricListCaption(defs[i]) });
                }
            }
            if (_taskbarList.Items.Count > 0) _taskbarList.SelectedIndex = 0;
        }

        private string FormatMetricListCaption(MetricDefinition d)
        {
            string shortLbl = _workingDisplay.ResolveShortLabel(d.Id, d.ShortLabel);
            return d.DisplayName + "  [" + shortLbl + "]";
        }

        private void MoveSelectedTaskbarItem(int delta)
        {
            int idx = _taskbarList.SelectedIndex;
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _taskbarList.Items.Count) return;

            object item = _taskbarList.Items[idx];
            bool wasChecked = _taskbarList.GetItemChecked(idx);
            _taskbarList.Items.RemoveAt(idx);
            _taskbarList.Items.Insert(target, item);
            _taskbarList.SetItemChecked(target, wasChecked);
            _taskbarList.SelectedIndex = target;
        }

        private void SyncSelectedMetricCustomLabel()
        {
            MetricComboItem item = _taskbarList.SelectedItem as MetricComboItem;
            if (item == null) { _customLabelBox.Text = ""; return; }
            MetricDefinition d = MonitorMetricCatalog.GetDefinition(item.Id);
            _customLabelBox.Text = _workingDisplay.ResolveShortLabel(item.Id, d.ShortLabel);
        }

        private void ApplySelectedMetricCustomLabel()
        {
            int idx = _taskbarList.SelectedIndex;
            MetricComboItem item = _taskbarList.SelectedItem as MetricComboItem;
            if (idx < 0 || item == null) return;
            string txt = (_customLabelBox.Text ?? "").Trim();
            MetricDefinition d = MonitorMetricCatalog.GetDefinition(item.Id);
            if (string.IsNullOrEmpty(txt) || txt == d.ShortLabel)
                _workingDisplay.CustomShortLabels.Remove(item.Id);
            else
                _workingDisplay.CustomShortLabels[item.Id] = txt;

            bool chk = _taskbarList.GetItemChecked(idx);
            item.Text = FormatMetricListCaption(d);
            _taskbarList.Items[idx] = item;
            _taskbarList.SetItemChecked(idx, chk);
        }

        private void LoadValuesToUi()
        {
            int modeIdx = Array.IndexOf(ModeOrder, _workingDisplay.Mode);
            _modeCombo.SelectedIndex = modeIdx >= 0 ? modeIdx : 1;
            int edgeIdx = Array.IndexOf(DockEdgeOrder, _workingDisplay.HudDockedEdge);
            _dockEdgeCombo.SelectedIndex = edgeIdx >= 0 ? edgeIdx : 0;
            _notchHoverCheck.Checked = _workingDisplay.NotchHoverExpand;
            _autoHideCheck.Checked = _workingDisplay.HudAutoHideFullscreen || _workingDisplay.TaskbarAutoHideFullscreen || _workingDisplay.NotchAutoHideFullscreen;
            _smoothKBox.Value = ClampDec(_workingDisplay.NotchSmoothK, _smoothKBox.Minimum, _smoothKBox.Maximum);
            _detachBox.Value = ClampDec(_workingDisplay.NotchDetachThreshold, _detachBox.Minimum, _detachBox.Maximum);
            _snapBox.Value = ClampDec(_workingDisplay.NotchSnapThreshold, _snapBox.Minimum, _snapBox.Maximum);

            int monIdx = _workingDisplay.MonitorIndex + 1;
            if (monIdx < 0 || monIdx >= _monitorCombo.Items.Count) monIdx = 0;
            _monitorCombo.SelectedIndex = monIdx;

            _densityCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)_workingDisplay.Density));
            _netUnitCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)_workingDisplay.NetUnitMode));
            _opacityBox.Value = ClampDec(_workingDisplay.WidgetOpacityPercent, _opacityBox.Minimum, _opacityBox.Maximum);
            _fontScaleBox.Value = ClampDec(_workingDisplay.FontScalePercent, _fontScaleBox.Minimum, _fontScaleBox.Maximum);
            _clickThroughCheck.Checked = _workingDisplay.WidgetClickThrough;
            _lockPosCheck.Checked = _workingDisplay.WidgetLockPosition;
            _hudEdgeAutoHideCheck.Checked = _workingDisplay.HudEdgeAutoHide;

            SelectMetricCombo(_hudHeroCombo, _workingDisplay.HudHeroMetric);
            SelectMetricCombo(_hudSecCombo, _workingDisplay.HudSecondaryMetric);
            for (int i = 0; i < 4; i++)
            {
                SelectMetricCombo(_hudDetailCombos[i], _workingDisplay.HudDetailMetrics[i]);
            }

            PopulateTaskbarListOrdered();
            _twoLineCheck.Checked = _workingDisplay.TaskbarTwoLine;

            _colorWarnCheck.Checked = _workingAlert.ColorHighlightEnabled;
            _popupEnabledCheck.Checked = _workingAlert.PopupEnabled;
            _cooldownBox.Value = ClampDec(_workingAlert.CooldownSeconds, _cooldownBox.Minimum, _cooldownBox.Maximum);
            _tempHystBox.Value = ClampDec(_workingAlert.TempHysteresisC, _tempHystBox.Minimum, _tempHystBox.Maximum);
            _pctHystBox.Value = ClampDec(_workingAlert.PercentHysteresis, _pctHystBox.Minimum, _pctHystBox.Maximum);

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
            int mIdx = Math.Max(0, Math.Min(ModeOrder.Length - 1, _modeCombo.SelectedIndex));
            _workingDisplay.Mode = ModeOrder[mIdx];
            if (_workingDisplay.Mode != DesktopWidgetMode.Off)
                _workingDisplay.PreferredMode = _workingDisplay.Mode;

            int eIdx = Math.Max(0, Math.Min(DockEdgeOrder.Length - 1, _dockEdgeCombo.SelectedIndex));
            _workingDisplay.HudDockedEdge = DockEdgeOrder[eIdx];
            _workingDisplay.NotchHoverExpand = _notchHoverCheck.Checked;
            _workingDisplay.NotchAutoHideFullscreen = _autoHideCheck.Checked;
            _workingDisplay.TaskbarAutoHideFullscreen = _autoHideCheck.Checked;
            _workingDisplay.HudAutoHideFullscreen = _autoHideCheck.Checked;
            _workingDisplay.NotchSmoothK = (int)_smoothKBox.Value;
            _workingDisplay.NotchDetachThreshold = (int)_detachBox.Value;
            _workingDisplay.NotchSnapThreshold = (int)_snapBox.Value;
            _workingDisplay.MonitorIndex = _monitorCombo.SelectedIndex - 1;
            _workingDisplay.Density = (WidgetDensity)Math.Max(0, Math.Min(2, _densityCombo.SelectedIndex));
            _workingDisplay.NetUnitMode = (NetRateUnitMode)Math.Max(0, Math.Min(2, _netUnitCombo.SelectedIndex));
            _workingDisplay.WidgetOpacityPercent = (int)_opacityBox.Value;
            _workingDisplay.FontScalePercent = (int)_fontScaleBox.Value;
            _workingDisplay.WidgetClickThrough = _clickThroughCheck.Checked;
            _workingDisplay.WidgetLockPosition = _lockPosCheck.Checked;
            _workingDisplay.HudEdgeAutoHide = _hudEdgeAutoHideCheck.Checked;

            _workingDisplay.HudHeroMetric = ReadMetricCombo(_hudHeroCombo, MonitorMetricId.CpuUsage);
            _workingDisplay.HudSecondaryMetric = ReadMetricCombo(_hudSecCombo, MonitorMetricId.MemUsage);
            for (int i = 0; i < 4; i++)
            {
                _workingDisplay.HudDetailMetrics[i] = ReadMetricCombo(_hudDetailCombos[i], _workingDisplay.HudDetailMetrics[i]);
            }

            // Preserve user's ordered checklist sequence!
            var selectedBar = new List<MonitorMetricId>();
            for (int i = 0; i < _taskbarList.Items.Count && selectedBar.Count < 5; i++)
            {
                if (!_taskbarList.GetItemChecked(i)) continue;
                MetricComboItem item = _taskbarList.Items[i] as MetricComboItem;
                if (item != null && !selectedBar.Contains(item.Id)) selectedBar.Add(item.Id);
            }
            if (selectedBar.Count == 0)
            {
                MessageBox.Show(this, "任务栏监控条请至少勾选 1 项指标。", BrandAsset.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            _workingDisplay.TaskbarMetrics = selectedBar;
            _workingDisplay.TaskbarTwoLine = _twoLineCheck.Checked;
            _workingDisplay.Normalize();

            _workingAlert.ColorHighlightEnabled = _colorWarnCheck.Checked;
            _workingAlert.PopupEnabled = _popupEnabledCheck.Checked;
            _workingAlert.CooldownSeconds = (int)_cooldownBox.Value;
            _workingAlert.TempHysteresisC = (double)_tempHystBox.Value;
            _workingAlert.PercentHysteresis = (double)_pctHystBox.Value;

            for (int i = 0; i < _alertRows.Count; i++)
            {
                AlertRowUi row = _alertRows[i];
                MetricAlertRule rule;
                if (_workingAlert.Rules.TryGetValue(row.Id, out rule))
                {
                    rule.Enabled = row.EnabledBox.Checked;
                    double w = (double)row.WarnBox.Value;
                    double c = (double)row.CritBox.Value;
                    if (rule.LowerIsWorse) { if (c > w) c = w; }
                    else { if (c < w) c = w; }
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
            dst.NotchStyle = src.NotchStyle;
            dst.NotchMetrics = new List<MonitorMetricId>(src.NotchMetrics);
            dst.NotchHoverExpand = src.NotchHoverExpand;
            dst.NotchAutoHideFullscreen = src.NotchAutoHideFullscreen;
            dst.NotchSmoothK = src.NotchSmoothK;
            dst.NotchDetachThreshold = src.NotchDetachThreshold;
            dst.NotchSnapThreshold = src.NotchSnapThreshold;
            dst.HudDockedEdge = src.HudDockedEdge;
            dst.HudEdgeAutoHide = src.HudEdgeAutoHide;
            dst.HudAutoHideFullscreen = src.HudAutoHideFullscreen;
            dst.HudHeroMetric = src.HudHeroMetric;
            dst.HudSecondaryMetric = src.HudSecondaryMetric;
            dst.HudDetailMetrics = (MonitorMetricId[])src.HudDetailMetrics.Clone();
            dst.TaskbarMetrics = new List<MonitorMetricId>(src.TaskbarMetrics);
            dst.TaskbarTwoLine = src.TaskbarTwoLine;
            dst.TaskbarAutoHideFullscreen = src.TaskbarAutoHideFullscreen;
            dst.TaskbarOffsetX = src.TaskbarOffsetX;
            dst.WidgetClickThrough = src.WidgetClickThrough;
            dst.WidgetLockPosition = src.WidgetLockPosition;
            dst.MonitorIndex = src.MonitorIndex;
            dst.Density = src.Density;
            dst.WidgetOpacityPercent = src.WidgetOpacityPercent;
            dst.FontScalePercent = src.FontScalePercent;
            dst.NetUnitMode = src.NetUnitMode;
            dst.CustomShortLabels = new Dictionary<MonitorMetricId, string>(src.CustomShortLabels);
        }

        private static void CopyAlert(AlertPolicy src, AlertPolicy dst)
        {
            dst.ColorHighlightEnabled = src.ColorHighlightEnabled;
            dst.PopupEnabled = src.PopupEnabled;
            dst.CooldownSeconds = src.CooldownSeconds;
            dst.ConsecutiveSamplesRequired = src.ConsecutiveSamplesRequired;
            dst.TempHysteresisC = src.TempHysteresisC;
            dst.PercentHysteresis = src.PercentHysteresis;
            dst.Rules.Clear();
            foreach (KeyValuePair<MonitorMetricId, MetricAlertRule> kv in src.Rules)
                dst.Rules[kv.Key] = kv.Value.Clone();
        }
    }
}
