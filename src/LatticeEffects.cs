using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// 21st.dev Plan 1 (Dashboard 10 #1604 + Feature 08 #26797 + Grid Beam #18024 + Spotlight #1652/#47560)
    /// Tracks the pointer for the native GDI+ spotlight and lattice effects.
    /// </summary>
    internal sealed class PointerSpotlightTracker
    {
        private readonly SpringValue _x = new SpringValue(0f, 260f, 30f);
        private readonly SpringValue _y = new SpringValue(0f, 260f, 30f);
        private readonly TweenValue _alpha = new TweenValue(0f, 0.24f, CubicBezier.EaseOutStrong);
        private bool _inside;
        private bool _hasPos;

        public bool IsInside { get { return _inside; } }
        public float X { get { return _x.Value; } }
        public float Y { get { return _y.Value; } }
        public float Alpha { get { return _alpha.Value; } }
        public bool IsActive { get { return _alpha.Value > 0.005f || _alpha.IsActive || !_x.IsSettled || !_y.IsSettled; } }

        public Rectangle PaintBounds
        {
            get
            {
                if (Alpha <= 0.005f) return Rectangle.Empty;
                int r = Theme.S(184);
                return new Rectangle((int)Math.Floor(X) - r, (int)Math.Floor(Y) - r, r * 2 + 2, r * 2 + 2);
            }
        }

        public void OnMove(Point pt)
        {
            if (!_hasPos || _alpha.Value <= 0.02f)
            {
                _x.Snap(pt.X);
                _y.Snap(pt.Y);
                _hasPos = true;
            }
            else
            {
                _x.Target = pt.X;
                _y.Target = pt.Y;
            }

            if (!_inside)
            {
                _inside = true;
                _alpha.AnimateTo(1f, 0.20f, CubicBezier.EaseOutStrong);
            }
            else if (_alpha.Target < 0.99f)
            {
                _alpha.AnimateTo(1f, 0.20f, CubicBezier.EaseOutStrong);
            }
            AnimationScheduler.Wake();
        }

        public void OnLeave()
        {
            _inside = false;
            if (_alpha.Target > 0f || _alpha.Value > 0.005f)
            {
                _alpha.AnimateTo(0f, 0.26f, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
            }
        }

        public void Reset()
        {
            _inside = false;
            _hasPos = false;
            _alpha.Snap(0f);
        }

        public bool Step(float dt)
        {
            bool a = _x.Step(dt);
            bool b = _y.Step(dt);
            bool c = _alpha.Step(dt);
            if (!c && !_inside && _alpha.Value <= 0.005f)
            {
                _hasPos = false;
            }
            return a || b || c;
        }
    }

    internal sealed class PulseWaveList
    {
        private sealed class Wave
        {
            public float X;
            public float Y;
            public float Elapsed;
            public float Duration;
            public float MaxRadius;
            public Color Color;
        }

        private readonly List<Wave> _waves = new List<Wave>();

        public bool HasActive { get { return _waves.Count > 0; } }

        public void Spawn(float x, float y, float maxRadius, Color color, float durationSeconds = 0.56f)
        {
            if (_waves.Count >= 6) _waves.RemoveAt(0);
            _waves.Add(new Wave
            {
                X = x,
                Y = y,
                Elapsed = 0f,
                Duration = durationSeconds > 0.08f ? durationSeconds : 0.45f,
                MaxRadius = Math.Max(Theme.Sf(24f), maxRadius),
                Color = color
            });
            AnimationScheduler.Wake();
        }

        public void Clear()
        {
            _waves.Clear();
        }

        public bool Step(float dt)
        {
            if (_waves.Count == 0) return false;
            for (int i = _waves.Count - 1; i >= 0; i--)
            {
                _waves[i].Elapsed += dt;
                if (_waves[i].Elapsed >= _waves[i].Duration)
                {
                    _waves.RemoveAt(i);
                }
            }
            return _waves.Count > 0;
        }

        public void Draw(Graphics g, RectangleF clipRect)
        {
            if (_waves.Count == 0 || clipRect.Width <= 1f || clipRect.Height <= 1f) return;
            GraphicsState st = g.Save();
            try
            {
                g.SetClip(clipRect, CombineMode.Intersect);
                for (int i = 0; i < _waves.Count; i++)
                {
                    Wave w = _waves[i];
                    float t = Math.Max(0f, Math.Min(1f, w.Elapsed / w.Duration));
                    float eased = CubicBezier.EaseOutStrong(t);
                    float r = Math.Max(2f, eased * w.MaxRadius);
                    float fade = (1f - t) * (1f - t);

                    int ringAlpha = (int)Math.Round((Theme.IsDark ? 155f : 120f) * fade);
                    int fillAlpha = (int)Math.Round((Theme.IsDark ? 26f : 18f) * fade);
                    if (ringAlpha <= 2) continue;

                    var ellipse = new RectangleF(w.X - r, w.Y - r, r * 2f, r * 2f);
                    if (fillAlpha > 1)
                    {
                        using (var path = new GraphicsPath())
                        {
                            path.AddEllipse(ellipse);
                            using (var pgb = new PathGradientBrush(path))
                            {
                                pgb.CenterPoint = new PointF(w.X, w.Y);
                                pgb.CenterColor = Color.FromArgb(0, w.Color);
                                pgb.SurroundColors = new Color[] { Color.FromArgb(fillAlpha, w.Color) };
                                g.FillEllipse(pgb, ellipse);
                            }
                        }
                    }

                    using (var pen = new Pen(Color.FromArgb(ringAlpha, w.Color), Theme.Sf(1.4f)))
                    {
                        g.DrawEllipse(pen, ellipse);
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }
        }
    }

    /// <summary>
    /// Faithful C# GDI+ port of 21st.dev cult-ui/grid-beam (#18024) tuned to Kora Cobalt + Silver architectural rails.
    /// Sends soft glowing light beams along horizontal & vertical lattice seams with Gaussian intersection flares.
    /// </summary>
    internal sealed class GridBeamField
    {
        private float _elapsed;
        private float _burstTimer;
        private float _burstDuration = 0.72f;
        private float _burstBoost;

        public float Elapsed { get { return _elapsed; } }
        public bool IsActive { get { return _burstTimer > 0f; } }

        public void TriggerBurst(float boost = 1.0f)
        {
            _burstTimer = _burstDuration;
            _burstBoost = Math.Max(_burstBoost, Math.Min(1.6f, boost));
            AnimationScheduler.Wake();
        }

        public bool Step(float dt)
        {
            if (_burstTimer <= 0f) return false;
            _burstTimer = Math.Max(0f, _burstTimer - dt);
            float bt = _burstTimer / _burstDuration;
            float speedMul = 1f + _burstBoost * bt * 1.15f;
            if (_burstTimer <= 0f) _burstBoost = 0f;
            _elapsed += dt * speedMul;
            if (_elapsed > 3600f) _elapsed -= 3600f;
            return _burstTimer > 0f;
        }

        public float BurstStrength
        {
            get
            {
                if (_burstTimer <= 0f || _burstDuration <= 0.001f) return 0f;
                float bt = _burstTimer / _burstDuration;
                return bt * bt * _burstBoost;
            }
        }

        private static float Gaussian(float x, float sigma)
        {
            return (float)Math.Exp(-(x * x) / (2f * sigma * sigma));
        }

        /// <summary>
        /// Draws traveling horizontal and vertical beams along explicit lattice divider coordinates,
        /// plus Gaussian spark flares wherever an H-beam and V-beam cross a junction.
        /// </summary>
        public void DrawBeamsOnLines(Graphics g, RectangleF area, float[] hLines, float[] vLines, float strength = 1.0f)
        {
            return; // edge flow light removed entirely (user request)
#pragma warning disable 0162
            if (area.Width <= 0f || area.Height <= 0f) return;

            // Idle = no light on the rails. Beams only appear during a burst (click, hotplug,
            // entrance, telemetry pulse) and fade out with it, so borders stay calm at rest.
            float vis = Math.Max(0f, Math.Min(1f, (BurstStrength - 0.06f) / 0.5f));
            vis = vis * vis * (3f - 2f * vis);
            if (vis <= 0.01f) return;

            float elapsed = _elapsed;
            float duration = 5.4f;
            float breathe = 0.86f + 0.22f * (float)Math.Sin(elapsed * 1.45f) + 0.09f * (float)Math.Sin(elapsed * 2.35f);
            float gs = Math.Min(1.55f, strength * (1f + BurstStrength * 0.65f)) * vis;

            Color primary = Theme.Accent;
            Color bright = Theme.AccentBright;
            Color secondary = Theme.Accent; // single signal colour, no grey second beam

            float[] hPos = hLines != null ? new float[hLines.Length] : null;
            float[] vPos = vLines != null ? new float[vLines.Length] : null;

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(area, CombineMode.Intersect);

                // Horizontal seam beams
                if (hLines != null)
                {
                    float coreLen = Math.Max(Theme.Sf(56f), Math.Min(Theme.Sf(170f), area.Width * 0.24f)) * breathe;
                    float bloomH = Theme.Sf(3.8f);
                    for (int r = 0; r < hLines.Length; r++)
                    {
                        float y = hLines[r];
                        if (y < area.Top - 2f || y > area.Bottom + 2f) continue;

                        float speed = 1f + (r % 3) * 0.14f;
                        float offset = r * 0.27f + (r % 2) * 0.37f;
                        float t = ((elapsed * speed) / duration + offset) % 1f;
                        if (r % 2 == 1) t = 1f - t;
                        float x = area.Left + t * area.Width;
                        hPos[r] = x;

                        Color c = (r % 3 == 2) ? secondary : primary;
                        float baseOp = (r % 3 == 2) ? (Theme.IsDark ? 0.34f : 0.24f) : (Theme.IsDark ? 0.62f : 0.42f);
                        DrawHorizontalBeam(g, x, y, coreLen, bloomH, c, bright, baseOp * gs);
                    }
                }

                // Vertical seam beams
                if (vLines != null)
                {
                    float coreLen = Math.Max(Theme.Sf(46f), Math.Min(Theme.Sf(145f), area.Height * 0.32f)) * breathe;
                    float bloomW = Theme.Sf(3.8f);
                    for (int cIdx = 0; cIdx < vLines.Length; cIdx++)
                    {
                        float x = vLines[cIdx];
                        if (x < area.Left - 2f || x > area.Right + 2f) continue;

                        float speed = 1f + (cIdx % 3) * 0.11f;
                        float offset = cIdx * 0.31f + (cIdx % 2) * 0.41f;
                        float t = ((elapsed * speed) / (duration * 1.15f) + offset) % 1f;
                        if (cIdx % 2 == 1) t = 1f - t;
                        float y = area.Top + t * area.Height;
                        vPos[cIdx] = y;

                        Color c = (cIdx % 3 == 1) ? secondary : primary;
                        float baseOp = (cIdx % 3 == 1) ? (Theme.IsDark ? 0.34f : 0.24f) : (Theme.IsDark ? 0.58f : 0.38f);
                        DrawVerticalBeam(g, x, y, coreLen, bloomW, c, bright, baseOp * gs);
                    }
                }

                // Gaussian intersection flares (cult-ui #18024 lines 473-517)
                if (hLines != null && vLines != null)
                {
                    float normW = Math.Max(Theme.Sf(96f), area.Width * 0.25f);
                    float normH = Math.Max(Theme.Sf(72f), area.Height * 0.25f);
                    for (int r = 0; r < hLines.Length; r++)
                    {
                        float iy = hLines[r];
                        float hx = hPos[r];
                        for (int cIdx = 0; cIdx < vLines.Length; cIdx++)
                        {
                            float ix = vLines[cIdx];
                            float vy = vPos[cIdx];

                            float proxH = Gaussian((hx - ix) / normW, 0.28f);
                            float proxV = Gaussian((vy - iy) / normH, 0.28f);
                            float prox = Math.Max(proxH * proxV, Math.Max(proxH, proxV) * 0.26f);
                            if (prox > 0.08f)
                            {
                                LatticeChrome.DrawCrosshair(g, ix, iy, Theme.Sf(4.5f),
                                    Theme.LerpColor(Theme.Crosshair, bright, Math.Min(1f, prox * 1.35f)),
                                    Theme.Sf(1.25f), Math.Min(1f, prox * gs));
                            }
                        }
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }
        }

        private static void DrawHorizontalBeam(Graphics g, float cx, float y, float halfLen, float bloomH,
            Color baseCol, Color brightCol, float op)
        {
            float clampedOp = Math.Max(0f, Math.Min(1f, op));
            if (clampedOp <= 0.02f || halfLen < 4f) return;

            float x1 = cx - halfLen;
            float x2 = cx + halfLen;
            using (var bloomGrad = new LinearGradientBrush(new PointF(x1, y), new PointF(x2, y), Color.Transparent, Color.Transparent))
            {
                var bBlend = new ColorBlend(3);
                bBlend.Positions = new float[] { 0f, 0.5f, 1f };
                bBlend.Colors = new Color[]
                {
                    Color.FromArgb(0, baseCol),
                    Color.FromArgb((int)Math.Round(64f * clampedOp), baseCol),
                    Color.FromArgb(0, baseCol)
                };
                bloomGrad.InterpolationColors = bBlend;
                using (var bloomPen = new Pen(bloomGrad, Math.Max(Theme.Sf(4.5f), bloomH * 1.4f)))
                {
                    g.DrawLine(bloomPen, x1, y, x2, y);
                }
            }

            using (var lgb = new LinearGradientBrush(new PointF(x1, y), new PointF(x2, y), Color.Transparent, Color.Transparent))
            {
                var blend = new ColorBlend(5);
                blend.Positions = new float[] { 0f, 0.22f, 0.50f, 0.78f, 1f };
                blend.Colors = new Color[]
                {
                    Color.FromArgb(0, baseCol),
                    Color.FromArgb((int)Math.Round(135f * clampedOp), baseCol),
                    Color.FromArgb((int)Math.Round(245f * clampedOp), brightCol),
                    Color.FromArgb((int)Math.Round(135f * clampedOp), baseCol),
                    Color.FromArgb(0, baseCol)
                };
                lgb.InterpolationColors = blend;
                using (var pen = new Pen(lgb, Theme.Sf(1.5f)))
                {
                    g.DrawLine(pen, x1, y, x2, y);
                }
            }
        }

        private static void DrawVerticalBeam(Graphics g, float x, float cy, float halfLen, float bloomW,
            Color baseCol, Color brightCol, float op)
        {
            float clampedOp = Math.Max(0f, Math.Min(1f, op));
            if (clampedOp <= 0.02f || halfLen < 4f) return;

            float y1 = cy - halfLen;
            float y2 = cy + halfLen;
            using (var bloomGrad = new LinearGradientBrush(new PointF(x, y1), new PointF(x, y2), Color.Transparent, Color.Transparent))
            {
                var bBlend = new ColorBlend(3);
                bBlend.Positions = new float[] { 0f, 0.5f, 1f };
                bBlend.Colors = new Color[]
                {
                    Color.FromArgb(0, baseCol),
                    Color.FromArgb((int)Math.Round(64f * clampedOp), baseCol),
                    Color.FromArgb(0, baseCol)
                };
                bloomGrad.InterpolationColors = bBlend;
                using (var bloomPen = new Pen(bloomGrad, Math.Max(Theme.Sf(4.5f), bloomW * 1.4f)))
                {
                    g.DrawLine(bloomPen, x, y1, x, y2);
                }
            }

            using (var lgb = new LinearGradientBrush(new PointF(x, y1), new PointF(x, y2), Color.Transparent, Color.Transparent))
            {
                var blend = new ColorBlend(5);
                blend.Positions = new float[] { 0f, 0.22f, 0.50f, 0.78f, 1f };
                blend.Colors = new Color[]
                {
                    Color.FromArgb(0, baseCol),
                    Color.FromArgb((int)Math.Round(135f * clampedOp), baseCol),
                    Color.FromArgb((int)Math.Round(245f * clampedOp), brightCol),
                    Color.FromArgb((int)Math.Round(135f * clampedOp), baseCol),
                    Color.FromArgb(0, baseCol)
                };
                lgb.InterpolationColors = blend;
                using (var pen = new Pen(lgb, Theme.Sf(1.5f)))
                {
                    g.DrawLine(pen, x, y1, x, y2);
                }
            }
        }
    }

    internal static class LatticeChrome
    {
        private sealed class CardSurface
        {
            public Bitmap Image;
            public Color Fill, Sheen;
            public float Radius;
        }

        // Rounded masks and gradients are rasterized once at device resolution. During
        // scrolling a translated card can reuse exactly the same pixels.
        private static readonly List<CardSurface> Surfaces = new List<CardSurface>();
        private static int surfacePixels;
        private const int MaxSurfacePixels = 6000000;

        static LatticeChrome()
        {
            Theme.ThemeChanged += delegate
            {
                ClearCaches();
            };
        }

        internal static void ClearCaches()
        {
            for (int i = 0; i < Surfaces.Count; i++)
            {
                try { Surfaces[i].Image.Dispose(); } catch (Exception) { }
            }
            Surfaces.Clear();
            surfacePixels = 0;
            for (int i = 0; i < SpotTextures.Count; i++)
            {
                try { SpotTextures[i].Image.Dispose(); } catch (Exception) { }
            }
            SpotTextures.Clear();
        }

        private static void DrawCardSurface(Graphics g, Rectangle bounds, float radius, Color fill, Color sheen)
        {
            var keySize = bounds.Size;
            for (int i = 0; i < Surfaces.Count; i++)
            {
                CardSurface entry = Surfaces[i];
                if (entry.Image.Size == keySize && entry.Fill == fill && entry.Sheen == sheen && entry.Radius == radius)
                {
                    g.DrawImageUnscaled(entry.Image, bounds.Location);
                    return;
                }
            }
            long pixels = (long)bounds.Width * bounds.Height;
            if (pixels > MaxSurfacePixels / 2 || (fill != Theme.CardSurface && fill != Theme.Card && fill != Theme.Well))
            {
                PaintCardSurface(g, bounds, radius, fill, sheen);
                return;
            }
            while (Surfaces.Count >= 20 || surfacePixels + pixels > MaxSurfacePixels)
            {
                Bitmap old = Surfaces[0].Image;
                surfacePixels -= old.Width * old.Height;
                old.Dispose();
                Surfaces.RemoveAt(0);
            }
            var image = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(image))
            {
                sg.SmoothingMode = SmoothingMode.AntiAlias;
                PaintCardSurface(sg, new Rectangle(Point.Empty, keySize), radius, fill, sheen);
            }
            Surfaces.Add(new CardSurface { Image = image, Fill = fill, Sheen = sheen, Radius = radius });
            surfacePixels += (int)pixels;
            g.DrawImageUnscaled(image, bounds.Location);
        }

        private static void PaintCardSurface(Graphics g, Rectangle bounds, float radius, Color fill, Color sheen)
        {
            if (g == null || bounds.Width < 2 || bounds.Height < 2) return;
            var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            using (GraphicsPath path = KoraChrome.Chamfer(rect, radius))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                float height = Math.Min(rect.Height * .42f, Theme.Sf(68f));
                if (sheen.A == 0 || height <= 4f || rect.Height <= 4f) return;
                // FillPath with a ColorBlend avoids g.SetClip(GraphicsPath) / GpRegion churn on Win11 26H2 gdiplus.dll
                float stop = Math.Max(0.05f, Math.Min(0.95f, height / rect.Height));
                using (var gradient = new LinearGradientBrush(rect, sheen, Color.FromArgb(0, Color.White), LinearGradientMode.Vertical))
                {
                    var cb = new ColorBlend(3);
                    cb.Colors = new Color[] { sheen, Color.FromArgb(0, Color.White), Color.FromArgb(0, Color.White) };
                    cb.Positions = new float[] { 0f, stop, 1f };
                    gradient.InterpolationColors = cb;
                    g.FillPath(gradient, path);
                }
            }
        }

        private sealed class SpotTexture
        {
            public Color Color;
            public int Alpha;
            public int Diameter;
            public Bitmap Image;
        }

        private static readonly List<SpotTexture> SpotTextures = new List<SpotTexture>();
        private static Bitmap GetSpotTexture(Color color, int strength, int diameter)
        {
            foreach (var cached in SpotTextures)
                if (cached.Diameter == diameter && cached.Color == color && cached.Alpha == strength) return cached.Image;
            if (SpotTextures.Count >= 24)
            {
                SpotTextures[0].Image.Dispose();
                SpotTextures.RemoveAt(0);
            }
            // Add a 1px transparent margin around the circle so WrapMode.Clamp stays 100% transparent outside radius
            int texSize = diameter + 2;
            var image = new Bitmap(texSize, texSize, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var rect = new RectangleF(1f, 1f, diameter, diameter);
            using (Graphics sg = Graphics.FromImage(image))
            using (var path = new GraphicsPath())
            {
                sg.Clear(Color.Transparent);
                sg.SmoothingMode = SmoothingMode.AntiAlias;
                path.AddEllipse(rect);
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = Color.FromArgb(strength, color);
                    brush.SurroundColors = new Color[] { Color.FromArgb(0, color) };
                    sg.FillEllipse(brush, rect);
                }
            }
            SpotTextures.Add(new SpotTexture { Color = color, Alpha = strength, Diameter = diameter, Image = image });
            return image;
        }

        /// <summary>
        /// Draws a Dashboard 10 (#1604) architectural lattice container: crisp 1px outer border,
        /// subtle inner highlight, optional pointer surface spotlight + border-only spotlight (#1652),
        /// and precision corner + survey crosshairs (#26797).
        /// </summary>
        public static void DrawLatticeCard(
            Graphics g,
            Rectangle bounds,
            Color fill,
            Color border,
            PointerSpotlightTracker spotlight,
            Color spotlightColor,
            bool active,
            bool drawCrosshairs = true,
            float cornerRadiusDip = 4f)
        {
            if (bounds.Width < 4 || bounds.Height < 4) return;
            var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
            // Kora v2.4 Bento rounded tile radius (16 DIP unified floor for clean rounded Bento cards)
            // Kora creative v9: unified VIS chamfer for every lattice card
            float bentoDip = 8f;
            float radius = Theme.Sf(bentoDip);

            using (GraphicsPath path = KoraChrome.Chamfer(rect, radius))
            {
                Color sheen = Theme.IsDark ? Color.FromArgb(active ? 16 : 6, active ? spotlightColor : Color.White) : Color.Transparent;
                DrawCardSurface(g, bounds, radius, fill, sheen);

                // Springy pointer-following surface radial spotlight (#47560 + #26797)
                float spotAlpha = 0f;
                if (spotlight != null && spotlight.Alpha > 0.01f)
                {
                    float pad = Theme.Sf(170f);
                    if (spotlight.X >= rect.Left - pad && spotlight.X <= rect.Right + pad &&
                        spotlight.Y >= rect.Top - pad && spotlight.Y <= rect.Bottom + pad)
                    {
                        spotAlpha = spotlight.Alpha;
                        DrawSurfaceSpotlightClipped(g, path, spotlight.X, spotlight.Y, Theme.Sf(180f), spotlightColor, spotAlpha);
                    }
                }

                // Subtle Bento hairline border
                if (border.A > 0)
                {
                    Color softBorder = active ? border : Theme.WithAlpha(border, Theme.IsDark ? 150 : 190);
                    using (var pen = new Pen(softBorder, active ? Theme.Sf(1.25f) : 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }

                // Border-only cursor spotlight (#1652 ibelick)
                if (spotAlpha > 0.01f)
                {
                    DrawBorderSpotlight(g, path, spotlight.X, spotlight.Y, Theme.Sf(145f), spotlightColor, spotAlpha);
                }
            }

            // Rounded Bento cards omit legacy sharp-corner + crosshairs for clean tactile geometry
        }

        public static void DrawCardLight(Graphics g, Rectangle bounds, PointerSpotlightTracker spot, Color color,
            bool crosshairs, float cornerRadiusDip)
        {
            if (g == null || spot == null || spot.Alpha <= .01f || bounds.Width < 4 || bounds.Height < 4) return;
            float radius = Theme.Sf(180f);
            var glow = new RectangleF(spot.X - radius, spot.Y - radius, radius * 2, radius * 2);
            if (!glow.IntersectsWith(bounds)) return;
            var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
            float cardRadius = Theme.Sf(cornerRadiusDip <= 6f ? 16f : cornerRadiusDip);
            using (var path = Theme.CreateRoundedRect(rect, cardRadius))
            {
                DrawSurfaceSpotlightClipped(g, path, spot.X, spot.Y, radius, color, spot.Alpha);
                DrawBorderSpotlight(g, path, spot.X, spot.Y, Theme.Sf(145f), color, spot.Alpha);
            }
        }

        public static void DrawSurfaceSpotlightClipped(Graphics g, GraphicsPath clipPath, float cx, float cy,
            float radius, Color color, float alpha)
        {
            if (g == null || clipPath == null || clipPath.PointCount < 2) return;
            if (alpha <= 0.01f || radius < 8f || float.IsNaN(cx) || float.IsNaN(cy) || float.IsInfinity(cx) || float.IsInfinity(cy)) return;
            RectangleF card = clipPath.GetBounds();
            if (card.Width < 2f || card.Height < 2f) return;
            int diameter = Math.Max(2, (int)Math.Round(radius * 2f));
            var rect = new Rectangle((int)Math.Round(cx - radius), (int)Math.Round(cy - radius), diameter, diameter);
            if (!card.IntersectsWith(rect)) return;

            // Quantize alpha into ~16 buckets and fill clipPath directly with a clamped TextureBrush.
            // This eliminates g.SetClip(GraphicsPath) + g.Save()/g.Restore() which triggered a native
            // GdipGetClip AccessViolationException (0xC0000005) on Windows 11 26H2 gdiplus.dll (Issue #1).
            float clampedAlpha = Math.Max(0f, Math.Min(1f, alpha));
            int baseStrength = Theme.IsDark ? 38 : 22;
            int rawStrength = (int)Math.Round(baseStrength * clampedAlpha);
            int quantizedStrength = Math.Max(2, ((rawStrength + 1) / 2) * 2);
            Bitmap tile = GetSpotTexture(color, quantizedStrength, diameter);
            using (var tb = new TextureBrush(tile, WrapMode.Clamp))
            {
                tb.TranslateTransform(rect.X - 1f, rect.Y - 1f);
                g.FillPath(tb, clipPath);
            }
        }

        public static void DrawBorderSpotlight(Graphics g, GraphicsPath borderPath, float cx, float cy,
            float radius, Color color, float alpha)
        {
            return; // cursor-following border glow removed
#pragma warning disable 0162
            if (g == null || borderPath == null || borderPath.PointCount < 2) return;
            if (alpha <= 0.01f || radius < 8f || float.IsNaN(cx) || float.IsNaN(cy) || float.IsInfinity(cx) || float.IsInfinity(cy)) return;
            var rect = new RectangleF(cx - radius, cy - radius, radius * 2f, radius * 2f);
            RectangleF bounds = borderPath.GetBounds();
            if (bounds.Width < 2f || bounds.Height < 2f || !bounds.IntersectsWith(rect)) return;
            bounds.Inflate(-Theme.Sf(12f), -Theme.Sf(12f));
            if (bounds.Width > 0f && bounds.Height > 0f && bounds.Contains(rect)) return;

            // PathGradientBrush already fades to alpha=0 outside 'rect', so drawing directly avoids
            // g.Save()/g.SetClip()/g.Restore() and never invokes GdipGetClip on OnPaint Graphics (Issue #1).
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(rect);
                using (var gradient = new PathGradientBrush(path))
                {
                    Color core = Theme.IsDark ? Theme.AccentBright : color;
                    gradient.CenterColor = Color.FromArgb(Math.Min(255, (int)Math.Round((Theme.IsDark ? 210f : 165f) * Math.Max(0f, Math.Min(1f, alpha)))), core);
                    gradient.SurroundColors = new Color[] { Color.FromArgb(0, color) };
                    using (var pen = new Pen(gradient, Theme.Sf(1.45f)))
                        g.DrawPath(pen, borderPath);
                }
            }
        }

        public static void DrawCornerCrosshairs(Graphics g, RectangleF rect, float armLen, Color color, float glowStrength)
        {
            DrawCrosshair(g, rect.Left, rect.Top, armLen, color, Theme.Sf(1.05f), glowStrength);
            DrawCrosshair(g, rect.Right, rect.Top, armLen, color, Theme.Sf(1.05f), glowStrength);
            DrawCrosshair(g, rect.Left, rect.Bottom, armLen, color, Theme.Sf(1.05f), glowStrength);
            DrawCrosshair(g, rect.Right, rect.Bottom, armLen, color, Theme.Sf(1.05f), glowStrength);
        }

        public static void DrawCrosshair(Graphics g, float x, float y, float armLen, Color color, float strokeWidth, float glowStrength)
        {
            if (glowStrength > 0.05f)
            {
                float gClamped = Math.Min(1f, glowStrength);
                float rOuter = armLen * (1.25f + gClamped * 0.55f);
                float rInner = armLen * 0.72f;
                int aOuter = (int)Math.Round(gClamped * (Theme.IsDark ? 48f : 32f));
                int aInner = (int)Math.Round(gClamped * (Theme.IsDark ? 115f : 78f));
                using (var bOuter = new SolidBrush(Color.FromArgb(Math.Max(0, Math.Min(255, aOuter)), Theme.Accent)))
                using (var bInner = new SolidBrush(Color.FromArgb(Math.Max(0, Math.Min(255, aInner)), Theme.AccentBright)))
                {
                    g.FillEllipse(bOuter, x - rOuter, y - rOuter, rOuter * 2f, rOuter * 2f);
                    g.FillEllipse(bInner, x - rInner, y - rInner, rInner * 2f, rInner * 2f);
                }
            }

            using (var pen = new Pen(color, strokeWidth))
            {
                g.DrawLine(pen, x - armLen, y, x + armLen, y);
                g.DrawLine(pen, x, y - armLen, x, y + armLen);
            }
        }

        /// <summary>
        /// Draws a Dashboard 10 (#1604) 4px double-line architectural gutter between joined lattice bands.
        /// </summary>
        public static void DrawDoubleGutterH(Graphics g, float x1, float x2, float yCenter, float thickness)
        {
            float half = thickness * 0.5f;
            using (var bg = new SolidBrush(Theme.GutterBg))
            {
                g.FillRectangle(bg, x1, yCenter - half, x2 - x1, thickness);
            }
            // doubled hairlines removed: adjacent cards already draw their own border
        }

        /// <summary>
        /// Draws a Dashboard 10 (#1604) sharp micro-spike sparkline with subtle under-wash and animated live frontier beacon.
        /// </summary>
        public static void DrawMicroSpikeSparkline(Graphics g, RectangleF plot, double[] values, double fixedMax,
            Color strokeColor, float pulsePhase)
        {
            if (plot.Width < 16f || plot.Height < 8f) return;

            // Subtle baseline
            using (var basePen = new Pen(Theme.WithAlpha(Theme.HairlineStrong, Theme.IsDark ? 120 : 150), 1f))
            {
                g.DrawLine(basePen, plot.Left, plot.Bottom - 0.5f, plot.Right, plot.Bottom - 0.5f);
            }

            if (values == null || values.Length < 2) return;

            int count = Math.Min(values.Length, 28);
            int offset = values.Length - count;
            double maxVal = fixedMax > 0.0 ? fixedMax : 1.0;
            if (fixedMax <= 0.0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (values[offset + i] > maxVal) maxVal = values[offset + i];
                }
                maxVal *= 1.18;
            }

            var pts = new PointF[count];
            var poly = new PointF[count + 2];
            float usableH = Math.Max(4f, plot.Height - Theme.Sf(3f));
            for (int i = 0; i < count; i++)
            {
                float nx = count > 1 ? (i / (float)(count - 1)) : 1f;
                double val = Math.Max(0.0, values[offset + i]);
                float ny = (float)Math.Max(0.0, Math.Min(1.0, val / maxVal));
                float px = plot.Left + nx * plot.Width;
                float py = plot.Bottom - Theme.Sf(1.5f) - ny * usableH;
                pts[i] = new PointF(px, py);
                poly[i] = pts[i];
            }
            poly[count] = new PointF(plot.Right, plot.Bottom - 0.5f);
            poly[count + 1] = new PointF(plot.Left, plot.Bottom - 0.5f);

            using (var lg = new LinearGradientBrush(
                new PointF(plot.Left, plot.Top),
                new PointF(plot.Left, plot.Bottom),
                Color.FromArgb(Theme.IsDark ? 48 : 34, strokeColor),
                Color.FromArgb(0, strokeColor)))
            {
                g.FillPolygon(lg, poly);
            }

            using (var pen = new Pen(strokeColor, Theme.Sf(1.35f)))
            {
                pen.LineJoin = LineJoin.Miter;
                g.DrawLines(pen, pts);
            }

            // Live frontier sonar beacon dot
            PointF tip = pts[pts.Length - 1];
            float sonar = pulsePhase % 1f;
            float ringR = Theme.Sf(2.2f) + sonar * Theme.Sf(5.2f);
            int ringA = (int)Math.Round((1f - sonar) * (1f - sonar) * (Theme.IsDark ? 170f : 130f));
            if (ringA > 4)
            {
                using (var rp = new Pen(Color.FromArgb(ringA, strokeColor), Theme.Sf(1.1f)))
                {
                    g.DrawEllipse(rp, tip.X - ringR, tip.Y - ringR, ringR * 2f, ringR * 2f);
                }
            }
            float dotR = Theme.Sf(2.3f);
            using (var db = new SolidBrush(Theme.IsDark ? Theme.AccentBright : strokeColor))
            {
                g.FillEllipse(db, tip.X - dotR, tip.Y - dotR, dotR * 2f, dotR * 2f);
            }
        }

        /// <summary>
        /// Draws a Dashboard 10 (#1604) bottom-edge focused traveling beam (monochrome/cobalt, zero rainbow slop).
        /// </summary>
        public static void DrawFocusedBottomBeam(Graphics g, RectangleF rect, float phase, Color color, float intensity)
        {
            return; // focused input bottom-edge travelling beam removed
#pragma warning disable 0162
            if (intensity <= 0.01f || rect.Width < 20f) return;
            float t = phase % 1f;
            float cx = rect.Left + t * rect.Width;
            float halfLen = Math.Max(Theme.Sf(28f), rect.Width * 0.22f);
            float y = rect.Bottom - 0.5f;

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(new RectangleF(rect.X + 2f, rect.Bottom - Theme.Sf(3f), Math.Max(1f, rect.Width - 4f), Theme.Sf(4f)), CombineMode.Intersect);
                using (var lg = new LinearGradientBrush(
                    new PointF(cx - halfLen, y),
                    new PointF(cx + halfLen, y),
                    Color.Transparent,
                    Color.Transparent))
                {
                    var cb = new ColorBlend(3);
                    cb.Positions = new float[] { 0f, 0.5f, 1f };
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(0, color),
                        Color.FromArgb((int)Math.Round(230f * intensity), Theme.IsDark ? Theme.AccentBright : color),
                        Color.FromArgb(0, color)
                    };
                    lg.InterpolationColors = cb;
                    using (var pen = new Pen(lg, Theme.Sf(1.8f)))
                    {
                        g.DrawLine(pen, cx - halfLen, y, cx + halfLen, y);
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }
        }
    }
}
