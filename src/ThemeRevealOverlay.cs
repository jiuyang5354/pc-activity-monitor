using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>Theme switch transition: frozen snapshot of the old theme with a growing circular hole from the theme toggle.</summary>
    internal sealed class ThemeRevealOverlay : Form
    {
        private const float DurationMs = 820f;
        private static readonly Color Key = Color.FromArgb(255, 0, 254);
        private int _cell; private float _band; private int _cols; private int _rows; private float[] _delay; private Color _ink; private bool _started;
        private readonly Bitmap _snap;
        private readonly PointF _origin;
        private readonly float _maxR;
        private Stopwatch _clock;
        private Timer _timer;
        private float _progress;

        public ThemeRevealOverlay(Bitmap snapshot, Rectangle screenBounds, Point originClient)
        {
            _snap = snapshot;
            _origin = originClient;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = screenBounds;
            BackColor = Theme.Canvas;
            TransparencyKey = Key;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            _cell = Math.Max(12, Theme.S(22));
            _band = Theme.Sf(240f);
            _cols = (screenBounds.Width + _cell - 1) / _cell;
            _rows = (screenBounds.Height + _cell - 1) / _cell;
            _delay = new float[_cols * _rows];
            float maxD = 0f;
            for (int r = 0; r < _rows; r++)
                for (int c = 0; c < _cols; c++)
                {
                    float cx = c * _cell + _cell * 0.5f - _origin.X;
                    float cy = r * _cell + _cell * 0.5f - _origin.Y;
                    float d = (float)Math.Sqrt(cx * cx + cy * cy) + Hash01(c, r) * _band * 0.6f;
                    _delay[r * _cols + c] = d;
                    if (d > maxD) maxD = d;
                }
            _maxR = maxD + _band + 2f;
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        public static Bitmap CaptureClient(Form form)
        {
            var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            bool ok;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { ok = PrintWindow(form.Handle, hdc, 3); }
                finally { g.ReleaseHdc(hdc); }
            }
            if (!ok) form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
            return bmp;
        }

        private static float Hash01(int c, int r)
        {
            unchecked
            {
                uint h = (uint)(c * 73856093) ^ (uint)(r * 19349663);
                h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                return (h & 0xFFFF) / 65535f;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; } // HTTRANSPARENT
            base.WndProc(ref m);
        }

        public void Begin()
        {
            _ink = Theme.IsDark ? Theme.Lime : Theme.Accent;
            _started = true;
            _clock = Stopwatch.StartNew();
            _timer = new Timer();
            _timer.Interval = 10;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private static float EaseInOutCubic(float t)
        {
            return t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) / 2f;
        }

        private void OnTick(object sender, EventArgs e)
        {
            _progress = Math.Min(1f, (float)_clock.Elapsed.TotalMilliseconds / DurationMs);
            if (_progress >= 1f) { _timer.Stop(); Close(); return; }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.DrawImageUnscaled(_snap, 0, 0);
            if (!_started) return;
            float front = EaseInOutCubic(_progress) * _maxR;
            var holes = new List<Rectangle>(_cols * _rows);
            var rims = new List<KeyValuePair<Rectangle, int>>();
            var sparks = new List<Rectangle>();
            int sparkS = Math.Max(2, Theme.S(3));
            for (int r = 0; r < _rows; r++)
                for (int c = 0; c < _cols; c++)
                {
                    float tt = (front - _delay[r * _cols + c]) / _band;
                    if (tt <= 0f) continue;
                    int x = c * _cell, y = r * _cell;
                    if (tt >= 1f) { holes.Add(new Rectangle(x, y, _cell, _cell)); continue; }
                    float k = tt * tt * (3f - 2f * tt);
                    int s = (int)Math.Round(_cell * k);
                    if (s < 2) { sparks.Add(new Rectangle(x + (_cell - sparkS) / 2, y + (_cell - sparkS) / 2, sparkS, sparkS)); continue; }
                    int ox = x + (_cell - s) / 2, oy = y + (_cell - s) / 2;
                    holes.Add(new Rectangle(ox, oy, s, s));
                    if ((_cell - s) / 2 >= 3) rims.Add(new KeyValuePair<Rectangle, int>(new Rectangle(ox - 2, oy - 2, s + 3, s + 3), (int)Math.Round(235f * (1f - k))));
                }
            if (sparks.Count > 0) using (var sb = new SolidBrush(_ink)) g.FillRectangles(sb, sparks.ToArray());
            if (rims.Count > 0)
                using (var pen = new Pen(_ink, 1f))
                    foreach (var rim in rims)
                    {
                        if (rim.Value < 8) continue;
                        pen.Color = Theme.WithAlpha(_ink, rim.Value);
                        g.DrawRectangle(pen, rim.Key);
                    }
            if (holes.Count > 0) using (var kb = new SolidBrush(Key)) g.FillRectangles(kb, holes.ToArray());
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_timer != null) { _timer.Stop(); _timer.Dispose(); _timer = null; }
            if (_snap != null) _snap.Dispose();
            base.OnFormClosed(e);
        }
    }
}
