using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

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
        private const int TileHeight = 256;
        private readonly Dictionary<int, Bitmap> _tiles = new Dictionary<int, Bitmap>();
        private readonly HashSet<int> _dirtyTiles = new HashSet<int>();
        private readonly Queue<int> _tileOrder = new Queue<int>();
        private int _tileWidth;
        private int _renderTileTop = -1;
        private Rectangle _renderClip;
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        private SystemHardwareSnapshot _snapshot;
        private HardwareSensorSnapshot _sensors;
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
        private float _beamPaintAccum;

        public event EventHandler<string> OpenVolumeRequested;

        public HardwarePowerView()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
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
            if (!AnimationScheduler.CanAnimate(this)) return false;
            bool scrolling = _scroll.StepWheel(dt);
            if (scrolling && _spotlight.IsInside) UpdateHoverState(PointToClient(Cursor.Position));
            bool beamActive = _gridBeam.Step(dt);
            bool sp = _spotlight.Step(dt);
            bool pw = _pulses.Step(dt);
            if (scrolling || sp || pw)
            {
                _beamPaintAccum = 0f;
                Invalidate();
            }
            else if (beamActive)
            {
                _beamPaintAccum += dt;
                if (_beamPaintAccum >= 0.033f)
                {
                    _beamPaintAccum = 0f;
                    InvalidateHeader(_powerCardBounds);
                    InvalidateHeader(_storageCardBounds);
                    InvalidateHeader(_displayCardBounds);
                    InvalidateHeader(_networkCardBounds);
                }
            }
            return scrolling || sp || pw || beamActive;
        }

        private void InvalidateHeader(Rectangle doc)
        {
            Rectangle card = ShiftToClient(doc);
            var band = new Rectangle(card.X, card.Y + Theme.S(42) - Theme.S(5), card.Width, Theme.S(10));
            if (band.IntersectsWith(ClientRectangle)) Invalidate(band);
        }

        public void UpdateSnapshot(
            SystemHardwareSnapshot hw,
            double? cpuPercent,
            double? memPercent,
            ulong? memUsedBytes,
            ulong? memTotalBytes,
            int tcpCount,
            int udpCount,
            HardwareSensorSnapshot sensors = null)
        {
            if (_powerCardBounds.Width > 0 && ReferenceEquals(_snapshot, hw) &&
                ReferenceEquals(_sensors, sensors) &&
                _cpuPercent == cpuPercent && _memPercent == memPercent &&
                _memUsedBytes == memUsedBytes && _memTotalBytes == memTotalBytes &&
                _tcpCount == tcpCount && _udpCount == udpCount) return;
            _snapshot = hw;
            _sensors = sensors;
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
                ClearTiles();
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
            int offset = _renderTileTop >= 0 ? _renderTileTop : (_scroll == null ? 0 : _scroll.ScrollOffset);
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
            InvalidateTiles();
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

            // 6. Live Hardware Sensor Telemetry (CPU freq/temp/W, GPU temp/W/clock/VRAM/fan, Disk temp, Board fan)
            if (_sensors != null)
            {
                if (_sensors.CpuFreqGhz.HasValue)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "CPU 频率",
                        Value = _sensors.CpuFreqGhz.Value.ToString("0.00", CultureInfo.InvariantCulture) + " GHz",
                        ValueColor = Theme.TextPrimary,
                        DotColor = Theme.Accent
                    });
                }
                if (_sensors.CpuTempC.HasValue)
                {
                    double ct = _sensors.CpuTempC.Value;
                    Color cc = ct >= 90.0 ? Theme.Red : (ct >= 80.0 ? Theme.Amber : Theme.Emerald);
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "CPU 温度",
                        Value = ct.ToString("0", CultureInfo.InvariantCulture) + "°C",
                        ValueColor = cc,
                        DotColor = cc
                    });
                }
                if (_sensors.CpuPowerWatts.HasValue)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "CPU 功耗",
                        Value = _sensors.CpuPowerWatts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " W",
                        ValueColor = Theme.TextPrimary,
                        DotColor = null
                    });
                }
                if (_sensors.GpuUsagePercent.HasValue)
                {
                    double gu = _sensors.GpuUsagePercent.Value;
                    Color gc = gu >= 95.0 ? Theme.Red : (gu >= 85.0 ? Theme.Amber : Theme.Emerald);
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "GPU 负载",
                        Value = gu.ToString("0", CultureInfo.InvariantCulture) + "%",
                        ValueColor = gc,
                        DotColor = gc
                    });
                }
                if (_sensors.GpuTempC.HasValue)
                {
                    double gt = _sensors.GpuTempC.Value;
                    Color gc = gt >= 88.0 ? Theme.Red : (gt >= 78.0 ? Theme.Amber : Theme.Emerald);
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "GPU 温度",
                        Value = gt.ToString("0", CultureInfo.InvariantCulture) + "°C",
                        ValueColor = gc,
                        DotColor = gc
                    });
                }
                if (_sensors.GpuPowerWatts.HasValue)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "GPU 功耗",
                        Value = _sensors.GpuPowerWatts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " W",
                        ValueColor = Theme.TextPrimary,
                        DotColor = null
                    });
                }
                if (_sensors.GpuCoreClockMhz.HasValue && _sensors.GpuCoreClockMhz.Value > 0)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "GPU 频率",
                        Value = _sensors.GpuCoreClockMhz.Value.ToString(CultureInfo.InvariantCulture) + " MHz",
                        ValueColor = Theme.TextPrimary,
                        DotColor = null
                    });
                }
                if (_sensors.GpuVramUsedBytes.HasValue && _sensors.GpuVramTotalBytes.HasValue && _sensors.GpuVramTotalBytes.Value > 0)
                {
                    double usedGb = _sensors.GpuVramUsedBytes.Value / (1024.0 * 1024.0 * 1024.0);
                    double totGb = _sensors.GpuVramTotalBytes.Value / (1024.0 * 1024.0 * 1024.0);
                    double? vPct = _sensors.GpuVramPercent;
                    Color vc = (vPct.HasValue && vPct.Value >= 95.0) ? Theme.Red
                        : ((vPct.HasValue && vPct.Value >= 85.0) ? Theme.Amber : Theme.TextPrimary);
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "显存占用",
                        Value = usedGb.ToString("0.1", CultureInfo.InvariantCulture) + "/" + totGb.ToString("0.1", CultureInfo.InvariantCulture) + " GB",
                        ValueColor = vc,
                        DotColor = (vPct.HasValue && vPct.Value >= 85.0) ? (Color?)vc : null
                    });
                }
                if (_sensors.GpuFanPercent.HasValue)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "GPU 风扇",
                        Value = _sensors.GpuFanPercent.Value.ToString(CultureInfo.InvariantCulture) + "%",
                        ValueColor = Theme.TextPrimary,
                        DotColor = null
                    });
                }
                if (_sensors.DiskTempC.HasValue)
                {
                    double dt = _sensors.DiskTempC.Value;
                    Color dc = dt >= 70.0 ? Theme.Red : (dt >= 60.0 ? Theme.Amber : Theme.Emerald);
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "磁盘温度",
                        Value = dt.ToString("0", CultureInfo.InvariantCulture) + "°C",
                        ValueColor = dc,
                        DotColor = dc
                    });
                }
                if (_sensors.SystemFanRpm.HasValue && _sensors.SystemFanRpm.Value > 0)
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "主板风扇",
                        Value = _sensors.SystemFanRpm.Value.ToString(CultureInfo.InvariantCulture) + " RPM",
                        ValueColor = Theme.TextPrimary,
                        DotColor = null
                    });
                }
                if (!string.IsNullOrEmpty(_sensors.SourceSummary))
                {
                    _powerBadges.Add(new SplitBadgeItem
                    {
                        Label = "传感器源",
                        Value = _sensors.SourceSummary,
                        ValueColor = Theme.TextSecondary,
                        DotColor = null
                    });
                }
            }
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
            if (_sensors != null && !string.IsNullOrEmpty(_sensors.GpuName))
            {
                parts.Add(_sensors.GpuName);
            }
            if (_snapshot != null && !string.IsNullOrEmpty(_snapshot.PrimaryNetName))
            {
                parts.Add(_snapshot.PrimaryNetName);
            }
            return parts.Count > 0 ? string.Join(" | ", parts.ToArray()) : "";
        }

        private void ClearTiles()
        {
            foreach (Bitmap tile in _tiles.Values) tile.Dispose();
            _tiles.Clear();
            _dirtyTiles.Clear();
            _tileOrder.Clear();
            _tileWidth = 0;
        }

        private void InvalidateTiles()
        {
            if (Width <= 0 || _tileWidth != Width)
            {
                ClearTiles();
                return;
            }
            foreach (int key in _tiles.Keys) _dirtyTiles.Add(key);
        }

        private Bitmap GetTile(int top)
        {
            if (_tileWidth != Width)
            {
                ClearTiles();
                _tileWidth = Width;
            }

            Bitmap tile;
            bool existed = _tiles.TryGetValue(top, out tile);
            if (existed && !_dirtyTiles.Remove(top)) return tile;

            if (!existed)
            {
                // Keep only the visible document tiles plus a small margin for wheel reversal.
                int maxTiles = (Height + TileHeight - 1) / TileHeight + 3;
                if (_tiles.Count >= maxTiles && _tileOrder.Count > 0)
                {
                    int oldest = _tileOrder.Dequeue();
                    Bitmap recycled;
                    if (_tiles.TryGetValue(oldest, out recycled))
                    {
                        _tiles.Remove(oldest);
                        _dirtyTiles.Remove(oldest);
                        if (recycled.Width == Width && recycled.Height == TileHeight)
                            tile = recycled;
                        else
                            recycled.Dispose();
                    }
                }
                if (tile == null)
                    tile = new Bitmap(Width, TileHeight, PixelFormat.Format32bppPArgb);
            }

            _renderTileTop = top;
            _renderClip = Rectangle.Inflate(new Rectangle(0, 0, tile.Width, tile.Height), Theme.S(5), Theme.S(5));
            try
            {
                NativeTextBitmap.PaintOpaque(tile, Theme.Canvas, delegate(Graphics layers)
                {
                    DrawPowerCard(layers);
                    DrawStorageCard(layers);
                    DrawDisplaysCard(layers);
                    DrawNetworkCard(layers);
                });
            }
            catch
            {
                if (!existed) tile.Dispose();
                throw;
            }
            finally { _renderTileTop = -1; }

            if (!existed)
            {
                _tiles.Add(top, tile);
                _tileOrder.Enqueue(top);
            }
            return tile;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle clip = Rectangle.Intersect(ClientRectangle, e.ClipRectangle);
            if (clip.IsEmpty || Width < 1 || Height < 1) return;
            if (_powerCardBounds.Width <= 0) RecomputeLayout();
            Graphics g = e.Graphics;
            if (!SystemInformation.HighContrast) g.CompositingQuality = CompositingQuality.AssumeLinear;
            int scroll = _scroll.ScrollOffset;
            for (int top = (clip.Top + scroll) / TileHeight * TileHeight; top < clip.Bottom + scroll; top += TileHeight)
                g.DrawImageUnscaled(GetTile(top), 0, top - scroll);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawCardMotion(g, clip, _powerCardBounds);
            DrawCardMotion(g, clip, _storageCardBounds);
            DrawCardMotion(g, clip, _displayCardBounds);
            DrawCardMotion(g, clip, _networkCardBounds);
            if (_spotlight.Alpha > .01f || _hoveredVolumeIndex >= 0 || _pressedOpenIndex >= 0)
            {
                for (int i = 0; i < _volumeSlots.Count; i++)
                {
                    var slot = _volumeSlots[i];
                    if (slot.Volume == null) continue;
                    var tile = ShiftToClient(slot.TileBounds);
                    if (!clip.IntersectsWith(tile)) continue;
                    Color accent = slot.Volume.LowSpaceWarning ? Theme.Amber : Theme.Accent;
                    if (i == _hoveredVolumeIndex)
                    {
                        var rect = new RectangleF(tile.X, tile.Y, tile.Width - 1, tile.Height - 1);
                        using (GraphicsPath path = KoraChrome.Chamfer(rect, Theme.Sf(5f)))
                        using (var pen = new Pen(Theme.HairlineStrong, Theme.Sf(1.25f)))
                            g.DrawPath(pen, path);
                        LatticeChrome.DrawCornerCrosshairs(g, rect, Theme.Sf(3), Theme.AccentBright, .55f);
                    }
                    LatticeChrome.DrawCardLight(g, tile, _spotlight, accent, false, 4);
                    if (i == _hoveredOpenIndex || i == _pressedOpenIndex)
                        DrawVolumeOpenButton(g, ShiftToClient(slot.OpenButtonBounds), i == _hoveredOpenIndex, i == _pressedOpenIndex);
                }
            }
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (clip.IntersectsWith(track)) _scroll.Draw(g, track);
        }

        private static void DrawVolumeOpenButton(Graphics g, Rectangle bounds, bool hovered, bool pressed)
        {
            Color fill = pressed ? Theme.Picked : (hovered ? Theme.RaisedHover : Theme.CardSurface);
            Color border = hovered || pressed ? Theme.HairlineStrong : Theme.Hairline;
            // Kora creative v9: chamfer open button
            using (GraphicsPath obp = KoraChrome.Chamfer(new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f), Theme.Sf(4f)))
            using (var obf = new SolidBrush(fill))
            using (var obPen = new Pen(border, 1f))
            {
                g.FillPath(obf, obp);
                g.DrawPath(obPen, obp);
            }
            float icon = Theme.Sf(12);
            Icons.Draw(g, IconKind.FolderOpen,
                new RectangleF(bounds.X + Theme.Sf(9), bounds.Y + (bounds.Height - icon) * .5f, icon, icon),
                hovered ? Theme.Accent : Theme.TextSecondary, Theme.Sf(1.35f));
            TextRenderer.DrawText(g, "打开", Theme.FontMicro,
                new Rectangle(bounds.X + Theme.S(24), bounds.Y, Math.Max(Theme.S(20), bounds.Width - Theme.S(28)), bounds.Height),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawCardMotion(Graphics g, Rectangle clip, Rectangle doc)
        {
            if (g == null || doc.Width < 4 || doc.Height < 4) return;
            Rectangle card = ShiftToClient(doc);
            if (card.Width < 4 || card.Height < 4) return;
            if (!clip.IntersectsWith(Rectangle.Inflate(card, Theme.S(4), Theme.S(4)))) return;
            LatticeChrome.DrawCardLight(g, card, _spotlight, Theme.Accent, true, 4);
            int y = card.Y + Theme.S(42);
            var rail = new Rectangle(card.X, y - Theme.S(6), card.Width, Theme.S(12));
            if (clip.IntersectsWith(rail))
                _gridBeam.DrawBeamsOnLines(g, rail, new float[] { y }, null, Theme.IsDark ? .78f : .62f);
            if (_pulses.HasActive) _pulses.Draw(g, card);
        }

        private void DrawCardHeader(Graphics g, Rectangle card, IconKind icon, Color iconColor, string title, out int rightAvailableX)
        {
            int headerH = Theme.S(42);
            int padX = Theme.S(16);
            float iconS = Theme.Sf(16f);
            // Kora creative v9: black chamfer section tab replaces icon + plain title
            int tabY = card.Y + (headerH - Theme.S(20)) / 2;
            int tabW = KoraChrome.DrawSectionTab(g, card.X + padX, tabY, title);
            rightAvailableX = card.X + padX + tabW + Theme.S(10);

            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, card.X + 1, card.Y + headerH, card.Right - 2, card.Y + headerH);
            }

        }

        private void DrawPowerCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_powerCardBounds);
            if (!card.IntersectsWith(_renderClip)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 4f);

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
            int offset = _renderTileTop;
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

            // Kora creative v9: mains trace beside the AC hero when there is no battery
            if (p != null && !p.HasBattery)
            {
                int acW = TextRenderer.MeasureText(heroText, Theme.FontMonoHero, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                float wx = heroX + acW + Theme.Sf(10f), ww = Theme.Sf(36f);
                float wcy = bodyY - Theme.S(2) + Theme.Sf(15f), amp = Theme.Sf(5f);
                if (wx + ww <= card.Right - Theme.S(16))
                {
                    using (var axp = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 110 : 95), 1f))
                        g.DrawLine(axp, wx, wcy, wx + ww, wcy);
                    var wpts = new PointF[25];
                    for (int k = 0; k < wpts.Length; k++)
                    {
                        float t = k / 24f;
                        wpts[k] = new PointF(wx + ww * t, wcy - amp * (float)Math.Sin(t * Math.PI * 4.0));
                    }
                    using (var wp = new Pen(Theme.Accent, Theme.Sf(1.5f))) g.DrawLines(wp, wpts);
                }
            }

            if (showBar)
            {
                int barY = bodyY + Theme.S(34);
                int barH = Theme.S(6);
                // Kora creative v9: battery shell with a terminal nub around the cell gauge
                float nubW = Theme.Sf(3f), shellPad = Theme.Sf(2f);
                var shell = new RectangleF(heroX, barY - shellPad, heroW - Theme.S(8) - nubW, barH + shellPad * 2f);
                using (GraphicsPath shp = KoraChrome.Chamfer(shell, Theme.Sf(2f)))
                using (var shPen = new Pen(Theme.TextMuted, Theme.Sf(1.2f))) // Kora creative v9: readable battery shell
                    g.DrawPath(shPen, shp);
                using (var nb = new SolidBrush(Theme.TextMuted))
                    g.FillRectangle(nb, shell.Right + 1f, shell.Y + shell.Height * 0.3f, nubW - 1f, shell.Height * 0.4f);
                DrawFlatProgressBar(g, new RectangleF(shell.X + shellPad, barY, shell.Width - shellPad * 2f, barH), barPct / 100.0, barColor);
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
                if (!br.IntersectsWith(_renderClip)) continue;
                Theme.DrawSplitBadge(g, br, b.Label, b.Value, b.ValueColor, b.DotColor);
            }
        }

        private void DrawStorageCard(Graphics g)
        {
            Rectangle card = ShiftToClient(_storageCardBounds);
            if (!card.IntersectsWith(_renderClip)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 4f);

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
                if (!tile.IntersectsWith(_renderClip)) continue;

                LatticeChrome.DrawLatticeCard(g, tile, Theme.Well, Theme.Hairline,
                    null, vol.LowSpaceWarning ? Theme.Amber : Theme.Accent, false, false, 4f);
                // Kora creative v9: filing spine on the tile edge (accent for external, muted for internal)
                {
                    Color spineInk = vol.IsRemovable ? (Theme.IsDark ? Color.FromArgb(204, 255, 0) : Color.FromArgb(106, 138, 12)) : Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 150 : 130);
                    float spInset = Theme.Sf(8f);
                    using (var spb = new SolidBrush(spineInk))
                        g.FillRectangle(spb, tile.X + 1f, tile.Y + spInset, Theme.Sf(3f), Math.Max(2f, tile.Height - spInset * 2f));
                }

                int pad = Theme.S(12);
                Rectangle btnRect = ShiftToClient(slot.OpenButtonBounds);
                DrawVolumeOpenButton(g, btnRect, false, false);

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
                int minTitleW = vol.LowSpaceWarning ? Theme.S(28) : Theme.S(64);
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

                // Kora creative v9: warning tag first so it is never dropped for lack of room
                if (warnW > 0 && px + warnW <= maxLeftEnd)
                {
                    DrawFlatTag(g, new RectangleF(px, tagY, warnW, tagH), "空间不足", Theme.FontMicro, Theme.AmberFill, Theme.AmberBorder, Theme.Amber);
                    px += warnW + Theme.S(5);
                }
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


                // Middle: crisp 5px usage bar
                int barY = topY + topH + Theme.S(12);
                int barH = Theme.S(5);
                double usedFrac = Math.Max(0.0, Math.Min(1.0, vol.UsedPercent / 100.0));
                Color barFill = Theme.PickThresholdColor(vol.UsedPercent);
                DrawFlatProgressBar(g, new RectangleF(tile.X + pad, barY, tile.Width - pad * 2, barH), usedFrac, barFill);
                // Kora creative v9: quarter ticks under the cell gauge
                using (var qPen = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 170 : 150), 1f))
                {
                    float gw = tile.Width - pad * 2;
                    for (int q = 0; q <= 4; q++)
                    {
                        float qx = (float)Math.Round(tile.X + pad + gw * q / 4f) + 0.5f;
                        if (q == 4) qx -= 1f;
                        float qh = (q == 2) ? Theme.Sf(4f) : Theme.Sf(2.5f);
                        g.DrawLine(qPen, qx, barY + barH + Theme.Sf(1.5f), qx, barY + barH + Theme.Sf(1.5f) + qh);
                    }
                }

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
            if (!card.IntersectsWith(_renderClip)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 4f);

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

            using (var sep = new Pen(Theme.Hairline, 1f))
            for (int i = 0; i < count; i++)
            {
                DisplayMonitorInfo disp = displays[i];
                var rowRect = new Rectangle(card.X + padX, curY, card.Width - padX * 2, rowH);

                if (i > 0)
                {
                    g.DrawLine(sep, rowRect.X, rowRect.Y, rowRect.Right, rowRect.Y);
                }

                // Kora creative v9: miniature screen drawn at the monitor real aspect ratio
                {
                    float boxW = Theme.Sf(18f), boxH = Theme.Sf(14f);
                    float ar = (disp.WidthPx > 0 && disp.HeightPx > 0) ? (float)disp.WidthPx / (float)disp.HeightPx : 16f / 9f;
                    float sw = boxW, sh = boxW / ar;
                    if (sh > boxH) { sh = boxH; sw = boxH * ar; }
                    float sx = rowRect.X + (boxW - sw) * 0.5f;
                    float sy = rowRect.Y + (rowRect.Height - sh) * 0.5f - Theme.Sf(2f);
                    Color scrInk = disp.IsPrimary ? Theme.Accent : Theme.TextSecondary;
                    var scr = new RectangleF(sx, sy, sw, sh);
                    using (GraphicsPath sp = KoraChrome.Chamfer(scr, Theme.Sf(2f)))
                    using (var spen = new Pen(scrInk, Theme.Sf(1.4f)))
                    {
                        if (disp.IsPrimary) using (var sfb = new SolidBrush(Theme.WithAlpha(scrInk, 46))) g.FillPath(sfb, sp);
                        g.DrawPath(spen, sp);
                        float scx = sx + sw * 0.5f;
                        g.DrawLine(spen, scx, sy + sh, scx, sy + sh + Theme.Sf(2.5f));
                        g.DrawLine(spen, scx - Theme.Sf(3.5f), sy + sh + Theme.Sf(2.5f), scx + Theme.Sf(3.5f), sy + sh + Theme.Sf(2.5f));
                    }
                }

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
            if (!card.IntersectsWith(_renderClip)) return;

            LatticeChrome.DrawLatticeCard(g, card, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 4f);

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
            // Kora creative v9: chamfered throughput banner
            using (GraphicsPath bnp = KoraChrome.Chamfer(new RectangleF(bannerRect.X, bannerRect.Y, bannerRect.Width - 1f, bannerRect.Height - 1f), Theme.Sf(6f)))
            using (var bnb = new SolidBrush(Theme.Well))
            using (var bnPen = new Pen(Theme.Hairline, 1f))
            {
                g.FillPath(bnb, bnp);
                g.DrawPath(bnPen, bnp);
            }

            int midX = bannerRect.X + bannerRect.Width / 2;
            using (var vSep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(vSep, midX, bannerRect.Y + Theme.S(10), midX, bannerRect.Bottom - Theme.S(10));
            }

            double downBps = _snapshot == null ? 0.0 : _snapshot.TotalDownloadBps;
            double upBps = _snapshot == null ? 0.0 : _snapshot.TotalUploadBps;
            // Kora creative v9: down/up share strip along the banner floor
            {
                double tot = downBps + upBps;
                float stripH = Theme.Sf(2f);
                float sx0 = bannerRect.X + Theme.Sf(8f), sxw = bannerRect.Width - Theme.Sf(16f);
                float sy0 = bannerRect.Bottom - Theme.Sf(5f);
                if (tot > 1.0 && sxw > 8f)
                {
                    float dw = (float)(sxw * downBps / tot);
                    using (var db = new SolidBrush(Theme.Accent)) g.FillRectangle(db, sx0, sy0, dw, stripH);
                    // Kora creative v9: upload segment in a neutral tone with a seam gap so the split reads at a glance
                    float gap = Theme.Sf(2f);
                    float uw = sxw - dw - gap;
                    if (uw > 0.5f) using (var ub = new SolidBrush(Theme.WithAlpha(Theme.TextPrimary, Theme.IsDark ? 150 : 120))) g.FillRectangle(ub, sx0 + dw + gap, sy0, uw, stripH);
                }
                else if (sxw > 8f)
                {
                    using (var eb = new SolidBrush(Theme.WithAlpha(Theme.TextMuted, 60))) g.FillRectangle(eb, sx0, sy0, sxw, stripH);
                }
            }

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
            using (var sep = new Pen(Theme.Hairline, 1f))
            for (int i = 0; i < count; i++)
            {
                NetworkAdapterInfo nic = adapters[i];
                var rowRect = new Rectangle(card.X + padX, curY, card.Width - padX * 2, rowH);

                if (i > 0)
                {
                    g.DrawLine(sep, rowRect.X, rowRect.Y, rowRect.Right, rowRect.Y);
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
            // Kora creative v9: discrete cell gauge (same cell language as the home counter wheels)
            if (rect.Width < 4f || rect.Height < 2f) return;
            SmoothingMode oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            Color trackColor = Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 70 : 72);
            KoraChrome.DrawCellTrack(g, rect, trackColor);
            double clamped = fraction < 0.0 ? 0.0 : (fraction > 1.0 ? 1.0 : fraction);
            if (clamped > 0.004) KoraChrome.DrawCellFill(g, rect, (float)clamped, fillColor);
            g.SmoothingMode = oldSm;
        }

        private static void DrawFlatTag(Graphics g, RectangleF rect, string text, Font font, Color fill, Color border, Color ink)
        {
            if (rect.Width < 6f || rect.Height < 6f) return;
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Theme.Sf(4f)))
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
        private readonly EventHandler _displaySettingsHandler;
        private Control _ownerContext;
        private HudLayeredWindow _overlay;
        private HudBackdropHostWindow _backdropHost;
        private readonly HudLiquidGlassRenderer _glass = new HudLiquidGlassRenderer();
        private readonly HudNativeGlassBackdrop _nativeBackdrop = new HudNativeGlassBackdrop();
        private bool _nativeActive;
        private bool _stageExpandedForDrag;
        private float _nativeDpiScale;
        private bool _syncingHitTarget;
        private Rectangle _dragScreenBounds;
        private Rectangle _dragWorkArea;
        private HudGlassSettings _glassSettings;
        private HudGlassTweaksForm _tweaksForm;
        private ContextMenuStrip _hudMenu;
        private bool _pinExpandedForTweaks;
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly Timer _hoverTimer = new Timer();
        private readonly Timer _edgeRetractTimer = new Timer { Interval = 360 };
        private readonly Timer _fullscreenWatchdog = new Timer { Interval = 550 };
        private bool _edgeAutoHideRevealed;
        private bool _suppressedByFullscreen;

        // 1:1 Web-demo second-order spring physics (index.html lines 1425-1459)
        private bool _expandedTarget;
        private float _hudCx, _hudCy;
        private float _targetCx, _targetCy;
        private float _velX, _velY;
        private float _springW, _springH;
        private float _targetW, _targetH;
        private float _velW, _velH;
        private float _squashX = 1f, _squashY = 1f;
        private float _vSqX, _vSqY;
        private float _expansionValue;
        private float _dragOffX, _dragOffY;

        private IList<double> _cpuHistory = new double[0];
        private Point? _restingAnchor;
        private Bitmap _readoutFrame;
        private bool _refreshingReadout;
        private long _lastBackdropTick;
        private long _lastOverlayUploadTick;

        private MonitorTelemetryFrame _telemetryFrame;
        private HudDisplayConfig _displayConfig = HudDisplayConfig.CreateDefault();
        private AlertPolicy _alertPolicy = AlertPolicy.CreateDefault();
        private string _awakeLabel = "";

        private Rectangle _closeRect;
        private Rectangle _tweaksRect;
        private readonly HudReadoutInteractionState _uiState = new HudReadoutInteractionState();
        private readonly KippeFoldProgressLine _kippeFold = new KippeFoldProgressLine();
        private readonly Timer _copiedClearTimer = new Timer { Interval = 1600 };
        private bool _hoverClose;
        private bool _hoverTweaks;
        private bool _mouseDown;
        private bool _mouseDownOnClose;
        private bool _mouseDownOnTweaks;
        private bool _dragging;
        private bool _userMoved;
        private int _dockedEdge = 1; // 0=Free, 1=Top, 2=Bottom, 3=Left, 4=Right
        private bool _initialEdgeLoaded;
        private int _lastMonitorIndex = -2;
        private Point _dragStartScreen;

        public event EventHandler RestoreMainRequested;
        public event EventHandler HudClosedByUser;
        public event EventHandler ExitAppRequested;
        public event EventHandler ConfigureMetricsRequested;
        public event EventHandler SwitchToTaskbarBarRequested;
        public event EventHandler DisplayConfigChangedByHud;
        public event EventHandler TogglePauseRequested;
        public event EventHandler CycleKeepAwakeRequested;
        public event EventHandler<string> CopyClipboardRequested;
        public event EventHandler<string> InspectPeripheralRequested;

        public MiniHudForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = BrandAsset.AppName + " Mini HUD";
            AccessibleName = "系统监控悬浮岛";

            Size initSize = Theme.SSize(174, 46);
            _springW = _targetW = initSize.Width;
            _springH = _targetH = initSize.Height;
            Size = initSize;
            UpdateInputRegion();
            PositionTopCenter();
            _glassSettings = HudGlassSettings.LoadFromDisk();
            _glass.ApplySettings(_glassSettings);
            _glass.SyncInitialPolarity(Theme.IsDark);

            _themeHandler = delegate
            {
                if (IsDisposed) return;
                SnapSizeToCurrentTarget();
                _lastBackdropTick = 0;
                SampleBackdropNow(false, true);
                RefreshReadout();
            };
            Theme.ThemeChanged += _themeHandler;

            _displaySettingsHandler = delegate
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed || !Visible) return;
                        SyncStageToVirtualScreen();
                        ClampSpringTargetsToWorkingArea(ResolveTargetWorkingArea(true), true);
                        RefreshReadout();
                    });
                }
                catch (Exception) { }
            };
            SystemEvents.DisplaySettingsChanged += _displaySettingsHandler;

            _hoverTimer.Tick += delegate
            {
                _hoverTimer.Stop();
                if (Visible && !_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)
                {
                    bool keepExpanded = _pinExpandedForTweaks && _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible;
                    SetExpanded(keepExpanded || ContainsHudPoint(PointToClient(Cursor.Position)));
                }
            };
            _edgeRetractTimer.Tick += delegate
            {
                _edgeRetractTimer.Stop();
                if (IsDisposed || !Visible || _dragging || _mouseDown) return;
                bool keepOpen = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible) ||
                                (_hudMenu != null && !_hudMenu.IsDisposed && _hudMenu.Visible) ||
                                ContainsHudPoint(PointToClient(Cursor.Position));
                if (!keepOpen && _displayConfig != null && _displayConfig.HudEdgeAutoHide)
                {
                    SetEdgeAutoHideRevealed(false);
                }
            };
            _fullscreenWatchdog.Tick += OnFullscreenWatchdogTick;
            _uiState.KippeFold = _kippeFold;
            _copiedClearTimer.Tick += delegate
            {
                _copiedClearTimer.Stop();
                _uiState.CopiedFeedback = "";
                RefreshReadout();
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
            // Ensure native backdrop/stage is live before constructing Liquid Glass Tweaks Panel
            if (Visible && !_nativeActive && !SystemInformation.HighContrast)
                SyncNativeBackdrop(false);

            bool wantNativeGlass = (_nativeActive && _nativeBackdrop.IsAvailable && !SystemInformation.HighContrast);
            if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.IsNativeGlassMode != wantNativeGlass)
            {
                _tweaksForm.Dispose();
                _tweaksForm = null;
            }

            if (_tweaksForm == null || _tweaksForm.IsDisposed)
            {
                _tweaksForm = new HudGlassTweaksForm(_glassSettings, _nativeBackdrop, _backdropHost, Handle);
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
                    SyncStageBounds(_stageExpandedForDrag);
                    RefreshReadout();
                };
                _tweaksForm.LocationChanged += delegate
                {
                    if (IsDisposed || _tweaksForm == null || !_tweaksForm.Visible) return;
                    SyncStageBounds(_stageExpandedForDrag);
                };
            }
            _tweaksForm.AttachStageContext(_nativeBackdrop, _backdropHost, Handle);
            _tweaksForm.SyncSettings(_glassSettings);
            _tweaksForm.PinExpanded = _pinExpandedForTweaks;
            _tweaksForm.AnchorNear(Bounds);
            _tweaksForm.Show();
            _tweaksForm.BringToFront();
            SyncStageBounds(_stageExpandedForDrag);
            EnsureStackZOrder();
            _nativeBackdrop.ReassertZOrderAndCapture();
            RefreshReadout();
        }

        private void ShowHudContextMenu(Point screenPoint)
        {
            if (_hudMenu != null)
            {
                _hudMenu.Dispose();
                _hudMenu = null;
            }
            _hudMenu = new KoraContextMenuStrip();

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
            var tweaksItem = new ToolStripMenuItem("打开液态玻璃微调面板...");
            tweaksItem.Checked = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible);
            tweaksItem.Click += delegate { ToggleGlassTweaks(); };
            _hudMenu.Items.Add(tweaksItem);

            var metricsCfgItem = new ToolStripMenuItem("自定义显示指标与预警...");
            metricsCfgItem.Click += delegate
            {
                EventHandler cfg = ConfigureMetricsRequested;
                if (cfg != null) cfg(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(metricsCfgItem);

            var switchBarItem = new ToolStripMenuItem("切换为极简任务栏监控条");
            switchBarItem.Click += delegate
            {
                EventHandler sw = SwitchToTaskbarBarRequested;
                if (sw != null) sw(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(switchBarItem);

            var edgeAutoHideItem = new ToolStripMenuItem("贴边自动收纳（悬停滑出，低侵入）");
            edgeAutoHideItem.Checked = _displayConfig != null && _displayConfig.HudEdgeAutoHide;
            edgeAutoHideItem.Click += delegate
            {
                if (_displayConfig == null) return;
                _displayConfig.HudEdgeAutoHide = !_displayConfig.HudEdgeAutoHide;
                ApplyEdgeAutoHideState(_displayConfig.HudEdgeAutoHide ? false : true);
                if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(edgeAutoHideItem);

            var fsHideItem = new ToolStripMenuItem("全屏软件 / 游戏时自动隐藏");
            fsHideItem.Checked = _displayConfig != null && _displayConfig.HudAutoHideFullscreen;
            fsHideItem.Click += delegate
            {
                if (_displayConfig == null) return;
                _displayConfig.HudAutoHideFullscreen = !_displayConfig.HudAutoHideFullscreen;
                if (!_displayConfig.HudAutoHideFullscreen && _suppressedByFullscreen)
                    RestoreFromFullscreenSuppression();
                if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(fsHideItem);

            var edgeMenu = new ToolStripMenuItem("液化融入屏幕边框");
            var snapTop = new ToolStripMenuItem("融入顶部边框（横向胶囊）");
            snapTop.Checked = (_dockedEdge == 1);
            snapTop.Click += delegate { SnapLiquidIslandToEdge(1); };
            var snapLeft = new ToolStripMenuItem("融入左侧边框（竖向侧条）");
            snapLeft.Checked = (_dockedEdge == 3);
            snapLeft.Click += delegate { SnapLiquidIslandToEdge(3); };
            var snapRight = new ToolStripMenuItem("融入右侧边框（竖向侧条）");
            snapRight.Checked = (_dockedEdge == 4);
            snapRight.Click += delegate { SnapLiquidIslandToEdge(4); };
            var snapBottom = new ToolStripMenuItem("融入底部任务栏边缘");
            snapBottom.Checked = (_dockedEdge == 2);
            snapBottom.Click += delegate { SnapLiquidIslandToEdge(2); };
            var snapFree = new ToolStripMenuItem("脱离边框（自由悬浮）");
            snapFree.Checked = (_dockedEdge == 0);
            snapFree.Click += delegate { SnapLiquidIslandToEdge(0); };
            edgeMenu.DropDownItems.AddRange(new ToolStripItem[] { snapTop, snapLeft, snapRight, snapBottom, new ToolStripSeparator(), snapFree });
            _hudMenu.Items.Add(edgeMenu);

            var resetPosItem = new ToolStripMenuItem("重置悬浮岛到顶部贴边居中");
            resetPosItem.Click += delegate { ResetPositionToTopCenter(); };
            _hudMenu.Items.Add(resetPosItem);

            var openMainItem = new ToolStripMenuItem("打开主界面");
            openMainItem.Click += delegate
            {
                EventHandler restore = RestoreMainRequested;
                if (restore != null) restore(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(openMainItem);

            var hideItem = new ToolStripMenuItem("仅隐藏悬浮岛");
            hideItem.Click += delegate
            {
                Hide();
                EventHandler closed = HudClosedByUser;
                if (closed != null) closed(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(hideItem);

            _hudMenu.Items.Add(new ToolStripSeparator());
            var exitAppItem = new ToolStripMenuItem("完全退出 Kora");
            exitAppItem.Click += delegate
            {
                EventHandler exit = ExitAppRequested;
                if (exit != null) exit(this, EventArgs.Empty);
            };
            _hudMenu.Items.Add(exitAppItem);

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

        private Size GetCollapsedPillSize(Rectangle wa)
        {
            if (_dockedEdge == 3 || _dockedEdge == 4)
            {
                // Sleek vertical side-rail capsule melted flush along left/right screen bezel (58x126 DIP)
                int vw = Theme.S(58);
                int vh = Math.Min(Theme.S(126), Math.Max(Theme.S(84), wa.Height - Theme.S(24)));
                return new Size(vw, vh);
            }
            // Exact 1:1 parity with index.html plush horizontal capsule proportions (174x46 DIP, r=23 DIP)
            int compactWidthDip = string.IsNullOrEmpty(_awakeLabel) ? 174 : 262;
            int w = Math.Min(Theme.S(compactWidthDip), Math.Max(1, wa.Width - Theme.S(8)));
            int h = Theme.S(46);
            return new Size(w, h);
        }

        private Size GetExpandedPillSize(Rectangle wa)
        {
            // Clean unified 3-page Liquid Glass Control Center (372x168 DIP, r=26 DIP)
            int w = Math.Min(Theme.S(372), Math.Max(1, wa.Width - Theme.S(8)));
            int h = Theme.S(168);
            return new Size(w, h);
        }

        private Rectangle ComputeCurrentPillRect()
        {
            int w = Math.Max(16, (int)Math.Round(_springW));
            int h = Math.Max(16, (int)Math.Round(_springH));
            int x = (int)Math.Round(_hudCx - w * 0.5f);
            int y = (int)Math.Round(_hudCy - h * 0.5f);
            return new Rectangle(x, y, w, h);
        }

        private void ComputeExpandTargets(bool expanded, Rectangle wa, out float targetW, out float targetH, out float targetCx, out float targetCy)
        {
            Size sz = expanded ? GetExpandedPillSize(wa) : GetCollapsedPillSize(wa);
            targetW = sz.Width;
            targetH = sz.Height;

            Rectangle mon = wa;
            try
            {
                Screen scr = Screen.FromPoint(new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy)));
                if (scr != null) mon = scr.Bounds;
            }
            catch (Exception) { }

            float inset = Theme.Sf(2f);
            float smoothK = (_displayConfig != null ? _displayConfig.NotchSmoothK : 24f) * Math.Max(1f, Theme.DpiScale);
            float edgeMargin = smoothK * 0.6f;

            float safeMinX = mon.Left + targetW * 0.5f + edgeMargin;
            float safeMaxX = Math.Max(safeMinX, mon.Right - targetW * 0.5f - edgeMargin);
            float safeMinY = mon.Top + targetH * 0.5f + edgeMargin;
            float safeMaxY = Math.Max(safeMinY, wa.Bottom - targetH * 0.5f - edgeMargin);

            float refCx = _userMoved && _hudCx > mon.Left - 100 ? _hudCx : (mon.Left + mon.Width * 0.5f);
            float refCy = _userMoved && _hudCy > mon.Top - 100 ? _hudCy : (mon.Top + wa.Height * 0.5f);

            if (_dockedEdge == 1) // Top: blooms downward
            {
                targetCx = ClampF(refCx, safeMinX, safeMaxX);
                targetCy = mon.Top + targetH * 0.5f - inset;
                return;
            }
            if (_dockedEdge == 2) // Bottom: blooms upward
            {
                targetCx = ClampF(refCx, safeMinX, safeMaxX);
                targetCy = wa.Bottom - targetH * 0.5f + inset;
                return;
            }
            if (_dockedEdge == 3) // Left: blooms rightward, vertically centered
            {
                targetCx = mon.Left + targetW * 0.5f - inset;
                targetCy = ClampF(refCy, safeMinY, safeMaxY);
                return;
            }
            if (_dockedEdge == 4) // Right: blooms leftward, vertically centered
            {
                targetCx = mon.Right - targetW * 0.5f + inset;
                targetCy = ClampF(refCy, safeMinY, safeMaxY);
                return;
            }

            // Free floating
            Point anchor = _userMoved
                ? (_restingAnchor ?? new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy - _springH * 0.5f)))
                : new Point(wa.Left + wa.Width / 2, wa.Top - Theme.S(2));

            float minCx = wa.Left + targetW * 0.5f - inset;
            float maxCx = Math.Max(minCx, wa.Right - targetW * 0.5f + inset);
            float minTop = wa.Top - inset;
            float maxTop = Math.Max(minTop, wa.Bottom - targetH + inset);
            float clampedTop = Math.Max(minTop, Math.Min(maxTop, anchor.Y));

            targetCx = Math.Max(minCx, Math.Min(maxCx, anchor.X));
            targetCy = clampedTop + targetH * 0.5f;
        }

        private void UpdateExpansionValue(Rectangle wa)
        {
            Size collapsed = GetCollapsedPillSize(wa);
            Size expanded = GetExpandedPillSize(wa);
            float curMin = Math.Min(_springW, _springH);
            float colMin = Math.Min(collapsed.Width, collapsed.Height);
            float expMin = Math.Min(expanded.Width, expanded.Height);
            float span = Math.Max(1f, expMin - colMin);
            _expansionValue = Math.Max(0f, Math.Min(1f, (curMin - colMin) / span));
        }

        private const float ExpandedInteractiveThreshold = 0.85f;

        private void UpdateActionButtonRects(int pillW)
        {
            bool showButtons = _expansionValue >= ExpandedInteractiveThreshold;
            _closeRect = showButtons
                ? new Rectangle(pillW - Theme.S(36), Theme.S(9), Theme.S(24), Theme.S(24)) : Rectangle.Empty;
            _tweaksRect = showButtons
                ? new Rectangle(pillW - Theme.S(66), Theme.S(9), Theme.S(24), Theme.S(24)) : Rectangle.Empty;

            if (showButtons)
            {
                for (int i = 0; i < 3; i++)
                    _uiState.TabRects[i] = new Rectangle(Theme.S(16 + i * 54), Theme.S(10), Theme.S(48), Theme.S(22));
                _uiState.DotMatrixRect = new Rectangle(Theme.S(116), Theme.S(49), Theme.S(140), Theme.S(44));
                for (int i = 0; i < 3; i++)
                    _uiState.BtRowRects[i] = new Rectangle(Theme.S(12), Theme.S(45 + i * 27), Math.Max(Theme.S(120), pillW - Theme.S(24)), Theme.S(24));
                _uiState.PausePillRect = new Rectangle(Theme.S(18), Theme.S(46), Theme.S(104), Theme.S(26));
                _uiState.AwakePillRect = new Rectangle(Theme.S(130), Theme.S(46), Theme.S(110), Theme.S(26));
                _uiState.EdgePillRect = new Rectangle(Theme.S(248), Theme.S(46), Theme.S(106), Theme.S(26));
                _uiState.ClipPrevRect = new Rectangle(Theme.S(284), Theme.S(93), Theme.S(20), Theme.S(18));
                _uiState.ClipNextRect = new Rectangle(Theme.S(334), Theme.S(93), Theme.S(20), Theme.S(18));
                _uiState.ClipRowRects[0] = new Rectangle(Theme.S(16), Theme.S(113), Math.Max(Theme.S(120), pillW - Theme.S(32)), Theme.S(20));
                _uiState.ClipRowRects[1] = new Rectangle(Theme.S(16), Theme.S(135), Math.Max(Theme.S(120), pillW - Theme.S(32)), Theme.S(20));
            }
            else
            {
                for (int i = 0; i < 3; i++) _uiState.TabRects[i] = Rectangle.Empty;
                _uiState.DotMatrixRect = Rectangle.Empty;
                for (int i = 0; i < 3; i++) _uiState.BtRowRects[i] = Rectangle.Empty;
                _uiState.PausePillRect = Rectangle.Empty;
                _uiState.AwakePillRect = Rectangle.Empty;
                _uiState.EdgePillRect = Rectangle.Empty;
                _uiState.ClipPrevRect = Rectangle.Empty;
                _uiState.ClipNextRect = Rectangle.Empty;
                _uiState.ClipRowRects[0] = Rectangle.Empty;
                _uiState.ClipRowRects[1] = Rectangle.Empty;
            }
        }

        private void SyncHitTargetBounds(Rectangle pillRect)
        {
            if (IsDisposed || Bounds == pillRect) return;
            bool sizeChanged = (Width != pillRect.Width || Height != pillRect.Height);
            _syncingHitTarget = true;
            try
            {
                Bounds = pillRect;
                if (sizeChanged)
                {
                    UpdateInputRegion();
                    UpdateActionButtonRects(pillRect.Width);
                }
            }
            finally
            {
                _syncingHitTarget = false;
            }
        }

        private void SetExpanded(bool expanded)
        {
            if (_expandedTarget == expanded) return;
            _expandedTarget = expanded;
            Rectangle wa = ResolveTargetWorkingArea(_userMoved);
            float tw, th, tcx, tcy;
            ComputeExpandTargets(expanded, wa, out tw, out th, out tcx, out tcy);
            _targetW = tw;
            _targetH = th;
            _targetCx = tcx;
            _targetCy = tcy;

            if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            {
                if (_glass.UseNativeBackdrop)
                {
                    _nativeBackdrop.SetSpringTarget(_targetCx, _targetCy, _targetW, _targetH, false);
                    if (expanded)
                    {
                        // Pre-expand invisible hit-target ONCE so 0 SetWindowPos/SetWindowRgn occur mid-animation.
                        int ew = Math.Max(16, (int)Math.Round(_targetW));
                        int eh = Math.Max(16, (int)Math.Round(_targetH));
                        int ex = (int)Math.Round(_targetCx - ew * 0.5f);
                        int ey = (int)Math.Round(_targetCy - eh * 0.5f);
                        SyncHitTargetBounds(new Rectangle(ex, ey, ew, eh));
                    }
                }
                AnimationScheduler.Wake();
            }
            else
            {
                _springW = _targetW; _springH = _targetH;
                _hudCx = _targetCx; _hudCy = _targetCy;
                _velW = _velH = _velX = _velY = 0f;
                UpdateExpansionValue(wa);
                SyncHitTargetBounds(ComputeCurrentPillRect());
                if (_glass.UseNativeBackdrop)
                    _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
                RefreshReadout();
            }
        }

        private static float ClampF(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        bool IAnimatable.Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;
            float clampedDt = Math.Max(0.001f, Math.Min(0.033f, dt));
            float dpi = Math.Max(1f, Theme.DpiScale);

            bool spotMoving = _spotlight.Step(clampedDt);
            bool prevLight = _glass.IsLightBackdrop;
            bool hadRipples = _glass.HasActiveRipples;
            bool glassMoving = _glass.Step(clampedDt);
            bool kippeMoving = _kippeFold.Step(clampedDt);

            if (_glass.UseNativeBackdrop)
            {
                // Native 160Hz C++ compositor-locked thread owns all drag/squash/expand springs!
                // UI thread performs ZERO SetWindowPos during motion and ONLY uploads text at <=60Hz on expand/polarity.
                Rectangle prevPill = ComputeCurrentPillRect();
                float prevExp = _expansionValue;

                float ncx, ncy, nw, nh, nsx, nsy;
                bool nativeMoving;
                if (_nativeBackdrop.TryGetMotionState(out ncx, out ncy, out nw, out nh, out nsx, out nsy, out nativeMoving))
                {
                    _hudCx = ncx;
                    _hudCy = ncy;
                    _springW = nw;
                    _springH = nh;
                    _squashX = nsx;
                    _squashY = nsy;
                }
                else
                {
                    nativeMoving = false;
                }

                int liveEdge = _nativeBackdrop.GetDockedEdge();
                bool edgeChanged = (liveEdge != _dockedEdge);
                if (edgeChanged)
                {
                    _dockedEdge = liveEdge;
                    _uiState.DockedEdge = liveEdge;
                }

                Rectangle wa = _dragging && !_dragWorkArea.IsEmpty ? _dragWorkArea : ResolveTargetWorkingArea(_userMoved);
                UpdateExpansionValue(wa);
                Rectangle curPill = ComputeCurrentPillRect();
                bool pillSizeChanged = curPill.Width != prevPill.Width || curPill.Height != prevPill.Height;
                bool expChanged = Math.Abs(_expansionValue - prevExp) > 0.004f;

                if (!_dragging)
                {
                    _nativeBackdrop.SetPointer(_spotlight.X, _spotlight.Y, _spotlight.Alpha);
                }

                if (_expansionValue >= ExpandedInteractiveThreshold && _closeRect.IsEmpty)
                {
                    UpdateActionButtonRects(Math.Max(Width, curPill.Width));
                }
                else if (_expansionValue < ExpandedInteractiveThreshold && !_closeRect.IsEmpty)
                {
                    UpdateActionButtonRects(curPill.Width);
                }

                // Sync invisible hit-target HWND ONCE when motion settles (0 SetWindowPos during drag/glide/expand!).
                if (!_dragging && !nativeMoving)
                {
                    if (_userMoved)
                        _restingAnchor = new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy - _springH * 0.5f));
                    SyncHitTargetBounds(curPill);
                    if (_stageExpandedForDrag)
                    {
                        _stageExpandedForDrag = false;
                        SyncStageBounds(false);
                    }
                }

                if (_dragging || nativeMoving)
                {
                    _glass.PollNativeLuminance();
                }
                if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                {
                    _tweaksForm.PollLuminance();
                }

                bool polarityChanged = (prevLight != _glass.IsLightBackdrop);
                bool sizeOrExpChanged = pillSizeChanged || expChanged || edgeChanged;
                long nowTick = Environment.TickCount & 0x7FFFFFFF;
                bool uploadDue = (nowTick < _lastOverlayUploadTick) || ((nowTick - _lastOverlayUploadTick) >= 16);
                if (polarityChanged || kippeMoving || edgeChanged || (sizeOrExpChanged && (!nativeMoving || uploadDue)))
                {
                    _lastOverlayUploadTick = nowTick;
                    RefreshReadout();
                }

                return _dragging || nativeMoving || spotMoving || glassMoving || kippeMoving;
            }

            // CPU fallback spring integration (when native D3D11/DComp is unavailable)
            const float maxStep = 0.008f;
            float kPos = _dragging ? 340f : 190f;
            float cPos = _dragging ? 28f : 20f;
            bool allowSizeSpring = !_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks;

            Rectangle fbPrevPill = ComputeCurrentPillRect();
            float fbPrevExp = _expansionValue;

            float remaining = clampedDt;
            while (remaining > 0f)
            {
                float step = remaining > maxStep ? maxStep : remaining;
                remaining -= step;

                _velX += ((_targetCx - _hudCx) * kPos - _velX * cPos) * step;
                _velY += ((_targetCy - _hudCy) * kPos - _velY * cPos) * step;
                _hudCx += _velX * step;
                _hudCy += _velY * step;

                float speedX = Math.Min(1f, Math.Abs(_velX) / (900f * dpi));
                float speedY = Math.Min(1f, Math.Abs(_velY) / (900f * dpi));
                float targetSqX = 1f + speedX * 0.085f - speedY * 0.045f;
                float targetSqY = 1f + speedY * 0.085f - speedX * 0.045f;
                _vSqX += ((targetSqX - _squashX) * 260f - _vSqX * 19f) * step;
                _vSqY += ((targetSqY - _squashY) * 260f - _vSqY * 19f) * step;
                _squashX = ClampF(_squashX + _vSqX * step, 0.86f, 1.14f);
                _squashY = ClampF(_squashY + _vSqY * step, 0.86f, 1.14f);

                if (allowSizeSpring)
                {
                    _velW += ((_targetW - _springW) * 240f - _velW * 24f) * step;
                    _velH += ((_targetH - _springH) * 240f - _velH * 24f) * step;
                    _springW = Math.Max(Theme.Sf(60f), _springW + _velW * step);
                    _springH = Math.Max(Theme.Sf(28f), _springH + _velH * step);
                }
            }

            float posEps = 0.08f * dpi;
            float velEps = 0.6f * dpi;
            bool posMoving = Math.Abs(_hudCx - _targetCx) > posEps || Math.Abs(_hudCy - _targetCy) > posEps
                          || Math.Abs(_velX) > velEps || Math.Abs(_velY) > velEps;
            bool sizeMoving = allowSizeSpring && (Math.Abs(_springW - _targetW) > posEps || Math.Abs(_springH - _targetH) > posEps
                          || Math.Abs(_velW) > velEps || Math.Abs(_velH) > velEps);
            bool sqMoving = Math.Abs(_squashX - 1f) > 0.0004f || Math.Abs(_squashY - 1f) > 0.0004f
                         || Math.Abs(_vSqX) > 0.004f || Math.Abs(_vSqY) > 0.004f;

            if (!posMoving && !_dragging)
            {
                _hudCx = _targetCx; _hudCy = _targetCy;
                _velX = _velY = 0f;
            }
            if (!sizeMoving && allowSizeSpring)
            {
                _springW = _targetW; _springH = _targetH;
                _velW = _velH = 0f;
            }
            if (!sqMoving && !_dragging)
            {
                _squashX = _squashY = 1f;
                _vSqX = _vSqY = 0f;
            }

            Rectangle fbWa = _dragging && !_dragWorkArea.IsEmpty ? _dragWorkArea : ResolveTargetWorkingArea(_userMoved);
            UpdateExpansionValue(fbWa);
            Rectangle fbCurPill = ComputeCurrentPillRect();
            bool fbSizeChanged = fbCurPill.Width != fbPrevPill.Width || fbCurPill.Height != fbPrevPill.Height;
            bool fbMoved = fbCurPill.X != fbPrevPill.X || fbCurPill.Y != fbPrevPill.Y;
            bool fbExpChanged = Math.Abs(_expansionValue - fbPrevExp) > 0.002f;

            if (fbMoved || fbSizeChanged)
            {
                SyncHitTargetBounds(fbCurPill);
            }
            if (fbSizeChanged || fbExpChanged || spotMoving || glassMoving || hadRipples || kippeMoving)
            {
                RefreshReadout();
            }
            else if (fbMoved && _overlay != null && !_overlay.IsDisposed && _overlay.Visible)
            {
                HudOverlayMargins margins = HudOverlayMargins.Current();
                _overlay.MoveOverlayTo(margins.ToOverlayLocation(fbCurPill.Location));
                if (_dragging && SampleBackdropIfDue(55)) RefreshReadout();
            }

            return _dragging || posMoving || sizeMoving || sqMoving || spotMoving || glassMoving || kippeMoving;
        }

        private void ScheduleHover(bool inside)
        {
            _hoverTimer.Stop();
            bool targetExpanded = inside || (_pinExpandedForTweaks && _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible);
            if (!Visible || _mouseDown || _mouseDownOnClose || _mouseDownOnTweaks || _expandedTarget == targetExpanded) return;
            _hoverTimer.Interval = targetExpanded ? 130 : 180;
            _hoverTimer.Start();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _edgeRetractTimer.Stop();
            if (_displayConfig != null && _displayConfig.HudEdgeAutoHide)
            {
                SetEdgeAutoHideRevealed(true);
            }
            ScheduleHover(true);
        }

        private void SetEdgeAutoHideRevealed(bool revealed)
        {
            _edgeAutoHideRevealed = revealed;
            bool enabled = _displayConfig != null && _displayConfig.HudEdgeAutoHide;
            if (_nativeActive)
            {
                _nativeBackdrop.SetEdgeAutoHide(enabled, revealed);
                AnimationScheduler.Wake();
            }
            else if (!enabled || revealed)
            {
                Rectangle wa = ResolveTargetWorkingArea(_userMoved);
                float tw, th, tcx, tcy;
                ComputeExpandTargets(_expandedTarget, wa, out tw, out th, out tcx, out tcy);
                _targetCx = tcx; _targetCy = tcy;
                AnimationScheduler.Wake();
            }
            else
            {
                // CPU fallback tuck to 9 DIP top peek lip
                Rectangle wa = ResolveTargetWorkingArea(_userMoved);
                _targetCy = wa.Top - _springH * 0.5f + Theme.Sf(9f);
                AnimationScheduler.Wake();
            }
        }

        private void ApplyEdgeAutoHideState(bool revealed)
        {
            _edgeAutoHideRevealed = revealed;
            bool enabled = _displayConfig != null && _displayConfig.HudEdgeAutoHide;
            if (_nativeActive)
            {
                _nativeBackdrop.SetEdgeAutoHide(enabled, revealed);
                AnimationScheduler.Wake();
            }
            else if (Visible)
            {
                SetEdgeAutoHideRevealed(revealed);
            }
        }

        private void OnFullscreenWatchdogTick(object sender, EventArgs e)
        {
            if (IsDisposed || !Visible) return;
            bool wantAutoHide = _displayConfig != null && _displayConfig.HudAutoHideFullscreen;
            if (!wantAutoHide)
            {
                if (_suppressedByFullscreen) RestoreFromFullscreenSuppression();
                return;
            }
            if (_dragging || (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)) return;

            bool full = TaskbarMonitorBar.IsFullscreenActive();
            if (full && !_suppressedByFullscreen)
            {
                _suppressedByFullscreen = true;
                if (_nativeActive) _nativeBackdrop.Hide(120);
                if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible) _overlay.Hide();
            }
            else if (!full && _suppressedByFullscreen)
            {
                RestoreFromFullscreenSuppression();
            }
        }

        private void RestoreFromFullscreenSuppression()
        {
            _suppressedByFullscreen = false;
            if (IsDisposed || !Visible) return;
            if (_nativeActive)
            {
                _nativeBackdrop.Show(140);
                ReassertTopmost();
            }
            else
            {
                RefreshReadout();
            }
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

        public void SnapLiquidIslandToEdge(int edge)
        {
            _dockedEdge = (edge >= 0 && edge <= 4) ? edge : 1;
            _uiState.DockedEdge = _dockedEdge;
            _userMoved = (_dockedEdge != 1);
            if (_displayConfig != null && _displayConfig.HudDockedEdge != _dockedEdge)
            {
                _displayConfig.HudDockedEdge = _dockedEdge;
                if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
            }
            Rectangle wa = ResolveTargetWorkingArea(_userMoved);
            float tw, th, tcx, tcy;
            ComputeExpandTargets(_expandedTarget, wa, out tw, out th, out tcx, out tcy);
            _targetW = tw; _targetH = th;
            _targetCx = tcx; _targetCy = tcy;

            if (_nativeActive)
            {
                _stageExpandedForDrag = true;
                SyncStageBounds(true);
                _nativeBackdrop.SnapToEdge(_dockedEdge);
                RefreshReadout();
                AnimationScheduler.Wake();
            }
            else
            {
                _springW = _targetW; _springH = _targetH;
                _hudCx = _targetCx; _hudCy = _targetCy;
                _restingAnchor = new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy - _springH * 0.5f));
                UpdateExpansionValue(wa);
                SyncHitTargetBounds(ComputeCurrentPillRect());
                RefreshReadout();
            }
        }

        public void SetDisplayOptions(HudDisplayConfig displayConfig, AlertPolicy alertPolicy)
        {
            if (displayConfig != null) _displayConfig = displayConfig;
            if (alertPolicy != null) _alertPolicy = alertPolicy;
            if (_displayConfig != null)
            {
                if (!_initialEdgeLoaded)
                {
                    _initialEdgeLoaded = true;
                    _dockedEdge = _displayConfig.HudDockedEdge;
                    _uiState.DockedEdge = _dockedEdge;
                    _userMoved = (_dockedEdge != 1);
                }
                ApplyClickThroughStyle();
                bool monitorChanged = (_lastMonitorIndex != -2 && _lastMonitorIndex != _displayConfig.MonitorIndex);
                _lastMonitorIndex = _displayConfig.MonitorIndex;
                if (_nativeActive)
                {
                    _nativeBackdrop.SetEdgeDockConfig(true, _displayConfig.NotchSmoothK, _displayConfig.NotchDetachThreshold, _displayConfig.NotchSnapThreshold);
                    _nativeBackdrop.SetEdgeAutoHide(_displayConfig.HudEdgeAutoHide, _edgeAutoHideRevealed || !_displayConfig.HudEdgeAutoHide);
                    _nativeBackdrop.SetMaxOpacity(_displayConfig.WidgetOpacityPercent / 100f);
                }
                if (monitorChanged)
                {
                    _userMoved = (_dockedEdge != 1);
                    PositionTopCenter();
                    if (_nativeActive)
                    {
                        SyncStageBounds(false);
                        _nativeBackdrop.SnapToEdge(_dockedEdge);
                    }
                }
                if (!_displayConfig.HudAutoHideFullscreen && _suppressedByFullscreen)
                    RestoreFromFullscreenSuppression();
            }
            RefreshReadout();
        }

        private void ApplyClickThroughStyle()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                const int GwlExStyle = -20;
                const int WsExTransparent = 0x00000020;
                bool enable = _displayConfig != null && _displayConfig.WidgetClickThrough;
                int ex = HudWin32GetWindowLong(Handle, GwlExStyle);
                int next = enable ? (ex | WsExTransparent) : (ex & ~WsExTransparent);
                if (next != ex) HudWin32SetWindowLong(Handle, GwlExStyle, next);
            }
            catch (Exception) { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int HudWin32GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int HudWin32SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public void UpdateTelemetryFrame(MonitorTelemetryFrame frame)
        {
            _telemetryFrame = frame;
            if (frame != null)
            {
                if (frame.CpuHistory != null) _cpuHistory = frame.CpuHistory;
                if (!string.IsNullOrEmpty(frame.AwakeLabel) || _awakeLabel != (frame.AwakeLabel ?? ""))
                {
                    _awakeLabel = frame.AwakeLabel ?? "";
                }
                float progFrac = frame.CpuPercent.HasValue ? (float)Math.Max(0.15, Math.Min(0.92, frame.CpuPercent.Value / 100.0)) : 0.52f;
                _kippeFold.SetPaused(frame.Paused, progFrac);
                if (frame.Paused) AnimationScheduler.Wake();
            }

            SampleBackdropIfDue(320);
            if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                _tweaksForm.PollLuminance();
            RefreshReadout();
        }

        public void SetAwakeLabel(string value)
        {
            string safe = value ?? "";
            if (_awakeLabel == safe) return;
            _awakeLabel = safe;
            AccessibleDescription = safe.Length == 0 ? "" : "保持唤醒 | " + safe;
            SnapSizeToCurrentTarget();
            RefreshReadout();
        }

        public void ResetPositionToTopCenter()
        {
            _dockedEdge = 1;
            _uiState.DockedEdge = 1;
            _userMoved = false;
            _restingAnchor = null;
            if (_displayConfig != null && _displayConfig.HudDockedEdge != 1)
            {
                _displayConfig.HudDockedEdge = 1;
                if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
            }
            Rectangle wa = ResolveTargetWorkingArea(false);
            float tw, th, tcx, tcy;
            ComputeExpandTargets(_expandedTarget, wa, out tw, out th, out tcx, out tcy);
            _targetW = tw; _targetH = th;
            _targetCx = tcx; _targetCy = tcy;

            if (Visible && _glass.UseNativeBackdrop && SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            {
                _stageExpandedForDrag = true;
                SyncStageBounds(true);
                _nativeBackdrop.SetSpringTarget(_targetCx, _targetCy, _targetW, _targetH, false);
                _nativeBackdrop.SnapToEdge(1);
                _glass.SpawnRipple(_springW * 0.5f, _springH * 0.5f);
                AnimationScheduler.Wake();
            }
            else
            {
                if (_nativeActive) _nativeBackdrop.SnapToEdge(1);
                PositionTopCenter();
            }
        }

        public void EnsureOnScreen(Control owner)
        {
            if (owner != null && !owner.IsDisposed) _ownerContext = owner;
            SnapSizeToCurrentTarget();
            if (!_userMoved)
            {
                PositionTopCenter();
            }
            else
            {
                ClampSpringTargetsToWorkingArea(ResolveTargetWorkingArea(true), true);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                int dpi = (int)(m.WParam.ToInt64() & 0xffff);
                if (dpi > 0) _nativeDpiScale = dpi / 96f;
                ReleaseNativeBackdrop();
                SnapSizeToCurrentTarget();
                ClampSpringTargetsToWorkingArea(ResolveTargetWorkingArea(true), true);
                RefreshReadout();
                _nativeBackdrop.ReassertZOrderAndCapture();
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
                _suppressedByFullscreen = false;
                if (!_fullscreenWatchdog.Enabled) _fullscreenWatchdog.Start();
                SnapSizeToCurrentTarget();
                RefreshReadout();
                SampleBackdropNow(true, true);
            }
            else
            {
                _fullscreenWatchdog.Stop();
                _edgeRetractTimer.Stop();
                _suppressedByFullscreen = false;
                ReleaseNativeBackdrop();
                _hoverTimer.Stop();
                _expandedTarget = false;
                _expansionValue = 0f;
                _velX = _velY = _velW = _velH = _vSqX = _vSqY = 0f;
                _squashX = _squashY = 1f;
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
            if (_syncingHitTarget) return;
            _hudCx = _targetCx = Left + Width * 0.5f;
            _hudCy = _targetCy = Top + Height * 0.5f;
            if (_glass.UseNativeBackdrop)
            {
                _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
            }
            else if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible)
            {
                HudOverlayMargins margins = HudOverlayMargins.Current();
                _overlay.MoveOverlayTo(margins.ToOverlayLocation(Location));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyClickThroughStyle();
            if (_hoverTimer != null && Visible)
            {
                RefreshReadout();
                SampleBackdropNow(true, true);
            }
        }

        public void ReassertTopmost()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            try
            {
                TopMost = true;
                EnsureStackZOrder();
                if (_nativeActive)
                {
                    _nativeBackdrop.ReassertZOrderAndCapture();
                }
                else if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible)
                {
                    _overlay.TopMost = true;
                }
            }
            catch (Exception) { }
        }

        private void EnsureStackZOrder()
        {
            if (_backdropHost == null || _backdropHost.IsDisposed) return;
            IntPtr tweaksHwnd = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible && _tweaksForm.IsHandleCreated)
                ? _tweaksForm.Handle
                : IntPtr.Zero;
            _backdropHost.EnsureBehindAll(Handle, tweaksHwnd);
        }

        private Rectangle ComputeDesiredStageRect(bool forDrag)
        {
            if (forDrag)
                return HudBackdropHostWindow.ComputeSafeStageBounds(SystemInformation.VirtualScreen);

            Rectangle curPill = ComputeCurrentPillRect();
            Screen scr = null;
            try { scr = Screen.FromRectangle(curPill); } catch (Exception) { }
            if (scr == null) scr = Screen.PrimaryScreen;
            Rectangle monBounds = scr != null ? scr.Bounds : new Rectangle(0, 0, 1920, 1080);
            Rectangle wa = scr != null ? scr.WorkingArea : monBounds;

            float smoothK = _displayConfig != null ? _displayConfig.NotchSmoothK : 24f;
            int earPadPx = (int)Math.Ceiling(Math.Max(16f, smoothK) * Theme.DpiScale * 1.85f);
            Rectangle compBounds = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                ? _tweaksForm.Bounds
                : Rectangle.Empty;

            return HudBackdropHostWindow.ComputeCompactStageBounds(
                curPill,
                GetExpandedPillSize(wa),
                HudOverlayMargins.Current(),
                earPadPx,
                compBounds,
                monBounds);
        }

        private void SyncStageBounds(bool forDrag)
        {
            if (_backdropHost == null || _backdropHost.IsDisposed || !_nativeActive) return;
            Rectangle stageRect = ComputeDesiredStageRect(forDrag);
            _backdropHost.SyncToVirtualScreenBehind(Handle, stageRect);
            EnsureStackZOrder();
            _nativeBackdrop.SetStageOrigin(stageRect.X, stageRect.Y);
        }

        private void SyncStageToVirtualScreen()
        {
            SyncStageBounds(_stageExpandedForDrag);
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
            Rectangle overlayBounds = HudOverlayMargins.Current().Inflate(ComputeCurrentPillRect());
            Rectangle excluded = (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                ? _tweaksForm.Bounds : Rectangle.Empty;
            return _glass.SampleBackdrop(overlayBounds, Theme.IsDark, snap, excluded);
        }

        private void SyncNativeBackdrop(bool highContrast)
        {
            if (highContrast || CaptureCompatDetector.ShouldAvoidCaptureExclusion(_displayConfig))
            {
                ReleaseNativeBackdrop();
                return;
            }

            HudOverlayMargins margins = HudOverlayMargins.Current();
            Rectangle curPill = ComputeCurrentPillRect();
            Rectangle overlayBounds = margins.Inflate(curPill);
            float radius = HudOverlayMargins.GetCornerRadius(_expansionValue, Math.Min(curPill.Width, curPill.Height));

            if (!_nativeActive)
            {
                ReleaseNativeBackdrop();
                _stageExpandedForDrag = false;
                float dpiScale = _nativeDpiScale > 0 ? _nativeDpiScale : Theme.DpiScale;
                Rectangle stageRect = ComputeDesiredStageRect(false);

                // Compact DirectComposition stage around HUD (never fullscreen, never blocks auto-hide taskbar!)
                _backdropHost = new HudBackdropHostWindow();
                IntPtr stageHwnd = _backdropHost.Handle;
                if (_backdropHost.CaptureExclusionSucceeded &&
                    _nativeBackdrop.TryCreateForStage(stageHwnd, Handle, IntPtr.Zero, stageRect.Location, overlayBounds, margins, dpiScale, radius))
                {
                    _backdropHost.SyncToVirtualScreenBehind(Handle, stageRect);
                    _nativeActive = true;
                    _glass.AttachNativeBackdrop(_nativeBackdrop);
                    if (_displayConfig != null)
                        _nativeBackdrop.SetEdgeDockConfig(true, _displayConfig.NotchSmoothK, _displayConfig.NotchDetachThreshold, _displayConfig.NotchSnapThreshold);
                    else
                        _nativeBackdrop.SetEdgeDockConfig(true, 24f, 36f, 24f);
                    _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
                    if (_dockedEdge != 0)
                        _nativeBackdrop.SnapToEdge(_dockedEdge);
                    if (_displayConfig != null)
                    {
                        _nativeBackdrop.SetEdgeAutoHide(_displayConfig.HudEdgeAutoHide, _edgeAutoHideRevealed || !_displayConfig.HudEdgeAutoHide);
                        _nativeBackdrop.SetMaxOpacity(_displayConfig.WidgetOpacityPercent / 100f);
                    }
                    _nativeBackdrop.Show(0);
                    if (_tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible)
                        _tweaksForm.AttachStageContext(_nativeBackdrop, _backdropHost, Handle);
                    if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible)
                        _overlay.Hide();
                }
                else
                {
                    _backdropHost.Dispose();
                    _backdropHost = null;
                }
            }
            if (_nativeActive)
            {
                _nativeBackdrop.SetPointer(_spotlight.X, _spotlight.Y, _spotlight.Alpha);
            }
        }

        private void ReleaseNativeBackdrop()
        {
            if (_tweaksForm != null && !_tweaksForm.IsDisposed)
                _tweaksForm.DisableNativeSurface();
            if (_nativeActive)
            {
                _nativeActive = false;
                _glass.AttachNativeBackdrop(null);
                // Destroy DirectComposition target BEFORE destroying the stage HWND!
                _nativeBackdrop.Dispose();
            }
            if (_backdropHost != null)
            {
                if (!_backdropHost.IsDisposed) _backdropHost.Dispose();
                _backdropHost = null;
            }
        }

        private void RefreshReadout()
        {
            if (!Visible || !IsHandleCreated || IsDisposed || Disposing || _refreshingReadout || Width < 1 || Height < 1) return;
            _refreshingReadout = true;
            try
            {
                bool highContrast = SystemInformation.HighContrast;
                SyncNativeBackdrop(highContrast);

                HudOverlayMargins margins = HudOverlayMargins.Current();
                Rectangle curPill = ComputeCurrentPillRect();
                Rectangle overlayBounds = margins.Inflate(curPill);
                Size frameSize = overlayBounds.Size;
                if (_readoutFrame == null || _readoutFrame.Width < frameSize.Width || _readoutFrame.Height < frameSize.Height)
                {
                    Size capacity = HudLayeredWindow.BufferCapacity(_readoutFrame == null ? Size.Empty : _readoutFrame.Size, frameSize);
                    if (_readoutFrame != null) _readoutFrame.Dispose();
                    _readoutFrame = new Bitmap(capacity.Width, capacity.Height, PixelFormat.Format32bppPArgb);
                }
                Rectangle pillRect = new Rectangle(margins.Left, margins.Top, curPill.Width, curPill.Height);
                bool tweaksVisible = _tweaksForm != null && !_tweaksForm.IsDisposed && _tweaksForm.Visible;
                using (Graphics g = Graphics.FromImage(_readoutFrame))
                {
                    g.Clear(Color.Transparent);
                    HudReadout.Draw(g, frameSize, pillRect, _glass, !_glass.IsLightBackdrop,
                        highContrast, _expansionValue,
                        _spotlight.X, _spotlight.Y, _spotlight.Alpha,
                        _telemetryFrame, _displayConfig, _alertPolicy,
                        _closeRect, _hoverClose || _mouseDownOnClose,
                        _tweaksRect, _hoverTweaks || _mouseDownOnTweaks, tweaksVisible,
                        _uiState);
                }

                if (_glass.UseNativeBackdrop && !highContrast)
                {
                    // Single-SwapChain GPU composite: upload readout bitmap straight to D3D11!
                    if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible) _overlay.Hide();
                    _nativeBackdrop.UploadOverlayBitmap(_readoutFrame, frameSize);
                }
                else
                {
                    if (_overlay == null || _overlay.IsDisposed)
                    {
                        _overlay = new HudLayeredWindow(this);
                    }
                    _overlay.SetExcludeFromCapture(false);
                    _overlay.Present(overlayBounds, _readoutFrame);
                }
            }
            finally { _refreshingReadout = false; }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            ReleaseNativeBackdrop();
            if (_overlay != null) { _overlay.Dispose(); _overlay = null; }
            base.OnHandleDestroyed(e);
        }

        private Rectangle ResolveTargetWorkingArea(bool preferSelfPosition)
        {
            try
            {
                if (_displayConfig != null && _displayConfig.MonitorIndex >= 0)
                {
                    Screen[] all = Screen.AllScreens;
                    if (all != null && _displayConfig.MonitorIndex < all.Length)
                    {
                        Rectangle targetWa = all[_displayConfig.MonitorIndex].WorkingArea;
                        if (targetWa.Width > 0) return targetWa;
                    }
                }
                if (preferSelfPosition && IsHandleCreated)
                {
                    Screen selfScr = Screen.FromRectangle(ComputeCurrentPillRect());
                    if (selfScr != null && selfScr.WorkingArea.Width > 0) return selfScr.WorkingArea;
                }
                if (_ownerContext != null && !_ownerContext.IsDisposed && _ownerContext.IsHandleCreated && _ownerContext.Visible)
                {
                    Form ownerForm = _ownerContext as Form;
                    if (ownerForm == null || ownerForm.WindowState != FormWindowState.Minimized)
                    {
                        Screen ownerScr = Screen.FromControl(_ownerContext);
                        if (ownerScr != null && ownerScr.WorkingArea.Width > 0) return ownerScr.WorkingArea;
                    }
                }
            }
            catch (Exception) { }
            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1280, 720);
        }

        private void ClampSpringTargetsToWorkingArea(Rectangle wa, bool snap)
        {
            if (wa.Width <= 0 || wa.Height <= 0) return;
            int inset = Theme.S(2);
            float halfW = _targetW * 0.5f;
            float halfH = _targetH * 0.5f;
            float minCx = wa.Left - inset + halfW;
            float maxCx = Math.Max(minCx, wa.Right + inset - halfW);
            float minCy = wa.Top - inset + halfH;
            float maxCy = Math.Max(minCy, wa.Bottom + inset - halfH);
            _targetCx = ClampF(_targetCx, minCx, maxCx);
            _targetCy = ClampF(_targetCy, minCy, maxCy);
            if (snap)
            {
                _hudCx = _targetCx; _hudCy = _targetCy;
                _velX = _velY = 0f;
                SyncHitTargetBounds(ComputeCurrentPillRect());
                if (_glass.UseNativeBackdrop)
                    _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
            }
        }

        private void PositionTopCenter()
        {
            Rectangle wa = ResolveTargetWorkingArea(false);
            float tw, th, tcx, tcy;
            ComputeExpandTargets(_expandedTarget, wa, out tw, out th, out tcx, out tcy);
            _springW = _targetW = tw;
            _springH = _targetH = th;
            _hudCx = _targetCx = tcx;
            _hudCy = _targetCy = tcy;
            _velX = _velY = _velW = _velH = 0f;
            UpdateExpansionValue(wa);
            SyncHitTargetBounds(ComputeCurrentPillRect());
            if (_glass.UseNativeBackdrop)
                _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
        }

        private void SnapSizeToCurrentTarget()
        {
            Rectangle wa = ResolveTargetWorkingArea(_userMoved);
            float tw, th, tcx, tcy;
            ComputeExpandTargets(_expandedTarget, wa, out tw, out th, out tcx, out tcy);
            _springW = _targetW = tw;
            _springH = _targetH = th;
            _hudCx = _targetCx = tcx;
            _hudCy = _targetCy = tcy;
            _velW = _velH = 0f;
            UpdateExpansionValue(wa);
            SyncHitTargetBounds(ComputeCurrentPillRect());
            if (_glass.UseNativeBackdrop)
                _nativeBackdrop.SetSpringTarget(_hudCx, _hudCy, _springW, _springH, true);
        }

        private void UpdateInputRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            float radius = HudOverlayMargins.GetCornerRadius(_expansionValue, Math.Min(Width, Height));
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
            if (_syncingHitTarget) return;
            UpdateInputRegion();
            UpdateActionButtonRects(Width);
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
            _nativeBackdrop.ReassertZOrderAndCapture();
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

            // Pull latest C++ simulated center/size so catching mid-glide has zero jump
            if (_glass.UseNativeBackdrop)
            {
                float ncx, ncy, nw, nh, nsx, nsy;
                bool nm;
                if (_nativeBackdrop.TryGetMotionState(out ncx, out ncy, out nw, out nh, out nsx, out nsy, out nm))
                {
                    _hudCx = ncx; _hudCy = ncy;
                    _springW = nw; _springH = nh;
                }
                _nativeBackdrop.AddSquashImpulse(1.4f, -1.2f);
            }
            else
            {
                _vSqX += 1.4f;
                _vSqY -= 1.2f;
            }
            AnimationScheduler.Wake();

            _mouseDown = true;
            _mouseDownOnClose = false;
            _mouseDownOnTweaks = false;
            _dragging = false;
            _dragStartScreen = Cursor.Position;
            _dragOffX = _dragStartScreen.X - _hudCx;
            _dragOffY = _dragStartScreen.Y - _hudCy;
            Screen startScr = Screen.FromPoint(_dragStartScreen);
            _dragScreenBounds = startScr != null ? startScr.Bounds : Rectangle.Empty;
            _dragWorkArea = startScr != null ? startScr.WorkingArea : ResolveTargetWorkingArea(true);
            EnsureStackZOrder();
            Capture = true;
            base.OnMouseDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_expansionValue >= 0.85f && e.Delta != 0)
            {
                int next = (_uiState.ActivePage + (e.Delta < 0 ? 1 : 2)) % 3;
                if (next != _uiState.ActivePage)
                {
                    _uiState.ActivePage = next;
                    RefreshReadout();
                }
            }
        }

        private bool TryHandleExpandedInteractiveClick(Point localPt)
        {
            if (_expansionValue < 0.85f) return false;
            for (int i = 0; i < 3; i++)
            {
                if (_uiState.TabRects[i].Contains(localPt))
                {
                    if (_uiState.ActivePage != i)
                    {
                        _uiState.ActivePage = i;
                        _uiState.HoverDotColumn = -1;
                        _uiState.HoverBtRow = -1;
                        RefreshReadout();
                    }
                    return true;
                }
            }
            if (_uiState.ActivePage == 0)
            {
                if (_uiState.DotMatrixRect.Contains(localPt)) return true;
            }
            else if (_uiState.ActivePage == 1)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (_uiState.BtRowRects[i].Contains(localPt) && !string.IsNullOrEmpty(_uiState.BtRowKeys[i]))
                    {
                        EventHandler<string> inspect = InspectPeripheralRequested;
                        if (inspect != null) inspect(this, _uiState.BtRowKeys[i]);
                        return true;
                    }
                }
            }
            else if (_uiState.ActivePage == 2)
            {
                if (_uiState.PausePillRect.Contains(localPt))
                {
                    if (TogglePauseRequested != null) TogglePauseRequested(this, EventArgs.Empty);
                    return true;
                }
                if (_uiState.AwakePillRect.Contains(localPt))
                {
                    if (CycleKeepAwakeRequested != null) CycleKeepAwakeRequested(this, EventArgs.Empty);
                    return true;
                }
                if (_uiState.EdgePillRect.Contains(localPt))
                {
                    if (_displayConfig != null)
                    {
                        _displayConfig.HudEdgeAutoHide = !_displayConfig.HudEdgeAutoHide;
                        ApplyEdgeAutoHideState(true);
                        if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
                        RefreshReadout();
                    }
                    return true;
                }
                IList<ClipboardHistoryEntry> clips = _telemetryFrame != null ? _telemetryFrame.RecentClipboard : null;
                int totalClips = clips != null ? Math.Min(6, clips.Count) : 0;
                int totalPages = Math.Max(1, (totalClips + 1) / 2);
                if (totalPages > 1)
                {
                    if (_uiState.ClipPrevRect.Contains(localPt))
                    {
                        _uiState.ClipPage = (_uiState.ClipPage + totalPages - 1) % totalPages;
                        RefreshReadout();
                        return true;
                    }
                    if (_uiState.ClipNextRect.Contains(localPt))
                    {
                        _uiState.ClipPage = (_uiState.ClipPage + 1) % totalPages;
                        RefreshReadout();
                        return true;
                    }
                }
                if (clips != null)
                {
                    int startIdx = _uiState.ClipPage * 2;
                    for (int i = 0; i < 2; i++)
                    {
                        int entryIdx = startIdx + i;
                        if (entryIdx < totalClips && _uiState.ClipRowRects[i].Contains(localPt))
                        {
                            string txt = clips[entryIdx].Text;
                            if (!string.IsNullOrEmpty(txt) && CopyClipboardRequested != null)
                            {
                                CopyClipboardRequested(this, txt);
                                _uiState.CopiedFeedback = "已复制第 " + (entryIdx + 1) + " 条";
                                _copiedClearTimer.Stop();
                                _copiedClearTimer.Start();
                                RefreshReadout();
                            }
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool positionLocked = _displayConfig != null && _displayConfig.WidgetLockPosition;
            if (_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks && !positionLocked)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartScreen.X;
                int dy = cur.Y - _dragStartScreen.Y;
                bool justStartedDrag = false;
                if (!_dragging && (Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4))
                {
                    _dragging = true;
                    _userMoved = true;
                    justStartedDrag = true;
                    Cursor = Cursors.SizeAll;
                }
                if (_dragging)
                {
                    bool crossedMonitor = _dragWorkArea.IsEmpty || (!_dragScreenBounds.IsEmpty && !_dragScreenBounds.Contains(cur));
                    if (crossedMonitor)
                    {
                        Screen scr = Screen.FromPoint(cur);
                        _dragScreenBounds = scr != null ? scr.Bounds : Rectangle.Empty;
                        _dragWorkArea = scr != null ? scr.WorkingArea : ResolveTargetWorkingArea(true);
                    }
                    Rectangle wa = _dragWorkArea;
                    Rectangle mon = !_dragScreenBounds.IsEmpty ? _dragScreenBounds : wa;
                    float halfW = _springW * 0.5f;
                    float halfH = _springH * 0.5f;
                    float minCx = mon.Left + halfW - Theme.S(2);
                    float maxCx = Math.Max(minCx, mon.Right - halfW + Theme.S(2));
                    float minCy = mon.Top + halfH - Theme.S(2);
                    float maxCy = Math.Max(minCy, wa.Bottom - halfH + Theme.S(2));

                    if (_glass.UseNativeBackdrop)
                    {
                        // Hand off drag directly to 160Hz C++ compositor-clock thread (GetCursorPos() at VSync!).
                        // ZERO per-move P/Invoke, ZERO SetWindowPos, ZERO UI-thread physics lag!
                        if (justStartedDrag)
                        {
                            _stageExpandedForDrag = true;
                            SyncStageBounds(true);
                            _nativeBackdrop.BeginDrag(_dragOffX, _dragOffY, minCx, minCy, maxCx, maxCy);
                            AnimationScheduler.Wake();
                        }
                        else if (crossedMonitor)
                        {
                            _nativeBackdrop.UpdateDragClamp(minCx, minCy, maxCx, maxCy);
                        }
                        return;
                    }

                    _targetCx = ClampF(cur.X - _dragOffX, minCx, maxCx);
                    _targetCy = ClampF(cur.Y - _dragOffY, minCy, maxCy);
                    _restingAnchor = new Point((int)Math.Round(_targetCx), (int)Math.Round(_targetCy - halfH));
                    _spotlight.OnMove(new Point(
                        (int)Math.Round(cur.X - (_hudCx - halfW)),
                        (int)Math.Round(cur.Y - (_hudCy - halfH))));
                    AnimationScheduler.Wake();
                    return;
                }
            }

            bool nextClose = _closeRect.Contains(e.Location);
            bool nextTweaks = _tweaksRect.Contains(e.Location);
            int nextTab = -1;
            int nextDotCol = -1;
            int nextBtRow = -1;
            bool nextPause = false, nextAwake = false, nextEdge = false;
            bool nextClipPrev = false, nextClipNext = false;
            int nextClip = -1;
            if (_expansionValue >= 0.85f)
            {
                for (int i = 0; i < 3; i++)
                    if (_uiState.TabRects[i].Contains(e.Location)) { nextTab = i; break; }
                if (_uiState.ActivePage == 0 && _uiState.DotMatrixRect.Contains(e.Location) && _uiState.DotMatrixRect.Width > 0)
                {
                    float frac = (e.Location.X - _uiState.DotMatrixRect.X) / (float)_uiState.DotMatrixRect.Width;
                    nextDotCol = Math.Max(0, Math.Min(15, (int)Math.Floor(frac * 16f)));
                }
                else if (_uiState.ActivePage == 1)
                {
                    for (int i = 0; i < 3; i++)
                        if (_uiState.BtRowRects[i].Contains(e.Location) && !string.IsNullOrEmpty(_uiState.BtRowKeys[i])) { nextBtRow = i; break; }
                }
                else if (_uiState.ActivePage == 2)
                {
                    nextPause = _uiState.PausePillRect.Contains(e.Location);
                    nextAwake = _uiState.AwakePillRect.Contains(e.Location);
                    nextEdge = _uiState.EdgePillRect.Contains(e.Location);
                    nextClipPrev = _uiState.ClipPrevRect.Contains(e.Location);
                    nextClipNext = _uiState.ClipNextRect.Contains(e.Location);
                    for (int i = 0; i < 2; i++)
                        if (_uiState.ClipRowRects[i].Contains(e.Location)) { nextClip = i; break; }
                }
            }
            if (nextClose != _hoverClose || nextTweaks != _hoverTweaks ||
                nextTab != _uiState.HoverTab || nextDotCol != _uiState.HoverDotColumn ||
                nextBtRow != _uiState.HoverBtRow ||
                nextPause != _uiState.HoverPausePill || nextAwake != _uiState.HoverAwakePill ||
                nextEdge != _uiState.HoverEdgePill || nextClipPrev != _uiState.HoverClipPrev ||
                nextClipNext != _uiState.HoverClipNext || nextClip != _uiState.HoverClipRow)
            {
                _hoverClose = nextClose;
                _hoverTweaks = nextTweaks;
                _uiState.HoverTab = nextTab;
                _uiState.HoverDotColumn = nextDotCol;
                _uiState.HoverBtRow = nextBtRow;
                _uiState.HoverPausePill = nextPause;
                _uiState.HoverAwakePill = nextAwake;
                _uiState.HoverEdgePill = nextEdge;
                _uiState.HoverClipPrev = nextClipPrev;
                _uiState.HoverClipNext = nextClipNext;
                _uiState.HoverClipRow = nextClip;
                RefreshReadout();
            }
            if (!_dragging)
            {
                Cursor = Cursors.Hand;
                _spotlight.OnMove(e.Location);
                AnimationScheduler.Wake();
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
                if (dragged && _glass.UseNativeBackdrop)
                {
                    _nativeBackdrop.EndDrag();
                    float ncx, ncy, nw, nh, nsx, nsy;
                    bool nm;
                    if (_nativeBackdrop.TryGetMotionState(out ncx, out ncy, out nw, out nh, out nsx, out nsy, out nm))
                    {
                        _hudCx = ncx; _hudCy = ncy;
                        _springW = nw; _springH = nh;
                        _restingAnchor = new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy - _springH * 0.5f));
                    }
                    int releasedEdge = _nativeBackdrop.GetDockedEdge();
                    _dockedEdge = releasedEdge;
                    _uiState.DockedEdge = releasedEdge;
                    if (_displayConfig != null && _displayConfig.HudDockedEdge != releasedEdge)
                    {
                        _displayConfig.HudDockedEdge = releasedEdge;
                        if (DisplayConfigChangedByHud != null) DisplayConfigChangedByHud(this, EventArgs.Empty);
                    }
                    RefreshReadout();
                }
                // Sync invisible hit-target immediately on release so ContainsHudPoint is accurate
                SyncHitTargetBounds(ComputeCurrentPillRect());
                Point localPt = PointToClient(Cursor.Position);
                bool inside = ContainsHudPoint(localPt);
                Cursor = inside ? Cursors.Hand : Cursors.Default;
                ScheduleHover(inside);
                AnimationScheduler.Wake();
                if (closePressed && _closeRect.Contains(localPt))
                {
                    Hide();
                    EventHandler closed = HudClosedByUser;
                    if (closed != null) closed(this, EventArgs.Empty);
                }
                else if (tweaksPressed && _tweaksRect.Contains(localPt))
                {
                    ToggleGlassTweaks();
                }
                else if (bodyPressed && !dragged && inside)
                {
                    if (!TryHandleExpandedInteractiveClick(localPt))
                    {
                        EventHandler restore = RestoreMainRequested;
                        if (restore != null) restore(this, EventArgs.Empty);
                    }
                }
                else
                {
                    if (dragged) SampleBackdropNow(false, true);
                    EnsureStackZOrder();
                    _nativeBackdrop.ReassertZOrderAndCapture();
                    if (!_glass.UseNativeBackdrop) RefreshReadout();
                }
                return;
            }

            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (!_mouseDown && !_mouseDownOnClose && !_mouseDownOnTweaks)) return;
            bool wasDragging = _dragging;
            _mouseDownOnClose = _mouseDownOnTweaks = _mouseDown = _dragging = false;
            if (wasDragging && _glass.UseNativeBackdrop)
            {
                _nativeBackdrop.EndDrag();
                float ncx, ncy, nw, nh, nsx, nsy;
                bool nm;
                if (_nativeBackdrop.TryGetMotionState(out ncx, out ncy, out nw, out nh, out nsx, out nsy, out nm))
                {
                    _hudCx = ncx; _hudCy = ncy;
                    _springW = nw; _springH = nh;
                    _restingAnchor = new Point((int)Math.Round(_hudCx), (int)Math.Round(_hudCy - _springH * 0.5f));
                }
            }
            SyncHitTargetBounds(ComputeCurrentPillRect());
            bool inside = ContainsHudPoint(PointToClient(Cursor.Position));
            Cursor = inside ? Cursors.Hand : Cursors.Default;
            ScheduleHover(inside);
            AnimationScheduler.Wake();
            if (!_glass.UseNativeBackdrop) RefreshReadout();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            ScheduleHover(false);
            if (_displayConfig != null && _displayConfig.HudEdgeAutoHide && !_dragging)
            {
                _edgeRetractTimer.Stop();
                _edgeRetractTimer.Start();
            }
            _spotlight.OnLeave();
            AnimationScheduler.Wake();
            if (_hoverClose || _hoverTweaks || _uiState.HoverTab >= 0 || _uiState.HoverDotColumn >= 0 ||
                _uiState.HoverBtRow >= 0 || _uiState.HoverPausePill || _uiState.HoverAwakePill ||
                _uiState.HoverEdgePill || _uiState.HoverClipPrev || _uiState.HoverClipNext || _uiState.HoverClipRow >= 0)
            {
                _hoverClose = false;
                _hoverTweaks = false;
                _uiState.HoverTab = -1;
                _uiState.HoverDotColumn = -1;
                _uiState.HoverBtRow = -1;
                _uiState.HoverPausePill = false;
                _uiState.HoverAwakePill = false;
                _uiState.HoverEdgePill = false;
                _uiState.HoverClipPrev = false;
                _uiState.HoverClipNext = false;
                _uiState.HoverClipRow = -1;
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
                SystemEvents.DisplaySettingsChanged -= _displaySettingsHandler;
                Region oldRegion = Region;
                if (_tweaksForm != null) { _tweaksForm.Dispose(); _tweaksForm = null; }
                if (_hudMenu != null) { _hudMenu.Dispose(); _hudMenu = null; }
                ReleaseNativeBackdrop();
                if (_overlay != null) { _overlay.Dispose(); _overlay = null; }
                _glass.Dispose();
                _hoverTimer.Dispose();
                _edgeRetractTimer.Dispose();
                _fullscreenWatchdog.Dispose();
                _copiedClearTimer.Dispose();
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
