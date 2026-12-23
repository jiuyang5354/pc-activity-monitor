using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    // Kora creative v9: activity oscilloscope, process and USB events as pulses on two signal tracks
    internal sealed class ActivityScopeStrip : Control, IAnimatable
    {
        private static readonly Color Screen = Color.FromArgb(20, 20, 19);
        private static readonly Color Grat = Color.FromArgb(44, 44, 40);
        private static readonly Color Edge = Color.FromArgb(52, 52, 47);
        private static readonly Color Ink = Color.FromArgb(244, 243, 238);
        private static readonly Color InkMuted = Color.FromArgb(140, 139, 132);
        private static readonly Color Lime = Color.FromArgb(204, 255, 0);
        private static readonly Color Emerald = Color.FromArgb(95, 211, 160);
        private static readonly Color Amber = Color.FromArgb(232, 196, 106);
        private static readonly Color Warm = Color.FromArgb(185, 183, 174);
        private static readonly int[] Spans = { 600, 1800, 7200, 28800, 86400 };
        private static readonly int[] Steps = { 120, 300, 900, 3600, 10800 };
        private static readonly string[] SpanLabels = { "10 分钟", "30 分钟", "2 小时", "8 小时", "24 小时" };

        private List<TimelineEntry> _entries = new List<TimelineEntry>();
        private readonly Dictionary<string, float> _grow = new Dictionary<string, float>();
        private string _selId;
        private string _hoverId;
        private int _zoom = 1;
        private bool _userZoom;
        private double _offsetSec;
        private bool _down;
        private bool _dragging;
        private int _downX;
        private double _downOffset;
        private float _cursorX = -1f;
        private float _sweep = -1f;
        private float _tickAccum;
        private readonly EventHandler _themeHandler;

        public event EventHandler<string> EventActivated;

        public ActivityScopeStrip()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "活动事件示波器";
            AccessibleDescription = "滚轮缩放时间窗，拖动平移，双击复位，单击脉冲查看事件";
            AnimationScheduler.Register(this);
            _themeHandler = delegate { Invalidate(); };
            Theme.ThemeChanged += _themeHandler;
        }

        private float LabelW { get { return Theme.Sf(62f); } }
        private float HeadH { get { return Theme.Sf(22f); } }
        private float AxisH { get { return Theme.Sf(20f); } }

        private RectangleF Plot
        {
            get { return new RectangleF(LabelW, HeadH, Math.Max(10f, Width - LabelW - Theme.Sf(14f)), Math.Max(10f, Height - HeadH - AxisH)); }
        }

        private DateTime RightTime { get { return DateTime.Now.AddSeconds(-_offsetSec); } }

        private float XOf(DateTime t)
        {
            RectangleF p = Plot;
            double secs = (RightTime - t).TotalSeconds;
            return (float)(p.Right - secs / Spans[_zoom] * p.Width);
        }

        private static bool IsUsb(TimelineEntry e) { return e.Icon == IconKind.UsbIn || e.Icon == IconKind.UsbOut; }
        private static bool IsRise(TimelineEntry e) { return e.Icon == IconKind.UsbIn || e.Icon == IconKind.ProcStart; }

        private static Color PulseInk(TimelineEntry e)
        {
            if (e.Icon == IconKind.ProcStart) return Lime;
            if (e.Icon == IconKind.UsbIn) return Emerald;
            if (e.Icon == IconKind.UsbOut) return Amber;
            return Warm;
        }

        private float TrackBase(bool usb)
        {
            RectangleF p = Plot;
            return p.Y + p.Height * (usb ? 0.75f : 0.25f);
        }

        private float Amp { get { return Plot.Height * 0.25f * 0.78f; } }

        public void SetEntries(List<TimelineEntry> entries, string selectedId)
        {
            var next = new List<TimelineEntry>();
            if (entries != null)
                foreach (TimelineEntry en in entries)
                    if (en != null && !string.IsNullOrEmpty(en.Id)) next.Add(en);
            bool firstLoad = _grow.Count == 0;
            bool fresh = false;
            var ids = new HashSet<string>();
            foreach (TimelineEntry en in next)
            {
                ids.Add(en.Id);
                if (!_grow.ContainsKey(en.Id)) { _grow[en.Id] = 0f; fresh = true; }
            }
            var stale = new List<string>();
            foreach (string k in _grow.Keys) if (!ids.Contains(k)) stale.Add(k);
            foreach (string k in stale) _grow.Remove(k);
            _entries = next;
            _selId = selectedId;
            if (!_userZoom) AutoFit();
            ClampOffset();
            if (fresh && firstLoad) _sweep = 0f; // Kora creative v9: sweep once on first load, later pulses just grow in
            Invalidate();
            AnimationScheduler.Wake();
        }

        public void SetSelected(string id)
        {
            if (_selId == id) return;
            _selId = id;
            TimelineEntry en = Find(id);
            if (en != null) EnsureInView(en);
            Invalidate();
            AnimationScheduler.Wake();
        }

        private void AutoFit()
        {
            DateTime now = DateTime.Now;
            int want = Math.Min(8, _entries.Count);
            for (int z = 0; z < Spans.Length; z++)
            {
                int n = 0;
                foreach (TimelineEntry en in _entries) if ((now - en.Time).TotalSeconds <= Spans[z]) n++;
                if (n >= want) { _zoom = z; return; }
            }
            _zoom = Spans.Length - 1;
        }

        private void ClampOffset()
        {
            double max = 0;
            DateTime now = DateTime.Now;
            foreach (TimelineEntry en in _entries)
            {
                double a = (now - en.Time).TotalSeconds - Spans[_zoom] * 0.5;
                if (a > max) max = a;
            }
            if (_offsetSec > max) _offsetSec = max;
            if (_offsetSec < 0) _offsetSec = 0;
        }

        private TimelineEntry Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (TimelineEntry en in _entries) if (en.Id == id) return en;
            return null;
        }

        private void EnsureInView(TimelineEntry en)
        {
            RectangleF p = Plot;
            float x = XOf(en.Time);
            if (x >= p.X + Theme.Sf(10f) && x <= p.Right - Theme.Sf(4f)) return;
            _offsetSec = (DateTime.Now - en.Time).TotalSeconds - Spans[_zoom] * 0.5;
            ClampOffset();
        }

        private TimelineEntry HitEvent(Point pt)
        {
            RectangleF p = Plot;
            if (pt.X < p.X - 6 || pt.X > p.Right + 6) return null;
            bool usb = pt.Y >= p.Y + p.Height * 0.5f;
            float best = Theme.Sf(8f);
            TimelineEntry hit = null;
            foreach (TimelineEntry en in _entries)
            {
                if (IsUsb(en) != usb) continue;
                float d = Math.Abs(XOf(en.Time) - pt.X);
                if (d < best) { best = d; hit = en; }
            }
            return hit;
        }

        private void Activate(TimelineEntry en)
        {
            if (en == null) return;
            _selId = en.Id;
            EnsureInView(en);
            Invalidate();
            AnimationScheduler.Wake();
            EventHandler<string> h = EventActivated;
            if (h != null) h(this, en.Id);
        }

        public bool Advance(float dt)
        {
            if (!AnimationScheduler.CanAnimate(this)) return false;
            bool live = false;
            RectangleF p = Plot;
            if (_sweep >= 0f)
            {
                _sweep += dt / 0.9f;
                if (_sweep >= 1f) _sweep = -1f;
                live = true;
            }
            float sx = _sweep >= 0f ? p.X + p.Width * _sweep : float.MaxValue;
            foreach (TimelineEntry en in _entries)
            {
                float gv;
                if (!_grow.TryGetValue(en.Id, out gv) || gv >= 1f) continue;
                if (XOf(en.Time) <= sx) _grow[en.Id] = Math.Min(1f, gv + dt * 5f);
                live = true;
            }
            TimelineEntry sel = Find(_selId);
            float tx = sel != null ? XOf(sel.Time) : -1f;
            if (sel == null || tx < p.X - 1f || tx > p.Right + 1f) _cursorX = -1f;
            else if (_cursorX < 0f) { _cursorX = tx; live = true; }
            else
            {
                float d = tx - _cursorX;
                if (Math.Abs(d) > 0.4f) { _cursorX += d * (1f - (float)Math.Exp(-dt * 16f)); live = true; }
                else _cursorX = tx;
            }
            _tickAccum += dt;
            if (_tickAccum >= 1f) { _tickAccum = 0f; live = true; }
            if (live) Invalidate();
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            _down = true;
            _dragging = false;
            _downX = e.X;
            _downOffset = _offsetSec;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_down)
            {
                int dx = e.X - _downX;
                if (!_dragging && Math.Abs(dx) > Theme.S(4)) { _dragging = true; Cursor = Cursors.SizeWE; }
                if (_dragging)
                {
                    _offsetSec = _downOffset + dx / Math.Max(1f, Plot.Width) * Spans[_zoom];
                    ClampOffset();
                    Invalidate();
                    AnimationScheduler.Wake();
                }
                return;
            }
            TimelineEntry hit = HitEvent(e.Location);
            string id = hit != null ? hit.Id : null;
            if (id != _hoverId) { _hoverId = id; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_down) return;
            _down = false;
            Capture = false;
            Cursor = Cursors.Hand;
            if (!_dragging) Activate(HitEvent(e.Location));
            _dragging = false;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverId != null) { _hoverId = null; Invalidate(); }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            _userZoom = false;
            _offsetSec = 0;
            AutoFit();
            Invalidate();
            AnimationScheduler.Wake();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int z = Math.Max(0, Math.Min(Spans.Length - 1, _zoom + (e.Delta > 0 ? -1 : 1)));
            if (z == _zoom) return;
            _zoom = z;
            _userZoom = true;
            ClampOffset();
            Invalidate();
            AnimationScheduler.Wake();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            return k == Keys.Left || k == Keys.Right || k == Keys.Home || k == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_entries.Count == 0) return;
            var list = new List<TimelineEntry>(_entries);
            list.Sort(delegate(TimelineEntry a, TimelineEntry b) { return a.Time.CompareTo(b.Time); });
            int cur = -1;
            for (int i = 0; i < list.Count; i++) if (list[i].Id == _selId) { cur = i; break; }
            if (e.KeyCode == Keys.Left) { Activate(list[cur <= 0 ? 0 : cur - 1]); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Activate(list[cur < 0 ? list.Count - 1 : Math.Min(list.Count - 1, cur + 1)]); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { Activate(list[0]); e.Handled = true; }
            else if (e.KeyCode == Keys.End) { Activate(list[list.Count - 1]); e.Handled = true; }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private static void Txt(Graphics g, string s, Font f, RectangleF r, Color c, TextFormatFlags extra)
        {
            TextRenderer.DrawText(g, s, f, Rectangle.Round(r), c,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | extra);
        }

        private static string FormatOffset(double secs)
        {
            TimeSpan ts = TimeSpan.FromSeconds(secs);
            if (ts.TotalHours >= 1) return ((int)ts.TotalHours).ToString(CultureInfo.InvariantCulture) + "h" + ts.Minutes.ToString("00", CultureInfo.InvariantCulture);
            return ((int)ts.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardSurface)) g.FillRectangle(bg, ClientRectangle);
            if (Width < 60 || Height < 50) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var band = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            RectangleF p = Plot;
            using (GraphicsPath bp = KoraChrome.Chamfer(band, Theme.Sf(8f)))
            {
                using (var fb = new SolidBrush(Screen)) g.FillPath(fb, bp);
                GraphicsState st = g.Save();
                g.SetClip(bp);
                DrawGraticule(g, p);
                DrawTracks(g, p);
                DrawSweep(g, p);
                DrawCursor(g, p);
                DrawHeader(g, p);
                g.Restore(st);
                using (var op = new Pen(Edge, 1f)) g.DrawPath(op, bp);
                if (Focused && ShowFocusCues)
                    using (var fp = new Pen(Theme.WithAlpha(Lime, 150), 1f)) g.DrawPath(fp, bp);
            }
        }

        private void DrawGraticule(Graphics g, RectangleF p)
        {
            using (var dp = new Pen(Grat, 1f))
            {
                dp.DashPattern = new float[] { 1f, 3f };
                g.DrawLine(dp, p.X, p.Y + p.Height * 0.5f, p.Right, p.Y + p.Height * 0.5f);
                int step = Steps[_zoom];
                long rs = RightTime.Ticks / TimeSpan.TicksPerSecond;
                long k = rs / step * step;
                float lw = Theme.Sf(40f);
                float lastLabel = float.MaxValue;
                RectangleF curLab = RectangleF.Empty; // Kora creative v9: cursor time tag hides the tick it would cover
                TimelineEntry csel = Find(_selId);
                if (csel != null && _cursorX >= p.X && _cursorX <= p.Right)
                {
                    Size csz = TextRenderer.MeasureText(csel.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture), Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    float ctw = csz.Width + Theme.Sf(12f);
                    float ctx = Math.Max(p.X, Math.Min(p.Right - ctw, _cursorX - ctw * 0.5f));
                    curLab = new RectangleF(ctx - Theme.Sf(4f), p.Bottom, ctw + Theme.Sf(8f), AxisH);
                }
                for (int guard = 0; guard < 80; guard++, k -= step)
                {
                    var t = new DateTime(k * TimeSpan.TicksPerSecond);
                    float x = XOf(t);
                    if (x < p.X) break;
                    g.DrawLine(dp, x, p.Y, x, p.Bottom);
                    if (x + lw * 0.5f < lastLabel - Theme.Sf(6f) && x - lw * 0.5f > p.X &&
                        (curLab.IsEmpty || !curLab.IntersectsWith(new RectangleF(x - lw * 0.5f, p.Bottom, lw, AxisH))))
                    {
                        Txt(g, t.ToString("HH:mm", CultureInfo.InvariantCulture), Theme.FontMonoMicro,
                            new RectangleF(x - lw * 0.5f, p.Bottom + Theme.Sf(2f), lw, AxisH - Theme.Sf(4f)), InkMuted, TextFormatFlags.HorizontalCenter);
                        lastLabel = x - lw * 0.5f;
                    }
                }
            }
            using (var bl = new Pen(Edge, 1f))
            {
                g.DrawLine(bl, p.X, TrackBase(false), p.Right, TrackBase(false));
                g.DrawLine(bl, p.X, TrackBase(true), p.Right, TrackBase(true));
            }
            float lx = Theme.Sf(12f), lwid = LabelW - Theme.Sf(14f), lh = Theme.Sf(14f);
            Txt(g, "进程", Theme.FontMicro, new RectangleF(lx, TrackBase(false) - lh - Theme.Sf(1f), lwid, lh), Ink, TextFormatFlags.Left);
            Txt(g, "↑启 ↓停", Theme.FontMonoMicro, new RectangleF(lx, TrackBase(false) + Theme.Sf(1f), lwid, lh), InkMuted, TextFormatFlags.Left);
            Txt(g, "USB", Theme.FontMicro, new RectangleF(lx, TrackBase(true) - lh - Theme.Sf(1f), lwid, lh), Ink, TextFormatFlags.Left);
            Txt(g, "↑插 ↓拔", Theme.FontMonoMicro, new RectangleF(lx, TrackBase(true) + Theme.Sf(1f), lwid, lh), InkMuted, TextFormatFlags.Left);
            bool isLive = _offsetSec < 1;
            Txt(g, isLive ? "■ LIVE" : "-" + FormatOffset(_offsetSec), Theme.FontMonoMicro,
                new RectangleF(lx, p.Bottom + Theme.Sf(2f), lwid, AxisH - Theme.Sf(4f)), isLive ? Lime : InkMuted, TextFormatFlags.Left);
        }

        private static Color TrackInk(int t)
        {
            if (t == 0) return Lime;
            if (t == 1) return Warm;
            if (t == 2) return Emerald;
            return Amber;
        }

        // Kora creative v9: events closer than one bin merge into an energy bar, so bursts stay readable
        private void DrawTracks(Graphics g, RectangleF p)
        {
            float binW = Theme.Sf(7f);
            int nb = Math.Max(1, (int)Math.Ceiling(p.Width / binW));
            DateTime now = DateTime.Now;
            var counts = new int[4, nb];
            var recent = new bool[4, nb];
            var single = new TimelineEntry[4, nb];
            foreach (TimelineEntry en in _entries)
            {
                float x = XOf(en.Time);
                if (x < p.X || x > p.Right) continue;
                float gv;
                if (!_grow.TryGetValue(en.Id, out gv)) gv = 1f;
                if (gv <= 0.01f) continue;
                int b = Math.Max(0, Math.Min(nb - 1, (int)((x - p.X) / binW)));
                int t = (IsUsb(en) ? 2 : 0) + (IsRise(en) ? 0 : 1);
                counts[t, b]++;
                single[t, b] = en;
                if ((now - en.Time).TotalSeconds < 60) recent[t, b] = true;
            }
            for (int t = 0; t < 4; t++)
            {
                for (int b = 0; b < nb; b++)
                {
                    int n = counts[t, b];
                    if (n == 0) continue;
                    if (n == 1) { DrawPulse(g, p, single[t, b]); continue; }
                    bool usb = t >= 2;
                    bool rise = (t % 2) == 0;
                    float y0 = TrackBase(usb);
                    float hgt = Amp * Math.Min(1f, 0.42f + 0.2f * (float)(Math.Log(n) / Math.Log(2)));
                    float x0 = p.X + b * binW + 1f;
                    float bw = Math.Max(1f, Math.Min(binW - 2f, p.Right - x0));
                    var r = rise ? new RectangleF(x0, y0 - hgt, bw, hgt) : new RectangleF(x0, y0, bw, hgt);
                    Color c = TrackInk(t);
                    using (var fb = new SolidBrush(Color.FromArgb(recent[t, b] ? 120 : 64, c))) g.FillRectangle(fb, r);
                    float edgeY = rise ? r.Top : r.Bottom;
                    using (var ep = new Pen(c, Theme.Sf(1.4f))) g.DrawLine(ep, r.Left, edgeY, r.Right, edgeY);
                }
            }
            TimelineEntry hot = Find(_hoverId);
            if (hot != null && hot.Id != _selId) DrawPulse(g, p, hot);
            TimelineEntry sel = Find(_selId);
            if (sel != null) DrawPulse(g, p, sel);
        }

        private void DrawPulse(Graphics g, RectangleF p, TimelineEntry en)
        {
            float w = Theme.Sf(3.5f);
            float x = XOf(en.Time);
            if (x < p.X - w || x > p.Right + w) return;
            float gv;
            if (!_grow.TryGetValue(en.Id, out gv)) gv = 1f;
            float ease = 1f - (1f - gv) * (1f - gv) * (1f - gv);
            if (ease <= 0.01f) return;
            bool usb = IsUsb(en);
            float y0 = TrackBase(usb);
            float h = Amp * ease * (IsRise(en) ? 1f : -1f);
            bool sel = en.Id == _selId;
            bool hot = en.Id == _hoverId;
            Color c = PulseInk(en);
            double age = (DateTime.Now - en.Time).TotalSeconds;
            int glowA = age < 60 ? 90 : (sel || hot ? 70 : 34);
            PointF[] pts = { new PointF(x - w, y0), new PointF(x, y0 - h), new PointF(x + w, y0) };
            using (var gp = new Pen(Color.FromArgb(glowA, c), Theme.Sf(4f))) { gp.LineJoin = LineJoin.Round; g.DrawLines(gp, pts); }
            using (var lp = new Pen(sel || hot ? Ink : c, sel ? Theme.Sf(1.8f) : Theme.Sf(1.3f))) g.DrawLines(lp, pts);
            float d = Theme.Sf(sel ? 4f : 2.6f);
            using (var pb = new SolidBrush(sel ? Lime : c)) g.FillRectangle(pb, x - d * 0.5f, y0 - h - d * 0.5f, d, d);
        }

        private void DrawSweep(Graphics g, RectangleF p)
        {
            if (_sweep < 0f) return;
            float sx = p.X + p.Width * _sweep;
            float tw = Theme.Sf(48f);
            using (var lg = new LinearGradientBrush(new RectangleF(sx - tw - 1f, p.Y, tw + 2f, p.Height), Color.FromArgb(0, Lime), Color.FromArgb(46, Lime), LinearGradientMode.Horizontal))
                g.FillRectangle(lg, sx - tw, p.Y, tw, p.Height);
            using (var sp = new Pen(Color.FromArgb(200, Lime), 1f)) g.DrawLine(sp, sx, p.Y, sx, p.Bottom);
        }

        private void DrawCursor(Graphics g, RectangleF p)
        {
            TimelineEntry sel = Find(_selId);
            if (sel == null || _cursorX < p.X || _cursorX > p.Right) return;
            using (var cp = new Pen(Color.FromArgb(150, Lime), 1f)) g.DrawLine(cp, _cursorX, p.Y, _cursorX, p.Bottom);
            string lab = sel.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            Size sz = TextRenderer.MeasureText(lab, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            float tw = sz.Width + Theme.Sf(12f);
            float th = AxisH - Theme.Sf(4f);
            float tx = Math.Max(p.X, Math.Min(p.Right - tw, _cursorX - tw * 0.5f));
            var r = new RectangleF(tx, p.Bottom + Theme.Sf(2f), tw, th);
            using (GraphicsPath tp = KoraChrome.Chamfer(r, Theme.Sf(3f)))
            using (var tb = new SolidBrush(Lime)) g.FillPath(tb, tp);
            Txt(g, lab, Theme.FontMonoMicro, r, Screen, TextFormatFlags.HorizontalCenter);
        }

        private void DrawHeader(Graphics g, RectangleF p)
        {
            int n = 0;
            foreach (TimelineEntry en in _entries) { float x = XOf(en.Time); if (x >= p.X && x <= p.Right) n++; }
            float hy = Theme.Sf(4f), hh = HeadH - Theme.Sf(6f);
            Txt(g, "事件示波器  " + SpanLabels[_zoom] + " · " + n.ToString(CultureInfo.InvariantCulture) + " 次", Theme.FontMicro,
                new RectangleF(Theme.Sf(12f), hy, Width * 0.42f, hh), InkMuted, TextFormatFlags.Left);
            TimelineEntry hot = Find(_hoverId);
            string right;
            Color rc;
            if (hot != null)
            {
                right = hot.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (hot.Kind ?? "") + " · " + (hot.Subject ?? "");
                rc = Ink;
            }
            else
            {
                right = "滚轮缩放 · 拖动平移 · 双击复位";
                rc = InkMuted;
            }
            Txt(g, right, Theme.FontMicro, new RectangleF(Width * 0.44f, hy, Width * 0.56f - Theme.Sf(14f), hh), rc, TextFormatFlags.Right);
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
