using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PcActivityMonitor
{
    internal sealed class MonitorWindow : Form
    {
        private const int HistoryCapacity = 40;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_HOTKEY = 0x0312;
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private const int HOTKEY_CLICKTHROUGH_ID = 0x4B52;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private bool _clickThroughHotKeyRegistered;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private const int PageHome = 0;
        private const int PageHardware = 1;
        private const int PageUsb = 2;
        private const int PageProcesses = 3;
        private const int PageClipboard = 4;
        private const int PageActivity = 5;
        private const int PageDaily = 6;
        private const int PageCount = 7;

        private int SidebarWidth
        {
            get
            {
                if (IsSidebarCompact()) return Theme.S(60);
                if (ClientSize.Width >= Theme.S(1680)) return Theme.S(256);
                if (ClientSize.Width > 0 && ClientSize.Width < Theme.S(1060)) return Theme.S(216);
                return Theme.S(244);
            }
        }
        private static int TopBarHeight { get { return Theme.S(50); } }
        private static int SubBarHeight { get { return Theme.S(42); } }
        private static int StagePad { get { return Theme.S(16); } }
        private static int SectionGap { get { return Theme.S(12); } }

        private bool IsSidebarCompact()
        {
            if (ClientSize.Width > 0 && ClientSize.Width < Theme.S(720)) return true;
            if (userSidebarCompactOverride.HasValue) return userSidebarCompactOverride.Value;
            return ClientSize.Width > 0 && ClientSize.Width < Theme.S(900);
        }

        private readonly Timer timer = new Timer { Interval = 1500 };
        private readonly Timer deviceChangeTimer = new Timer { Interval = 250 };
        private readonly Timer eventSaveTimer = new Timer { Interval = 5000 };

        // Meso telemetry & local stores
        private readonly SystemHardwareSampler hardwareSampler = new SystemHardwareSampler();
        private readonly HardwareSensorSampler sensorSampler = new HardwareSensorSampler();
        private readonly DeviceProfileStore deviceProfiles = new DeviceProfileStore();
        private readonly ClipboardHistoryStore clipboardStore = new ClipboardHistoryStore();
        private readonly AlertEngine alertEngine = new AlertEngine();
        private HudDisplayConfig hudDisplayConfig;
        private AlertPolicy alertPolicy;
        private UpdatePreferences updatePrefs;
        private ReleaseInfo cachedLatestRelease;
        private bool cachedHasUpdate;
        private bool checkingUpdates;
        private readonly bool launchedJustUpdated;
        private readonly Timer updateCheckTimer = new Timer { Interval = 4000 };
        private readonly GlobalClipboardController globalClipboard;
        private string initialClipboardNotice;
        private readonly KeepAwake keepAwake = new KeepAwake();

        // Meso 2-pane layout controls
        private readonly MesoSidebar sidebar = new MesoSidebar();
        private readonly SpatialOverviewView overviewView = new SpatialOverviewView();
        private readonly HardwarePowerView hardwareView = new HardwarePowerView();
        private readonly DailyActivityTracker dailyTracker = new DailyActivityTracker();
        private readonly DailyActivityView dailyView;

        // Top bar persistent controls (21st.dev #26923 Segmented Tabs + #24911 KBD in Button)
        private readonly SegmentedTabControl themeTabs = new SegmentedTabControl();
        private readonly ActionButtonControl hudButton = new ActionButtonControl
        {
            Text = "桌面监控",
            Icon = IconKind.Hud,
            ShortcutHint = "Ctrl+H",
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly ActionButtonControl exportButton = new ActionButtonControl
        {
            Text = "导出",
            Icon = IconKind.Export,
            ShortcutHint = "Ctrl+E",
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly ActionButtonControl refreshButton = new ActionButtonControl
        {
            Text = "立即刷新",
            Icon = IconKind.Refresh,
            ShortcutHint = "F5",
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly ActionButtonControl pauseButton = new ActionButtonControl
        {
            Text = "暂停",
            Icon = IconKind.Pause,
            ShortcutHint = "Ctrl+P",
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };

        // Contextual page toolbar controls
        private readonly AnimatedSwitchControl connectedOnlySwitch = new AnimatedSwitchControl
        {
            Text = "仅显示已连接"
        };
        private readonly SearchBoxControl searchBox = new SearchBoxControl
        {
            Placeholder = "搜索进程或 PID",
            ShortcutHint = "Ctrl+F"
        };
        private readonly SegmentedTabControl clipFilterTabs = new SegmentedTabControl();
        private readonly AnimatedSwitchControl clipPauseSwitch = new AnimatedSwitchControl
        {
            Text = "暂停记录"
        };
        private readonly ActionButtonControl clearClipButton = new ActionButtonControl
        {
            Text = "清空",
            Icon = IconKind.Clear,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };
        private readonly SegmentedTabControl activityFilterTabs = new SegmentedTabControl();
        private readonly ActionButtonControl clearHistoryButton = new ActionButtonControl
        {
            Text = "清空",
            Icon = IconKind.Clear,
            Variant = ActionButtonControl.ButtonVariant.Secondary
        };

        // Pages 2..5 main views
        private readonly CardFramePanel leftCardHost = new CardFramePanel();
        private readonly ClipboardFilmStrip clipFilm = new ClipboardFilmStrip(); // Kora creative v9: clipboard film strip
        private readonly ActivityScopeStrip actScope = new ActivityScopeStrip(); // Kora creative v9: activity oscilloscope
        private readonly MonitorTableView tableView = new MonitorTableView();
        private readonly ActivityTimelineView timelineView = new ActivityTimelineView();
        private readonly InspectorPanelControl inspector = new InspectorPanelControl();
        private readonly ToastOverlayControl _toast = new ToastOverlayControl();
        private readonly DrawerSlideAnimator drawerAnimator;
        private readonly List<string> pendingHotplugBeamKeys = new List<string>();

        // Mini HUD floating island, Taskbar shortcut & Tray Bento flyout (lazy-created)
        private MiniHudForm miniHud;
        private TaskbarMonitorBar taskbarBar;
        private TrayMonitorFlyoutForm trayFlyout;
        private CriticalAlertPopupForm alertPopup;
        private readonly Queue<AlertNotification> pendingAlerts = new Queue<AlertNotification>();
        private ContextMenuStrip hudButtonMenu;

        // System tray controls
        private bool trayEnabled;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ToolStripMenuItem trayHudMenuItem;
        private ToolStripMenuItem trayEdgeAutoHideItem;
        private ToolStripMenuItem trayTaskbarMenuItem;
        private ToolStripMenuItem trayClickThroughMenuItem;
        private ToolStripMenuItem trayCheckUpdateItem;
        private ToolStripMenuItem trayAutoUpdateItem;
        private ToolStripMenuItem trayPauseMenuItem;
        private ToolStripMenuItem trayAwakeItem;
        private ToolStripMenuItem trayCloseToBgMenuItem;
        private ToolStripMenuItem trayMinimizeMenuItem;
        private ToolStripMenuItem trayAutoStartBgMenuItem;
        private Icon trayIconGraphic;
        private bool closeToBackground = true;
        private bool minimizeToTray;
        private bool allowRealExit;
        private bool suppressInitialShow;
        private bool backgroundInitialized;
        private bool mainUiNeedsRefresh;
        private bool shownBackgroundHint;
        private DateTime lastBalloonUtc = DateTime.MinValue;
        private string lastTrayText = BrandAsset.AppName;

        // Telemetry history ring buffers
        private readonly List<double> cpuHistory = new List<double>();
        private readonly List<double> gpuHistory = new List<double>();
        private readonly List<double> memHistory = new List<double>();
        private readonly List<double> diskReadHistory = new List<double>();
        private readonly List<double> diskWriteHistory = new List<double>();
        private readonly List<double> netDownHistory = new List<double>();
        private readonly List<double> socketHistory = new List<double>();
        private readonly List<string> timeHistory = new List<string>();

        // State & snapshots
        private readonly List<ActivityEvent> history = new List<ActivityEvent>();
        private ActivitySampler sampler = new ActivitySampler();
        private ActivitySnapshot activity;
        private SystemHardwareSnapshot hardware;
        private HardwareSensorSnapshot sensors;
        private BluetoothSnapshot bluetooth;
        private UsbSnapshot usb;
        private List<UsbPort> shownPorts = new List<UsbPort>();
        private List<ProcessSample> shownProcesses = new List<ProcessSample>();
        private List<ClipboardHistoryEntry> shownClipboard = new List<ClipboardHistoryEntry>();
        private List<ActivityEvent> shownEvents = new List<ActivityEvent>();
        private Dictionary<string, UsbPort> oldUsb;
        private Dictionary<int, ProcessSample> oldProcesses;
        private readonly string[] selectionKeys = new string[PageCount];
        private string overviewSelectedDeviceKey;
        private string imagePathKey, imagePath;
        private bool imagePathExists;
        private string activityError, usbError;
        private string activityFilter = "ALL";
        private string clipboardFilter = "ALL";
        private string processSearchQuery = "";
        private string clipboardSearchQuery = "";
        private int page, sortColumn = 2, revision;
        private int topBarRightControlsLeft;
        private int subBarRows;
        private bool? userSidebarCompactOverride;
        private bool hasExplicitInitialSize;
        private bool displaySettingsSubscribed;
        private bool controlsInitialized;
        private bool syncingSearchBox;
        private bool _clipboardListening;
        private bool _suppressNextClipboardCapture;
        private DateTime _suppressClipboardUntilUtc = DateTime.MinValue;
        private bool _initialClipboardSeeded;
        private bool sortDescending = true, updatingRows, running, paused, usbDirty = true, userSelectedProcess, selectFirstDeviceOnLoad;
        private bool pendingForceRefresh, pendingAutoUsbRescan, eventsDirty, eventLogLoadFailed;
        private DateTime nextUsbScan, nextBtScan, usbDebounceDueUtc = DateTime.MinValue;
        private DateTime nextProfileSaveUtc = DateTime.UtcNow.AddSeconds(30);
        private DateTime dailyNetDate = DateTime.Today;
        private DateTime lastNetAccumUtc = DateTime.MinValue;
        private ulong dailyNetDownBytes;
        private ulong dailyNetUpBytes;
        private Icon appIcon;

        public MonitorWindow() : this(0, null, false, false, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice)
            : this(initialTab, initialSize, selectFirstDevice, false, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice, bool disableTray)
            : this(initialTab, initialSize, selectFirstDevice, disableTray, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice, bool disableTray, bool startInBackground)
            : this(initialTab, initialSize, selectFirstDevice, disableTray, startInBackground, false)
        {
        }

        public MonitorWindow(int initialTab, Size? initialSize, bool selectFirstDevice, bool disableTray, bool startInBackground, bool justUpdated)
        {
            selectFirstDeviceOnLoad = selectFirstDevice;
            launchedJustUpdated = justUpdated;
            dailyView = new DailyActivityView(new ProjectRules(), dailyTracker);
            globalClipboard = new GlobalClipboardController(clipboardStore, NotifyClipboard);
            keepAwake.Changed += UpdateAwakeStatus;
            trayEnabled = !disableTray;
            hudDisplayConfig = HudDisplayConfig.LoadFromDisk();
            alertPolicy = AlertPolicy.LoadFromDisk();
            updatePrefs = UpdatePreferences.LoadFromDisk();
            LoadBackgroundPrefs();
            if (startInBackground && trayEnabled)
            {
                suppressInitialShow = true;
                ShowInTaskbar = false;
            }

            // Initialize animator and segmented tabs BEFORE sizing so resize hooks never observe nulls
            drawerAnimator = new DrawerSlideAnimator(this);
            AnimationScheduler.Register(drawerAnimator);

            themeTabs.AccessibleName = "主题切换";
            themeTabs.SetItems(
                new SegmentedTabItem { Value = "LIGHT", Label = "浅色", Icon = IconKind.Sun },
                new SegmentedTabItem { Value = "DARK", Label = "深色", Icon = IconKind.Moon }
            );
            themeTabs.SelectByValue(Theme.IsDark ? "DARK" : "LIGHT", false);

            clipFilterTabs.AccessibleName = "剪贴板分类筛选";
            clipFilterTabs.SetItems(
                new SegmentedTabItem { Value = "ALL", Label = "全部", Icon = IconKind.None },
                new SegmentedTabItem { Value = "LINK", Label = "链接", Icon = IconKind.None },
                new SegmentedTabItem { Value = "PATH", Label = "路径", Icon = IconKind.None },
                new SegmentedTabItem { Value = "TEXT", Label = "文本", Icon = IconKind.None }
            );
            clipFilterTabs.SelectByValue("ALL", false);

            activityFilterTabs.AccessibleName = "活动事件筛选";
            activityFilterTabs.SetItems(
                new SegmentedTabItem { Value = "ALL", Label = "全部", Icon = IconKind.None },
                new SegmentedTabItem { Value = "USB", Label = "USB", Icon = IconKind.None },
                new SegmentedTabItem { Value = "PROC", Label = "进程", Icon = IconKind.None }
            );
            activityFilterTabs.SelectByValue("ALL", false);

            Text = BrandAsset.AppName;
            appIcon = NativeChrome.CreateAppIcon();
            Icon = appIcon;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            hasExplicitInitialSize = initialSize.HasValue;
            Rectangle launchWa = GetActiveWorkingArea();
            MinimumSize = ComputeSafeMinimumSize(launchWa);
            if (initialSize.HasValue)
            {
                int reqW = Math.Max(MinimumSize.Width, Theme.S(initialSize.Value.Width));
                int reqH = Math.Max(MinimumSize.Height, Theme.S(initialSize.Value.Height));
                int maxClientW = Math.Max(MinimumSize.Width, launchWa.Width - Theme.S(16));
                int maxClientH = Math.Max(MinimumSize.Height, launchWa.Height - Theme.S(48));
                ClientSize = new Size(Math.Min(reqW, maxClientW), Math.Min(reqH, maxClientH));
            }
            else
            {
                ClientSize = ComputeDefaultClientSize(launchWa);
            }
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

            themeTabs.SelectedIndexChanged += delegate
            {
                bool wantDark = string.Equals(themeTabs.SelectedValue, "DARK", StringComparison.Ordinal);
                if (wantDark != Theme.IsDark)
                {
                    // Circular reveal: freeze old theme in an overlay, switch underneath, then open a growing hole
                    ThemeRevealOverlay reveal = null;
                    try
                    {
                        if (Visible && WindowState != FormWindowState.Minimized && ClientSize.Width > 0 && ClientSize.Height > 0)
                        {
                            Point scrOrigin = PointToScreen(Point.Empty);
                            Rectangle scr = new Rectangle(scrOrigin, ClientSize);
                            Bitmap snap = ThemeRevealOverlay.CaptureClient(this);
                            Point o = PointToClient(themeTabs.PointToScreen(new Point(themeTabs.Width / 2, themeTabs.Height / 2)));
                            reveal = new ThemeRevealOverlay(snap, scr, o);
                            reveal.Show(this);
                            reveal.Update();
                        }
                    }
                    catch (Exception)
                    {
                        if (reveal != null) reveal.Dispose();
                        reveal = null;
                    }

                    Theme.ApplyMode(wantDark);
                    BackColor = Theme.Canvas;
                    ForeColor = Theme.TextPrimary;
                    UpdateControlMetrics();
                    LayoutShell();
                    NativeChrome.Apply(this, Theme.IsDark);
                    Invalidate(true);
                    Update();
                    if (reveal != null) reveal.Begin();
                }
            };
            hudButton.Click += delegate
            {
                ToggleDesktopMonitor();
            };
            hudButton.MouseUp += delegate(object s, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Right)
                {
                    ShowDesktopMonitorMenu(hudButton.PointToScreen(new Point(0, hudButton.Height + Theme.S(4))));
                }
            };
            exportButton.Click += delegate
            {
                ExportDiagnosticReportInteractive();
            };
            refreshButton.Click += async delegate
            {
                usbDirty = true;
                overviewView.TriggerTelemetryPulse();
                hardwareView.TriggerPulse();
                leftCardHost.TriggerPulse();
                await Tick(true);
            };
            pauseButton.Click += async delegate
            {
                SetPaused(!paused);
                if (!paused) await Tick();
            };

            sidebar.PageSelected += delegate(object sender, int tabIndex)
            {
                if (tabIndex != PageHome) overviewSelectedDeviceKey = null;
                sidebar.SelectedDeviceKey = overviewSelectedDeviceKey;
                overviewView.SelectedDeviceKey = overviewSelectedDeviceKey;
                SwitchPage(tabIndex);
            };
            sidebar.PcSelected += delegate
            {
                if (page != PageHome)
                {
                    overviewSelectedDeviceKey = null;
                    sidebar.SelectedDeviceKey = null;
                    overviewView.SelectedDeviceKey = null;
                    drawerAnimator.SnapClosed();
                    SwitchPage(PageHome);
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
            sidebar.ToggleCompactRequested += delegate
            {
                ToggleSidebarCompact();
            };
            sidebar.UpdateBadgeClicked += delegate
            {
                if (cachedHasUpdate && cachedLatestRelease != null)
                    ShowUpdateDialog(cachedLatestRelease, true);
                else
                    ShowAnnouncementDialog();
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
            overviewView.OpenHardwareRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(PageHardware);
            };
            overviewView.OpenUsbRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(PageUsb);
            };
            overviewView.OpenProcessesRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(PageProcesses);
            };
            overviewView.OpenActivityRequested += delegate
            {
                overviewSelectedDeviceKey = null;
                SwitchPage(PageActivity);
            };
            overviewView.ProcessClicked += delegate(object sender, string processKey)
            {
                overviewSelectedDeviceKey = null;
                userSelectedProcess = true;
                selectionKeys[PageProcesses] = processKey;
                SwitchPage(PageProcesses);
            };

            hardwareView.OpenVolumeRequested += delegate(object sender, string rootPath)
            {
                if (string.IsNullOrEmpty(rootPath)) return;
                try
                {
                    Process.Start("explorer.exe", rootPath);
                    ShowToastNotification("已打开 " + rootPath, IconKind.FolderOpen, false);
                }
                catch (Exception error)
                {
                    ShowToastNotification("无法打开 " + rootPath + "：" + error.Message, IconKind.Alert, true);
                }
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
            searchBox.QueryChanged += delegate
            {
                if (syncingSearchBox) return;
                if (page == PageProcesses) processSearchQuery = searchBox.QueryText;
                else if (page == PageClipboard) clipboardSearchQuery = searchBox.QueryText;
                RefreshRows(false);
            };

            clipFilterTabs.SelectedIndexChanged += delegate
            {
                string next = clipFilterTabs.SelectedValue;
                if (string.IsNullOrEmpty(next)) next = "ALL";
                if (clipboardFilter == next) return;
                clipboardFilter = next;
                RefreshRows(false);
            };
            clipPauseSwitch.CheckedChanged += delegate
            {
                clipboardStore.Paused = clipPauseSwitch.Checked;
                ShowToastNotification(
                    clipboardStore.Paused ? "已暂停剪贴板记录" : "已恢复剪贴板记录",
                    IconKind.Clipboard,
                    false);
                RefreshRows(true);
            };
            clearClipButton.Click += delegate
            {
                clipboardStore.ClearUnpinned();
                selectionKeys[PageClipboard] = null;
                SyncSidebar();
                RefreshRows(false);
                ShowToastNotification("已清空未置顶剪贴板记录", IconKind.Check, false);
            };

            activityFilterTabs.SelectedIndexChanged += delegate
            {
                string next = activityFilterTabs.SelectedValue;
                if (string.IsNullOrEmpty(next)) next = "ALL";
                SetActivityFilter(next);
            };
            clearHistoryButton.Click += delegate
            {
                history.Clear();
                selectionKeys[PageActivity] = null;
                eventLogLoadFailed = false;
                eventsDirty = true;
                SaveEventLogIfNeeded();
                RefreshRows(false);
            };

            tableView.SelectedIndexChanged += delegate
            {
                if (updatingRows || tableView.SelectedIndex < 0) return;
                if (page == PageProcesses) userSelectedProcess = true;
                selectionKeys[page] = RowKey(tableView.SelectedIndex); if (page == PageClipboard) clipFilm.SetSelectedSilently(tableView.SelectedIndex);
                ShowDetails(true);
            };
            tableView.HeaderClicked += delegate(object sender, int col)
            {
                if (page != PageProcesses) return;
                sortDescending = sortColumn == col ? !sortDescending : col != 0;
                sortColumn = col;
                RefreshRows(true);
            };
            timelineView.SelectedEntryChanged += delegate
            {
                actScope.SetSelected(timelineView.SelectedId);
                if (updatingRows || string.IsNullOrEmpty(timelineView.SelectedId)) return;
                selectionKeys[PageActivity] = timelineView.SelectedId;
                ShowDetails(true);
            };

            leftCardHost.AccessibleName = "主数据容器";
            leftCardHost.AddContentControls(tableView, timelineView);
            leftCardHost.SetStrip(clipFilm);
            leftCardHost.SetAltStrip(actScope);
            actScope.EventActivated += delegate(object sender, string id)
            {
                if (page == PageActivity && !string.IsNullOrEmpty(id)) timelineView.SelectExternal(id);
            };
            clipFilm.FrameActivated += delegate(object sender, int idx)
            {
                if (page != PageClipboard || idx < 0 || idx >= tableView.RowCount) return;
                tableView.SelectedIndex = idx;
            };

            _toast.Visible = false;
            _toast.SizeChanged += delegate
            {
                PositionToast();
            };

            Controls.Add(sidebar);
            Controls.Add(themeTabs);
            Controls.Add(hudButton);
            Controls.Add(exportButton);
            Controls.Add(refreshButton);
            Controls.Add(pauseButton);
            Controls.Add(connectedOnlySwitch);
            Controls.Add(searchBox);
            Controls.Add(clipFilterTabs);
            Controls.Add(clipPauseSwitch);
            Controls.Add(clearClipButton);
            Controls.Add(activityFilterTabs);
            Controls.Add(clearHistoryButton);
            Controls.Add(overviewView);
            Controls.Add(hardwareView);
            Controls.Add(dailyView);
            Controls.Add(leftCardHost);
            Controls.Add(inspector);
            Controls.Add(_toast);

            inspector.BringToFront();
            _toast.BringToFront();
            controlsInitialized = true;

            if (trayEnabled)
            {
                try
                {
                    InitializeTray();
                }
                catch (Exception trayError)
                {
                    Program.LogException("InitializeTray", trayError);
                    trayEnabled = false;
                    suppressInitialShow = false;
                    ShowInTaskbar = true;
                }
            }

            try
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                displaySettingsSubscribed = true;
            }
            catch (Exception) { }

            SwitchPage(initialTab);
            LayoutShell();

            timer.Tick += async delegate
            {
                if (!paused)
                {
                    dailyTracker.Sample();
                    if (page == PageDaily) dailyView.UpdateSnapshot(dailyTracker.GetToday());
                }
                await Tick();
            };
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
            updateCheckTimer.Tick += async delegate
            {
                updateCheckTimer.Stop();
                await RunUpdateCheckAsync(false);
            };

            Shown += async delegate
            {
                try
                {
                    NativeChrome.Apply(this, Theme.IsDark);
                    if (initialClipboardNotice != null)
                    {
                        ShowToastNotification(initialClipboardNotice, IconKind.Clipboard, true);
                        initialClipboardNotice = null;
                    }
                    if (!_initialClipboardSeeded)
                    {
                        _initialClipboardSeeded = true;
                        TryCaptureClipboardText(false);
                    }
                    if (!timer.Enabled) timer.Start();
                    dailyTracker.Sample();
                    if (trayEnabled && hudDisplayConfig != null && hudDisplayConfig.Mode != DesktopWidgetMode.Off)
                    {
                        ApplyDesktopWidgetMode(hudDisplayConfig.Mode, false, false);
                    }
                    await Tick();
                    if (trayEnabled && !IsDisposed)
                    {
                        if (launchedJustUpdated || !string.Equals(updatePrefs.LastSeenAnnouncementVersion, Program.AppVersion, StringComparison.OrdinalIgnoreCase))
                        {
                            BeginInvoke((Action)delegate
                            {
                                if (!IsDisposed) ShowAnnouncementDialog();
                            });
                        }
                        if (updatePrefs.AutoCheckEnabled && !updateCheckTimer.Enabled)
                        {
                            updateCheckTimer.Start();
                        }
                    }
                }
                catch (Exception shownError)
                {
                    Program.LogException("MonitorWindow.Shown", shownError);
                }
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!allowRealExit && trayEnabled && closeToBackground && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    SaveEventLogIfNeeded();
                    deviceProfiles.SaveIfDirty();
                    HideMainWindowToBackground(true);
                    return;
                }
                eventSaveTimer.Stop();
                SaveEventLogIfNeeded();
                deviceProfiles.SaveIfDirty();
            };
            FormClosed += delegate
            {
                timer.Stop();
                deviceChangeTimer.Stop();
                eventSaveTimer.Stop();
                updateCheckTimer.Stop();
                if (drawerAnimator != null)
                {
                    drawerAnimator.SnapClosed();
                }
                DisposeTaskbarBar();
                DisposeMiniHud();
                if (trayFlyout != null)
                {
                    try { trayFlyout.Dispose(); } catch (Exception) { }
                    trayFlyout = null;
                }
                if (alertPopup != null)
                {
                    try { alertPopup.Dispose(); } catch (Exception) { }
                    alertPopup = null;
                }
                if (hudButtonMenu != null)
                {
                    try { hudButtonMenu.Dispose(); } catch (Exception) { }
                    hudButtonMenu = null;
                }
                try { sensorSampler.Dispose(); } catch (Exception) { }
                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                }
            };
        }

        private int StageTopY
        {
            get { return TopBarHeight + subBarRows * SubBarHeight; }
        }

        private Rectangle GetActiveWorkingArea()
        {
            try
            {
                Screen scr = IsHandleCreated ? Screen.FromHandle(Handle) : Screen.FromPoint(Cursor.Position);
                if (scr != null && scr.WorkingArea.Width > 0 && scr.WorkingArea.Height > 0)
                {
                    return scr.WorkingArea;
                }
            }
            catch (Exception) { }
            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1280, 720);
        }

        private Size ComputeSafeMinimumSize(Rectangle wa)
        {
            int targetW = Theme.S(680);
            int targetH = Theme.S(500);
            int maxW = Math.Max(Theme.S(360), wa.Width - Theme.S(16));
            int maxH = Math.Max(Theme.S(280), wa.Height - Theme.S(16));
            return new Size(Math.Min(targetW, maxW), Math.Min(targetH, maxH));
        }

        private Size ComputeDefaultClientSize(Rectangle wa)
        {
            Size minS = ComputeSafeMinimumSize(wa);
            int maxClientW = Math.Max(minS.Width, wa.Width - Theme.S(28));
            int maxClientH = Math.Max(minS.Height, wa.Height - Theme.S(64));

            int idealW = (int)Math.Round(wa.Width * 0.76);
            if (idealW < Theme.S(880)) idealW = Theme.S(880);
            if (idealW > Theme.S(1360)) idealW = Theme.S(1360);

            int idealH = (int)Math.Round(wa.Height * 0.80);
            if (idealH < Theme.S(560)) idealH = Theme.S(560);
            if (idealH > Theme.S(860)) idealH = Theme.S(860);

            int finalW = Math.Max(minS.Width, Math.Min(idealW, maxClientW));
            int finalH = Math.Max(minS.Height, Math.Min(idealH, maxClientH));
            return new Size(finalW, finalH);
        }

        private void EnsureWindowFitsWorkingArea(bool recenter)
        {
            if (IsDisposed || !IsHandleCreated) return;
            Rectangle wa = GetActiveWorkingArea();
            MinimumSize = ComputeSafeMinimumSize(wa);

            if (WindowState != FormWindowState.Normal) return;

            int nextW = Math.Min(Math.Max(Width, MinimumSize.Width), wa.Width);
            int nextH = Math.Min(Math.Max(Height, MinimumSize.Height), wa.Height);
            int nextX = Left;
            int nextY = Top;

            if (recenter)
            {
                nextX = wa.Left + (wa.Width - nextW) / 2;
                nextY = wa.Top + (wa.Height - nextH) / 2;
            }
            else
            {
                if (nextX + nextW > wa.Right) nextX = wa.Right - nextW;
                if (nextY + nextH > wa.Bottom) nextY = wa.Bottom - nextH;
                if (nextX < wa.Left) nextX = wa.Left;
                if (nextY < wa.Top) nextY = wa.Top;
            }

            if (nextX != Left || nextY != Top || nextW != Width || nextH != Height)
            {
                Bounds = new Rectangle(nextX, nextY, nextW, nextH);
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            MethodInvoker apply = delegate
            {
                if (IsDisposed) return;
                EnsureWindowFitsWorkingArea(false);
                if (miniHud != null && !miniHud.IsDisposed)
                {
                    miniHud.EnsureOnScreen(this);
                }
                if (controlsInitialized)
                {
                    LayoutShell();
                    Invalidate(true);
                }
            };
            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke(apply); } catch (Exception) { }
            }
            else if (IsHandleCreated)
            {
                apply();
            }
        }

        private void ToggleSidebarCompact()
        {
            if (ClientSize.Width < Theme.S(720))
            {
                ShowToastNotification("当前窗口较窄，拉宽窗口后可展开侧边栏", IconKind.Alert, false);
                return;
            }
            userSidebarCompactOverride = !IsSidebarCompact();
            LayoutShell();
            Invalidate(true);
        }

        private void InitializeTray()
        {
            trayMenu = new KoraContextMenuStrip();

            var showItem = new ToolStripMenuItem("显示主窗口");
            showItem.Click += delegate { RestoreFromTray(); };

            trayHudMenuItem = new ToolStripMenuItem("液态玻璃悬浮岛");
            trayHudMenuItem.Checked = false;
            trayHudMenuItem.Click += delegate { ToggleFloatingIslandDirectly(); };

            trayEdgeAutoHideItem = new ToolStripMenuItem("悬浮岛贴边自动收纳（悬停滑出）");
            trayEdgeAutoHideItem.Checked = hudDisplayConfig.HudEdgeAutoHide;
            trayEdgeAutoHideItem.Click += delegate { ToggleHudEdgeAutoHide(); };

            trayTaskbarMenuItem = new ToolStripMenuItem("任务栏快捷监测图标");
            trayTaskbarMenuItem.Checked = false;
            trayTaskbarMenuItem.Click += delegate { ToggleTaskbarBarDirectly(); };

            trayClickThroughMenuItem = new ToolStripMenuItem("桌面监控鼠标穿透 (Ctrl+Alt+L)");
            trayClickThroughMenuItem.Checked = hudDisplayConfig.WidgetClickThrough;
            trayClickThroughMenuItem.Click += delegate { ToggleClickThroughMode(); };

            var trayDesktopConfigItem = new ToolStripMenuItem("显示指标与预警设置...");
            trayDesktopConfigItem.Click += delegate { OpenDesktopMonitorConfig(); };

            var trayHudTweaksItem = new ToolStripMenuItem("悬浮岛液态玻璃预设与微调...");
            trayHudTweaksItem.Click += delegate { OpenMiniHudGlassTweaks(); };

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

            trayCloseToBgMenuItem = new ToolStripMenuItem("关闭主窗口时后台常驻");
            trayCloseToBgMenuItem.CheckOnClick = true;
            trayCloseToBgMenuItem.Checked = closeToBackground;
            trayCloseToBgMenuItem.CheckedChanged += delegate
            {
                closeToBackground = trayCloseToBgMenuItem.Checked;
                SaveBackgroundPrefs();
            };

            trayMinimizeMenuItem = new ToolStripMenuItem("最小化时隐藏到托盘");
            trayMinimizeMenuItem.CheckOnClick = true;
            trayMinimizeMenuItem.Checked = minimizeToTray;
            trayMinimizeMenuItem.CheckedChanged += delegate
            {
                minimizeToTray = trayMinimizeMenuItem.Checked;
                SaveBackgroundPrefs();
            };

            trayAutoStartBgMenuItem = new ToolStripMenuItem("开机静默启动悬浮岛（后台）");
            trayAutoStartBgMenuItem.CheckOnClick = true;
            trayAutoStartBgMenuItem.Checked = IsBackgroundAutoStartEnabled();
            trayAutoStartBgMenuItem.Click += delegate
            {
                if (!SetBackgroundAutoStart(trayAutoStartBgMenuItem.Checked))
                {
                    trayAutoStartBgMenuItem.Checked = IsBackgroundAutoStartEnabled();
                }
            };

            var trayAnnouncementItem = new ToolStripMenuItem("查看更新公告...");
            trayAnnouncementItem.Click += delegate { RestoreFromTray(); ShowAnnouncementDialog(); };

            trayCheckUpdateItem = new ToolStripMenuItem("检查更新 (v" + Program.AppVersion + ")...");
            trayCheckUpdateItem.Click += async delegate { RestoreFromTray(); await RunUpdateCheckAsync(true); };

            trayAutoUpdateItem = new ToolStripMenuItem("启动时自动检查更新");
            trayAutoUpdateItem.CheckOnClick = true;
            trayAutoUpdateItem.Checked = updatePrefs.AutoCheckEnabled;
            trayAutoUpdateItem.CheckedChanged += delegate
            {
                updatePrefs.AutoCheckEnabled = trayAutoUpdateItem.Checked;
                updatePrefs.SaveToDisk();
            };

            var exitItem = new ToolStripMenuItem("退出 Kora");
            exitItem.Click += delegate { ExitApplication(); };

            trayMenu.Items.Add(showItem);
            trayMenu.Items.Add(trayHudMenuItem);
            trayMenu.Items.Add(trayEdgeAutoHideItem);
            trayMenu.Items.Add(trayTaskbarMenuItem);
            trayMenu.Items.Add(trayClickThroughMenuItem);
            trayMenu.Items.Add(trayDesktopConfigItem);
            trayMenu.Items.Add(trayHudTweaksItem);
            trayAwakeItem = new ToolStripMenuItem("保持唤醒");
            trayAwakeItem.DropDownItems.Add("30 分钟", null, delegate { StartKeepAwake(TimeSpan.FromMinutes(30)); });
            trayAwakeItem.DropDownItems.Add("1 小时", null, delegate { StartKeepAwake(TimeSpan.FromHours(1)); });
            trayAwakeItem.DropDownItems.Add("直到手动结束", null, delegate { StartKeepAwake(null); });
            ToolStripItem stopAwake = trayAwakeItem.DropDownItems.Add("结束保持唤醒", null, delegate
            {
                if (!keepAwake.Stop()) ShowAwakeError();
            });
            trayAwakeItem.DropDownOpening += delegate { stopAwake.Enabled = keepAwake.Active; };
            trayMenu.Items.Add(trayAwakeItem);
            trayMenu.Items.Add("剪贴板快捷键设置…", null, delegate
            {
                RestoreFromTray();
                globalClipboard.ConfigureShortcuts(this);
            });
            trayMenu.Items.Add(exportItem);
            trayMenu.Items.Add(trayPauseMenuItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(trayCloseToBgMenuItem);
            trayMenu.Items.Add(trayMinimizeMenuItem);
            trayMenu.Items.Add(trayAutoStartBgMenuItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(trayAnnouncementItem);
            trayMenu.Items.Add(trayCheckUpdateItem);
            trayMenu.Items.Add(trayAutoUpdateItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(exitItem);

            trayIconGraphic = NativeChrome.CreateAppIcon();
            trayIcon = new NotifyIcon
            {
                Icon = trayIconGraphic,
                Text = lastTrayText,
                ContextMenuStrip = null,
                Visible = true
            };
            trayIcon.MouseUp += delegate(object s, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Right || me.Button == MouseButtons.Left)
                {
                    ToggleTrayMonitorFlyout(Cursor.Position);
                }
            };
            trayIcon.DoubleClick += delegate
            {
                if (trayFlyout != null && !trayFlyout.IsDisposed && trayFlyout.Visible) trayFlyout.Hide();
                RestoreFromTray();
            };
            trayIcon.BalloonTipClicked += delegate { RestoreFromTray(); };
        }

        private void ToggleHudEdgeAutoHide()
        {
            if (IsDisposed || hudDisplayConfig == null) return;
            hudDisplayConfig.HudEdgeAutoHide = !hudDisplayConfig.HudEdgeAutoHide;
            hudDisplayConfig.SaveToDisk();
            if (miniHud != null && !miniHud.IsDisposed)
                miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
            SyncDesktopWidgetToggleStates();
            UpdateTrayFlyoutData();
            ShowToastNotification(
                hudDisplayConfig.HudEdgeAutoHide ? "已开启悬浮岛贴边自动收纳（悬停边缘滑出）" : "已切换为悬浮岛贴边常显",
                IconKind.Hud, false);
        }

        private void ToggleTrayMonitorFlyout(Point anchorScreenPt)
        {
            if (IsDisposed) return;
            if (trayFlyout != null && !trayFlyout.IsDisposed)
            {
                if (trayFlyout.Visible)
                {
                    trayFlyout.Hide();
                    return;
                }
                if (trayFlyout.WasJustDismissedByDeactivate)
                    return;
            }
            else
            {
                trayFlyout = new TrayMonitorFlyoutForm();
                trayFlyout.OpenMainRequested += delegate { RestoreFromTray(); };
                trayFlyout.TogglePauseRequested += async delegate
                {
                    SetPaused(!paused);
                    if (!paused) await Tick();
                    UpdateTrayFlyoutData();
                };
                trayFlyout.ToggleAwakeRequested += delegate
                {
                    if (keepAwake.Active) keepAwake.Stop();
                    else StartKeepAwake(null);
                    UpdateTrayFlyoutData();
                };
                trayFlyout.ToggleClickThroughRequested += delegate
                {
                    ToggleClickThroughMode();
                    UpdateTrayFlyoutData();
                };
                trayFlyout.OpenMoreMenuRequested += delegate(object sender, Point screenPt)
                {
                    if (trayMenu == null || trayFlyout == null || trayFlyout.IsDisposed) return;
                    trayFlyout.SetSuppressDeactivate(true);
                    ToolStripDropDownClosedEventHandler onClosed = null;
                    onClosed = delegate
                    {
                        trayMenu.Closed -= onClosed;
                        if (trayFlyout != null && !trayFlyout.IsDisposed)
                            trayFlyout.SetSuppressDeactivate(false);
                    };
                    trayMenu.Closed += onClosed;
                    trayMenu.Show(screenPt);
                };
                trayFlyout.InspectProcessRequested += delegate(object sender, string procKey)
                {
                    RestoreFromTray();
                    overviewSelectedDeviceKey = null;
                    userSelectedProcess = true;
                    selectionKeys[PageProcesses] = procKey;
                    SwitchPage(PageProcesses);
                };
            }

            UpdateTrayFlyoutData();
            trayFlyout.ShowNearAnchor(anchorScreenPt);
        }

        private void UpdateTrayFlyoutData()
        {
            if (trayFlyout == null || trayFlyout.IsDisposed) return;
            IList<ProcessSample> procs = (activity != null && activity.Processes != null) ? activity.Processes : null;
            trayFlyout.UpdateData(BuildTelemetryFrame(), procs, hudDisplayConfig, alertPolicy);
        }

        private void StartKeepAwake(TimeSpan? duration)
        {
            if (!keepAwake.Start(duration)) ShowAwakeError();
        }

        private void ShowAwakeError()
        {
            MessageBox.Show(this, "Windows 未能更新保持唤醒状态。", "保持唤醒",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void NotifyClipboard(string message)
        {
            if (!Visible && !_initialClipboardSeeded)
                initialClipboardNotice = message;
            else if (ContainsFocus || !trayEnabled)
                ShowToastNotification(message, IconKind.Clipboard, false);
            else
                TryShowBalloonTip("Kora 剪贴板", message, ToolTipIcon.Info);
        }

        private void UpdateAwakeStatus(object sender, EventArgs e)
        {
            if (trayAwakeItem != null)
            {
                trayAwakeItem.Checked = keepAwake.Active;
                trayAwakeItem.Text = keepAwake.Active ? "保持唤醒 · " + keepAwake.Label : "保持唤醒";
            }
            if (miniHud != null && !miniHud.IsDisposed) miniHud.SetAwakeLabel(keepAwake.Label);
            if (trayFlyout != null && !trayFlyout.IsDisposed && trayFlyout.Visible) UpdateTrayFlyoutData();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (suppressInitialShow && value)
            {
                if (!IsHandleCreated) CreateHandle();
                base.SetVisibleCore(false);
                if (!backgroundInitialized)
                {
                    backgroundInitialized = true;
                    BeginInvoke((Action)InitializeBackgroundStartup);
                }
                return;
            }
            base.SetVisibleCore(value);
        }

        private void EnsureConfiguredDesktopWidgetsVisible()
        {
            if (IsDisposed || hudDisplayConfig == null) return;
            DesktopWidgetMode target = hudDisplayConfig.Mode != DesktopWidgetMode.Off
                ? hudDisplayConfig.Mode
                : (hudDisplayConfig.PreferredMode != DesktopWidgetMode.Off ? hudDisplayConfig.PreferredMode : DesktopWidgetMode.FloatingIsland);
            ApplyDesktopWidgetMode(target, false, false);
        }

        private async void InitializeBackgroundStartup()
        {
            if (IsDisposed) return;
            try
            {
                if (!_initialClipboardSeeded)
                {
                    _initialClipboardSeeded = true;
                    TryCaptureClipboardText(false);
                }
                EnsureConfiguredDesktopWidgetsVisible();
                if (!timer.Enabled) timer.Start();
                dailyTracker.Sample();
                await Tick();
            }
            catch (Exception ex)
            {
                Program.LogException("MonitorWindow.InitializeBackgroundStartup", ex);
            }
        }

        private void HideMainWindowToBackground(bool ensureHudVisible)
        {
            if (IsDisposed) return;
            suppressInitialShow = false;
            Hide();
            ShowInTaskbar = false;
            mainUiNeedsRefresh = true;
            if (ensureHudVisible)
            {
                EnsureConfiguredDesktopWidgetsVisible();
            }
            if (!shownBackgroundHint && trayEnabled)
            {
                shownBackgroundHint = true;
                TryShowBalloonTip(BrandAsset.AppName + " 后台常驻运行中",
                    "主窗口已关闭，液态玻璃悬浮岛继续在后台实时监控；点击悬浮岛或托盘图标可随时恢复主界面，右键可完全退出。",
                    ToolTipIcon.Info);
            }
        }

        private void ExitApplication()
        {
            if (IsDisposed) return;
            allowRealExit = true;
            Close();
        }

        private static string GetBehaviorSettingsPath()
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(dir)) return null;
                return Path.Combine(Path.Combine(dir, "PcActivityMonitor"), "hud_behavior.ini");
            }
            catch (Exception) { return null; }
        }

        private void LoadBackgroundPrefs()
        {
            closeToBackground = true;
            minimizeToTray = false;
            try
            {
                string path = GetBehaviorSettingsPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    bool parsed;
                    if (string.Equals(key, "CloseToBackground", StringComparison.OrdinalIgnoreCase) && bool.TryParse(val, out parsed))
                        closeToBackground = parsed;
                    else if (string.Equals(key, "MinimizeToTray", StringComparison.OrdinalIgnoreCase) && bool.TryParse(val, out parsed))
                        minimizeToTray = parsed;
                }
            }
            catch (Exception) { }
        }

        private void SaveBackgroundPrefs()
        {
            try
            {
                string path = GetBehaviorSettingsPath();
                if (string.IsNullOrEmpty(path)) return;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(path, new string[]
                {
                    "CloseToBackground=" + closeToBackground.ToString(CultureInfo.InvariantCulture),
                    "MinimizeToTray=" + minimizeToTray.ToString(CultureInfo.InvariantCulture)
                });
            }
            catch (Exception) { }
        }

        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "KoraActivityMonitor";

        private static bool IsBackgroundAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch (Exception) { return false; }
        }

        private static bool SetBackgroundAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return false;
                    if (enable)
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\" --background", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        private void RestoreFromTray()
        {
            if (IsDisposed) return;
            suppressInitialShow = false;
            ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (mainUiNeedsRefresh)
            {
                mainUiNeedsRefresh = false;
                if (sidebar != null && sidebar.SelectedPage != page)
                    ApplyPage(page);
                RefreshRows(false);
                ShowStatus();
            }
            AnimationScheduler.Wake();
            Activate();
        }

        private void EnsureMiniHudVisible(bool showToast)
        {
            if (IsDisposed) return;
            if (miniHud != null && !miniHud.IsDisposed && miniHud.Visible)
            {
                miniHud.ReassertTopmost();
                SyncDesktopWidgetToggleStates();
                return;
            }
            if (miniHud == null || miniHud.IsDisposed)
            {
                miniHud = new MiniHudForm();
                miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
                miniHud.SetAwakeLabel(keepAwake.Label);
                miniHud.RestoreMainRequested += delegate { RestoreFromTray(); };
                miniHud.HudClosedByUser += delegate
                {
                    if (hudDisplayConfig.Mode == DesktopWidgetMode.Both)
                        ApplyDesktopWidgetMode(DesktopWidgetMode.TaskbarBar, true, false);
                    else
                        ApplyDesktopWidgetMode(DesktopWidgetMode.Off, true, false);
                };
                miniHud.ConfigureMetricsRequested += delegate { OpenDesktopMonitorConfig(); };
                miniHud.SwitchToTaskbarBarRequested += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.TaskbarBar, true, true); };
                miniHud.DisplayConfigChangedByHud += delegate
                {
                    hudDisplayConfig.SaveToDisk();
                    SyncDesktopWidgetToggleStates();
                    UpdateTrayFlyoutData();
                };
                miniHud.TogglePauseRequested += async delegate
                {
                    SetPaused(!paused);
                    if (!paused) await Tick();
                    UpdateDesktopWidgetsTelemetry();
                };
                miniHud.CycleKeepAwakeRequested += delegate
                {
                    keepAwake.Cycle();
                    UpdateDesktopWidgetsTelemetry();
                };
                miniHud.CopyClipboardRequested += delegate(object sender, string text)
                {
                    if (!string.IsNullOrEmpty(text)) CopyClipboardEntry(text);
                };
                miniHud.InspectPeripheralRequested += delegate(object sender, string devKey)
                {
                    RestoreFromTray();
                    if (page != PageHome) SwitchPage(PageHome);
                    if (!string.IsNullOrEmpty(devKey) && FindUsbPort(devKey) != null)
                    {
                        overviewSelectedDeviceKey = devKey;
                        sidebar.SelectedDeviceKey = devKey;
                        overviewView.SelectedDeviceKey = devKey;
                        ShowDetails(true);
                        drawerAnimator.OpenAnimated();
                    }
                };
                miniHud.ExitAppRequested += delegate { ExitApplication(); };
            }
            else
            {
                miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
            }
            UpdateDesktopWidgetsTelemetry();
            miniHud.EnsureOnScreen(this);
            miniHud.Show();
            SyncDesktopWidgetToggleStates();
            if (showToast) ShowToastNotification("已开启液态玻璃悬浮岛 (Ctrl+H)", IconKind.Hud, false);
        }

        private void EnsureTaskbarBarVisible(bool showToast)
        {
            if (IsDisposed) return;
            if (taskbarBar == null || taskbarBar.IsDisposed)
            {
                taskbarBar = new TaskbarMonitorBar(hudDisplayConfig, alertPolicy);
                taskbarBar.ToggleFlyoutRequested += delegate(object s, Point anchor) { ToggleTrayMonitorFlyout(anchor); };
                taskbarBar.RestoreMainRequested += delegate { RestoreFromTray(); };
                taskbarBar.OpenConfigRequested += delegate { OpenDesktopMonitorConfig(); };
                taskbarBar.SwitchToFloatingIslandRequested += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.FloatingIsland, true, true); };
                taskbarBar.CloseBarRequested += delegate
                {
                    if (hudDisplayConfig.Mode == DesktopWidgetMode.Both)
                        ApplyDesktopWidgetMode(DesktopWidgetMode.FloatingIsland, true, false);
                    else
                        ApplyDesktopWidgetMode(DesktopWidgetMode.Off, true, false);
                };
                taskbarBar.ExitAppRequested += delegate { ExitApplication(); };
                taskbarBar.OffsetChanged += delegate(int offsetX)
                {
                    hudDisplayConfig.TaskbarOffsetX = offsetX;
                    hudDisplayConfig.SaveToDisk();
                };
            }
            else
            {
                taskbarBar.UpdateConfig(hudDisplayConfig, alertPolicy);
            }
            UpdateDesktopWidgetsTelemetry();
            taskbarBar.ShowBar();
            SyncDesktopWidgetToggleStates();
            if (showToast) ShowToastNotification("已在任务栏显示 Kora 快捷监测图标（左键弹出面板，Shift+拖动微调位置）", IconKind.Hud, false);
        }

        private void ApplyDesktopWidgetMode(DesktopWidgetMode nextMode, bool persist, bool showToast)
        {
            if (IsDisposed) return;
            if (nextMode == DesktopWidgetMode.TopNotch) nextMode = DesktopWidgetMode.FloatingIsland;
            else if (nextMode == DesktopWidgetMode.TopNotchAndTaskbar) nextMode = DesktopWidgetMode.Both;

            hudDisplayConfig.Mode = nextMode;
            if (nextMode != DesktopWidgetMode.Off)
                hudDisplayConfig.PreferredMode = nextMode;
            if (persist) hudDisplayConfig.SaveToDisk();

            if (hudDisplayConfig.WantsFloatingIsland)
            {
                EnsureMiniHudVisible(false);
            }
            else if (miniHud != null && !miniHud.IsDisposed && miniHud.Visible)
            {
                miniHud.Hide();
            }

            if (hudDisplayConfig.WantsTaskbarBar)
            {
                EnsureTaskbarBarVisible(false);
            }
            else if (taskbarBar != null && !taskbarBar.IsDisposed)
            {
                taskbarBar.HideBar();
            }

            SyncDesktopWidgetToggleStates();
            if (showToast)
            {
                string msg;
                switch (nextMode)
                {
                    case DesktopWidgetMode.FloatingIsland: msg = "已切换为液态玻璃悬浮岛"; break;
                    case DesktopWidgetMode.TaskbarBar: msg = "已切换为任务栏快捷监测图标（左键点击弹出实时面板）"; break;
                    case DesktopWidgetMode.Both: msg = "已开启液态玻璃悬浮岛 + 任务栏快捷监测图标"; break;
                    default: msg = "已关闭桌面监控组件"; break;
                }
                ShowToastNotification(msg, IconKind.Hud, false);
            }
        }

        private void ToggleDesktopMonitor()
        {
            if (IsDisposed) return;
            bool anyActive = IsFloatingIslandActive() || IsTaskbarBarActive();
            if (anyActive)
            {
                ApplyDesktopWidgetMode(DesktopWidgetMode.Off, true, true);
            }
            else
            {
                DesktopWidgetMode target = hudDisplayConfig.PreferredMode == DesktopWidgetMode.Off
                    ? DesktopWidgetMode.FloatingIsland
                    : hudDisplayConfig.PreferredMode;
                ApplyDesktopWidgetMode(target, true, true);
            }
        }

        private void ToggleFloatingIslandDirectly()
        {
            bool islandOn = IsFloatingIslandActive();
            bool barOn = IsTaskbarBarActive();
            DesktopWidgetMode next = islandOn
                ? (barOn ? DesktopWidgetMode.TaskbarBar : DesktopWidgetMode.Off)
                : (barOn ? DesktopWidgetMode.Both : DesktopWidgetMode.FloatingIsland);
            ApplyDesktopWidgetMode(next, true, true);
        }

        private void ToggleTaskbarBarDirectly()
        {
            bool islandOn = IsFloatingIslandActive();
            bool barOn = IsTaskbarBarActive();
            DesktopWidgetMode next = barOn
                ? (islandOn ? DesktopWidgetMode.FloatingIsland : DesktopWidgetMode.Off)
                : (islandOn ? DesktopWidgetMode.Both : DesktopWidgetMode.TaskbarBar);
            ApplyDesktopWidgetMode(next, true, true);
        }

        private void ToggleMiniHud()
        {
            ToggleDesktopMonitor();
        }

        private void ShowDesktopMonitorMenu(Point screenPoint)
        {
            if (hudButtonMenu != null) { hudButtonMenu.Dispose(); hudButtonMenu = null; }
            hudButtonMenu = new KoraContextMenuStrip();

            var islandItem = new ToolStripMenuItem("液态玻璃悬浮岛（四边融框 · 3页控制中心）");
            islandItem.Checked = hudDisplayConfig.Mode == DesktopWidgetMode.FloatingIsland;
            islandItem.Click += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.FloatingIsland, true, true); };
            hudButtonMenu.Items.Add(islandItem);

            var bothItem = new ToolStripMenuItem("液态玻璃悬浮岛 + 任务栏快捷图标（推荐）");
            bothItem.Checked = hudDisplayConfig.Mode == DesktopWidgetMode.Both;
            bothItem.Click += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.Both, true, true); };
            hudButtonMenu.Items.Add(bothItem);

            var barItem = new ToolStripMenuItem("仅任务栏快捷图标（低侵入 · 点击弹出面板）");
            barItem.Checked = hudDisplayConfig.Mode == DesktopWidgetMode.TaskbarBar;
            barItem.Click += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.TaskbarBar, true, true); };
            hudButtonMenu.Items.Add(barItem);

            var offItem = new ToolStripMenuItem("关闭桌面监控");
            offItem.Checked = hudDisplayConfig.Mode == DesktopWidgetMode.Off;
            offItem.Click += delegate { ApplyDesktopWidgetMode(DesktopWidgetMode.Off, true, true); };
            hudButtonMenu.Items.Add(offItem);

            hudButtonMenu.Items.Add(new ToolStripSeparator());

            var edgeHideItem = new ToolStripMenuItem("悬浮岛贴边自动收纳（悬停滑出，低侵入）");
            edgeHideItem.Checked = hudDisplayConfig.HudEdgeAutoHide;
            edgeHideItem.Click += delegate { ToggleHudEdgeAutoHide(); };
            hudButtonMenu.Items.Add(edgeHideItem);

            var ctItem = new ToolStripMenuItem("鼠标穿透（不拦截点击 · Ctrl+Alt+L）");
            ctItem.Checked = hudDisplayConfig.WidgetClickThrough;
            ctItem.Click += delegate { ToggleClickThroughMode(); };
            hudButtonMenu.Items.Add(ctItem);

            var capCompatItem = new ToolStripMenuItem("录屏兼容模式（防拦截 N 卡 ShadowPlay 录屏）");
            capCompatItem.Checked = hudDisplayConfig.CaptureCompat == CaptureCompatMode.AlwaysCompatible ||
                (hudDisplayConfig.CaptureCompat == CaptureCompatMode.Auto && CaptureCompatDetector.IsShadowPlayOverlayRunning());
            capCompatItem.Click += delegate
            {
                if (hudDisplayConfig.CaptureCompat == CaptureCompatMode.AlwaysCompatible)
                    hudDisplayConfig.CaptureCompat = CaptureCompatMode.Auto;
                else
                    hudDisplayConfig.CaptureCompat = CaptureCompatMode.AlwaysCompatible;
                hudDisplayConfig.SaveToDisk();
                if (miniHud != null && !miniHud.IsDisposed)
                    miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
                ShowToastNotification(
                    hudDisplayConfig.CaptureCompat == CaptureCompatMode.AlwaysCompatible
                        ? "已开启录屏兼容模式（关闭反捕获，不拦截 N 卡录屏）"
                        : "已切换为自动检测 N 卡录屏模式",
                    IconKind.Hud, false);
            };
            hudButtonMenu.Items.Add(capCompatItem);

            var cfgItem = new ToolStripMenuItem("自定义显示指标、外观与预警阈值...");
            cfgItem.Click += delegate { OpenDesktopMonitorConfig(); };
            hudButtonMenu.Items.Add(cfgItem);

            var glassItem = new ToolStripMenuItem("液态玻璃光学预设与微调...");
            glassItem.Click += delegate { OpenMiniHudGlassTweaks(); };
            hudButtonMenu.Items.Add(glassItem);

            hudButtonMenu.Items.Add(new ToolStripSeparator());
            var annItem = new ToolStripMenuItem("查看更新公告...");
            annItem.Click += delegate { ShowAnnouncementDialog(); };
            hudButtonMenu.Items.Add(annItem);

            var updItem = new ToolStripMenuItem("检查更新...");
            updItem.Click += async delegate { await RunUpdateCheckAsync(true); };
            hudButtonMenu.Items.Add(updItem);

            hudButtonMenu.Show(screenPoint);
        }

        private void ShowAnnouncementDialog()
        {
            if (IsDisposed) return;
            bool cachedMatchesOrNewer = cachedLatestRelease != null &&
                !cachedHasUpdate &&
                !string.IsNullOrEmpty(cachedLatestRelease.Body) &&
                AutoUpdater.CompareVersions(cachedLatestRelease.Version, Program.AppVersion) >= 0;
            ReleaseInfo info = cachedMatchesOrNewer
                ? cachedLatestRelease
                : AutoUpdater.GetLocalCurrentAnnouncement();
            ShowUpdateDialog(info, false);
        }

        private void ShowUpdateDialog(ReleaseInfo release, bool isUpdateAvailable)
        {
            if (IsDisposed) return;
            using (var dlg = new UpdateDialog(release, isUpdateAvailable, updatePrefs, ExitApplication))
            {
                IWin32Window owner = (Visible && WindowState != FormWindowState.Minimized) ? (IWin32Window)this : null;
                dlg.ShowDialog(owner);
                if (trayAutoUpdateItem != null && !trayAutoUpdateItem.IsDisposed)
                {
                    trayAutoUpdateItem.Checked = updatePrefs.AutoCheckEnabled;
                }
            }
        }

        private async Task RunUpdateCheckAsync(bool userInitiated)
        {
            if (IsDisposed || checkingUpdates) return;
            checkingUpdates = true;
            try
            {
                if (userInitiated)
                    ShowToastNotification("正在检查 GitHub 最新版本…", IconKind.Refresh, false);

                UpdateCheckResult res = await AutoUpdater.CheckLatestAsync();
                if (IsDisposed) return;

                if (!res.Success)
                {
                    if (userInitiated)
                        ShowToastNotification(res.ErrorMessage, IconKind.Alert, true);
                    return;
                }

                cachedLatestRelease = res.LatestRelease;
                cachedHasUpdate = res.HasUpdate;

                if (res.HasUpdate && res.LatestRelease != null)
                {
                    sidebar.SetAvailableUpdateVersion(res.LatestRelease.Version);
                    if (trayCheckUpdateItem != null && !trayCheckUpdateItem.IsDisposed)
                    {
                        trayCheckUpdateItem.Text = "发现新版本 v" + res.LatestRelease.Version + " (点击更新)...";
                    }

                    bool skipped = !userInitiated &&
                        string.Equals(updatePrefs.SkippedVersion, res.LatestRelease.Version, StringComparison.OrdinalIgnoreCase);
                    if (skipped) return;

                    if (userInitiated || (Visible && WindowState != FormWindowState.Minimized))
                    {
                        ShowUpdateDialog(res.LatestRelease, true);
                    }
                    else
                    {
                        TryShowBalloonTip(
                            "发现新版本 Kora v" + res.LatestRelease.Version,
                            "点击托盘「发现新版本」查看更新公告并一键自动更新。",
                            ToolTipIcon.Info);
                    }
                }
                else if (userInitiated)
                {
                    ShowToastNotification("当前已是最新版本 (v" + Program.AppVersion + ")", IconKind.Check, false);
                }
            }
            catch (Exception error)
            {
                Program.LogException("RunUpdateCheckAsync", error);
                if (userInitiated)
                    ShowToastNotification("检查更新异常：" + error.Message, IconKind.Alert, true);
            }
            finally
            {
                checkingUpdates = false;
            }
        }

        private void OpenDesktopMonitorConfig()
        {
            if (IsDisposed) return;
            using (var dlg = new DesktopMonitorConfigDialog(hudDisplayConfig, alertPolicy, sensors))
            {
                IWin32Window owner = (Visible && WindowState != FormWindowState.Minimized) ? (IWin32Window)this : null;
                if (dlg.ShowDialog(owner) == DialogResult.OK)
                {
                    int prevEdge = hudDisplayConfig.HudDockedEdge;
                    hudDisplayConfig = dlg.ResultDisplayConfig.Clone();
                    alertPolicy = dlg.ResultAlertPolicy.Clone();
                    hudDisplayConfig.SaveToDisk();
                    alertPolicy.SaveToDisk();
                    alertEngine.ResetStreaks();
                    if (miniHud != null && !miniHud.IsDisposed)
                    {
                        miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
                        if (hudDisplayConfig.HudDockedEdge != prevEdge)
                            miniHud.SnapLiquidIslandToEdge(hudDisplayConfig.HudDockedEdge);
                    }
                    if (taskbarBar != null && !taskbarBar.IsDisposed)
                        taskbarBar.UpdateConfig(hudDisplayConfig, alertPolicy);
                    ApplyDesktopWidgetMode(hudDisplayConfig.Mode, false, false);
                    UpdateDesktopWidgetsTelemetry();
                    ShowToastNotification("已保存桌面监控与预警设置", IconKind.Check, false);
                }
            }
        }

        private void OpenMiniHudGlassTweaks()
        {
            if (IsDisposed) return;
            if (!IsFloatingIslandActive())
            {
                DesktopWidgetMode next = IsTaskbarBarActive() ? DesktopWidgetMode.Both : DesktopWidgetMode.FloatingIsland;
                ApplyDesktopWidgetMode(next, true, false);
            }
            if (miniHud != null && !miniHud.IsDisposed && miniHud.Visible)
            {
                miniHud.ShowGlassTweaks();
            }
        }

        private bool IsFloatingIslandActive()
        {
            return miniHud != null && !miniHud.IsDisposed && miniHud.Visible;
        }

        private bool IsTaskbarBarActive()
        {
            return taskbarBar != null && !taskbarBar.IsDisposed && hudDisplayConfig.WantsTaskbarBar;
        }

        private void SyncDesktopWidgetToggleStates()
        {
            bool islandOn = IsFloatingIslandActive();
            bool barOn = IsTaskbarBarActive();
            if (hudButton != null && !hudButton.IsDisposed)
            {
                hudButton.ActiveToggle = islandOn || barOn;
            }
            if (trayHudMenuItem != null && !trayHudMenuItem.IsDisposed)
            {
                trayHudMenuItem.Checked = islandOn;
            }
            if (trayEdgeAutoHideItem != null && !trayEdgeAutoHideItem.IsDisposed)
            {
                trayEdgeAutoHideItem.Checked = hudDisplayConfig.HudEdgeAutoHide;
            }
            if (trayTaskbarMenuItem != null && !trayTaskbarMenuItem.IsDisposed)
            {
                trayTaskbarMenuItem.Checked = barOn;
            }
            if (trayClickThroughMenuItem != null && !trayClickThroughMenuItem.IsDisposed)
            {
                trayClickThroughMenuItem.Checked = hudDisplayConfig.WidgetClickThrough;
            }
        }

        private MonitorTelemetryFrame BuildTelemetryFrame()
        {
            int connectedUsb = 0;
            int totalUsb = 0;
            var connectedUsbList = new List<UsbPort>();
            if (usb != null && usb.Ports != null)
            {
                totalUsb = usb.Ports.Count;
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (usb.Ports[i] != null && usb.Ports[i].Connected)
                    {
                        connectedUsb++;
                        connectedUsbList.Add(usb.Ports[i]);
                    }
                }
            }
            return new MonitorTelemetryFrame
            {
                Activity = activity,
                Hardware = hardware,
                Sensors = sensors,
                Bluetooth = bluetooth,
                ConnectedUsb = connectedUsb,
                TotalUsb = totalUsb,
                Paused = paused,
                AwakeLabel = keepAwake.Label,
                CpuHistory = cpuHistory,
                GpuHistory = gpuHistory,
                MemHistory = memHistory,
                NetDownHistory = netDownHistory,
                TimeHistory = timeHistory,
                DailyNetDownBytes = dailyNetDownBytes,
                DailyNetUpBytes = dailyNetUpBytes,
                NetUnitMode = hudDisplayConfig != null ? hudDisplayConfig.NetUnitMode : NetRateUnitMode.Auto,
                DisplayConfig = hudDisplayConfig,
                ConnectedUsbPorts = connectedUsbList,
                RecentClipboard = clipboardStore != null ? clipboardStore.GetEntries("ALL", "") : null
            };
        }

        private void UpdateDesktopWidgetsTelemetry()
        {
            UpdateDesktopWidgetsTelemetry(null);
        }

        private void UpdateDesktopWidgetsTelemetry(MonitorTelemetryFrame sharedFrame)
        {
            MonitorTelemetryFrame frame = sharedFrame ?? BuildTelemetryFrame();
            if (miniHud != null && !miniHud.IsDisposed)
            {
                miniHud.SetCpuHistory(cpuHistory);
                miniHud.UpdateTelemetryFrame(frame);
            }
            if (taskbarBar != null && !taskbarBar.IsDisposed && hudDisplayConfig.WantsTaskbarBar)
            {
                taskbarBar.UpdateTelemetry(frame);
            }
            if (trayFlyout != null && !trayFlyout.IsDisposed && trayFlyout.Visible)
            {
                IList<ProcessSample> procs = (activity != null && activity.Processes != null) ? activity.Processes : null;
                trayFlyout.UpdateData(frame, procs, hudDisplayConfig, alertPolicy);
            }
        }

        private void EvaluateHardwareAlerts(MonitorTelemetryFrame sharedFrame)
        {
            if (IsDisposed || paused || alertPolicy == null) return;
            MonitorTelemetryFrame frame = sharedFrame ?? BuildTelemetryFrame();
            List<AlertNotification> notes = alertEngine.Evaluate(frame, alertPolicy, DateTime.UtcNow);
            if (notes.Count == 0) return;

            for (int i = 0; i < notes.Count; i++)
            {
                if (pendingAlerts.Count < 8) pendingAlerts.Enqueue(notes[i]);
            }

            if (alertPopup == null || alertPopup.IsDisposed)
            {
                alertPopup = new CriticalAlertPopupForm();
                alertPopup.MuteSessionRequested += delegate
                {
                    pendingAlerts.Clear();
                    alertEngine.SessionPopupsMuted = true;
                    ShowToastNotification("本次运行已暂停硬件严重预警弹窗", IconKind.Alert, false);
                };
                alertPopup.DisableAllPopupsRequested += delegate
                {
                    pendingAlerts.Clear();
                    alertPolicy.PopupEnabled = false;
                    alertPolicy.SaveToDisk();
                    ShowToastNotification("已永久关闭硬件严重预警弹窗（可在设置中重新开启）", IconKind.Check, false);
                };
                alertPopup.AlertDismissed += delegate
                {
                    if (!IsDisposed && pendingAlerts.Count > 0 && alertPolicy != null && alertPolicy.PopupEnabled && !alertEngine.SessionPopupsMuted)
                    {
                        AlertNotification next = pendingAlerts.Dequeue();
                        alertPopup.ShowNotification(next);
                    }
                };
            }
            if (!alertPopup.Visible && pendingAlerts.Count > 0)
            {
                alertPopup.ShowNotification(pendingAlerts.Dequeue());
            }
        }

        private void DisposeTaskbarBar()
        {
            if (taskbarBar != null)
            {
                try
                {
                    if (!taskbarBar.IsDisposed)
                    {
                        taskbarBar.HideBar();
                        taskbarBar.Close();
                        taskbarBar.Dispose();
                    }
                }
                catch (Exception) { }
                taskbarBar = null;
            }
        }

        private void DisposeMiniHud()
        {
            if (miniHud != null)
            {
                try
                {
                    if (!miniHud.IsDisposed)
                    {
                        miniHud.Close();
                        miniHud.Dispose();
                    }
                }
                catch (Exception) { }
                miniHud = null;
            }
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
            int btnH = Theme.S(30);
            int subH = Theme.S(28);
            themeTabs.Size = new Size(themeTabs.PreferredWidth(), btnH);
            hudButton.Size = new Size(hudButton.PreferredWidth(68), btnH);
            exportButton.Size = new Size(exportButton.PreferredWidth(64), btnH);
            refreshButton.Size = new Size(refreshButton.PreferredWidth(80), btnH);
            pauseButton.Size = new Size(pauseButton.PreferredWidth(64), btnH);
            clipFilterTabs.Size = new Size(clipFilterTabs.PreferredWidth(), subH);
            clearClipButton.Size = new Size(clearClipButton.PreferredWidth(62), subH);
            activityFilterTabs.Size = new Size(activityFilterTabs.PreferredWidth(), subH);
            clearHistoryButton.Size = new Size(clearHistoryButton.PreferredWidth(62), subH);
        }

        private struct ToolbarWidths
        {
            public int ThemeTabs, Hud, Export, Refresh, Pause;
            public int Total(int gap) { return ThemeTabs + Hud + Export + Refresh + Pause + 4 * gap; }
        }

        private ToolbarWidths MeasureToolbar(bool hints, bool icons)
        {
            return new ToolbarWidths {
                ThemeTabs = themeTabs.PreferredWidth(icons), Hud = hudButton.PreferredWidth(68, hints, icons),
                Export = exportButton.PreferredWidth(64, hints, icons), Refresh = refreshButton.PreferredWidth(80, hints, icons),
                Pause = pauseButton.PreferredWidth(64, hints, icons)
            };
        }

        private void ApplyGlobalToolbarDensity(bool showHints, bool iconOnly, ToolbarWidths widths)
        {
            themeTabs.CompactIconsOnly = iconOnly;
            hudButton.IconOnly = iconOnly;
            exportButton.IconOnly = iconOnly;
            refreshButton.IconOnly = iconOnly;
            pauseButton.IconOnly = iconOnly;

            bool hints = showHints && !iconOnly;
            hudButton.ShowShortcutHint = hints;
            exportButton.ShowShortcutHint = hints;
            refreshButton.ShowShortcutHint = hints;
            pauseButton.ShowShortcutHint = hints;

            int btnH = Theme.S(30);
            themeTabs.Size = new Size(widths.ThemeTabs, btnH);
            hudButton.Size = new Size(widths.Hud, btnH);
            exportButton.Size = new Size(widths.Export, btnH);
            refreshButton.Size = new Size(widths.Refresh, btnH);
            pauseButton.Size = new Size(widths.Pause, btnH);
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
                    MessageBox.Show(this, "导出诊断报告失败：" + error.Message, BrandAsset.AppName,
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

        private int GetHomeDrawerTargetWidth(int stageW)
        {
            if (stageW < Theme.S(760))
            {
                return Math.Max(Theme.S(240), Math.Min(Theme.S(320), stageW - Theme.S(28)));
            }
            return Math.Max(Theme.S(286), Math.Min(Theme.S(380), (int)Math.Round(stageW * 0.28)));
        }

        private void SelectOverviewDevice(string portKey)
        {
            if (string.IsNullOrEmpty(portKey)) return;
            if (FindUsbPort(portKey) == null) return;

            overviewSelectedDeviceKey = portKey;
            selectionKeys[PageUsb] = portKey;
            sidebar.SelectedDeviceKey = portKey;
            overviewView.SelectedDeviceKey = portKey;
            if (page != PageHome)
            {
                SwitchPage(PageHome);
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
            bool drawerVisibleOrMoving = drawerAnimator.ShouldShowDrawer || (page == PageHome && inspector.Visible);
            if (!hadSelection && !drawerVisibleOrMoving) return;

            overviewSelectedDeviceKey = null;
            sidebar.SelectedDeviceKey = null;
            overviewView.SelectedDeviceKey = null;

            if (page != PageHome)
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
            if (drawerAnimator.IsTargetOpen && page == PageHome && !string.IsNullOrEmpty(overviewSelectedDeviceKey) && FindUsbPort(overviewSelectedDeviceKey) != null)
            {
                drawerAnimator.SnapOpen();
            }
            else
            {
                drawerAnimator.SnapClosed();
                if (page == PageHome)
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
            if (IsDisposed || page != PageHome || drawerAnimator == null || overviewView == null || inspector == null || leftCardHost == null) return;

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
            int stageY = StageTopY;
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
                if (hardwareView != null && hardwareView.Visible) hardwareView.Visible = false;
                if (leftCardHost.Visible) leftCardHost.Visible = false;
                if (!overviewView.Visible) overviewView.Visible = true;

                if (showDrawer)
                {
                    float p = Math.Max(0f, Math.Min(1f, drawerAnimator.Progress));
                    int targetW = GetHomeDrawerTargetWidth(stageW);
                    int drawerH = Math.Max(Theme.S(160), stageH - StagePad * 2);
                    int slideSpan = targetW + StagePad;
                    int visibleSlide = (int)Math.Round(slideSpan * p);
                    int drawerLeft = w - visibleSlide;
                    bool overlayMode = stageW < Theme.S(760);
                    int gap = (int)Math.Round(Theme.S(4) * p);
                    int overviewW = overlayMode
                        ? stageW
                        : Math.Max(Theme.S(260), Math.Min(stageW, drawerLeft - stageX - gap));

                    var nextInspectorBounds = new Rectangle(drawerLeft, stageY + StagePad, targetW, drawerH);
                    var nextOverviewBounds = new Rectangle(stageX, stageY, overviewW, stageH);

                    if (inspector.Bounds != nextInspectorBounds) inspector.Bounds = nextInspectorBounds;
                    if (!inspector.Visible) inspector.Visible = true;
                    if (overviewView.Bounds != nextOverviewBounds) overviewView.Bounds = nextOverviewBounds;
                    inspector.BringToFront();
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
            int y = Math.Max(StageTopY + margin, ClientSize.Height - margin - targetH);
            var nextBounds = new Rectangle(x, y, targetW, targetH);
            if (_toast.Bounds != nextBounds)
            {
                _toast.Bounds = nextBounds;
            }
        }

        private void TryCaptureClipboardText(bool fromListener)
        {
            if (IsDisposed || clipboardStore.Paused) return;
            if (fromListener && globalClipboard != null && globalClipboard.IsOwnClipboardUpdate()) return;
            if (fromListener && _suppressNextClipboardCapture)
            {
                _suppressNextClipboardCapture = false;
                if (DateTime.UtcNow <= _suppressClipboardUntilUtc)
                {
                    return;
                }
            }

            try
            {
                if (!Clipboard.ContainsText()) return;
                string text = Clipboard.GetText();
                if (clipboardStore.RecordText(text))
                {
                    SyncSidebar();
                    if (page == PageClipboard)
                    {
                        RefreshRows(true);
                    }
                }
            }
            catch (Exception)
            {
                // Ignore transient clipboard lock contention from other applications
            }
        }

        private void CopyClipboardEntry(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _suppressNextClipboardCapture = true;
            _suppressClipboardUntilUtc = DateTime.UtcNow.AddMilliseconds(400);
            try
            {
                Clipboard.SetText(text);
                ShowToastNotification("已重新复制到剪贴板", IconKind.Check, false);
            }
            catch (Exception error)
            {
                _suppressNextClipboardCapture = false;
                ShowToastNotification("复制失败：" + error.Message, IconKind.Alert, true);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (globalClipboard != null) globalClipboard.Attach(Handle);
            try
            {
                uint windowDpi = GetDpiForWindow(Handle);
                if (windowDpi >= 72 && windowDpi <= 480)
                {
                    if (Theme.UpdateDpiScale(windowDpi / 96f))
                    {
                        Font = Theme.FontBody;
                        Rectangle wa = GetActiveWorkingArea();
                        MinimumSize = ComputeSafeMinimumSize(wa);
                        if (!hasExplicitInitialSize)
                        {
                            ClientSize = ComputeDefaultClientSize(wa);
                        }
                        UpdateControlMetrics();
                        LayoutShell();
                    }
                }
            }
            catch (Exception) { }

            EnsureWindowFitsWorkingArea(!hasExplicitInitialSize);

            if (!_clipboardListening && IsHandleCreated)
            {
                try
                {
                    _clipboardListening = AddClipboardFormatListener(Handle);
                }
                catch (Exception)
                {
                    _clipboardListening = false;
                }
            }

            if (!_clickThroughHotKeyRegistered && IsHandleCreated)
            {
                try { _clickThroughHotKeyRegistered = RegisterHotKey(Handle, HOTKEY_CLICKTHROUGH_ID, MOD_CONTROL | MOD_ALT, (uint)Keys.L); }
                catch (Exception) { _clickThroughHotKeyRegistered = false; }
            }

            NativeChrome.Apply(this, Theme.IsDark);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (globalClipboard != null) globalClipboard.Detach();
            if (_clickThroughHotKeyRegistered && IsHandleCreated)
            {
                try { UnregisterHotKey(Handle, HOTKEY_CLICKTHROUGH_ID); } catch (Exception) { }
                _clickThroughHotKeyRegistered = false;
            }
            if (_clipboardListening && IsHandleCreated)
            {
                try
                {
                    RemoveClipboardFormatListener(Handle);
                }
                catch (Exception) { }
                _clipboardListening = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && controlsInitialized) AnimationScheduler.Wake();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
            {
                if (miniHud != null && !miniHud.IsDisposed && miniHud.Visible) miniHud.ReassertTopmost();
                if (trayEnabled && minimizeToTray)
                {
                    Hide();
                    ShowInTaskbar = false;
                    if (hudDisplayConfig != null && hudDisplayConfig.Mode != DesktopWidgetMode.Off)
                        ApplyDesktopWidgetMode(hudDisplayConfig.Mode, false, false);
                    return;
                }
            }
            if (!controlsInitialized || drawerAnimator == null) return;
            if (WindowState != FormWindowState.Minimized) AnimationScheduler.Wake();
            SnapDrawerToTargetIfAnimating();
            LayoutShell();
            Invalidate(new Rectangle(SidebarWidth, 0, Math.Max(0, Width - SidebarWidth), TopBarHeight + Math.Max(1, subBarRows) * SubBarHeight));
        }

        protected override void WndProc(ref Message message)
        {
            if (Program.WakeExistingMessage != 0 && message.Msg == Program.WakeExistingMessage)
            {
                if (message.WParam.ToInt64() == 1) EnsureConfiguredDesktopWidgetsVisible();
                else RestoreFromTray();
                message.Result = IntPtr.Zero;
                return;
            }
            if (globalClipboard != null && globalClipboard.HandleMessage(ref message)) return;
            if (message.Msg == WM_HOTKEY && message.WParam.ToInt32() == HOTKEY_CLICKTHROUGH_ID)
            {
                ToggleClickThroughMode();
                message.Result = IntPtr.Zero;
                return;
            }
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

            if (message.Msg == WM_CLIPBOARDUPDATE)
            {
                TryCaptureClipboardText(true);
            }
            else if (message.Msg == WM_DEVICECHANGE)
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
            Rectangle wa = GetActiveWorkingArea();
            MinimumSize = ComputeSafeMinimumSize(wa);

            if (suggestedRectPtr != IntPtr.Zero)
            {
                NativeRect suggested = (NativeRect)Marshal.PtrToStructure(suggestedRectPtr, typeof(NativeRect));
                int w = Math.Min(wa.Width, Math.Max(MinimumSize.Width, suggested.Right - suggested.Left));
                int h = Math.Min(wa.Height, Math.Max(MinimumSize.Height, suggested.Bottom - suggested.Top));
                SetWindowPos(Handle, IntPtr.Zero, suggested.Left, suggested.Top, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
            }

            EnsureWindowFitsWorkingArea(false);

            if (changed || suggestedRectPtr != IntPtr.Zero)
            {
                SnapDrawerToTargetIfAnimating();
                UpdateControlMetrics();
                LayoutShell();
                leftCardHost.RelayoutChildren();
                RefreshRows(true);
                if (miniHud != null && !miniHud.IsDisposed)
                {
                    miniHud.EnsureOnScreen(this);
                }
                Invalidate(true);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (page == PageClipboard && keyData == (Keys.Control | Keys.Oemcomma))
            {
                globalClipboard.ConfigureShortcuts(this);
                return true;
            }
            if (keyData == Keys.Escape && page == PageHome && (!string.IsNullOrEmpty(overviewSelectedDeviceKey) || drawerAnimator.IsTargetOpen))
            {
                CloseHomeDrawer(false);
                return true;
            }
            if (keyData == (Keys.Control | Keys.F))
            {
                if (page != PageProcesses && page != PageClipboard)
                {
                    SwitchPage(PageProcesses);
                }
                searchBox.FocusInput();
                return true;
            }
            if (keyData == (Keys.Control | Keys.H))
            {
                ToggleMiniHud();
                return true;
            }
            if (keyData == (Keys.Control | Keys.B))
            {
                ToggleSidebarCompact();
                return true;
            }
            if (keyData == (Keys.Control | Keys.E))
            {
                ExportDiagnosticReportInteractive();
                return true;
            }
            if (keyData == (Keys.Control | Keys.D1) || keyData == (Keys.Control | Keys.NumPad1))
            {
                SwitchPage(PageHome);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D2) || keyData == (Keys.Control | Keys.NumPad2))
            {
                SwitchPage(PageHardware);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D3) || keyData == (Keys.Control | Keys.NumPad3))
            {
                SwitchPage(PageUsb);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D4) || keyData == (Keys.Control | Keys.NumPad4))
            {
                SwitchPage(PageProcesses);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D5) || keyData == (Keys.Control | Keys.NumPad5))
            {
                SwitchPage(PageClipboard);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D6) || keyData == (Keys.Control | Keys.NumPad6))
            {
                SwitchPage(PageActivity);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D7) || keyData == (Keys.Control | Keys.NumPad7))
            {
                SwitchPage(PageDaily);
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

        private static void GetPageHeaderMeta(int tabIndex, out IconKind icon, out string title)
        {
            switch (tabIndex)
            {
                case PageHome:
                    icon = IconKind.Home;
                    title = "首页";
                    break;
                case PageHardware:
                    icon = IconKind.Battery;
                    title = "硬件与电源";
                    break;
                case PageUsb:
                    icon = IconKind.Usb;
                    title = "USB 拓扑";
                    break;
                case PageProcesses:
                    icon = IconKind.Process;
                    title = "后台进程";
                    break;
                case PageClipboard:
                    icon = IconKind.Clipboard;
                    title = "剪贴板";
                    break;
                case PageDaily:
                    icon = IconKind.Timeline;
                    title = "时间分布";
                    break;
                default:
                    icon = IconKind.Timeline;
                    title = "活动记录";
                    break;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int left = SidebarWidth;
            int barW = Math.Max(0, ClientSize.Width - left);
            int topH = TopBarHeight;

            // Pure flat Modern Minimal top bar (Theme.CardSurface + 1px bottom hairline)
            var barRect = new Rectangle(left, 0, barW, topH);
            using (var bg = new SolidBrush(Theme.CardSurface))
            {
                g.FillRectangle(bg, barRect);
            }
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, left, topH - 1, ClientSize.Width, topH - 1);
            }
            // Kora creative v7: telemetry ruler ticks along the top bar edge
            using (var tickMinor = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 90 : 70), 1f))
            using (var tickMajor = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 160 : 140), 1f))
            {
                float tStep = Theme.Sf(8f);
                int ti = 0;
                for (float tx = left + Theme.Sf(16f); tx < ClientSize.Width - Theme.Sf(8f); tx += tStep, ti++)
                {
                    bool maj = ti % 5 == 0;
                    float fx = (float)Math.Round(tx) + 0.5f;
                    g.DrawLine(maj ? tickMajor : tickMinor, fx, topH - 1, fx, topH - 1 - (maj ? Theme.Sf(4f) : Theme.Sf(2f)));
                }
            }

            if (subBarRows > 0)
            {
                int subH = SubBarHeight;
                int totalSubH = subH * subBarRows;
                var subRect = new Rectangle(left, topH, barW, totalSubH);
                using (var subBg = new SolidBrush(Theme.CardSurface))
                {
                    g.FillRectangle(subBg, subRect);
                }
                using (var subSep = new Pen(Theme.Hairline, 1f))
                {
                    for (int row = 1; row <= subBarRows; row++)
                    {
                        g.DrawLine(subSep, left, topH + subH * row - 1, ClientSize.Width, topH + subH * row - 1);
                    }
                }
            }

            // 21st.dev #14941 Left Breadcrumb: MachineName / [Icon] PageTitle
            IconKind titleIcon;
            string titleText;
            GetPageHeaderMeta(page, out titleIcon, out titleText);

            int padX = Theme.S(16);
            int startX = left + padX;
            int rightLimit = topBarRightControlsLeft > startX + Theme.S(48)
                ? topBarRightControlsLeft - Theme.S(12)
                : ClientSize.Width - padX;
            int availW = Math.Max(Theme.S(48), rightLimit - startX);

            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            string hostName = Environment.MachineName ?? "PC";
            string divider = " / ";
            int hostW = TextRenderer.MeasureText(hostName, Theme.FontSmall, new Size(int.MaxValue, int.MaxValue), measureFlags).Width;
            int divW = TextRenderer.MeasureText(divider, Theme.FontSmall, new Size(int.MaxValue, int.MaxValue), measureFlags).Width;
            int titleW = TextRenderer.MeasureText(titleText, Theme.FontSection, new Size(int.MaxValue, int.MaxValue), measureFlags).Width;

            float iconS = Theme.Sf(15f);
            int iconBoxW = (int)Math.Ceiling(iconS);
            int iconGap = Theme.S(6);
            int tailW = iconBoxW + iconGap + titleW;

            int x = startX;
            if (availW >= hostW + divW + tailW)
            {
                TextRenderer.DrawText(g, hostName, Theme.FontSmall,
                    new Rectangle(x, 0, hostW + 2, topH),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += hostW;

                TextRenderer.DrawText(g, divider, Theme.FontSmall,
                    new Rectangle(x, 0, divW + 2, topH),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += divW;
            }
            else if (availW >= Theme.S(54) + divW + tailW)
            {
                int truncHostW = availW - divW - tailW;
                TextRenderer.DrawText(g, hostName, Theme.FontSmall,
                    new Rectangle(x, 0, truncHostW, topH),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += truncHostW;

                TextRenderer.DrawText(g, divider, Theme.FontSmall,
                    new Rectangle(x, 0, divW + 2, topH),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += divW;
            }

            Icons.Draw(g, titleIcon, new RectangleF(x, (topH - iconS) * 0.5f, iconS, iconS),
                Theme.TextPrimary, Theme.Sf(1.45f));
            x += iconBoxW + iconGap;

            int titleBudget = Math.Max(Theme.S(24), rightLimit - x);
            TextRenderer.DrawText(g, titleText, Theme.FontSection,
                new Rectangle(x, 0, titleBudget, topH),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            // Kora creative v7: lime underline marks the current page on the ruler
            int ulStart = x - iconBoxW - iconGap;
            int ulW = iconBoxW + iconGap + Math.Min(titleW, titleBudget);
            using (var ul = new SolidBrush(Theme.IsDark ? Theme.Lime : Theme.LimeInk))
            {
                g.FillRectangle(ul, ulStart, topH - Theme.S(10), ulW, Theme.S(2));
            }
        }

        private void LayoutShell()
        {
            if (IsDisposed || !controlsInitialized || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            if (drawerAnimator == null || sidebar == null || overviewView == null || hardwareView == null || leftCardHost == null || inspector == null) return;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            bool compactSb = IsSidebarCompact();
            if (sidebar.CompactMode != compactSb)
            {
                sidebar.CompactMode = compactSb;
            }
            int sbW = SidebarWidth;
            int topH = TopBarHeight;
            int barW = Math.Max(0, w - sbW);

            sidebar.Bounds = new Rectangle(0, 0, sbW, h);

            int padRight = Theme.S(16);
            int padLeft = Theme.S(16);
            int btnGap = Theme.S(8);
            int ctxGap = Theme.S(12);
            int desiredLeftW = Theme.S(160);
            int minLeftW = Theme.S(108);

            // Measure contextual controls for the active page
            int subH = Theme.S(28);
            int searchH = Theme.S(30);
            int switchH = Theme.S(30);
            int connectedSwitchW = page == PageUsb ? connectedOnlySwitch.PreferredWidth() : 0;
            int clipFilterW = page == PageClipboard ? clipFilterTabs.PreferredWidth() : 0;
            int clipPauseW = page == PageClipboard ? clipPauseSwitch.PreferredWidth() : 0;
            int clearClipW = page == PageClipboard ? clearClipButton.PreferredWidth(62) : 0;
            int actFilterW = page == PageActivity ? activityFilterTabs.PreferredWidth() : 0;
            int clearHistW = page == PageActivity ? clearHistoryButton.PreferredWidth(62) : 0;

            int idealCtxW = 0;
            int minCtxW = 0;
            if (page == PageUsb)
            {
                idealCtxW = connectedSwitchW;
                minCtxW = connectedSwitchW;
            }
            else if (page == PageProcesses)
            {
                idealCtxW = Theme.S(220);
                minCtxW = Theme.S(136);
            }
            else if (page == PageClipboard)
            {
                int fixedClipW = clipFilterW + btnGap + clipPauseW + btnGap + clearClipW;
                idealCtxW = Theme.S(180) + btnGap + fixedClipW;
                minCtxW = Theme.S(120) + btnGap + fixedClipW;
            }
            else if (page == PageActivity)
            {
                idealCtxW = actFilterW + btnGap + clearHistW;
                minCtxW = idealCtxW;
            }

            // 4-Tier Progressive Toolbar Density:
            // Tier 1: Full buttons + KBD hints (single row)
            // Tier 2: Full buttons without KBD hints (single row)
            // Tier 3: Contextual tools drop to crisp flat sub-bar (1 or 2 rows for narrow Clipboard)
            // Tier 4: Global buttons compress to crisp Icon-Only mode so breadcrumb NEVER collides
            bool showHints = true, iconsOnly = false;
            ToolbarWidths full = MeasureToolbar(true, false);
            ToolbarWidths widths = full;
            int globalWWithHints = full.Total(btnGap);
            int neededIdealWithHints = globalWWithHints + (idealCtxW > 0 ? ctxGap + idealCtxW : 0);

            int prevSubBarRows = subBarRows;
            subBarRows = 0;

            if (barW - padRight - neededIdealWithHints >= desiredLeftW)
            {
                // Tier 1: Spacious desktop layout
                subBarRows = 0;
            }
            else
            {
                showHints = false;
                widths = MeasureToolbar(false, false);
                int globalWCompact = widths.Total(btnGap);
                int neededMinCompact = globalWCompact + (minCtxW > 0 ? ctxGap + minCtxW : 0);

                if (minCtxW == 0)
                {
                    if (barW - padRight - globalWCompact < minLeftW)
                    {
                        iconsOnly = true;
                    }
                    subBarRows = 0;
                }
                else if (barW - padRight - neededMinCompact >= minLeftW)
                {
                    // Tier 2: Single row without KBD caps
                    subBarRows = 0;
                }
                else
                {
                    // Tier 3 / Tier 4: Drop contextual controls into sub-bar
                    subBarRows = 1;
                    if (barW - padRight - globalWWithHints >= desiredLeftW)
                    {
                        showHints = true;
                        widths = full;
                    }
                    else if (barW - padRight - globalWCompact < minLeftW)
                    {
                        iconsOnly = true;
                    }

                    if (page == PageClipboard)
                    {
                        int singleRowNeed = padLeft + clipFilterW + ctxGap + Theme.S(116) + ctxGap + clipPauseW + btnGap + clearClipW + padRight;
                        if (barW < singleRowNeed)
                        {
                            subBarRows = 2;
                        }
                    }
                }
            }

            if (iconsOnly) widths = MeasureToolbar(false, true);
            ApplyGlobalToolbarDensity(showHints, iconsOnly, widths);

            // Place persistent global controls in top bar (right-aligned)
            int btnY = (topH - pauseButton.Height) / 2;
            pauseButton.Bounds = new Rectangle(w - padRight - pauseButton.Width, btnY, pauseButton.Width, pauseButton.Height);
            refreshButton.Bounds = new Rectangle(pauseButton.Left - btnGap - refreshButton.Width, btnY, refreshButton.Width, refreshButton.Height);
            exportButton.Bounds = new Rectangle(refreshButton.Left - btnGap - exportButton.Width, btnY, exportButton.Width, exportButton.Height);
            hudButton.Bounds = new Rectangle(exportButton.Left - btnGap - hudButton.Width, btnY, hudButton.Width, hudButton.Height);
            themeTabs.Bounds = new Rectangle(hudButton.Left - btnGap - themeTabs.Width, btnY, themeTabs.Width, themeTabs.Height);

            topBarRightControlsLeft = themeTabs.Left;

            // Place contextual controls in either top bar (single row) or crisp sub-bar (1 or 2 rows)
            if (subBarRows == 0)
            {
                int toolAnchor = themeTabs.Left - ctxGap;
                if (page == PageUsb)
                {
                    connectedOnlySwitch.Bounds = new Rectangle(toolAnchor - connectedSwitchW, (topH - switchH) / 2, connectedSwitchW, switchH);
                    topBarRightControlsLeft = connectedOnlySwitch.Left;
                }
                else if (page == PageProcesses)
                {
                    int maxSearch = Math.Max(Theme.S(120), Math.Min(Theme.S(220), toolAnchor - (sbW + minLeftW)));
                    searchBox.Bounds = new Rectangle(toolAnchor - maxSearch, (topH - searchH) / 2, maxSearch, searchH);
                    topBarRightControlsLeft = searchBox.Left;
                }
                else if (page == PageClipboard)
                {
                    int fY = (topH - subH) / 2;
                    clearClipButton.Bounds = new Rectangle(toolAnchor - clearClipW, fY, clearClipW, subH);
                    clipPauseSwitch.Bounds = new Rectangle(clearClipButton.Left - btnGap - clipPauseW, (topH - switchH) / 2, clipPauseW, switchH);
                    clipFilterTabs.Bounds = new Rectangle(clipPauseSwitch.Left - btnGap - clipFilterW, fY, clipFilterW, subH);
                    int sAnchor = clipFilterTabs.Left - btnGap;
                    int maxSearch = Math.Max(Theme.S(116), Math.Min(Theme.S(200), sAnchor - (sbW + minLeftW)));
                    searchBox.Bounds = new Rectangle(sAnchor - maxSearch, (topH - searchH) / 2, maxSearch, searchH);
                    topBarRightControlsLeft = searchBox.Left;
                }
                else if (page == PageActivity)
                {
                    int fY = (topH - subH) / 2;
                    clearHistoryButton.Bounds = new Rectangle(toolAnchor - clearHistW, fY, clearHistW, subH);
                    activityFilterTabs.Bounds = new Rectangle(clearHistoryButton.Left - btnGap - actFilterW, fY, actFilterW, subH);
                    topBarRightControlsLeft = activityFilterTabs.Left;
                }
            }
            else
            {
                int subY = topH;
                int subHBar = SubBarHeight;
                int fY = subY + (subHBar - subH) / 2;
                int sY = subY + (subHBar - searchH) / 2;
                int swY = subY + (subHBar - switchH) / 2;

                if (page == PageClipboard)
                {
                    int maxFilterW = Math.Max(Theme.S(110), Math.Min(clipFilterW, barW - padLeft - padRight - clipPauseW - clearClipW - btnGap * 2 - Theme.S(8)));
                    clipFilterTabs.Bounds = new Rectangle(sbW + padLeft, fY, maxFilterW, subH);
                    clearClipButton.Bounds = new Rectangle(w - padRight - clearClipW, fY, clearClipW, subH);
                    clipPauseSwitch.Bounds = new Rectangle(clearClipButton.Left - btnGap - clipPauseW, swY, clipPauseW, switchH);

                    if (subBarRows >= 2)
                    {
                        int row2Y = subY + subHBar + (subHBar - searchH) / 2;
                        int searchW = Math.Max(Theme.S(140), Math.Min(Theme.S(360), barW - padLeft - padRight));
                        searchBox.Bounds = new Rectangle(sbW + padLeft, row2Y, searchW, searchH);
                    }
                    else
                    {
                        int searchLeft = clipFilterTabs.Right + ctxGap;
                        int searchRight = clipPauseSwitch.Left - ctxGap;
                        int searchW = Math.Max(Theme.S(104), Math.Min(Theme.S(260), searchRight - searchLeft));
                        searchBox.Bounds = new Rectangle(Math.Max(searchLeft, searchRight - searchW), sY, searchW, searchH);
                    }
                }
                else if (page == PageActivity)
                {
                    activityFilterTabs.Bounds = new Rectangle(sbW + padLeft, fY, Math.Min(actFilterW, Math.Max(Theme.S(96), barW - padLeft - padRight - clearHistW - btnGap)), subH);
                    clearHistoryButton.Bounds = new Rectangle(w - padRight - clearHistW, fY, clearHistW, subH);
                }
                else if (page == PageProcesses)
                {
                    int searchW = Math.Max(Theme.S(160), Math.Min(Theme.S(320), barW - padLeft - padRight));
                    searchBox.Bounds = new Rectangle(sbW + padLeft, sY, searchW, searchH);
                }
                else if (page == PageUsb)
                {
                    connectedOnlySwitch.Bounds = new Rectangle(sbW + padLeft, swY, connectedSwitchW, switchH);
                }
            }

            // Stage below top bar (and optional sub-bar)
            int stageX = sbW;
            int stageY = StageTopY;
            int stageW = Math.Max(Theme.S(280), w - stageX);
            int stageH = Math.Max(Theme.S(180), h - stageY);

            dailyView.Visible = page == PageDaily;
            if (page == PageHome)
            {
                hardwareView.Visible = false;
                ApplyHomeDrawerFrame(false);
            }
            else if (page == PageHardware || page == PageDaily)
            {
                overviewView.Visible = false;
                leftCardHost.Visible = false;
                inspector.Visible = false;
                hardwareView.Visible = page == PageHardware;
                Control view = page == PageDaily ? (Control)dailyView : hardwareView;
                view.Bounds = new Rectangle(stageX, stageY, stageW, stageH);
            }
            else
            {
                overviewView.Visible = false;
                hardwareView.Visible = false;
                leftCardHost.Visible = true;
                inspector.ShowCloseButton = false;
                inspector.Visible = true;

                int pad = stageW < Theme.S(640) ? Theme.S(12) : StagePad;
                int bodyY = stageY + pad;
                int bodyH = Math.Max(Theme.S(160), stageH - pad * 2);

                if (stageW < Theme.S(760))
                {
                    // Narrow / Half-Screen Split: vertical stacked layout (0 horizontal overflow)
                    int bodyW = Math.Max(Theme.S(240), stageW - pad * 2);
                    int bodyX = stageX + pad;
                    int minTopH = Math.Min(Theme.S(180), Math.Max(Theme.S(110), bodyH / 2));
                    int minBottomH = Math.Min(Theme.S(165), Math.Max(Theme.S(100), bodyH - minTopH - SectionGap));
                    int stackedTopH = Math.Max(minTopH, Math.Min(bodyH - SectionGap - minBottomH, (int)Math.Round((bodyH - SectionGap) * 0.56)));
                    int bottomH = Math.Max(Theme.S(90), bodyH - SectionGap - stackedTopH);

                    leftCardHost.Bounds = new Rectangle(bodyX, bodyY, bodyW, stackedTopH);
                    inspector.Bounds = new Rectangle(bodyX, leftCardHost.Bottom + SectionGap, bodyW, bottomH);
                }
                else
                {
                    // Standard & 2K/4K Ultrawide: proportional split centered in clean max-width container
                    int availContainerW = Math.Max(Theme.S(600), stageW - pad * 2);
                    int containerW = Math.Min(availContainerW, Theme.S(2040));
                    int bodyX = stageX + (stageW - containerW) / 2;
                    int rightW = Math.Max(Theme.S(276), Math.Min(Theme.S(480), (int)Math.Round(containerW * 0.275)));
                    int leftW = Math.Max(Theme.S(320), containerW - SectionGap - rightW);
                    rightW = Math.Max(Theme.S(240), containerW - SectionGap - leftW);

                    leftCardHost.Bounds = new Rectangle(bodyX, bodyY, leftW, bodyH);
                    inspector.Bounds = new Rectangle(leftCardHost.Right + SectionGap, bodyY, rightW, bodyH);
                }
            }

            if (prevSubBarRows != subBarRows)
            {
                Invalidate(new Rectangle(sbW, 0, barW, topH + Math.Max(prevSubBarRows, subBarRows) * SubBarHeight));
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
            if (paused) dailyTracker.Break();
            else dailyTracker.Sample();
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
            pauseButton.Size = new Size(pauseButton.PreferredWidth(64), Theme.S(30));
            if (trayPauseMenuItem != null) trayPauseMenuItem.Checked = paused;
            LayoutShell();
            if (paused) timer.Stop();
            else timer.Start();
            ShowStatus();
            if ((miniHud != null && !miniHud.IsDisposed && miniHud.Visible) ||
                (taskbarBar != null && !taskbarBar.IsDisposed && hudDisplayConfig.WantsTaskbarBar) ||
                (trayFlyout != null && !trayFlyout.IsDisposed && trayFlyout.Visible))
            {
                UpdateDesktopWidgetsTelemetry();
            }
            ShowToastNotification(
                paused ? "已暂停实时监控" : "已恢复实时监控",
                paused ? IconKind.Pause : IconKind.Play,
                false);
        }

        private void SetActivityFilter(string filter)
        {
            if (activityFilter == filter) return;
            activityFilter = filter;
            activityFilterTabs.SelectByValue(activityFilter, true);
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
            bool scanBt = force || scanUsb || DateTime.UtcNow >= nextBtScan;
            if (scanUsb) usbDirty = false;
            Task<ActivitySnapshot> activityJob = Task.Run(() => activeSampler.Capture());
            Task<SystemHardwareSnapshot> hwJob = Task.Run(() => hardwareSampler.Capture());
            double? prevGpuFallback = activity != null ? activity.GpuPercent : (double?)null;
            Task<HardwareSensorSnapshot> sensorJob = Task.Run(() => sensorSampler.Capture(prevGpuFallback));
            Task<UsbSnapshot> usbJob = scanUsb ? Task.Run(() => UsbSampler.Capture()) : null;
            Task<BluetoothSnapshot> btJob = scanBt ? Task.Run(() => BluetoothBatterySampler.Capture()) : null;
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

                try
                {
                    SystemHardwareSnapshot hwSample = await hwJob;
                    if (!IsDisposed && sampleRevision == revision)
                    {
                        hardware = hwSample;
                        AppendHistory(netDownHistory, hwSample != null ? hwSample.TotalDownloadBps : 0.0);
                        DateTime nowUtc = DateTime.UtcNow;
                        if (DateTime.Today != dailyNetDate)
                        {
                            dailyNetDate = DateTime.Today;
                            dailyNetDownBytes = 0;
                            dailyNetUpBytes = 0;
                        }
                        if (hwSample != null && lastNetAccumUtc != DateTime.MinValue)
                        {
                            double dtSec = (nowUtc - lastNetAccumUtc).TotalSeconds;
                            if (dtSec > 0.0 && dtSec < 15.0)
                            {
                                if (hwSample.TotalDownloadBps > 0.0) dailyNetDownBytes += (ulong)Math.Round(hwSample.TotalDownloadBps * dtSec);
                                if (hwSample.TotalUploadBps > 0.0) dailyNetUpBytes += (ulong)Math.Round(hwSample.TotalUploadBps * dtSec);
                            }
                        }
                        lastNetAccumUtc = nowUtc;
                    }
                }
                catch (Exception) { }

                try
                {
                    HardwareSensorSnapshot sensorSample = await sensorJob;
                    if (!IsDisposed && sampleRevision == revision)
                    {
                        sensors = sensorSample;
                        double? gpuSampleVal = (sensors != null && sensors.GpuUsagePercent.HasValue)
                            ? sensors.GpuUsagePercent
                            : (activity != null ? activity.GpuPercent : (double?)null);
                        if (gpuSampleVal.HasValue)
                        {
                            AppendHistory(gpuHistory, gpuSampleVal.Value);
                        }
                    }
                }
                catch (Exception) { }

                if (btJob != null)
                {
                    try
                    {
                        BluetoothSnapshot btSample = await btJob;
                        if (!IsDisposed && sampleRevision == revision && btSample != null)
                        {
                            bluetooth = btSample;
                        }
                    }
                    catch (Exception) { }
                    nextBtScan = DateTime.UtcNow.AddSeconds(10);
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
                else if (usb != null && !IsDisposed && sampleRevision == revision)
                {
                    deviceProfiles.UpdateFromSnapshot(usb);
                }

                if (!IsDisposed && sampleRevision == revision)
                {
                    if (DateTime.UtcNow >= nextProfileSaveUtc)
                    {
                        deviceProfiles.SaveIfDirty();
                        nextProfileSaveUtc = DateTime.UtcNow.AddSeconds(30);
                    }

                    bool mainVisible = Visible && WindowState != FormWindowState.Minimized;
                    if (mainVisible)
                    {
                        mainUiNeedsRefresh = false;
                        try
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
                        catch (Exception uiError)
                        {
                            Program.LogException("MonitorWindow.Tick.RefreshRows", uiError);
                            activityError = "界面刷新异常（" + uiError.Message + "）";
                        }
                    }
                    else
                    {
                        mainUiNeedsRefresh = true;
                        pendingHotplugBeamKeys.Clear();
                    }

                    try
                    {
                        bool anyWidgetVisible =
                            (miniHud != null && !miniHud.IsDisposed && miniHud.Visible) ||
                            (taskbarBar != null && !taskbarBar.IsDisposed && hudDisplayConfig.WantsTaskbarBar) ||
                            (trayFlyout != null && !trayFlyout.IsDisposed && trayFlyout.Visible);
                        bool shouldEvalAlerts = !paused && alertPolicy != null;
                        if (anyWidgetVisible || shouldEvalAlerts)
                        {
                            MonitorTelemetryFrame sharedFrame = BuildTelemetryFrame();
                            if (anyWidgetVisible) UpdateDesktopWidgetsTelemetry(sharedFrame);
                            if (shouldEvalAlerts) EvaluateHardwareAlerts(sharedFrame);
                        }
                    }
                    catch (Exception widgetError)
                    {
                        Program.LogException("MonitorWindow.Tick.WidgetsAndAlerts", widgetError);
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

            if (trayEnabled && trayIcon != null && !IsDisposed)
            {
                string tip = sample.Cpu.HasValue
                    ? BrandAsset.AppName + " | CPU " + sample.Cpu.Value.ToString("0.0") + "%"
                    : BrandAsset.AppName;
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
            deviceProfiles.UpdateFromSnapshot(sample);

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

            if (selectFirstDeviceOnLoad && page == PageHome && string.IsNullOrEmpty(overviewSelectedDeviceKey) && connected.Count > 0)
            {
                selectFirstDeviceOnLoad = false;
                UsbPort picked = connected.FirstOrDefault(p => DeviceClassifier.Classify(p) != IconKind.Hub) ?? connected[0];
                overviewSelectedDeviceKey = picked.Key;
                selectionKeys[PageUsb] = picked.Key;
                sidebar.SelectedDeviceKey = picked.Key;
                overviewView.SelectedDeviceKey = picked.Key;
                drawerAnimator.SnapOpen();
                ShowDetails(true);
                LayoutShell();
            }
            else if (page == PageHome && !string.IsNullOrEmpty(overviewSelectedDeviceKey) && FindUsbPort(overviewSelectedDeviceKey) == null)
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

        private void SyncSidebar()
        {
            if (sidebar == null || sidebar.IsDisposed) return;

            int connectedUsb = 0;
            int totalUsb = 0;
            var connectedPorts = new List<UsbPort>();
            if (usb != null && usb.Ports != null)
            {
                totalUsb = usb.Ports.Count;
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (usb.Ports[i].Connected)
                    {
                        connectedUsb++;
                        connectedPorts.Add(usb.Ports[i]);
                    }
                }
            }
            if (bluetooth != null && bluetooth.Devices != null)
            {
                for (int i = 0; i < bluetooth.Devices.Count; i++)
                {
                    BluetoothPeripheralInfo bt = bluetooth.Devices[i];
                    if (bt != null && bt.IsConnected)
                    {
                        connectedPorts.Add(bt.ToDisplayPort());
                    }
                }
            }

            int procCount = activity != null && activity.Processes != null ? activity.Processes.Count : 0;
            double? cpuPct = activity != null ? activity.Cpu : (double?)null;
            DateTime? lastUpdated = activity != null ? (DateTime?)activity.CapturedAt : (DateTime?)null;
            int? batteryPct = null;
            if (hardware != null && hardware.Power != null && hardware.Power.HasBattery)
            {
                batteryPct = hardware.Power.Percent;
            }
            else if (activity != null && activity.HasBattery)
            {
                batteryPct = activity.BatteryPercent;
            }

            sidebar.UpdateData(
                connectedUsb,
                totalUsb,
                procCount,
                history.Count,
                cpuPct,
                connectedPorts,
                paused,
                lastUpdated,
                batteryPct,
                clipboardStore.Count);
        }

        private void ShowStatus()
        {
            SyncSidebar();
            string time = activity == null ? "" : " | " + activity.CapturedAt.ToString("HH:mm:ss");
            if (paused)
            {
                overviewView.SetLive(false);
            }
            else if (activityError != null || usbError != null)
            {
                sidebar.SetStatus(StatusPillControl.StatusTone.Error, (activityError ?? usbError) + time);
                overviewView.SetLive(false);
            }
            else if (activity == null)
            {
                overviewView.SetLive(false);
            }
            else
            {
                overviewView.SetLive(true);
            }
        }

        private void UpdateHardwareView()
        {
            if (hardwareView == null || hardwareView.IsDisposed) return;
            double? cpuPct = activity != null ? activity.Cpu : (double?)null;
            double? memPct = activity != null ? activity.Memory : (double?)null;
            ulong? memUsed = activity != null ? activity.MemoryUsedBytes : (ulong?)null;
            ulong? memTotal = activity != null ? activity.MemoryTotalBytes : (ulong?)null;
            int tcp = activity != null ? activity.TcpCount : 0;
            int udp = activity != null ? activity.UdpCount : 0;
            hardwareView.UpdateSnapshot(hardware, cpuPct, memPct, memUsed, memTotal, tcp, udp, sensors);
        }

        private void SwitchPage(int value)
        {
            int previous = page;
            SuspendLayout();
            try { ApplyPage(value); }
            finally { ResumeLayout(true); }

            if (previous == page || !IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized) return;
            // Present the destination as soon as its data and bounds are ready.
            // Header, sidebar and inspector invalidations can paint in their usual order.
            Control destination;
            switch (page)
            {
                case PageHome: destination = overviewView; break;
                case PageHardware: destination = hardwareView; break;
                case PageActivity: destination = timelineView; break;
                case PageDaily: destination = dailyView; break;
                default: destination = tableView; break;
            }
            destination.Update();
        }

        private void ApplyPage(int value)
        {
            int target = Math.Max(PageHome, Math.Min(PageCount - 1, value));
            if (target != PageHome)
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

            page = target;
            sidebar.SelectedPage = page;
            if (page == PageDaily) dailyView.UpdateSnapshot(dailyTracker.GetToday());

            connectedOnlySwitch.Visible = page == PageUsb;
            searchBox.Visible = page == PageProcesses || page == PageClipboard;
            clipFilterTabs.Visible = page == PageClipboard;
            clipPauseSwitch.Visible = page == PageClipboard;
            clearClipButton.Visible = page == PageClipboard;
            if (page != PageClipboard) leftCardHost.SetStripVisible(false);
            if (page != PageActivity) leftCardHost.SetAltStripVisible(false);
            activityFilterTabs.Visible = page == PageActivity;
            clearHistoryButton.Visible = page == PageActivity;

            if (page == PageProcesses)
            {
                syncingSearchBox = true;
                searchBox.Placeholder = "搜索进程或 PID";
                searchBox.AccessibleName = "搜索进程名称或 PID";
                searchBox.QueryText = processSearchQuery;
                syncingSearchBox = false;
            }
            else if (page == PageClipboard)
            {
                syncingSearchBox = true;
                searchBox.Placeholder = "搜索剪贴板内容";
                searchBox.AccessibleName = "搜索剪贴板历史";
                searchBox.QueryText = clipboardSearchQuery;
                syncingSearchBox = false;
            }

            tableView.Visible = page == PageUsb || page == PageProcesses || page == PageClipboard;
            timelineView.Visible = page == PageActivity;

            if (page == PageUsb)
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
            else if (page == PageProcesses)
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
            else if (page == PageClipboard)
            {
                tableView.AccessibleName = "剪贴板历史列表";
                tableView.SetColumns(
                    new TableColumn { Header = "类型", Weight = 12f, MinWidth = 68, RightAlign = false, Sortable = false },
                    new TableColumn { Header = "内容预览", Weight = 56f, MinWidth = 180, RightAlign = false, Sortable = false },
                    new TableColumn { Header = "长度", Weight = 14f, MinWidth = 68, RightAlign = true, Sortable = false },
                    new TableColumn { Header = "时间", Weight = 18f, MinWidth = 76, RightAlign = true, Sortable = false }
                );
                tableView.SortColumn = -1;
            }

            LayoutShell();
            if (page == PageHome) overviewView.PlayEntrance();
            else if (page == PageHardware) hardwareView.PlayEntrance();
            else if (page == PageUsb || page == PageProcesses || page == PageClipboard || page == PageActivity) leftCardHost.TriggerPulse();
            Invalidate(new Rectangle(SidebarWidth, 0, Math.Max(0, Width - SidebarWidth), TopBarHeight + Math.Max(1, subBarRows) * SubBarHeight));
            RefreshRows(false);
        }

        private void RefreshRows(bool preserveScroll)
        {
            SyncSidebar();
            if (page == PageDaily) return;

            updatingRows = true;
            try
            {
                if (page == PageHome)
                {
                    List<ProcessSample> topProcs = activity == null
                        ? new List<ProcessSample>()
                        : activity.Processes.OrderByDescending(p => p.Cpu ?? -1).ThenByDescending(p => p.WorkingSet ?? 0).Take(8).ToList();

                    List<TimelineEntry> recent = BuildTimelineEntries(history.Take(7).ToList());
                    double netDown = hardware != null ? hardware.TotalDownloadBps : 0.0;
                    double netUp = hardware != null ? hardware.TotalUploadBps : 0.0;
                    overviewView.UpdateData(
                        activity,
                        usb,
                        topProcs,
                        recent,
                        cpuHistory.ToArray(),
                        diskReadHistory.ToArray(),
                        diskWriteHistory.ToArray(),
                        timeHistory.ToArray(),
                        netDown,
                        netUp,
                        memHistory.ToArray(),
                        netDownHistory.ToArray(),
                        sensors,
                        bluetooth,
                        alertPolicy,
                        gpuHistory.ToArray());
                }
                else if (page == PageHardware)
                {
                    UpdateHardwareView();
                }
                else if (page == PageUsb)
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

                    int sel = FindSelectedIndex(count, PageUsb);
                    if (sel >= 0) selectionKeys[PageUsb] = RowKey(sel);
                    tableView.SetData(count, sel, ProvideUsbCell, preserveScroll);
                }
                else if (page == PageProcesses)
                {
                    string term = processSearchQuery.Trim();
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

                    int sel = FindSelectedIndex(count, PageProcesses);
                    if (sel >= 0 && (userSelectedProcess || shownProcesses[sel].Cpu.HasValue))
                        selectionKeys[PageProcesses] = RowKey(sel);
                    else if (!userSelectedProcess && count > 0)
                        sel = 0;
                    tableView.SetData(count, sel, ProvideProcessCell, preserveScroll);
                }
                else if (page == PageClipboard)
                {
                    string term = clipboardSearchQuery.Trim();
                    shownClipboard = clipboardStore.GetEntries(clipboardFilter, term);
                    int count = shownClipboard.Count;

                    string cap;
                    if (clipboardStore.Count == 0)
                    {
                        cap = clipboardStore.Paused ? "已暂停剪贴板记录" : "暂无剪贴板记录";
                    }
                    else
                    {
                        cap = count + " 条剪贴板记录"
                            + (clipboardStore.Count != count ? "（全部 " + clipboardStore.Count + " 条）" : "")
                            + (clipboardStore.Paused ? " | 已暂停" : "");
                    }
                    string hint = string.IsNullOrEmpty(term) ? "全局面板 " + globalClipboard.PanelShortcut : "搜索筛选：" + term;
                    leftCardHost.SetCaption(cap, hint);
                    tableView.SetEmptyMessage(
                        clipboardStore.Count == 0 ? "剪贴板历史为空" : "没有匹配的剪贴板记录",
                        clipboardStore.Paused
                            ? "已暂停记录，关闭「暂停记录」开关即可恢复捕获"
                            : (clipboardStore.Count == 0 ? "复制任意文本、链接或路径将自动收录于此" : "尝试切换分类或清空搜索关键词"));

                    int sel = FindSelectedIndex(count, PageClipboard);
                    if (sel >= 0) selectionKeys[PageClipboard] = RowKey(sel);
                    tableView.SetData(count, sel, ProvideClipboardCell, preserveScroll);
                clipFilm.SetEntries(shownClipboard, sel);
                leftCardHost.SetStripVisible(count > 0);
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
                    timelineView.SetEntries(entries, selectionKeys[PageActivity], preserveScroll);
                    if (!string.IsNullOrEmpty(timelineView.SelectedId)) selectionKeys[PageActivity] = timelineView.SelectedId;
                    actScope.SetEntries(entries, timelineView.SelectedId);
                    leftCardHost.SetAltStripVisible(page == PageActivity && entries.Count > 0);
                }
            }
            finally
            {
                updatingRows = false;
            }

            if (page != PageHardware)
            {
                ShowDetails(!preserveScroll);
            }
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
            if (string.IsNullOrEmpty(key)) return null;
            if (usb != null && usb.Ports != null)
            {
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (string.Equals(usb.Ports[i].Key, key, StringComparison.OrdinalIgnoreCase))
                        return usb.Ports[i];
                }
            }
            if (bluetooth != null && bluetooth.Devices != null)
            {
                for (int i = 0; i < bluetooth.Devices.Count; i++)
                {
                    BluetoothPeripheralInfo bt = bluetooth.Devices[i];
                    if (bt != null && string.Equals(bt.Key, key, StringComparison.OrdinalIgnoreCase))
                        return bt.ToDisplayPort();
                }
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

        private static void ResolveClipboardCategoryColors(string category, out Color ink, out Color fill, out Color border)
        {
            if (string.Equals(category, "LINK", StringComparison.OrdinalIgnoreCase))
            {
                ink = Theme.Accent;
                fill = Theme.AccentFill;
                border = Theme.AccentBorder;
            }
            else if (string.Equals(category, "PATH", StringComparison.OrdinalIgnoreCase))
            {
                ink = Theme.Amber;
                fill = Theme.AmberFill;
                border = Theme.AmberBorder;
            }
            else if (string.Equals(category, "CODE", StringComparison.OrdinalIgnoreCase))
            {
                ink = Theme.Emerald;
                fill = Theme.EmeraldFill;
                border = Theme.EmeraldBorder;
            }
            else
            {
                ink = Theme.TextSecondary;
                fill = Theme.MutedFill;
                border = Theme.MutedBorder;
            }
        }

        private TableCellData ProvideClipboardCell(int row, int col)
        {
            ClipboardHistoryEntry entry = shownClipboard[row];
            switch (col)
            {
                case 0:
                    Color ink, fill, border;
                    ResolveClipboardCategoryColors(entry.Category, out ink, out fill, out border);
                    return new TableCellData
                    {
                        Kind = CellKind.Pill,
                        Text = entry.CategoryLabel ?? "文本",
                        Ink = ink,
                        Fill = fill,
                        Border = border
                    };
                case 1:
                    string previewText = entry.Pinned ? ("[置顶] " + (entry.Preview ?? "")) : (entry.Preview ?? "");
                    return new TableCellData
                    {
                        Kind = CellKind.Text,
                        Text = previewText,
                        Ink = entry.Pinned ? Theme.Accent : Theme.TextPrimary
                    };
                case 2:
                    return new TableCellData
                    {
                        Kind = CellKind.MonoText,
                        Text = entry.CharCount.ToString(CultureInfo.InvariantCulture) + " 字",
                        Ink = Theme.TextSecondary
                    };
                default:
                    return new TableCellData
                    {
                        Kind = CellKind.MonoText,
                        Text = entry.CapturedAt.ToString("HH:mm:ss"),
                        Ink = Theme.TextMuted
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
            if (page == PageUsb && index >= 0 && index < shownPorts.Count) return shownPorts[index].Key;
            if (page == PageProcesses && index >= 0 && index < shownProcesses.Count) return shownProcesses[index].Key;
            if (page == PageClipboard && index >= 0 && index < shownClipboard.Count) return shownClipboard[index].Id;
            if (page == PageActivity && index >= 0 && index < shownEvents.Count) return shownEvents[index].Id.ToString();
            return "";
        }

        private void ShowDetails(bool resetScroll)
        {
            if (page == PageHardware) return;

            var model = new InspectorModel();
            if (page == PageHome)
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
            else if (page == PageUsb)
            {
                int index = tableView.SelectedIndex;
                model.EmptyTitle = "USB 插口详情";
                model.EmptyBody = "读取到的插口会显示在左侧列表，选中一行即可查看控制器路径、设备实例与历史连接统计。";
                if (index >= 0 && index < shownPorts.Count)
                {
                    FillUsbInspector(model, shownPorts[index]);
                }
            }
            else if (page == PageProcesses)
            {
                int index = tableView.SelectedIndex;
                model.EmptyTitle = "进程详情";
                model.EmptyBody = "输入进程名称或 PID 可快速筛选列表，选中任意进程查看可执行路径与实时网络端点。";
                if (index >= 0 && index < shownProcesses.Count)
                {
                    BuildProcessInspectorModel(model, shownProcesses[index]);
                }
            }
            else if (page == PageClipboard)
            {
                int index = tableView.SelectedIndex;
                model.EmptyTitle = "剪贴板详情";
                model.EmptyBody = "选中左侧记录可查看完整内容、重新复制、置顶或删除。记录仅驻留本地内存，退出自动清空。";
                if (index >= 0 && index < shownClipboard.Count)
                {
                    BuildClipboardInspectorModel(model, shownClipboard[index]);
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

        private void BuildProcessInspectorModel(InspectorModel model, ProcessSample process)
        {
            if (imagePathKey != process.Key)
            {
                imagePathKey = process.Key;
                imagePath = ActivitySampler.ImagePath(process.Id, process.Started);
                imagePathExists = !string.IsNullOrEmpty(imagePath) && File.Exists(imagePath);
            }

            string resolvedPath = imagePath;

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

            if (imagePathExists && !string.IsNullOrEmpty(resolvedPath))
            {
                string targetPath = resolvedPath;
                model.Actions.Add(new InspectorAction
                {
                    Label = "打开所在目录",
                    Icon = IconKind.FolderOpen,
                    IsPrimary = false,
                    Callback = delegate
                    {
                        try
                        {
                            Process.Start("explorer.exe", "/select,\"" + targetPath + "\"");
                            ShowToastNotification("已在资源管理器中定位", IconKind.FolderOpen, false);
                        }
                        catch (Exception error)
                        {
                            ShowToastNotification("无法打开目录：" + error.Message, IconKind.Alert, true);
                        }
                    }
                });
            }

            model.Blocks.Add(new InspectorCopyBlock { Label = "程序映像路径", Content = resolvedPath ?? "不可用", IsMono = true });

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

        private void BuildClipboardInspectorModel(InspectorModel model, ClipboardHistoryEntry entry)
        {
            Color catInk, catFill, catBorder;
            ResolveClipboardCategoryColors(entry.Category, out catInk, out catFill, out catBorder);

            model.HeaderIcon = IconKind.Clipboard;
            model.HeaderTitle = entry.Pinned ? ("[置顶] " + (entry.CategoryLabel ?? "文本")) : (entry.CategoryLabel ?? "文本");
            model.HeaderSubtitle = entry.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss");
            model.BadgeText = entry.Pinned ? "已置顶" : (entry.CategoryLabel ?? "文本");
            model.BadgeInk = entry.Pinned ? Theme.Accent : catInk;
            model.BadgeFill = entry.Pinned ? Theme.AccentFill : catFill;
            model.BadgeBorder = entry.Pinned ? Theme.AccentBorder : catBorder;

            model.Specs.Add(new InspectorPair { Label = "类型", Value = entry.CategoryLabel ?? "文本", IsMono = false, ValueColor = catInk });
            model.Specs.Add(new InspectorPair { Label = "字符数", Value = entry.CharCount.ToString(CultureInfo.InvariantCulture) + " 字", IsMono = true });
            model.Specs.Add(new InspectorPair { Label = "捕获时间", Value = entry.CapturedAt.ToString("HH:mm:ss"), IsMono = true });
            model.Specs.Add(new InspectorPair { Label = "隐私策略", Value = "本地内存暂存 | 退出自动清空", IsMono = false, ValueColor = Theme.Emerald });

            string capturedId = entry.Id;
            string capturedText = entry.Text ?? "";
            bool wasPinned = entry.Pinned;

            model.Actions.Add(new InspectorAction
            {
                Label = "重新复制",
                Icon = IconKind.Copy,
                IsPrimary = true,
                Callback = delegate
                {
                    CopyClipboardEntry(capturedText);
                }
            });
            model.Actions.Add(new InspectorAction
            {
                Label = wasPinned ? "取消置顶" : "置顶",
                Icon = IconKind.Pin,
                IsPrimary = false,
                Callback = delegate
                {
                    if (clipboardStore.TogglePin(capturedId))
                    {
                        selectionKeys[PageClipboard] = capturedId;
                        RefreshRows(true);
                        ShowToastNotification(wasPinned ? "已取消置顶" : "已置顶该条记录", IconKind.Pin, false);
                    }
                }
            });
            model.Actions.Add(new InspectorAction
            {
                Label = "删除",
                Icon = IconKind.Clear,
                IsPrimary = false,
                Callback = delegate
                {
                    if (clipboardStore.Remove(capturedId))
                    {
                        if (selectionKeys[PageClipboard] == capturedId) selectionKeys[PageClipboard] = null;
                        SyncSidebar();
                        RefreshRows(true);
                        ShowToastNotification("已删除剪贴板记录", IconKind.Clear, false);
                    }
                }
            });

            bool useMonoBlock = string.Equals(entry.Category, "LINK", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Category, "PATH", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Category, "CODE", StringComparison.OrdinalIgnoreCase);
            model.Blocks.Add(new InspectorCopyBlock
            {
                Label = "完整文本内容",
                Content = capturedText,
                IsMono = useMonoBlock
            });
        }

        private void FillUsbInspector(InspectorModel model, UsbPort port)
        {
            if (port != null && port.IsBluetooth)
            {
                bool hasBat = port.BatteryPercent.HasValue;
                int batPct = hasBat ? Math.Max(0, Math.Min(100, port.BatteryPercent.Value)) : -1;
                bool isCrit = hasBat && batPct <= 10 && !port.IsCharging;
                bool isLow = hasBat && batPct <= 20 && !port.IsCharging;

                model.HeaderIcon = DeviceClassifier.Classify(port);
                model.HeaderTitle = string.IsNullOrEmpty(port.Device) ? "蓝牙外设" : port.Device;
                model.HeaderSubtitle = string.IsNullOrEmpty(port.ConnectionType) ? "蓝牙无线外设" : port.ConnectionType;
                model.BadgeText = hasBat
                    ? ((port.IsCharging ? "⚡ 充电 " : "电量 ") + batPct.ToString(CultureInfo.InvariantCulture) + "%")
                    : (port.Connected ? "已连接" : "未连接");

                if (!string.IsNullOrEmpty(port.DiagnosticHint))
                {
                    model.AlertText = port.DiagnosticHint;
                }

                Color btTone = isCrit ? Theme.Red : (isLow ? Theme.Amber : Theme.Emerald);
                model.BadgeInk = btTone;
                model.BadgeFill = Theme.WithAlpha(btTone, 26);
                model.BadgeBorder = Theme.WithAlpha(btTone, 70);

                model.Specs.Add(new InspectorPair
                {
                    Label = "连接协议",
                    Value = string.IsNullOrEmpty(port.ConnectionType) ? "蓝牙" : port.ConnectionType,
                    IsMono = false,
                    ValueColor = Theme.Accent
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "实时电量",
                    Value = hasBat ? (batPct.ToString(CultureInfo.InvariantCulture) + "%") : "设备未上报电量",
                    IsMono = hasBat,
                    ValueColor = hasBat ? btTone : Theme.TextMuted
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "充电状态",
                    Value = port.IsCharging ? "正在充电 ⚡" : (hasBat ? "电池供电中" : "—"),
                    IsMono = false,
                    ValueColor = port.IsCharging ? Theme.Emerald : Color.Empty
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "在线状态",
                    Value = port.Connected ? "已连接" : "未连接",
                    IsMono = false,
                    ValueColor = port.Connected ? Theme.Emerald : Theme.TextMuted
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "数据来源",
                    Value = "Windows 原生 PnP 电量属性 (零驱动)",
                    IsMono = false
                });
                model.Blocks.Add(new InspectorCopyBlock { Label = "蓝牙容器 ID", Content = string.IsNullOrEmpty(port.HardwareId) ? "—" : port.HardwareId, IsMono = true });
                model.Blocks.Add(new InspectorCopyBlock { Label = "设备实例 ID", Content = string.IsNullOrEmpty(port.InstanceId) ? "—" : port.InstanceId, IsMono = true });
                return;
            }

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

            UsbDeviceProfile prof = deviceProfiles.GetProfile(port);
            if (prof != null)
            {
                model.Specs.Add(new InspectorPair
                {
                    Label = "历史连接",
                    Value = prof.ConnectCount.ToString(CultureInfo.InvariantCulture) + " 次",
                    IsMono = true
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "累计在线",
                    Value = DeviceProfileStore.FormatDuration(prof.TotalConnectedSeconds),
                    IsMono = true
                });
                model.Specs.Add(new InspectorPair
                {
                    Label = "历史最高速率",
                    Value = string.IsNullOrEmpty(prof.BestSpeed) ? "—" : prof.BestSpeed,
                    IsMono = true
                });
            }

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
                if (displaySettingsSubscribed)
                {
                    try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch (Exception) { }
                    displaySettingsSubscribed = false;
                }
                if (_clipboardListening && IsHandleCreated)
                {
                    try
                    {
                        RemoveClipboardFormatListener(Handle);
                    }
                    catch (Exception) { }
                    _clipboardListening = false;
                }

                DisposeTaskbarBar();
                DisposeMiniHud();
                if (trayFlyout != null)
                {
                    try { trayFlyout.Dispose(); } catch (Exception) { }
                    trayFlyout = null;
                }
                if (alertPopup != null)
                {
                    try { alertPopup.Dispose(); } catch (Exception) { }
                    alertPopup = null;
                }
                if (hudButtonMenu != null)
                {
                    try { hudButtonMenu.Dispose(); } catch (Exception) { }
                    hudButtonMenu = null;
                }
                try { sensorSampler.Dispose(); } catch (Exception) { }

                if (drawerAnimator != null)
                {
                    AnimationScheduler.Unregister(drawerAnimator);
                    drawerAnimator.SnapClosed();
                }
                timer.Dispose();
                keepAwake.Changed -= UpdateAwakeStatus;
                keepAwake.Dispose();
                if (globalClipboard != null) globalClipboard.Dispose();
                dailyTracker.Dispose();
                deviceChangeTimer.Dispose();
                eventSaveTimer.Dispose();
                updateCheckTimer.Dispose();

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

        private void ToggleClickThroughMode()
        {
            hudDisplayConfig.WidgetClickThrough = !hudDisplayConfig.WidgetClickThrough;
            hudDisplayConfig.SaveToDisk();
            if (miniHud != null && !miniHud.IsDisposed) miniHud.SetDisplayOptions(hudDisplayConfig, alertPolicy);
            if (taskbarBar != null && !taskbarBar.IsDisposed) taskbarBar.UpdateConfig(hudDisplayConfig, alertPolicy);
            SyncDesktopWidgetToggleStates();
            string msg = hudDisplayConfig.WidgetClickThrough
                ? "已开启桌面监控鼠标穿透（按 Ctrl+Alt+L 或从托盘随时关闭）"
                : "已关闭桌面监控鼠标穿透（已恢复悬浮岛交互）";
            if (Visible && WindowState != FormWindowState.Minimized)
                ShowToastNotification(msg, IconKind.Check, false);
            else if (trayIcon != null && trayIcon.Visible)
                try { trayIcon.ShowBalloonTip(1800, "Kora 桌面监控", msg, ToolTipIcon.None); } catch (Exception) { }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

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

        private sealed class CardFramePanel : Panel, IAnimatable
        {
            private static int CaptionHeight { get { return Theme.S(36); } }
            private string _caption = "";
            private string _hint = "";
            private Control _childA;
            private Control _childB;
            private Control _strip;
            private bool _stripOn;
            private Control _alt;
            private bool _altOn;
            private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
            private readonly GridBeamField _gridBeam = new GridBeamField();
            private float _beamPaintAccum;
            private readonly EventHandler _themeHandler;

            public CardFramePanel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.CardSurface;
                AnimationScheduler.Register(this);
                _themeHandler = delegate
                {
                    BackColor = Theme.CardSurface;
                    LayoutChildren();
                    Invalidate();
                };
                Theme.ThemeChanged += _themeHandler;
            }

            public void TriggerPulse()
            {
                if (IsDisposed) return;
                _gridBeam.TriggerBurst(1.25f);
                AnimationScheduler.Wake();
                Invalidate(new Rectangle(0, 0, Width, CaptionHeight + Theme.S(4)));
            }

            public bool Advance(float dt)
            {
                if (!AnimationScheduler.CanAnimate(this)) return false;
                _gridBeam.Step(dt);
                bool sp = _spotlight.Step(dt);
                if (sp || _gridBeam.BurstStrength > 0.05f)
                {
                    _beamPaintAccum = 0f;
                    Invalidate(new Rectangle(0, 0, Width, CaptionHeight + Theme.S(4)));
                }
                else
                {
                    _beamPaintAccum += dt;
                    if (_beamPaintAccum >= 0.042f)
                    {
                        _beamPaintAccum = 0f;
                        Invalidate(new Rectangle(0, 0, Width, CaptionHeight + Theme.S(4)));
                    }
                }
                return true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                _spotlight.OnMove(e.Location);
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _spotlight.OnLeave();
                base.OnMouseLeave(e);
            }

            public void AddContentControls(Control a, Control b)
            {
                _childA = a;
                _childB = b;
                Controls.Add(a);
                Controls.Add(b);
                LayoutChildren();
            }

            public void SetStrip(Control strip)
            {
                _strip = strip;
                strip.Visible = false;
                Controls.Add(strip);
                strip.BringToFront();
                LayoutChildren();
            }

            public void SetStripVisible(bool on)
            {
                if (_strip == null || _stripOn == on) return;
                _stripOn = on;
                LayoutChildren();
            }

            public void SetAltStrip(Control strip)
            {
                _alt = strip;
                strip.Visible = false;
                Controls.Add(strip);
                strip.BringToFront();
                LayoutChildren();
            }

            public void SetAltStripVisible(bool on)
            {
                if (_alt == null || _altOn == on) return;
                _altOn = on;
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
                if (_strip != null)
                {
                    int stripH = Theme.S(132);
                    if (_stripOn && Height - CaptionHeight > stripH + Theme.S(170))
                    {
                        _strip.Bounds = new Rectangle(Theme.S(10), CaptionHeight + Theme.S(2), Math.Max(40, Width - Theme.S(20)), stripH);
                        _strip.Visible = true;
                        int dy = stripH + Theme.S(10);
                        contentBounds = new Rectangle(contentBounds.X, contentBounds.Y + dy, contentBounds.Width, Math.Max(40, contentBounds.Height - dy));
                    }
                    else _strip.Visible = false;
                }
                if (_alt != null)
                {
                    int altH = Theme.S(126);
                    if (_altOn && Height - CaptionHeight > altH + Theme.S(170))
                    {
                        _alt.Bounds = new Rectangle(Theme.S(10), contentBounds.Y + Theme.S(2), Math.Max(40, Width - Theme.S(20)), altH);
                        _alt.Visible = true;
                        int ady = altH + Theme.S(10);
                        contentBounds = new Rectangle(contentBounds.X, contentBounds.Y + ady, contentBounds.Width, Math.Max(40, contentBounds.Height - ady));
                    }
                    else _alt.Visible = false;
                }
                if (_childA != null) _childA.Bounds = contentBounds;
                if (_childB != null) _childB.Bounds = contentBounds;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                // Kora creative v9: chamfer corners show the parent canvas, not the card color
                using (var cornerBg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(cornerBg, ClientRectangle);
                LatticeChrome.DrawLatticeCard(g, ClientRectangle, Theme.CardSurface, Theme.Hairline,
                    _spotlight, Theme.Accent, false, true, 4f);

                using (var pen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(pen, 1, CaptionHeight - 1, Width - 2, CaptionHeight - 1);
                }
                _gridBeam.DrawBeamsOnLines(g, new RectangleF(0f, CaptionHeight - Theme.Sf(6f), Width, Theme.Sf(12f)),
                    new float[] { CaptionHeight - 1f }, null, Theme.IsDark ? 0.85f : 0.65f);

                int padX = Theme.S(16);
                int hintW = string.IsNullOrEmpty(_hint) ? 0
                    : TextRenderer.MeasureText(_hint, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(12);

                var capRect = new Rectangle(padX, 0, Math.Max(Theme.S(40), Width - padX * 2 - hintW), CaptionHeight - 1);
                // Kora creative v9: caption reads as a chamfered section tab when it fits
                int capTw = string.IsNullOrEmpty(_caption) ? 0 : TextRenderer.MeasureText(g, _caption, Theme.FontCardTitle, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                // Kora creative v9: "main | extra | warning" captions become a section tab plus readout chips;
                // signal orange marks only the chip that carries a warning count
                string[] capParts = _caption.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries);
                int mainTw = capParts.Length < 2 ? 0 : TextRenderer.MeasureText(g, capParts[0], Theme.FontCardTitle, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                int chipGap = Theme.S(6), chipPad = Theme.S(8), chipH = Theme.S(20);
                int[] chipW = new int[Math.Max(0, capParts.Length - 1)];
                int chipsW = 0;
                for (int ci = 1; ci < capParts.Length; ci++)
                {
                    chipW[ci - 1] = TextRenderer.MeasureText(capParts[ci], Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + chipPad * 2;
                    chipsW += chipW[ci - 1] + chipGap;
                }
                if (mainTw > 0 && mainTw + Theme.S(29) + chipsW <= capRect.Width)
                {
                    int tabY = (CaptionHeight - 1 - chipH) / 2;
                    KoraChrome.DrawSectionTab(g, padX, tabY, capParts[0]);
                    float chipX = padX + mainTw + Theme.S(29) + chipGap;
                    for (int ci = 1; ci < capParts.Length; ci++)
                    {
                        bool warn = capParts[ci].Contains("告警");
                        var chipRect = new RectangleF(chipX, tabY, chipW[ci - 1], chipH);
                        Theme.DrawBadge(g, chipRect, capParts[ci], Theme.FontMicro,
                            warn ? Theme.SignalSoft : Theme.Well,
                            warn ? Theme.WithAlpha(Theme.Signal, 120) : Theme.Hairline,
                            warn ? Theme.Signal : Theme.TextSecondary);
                        chipX += chipW[ci - 1] + chipGap;
                    }
                }
                else if (capTw > 0 && capTw + Theme.S(29) <= capRect.Width)
                    KoraChrome.DrawSectionTab(g, padX, (CaptionHeight - 1 - Theme.S(20)) / 2, _caption);
                else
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
                if (disposing)
                {
                    AnimationScheduler.Unregister(this);
                    Theme.ThemeChanged -= _themeHandler;
                }
                base.Dispose(disposing);
            }
        }
    }
}
