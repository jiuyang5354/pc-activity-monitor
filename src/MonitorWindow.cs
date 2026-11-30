using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class MonitorWindow : Form
    {
        private const int HistoryCapacity = 40;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int WM_DPICHANGED = 0x02E0;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private static int SidebarWidth { get { return Theme.S(224); } }
        private static int TopBarHeight { get { return Theme.S(48); } }
        private static int StagePad { get { return Theme.S(16); } }
        private static int SectionGap { get { return Theme.S(12); } }

        private readonly Timer timer = new Timer { Interval = 1500 };
        private readonly Timer deviceChangeTimer = new Timer { Interval = 250 };
        private readonly Timer eventSaveTimer = new Timer { Interval = 5000 };

        // Meso 2-pane layout controls
        private readonly MesoSidebar sidebar = new MesoSidebar();
        private readonly SpatialOverviewView overviewView = new SpatialOverviewView();

        // Top bar controls
        private readonly ActionButtonControl themeButton = new ActionButtonControl
        {
            Variant = ActionButtonControl.ButtonVariant.Subtle
        };
        private readonly ActionButtonControl exportButton = new ActionButtonControl
        {
            Text = "导出",
            Icon = IconKind.Export,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly ActionButtonControl refreshButton = new ActionButtonControl
        {
            Text = "立即刷新",
            Icon = IconKind.Refresh,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly ActionButtonControl pauseButton = new ActionButtonControl
        {
            Text = "暂停",
            Icon = IconKind.Pause,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };

        // Contextual page toolbar controls (shown in top bar per active tab)
        private readonly AnimatedSwitchControl connectedOnlySwitch = new AnimatedSwitchControl
        {
            Text = "仅显示已连接"
        };
        private readonly SearchBoxControl searchBox = new SearchBoxControl
        {
            Placeholder = "搜索进程或 PID",
            ShortcutHint = "Ctrl+F"
        };
        private readonly ActionButtonControl filterAllButton = new ActionButtonControl
        {
            Text = "全部",
            Variant = ActionButtonControl.ButtonVariant.Subtle,
            ActiveToggle = true
        };
        private readonly ActionButtonControl filterUsbButton = new ActionButtonControl
        {
            Text = "USB",
            Variant = ActionButtonControl.ButtonVariant.Subtle
        };
        private readonly ActionButtonControl filterProcButton = new ActionButtonControl
        {
            Text = "进程",
            Variant = ActionButtonControl.ButtonVariant.Subtle
        };
        private readonly ActionButtonControl clearHistoryButton = new ActionButtonControl
        {
            Text = "清空",
            Icon = IconKind.Clear,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };

        // Pages 1..3 main views
        private readonly CardFramePanel leftCardHost = new CardFramePanel();
        private readonly MonitorTableView tableView = new MonitorTableView();
        private readonly ActivityTimelineView timelineView = new ActivityTimelineView();
        private readonly InspectorPanelControl inspector = new InspectorPanelControl();
        private readonly ToastOverlayControl _toast = new ToastOverlayControl();
        private readonly DrawerSlideAnimator drawerAnimator;
        private readonly List<string> pendingHotplugBeamKeys = new List<string>();

        // System tray controls
        private readonly bool trayEnabled;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ToolStripMenuItem trayPauseMenuItem;
        private ToolStripMenuItem trayMinimizeMenuItem;
        private Icon trayIconGraphic;
        private bool minimizeToTray;
        private DateTime lastBalloonUtc = DateTime.MinValue;
        private string lastTrayText = "电脑活动监控";

        // Telemetry history ring buffers
        private readonly List<double> cpuHistory = new List<double>();
        private readonly List<double> memHistory = new List<double>();
        private readonly List<double> diskReadHistory = new List<double>();
        private readonly List<double> diskWriteHistory = new List<double>();
        private readonly List<double> socketHistory = new List<double>();
        private readonly List<string> timeHistory = new List<string>();

        // State & snapshots
        private readonly List<ActivityEvent> history = new List<ActivityEvent>();
        private ActivitySampler sampler = new ActivitySampler();
        private ActivitySnapshot activity;
        private UsbSnapshot usb;
        private List<UsbPort> shownPorts = new List<UsbPort>();
        private List<ProcessSample> shownProcesses = new List<ProcessSample>();
        private List<ActivityEvent> shownEvents = new List<ActivityEvent>();
        private Dictionary<string, UsbPort> oldUsb;
        private Dictionary<int, ProcessSample> oldProcesses;
        private readonly string[] selectionKeys = new string[4];
        private string overviewSelectedDeviceKey;
        private string imagePathKey, imagePath;
        private string activityError, usbError;
        private string activityFilter = "ALL";
        private int page, sortColumn = 2, revision;
        private bool sortDescending = true, updatingRows, running, paused, usbDirty = true, userSelectedProcess, selectFirstDeviceOnLoad;
        private bool pendingForceRefresh, pendingAutoUsbRescan, eventsDirty, eventLogLoadFailed;
        private DateTime nextUsbScan, usbDebounceDueUtc = DateTime.MinValue;
        private Icon appIcon;

        public MonitorWindow() : this(0, null, false, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice)
            : this(initialTab, initialSize, selectFirstDevice, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice, bool disableTray)
        {
            selectFirstDeviceOnLoad = selectFirstDevice;
            trayEnabled = !disableTray;
            drawerAnimator = new DrawerSlideAnimator(this);
            AnimationScheduler.Register(drawerAnimator);

            Text = "电脑活动监控";
            appIcon = NativeChrome.CreateAppIcon();
            Icon = appIcon;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = Theme.SSize(960, 620);
            ClientSize = initialSize.HasValue
                ? new Size(Math.Max(MinimumSize.Width, Theme.S(initialSize.Value.Width)), Math.Max(MinimumSize.Height, Theme.S(initialSize.Value.Height)))
                : Theme.SSize(1320, 820);
            BackColor = Theme.Canvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

            // Restore persisted timeline history before initial render
            List<ActivityEvent> restored = EventLogStore.Load(out eventLogLoadFailed);
            if (restored.Count > 0)
            {
                history.AddRange(restored);
            }

            UpdateControlMetrics();

            themeButton.Click += delegate
            {
                Theme.ApplyMode(!Theme.IsDark);
                BackColor = Theme.Canvas;
                ForeColor = Theme.TextPrimary;
                UpdateThemeButtonLabel();
                LayoutShell();
                NativeChrome.Apply(this, Theme.IsDark);
                Invalidate(true);
            };
            exportButton.Click += delegate
            {
                ExportDiagnosticReportInteractive();
            };
            refreshButton.Click += async delegate
            {
                usbDirty = true;
                await Tick(true);
            };
            pauseButton.Click += async delegate
            {
                SetPaused(!paused);
                if (!paused) await Tick();
            };

            sidebar.PageSelected += delegate(object sender, int tabIndex)
            {
                if (tabIndex != 0) overviewSelectedDeviceKey = null;
                sidebar.SelectedDeviceKey = overviewSelectedDeviceKey;
                overviewView.SelectedDeviceKey = overviewSelectedDeviceKey;
                SwitchPage(tabIndex);
            };
            sidebar.PcSelected += delegate
            {
                if (page != 0)
                {
                    overviewSelectedDeviceKey = null;
                    sidebar.SelectedDeviceKey = null;
                    overviewView.SelectedDeviceKey = null;
                    drawerAnimator.SnapClosed();
                    SwitchPage(0);
                }
                else
                {
                    CloseHomeDrawer(false);
                }
            };
            sidebar.DeviceSelected += delegate(object sender, string portKey)
            {
                SelectOverviewDevice(portKey);
            };

            overviewView.DeviceClicked += delegate(object sender, UsbPort port)
            {
                if (port == null) return;
                if (overviewSelectedDeviceKey == port.Key)
                {
                    ClearOverviewSelection();
                }
                else
                {
                    SelectOverviewDevice(port.Key);
                }
            };
            overviewView.PcClicked += delegate
            {
                ClearOverviewSelection();
            };
            overviewView.OpenUsbRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(1);
            };
            overviewView.OpenProcessesRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(2);
            };
            overviewView.OpenActivityRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(3);
            };
            overviewView.ProcessClicked += delegate(object sender, string processKey)
            {
                overviewSelectedDeviceKey = null;
                userSelectedProcess = true;
                selectionKeys[2] = processKey;
                SwitchPage(2);
            };

            inspector.CloseRequested += delegate
            {
                CloseHomeDrawer(false);
            };
            inspector.CopiedFeedback += delegate(object sender, string label)
            {
                string itemLabel = string.IsNullOrEmpty(label) ? "内容" : label;
                ShowToastNotification("已复制 " + itemLabel, IconKind.Check, false);
            };

            connectedOnlySwitch.CheckedChanged += delegate { RefreshRows(false); };
            searchBox.QueryChanged += delegate { RefreshRows(false); };

            filterAllButton.Click += delegate { SetActivityFilter("ALL"); };
            filterUsbButton.Click += delegate { SetActivityFilter("USB"); };
            filterProcButton.Click += delegate { SetActivityFilter("PROC"); };
            clearHistoryButton.Click += delegate
            {
                history.Clear();
                selectionKeys[3] = null;
                eventLogLoadFailed = false;
                eventsDirty = true;
                SaveEventLogIfNeeded();
                RefreshRows(false);
            };

            tableView.SelectedIndexChanged += delegate
            {
                if (updatingRows || tableView.SelectedIndex < 0) return;
                if (page == 2) userSelectedProcess = true;
                selectionKeys[page] = RowKey(tableView.SelectedIndex);
                ShowDetails(true);
            };
            tableView.HeaderClicked += delegate(object sender, int col)
            {
                if (page != 2) return;
                sortDescending = sortColumn == col ? !sortDescending : col != 0;
                sortColumn = col;
                RefreshRows(true);
            };
            timelineView.SelectedEntryChanged += delegate
            {
                if (updatingRows || string.IsNullOrEmpty(timelineView.SelectedId)) return;
                selectionKeys[3] = timelineView.SelectedId;
                ShowDetails(true);
            };

            leftCardHost.AccessibleName = "主数据容器";
            leftCardHost.AddContentControls(tableView, timelineView);

            _toast.Visible = false;
            _toast.SizeChanged += delegate
            {
                PositionToast();
            };

            Controls.Add(sidebar);
            Controls.Add(themeButton);
            Controls.Add(exportButton);
            Controls.Add(refreshButton);
            Controls.Add(pauseButton);
            Controls.Add(connectedOnlySwitch);
            Controls.Add(searchBox);
            Controls.Add(filterAllButton);
            Controls.Add(filterUsbButton);
            Controls.Add(filterProcButton);
            Controls.Add(clearHistoryButton);
            Controls.Add(overviewView);
            Controls.Add(leftCardHost);
            Controls.Add(inspector);
            Controls.Add(_toast);

            inspector.BringToFront();
            _toast.BringToFront();

            if (trayEnabled)
            {
                InitializeTray();
            }

            int clampedTab = initialTab < 0 ? 0 : (initialTab > 3 ? 3 : initialTab);
            SwitchPage(clampedTab);
            LayoutShell();

            timer.Tick += async delegate { await Tick(); };
            deviceChangeTimer.Tick += async delegate
            {
                deviceChangeTimer.Stop();
                if (IsDisposed || paused || !pendingAutoUsbRescan)
                {
                    pendingAutoUsbRescan = false;
                    return;
                }
                int waitMs = (int)Math.Ceiling((usbDebounceDueUtc - DateTime.UtcNow).TotalMilliseconds);
                if (waitMs > 15)
                {
                    deviceChangeTimer.Interval = waitMs;
                    deviceChangeTimer.Start();
                    return;
                }
                if (running)
                {
                    return;
                }
                pendingAutoUsbRescan = false;
                usbDirty = true;
                await Tick(false);
            };
            eventSaveTimer.Tick += delegate
            {
                eventSaveTimer.Stop();
                SaveEventLogIfNeeded();
            };

            Shown += async delegate
            {
                NativeChrome.Apply(this, Theme.IsDark);
                timer.Start();
                await Tick();
            };
            FormClosing += delegate
            {
                eventSaveTimer.Stop();
                SaveEventLogIfNeeded();
            };
            FormClosed += delegate
            {
                timer.Stop();
                deviceChangeTimer.Stop();
                eventSaveTimer.Stop();
                if (drawerAnimator != null)
                {
                    drawerAnimator.SnapClosed();
                }
                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                }
            };
        }

        private void InitializeTray()
        {
            trayMenu = new ContextMenuStrip();

            var showItem = new ToolStripMenuItem("显示主窗口");
            showItem.Click += delegate { RestoreFromTray(); };

            var exportItem = new ToolStripMenuItem("导出诊断报告 (JSON)");
            exportItem.Click += delegate
            {
                RestoreFromTray();
                ExportDiagnosticReportInteractive();
            };

            trayPauseMenuItem = new ToolStripMenuItem("暂停 / 继续监控");
            trayPauseMenuItem.Checked = paused;
            trayPauseMenuItem.Click += async delegate
            {
                SetPaused(!paused);
                if (!paused) await Tick();
            };

            trayMinimizeMenuItem = new ToolStripMenuItem("最小化时隐藏到托盘");
            trayMinimizeMenuItem.CheckOnClick = true;
            trayMinimizeMenuItem.Checked = false;
            trayMinimizeMenuItem.CheckedChanged += delegate
            {
                minimizeToTray = trayMinimizeMenuItem.Checked;
            };

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Close(); };

            trayMenu.Items.Add(showItem);
            trayMenu.Items.Add(exportItem);
            trayMenu.Items.Add(trayPauseMenuItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(trayMinimizeMenuItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(exitItem);

            trayIconGraphic = NativeChrome.CreateAppIcon();
            trayIcon = new NotifyIcon
            {
                Icon = trayIconGraphic,
                Text = lastTrayText,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += delegate { RestoreFromTray(); };
            trayIcon.BalloonTipClicked += delegate { RestoreFromTray(); };
        }

        private void RestoreFromTray()
        {
            if (IsDisposed) return;
            ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void TryShowBalloonTip(string title, string message, ToolTipIcon icon)
        {
            if (!trayEnabled || trayIcon == null || IsDisposed) return;
            DateTime nowUtc = DateTime.UtcNow;
            if ((nowUtc - lastBalloonUtc).TotalSeconds < 15.0) return;
            lastBalloonUtc = nowUtc;
            try
            {
                trayIcon.ShowBalloonTip(4000, title, message, icon);
            }
            catch (Exception) { }
        }

        private void UpdateControlMetrics()
        {
            UpdateThemeButtonLabel();
            exportButton.Size = new Size(exportButton.PreferredWidth(78), Theme.S(30));
            refreshButton.Size = new Size(refreshButton.PreferredWidth(88), Theme.S(30));
            pauseButton.Size = new Size(pauseButton.PreferredWidth(76), Theme.S(30));
            filterAllButton.Size = Theme.SSize(48, 28);
            filterUsbButton.Size = Theme.SSize(48, 28);
            filterProcButton.Size = Theme.SSize(48, 28);
            clearHistoryButton.Size = new Size(clearHistoryButton.PreferredWidth(66), Theme.S(28));
        }

        private void UpdateThemeButtonLabel()
        {
            themeButton.Icon = Theme.IsDark ? IconKind.Sun : IconKind.Moon;
            themeButton.Text = Theme.IsDark ? "浅色" : "深色";
            themeButton.Size = new Size(themeButton.PreferredWidth(68), Theme.S(30));
        }

        private void ExportDiagnosticReportInteractive()
        {
            if (IsDisposed) return;
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "导出诊断报告";
                dialog.Filter = "JSON 诊断报告 (*.json)|*.json|所有文件 (*.*)|*.*";
                dialog.DefaultExt = "json";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                dialog.FileName = "pc-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json";

                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    DiagnosticExporter.WriteReport(dialog.FileName, activity, usb, history);
                    exportButton.TriggerSuccessMorph("已导出");
                    ShowToastNotification("已导出诊断报告", IconKind.Check, false);
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "导出诊断报告失败：" + error.Message, "电脑活动监控",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void SaveEventLogIfNeeded()
        {
            if (!eventsDirty || eventLogLoadFailed) return;
            if (EventLogStore.Save(history))
            {
                eventsDirty = false;
            }
        }

        private int GetHomeDrawerTargetWidth()
        {
            return ClientSize.Width < Theme.S(1120) ? Theme.S(286) : Theme.S(324);
        }

        private void SelectOverviewDevice(string portKey)
        {
            if (string.IsNullOrEmpty(portKey)) return;
            if (FindUsbPort(portKey) == null) return;

            overviewSelectedDeviceKey = portKey;
            selectionKeys[1] = portKey;
            sidebar.SelectedDeviceKey = portKey;
            overviewView.SelectedDeviceKey = portKey;
            if (page != 0)
            {
                SwitchPage(0);
            }
            else
            {
                ShowDetails(true);
                drawerAnimator.OpenAnimated();
                ApplyHomeDrawerFrame(false);
            }
        }

        private void ClearOverviewSelection()
        {
            CloseHomeDrawer(false);
        }

        private void CloseHomeDrawer(bool immediate)
        {
            if (drawerAnimator == null || overviewView == null || inspector == null) return;
            bool hadSelection = !string.IsNullOrEmpty(overviewSelectedDeviceKey);
            bool drawerVisibleOrMoving = drawerAnimator.ShouldShowDrawer || (page == 0 && inspector.Visible);
            if (!hadSelection && !drawerVisibleOrMoving) return;

            overviewSelectedDeviceKey = null;
            sidebar.SelectedDeviceKey = null;
            overviewView.SelectedDeviceKey = null;

            if (page != 0)
            {
                drawerAnimator.SnapClosed();
                return;
            }

            if (immediate)
            {
                drawerAnimator.SnapClosed();
                ApplyHomeDrawerFrame(true);
            }
            else
            {
                drawerAnimator.CloseAnimated();
                ApplyHomeDrawerFrame(!drawerAnimator.IsActive);
            }
        }

        private void SnapDrawerToTargetIfAnimating()
        {
            if (drawerAnimator == null || !drawerAnimator.IsActive) return;
            if (drawerAnimator.IsTargetOpen && page == 0 && !string.IsNullOrEmpty(overviewSelectedDeviceKey) && FindUsbPort(overviewSelectedDeviceKey) != null)
            {
                drawerAnimator.SnapOpen();
            }
            else
            {
                drawerAnimator.SnapClosed();
                if (page == 0)
                {
                    if (inspector.Visible) inspector.Visible = false;
                    if (string.IsNullOrEmpty(overviewSelectedDeviceKey))
                    {
                        inspector.SetModel(null, true);
                    }
                }
            }
        }

        private void ApplyHomeDrawerFrame(bool settledClosed)
        {
            if (IsDisposed || page != 0 || drawerAnimator == null || overviewView == null || inspector == null || leftCardHost == null) return;

            if (settledClosed)
            {
                if (inspector.Visible) inspector.Visible = false;
                if (string.IsNullOrEmpty(overviewSelectedDeviceKey))
                {
                    inspector.SetModel(null, true);
                }
            }

            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int stageX = SidebarWidth;
            int stageY = TopBarHeight;
            int stageW = Math.Max(Theme.S(300), w - stageX);
            int stageH = Math.Max(Theme.S(200), h - stageY);

            if (drawerAnimator.IsTargetOpen && (string.IsNullOrEmpty(overviewSelectedDeviceKey) || FindUsbPort(overviewSelectedDeviceKey) == null))
            {
                drawerAnimator.SnapClosed();
                settledClosed = true;
            }

            bool showDrawer = !settledClosed && drawerAnimator.ShouldShowDrawer;

            SuspendLayout();
            try
            {
                inspector.ShowCloseButton = true;
                if (leftCardHost.Visible) leftCardHost.Visible = false;
                if (!overviewView.Visible) overviewView.Visible = true;

                if (showDrawer)
                {
                    float p = Math.Max(0f, Math.Min(1f, drawerAnimator.Progress));
                    int targetW = GetHomeDrawerTargetWidth();
                    int drawerH = Math.Max(Theme.S(160), stageH - StagePad * 2);
                    int slideSpan = targetW + StagePad;
                    int visibleSlide = (int)Math.Round(slideSpan * p);
                    int drawerLeft = w - visibleSlide;
                    int gap = (int)Math.Round(Theme.S(4) * p);
                    int overviewW = Math.Max(Theme.S(260), Math.Min(stageW, drawerLeft - stageX - gap));

                    var nextInspectorBounds = new Rectangle(drawerLeft, stageY + StagePad, targetW, drawerH);
                    var nextOverviewBounds = new Rectangle(stageX, stageY, overviewW, stageH);

                    if (inspector.Bounds != nextInspectorBounds) inspector.Bounds = nextInspectorBounds;
                    if (!inspector.Visible) inspector.Visible = true;
                    if (overviewView.Bounds != nextOverviewBounds) overviewView.Bounds = nextOverviewBounds;
                    if (_toast != null && _toast.Visible) _toast.BringToFront();
                }
                else
                {
                    if (inspector.Visible) inspector.Visible = false;
                    var fullOverviewBounds = new Rectangle(stageX, stageY, stageW, stageH);
                    if (overviewView.Bounds != fullOverviewBounds) overviewView.Bounds = fullOverviewBounds;
                }
            }
            finally
            {
                ResumeLayout(false);
            }
        }

        private void ShowToastNotification(string message, IconKind icon, bool isWarning)
        {
            if (IsDisposed || _toast == null || string.IsNullOrEmpty(message)) return;
            if (!IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized) return;

            _toast.ShowToast(message, icon, isWarning);
            PositionToast();
            _toast.BringToFront();
        }

        private void PositionToast()
        {
            if (IsDisposed || _toast == null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            int margin = Theme.S(16);
            Size pref = _toast.GetPreferredSize(Size.Empty);
            int maxW = Math.Max(Theme.S(120), ClientSize.Width - SidebarWidth - margin * 2);
            int targetW = pref.Width > 0 ? Math.Min(maxW, pref.Width) : Math.Min(maxW, _toast.Width);
            int targetH = pref.Height > 0 ? pref.Height : _toast.Height;
            int x = Math.Max(SidebarWidth + margin, ClientSize.Width - margin - targetW);
            int y = Math.Max(TopBarHeight + margin, ClientSize.Height - margin - targetH);
            var nextBounds = new Rectangle(x, y, targetW, targetH);
            if (_toast.Bounds != nextBounds)
            {
                _toast.Bounds = nextBounds;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                uint windowDpi = GetDpiForWindow(Handle);
                if (windowDpi >= 72 && windowDpi <= 480)
                {
                    if (Theme.UpdateDpiScale(windowDpi / 96f))
                    {
                        Font = Theme.FontBody;
                        MinimumSize = Theme.SSize(960, 620);
                        UpdateControlMetrics();
                        LayoutShell();
                    }
                }
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }

            NativeChrome.Apply(this, Theme.IsDark);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (trayEnabled && minimizeToTray && WindowState == FormWindowState.Minimized)
            {
                Hide();
                ShowInTaskbar = false;
                return;
            }
            SnapDrawerToTargetIfAnimating();
            LayoutShell();
            Invalidate(new Rectangle(SidebarWidth, 0, Math.Max(0, Width - SidebarWidth), TopBarHeight));
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_DPICHANGED)
            {
                int newDpi = (int)(message.WParam.ToInt64() & 0xFFFF);
                if (newDpi > 0)
                {
                    ApplyDpiChange(newDpi, message.LParam);
                }
                message.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref message);

            if (message.Msg == WM_DEVICECHANGE)
            {
                int evt = (int)(message.WParam.ToInt64() & 0xFFFF);
                if (evt == DBT_DEVNODES_CHANGED || evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE)
                {
                    usbDirty = true;
                    if (!IsDisposed && !paused)
                    {
                        pendingAutoUsbRescan = true;
                        usbDebounceDueUtc = DateTime.UtcNow.AddMilliseconds(250);
                        deviceChangeTimer.Stop();
                        deviceChangeTimer.Interval = 250;
                        deviceChangeTimer.Start();
                    }
                }
            }
        }

        private void ApplyDpiChange(int newDpi, IntPtr suggestedRectPtr)
        {
            bool changed = Theme.UpdateDpiScale(newDpi / 96f);
            Font = Theme.FontBody;
            MinimumSize = Theme.SSize(960, 620);

            if (suggestedRectPtr != IntPtr.Zero)
            {
                NativeRect suggested = (NativeRect)Marshal.PtrToStructure(suggestedRectPtr, typeof(NativeRect));
                int w = Math.Max(MinimumSize.Width, suggested.Right - suggested.Left);
                int h = Math.Max(MinimumSize.Height, suggested.Bottom - suggested.Top);
                SetWindowPos(Handle, IntPtr.Zero, suggested.Left, suggested.Top, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
            }

            if (changed || suggestedRectPtr != IntPtr.Zero)
            {
                SnapDrawerToTargetIfAnimating();
                UpdateControlMetrics();
                LayoutShell();
                leftCardHost.RelayoutChildren();
                RefreshRows(true);
                Invalidate(true);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && page == 0 && (!string.IsNullOrEmpty(overviewSelectedDeviceKey) || drawerAnimator.IsTargetOpen))
            {
                CloseHomeDrawer(false);
                return true;
            }
            if (keyData == (Keys.Control | Keys.F))
            {
                if (page != 2) SwitchPage(2);
                searchBox.FocusInput();
                return true;
            }
            if (keyData == (Keys.Control | Keys.E))
            {
                ExportDiagnosticReportInteractive();
                return true;
            }
            if (keyData == (Keys.Control | Keys.D1) || keyData == (Keys.Control | Keys.NumPad1))
            {
                SwitchPage(0);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D2) || keyData == (Keys.Control | Keys.NumPad2))
            {
                SwitchPage(1);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D3) || keyData == (Keys.Control | Keys.NumPad3))
            {
                SwitchPage(2);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D4) || keyData == (Keys.Control | Keys.NumPad4))
            {
                SwitchPage(3);
                return true;
            }
            if (keyData == Keys.F5)
            {
                bool isAutoRepeat = (msg.LParam.ToInt64() & (1L << 30)) != 0;
                if (!isAutoRepeat)
                {
                    usbDirty = true;
                    Task ignored = Tick(true);
                }
                return true;
            }
            if (keyData == (Keys.Control | Keys.P))
            {
                SetPaused(!paused);
                if (!paused)
                {
                    Task ignored = Tick();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int left = SidebarWidth;
            int barW = Math.Max(0, ClientSize.Width - left);
            var barRect = new Rectangle(left, 0, barW, TopBarHeight);
            using (var bg = new SolidBrush(Theme.Canvas))
            {
                g.FillRectangle(bg, barRect);
            }
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, left, TopBarHeight - 1, ClientSize.Width, TopBarHeight - 1);
            }

            IconKind titleIcon = page == 0 ? IconKind.Home
                : (page == 1 ? IconKind.Usb : (page == 2 ? IconKind.Process : IconKind.Timeline));
            string titleText = page == 0 ? "首页"
                : (page == 1 ? "USB 拓扑" : (page == 2 ? "后台进程" : "活动记录"));

            float iconS = Theme.Sf(16f);
            Icons.Draw(g, titleIcon, new RectangleF(left + Theme.S(20), (TopBarHeight - iconS) * 0.5f, iconS, iconS),
                Theme.TextPrimary, Theme.Sf(1.45f));

            TextRenderer.DrawText(g, titleText, Theme.FontSection,
                new Rectangle(left + Theme.S(44), 0, Theme.S(160), TopBarHeight),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        private void LayoutShell()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int sbW = SidebarWidth;
            int topH = TopBarHeight;

            sidebar.Bounds = new Rectangle(0, 0, sbW, h);

            // Top bar right-aligned controls
            int padRight = Theme.S(16);
            int btnGap = Theme.S(8);
            int btnY = (topH - pauseButton.Height) / 2;
            pauseButton.Bounds = new Rectangle(w - padRight - pauseButton.Width, btnY, pauseButton.Width, pauseButton.Height);
            refreshButton.Bounds = new Rectangle(pauseButton.Left - btnGap - refreshButton.Width, btnY, refreshButton.Width, refreshButton.Height);
            exportButton.Bounds = new Rectangle(refreshButton.Left - btnGap - exportButton.Width, btnY, exportButton.Width, exportButton.Height);
            themeButton.Bounds = new Rectangle(exportButton.Left - btnGap - themeButton.Width, btnY, themeButton.Width, themeButton.Height);

            int toolAnchor = themeButton.Left - Theme.S(12);

            int switchW = connectedOnlySwitch.PreferredWidth();
            connectedOnlySwitch.Bounds = new Rectangle(toolAnchor - switchW, (topH - Theme.S(32)) / 2, switchW, Theme.S(32));

            int searchMax = Math.Max(Theme.S(140), Math.Min(Theme.S(240), toolAnchor - (sbW + Theme.S(136))));
            searchBox.Bounds = new Rectangle(toolAnchor - searchMax, (topH - Theme.S(32)) / 2, searchMax, Theme.S(32));

            int fY = (topH - clearHistoryButton.Height) / 2;
            clearHistoryButton.Bounds = new Rectangle(toolAnchor - clearHistoryButton.Width, fY, clearHistoryButton.Width, clearHistoryButton.Height);
            filterProcButton.Bounds = new Rectangle(clearHistoryButton.Left - Theme.S(6) - filterProcButton.Width, fY, filterProcButton.Width, filterProcButton.Height);
            filterUsbButton.Bounds = new Rectangle(filterProcButton.Left - Theme.S(4) - filterUsbButton.Width, fY, filterUsbButton.Width, filterUsbButton.Height);
            filterAllButton.Bounds = new Rectangle(filterUsbButton.Left - Theme.S(4) - filterAllButton.Width, fY, filterAllButton.Width, filterAllButton.Height);

            // Stage below top bar
            int stageX = sbW;
            int stageY = topH;
            int stageW = Math.Max(Theme.S(300), w - stageX);
            int stageH = Math.Max(Theme.S(200), h - stageY);

            if (page == 0)
            {
                ApplyHomeDrawerFrame(false);
            }
            else
            {
                overviewView.Visible = false;
                leftCardHost.Visible = true;
                inspector.ShowCloseButton = false;
                inspector.Visible = true;

                int rightW = w < Theme.S(1120) ? Theme.S(292) : Theme.S(336);
                int bodyX = stageX + StagePad;
                int bodyY = stageY + StagePad;
                int bodyH = Math.Max(Theme.S(160), stageH - StagePad * 2);
                int leftW = Math.Max(Theme.S(320), stageW - StagePad * 2 - SectionGap - rightW);

                leftCardHost.Bounds = new Rectangle(bodyX, bodyY, leftW, bodyH);
                inspector.Bounds = new Rectangle(leftCardHost.Right + SectionGap, bodyY, rightW, bodyH);
            }

            if (_toast != null)
            {
                PositionToast();
                if (_toast.Visible) _toast.BringToFront();
            }
        }

        private void SetPaused(bool value)
        {
            paused = value;
            revision++;
            pendingHotplugBeamKeys.Clear();
            if (!paused)
            {
                sampler = new ActivitySampler();
                usbDirty = true;
            }
            else
            {
                deviceChangeTimer.Stop();
                pendingAutoUsbRescan = false;
                usbDebounceDueUtc = DateTime.MinValue;
            }
            oldProcesses = null;
            oldUsb = null;
            pauseButton.Text = paused ? "继续" : "暂停";
            pauseButton.Icon = paused ? IconKind.Play : IconKind.Pause;
            pauseButton.Size = new Size(pauseButton.PreferredWidth(76), Theme.S(30));
            if (trayPauseMenuItem != null) trayPauseMenuItem.Checked = paused;
            LayoutShell();
            if (paused) timer.Stop();
            else timer.Start();
            ShowStatus();
            ShowToastNotification(
                paused ? "已暂停实时监控" : "已恢复实时监控",
                paused ? IconKind.Pause : IconKind.Play,
                false);
        }

        private void SetActivityFilter(string filter)
        {
            if (activityFilter == filter) return;
            activityFilter = filter;
            filterAllButton.ActiveToggle = activityFilter == "ALL";
            filterUsbButton.ActiveToggle = activityFilter == "USB";
            filterProcButton.ActiveToggle = activityFilter == "PROC";
            RefreshRows(false);
        }

        private async Task Tick(bool force = false)
        {
            if (IsDisposed) return;
            if (paused && !force) return;
            if (running)
            {
                if (force) pendingForceRefresh = true;
                return;
            }

            int sampleRevision = revision;
            ActivitySampler activeSampler = sampler;
            running = true;
            bool scanUsb = force || usbDirty || DateTime.UtcNow >= nextUsbScan;
            if (scanUsb) usbDirty = false;
            Task<ActivitySnapshot> activityJob = Task.Run(() => activeSampler.Capture());
            Task<UsbSnapshot> usbJob = scanUsb ? Task.Run(() => UsbSampler.Capture()) : null;
            try
            {
                try
                {
                    ActivitySnapshot sample = await activityJob;
                    if (!IsDisposed && sampleRevision == revision)
                    {
                        activityError = null;
                        UpdateActivity(sample);
                    }
                }
                catch (Exception error)
                {
                    if (sampleRevision == revision) activityError = "进程采集失败（" + error.Message + "）";
                }

                if (usbJob != null)
                {
                    try
                    {
                        UsbSnapshot sample = await usbJob;
                        if (!IsDisposed && sampleRevision == revision)
                        {
                            usbError = null;
                            UpdateUsb(sample);
                        }
                    }
                    catch (Exception error)
                    {
                        if (sampleRevision == revision) usbError = "USB 采集失败（" + error.Message + "）";
                    }
                    nextUsbScan = DateTime.UtcNow.AddSeconds(3);
                }

                if (!IsDisposed && sampleRevision == revision)
                {
                    RefreshRows(true);
                    ShowStatus();
                    if (pendingHotplugBeamKeys.Count > 0)
                    {
                        for (int i = 0; i < pendingHotplugBeamKeys.Count; i++)
                        {
                            overviewView.TriggerHotplugBeam(pendingHotplugBeamKeys[i]);
                        }
                        pendingHotplugBeamKeys.Clear();
                    }
                }
            }
            finally
            {
                running = false;
                if (!IsDisposed)
                {
                    if (pendingForceRefresh)
                    {
                        pendingForceRefresh = false;
                        pendingAutoUsbRescan = false;
                        Task queued = Tick(true);
                    }
                    else if (pendingAutoUsbRescan && !paused)
                    {
                        int waitMs = (int)Math.Ceiling((usbDebounceDueUtc - DateTime.UtcNow).TotalMilliseconds);
                        if (waitMs > 15)
                        {
                            deviceChangeTimer.Stop();
                            deviceChangeTimer.Interval = waitMs;
                            deviceChangeTimer.Start();
                        }
                        else
                        {
                            pendingAutoUsbRescan = false;
                            usbDirty = true;
                            Task queuedUsb = Tick(false);
                        }
                    }
                }
            }
        }

        private void UpdateActivity(ActivitySnapshot sample)
        {
            var current = new Dictionary<int, ProcessSample>(sample.Processes.Count);
            for (int i = 0; i < sample.Processes.Count; i++)
            {
                ProcessSample proc = sample.Processes[i];
                current[proc.Id] = proc;
            }

            if (oldProcesses != null)
            {
                foreach (ProcessSample previous in oldProcesses.Values)
                {
                    ProcessSample now;
                    if (!current.TryGetValue(previous.Id, out now) || Replaced(previous, now))
                        AddEvent(sample.CapturedAt, "进程退出", previous.Name, "PID " + previous.Id);
                }
                foreach (ProcessSample now in current.Values)
                {
                    ProcessSample previous;
                    if (!oldProcesses.TryGetValue(now.Id, out previous) || Replaced(previous, now))
                        AddEvent(sample.CapturedAt, "进程启动", now.Name, "PID " + now.Id);
                }
            }
            oldProcesses = current;
            activity = sample;

            if (sample.Cpu.HasValue)
            {
                AppendHistory(cpuHistory, sample.Cpu.Value);
                AppendTimestamp(timeHistory, sample.CapturedAt.ToString("HH:mm:ss"));
            }
            if (sample.Memory.HasValue)
            {
                AppendHistory(memHistory, sample.Memory.Value);
            }
            if (sample.DiskRead.HasValue && sample.DiskWrite.HasValue)
            {
                AppendHistory(diskReadHistory, (double)sample.DiskRead.Value);
                AppendHistory(diskWriteHistory, (double)sample.DiskWrite.Value);
            }
            if (sample.NetworkTables > 0)
            {
                AppendHistory(socketHistory, sample.SocketCount);
            }

            sidebar.SetSystemCpu(sample.Cpu);

            if (trayEnabled && trayIcon != null && !IsDisposed)
            {
                string tip = sample.Cpu.HasValue
                    ? "电脑活动监控 | CPU " + sample.Cpu.Value.ToString("0.0") + "%"
                    : "电脑活动监控";
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                if (tip != lastTrayText)
                {
                    lastTrayText = tip;
                    try { trayIcon.Text = tip; }
                    catch (Exception) { }
                }
            }
        }

        private static void AppendHistory(List<double> list, double value)
        {
            list.Add(value);
            if (list.Count > HistoryCapacity) list.RemoveAt(0);
        }

        private static void AppendTimestamp(List<string> list, string value)
        {
            list.Add(value);
            if (list.Count > HistoryCapacity) list.RemoveAt(0);
        }

        private static bool Replaced(ProcessSample old, ProcessSample current)
        {
            return old.Started != 0 && current.Started != 0 && old.Started != current.Started;
        }

        private void UpdateUsb(UsbSnapshot sample)
        {
            var current = new Dictionary<string, UsbPort>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sample.Ports.Count; i++)
            {
                UsbPort port = sample.Ports[i];
                if (port.Connected && !string.IsNullOrEmpty(port.Key))
                {
                    current[port.Key] = port;
                }
            }

            var nextBaseline = new Dictionary<string, UsbPort>(current, StringComparer.OrdinalIgnoreCase);
            UsbPort lastConnectedPort = null;
            UsbPort lastDisconnectedPort = null;
            var newlyConnectedKeys = new List<string>();

            if (oldUsb != null && usb != null && usb.UsedFallback == sample.UsedFallback)
            {
                var readable = new HashSet<string>(sample.Ports.Select(port => port.Key), StringComparer.OrdinalIgnoreCase);
                bool complete = sample.UsedFallback || sample.UnreadableHubs + sample.UnreadablePorts == 0;
                DateTime time = DateTime.Now;
                string alertTitle = null;
                string alertBody = null;
                int alertExtra = 0;

                foreach (UsbPort previous in oldUsb.Values)
                {
                    UsbPort now;
                    bool stillPresent = current.TryGetValue(previous.Key, out now);
                    bool canConfirmRemoval = complete || readable.Contains(previous.Key);
                    if (stillPresent ? UsbChanged(previous, now) : canConfirmRemoval)
                    {
                        AddEvent(time, "USB 拔出", previous.Device, PortLabel(previous));
                        lastDisconnectedPort = previous;
                        if (alertTitle == null)
                        {
                            alertTitle = "USB 设备断开连接";
                            alertBody = (previous.Device ?? "USB 设备") + " (" + PortLabel(previous) + ")";
                        }
                        else
                        {
                            alertExtra++;
                        }
                    }
                    else if (!stillPresent && !canConfirmRemoval)
                    {
                        nextBaseline[previous.Key] = previous;
                    }
                }
                foreach (UsbPort now in current.Values)
                {
                    UsbPort previous;
                    if (!oldUsb.TryGetValue(now.Key, out previous) || UsbChanged(previous, now))
                    {
                        AddEvent(time, "USB 插入", now.Device, PortLabel(now));
                        lastConnectedPort = now;
                        if (!string.IsNullOrEmpty(now.Key))
                        {
                            newlyConnectedKeys.Add(now.Key);
                        }
                        if (now.HasWarning)
                        {
                            string hint = !string.IsNullOrEmpty(now.DiagnosticHint)
                                ? now.DiagnosticHint
                                : (now.Speed ?? now.Status ?? "存在速率或状态告警");
                            if (alertTitle == null)
                            {
                                alertTitle = "USB 端口诊断告警";
                                alertBody = (now.Device ?? "USB 设备") + "：" + hint;
                            }
                            else
                            {
                                alertExtra++;
                            }
                        }
                    }
                }

                if (alertTitle != null)
                {
                    if (alertExtra > 0)
                    {
                        alertBody = alertBody + " 等 " + (alertExtra + 1) + " 项设备变动";
                    }
                    TryShowBalloonTip(alertTitle, alertBody, ToolTipIcon.Warning);
                }
            }
            oldUsb = nextBaseline;
            usb = sample;

            if (newlyConnectedKeys.Count > 0)
            {
                pendingHotplugBeamKeys.AddRange(newlyConnectedKeys);
            }

            if (lastConnectedPort != null)
            {
                string devName = string.IsNullOrEmpty(lastConnectedPort.Device) ? "USB 设备" : lastConnectedPort.Device;
                ShowToastNotification("USB 插入: " + devName, IconKind.UsbIn, lastConnectedPort.HasWarning);
            }
            else if (lastDisconnectedPort != null)
            {
                string devName = string.IsNullOrEmpty(lastDisconnectedPort.Device) ? "USB 设备" : lastDisconnectedPort.Device;
                ShowToastNotification("USB 拔出: " + devName, IconKind.UsbOut, true);
            }

            var connected = sample.Ports.Where(p => p.Connected).ToList();
            sidebar.SetDevices(connected);

            if (selectFirstDeviceOnLoad && page == 0 && string.IsNullOrEmpty(overviewSelectedDeviceKey) && connected.Count > 0)
            {
                selectFirstDeviceOnLoad = false;
                UsbPort picked = connected.FirstOrDefault(p => DeviceClassifier.Classify(p) != IconKind.Hub) ?? connected[0];
                overviewSelectedDeviceKey = picked.Key;
                selectionKeys[1] = picked.Key;
                sidebar.SelectedDeviceKey = picked.Key;
                overviewView.SelectedDeviceKey = picked.Key;
                drawerAnimator.SnapOpen();
                ShowDetails(true);
                LayoutShell();
            }
            else if (page == 0 && !string.IsNullOrEmpty(overviewSelectedDeviceKey) && FindUsbPort(overviewSelectedDeviceKey) == null)
            {
                CloseHomeDrawer(false);
            }
        }

        private static bool UsbChanged(UsbPort old, UsbPort current)
        {
            if (old.InstanceId != null && current.InstanceId != null) return old.InstanceId != current.InstanceId;
            return old.HardwareId != null && current.HardwareId != null && old.HardwareId != current.HardwareId;
        }

        private void AddEvent(DateTime time, string kind, string subject, string where)
        {
            history.Insert(0, new ActivityEvent { Time = time, Kind = kind, Subject = subject, Where = where });
            if (history.Count > EventLogStore.MaxPersistedEvents) history.RemoveAt(history.Count - 1);
            eventLogLoadFailed = false;
            eventsDirty = true;
            if (!IsDisposed && !eventSaveTimer.Enabled)
            {
                eventSaveTimer.Start();
            }
        }

        private void ShowStatus()
        {
            string time = activity == null ? "" : " | " + activity.CapturedAt.ToString("HH:mm:ss");
            if (paused)
            {
                sidebar.SetStatus(StatusPillControl.StatusTone.Paused, "已暂停" + time);
                overviewView.SetLive(false);
            }
            else if (activityError != null || usbError != null)
            {
                sidebar.SetStatus(StatusPillControl.StatusTone.Error, (activityError ?? usbError) + time);
                overviewView.SetLive(false);
            }
            else if (activity == null)
            {
                sidebar.SetStatus(StatusPillControl.StatusTone.Paused, "等待采集");
                overviewView.SetLive(false);
            }
            else
            {
                sidebar.SetStatus(StatusPillControl.StatusTone.Live, "实时监控" + time);
                overviewView.SetLive(true);
            }
        }

        private void SwitchPage(int value)
        {
            if (value != 0)
            {
                overviewSelectedDeviceKey = null;
                sidebar.SelectedDeviceKey = null;
                overviewView.SelectedDeviceKey = null;
                drawerAnimator.SnapClosed();
            }
            else
            {
                bool hasValidDevice = !string.IsNullOrEmpty(overviewSelectedDeviceKey) && FindUsbPort(overviewSelectedDeviceKey) != null;
                if (hasValidDevice) drawerAnimator.SnapOpen();
                else drawerAnimator.SnapClosed();
            }

            page = value;
            sidebar.SelectedPage = page;

            connectedOnlySwitch.Visible = page == 1;
            searchBox.Visible = page == 2;
            filterAllButton.Visible = page == 3;
            filterUsbButton.Visible = page == 3;
            filterProcButton.Visible = page == 3;
            clearHistoryButton.Visible = page == 3;

            tableView.Visible = page == 1 || page == 2;
            timelineView.Visible = page == 3;

            if (page == 1)
            {
                tableView.AccessibleName = "USB 拓扑列表";
                tableView.SetColumns(
                    new TableColumn { Header = "集线器", Weight = 25f, MinWidth = 110, RightAlign = false, Sortable = false },
                    new TableColumn { Header = "端口", Weight = 6f, MinWidth = 44, RightAlign = true, Sortable = false },
                    new TableColumn { Header = "设备名称", Weight = 30f, MinWidth = 120, RightAlign = false, Sortable = false },
                    new TableColumn { Header = "状态", Weight = 12f, MinWidth = 76, RightAlign = false, Sortable = false },
                    new TableColumn { Header = "协商速率", Weight = 27f, MinWidth = 136, RightAlign = false, Sortable = false }
                );
                tableView.SortColumn = -1;
            }
            else if (page == 2)
            {
                tableView.AccessibleName = "后台进程列表";
                tableView.SetColumns(
                    new TableColumn { Header = "进程名称", Weight = 25f, MinWidth = 112, RightAlign = false, Sortable = true },
                    new TableColumn { Header = "PID", Weight = 8f, MinWidth = 54, RightAlign = true, Sortable = true },
                    new TableColumn { Header = "CPU", Weight = 10f, MinWidth = 66, RightAlign = true, Sortable = true },
                    new TableColumn { Header = "内存", Weight = 13f, MinWidth = 82, RightAlign = true, Sortable = true },
                    new TableColumn { Header = "读取 I/O", Weight = 17f, MinWidth = 98, RightAlign = true, Sortable = true },
                    new TableColumn { Header = "写入 I/O", Weight = 17f, MinWidth = 98, RightAlign = true, Sortable = true },
                    new TableColumn { Header = "联网", Weight = 10f, MinWidth = 48, RightAlign = true, Sortable = true }
                );
            }

            LayoutShell();
            Invalidate(new Rectangle(SidebarWidth, 0, Math.Max(0, Width - SidebarWidth), TopBarHeight));
            RefreshRows(false);
        }

        private void RefreshRows(bool preserveScroll)
        {
            UpdateSidebarCounts();

            updatingRows = true;
            try
            {
                if (page == 0)
                {
                    List<ProcessSample> topProcs = activity == null
                        ? new List<ProcessSample>()
                        : activity.Processes.OrderByDescending(p => p.Cpu ?? -1).ThenByDescending(p => p.WorkingSet ?? 0).Take(4).ToList();

                    List<TimelineEntry> recent = BuildTimelineEntries(history.Take(3).ToList());
                    overviewView.UpdateData(
                        activity,
                        usb,
                        topProcs,
                        recent,
                        cpuHistory.ToArray(),
                        diskReadHistory.ToArray(),
                        diskWriteHistory.ToArray(),
                        timeHistory.ToArray());
                }
                else if (page == 1)
                {
                    shownPorts = usb == null ? new List<UsbPort>()
                        : usb.Ports.Where(port => !connectedOnlySwitch.Checked || port.Connected).ToList();
                    int count = shownPorts.Count;

                    if (usb == null)
                    {
                        leftCardHost.SetCaption(usbError ?? "正在读取 USB 插口…", "");
                        tableView.SetEmptyMessage("正在扫描 USB 控制器", "首次枚举集线器与即插即用设备…");
                    }
                    else
                    {
                        int warningCount = usb.Ports.Count(port => port.HasWarning);
                        string cap = usb.UsedFallback
                            ? "PnP 设备列表，当前仅能读取已连接设备"
                            : usb.Ports.Count(port => port.Connected) + " 个已连接 / " + usb.Ports.Count + " 个可读端口"
                                + (warningCount > 0 ? " | " + warningCount + " 项诊断告警" : "")
                                + (usb.UnreadableHubs + usb.UnreadablePorts > 0 ? " | 部分集线器或端口不可读" : "");
                        string hint = connectedOnlySwitch.Checked ? "仅显示已连接" : "全部拓扑端口";
                        leftCardHost.SetCaption(cap, hint);
                        tableView.SetEmptyMessage("无匹配 USB 插口", connectedOnlySwitch.Checked ? "当前没有已连接的 USB 设备" : "未检测到可读端口");
                    }

                    int sel = FindSelectedIndex(count, 1);
                    if (sel >= 0) selectionKeys[1] = RowKey(sel);
                    tableView.SetData(count, sel, ProvideUsbCell, preserveScroll);
                }
                else if (page == 2)
                {
                    string term = searchBox.QueryText.Trim();
                    IEnumerable<ProcessSample> matches = activity == null
                        ? Enumerable.Empty<ProcessSample>()
                        : activity.Processes.Where(process =>
                            process.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            process.Id.ToString().Contains(term));
                    shownProcesses = sortDescending
                        ? matches.OrderByDescending(ProcessSortValue).ThenBy(process => process.Id).ToList()
                        : matches.OrderBy(ProcessSortValue).ThenBy(process => process.Id).ToList();

                    int count = shownProcesses.Count;
                    tableView.SortColumn = sortColumn;
                    tableView.SortDescending = sortDescending;

                    if (activity == null)
                    {
                        leftCardHost.SetCaption("正在读取后台进程…", "");
                        tableView.SetEmptyMessage("等待首次进程采样", "");
                    }
                    else
                    {
                        string cap = count + " 个进程" + (activity.NetworkTables < 4 ? " | 部分网络端点不可读" : "");
                        string hint = string.IsNullOrEmpty(term) ? "点击表头排序" : "搜索筛选：" + term;
                        leftCardHost.SetCaption(cap, hint);
                        tableView.SetEmptyMessage("没有匹配的进程", string.IsNullOrEmpty(term) ? "" : "尝试清空搜索框或更换关键词");
                    }

                    int sel = FindSelectedIndex(count, 2);
                    if (sel >= 0 && (userSelectedProcess || shownProcesses[sel].Cpu.HasValue))
                        selectionKeys[2] = RowKey(sel);
                    else if (!userSelectedProcess && count > 0)
                        sel = 0;
                    tableView.SetData(count, sel, ProvideProcessCell, preserveScroll);
                }
                else
                {
                    shownEvents = history.Where(item =>
                    {
                        if (activityFilter == "USB") return item.Kind.StartsWith("USB", StringComparison.Ordinal);
                        if (activityFilter == "PROC") return item.Kind.StartsWith("进程", StringComparison.Ordinal);
                        return true;
                    }).ToList();

                    int count = shownEvents.Count;
                    string cap = count == 0
                        ? "暂无匹配活动记录"
                        : "活动记录 / 共 " + count + " 条" + (history.Count != count ? "（全部 " + history.Count + " 条）" : "");
                    leftCardHost.SetCaption(cap, "自动持久化最近 500 条");

                    List<TimelineEntry> entries = BuildTimelineEntries(shownEvents);
                    timelineView.SetEntries(entries, selectionKeys[3], preserveScroll);
                    if (!string.IsNullOrEmpty(timelineView.SelectedId)) selectionKeys[3] = timelineView.SelectedId;
                }
            }
            finally
            {
                updatingRows = false;
            }

            ShowDetails(!preserveScroll);
        }

        private static List<TimelineEntry> BuildTimelineEntries(List<ActivityEvent> items)
        {
            var entries = new List<TimelineEntry>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                ActivityEvent item = items[i];
                IconKind icon = IconKind.ProcExit;
                Color accent = Theme.TextMuted;
                if (item.Kind == "USB 插入") { icon = IconKind.UsbIn; accent = Theme.Emerald; }
                else if (item.Kind == "USB 拔出") { icon = IconKind.UsbOut; accent = Theme.Amber; }
                else if (item.Kind == "进程启动") { icon = IconKind.ProcStart; accent = Theme.Accent; }

                entries.Add(new TimelineEntry
                {
                    Id = item.Id.ToString(),
                    Time = item.Time,
                    Kind = item.Kind,
                    Subject = item.Subject,
                    Where = item.Where,
                    Icon = icon,
                    Accent = accent
                });
            }
            return entries;
        }

        private void UpdateSidebarCounts()
        {
            string usbCount = usb == null ? "0" : usb.Ports.Count(p => p.Connected) + "/" + usb.Ports.Count;
            string procCount = activity == null ? "0" : activity.Processes.Count.ToString();
            string histCount = history.Count.ToString();
            sidebar.SetCounts(usbCount, procCount, histCount);
        }

        private int FindSelectedIndex(int count, int tabIndex)
        {
            if (count == 0) return -1;
            string key = selectionKeys[tabIndex];
            if (!string.IsNullOrEmpty(key))
            {
                for (int i = 0; i < count; i++)
                {
                    if (RowKey(i) == key) return i;
                }
            }
            return 0;
        }

        private UsbPort FindUsbPort(string key)
        {
            if (usb == null || string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < usb.Ports.Count; i++)
            {
                if (string.Equals(usb.Ports[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return usb.Ports[i];
            }
            return null;
        }

        private TableCellData ProvideUsbCell(int row, int col)
        {
            UsbPort port = shownPorts[row];
            switch (col)
            {
                case 0:
                    return new TableCellData { Kind = CellKind.Text, Text = port.Hub, Ink = Theme.TextPrimary };
                case 1:
                    return new TableCellData
                    {
                        Kind = CellKind.MonoText,
                        Text = port.Number == 0 ? "—" : port.Number.ToString(),
                        Ink = port.Number == 0 ? Theme.TextMuted : Theme.TextSecondary
                    };
                case 2:
                    return new TableCellData
                    {
                        Kind = CellKind.Text,
                        Text = port.Device ?? "—",
                        Ink = port.Connected ? Theme.TextPrimary : Theme.TextMuted
                    };
                case 3:
                    if (port.Connected)
                    {
                        return new TableCellData
                        {
                            Kind = CellKind.Pill,
                            Text = port.HasWarning ? "已连接 !" : port.Status,
                            Ink = port.HasWarning ? Theme.Amber : Theme.Emerald,
                            Fill = port.HasWarning ? Theme.AmberFill : Theme.EmeraldFill,
                            Border = port.HasWarning ? Theme.AmberBorder : Theme.EmeraldBorder
                        };
                    }
                    if (port.Status == "空闲")
                    {
                        return new TableCellData
                        {
                            Kind = CellKind.Pill,
                            Text = port.Status,
                            Ink = Theme.TextMuted,
                            Fill = Theme.MutedFill,
                            Border = Theme.MutedBorder
                        };
                    }
                    return new TableCellData
                    {
                        Kind = CellKind.Pill,
                        Text = port.Status,
                        Ink = Theme.Amber,
                        Fill = Theme.AmberFill,
                        Border = Theme.AmberBorder
                    };
                default:
                    string spd = port.Speed ?? "—";
                    bool superSpeed = spd.IndexOf("SuperSpeed", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool warn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
                    if (spd == "—")
                    {
                        return new TableCellData { Kind = CellKind.MonoText, Text = "—", Ink = Theme.TextMuted };
                    }
                    return new TableCellData
                    {
                        Kind = CellKind.Pill,
                        Text = spd,
                        Ink = warn ? Theme.Amber : (superSpeed ? Theme.Accent : Theme.TextSecondary),
                        Fill = warn ? Theme.AmberFill : (superSpeed ? Theme.AccentFill : Theme.Well),
                        Border = warn ? Theme.AmberBorder : (superSpeed ? Theme.AccentBorder : Theme.Hairline)
                    };
            }
        }

        private TableCellData ProvideProcessCell(int row, int col)
        {
            ProcessSample process = shownProcesses[row];
            switch (col)
            {
                case 0:
                    return new TableCellData { Kind = CellKind.Text, Text = process.Name, Ink = Theme.TextPrimary };
                case 1:
                    return new TableCellData { Kind = CellKind.MonoText, Text = process.Id.ToString(), Ink = Theme.TextMuted };
                case 2:
                    double cpuVal = process.Cpu ?? 0.0;
                    return new TableCellData
                    {
                        Kind = CellKind.BarMetric,
                        Text = Percent(process.Cpu),
                        Ink = cpuVal >= 20.0 ? Theme.PickThresholdColor(cpuVal) : (cpuVal > 0.5 ? Theme.TextPrimary : Theme.TextSecondary),
                        Fill = Theme.PickThresholdColor(cpuVal),
                        BarFraction = Math.Min(1.0, cpuVal / 100.0)
                    };
                case 3:
                    long ws = process.WorkingSet ?? 0L;
                    double memRatio = (activity != null && activity.MemoryTotalBytes.HasValue && activity.MemoryTotalBytes.Value > 0)
                        ? Math.Min(1.0, ws / (double)activity.MemoryTotalBytes.Value * 4.0)
                        : Math.Min(1.0, ws / (1024.0 * 1024.0 * 1024.0));
                    return new TableCellData
                    {
                        Kind = CellKind.BarMetric,
                        Text = Bytes(process.WorkingSet),
                        Ink = ws >= 512L * 1024L * 1024L ? Theme.TextPrimary : Theme.TextSecondary,
                        Fill = Theme.Accent,
                        BarFraction = memRatio
                    };
                case 4:
                    bool activeRead = process.ReadRate.HasValue && process.ReadRate.Value > 0.5;
                    return new TableCellData
                    {
                        Kind = CellKind.Rate,
                        Text = Rate(process.ReadRate),
                        Ink = activeRead ? Theme.TextPrimary : Theme.TextMuted
                    };
                case 5:
                    bool activeWrite = process.WriteRate.HasValue && process.WriteRate.Value > 0.5;
                    return new TableCellData
                    {
                        Kind = CellKind.Rate,
                        Text = Rate(process.WriteRate),
                        Ink = activeWrite ? Theme.Accent : Theme.TextMuted
                    };
                default:
                    bool netOk = activity != null && activity.NetworkTables != 0;
                    int connCount = process.Connections.Count;
                    return new TableCellData
                    {
                        Kind = CellKind.MonoText,
                        Text = !netOk ? "—" : connCount.ToString(),
                        Ink = connCount > 0 ? Theme.TextPrimary : Theme.TextMuted
                    };
            }
        }

        private IComparable ProcessSortValue(ProcessSample process)
        {
            switch (sortColumn)
            {
                case 0: return process.Name.ToUpperInvariant();
                case 1: return process.Id;
                case 2: return process.Cpu ?? -1;
                case 3: return process.WorkingSet ?? -1;
                case 4: return process.ReadRate ?? -1;
                case 5: return process.WriteRate ?? -1;
                default: return process.Connections.Count;
            }
        }

        private string RowKey(int index)
        {
            if (page == 1 && index >= 0 && index < shownPorts.Count) return shownPorts[index].Key;
            if (page == 2 && index >= 0 && index < shownProcesses.Count) return shownProcesses[index].Key;
            if (page == 3 && index >= 0 && index < shownEvents.Count) return shownEvents[index].Id.ToString();
            return "";
        }

        private void ShowDetails(bool resetScroll)
        {
            var model = new InspectorModel();
            if (page == 0)
            {
                UsbPort port = FindUsbPort(overviewSelectedDeviceKey);
                if (port == null)
                {
                    if (!drawerAnimator.IsActive)
                    {
                        inspector.SetModel(null, resetScroll);
                    }
                    return;
                }
                FillUsbInspector(model, port);
            }
            else if (page == 1)
            {
                int index = tableView.SelectedIndex;
                model.EmptyTitle = "USB 插口详情";
                model.EmptyBody = "读取到的插口会显示在左侧列表，选中一行即可查看控制器路径与设备实例。";
                if (index >= 0 && index < shownPorts.Count)
                {
                    FillUsbInspector(model, shownPorts[index]);
                }
            }
            else if (page == 2)
            {
                int index = tableView.SelectedIndex;
                model.EmptyTitle = "进程详情";
                model.EmptyBody = "输入进程名称或 PID 可快速筛选列表，选中任意进程查看可执行路径与实时网络端点。";
                if (index >= 0 && index < shownProcesses.Count)
                {
                    ProcessSample process = shownProcesses[index];
                    if (imagePathKey != process.Key)
                    {
                        imagePathKey = process.Key;
                        imagePath = ActivitySampler.ImagePath(process.Id, process.Started);
                    }

                    model.HeaderIcon = IconKind.Process;
                    model.HeaderTitle = process.Name;
                    model.HeaderSubtitle = "PID " + process.Id;
                    model.BadgeText = Percent(process.Cpu) + " CPU";
                    double cpuVal = process.Cpu ?? 0.0;
                    Color cpuTone = Theme.PickThresholdColor(cpuVal);
                    model.BadgeInk = cpuTone;
                    model.BadgeFill = Theme.WithAlpha(cpuTone, 26);
                    model.BadgeBorder = Theme.WithAlpha(cpuTone, 70);

                    model.Specs.Add(new InspectorPair { Label = "工作集内存", Value = Bytes(process.WorkingSet), IsMono = true });
                    model.Specs.Add(new InspectorPair { Label = "读取速率", Value = Rate(process.ReadRate), IsMono = true });
                    model.Specs.Add(new InspectorPair { Label = "写入速率", Value = Rate(process.WriteRate), IsMono = true });
                    model.Specs.Add(new InspectorPair
                    {
                        Label = "网络端点",
                        Value = activity != null && activity.NetworkTables > 0 ? process.Connections.Count.ToString() : "—",
                        IsMono = true
                    });

                    model.Blocks.Add(new InspectorCopyBlock { Label = "程序映像路径", Content = imagePath ?? "不可用", IsMono = true });

                    for (int i = 0; i < process.Connections.Count; i++)
                    {
                        Connection conn = process.Connections[i];
                        model.Endpoints.Add(new InspectorEndpoint
                        {
                            Protocol = conn.Protocol,
                            State = conn.State,
                            Local = conn.Local,
                            Remote = conn.Remote
                        });
                    }
                    if (process.Connections.Count == 0)
                    {
                        string msg = (activity != null && activity.NetworkTables == 4) ? "当前无活跃 TCP / UDP 端点" : "部分系统网络表不可读";
                        model.Blocks.Add(new InspectorCopyBlock { Label = "网络端点", Content = msg, IsMono = false });
                    }
                }
            }
            else
            {
                int index = timelineView.SelectedIndex;
                model.EmptyTitle = "事件详情";
                model.EmptyBody = "活动记录会自动保存并在重启后恢复，包含 USB 插拔、进程启动与退出。";
                if (index >= 0 && index < shownEvents.Count)
                {
                    ActivityEvent item = shownEvents[index];
                    bool usbEvent = item.Kind.StartsWith("USB", StringComparison.Ordinal);
                    model.HeaderIcon = usbEvent ? IconKind.Usb : IconKind.Process;
                    model.HeaderTitle = item.Subject ?? "—";
                    model.HeaderSubtitle = item.Time.ToString("yyyy-MM-dd HH:mm:ss");
                    model.BadgeText = item.Kind;

                    Color tone = Theme.TextSecondary;
                    if (item.Kind == "USB 插入") tone = Theme.Emerald;
                    else if (item.Kind == "USB 拔出") tone = Theme.Amber;
                    else if (item.Kind == "进程启动") tone = Theme.Accent;

                    model.BadgeInk = tone;
                    model.BadgeFill = Theme.WithAlpha(tone, 26);
                    model.BadgeBorder = Theme.WithAlpha(tone, 70);

                    model.Specs.Add(new InspectorPair { Label = "事件类型", Value = item.Kind, IsMono = false, ValueColor = tone });
                    model.Specs.Add(new InspectorPair { Label = "触发时间", Value = item.Time.ToString("HH:mm:ss"), IsMono = true });
                    model.Blocks.Add(new InspectorCopyBlock { Label = "目标对象", Content = item.Subject ?? "—", IsMono = false });
                    model.Blocks.Add(new InspectorCopyBlock { Label = "来源 / 上下文", Content = item.Where ?? "—", IsMono = true });
                }
            }

            inspector.SetModel(model, resetScroll);
        }

        private static void FillUsbInspector(InspectorModel model, UsbPort port)
        {
            bool warn = port.HasWarning || DeviceClassifier.IsSlowOrFault(port);
            model.HeaderIcon = DeviceClassifier.Classify(port);
            model.HeaderTitle = port.Device ?? "空闲端口";
            model.HeaderSubtitle = PortLabel(port);
            model.BadgeText = port.Status;

            if (port.HasWarning && !string.IsNullOrEmpty(port.DiagnosticHint))
            {
                model.AlertText = port.DiagnosticHint;
            }

            if (port.Connected)
            {
                if (port.HasWarning)
                {
                    model.BadgeInk = Theme.Amber;
                    model.BadgeFill = Theme.AmberFill;
                    model.BadgeBorder = Theme.AmberBorder;
                }
                else
                {
                    model.BadgeInk = Theme.Emerald;
                    model.BadgeFill = Theme.EmeraldFill;
                    model.BadgeBorder = Theme.EmeraldBorder;
                }
            }
            else if (port.Status == "空闲")
            {
                model.BadgeInk = Theme.TextMuted;
                model.BadgeFill = Theme.MutedFill;
                model.BadgeBorder = Theme.MutedBorder;
            }
            else
            {
                model.BadgeInk = Theme.Amber;
                model.BadgeFill = Theme.AmberFill;
                model.BadgeBorder = Theme.AmberBorder;
            }

            string hubTag = port.HubIndex > 0
                ? "Hub #" + port.HubIndex + (port.Number > 0 ? " / 端口 " + port.Number : "")
                : (port.Number > 0 ? "端口 " + port.Number : "—");
            string usbVersion = DiagnosticExporter.FormatBcdUsb(port.BcdUsb);
            string connectorForm;
            if (port.IsTypeC)
            {
                connectorForm = port.CompanionPortNumber > 0
                    ? "Type-C (伴生端口 " + port.CompanionPortNumber + ")"
                    : "Type-C";
            }
            else if (port.CompanionPortNumber > 0)
            {
                connectorForm = "标准接口 (伴生端口 " + port.CompanionPortNumber + ")";
            }
            else
            {
                connectorForm = port.Connected ? "标准接口" : "—";
            }

            model.Specs.Add(new InspectorPair { Label = "集线器", Value = port.Hub ?? "—", IsMono = false });
            model.Specs.Add(new InspectorPair { Label = "拓扑编号", Value = hubTag, IsMono = true });
            model.Specs.Add(new InspectorPair
            {
                Label = "协商速率",
                Value = port.Speed ?? "—",
                IsMono = true,
                ValueColor = warn ? Theme.Amber : Theme.Accent
            });
            model.Specs.Add(new InspectorPair { Label = "USB 协议版本", Value = usbVersion, IsMono = true });
            model.Specs.Add(new InspectorPair
            {
                Label = "接口形态",
                Value = connectorForm,
                IsMono = false,
                ValueColor = port.IsTypeC ? Theme.Accent : Color.Empty
            });
            if (!string.IsNullOrEmpty(port.Manufacturer))
            {
                model.Specs.Add(new InspectorPair { Label = "制造商", Value = port.Manufacturer, IsMono = false });
            }
            if (!string.IsNullOrEmpty(port.ProductName) &&
                !string.Equals(port.ProductName, port.Device, StringComparison.OrdinalIgnoreCase))
            {
                model.Specs.Add(new InspectorPair { Label = "产品名称", Value = port.ProductName, IsMono = false });
            }
            model.Specs.Add(new InspectorPair { Label = "VID : PID", Value = port.HardwareId ?? "—", IsMono = true });

            model.Blocks.Add(new InspectorCopyBlock { Label = "Windows 连接路径", Content = port.Location ?? "—", IsMono = true });
            model.Blocks.Add(new InspectorCopyBlock { Label = "设备实例 ID", Content = port.InstanceId ?? "—", IsMono = true });
        }

        private static string PortLabel(UsbPort port)
        {
            if (port == null) return "—";
            if (!string.IsNullOrEmpty(port.ShortPortTag)) return port.ShortPortTag;
            return (port.Hub ?? "未知集线器") + (port.Number == 0 ? "" : " / 端口 " + port.Number);
        }

        private static string Percent(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.0") + "%" : "—";
        }

        private static string Rate(double? value)
        {
            return value.HasValue ? Bytes(value) + "/s" : "—";
        }

        private static string Bytes(double? value)
        {
            if (!value.HasValue) return "—";
            double amount = value.Value;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int unit = 0;
            while (amount >= 1024 && unit < units.Length - 1)
            {
                amount /= 1024;
                unit++;
            }
            return amount.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
        }

        protected override void Dispose(bool disposing)
        {
            Icon iconToDispose = null;
            if (disposing)
            {
                if (drawerAnimator != null)
                {
                    AnimationScheduler.Unregister(drawerAnimator);
                    drawerAnimator.SnapClosed();
                }
                timer.Dispose();
                deviceChangeTimer.Dispose();
                eventSaveTimer.Dispose();

                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                    trayIcon.Icon = null;
                    trayIcon.Dispose();
                    trayIcon = null;
                }
                if (trayMenu != null)
                {
                    trayMenu.Dispose();
                    trayMenu = null;
                }
                if (trayIconGraphic != null)
                {
                    trayIconGraphic.Dispose();
                    trayIconGraphic = null;
                }
                if (appIcon != null)
                {
                    Icon = null;
                    iconToDispose = appIcon;
                    appIcon = null;
                }
            }
            base.Dispose(disposing);
            if (iconToDispose != null)
            {
                iconToDispose.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private sealed class DrawerSlideAnimator : IAnimatable
        {
            private readonly MonitorWindow _owner;
            private readonly TweenValue _progress = new TweenValue(0f, 0.22f, CubicBezier.EaseDrawer);
            private bool _targetOpen;

            public DrawerSlideAnimator(MonitorWindow owner)
            {
                _owner = owner;
            }

            public float Progress { get { return _progress.Value; } }
            public bool IsTargetOpen { get { return _targetOpen; } }
            public bool IsActive { get { return _progress.IsActive; } }
            public bool ShouldShowDrawer { get { return _targetOpen || _progress.IsActive || _progress.Value > 0.001f; } }

            public void OpenAnimated()
            {
                if (_targetOpen && _progress.IsActive) return;
                _targetOpen = true;
                if (_progress.Value >= 0.999f)
                {
                    _progress.Snap(1f);
                    return;
                }
                float duration = 0.22f * Math.Max(0.35f, 1f - _progress.Value);
                _progress.AnimateTo(1f, duration, CubicBezier.EaseDrawer);
                AnimationScheduler.Wake();
            }

            public void CloseAnimated()
            {
                if (!_targetOpen && _progress.IsActive) return;
                _targetOpen = false;
                if (_progress.Value <= 0.001f)
                {
                    _progress.Snap(0f);
                    return;
                }
                float duration = 0.17f * Math.Max(0.35f, _progress.Value);
                _progress.AnimateTo(0f, duration, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
            }

            public void SnapOpen()
            {
                _targetOpen = true;
                _progress.Snap(1f);
            }

            public void SnapClosed()
            {
                _targetOpen = false;
                _progress.Snap(0f);
            }

            public bool Advance(float dt)
            {
                if (_owner.IsDisposed || !_progress.IsActive)
                {
                    return false;
                }

                bool stillRunning = _progress.Step(dt);
                _owner.ApplyHomeDrawerFrame(!stillRunning && !_targetOpen);
                return stillRunning;
            }
        }

        private sealed class CardFramePanel : Panel
        {
            private static int CaptionHeight { get { return Theme.S(36); } }
            private string _caption = "";
            private string _hint = "";
            private Control _childA;
            private Control _childB;
            private readonly EventHandler _themeHandler;

            public CardFramePanel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.CardSurface;
                _themeHandler = delegate
                {
                    BackColor = Theme.CardSurface;
                    LayoutChildren();
                    Invalidate();
                };
                Theme.ThemeChanged += _themeHandler;
            }

            public void AddContentControls(Control a, Control b)
            {
                _childA = a;
                _childB = b;
                Controls.Add(a);
                Controls.Add(b);
                LayoutChildren();
            }

            public void RelayoutChildren()
            {
                LayoutChildren();
            }

            public void SetCaption(string caption, string hint)
            {
                string c = caption ?? "";
                string h = hint ?? "";
                if (_caption == c && _hint == h) return;
                _caption = c;
                _hint = h;
                Invalidate(new Rectangle(0, 0, Width, CaptionHeight));
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                LayoutChildren();
            }

            private void LayoutChildren()
            {
                var contentBounds = new Rectangle(1, CaptionHeight, Math.Max(40, Width - 2), Math.Max(40, Height - CaptionHeight - Theme.S(8)));
                if (_childA != null) _childA.Bounds = contentBounds;
                if (_childB != null) _childB.Bounds = contentBounds;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                Theme.DrawRoundedCard(g, ClientRectangle, Theme.Sf(12f), Theme.CardSurface, Theme.Hairline, true);

                using (var pen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(pen, 1, CaptionHeight - 1, Width - 2, CaptionHeight - 1);
                }

                int padX = Theme.S(16);
                int hintW = string.IsNullOrEmpty(_hint) ? 0
                    : TextRenderer.MeasureText(_hint, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(12);

                var capRect = new Rectangle(padX, 0, Math.Max(Theme.S(40), Width - padX * 2 - hintW), CaptionHeight - 1);
                TextRenderer.DrawText(g, _caption, Theme.FontSmall, capRect, Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

                if (hintW > 0)
                {
                    var hintRect = new Rectangle(Width - padX - hintW, 0, hintW, CaptionHeight - 1);
                    TextRenderer.DrawText(g, _hint, Theme.FontMicro, hintRect, Theme.TextMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) Theme.ThemeChanged -= _themeHandler;
                base.Dispose(disposing);
            }
        }
    }
}
