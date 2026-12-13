using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PcActivityMonitor
{
    /// <summary>
    /// Dual-threshold hysteresis state machine ported directly from OpenMotion 05-liquid-dock:
    /// smoothK = 24, detachThreshold = 36, snapThreshold = 24, spring stiffness = 360 / damping = 26.
    /// Prevents flicker at the screen-edge attach/detach boundary while generating liquid-bridge tension.
    /// </summary>
    internal sealed class LiquidEdgeSnapState
    {
        public bool IsDocked = true;
        public float PullOffsetY;
        public float FreeOffsetX;
        public float FreeOffsetY;
        public float BridgeTension; // 0..1 visual stretch ratio while pulling away from docked edge

        public float UpdateDrag(float dragDx, float dragDy, float detachThreshold, float snapThreshold)
        {
            float detach = Math.Max(16f, detachThreshold);
            float snap = Math.Max(8f, Math.Min(detach - 6f, snapThreshold));

            if (IsDocked)
            {
                float dy = Math.Max(0f, dragDy);
                if (dy >= detach)
                {
                    IsDocked = false;
                    PullOffsetY = 0f;
                    BridgeTension = 0f;
                    FreeOffsetX = dragDx;
                    FreeOffsetY = dy;
                }
                else
                {
                    float ratio = dy / detach;
                    BridgeTension = ratio;
                    // Rubber-band resistance before liquid bridge snaps
                    PullOffsetY = dy * (0.48f + 0.22f * ratio);
                }
            }
            else
            {
                FreeOffsetX = dragDx;
                FreeOffsetY = Math.Max(0f, dragDy);
                if (FreeOffsetY <= snap)
                {
                    IsDocked = true;
                    PullOffsetY = 0f;
                    FreeOffsetX = 0f;
                    FreeOffsetY = 0f;
                    BridgeTension = 0f;
                }
                else
                {
                    BridgeTension = Math.Max(0f, 1f - (FreeOffsetY - snap) / Math.Max(12f, detach));
                }
            }
            return BridgeTension;
        }

        public void ReleaseDrag()
        {
            if (IsDocked)
            {
                PullOffsetY = 0f;
                BridgeTension = 0f;
            }
        }

        public void ForceDock()
        {
            IsDocked = true;
            PullOffsetY = 0f;
            FreeOffsetX = 0f;
            FreeOffsetY = 0f;
            BridgeTension = 0f;
        }
    }

    /// <summary>
    /// Closed-form damped harmonic oscillator &amp; 3-knot folding progress line ported from
    /// OpenMotion 08-kippe-progress-motion (waves at x=-21/0/+21, y=-37/+37/-17 with releaseAnchor).
    /// </summary>
    internal sealed class KippeFoldProgressLine
    {
        private struct SpringState
        {
            public float Value;
            public float Velocity;
        }

        private static readonly float[] KnotX = new float[] { -21f, 0f, 21f };
        private static readonly float[] KnotY = new float[] { -37f, 37f, -17f };
        private static readonly float[] ReleaseRates = new float[] { 18.8f, 20.8f, 23.5f };

        private readonly SpringState[] _knots = new SpringState[3];
        private SpringState _foldCenter = new SpringState { Value = 0f, Velocity = 0f };
        private SpringState _foldWidth = new SpringState { Value = 1f, Velocity = 0f };
        private float _progress = 0.62f;
        private bool _paused;
        private float? _releaseAnchor;

        public bool IsPaused { get { return _paused; } }
        public float Progress { get { return _progress; } }

        public void SetPaused(bool paused, float progressFraction)
        {
            _progress = Math.Max(0.12f, Math.Min(0.95f, progressFraction));
            if (_paused == paused) return;
            _paused = paused;
            if (!paused)
            {
                // Lock midpoint of main crest/trough in track coordinates so crease unfolds in place
                _releaseAnchor = _progress;
            }
            else
            {
                _releaseAnchor = null;
            }
        }

        public bool Step(float dt)
        {
            if (dt <= 0f || dt > 0.1f) dt = 0.016f;
            bool moving = false;
            float targetWidth = _paused ? 1.0f : 0.30f;
            AdvanceClosedFormSpring(ref _foldWidth, targetWidth, dt, 260f, 24f);
            AdvanceClosedFormSpring(ref _foldCenter, _paused ? -12f : 0f, dt, 220f, 22f);

            for (int i = 0; i < 3; i++)
            {
                float target = _paused ? KnotY[i] : 0f;
                float stiff = _paused ? 320f : (ReleaseRates[i] * ReleaseRates[i]);
                float damp = _paused ? 20f : (ReleaseRates[i] * 1.35f);
                AdvanceClosedFormSpring(ref _knots[i], target, dt, stiff, damp);
                if (Math.Abs(_knots[i].Value - target) > 0.15f || Math.Abs(_knots[i].Velocity) > 0.4f)
                    moving = true;
            }
            if (!_paused && !moving) _releaseAnchor = null;
            return moving;
        }

        public void Draw(Graphics g, RectangleF bounds, Color activeColor, Color pausedColor)
        {
            if (bounds.Width < 24f || bounds.Height < 8f) return;
            float midY = bounds.Y + bounds.Height * 0.5f;
            float trackH = Math.Max(2f, bounds.Height * 0.34f);

            // Base hairline track
            using (var trackPen = new Pen(Color.FromArgb(52, 255, 255, 255), Math.Max(1.5f, Theme.Sf(2f))))
            {
                trackPen.StartCap = LineCap.Round;
                trackPen.EndCap = LineCap.Round;
                g.DrawLine(trackPen, bounds.Left, midY, bounds.Right, midY);
            }

            float anchorFrac = _releaseAnchor.HasValue ? _releaseAnchor.Value : _progress;
            float endX = bounds.Left + bounds.Width * _progress;
            float foldOriginX = bounds.Left + bounds.Width * anchorFrac + _foldCenter.Value * Theme.Sf(0.45f);
            float scaleX = Math.Max(0.30f, _foldWidth.Value) * Theme.Sf(0.62f);
            float scaleY = (trackH / 37f);

            bool hasWave = Math.Abs(_knots[0].Value) > 0.25f || Math.Abs(_knots[1].Value) > 0.25f || Math.Abs(_knots[2].Value) > 0.25f;
            Color lineCol = _paused ? pausedColor : activeColor;

            using (var pen = new Pen(lineCol, Math.Max(2f, Theme.Sf(2.4f))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (!hasWave)
                {
                    g.DrawLine(pen, bounds.Left, midY, endX, midY);
                    return;
                }

                float k0x = Math.Max(bounds.Left + 8f, Math.Min(bounds.Right - 14f, foldOriginX + KnotX[0] * scaleX));
                float k1x = Math.Max(k0x + 4f, Math.Min(bounds.Right - 8f, foldOriginX + KnotX[1] * scaleX));
                float k2x = Math.Max(k1x + 4f, Math.Min(bounds.Right - 4f, foldOriginX + KnotX[2] * scaleX));
                float leadX = Math.Max(bounds.Left, k0x - Theme.Sf(10f));
                float tailX = Math.Min(bounds.Right, Math.Max(endX, k2x + Theme.Sf(10f)));

                var pts = new PointF[]
                {
                    new PointF(bounds.Left, midY),
                    new PointF(leadX, midY),
                    new PointF(k0x, midY + _knots[0].Value * scaleY),
                    new PointF(k1x, midY + _knots[1].Value * scaleY),
                    new PointF(k2x, midY + _knots[2].Value * scaleY),
                    new PointF(tailX, midY)
                };
                using (var gp = new GraphicsPath())
                {
                    gp.AddLine(pts[0], pts[1]);
                    gp.AddCurve(new PointF[] { pts[1], pts[2], pts[3], pts[4], pts[5] }, 0.45f);
                    g.DrawPath(pen, gp);
                }
            }
        }

        private static void AdvanceClosedFormSpring(ref SpringState s, float target, float dt, float stiffness, float damping)
        {
            float decay = damping * 0.5f;
            float disc = stiffness - decay * decay;
            float dist = s.Value - target;
            if (disc > 0.001f)
            {
                float omega = (float)Math.Sqrt(disc);
                float env = (float)Math.Exp(-decay * dt);
                float cos = (float)Math.Cos(omega * dt);
                float sinOverW = (float)Math.Sin(omega * dt) / omega;
                float vel = s.Velocity;
                s.Value = target + env * (dist * cos + (vel + decay * dist) * sinOverW);
                s.Velocity = env * (vel * cos - (decay * vel + stiffness * dist) * sinOverW);
            }
            else
            {
                // Critically / over-damped fallback
                float env = (float)Math.Exp(-decay * dt);
                float vel = s.Velocity;
                s.Value = target + env * (dist + (vel + decay * dist) * dt);
                s.Velocity = env * (vel - decay * (vel + decay * dist) * dt);
            }
        }
    }
}
