using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Argus-inspired Tray Telemetry Flyout Card styled natively in Kora's Warm Paper Light
    /// and Obsidian Dark design system:
    ///   - Header: Kora brand mark, version, live/paused pill, 1-click Edge Auto-Hide chip
    ///   - 2x2 live area-sparkline cards: CPU, Memory, GPU, Network
    ///   - Top 3 CPU processes (clickable -> jumps to Processes page)
    ///   - Dynamic Bluetooth peripheral battery strip (when wireless devices are connected)
    ///   - Action footer: [打开 Kora] + Pause/Resume, Settings, More Menu (...), Exit
    /// </summary>
    internal sealed class TrayMonitorFlyoutForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        private sealed class TopProcessRow
        {
            public string Key;
            public string Name;
            public double CpuPercent;
            public Rectangle Bounds;
        }

        private MonitorTelemetryFrame _frame;
        private HudDisplayConfig _displayConfig;
        private AlertPolicy _alertPolicy;
        private readonly List<TopProcessRow> _topProcs = new List<TopProcessRow>();
        private readonly List<BluetoothPeripheralInfo> _btBatteries = new List<BluetoothPeripheralInfo>();

        private Rectangle _edgeChipRect;
        private Rectangle _openBtnRect;
        private Rectangle _pauseBtnRect;
        private Rectangle _cfgBtnRect;
        private Rectangle _moreBtnRect;
        private Rectangle _exitBtnRect;

        private bool _hoverEdgeChip;
        private bool _hoverOpenBtn;
        private bool _hoverPauseBtn;
        private bool _hoverCfgBtn;
        private bool _hoverMoreBtn;
        private bool _hoverExitBtn;
        private int _hoverProcIdx = -1;

        private bool _suppressDeactivateClose;
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly ToolTip _tip = new ToolTip { InitialDelay = 250, ReshowDelay = 120, AutoPopDelay = 5000 };
        private string _lastTip = "";

        public event EventHandler OpenMainRequested;
        public event EventHandler TogglePauseRequested;
        public event EventHandler OpenConfigRequested;
        public event EventHandler ToggleEdgeAutoHideRequested;
        public event EventHandler<Point> OpenMoreMenuRequested;
        public event EventHandler<string> InspectProcessRequested;
        public event EventHandler ExitAppRequested;

        public bool WasJustDismissedByDeactivate
        {
            get { return (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 280; }
        }

        public TrayMonitorFlyoutForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            Text = BrandAsset.AppName + " 托盘速览";
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            Size = ComputeTargetSize(false);
        }

        private Size ComputeTargetSize(bool hasBtRow)
        {
            return Theme.SSize(356, hasBtRow ? 488 : 454);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmChrome();
        }

        private void ApplyDwmChrome()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                int dark = Theme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                Color b = KoraContextMenuStrip.GetMenuBorderColor();
                int colorRef = b.R | (b.G << 8) | (b.B << 16);
                DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
            }
            catch (Exception) { }

            if (!KoraContextMenuStrip.IsWindows11OrNewer() && Width > 12 && Height > 12)
            {
                try
                {
                    using (GraphicsPath gp = Theme.CreateRoundedRect(new RectangleF(0f, 0f, Width, Height), Theme.Sf(10f)))
                    {
                        Region prev = Region;
                        Region = new Region(gp);
                        if (prev != null) prev.Dispose();
                    }
                }
                catch (Exception) { }
            }
        }

        public void SetSuppressDeactivate(bool suppress)
        {
            _suppressDeactivateClose = suppress;
        }

        public void UpdateData(
            MonitorTelemetryFrame frame,
            IList<ProcessSample> processes,
            HudDisplayConfig displayConfig,
            AlertPolicy alertPolicy)
        {
            _frame = frame;
            _displayConfig = displayConfig;
            _alertPolicy = alertPolicy;

            _topProcs.Clear();
            if (processes != null && processes.Count > 0)
            {
                var copy = new List<ProcessSample>(processes.Count);
                for (int i = 0; i < processes.Count; i++)
                {
                    if (processes[i] != null && !string.IsNullOrEmpty(processes[i].Name))
                        copy.Add(processes[i]);
                }
                copy.Sort(delegate(ProcessSample a, ProcessSample b)
                {
                    double ca = a.Cpu.HasValue ? a.Cpu.Value : 0.0;
                    double cb = b.Cpu.HasValue ? b.Cpu.Value : 0.0;
                    return cb.CompareTo(ca);
                });
                int take = Math.Min(3, copy.Count);
                for (int i = 0; i < take; i++)
                {
                    ProcessSample p = copy[i];
                    _topProcs.Add(new TopProcessRow
                    {
                        Key = p.Key,
                        Name = p.Name,
                        CpuPercent = p.Cpu.HasValue ? Math.Max(0.0, p.Cpu.Value) : 0.0
                    });
                }
            }

            _btBatteries.Clear();
            if (frame != null && frame.Bluetooth != null && frame.Bluetooth.Devices != null)
            {
                for (int i = 0; i < frame.Bluetooth.Devices.Count && _btBatteries.Count < 3; i++)
                {
                    BluetoothPeripheralInfo bt = frame.Bluetooth.Devices[i];
                    if (bt != null && bt.IsConnected && bt.BatteryPercent.HasValue)
                        _btBatteries.Add(bt);
                }
            }

            Size target = ComputeTargetSize(_btBatteries.Count > 0);
            if (Size != target)
            {
                int bottomAnchor = Bottom;
                Size = target;
                if (Visible)
                {
                    Screen scr = Screen.FromRectangle(Bounds);
                    Rectangle wa = scr != null ? scr.WorkingArea : Screen.PrimaryScreen.WorkingArea;
                    int nextY = Math.Max(wa.Top + Theme.S(8), Math.Min(wa.Bottom - Height - Theme.S(8), bottomAnchor - Height));
                    Top = nextY;
                }
            }
            RebuildHitRects();
            if (Visible) Invalidate();
        }

        public void ShowNearAnchor(Point anchorScreenPt)
        {
            if (IsDisposed) return;
            Size target = ComputeTargetSize(_btBatteries.Count > 0);
            if (Size != target) Size = target;

            Screen scr = Screen.FromPoint(anchorScreenPt);
            if (scr == null) scr = Screen.PrimaryScreen;
            Rectangle wa = scr != null ? scr.WorkingArea : new Rectangle(0, 0, 1920, 1080);

            int pad = Theme.S(10);
            int x = anchorScreenPt.X - Width / 2;
            int y = anchorScreenPt.Y - Height - Theme.S(14);
            if (y < wa.Top + pad) y = anchorScreenPt.Y + Theme.S(14);

            x = Math.Max(wa.Left + pad, Math.Min(wa.Right - Width - pad, x));
            y = Math.Max(wa.Top + pad, Math.Min(wa.Bottom - Height - pad, y));

            Location = new Point(x, y);
            BackColor = GetSurfaceBg();
            RebuildHitRects();
            ApplyDwmChrome();

            if (!Visible) Show();
            SetForegroundWindow(Handle);
            Activate();
            Invalidate();
        }

        private void RebuildHitRects()
        {
            int pad = Theme.S(16);
            int headerH = Theme.S(54);
            int chipW = Theme.S(76);
            int chipH = Theme.S(24);
            _edgeChipRect = new Rectangle(Width - pad - chipW, (headerH - chipH) / 2, chipW, chipH);

            int footerH = Theme.S(54);
            int footerTop = Height - footerH;
            int btnH = Theme.S(32);
            int btnY = footerTop + (footerH - btnH) / 2;
            int iconBtnS = Theme.S(32);
            int gap = Theme.S(6);

            _openBtnRect = new Rectangle(pad, btnY, Theme.S(118), btnH);

            int rx = Width - pad;
            _exitBtnRect = new Rectangle(rx - iconBtnS, btnY, iconBtnS, iconBtnS); rx -= iconBtnS + gap;
            _moreBtnRect = new Rectangle(rx - iconBtnS, btnY, iconBtnS, iconBtnS); rx -= iconBtnS + gap;
            _cfgBtnRect = new Rectangle(rx - iconBtnS, btnY, iconBtnS, iconBtnS); rx -= iconBtnS + gap;
            _pauseBtnRect = new Rectangle(rx - iconBtnS, btnY, iconBtnS, iconBtnS);

            int gridTop = headerH + Theme.S(6);
            int cardH = Theme.S(92);
            int cardGap = Theme.S(10);
            int procHeaderY = gridTop + cardH * 2 + cardGap + Theme.S(14);
            int rowY = procHeaderY + Theme.S(24);
            int rowH = Theme.S(28);
            for (int i = 0; i < _topProcs.Count; i++)
            {
                _topProcs[i].Bounds = new Rectangle(pad - Theme.S(4), rowY + i * rowH, Width - (pad - Theme.S(4)) * 2, rowH);
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_suppressDeactivateClose) return;
            _lastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Hide();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point pt = e.Location;
            bool nEdge = _edgeChipRect.Contains(pt);
            bool nOpen = _openBtnRect.Contains(pt);
            bool nPause = _pauseBtnRect.Contains(pt);
            bool nCfg = _cfgBtnRect.Contains(pt);
            bool nMore = _moreBtnRect.Contains(pt);
            bool nExit = _exitBtnRect.Contains(pt);
            int nProc = -1;
            for (int i = 0; i < _topProcs.Count; i++)
            {
                if (_topProcs[i].Bounds.Contains(pt)) { nProc = i; break; }
            }

            if (nEdge != _hoverEdgeChip || nOpen != _hoverOpenBtn || nPause != _hoverPauseBtn ||
                nCfg != _hoverCfgBtn || nMore != _hoverMoreBtn || nExit != _hoverExitBtn || nProc != _hoverProcIdx)
            {
                _hoverEdgeChip = nEdge;
                _hoverOpenBtn = nOpen;
                _hoverPauseBtn = nPause;
                _hoverCfgBtn = nCfg;
                _hoverMoreBtn = nMore;
                _hoverExitBtn = nExit;
                _hoverProcIdx = nProc;
                Cursor = (nEdge || nOpen || nPause || nCfg || nMore || nExit || nProc >= 0) ? Cursors.Hand : Cursors.Default;

                string tipText = "";
                if (nEdge) tipText = "切换悬浮岛贴边自动收纳（悬停滑出，适合全屏软件）";
                else if (nPause) tipText = (_frame != null && _frame.Paused) ? "恢复实时监控" : "暂停监控采样";
                else if (nCfg) tipText = "桌面监控、贴边与预警设置";
                else if (nMore) tipText = "更多选项（切换桌面形态 / 保持唤醒 / 开机自启 / 检查更新）";
                else if (nExit) tipText = "完全退出 Kora";
                if (tipText != _lastTip)
                {
                    _lastTip = tipText;
                    try { _tip.SetToolTip(this, tipText); } catch (Exception) { }
                }
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverEdgeChip || _hoverOpenBtn || _hoverPauseBtn || _hoverCfgBtn || _hoverMoreBtn || _hoverExitBtn || _hoverProcIdx >= 0)
            {
                _hoverEdgeChip = _hoverOpenBtn = _hoverPauseBtn = _hoverCfgBtn = _hoverMoreBtn = _hoverExitBtn = false;
                _hoverProcIdx = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Point pt = e.Location;

            if (_edgeChipRect.Contains(pt))
            {
                if (ToggleEdgeAutoHideRequested != null) ToggleEdgeAutoHideRequested(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            if (_openBtnRect.Contains(pt))
            {
                Hide();
                if (OpenMainRequested != null) OpenMainRequested(this, EventArgs.Empty);
                return;
            }
            if (_pauseBtnRect.Contains(pt))
            {
                if (TogglePauseRequested != null) TogglePauseRequested(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            if (_cfgBtnRect.Contains(pt))
            {
                Hide();
                if (OpenConfigRequested != null) OpenConfigRequested(this, EventArgs.Empty);
                return;
            }
            if (_moreBtnRect.Contains(pt))
            {
                Point screenPt = PointToScreen(new Point(_moreBtnRect.Right, _moreBtnRect.Top));
                if (OpenMoreMenuRequested != null) OpenMoreMenuRequested(this, screenPt);
                return;
            }
            if (_exitBtnRect.Contains(pt))
            {
                Hide();
                if (ExitAppRequested != null) ExitAppRequested(this, EventArgs.Empty);
                return;
            }
            for (int i = 0; i < _topProcs.Count; i++)
            {
                if (_topProcs[i].Bounds.Contains(pt))
                {
                    string key = _topProcs[i].Key;
                    Hide();
                    if (InspectProcessRequested != null) InspectProcessRequested(this, key);
                    return;
                }
            }
        }

        private static Color GetSurfaceBg()
        {
            return Theme.IsDark ? Color.FromArgb(20, 22, 28) : Color.FromArgb(252, 252, 250);
        }

        private static Color GetCardBg()
        {
            return Theme.IsDark ? Color.FromArgb(30, 33, 42) : Color.FromArgb(255, 255, 255);
        }

        private static Color GetCardBorder()
        {
            return Theme.IsDark ? Color.FromArgb(46, 51, 64) : Color.FromArgb(224, 226, 232);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            Color bgCol = GetSurfaceBg();
            using (var bg = new SolidBrush(bgCol))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            if (!KoraContextMenuStrip.IsWindows11OrNewer())
            {
                using (GraphicsPath bp = Theme.CreateRoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Theme.Sf(10f)))
                using (var pen = new Pen(KoraContextMenuStrip.GetMenuBorderColor(), 1f))
                {
                    g.DrawPath(pen, bp);
                }
            }

            int pad = Theme.S(16);
            int headerH = Theme.S(54);

            // 1. Header: Kora brand mark + Title + Version + Edge Auto-Hide quick pill
            int markS = Theme.S(30);
            var markRect = new RectangleF(pad, (headerH - markS) * 0.5f, markS, markS);
            using (GraphicsPath mp = Theme.CreateRoundedRect(markRect, Theme.Sf(7f)))
            using (var mb = new SolidBrush(Theme.IsDark ? Color.FromArgb(32, 36, 46) : Color.FromArgb(238, 244, 255)))
            using (var mpen = new Pen(Theme.IsDark ? Color.FromArgb(54, 62, 80) : Theme.AccentBorder, 1f))
            {
                g.FillPath(mb, mp);
                g.DrawPath(mpen, mp);
            }
            Icons.Draw(g, IconKind.LogoMark, RectangleF.Inflate(markRect, -Theme.Sf(5f), -Theme.Sf(5f)), Theme.Accent, Theme.Sf(1.6f));

            int titleX = pad + markS + Theme.S(10);
            TextRenderer.DrawText(g, BrandAsset.AppName, Theme.FontCardTitle,
                new Rectangle(titleX, Theme.S(9), Theme.S(110), Theme.S(22)),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            string statusDot = (_frame != null && _frame.Paused) ? " · 已暂停" : " · 实时";
            TextRenderer.DrawText(g, "v" + Program.AppVersion + statusDot, Theme.FontMonoMicro,
                new Rectangle(titleX, Theme.S(30), Theme.S(145), Theme.S(16)),
                (_frame != null && _frame.Paused) ? Theme.Amber : Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // 1-click Edge Auto-Hide chip (LiteMonitor style low-intrusion toggle)
            bool edgeHideOn = _displayConfig != null && _displayConfig.HudEdgeAutoHide;
            Color chipFill = edgeHideOn
                ? Theme.AccentFill
                : (_hoverEdgeChip ? Theme.RowHover : (Theme.IsDark ? Color.FromArgb(32, 35, 44) : Theme.Well));
            Color chipBorder = edgeHideOn ? Theme.AccentBorder : GetCardBorder();
            Color chipInk = edgeHideOn ? Theme.Accent : Theme.TextSecondary;
            using (GraphicsPath cp = Theme.CreateRoundedRect(_edgeChipRect, _edgeChipRect.Height * 0.5f))
            using (var cb = new SolidBrush(chipFill))
            using (var cpen = new Pen(chipBorder, 1f))
            {
                g.FillPath(cb, cp);
                g.DrawPath(cpen, cp);
            }
            TextRenderer.DrawText(g, edgeHideOn ? "贴边收纳" : "贴边常显", Theme.FontMicro, _edgeChipRect, chipInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // 2. 2x2 Live Telemetry Sparkline Cards
            int gridTop = headerH + Theme.S(6);
            int cardGap = Theme.S(10);
            int cardW = (Width - pad * 2 - cardGap) / 2;
            int cardH = Theme.S(92);

            MetricReading cpuRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuUsage, _frame, _alertPolicy);
            MetricReading cpuFreq = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuFreq, _frame, _alertPolicy);
            MetricReading cpuTemp = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuTemp, _frame, _alertPolicy);
            string cpuMeta = cpuTemp.HasValue ? cpuTemp.ValueText : (cpuFreq.HasValue ? cpuFreq.ValueText : "");

            MetricReading memRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.MemUsage, _frame, _alertPolicy);
            string memMeta = FormatMemRatio();

            MetricReading gpuRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuUsage, _frame, _alertPolicy);
            MetricReading gpuTemp = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuTemp, _frame, _alertPolicy);
            string gpuMeta = gpuTemp.HasValue ? gpuTemp.ValueText : "";

            MetricReading netDn = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetDown, _frame, _alertPolicy);
            MetricReading netUp = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetUp, _frame, _alertPolicy);
            string netUpMeta = "↑ " + (netUp.HasValue ? netUp.ValueText : "0 B/s");

            Color cCpu = Theme.IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
            Color cMem = Theme.IsDark ? Color.FromArgb(129, 140, 248) : Color.FromArgb(99, 102, 241);
            Color cGpu = Theme.IsDark ? Color.FromArgb(244, 114, 182) : Color.FromArgb(219, 39, 119);
            Color cNet = Theme.IsDark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(22, 163, 74);

            DrawSparkCard(g, new Rectangle(pad, gridTop, cardW, cardH), IconKind.Cpu, "CPU", cpuMeta,
                cpuRd.HasValue ? cpuRd.CompactValueText : "—", cCpu, _frame != null ? _frame.CpuHistory : null, 100.0);

            DrawSparkCard(g, new Rectangle(pad + cardW + cardGap, gridTop, cardW, cardH), IconKind.Memory, "内存", memMeta,
                memRd.HasValue ? memRd.CompactValueText : "—", cMem, _frame != null ? _frame.MemHistory : null, 100.0);

            DrawSparkCard(g, new Rectangle(pad, gridTop + cardH + cardGap, cardW, cardH), IconKind.Display, "GPU", gpuMeta,
                gpuRd.HasValue ? gpuRd.CompactValueText : "—", cGpu, _frame != null ? _frame.GpuHistory : null, 100.0);

            DrawSparkCard(g, new Rectangle(pad + cardW + cardGap, gridTop + cardH + cardGap, cardW, cardH), IconKind.Network, "网络", netUpMeta,
                "↓ " + (netDn.HasValue ? netDn.ValueText : "0 B/s"), cNet, _frame != null ? _frame.NetDownHistory : null, 0.0);

            // 3. Top 3 CPU Processes
            int procHeaderY = gridTop + cardH * 2 + cardGap + Theme.S(14);
            TextRenderer.DrawText(g, "占用最高", Theme.FontMicro,
                new Rectangle(pad, procHeaderY, Theme.S(120), Theme.S(18)),
                Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, "CPU", Theme.FontMonoMicro,
                new Rectangle(Width - pad - Theme.S(60), procHeaderY, Theme.S(60), Theme.S(18)),
                Theme.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            if (_topProcs.Count == 0)
            {
                TextRenderer.DrawText(g, "等待进程采样…", Theme.FontSmall,
                    new Rectangle(pad, procHeaderY + Theme.S(26), Width - pad * 2, Theme.S(26)),
                    Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
            else
            {
                for (int i = 0; i < _topProcs.Count; i++)
                {
                    TopProcessRow row = _topProcs[i];
                    Rectangle rb = row.Bounds;
                    if (_hoverProcIdx == i)
                    {
                        using (GraphicsPath rp = Theme.CreateRoundedRect(rb, Theme.Sf(6f)))
                        using (var rbg = new SolidBrush(Theme.IsDark ? Color.FromArgb(34, 38, 48) : Theme.RowHover))
                        {
                            g.FillPath(rbg, rp);
                        }
                    }

                    Color dotCol = row.CpuPercent >= 25.0 ? Theme.Amber : (i == 0 ? cCpu : Theme.TextMuted);
                    float ds = Theme.Sf(6f);
                    using (var db = new SolidBrush(dotCol))
                    {
                        g.FillEllipse(db, pad + Theme.Sf(2f), rb.Y + (rb.Height - ds) * 0.5f, ds, ds);
                    }

                    int valW = Theme.S(54);
                    int nameX = pad + Theme.S(16);
                    TextRenderer.DrawText(g, row.Name, Theme.FontSmall,
                        new Rectangle(nameX, rb.Y, Math.Max(40, Width - pad - valW - nameX - Theme.S(6)), rb.Height),
                        Theme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                    string cpuStr = row.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                    TextRenderer.DrawText(g, cpuStr, Theme.FontMonoSmall,
                        new Rectangle(Width - pad - valW, rb.Y, valW, rb.Height),
                        row.CpuPercent >= 25.0 ? Theme.Amber : Theme.TextPrimary,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                }
            }

            // 4. Optional Bluetooth Battery Strip
            if (_btBatteries.Count > 0)
            {
                int btY = Height - Theme.S(54) - Theme.S(34);
                var stripRect = new RectangleF(pad, btY, Width - pad * 2, Theme.S(26));
                using (GraphicsPath sp = Theme.CreateRoundedRect(stripRect, Theme.Sf(6f)))
                using (var sb = new SolidBrush(GetCardBg()))
                using (var spen = new Pen(GetCardBorder(), 1f))
                {
                    g.FillPath(sb, sp);
                    g.DrawPath(spen, sp);
                }
                int slotW = (int)(stripRect.Width - Theme.S(12)) / _btBatteries.Count;
                for (int i = 0; i < _btBatteries.Count; i++)
                {
                    BluetoothPeripheralInfo bt = _btBatteries[i];
                    int pct = bt.BatteryPercent ?? 0;
                    Color batCol = pct <= 20 ? Theme.Red : (pct <= 40 ? Theme.Amber : Theme.Emerald);
                    string shortName = bt.Name.Length > 10 ? bt.Name.Substring(0, 10) : bt.Name;
                    string txt = shortName + " " + (bt.IsCharging ? "⚡" : "") + pct + "%";
                    TextRenderer.DrawText(g, txt, Theme.FontMonoMicro,
                        new Rectangle((int)stripRect.X + Theme.S(6) + i * slotW, (int)stripRect.Y, slotW, (int)stripRect.Height),
                        batCol,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }

            // 5. Action Footer
            int footerH = Theme.S(54);
            int footerTop = Height - footerH;
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, 0, footerTop, Width, footerTop);
            }

            // Primary [打开 Kora] button
            Color openFill = _hoverOpenBtn ? Theme.AccentBright : Theme.Accent;
            using (GraphicsPath op = Theme.CreateRoundedRect(_openBtnRect, Theme.Sf(7f)))
            using (var ob = new SolidBrush(openFill))
            {
                g.FillPath(ob, op);
            }
            float openIc = Theme.Sf(14f);
            Icons.Draw(g, IconKind.Home, new RectangleF(_openBtnRect.X + Theme.S(12), _openBtnRect.Y + (_openBtnRect.Height - openIc) * 0.5f, openIc, openIc), Color.White, Theme.Sf(1.4f));
            TextRenderer.DrawText(g, "打开 Kora", Theme.FontBodyMedium,
                new Rectangle(_openBtnRect.X + Theme.S(30), _openBtnRect.Y, _openBtnRect.Width - Theme.S(36), _openBtnRect.Height),
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            // Right compact icon buttons: Pause/Play, Settings, More (...), Exit
            bool isPaused = _frame != null && _frame.Paused;
            DrawFooterIconButton(g, _pauseBtnRect, isPaused ? IconKind.Play : IconKind.Pause, _hoverPauseBtn, false, isPaused ? Theme.Amber : Theme.TextSecondary);
            DrawFooterIconButton(g, _cfgBtnRect, IconKind.Hud, _hoverCfgBtn, false, Theme.TextSecondary);
            DrawFooterDotsButton(g, _moreBtnRect, _hoverMoreBtn);
            DrawFooterIconButton(g, _exitBtnRect, IconKind.Close, _hoverExitBtn, true, _hoverExitBtn ? Theme.Red : Theme.TextSecondary);
        }

        private void DrawSparkCard(
            Graphics g,
            Rectangle rect,
            IconKind icon,
            string label,
            string rightMeta,
            string valueText,
            Color accent,
            IList<double> history,
            double fixedMax)
        {
            using (GraphicsPath cp = Theme.CreateRoundedRect(rect, Theme.Sf(8f)))
            using (var bg = new SolidBrush(GetCardBg()))
            using (var pen = new Pen(GetCardBorder(), 1f))
            {
                g.FillPath(bg, cp);
                g.DrawPath(pen, cp);
            }

            int pad = Theme.S(10);
            float icS = Theme.Sf(13f);
            Icons.Draw(g, icon, new RectangleF(rect.X + pad, rect.Y + Theme.S(9), icS, icS), accent, Theme.Sf(1.4f));

            TextRenderer.DrawText(g, label, Theme.FontMicro,
                new Rectangle(rect.X + pad + Theme.S(17), rect.Y + Theme.S(7), Theme.S(46), Theme.S(16)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            if (!string.IsNullOrEmpty(rightMeta))
            {
                TextRenderer.DrawText(g, rightMeta, Theme.FontMonoMicro,
                    new Rectangle(rect.X + pad + Theme.S(52), rect.Y + Theme.S(7), rect.Width - pad * 2 - Theme.S(52), Theme.S(16)),
                    Theme.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }

            Font valFont = valueText.Length > 7 ? Theme.FontMonoDisk : Theme.FontMonoHero;
            TextRenderer.DrawText(g, valueText, valFont,
                new Rectangle(rect.X + pad, rect.Y + Theme.S(26), rect.Width - pad * 2, Theme.S(28)),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            // Bottom live area sparkline
            int sparkTop = rect.Y + Theme.S(60);
            int sparkH = Math.Max(Theme.S(16), rect.Bottom - sparkTop - Theme.S(4));
            var sparkRect = new RectangleF(rect.X + 2f, sparkTop, rect.Width - 4f, sparkH);
            DrawMiniSparkline(g, sparkRect, history, accent, fixedMax);
        }

        private static void DrawMiniSparkline(Graphics g, RectangleF area, IList<double> samples, Color accent, double fixedMax)
        {
            if (area.Width < 12f || area.Height < 6f) return;
            int n = samples != null ? samples.Count : 0;
            if (n < 2)
            {
                using (var flatPen = new Pen(Color.FromArgb(140, accent), Theme.Sf(1.5f)))
                {
                    float y = area.Bottom - Theme.Sf(3f);
                    g.DrawLine(flatPen, area.Left + 2f, y, area.Right - 2f, y);
                }
                return;
            }

            double maxVal = fixedMax > 0.0 ? fixedMax : 1024.0;
            if (fixedMax <= 0.0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (samples[i] > maxVal) maxVal = samples[i];
                }
                maxVal *= 1.15;
            }

            PointF[] pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float fracX = i / (float)(n - 1);
                double v = Math.Max(0.0, Math.Min(maxVal, samples[i]));
                float fracY = (float)(v / maxVal);
                pts[i] = new PointF(
                    area.Left + fracX * area.Width,
                    area.Bottom - Theme.Sf(2f) - fracY * (area.Height - Theme.Sf(4f)));
            }

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddLines(pts);
                fillPath.AddLine(pts[n - 1].X, area.Bottom, pts[0].X, area.Bottom);
                fillPath.CloseFigure();
                using (var grad = new LinearGradientBrush(area, Color.FromArgb(Theme.IsDark ? 56 : 44, accent), Color.FromArgb(0, accent), LinearGradientMode.Vertical))
                {
                    g.FillPath(grad, fillPath);
                }
            }
            using (var linePen = new Pen(accent, Theme.Sf(1.6f)))
            {
                linePen.LineJoin = LineJoin.Round;
                g.DrawLines(linePen, pts);
            }
        }

        private void DrawFooterIconButton(Graphics g, Rectangle rect, IconKind icon, bool hovered, bool danger, Color ink)
        {
            if (hovered)
            {
                Color fill = danger
                    ? (Theme.IsDark ? Color.FromArgb(52, 220, 38, 38) : Color.FromArgb(24, 220, 38, 38))
                    : (Theme.IsDark ? Color.FromArgb(38, 42, 54) : Theme.RowHover);
                using (GraphicsPath rp = Theme.CreateRoundedRect(rect, Theme.Sf(7f)))
                using (var br = new SolidBrush(fill))
                {
                    g.FillPath(br, rp);
                }
            }
            float ic = Theme.Sf(15f);
            Icons.Draw(g, icon, new RectangleF(rect.X + (rect.Width - ic) * 0.5f, rect.Y + (rect.Height - ic) * 0.5f, ic, ic),
                hovered && !danger ? Theme.TextPrimary : ink, Theme.Sf(1.45f));
        }

        private void DrawFooterDotsButton(Graphics g, Rectangle rect, bool hovered)
        {
            if (hovered)
            {
                Color fill = Theme.IsDark ? Color.FromArgb(38, 42, 54) : Theme.RowHover;
                using (GraphicsPath rp = Theme.CreateRoundedRect(rect, Theme.Sf(7f)))
                using (var br = new SolidBrush(fill))
                {
                    g.FillPath(br, rp);
                }
            }
            float d = Theme.Sf(3.2f);
            float cy = rect.Y + rect.Height * 0.5f - d * 0.5f;
            float cx = rect.X + rect.Width * 0.5f - d * 0.5f;
            float sp = Theme.Sf(5.6f);
            using (var br = new SolidBrush(hovered ? Theme.TextPrimary : Theme.TextSecondary))
            {
                g.FillEllipse(br, cx - sp, cy, d, d);
                g.FillEllipse(br, cx, cy, d, d);
                g.FillEllipse(br, cx + sp, cy, d, d);
            }
        }

        private string FormatMemRatio()
        {
            if (_frame == null || _frame.Activity == null || !_frame.Activity.MemoryTotalBytes.HasValue || _frame.Activity.MemoryTotalBytes.Value == 0)
                return "";
            double totalGb = _frame.Activity.MemoryTotalBytes.Value / (1024.0 * 1024.0 * 1024.0);
            double usedGb = (_frame.Activity.MemoryUsedBytes ?? 0UL) / (1024.0 * 1024.0 * 1024.0);
            return usedGb.ToString("0.0", CultureInfo.InvariantCulture) + " / " + totalGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
