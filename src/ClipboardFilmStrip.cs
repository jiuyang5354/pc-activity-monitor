using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    // Kora creative v9: clipboard film strip, each capture is an exposed frame on a dark film band
    internal sealed class ClipboardFilmStrip : Control, IAnimatable
    {
        private static readonly Color Film = Color.FromArgb(20, 20, 19);
        private static readonly Color FrameFill = Color.FromArgb(31, 31, 29);
        private static readonly Color FrameHot = Color.FromArgb(42, 42, 38);
        private static readonly Color FrameEdge = Color.FromArgb(52, 52, 47);
        private static readonly Color Hole = Color.FromArgb(50, 50, 46);
        private static readonly Color Ink = Color.FromArgb(244, 243, 238);
        private static readonly Color InkMuted = Color.FromArgb(140, 139, 132);
        private static readonly Color Lime = Color.FromArgb(204, 255, 0);

        private List<ClipboardHistoryEntry> _entries = new List<ClipboardHistoryEntry>();
        private int _selected = -1;
        private int _hover = -1;
        private float _scroll;
        private float _target;
        private bool _down;
        private bool _dragging;
        private int _downX;
        private float _downScroll;
        private string _topId;
        private float _flash;
        private float _selGlow = 1f;
        private string _selId;
        private readonly EventHandler _themeHandler;

        public event EventHandler<int> FrameActivated;

        public ClipboardFilmStrip()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.List;
            AccessibleName = "剪贴板胶片时间带";
            AccessibleDescription = "拖动或滚轮横向浏览，单击一帧查看详情";
            AnimationScheduler.Register(this);
            _themeHandler = delegate { Invalidate(); };
            Theme.ThemeChanged += _themeHandler;
        }

        private int FrameW { get { return Theme.S(176); } }
        private int Gap { get { return Theme.S(10); } }
        private int Pad { get { return Theme.S(16); } }
        private float Rail { get { return Theme.Sf(15f); } }

        private float MaxScroll
        {
            get { return Math.Max(0f, Pad * 2 + _entries.Count * (FrameW + Gap) - Gap - Width); }
        }

        public void SetEntries(List<ClipboardHistoryEntry> entries, int selected)
        {
            _entries = entries != null ? new List<ClipboardHistoryEntry>(entries) : new List<ClipboardHistoryEntry>();
            string top = _entries.Count > 0 ? _entries[0].Id : null;
            bool fresh = _topId != null && top != null && top != _topId;
            if (fresh)
            {
                _flash = 1f;
                _target = 0f;
            }
            _topId = top;
            _selected = (selected >= 0 && selected < _entries.Count) ? selected : -1;
            string sid = _selected >= 0 ? _entries[_selected].Id : null;
            bool selMoved = sid != _selId;
            _selId = sid;
            if (_hover >= _entries.Count) _hover = -1;
            Clamp();
            if (!fresh && selMoved) EnsureVisible(_selected); // Kora creative v9: follow the selected record only when it changes; a new capture rewinds to 01
            Invalidate();
            AnimationScheduler.Wake();
        }

        public void SetSelectedSilently(int index)
        {
            int v = (index >= 0 && index < _entries.Count) ? index : -1;
            if (v == _selected) return;
            _selected = v;
            _selId = v >= 0 ? _entries[v].Id : null;
            _selGlow = 0f;
            EnsureVisible(v);
            Invalidate();
            AnimationScheduler.Wake();
        }

        private void Clamp()
        {
            float max = MaxScroll;
            if (_target > max) _target = max;
            if (_target < 0f) _target = 0f;
            if (_scroll > max) _scroll = max;
            if (_scroll < 0f) _scroll = 0f;
        }

        private void EnsureVisible(int i)
        {
            if (i < 0 || Width <= 0) return;
            float l = Pad + i * (FrameW + Gap);
            float r = l + FrameW;
            if (l - Pad < _target) _target = l - Pad;
            else if (r + Pad > _target + Width) _target = r + Pad - Width;
            Clamp();
        }

        private RectangleF FrameRect(int i)
        {
            float top = Rail + Theme.Sf(3f);
            return new RectangleF(Pad + i * (FrameW + Gap) - _scroll, top, FrameW, Math.Max(1f, Height - top * 2f));
        }

        private int HitFrame(Point p)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                RectangleF r = FrameRect(i);
                if (r.Left > Width) break;
                if (r.Contains(p)) return i;
            }
            return -1;
        }

        public bool Advance(float dt)
        {
            if (!AnimationScheduler.CanAnimate(this)) return false;
            bool live = false;
            float d = _target - _scroll;
            if (Math.Abs(d) > 0.5f) { _scroll += d * (1f - (float)Math.Exp(-dt * 14f)); live = true; }
            else if (d != 0f) { _scroll = _target; live = true; }
            if (_flash > 0f) { _flash = Math.Max(0f, _flash - dt * 0.7f); live = true; }
            if (_selGlow < 1f) { _selGlow = Math.Min(1f, _selGlow + dt * 4.5f); live = true; }
            if (live) Invalidate();
            return true;
        }

        private void Activate(int i)
        {
            if (i < 0 || i >= _entries.Count) return;
            if (i != _selected) _selGlow = 0f;
            _selected = i;
            _selId = _entries[i].Id;
            EnsureVisible(i);
            Invalidate();
            AnimationScheduler.Wake();
            EventHandler<int> h = FrameActivated;
            if (h != null) h(this, i);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            _down = true;
            _dragging = false;
            _downX = e.X;
            _downScroll = _scroll;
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
                    _target = _downScroll - dx;
                    Clamp();
                    _scroll = _target;
                    Invalidate();
                }
                return;
            }
            int hit = HitFrame(e.Location);
            if (hit != _hover) { _hover = hit; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_down) return;
            _down = false;
            Capture = false;
            Cursor = Cursors.Hand;
            if (!_dragging) Activate(HitFrame(e.Location));
            _dragging = false;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _target -= e.Delta / 120f * (FrameW + Gap);
            Clamp();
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
            int cur = _selected < 0 ? 0 : _selected;
            switch (e.KeyCode)
            {
                case Keys.Left: Activate(Math.Max(0, cur - 1)); e.Handled = true; break;
                case Keys.Right: Activate(Math.Min(_entries.Count - 1, cur + 1)); e.Handled = true; break;
                case Keys.Home: Activate(0); e.Handled = true; break;
                case Keys.End: Activate(_entries.Count - 1); e.Handled = true; break;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Clamp();
            EnsureVisible(_selected);
        }

        private static Color CategoryInk(string category)
        {
            string c = (category ?? "").ToUpperInvariant();
            if (c == "LINK") return Lime;
            if (c == "PATH") return Color.FromArgb(232, 196, 106);
            if (c == "CODE") return Color.FromArgb(95, 211, 160);
            return Color.FromArgb(185, 183, 174);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardSurface)) g.FillRectangle(bg, ClientRectangle);
            if (Width < 8 || Height < 8) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var band = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            using (GraphicsPath bp = KoraChrome.Chamfer(band, Theme.Sf(8f)))
            {
                using (var fb = new SolidBrush(Film)) g.FillPath(fb, bp);
                GraphicsState st = g.Save();
                g.SetClip(bp);
                DrawRails(g);
                int stride = FrameW + Gap;
                int first = Math.Max(0, (int)((_scroll - Pad) / stride));
                for (int i = first; i < _entries.Count; i++)
                {
                    RectangleF r = FrameRect(i);
                    if (r.Left > Width) break;
                    if (r.Right < 0f) continue;
                    DrawFrame(g, i, r);
                }
                DrawEdgeFades(g);
                g.Restore(st);
                using (GraphicsPath op = KoraChrome.Chamfer(band, Theme.Sf(8f)))
                using (var opn = new Pen(FrameEdge, 1f)) g.DrawPath(opn, op); // Kora creative v9: band edge readable on dark cards
                if (Focused && ShowFocusCues)
                    using (var fp = new Pen(Theme.WithAlpha(Lime, 150), 1f)) g.DrawPath(fp, bp);
            }
        }

        private void DrawRails(Graphics g)
        {
            float step = Theme.Sf(16f), hw = Theme.Sf(7f), hh = Theme.Sf(5f);
            float off = -(_scroll % step);
            float ty = (Rail - hh) * 0.5f;
            float by = Height - Rail + (Rail - hh) * 0.5f;
            SmoothingMode prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (var hb = new SolidBrush(Hole))
            {
                for (float x = off + Theme.Sf(5f); x < Width; x += step)
                {
                    g.FillRectangle(hb, x, ty, hw, hh);
                    g.FillRectangle(hb, x, by, hw, hh);
                }
            }
            g.SmoothingMode = prev;
        }

        private void DrawFrame(Graphics g, int i, RectangleF r)
        {
            ClipboardHistoryEntry en = _entries[i];
            bool sel = i == _selected;
            bool hot = i == _hover && !sel;
            Color cat = CategoryInk(en.Category);
            using (GraphicsPath fp = KoraChrome.Chamfer(r, Theme.Sf(5f)))
            {
                using (var fb = new SolidBrush(sel || hot ? FrameHot : FrameFill)) g.FillPath(fb, fp);
                if (i == 0 && _flash > 0.01f)
                {
                    int a = (int)Math.Round(170f * _flash * _flash);
                    using (var xb = new SolidBrush(Color.FromArgb(a, Ink))) g.FillPath(xb, fp);
                }
                using (var ep = new Pen(sel ? Lime : FrameEdge, sel ? Theme.Sf(1.5f) : 1f)) g.DrawPath(ep, fp);
            }
            int x = (int)Math.Round(r.X) + Theme.S(10);
            int w = Math.Max(10, (int)Math.Round(r.Width) - Theme.S(20));
            int y = (int)Math.Round(r.Y);
            int h = (int)Math.Round(r.Height);
            TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            using (var cb = new SolidBrush(cat)) g.FillRectangle(cb, x, y + Theme.S(10), Theme.S(12), Theme.S(3));
            TextRenderer.DrawText(g, en.CapturedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture), Theme.FontMonoMicro,
                new Rectangle(x + Theme.S(18), y + Theme.S(4), Math.Max(10, w - Theme.S(44)), Theme.S(15)), InkMuted, flags | TextFormatFlags.Left);
            TextRenderer.DrawText(g, (i + 1).ToString("00", CultureInfo.InvariantCulture), Theme.FontMonoMicro,
                new Rectangle(x, y + Theme.S(4), w, Theme.S(15)), sel ? Lime : InkMuted, flags | TextFormatFlags.Right);
            string body = en.Preview ?? en.Text ?? "";
            TextRenderer.DrawText(g, body, Theme.FontSmall,
                new Rectangle(x, y + Theme.S(22), w, Math.Max(10, h - Theme.S(44))), Ink,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
            string label = (en.Pinned ? "◆ 置顶 · " : "") + (en.CategoryLabel ?? "文本");
            TextRenderer.DrawText(g, label, Theme.FontMicro,
                new Rectangle(x, y + h - Theme.S(19), w * 2 / 3, Theme.S(15)), en.Pinned ? Lime : cat, flags | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, en.CharCount.ToString(CultureInfo.InvariantCulture) + " 字", Theme.FontMonoMicro,
                new Rectangle(x + w * 2 / 3, y + h - Theme.S(19), w - w * 2 / 3, Theme.S(15)), InkMuted, flags | TextFormatFlags.Right);
            if (sel)
            {
                float t = 1f - (1f - _selGlow) * (1f - _selGlow) * (1f - _selGlow);
                float pw = r.Width * t;
                using (var lb = new SolidBrush(Lime))
                    g.FillRectangle(lb, r.X + (r.Width - pw) * 0.5f, Height - Rail * 0.5f - Theme.Sf(1f), pw, Theme.Sf(2f));
            }
        }

        private void DrawEdgeFades(Graphics g)
        {
            float fw = Theme.Sf(26f);
            if (_scroll > 0.5f)
                using (var lg = new LinearGradientBrush(new RectangleF(-1f, 0f, fw + 2f, Height), Film, Color.FromArgb(0, Film), LinearGradientMode.Horizontal))
                    g.FillRectangle(lg, 0f, Rail, fw, Height - Rail * 2f);
            if (_scroll < MaxScroll - 0.5f)
                using (var rg = new LinearGradientBrush(new RectangleF(Width - fw - 1f, 0f, fw + 2f, Height), Color.FromArgb(0, Film), Film, LinearGradientMode.Horizontal))
                    g.FillRectangle(rg, Width - fw, Rail, fw, Height - Rail * 2f);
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
