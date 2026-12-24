using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class CustomScrollbarHelper
    {
        private int _scrollOffset;
        private readonly TweenValue _wheel = new TweenValue(0f, 0.14f, CubicBezier.EaseOut);
        private int _contentHeight;
        private int _viewportHeight;
        private bool _hovered;
        private bool _dragging;
        private int _dragStartY;
        private int _dragStartOffset;

        public int ScrollOffset
        {
            get { return _scrollOffset; }
            set { _scrollOffset = Clamp(value); _wheel.Snap(_scrollOffset); }
        }

        public int ContentHeight
        {
            get { return _contentHeight; }
        }

        public int ViewportHeight
        {
            get { return _viewportHeight; }
        }

        public bool IsScrollable
        {
            get { return _contentHeight > _viewportHeight && _viewportHeight > 0; }
        }

        public bool IsDragging
        {
            get { return _dragging; }
        }

        public void UpdateMetrics(int contentHeight, int viewportHeight)
        {
            _contentHeight = Math.Max(0, contentHeight);
            _viewportHeight = Math.Max(0, viewportHeight);
            if (_scrollOffset > MaxScroll) ScrollOffset = MaxScroll;
            else if (_wheel.Target > MaxScroll) _wheel.AnimateTo(MaxScroll, 0.14f, CubicBezier.EaseOut);
        }

        public int MaxScroll
        {
            get { return Math.Max(0, _contentHeight - _viewportHeight); }
        }

        public Rectangle GetTrackBounds(Rectangle hostRect)
        {
            int trackW = Theme.S(12);
            int pad = Theme.S(4);
            return new Rectangle(hostRect.Right - trackW, hostRect.Y + pad, trackW - Theme.S(2), Math.Max(Theme.S(16), hostRect.Height - pad * 2));
        }

        public RectangleF GetThumbBounds(Rectangle track)
        {
            if (!IsScrollable) return RectangleF.Empty;
            float ratio = _viewportHeight / (float)_contentHeight;
            float thumbH = Math.Max(Theme.Sf(28f), track.Height * ratio);
            if (thumbH > track.Height) thumbH = track.Height;
            float travel = Math.Max(1f, track.Height - thumbH);
            float frac = MaxScroll > 0 ? (_scrollOffset / (float)MaxScroll) : 0f;
            float y = track.Y + travel * frac;
            float w = Theme.Sf((_hovered || _dragging) ? 7f : 5f);
            float x = track.Right - w - Theme.Sf(2f);
            return new RectangleF(x, y, w, thumbH);
        }

        public void EnsureVisible(int topY, int bottomY)
        {
            if (_viewportHeight <= 0) return;
            _wheel.Snap(_scrollOffset);
            if (topY < _scrollOffset)
            {
                ScrollOffset = topY;
            }
            else if (bottomY > _scrollOffset + _viewportHeight)
            {
                ScrollOffset = bottomY - _viewportHeight;
            }
        }

        public bool HandleMouseWheel(int delta, int stepPixels)
        {
            if (!IsScrollable || _dragging || delta == 0) return false;
            float target = Math.Max(0f, Math.Min(MaxScroll, _wheel.Target - delta * (stepPixels / 120f)));
            if (target == _wheel.Target) return false;
            if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            {
                _wheel.AnimateTo(target, 0.14f, CubicBezier.EaseOut);
                AnimationScheduler.Wake();
                return false; // The next animation frame applies the visible offset.
            }
            int previous = _scrollOffset;
            _wheel.Snap(target);
            _scrollOffset = (int)Math.Round(target);
            return previous != _scrollOffset;
        }

        public bool StepWheel(float dt)
        {
            if (!_wheel.IsActive) return false;
            _wheel.Step(dt);
            _scrollOffset = Clamp((int)Math.Round(_wheel.Value));
            return true;
        }

        public bool HandleMouseDown(Point pt, Rectangle track)
        {
            if (!IsScrollable || !track.Contains(pt)) return false;
            _wheel.Snap(_scrollOffset);
            RectangleF thumb = GetThumbBounds(track);
            RectangleF hitThumb = new RectangleF(track.X, thumb.Y - 2f, track.Width, thumb.Height + 4f);
            if (hitThumb.Contains(pt))
            {
                _dragging = true;
                _dragStartY = pt.Y;
                _dragStartOffset = _scrollOffset;
                return true;
            }

            float frac = (pt.Y - track.Y) / (float)Math.Max(1, track.Height);
            ScrollOffset = (int)Math.Round(frac * MaxScroll);
            return true;
        }

        public bool HandleMouseMove(Point pt, Rectangle track)
        {
            if (_dragging)
            {
                RectangleF thumb = GetThumbBounds(track);
                float travel = Math.Max(1f, track.Height - thumb.Height);
                int dy = pt.Y - _dragStartY;
                int deltaOffset = (int)Math.Round(dy / travel * MaxScroll);
                int next = Clamp(_dragStartOffset + deltaOffset);
                if (next != _scrollOffset)
                {
                    ScrollOffset = next;
                    return true;
                }
                return false;
            }

            bool over = IsScrollable && track.Contains(pt);
            if (over != _hovered)
            {
                _hovered = over;
                return true;
            }
            return false;
        }

        public bool HandleMouseUp()
        {
            if (!_dragging) return false;
            _dragging = false;
            return true;
        }

        public bool HandleMouseLeave()
        {
            if (!_hovered) return false;
            _hovered = false;
            return true;
        }

        public void Draw(Graphics g, Rectangle track)
        {
            if (!IsScrollable) return;
            RectangleF thumb = GetThumbBounds(track);
            Color fill = _dragging ? Theme.TextSecondary : (_hovered ? Theme.TextMuted : Theme.HairlineStrong);
            using (GraphicsPath path = KoraChrome.Flat(thumb)) // Kora creative v9: square thumb (1.5px chamfer read as round at 5px width)
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
            }
        }

        private int Clamp(int value)
        {
            if (value < 0) return 0;
            int max = MaxScroll;
            return value > max ? max : value;
        }
    }

    internal enum CellKind
    {
        Text,
        MonoText,
        Rate,
        Pill,
        BarMetric
    }

    internal struct TableCellData
    {
        public CellKind Kind;
        public string Text;
        public Color Ink;
        public Color Fill;
        public Color Border;
        public double BarFraction;
    }

    internal sealed class TableColumn
    {
        public string Header;
        public float Weight;
        public int MinWidth;
        public bool RightAlign;
        public bool Sortable;
    }

    internal sealed class MonitorTableView : Control, IAnimatable
    {
        private static int HeaderHeight { get { return Theme.S(36); } }
        private static int RowHeight { get { return Theme.S(40); } }

        private readonly List<TableColumn> _columns = new List<TableColumn>();
        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly SpringValue _hoverRowY = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _hoverRowAlpha = new TweenValue(0f, 0.12f, CubicBezier.EaseOutStrong);
        private bool _hoverRowHasPos;
        private Func<int, int, TableCellData> _cellProvider;
        private Bitmap[] _rowImages;
        private int[] _imageRows;
        private Size _rowImageSize;
        private int _rowCount;
        private int _selectedIndex = -1;
        private int _hoveredRow = -1;
        private int _hoveredHeader = -1;
        private int _sortColumn = -1;
        private bool _sortDescending = true;
        private string _emptyTitle = "暂无数据";
        private string _emptySubtitle = "";
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        public event EventHandler SelectedIndexChanged;
        public event EventHandler<int> HeaderClicked;

        public MonitorTableView()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.CardSurface;
            _uiaRoot = new UiaHostRoot(this, "监控数据表", ControlType.Table.Id, BuildUiaNodes);
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                BackColor = Theme.CardSurface;
                InvalidateRowImages();
                UpdateScrollMetrics();
                if (_hoveredRow >= 0 && _hoveredRow < _rowCount)
                {
                    _hoverRowY.Snap(_hoveredRow * RowHeight);
                }
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
                ReleaseRowImages();
            }
            base.Dispose(disposing);
        }

        public bool Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;

            bool yWasMoving = !_hoverRowY.IsSettled;
            bool aWasMoving = _hoverRowAlpha.IsActive;
            float oldHoverY = _hoverRowY.Value;
            bool scrolling = _scroll.StepWheel(dt);
            bool yStillMoving = _hoverRowY.Step(dt);
            bool aStillMoving = _hoverRowAlpha.Step(dt);

            if (!aStillMoving && _hoverRowAlpha.Value <= 0.001f && _hoveredRow < 0)
            {
                _hoverRowHasPos = false;
            }

            if (scrolling) Invalidate(BodyBounds());
            else if (yWasMoving || aWasMoving)
            {
                Rectangle body = BodyBounds();
                int top = body.Y + (int)Math.Floor(Math.Min(oldHoverY, _hoverRowY.Value)) - _scroll.ScrollOffset - 1;
                int bottom = body.Y + (int)Math.Ceiling(Math.Max(oldHoverY, _hoverRowY.Value)) - _scroll.ScrollOffset + RowHeight + 1;
                Rectangle dirty = Rectangle.Intersect(body, Rectangle.FromLTRB(0, top, Width, bottom));
                if (!dirty.IsEmpty) Invalidate(dirty);
            }

            return scrolling || yStillMoving || aStillMoving;
        }

        private void UpdateHoverHighlight(int nextRow)
        {
            if (nextRow >= 0 && nextRow < _rowCount)
            {
                float targetY = nextRow * RowHeight;
                if (!_hoverRowHasPos || _hoverRowAlpha.Value <= 0.02f)
                {
                    _hoverRowY.Snap(targetY);
                    _hoverRowHasPos = true;
                }
                else
                {
                    _hoverRowY.Target = targetY;
                }
                if (Math.Abs(_hoverRowAlpha.Target - 1f) > 0.001f)
                {
                    _hoverRowAlpha.AnimateTo(1f, 0.12f, CubicBezier.EaseOutStrong);
                }
                AnimationScheduler.Wake();
            }
            else
            {
                if (_hoverRowAlpha.Target > 0f)
                {
                    _hoverRowAlpha.AnimateTo(0f, 0.12f, CubicBezier.EaseOutStrong);
                    AnimationScheduler.Wake();
                }
            }
        }

        public int RowCount
        {
            get { return _rowCount; }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int clamped = _rowCount == 0 ? -1 : Math.Max(0, Math.Min(_rowCount - 1, value));
                if (_selectedIndex == clamped) return;
                _selectedIndex = clamped;
                if (_selectedIndex >= 0) EnsureRowVisible(_selectedIndex);
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public int SortColumn
        {
            get { return _sortColumn; }
            set { _sortColumn = value; Invalidate(new Rectangle(0, 0, Width, HeaderHeight)); }
        }

        public bool SortDescending
        {
            get { return _sortDescending; }
            set { _sortDescending = value; Invalidate(new Rectangle(0, 0, Width, HeaderHeight)); }
        }

        public int ScrollOffset
        {
            get { return _scroll.ScrollOffset; }
            set { _scroll.ScrollOffset = value; Invalidate(); }
        }

        public void SetEmptyMessage(string title, string subtitle)
        {
            _emptyTitle = title ?? "暂无数据";
            _emptySubtitle = subtitle ?? "";
            if (_rowCount == 0) Invalidate();
        }

        public void SetColumns(params TableColumn[] columns)
        {
            InvalidateRowImages();
            _columns.Clear();
            if (columns != null) _columns.AddRange(columns);
            _scroll.ScrollOffset = 0;
            _hoveredRow = -1;
            _hoverRowAlpha.Snap(0f);
            _hoverRowHasPos = false;
            UpdateScrollMetrics();
            Invalidate();
        }

        public void SetData(int rowCount, int selectedIndex, Func<int, int, TableCellData> cellProvider, bool preserveScroll)
        {
            InvalidateRowImages();
            _rowCount = Math.Max(0, rowCount);
            _cellProvider = cellProvider;
            _selectedIndex = _rowCount == 0 ? -1 : Math.Max(0, Math.Min(_rowCount - 1, selectedIndex));

            UpdateScrollMetrics();
            if (!preserveScroll && _selectedIndex >= 0) EnsureRowVisible(_selectedIndex);

            if (_rowCount == 0)
            {
                _hoveredRow = -1;
                _hoverRowAlpha.Snap(0f);
                _hoverRowHasPos = false;
            }
            else if (_hoveredRow >= _rowCount)
            {
                _hoveredRow = -1;
                UpdateHoverHighlight(-1);
            }
            Invalidate();
        }

        private Rectangle BodyBounds()
        {
            return new Rectangle(0, HeaderHeight, Width, Math.Max(0, Height - HeaderHeight));
        }

        private void UpdateScrollMetrics()
        {
            _scroll.UpdateMetrics(_rowCount * RowHeight, Math.Max(0, Height - HeaderHeight));
        }

        private void EnsureRowVisible(int index)
        {
            if (index < 0 || index >= _rowCount) return;
            UpdateScrollMetrics();
            int yTop = index * RowHeight;
            _scroll.EnsureVisible(yTop, yTop + RowHeight);
        }

        private int[] ComputeColumnWidths(out bool compactLayout, out int sidePad)
        {
            int count = _columns.Count;
            var widths = new int[count];
            compactLayout = false;
            sidePad = Theme.S(8);
            if (count == 0) return widths;

            var mins = new int[count];
            int sumMin = 0;
            float totalWeight = 0f;
            for (int i = 0; i < count; i++)
            {
                mins[i] = Math.Max(Theme.S(24), Theme.S(_columns[i].MinWidth));
                sumMin += mins[i];
                totalWeight += Math.Max(1f, _columns[i].Weight);
            }

            int scrollbarReserve = _scroll.IsScrollable ? Theme.S(14) : Theme.S(6);
            int normalAvailable = Math.Max(Theme.S(120), Width - sidePad - scrollbarReserve);
            compactLayout = normalAvailable < sumMin;

            int available;
            if (compactLayout)
            {
                sidePad = Theme.S(4);
                int compactReserve = _scroll.IsScrollable ? Theme.S(12) : Theme.S(4);
                available = Math.Max(Theme.S(120), Width - sidePad - compactReserve);
            }
            else
            {
                available = normalAvailable;
            }

            var lowerBounds = new int[count];
            int used = 0;

            if (!compactLayout)
            {
                for (int i = 0; i < count; i++)
                {
                    lowerBounds[i] = mins[i];
                    int w = (int)Math.Floor(available * (Math.Max(1f, _columns[i].Weight) / totalWeight));
                    if (w < mins[i]) w = mins[i];
                    widths[i] = w;
                    used += w;
                }
            }
            else
            {
                int baseFloor = Math.Min(Theme.S(34), Math.Max(16, available / count));
                int smartFloorSum = 0;
                for (int i = 0; i < count; i++)
                {
                    TableColumn col = _columns[i];
                    int colFloor = Math.Min(mins[i], baseFloor);
                    if (col.RightAlign && col.MinWidth >= 50 && col.MinWidth <= 86)
                    {
                        int preferred = (int)Math.Round(mins[i] * (col.MinWidth <= 58 ? 0.78 : 0.70));
                        colFloor = Math.Min(mins[i], Math.Max(colFloor, Math.Min(Theme.S(58), preferred)));
                    }
                    lowerBounds[i] = colFloor;
                    smartFloorSum += colFloor;
                }

                if (smartFloorSum > available)
                {
                    for (int i = 0; i < count; i++)
                    {
                        lowerBounds[i] = Math.Min(mins[i], baseFloor);
                    }
                }

                double scale = available / (double)Math.Max(1, sumMin);
                for (int i = 0; i < count; i++)
                {
                    int w = (int)Math.Floor(mins[i] * scale);
                    if (w < lowerBounds[i]) w = lowerBounds[i];
                    widths[i] = w;
                    used += w;
                }
            }

            if (used > available)
            {
                int excess = used - available;
                int totalSlack = 0;
                for (int i = 0; i < count; i++)
                {
                    if (widths[i] > lowerBounds[i]) totalSlack += (widths[i] - lowerBounds[i]);
                }

                if (totalSlack > 0)
                {
                    int trimmed = 0;
                    for (int i = 0; i < count && trimmed < excess; i++)
                    {
                        int slack = widths[i] - lowerBounds[i];
                        if (slack <= 0) continue;
                        int cut = (int)Math.Floor(excess * (slack / (double)totalSlack));
                        if (cut > slack) cut = slack;
                        if (trimmed + cut > excess) cut = excess - trimmed;
                        widths[i] -= cut;
                        trimmed += cut;
                    }

                    while (trimmed < excess)
                    {
                        bool progressed = false;
                        for (int i = 0; i < count && trimmed < excess; i++)
                        {
                            if (widths[i] > lowerBounds[i])
                            {
                                widths[i]--;
                                trimmed++;
                                progressed = true;
                            }
                        }
                        if (!progressed) break;
                    }
                }
            }
            else if (used < available)
            {
                widths[0] += (available - used);
            }

            return widths;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            InvalidateRowImages();
            UpdateScrollMetrics();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hoveredRow = -1;
                _hoveredHeader = -1;
                _hoverRowAlpha.Snap(0f);
                _hoverRowHasPos = false;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll.HandleMouseWheel(e.Delta, RowHeight * 2))
            {
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            Rectangle body = BodyBounds();
            Rectangle track = _scroll.GetTrackBounds(body);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (e.Y >= 0 && e.Y < HeaderHeight)
                {
                    int col = HitHeaderColumn(e.X);
                    if (col >= 0 && _columns[col].Sortable && HeaderClicked != null)
                    {
                        HeaderClicked(this, col);
                    }
                    return;
                }

                int row = HitRowIndex(e.Y);
                if (row >= 0 && row < _rowCount)
                {
                    SelectedIndex = row;
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle body = BodyBounds();
            Rectangle track = _scroll.GetTrackBounds(body);
            if (_scroll.HandleMouseMove(e.Location, track))
            {
                Invalidate();
            }

            if (_scroll.IsDragging)
            {
                base.OnMouseMove(e);
                return;
            }

            int nextHeader = -1;
            int nextRow = -1;
            if (e.Y >= 0 && e.Y < HeaderHeight)
            {
                nextHeader = HitHeaderColumn(e.X);
                Cursor = (nextHeader >= 0 && _columns[nextHeader].Sortable) ? Cursors.Hand : Cursors.Default;
            }
            else if (body.Contains(e.Location) && !(_scroll.IsScrollable && track.Contains(e.Location)))
            {
                nextRow = HitRowIndex(e.Y);
                Cursor = nextRow >= 0 ? Cursors.Hand : Cursors.Default;
            }
            else
            {
                Cursor = Cursors.Default;
            }

            if (nextHeader != _hoveredHeader || nextRow != _hoveredRow)
            {
                bool rowChanged = nextRow != _hoveredRow;
                _hoveredHeader = nextHeader;
                _hoveredRow = nextRow;
                if (rowChanged) UpdateHoverHighlight(nextRow);
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_scroll.HandleMouseUp()) Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            bool changed = _scroll.HandleMouseLeave();
            if (_hoveredHeader != -1 || _hoveredRow != -1)
            {
                bool hadRow = _hoveredRow != -1;
                _hoveredHeader = -1;
                _hoveredRow = -1;
                if (hadRow) UpdateHoverHighlight(-1);
                changed = true;
            }
            Cursor = Cursors.Default;
            if (changed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.PageUp ||
                keyData == Keys.PageDown || keyData == Keys.Home || keyData == Keys.End)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_rowCount > 0)
            {
                int pageRows = Math.Max(1, (Height - HeaderHeight) / RowHeight - 1);
                if (e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, _selectedIndex - 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(_rowCount - 1, _selectedIndex + 1); e.Handled = true; }
                else if (e.KeyCode == Keys.PageUp) { SelectedIndex = Math.Max(0, _selectedIndex - pageRows); e.Handled = true; }
                else if (e.KeyCode == Keys.PageDown) { SelectedIndex = Math.Min(_rowCount - 1, _selectedIndex + pageRows); e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
                else if (e.KeyCode == Keys.End) { SelectedIndex = _rowCount - 1; e.Handled = true; }
            }
            base.OnKeyDown(e);
        }

        private int HitHeaderColumn(int x)
        {
            bool compactLayout;
            int sidePad;
            int[] widths = ComputeColumnWidths(out compactLayout, out sidePad);
            int cur = sidePad;
            for (int i = 0; i < widths.Length; i++)
            {
                if (x >= cur && x < cur + widths[i]) return i;
                cur += widths[i];
            }
            return -1;
        }

        private int HitRowIndex(int y)
        {
            if (y < HeaderHeight) return -1;
            int idx = (y - HeaderHeight + _scroll.ScrollOffset) / RowHeight;
            return idx >= 0 && idx < _rowCount ? idx : -1;
        }

        private void GetVisibleRowRange(out int first, out int last)
        {
            Rectangle body = BodyBounds();
            if (_rowCount <= 0 || body.Height <= 0)
            {
                first = 0;
                last = -1;
                return;
            }
            first = Math.Max(0, _scroll.ScrollOffset / RowHeight);
            last = Math.Min(_rowCount - 1, (_scroll.ScrollOffset + body.Height - 1) / RowHeight);
        }

        private string BuildRowAccessibleName(int rowIndex)
        {
            if (_cellProvider == null || rowIndex < 0 || rowIndex >= _rowCount)
                return "第 " + (rowIndex + 1) + " 行";
            int cols = Math.Min(3, _columns.Count);
            var parts = new List<string>(cols);
            for (int c = 0; c < cols; c++)
            {
                TableCellData cell = _cellProvider(rowIndex, c);
                if (!string.IsNullOrEmpty(cell.Text)) parts.Add(cell.Text);
            }
            return parts.Count > 0 ? string.Join(" | ", parts.ToArray()) : ("第 " + (rowIndex + 1) + " 行");
        }

        private void SelectRowFromAccessibility(int rowIndex)
        {
            if (IsDisposed) return;
            Action act = delegate
            {
                if (rowIndex >= 0 && rowIndex < _rowCount)
                {
                    SelectedIndex = rowIndex;
                }
            };
            if (InvokeRequired)
            {
                try { Invoke(act); } catch (Exception) { }
            }
            else
            {
                act();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m)) return;
            base.WndProc(ref m);
        }

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>();
            if (IsDisposed) return nodes;
            int first, last;
            GetVisibleRowRange(out first, out last);
            if (last < first) return nodes;

            Rectangle body = BodyBounds();
            for (int r = first; r <= last; r++)
            {
                int rowY = body.Y + r * RowHeight - _scroll.ScrollOffset;
                Rectangle clipped = Rectangle.Intersect(body, new Rectangle(0, rowY, Width, RowHeight));
                int capturedRow = r;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "row:" + r,
                    Name = BuildRowAccessibleName(r),
                    ControlTypeId = ControlType.DataItem.Id,
                    ClientBounds = clipped,
                    IsSelected = (r == _selectedIndex),
                    IsOffscreen = clipped.IsEmpty,
                    InvokeAction = delegate
                    {
                        if (!IsDisposed && capturedRow >= 0 && capturedRow < _rowCount)
                            SelectedIndex = capturedRow;
                    }
                });
            }
            return nodes;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new MonitorTableAccessibleObject(this);
        }

        private sealed class MonitorTableAccessibleObject : ControlAccessibleObject
        {
            private readonly MonitorTableView _owner;

            public MonitorTableAccessibleObject(MonitorTableView owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Table; }
            }

            public override string Name
            {
                get { return !string.IsNullOrEmpty(_owner.AccessibleName) ? _owner.AccessibleName : "监控数据表"; }
            }

            public override int GetChildCount()
            {
                if (_owner.IsDisposed) return 0;
                int first, last;
                _owner.GetVisibleRowRange(out first, out last);
                return last >= first ? (last - first + 1) : 0;
            }

            public override AccessibleObject GetChild(int index)
            {
                int first, last;
                _owner.GetVisibleRowRange(out first, out last);
                int count = last >= first ? (last - first + 1) : 0;
                if (index < 0 || index >= count) return null;
                return new TableRowAccessibleObject(this, _owner, first + index, index);
            }

            public override AccessibleObject HitTest(int x, int y)
            {
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return base.HitTest(x, y);
                Point pt = _owner.PointToClient(new Point(x, y));
                int row = _owner.HitRowIndex(pt.Y);
                if (row >= 0)
                {
                    int first, last;
                    _owner.GetVisibleRowRange(out first, out last);
                    if (row >= first && row <= last)
                        return new TableRowAccessibleObject(this, _owner, row, row - first);
                }
                return base.HitTest(x, y);
            }
        }

        private sealed class TableRowAccessibleObject : AccessibleObject
        {
            private readonly MonitorTableAccessibleObject _parent;
            private readonly MonitorTableView _owner;
            private readonly int _rowIndex;
            private readonly int _childIndex;

            public TableRowAccessibleObject(MonitorTableAccessibleObject parent, MonitorTableView owner, int rowIndex, int childIndex)
            {
                _parent = parent;
                _owner = owner;
                _rowIndex = rowIndex;
                _childIndex = childIndex;
            }

            public override AccessibleObject Parent
            {
                get { return _parent; }
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Row; }
            }

            public override string Name
            {
                get { return _owner.BuildRowAccessibleName(_rowIndex); }
            }

            public override string DefaultAction
            {
                get { return "选择"; }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated) return Rectangle.Empty;
                    Rectangle body = _owner.BodyBounds();
                    int rowY = body.Y + _rowIndex * RowHeight - _owner._scroll.ScrollOffset;
                    var rowRect = new Rectangle(0, rowY, _owner.Width, RowHeight);
                    Rectangle clipped = Rectangle.Intersect(body, rowRect);
                    if (clipped.IsEmpty) return Rectangle.Empty;
                    return _owner.RectangleToScreen(clipped);
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates st = AccessibleStates.Focusable | AccessibleStates.Selectable;
                    if (_rowIndex == _owner._selectedIndex)
                    {
                        st |= AccessibleStates.Selected;
                        if (_owner.Focused) st |= AccessibleStates.Focused;
                    }
                    return st;
                }
            }

            public override void DoDefaultAction()
            {
                _owner.SelectRowFromAccessibility(_rowIndex);
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int total = _parent.GetChildCount();
                if (navdir == AccessibleNavigation.Next && _childIndex + 1 < total)
                    return _parent.GetChild(_childIndex + 1);
                if (navdir == AccessibleNavigation.Previous && _childIndex - 1 >= 0)
                    return _parent.GetChild(_childIndex - 1);
                return null;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!SystemInformation.HighContrast) g.CompositingQuality = CompositingQuality.AssumeLinear;
            Rectangle body = BodyBounds();
            PaintTableBackground(g, e.ClipRectangle, body);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            bool compactLayout;
            int padEdge;
            int[] widths = ComputeColumnWidths(out compactLayout, out padEdge);
            int padCell = compactLayout ? Theme.S(3) : Theme.S(6);

            // Rows region (clipped below header)
            GraphicsState bodyState = g.Save();
            try
            {
                g.SetClip(body, CombineMode.Intersect);

                if (_rowCount == 0 || _cellProvider == null)
                {
                    DrawEmptyState(g, body);
                }
                else
                {
                    int pillInsetX = Theme.S(6);
                    int pillRightInset = _scroll.IsScrollable ? Theme.S(14) : Theme.S(6);
                    float pillW = Math.Max(Theme.Sf(20f), Width - pillInsetX - pillRightInset);
                    float pillPadY = Theme.Sf(2f);
                    float pillH = Math.Max(Theme.Sf(12f), RowHeight - pillPadY * 2f);
                    float pillRadius = Theme.Sf(6f);

                    float hoverY = body.Y + _hoverRowY.Value - _scroll.ScrollOffset;
                    bool showingHover = _hoverRowAlpha.Value > 0.01f;
                    if (showingHover)
                    {
                        if (hoverY + RowHeight > body.Top && hoverY < body.Bottom)
                        {
                            int hoverAlpha = (int)Math.Round(255f * Math.Max(0f, Math.Min(1f, _hoverRowAlpha.Value)));
                            var hoverRect = new RectangleF(pillInsetX, hoverY + pillPadY, pillW, pillH);
                            using (GraphicsPath hp = KoraChrome.Chamfer(hoverRect, Theme.Sf(5f)))
                            using (var hoverBrush = new SolidBrush(Theme.WithAlpha(Theme.RowHover, hoverAlpha)))
                            {
                                g.FillPath(hoverBrush, hp);
                            }
                            float hBarW = Theme.Sf(2.0f);
                            var hBarRect = new RectangleF(hoverRect.X + Theme.Sf(0.5f), hoverRect.Y + Theme.Sf(5f), hBarW, Math.Max(4f, hoverRect.Height - Theme.Sf(10f)));
                            using (GraphicsPath hbp = KoraChrome.Flat(hBarRect))
                            using (var hAccent = new SolidBrush(Theme.WithAlpha(Theme.Accent, (int)Math.Round(hoverAlpha * 0.85f))))
                            {
                                g.FillPath(hAccent, hbp);
                            }
                        }
                    }

                    Rectangle dirtyBody = Rectangle.Intersect(body, e.ClipRectangle);
                    int first = Math.Max(0, (_scroll.ScrollOffset + dirtyBody.Top - body.Top) / RowHeight);
                    int last = dirtyBody.Height == 0 ? -1 :
                        Math.Min(_rowCount - 1, (_scroll.ScrollOffset + dirtyBody.Bottom - body.Top - 1) / RowHeight);
                    if (last >= first) EnsureRowImages(body.Height);

                    using (var rowPen = new Pen(Theme.Hairline, 1f))
                    for (int r = first; r <= last; r++)
                    {
                        int rowY = body.Y + r * RowHeight - _scroll.ScrollOffset;
                        bool selected = r == _selectedIndex;

                        if (selected)
                        {
                            var selRect = new RectangleF(pillInsetX, rowY + pillPadY, pillW - 1f, pillH - 1f);
                            using (GraphicsPath sp = KoraChrome.Chamfer(selRect, Theme.Sf(6f)))
                            using (var selBrush = new SolidBrush(Theme.SelectedRow))
                            using (var selBorder = new Pen(Theme.WithAlpha(Theme.Accent, Theme.IsDark ? 68 : 54), 1f))
                            {
                                g.FillPath(selBrush, sp);
                                g.DrawPath(selBorder, sp);
                            }
                            float barW = Theme.Sf(2.5f);
                            var barRect = new RectangleF(pillInsetX + Theme.Sf(0.5f), rowY + Theme.Sf(8f), barW, RowHeight - Theme.Sf(16f));
                            using (GraphicsPath bp = KoraChrome.Flat(barRect))
                            using (var accentBrush = new SolidBrush(Theme.IsDark ? Theme.Lime : Theme.LimeInk))
                            {
                                g.FillPath(accentBrush, bp);
                            }
                        }

                        bool touchesHover = showingHover && rowY < hoverY + RowHeight && rowY + RowHeight > hoverY;
                        if (selected || touchesHover)
                            DrawRowCells(g, r, rowY, widths, padEdge, padCell, compactLayout, selected, dirtyBody);
                        else
                            DrawCachedRow(g, r, rowY, widths, padEdge, padCell, compactLayout);

                        if (!selected && (r + 1) != _selectedIndex && r < _rowCount - 1)
                        {
                            g.DrawLine(rowPen, Theme.S(12), rowY + RowHeight - 1, Width - pillRightInset - Theme.S(4), rowY + RowHeight - 1);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(bodyState);
            }

            // Kora creative v9: fade the cut-off last row into the card while more rows remain below
            if (_scroll.IsScrollable && _scroll.ScrollOffset < _scroll.ContentHeight - _scroll.ViewportHeight - 1)
            {
                int fadeH = Theme.S(46);
                int solidH = Theme.S(16);
                var fadeRect = new Rectangle(0, body.Bottom - fadeH, Width, fadeH - solidH);
                if (fadeRect.Height > 2 && fadeRect.Top > body.Top)
                {
                    using (var fade = new LinearGradientBrush(new Rectangle(fadeRect.X, fadeRect.Y - 1, fadeRect.Width, fadeRect.Height + 1),
                        Theme.WithAlpha(Theme.CardSurface, 0), Theme.CardSurface, LinearGradientMode.Vertical))
                    {
                        g.FillRectangle(fade, fadeRect);
                    }
                    using (var solid = new SolidBrush(Theme.CardSurface))
                    {
                        g.FillRectangle(solid, 0, fadeRect.Bottom, Width, body.Bottom - fadeRect.Bottom);
                    }
                }
            }
            _scroll.Draw(g, _scroll.GetTrackBounds(body));
            if (e.ClipRectangle.Top >= HeaderHeight) return;

            // Crisp pure-flat header bar
            Color headerFill = Theme.IsDark ? Theme.Well : Theme.Chrome;
            using (var headerBrush = new SolidBrush(headerFill))
            {
                g.FillRectangle(headerBrush, 0, 0, Width, HeaderHeight);
            }
            using (var linePen = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(linePen, 0, HeaderHeight - 1, Width, HeaderHeight - 1);
            }
            // Kora creative v9: recorder ruler ticks under the table header
            using (var tMinor = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 90 : 70), 1f))
            using (var tMajor = new Pen(Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 160 : 140), 1f))
            {
                int ti = 0;
                for (float tx = Theme.Sf(12f); tx < Width - Theme.Sf(8f); tx += Theme.Sf(8f), ti++)
                {
                    bool maj = ti % 5 == 0;
                    float fx = (float)Math.Round(tx) + 0.5f;
                    g.DrawLine(maj ? tMajor : tMinor, fx, HeaderHeight - 1, fx, HeaderHeight - 1 - (maj ? Theme.Sf(4f) : Theme.Sf(2f)));
                }
            }

            int hx = padEdge;
            float sortIconS = Theme.Sf(11f);
            for (int c = 0; c < _columns.Count; c++)
            {
                TableColumn col = _columns[c];
                int cellPad = (compactLayout || widths[c] < Theme.S(48)) ? Theme.S(3) : padCell;
                var hRect = new Rectangle(hx, 0, widths[c], HeaderHeight - 1);
                bool sorted = c == _sortColumn && col.Sortable;
                bool hovered = c == _hoveredHeader && col.Sortable;
                if (hovered)
                {
                    using (var hBrush = new SolidBrush(Theme.RaisedHover))
                    {
                        g.FillRectangle(hBrush, hRect);
                    }
                }

                Color hInk = sorted ? Theme.TextPrimary : (hovered ? Theme.TextPrimary : Theme.TextMuted);
                var textRect = new Rectangle(hRect.X + cellPad, 0, Math.Max(10, hRect.Width - cellPad * 2), HeaderHeight - 1);
                if (sorted)
                {
                    if (col.RightAlign)
                    {
                        textRect.Width = Math.Max(10, textRect.Width - Theme.S(13));
                        Icons.Draw(g, _sortDescending ? IconKind.SortDesc : IconKind.SortAsc,
                            new RectangleF(hRect.Right - Theme.Sf(16f), (HeaderHeight - sortIconS) * 0.5f, sortIconS, sortIconS), Theme.Accent, Theme.Sf(1.4f));
                    }
                    else
                    {
                        int titleW = TextRenderer.MeasureText(col.Header, Theme.FontSmall, new Size(int.MaxValue, int.MaxValue),
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                        float iconX = Math.Min(hRect.Right - Theme.Sf(15f), textRect.X + titleW + Theme.Sf(4f));
                        textRect.Width = Math.Max(10, (int)Math.Floor(iconX - textRect.X - Theme.Sf(2f)));
                        Icons.Draw(g, _sortDescending ? IconKind.SortDesc : IconKind.SortAsc,
                            new RectangleF(iconX, (HeaderHeight - sortIconS) * 0.5f, sortIconS, sortIconS), Theme.Accent, Theme.Sf(1.4f));
                    }
                }

                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine
                    | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
                flags |= col.RightAlign ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(g, col.Header, Theme.FontSmall, textRect, hInk, flags);
                hx += widths[c];
            }

        }

        private void PaintTableBackground(Graphics g, Rectangle clip, Rectangle body)
        {
            // Cached rows supply their own solid background. The selected and
            // moving hover rows are redrawn live so their text blends with the highlight.
            using (var brush = new SolidBrush(Theme.CardSurface))
            {
                if (_rowCount == 0 || _cellProvider == null) { g.FillRectangle(brush, clip); return; }
                int origin = body.Top - _scroll.ScrollOffset;
                int height = RowHeight;
                FillTableBand(g, brush, clip, 0, body.Top);
                FillTableBand(g, brush, clip, origin + height * _rowCount, body.Bottom);
                if (_selectedIndex >= 0)
                    FillTableBand(g, brush, clip, origin + height * _selectedIndex, origin + height * (_selectedIndex + 1));
                if (_hoverRowAlpha.Value > 0.01f)
                {
                    int first = (int)Math.Floor(_hoverRowY.Value / height);
                    int last = (int)Math.Ceiling(_hoverRowY.Value / height);
                    FillTableBand(g, brush, clip, origin + first * height, origin + (last + 1) * height);
                }
            }
        }

        private static void FillTableBand(Graphics g, Brush brush, Rectangle clip, int top, int bottom)
        {
            top = Math.Max(top, clip.Top);
            bottom = Math.Min(bottom, clip.Bottom);
            if (bottom > top) g.FillRectangle(brush, clip.Left, top, clip.Width, bottom - top);
        }

        private void InvalidateRowImages()
        {
            if (_imageRows != null) Array.Clear(_imageRows, 0, _imageRows.Length);
        }

        private void ReleaseRowImages()
        {
            if (_rowImages == null) return;
            foreach (Bitmap image in _rowImages) if (image != null) image.Dispose();
            _rowImages = null;
            _imageRows = null;
        }

        private void EnsureRowImages(int viewportHeight)
        {
            var size = new Size(Math.Max(1, Width), RowHeight);
            int visibleRows = Math.Min(_rowCount, viewportHeight / size.Height + 3);
            int memoryLimit = (int)Math.Max(1L, 24L * 1024 * 1024 / (4L * size.Width * size.Height));
            int count = Math.Min(visibleRows, memoryLimit);
            if (_rowImages != null && _rowImages.Length == count && _rowImageSize == size) return;
            ReleaseRowImages();
            _rowImageSize = size;
            _rowImages = new Bitmap[count];
            _imageRows = new int[count];
        }

        private void DrawCachedRow(Graphics g, int row, int y, int[] widths, int edge, int padding, bool compact)
        {
            int slot = row % _rowImages.Length;
            Bitmap image = _rowImages[slot];
            if (image == null)
            {
                image = new Bitmap(_rowImageSize.Width, _rowImageSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                image.SetResolution(g.DpiX, g.DpiY);
                _rowImages[slot] = image;
            }
            if (_imageRows[slot] != row + 1)
            {
                NativeTextBitmap.PaintOpaque(image, Theme.CardSurface, delegate(Graphics target)
                {
                    DrawRowCells(target, row, 0, widths, edge, padding, compact, false, new Rectangle(Point.Empty, _rowImageSize));
                });
                _imageRows[slot] = row + 1;
            }
            g.DrawImageUnscaled(image, 0, y);
        }

        private void DrawRowCells(Graphics g, int row, int y, int[] widths, int x, int padding, bool compact,
            bool selected, Rectangle clip)
        {
            for (int c = 0; c < widths.Length; c++)
            {
                int inset = (compact || widths[c] < Theme.S(48)) ? Theme.S(3) : padding;
                var rect = new Rectangle(x + inset, y, Math.Max(10, widths[c] - inset * 2), RowHeight);
                if (rect.IntersectsWith(clip)) DrawCell(g, _cellProvider(row, c), _columns[c], rect, selected, compact);
                x += widths[c];
            }
        }

        private void DrawCell(Graphics g, TableCellData cell, TableColumn col, Rectangle rect, bool selected, bool compactLayout)
        {
            Color ink = cell.Ink.IsEmpty ? (selected ? Theme.TextPrimary : Theme.TextSecondary) : cell.Ink;
            Font monoFont = compactLayout ? Theme.FontMonoSmall : Theme.FontMonoBody;
            TextFormatFlags alignFlags = (col.RightAlign ? TextFormatFlags.Right : TextFormatFlags.Left)
                | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;

            if (cell.Kind == CellKind.Pill)
            {
                string label = string.IsNullOrEmpty(cell.Text) ? "—" : cell.Text;
                if (label == "—")
                {
                    TextRenderer.DrawText(g, label, monoFont, rect, Theme.TextMuted, alignFlags);
                    return;
                }
                int measuredW = TextRenderer.MeasureText(label, Theme.FontSmall, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(16);
                int pw = Math.Min(rect.Width, measuredW);
                float ph = Theme.Sf(22f);
                float px = col.RightAlign ? rect.Right - pw : rect.X;
                var pillRect = new RectangleF(px, rect.Y + (rect.Height - ph) * 0.5f, pw, ph);
                Theme.DrawBadge(g, pillRect, label, Theme.FontSmall,
                    cell.Fill.IsEmpty ? Theme.MutedFill : cell.Fill,
                    cell.Border.IsEmpty ? Theme.MutedBorder : cell.Border,
                    ink);
                return;
            }

            if (cell.Kind == CellKind.BarMetric)
            {
                var textRect = new Rectangle(rect.X, rect.Y + Theme.S(6), rect.Width, Theme.S(18));
                TextRenderer.DrawText(g, cell.Text ?? "—", monoFont, textRect, ink,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                int barW = Math.Min(Theme.S(54), rect.Width);
                float barH = Theme.Sf(3f);
                var track = new RectangleF(rect.Right - barW, rect.Y + Theme.Sf(29f), barW, barH);
                // Kora creative v9: bar metric drawn as a cell gauge, matching the hardware page
                KoraChrome.DrawCellTrack(g, track, Theme.WithAlpha(Theme.TextMuted, Theme.IsDark ? 72 : 58)); // Kora creative v9: unlit cells readable on selected rows
                float frac = (float)Math.Max(0.0, Math.Min(1.0, cell.BarFraction));
                if (track.Width * frac >= 1.5f)
                    KoraChrome.DrawCellFill(g, track, frac, cell.Fill.IsEmpty ? Theme.Accent : cell.Fill);
                return;
            }

            Font font = (cell.Kind == CellKind.MonoText || cell.Kind == CellKind.Rate) ? monoFont : Theme.FontBody;
            TextRenderer.DrawText(g, cell.Text ?? "—", font, rect, ink, alignFlags);
        }

        private void DrawEmptyState(Graphics g, Rectangle body)
        {
            int cy = body.Y + body.Height / 2;
            // Kora creative v9: empty table shows the same viewfinder as the empty inspector
            int vfS = Theme.S(48);
            int vfY = cy - Theme.S(34) - vfS;
            if (vfY > body.Top + Theme.S(12) && Width > vfS + Theme.S(48))
            {
                int vfX = (Width - vfS) / 2, vr = vfX + vfS, vb = vfY + vfS, arm = Theme.S(10);
                int vcx = vfX + vfS / 2, vcy = vfY + vfS / 2, ch = Theme.S(5);
                using (var vp = new Pen(Theme.TextMuted, Theme.Sf(1.5f))) // Kora creative v9: viewfinder readable on both themes
                {
                    g.DrawLines(vp, new[] { new Point(vfX, vfY + arm), new Point(vfX, vfY), new Point(vfX + arm, vfY) });
                    g.DrawLines(vp, new[] { new Point(vr - arm, vfY), new Point(vr, vfY), new Point(vr, vfY + arm) });
                    g.DrawLines(vp, new[] { new Point(vfX, vb - arm), new Point(vfX, vb), new Point(vfX + arm, vb) });
                    g.DrawLines(vp, new[] { new Point(vr - arm, vb), new Point(vr, vb), new Point(vr, vb - arm) });
                    g.DrawLine(vp, vcx - ch, vcy, vcx + ch, vcy);
                    g.DrawLine(vp, vcx, vcy - ch, vcx, vcy + ch);
                }
            }
            TextRenderer.DrawText(g, _emptyTitle, Theme.FontSection, new Rectangle(Theme.S(24), cy - Theme.S(24), Math.Max(Theme.S(40), Width - Theme.S(48)), Theme.S(24)),
                Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            if (!string.IsNullOrEmpty(_emptySubtitle))
            {
                TextRenderer.DrawText(g, _emptySubtitle, Theme.FontSmall, new Rectangle(Theme.S(24), cy + Theme.S(4), Math.Max(Theme.S(40), Width - Theme.S(48)), Theme.S(20)),
                    Theme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }
    }

    internal sealed class TimelineEntry
    {
        public string Id;
        public DateTime Time;
        public string Kind;
        public string Subject;
        public string Where;
        public IconKind Icon;
        public Color Accent;
    }

    internal sealed class ActivityTimelineView : Control, IAnimatable
    {
        private sealed class DaySection
        {
            public DateTime Date;
            public string Label;
            public int HeaderY;
            public int FirstEntryIndex;
            public int LastEntryIndex;
            public int Count { get { return LastEntryIndex - FirstEntryIndex + 1; } }
        }

        private static int TopPad { get { return Theme.S(10); } }
        private static int GroupHeaderHeight { get { return Theme.S(30); } }
        private static int ItemHeight { get { return Theme.S(56); } }

        private readonly List<TimelineEntry> _entries = new List<TimelineEntry>();
        private readonly List<DaySection> _sections = new List<DaySection>();
        private int[] _entryDocY = new int[0];
        private int _totalDocHeight;
        private readonly Dictionary<string, float> _entryProgress = new Dictionary<string, float>();
        private readonly List<string> _entering = new List<string>();
        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly SpringValue _hoverRowY = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _hoverRowAlpha = new TweenValue(0f, 0.12f, CubicBezier.EaseOutStrong);
        private bool _hoverRowHasPos;
        private string _selectedId;
        private int _hoveredIndex = -1;
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        public event EventHandler SelectedEntryChanged;

        public ActivityTimelineView()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "活动时间线";
            BackColor = Theme.CardSurface;
            _uiaRoot = new UiaHostRoot(this, "活动时间线", ControlType.List.Id, BuildUiaNodes);
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                BackColor = Theme.CardSurface;
                RebuildTimelineLayout();
                if (_hoveredIndex >= 0 && _hoveredIndex < _entryDocY.Length)
                {
                    _hoverRowY.Snap(_entryDocY[_hoveredIndex]);
                }
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public string SelectedId
        {
            get { return _selectedId; }
        }

        public int SelectedIndex
        {
            get
            {
                if (string.IsNullOrEmpty(_selectedId)) return _entries.Count > 0 ? 0 : -1;
                for (int i = 0; i < _entries.Count; i++) if (_entries[i].Id == _selectedId) return i;
                return _entries.Count > 0 ? 0 : -1;
            }
        }

        public void SetEntries(List<TimelineEntry> entries, string preferredSelectedId, bool animateNew)
        {
            var seen = new HashSet<string>(_entryProgress.Keys);
            _entries.Clear();
            if (entries != null) _entries.AddRange(entries);

            bool woke = false;
            var currentIds = new HashSet<string>();
            for (int i = 0; i < _entries.Count; i++)
            {
                string id = _entries[i] != null ? _entries[i].Id : null;
                if (string.IsNullOrEmpty(id)) continue;
                currentIds.Add(id);
                if (!_entryProgress.ContainsKey(id))
                {
                    _entryProgress[id] = animateNew ? 0f : 1f;
                    if (animateNew) { _entering.Add(id); woke = true; }
                }
            }

            foreach (string old in seen)
            {
                if (!currentIds.Contains(old)) { _entryProgress.Remove(old); _entering.Remove(old); }
            }

            if (!string.IsNullOrEmpty(preferredSelectedId) && currentIds.Contains(preferredSelectedId))
            {
                _selectedId = preferredSelectedId;
            }
            else if (_entries.Count > 0)
            {
                if (string.IsNullOrEmpty(_selectedId) || !currentIds.Contains(_selectedId))
                    _selectedId = _entries[0].Id;
            }
            else
            {
                _selectedId = null;
            }

            RebuildTimelineLayout();
            if (_entries.Count == 0)
            {
                _hoveredIndex = -1;
                _hoverRowAlpha.Snap(0f);
                _hoverRowHasPos = false;
            }
            else if (_hoveredIndex >= _entries.Count)
            {
                _hoveredIndex = -1;
                UpdateHoverHighlight(-1);
            }
            if (woke) AnimationScheduler.Wake();
            Invalidate();
        }

        private void RebuildTimelineLayout()
        {
            _sections.Clear();
            int count = _entries.Count;
            if (count == 0)
            {
                _entryDocY = new int[0];
                _totalDocHeight = 0;
                UpdateScrollMetrics();
                return;
            }

            _entryDocY = new int[count];
            int y = TopPad;
            DateTime today = DateTime.Today;
            DaySection current = null;
            for (int i = 0; i < count; i++)
            {
                DateTime day = _entries[i].Time.Date;
                if (current == null || current.Date != day)
                {
                    if (current != null) y += Theme.S(8);
                    string label;
                    if (day == today) label = "今天 | " + day.ToString("MM-dd");
                    else if (day == today.AddDays(-1)) label = "昨天 | " + day.ToString("MM-dd");
                    else label = day.ToString("yyyy-MM-dd");

                    current = new DaySection
                    {
                        Date = day,
                        Label = label,
                        HeaderY = y,
                        FirstEntryIndex = i,
                        LastEntryIndex = i
                    };
                    _sections.Add(current);
                    y += GroupHeaderHeight;
                }
                else
                {
                    current.LastEntryIndex = i;
                }

                _entryDocY[i] = y;
                y += ItemHeight;
            }

            _totalDocHeight = y + Theme.S(12);
            UpdateScrollMetrics();
        }

        private void UpdateHoverHighlight(int nextIndex)
        {
            if (nextIndex >= 0 && nextIndex < _entryDocY.Length)
            {
                float targetY = _entryDocY[nextIndex];
                if (!_hoverRowHasPos || _hoverRowAlpha.Value <= 0.02f)
                {
                    _hoverRowY.Snap(targetY);
                    _hoverRowHasPos = true;
                }
                else
                {
                    _hoverRowY.Target = targetY;
                }
                if (Math.Abs(_hoverRowAlpha.Target - 1f) > 0.001f)
                {
                    _hoverRowAlpha.AnimateTo(1f, 0.12f, CubicBezier.EaseOutStrong);
                }
                AnimationScheduler.Wake();
            }
            else
            {
                if (_hoverRowAlpha.Target > 0f)
                {
                    _hoverRowAlpha.AnimateTo(0f, 0.12f, CubicBezier.EaseOutStrong);
                    AnimationScheduler.Wake();
                }
            }
        }

        public bool Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;
            bool any = _scroll.StepWheel(dt);
            bool dirty = any;
            for (int i = _entering.Count - 1; i >= 0; i--)
            {
                string k = _entering[i];
                float progress = Math.Min(1f, _entryProgress[k] + dt / 0.24f);
                _entryProgress[k] = progress;
                if (progress == 1f) _entering.RemoveAt(i);
                else any = true;
                dirty = true;
            }

            bool yWas = !_hoverRowY.IsSettled;
            bool aWas = _hoverRowAlpha.IsActive;
            bool yMov = _hoverRowY.Step(dt);
            bool aMov = _hoverRowAlpha.Step(dt);
            if (!aMov && _hoverRowAlpha.Value <= 0.001f && _hoveredIndex < 0)
            {
                _hoverRowHasPos = false;
            }
            if (yWas || aWas) dirty = true;
            if (yMov || aMov) any = true;

            if (dirty) Invalidate();
            return any;
        }

        private void UpdateScrollMetrics()
        {
            _scroll.UpdateMetrics(_totalDocHeight, Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScrollMetrics();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hoveredIndex = -1;
                _hoverRowAlpha.Snap(0f);
                _hoverRowHasPos = false;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll.HandleMouseWheel(e.Delta, ItemHeight)) Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                int idx = HitIndex(e.Y);
                if (idx >= 0) SelectAt(idx);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle track = _scroll.GetTrackBounds(ClientRectangle);
            if (_scroll.HandleMouseMove(e.Location, track)) Invalidate();
            if (_scroll.IsDragging) return;

            int hit = (_scroll.IsScrollable && track.Contains(e.Location)) ? -1 : HitIndex(e.Y);
            if (hit != _hoveredIndex)
            {
                _hoveredIndex = hit;
                Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                UpdateHoverHighlight(hit);
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_scroll.HandleMouseUp()) Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            bool changed = _scroll.HandleMouseLeave();
            if (_hoveredIndex != -1)
            {
                _hoveredIndex = -1;
                UpdateHoverHighlight(-1);
                changed = true;
            }
            Cursor = Cursors.Default;
            if (changed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Home || keyData == Keys.End)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_entries.Count > 0)
            {
                int idx = SelectedIndex;
                if (e.KeyCode == Keys.Up) { SelectAt(Math.Max(0, idx - 1)); e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { SelectAt(Math.Min(_entries.Count - 1, idx + 1)); e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { SelectAt(0); e.Handled = true; }
                else if (e.KeyCode == Keys.End) { SelectAt(_entries.Count - 1); e.Handled = true; }
            }
            base.OnKeyDown(e);
        }

        private int HitIndex(int y)
        {
            int count = _entryDocY.Length;
            if (count == 0) return -1;
            int docY = y + _scroll.ScrollOffset;
            int lo = 0;
            int hi = count - 1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                int top = _entryDocY[mid];
                if (docY < top) hi = mid - 1;
                else if (docY >= top + ItemHeight) lo = mid + 1;
                else return mid;
            }
            return -1;
        }

        private void SelectAt(int index)
        {
            if (index < 0 || index >= _entries.Count) return;
            string nextId = _entries[index].Id;
            if (_selectedId == nextId) return;
            _selectedId = nextId;
            if (index < _entryDocY.Length)
            {
                int topY = _entryDocY[index];
                _scroll.EnsureVisible(topY, topY + ItemHeight);
            }
            Invalidate();
            if (SelectedEntryChanged != null) SelectedEntryChanged(this, EventArgs.Empty);
        }

        private void GetVisibleEventRange(out int first, out int last)
        {
            int count = _entryDocY.Length;
            if (count <= 0 || Height <= 0)
            {
                first = 0;
                last = -1;
                return;
            }
            int viewTop = _scroll.ScrollOffset;
            int viewBottom = viewTop + Height;
            int lo = 0, hi = count - 1, start = count;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_entryDocY[mid] + ItemHeight > viewTop)
                {
                    start = mid;
                    hi = mid - 1;
                }
                else
                {
                    lo = mid + 1;
                }
            }
            first = -1;
            last = -1;
            for (int i = start; i < count; i++)
            {
                if (_entryDocY[i] >= viewBottom) break;
                if (first < 0) first = i;
                last = i;
            }
            if (first < 0)
            {
                first = 0;
                last = -1;
            }
        }

        private void SelectAtFromAccessibility(int index)
        {
            if (IsDisposed) return;
            Action act = delegate { SelectAt(index); };
            if (InvokeRequired)
            {
                try { Invoke(act); } catch (Exception) { }
            }
            else
            {
                act();
            }
        }

        public void SelectExternal(string entryId) // Kora creative v9: selection driven by the activity scope
        {
            if (string.IsNullOrEmpty(entryId)) return;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i] != null && _entries[i].Id == entryId) { SelectAt(i); return; }
        }

        private void SelectById(string entryId)
        {
            if (IsDisposed || string.IsNullOrEmpty(entryId)) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Id == entryId)
                {
                    SelectAt(i);
                    return;
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m)) return;
            base.WndProc(ref m);
        }

        private Rectangle GetEntryRowRect(int index)
        {
            if (index < 0 || index >= _entryDocY.Length) return Rectangle.Empty;
            int rowX = Theme.S(48);
            int rightPad = _scroll.IsScrollable ? Theme.S(18) : Theme.S(12);
            int rowY = _entryDocY[index] - _scroll.ScrollOffset;
            return new Rectangle(rowX, rowY + Theme.S(3), Math.Max(Theme.S(60), Width - rowX - rightPad), ItemHeight - Theme.S(6));
        }

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>();
            if (IsDisposed) return nodes;
            int first, last;
            GetVisibleEventRange(out first, out last);
            if (last < first) return nodes;

            int selIdx = SelectedIndex;
            Rectangle client = ClientRectangle;

            for (int i = first; i <= last; i++)
            {
                TimelineEntry item = _entries[i];
                Rectangle cardRect = GetEntryRowRect(i);
                Rectangle clipped = Rectangle.Intersect(client, cardRect);
                string text = item.Time.ToString("HH:mm:ss") + " " + (item.Kind ?? "") + " " + (item.Subject ?? "");
                if (!string.IsNullOrEmpty(item.Where)) text += " | " + item.Where;
                string capturedId = item.Id;
                string stableEvId = string.IsNullOrEmpty(capturedId) ? ("idx:" + i) : capturedId;

                nodes.Add(new UiaVirtualNode
                {
                    StableId = "ev:" + stableEvId,
                    Name = text.Trim(),
                    ControlTypeId = ControlType.ListItem.Id,
                    ClientBounds = clipped,
                    IsSelected = (i == selIdx),
                    IsOffscreen = clipped.IsEmpty,
                    InvokeAction = delegate { SelectById(capturedId); }
                });
            }
            return nodes;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ActivityTimelineAccessibleObject(this);
        }

        private sealed class ActivityTimelineAccessibleObject : ControlAccessibleObject
        {
            private readonly ActivityTimelineView _owner;

            public ActivityTimelineAccessibleObject(ActivityTimelineView owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.List; }
            }

            public override string Name
            {
                get { return !string.IsNullOrEmpty(_owner.AccessibleName) ? _owner.AccessibleName : "活动时间线"; }
            }

            public override int GetChildCount()
            {
                if (_owner.IsDisposed) return 0;
                int first, last;
                _owner.GetVisibleEventRange(out first, out last);
                return last >= first ? (last - first + 1) : 0;
            }

            public override AccessibleObject GetChild(int index)
            {
                int first, last;
                _owner.GetVisibleEventRange(out first, out last);
                int count = last >= first ? (last - first + 1) : 0;
                if (index < 0 || index >= count) return null;
                return new TimelineItemAccessibleObject(this, _owner, first + index, index);
            }

            public override AccessibleObject HitTest(int x, int y)
            {
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return base.HitTest(x, y);
                Point pt = _owner.PointToClient(new Point(x, y));
                int idx = _owner.HitIndex(pt.Y);
                if (idx >= 0)
                {
                    int first, last;
                    _owner.GetVisibleEventRange(out first, out last);
                    if (idx >= first && idx <= last)
                        return new TimelineItemAccessibleObject(this, _owner, idx, idx - first);
                }
                return base.HitTest(x, y);
            }
        }

        private sealed class TimelineItemAccessibleObject : AccessibleObject
        {
            private readonly ActivityTimelineAccessibleObject _parent;
            private readonly ActivityTimelineView _owner;
            private readonly int _entryIndex;
            private readonly int _childIndex;

            public TimelineItemAccessibleObject(ActivityTimelineAccessibleObject parent, ActivityTimelineView owner, int entryIndex, int childIndex)
            {
                _parent = parent;
                _owner = owner;
                _entryIndex = entryIndex;
                _childIndex = childIndex;
            }

            public override AccessibleObject Parent
            {
                get { return _parent; }
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.ListItem; }
            }

            public override string Name
            {
                get
                {
                    if (_entryIndex < 0 || _entryIndex >= _owner._entries.Count) return "";
                    TimelineEntry item = _owner._entries[_entryIndex];
                    string text = item.Time.ToString("HH:mm:ss") + " " + (item.Kind ?? "") + " " + (item.Subject ?? "");
                    if (!string.IsNullOrEmpty(item.Where)) text += " | " + item.Where;
                    return text.Trim();
                }
            }

            public override string DefaultAction
            {
                get { return "选择"; }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated) return Rectangle.Empty;
                    Rectangle cardRect = _owner.GetEntryRowRect(_entryIndex);
                    Rectangle clipped = Rectangle.Intersect(_owner.ClientRectangle, cardRect);
                    if (clipped.IsEmpty) return Rectangle.Empty;
                    return _owner.RectangleToScreen(clipped);
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates st = AccessibleStates.Focusable | AccessibleStates.Selectable;
                    if (_entryIndex == _owner.SelectedIndex)
                    {
                        st |= AccessibleStates.Selected;
                        if (_owner.Focused) st |= AccessibleStates.Focused;
                    }
                    return st;
                }
            }

            public override void DoDefaultAction()
            {
                _owner.SelectAtFromAccessibility(_entryIndex);
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int total = _parent.GetChildCount();
                if (navdir == AccessibleNavigation.Next && _childIndex + 1 < total)
                    return _parent.GetChild(_childIndex + 1);
                if (navdir == AccessibleNavigation.Previous && _childIndex - 1 >= 0)
                    return _parent.GetChild(_childIndex - 1);
                return null;
            }
        }

        private static void ResolveEventMarkerStyle(TimelineEntry item, out Color fill, out Color border, out Color ink)
        {
            if (item != null && item.Icon == IconKind.UsbIn)
            {
                fill = Theme.EmeraldFill;
                border = Theme.EmeraldBorder;
                ink = Theme.Emerald;
            }
            else if (item != null && item.Icon == IconKind.UsbOut)
            {
                fill = Theme.AmberFill;
                border = Theme.AmberBorder;
                ink = Theme.Amber;
            }
            else if (item != null && item.Icon == IconKind.ProcStart)
            {
                fill = Theme.AccentFill;
                border = Theme.AccentBorder;
                ink = Theme.Accent;
            }
            else
            {
                fill = Theme.Well;
                border = Theme.HairlineStrong;
                ink = Theme.TextSecondary; // Kora creative v9: readable neutral tag
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(Theme.CardSurface))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            if (_entries.Count == 0)
            {
                int cy = Height / 2;
                float emptyIconS = Theme.Sf(24f);
                Icons.Draw(g, IconKind.Timeline, new RectangleF(Width * 0.5f - emptyIconS * 0.5f, cy - Theme.S(42), emptyIconS, emptyIconS), Theme.HairlineStrong, Theme.Sf(1.4f));
                TextRenderer.DrawText(g, "暂无活动记录", Theme.FontSection, new Rectangle(Theme.S(24), cy - Theme.S(8), Math.Max(Theme.S(40), Width - Theme.S(48)), Theme.S(22)),
                    Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                TextRenderer.DrawText(g, "插拔 USB 设备或启动/退出进程时将实时记录在此", Theme.FontSmall,
                    new Rectangle(Theme.S(24), cy + Theme.S(18), Math.Max(Theme.S(40), Width - Theme.S(48)), Theme.S(20)), Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            int scrollY = _scroll.ScrollOffset;
            float railX = Theme.Sf(27f);
            float nodeD = Theme.Sf(22f);
            float nodeR = nodeD * 0.5f;
            float nodeIconS = Theme.Sf(11.5f);
            int rowX = Theme.S(48);
            int rightPad = _scroll.IsScrollable ? Theme.S(18) : Theme.S(12);
            int rowW = Math.Max(Theme.S(60), Width - rowX - rightPad);
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            using (var hairlinePen = new Pen(Theme.Hairline, 1f))
            {
            // 1. Date section headers & per-section continuous 1px vertical connector spines (21st.dev #35051)
            for (int s = 0; s < _sections.Count; s++)
            {
                DaySection sec = _sections[s];
                int hdrY = sec.HeaderY - scrollY;
                if (hdrY + GroupHeaderHeight > 0 && hdrY < Height)
                {
                    int labelX = Theme.S(16);
                    int labelW = TextRenderer.MeasureText(sec.Label, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(4);
                    TextRenderer.DrawText(g, sec.Label, Theme.FontMicro,
                        new Rectangle(labelX, hdrY, labelW, GroupHeaderHeight),
                        Theme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    string countStr = sec.Count + " 条";
                    int countW = TextRenderer.MeasureText(countStr, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(10);
                    var countRect = new RectangleF(labelX + labelW + Theme.Sf(6f), hdrY + (GroupHeaderHeight - Theme.Sf(16f)) * 0.5f, countW, Theme.Sf(16f));
                    using (GraphicsPath cp = KoraChrome.Chamfer(countRect, Theme.Sf(4f)))
                    using (var cb = new SolidBrush(Theme.Well))
                    {
                        g.FillPath(cb, cp);
                        g.DrawPath(hairlinePen, cp);
                    }
                    TextRenderer.DrawText(g, countStr, Theme.FontMonoMicro, Rectangle.Round(countRect), Theme.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    float ruleLeft = countRect.Right + Theme.Sf(10f);
                    float ruleRight = Width - rightPad;
                    if (ruleRight > ruleLeft + Theme.Sf(12f))
                    {
                        float ruleY = hdrY + GroupHeaderHeight * 0.5f;
                        g.DrawLine(hairlinePen, ruleLeft, ruleY, ruleRight, ruleY);
                    }
                }

                // Continuous 1px vertical connector line within this day section only (skips across date headers)
                if (sec.LastEntryIndex > sec.FirstEntryIndex && sec.LastEntryIndex < _entryDocY.Length)
                {
                    float firstNodeBottomY = _entryDocY[sec.FirstEntryIndex] + ItemHeight * 0.5f - scrollY + nodeR;
                    float lastNodeCenterY = _entryDocY[sec.LastEntryIndex] + ItemHeight * 0.5f - scrollY;
                    if (lastNodeCenterY > 0f && firstNodeBottomY < Height && lastNodeCenterY > firstNodeBottomY)
                    {
                        float y1 = Math.Max(0f, firstNodeBottomY);
                        float y2 = Math.Min(Height, lastNodeCenterY);
                        g.DrawLine(hairlinePen, railX, y1, railX, y2);
                    }
                }
            }

            // 2. Smooth gliding hover row highlight (6px radius)
            if (_hoverRowAlpha.Value > 0.01f)
            {
                float hoverY = _hoverRowY.Value - scrollY;
                if (hoverY + ItemHeight > 0 && hoverY < Height)
                {
                    int hoverAlpha = (int)Math.Round(255f * Math.Max(0f, Math.Min(1f, _hoverRowAlpha.Value)));
                    var hoverRect = new RectangleF(rowX, hoverY + Theme.S(3), rowW, ItemHeight - Theme.S(6));
                    using (GraphicsPath hp = KoraChrome.Chamfer(hoverRect, Theme.Sf(5f)))
                    using (var hb = new SolidBrush(Theme.WithAlpha(Theme.RowHover, hoverAlpha)))
                    {
                        g.FillPath(hb, hp);
                    }
                    float tBarW = Theme.Sf(2.0f);
                    var tBarRect = new RectangleF(hoverRect.X + Theme.Sf(0.5f), hoverRect.Y + Theme.Sf(6f), tBarW, Math.Max(4f, hoverRect.Height - Theme.Sf(12f)));
                    using (GraphicsPath tbp = KoraChrome.Flat(tBarRect))
                    using (var tAcc = new SolidBrush(Theme.WithAlpha(Theme.Accent, (int)Math.Round(hoverAlpha * 0.85f))))
                    {
                        g.FillPath(tAcc, tbp);
                    }
                }
            }

            // 3. Visible event nodes & rows
            int first, last;
            GetVisibleEventRange(out first, out last);
            int selIdx = SelectedIndex;

            for (int i = first; i <= last; i++)
            {
                TimelineEntry item = _entries[i];
                float entryP;
                float rawP = (!string.IsNullOrEmpty(item.Id) && _entryProgress.TryGetValue(item.Id, out entryP)) ? entryP : 1f;
                float eased = CubicBezier.EaseOut(rawP);
                int slideDy = (int)Math.Round((1f - eased) * -Theme.Sf(6f));
                int rowY = _entryDocY[i] - scrollY + slideDy;

                bool selected = i == selIdx;
                var cardRect = new Rectangle(rowX, rowY + Theme.S(3), rowW, ItemHeight - Theme.S(6));

                if (selected)
                {
                    var selRectF = new RectangleF(cardRect.X, cardRect.Y, cardRect.Width - 1f, cardRect.Height - 1f);
                    using (GraphicsPath rp = KoraChrome.Chamfer(selRectF, Theme.Sf(6f)))
                    using (var rb = new SolidBrush(Theme.SelectedRow))
                    using (var rPen = new Pen(Theme.WithAlpha(Theme.Accent, Theme.IsDark ? 68 : 54), 1f))
                    {
                        g.FillPath(rb, rp);
                        g.DrawPath(rPen, rp);
                    }
                    float barW = Theme.Sf(2.5f);
                    var barRect = new RectangleF(cardRect.X + Theme.Sf(0.5f), cardRect.Y + Theme.Sf(7f), barW, cardRect.Height - Theme.Sf(14f));
                    using (GraphicsPath bp = KoraChrome.Flat(barRect))
                    using (var barBrush = new SolidBrush(Theme.Accent))
                    {
                        g.FillPath(barBrush, bp);
                    }
                }

                // 22px crisp circular flat marker with semantic soft tint fill + 1px semantic border
                Color mFill, mBorder, mInk;
                ResolveEventMarkerStyle(item, out mFill, out mBorder, out mInk);
                float nodeY = rowY + ItemHeight * 0.5f;
                var nodeRect = new RectangleF(railX - nodeR, nodeY - nodeR, nodeD, nodeD);
                int alpha = (int)Math.Round(255f * eased);
                Color drawFill = eased >= 0.999f ? mFill : Theme.WithAlpha(mFill, (int)Math.Round(mFill.A * eased));
                Color drawBorder = eased >= 0.999f ? mBorder : Theme.WithAlpha(mBorder, (int)Math.Round(mBorder.A * eased));
                Color drawInk = eased >= 0.999f ? mInk : Theme.WithAlpha(mInk, (int)Math.Round(mInk.A * eased));

                using (var nodeBg = new SolidBrush(Theme.CardSurface))
                using (var nodeTint = new SolidBrush(drawFill))
                using (var nodePen = new Pen(drawBorder, 1f))
                {
                    // Kora creative v9: chamfered octagon timeline node
                    using (GraphicsPath np = KoraChrome.Chamfer(nodeRect, nodeR * 0.45f))
                    {
                        g.FillPath(nodeBg, np);
                        g.FillPath(nodeTint, np);
                        g.DrawPath(nodePen, np);
                    }
                }
                Icons.Draw(g, item.Icon, new RectangleF(railX - nodeIconS * 0.5f, nodeY - nodeIconS * 0.5f, nodeIconS, nodeIconS), drawInk, Theme.Sf(1.35f));

                // Right-aligned monospace clock timestamp (HH:mm:ss)
                string timeText = item.Time.ToString("HH:mm:ss");
                int timeW = Theme.S(64);
                TextRenderer.DrawText(g, timeText, Theme.FontMonoSmall,
                    new Rectangle(cardRect.Right - timeW - Theme.S(12), cardRect.Y + Theme.S(6), timeW, Theme.S(19)),
                    Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Bold title + clean inline semantic category tag
                string titleText = string.IsNullOrEmpty(item.Subject) ? "—" : item.Subject;
                string kindText = item.Kind ?? "";
                int tagW = string.IsNullOrEmpty(kindText)
                    ? 0
                    : TextRenderer.MeasureText(kindText, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(12);
                int availTopW = Math.Max(Theme.S(40), cardRect.Width - Theme.S(24) - timeW - Theme.S(8));
                int maxTitleW = tagW > 0 ? Math.Max(Theme.S(36), availTopW - tagW - Theme.S(8)) : availTopW;
                int naturalTitleW = TextRenderer.MeasureText(titleText, Theme.FontBodyMedium, new Size(int.MaxValue, int.MaxValue), measureFlags).Width + Theme.S(2);
                int drawTitleW = Math.Min(naturalTitleW, maxTitleW);

                Color titleColor = eased >= 0.999f ? Theme.TextPrimary : Theme.LerpColor(Theme.CardSurface, Theme.TextPrimary, eased);
                TextRenderer.DrawText(g, titleText, Theme.FontBodyMedium,
                    new Rectangle(cardRect.X + Theme.S(12), cardRect.Y + Theme.S(6), drawTitleW, Theme.S(19)),
                    titleColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                if (tagW > 0 && cardRect.X + Theme.S(12) + drawTitleW + Theme.S(6) + tagW <= cardRect.Right - timeW - Theme.S(16))
                {
                    var badgeRect = new RectangleF(cardRect.X + Theme.S(12) + drawTitleW + Theme.Sf(6f), cardRect.Y + Theme.Sf(7f), tagW, Theme.Sf(17f));
                    using (GraphicsPath tp = KoraChrome.Chamfer(badgeRect, Theme.Sf(4f)))
                    using (var tb = new SolidBrush(drawFill))
                    using (var tPen = new Pen(drawBorder, 1f))
                    {
                        g.FillPath(tb, tp);
                        g.DrawPath(tPen, tp);
                    }
                    Color tagTextColor = eased >= 0.999f ? mInk : Theme.LerpColor(Theme.CardSurface, mInk, eased);
                    TextRenderer.DrawText(g, kindText, Theme.FontMicro, Rectangle.Round(badgeRect),
                        tagTextColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                // Detail subtitle
                Color subColor = eased >= 0.999f ? Theme.TextMuted : Theme.LerpColor(Theme.CardSurface, Theme.TextMuted, eased);
                TextRenderer.DrawText(g, string.IsNullOrEmpty(item.Where) ? "—" : item.Where, Theme.FontMonoMicro,
                    new Rectangle(cardRect.X + Theme.S(12), cardRect.Y + Theme.S(27), Math.Max(Theme.S(40), cardRect.Width - Theme.S(24)), Theme.S(16)),
                    subColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                // Subtle separator between consecutive rows in the same day section
                bool sameSectionNext = (i + 1) < _entries.Count && _entries[i + 1].Time.Date == item.Time.Date;
                if (sameSectionNext && !selected && (i + 1) != selIdx)
                {
                    int sepY = rowY + ItemHeight - 1;
                    g.DrawLine(hairlinePen, cardRect.X + Theme.S(12), sepY, cardRect.Right - Theme.S(10), sepY);
                }
            }
            }

            _scroll.Draw(g, _scroll.GetTrackBounds(ClientRectangle));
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

    internal sealed class InspectorPair
    {
        public string Label;
        public string Value;
        public bool IsMono;
        public Color ValueColor;
    }

    internal sealed class InspectorCopyBlock
    {
        public string Label;
        public string Content;
        public bool IsMono;
    }

    internal sealed class InspectorAction
    {
        public string Label;
        public IconKind Icon;
        public Action Callback;
        public bool IsPrimary;
    }

    internal sealed class InspectorEndpoint
    {
        public string Protocol;
        public string State;
        public string Local;
        public string Remote;
    }

    internal sealed class InspectorModel
    {
        public IconKind HeaderIcon;
        public string HeaderTitle;
        public string HeaderSubtitle;
        public string BadgeText;
        public Color BadgeInk;
        public Color BadgeFill;
        public Color BadgeBorder;
        public string AlertText;
        public string EmptyTitle;
        public string EmptyBody;
        public readonly List<InspectorAction> Actions = new List<InspectorAction>();
        public readonly List<InspectorPair> Specs = new List<InspectorPair>();
        public readonly List<InspectorCopyBlock> Blocks = new List<InspectorCopyBlock>();
        public readonly List<InspectorEndpoint> Endpoints = new List<InspectorEndpoint>();
    }

    internal sealed class InspectorPanelControl : Control, IAnimatable
    {
        private sealed class ActionHitTarget
        {
            public Rectangle Bounds;
            public string Label;
            public IconKind Icon;
            public Action Callback;
            public bool IsPrimary;
            public int Index;
            public bool VisibleInViewport;
        }

        private sealed class CopyHitTarget
        {
            public Rectangle Bounds;
            public string Label;
            public string Text;
            public int Index;
            public bool VisibleInViewport;
        }

        private sealed class BlockLayout
        {
            public int LabelY;
            public Rectangle ButtonRect;
            public bool CanCopy;
            public Rectangle BoxRect;
            public int BoxInnerW;
            public string WrappedContent;
        }

        private sealed class EndpointLayout
        {
            public Rectangle CardRect;
            public bool HasRemote;
        }

        private InspectorModel _model;
        private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
        private readonly List<ActionHitTarget> _actionTargets = new List<ActionHitTarget>();
        private readonly List<CopyHitTarget> _copyTargets = new List<CopyHitTarget>();
        private readonly List<BlockLayout> _blockLayouts = new List<BlockLayout>();
        private readonly List<EndpointLayout> _endpointLayouts = new List<EndpointLayout>();
        private readonly Timer _copiedTimer = new Timer { Interval = 1500 };
        private readonly SpringValue _copyCheckProgress = SpringValue.CheckDraw(0f);
        private readonly SpringValue _copyPressScale = SpringValue.ButtonTactile(1f);
        private readonly SpringValue _actionPressScale = SpringValue.ButtonTactile(1f);
        private readonly SpringValue _closePressScale = SpringValue.ButtonTactile(1f);
        private readonly TweenValue _contentEnter = new TweenValue(1f, 0.16f, CubicBezier.EaseOutStrong);
        private string _lastModelIdentity = "";
        private int _hoveredActionIdx = -1;
        private int _pressedActionIdx = -1;
        private int _pressAnimActionIdx = -1;
        private int _hoveredCopyIdx = -1;
        private int _pressedCopyIdx = -1;
        private int _pressAnimCopyIdx = -1;
        private int _copiedIdx = -1;
        private int _layoutContentHeight;
        private int _layoutContentWidth;
        private int _layoutScrollOffset;
        private Rectangle _viewport;
        private Rectangle _alertRect;
        private int _alertTextW;
        private int _specsStartY;
        private int _endpointsHeaderY;
        private bool _showCloseButton;
        private bool _closeHovered;
        private bool _closePressed;
        private Rectangle _closeBounds;
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        public event EventHandler CloseRequested;
        public event EventHandler<string> CopiedFeedback;

        public bool ShowCloseButton
        {
            get { return _showCloseButton; }
            set
            {
                if (_showCloseButton == value) return;
                _showCloseButton = value;
                RecalculateLayout();
                Invalidate();
            }
        }

        public InspectorPanelControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleName = "详情面板";
            BackColor = Theme.CardSurface;
            _uiaRoot = new UiaHostRoot(this, "详情面板", ControlType.Group.Id, BuildUiaNodes);
            AnimationScheduler.Register(this);
            _copiedTimer.Tick += delegate
            {
                _copiedTimer.Stop();
                _copiedIdx = -1;
                _copyCheckProgress.Snap(0f);
                RecalculateLayout();
                Invalidate();
            };
            _themeHandler = delegate
            {
                BackColor = Theme.CardSurface;
                RecalculateLayout();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        private static string BuildModelIdentity(InspectorModel model)
        {
            if (model == null) return "";
            if (string.IsNullOrEmpty(model.HeaderTitle) && string.IsNullOrEmpty(model.HeaderSubtitle)) return "";
            return (model.HeaderTitle ?? "") + "|" + (model.HeaderSubtitle ?? "");
        }

        public bool Advance(float dt)
        {
            if (!Visible || IsDisposed) return false;

            bool checkWas = !_copyCheckProgress.IsSettled;
            bool copyPressWas = !_copyPressScale.IsSettled;
            bool actionPressWas = !_actionPressScale.IsSettled;
            bool closePressWas = !_closePressScale.IsSettled;
            bool contentWas = _contentEnter.IsActive;
            bool scrolling = _scroll.StepWheel(dt);
            if (scrolling) ApplyScrollOffset();

            bool checkMov = _copyCheckProgress.Step(dt);
            bool copyPressMov = _copyPressScale.Step(dt);
            bool actionPressMov = _actionPressScale.Step(dt);
            bool closePressMov = _closePressScale.Step(dt);
            bool contentMov = _contentEnter.Step(dt);

            if (!copyPressMov && _pressedCopyIdx < 0 && Math.Abs(_copyPressScale.Value - 1f) < 0.001f)
            {
                _pressAnimCopyIdx = -1;
            }
            if (!actionPressMov && _pressedActionIdx < 0 && Math.Abs(_actionPressScale.Value - 1f) < 0.001f)
            {
                _pressAnimActionIdx = -1;
            }

            if (checkWas || copyPressWas || actionPressWas || closePressWas || contentWas)
            {
                Invalidate();
            }
            else if (scrolling) Invalidate(_viewport);

            return scrolling || checkMov || copyPressMov || actionPressMov || closePressMov || contentMov;
        }

        public void SetModel(InspectorModel model, bool resetScroll)
        {
            string nextIdentity = BuildModelIdentity(model);
            bool switchedItem = !string.IsNullOrEmpty(_lastModelIdentity)
                && !string.IsNullOrEmpty(nextIdentity)
                && !string.Equals(_lastModelIdentity, nextIdentity, StringComparison.Ordinal);

            _model = model;
            _lastModelIdentity = nextIdentity;

            if (resetScroll || switchedItem)
            {
                if (resetScroll) _scroll.ScrollOffset = 0;
                _copiedIdx = -1;
                _hoveredActionIdx = -1;
                _pressedActionIdx = -1;
                _pressAnimActionIdx = -1;
                _actionPressScale.Snap(1f);
                _hoveredCopyIdx = -1;
                _pressedCopyIdx = -1;
                _pressAnimCopyIdx = -1;
                _copyPressScale.Snap(1f);
                _copyCheckProgress.Snap(0f);
                _copiedTimer.Stop();
            }

            if (switchedItem)
            {
                _contentEnter.Snap(0f);
                _contentEnter.AnimateTo(1f, 0.16f, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
            }
            else if (string.IsNullOrEmpty(nextIdentity))
            {
                _contentEnter.Snap(1f);
            }

            RecalculateLayout();
            Invalidate();
        }

        private bool IsModelEmpty()
        {
            return _model == null
                || (string.IsNullOrEmpty(_model.AlertText)
                    && _model.Actions.Count == 0
                    && _model.Specs.Count == 0
                    && _model.Blocks.Count == 0
                    && _model.Endpoints.Count == 0);
        }

        private Rectangle BodyViewport()
        {
            int headerBottom = Theme.S(58);
            return new Rectangle(0, headerBottom + 1, Width, Math.Max(0, Height - headerBottom - Theme.S(8)));
        }

        private void RecalculateLayout()
        {
            _actionTargets.Clear();
            _copyTargets.Clear();
            _blockLayouts.Clear();
            _endpointLayouts.Clear();
            _closeBounds = Rectangle.Empty;
            _alertRect = Rectangle.Empty;
            _alertTextW = 0;
            _specsStartY = 0;
            _endpointsHeaderY = 0;
            _viewport = BodyViewport();

            if (Width <= 0 || Height <= 0 || IsModelEmpty())
            {
                _layoutContentHeight = 0;
                _layoutContentWidth = Math.Max(Theme.S(60), Width - Theme.S(32));
                _scroll.UpdateMetrics(0, _viewport.Height);
                return;
            }

            int pad = Theme.S(16);
            if (_showCloseButton)
            {
                int cs = Theme.S(22);
                _closeBounds = new Rectangle(Width - pad - cs, Theme.S(13), cs, cs);
            }

            // Pass 1: measure total content height without scrollbar reserve
            int totalH = MeasureAndBuildLayout(false, false);
            bool needsScroll = totalH > _viewport.Height && _viewport.Height > 0;
            if (needsScroll)
            {
                // Pass 2: re-measure with scrollbar width reserved so wrapped text & buttons are exact
                totalH = MeasureAndBuildLayout(true, false);
            }

            _layoutContentHeight = totalH;
            _scroll.UpdateMetrics(_layoutContentHeight, _viewport.Height);

            // Final pass: build final screen-local rectangles with clamped scroll offset
            MeasureAndBuildLayout(_scroll.IsScrollable, true);
            _layoutScrollOffset = _scroll.ScrollOffset;
        }

        private void ApplyScrollOffset()
        {
            int dy = _layoutScrollOffset - _scroll.ScrollOffset;
            if (dy == 0) return;
            _layoutScrollOffset = _scroll.ScrollOffset;
            if (!_alertRect.IsEmpty) _alertRect.Offset(0, dy);
            _specsStartY += dy;
            _endpointsHeaderY += dy;
            foreach (BlockLayout block in _blockLayouts)
            {
                block.LabelY += dy;
                block.BoxRect.Offset(0, dy);
                if (block.CanCopy) block.ButtonRect.Offset(0, dy);
            }
            foreach (EndpointLayout endpoint in _endpointLayouts) endpoint.CardRect.Offset(0, dy);
            foreach (ActionHitTarget action in _actionTargets)
            {
                action.Bounds.Offset(0, dy);
                action.VisibleInViewport = _viewport.IntersectsWith(action.Bounds);
            }
            foreach (CopyHitTarget copy in _copyTargets)
            {
                copy.Bounds.Offset(0, dy);
                copy.VisibleInViewport = _viewport.IntersectsWith(copy.Bounds);
            }
        }

        private static bool IsPreferredWrapBreakChar(char ch)
        {
            return ch == '\\' || ch == '/' || ch == '&' || ch == '#' || ch == ';' || ch == ',' || ch == ' ' || ch == '-' || ch == '_';
        }

        private static int MeasureSingleLineWidth(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        private static string WrapBlockText(string text, Font font, int maxWidth)
        {
            if (string.IsNullOrEmpty(text) || font == null) return text ?? "";
            int safeMaxW = Math.Max(Theme.S(16), maxWidth - Theme.S(2));
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] paragraphs = normalized.Split('\n');
            var sb = new StringBuilder(text.Length + 16);

            for (int p = 0; p < paragraphs.Length; p++)
            {
                if (p > 0) sb.Append("\r\n");
                string line = paragraphs[p];
                if (line.Length == 0 || MeasureSingleLineWidth(line, font) <= safeMaxW)
                {
                    sb.Append(line);
                    continue;
                }

                int pos = 0;
                bool firstSeg = true;
                while (pos < line.Length)
                {
                    if (!firstSeg) sb.Append("\r\n");
                    firstSeg = false;

                    string rem = line.Substring(pos);
                    if (MeasureSingleLineWidth(rem, font) <= safeMaxW)
                    {
                        sb.Append(rem);
                        break;
                    }

                    int lo = 1;
                    int hi = rem.Length;
                    while (lo < hi)
                    {
                        int mid = lo + (hi - lo + 1) / 2;
                        if (MeasureSingleLineWidth(rem.Substring(0, mid), font) <= safeMaxW)
                        {
                            lo = mid;
                        }
                        else
                        {
                            hi = mid - 1;
                        }
                    }

                    int fitLen = lo;
                    int take = fitLen;
                    int minBreakIdx = Math.Max(0, fitLen / 3);
                    for (int idx = fitLen - 1; idx >= minBreakIdx; idx--)
                    {
                        if (IsPreferredWrapBreakChar(rem[idx]))
                        {
                            take = idx + 1;
                            break;
                        }
                    }

                    if (take <= 0) take = 1;
                    string seg = rem.Substring(0, take);
                    if (seg.Length > 1 && seg[seg.Length - 1] == ' ')
                    {
                        sb.Append(seg.TrimEnd(' '));
                    }
                    else
                    {
                        sb.Append(seg);
                    }
                    pos += take;
                }
            }

            return sb.ToString();
        }

        private int MeasureAndBuildLayout(bool assumeScrollable, bool populateRects)
        {
            if (populateRects)
            {
                _actionTargets.Clear();
                _copyTargets.Clear();
                _blockLayouts.Clear();
                _endpointLayouts.Clear();
                _alertRect = Rectangle.Empty;
            }

            int pad = Theme.S(16);
            int contentW = Math.Max(Theme.S(80), Width - (assumeScrollable ? Theme.S(38) : Theme.S(32)));
            int leftX = pad;
            int offsetBase = _viewport.Y - _scroll.ScrollOffset;
            int relY = Theme.S(12);

            if (populateRects) _layoutContentWidth = contentW;

            // 0. Optional amber diagnostic callout banner
            if (!string.IsNullOrEmpty(_model.AlertText))
            {
                int textPadLeft = Theme.S(30);
                int textPadRight = Theme.S(10);
                int textW = Math.Max(Theme.S(40), contentW - textPadLeft - textPadRight);
                Size alertSize = TextRenderer.MeasureText(_model.AlertText, Theme.FontSmall, new Size(textW, 2000),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int bannerH = Math.Max(Theme.S(34), alertSize.Height + Theme.S(16));
                if (populateRects)
                {
                    _alertRect = new Rectangle(leftX, offsetBase + relY, contentW, bannerH);
                    _alertTextW = textW;
                }
                relY += bannerH + Theme.S(12);
            }

            // 0.5 Action buttons row (horizontal wrap, immediately discoverable above Specs)
            if (_model.Actions != null && _model.Actions.Count > 0)
            {
                int btnH = Theme.S(28);
                int btnGapX = Theme.S(8);
                int btnGapY = Theme.S(6);
                int curX = leftX;
                for (int i = 0; i < _model.Actions.Count; i++)
                {
                    InspectorAction act = _model.Actions[i];
                    string label = act != null && !string.IsNullOrEmpty(act.Label) ? act.Label : "操作";
                    IconKind icon = act != null ? act.Icon : IconKind.None;
                    int labelW = MeasureSingleLineWidth(label, Theme.FontSmall);
                    int iconSpace = icon != IconKind.None ? Theme.S(18) : 0;
                    int bw = Math.Min(contentW, Theme.S(20) + iconSpace + labelW);
                    if (curX > leftX && curX + bw > leftX + contentW)
                    {
                        curX = leftX;
                        relY += btnH + btnGapY;
                    }
                    var btnRect = new Rectangle(curX, offsetBase + relY, bw, btnH);
                    if (populateRects)
                    {
                        _actionTargets.Add(new ActionHitTarget
                        {
                            Bounds = btnRect,
                            Label = label,
                            Icon = icon,
                            Callback = act != null ? act.Callback : null,
                            IsPrimary = act != null && act.IsPrimary,
                            Index = i,
                            VisibleInViewport = _viewport.IntersectsWith(btnRect)
                        });
                    }
                    curX += bw + btnGapX;
                }
                relY += btnH + Theme.S(12);
            }

            // 1. Key-value specs
            if (populateRects) _specsStartY = offsetBase + relY;
            if (_model.Specs.Count > 0)
            {
                int rowH = Theme.S(24);
                for (int i = 0; i < _model.Specs.Count; i++)
                {
                    relY += rowH + Theme.S(2);
                    if (i < _model.Specs.Count - 1) relY += Theme.S(4);
                }
                relY += Theme.S(12);
            }

            // 2. Copyable monospace blocks
            for (int i = 0; i < _model.Blocks.Count; i++)
            {
                InspectorCopyBlock block = _model.Blocks[i];
                int labelY = offsetBase + relY;
                bool canCopy = !string.IsNullOrEmpty(block.Content) && block.Content != "—" && block.Content != "不可用";
                Rectangle btnRect = Rectangle.Empty;
                if (canCopy)
                {
                    bool isCopied = _copiedIdx == i;
                    int bw = Theme.S(isCopied ? 62 : 52);
                    int bh = Theme.S(20);
                    btnRect = new Rectangle(leftX + contentW - bw, labelY - 1, bw, bh);
                }

                relY += Theme.S(22);
                string content = string.IsNullOrEmpty(block.Content) ? "—" : block.Content;
                Font cFont = block.IsMono ? Theme.FontMonoMicro : Theme.FontSmall;
                int boxPad = Theme.S(10);
                int boxInnerW = Math.Max(Theme.S(40), contentW - boxPad * 2);
                string wrapped = WrapBlockText(content, cFont, boxInnerW);
                Size textSize = TextRenderer.MeasureText(wrapped, cFont, new Size(boxInnerW, 2000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int boxH = Math.Max(Theme.S(32), textSize.Height + Theme.S(16));
                var boxRect = new Rectangle(leftX, offsetBase + relY, contentW, boxH);

                if (populateRects)
                {
                    _blockLayouts.Add(new BlockLayout
                    {
                        LabelY = labelY,
                        ButtonRect = btnRect,
                        CanCopy = canCopy,
                        BoxRect = boxRect,
                        BoxInnerW = boxInnerW,
                        WrappedContent = wrapped
                    });
                    if (canCopy)
                    {
                        _copyTargets.Add(new CopyHitTarget
                        {
                            Bounds = btnRect,
                            Label = string.IsNullOrEmpty(block.Label) ? "内容" : block.Label,
                            Text = block.Content,
                            Index = i,
                            VisibleInViewport = _viewport.IntersectsWith(btnRect)
                        });
                    }
                }

                relY += boxH + Theme.S(12);
            }

            // 3. Process network endpoints
            if (_model.Endpoints != null && _model.Endpoints.Count > 0)
            {
                if (populateRects) _endpointsHeaderY = offsetBase + relY;
                relY += Theme.S(22);

                for (int i = 0; i < _model.Endpoints.Count; i++)
                {
                    InspectorEndpoint ep = _model.Endpoints[i];
                    bool hasRemote = !string.IsNullOrEmpty(ep.Remote) && ep.Remote != "—";
                    int cardH = Theme.S(hasRemote ? 56 : 38);
                    if (populateRects)
                    {
                        _endpointLayouts.Add(new EndpointLayout
                        {
                            CardRect = new Rectangle(leftX, offsetBase + relY, contentW, cardH),
                            HasRemote = hasRemote
                        });
                    }
                    relY += cardH + Theme.S(8);
                }
            }

            return relY + Theme.S(8);
        }

        private void CopyBlockByIndex(int blockIndex)
        {
            if (_model == null || blockIndex < 0 || blockIndex >= _model.Blocks.Count) return;
            InspectorCopyBlock block = _model.Blocks[blockIndex];
            string text = block.Content;
            if (string.IsNullOrEmpty(text) || text == "—" || text == "不可用") return;
            try
            {
                Clipboard.SetText(text);
                _copiedIdx = blockIndex;
                _copyCheckProgress.Snap(0f);
                _copyCheckProgress.Target = 1f;
                _copiedTimer.Stop();
                _copiedTimer.Start();
                RecalculateLayout();
                AnimationScheduler.Wake();
                Invalidate();
                string label = string.IsNullOrEmpty(block.Label) ? "内容" : block.Label;
                if (CopiedFeedback != null) CopiedFeedback(this, label);
            }
            catch (Exception) { }
        }

        private void InvokeActionSafe(int actionIndex, Action capturedCallback)
        {
            if (IsDisposed) return;
            Action cb = null;
            if (_model != null && _model.Actions != null && actionIndex >= 0 && actionIndex < _model.Actions.Count)
            {
                InspectorAction act = _model.Actions[actionIndex];
                if (act != null) cb = act.Callback;
            }
            if (cb == null) cb = capturedCallback;
            if (cb != null)
            {
                try { cb(); } catch (Exception) { }
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RecalculateLayout();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hoveredActionIdx = -1;
                _pressedActionIdx = -1;
                _pressAnimActionIdx = -1;
                _hoveredCopyIdx = -1;
                _pressedCopyIdx = -1;
                _pressAnimCopyIdx = -1;
                _closeHovered = false;
                _closePressed = false;
                _actionPressScale.Snap(1f);
                _copyPressScale.Snap(1f);
                _closePressScale.Snap(1f);
            }
            else
            {
                if (!_copyCheckProgress.IsSettled || _contentEnter.IsActive)
                {
                    AnimationScheduler.Wake();
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll.HandleMouseWheel(e.Delta, Theme.S(36)))
            {
                ApplyScrollOffset();
                Invalidate(_viewport);
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Rectangle track = _scroll.GetTrackBounds(_viewport);
            if (_scroll.HandleMouseDown(e.Location, track))
            {
                ApplyScrollOffset();
                Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (_showCloseButton && !_closeBounds.IsEmpty && _closeBounds.Contains(e.Location))
                {
                    _closePressed = true;
                    _closePressScale.Snap(0.95f);
                    Invalidate(_closeBounds);
                    return;
                }
                if (_viewport.Contains(e.Location))
                {
                    for (int i = 0; i < _actionTargets.Count; i++)
                    {
                        if (_actionTargets[i].VisibleInViewport && _actionTargets[i].Bounds.Contains(e.Location))
                        {
                            _pressedActionIdx = _actionTargets[i].Index;
                            _pressAnimActionIdx = _actionTargets[i].Index;
                            _actionPressScale.Snap(0.96f);
                            Invalidate(_actionTargets[i].Bounds);
                            return;
                        }
                    }
                    for (int i = 0; i < _copyTargets.Count; i++)
                    {
                        if (_copyTargets[i].VisibleInViewport && _copyTargets[i].Bounds.Contains(e.Location))
                        {
                            _pressedCopyIdx = _copyTargets[i].Index;
                            _pressAnimCopyIdx = _copyTargets[i].Index;
                            _copyPressScale.Snap(0.96f);
                            Invalidate(_copyTargets[i].Bounds);
                            return;
                        }
                    }
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle track = _scroll.GetTrackBounds(_viewport);
            if (_scroll.HandleMouseMove(e.Location, track))
            {
                ApplyScrollOffset();
                Invalidate();
            }
            if (_scroll.IsDragging) return;

            bool overClose = _showCloseButton && !_closeBounds.IsEmpty && _closeBounds.Contains(e.Location);
            int hitAction = -1;
            int hitCopy = -1;
            if (!overClose && _viewport.Contains(e.Location))
            {
                for (int i = 0; i < _actionTargets.Count; i++)
                {
                    if (_actionTargets[i].VisibleInViewport && _actionTargets[i].Bounds.Contains(e.Location))
                    {
                        hitAction = _actionTargets[i].Index;
                        break;
                    }
                }
                if (hitAction < 0)
                {
                    for (int i = 0; i < _copyTargets.Count; i++)
                    {
                        if (_copyTargets[i].VisibleInViewport && _copyTargets[i].Bounds.Contains(e.Location))
                        {
                            hitCopy = _copyTargets[i].Index;
                            break;
                        }
                    }
                }
            }

            if (_closePressed)
            {
                float targetCloseScale = overClose ? 0.95f : 1f;
                if (Math.Abs(_closePressScale.Target - targetCloseScale) > 0.001f)
                {
                    _closePressScale.Target = targetCloseScale;
                    AnimationScheduler.Wake();
                }
            }

            if (_pressedActionIdx >= 0)
            {
                float targetActionScale = (hitAction == _pressedActionIdx) ? 0.96f : 1f;
                if (Math.Abs(_actionPressScale.Target - targetActionScale) > 0.001f)
                {
                    _actionPressScale.Target = targetActionScale;
                    AnimationScheduler.Wake();
                }
            }

            if (_pressedCopyIdx >= 0)
            {
                float targetCopyScale = (hitCopy == _pressedCopyIdx) ? 0.96f : 1f;
                if (Math.Abs(_copyPressScale.Target - targetCopyScale) > 0.001f)
                {
                    _copyPressScale.Target = targetCopyScale;
                    AnimationScheduler.Wake();
                }
            }

            if (hitAction != _hoveredActionIdx || hitCopy != _hoveredCopyIdx || overClose != _closeHovered)
            {
                _hoveredActionIdx = hitAction;
                _hoveredCopyIdx = hitCopy;
                _closeHovered = overClose;
                Cursor = (hitAction >= 0 || hitCopy >= 0 || overClose) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_scroll.HandleMouseUp()) Invalidate();

            if (_closePressed)
            {
                bool shouldClose = e.Button == MouseButtons.Left && _showCloseButton && !_closeBounds.IsEmpty && _closeBounds.Contains(e.Location);
                _closePressed = false;
                _closePressScale.Target = 1f;
                AnimationScheduler.Wake();
                if (!_closeBounds.IsEmpty) Invalidate(_closeBounds);
                if (shouldClose && CloseRequested != null)
                {
                    CloseRequested(this, EventArgs.Empty);
                }
                base.OnMouseUp(e);
                return;
            }

            if (_pressedActionIdx >= 0)
            {
                int pressedIdx = _pressedActionIdx;
                _pressedActionIdx = -1;
                _actionPressScale.Target = 1f;
                AnimationScheduler.Wake();

                ActionHitTarget hitTarget = null;
                if (e.Button == MouseButtons.Left && _viewport.Contains(e.Location))
                {
                    for (int i = 0; i < _actionTargets.Count; i++)
                    {
                        if (_actionTargets[i].Index == pressedIdx && _actionTargets[i].VisibleInViewport && _actionTargets[i].Bounds.Contains(e.Location))
                        {
                            hitTarget = _actionTargets[i];
                            break;
                        }
                    }
                }

                Invalidate();
                if (hitTarget != null)
                {
                    InvokeActionSafe(hitTarget.Index, hitTarget.Callback);
                }
                base.OnMouseUp(e);
                return;
            }

            if (_pressedCopyIdx >= 0)
            {
                int pressedIdx = _pressedCopyIdx;
                _pressedCopyIdx = -1;
                _copyPressScale.Target = 1f;
                AnimationScheduler.Wake();

                bool releasedInside = false;
                if (e.Button == MouseButtons.Left && _viewport.Contains(e.Location))
                {
                    for (int i = 0; i < _copyTargets.Count; i++)
                    {
                        if (_copyTargets[i].Index == pressedIdx && _copyTargets[i].VisibleInViewport && _copyTargets[i].Bounds.Contains(e.Location))
                        {
                            releasedInside = true;
                            break;
                        }
                    }
                }

                if (releasedInside)
                {
                    CopyBlockByIndex(pressedIdx);
                }
                else
                {
                    Invalidate();
                }
            }

            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            bool changed = _scroll.HandleMouseLeave();
            if (_closePressed)
            {
                _closePressed = false;
                _closePressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_pressedActionIdx >= 0)
            {
                _pressedActionIdx = -1;
                _actionPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_pressedCopyIdx >= 0)
            {
                _pressedCopyIdx = -1;
                _copyPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_hoveredActionIdx != -1 || _hoveredCopyIdx != -1 || _closeHovered)
            {
                _hoveredActionIdx = -1;
                _hoveredCopyIdx = -1;
                _closeHovered = false;
                changed = true;
            }
            Cursor = Cursors.Default;
            if (changed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            bool changed = false;
            if (_closePressed)
            {
                _closePressed = false;
                _closePressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_pressedActionIdx >= 0)
            {
                _pressedActionIdx = -1;
                _actionPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (_pressedCopyIdx >= 0)
            {
                _pressedCopyIdx = -1;
                _copyPressScale.Target = 1f;
                AnimationScheduler.Wake();
                changed = true;
            }
            if (changed) Invalidate();
            base.OnMouseCaptureChanged(e);
        }

        private void InvokeFromAccessibility(Action action)
        {
            if (IsDisposed || action == null) return;
            if (InvokeRequired)
            {
                try { Invoke(action); } catch (Exception) { }
            }
            else
            {
                action();
            }
        }

        private void TriggerCloseFromAccessibility()
        {
            InvokeFromAccessibility(delegate
            {
                if (CloseRequested != null) CloseRequested(this, EventArgs.Empty);
            });
        }

        private void TriggerActionFromAccessibility(int actionIndex, Action capturedCallback)
        {
            InvokeFromAccessibility(delegate { InvokeActionSafe(actionIndex, capturedCallback); });
        }

        private void TriggerCopyFromAccessibility(int blockIndex)
        {
            InvokeFromAccessibility(delegate { CopyBlockByIndex(blockIndex); });
        }

        private void CopyBlockSafe(int blockIndex, string capturedText, string capturedLabel)
        {
            if (IsDisposed) return;
            if (_model != null && blockIndex >= 0 && blockIndex < _model.Blocks.Count)
            {
                CopyBlockByIndex(blockIndex);
                return;
            }
            if (!string.IsNullOrEmpty(capturedText) && capturedText != "—" && capturedText != "不可用")
            {
                try
                {
                    Clipboard.SetText(capturedText);
                    string label = string.IsNullOrEmpty(capturedLabel) ? "内容" : capturedLabel;
                    if (CopiedFeedback != null) CopiedFeedback(this, label);
                }
                catch (Exception) { }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_uiaRoot != null && _uiaRoot.TryHandleWmGetObject(ref m)) return;
            base.WndProc(ref m);
        }

        private List<UiaVirtualNode> BuildUiaNodes()
        {
            var nodes = new List<UiaVirtualNode>();
            if (IsDisposed) return nodes;

            Rectangle client = ClientRectangle;
            if (_showCloseButton && !_closeBounds.IsEmpty)
            {
                Rectangle closeBounds = _closeBounds;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "close",
                    Name = "关闭详情面板",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = closeBounds,
                    IsSelected = false,
                    IsOffscreen = !client.IntersectsWith(closeBounds),
                    InvokeAction = delegate
                    {
                        if (!IsDisposed && CloseRequested != null) CloseRequested(this, EventArgs.Empty);
                    }
                });
            }

            Rectangle viewport = _viewport;
            for (int i = 0; i < _actionTargets.Count; i++)
            {
                ActionHitTarget target = _actionTargets[i];
                int actionIndex = target.Index;
                Action capturedCb = target.Callback;
                Rectangle bounds = target.VisibleInViewport ? Rectangle.Intersect(viewport, target.Bounds) : target.Bounds;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "action:" + actionIndex,
                    Name = target.Label ?? "",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = bounds,
                    IsSelected = false,
                    IsOffscreen = !target.VisibleInViewport || bounds.IsEmpty,
                    InvokeAction = delegate { InvokeActionSafe(actionIndex, capturedCb); }
                });
            }

            for (int i = 0; i < _copyTargets.Count; i++)
            {
                CopyHitTarget target = _copyTargets[i];
                int blockIndex = target.Index;
                string capturedText = target.Text;
                string capturedLabel = target.Label;
                Rectangle bounds = target.VisibleInViewport ? Rectangle.Intersect(viewport, target.Bounds) : target.Bounds;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "copy:" + blockIndex,
                    Name = "复制 " + target.Label,
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = bounds,
                    IsSelected = false,
                    IsOffscreen = !target.VisibleInViewport || bounds.IsEmpty,
                    InvokeAction = delegate { CopyBlockSafe(blockIndex, capturedText, capturedLabel); }
                });
            }

            return nodes;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new InspectorAccessibleObject(this);
        }

        private sealed class InspectorAccessibleObject : ControlAccessibleObject
        {
            private readonly InspectorPanelControl _owner;

            public InspectorAccessibleObject(InspectorPanelControl owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Grouping; }
            }

            public override string Name
            {
                get { return "详情面板"; }
            }

            public override string Value
            {
                get { return _owner._model != null ? (_owner._model.HeaderTitle ?? "") : ""; }
            }

            private bool HasCloseButton()
            {
                Rectangle closeBounds = _owner._closeBounds;
                return _owner._showCloseButton && !closeBounds.IsEmpty;
            }

            public override int GetChildCount()
            {
                if (_owner.IsDisposed) return 0;
                return (HasCloseButton() ? 1 : 0) + _owner._actionTargets.Count + _owner._copyTargets.Count;
            }

            public override AccessibleObject GetChild(int index)
            {
                int total = GetChildCount();
                if (index < 0 || index >= total) return null;
                int offset = 0;
                if (HasCloseButton())
                {
                    if (index == 0)
                        return new InspectorButtonAccessibleObject(this, _owner, 0, -1, index);
                    offset = 1;
                }
                int actionCount = _owner._actionTargets.Count;
                if (index < offset + actionCount)
                {
                    return new InspectorButtonAccessibleObject(this, _owner, 1, index - offset, index);
                }
                int copyListIdx = index - offset - actionCount;
                return new InspectorButtonAccessibleObject(this, _owner, 2, copyListIdx, index);
            }

            public override AccessibleObject HitTest(int x, int y)
            {
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return base.HitTest(x, y);
                Point pt = _owner.PointToClient(new Point(x, y));
                bool hasClose = HasCloseButton();
                Rectangle closeBounds = _owner._closeBounds;
                if (hasClose && closeBounds.Contains(pt))
                    return GetChild(0);
                int offset = hasClose ? 1 : 0;
                Rectangle viewport = _owner._viewport;
                if (viewport.Contains(pt))
                {
                    for (int i = 0; i < _owner._actionTargets.Count; i++)
                    {
                        if (_owner._actionTargets[i].VisibleInViewport && _owner._actionTargets[i].Bounds.Contains(pt))
                            return GetChild(offset + i);
                    }
                    int copyOffset = offset + _owner._actionTargets.Count;
                    for (int i = 0; i < _owner._copyTargets.Count; i++)
                    {
                        if (_owner._copyTargets[i].VisibleInViewport && _owner._copyTargets[i].Bounds.Contains(pt))
                            return GetChild(copyOffset + i);
                    }
                }
                return base.HitTest(x, y);
            }
        }

        private sealed class InspectorButtonAccessibleObject : AccessibleObject
        {
            private readonly InspectorAccessibleObject _parent;
            private readonly InspectorPanelControl _owner;
            private readonly int _kind; // 0 = close, 1 = action, 2 = copy
            private readonly int _targetListIdx;
            private readonly int _childIndex;

            public InspectorButtonAccessibleObject(InspectorAccessibleObject parent, InspectorPanelControl owner, int kind, int targetListIdx, int childIndex)
            {
                _parent = parent;
                _owner = owner;
                _kind = kind;
                _targetListIdx = targetListIdx;
                _childIndex = childIndex;
            }

            public override AccessibleObject Parent
            {
                get { return _parent; }
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.PushButton; }
            }

            public override string Name
            {
                get
                {
                    if (_kind == 0) return "关闭详情面板";
                    if (_kind == 1)
                    {
                        if (_targetListIdx >= 0 && _targetListIdx < _owner._actionTargets.Count)
                            return _owner._actionTargets[_targetListIdx].Label ?? "";
                        return "操作";
                    }
                    if (_targetListIdx >= 0 && _targetListIdx < _owner._copyTargets.Count)
                        return "复制 " + _owner._copyTargets[_targetListIdx].Label;
                    return "复制";
                }
            }

            public override string DefaultAction
            {
                get { return "按下"; }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated) return Rectangle.Empty;
                    if (_kind == 0)
                    {
                        Rectangle closeBounds = _owner._closeBounds;
                        return closeBounds.IsEmpty ? Rectangle.Empty : _owner.RectangleToScreen(closeBounds);
                    }
                    if (_kind == 1)
                    {
                        if (_targetListIdx >= 0 && _targetListIdx < _owner._actionTargets.Count)
                        {
                            ActionHitTarget t = _owner._actionTargets[_targetListIdx];
                            Rectangle viewport = _owner._viewport;
                            Rectangle r = t.VisibleInViewport ? Rectangle.Intersect(viewport, t.Bounds) : t.Bounds;
                            return r.IsEmpty ? Rectangle.Empty : _owner.RectangleToScreen(r);
                        }
                        return Rectangle.Empty;
                    }
                    if (_targetListIdx >= 0 && _targetListIdx < _owner._copyTargets.Count)
                    {
                        CopyHitTarget t = _owner._copyTargets[_targetListIdx];
                        Rectangle viewport = _owner._viewport;
                        Rectangle r = t.VisibleInViewport ? Rectangle.Intersect(viewport, t.Bounds) : t.Bounds;
                        return r.IsEmpty ? Rectangle.Empty : _owner.RectangleToScreen(r);
                    }
                    return Rectangle.Empty;
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates st = AccessibleStates.Focusable;
                    if (_kind == 1 && _targetListIdx >= 0 && _targetListIdx < _owner._actionTargets.Count && !_owner._actionTargets[_targetListIdx].VisibleInViewport)
                    {
                        st |= AccessibleStates.Offscreen;
                    }
                    else if (_kind == 2 && _targetListIdx >= 0 && _targetListIdx < _owner._copyTargets.Count && !_owner._copyTargets[_targetListIdx].VisibleInViewport)
                    {
                        st |= AccessibleStates.Offscreen;
                    }
                    return st;
                }
            }

            public override void DoDefaultAction()
            {
                if (_kind == 0)
                {
                    _owner.TriggerCloseFromAccessibility();
                }
                else if (_kind == 1 && _targetListIdx >= 0 && _targetListIdx < _owner._actionTargets.Count)
                {
                    ActionHitTarget t = _owner._actionTargets[_targetListIdx];
                    _owner.TriggerActionFromAccessibility(t.Index, t.Callback);
                }
                else if (_kind == 2 && _targetListIdx >= 0 && _targetListIdx < _owner._copyTargets.Count)
                {
                    _owner.TriggerCopyFromAccessibility(_owner._copyTargets[_targetListIdx].Index);
                }
            }

            public override AccessibleObject Navigate(AccessibleNavigation navdir)
            {
                int total = _parent.GetChildCount();
                if (navdir == AccessibleNavigation.Next && _childIndex + 1 < total)
                    return _parent.GetChild(_childIndex + 1);
                if (navdir == AccessibleNavigation.Previous && _childIndex - 1 >= 0)
                    return _parent.GetChild(_childIndex - 1);
                return null;
            }
        }

        private static Color FadeGdi(Color color, float alpha)
        {
            return alpha >= 0.999f ? color : Theme.WithAlpha(color, (int)Math.Round(color.A * alpha));
        }

        private static Color FadeText(Color surface, Color ink, float alpha)
        {
            return alpha >= 0.999f ? ink : Theme.LerpColor(surface, ink, alpha);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Kora creative v9: chamfer corners show the parent canvas, not the card color
            using (var cornerBg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(cornerBg, ClientRectangle);
            LatticeChrome.DrawLatticeCard(g, ClientRectangle, Theme.CardSurface, Theme.Hairline,
                null, Theme.Accent, false, true, 4f);

            int pad = Theme.S(16);
            if (IsModelEmpty())
            {
                string title = _model != null && !string.IsNullOrEmpty(_model.EmptyTitle) ? _model.EmptyTitle : "详情";
                string body = _model != null && !string.IsNullOrEmpty(_model.EmptyBody) ? _model.EmptyBody : "选择左侧条目以查看详情。";
                TextRenderer.DrawText(g, title, Theme.FontSection, new Rectangle(pad, Theme.S(14), Math.Max(Theme.S(40), Width - pad * 2), Theme.S(24)),
                    Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                using (var pen = new Pen(Theme.Hairline, 1f))
                {
                    g.DrawLine(pen, pad, Theme.S(46), Width - pad, Theme.S(46));
                }
                TextRenderer.DrawText(g, body, Theme.FontBody, new Rectangle(pad, Theme.S(60), Math.Max(Theme.S(40), Width - pad * 2), Math.Max(Theme.S(20), Height - Theme.S(76))),
                    Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                // Kora creative v9: empty inspector shows a viewfinder waiting for a target
                int bodyH = TextRenderer.MeasureText(body, Theme.FontBody, new Size(Math.Max(Theme.S(40), Width - pad * 2), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;
                int vfS = Theme.S(56);
                int vfY = Theme.S(60) + bodyH + Theme.S(28);
                if (Height - vfY > vfS + Theme.S(34) && Width > vfS + pad * 2)
                {
                    int vfX = (Width - vfS) / 2;
                    int arm = Theme.S(12);
                    int r = vfX + vfS, b = vfY + vfS, cx = vfX + vfS / 2, cy = vfY + vfS / 2, ch = Theme.S(6);
                    using (var vp = new Pen(Theme.TextMuted, Theme.Sf(1.5f))) // Kora creative v9: viewfinder readable on both themes
                    {
                        g.DrawLines(vp, new[] { new Point(vfX, vfY + arm), new Point(vfX, vfY), new Point(vfX + arm, vfY) });
                        g.DrawLines(vp, new[] { new Point(r - arm, vfY), new Point(r, vfY), new Point(r, vfY + arm) });
                        g.DrawLines(vp, new[] { new Point(vfX, b - arm), new Point(vfX, b), new Point(vfX + arm, b) });
                        g.DrawLines(vp, new[] { new Point(r - arm, b), new Point(r, b), new Point(r, b - arm) });
                        g.DrawLine(vp, cx - ch, cy, cx + ch, cy);
                        g.DrawLine(vp, cx, cy - ch, cx, cy + ch);
                    }
                    TextRenderer.DrawText(g, "未选中", Theme.FontMonoMicro, new Rectangle(pad, b + Theme.S(10), Width - pad * 2, Theme.S(16)),
                        Theme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }
                return;
            }

            float enter = Math.Max(0f, Math.Min(1f, _contentEnter.Value));
            int slideDx = enter >= 0.999f ? 0 : (int)Math.Round((1f - enter) * Theme.Sf(10f));

            // Fixed header bar inside inspector
            int headerBottom = Theme.S(58);
            int rightAnchor = Width - pad;
            if (_showCloseButton && !_closeBounds.IsEmpty)
            {
                int cs = _closeBounds.Width;
                float closeScale = _closePressScale.Value;
                GraphicsState closeState = g.Save();
                try
                {
                    if (Math.Abs(closeScale - 1f) > 0.0005f)
                    {
                        float ccx = _closeBounds.X + _closeBounds.Width * 0.5f;
                        float ccy = _closeBounds.Y + _closeBounds.Height * 0.5f;
                        g.TranslateTransform(ccx, ccy);
                        g.ScaleTransform(closeScale, closeScale);
                        g.TranslateTransform(-ccx, -ccy);
                    }
                    using (GraphicsPath cp = KoraChrome.Chamfer(_closeBounds, Theme.Sf(6f)))
                    using (var cBrush = new SolidBrush(_closePressed ? Theme.Picked : (_closeHovered ? Theme.RaisedHover : Theme.Well)))
                    {
                        g.FillPath(cBrush, cp);
                    }
                    float ci = Theme.Sf(11f);
                    Icons.Draw(g, IconKind.Close,
                        new RectangleF(_closeBounds.X + (cs - ci) * 0.5f, _closeBounds.Y + (cs - ci) * 0.5f, ci, ci),
                        (_closeHovered || _closePressed) ? Theme.TextPrimary : Theme.TextMuted, Theme.Sf(1.4f));
                }
                finally
                {
                    g.Restore(closeState);
                }
                rightAnchor = _closeBounds.Left - Theme.S(8);
            }

            GraphicsState hdrState = g.Save();
            try
            {
                g.SetClip(new Rectangle(pad, 0, Math.Max(1, rightAnchor - pad), Theme.S(35)), CombineMode.Intersect);
                float hdrIconS = Theme.Sf(16f);
                Icons.Draw(g, _model.HeaderIcon, new RectangleF(pad + slideDx, Theme.Sf(16f), hdrIconS, hdrIconS),
                    FadeGdi(Theme.Accent, enter), Theme.Sf(1.4f));

                int badgeW = 0;
                if (!string.IsNullOrEmpty(_model.BadgeText))
                {
                    badgeW = TextRenderer.MeasureText(_model.BadgeText, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(16);
                    var badgeRect = new RectangleF(rightAnchor - badgeW + slideDx, Theme.Sf(14f), badgeW, Theme.Sf(20f));
                    Theme.DrawBadge(g, badgeRect, _model.BadgeText, Theme.FontMicro,
                        FadeGdi(_model.BadgeFill, enter), FadeGdi(_model.BadgeBorder, enter),
                        FadeText(Theme.CardSurface, _model.BadgeInk, enter));
                }

                int titleX = Theme.S(38);
                int titleRight = rightAnchor - (badgeW > 0 ? badgeW + Theme.S(8) : 0);
                int titleW = Math.Max(Theme.S(40), titleRight - titleX);
                TextRenderer.DrawText(g, _model.HeaderTitle ?? "", Theme.FontSection,
                    new Rectangle(titleX + slideDx, Theme.S(12), titleW, Theme.S(22)),
                    FadeText(Theme.CardSurface, Theme.TextPrimary, enter),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
            finally
            {
                g.Restore(hdrState);
            }

            if (!string.IsNullOrEmpty(_model.HeaderSubtitle))
            {
                int titleX = Theme.S(38);
                GraphicsState subState = g.Save();
                try
                {
                    g.SetClip(new Rectangle(titleX, Theme.S(35), Math.Max(1, Width - titleX - pad), Theme.S(18)), CombineMode.Intersect);
                    TextRenderer.DrawText(g, _model.HeaderSubtitle, Theme.FontMonoMicro,
                        new Rectangle(titleX + slideDx, Theme.S(35), Math.Max(Theme.S(40), Width - titleX - pad), Theme.S(16)),
                        FadeText(Theme.CardSurface, Theme.TextMuted, enter),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }
                finally
                {
                    g.Restore(subState);
                }
            }

            using (var sepPen = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sepPen, pad, headerBottom, Width - pad, headerBottom);
            }
            // Kora creative v9: short accent segment marks the inspector header like a file tab
            int accW = (int)Math.Round(Theme.S(44) * enter);
            if (accW > 0)
                using (var accB = new SolidBrush(Theme.IsDark ? Color.FromArgb(204, 255, 0) : Color.FromArgb(106, 138, 12)))
                    g.FillRectangle(accB, pad, headerBottom - 1, accW, Theme.S(2));

            // Scrollable body (pure read-only render from precomputed RecalculateLayout state)
            Rectangle viewport = _viewport;
            if (viewport.Height <= 0) return;

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(viewport, CombineMode.Intersect);

                int contentW = _layoutContentWidth > 0 ? _layoutContentWidth : Math.Max(Theme.S(80), Width - Theme.S(32));
                int leftX = pad + slideDx;

                // 0. Amber diagnostic callout banner
                if (!string.IsNullOrEmpty(_model.AlertText) && !_alertRect.IsEmpty)
                {
                    var drawAlert = new Rectangle(_alertRect.X + slideDx, _alertRect.Y, _alertRect.Width, _alertRect.Height);
                    using (GraphicsPath ap = KoraChrome.Chamfer(drawAlert, Theme.Sf(6f)))
                    using (var ab = new SolidBrush(FadeGdi(Theme.AmberFill, enter)))
                    using (var aPen = new Pen(FadeGdi(Theme.AmberBorder, enter), 1f))
                    {
                        g.FillPath(ab, ap);
                        g.DrawPath(aPen, ap);
                    }
                    float alertIconS = Theme.Sf(14f);
                    Icons.Draw(g, IconKind.Alert,
                        new RectangleF(drawAlert.X + Theme.Sf(10f), drawAlert.Y + Theme.Sf(9f), alertIconS, alertIconS),
                        FadeGdi(Theme.Amber, enter), Theme.Sf(1.45f));

                    int textW = _alertTextW > 0 ? _alertTextW : Math.Max(Theme.S(40), drawAlert.Width - Theme.S(40));
                    TextRenderer.DrawText(g, _model.AlertText, Theme.FontSmall,
                        new Rectangle(drawAlert.X + Theme.S(30), drawAlert.Y + Theme.S(8), textW, Math.Max(Theme.S(16), drawAlert.Height - Theme.S(16))),
                        FadeText(Theme.CardSurface, Theme.TextPrimary, enter),
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                // 0.5 Action buttons row (crisp 6px pure-flat buttons)
                if (_actionTargets.Count > 0)
                {
                    for (int i = 0; i < _actionTargets.Count; i++)
                    {
                        ActionHitTarget target = _actionTargets[i];
                        var btnRect = new Rectangle(target.Bounds.X + slideDx, target.Bounds.Y, target.Bounds.Width, target.Bounds.Height);
                        if (btnRect.Bottom < viewport.Top || btnRect.Top > viewport.Bottom) continue;

                        bool isHover = _hoveredActionIdx == target.Index;
                        bool isPressed = _pressedActionIdx == target.Index;
                        Color fill;
                        Color border;
                        Color textInk;
                        Color iconInk;
                        if (target.IsPrimary)
                        {
                            fill = isPressed
                                ? Theme.LerpColor(Theme.Accent, Color.Black, 0.18f)
                                : (isHover ? Theme.LerpColor(Theme.Accent, Color.Black, 0.08f) : Theme.Accent);
                            border = Color.Transparent;
                            Color onAccent = Theme.IsDark ? Theme.OnLime : Color.White;
                            textInk = onAccent;
                            iconInk = onAccent;
                        }
                        else
                        {
                            fill = isPressed ? Theme.Picked : (isHover ? Theme.RaisedHover : Theme.CardSurface);
                            border = Theme.HairlineStrong;
                            textInk = Theme.TextPrimary;
                            iconInk = isHover ? Theme.Accent : Theme.TextSecondary;
                        }

                        Color drawFill = enter >= 0.999f ? fill : Theme.LerpColor(Theme.CardSurface, fill, enter);
                        float btnScale = (target.Index == _pressAnimActionIdx) ? _actionPressScale.Value : 1f;
                        GraphicsState actBtnState = g.Save();
                        try
                        {
                            if (Math.Abs(btnScale - 1f) > 0.0005f)
                            {
                                float acx = btnRect.X + btnRect.Width * 0.5f;
                                float acy = btnRect.Y + btnRect.Height * 0.5f;
                                g.TranslateTransform(acx, acy);
                                g.ScaleTransform(btnScale, btnScale);
                                g.TranslateTransform(-acx, -acy);
                            }

                            var rectF = new RectangleF(btnRect.X, btnRect.Y, btnRect.Width - 1f, btnRect.Height - 1f);
                            using (GraphicsPath bp = KoraChrome.Chamfer(rectF, Theme.Sf(6f)))
                            using (var bb = new SolidBrush(drawFill))
                            {
                                g.FillPath(bb, bp);
                                if (border.A > 0)
                                {
                                    using (var bPen = new Pen(FadeGdi(border, enter), 1f))
                                    {
                                        g.DrawPath(bPen, bp);
                                    }
                                }
                            }

                            int textStartX = btnRect.X + Theme.S(10);
                            if (target.Icon != IconKind.None)
                            {
                                float actIconS = Theme.Sf(13f);
                                Icons.Draw(g, target.Icon,
                                    new RectangleF(btnRect.X + Theme.Sf(9f), btnRect.Y + (btnRect.Height - actIconS) * 0.5f, actIconS, actIconS),
                                    FadeGdi(iconInk, enter), Theme.Sf(1.4f));
                                textStartX = btnRect.X + Theme.S(27);
                            }

                            int labelAreaW = Math.Max(Theme.S(16), btnRect.Right - Theme.S(8) - textStartX);
                            TextRenderer.DrawText(g, target.Label ?? "", Theme.FontSmall,
                                new Rectangle(textStartX, btnRect.Y, labelAreaW, btnRect.Height),
                                FadeText(drawFill, textInk, enter),
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                        }
                        finally
                        {
                            g.Restore(actBtnState);
                        }
                    }
                }

                // 1. Key-value specs
                if (_model.Specs.Count > 0)
                {
                    int y = _specsStartY;
                    int labelColW = Theme.S(88);
                    int rowH = Theme.S(24);
                    using (var rowSep = new Pen(FadeGdi(Theme.Hairline, enter), 1f))
                    for (int i = 0; i < _model.Specs.Count; i++)
                    {
                        InspectorPair pair = _model.Specs[i];
                        if (i % 2 == 1) // Kora creative v9: ledger stripe on alternate spec rows
                            using (var zb = new SolidBrush(FadeGdi(Theme.WithAlpha(Theme.Well, 170), enter)))
                                g.FillRectangle(zb, leftX - Theme.S(6), y, contentW + Theme.S(12), rowH);
                        TextRenderer.DrawText(g, pair.Label, Theme.FontSmall, new Rectangle(leftX, y, labelColW, rowH),
                            FadeText(Theme.CardSurface, Theme.TextMuted, enter),
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                        Font vFont = pair.IsMono ? Theme.FontMonoSmall : Theme.FontBody;
                        Color vInk = pair.ValueColor.IsEmpty ? Theme.TextPrimary : pair.ValueColor;
                        TextRenderer.DrawText(g, pair.Value ?? "—", vFont, new Rectangle(leftX + labelColW + Theme.S(4), y, Math.Max(Theme.S(40), contentW - labelColW - Theme.S(4)), rowH),
                            FadeText(Theme.CardSurface, vInk, enter),
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                        y += rowH + Theme.S(2);
                        if (i < _model.Specs.Count - 1)
                        {
                            g.DrawLine(rowSep, leftX, y, leftX + contentW, y);
                            y += Theme.S(4);
                        }
                    }
                }

                // 2. Copyable monospace blocks
                int blockCount = Math.Min(_model.Blocks.Count, _blockLayouts.Count);
                for (int i = 0; i < blockCount; i++)
                {
                    InspectorCopyBlock block = _model.Blocks[i];
                    BlockLayout layout = _blockLayouts[i];

                    TextRenderer.DrawText(g, block.Label, Theme.FontSmall, new Rectangle(leftX, layout.LabelY, Math.Max(Theme.S(40), contentW - Theme.S(68)), Theme.S(18)),
                        FadeText(Theme.CardSurface, Theme.TextSecondary, enter),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    if (layout.CanCopy)
                    {
                        bool isCopied = _copiedIdx == i;
                        bool isHover = _hoveredCopyIdx == i;
                        string btnText = isCopied ? "已复制" : "复制";
                        var btnRect = new Rectangle(layout.ButtonRect.X + slideDx, layout.ButtonRect.Y, layout.ButtonRect.Width, layout.ButtonRect.Height);
                        int bh = btnRect.Height;

                        Color bFill = isCopied ? Theme.EmeraldFill : (isHover ? Theme.RaisedHover : Theme.Well);
                        Color bBorder = isCopied ? Theme.EmeraldBorder : (isHover ? Theme.HairlineStrong : Theme.Hairline);
                        Color bInk = isCopied ? Theme.Emerald : (isHover ? Theme.TextPrimary : Theme.TextMuted);

                        float btnScale = (i == _pressAnimCopyIdx) ? _copyPressScale.Value : 1f;
                        GraphicsState copyBtnState = g.Save();
                        try
                        {
                            if (Math.Abs(btnScale - 1f) > 0.0005f)
                            {
                                float bcx = btnRect.X + btnRect.Width * 0.5f;
                                float bcy = btnRect.Y + btnRect.Height * 0.5f;
                                g.TranslateTransform(bcx, bcy);
                                g.ScaleTransform(btnScale, btnScale);
                                g.TranslateTransform(-bcx, -bcy);
                            }

                            using (GraphicsPath bp = KoraChrome.Chamfer(btnRect, Theme.Sf(4f)))
                            using (var bb = new SolidBrush(FadeGdi(bFill, enter)))
                            using (var bPen = new Pen(FadeGdi(bBorder, enter), 1f))
                            {
                                g.FillPath(bb, bp);
                                g.DrawPath(bPen, bp);
                            }

                            float copyIconS = Theme.Sf(11f);
                            var iconRect = new RectangleF(btnRect.X + Theme.Sf(6f), btnRect.Y + (bh - copyIconS) * 0.5f, copyIconS, copyIconS);
                            if (isCopied)
                            {
                                float checkProgress = Math.Max(0f, Math.Min(1f, _copyCheckProgress.Value));
                                MotionPrimitives.DrawProgressiveCheck(g, iconRect, FadeGdi(bInk, enter), Theme.Sf(1.45f), checkProgress);
                            }
                            else
                            {
                                Icons.Draw(g, IconKind.Copy, iconRect, FadeGdi(bInk, enter), Theme.Sf(1.3f));
                            }

                            TextRenderer.DrawText(g, btnText, Theme.FontMicro,
                                new Rectangle(btnRect.X + Theme.S(19), btnRect.Y, Math.Max(Theme.S(12), btnRect.Width - Theme.S(22)), btnRect.Height),
                                FadeText(Theme.CardSurface, bInk, enter),
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                        }
                        finally
                        {
                            g.Restore(copyBtnState);
                        }
                    }

                    string content = string.IsNullOrEmpty(layout.WrappedContent)
                        ? (string.IsNullOrEmpty(block.Content) ? "—" : block.Content)
                        : layout.WrappedContent;
                    Font cFont = block.IsMono ? Theme.FontMonoMicro : Theme.FontSmall;
                    int boxPad = Theme.S(10);
                    var boxRect = new Rectangle(layout.BoxRect.X + slideDx, layout.BoxRect.Y, layout.BoxRect.Width, layout.BoxRect.Height);
                    Color drawBoxFill = enter >= 0.999f ? Theme.Well : Theme.LerpColor(Theme.CardSurface, Theme.Well, enter);

                    using (GraphicsPath kp = KoraChrome.Chamfer(boxRect, Theme.Sf(6f)))
                    using (var kb = new SolidBrush(drawBoxFill))
                    using (var kPen = new Pen(FadeGdi(Theme.Hairline, enter), 1f))
                    {
                        g.FillPath(kb, kp);
                        g.DrawPath(kPen, kp);
                    }
                    TextRenderer.DrawText(g, content, cFont,
                        new Rectangle(boxRect.X + boxPad, boxRect.Y + Theme.S(8), layout.BoxInnerW, Math.Max(Theme.S(16), boxRect.Height - Theme.S(16))),
                        FadeText(drawBoxFill, Theme.TextSecondary, enter),
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }

                // 3. Process network endpoints
                if (_model.Endpoints != null && _model.Endpoints.Count > 0 && _endpointLayouts.Count > 0)
                {
                    TextRenderer.DrawText(g, "网络端点 (" + _model.Endpoints.Count + ")", Theme.FontSmall,
                        new Rectangle(leftX, _endpointsHeaderY, contentW, Theme.S(18)),
                        FadeText(Theme.CardSurface, Theme.TextSecondary, enter),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                    int epCount = Math.Min(_model.Endpoints.Count, _endpointLayouts.Count);
                    Color drawEpFill = enter >= 0.999f ? Theme.Well : Theme.LerpColor(Theme.CardSurface, Theme.Well, enter);
                    for (int i = 0; i < epCount; i++)
                    {
                        InspectorEndpoint ep = _model.Endpoints[i];
                        EndpointLayout epLayout = _endpointLayouts[i];
                        var epRect = new Rectangle(epLayout.CardRect.X + slideDx, epLayout.CardRect.Y, epLayout.CardRect.Width, epLayout.CardRect.Height);

                        using (GraphicsPath epPath = KoraChrome.Chamfer(epRect, Theme.Sf(6f)))
                        using (var epBrush = new SolidBrush(drawEpFill))
                        using (var epPen = new Pen(FadeGdi(Theme.Hairline, enter), 1f))
                        {
                            g.FillPath(epBrush, epPath);
                            g.DrawPath(epPen, epPath);
                        }

                        var protoRect = new RectangleF(epRect.X + Theme.Sf(10f), epRect.Y + Theme.Sf(8f), Theme.Sf(44f), Theme.Sf(18f));
                        Theme.DrawBadge(g, protoRect, ep.Protocol, Theme.FontMonoMicro,
                            FadeGdi(Theme.Card, enter), FadeGdi(Theme.HairlineStrong, enter),
                            FadeText(drawEpFill, Theme.TextSecondary, enter));

                        Color sInk = Theme.TextMuted;
                        Color sFill = Theme.MutedFill;
                        Color sBorder = Theme.MutedBorder;
                        if (ep.State == "已建立")
                        {
                            sInk = Theme.Emerald;
                            sFill = Theme.EmeraldFill;
                            sBorder = Theme.EmeraldBorder;
                        }
                        else if (ep.State == "监听")
                        {
                            sInk = Theme.Accent;
                            sFill = Theme.AccentFill;
                            sBorder = Theme.AccentBorder;
                        }
                        int sw = TextRenderer.MeasureText(ep.State, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(14);
                        var stateRect = new RectangleF(epRect.Right - Theme.Sf(10f) - sw, epRect.Y + Theme.Sf(8f), sw, Theme.Sf(18f));
                        Theme.DrawBadge(g, stateRect, ep.State, Theme.FontMicro,
                            FadeGdi(sFill, enter), FadeGdi(sBorder, enter), FadeText(drawEpFill, sInk, enter));

                        int localX = epRect.X + Theme.S(60);
                        int lw = Math.Max(Theme.S(40), epRect.Width - Theme.S(74) - sw);
                        if (!epLayout.HasRemote)
                        {
                            TextRenderer.DrawText(g, ep.Local, Theme.FontMonoMicro,
                                new Rectangle(localX, epRect.Y + Theme.S(9), lw, Theme.S(16)),
                                FadeText(drawEpFill, Theme.TextPrimary, enter),
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, "本地 " + ep.Local, Theme.FontMonoMicro,
                                new Rectangle(localX, epRect.Y + Theme.S(9), lw, Theme.S(16)),
                                FadeText(drawEpFill, Theme.TextPrimary, enter),
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                            TextRenderer.DrawText(g, "远端 " + ep.Remote, Theme.FontMonoMicro,
                                new Rectangle(epRect.X + Theme.S(10), epRect.Y + Theme.S(32), Math.Max(Theme.S(40), epRect.Width - Theme.S(20)), Theme.S(16)),
                                FadeText(drawEpFill, Theme.TextMuted, enter),
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }

            Rectangle scrollTrack = _scroll.GetTrackBounds(viewport);
            _scroll.Draw(g, scrollTrack);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                AnimationScheduler.Unregister(this);
                _copiedTimer.Dispose();
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }
}
