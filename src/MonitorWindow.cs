using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class MonitorWindow : Form
    {
        private static readonly Color Canvas = Color.FromArgb(20, 29, 40);
        private static readonly Color Surface = Color.FromArgb(27, 39, 53);
        private static readonly Color Rule = Color.FromArgb(49, 67, 84);
        private static readonly Color Ink = Color.FromArgb(233, 244, 250);
        private static readonly Color Muted = Color.FromArgb(170, 192, 207);
        private static readonly Color Accent = Color.FromArgb(125, 224, 229);
        private static readonly Color Warning = Color.FromArgb(255, 184, 136);

        private readonly Timer timer = new Timer { Interval = 1500 };
        private readonly Label status = LabelText("等待采集", 9, Muted);
        private readonly Label cpuValue = LabelText("—", 18, Ink);
        private readonly Label memoryValue = LabelText("—", 18, Ink);
        private readonly Label diskValue = LabelText("—", 13, Ink);
        private readonly Label socketsValue = LabelText("—", 18, Ink);
        private readonly Label detailTitle = LabelText("USB 插口详情", 12, Ink);
        private readonly Label tableCaption = LabelText("正在读取设备…", 9, Muted);
        private readonly Button pauseButton = ActionButton("暂停");
        private readonly TextBox query = new TextBox();
        private readonly Label queryLabel = LabelText("搜索进程", 9, Muted);
        private readonly CheckBox connectedOnly = new CheckBox { Text = "仅显示已连接", AutoSize = true };
        private readonly DataGridView table = new DataGridView();
        private readonly TextBox detail = new TextBox();
        private readonly Button[] pageButtons = { ActionButton("USB 插口"), ActionButton("后台进程"), ActionButton("活动记录") };
        private readonly Panel tools = new Panel();
        private readonly List<ActivityEvent> history = new List<ActivityEvent>();
        private ActivitySampler sampler = new ActivitySampler();
        private ActivitySnapshot activity;
        private UsbSnapshot usb;
        private List<UsbPort> shownPorts = new List<UsbPort>();
        private List<ProcessSample> shownProcesses = new List<ProcessSample>();
        private List<ActivityEvent> shownEvents = new List<ActivityEvent>();
        private Dictionary<string, UsbPort> oldUsb;
        private Dictionary<int, ProcessSample> oldProcesses;
        private readonly string[] selectionKeys = new string[3];
        private string imagePathKey, imagePath;
        private string activityError, usbError;
        private int page, sortColumn = 2, revision;
        private bool sortDescending = true, updatingRows, running, paused, usbDirty = true;
        private DateTime nextUsbScan;

        public MonitorWindow()
        {
            Text = "电脑活动监控";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1190, 740);
            MinimumSize = new Size(900, 560);
            BackColor = Canvas;
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 9);
            AutoScaleMode = AutoScaleMode.Dpi;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 12),
                ColumnCount = 1, RowCount = 4, BackColor = Canvas };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = LabelText("电脑活动监控", 21, Ink);
            title.AccessibleName = "电脑活动监控";
            header.Controls.Add(title, 0, 0);
            header.Controls.Add(status, 0, 1);
            var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 2, 0, 0), Margin = Padding.Empty };
            var refresh = ActionButton("立即刷新");
            refresh.Click += async (sender, e) =>
            {
                usbDirty = true;
                await Tick(true);
            };
            pauseButton.Click += async (sender, e) =>
            {
                SetPaused(!paused);
                if (!paused) await Tick();
            };
            controls.Controls.Add(pauseButton);
            controls.Controls.Add(refresh);
            header.Controls.Add(controls, 1, 0);
            header.SetRowSpan(controls, 2);
            root.Controls.Add(header, 0, 0);

            var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
                BackColor = Rule, Padding = new Padding(1), Margin = new Padding(0, 4, 0, 3) };
            foreach (int width in new[] { 21, 21, 33, 25 }) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
            metrics.Controls.Add(Meter("CPU", cpuValue), 0, 0);
            metrics.Controls.Add(Meter("内存", memoryValue), 1, 0);
            metrics.Controls.Add(Meter("整机磁盘吞吐  读 / 写", diskValue), 2, 0);
            metrics.Controls.Add(Meter("TCP / UDP 端点", socketsValue), 3, 0);
            root.Controls.Add(metrics, 0, 1);

            var nav = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 3) };
            var tabs = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false,
                Margin = Padding.Empty, Padding = new Padding(0, 3, 0, 0) };
            for (int i = 0; i < pageButtons.Length; i++)
            {
                int index = i;
                pageButtons[i].Width = 99;
                pageButtons[i].Click += (sender, e) => SwitchPage(index);
                tabs.Controls.Add(pageButtons[i]);
            }
            tools.Dock = DockStyle.Right;
            tools.Width = 248;
            query.BackColor = Surface;
            query.ForeColor = Ink;
            query.BorderStyle = BorderStyle.FixedSingle;
            queryLabel.Dock = DockStyle.None;
            queryLabel.Bounds = new Rectangle(0, 10, 70, 23);
            query.Location = new Point(70, 8);
            query.Width = tools.Width - 70;
            query.AccessibleName = "搜索进程名称或 PID";
            query.TextChanged += (sender, e) => RefreshRows();
            connectedOnly.Location = new Point(125, 12);
            connectedOnly.CheckedChanged += (sender, e) => RefreshRows();
            tools.Controls.Add(connectedOnly);
            tools.Controls.Add(queryLabel);
            tools.Controls.Add(query);
            nav.Controls.Add(tools);
            nav.Controls.Add(tabs);
            root.Controls.Add(nav, 0, 2);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
                BackColor = Rule, Padding = new Padding(1) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 315));
            var listArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                BackColor = Surface, Margin = new Padding(0, 0, 1, 0) };
            listArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            listArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tableCaption.Padding = new Padding(11, 7, 5, 0);
            listArea.Controls.Add(tableCaption, 0, 0);
            listArea.Controls.Add(table, 0, 1);
            ConfigureGrid();
            body.Controls.Add(listArea, 0, 0);
            var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                BackColor = Surface, Margin = Padding.Empty, Padding = new Padding(15, 10, 15, 12) };
            details.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            details.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            details.Controls.Add(detailTitle, 0, 0);
            detail.Dock = DockStyle.Fill;
            detail.Multiline = true;
            detail.ReadOnly = true;
            detail.BorderStyle = BorderStyle.None;
            detail.BackColor = Surface;
            detail.ForeColor = Muted;
            detail.Font = new Font("Microsoft YaHei UI", 9.5f);
            detail.ScrollBars = ScrollBars.Vertical;
            detail.AccessibleName = "选中项详情";
            details.Controls.Add(detail, 0, 1);
            body.Controls.Add(details, 1, 0);
            root.Controls.Add(body, 0, 3);

            SwitchPage(0);
            timer.Tick += async (sender, e) => await Tick();
            Shown += async (sender, e) => { timer.Start(); await Tick(); };
            FormClosed += (sender, e) => timer.Dispose();
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == 0x0219) usbDirty = true;
        }

        private void SetPaused(bool value)
        {
            paused = value;
            revision++;
            if (!paused)
            {
                sampler = new ActivitySampler();
                usbDirty = true;
            }
            oldProcesses = null;
            oldUsb = null;
            pauseButton.Text = paused ? "继续" : "暂停";
            if (paused) timer.Stop();
            else timer.Start();
            ShowStatus();
        }

        private async Task Tick(bool force = false)
        {
            if ((paused && !force) || running || IsDisposed) return;
            int sampleRevision = revision;
            running = true;
            bool scanUsb = usbDirty || DateTime.UtcNow >= nextUsbScan;
            if (scanUsb) usbDirty = false;
            Task<ActivitySnapshot> activityJob = Task.Run(() => sampler.Capture());
            Task<UsbSnapshot> usbJob = scanUsb ? Task.Run(() => UsbSampler.Capture()) : null;
            try
            {
                try
                {
                    var sample = await activityJob;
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
                        var sample = await usbJob;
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
                    RefreshRows();
                    ShowStatus();
                }
            }
            finally { running = false; }
        }

        private void UpdateActivity(ActivitySnapshot sample)
        {
            var current = sample.Processes.ToDictionary(process => process.Id);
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
            cpuValue.Text = Percent(sample.Cpu);
            memoryValue.Text = Percent(sample.Memory);
            diskValue.Text = Rate(sample.DiskRead) + "  /  " + Rate(sample.DiskWrite);
            socketsValue.Text = sample.NetworkTables == 0 ? "—" : sample.SocketCount.ToString();
        }

        private static bool Replaced(ProcessSample old, ProcessSample current)
        {
            return old.Started != 0 && current.Started != 0 && old.Started != current.Started;
        }

        private void UpdateUsb(UsbSnapshot sample)
        {
            var current = sample.Ports.Where(port => port.Connected).ToDictionary(port => port.Key, StringComparer.OrdinalIgnoreCase);
            if (oldUsb != null && usb.UsedFallback == sample.UsedFallback)
            {
                var readable = new HashSet<string>(sample.Ports.Select(port => port.Key), StringComparer.OrdinalIgnoreCase);
                bool complete = sample.UsedFallback || sample.UnreadableHubs + sample.UnreadablePorts == 0;
                DateTime time = DateTime.Now;
                foreach (UsbPort previous in oldUsb.Values)
                {
                    UsbPort now;
                    if (current.TryGetValue(previous.Key, out now) ? UsbChanged(previous, now) : complete || readable.Contains(previous.Key))
                        AddEvent(time, "USB 拔出", previous.Device, PortLabel(previous));
                }
                foreach (UsbPort now in current.Values)
                {
                    UsbPort previous;
                    if (!oldUsb.TryGetValue(now.Key, out previous) || UsbChanged(previous, now))
                        AddEvent(time, "USB 插入", now.Device, PortLabel(now));
                }
            }
            oldUsb = current;
            usb = sample;
        }

        private static bool UsbChanged(UsbPort old, UsbPort current)
        {
            if (old.InstanceId != null && current.InstanceId != null) return old.InstanceId != current.InstanceId;
            return old.HardwareId != null && current.HardwareId != null && old.HardwareId != current.HardwareId;
        }

        private void AddEvent(DateTime time, string kind, string subject, string where)
        {
            history.Insert(0, new ActivityEvent { Time = time, Kind = kind, Subject = subject, Where = where });
            if (history.Count > 500) history.RemoveAt(history.Count - 1);
        }

        private void ShowStatus()
        {
            status.ForeColor = paused || activityError != null || usbError != null ? Warning : Accent;
            string time = activity == null ? "" : "   最后刷新 " + activity.CapturedAt.ToString("HH:mm:ss");
            status.Text = paused ? "● 已暂停" + time : (activityError ?? usbError ?? (activity == null ? "● 等待采集" : "● 实时监控")) + time;
        }

        private void SwitchPage(int value)
        {
            page = value;
            query.Visible = page == 1;
            queryLabel.Visible = page == 1;
            connectedOnly.Visible = page == 0;
            foreach (Button button in pageButtons)
            {
                bool selected = button == pageButtons[page];
                button.BackColor = selected ? Accent : Surface;
                button.ForeColor = selected ? Canvas : Ink;
            }
            string[] headings = page == 0 ? new[] { "集线器", "端口", "设备", "状态", "速率" }
                : page == 1 ? new[] { "进程", "PID", "CPU", "内存", "读取 I/O", "写入 I/O", "联网" }
                : new[] { "时间", "事件", "设备 / 进程", "来源" };
            float[] weights = page == 0 ? new[] { 27f, 7f, 31f, 13f, 22f }
                : page == 1 ? new[] { 27f, 10f, 10f, 13f, 15f, 15f, 10f }
                : new[] { 15f, 17f, 36f, 32f };
            updatingRows = true;
            table.RowCount = 0;
            table.Columns.Clear();
            for (int i = 0; i < headings.Length; i++) table.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = headings[i], FillWeight = weights[i], MinimumWidth = i == 1 && page == 0 ? 30 : 47,
                SortMode = page == 1 ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable
            });
            updatingRows = false;
            RefreshRows();
        }

        private void RefreshRows()
        {
            if (updatingRows || table.Columns.Count == 0) return;
            int oldTop = table.FirstDisplayedScrollingRowIndex;
            int count;
            if (page == 0)
            {
                shownPorts = usb == null ? new List<UsbPort>() : usb.Ports.Where(port => !connectedOnly.Checked || port.Connected).ToList();
                count = shownPorts.Count;
                tableCaption.Text = usb == null ? (usbError ?? "正在读取 USB 插口…") : usb.UsedFallback
                    ? "PnP 设备列表，当前仅能读取已连接设备"
                    : usb.Ports.Count(port => port.Connected) + " 个已连接 / " + usb.Ports.Count + " 个可读端口"
                        + (usb.UnreadableHubs + usb.UnreadablePorts > 0 ? "   部分集线器或端口不可读" : "");
            }
            else if (page == 1)
            {
                string term = query.Text.Trim();
                var matches = activity == null ? Enumerable.Empty<ProcessSample>() : activity.Processes.Where(process =>
                    process.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 || process.Id.ToString().Contains(term));
                shownProcesses = sortDescending ? matches.OrderByDescending(ProcessSortValue).ThenBy(process => process.Id).ToList()
                    : matches.OrderBy(ProcessSortValue).ThenBy(process => process.Id).ToList();
                count = shownProcesses.Count;
                tableCaption.Text = activity == null ? "正在读取进程…" : count + " 个进程"
                    + (activity.NetworkTables < 4 ? "   部分网络端点不可读" : "");
                for (int i = 0; i < table.Columns.Count; i++) table.Columns[i].HeaderCell.SortGlyphDirection = i != sortColumn
                    ? SortOrder.None : (sortDescending ? SortOrder.Descending : SortOrder.Ascending);
            }
            else
            {
                shownEvents = history.ToList();
                count = shownEvents.Count;
                tableCaption.Text = count == 0 ? "暂无活动。插拔 USB 设备或打开应用时会在这里显示。"
                    : "本次运行记录  /  " + count + " 条";
            }
            updatingRows = true;
            try
            {
                table.RowCount = count;
                int selected = -1;
                for (int i = 0; i < count; i++) if (RowKey(i) == selectionKeys[page]) { selected = i; break; }
                if (selected < 0) selected = count == 0 ? -1 : 0;
                if (selected >= 0)
                {
                    table.CurrentCell = table.Rows[selected].Cells[0];
                    table.Rows[selected].Selected = true;
                    if (oldTop >= 0 && oldTop < count) table.FirstDisplayedScrollingRowIndex = oldTop;
                    selectionKeys[page] = RowKey(selected);
                }
                table.Invalidate();
            }
            finally { updatingRows = false; }
            ShowDetails();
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
            if (page == 0) return shownPorts[index].Key;
            if (page == 1) return shownProcesses[index].Key;
            return shownEvents[index].Id.ToString();
        }

        private void ConfigureGrid()
        {
            table.Dock = DockStyle.Fill;
            table.Margin = Padding.Empty;
            table.BackgroundColor = Canvas;
            table.BorderStyle = BorderStyle.None;
            table.GridColor = Rule;
            table.RowHeadersVisible = false;
            table.ReadOnly = true;
            table.MultiSelect = false;
            table.AllowUserToAddRows = false;
            table.AllowUserToDeleteRows = false;
            table.AllowUserToResizeRows = false;
            table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            table.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            table.ColumnHeadersHeight = 32;
            table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            table.EnableHeadersVisualStyles = false;
            table.RowTemplate.Height = 32;
            table.DefaultCellStyle.BackColor = Canvas;
            table.DefaultCellStyle.ForeColor = Ink;
            table.DefaultCellStyle.SelectionBackColor = Color.FromArgb(46, 74, 92);
            table.DefaultCellStyle.SelectionForeColor = Color.White;
            table.DefaultCellStyle.Padding = new Padding(5, 0, 3, 0);
            table.ColumnHeadersDefaultCellStyle.BackColor = Surface;
            table.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            table.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(24, 34, 46);
            table.VirtualMode = true;
            table.AccessibleName = "监控数据";
            table.CellValueNeeded += ReadCell;
            table.SelectionChanged += (sender, e) =>
            {
                if (updatingRows || table.CurrentCell == null) return;
                selectionKeys[page] = RowKey(table.CurrentCell.RowIndex);
                ShowDetails();
            };
            table.ColumnHeaderMouseClick += (sender, e) =>
            {
                if (page != 1) return;
                sortDescending = sortColumn == e.ColumnIndex ? !sortDescending : e.ColumnIndex != 0;
                sortColumn = e.ColumnIndex;
                RefreshRows();
            };
        }

        private void ReadCell(object sender, DataGridViewCellValueEventArgs e)
        {
            if (page == 0 && e.RowIndex < shownPorts.Count)
            {
                UsbPort port = shownPorts[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = port.Hub; break;
                    case 1: e.Value = port.Number == 0 ? "—" : port.Number.ToString(); break;
                    case 2: e.Value = port.Device ?? "—"; break;
                    case 3: e.Value = port.Status; break;
                    case 4: e.Value = port.Speed ?? "—"; break;
                }
            }
            else if (page == 1 && e.RowIndex < shownProcesses.Count)
            {
                ProcessSample process = shownProcesses[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = process.Name; break;
                    case 1: e.Value = process.Id; break;
                    case 2: e.Value = Percent(process.Cpu); break;
                    case 3: e.Value = Bytes(process.WorkingSet); break;
                    case 4: e.Value = Rate(process.ReadRate); break;
                    case 5: e.Value = Rate(process.WriteRate); break;
                    case 6: e.Value = activity.NetworkTables == 0 ? "—" : process.Connections.Count.ToString(); break;
                }
            }
            else if (page == 2 && e.RowIndex < shownEvents.Count)
            {
                ActivityEvent item = shownEvents[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = item.Time.ToString("HH:mm:ss"); break;
                    case 1: e.Value = item.Kind; break;
                    case 2: e.Value = item.Subject; break;
                    case 3: e.Value = item.Where; break;
                }
            }
        }

        private void ShowDetails()
        {
            int index = table.CurrentCell == null ? -1 : table.CurrentCell.RowIndex;
            string text;
            if (page == 0)
            {
                detailTitle.Text = "USB 插口详情";
                if (index < 0) text = "读取到的插口会显示在左侧。";
                else
                {
                    UsbPort port = shownPorts[index];
                    text = PortLabel(port) + "\n\n状态    " + port.Status + "\n设备    " + (port.Device ?? "—")
                        + "\n速率    " + (port.Speed ?? "—") + "\nVID:PID    " + (port.HardwareId ?? "—")
                        + "\n\nWindows 连接路径\n" + (port.Location ?? "—")
                        + "\n\n设备实例\n" + (port.InstanceId ?? "—");
                }
            }
            else if (page == 1)
            {
                detailTitle.Text = "进程详情";
                if (index < 0) text = "输入进程名或 PID 可筛选列表。";
                else
                {
                    ProcessSample process = shownProcesses[index];
                    if (imagePathKey != process.Key)
                    {
                        imagePathKey = process.Key;
                        imagePath = ActivitySampler.ImagePath(process.Id, process.Started);
                    }
                    text = process.Name + "   PID " + process.Id + "\n\n程序路径\n" + (imagePath ?? "不可用") + "\n\n网络端点";
                    var report = new StringBuilder(text);
                    if (process.Connections.Count == 0) report.Append(activity.NetworkTables == 4 ? "\n无" : "\n无可读数据");
                    foreach (Connection connection in process.Connections)
                    {
                        report.Append("\n\n").Append(connection.Protocol).Append("  ").Append(connection.State)
                            .Append("\n本地  ").Append(connection.Local);
                        if (connection.Remote != "—") report.Append("\n远端  ").Append(connection.Remote);
                    }
                    text = report.ToString();
                }
            }
            else
            {
                detailTitle.Text = "事件详情";
                if (index < 0) text = "活动记录包含运行期间观察到的 USB 插拔、进程启动和进程退出。";
                else
                {
                    ActivityEvent item = shownEvents[index];
                    text = item.Kind + "\n\n" + item.Subject + "\n" + item.Where + "\n\n检测时间\n" + item.Time.ToString("yyyy-MM-dd HH:mm:ss");
                }
            }
            text = text.Replace("\n", Environment.NewLine);
            if (detail.Text != text) detail.Text = text;
        }

        private static string PortLabel(UsbPort port) { return port.Hub + (port.Number == 0 ? "" : "  /  插口 " + port.Number); }
        private static string Percent(double? value) { return value.HasValue ? value.Value.ToString("0.0") + "%" : "—"; }
        private static string Rate(double? value) { return value.HasValue ? Bytes(value) + "/s" : "—"; }

        private static string Bytes(double? value)
        {
            if (!value.HasValue) return "—";
            double amount = value.Value;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int unit = 0;
            while (amount >= 1024 && unit < units.Length - 1) { amount /= 1024; unit++; }
            return amount.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
        }

        private static Label LabelText(string text, float size, Color color)
        {
            return new Label { Text = text, Font = new Font("Microsoft YaHei UI", size), ForeColor = color,
                Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true };
        }

        private static Control Meter(string name, Label value)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Surface, ColumnCount = 1, RowCount = 2,
                Margin = new Padding(0, 0, 1, 0), Padding = new Padding(13, 6, 8, 4) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(LabelText(name, 8.5f, Muted), 0, 0);
            layout.Controls.Add(value, 0, 1);
            return layout;
        }

        private static Button ActionButton(string text)
        {
            var button = new Button { Text = text, Size = new Size(94, 33), Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = Ink, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderColor = Rule;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(67, 101, 120);
            return button;
        }

        private sealed class ActivityEvent
        {
            public readonly Guid Id = Guid.NewGuid();
            public DateTime Time;
            public string Kind, Subject, Where;
        }
    }
}
