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
    /// Kora v2.4 Liquid Glass Tray Monitor Flyout (372 DIP wide, 30 DIP rounded outer glass card):
    ///   - Header: Acid-Lime circular "K" mark + "Kora" + live "● 监控中 / ● 已暂停" capsule chip + subtle "···" menu orb
    ///   - 2x2 Bento Metric Grid (CPU, GPU, 内存, 下行) with large Bahnschrift numerals, baseline-aligned units,
    ///     full-bleed bottom-clipped area sparklines, and full Signal Orange card fill on Critical severity
    ///   - Dedicated rounded Top-3 Process Bento Card (Rank + Name + CPU% + Memory MB/GB, clickable)
    ///   - Optional compact Bluetooth peripheral battery pill strip (when wireless devices are connected)
    ///   - 4 equal large rounded action tiles: [暂停] [唤醒 (solid Lime active)] [Ctrl+Alt+L (solid Lime active)] [主窗口]
    /// </summary>
    internal sealed class TrayMonitorFlyoutForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_DONOTROUND = 1;

        private sealed class TopProcessRow
        {
            public string Key;
            public string Name;
            public double CpuPercent;
            public long? WorkingSetBytes;
            public Rectangle Bounds;
        }

        private MonitorTelemetryFrame _frame;
        private HudDisplayConfig _displayConfig;
        private AlertPolicy _alertPolicy;
        private readonly List<TopProcessRow> _topProcs = new List<TopProcessRow>();
        private readonly List<BluetoothPeripheralInfo> _btBatteries = new List<BluetoothPeripheralInfo>();

        private Rectangle _moreOrbRect;
        private Rectangle _pauseTileRect;
        private Rectangle _awakeTileRect;
        private Rectangle _clickThroughTileRect;
        private Rectangle _mainTileRect;
        private Rectangle _procCardRect;

        private bool _hoverMoreOrb;
        private bool _hoverPauseTile;
        private bool _hoverAwakeTile;
        private bool _hoverClickThroughTile;
        private bool _hoverMainTile;
        private int _hoverProcIdx = -1;

        private bool _suppressDeactivateClose;
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly ToolTip _tip = new ToolTip { InitialDelay = 250, ReshowDelay = 120, AutoPopDelay = 5000 };
        private string _lastTip = "";
        private Font _numFontLg;
        private Font _numFontSm;
        private Font _unitFont;
        private float _cachedFontDpi;

        public event EventHandler OpenMainRequested;
        public event EventHandler TogglePauseRequested;
        public event EventHandler ToggleAwakeRequested;
        public event EventHandler ToggleClickThroughRequested;
        public event EventHandler<Point> OpenMoreMenuRequested;
        public event EventHandler<string> InspectProcessRequested;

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
            // Kora v2.4 §7 exact geometry: 372 DIP wide, uniform 10 DIP Bento gaps across all sections
            return Theme.SSize(372, hasBtRow ? 536 : 496);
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

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RebuildHitRects();
            ApplyRoundedRegion();
        }

        private void ApplyDwmChrome()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                int dark = Theme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                // Use generous 30 DIP custom rounded region so silhouette matches Kora v2.4's 32 DIP glass flyout
                int cornerPref = DWMWCP_DONOTROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
            }
            catch (Exception) { }
            ApplyRoundedRegion();
        }

        private void ApplyRoundedRegion()
        {
            if (IsDisposed || Width < 24 || Height < 24) return;
            try
            {
                using (GraphicsPath gp = Theme.CreateRoundedRect(new RectangleF(0f, 0f, Width, Height), Theme.Sf(30f)))
                {
                    Region prev = Region;
                    Region = new Region(gp);
                    if (prev != null) prev.Dispose();
                }
            }
            catch (Exception) { }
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
                        CpuPercent = p.Cpu.HasValue ? Math.Max(0.0, p.Cpu.Value) : 0.0,
                        WorkingSetBytes = p.WorkingSet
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
                    int nextY = Math.Max(wa.Top + Theme.S(8), Math.Min(wa.Bottom - Height - Theme.S(12), bottomAnchor - Height));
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

            int pad = Theme.S(12);
            int x = anchorScreenPt.X - Width / 2;
            int y = anchorScreenPt.Y - Height - Theme.S(12);
            if (y < wa.Top + pad) y = anchorScreenPt.Y + Theme.S(12);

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
            int headerTop = Theme.S(14);
            int headerH = Theme.S(34);
            int orbS = Theme.S(28);
            _moreOrbRect = new Rectangle(Width - pad - orbS, headerTop + (headerH - orbS) / 2, orbS, orbS);

            int gridTop = headerTop + headerH + Theme.S(12);
            int cardH = Theme.S(106);
            int cardGap = Theme.S(10);

            // Top-3 Processes rounded Bento card
            int procTop = gridTop + cardH * 2 + cardGap + Theme.S(10);
            int rowH = Theme.S(36);
            int procCardH = Theme.S(10) + rowH * 3;
            _procCardRect = new Rectangle(pad, procTop, Width - pad * 2, procCardH);

            int rowStartY = procTop + Theme.S(5);
            for (int i = 0; i < _topProcs.Count; i++)
            {
                _topProcs[i].Bounds = new Rectangle(pad + Theme.S(6), rowStartY + i * rowH, Width - pad * 2 - Theme.S(12), rowH);
            }

            // Bottom 4 equal large rounded action tiles (Kora v2.4 §7: 4 tiles, 58 DIP tall, 20 DIP radius)
            int tileH = Theme.S(58);
            int tileGap = Theme.S(8);
            int tileY = Height - pad - tileH;
            int totalW = Width - pad * 2;
            int tileW = (totalW - tileGap * 3) / 4;
            int remW = totalW - tileW * 3 - tileGap * 3;

            _pauseTileRect = new Rectangle(pad, tileY, tileW, tileH);
            _awakeTileRect = new Rectangle(_pauseTileRect.Right + tileGap, tileY, tileW, tileH);
            _clickThroughTileRect = new Rectangle(_awakeTileRect.Right + tileGap, tileY, tileW, tileH);
            _mainTileRect = new Rectangle(_clickThroughTileRect.Right + tileGap, tileY, remW, tileH);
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
            bool nMore = _moreOrbRect.Contains(pt);
            bool nPause = _pauseTileRect.Contains(pt);
            bool nAwake = _awakeTileRect.Contains(pt);
            bool nCt = _clickThroughTileRect.Contains(pt);
            bool nMain = _mainTileRect.Contains(pt);
            int nProc = -1;
            for (int i = 0; i < _topProcs.Count; i++)
            {
                if (_topProcs[i].Bounds.Contains(pt)) { nProc = i; break; }
            }

            if (nMore != _hoverMoreOrb || nPause != _hoverPauseTile || nAwake != _hoverAwakeTile ||
                nCt != _hoverClickThroughTile || nMain != _hoverMainTile || nProc != _hoverProcIdx)
            {
                _hoverMoreOrb = nMore;
                _hoverPauseTile = nPause;
                _hoverAwakeTile = nAwake;
                _hoverClickThroughTile = nCt;
                _hoverMainTile = nMain;
                _hoverProcIdx = nProc;
                Cursor = (nMore || nPause || nAwake || nCt || nMain || nProc >= 0) ? Cursors.Hand : Cursors.Default;

                string tipText = "";
                if (nMore) tipText = "更多菜单（贴边收纳 / 桌面监控配置 / 检查更新 / 退出 Kora）";
                else if (nPause) tipText = (_frame != null && _frame.Paused) ? "恢复实时监控" : "暂停监控采样";
                else if (nAwake) tipText = IsAwakeActive() ? "点击关闭保持唤醒" : "开启保持唤醒（防止系统休眠）";
                else if (nCt) tipText = "一键切换悬浮岛鼠标穿透（全局快捷键 Ctrl+Alt+L）";
                else if (nMain) tipText = "打开 Kora 主窗口";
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
            if (_hoverMoreOrb || _hoverPauseTile || _hoverAwakeTile || _hoverClickThroughTile || _hoverMainTile || _hoverProcIdx >= 0)
            {
                _hoverMoreOrb = _hoverPauseTile = _hoverAwakeTile = _hoverClickThroughTile = _hoverMainTile = false;
                _hoverProcIdx = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Point pt = e.Location;

            if (e.Button == MouseButtons.Right)
            {
                if (OpenMoreMenuRequested != null)
                    OpenMoreMenuRequested(this, PointToScreen(pt));
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            if (_moreOrbRect.Contains(pt))
            {
                if (OpenMoreMenuRequested != null)
                    OpenMoreMenuRequested(this, PointToScreen(new Point(_moreOrbRect.Right, _moreOrbRect.Bottom + Theme.S(4))));
                return;
            }
            if (_pauseTileRect.Contains(pt))
            {
                if (TogglePauseRequested != null) TogglePauseRequested(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            if (_awakeTileRect.Contains(pt))
            {
                if (ToggleAwakeRequested != null) ToggleAwakeRequested(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            if (_clickThroughTileRect.Contains(pt))
            {
                if (ToggleClickThroughRequested != null) ToggleClickThroughRequested(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            if (_mainTileRect.Contains(pt))
            {
                Hide();
                if (OpenMainRequested != null) OpenMainRequested(this, EventArgs.Empty);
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

        private bool IsAwakeActive()
        {
            return _frame != null && !string.IsNullOrEmpty(_frame.AwakeLabel);
        }

        private static Color GetSurfaceBg()
        {
            return Theme.IsDark ? Color.FromArgb(26, 25, 21) : Color.FromArgb(247, 245, 240);
        }

        private static Color GetTileBg()
        {
            return Theme.IsDark ? Color.FromArgb(40, 38, 33) : Color.FromArgb(255, 255, 255);
        }

        private static Color GetTileHoverBg()
        {
            return Theme.IsDark ? Color.FromArgb(52, 49, 43) : Color.FromArgb(242, 239, 232);
        }

        private static Color GetOuterRimColor()
        {
            return Theme.IsDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(215, 210, 200);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float outerR = Theme.Sf(30f);
            var fullRect = new RectangleF(0f, 0f, Width, Height);

            // 1. Warm Frosted Glass Surface + Soft Top-Left Specular Sheen (Kora v2.4 §1.2)
            using (var bg = new SolidBrush(GetSurfaceBg()))
            {
                g.FillRectangle(bg, ClientRectangle);
            }
            using (var sheenPath = new GraphicsPath())
            {
                sheenPath.AddEllipse(-Width * 0.25f, -Height * 0.28f, Width * 1.15f, Height * 0.68f);
                using (var pgb = new PathGradientBrush(sheenPath))
                {
                    pgb.CenterPoint = new PointF(Width * 0.28f, 0f);
                    pgb.CenterColor = Theme.IsDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(145, 255, 255, 255);
                    pgb.SurroundColors = new Color[] { Color.Transparent };
                    g.FillRectangle(pgb, fullRect);
                }
            }

            int pad = Theme.S(16);
            int headerTop = Theme.S(14);
            int headerH = Theme.S(34);

            // 2. Header: Reconstructed Kora Mobius mark + "Kora" + "● 监控中" capsule chip + subtle "···" orb
            int markS = Theme.S(30);
            var markRect = new RectangleF(pad, headerTop + (headerH - markS) * 0.5f, markS, markS);
            BrandAsset.DrawLogo(g, markRect, Theme.IsDark);

            int titleX = pad + markS + Theme.S(10);
            int titleW = Theme.S(48);
            TextRenderer.DrawText(g, BrandAsset.AppName, Theme.FontSection,
                new Rectangle(titleX, headerTop, titleW, headerH),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // Status capsule chip: "● 监控中" or "● 已暂停"
            bool isPaused = _frame != null && _frame.Paused;
            string statusText = isPaused ? "已暂停" : "监控中";
            int chipH = Theme.S(25);
            int chipW = Theme.S(76);
            var statusChip = new Rectangle(titleX + titleW + Theme.S(4), headerTop + (headerH - chipH) / 2, chipW, chipH);
            Color stBg = isPaused ? Theme.SignalSoft : Theme.LimeSoft;
            Color stInk = isPaused ? Theme.Signal : Theme.LimeInk;
            using (GraphicsPath sp = Theme.CreateRoundedRect(statusChip, chipH * 0.5f))
            using (var sb = new SolidBrush(stBg))
            {
                g.FillPath(sb, sp);
            }
            float dotD = Theme.Sf(6f);
            using (var db = new SolidBrush(stInk))
            {
                g.FillEllipse(db, statusChip.X + Theme.Sf(11f), statusChip.Y + (statusChip.Height - dotD) * 0.5f, dotD, dotD);
            }
            TextRenderer.DrawText(g, statusText, Theme.FontSmall,
                new Rectangle(statusChip.X + Theme.S(21), statusChip.Y, statusChip.Width - Theme.S(26), statusChip.Height),
                stInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // Far-right subtle "···" menu orb
            if (_hoverMoreOrb)
            {
                using (var ob = new SolidBrush(GetTileHoverBg()))
                    g.FillEllipse(ob, _moreOrbRect);
            }
            DrawThreeDots(g, _moreOrbRect, _hoverMoreOrb ? Theme.TextPrimary : Theme.TextMuted);

            // 3. 2x2 Bento Metric Grid (CPU, GPU, 内存, 下行) — exact 1:1 layout to Kora v2.4
            int gridTop = headerTop + headerH + Theme.S(12);
            int cardGap = Theme.S(10);
            int cardW = (Width - pad * 2 - cardGap) / 2;
            int cardH = Theme.S(106);

            MetricReading cpuRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuUsage, _frame, _alertPolicy);
            MetricReading cpuTemp = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuTemp, _frame, _alertPolicy);
            MetricReading cpuFreq = MonitorMetricCatalog.Evaluate(MonitorMetricId.CpuFreq, _frame, _alertPolicy);
            string cpuMeta = cpuTemp.HasValue ? cpuTemp.ValueText : (cpuFreq.HasValue ? cpuFreq.ValueText : "");

            MetricReading gpuRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuUsage, _frame, _alertPolicy);
            MetricReading gpuTemp = MonitorMetricCatalog.Evaluate(MonitorMetricId.GpuTemp, _frame, _alertPolicy);
            string gpuMeta = gpuTemp.HasValue ? gpuTemp.ValueText : "";
            MetricSeverity gpuSev = MaxSeverity(gpuRd.Severity, gpuTemp.Severity);

            MetricReading memRd = MonitorMetricCatalog.Evaluate(MonitorMetricId.MemUsage, _frame, _alertPolicy);
            string memMeta = FormatMemUsedGb();

            MetricReading netDn = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetDown, _frame, _alertPolicy);
            MetricReading netUp = MonitorMetricCatalog.Evaluate(MonitorMetricId.NetUp, _frame, _alertPolicy);
            string netUpMeta = "↑ " + FormatShortUpRate(netUp);

            string cpuNum, cpuUnit; SplitValueAndUnit(cpuRd.HasValue ? cpuRd.CompactValueText : "—", out cpuNum, out cpuUnit);
            string gpuNum, gpuUnit; SplitValueAndUnit(gpuRd.HasValue ? gpuRd.CompactValueText : "—", out gpuNum, out gpuUnit);
            string memNum, memUnit; SplitValueAndUnit(memRd.HasValue ? memRd.CompactValueText : "—", out memNum, out memUnit);
            string netNum, netUnit; SplitValueAndUnit(netDn.HasValue ? netDn.ValueText : "0 B/s", out netNum, out netUnit);

            DrawBentoMetricTile(g, new Rectangle(pad, gridTop, cardW, cardH),
                "CPU", cpuMeta, cpuNum, cpuUnit, cpuRd.Severity, _frame != null ? _frame.CpuHistory : null, 100.0);

            DrawBentoMetricTile(g, new Rectangle(pad + cardW + cardGap, gridTop, cardW, cardH),
                "GPU", gpuMeta, gpuNum, gpuUnit, gpuSev, _frame != null ? _frame.GpuHistory : null, 100.0);

            DrawBentoMetricTile(g, new Rectangle(pad, gridTop + cardH + cardGap, cardW, cardH),
                "内存", memMeta, memNum, memUnit, memRd.Severity, _frame != null ? _frame.MemHistory : null, 100.0);

            DrawBentoMetricTile(g, new Rectangle(pad + cardW + cardGap, gridTop + cardH + cardGap, cardW, cardH),
                "下行", netUpMeta, netNum, netUnit, MetricSeverity.Normal, _frame != null ? _frame.NetDownHistory : null, 0.0);

            // 4. Dedicated Rounded Top-3 Processes Bento Card (Rank + Name + CPU% + Memory)
            using (GraphicsPath pp = Theme.CreateRoundedRect(_procCardRect, Theme.Sf(20f)))
            using (var pb = new SolidBrush(GetTileBg()))
            {
                g.FillPath(pb, pp);
            }

            if (_topProcs.Count == 0)
            {
                TextRenderer.DrawText(g, "等待进程采样…", Theme.FontSmall, _procCardRect,
                    Theme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
            else
            {
                for (int i = 0; i < _topProcs.Count; i++)
                {
                    TopProcessRow row = _topProcs[i];
                    Rectangle rb = row.Bounds;

                    if (i > 0)
                    {
                        using (var div = new Pen(Theme.WithAlpha(Theme.Hairline, Theme.IsDark ? 165 : 210), 1f))
                        {
                            g.DrawLine(div, _procCardRect.Left + Theme.S(14), rb.Top, _procCardRect.Right - Theme.S(14), rb.Top);
                        }
                    }

                    if (_hoverProcIdx == i)
                    {
                        using (GraphicsPath rp = Theme.CreateRoundedRect(new RectangleF(rb.X, rb.Y + Theme.S(2), rb.Width, rb.Height - Theme.S(4)), Theme.Sf(10f)))
                        using (var rbg = new SolidBrush(GetTileHoverBg()))
                        {
                            g.FillPath(rbg, rp);
                        }
                    }

                    int ix = _procCardRect.Left + Theme.S(14);
                    int ir = _procCardRect.Right - Theme.S(14);
                    int memW = Theme.S(60);
                    int cpuW = Theme.S(52);
                    int rankW = Theme.S(22);

                    // Rank number: #1 in LimeInk, #2-3 in TextMuted
                    TextRenderer.DrawText(g, (i + 1).ToString(CultureInfo.InvariantCulture), Theme.FontMonoSmall,
                        new Rectangle(ix, rb.Y, rankW, rb.Height),
                        i == 0 ? Theme.LimeInk : Theme.TextMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

                    int nameX = ix + rankW + Theme.S(4);
                    int nameW = Math.Max(Theme.S(60), ir - memW - cpuW - Theme.S(8) - nameX);
                    TextRenderer.DrawText(g, row.Name, Theme.FontBodyMedium,
                        new Rectangle(nameX, rb.Y, nameW, rb.Height),
                        Theme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                    string cpuStr = row.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                    TextRenderer.DrawText(g, cpuStr, Theme.FontMonoSmall,
                        new Rectangle(ir - memW - cpuW - Theme.S(4), rb.Y, cpuW, rb.Height),
                        row.CpuPercent >= 40.0 ? Theme.Signal : Theme.TextSecondary,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

                    string memStr = FormatProcessMem(row.WorkingSetBytes);
                    TextRenderer.DrawText(g, memStr, Theme.FontMonoSmall,
                        new Rectangle(ir - memW, rb.Y, memW, rb.Height),
                        Theme.TextMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                }
            }

            // 5. Optional Compact Bluetooth Battery Strip
            if (_btBatteries.Count > 0)
            {
                int btY = _procCardRect.Bottom + Theme.S(8);
                var stripRect = new RectangleF(pad, btY, Width - pad * 2, Theme.S(26));
                using (GraphicsPath bp = Theme.CreateRoundedRect(stripRect, Theme.Sf(13f)))
                using (var bb = new SolidBrush(GetTileBg()))
                {
                    g.FillPath(bb, bp);
                }
                int slotW = (int)(stripRect.Width - Theme.S(16)) / _btBatteries.Count;
                for (int i = 0; i < _btBatteries.Count; i++)
                {
                    BluetoothPeripheralInfo bt = _btBatteries[i];
                    int pct = bt.BatteryPercent ?? 0;
                    Color batCol = pct <= 20 ? Theme.Signal : Theme.LimeInk;
                    string btName = bt.Name ?? "";
                    string shortName = btName.Length > 10 ? btName.Substring(0, 10) : btName;
                    string txt = shortName + " " + (bt.IsCharging ? "⚡" : "") + pct + "%";
                    TextRenderer.DrawText(g, txt, Theme.FontMicro,
                        new Rectangle((int)stripRect.X + Theme.S(8) + i * slotW, (int)stripRect.Y, slotW, (int)stripRect.Height),
                        batCol,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }

            // 6. Bottom 4 Equal Large Rounded Action Tiles (Kora v2.4 §7)
            bool awakeOn = IsAwakeActive();
            bool ctOn = _displayConfig != null && _displayConfig.WidgetClickThrough;

            DrawActionTile(g, _pauseTileRect, isPaused ? "继续" : "暂停", 0, isPaused, _hoverPauseTile, isPaused ? Theme.Signal : Theme.Lime, isPaused ? Theme.OnSignal : Theme.OnLime);
            DrawActionTile(g, _awakeTileRect, "唤醒", 1, awakeOn, _hoverAwakeTile, Theme.Lime, Theme.OnLime);
            DrawActionTile(g, _clickThroughTileRect, "Ctrl+Alt+L", 2, ctOn, _hoverClickThroughTile, Theme.Lime, Theme.OnLime);
            DrawActionTile(g, _mainTileRect, "主窗口", 3, false, _hoverMainTile, Theme.Lime, Theme.OnLime);

            // 7. Crisp 1px Outer Glass Rim Stroke (matches Kora v2.4 rounded glass silhouette)
            using (GraphicsPath rimPath = Theme.CreateRoundedRect(new RectangleF(0.6f, 0.6f, Width - 1.2f, Height - 1.2f), outerR))
            using (var rimPen = new Pen(GetOuterRimColor(), 1.1f))
            {
                g.DrawPath(rimPen, rimPath);
            }
        }

        private void DrawBentoMetricTile(
            Graphics g,
            Rectangle rect,
            string label,
            string rightMeta,
            string numText,
            string unitText,
            MetricSeverity severity,
            IList<double> history,
            double fixedMax)
        {
            bool isCrit = severity == MetricSeverity.Critical;
            bool isWarn = severity == MetricSeverity.Warning;
            float r = Theme.Sf(20f);

            Color bgFill = isCrit ? Theme.Signal : GetTileBg();
            Color labelInk = isCrit ? Theme.WithAlpha(Theme.OnSignal, 210) : Theme.TextSecondary;
            Color metaInk = isCrit ? Theme.OnSignal : (isWarn ? Theme.Signal : Theme.TextSecondary);
            Color numInk = isCrit ? Theme.OnSignal : (isWarn ? Theme.Signal : Theme.TextPrimary);
            Color unitInk = isCrit ? Theme.WithAlpha(Theme.OnSignal, 210) : Theme.TextSecondary;
            // On Critical Signal Orange fill, draw sparkline in warm luminous gold (#FFE047) just like Kora v2.4!
            Color sparkInk = isCrit ? Color.FromArgb(255, 224, 71) : (isWarn ? Theme.Signal : Theme.LimeInk);

            using (GraphicsPath cardPath = Theme.CreateRoundedRect(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), r))
            {
                using (var bg = new SolidBrush(bgFill))
                {
                    g.FillPath(bg, cardPath);
                }
            }

            // Draw bottom area sparkline using rectangular clip (avoids Win11 26H2 GraphicsPath SetClip crash)
            // and mask the two bottom rounded corners cleanly with the flyout card backdrop.
            int sparkH = (int)Math.Round(rect.Height * 0.42);
            var sparkRect = new RectangleF(rect.X, rect.Bottom - sparkH, rect.Width, sparkH);
            GraphicsState st = g.Save();
            try
            {
                g.SetClip(rect);
                DrawFullBleedSparkline(g, sparkRect, history, sparkInk, isCrit, fixedMax);
            }
            finally
            {
                g.Restore(st);
            }
            MaskBottomRoundedCorners(g, rect, r, GetSurfaceBg());

            int padX = Theme.S(14);
            int topY = rect.Y + Theme.S(11);

            TextRenderer.DrawText(g, label, Theme.FontSmall,
                new Rectangle(rect.X + padX, topY, Theme.S(54), Theme.S(18)),
                labelInk, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            if (!string.IsNullOrEmpty(rightMeta))
            {
                TextRenderer.DrawText(g, rightMeta, Theme.FontMonoMicro,
                    new Rectangle(rect.X + padX + Theme.S(46), topY, rect.Width - padX * 2 - Theme.S(46), Theme.S(18)),
                    metaInk, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }

            // Large Bahnschrift display numeral + baseline-aligned small dimmed unit (cached per DPI, Win10 safe style)
            EnsureMetricFonts();
            bool compactNum = numText.Length >= 5;
            float numPx = compactNum ? Theme.Sf(27f) : Theme.Sf(33f);
            float unitPx = Theme.Sf(12.5f);
            Font numFont = compactNum ? _numFontSm : _numFontLg;
            using (var numBr = new SolidBrush(numInk))
            using (var unitBr = new SolidBrush(unitInk))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.FormatFlags |= StringFormatFlags.NoWrap;
                float nx = rect.X + padX;
                float ny = rect.Y + Theme.S(31);
                g.DrawString(numText, numFont, numBr, nx, ny, fmt);
                if (!string.IsNullOrEmpty(unitText))
                {
                    SizeF ns = g.MeasureString(numText, numFont, PointF.Empty, fmt);
                    float ux = nx + ns.Width + Theme.Sf(4f);
                    float uy = ny + numPx - unitPx - Theme.Sf(4.5f);
                    if (ux < rect.Right - padX)
                    {
                        g.DrawString(unitText, _unitFont, unitBr, ux, uy, fmt);
                    }
                }
            }
        }

        private void EnsureMetricFonts()
        {
            float dpi = Theme.DpiScale;
            if (_numFontLg != null && Math.Abs(_cachedFontDpi - dpi) < 0.001f) return;
            DisposeMetricFonts();
            using (var fam = new FontFamily(Theme.NumberFamily))
            {
                FontStyle style = fam.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                _numFontLg = new Font(fam, Theme.Sf(33f), style, GraphicsUnit.Pixel);
                _numFontSm = new Font(fam, Theme.Sf(27f), style, GraphicsUnit.Pixel);
                _unitFont = new Font(fam, Theme.Sf(12.5f), style, GraphicsUnit.Pixel);
            }
            _cachedFontDpi = dpi;
        }

        private void DisposeMetricFonts()
        {
            if (_numFontLg != null) { _numFontLg.Dispose(); _numFontLg = null; }
            if (_numFontSm != null) { _numFontSm.Dispose(); _numFontSm = null; }
            if (_unitFont != null) { _unitFont.Dispose(); _unitFont = null; }
            _cachedFontDpi = 0f;
        }

        private static void MaskBottomRoundedCorners(Graphics g, Rectangle rect, float radius, Color backdropColor)
        {
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            if (r <= 1f) return;
            float d = r * 2f;
            using (var gp = new GraphicsPath())
            using (var br = new SolidBrush(backdropColor))
            {
                // Bottom-left exterior corner
                gp.StartFigure();
                gp.AddArc(rect.Left, rect.Bottom - d, d, d, 90f, 90f);
                gp.AddLine(rect.Left - 0.5f, rect.Bottom - r, rect.Left - 0.5f, rect.Bottom + 0.5f);
                gp.AddLine(rect.Left - 0.5f, rect.Bottom + 0.5f, rect.Left + r, rect.Bottom + 0.5f);
                gp.CloseFigure();

                // Bottom-right exterior corner
                gp.StartFigure();
                gp.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
                gp.AddLine(rect.Right - r, rect.Bottom + 0.5f, rect.Right + 0.5f, rect.Bottom + 0.5f);
                gp.AddLine(rect.Right + 0.5f, rect.Bottom + 0.5f, rect.Right + 0.5f, rect.Bottom - r);
                gp.CloseFigure();

                g.FillPath(br, gp);
            }
        }

        private static void DrawFullBleedSparkline(Graphics g, RectangleF area, IList<double> samples, Color stroke, bool isCrit, double fixedMax)
        {
            if (area.Width < 12f || area.Height < 8f) return;
            int n = samples != null ? samples.Count : 0;
            if (n < 2)
            {
                float y = area.Top + area.Height * 0.55f;
                using (var fillBr = new LinearGradientBrush(new PointF(0, y), new PointF(0, area.Bottom),
                    Color.FromArgb(isCrit ? 48 : 34, stroke), Color.FromArgb(4, stroke)))
                {
                    g.FillRectangle(fillBr, area.Left, y, area.Width, area.Bottom - y);
                }
                using (var pen = new Pen(stroke, Theme.Sf(1.9f)))
                {
                    g.DrawLine(pen, area.Left, y, area.Right, y);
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
            float padTop = Theme.Sf(6f);
            float padBot = Theme.Sf(5f);
            float usableH = Math.Max(4f, area.Height - padTop - padBot);
            for (int i = 0; i < n; i++)
            {
                float fracX = i / (float)(n - 1);
                double v = Math.Max(0.0, Math.Min(maxVal, samples[i]));
                float fracY = (float)(v / maxVal);
                pts[i] = new PointF(
                    area.Left + fracX * area.Width,
                    area.Bottom - padBot - fracY * usableH);
            }

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddLines(pts);
                fillPath.AddLine(area.Right, area.Bottom + 1f, area.Left, area.Bottom + 1f);
                fillPath.CloseFigure();
                using (var brush = new LinearGradientBrush(
                    new PointF(0, area.Top),
                    new PointF(0, area.Bottom),
                    Color.FromArgb(isCrit ? 62 : (Theme.IsDark ? 44 : 38), stroke),
                    Color.FromArgb(Theme.IsDark ? 6 : 4, stroke)))
                {
                    g.FillPath(brush, fillPath);
                }
            }

            using (var pen = new Pen(stroke, Theme.Sf(1.9f)))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, pts);
            }
        }

        private void DrawActionTile(
            Graphics g,
            Rectangle rect,
            string label,
            int iconType,
            bool active,
            bool hovered,
            Color activeBg,
            Color activeInk)
        {
            Color bg = active
                ? (hovered ? Theme.LerpColor(activeBg, Color.White, 0.12f) : activeBg)
                : (hovered ? GetTileHoverBg() : GetTileBg());
            Color ink = active ? activeInk : (hovered ? Theme.TextPrimary : Theme.TextSecondary);

            using (GraphicsPath gp = Theme.CreateRoundedRect(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), Theme.Sf(20f)))
            using (var br = new SolidBrush(bg))
            {
                g.FillPath(br, gp);
            }

            float icS = Theme.Sf(16f);
            var icRect = new RectangleF(rect.X + (rect.Width - icS) * 0.5f, rect.Y + Theme.S(11), icS, icS);
            DrawActionTileGlyph(g, icRect, iconType, active, ink);

            Font lblFont = iconType == 2 ? Theme.FontMonoMicro : (active ? Theme.FontBodyMedium : Theme.FontSmall);
            TextRenderer.DrawText(g, label, lblFont,
                new Rectangle(rect.X + Theme.S(2), rect.Y + Theme.S(32), rect.Width - Theme.S(4), Theme.S(18)),
                ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        private static void DrawActionTileGlyph(Graphics g, RectangleF r, int iconType, bool active, Color ink)
        {
            float sw = Theme.Sf(1.55f);
            using (var pen = new Pen(ink, sw))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (iconType == 0)
                {
                    // Pause / Play
                    if (active)
                    {
                        using (var br = new SolidBrush(ink))
                        {
                            PointF[] tri = new PointF[]
                            {
                                new PointF(r.Left + r.Width * 0.28f, r.Top + r.Height * 0.18f),
                                new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.50f),
                                new PointF(r.Left + r.Width * 0.28f, r.Top + r.Height * 0.82f)
                            };
                            g.FillPolygon(br, tri);
                        }
                    }
                    else
                    {
                        float bw = Theme.Sf(3.4f);
                        float bh = r.Height * 0.72f;
                        float by = r.Top + (r.Height - bh) * 0.5f;
                        g.DrawRectangle(pen, r.Left + r.Width * 0.22f, by, bw, bh);
                        g.DrawRectangle(pen, r.Right - r.Width * 0.22f - bw, by, bw, bh);
                    }
                }
                else if (iconType == 1)
                {
                    // Coffee Cup (Keep-Awake glyph matching Kora v2.4)
                    float cupW = r.Width * 0.62f;
                    float cupH = r.Height * 0.50f;
                    float cx = r.Left + r.Width * 0.12f;
                    float cy = r.Top + r.Height * 0.42f;
                    using (GraphicsPath cup = Theme.CreateRoundedRect(new RectangleF(cx, cy, cupW, cupH), Theme.Sf(2.6f)))
                    {
                        g.DrawPath(pen, cup);
                    }
                    // Handle arc
                    g.DrawArc(pen, cx + cupW - Theme.Sf(1.5f), cy + cupH * 0.14f, r.Width * 0.24f, cupH * 0.62f, -90f, 180f);
                    // Three steam wisps
                    float stTop = r.Top + r.Height * 0.08f;
                    float stBot = cy - Theme.Sf(2.5f);
                    for (int s = 0; s < 3; s++)
                    {
                        float sx = cx + cupW * (0.22f + s * 0.28f);
                        g.DrawLine(pen, sx, stTop, sx, stBot);
                    }
                }
                else if (iconType == 2)
                {
                    // Click-Through Pointer + Rays (Ctrl+Alt+L glyph matching Kora v2.4)
                    PointF tip = new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.42f);
                    PointF[] arrow = new PointF[]
                    {
                        tip,
                        new PointF(r.Left + r.Width * 0.86f, r.Top + r.Height * 0.58f),
                        new PointF(r.Left + r.Width * 0.64f, r.Top + r.Height * 0.66f),
                        new PointF(r.Left + r.Width * 0.56f, r.Top + r.Height * 0.88f)
                    };
                    g.DrawPolygon(pen, arrow);
                    // 3 micro rays around tip
                    g.DrawLine(pen, r.Left + r.Width * 0.42f, r.Top + r.Height * 0.10f, r.Left + r.Width * 0.42f, r.Top + r.Height * 0.24f);
                    g.DrawLine(pen, r.Left + r.Width * 0.12f, r.Top + r.Height * 0.42f, r.Left + r.Width * 0.26f, r.Top + r.Height * 0.42f);
                    g.DrawLine(pen, r.Left + r.Width * 0.18f, r.Top + r.Height * 0.18f, r.Left + r.Width * 0.29f, r.Top + r.Height * 0.29f);
                }
                else
                {
                    // Main Window glyph (rounded window frame + top title bar)
                    var wr = new RectangleF(r.Left + r.Width * 0.08f, r.Top + r.Height * 0.14f, r.Width * 0.84f, r.Height * 0.72f);
                    using (GraphicsPath wp = Theme.CreateRoundedRect(wr, Theme.Sf(2.8f)))
                    {
                        g.DrawPath(pen, wp);
                    }
                    g.DrawLine(pen, wr.Left, wr.Top + wr.Height * 0.34f, wr.Right, wr.Top + wr.Height * 0.34f);
                }
            }
        }

        private static void DrawThreeDots(Graphics g, Rectangle rect, Color ink)
        {
            float d = Theme.Sf(3f);
            float cy = rect.Y + (rect.Height - d) * 0.5f;
            float cx = rect.X + rect.Width * 0.5f;
            float step = Theme.Sf(5.2f);
            using (var br = new SolidBrush(ink))
            {
                g.FillEllipse(br, cx - step - d * 0.5f, cy, d, d);
                g.FillEllipse(br, cx - d * 0.5f, cy, d, d);
                g.FillEllipse(br, cx + step - d * 0.5f, cy, d, d);
            }
        }

        private static MetricSeverity MaxSeverity(MetricSeverity a, MetricSeverity b)
        {
            return ((int)a >= (int)b) ? a : b;
        }

        private static void SplitValueAndUnit(string text, out string numPart, out string unitPart)
        {
            if (string.IsNullOrEmpty(text) || text == "—")
            {
                numPart = "—";
                unitPart = "";
                return;
            }
            string s = text.Trim();
            int split = 0;
            while (split < s.Length && (char.IsDigit(s[split]) || s[split] == '.' || s[split] == '-'))
                split++;
            if (split <= 0)
            {
                numPart = s;
                unitPart = "";
                return;
            }
            numPart = s.Substring(0, split);
            unitPart = s.Substring(split).Trim();
        }

        private string FormatMemUsedGb()
        {
            if (_frame == null || _frame.Activity == null || !_frame.Activity.MemoryUsedBytes.HasValue)
                return "";
            double usedGb = _frame.Activity.MemoryUsedBytes.Value / (1024.0 * 1024.0 * 1024.0);
            return usedGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        private static string FormatShortUpRate(MetricReading up)
        {
            if (!up.HasValue || string.IsNullOrEmpty(up.ValueText)) return "0";
            string s = up.ValueText.Replace("GB/s", "G").Replace("MB/s", "M").Replace("KB/s", "K").Replace("B/s", "B").Trim();
            return s;
        }

        private static string FormatProcessMem(long? bytes)
        {
            if (!bytes.HasValue || bytes.Value <= 0) return "—";
            double mb = bytes.Value / (1024.0 * 1024.0);
            if (mb >= 1024.0)
                return (mb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            return Math.Round(mb).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeMetricFonts();
                Region oldReg = Region;
                Region = null;
                if (oldReg != null) oldReg.Dispose();
                try { _tip.Dispose(); } catch (Exception) { }
            }
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
