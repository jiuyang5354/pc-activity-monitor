using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class HardwarePowerView : Control, IAnimatable
    {
        private sealed class SplitBadgeItem
        {
            public string Label;
            public string Value;
            public Color ValueColor;
            public Color? DotColor;
            public Rectangle Bounds;
        }

        private sealed class VolumeTileSlot
        {
            public StorageVolumeInfo Volume;
            public Rectangle TileBounds;
            public Rectangle OpenButtonBounds;
        }

        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly List<SplitBadgeItem> _powerBadges = new List<SplitBadgeItem>();
        private readonly List<VolumeTileSlot> _volumeSlots = new List<VolumeTileSlot>();
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly GridBeamField _gridBeam = new GridBeamField();
        private readonly PulseWaveList _pulses = new PulseWaveList();
        private float _ambientPaintAccum;
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        private SystemHardwareSnapshot _snapshot;
        private double? _cpuPercent;
        private double? _memPercent;
        private ulong? _memUsedBytes;
        private ulong? _memTotalBytes;
        private int _tcpCount;
        private int _udpCount;

        private Rectangle _powerCardBounds;
        private Rectangle _storageCardBounds;
        private Rectangle _displayCardBounds;
        private Rectangle _networkCardBounds;
        private Rectangle _powerNarrativeBounds;
        private Rectangle _powerQuickMetaBounds;
        private int _powerBodyTopY;
        private bool _powerStackedHero;
        private int _contentHeight;

        private int _hoveredVolumeIndex = -1;
        private int _hoveredOpenIndex = -1;
        private int _pressedOpenIndex = -1;

        public event EventHandler<string> OpenVolumeRequested;

        public HardwarePowerView()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "硬件与电源仪表盘";
            BackColor = Theme.Canvas;

            _uiaRoot = new UiaHostRoot(this, "硬件与电源", ControlType.Group.Id, BuildUiaNodes);
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.Canvas;
                RecomputeLayout();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public void PlayEntrance()
        {
            if (IsDisposed) return;
            _gridBeam.TriggerBurst(1.25f);
            AnimationScheduler.Wake();
            Invalidate();
        }

        public void TriggerPulse()
        {
            if (IsDisposed) return;
            _gridBeam.TriggerBurst(1.30f);
            if (!_powerCardBounds.IsEmpty)
            {
                Rectangle pc = ShiftToClient(_powerCardBounds);
                _pulses.Spawn(pc.X + pc.Width * 0.5f, pc.Y + pc.Height * 0.5f, Math.Max(pc.Width, pc.Height) * 0.55f, Theme.Accent, 0.58f);
            }
            AnimationScheduler.Wake();
            Invalidate();
        }

        public bool Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;
            _gridBeam.Step(dt);
            bool sp = _spotlight.Step(dt);
            bool pw = _pulses.Step(dt);
            if (sp || pw || _gridBeam.BurstStrength > 0.05f)
            {
                _ambientPaintAccum = 0f;
                Invalidate();
            }
            else
            {
                _ambientPaintAccum += dt;
                if (_ambientPaintAccum >= 0.050f)
                {
                    _ambientPaintAccum = 0f;
                    int headerH = Theme.S(42);
                    int strip = Theme.S(10);
                    Rectangle[] cards = new Rectangle[] { _powerCardBounds, _storageCardBounds, _displayCardBounds, _networkCardBounds };
                    for (int i = 0; i < cards.Length; i++)
                    {
                        if (cards[i].Width <= 0) continue;
                        Rectangle c = ShiftToClient(cards[i]);
                        if (c.IntersectsWith(ClientRectangle))
                        {
                            Invalidate(new Rectangle(c.X, c.Y + headerH - strip / 2, c.Width, strip));
                        }
                    }
                }
            }
            return true;
        }

        public void UpdateSnapshot(
            SystemHardwareSnapshot hw,
            double? cpuPercent,
            double? memPercent,
            ulong? memUsedBytes,
            ulong? memTotalBytes,
            int tcpCount,
            int udpCount)
        {
            _snapshot = hw;
            _cpuPercent = cpuPercent;
            _memPercent = memPercent;
            _memUsedBytes = memUsedBytes;
            _memTotalBytes = memTotalBytes;
            _tcpCount = Math.Max(0, tcpCount);
            _udpCount = Math.Max(0, udpCount);

            RecomputeLayout();
            if (_hoveredVolumeIndex >= _volumeSlots.Count) _hoveredVolumeIndex = -1;
            if (_hoveredOpenIndex >= _volumeSlots.Count) _hoveredOpenIndex = -1;
            if (_pressedOpenIndex >= _volumeSlots.Count) _pressedOpenIndex = -1;
            Invalidate();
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

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m))
                return;
            base.WndProc(ref m);
        }

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>();
            if (IsDisposed || !Visible) return nodes;

            Rectangle vp = ClientRectangle;
            if (vp.Width <= 0 || vp.Height <= 0) return nodes;

            Rectangle powerScreen = ShiftToClient(_powerCardBounds);
            Rectangle powerClip = Rectangle.Intersect(powerScreen, vp);
            nodes.Add(new UiaVirtualNode
            {
                StableId = "hw:power-summary",
                Name = "电源与充电状态",
                ControlTypeId = ControlType.Pane.Id,
                ClientBounds = powerClip,
                IsSelected = false,
                IsOffscreen = powerClip.Width <= 0 || powerClip.Height <= 0,
                InvokeAction = null
            });

            for (int i = 0; i < _volumeSlots.Count; i++)
            {
                VolumeTileSlot slot = _volumeSlots[i];
                if (slot == null || slot.Volume == null) continue;
                StorageVolumeInfo vol = slot.Volume;
                string rootPath = vol.RootPath ?? "";
                string volName = (vol.Name ?? "") + " " + (vol.Label ?? "");
                Rectangle btnClient = ShiftToClient(slot.OpenButtonBounds);
                Rectangle btnClip = Rectangle.Intersect(btnClient, vp);
                int capturedIndex = i;

                nodes.Add(new UiaVirtualNode
                {
                    StableId = "hw:vol-open:" + (string.IsNullOrEmpty(rootPath) ? i.ToString(CultureInfo.InvariantCulture) : rootPath),
                    Name = "打开 " + volName.Trim(),
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = btnClip,
                    IsSelected = false,
                    IsOffscreen = btnClip.Width <= 0 || btnClip.Height <= 0,
                    InvokeAction = delegate
                    {
                        if (IsDisposed) return;
                        EnsureVolumeVisible(capturedIndex);
                        RaiseOpenVolume(rootPath);
                    }
                });
            }

            return nodes;
        }

        private void EnsureVolumeVisible(int index)
        {
            if (index < 0 || index >= _volumeSlots.Count || _scroll == null) return;
            Rectangle tile = _volumeSlots[index].TileBounds;
            _scroll.EnsureVisible(Math.Max(0, tile.Top - Theme.S(12)), tile.Bottom + Theme.S(12));
            Invalidate();
        }

        private void RaiseOpenVolume(string rootPath)
        {
            if (string.IsNullOrEmpty(rootPath)) return;
            EventHandler<string> handler = OpenVolumeRequested;
            if (handler != null) handler(this, rootPath);
        }

        private Rectangle ShiftToClient(Rectangle contentRect)
        {
            int offset = _scroll == null ? 0 : _scroll.ScrollOffset;
            return new Rectangle(contentRect.X, contentRect.Y - offset, contentRect.Width, contentRect.Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_scroll == null || _powerBadges == null || _volumeSlots == null) return;
            RecomputeLayout();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Up || code == Keys.Down || code == Keys.PageUp ||
                code == Keys.PageDown || code == Keys.Home || code == Keys.End)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_scroll != null && _scroll.IsScrollable)
            {
                int step = Theme.S(56);
                int page = Math.Max(step, ClientSize.Height - Theme.S(64));
                int old = _scroll.ScrollOffset;
                if (e.KeyCode == Keys.Up) { _scroll.ScrollOffset = old - step; e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { _scroll.ScrollOffset = old + step; e.Handled = true; }
                else if (e.KeyCode == Keys.PageUp) { _scroll.ScrollOffset = old - page; e.Handled = true; }
                else if (e.KeyCode == Keys.PageDown) { _scroll.ScrollOffset = old + page; e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { _scroll.ScrollOffset = 0; e.Handled = true; }
                else if (e.KeyCode == Keys.End) { _scroll.ScrollOffset = _scroll.MaxScroll; e.Handled = true; }
                if (_scroll.ScrollOffset != old) Invalidate();
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll != null && _scroll.HandleMouseWheel(e.Delta, Theme.S(64)))
            {
                UpdateHoverState(e.Location);
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button != MouseButtons.Left)
            {
                base.OnMouseDown(e);
                return;
            }

            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                Invalidate();
                return;
            }

            int btnIdx = HitVolumeOpenButton(e.Location);
            if (btnIdx >= 0)
            {
                _pressedOpenIndex = btnIdx;
                _pulses.Spawn(e.X, e.Y, Theme.Sf(110f), Theme.Accent, 0.45f);
                _gridBeam.TriggerBurst(0.85f);
                Invalidate();
                return;
            }

            _pulses.Spawn(e.X, e.Y, Theme.Sf(140f), Theme.Accent, 0.50f);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _spotlight.OnMove(e.Location);
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseMove(e.Location, track))
            {
                Invalidate();
            }
            if (_scroll.IsDragging)
            {
                base.OnMouseMove(e);
                return;
            }

            if (UpdateHoverState(e.Location))
            {
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool dirty = _scroll.HandleMouseUp();
            if (_pressedOpenIndex >= 0)
            {
                int releasedIdx = _pressedOpenIndex;
                _pressedOpenIndex = -1;
                dirty = true;

                int hitBtn = HitVolumeOpenButton(e.Location);
                if (hitBtn == releasedIdx && releasedIdx < _volumeSlots.Count && _volumeSlots[releasedIdx].Volume != null)
                {
                    RaiseOpenVolume(_volumeSlots[releasedIdx].Volume.RootPath);
                }
            }
            if (dirty) Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _spotlight.OnLeave();
            bool dirty = _scroll.HandleMouseLeave();
            if (_hoveredVolumeIndex != -1 || _hoveredOpenIndex != -1 || _pressedOpenIndex != -1)
            {
                _hoveredVolumeIndex = -1;
                _hoveredOpenIndex = -1;
                _pressedOpenIndex = -1;
                dirty = true;
            }
            Cursor = Cursors.Default;
            if (dirty) Invalidate();
            base.OnMouseLeave(e);
        }

        private bool UpdateHoverState(Point clientPt)
        {
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.IsScrollable && track.Contains(clientPt))
            {
                bool had = _hoveredVolumeIndex != -1 || _hoveredOpenIndex != -1;
                _hoveredVolumeIndex = -1;
                _hoveredOpenIndex = -1;
                Cursor = Cursors.Default;
                return had;
            }

            int nextVol = HitVolumeTile(clientPt);
            int nextBtn = HitVolumeOpenButton(clientPt);
            if (_pressedOpenIndex >= 0 && nextBtn != _pressedOpenIndex)
            {
                _pressedOpenIndex = -1;
            }
            Cursor = nextBtn >= 0 ? Cursors.Hand : Cursors.Default;

            bool changed = nextVol != _hoveredVolumeIndex || nextBtn != _hoveredOpenIndex;
            _hoveredVolumeIndex = nextVol;
            _hoveredOpenIndex = nextBtn;
            return changed;
        }

        private int HitVolumeTile(Point clientPt)
        {
            for (int i = 0; i < _volumeSlots.Count; i++)
            {
                if (ShiftToClient(_volumeSlots[i].TileBounds).Contains(clientPt))
                    return i;
            }
            return -1;
        }

        private int HitVolumeOpenButton(Point clientPt)
        {
            for (int i = 0; i < _volumeSlots.Count; i++)
            {
                if (ShiftToClient(_volumeSlots[i].OpenButtonBounds).Contains(clientPt))
                    return i;
            }
            return -1;
        }

        private void RecomputeLayout()
        {
            bool prevScrollable = _scroll.IsScrollable;
            int contentH = ComputeLayoutPass(prevScrollable);
            _scroll.UpdateMetrics(contentH, Math.Max(0, ClientSize.Height));
            if (_scroll.IsScrollable != prevScrollable)
            {
                contentH = ComputeLayoutPass(_scroll.IsScrollable);
                _scroll.UpdateMetrics(contentH, Math.Max(0, ClientSize.Height));
            }
            _contentHeight = contentH;
        }

        private int ComputeLayoutPass(bool assumeScrollable)
        {
            int scrollReserve = assumeScrollable ? Theme.S(14) : 0;
            int viewportW = Math.Max(Theme.S(260), (ClientSize.Width > 0 ? ClientSize.Width : Theme.S(640)) - scrollReserve);
            int pad = viewportW < Theme.S(520) ? Theme.S(12) : Theme.S(16);
            int gap = Theme.S(12);
            int headerH = Theme.S(42);
            int maxContentW = Theme.S(1760);
            int availW = Math.Min(maxContentW, Math.Max(Theme.S(236), viewportW - pad * 2));
            int contentX = (viewportW - availW) / 2;

            int curY = pad;

            // --- Card 1: Battery & Power Intelligence ---
            BuildPowerBadges();
            int cardPadX = availW < Theme.S(480) ? Theme.S(12) : Theme.S(16);
            int innerW = Math.Max(Theme.S(200), availW - cardPadX * 2);
            int heroW = Theme.S(112);
            int heroGap = Theme.S(16);
            _powerStackedHero = availW < Theme.S(480);

            int bodyTop = curY + headerH + Theme.S(14);
            _powerBodyTopY = bodyTop;

            int textX = _powerStackedHero ? (contentX + cardPadX) : (contentX + cardPadX + heroW + heroGap);
            int textW = _powerStackedHero ? innerW : Math.Max(Theme.S(120), innerW - heroW - heroGap);
            int textTopY = _powerStackedHero ? (bodyTop + Theme.S(50)) : bodyTop;

            string narrative = GetPowerNarrative();
            Size narSize = TextRenderer.MeasureText(narrative, Theme.FontBody,
                new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int narH = Math.Max(Theme.S(22), narSize.Height + Theme.S(2));

            string quickMeta = BuildQuickSystemMeta();
            int quickMetaH = string.IsNullOrEmpty(quickMeta) ? 0 : Theme.S(20);

            _powerNarrativeBounds = new Rectangle(textX, textTopY, textW, narH);
            _powerQuickMetaBounds = new Rectangle(textX, textTopY + narH + Theme.S(4), textW, quickMetaH);

            int textBottomY = textTopY + narH + (quickMetaH > 0 ? quickMetaH + Theme.S(6) : 0);
            int topSectionBottom = Math.Max(bodyTop + Theme.S(52), textBottomY);

            // Layout wrapping #518 Split Badges
            int badgeStartY = topSectionBottom + Theme.S(14);
            int badgeH = Theme.S(26);
            int badgeGapX = Theme.S(8);
            int badgeGapY = Theme.S(6);
            int bx = contentX + cardPadX;
            int by = badgeStartY;
            int maxRight = contentX + availW - cardPadX;

            for (int i = 0; i < _powerBadges.Count; i++)
            {
                SplitBadgeItem b = _powerBadges[i];
                int bw = Math.Min(innerW, Theme.MeasureSplitBadgeWidth(b.Label, b.Value, b.DotColor.HasValue));
                if (bx > contentX + cardPadX && bx + bw > maxRight)
                {
                    bx = contentX + cardPadX;
                    by += badgeH + badgeGapY;
                }
                b.Bounds = new Rectangle(bx, by, bw, badgeH);
                bx += bw + badgeGapX;
            }

            int badgesBottom = _powerBadges.Count > 0 ? (by + badgeH) : topSectionBottom;
            int powerCardH = (badgesBottom - curY) + Theme.S(16);
            _powerCardBounds = new Rectangle(contentX, curY, availW, powerCardH);
            curY += powerCardH + gap;

            // --- Card 2: Storage & External Drives ---
            _volumeSlots.Clear();
            List<StorageVolumeInfo> vols = (_snapshot != null && _snapshot.Volumes != null)
                ? _snapshot.Volumes
                : null;
            int volCount = vols == null ? 0 : vols.Count;
            int storageBodyH;
            if (volCount == 0)
            {
                storageBodyH = Theme.S(64);
            }
            else
            {
                int cols = availW < Theme.S(560) ? 1 : ((volCount >= 3 && availW >= Theme.S(1020)) ? 3 : 2);
                int tileGap = Theme.S(10);
                int tileH = Theme.S(88);
                int tileW = (innerW - tileGap * (cols - 1)) / cols;
                int rows = (volCount + cols - 1) / cols;
                int gridStartY = curY + headerH + Theme.S(14);
                int btnW = Theme.S(64);
                int btnH = Theme.S(24);
                int tilePad = Theme.S(12);

                for (int i = 0; i < volCount; i++)
                {
                    int col = i % cols;
                    int row = i / cols;
                    int tx = contentX + cardPadX + col * (tileW + tileGap);
                    int tw = (col == cols - 1) ? (innerW - col * (tileW + tileGap)) : tileW;
                    int ty = gridStartY + row * (tileH + tileGap);
                    var tileRect = new Rectangle(tx, ty, tw, tileH);
                    var openBtnRect = new Rectangle(tileRect.Right - tilePad - btnW, tileRect.Y + tilePad, btnW, btnH);

                    _volumeSlots.Add(new VolumeTileSlot
                    {
                        Volume = vols[i],
                        TileBounds = tileRect,
                        OpenButtonBounds = openBtnRect
                    });
                }

                storageBodyH = Theme.S(14) + rows * tileH + Math.Max(0, rows - 1) * tileGap + Theme.S(16);
            }

            _storageCardBounds = new Rectangle(contentX, curY, availW, headerH + storageBodyH);
            curY += _storageCardBounds.Height + gap;

            // --- Row 3: Displays & Network (side-by-side >= 640 DIP, stacked below) ---
            int dispCount = (_snapshot != null && _snapshot.Displays != null) ? _snapshot.Displays.Count : 0;
            int netCount = (_snapshot != null && _snapshot.Adapters != null) ? _snapshot.Adapters.Count : 0;

            int dispRowH = Theme.S(52);
            int netRowH = Theme.S(52);
            int dispBodyH = dispCount == 0 ? Theme.S(76) : (Theme.S(8) + dispCount * dispRowH + Theme.S(10));
            int netThroughputH = Theme.S(52);
            int netListH = netCount == 0 ? Theme.S(56) : (netCount * netRowH + Theme.S(6));
            int netBodyH = Theme.S(14) + netThroughputH + Theme.S(10) + netListH + Theme.S(8);

            bool stacked = availW < Theme.S(640);
            if (stacked)
            {
                _displayCardBounds = new Rectangle(contentX, curY, availW, headerH + dispBodyH);
                curY += _displayCardBounds.Height + gap;
                _networkCardBounds = new Rectangle(contentX, curY, availW, headerH + netBodyH);
                curY += _networkCardBounds.Height + pad;
            }
            else
            {
                int leftW = (availW - gap) / 2;
                int rightW = availW - gap - leftW;
                int rowH = Math.Max(headerH + dispBodyH, headerH + netBodyH);
                _displayCardBounds = new Rectangle(contentX, curY, leftW, rowH);
                _networkCardBounds = new Rectangle(contentX + leftW + gap, curY, rightW, rowH);
                curY += rowH + pad;
            }

            return curY;
        }

        private void BuildPowerBadges()
        {
            _powerBadges.Clear();
            PowerIntelligenceSnapshot p = _snapshot == null ? null : _snapshot.Power;

            // 1. Health
            string healthVal = "—";
            Color healthColor = Theme.TextMuted;
            Color? healthDot = null;
            if (p != null && p.HealthPercent.HasValue)
            {
                double h = p.HealthPercent.Value;
                healthVal = h.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                if (h >= 80.0) { healthColor = Theme.Emerald; healthDot = Theme.Emerald; }
                else if (h >= 60.0) { healthColor = Theme.Amber; healthDot = Theme.Amber; }
                else { healthColor = Theme.Red; healthDot = Theme.Red; }
            }
            _powerBadges.Add(new SplitBadgeItem
            {
                Label = "健康度",
                Value = healthVal,
                ValueColor = healthColor,
                DotColor = healthDot
            });

            // 2. Real-time wattage
            string wattVal = "—";
            Color wattColor = Theme.TextMuted;
            Color? wattDot = null;
            if (p != null && p.PowerWatts.HasValue)
            {
                double w = p.PowerWatts.Value;
                if (w > 0.05)
                {
                    wattVal = "+" + w.ToString("0.0", CultureInfo.InvariantCulture) + " W";
                    wattColor = Theme.Emerald;
                    wattDot = Theme.Emerald;
                }
                else if (w < -0.05)
                {
                    wattVal = w.ToString("0.0", CultureInfo.InvariantCulture) + " W";
                    wattColor = Theme.Amber;
                    wattDot = Theme.Amber;
                }
                else
                {
                    wattVal = "0.0 W";
                    wattColor = Theme.TextPrimary;
                    wattDot = Theme.Accent;
                }
            }
            _powerBadges.Add(new SplitBadgeItem
            {
                Label = "实时功率",
                Value = wattVal,
                ValueColor = wattColor,
                DotColor = wattDot
            });

            // 3. Voltage
            string voltVal = (p != null && p.VoltageVolts.HasValue)
                ? (p.VoltageVolts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " V")
                : "—";
            _powerBadges.Add(new SplitBadgeItem
            {
                Label = "电压",
                Value = voltVal,
                ValueColor = (p != null && p.VoltageVolts.HasValue) ? Theme.TextPrimary : Theme.TextMuted,
                DotColor = null
            });

            // 4. Capacity (Full / Design Wh) when available
            if (p != null && p.FullChargedCapacityMwh.HasValue && p.DesignCapacityMwh.HasValue && p.DesignCapacityMwh.Value > 0)
            {
                double fullWh = p.FullChargedCapacityMwh.Value / 1000.0;
                double designWh = p.DesignCapacityMwh.Value / 1000.0;
                _powerBadges.Add(new SplitBadgeItem
                {
                    Label = "容量",
                    Value = fullWh.ToString("0.0", CultureInfo.InvariantCulture) + "/" + designWh.ToString("0.0", CultureInfo.InvariantCulture) + " Wh",
                    ValueColor = Theme.TextPrimary,
                    DotColor = null
                });
            }

            // 5. System uptime
            string uptimeVal = _snapshot != null ? FormatUptime(_snapshot.UptimeSeconds) : "—";
            _powerBadges.Add(new SplitBadgeItem
            {
                Label = "系统运行",
                Value = uptimeVal,
                ValueColor = _snapshot != null ? Theme.TextPrimary : Theme.TextMuted,
                DotColor = null
            });
        }

        private string GetPowerNarrative()
        {
            if (_snapshot == null || _snapshot.Power == null || string.IsNullOrEmpty(_snapshot.Power.StatusNarrative))
                return "正在采集本机电池健康度、供电功率与硬件遥测快照...";
            return _snapshot.Power.StatusNarrative;
        }

        private string BuildQuickSystemMeta()
        {
            var parts = new List<string>();
            if (_cpuPercent.HasValue)
            {
                parts.Add("CPU " + _cpuPercent.Value.ToString("0", CultureInfo.InvariantCulture) + "%");
            }
            if (_memPercent.HasValue)
            {
                string mem = "内存 " + _memPercent.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
                if (_memUsedBytes.HasValue && _memTotalBytes.HasValue && _memTotalBytes.Value > 0)
                {
                    mem += " (" + FormatBytes((long)_memUsedBytes.Value) + " / " + FormatBytes((long)_memTotalBytes.Value) + ")";
                }
                parts.Add(mem);
            }
            if (_snapshot != null && !string.IsNullOrEmpty(_snapshot.PrimaryNetName))
            {
                parts.Add(_snapshot.PrimaryNetName);
            }
            return parts.Count > 0 ? string.Join(" | ", parts.ToArray()) : "";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(Theme.Canvas))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            if (_powerCardBounds.Width <= 0) RecomputeLayout();

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(ClientRectangle, CombineMode.Intersect);
                DrawPowerCard(g);
                DrawStorageCard(g);
                DrawDisplaysCard(g);
                DrawNetworkCard(g);
            }
            finally
            {
                g.Restore(st);
            }

            _scroll.Draw(g, _scroll.GetTrackBounds(ClientRectangle));
        }

        private void DrawCardHeader(Graphics g, Rectangle card, IconKind icon, Color iconColor, string title, out int rightAvailableX)
        {
            int headerH = Theme.S(42);
            int padX = Theme.S(16);
            float iconS = Theme.Sf(16f);
            Icons.Draw(g, icon, new RectangleF(card.X + padX, card.Y + (headerH - iconS) * 0.5f, iconS, iconS),
                iconColor, Theme.Sf(1.5f));

            int titleX = card.X + padX + Theme.S(24);
            int titleW = TextRenderer.MeasureText(title, Theme.FontSection, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(6);
            TextRenderer.DrawText(g, title, Theme.FontSection,
                new Rectangle(titleX, card.Y, Math.Min(titleW, Math.Max(Theme.S(60), card.Width - padX * 2 - Theme.S(24))), headerH),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            rightAvailableX = titleX + titleW + Theme.S(8);

            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, card.X + 1, card.Y + headerH, card.Right - 2, card.Y + headerH);
            }
            _gridBeam.DrawBeamsOnLines(g, new RectangleF(card.X, card.Y + headerH - Theme.Sf(6f), card.Width, Theme.Sf(12f)),
                new float[] { card.Y + headerH }, null, Theme.IsDark ? 0.78f : 0.62f);
            if (_pulses.HasActive)
            {
                _pulses.Draw(g, card);
            }
        }

        private void DrawPowerCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_powerCardBounds);
            if (!card.IntersectsWith(ClientRectangle)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                _spotlight, Theme.Accent, false, true, 4f);

            PowerIntelligenceSnapshot p = _snapshot == null ? null : _snapshot.Power;
            Color pillFill = Theme.MutedFill;
            Color pillBorder = Theme.MutedBorder;
            Color pillInk = Theme.TextMuted;
            Color iconColor = Theme.Accent;
            string headline = "等待采集";

            if (p != null)
            {
                headline = string.IsNullOrEmpty(p.StatusHeadline) ? "电源状态正常" : p.StatusHeadline;
                if (p.IsCharging)
                {
                    pillFill = Theme.EmeraldFill;
                    pillBorder = Theme.EmeraldBorder;
                    pillInk = Theme.Emerald;
                    iconColor = Theme.Emerald;
                }
                else if (p.OnAcPower)
                {
                    pillFill = Theme.AccentFill;
                    pillBorder = Theme.AccentBorder;
                    pillInk = Theme.Accent;
                    iconColor = Theme.Accent;
                }
                else
                {
                    bool low = p.Percent.HasValue && p.Percent.Value <= 20;
                    pillFill = low ? Theme.RedFill : Theme.AmberFill;
                    pillBorder = low ? Theme.RedBorder : Theme.AmberBorder;
                    pillInk = low ? Theme.Red : Theme.Amber;
                    iconColor = low ? Theme.Red : Theme.Amber;
                }
            }

            int rightMinX;
            DrawCardHeader(g, card, IconKind.Battery, iconColor, "电源与充电智能", out rightMinX);

            // Right status pill in header
            int headerH = Theme.S(42);
            int pillH = Theme.S(22);
            int pillW = TextRenderer.MeasureText(headline, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(18);
            int maxPillW = Math.Max(0, card.Right - Theme.S(16) - rightMinX);
            if (maxPillW >= Theme.S(48))
            {
                int drawW = Math.Min(pillW, maxPillW);
                var pillRect = new RectangleF(card.Right - Theme.S(16) - drawW, card.Y + (headerH - pillH) * 0.5f, drawW, pillH);
                Theme.DrawBadge(g, pillRect, headline, Theme.FontMicro, pillFill, pillBorder, pillInk);
            }

            // Left hero metric + flat battery bar
            int offset = _scroll.ScrollOffset;
            int bodyY = _powerBodyTopY - offset;
            int heroPadX = card.Width < Theme.S(480) ? Theme.S(12) : Theme.S(16);
            int heroX = card.X + heroPadX;
            int heroW = _powerStackedHero ? Math.Max(Theme.S(112), card.Width - heroPadX * 2) : Theme.S(112);

            string heroText = "—";
            Color heroInk = Theme.TextPrimary;
            bool showBar = false;
            double barPct = 0.0;
            Color barColor = Theme.Accent;

            if (p != null)
            {
                if (!p.HasBattery)
                {
                    heroText = "AC";
                    heroInk = Theme.Accent;
                }
                else
                {
                    int pct = p.Percent.HasValue ? p.Percent.Value : 0;
                    heroText = p.Percent.HasValue ? (pct.ToString(CultureInfo.InvariantCulture) + "%") : "—";
                    showBar = p.Percent.HasValue;
                    barPct = Math.Max(0.0, Math.Min(100.0, pct));
                    if (p.IsCharging)
                    {
                        heroInk = Theme.Emerald;
                        barColor = Theme.Emerald;
                    }
                    else if (pct <= 15)
                    {
                        heroInk = Theme.Red;
                        barColor = Theme.Red;
                    }
                    else if (pct <= 30)
                    {
                        heroInk = Theme.Amber;
                        barColor = Theme.Amber;
                    }
                    else
                    {
                        heroInk = Theme.TextPrimary;
                        barColor = Theme.Accent;
                    }
                }
            }

            TextRenderer.DrawText(g, heroText, Theme.FontMonoHero,
                new Rectangle(heroX, bodyY - Theme.S(2), heroW, Theme.S(30)),
                heroInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            if (showBar)
            {
                int barY = bodyY + Theme.S(34);
                int barH = Theme.S(6);
                DrawFlatProgressBar(g, new RectangleF(heroX, barY, heroW - Theme.S(8), barH), barPct / 100.0, barColor);
            }
            else
            {
                string subCaption = (p != null && !p.HasBattery) ? "外部电源直供" : "电池遥测待命";
                TextRenderer.DrawText(g, subCaption, Theme.FontMicro,
                    new Rectangle(heroX, bodyY + Theme.S(32), heroW, Theme.S(16)),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }

            // Narrative & system quick line
            Rectangle narRect = ShiftToClient(_powerNarrativeBounds);
            TextRenderer.DrawText(g, GetPowerNarrative(), Theme.FontBody, narRect, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            string quickMeta = BuildQuickSystemMeta();
            if (!string.IsNullOrEmpty(quickMeta) && _powerQuickMetaBounds.Height > 0)
            {
                Rectangle metaRect = ShiftToClient(_powerQuickMetaBounds);
                TextRenderer.DrawText(g, quickMeta, Theme.FontMonoMicro, metaRect, Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }

            // Wrapping 21st.dev #518 Tremor Split Badges
            for (int i = 0; i < _powerBadges.Count; i++)
            {
                SplitBadgeItem b = _powerBadges[i];
                Rectangle br = ShiftToClient(b.Bounds);
                if (!br.IntersectsWith(ClientRectangle)) continue;
                Theme.DrawSplitBadge(g, br, b.Label, b.Value, b.ValueColor, b.DotColor);
            }
        }

        private void DrawStorageCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_storageCardBounds);
            if (!card.IntersectsWith(ClientRectangle)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                _spotlight, Theme.Accent, false, true, 4f);

            int totalVols = _volumeSlots.Count;
            int externalVols = 0;
            for (int i = 0; i < totalVols; i++)
            {
                if (_volumeSlots[i].Volume != null && _volumeSlots[i].Volume.IsRemovable)
                    externalVols++;
            }

            int rightMinX;
            DrawCardHeader(g, card, IconKind.Storage, Theme.Accent, "存储卷与外置硬盘", out rightMinX);

            int headerH = Theme.S(42);
            int pillH = Theme.S(22);
            int cursorRight = card.Right - Theme.S(16);

            string countText = totalVols.ToString(CultureInfo.InvariantCulture) + " 个就绪卷";
            int countW = MeasureMicroTextWidth(countText) + Theme.S(16);
            if (cursorRight - countW >= rightMinX)
            {
                var countRect = new RectangleF(cursorRight - countW, card.Y + (headerH - pillH) * 0.5f, countW, pillH);
                Theme.DrawBadge(g, countRect, countText, Theme.FontMicro, Theme.Well, Theme.Hairline, Theme.TextSecondary);
                cursorRight -= countW + Theme.S(6);
            }

            if (externalVols > 0)
            {
                string extText = externalVols.ToString(CultureInfo.InvariantCulture) + " 个外置";
                int extW = MeasureMicroTextWidth(extText) + Theme.S(16);
                if (cursorRight - extW >= rightMinX)
                {
                    var extRect = new RectangleF(cursorRight - extW, card.Y + (headerH - pillH) * 0.5f, extW, pillH);
                    Theme.DrawBadge(g, extRect, extText, Theme.FontMicro, Theme.AccentFill, Theme.AccentBorder, Theme.Accent);
                }
            }

            if (totalVols == 0)
            {
                Rectangle emptyRect = new Rectangle(card.X + Theme.S(16), card.Y + headerH, card.Width - Theme.S(32), card.Height - headerH);
                TextRenderer.DrawText(g, "正在扫描本地与外置存储卷...", Theme.FontBody, emptyRect, Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            for (int i = 0; i < totalVols; i++)
            {
                VolumeTileSlot slot = _volumeSlots[i];
                StorageVolumeInfo vol = slot.Volume;
                if (vol == null) continue;

                Rectangle tile = ShiftToClient(slot.TileBounds);
                if (!tile.IntersectsWith(ClientRectangle)) continue;

                bool tileHovered = i == _hoveredVolumeIndex;
                Color tileBorder = tileHovered ? Theme.HairlineStrong : Theme.Hairline;
                LatticeChrome.DrawLatticeCard(g, tile, Theme.Well, tileBorder,
                    _spotlight, vol.LowSpaceWarning ? Theme.Amber : Theme.Accent, tileHovered, tileHovered, 4f);

                int pad = Theme.S(12);
                Rectangle btnRect = ShiftToClient(slot.OpenButtonBounds);
                bool btnHovered = i == _hoveredOpenIndex;
                bool btnPressed = i == _pressedOpenIndex;

                // Crisp flat 6px "打开" button
                Color btnFill = btnPressed ? Theme.Picked : (btnHovered ? Theme.RaisedHover : Theme.CardSurface);
                Color btnBorder = (btnHovered || btnPressed) ? Theme.HairlineStrong : Theme.Hairline;
                Theme.DrawRoundedCard(g, btnRect, Theme.Sf(6f), btnFill, btnBorder, false);

                float fIconS = Theme.Sf(12f);
                Icons.Draw(g, IconKind.FolderOpen,
                    new RectangleF(btnRect.X + Theme.Sf(9f), btnRect.Y + (btnRect.Height - fIconS) * 0.5f, fIconS, fIconS),
                    btnHovered ? Theme.Accent : Theme.TextSecondary, Theme.Sf(1.35f));

                TextRenderer.DrawText(g, "打开", Theme.FontMicro,
                    new Rectangle(btnRect.X + Theme.S(24), btnRect.Y, Math.Max(Theme.S(20), btnRect.Width - Theme.S(28)), btnRect.Height),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Top-left: Drive icon + bold volume name + inline pills
                int topY = tile.Y + pad;
                int topH = btnRect.Height;
                float dIconS = Theme.Sf(15f);
                Icons.Draw(g, vol.IsRemovable ? IconKind.Storage : IconKind.Disk,
                    new RectangleF(tile.X + pad, topY + (topH - dIconS) * 0.5f, dIconS, dIconS),
                    vol.LowSpaceWarning ? Theme.Amber : (vol.IsRemovable ? Theme.Accent : Theme.TextSecondary),
                    Theme.Sf(1.45f));

                string titleText = ((vol.Name ?? "") + " " + (vol.Label ?? "")).Trim();
                int titleX = tile.X + pad + Theme.S(22);
                int maxLeftEnd = btnRect.Left - Theme.S(8);

                // Measure compact pills to allocate cleanly without overlapping title or open button
                int pillsTotalW = 0;
                int fsW = 0;
                int remW = 0;
                int warnW = 0;
                string fsText = string.IsNullOrEmpty(vol.FileSystem) ? "" : vol.FileSystem.ToUpperInvariant();
                if (!string.IsNullOrEmpty(fsText))
                {
                    fsW = MeasureMonoMicroWidth(fsText) + Theme.S(12);
                    pillsTotalW += fsW + Theme.S(5);
                }
                if (vol.IsRemovable)
                {
                    remW = MeasureMicroTextWidth("外置") + Theme.S(12);
                    pillsTotalW += remW + Theme.S(5);
                }
                if (vol.LowSpaceWarning)
                {
                    warnW = MeasureMicroTextWidth("空间不足") + Theme.S(12);
                    pillsTotalW += warnW + Theme.S(5);
                }

                int naturalTitleW = TextRenderer.MeasureText(titleText, Theme.FontBodyMedium, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(4);
                int minTitleW = Theme.S(64);
                int availTitleW = Math.Max(minTitleW, maxLeftEnd - titleX - pillsTotalW);
                int actualTitleW = Math.Min(naturalTitleW, availTitleW);
                if (titleX + actualTitleW > maxLeftEnd) actualTitleW = Math.Max(Theme.S(24), maxLeftEnd - titleX);

                TextRenderer.DrawText(g, titleText, Theme.FontBodyMedium,
                    new Rectangle(titleX, topY, actualTitleW, topH),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                int px = titleX + actualTitleW + Theme.S(6);
                int tagH = Theme.S(18);
                int tagY = topY + (topH - tagH) / 2;

                if (fsW > 0 && px + fsW <= maxLeftEnd)
                {
                    DrawFlatTag(g, new RectangleF(px, tagY, fsW, tagH), fsText, Theme.FontMonoMicro, Theme.CardSurface, Theme.Hairline, Theme.TextMuted);
                    px += fsW + Theme.S(5);
                }
                if (remW > 0 && px + remW <= maxLeftEnd)
                {
                    DrawFlatTag(g, new RectangleF(px, tagY, remW, tagH), "外置", Theme.FontMicro, Theme.AccentFill, Theme.AccentBorder, Theme.Accent);
                    px += remW + Theme.S(5);
                }
                if (warnW > 0 && px + warnW <= maxLeftEnd)
                {
                    DrawFlatTag(g, new RectangleF(px, tagY, warnW, tagH), "空间不足", Theme.FontMicro, Theme.AmberFill, Theme.AmberBorder, Theme.Amber);
                }

                // Middle: crisp 5px usage bar
                int barY = topY + topH + Theme.S(12);
                int barH = Theme.S(5);
                double usedFrac = Math.Max(0.0, Math.Min(1.0, vol.UsedPercent / 100.0));
                Color barFill = Theme.PickThresholdColor(vol.UsedPercent);
                DrawFlatProgressBar(g, new RectangleF(tile.X + pad, barY, tile.Width - pad * 2, barH), usedFrac, barFill);

                // Bottom row: used/total on left, free (free%) on right
                int bottomY = barY + barH + Theme.S(8);
                int bottomH = Theme.S(18);
                double freePct = Math.Max(0.0, Math.Min(100.0, 100.0 - vol.UsedPercent));
                string leftText = "已用 " + FormatBytes(vol.UsedBytes) + " / 总计 " + FormatBytes(vol.TotalBytes);
                string rightText = "剩余 " + FormatBytes(vol.FreeBytes) + " (" + freePct.ToString("0", CultureInfo.InvariantCulture) + "%)";

                int rightW = MeasureMonoMicroWidth(rightText) + Theme.S(4);
                int bottomAvail = tile.Width - pad * 2;
                int rightDrawW = Math.Min(rightW, bottomAvail / 2 + Theme.S(24));
                int leftDrawW = Math.Max(Theme.S(40), bottomAvail - rightDrawW - Theme.S(8));

                TextRenderer.DrawText(g, leftText, Theme.FontMonoMicro,
                    new Rectangle(tile.X + pad, bottomY, leftDrawW, bottomH),
                    Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                TextRenderer.DrawText(g, rightText, Theme.FontMonoMicro,
                    new Rectangle(tile.Right - pad - rightDrawW, bottomY, rightDrawW, bottomH),
                    vol.LowSpaceWarning ? Theme.Amber : Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        private void DrawDisplaysCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_displayCardBounds);
            if (!card.IntersectsWith(ClientRectangle)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                _spotlight, Theme.Accent, false, true, 4f);

            List<DisplayMonitorInfo> displays = (_snapshot != null && _snapshot.Displays != null) ? _snapshot.Displays : null;
            int count = displays == null ? 0 : displays.Count;

            int rightMinX;
            DrawCardHeader(g, card, IconKind.Display, Theme.Accent, "显示器", out rightMinX);

            int headerH = Theme.S(42);
            int pillH = Theme.S(22);
            string countText = count.ToString(CultureInfo.InvariantCulture) + " 台";
            int countW = MeasureMicroTextWidth(countText) + Theme.S(16);
            if (card.Right - Theme.S(16) - countW >= rightMinX)
            {
                Theme.DrawBadge(g,
                    new RectangleF(card.Right - Theme.S(16) - countW, card.Y + (headerH - pillH) * 0.5f, countW, pillH),
                    countText, Theme.FontMicro, Theme.Well, Theme.Hairline, Theme.TextSecondary);
            }

            if (count == 0)
            {
                Rectangle emptyRect = new Rectangle(card.X + Theme.S(16), card.Y + headerH, card.Width - Theme.S(32), card.Height - headerH);
                TextRenderer.DrawText(g, "未检测到已连接的显示器", Theme.FontBody, emptyRect, Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            int padX = Theme.S(16);
            int rowH = Theme.S(52);
            int curY = card.Y + headerH + Theme.S(8);

            for (int i = 0; i < count; i++)
            {
                DisplayMonitorInfo disp = displays[i];
                var rowRect = new Rectangle(card.X + padX, curY, card.Width - padX * 2, rowH);

                if (i > 0)
                {
                    using (var sep = new Pen(Theme.Hairline, 1f))
                    {
                        g.DrawLine(sep, rowRect.X, rowRect.Y, rowRect.Right, rowRect.Y);
                    }
                }

                float iconS = Theme.Sf(15f);
                Icons.Draw(g, IconKind.Display,
                    new RectangleF(rowRect.X, rowRect.Y + (rowRect.Height - iconS) * 0.5f, iconS, iconS),
                    disp.IsPrimary ? Theme.Accent : Theme.TextSecondary, Theme.Sf(1.45f));

                // Right-aligned Refresh Hz badge + bold resolution
                string hzText = disp.RefreshHz.ToString(CultureInfo.InvariantCulture) + " Hz";
                int hzW = MeasureMonoMicroWidth(hzText) + Theme.S(14);
                int hzH = Theme.S(20);
                var hzRect = new RectangleF(rowRect.Right - hzW, rowRect.Y + (rowRect.Height - hzH) * 0.5f, hzW, hzH);
                DrawFlatTag(g, hzRect, hzText, Theme.FontMonoMicro, Theme.AccentFill, Theme.AccentBorder, Theme.Accent);

                string resText = disp.WidthPx.ToString(CultureInfo.InvariantCulture) + " x " + disp.HeightPx.ToString(CultureInfo.InvariantCulture);
                int resW = TextRenderer.MeasureText(resText, Theme.FontMonoSmall, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(4);
                int resX = (int)Math.Round(hzRect.X) - Theme.S(8) - resW;
                TextRenderer.DrawText(g, resText, Theme.FontMonoSmall,
                    new Rectangle(resX, rowRect.Y, resW, rowRect.Height),
                    Theme.TextPrimary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Left: Friendly name + Primary pill + subtle device coordinate caption
                int leftX = rowRect.X + Theme.S(24);
                int leftMaxX = resX - Theme.S(8);
                int primaryW = disp.IsPrimary ? (MeasureMicroTextWidth("主屏") + Theme.S(12)) : 0;

                string name = string.IsNullOrEmpty(disp.FriendlyName) ? "显示器" : disp.FriendlyName;
                int nameNatW = TextRenderer.MeasureText(name, Theme.FontBodyMedium, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(4);
                int nameAvailW = Math.Max(Theme.S(40), leftMaxX - leftX - (primaryW > 0 ? primaryW + Theme.S(6) : 0));
                int nameDrawW = Math.Min(nameNatW, nameAvailW);

                int line1Y = rowRect.Y + Theme.S(8);
                int line1H = Theme.S(19);
                TextRenderer.DrawText(g, name, Theme.FontBodyMedium,
                    new Rectangle(leftX, line1Y, nameDrawW, line1H),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (disp.IsPrimary && leftX + nameDrawW + Theme.S(6) + primaryW <= leftMaxX)
                {
                    int tagH = Theme.S(17);
                    DrawFlatTag(g, new RectangleF(leftX + nameDrawW + Theme.S(6), line1Y + (line1H - tagH) * 0.5f, primaryW, tagH),
                        "主屏", Theme.FontMicro, Theme.AccentFill, Theme.AccentBorder, Theme.Accent);
                }

                string subLine = (string.IsNullOrEmpty(disp.DeviceName) ? "" : disp.DeviceName)
                    + (string.IsNullOrEmpty(disp.PositionText) ? "" : (" | 坐标 " + disp.PositionText));
                TextRenderer.DrawText(g, subLine, Theme.FontMonoMicro,
                    new Rectangle(leftX, rowRect.Y + Theme.S(28), Math.Max(Theme.S(40), leftMaxX - leftX), Theme.S(16)),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                curY += rowH;
            }
        }

        private void DrawNetworkCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_networkCardBounds);
            if (!card.IntersectsWith(ClientRectangle)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                _spotlight, Theme.Accent, false, true, 4f);

            int rightMinX;
            DrawCardHeader(g, card, IconKind.Network, Theme.Accent, "实时网络", out rightMinX);

            // Right #518 Split Badges: TCP | N and UDP | N
            int headerH = Theme.S(42);
            int sbH = Theme.S(22);
            int sbY = card.Y + (headerH - sbH) / 2;
            string tcpVal = _tcpCount.ToString(CultureInfo.InvariantCulture);
            string udpVal = _udpCount.ToString(CultureInfo.InvariantCulture);
            int udpW = Theme.MeasureSplitBadgeWidth("UDP", udpVal, false);
            int tcpW = Theme.MeasureSplitBadgeWidth("TCP", tcpVal, false);
            int cursorRight = card.Right - Theme.S(16);

            if (cursorRight - udpW >= rightMinX)
            {
                Theme.DrawSplitBadge(g, new RectangleF(cursorRight - udpW, sbY, udpW, sbH), "UDP", udpVal, Theme.Emerald, null);
                cursorRight -= udpW + Theme.S(6);
            }
            if (cursorRight - tcpW >= rightMinX)
            {
                Theme.DrawSplitBadge(g, new RectangleF(cursorRight - tcpW, sbY, tcpW, sbH), "TCP", tcpVal, Theme.Accent, null);
            }

            // Live throughput banner (↓ down / ↑ up)
            int padX = Theme.S(16);
            int bannerY = card.Y + headerH + Theme.S(14);
            int bannerH = Theme.S(52);
            var bannerRect = new Rectangle(card.X + padX, bannerY, card.Width - padX * 2, bannerH);
            Theme.DrawRoundedCard(g, bannerRect, Theme.Sf(8f), Theme.Well, Theme.Hairline, false);

            int midX = bannerRect.X + bannerRect.Width / 2;
            using (var vSep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(vSep, midX, bannerRect.Y + Theme.S(10), midX, bannerRect.Bottom - Theme.S(10));
            }

            double downBps = _snapshot == null ? 0.0 : _snapshot.TotalDownloadBps;
            double upBps = _snapshot == null ? 0.0 : _snapshot.TotalUploadBps;

            int halfPad = Theme.S(12);
            int leftHalfW = Math.Max(Theme.S(60), midX - bannerRect.X - halfPad * 2);
            int rightHalfW = Math.Max(Theme.S(60), bannerRect.Right - midX - halfPad * 2);

            TextRenderer.DrawText(g, "实时下行", Theme.FontMicro,
                new Rectangle(bannerRect.X + halfPad, bannerRect.Y + Theme.S(6), leftHalfW, Theme.S(15)),
                Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            string downLabel = "↓ " + FormatRate(downBps);
            Font downFont = Theme.PickFittedMonoHeadlineFont(g, downLabel, leftHalfW, true);
            TextRenderer.DrawText(g, downLabel, downFont,
                new Rectangle(bannerRect.X + halfPad, bannerRect.Y + Theme.S(22), leftHalfW, Theme.S(24)),
                Theme.Accent,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            TextRenderer.DrawText(g, "实时上行", Theme.FontMicro,
                new Rectangle(midX + halfPad, bannerRect.Y + Theme.S(6), rightHalfW, Theme.S(15)),
                Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            string upLabel = "↑ " + FormatRate(upBps);
            Font upFont = Theme.PickFittedMonoHeadlineFont(g, upLabel, rightHalfW, true);
            TextRenderer.DrawText(g, upLabel, upFont,
                new Rectangle(midX + halfPad, bannerRect.Y + Theme.S(22), rightHalfW, Theme.S(24)),
                Theme.Emerald,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            // Active network adapter rows
            List<NetworkAdapterInfo> adapters = (_snapshot != null && _snapshot.Adapters != null) ? _snapshot.Adapters : null;
            int count = adapters == null ? 0 : adapters.Count;
            int curY = bannerRect.Bottom + Theme.S(10);

            if (count == 0)
            {
                Rectangle emptyRect = new Rectangle(card.X + padX, curY, card.Width - padX * 2, Math.Max(Theme.S(36), card.Bottom - curY - Theme.S(8)));
                TextRenderer.DrawText(g, "当前未检测到活跃的物理网络适配器", Theme.FontBody, emptyRect, Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            int rowH = Theme.S(52);
            for (int i = 0; i < count; i++)
            {
                NetworkAdapterInfo nic = adapters[i];
                var rowRect = new Rectangle(card.X + padX, curY, card.Width - padX * 2, rowH);

                if (i > 0)
                {
                    using (var sep = new Pen(Theme.Hairline, 1f))
                    {
                        g.DrawLine(sep, rowRect.X, rowRect.Y, rowRect.Right, rowRect.Y);
                    }
                }

                // Top line: Adapter name + Type pill (left) | Link speed (right)
                string linkSpeed = FormatLinkSpeed(nic.LinkSpeedBps);
                int speedW = MeasureMonoMicroWidth(linkSpeed) + Theme.S(6);
                int line1Y = rowRect.Y + Theme.S(7);
                int line1H = Theme.S(19);

                TextRenderer.DrawText(g, linkSpeed, Theme.FontMonoMicro,
                    new Rectangle(rowRect.Right - speedW, line1Y, speedW, line1H),
                    Theme.TextPrimary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                string typeText = string.IsNullOrEmpty(nic.InterfaceTypeText) ? "网络" : nic.InterfaceTypeText;
                int typeW = MeasureMicroTextWidth(typeText) + Theme.S(12);
                int leftEnd = rowRect.Right - speedW - Theme.S(8);

                string nicName = string.IsNullOrEmpty(nic.Name) ? "网络适配器" : nic.Name;
                int nameNatW = TextRenderer.MeasureText(nicName, Theme.FontBodyMedium, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(4);
                int nameAvailW = Math.Max(Theme.S(48), leftEnd - rowRect.X - typeW - Theme.S(6));
                int nameDrawW = Math.Min(nameNatW, nameAvailW);

                TextRenderer.DrawText(g, nicName, Theme.FontBodyMedium,
                    new Rectangle(rowRect.X, line1Y, nameDrawW, line1H),
                    Theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (rowRect.X + nameDrawW + Theme.S(6) + typeW <= leftEnd)
                {
                    int tagH = Theme.S(17);
                    Color tFill = nic.IsPrimary ? Theme.AccentFill : Theme.Well;
                    Color tBorder = nic.IsPrimary ? Theme.AccentBorder : Theme.Hairline;
                    Color tInk = nic.IsPrimary ? Theme.Accent : Theme.TextSecondary;
                    DrawFlatTag(g, new RectangleF(rowRect.X + nameDrawW + Theme.S(6), line1Y + (line1H - tagH) * 0.5f, typeW, tagH),
                        typeText, Theme.FontMicro, tFill, tBorder, tInk);
                }

                // Bottom line: IPv4 address (left) | live per-adapter rate (right)
                int line2Y = rowRect.Y + Theme.S(28);
                int line2H = Theme.S(17);
                string rateText = "↓" + FormatRateCompact(nic.DownloadRateBps) + " / ↑" + FormatRateCompact(nic.UploadRateBps);
                int rateW = MeasureMonoMicroWidth(rateText) + Theme.S(6);
                int ipW = Math.Max(Theme.S(60), rowRect.Width - rateW - Theme.S(8));

                TextRenderer.DrawText(g, string.IsNullOrEmpty(nic.IpAddress) ? "—" : nic.IpAddress, Theme.FontMonoMicro,
                    new Rectangle(rowRect.X, line2Y, ipW, line2H),
                    Theme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                TextRenderer.DrawText(g, rateText, Theme.FontMonoMicro,
                    new Rectangle(rowRect.Right - rateW, line2Y, rateW, line2H),
                    Theme.TextSecondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                curY += rowH;
            }
        }

        private static void DrawFlatProgressBar(Graphics g, RectangleF rect, double fraction, Color fillColor)
        {
            if (rect.Width < 4f || rect.Height < 2f) return;
            float r = rect.Height * 0.5f;
            Color trackColor = Theme.IsDark ? Theme.Hairline : Theme.Field;
            using (GraphicsPath trackPath = Theme.CreateRoundedRect(rect, r))
            using (var trackBrush = new SolidBrush(trackColor))
            {
                g.FillPath(trackBrush, trackPath);
            }

            double clamped = fraction < 0.0 ? 0.0 : (fraction > 1.0 ? 1.0 : fraction);
            float fillW = (float)(rect.Width * clamped);
            if (fillW >= 1.5f)
            {
                var fillRect = new RectangleF(rect.X, rect.Y, Math.Max(rect.Height, fillW), rect.Height);
                if (fillRect.Width > rect.Width) fillRect.Width = rect.Width;
                using (GraphicsPath fillPath = Theme.CreateRoundedRect(fillRect, r))
                using (var fillBrush = new SolidBrush(fillColor))
                {
                    g.FillPath(fillBrush, fillPath);
                }
            }
        }

        private static void DrawFlatTag(Graphics g, RectangleF rect, string text, Font font, Color fill, Color border, Color ink)
        {
            if (rect.Width < 6f || rect.Height < 6f) return;
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, Theme.Sf(4f)))
            using (var bg = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(bg, path);
                if (border.A > 0) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, font, Rectangle.Round(rect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private static int MeasureMicroTextWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        private static int MeasureMonoMicroWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        private static string FormatUptime(double seconds)
        {
            if (seconds < 0.0) seconds = 0.0;
            long totalMinutes = (long)(seconds / 60.0);
            long hours = totalMinutes / 60;
            long mins = totalMinutes % 60;
            if (hours >= 24)
            {
                long days = hours / 24;
                long remHours = hours % 24;
                return days.ToString(CultureInfo.InvariantCulture) + "d " + remHours.ToString(CultureInfo.InvariantCulture) + "h " + mins.ToString(CultureInfo.InvariantCulture) + "m";
            }
            return hours.ToString(CultureInfo.InvariantCulture) + "h " + mins.ToString(CultureInfo.InvariantCulture) + "m";
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            double v = bytes;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int u = 0;
            while (v >= 1024.0 && u < units.Length - 1)
            {
                v /= 1024.0;
                u++;
            }
            if (u <= 1) return Math.Round(v).ToString("0", CultureInfo.InvariantCulture) + " " + units[u];
            return v.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[u];
        }

        private static string FormatRate(double bps)
        {
            if (bps < 0.0 || double.IsNaN(bps) || double.IsInfinity(bps)) bps = 0.0;
            if (bps >= 1024.0 * 1024.0 * 1024.0)
                return (bps / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GB/s";
            if (bps >= 1024.0 * 1024.0)
                return (bps / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            if (bps >= 1024.0)
                return (bps / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB/s";
            return Math.Round(bps).ToString("0", CultureInfo.InvariantCulture) + " B/s";
        }

        private static string FormatRateCompact(double bps)
        {
            if (bps < 0.0 || double.IsNaN(bps) || double.IsInfinity(bps)) bps = 0.0;
            if (bps >= 1024.0 * 1024.0)
                return (bps / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (bps >= 1024.0)
                return (bps / 1024.0).ToString("0", CultureInfo.InvariantCulture) + "K";
            return Math.Round(bps).ToString("0", CultureInfo.InvariantCulture) + "B";
        }

        private static string FormatLinkSpeed(long bitsPerSec)
        {
            if (bitsPerSec <= 0) return "—";
            if (bitsPerSec >= 1000000000L)
            {
                double gbps = bitsPerSec / 1000000000.0;
                return gbps.ToString(gbps >= 10.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " Gbps";
            }
            if (bitsPerSec >= 1000000L)
            {
                double mbps = bitsPerSec / 1000000.0;
                return Math.Round(mbps).ToString("0", CultureInfo.InvariantCulture) + " Mbps";
            }
            return (bitsPerSec / 1000L).ToString(CultureInfo.InvariantCulture) + " Kbps";
        }
    }

    internal sealed class MiniHudForm : Form, IAnimatable
    {
        private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WM_DPICHANGED = 0x02E0;

        private readonly EventHandler _themeHandler;
        private Control _ownerContext;
        private HudLayeredWindow _overlay;
        private readonly HudLiquidGlassRenderer _glass = new HudLiquidGlassRenderer();
        private HudGlassSettings _glassSettings;
        private HudGlassTweaksForm _tweaksForm;
        private ContextMenuStrip _hudMenu;
        private bool _pinExpandedForTweaks;
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly Timer _hoverTimer = new Timer();
        private readonly TweenValue _expansion = new TweenValue(0f, 0.19f, CubicBezier.EaseOut);
        private IList<double> _cpuHistory = new double[0];
        private Point? _restingAnchor;
        private Bitmap _readoutFrame;
        private bool _refreshingReadout;
        private long _lastBackdropTick;

        private double? _cpu;
        private double? _mem;
        private double _downBps;
        private double _upBps;
        private int? _batteryPct;
        private bool _charging;
        private int _connectedUsb;
        private bool _paused;
        private string _awakeLabel = "";

        private Rectangle _closeRect;
        private Rectangle _tweaksRect;
        private bool _hoverClose;
        private bool _hoverTweaks;
        private bool _mouseDown;
        private bool _mouseDownOnClose;
        private bool _mouseDownOnTweaks;
        private bool _dragging;
        private bool _userMoved;
        private Point _dragStartScreen;
        private Point _dragStartFormLoc;

        public event EventHandler RestoreMainRequested;
        public event EventHandler HudClosedByUser;

        public MiniHudForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = BrandAsset.AppName + " Mini HUD";
            AccessibleName = "系统监控悬浮岛";

            Size = Theme.SSize(158, 38);
            UpdateInputRegion();
            PositionTopCenter();
            _glassSettings = HudGlassSettings.LoadFromDisk();
            _glass.ApplySettings(_glassSettings);
            _glass.SyncInitialPolarity(Theme.IsDark);

            _themeHandler = delegate
            {
                if (IsDisposed) return;
                RecalculateWidthIfNeeded();
                _lastBackdropTick = 0;
                SampleBackdropNow(false, true);
                RefreshReadout();
            };
            Theme.ThemeChanged += _themeHandler;
            _hoverTimer.Tick += delegate
            {
                _hoverTimer.Stop();
                if (Visible && !_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)
                {
                    bool keepExpanded = _pinExpandedForTweaks && _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible;
                    SetExpanded(keepExpanded || ContainsHudPoint(PointToClient(Cursor.Position)));
                }
            };
            AnimationScheduler.Register(this);
        }

        public void ApplyGlassPreset(HudGlassPreset preset)
        {
            ApplyGlassSettings(HudGlassSettings.CreatePreset(preset), true, true);
        }

        private void ApplyGlassSettings(HudGlassSettings settings, bool persist, bool spawnRipple)
        {
            if (settings == null || IsDisposed) return;
            _glassSettings = settings.Clone();
            _glassSettings.Clamp();
            _glass.ApplySettings(_glassSettings);
            if (persist) _glassSettings.SaveToDisk();
            if (spawnRipple && Visible)
                _glass.SpawnRipple(Width * 0.5f, Height * 0.5f);
            if (_tweaksForm != null && !_tweaksForm.IsDisposed)
                _tweaksForm.SyncSettings(_glassSettings);
            RefreshReadout();
        }

        public void ToggleGlassTweaks()
        {
            if (IsDisposed) return;
            if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
            {
                _tweaksForm.Hide();
                RefreshReadout();
                return;
            }
            ShowGlassTweaks();
        }

        public void ShowGlassTweaks()
        {
            if (IsDisposed) return;
            if (_tweaksForm == null || _tweaksForm.IsDisposed)
            {
                _tweaksForm = new HudGlassTweaksForm(_glassSettings);
                _tweaksForm.Owner = this;
                _tweaksForm.SettingsChanged += delegate(HudGlassSettings next, bool persist)
                {
                    if (IsDisposed) return;
                    bool isPresetClick = persist && next.Preset != HudGlassPreset.Custom;
                    ApplyGlassSettings(next, persist, isPresetClick);
                };
                _tweaksForm.PinExpandedChanged += delegate(bool pinned)
                {
                    if (IsDisposed) return;
                    _pinExpandedForTweaks = pinned;
                    SetExpanded(pinned || ContainsHudPoint(PointToClient(Cursor.Position)));
                };
                _tweaksForm.VisibleChanged += delegate
                {
                    if (IsDisposed) return;
                    if (!_tweaksForm.Visible && _pinExpandedForTweaks)
                    {
                        _pinExpandedForTweaks = false;
                        ScheduleHover(ContainsHudPoint(PointToClient(Cursor.Position)));
                    }
                    RefreshReadout();
                };
            }
            _tweaksForm.SyncSettings(_glassSettings);
            _tweaksForm.PinExpanded = _pinExpandedForTweaks;
            _tweaksForm.AnchorNear(Bounds);
            _tweaksForm.Show();
            _tweaksForm.BringToFront();
            RefreshReadout();
        }

        private void ShowHudContextMenu(Point screenPoint)
        {
            if (_hudMenu != null)
            {
                _hudMenu.Dispose();
                _hudMenu = null;
            }
            _hudMenu = new ContextMenuStrip();

            HudGlassPreset[] presets = new HudGlassPreset[]
            {
                HudGlassPreset.AppleClear,
                HudGlassPreset.PrismLens,
                HudGlassPreset.FrostedDrop
            };
            for (int i = 0; i < presets.Length; i++)
            {
                HudGlassPreset captured = presets[i];
                var item = new ToolStripMenuItem("液态玻璃预设 | " + HudGlassSettings.GetPresetTitle(captured));
                item.Checked = (_glassSettings.Preset == captured);
                item.Click += delegate { ApplyGlassPreset(captured); };
                _hudMenu.Items.Add(item);
            }

            _hudMenu.Items.Add(new ToolStripSeparator());
            var tweaksItem = new ToolStripMenuItem("打开微调面板...");
            tweaksItem.Checked = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible);
            tweaksItem.Click += delegate { ToggleGlassTweaks(); };
            _hudMenu.Items.Add(tweaksItem);

            var resetPosItem = new ToolStripMenuItem("重置悬浮岛到顶部居中");
            resetPosItem.Click += delegate { ResetPositionToTopCenter(); };
            _hudMenu.Items.Add(resetPosItem);

            var hideItem = new ToolStripMenuItem("隐藏悬浮岛");
            hideItem.Click += delegate
            {
                Hide();
                EventHandler closed = HudClosedByUser;
                if (closed != null) closed(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(hideItem);

            _hudMenu.Show(screenPoint);
        }

        public void SetCpuHistory(IList<double> samples)
        {
            _cpuHistory = samples;
        }

        private bool ContainsHudPoint(Point point)
        {
            return ClientRectangle.Contains(point) && (Region == null || Region.IsVisible(point));
        }

        private void SetExpanded(bool expanded)
        {
            float target = expanded ? 1f : 0f;
            if (_expansion.Target == target) return;
            if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            {
                _expansion.AnimateTo(target, expanded ? 0.19f : 0.16f, CubicBezier.EaseOut);
                AnimationScheduler.Wake();
            }
            else
            {
                _expansion.Snap(target);
                RecalculateWidthIfNeeded();
                RefreshReadout();
            }
        }

        bool IAnimatable.Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;
            bool expMoving = false;
            bool resized = false;
            if (_expansion.IsActive && !_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)
            {
                expMoving = _expansion.Step(dt);
                Size previousSize = Size;
                RecalculateWidthIfNeeded();
                resized = (Size != previousSize);
            }
            bool spotMoving = _spotlight.Step(dt);
            bool glassMoving = _glass.Step(dt);
            if (!resized && (expMoving || spotMoving || glassMoving))
            {
                RefreshReadout();
            }
            return expMoving || spotMoving || glassMoving;
        }

        private void ScheduleHover(bool inside)
        {
            _hoverTimer.Stop();
            bool targetExpanded = inside || (_pinExpandedForTweaks && _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible);
            if (!Visible || _mouseDown || _mouseDownOnClose || _mouseDownOnTweaks || _expansion.Target == (targetExpanded ? 1f : 0f)) return;
            _hoverTimer.Interval = targetExpanded ? 160 : 190;
            _hoverTimer.Start();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            ScheduleHover(true);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // This window supplies only the mouse hit area. DWM gives it
                // no visible surface, so there is no near-transparent fill.
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_NOREDIRECTIONBITMAP;
                return cp;
            }
        }

        public void UpdateTelemetry(
            double? cpu,
            double? mem,
            double downBps,
            double upBps,
            int? batteryPct,
            bool charging,
            int connectedUsb,
            bool paused)
        {
            _cpu = cpu;
            _mem = mem;
            _downBps = downBps < 0.0 ? 0.0 : downBps;
            _upBps = upBps < 0.0 ? 0.0 : upBps;
            _batteryPct = batteryPct;
            _charging = charging;
            _connectedUsb = Math.Max(0, connectedUsb);
            _paused = paused;

            SampleBackdropIfDue(320);
            RefreshReadout();
        }

        public void SetAwakeLabel(string value)
        {
            if (_awakeLabel == value) return;
            _awakeLabel = value;
            AccessibleDescription = value.Length == 0 ? "" : "保持唤醒 | " + value;
            RecalculateWidthIfNeeded();
            RefreshReadout();
        }

        public void ResetPositionToTopCenter()
        {
            _userMoved = false;
            _restingAnchor = null;
            PositionTopCenter();
        }

        public void EnsureOnScreen(Control owner)
        {
            if (owner != null && !owner.IsDisposed) _ownerContext = owner;
            RecalculateWidthIfNeeded();
            if (!_userMoved)
            {
                PositionTopCenter();
            }
            else
            {
                ClampToWorkingArea(ResolveTargetWorkingArea(true));
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                RecalculateWidthIfNeeded();
                ClampToWorkingArea(ResolveTargetWorkingArea(true));
                RefreshReadout();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == 0x001A /* WM_SETTINGCHANGE */ && Visible) RefreshReadout();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_hoverTimer == null) return;
            if (Visible)
            {
                RecalculateWidthIfNeeded();
                SampleBackdropNow(true, true);
                RefreshReadout();
            }
            else
            {
                _hoverTimer.Stop();
                _expansion.Snap(0f);
                _spotlight.Reset();
                _pinExpandedForTweaks = false;
                _hoverClose = _hoverTweaks = _mouseDownOnClose = _mouseDownOnTweaks = _mouseDown = _dragging = false;
                if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible) _tweaksForm.Hide();
                if (_overlay != null && !_overlay.IsDisposed) _overlay.Hide();
            }
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible)
            {
                HudOverlayMargins margins = HudOverlayMargins.Current();
                _overlay.MoveOverlayTo(margins.ToOverlayLocation(Location));
                if (_dragging && SampleBackdropIfDue(55))
                {
                    RefreshReadout();
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_hoverTimer != null && Visible)
            {
                SampleBackdropNow(true, true);
                RefreshReadout();
            }
        }

        private bool SampleBackdropIfDue(int minIntervalMs)
        {
            if (!Visible || IsDisposed || SystemInformation.HighContrast) return false;
            long now = Environment.TickCount & 0x7FFFFFFF;
            long elapsed = (now >= _lastBackdropTick) ? (now - _lastBackdropTick) : minIntervalMs;
            if (elapsed < minIntervalMs) return false;
            return SampleBackdropNow(false, false);
        }

        private bool SampleBackdropNow(bool snap, bool force)
        {
            if (IsDisposed || SystemInformation.HighContrast || Width < 1 || Height < 1) return false;
            if (!force && !Visible) return false;
            _lastBackdropTick = Environment.TickCount & 0x7FFFFFFF;
            Rectangle overlayBounds = HudOverlayMargins.Current().Inflate(Bounds);
            Rectangle excluded = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                ? _tweaksForm.Bounds : Rectangle.Empty;
            return _glass.SampleBackdrop(overlayBounds, Theme.IsDark, snap, excluded);
        }

        private void RefreshReadout()
        {
            if (!Visible || !IsHandleCreated || IsDisposed || Disposing || _refreshingReadout || Width < 1 || Height < 1) return;
            _refreshingReadout = true;
            try
            {
                HudOverlayMargins margins = HudOverlayMargins.Current();
                Rectangle overlayBounds = margins.Inflate(Bounds);
                Size frameSize = overlayBounds.Size;
                if (_readoutFrame == null || _readoutFrame.Size != frameSize)
                {
                    if (_readoutFrame != null) _readoutFrame.Dispose();
                    _readoutFrame = new Bitmap(frameSize.Width, frameSize.Height, PixelFormat.Format32bppPArgb);
                }
                Rectangle pillRect = new Rectangle(margins.Left, margins.Top, Width, Height);
                bool tweaksVisible = _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible;
                using (Graphics g = Graphics.FromImage(_readoutFrame))
                {
                    g.Clear(Color.Transparent);
                    HudReadout.Draw(g, frameSize, pillRect, _glass, !_glass.IsLightBackdrop,
                        SystemInformation.HighContrast, _expansion.Value,
                        _spotlight.X, _spotlight.Y, _spotlight.Alpha,
                        _cpu, _mem, _downBps, _upBps, _batteryPct, _charging, _connectedUsb, _paused, _awakeLabel,
                        _cpuHistory,
                        _closeRect, _hoverClose || _mouseDownOnClose,
                        _tweaksRect, _hoverTweaks || _mouseDownOnTweaks, tweaksVisible);
                }
                if (_overlay == null || _overlay.IsDisposed) _overlay = new HudLayeredWindow(this);
                _overlay.Present(overlayBounds, _readoutFrame);
            }
            finally { _refreshingReadout = false; }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_overlay != null) { _overlay.Dispose(); _overlay = null; }
            base.OnHandleDestroyed(e);
        }

        private Rectangle ResolveTargetWorkingArea(bool preferSelfPosition)
        {
            try
            {
                if (preferSelfPosition && IsHandleCreated)
                {
                    Screen selfScr = Screen.FromRectangle(Bounds);
                    if (selfScr != null && selfScr.WorkingArea.Width > 0) return selfScr.WorkingArea;
                }
                if (_ownerContext != null && !_ownerContext.IsDisposed && _ownerContext.IsHandleCreated)
                {
                    Screen ownerScr = Screen.FromControl(_ownerContext);
                    if (ownerScr != null && ownerScr.WorkingArea.Width > 0) return ownerScr.WorkingArea;
                }
            }
            catch (Exception) { }
            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1280, 720);
        }

        private void ClampToWorkingArea(Rectangle wa)
        {
            if (wa.Width <= 0 || wa.Height <= 0) return;
            int pad = Theme.S(4);
            int maxX = Math.Max(wa.Left + pad, wa.Right - Width - pad);
            int maxY = Math.Max(wa.Top + pad, wa.Bottom - Height - pad);
            int x = Math.Max(wa.Left + pad, Math.Min(maxX, Left));
            int y = Math.Max(wa.Top + pad, Math.Min(maxY, Top));
            if (x != Left || y != Top)
            {
                Location = new Point(x, y);
            }
        }

        private void PositionTopCenter()
        {
            Rectangle wa = ResolveTargetWorkingArea(false);
            int x = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
            int y = wa.Top + Theme.S(8);
            Location = new Point(x, y);
        }

        private void RecalculateWidthIfNeeded()
        {
            Rectangle wa = ResolveTargetWorkingArea(_userMoved);
            float progress = _expansion.Value;
            int compactWidth = string.IsNullOrEmpty(_awakeLabel) ? 158 : 248;
            int width = Math.Min(Theme.S((int)Math.Round(compactWidth + (354 - compactWidth) * progress)), Math.Max(1, wa.Width - Theme.S(8)));
            int height = Theme.S((int)Math.Round(38 + 62 * progress));
            if (Size == new Size(width, height)) return;

            Point anchor = _userMoved
                ? (_restingAnchor ?? new Point(Left + Width / 2, Top))
                : new Point(wa.Left + wa.Width / 2, wa.Top + Theme.S(8));
            int pad = Theme.S(4);
            int x = Math.Max(wa.Left + pad, Math.Min(wa.Right - pad - width, anchor.X - width / 2));
            int y = Math.Max(wa.Top + pad, Math.Min(wa.Bottom - pad - height, anchor.Y));
            Bounds = new Rectangle(x, y, width, height);
        }

        private void UpdateInputRegion()
        {
            if (Width <= 0 || Height <= 0 || _expansion == null) return;
            float radius = HudOverlayMargins.GetCornerRadius(_expansion.Value, Height);
            using (GraphicsPath path = Theme.CreateRoundedRect(ClientRectangle, radius))
            {
                Region oldRegion = Region;
                Region = new Region(path);
                if (oldRegion != null) oldRegion.Dispose();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateInputRegion();
            bool showButtons = _expansion != null && _expansion.Value >= 0.90f;
            _closeRect = showButtons
                ? new Rectangle(Width - Theme.S(34), Theme.S(10), Theme.S(24), Theme.S(24)) : Rectangle.Empty;
            _tweaksRect = showButtons
                ? new Rectangle(Width - Theme.S(64), Theme.S(10), Theme.S(24), Theme.S(24)) : Rectangle.Empty;
            if (_hoverTimer != null) RefreshReadout();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                _hoverTimer.Stop();
                ShowHudContextMenu(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left)
            {
                base.OnMouseDown(e);
                return;
            }

            _hoverTimer.Stop();
            _glass.SpawnRipple(e.X, e.Y);
            if (_closeRect.Contains(e.Location))
            {
                _mouseDownOnClose = true;
                _mouseDownOnTweaks = false;
                _mouseDown = false;
                _dragging = false;
                Capture = true;
                RefreshReadout();
                return;
            }
            if (_tweaksRect.Contains(e.Location))
            {
                _mouseDownOnTweaks = true;
                _mouseDownOnClose = false;
                _mouseDown = false;
                _dragging = false;
                Capture = true;
                RefreshReadout();
                return;
            }

            _mouseDown = true;
            _mouseDownOnClose = false;
            _mouseDownOnTweaks = false;
            _dragging = false;
            _dragStartScreen = Cursor.Position;
            _dragStartFormLoc = Location;
            Capture = true;
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartScreen.X;
                int dy = cur.Y - _dragStartScreen.Y;
                if (!_dragging && (Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4))
                {
                    _dragging = true;
                    _userMoved = true;
                    Cursor = Cursors.SizeAll;
                }
                if (_dragging)
                {
                    Screen scr = Screen.FromPoint(cur);
                    Rectangle wa = scr != null ? scr.WorkingArea : ResolveTargetWorkingArea(true);
                    int pad = Theme.S(4);
                    int rawX = _dragStartFormLoc.X + dx;
                    int rawY = _dragStartFormLoc.Y + dy;
                    int maxX = Math.Max(wa.Left + pad, wa.Right - Width - pad);
                    int maxY = Math.Max(wa.Top + pad, wa.Bottom - Height - pad);
                    Location = new Point(
                        Math.Max(wa.Left + pad, Math.Min(maxX, rawX)),
                        Math.Max(wa.Top + pad, Math.Min(maxY, rawY)));
                    _restingAnchor = new Point(Left + Width / 2, Top);
                    return;
                }
            }

            bool nextClose = _closeRect.Contains(e.Location);
            bool nextTweaks = _tweaksRect.Contains(e.Location);
            if (nextClose != _hoverClose || nextTweaks != _hoverTweaks)
            {
                _hoverClose = nextClose;
                _hoverTweaks = nextTweaks;
                RefreshReadout();
            }
            if (!_dragging)
            {
                Cursor = Cursors.Hand;
                _spotlight.OnMove(e.Location);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool closePressed = _mouseDownOnClose;
            bool tweaksPressed = _mouseDownOnTweaks;
            bool bodyPressed = _mouseDown;
            bool dragged = _dragging;
            _mouseDownOnClose = _mouseDownOnTweaks = _mouseDown = _dragging = false;
            if (Capture) Capture = false;
            if (closePressed || tweaksPressed || bodyPressed)
            {
                bool inside = ContainsHudPoint(e.Location);
                Cursor = inside ? Cursors.Hand : Cursors.Default;
                ScheduleHover(inside);
                if (_expansion.IsActive) AnimationScheduler.Wake();
                if (closePressed && _closeRect.Contains(e.Location))
                {
                    Hide();
                    EventHandler closed = HudClosedByUser;
                    if (closed != null) closed(this, EventArgs.Empty);
                }
                else if (tweaksPressed && _tweaksRect.Contains(e.Location))
                {
                    ToggleGlassTweaks();
                }
                else if (bodyPressed && !dragged && inside)
                {
                    EventHandler restore = RestoreMainRequested;
                    if (restore != null) restore(this, EventArgs.Empty);
                }
                else
                {
                    if (dragged) SampleBackdropNow(false, true);
                    RefreshReadout();
                }
                return;
            }

            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (!_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)) return;
            _mouseDownOnClose = _mouseDownOnTweaks = _mouseDown = _dragging = false;
            bool inside = ContainsHudPoint(PointToClient(Cursor.Position));
            Cursor = inside ? Cursors.Hand : Cursors.Default;
            ScheduleHover(inside);
            if (_expansion.IsActive) AnimationScheduler.Wake();
            RefreshReadout();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            ScheduleHover(false);
            _spotlight.OnLeave();
            if (_hoverClose || _hoverTweaks)
            {
                _hoverClose = false;
                _hoverTweaks = false;
                RefreshReadout();
            }
            if (!_dragging) Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.ThemeChanged -= _themeHandler;
                Region oldRegion = Region;
                if (_tweaksForm != null) { _tweaksForm.Dispose(); _tweaksForm = null; }
                if (_hudMenu != null) { _hudMenu.Dispose(); _hudMenu = null; }
                if (_overlay != null) { _overlay.Dispose(); _overlay = null; }
                _glass.Dispose();
                _hoverTimer.Dispose();
                AnimationScheduler.Unregister(this);
                if (_readoutFrame != null) { _readoutFrame.Dispose(); _readoutFrame = null; }
                if (oldRegion != null)
                {
                    Region = null;
                    oldRegion.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
