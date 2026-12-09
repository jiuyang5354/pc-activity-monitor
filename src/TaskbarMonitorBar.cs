using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PcActivityMonitor
{
    /// <summary>
    /// Low-intrusion Taskbar Monitor Strip compatible with both Windows 10 and Windows 11.
    /// Renders crisp premultiplied alpha glyphs docked cleanly over the empty taskbar band
    /// immediately to the left of the notification tray, adapts automatically to the system
    /// taskbar light/dark theme, supports Shift+Drag horizontal fine-tuning, and auto-hides
    /// whenever a fullscreen game or video is active.
    /// </summary>
    internal sealed class TaskbarMonitorBar : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int GWL_EXSTYLE = -20;
        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_SETTINGCHANGE = 0x001A;

        private readonly Timer _watchdog = new Timer { Interval = 550 };
        private readonly ToolTip _tooltip = new ToolTip { InitialDelay = 280, ReshowDelay = 120, AutoPopDelay = 12000 };
        private readonly EventHandler _themeHandler;

        private HudDisplayConfig _config;
        private AlertPolicy _alertPolicy;
        private MonitorTelemetryFrame _frame;
        private Bitmap _surface;
        private ContextMenuStrip _menu;

        private bool _userVisible;
        private bool _suppressedByFullscreen;
        private bool _suppressedByAutoHide;
        private bool _taskbarIsLight;
        private bool _hovered;
        private bool _dragging;
        private Point _dragStartScreen;
        private int _dragStartOffsetX;
        private Rectangle _lastDockBounds;
        private string _lastTooltipText = "";

        // GDI layered upload cache (zero-alloc steady state)
        private IntPtr _memDc;
        private IntPtr _dib;
        private IntPtr _bits;
        private IntPtr _oldObj;
        private Size _dibSize;

        public event EventHandler RestoreMainRequested;
        public event EventHandler OpenConfigRequested;
        public event EventHandler SwitchToFloatingIslandRequested;
        public event EventHandler CloseBarRequested;
        public event EventHandler ExitAppRequested;
        public event Action<int> OffsetChanged;
        public event Action<bool> LayoutStyleChanged;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (_config != null && _config.WidgetClickThrough)
                    cp.ExStyle |= WS_EX_TRANSPARENT;
                return cp;
            }
        }

        public TaskbarMonitorBar(HudDisplayConfig config, AlertPolicy alertPolicy)
        {
            _config = config ?? HudDisplayConfig.CreateDefault();
            _alertPolicy = alertPolicy ?? AlertPolicy.CreateDefault();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = BrandAsset.AppName + " 任务栏监控条";
            AccessibleName = "任务栏硬件监控条";
            Cursor = Cursors.Hand;

            _taskbarIsLight = ReadSystemTaskbarIsLight();
            _watchdog.Tick += OnWatchdogTick;

            _themeHandler = delegate
            {
                if (IsDisposed) return;
                _taskbarIsLight = ReadSystemTaskbarIsLight();
                if (_userVisible) RepositionAndRender(true);
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public void UpdateConfig(HudDisplayConfig config, AlertPolicy alertPolicy)
        {
            if (config != null) _config = config;
            if (alertPolicy != null) _alertPolicy = alertPolicy;
            ApplyClickThroughStyle();
            if (_userVisible && !IsDisposed)
            {
                RepositionAndRender(true);
            }
        }

        private void ApplyClickThroughStyle()
        {
            if (!IsHandleCreated || IsDisposed) return;
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            bool want = _config != null && _config.WidgetClickThrough;
            int next = want ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            if (next != ex) SetWindowLong(Handle, GWL_EXSTYLE, next);
        }

        public void UpdateTelemetry(MonitorTelemetryFrame frame)
        {
            _frame = frame;
            if (!_userVisible || IsDisposed) return;
            UpdateHoverTooltip();
            if (!_suppressedByFullscreen && !_suppressedByAutoHide)
            {
                RepositionAndRender(false);
            }
        }

        public void ShowBar()
        {
            if (IsDisposed) return;
            _userVisible = true;
            _taskbarIsLight = ReadSystemTaskbarIsLight();
            _suppressedByFullscreen = _config.TaskbarAutoHideFullscreen && IsFullscreenActive();
            _suppressedByAutoHide = IsTaskbarCurrentlyAutoHidden();
            _watchdog.Interval = IsTaskbarAutoHideEnabled() ? 250 : 550;
            if (!_watchdog.Enabled) _watchdog.Start();
            if (_suppressedByFullscreen || _suppressedByAutoHide)
            {
                if (Visible) Hide();
                return;
            }
            RepositionAndRender(true);
            if (!Visible) Show();
            ApplyClickThroughStyle();
            ReassertTopmost();
        }

        public void HideBar()
        {
            _userVisible = false;
            _suppressedByFullscreen = false;
            _suppressedByAutoHide = false;
            _watchdog.Stop();
            if (!IsDisposed && Visible) Hide();
        }

        private void OnWatchdogTick(object sender, EventArgs e)
        {
            if (IsDisposed || !_userVisible) return;

            bool autoHideMode = IsTaskbarAutoHideEnabled();
            int targetInterval = autoHideMode ? 250 : 550;
            if (_watchdog.Interval != targetInterval) _watchdog.Interval = targetInterval;

            bool nextLight = ReadSystemTaskbarIsLight();
            bool themeFlipped = nextLight != _taskbarIsLight;
            _taskbarIsLight = nextLight;

            bool wantHideFull = _config.TaskbarAutoHideFullscreen && IsFullscreenActive();
            bool wantHideAuto = autoHideMode && IsTaskbarCurrentlyAutoHidden();
            if (wantHideFull || wantHideAuto)
            {
                _suppressedByFullscreen = wantHideFull;
                _suppressedByAutoHide = wantHideAuto;
                if (Visible) Hide();
                return;
            }

            if (_suppressedByFullscreen || _suppressedByAutoHide)
            {
                _suppressedByFullscreen = false;
                _suppressedByAutoHide = false;
                RepositionAndRender(true);
                if (!Visible) Show();
                ReassertTopmost();
                return;
            }

            if (themeFlipped)
            {
                RepositionAndRender(true);
            }
            else if (!_dragging)
            {
                Rectangle desired = MeasureAndComputeDockRect();
                if (!desired.IsEmpty && desired != _lastDockBounds)
                {
                    RepositionAndRender(true);
                }
            }

            if (Visible) ReassertTopmost();
        }

        private void ReassertTopmost()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            const uint flags = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
            SetWindowPos(Handle, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
        }

        /// <summary>
        /// Pure geometric dock calculator (exposed as internal static for deterministic unit testing).
        /// Docks cleanly inside horizontal Windows 10 / 11 taskbars to the left of the tray area,
        /// honoring optional user horizontal offset while never clipping outside the taskbar strip.
        /// </summary>
        internal static Rectangle ComputeDockRect(
            Rectangle taskbarRect,
            Rectangle trayRect,
            Size stripSize,
            int userOffsetX,
            int gapPx)
        {
            if (taskbarRect.Width <= 0 || taskbarRect.Height <= 0 || stripSize.Width <= 0 || stripSize.Height <= 0)
                return Rectangle.Empty;

            // Only dock horizontally when taskbar is horizontal (bottom or top edge)
            bool horizontal = taskbarRect.Width >= taskbarRect.Height;
            int w = Math.Min(stripSize.Width, Math.Max(40, taskbarRect.Width - gapPx * 2));
            int h = Math.Min(stripSize.Height, Math.Max(18, taskbarRect.Height - 2));

            if (!horizontal)
            {
                int vx = taskbarRect.Left + (taskbarRect.Width - w) / 2;
                int vy = taskbarRect.Bottom - h - gapPx;
                return new Rectangle(vx, Math.Max(taskbarRect.Top + 2, vy), w, h);
            }

            int anchorRight = (!trayRect.IsEmpty && trayRect.Left > taskbarRect.Left + w + gapPx)
                ? (trayRect.Left - gapPx)
                : (taskbarRect.Right - gapPx);

            int x = anchorRight - w + userOffsetX;
            int minX = taskbarRect.Left + gapPx;
            int maxX = Math.Max(minX, taskbarRect.Right - w - gapPx);
            if (x < minX) x = minX;
            if (x > maxX) x = maxX;

            int y = taskbarRect.Top + (taskbarRect.Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        private Rectangle MeasureAndComputeDockRect()
        {
            Rectangle taskbarRect = GetTaskbarRect();
            if (taskbarRect.IsEmpty)
            {
                Screen scr = Screen.PrimaryScreen;
                Rectangle b = scr != null ? scr.Bounds : new Rectangle(0, 0, 1920, 1080);
                int th = Theme.S(44);
                taskbarRect = new Rectangle(b.Left, b.Bottom - th, b.Width, th);
            }
            Rectangle trayRect = GetTrayNotifyRect();
            Size stripSize = ComputeDesiredStripSize(taskbarRect.Height);
            return ComputeDockRect(taskbarRect, trayRect, stripSize, _config.TaskbarOffsetX, Theme.S(8));
        }

        private Size ComputeDesiredStripSize(int taskbarHeight)
        {
            List<MonitorMetricId> list = _config.TaskbarMetrics;
            int count = list != null ? list.Count : 0;
            if (count <= 0) count = 4;

            int h = Math.Max(Theme.S(26), Math.Min(taskbarHeight - Theme.S(4), Theme.S(38)));
            float fontScale = (_config != null ? _config.FontScalePercent : 100) / 100f;
            float densityMult = (_config != null && _config.Density == WidgetDensity.Compact) ? 0.88f
                : ((_config != null && _config.Density == WidgetDensity.Relaxed) ? 1.14f : 1.0f);
            int padX = (int)Math.Round(Theme.S(8) * densityMult);
            int colGap = (int)Math.Round(Theme.S(10) * densityMult);

            if (_config.TaskbarTwoLine && count >= 2)
            {
                int cols = (count + 1) / 2;
                int colW = (int)Math.Round(Theme.S(80) * fontScale * densityMult);
                int w = padX * 2 + cols * colW + Math.Max(0, cols - 1) * colGap;
                return new Size(w, h);
            }
            else
            {
                int itemW = (int)Math.Round(Theme.S(76) * fontScale * densityMult);
                int w = padX * 2 + count * itemW + Math.Max(0, count - 1) * (int)Math.Round(Theme.S(8) * densityMult);
                return new Size(w, h);
            }
        }

        private void RepositionAndRender(bool forceLayout)
        {
            if (IsDisposed) return;
            Rectangle dock = MeasureAndComputeDockRect();
            if (dock.IsEmpty || dock.Width < 8 || dock.Height < 8) return;

            if (forceLayout || dock != _lastDockBounds)
            {
                _lastDockBounds = dock;
            }

            if (_surface == null || _surface.Width != dock.Width || _surface.Height != dock.Height)
            {
                if (_surface != null) _surface.Dispose();
                _surface = new Bitmap(dock.Width, dock.Height, PixelFormat.Format32bppPArgb);
            }

            RenderStripBitmap(_surface);
            if (!IsHandleCreated) CreateHandle();
            UploadLayeredFrame(dock, _surface);
        }

        private void RenderStripBitmap(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;

            bool highContrast = SystemInformation.HighContrast;
            bool darkBar = !_taskbarIsLight;

            Color ink = highContrast
                ? SystemColors.WindowText
                : (darkBar ? Color.FromArgb(245, 247, 250) : Color.FromArgb(20, 23, 28));
            Color muted = highContrast
                ? ink
                : (darkBar ? Color.FromArgb(164, 174, 190) : Color.FromArgb(88, 96, 110));
            Color hoverBg = highContrast
                ? Color.FromArgb(40, SystemColors.Highlight)
                : (darkBar ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(22, 15, 23, 42));
            // Subtle near-invisible hit plate (alpha=1) ensures mouse hover/click/right-click works across the entire strip!
            Color hitPlate = _hovered
                ? hoverBg
                : (highContrast ? SystemColors.Window : Color.FromArgb(1, darkBar ? 255 : 0, darkBar ? 255 : 0, darkBar ? 255 : 0));

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                Rectangle plateRect = new Rectangle(0, 0, w, h);
                using (GraphicsPath rp = Theme.CreateRoundedRect(new RectangleF(0.5f, 0.5f, w - 1f, h - 1f), Theme.Sf(6f)))
                using (var bg = new SolidBrush(hitPlate))
                {
                    g.FillPath(bg, rp);
                    if (_hovered && !highContrast)
                    {
                        using (var pen = new Pen(darkBar ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(36, 15, 23, 42), 1f))
                            g.DrawPath(pen, rp);
                    }
                }

                List<MonitorMetricId> metrics = _config.TaskbarMetrics;
                if (metrics == null || metrics.Count == 0) return;

                using (var fmtLeft = (StringFormat)StringFormat.GenericTypographic.Clone())
                using (var fmtRight = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    fmtLeft.Alignment = StringAlignment.Near;
                    fmtLeft.LineAlignment = StringAlignment.Center;
                    fmtLeft.FormatFlags |= StringFormatFlags.NoWrap;
                    fmtLeft.Trimming = StringTrimming.EllipsisCharacter;

                    fmtRight.Alignment = StringAlignment.Far;
                    fmtRight.LineAlignment = StringAlignment.Center;
                    fmtRight.FormatFlags |= StringFormatFlags.NoWrap;
                    fmtRight.Trimming = StringTrimming.EllipsisCharacter;

                    int padX = Theme.S(8);
                    int innerW = Math.Max(20, w - padX * 2);

                    if (_config.TaskbarTwoLine && metrics.Count >= 2)
                    {
                        int cols = (metrics.Count + 1) / 2;
                        int colGap = Theme.S(10);
                        float colW = Math.Max(30f, (innerW - colGap * Math.Max(0, cols - 1)) / (float)cols);
                        float rowH = h * 0.5f;

                        for (int i = 0; i < metrics.Count; i++)
                        {
                            int col = i / 2;
                            int row = i % 2;
                            float x = padX + col * (colW + colGap);
                            float y = row * rowH;

                            MetricReading rd = MonitorMetricCatalog.Evaluate(metrics[i], _frame, _alertPolicy);
                            Color valColor = highContrast
                                ? ink
                                : MonitorMetricCatalog.PickSeverityColor(rd.Severity, ink, darkBar);

                            float labelW = Math.Min(colW * 0.44f, Theme.Sf(34f));
                            var lblRect = new RectangleF(x, y, labelW, rowH);
                            var valRect = new RectangleF(x + labelW, y, Math.Max(14f, colW - labelW), rowH);

                            using (var mb = new SolidBrush(muted))
                                g.DrawString(rd.ShortLabel, Theme.FontMicro, mb, lblRect, fmtLeft);
                            using (var vb = new SolidBrush(valColor))
                                g.DrawString(rd.CompactValueText, Theme.FontMonoSmall, vb, valRect, fmtRight);
                        }
                    }
                    else
                    {
                        int count = metrics.Count;
                        int gap = Theme.S(8);
                        float itemW = Math.Max(30f, (innerW - gap * Math.Max(0, count - 1)) / (float)count);
                        for (int i = 0; i < count; i++)
                        {
                            float x = padX + i * (itemW + gap);
                            MetricReading rd = MonitorMetricCatalog.Evaluate(metrics[i], _frame, _alertPolicy);
                            Color valColor = highContrast
                                ? ink
                                : MonitorMetricCatalog.PickSeverityColor(rd.Severity, ink, darkBar);

                            float labelW = Math.Min(itemW * 0.42f, Theme.Sf(30f));
                            var lblRect = new RectangleF(x, 0, labelW, h);
                            var valRect = new RectangleF(x + labelW, 0, Math.Max(14f, itemW - labelW), h);

                            using (var mb = new SolidBrush(muted))
                                g.DrawString(rd.ShortLabel, Theme.FontMicro, mb, lblRect, fmtLeft);
                            using (var vb = new SolidBrush(valColor))
                                g.DrawString(rd.CompactValueText, Theme.FontMonoSmall, vb, valRect, fmtRight);
                        }
                    }
                }
            }
        }

        private void UpdateHoverTooltip()
        {
            if (_frame == null || IsDisposed) return;
            var sb = new StringBuilder();
            sb.Append("Kora 实时硬件监控");
            if (_frame.Sensors != null && !string.IsNullOrEmpty(_frame.Sensors.SourceSummary))
                sb.Append(" (").Append(_frame.Sensors.SourceSummary).Append(')');
            sb.AppendLine();

            AppendTipMetric(sb, MonitorMetricId.CpuUsage, MonitorMetricId.CpuFreq, MonitorMetricId.CpuTemp);
            AppendTipMetric(sb, MonitorMetricId.GpuUsage, MonitorMetricId.GpuTemp, MonitorMetricId.GpuPower);
            AppendTipMetric(sb, MonitorMetricId.MemUsage, MonitorMetricId.NetDown, MonitorMetricId.NetUp);
            if (_frame.Sensors != null && (_frame.Sensors.DiskTempC.HasValue || _frame.Sensors.SystemFanRpm.HasValue))
                AppendTipMetric(sb, MonitorMetricId.DiskTemp, MonitorMetricId.FanRpm, MonitorMetricId.UsbCount);
            if (_frame.Bluetooth != null && _frame.Bluetooth.Devices.Count > 0)
            {
                int shown = 0;
                for (int i = 0; i < _frame.Bluetooth.Devices.Count && shown < 3; i++)
                {
                    BluetoothPeripheralInfo bt = _frame.Bluetooth.Devices[i];
                    if (bt == null || !bt.IsConnected) continue;
                    string batStr = bt.BatteryPercent.HasValue
                        ? ((bt.IsCharging ? "⚡" : "") + bt.BatteryPercent.Value + "%")
                        : "已连接";
                    sb.Append("蓝牙 ").Append(bt.Name).Append(" · ").AppendLine(batStr);
                    shown++;
                }
            }
            sb.Append("左键打开主界面 | Shift+拖动微调位置 | 右键配置");

            string next = sb.ToString();
            if (next != _lastTooltipText)
            {
                _lastTooltipText = next;
                try { _tooltip.SetToolTip(this, next); } catch (Exception) { }
            }
        }

        private void AppendTipMetric(StringBuilder sb, MonitorMetricId a, MonitorMetricId b, MonitorMetricId c)
        {
            MetricReading ra = MonitorMetricCatalog.Evaluate(a, _frame, _alertPolicy);
            MetricReading rb = MonitorMetricCatalog.Evaluate(b, _frame, _alertPolicy);
            MetricReading rc = MonitorMetricCatalog.Evaluate(c, _frame, _alertPolicy);
            sb.Append(ra.ShortLabel).Append(' ').Append(ra.ValueText);
            if (rb.HasValue) sb.Append("  |  ").Append(rb.ShortLabel).Append(' ').Append(rb.ValueText);
            if (rc.HasValue) sb.Append("  |  ").Append(rc.ShortLabel).Append(' ').Append(rc.ValueText);
            sb.AppendLine();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            if (_userVisible && !_suppressedByFullscreen) RepositionAndRender(false);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            if (_userVisible && !_suppressedByFullscreen) RepositionAndRender(false);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && (Control.ModifierKeys & Keys.Shift) != 0 &&
                (_config == null || !_config.WidgetLockPosition))
            {
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartOffsetX = _config.TaskbarOffsetX;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                int dx = Cursor.Position.X - _dragStartScreen.X;
                _config.TaskbarOffsetX = _dragStartOffsetX + dx;
                RepositionAndRender(true);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                if (OffsetChanged != null) OffsetChanged(_config.TaskbarOffsetX);
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                ShowBarMenu(PointToScreen(e.Location));
            }
            else if (e.Button == MouseButtons.Left)
            {
                if (RestoreMainRequested != null) RestoreMainRequested(this, EventArgs.Empty);
            }
        }

        private void ShowBarMenu(Point screenPt)
        {
            if (_menu != null) { _menu.Dispose(); _menu = null; }
            _menu = new KoraContextMenuStrip();

            var cfgItem = new ToolStripMenuItem("自定义显示指标与预警...");
            cfgItem.Click += delegate { if (OpenConfigRequested != null) OpenConfigRequested(this, EventArgs.Empty); };
            _menu.Items.Add(cfgItem);

            var twoLineItem = new ToolStripMenuItem("双行紧凑排版");
            twoLineItem.Checked = _config.TaskbarTwoLine;
            twoLineItem.Click += delegate
            {
                if (LayoutStyleChanged != null) LayoutStyleChanged(!_config.TaskbarTwoLine);
            };
            _menu.Items.Add(twoLineItem);

            var resetPosItem = new ToolStripMenuItem("重置任务栏停靠位置");
            resetPosItem.Click += delegate
            {
                _config.TaskbarOffsetX = 0;
                RepositionAndRender(true);
                if (OffsetChanged != null) OffsetChanged(0);
            };
            _menu.Items.Add(resetPosItem);

            _menu.Items.Add(new ToolStripSeparator());

            var switchIslandItem = new ToolStripMenuItem("切换为液态玻璃悬浮岛");
            switchIslandItem.Click += delegate { if (SwitchToFloatingIslandRequested != null) SwitchToFloatingIslandRequested(this, EventArgs.Empty); };
            _menu.Items.Add(switchIslandItem);

            var openMainItem = new ToolStripMenuItem("打开主界面");
            openMainItem.Click += delegate { if (RestoreMainRequested != null) RestoreMainRequested(this, EventArgs.Empty); };
            _menu.Items.Add(openMainItem);

            var hideItem = new ToolStripMenuItem("关闭任务栏监控条");
            hideItem.Click += delegate { if (CloseBarRequested != null) CloseBarRequested(this, EventArgs.Empty); };
            _menu.Items.Add(hideItem);

            _menu.Items.Add(new ToolStripSeparator());
            var exitItem = new ToolStripMenuItem("完全退出 Kora");
            exitItem.Click += delegate { if (ExitAppRequested != null) ExitAppRequested(this, EventArgs.Empty); };
            _menu.Items.Add(exitItem);

            _menu.Show(screenPt);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED || m.Msg == WM_SETTINGCHANGE)
            {
                _taskbarIsLight = ReadSystemTaskbarIsLight();
                if (_userVisible && !_suppressedByFullscreen) RepositionAndRender(true);
            }
            base.WndProc(ref m);
        }

        // ----------------------------------------------------------- OS Taskbar & Fullscreen Detection
        internal static bool IsFullscreenActiveStatic()
        {
            return IsFullscreenActive();
        }

        internal static bool IsFullscreenActive()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                {
                    // ONLY treat QUNS_RUNNING_D3D_FULL_SCREEN (3) as automatic fullscreen.
                    // Never hide on QUNS_BUSY (2), which Windows 11 routinely reports on normal
                    // desktops (Focus Assist / Do Not Disturb / borderless shell overlays).
                    if (state == 3) return true;
                }
            }
            catch (Exception) { }

            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || !IsWindowVisible(fg)) return false;

                // Never treat our own Kora windows as fullscreen apps
                uint fgPid;
                GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
                    return false;

                IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
                if (fg == taskbar) return false;

                var cls = new StringBuilder(64);
                GetClassNameW(fg, cls, cls.Capacity);
                string cName = cls.ToString();
                if (cName == "Progman" || cName == "WorkerW" || cName == "Shell_TrayWnd" ||
                    cName == "Shell_SecondaryTrayWnd" || cName == "NotifyIconOverflowWindow" ||
                    cName == "Windows.UI.Core.CoreWindow")
                    return false;

                // Normal maximized apps (browsers, IDEs, Explorer) carry WS_CAPTION even when
                // auto-hide taskbar makes WorkingArea == Monitor.Bounds. Only true borderless
                // fullscreen games/videos drop WS_CAPTION (or report QUNS_RUNNING_D3D_FULL_SCREEN).
                const int GWL_STYLE = -16;
                const int WS_CAPTION = 0x00C00000;
                int style = GetWindowLong(fg, GWL_STYLE);
                if ((style & WS_CAPTION) == WS_CAPTION)
                    return false;

                RECT rc;
                if (!GetWindowRect(fg, out rc)) return false;
                if (rc.Right <= rc.Left || rc.Bottom <= rc.Top) return false;
                Screen scr = Screen.FromHandle(fg);
                if (scr == null) return false;
                Rectangle b = scr.Bounds;
                // True borderless fullscreen covers the entire monitor bounds INCLUDING the taskbar band
                return rc.Left <= b.Left + 1 && rc.Top <= b.Top + 1 &&
                       rc.Right >= b.Right - 1 && rc.Bottom >= b.Bottom - 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsTaskbarAutoHideEnabled()
        {
            try
            {
                var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA)) };
                IntPtr state = SHAppBarMessage(4 /* ABM_GETSTATE */, ref abd);
                return (state.ToInt64() & 1 /* ABS_AUTOHIDE */) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsTaskbarCurrentlyAutoHidden()
        {
            if (!IsTaskbarAutoHideEnabled()) return false;
            Rectangle tb = GetTaskbarRect();
            if (tb.IsEmpty) return true;
            try
            {
                Screen scr = Screen.FromRectangle(tb);
                if (scr == null) scr = Screen.PrimaryScreen;
                if (scr == null) return false;
                Rectangle visible = Rectangle.Intersect(tb, scr.Bounds);
                bool horizontal = tb.Width >= tb.Height;
                int visibleThickness = horizontal ? visible.Height : visible.Width;
                // Auto-hidden taskbar leaves only a 0..4 px trigger sliver on screen; hide our strip so it never blocks wake hover!
                return visibleThickness < 14;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Rectangle GetTaskbarRect()
        {
            try
            {
                IntPtr hwnd = FindWindowW("Shell_TrayWnd", null);
                if (hwnd == IntPtr.Zero) return Rectangle.Empty;
                RECT rc;
                if (GetWindowRect(hwnd, out rc))
                    return Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            }
            catch (Exception) { }
            return Rectangle.Empty;
        }

        private static Rectangle GetTrayNotifyRect()
        {
            try
            {
                IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
                if (taskbar == IntPtr.Zero) return Rectangle.Empty;
                IntPtr tray = FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;
                RECT rc;
                if (GetWindowRect(tray, out rc))
                    return Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            }
            catch (Exception) { }
            return Rectangle.Empty;
        }

        private static bool ReadSystemTaskbarIsLight()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("SystemUsesLightTheme");
                        if (val is int) return ((int)val) != 0;
                    }
                }
            }
            catch (Exception) { }
            return !Theme.IsDark;
        }

        // ----------------------------------------------------------- Premultiplied Layered Upload
        private void UploadLayeredFrame(Rectangle bounds, Bitmap frame)
        {
            if (IsDisposed || !IsHandleCreated || frame == null) return;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            try
            {
                if (!EnsureDib(screenDc, bounds.Size)) return;
                BitmapData src = frame.LockBits(new Rectangle(0, 0, bounds.Width, bounds.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = bounds.Width * 4;
                    if (src.Stride == rowBytes)
                    {
                        CopyMemory(_bits, src.Scan0, (UIntPtr)(rowBytes * bounds.Height));
                    }
                    else
                    {
                        for (int y = 0; y < bounds.Height; y++)
                        {
                            CopyMemory(IntPtr.Add(_bits, y * rowBytes), IntPtr.Add(src.Scan0, y * src.Stride), (UIntPtr)rowBytes);
                        }
                    }
                }
                finally
                {
                    frame.UnlockBits(src);
                }

                var dstPt = new NativePoint { X = bounds.X, Y = bounds.Y };
                var srcPt = new NativePoint { X = 0, Y = 0 };
                var size = new NativeSize { Width = bounds.Width, Height = bounds.Height };
                byte opacityByte = (byte)Math.Max(153, Math.Min(255, (int)Math.Round(255.0 * ((_config != null ? _config.WidgetOpacityPercent : 96) / 100.0))));
                var blend = new BlendFunction { Op = 0, Flags = 0, Alpha = opacityByte, Format = 1 };
                UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, 2 /* ULW_ALPHA */);
            }
            catch (Exception) { }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private bool EnsureDib(IntPtr screenDc, Size size)
        {
            if (_memDc != IntPtr.Zero && _dib != IntPtr.Zero && _dibSize == size) return true;
            ReleaseDib();
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return false;

            var bi = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf(typeof(BitmapInfoHeader)),
                Width = size.Width,
                Height = -size.Height, // top-down
                Planes = 1,
                BitCount = 32,
                Compression = 0
            };
            _dib = CreateDIBSection(screenDc, ref bi, 0, out _bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                ReleaseDib();
                return false;
            }
            _oldObj = SelectObject(_memDc, _dib);
            _dibSize = size;
            return true;
        }

        private void ReleaseDib()
        {
            if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero) SelectObject(_memDc, _oldObj);
            if (_dib != IntPtr.Zero) DeleteObject(_dib);
            if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
            _dib = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _oldObj = IntPtr.Zero;
            _dibSize = Size.Empty;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.ThemeChanged -= _themeHandler;
                _watchdog.Stop();
                _watchdog.Dispose();
                _tooltip.Dispose();
                if (_menu != null) { _menu.Dispose(); _menu = null; }
                if (_surface != null) { _surface.Dispose(); _surface = null; }
            }
            ReleaseDib();
            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public int Size, Width, Height;
            public short Planes, BitCount;
            public int Compression, ImageSize, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string className, string windowName);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hwnd, StringBuilder sb, int maxCount);
        [DllImport("shell32.dll")]
        private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newValue);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref NativePoint dstPt, ref NativeSize size,
            IntPtr srcDc, ref NativePoint srcPt, uint colorKey, ref BlendFunction blend, uint flags);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr length);
    }
}
