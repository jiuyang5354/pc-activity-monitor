using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal static class CubicBezier
    {
        public static float Sample(float x1, float y1, float x2, float y2, float t)
        {
            if (t <= 0f)
                return 0f;
            if (t >= 1f)
                return 1f;

            double lower = 0.0;
            double upper = 1.0;
            double u = t;

            for (int i = 0; i < 8; i++)
            {
                double error = Coordinate(x1, x2, u) - t;
                if (Math.Abs(error) <= 1e-7)
                    return ClampUnit(Coordinate(y1, y2, u));

                if (error < 0.0)
                    lower = u;
                else
                    upper = u;

                double v = 1.0 - u;
                double slope = 3.0 * (v * v * x1 + 2.0 * v * u * (x2 - x1)
                    + u * u * (1.0 - x2));
                if (Math.Abs(slope) < 1e-7)
                    break;

                double next = u - error / slope;
                if (next <= lower || next >= upper)
                    break;
                u = next;
            }

            for (int i = 0; i < 24; i++)
            {
                u = (lower + upper) * 0.5;
                if (Coordinate(x1, x2, u) < t)
                    lower = u;
                else
                    upper = u;
            }

            return ClampUnit(Coordinate(y1, y2, (lower + upper) * 0.5));
        }

        public static float EaseOut(float t)
        {
            return Sample(0.22f, 1f, 0.36f, 1f, t);
        }

        public static float EaseOdometer(float t)
        {
            return Sample(0.16f, 1f, 0.3f, 1f, t);
        }

        public static float EaseSwitch(float t)
        {
            return Sample(0.26f, 0.75f, 0.38f, 0.45f, t);
        }

        public static float EaseOutStrong(float t)
        {
            return Sample(0.23f, 1f, 0.32f, 1f, t);
        }

        public static float EaseDrawer(float t)
        {
            return Sample(0.32f, 0.72f, 0f, 1f, t);
        }

        public static float EaseTweenly(float t)
        {
            return Sample(0.22f, 1f, 0.36f, 1f, t);
        }

        public static float EaseInOutCubic(float t)
        {
            if (t <= 0f)
                return 0f;
            if (t >= 1f)
                return 1f;
            return t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) * 0.5f;
        }

        private static double Coordinate(float p1, float p2, double u)
        {
            double v = 1.0 - u;
            return 3.0 * v * v * u * p1 + 3.0 * v * u * u * p2 + u * u * u;
        }

        private static float ClampUnit(double value)
        {
            return (float)Math.Max(0.0, Math.Min(1.0, value));
        }
    }

    internal sealed class SpringValue
    {
        private const float MaxStep = 0.008f;
        private const float RestDistance = 0.001f;
        private const float RestSpeed = 0.001f;

        private readonly float stiffness;
        private readonly float damping;
        private float target;
        private float velocity;

        public SpringValue(float initial, float stiffness, float damping)
        {
            this.stiffness = stiffness;
            this.damping = damping;
            Snap(initial);
        }

        public static SpringValue Moderate(float initial)
        {
            return new SpringValue(initial, 420f, 34f);
        }

        public static SpringValue Snappy(float initial)
        {
            return new SpringValue(initial, 520f, 36f);
        }

        public static SpringValue Smooth(float initial)
        {
            return new SpringValue(initial, 260f, 28f);
        }

        public static SpringValue SidebarGlide(float initial)
        {
            return new SpringValue(initial, 300f, 30f);
        }

        public static SpringValue ButtonTactile(float initial)
        {
            return new SpringValue(initial, 400f, 24f);
        }

        public static SpringValue CheckDraw(float initial)
        {
            return new SpringValue(initial, 300f, 25f);
        }

        public float Value { get; private set; }

        public float Target
        {
            get { return target; }
            set
            {
                if (target == value)
                    return;

                target = value;
                IsSettled = false;
            }
        }

        public float Velocity
        {
            get { return velocity; }
            set
            {
                velocity = value;
                if (value != 0f)
                    IsSettled = false;
            }
        }

        public bool IsSettled { get; private set; }

        public void Snap(float value)
        {
            Value = value;
            target = value;
            velocity = 0f;
            IsSettled = true;
        }

        public bool Step(float dt)
        {
            if (IsSettled)
                return false;
            if (!(dt > 0f) || float.IsInfinity(dt))
                return true;

            double remaining = dt;
            while (remaining > 0.0)
            {
                float step = (float)Math.Min(MaxStep, remaining);
                float acceleration = stiffness * (target - Value) - damping * velocity;
                velocity += acceleration * step;
                Value += velocity * step;

                if (Math.Abs(target - Value) <= RestDistance && Math.Abs(velocity) <= RestSpeed)
                {
                    Snap(target);
                    return false;
                }

                remaining -= step;
            }

            return true;
        }
    }

    internal sealed class TweenValue
    {
        private float start;
        private float elapsed;
        private float duration;
        private Func<float, float> easing;

        public TweenValue(float initial, float durationSeconds, Func<float, float> easing)
        {
            duration = durationSeconds;
            this.easing = easing;
            Snap(initial);
        }

        public float Value { get; private set; }
        public float Target { get; private set; }
        public bool IsActive { get; private set; }

        public void AnimateTo(float target, float durationSeconds, Func<float, float> easing)
        {
            if (Value == target || !(durationSeconds > 0f))
            {
                Snap(target);
                return;
            }

            start = Value;
            Target = target;
            elapsed = 0f;
            duration = durationSeconds;
            this.easing = easing;
            IsActive = true;
        }

        public void Snap(float value)
        {
            start = value;
            Value = value;
            Target = value;
            elapsed = 0f;
            IsActive = false;
        }

        public bool Step(float dt)
        {
            if (!IsActive)
                return false;
            if (!(dt > 0f))
                return true;

            elapsed += dt;
            if (elapsed >= duration)
            {
                Snap(Target);
                return false;
            }

            float progress = elapsed / duration;
            float amount = easing == null ? progress : easing(progress);
            Value = start + (Target - start) * amount;
            return true;
        }
    }

    internal sealed class ColorTween
    {
        private readonly TweenValue progress = new TweenValue(0f, 0f, null);
        private Color start;

        public ColorTween(Color initial)
        {
            Snap(initial);
        }

        public Color Value { get; private set; }
        public Color Target { get; private set; }

        public bool IsActive
        {
            get { return progress.IsActive; }
        }

        public void AnimateTo(Color target, float durationSeconds)
        {
            if (Value.ToArgb() == target.ToArgb() || !(durationSeconds > 0f))
            {
                Snap(target);
                return;
            }

            start = Value;
            Target = target;
            progress.Snap(0f);
            progress.AnimateTo(1f, durationSeconds, CubicBezier.EaseOut);
        }

        public void Snap(Color value)
        {
            start = value;
            Value = value;
            Target = value;
            progress.Snap(0f);
        }

        public bool Step(float dt)
        {
            if (!progress.IsActive)
                return false;

            bool active = progress.Step(dt);
            Value = active ? Theme.LerpColor(start, Target, progress.Value) : Target;
            return active;
        }
    }

    internal static class MonotoneSpline
    {
        public static PointF[] ComputeCurve(double[] data, double minVal, double maxVal)
        {
            if (data == null || data.Length == 0)
                return new PointF[0];

            int last = data.Length - 1;
            double span = maxVal - minVal;
            double[] values = new double[data.Length];
            for (int i = 0; i < data.Length; i++)
                values[i] = span <= 1e-9 ? 0.5 : ClampUnit((data[i] - minVal) / span);

            if (last == 0)
                return new PointF[] { new PointF(0f, (float)values[0]) };

            double[] slopes = new double[last];
            double[] tangents = new double[data.Length];
            for (int i = 0; i < last; i++)
                slopes[i] = values[i + 1] - values[i];

            if (last == 1)
            {
                tangents[0] = slopes[0];
                tangents[1] = slopes[0];
            }
            else
            {
                for (int i = 1; i < last; i++)
                {
                    double left = slopes[i - 1];
                    double right = slopes[i];
                    double limit = Math.Min(Math.Abs(left), Math.Abs(right));
                    limit = Math.Min(limit, Math.Abs(left + right) / 4.0);
                    tangents[i] = (Math.Sign(left) + Math.Sign(right)) * limit;
                }

                tangents[0] = (3.0 * slopes[0] - tangents[1]) / 2.0;
                tangents[last] = (3.0 * slopes[last - 1] - tangents[last - 1]) / 2.0;
            }

            int samples = Math.Max(1, Math.Min(16, (int)Math.Round(128.0 / last,
                MidpointRounding.AwayFromZero)));
            PointF[] curve = new PointF[last * samples + 1];
            for (int i = 0; i < last; i++)
            {
                for (int j = 0; j < samples; j++)
                {
                    double t = (double)j / samples;
                    double t2 = t * t;
                    double t3 = t2 * t;
                    double y = (2.0 * t3 - 3.0 * t2 + 1.0) * values[i]
                        + (t3 - 2.0 * t2 + t) * tangents[i]
                        + (-2.0 * t3 + 3.0 * t2) * values[i + 1]
                        + (t3 - t2) * tangents[i + 1];
                    curve[i * samples + j] = new PointF((float)((i + t) / last),
                        (float)ClampUnit(y));
                }
            }

            curve[curve.Length - 1] = new PointF(1f, (float)values[last]);
            return curve;
        }

        public static float HeightAt(PointF[] shape, float x)
        {
            if (shape == null || shape.Length == 0)
                return 0.5f;

            int lower = 0;
            int upper = shape.Length - 1;
            if (x <= shape[lower].X)
                return shape[lower].Y;
            if (x >= shape[upper].X)
                return shape[upper].Y;

            while (upper - lower > 1)
            {
                int middle = lower + (upper - lower) / 2;
                if (shape[middle].X <= x)
                    lower = middle;
                else
                    upper = middle;
            }

            PointF left = shape[lower];
            PointF right = shape[upper];
            float progress = (x - left.X) / (right.X - left.X);
            return left.Y + (right.Y - left.Y) * progress;
        }

        public static PointF[] Morph(PointF[] fromShape, PointF[] toShape, float progress)
        {
            float amount = (float)ClampUnit(progress);
            PointF[] result = new PointF[65];
            for (int i = 0; i < result.Length; i++)
            {
                float x = i / 64f;
                float from = HeightAt(fromShape, x);
                float to = HeightAt(toShape, x);
                result[i] = new PointF(x, from + (to - from) * amount);
            }

            return result;
        }

        private static double ClampUnit(double value)
        {
            return Math.Max(0.0, Math.Min(1.0, value));
        }
    }

    internal sealed class RollingNumberAnimator
    {
        private const float Duration = 0.30f;
        private static readonly string[] DigitGlyphs = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };

        private sealed class Slot
        {
            public char Character;
            public bool IsDigit;
            public int Key;
            public float Start;
            public float End;
        }

        private Slot[] slots = new Slot[0];
        private readonly float[] digitWidths = new float[10];
        private Font measuredFont;
        private float measuredDpiX, measuredDpiY, digitWidth, lineHeight, totalWidth;
        private TextRenderingHint measuredHint;
        private Slot[] measuredSlots;
        private float[] widths = new float[0];
        private string currentText = string.Empty;
        private float elapsed = Duration;

        public string CurrentText
        {
            get { return currentText; }
        }

        public void SetValue(string text, int trendHint)
        {
            text = text ?? string.Empty;
            if (string.Equals(currentText, text, StringComparison.Ordinal))
                return;

            int direction = Math.Sign(trendHint);
            if (direction == 0)
            {
                double previous;
                double next;
                if (TryReadNumber(currentText, out previous) && TryReadNumber(text, out next))
                    direction = next.CompareTo(previous);
            }

            Dictionary<int, Slot> previousDigits = new Dictionary<int, Slot>();
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].IsDigit)
                    previousDigits.Add(slots[i].Key, slots[i]);
            }

            Slot[] nextSlots = BuildSlots(text);
            float progress = CubicBezier.EaseOdometer(elapsed / Duration);
            bool moving = false;
            for (int i = 0; i < nextSlots.Length; i++)
            {
                Slot next = nextSlots[i];
                Slot previous;
                if (!next.IsDigit || !previousDigits.TryGetValue(next.Key, out previous))
                    continue;

                float position = PositionAt(previous, progress);
                if (Math.Abs(position - previous.End) < 0.0001f)
                    position = previous.Character - '0';

                float start = position % 10f;
                if (start < 0f)
                    start += 10f;

                float delta = next.End - start;
                if (next.Character == previous.Character || direction == 0)
                {
                    if (delta > 5f)
                        delta -= 10f;
                    else if (delta < -5f)
                        delta += 10f;
                }
                else if (direction > 0 && delta < 0f)
                {
                    delta += 10f;
                }
                else if (direction < 0 && delta > 0f)
                {
                    delta -= 10f;
                }

                if (Math.Abs(delta) < 0.0001f)
                    continue;

                next.Start = start;
                next.End = start + delta;
                moving = true;
            }

            slots = nextSlots;
            currentText = text;
            elapsed = moving ? 0f : Duration;
        }

        public void Snap(string text)
        {
            currentText = text ?? string.Empty;
            slots = BuildSlots(currentText);
            elapsed = Duration;
        }

        public bool Step(float dt)
        {
            if (elapsed < Duration && dt > 0f)
                elapsed = Math.Min(Duration, elapsed + dt);

            return elapsed < Duration;
        }

        public void Draw(Graphics g, RectangleF bounds, Font font, Color color,
            ContentAlignment alignment)
        {
            if (slots.Length == 0 || bounds.Width <= 0f || bounds.Height <= 0f)
                return;

            bool rolling = elapsed < Duration;
            float progress = rolling ? CubicBezier.EaseOdometer(elapsed / Duration) : 1f;
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(bounds, CombineMode.Intersect);
                g.TextRenderingHint = rolling
                    ? TextRenderingHint.AntiAliasGridFit
                    : TextRenderingHint.ClearTypeGridFit;

                using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
                using (SolidBrush brush = new SolidBrush(color))
                {
                    format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces
                        | StringFormatFlags.NoWrap;

                    MeasureSlots(g, font, format);
                    float x = bounds.Left;
                    float y = bounds.Top;
                    const ContentAlignment Center = ContentAlignment.TopCenter
                        | ContentAlignment.MiddleCenter | ContentAlignment.BottomCenter;
                    const ContentAlignment Right = ContentAlignment.TopRight
                        | ContentAlignment.MiddleRight | ContentAlignment.BottomRight;
                    const ContentAlignment Middle = ContentAlignment.MiddleLeft
                        | ContentAlignment.MiddleCenter | ContentAlignment.MiddleRight;
                    const ContentAlignment Bottom = ContentAlignment.BottomLeft
                        | ContentAlignment.BottomCenter | ContentAlignment.BottomRight;

                    if ((alignment & Center) != 0)
                        x += (bounds.Width - totalWidth) * 0.5f;
                    else if ((alignment & Right) != 0)
                        x += bounds.Width - totalWidth;

                    if ((alignment & Middle) != 0)
                        y += (bounds.Height - lineHeight) * 0.5f;
                    else if ((alignment & Bottom) != 0)
                        y += bounds.Height - lineHeight;

                    for (int i = 0; i < slots.Length; i++)
                    {
                        Slot slot = slots[i];
                        if (!slot.IsDigit)
                        {
                            brush.Color = color;
                            g.DrawString(slot.Character.ToString(), font, brush, x, y, format);
                        }
                        else if (!rolling || slot.Start == slot.End)
                        {
                            int digit = slot.Character - '0';
                            brush.Color = color;
                            g.DrawString(DigitGlyphs[digit], font, brush,
                                x + (digitWidth - digitWidths[digit]) * 0.5f, y, format);
                        }
                        else
                        {
                            GraphicsState slotState = g.Save();
                            try
                            {
                                g.SetClip(new RectangleF(x, y, digitWidth, lineHeight),
                                    CombineMode.Intersect);
                                float position = PositionAt(slot, progress);
                                int lower = (int)Math.Floor(position);
                                DrawDigit(g, lower, position - lower, x, y, digitWidth,
                                    digitWidths, lineHeight, font, color, brush, format);
                                DrawDigit(g, lower + 1, position - lower - 1f, x, y, digitWidth,
                                    digitWidths, lineHeight, font, color, brush, format);
                            }
                            finally
                            {
                                g.Restore(slotState);
                            }
                        }

                        x += widths[i];
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void MeasureSlots(Graphics g, Font font, StringFormat format)
        {
            float dpiX = g.DpiX, dpiY = g.DpiY;
            if (measuredFont != font || measuredDpiX != dpiX || measuredDpiY != dpiY || measuredHint != g.TextRenderingHint)
            {
                measuredFont = font;
                measuredDpiX = dpiX;
                measuredDpiY = dpiY;
                measuredHint = g.TextRenderingHint;
                digitWidth = 0f;
                for (int i = 0; i < digitWidths.Length; i++)
                {
                    digitWidths[i] = g.MeasureString(DigitGlyphs[i], font, PointF.Empty, format).Width;
                    digitWidth = Math.Max(digitWidth, digitWidths[i]);
                }
                lineHeight = font.GetHeight(g);
                measuredSlots = null;
            }
            if (measuredSlots == slots) return;
            if (widths.Length != slots.Length) widths = new float[slots.Length];
            totalWidth = 0f;
            for (int i = 0; i < slots.Length; i++)
            {
                Slot slot = slots[i];
                widths[i] = slot.IsDigit ? digitWidth : g.MeasureString(slot.Character.ToString(), font, PointF.Empty, format).Width;
                totalWidth += widths[i];
            }
            measuredSlots = slots;
        }

        private static void DrawDigit(Graphics g, int index, float offset, float x, float y,
            float width, float[] digitWidths, float lineHeight, Font font, Color color,
            SolidBrush brush, StringFormat format)
        {
            float fade = Math.Min(1f, Math.Max(0f, (1f - Math.Abs(offset)) / 0.5f));
            int alpha = (int)Math.Round(color.A * fade);
            if (alpha == 0)
                return;

            int digit = (index % 10 + 10) % 10;
            brush.Color = Theme.WithAlpha(color, alpha);
            g.DrawString(DigitGlyphs[digit], font, brush,
                x + (width - digitWidths[digit]) * 0.5f, y + offset * lineHeight, format);
        }

        private static float PositionAt(Slot slot, float progress)
        {
            return slot.Start + (slot.End - slot.Start) * progress;
        }

        private static Slot[] BuildSlots(string text)
        {
            Slot[] result = new Slot[text.Length];
            int decimalPoint = text.IndexOf('.');
            int integerEnd = decimalPoint < 0 ? text.Length : decimalPoint;
            int integerKey = 0;
            int fractionKey = -1;

            for (int i = integerEnd - 1; i >= 0; i--)
            {
                result[i] = CreateSlot(text[i]);
                if (result[i].IsDigit)
                    result[i].Key = integerKey++;
            }

            for (int i = integerEnd; i < text.Length; i++)
            {
                result[i] = CreateSlot(text[i]);
                if (result[i].IsDigit)
                    result[i].Key = fractionKey--;
            }

            return result;
        }

        private static Slot CreateSlot(char character)
        {
            Slot slot = new Slot();
            slot.Character = character;
            slot.IsDigit = IsDigit(character);
            if (slot.IsDigit)
            {
                slot.Start = character - '0';
                slot.End = slot.Start;
            }

            return slot;
        }

        private static bool IsDigit(char character)
        {
            return character >= '0' && character <= '9';
        }

        private static bool TryReadNumber(string text, out double value)
        {
            for (int i = 0; i < text.Length; i++)
            {
                int start = i;
                if (text[i] == '+' || text[i] == '-')
                    i++;

                int end = i;
                bool hasDigit = false;
                bool hasDecimal = false;
                while (end < text.Length)
                {
                    char character = text[end];
                    if (IsDigit(character))
                    {
                        hasDigit = true;
                    }
                    else if (character == '.' && !hasDecimal)
                    {
                        hasDecimal = true;
                    }
                    else if (character != ',' || hasDecimal || end == i
                        || !IsDigit(text[end - 1]) || end + 1 == text.Length
                        || !IsDigit(text[end + 1]))
                    {
                        break;
                    }

                    end++;
                }

                if (hasDigit)
                {
                    return double.TryParse(text.Substring(start, end - start),
                        System.Globalization.NumberStyles.Float
                        | System.Globalization.NumberStyles.AllowThousands,
                        System.Globalization.CultureInfo.InvariantCulture, out value);
                }

                i = start;
            }

            value = 0.0;
            return false;
        }
    }

    internal interface IAnimatable
    {
        bool Advance(float dt);
    }

    internal static class AnimationScheduler
    {
        private static readonly List<IAnimatable> items = new List<IAnimatable>();
        private static readonly HashSet<IAnimatable> registered = new HashSet<IAnimatable>();
        private static readonly List<IAnimatable> frameItems = new List<IAnimatable>();
        private static readonly List<IAnimatable> movingItems = new List<IAnimatable>();
        private static readonly Stopwatch clock = new Stopwatch();
        private static AnimationFrameClock timer;
        private static bool advancing;
        private static bool wakeRequested;

        public static void Register(IAnimatable item)
        {
            if (item == null)
                throw new ArgumentNullException("item");

            if (!registered.Add(item))
                return;

            items.Add(item);
            Wake();
        }

        public static void Unregister(IAnimatable item)
        {
            if (!registered.Remove(item)) return;
            items.Remove(item);
            if (items.Count == 0)
            {
                Stop();
                if (timer != null) { timer.Dispose(); timer = null; }
            }
        }

        public static bool CanAnimate(Control control)
        {
            if (!control.Visible || control.IsDisposed) return false;
            Form host = control.TopLevelControl as Form;
            return host == null || host.WindowState != FormWindowState.Minimized;
        }

        public static void Wake()
        {
            if (items.Count == 0)
                return;

            if (advancing) { wakeRequested = true; return; }
            if (!clock.IsRunning)
            {
                if (timer == null) timer = new AnimationFrameClock(OnTick);
                clock.Restart();
                timer.RequestFrame();
            }
        }

        private static void OnTick()
        {
            if (advancing)
                return;

            float dt = (float)Math.Min(0.05, clock.Elapsed.TotalSeconds);
            clock.Restart();
            advancing = true;
            wakeRequested = false;

            bool scheduledNext = false;
            try
            {
                frameItems.AddRange(items);
                for (int i = 0; i < frameItems.Count; i++)
                {
                    IAnimatable item = frameItems[i];
                    if (!registered.Contains(item)) continue;
                    try
                    {
                        if (item.Advance(dt))
                            movingItems.Add(item);
                    }
                    catch (Exception ex)
                    {
                        Program.LogException("AnimationScheduler.Advance", ex);
                    }
                }

                bool anyMoving = false;
                for (int i = 0; i < movingItems.Count; i++)
                {
                    if (registered.Contains(movingItems[i]))
                    {
                        anyMoving = true;
                        break;
                    }
                }

                if (items.Count == 0 || (!anyMoving && !wakeRequested))
                {
                    Stop();
                }
                else
                {
                    if (timer == null) timer = new AnimationFrameClock(OnTick);
                    if (!clock.IsRunning) clock.Restart();
                    timer.RequestFrame();
                    scheduledNext = true;
                }
            }
            finally
            {
                if (!scheduledNext) Stop();
                frameItems.Clear();
                movingItems.Clear();
                advancing = false;
            }
        }

        private static void Stop()
        {
            if (timer != null)
                timer.Stop();

            clock.Reset();
        }
    }

    internal static class MotionPrimitives
    {
        private const float CheckSeg1Ratio = 5f / 16f;

        public static void DrawProgressiveCheck(Graphics g, RectangleF rect, Color color,
            float strokeWidth, float progress)
        {
            if (g == null || rect.Width <= 0f || rect.Height <= 0f)
                return;

            float p = progress < 0f ? 0f : (progress > 1f ? 1f : progress);
            if (p <= 0.001f)
                return;

            float s = Math.Min(rect.Width, rect.Height);
            float ox = rect.X + (rect.Width - s) * 0.5f;
            float oy = rect.Y + (rect.Height - s) * 0.5f;
            float u = s / 24f;

            PointF p0 = new PointF(ox + 4f * u, oy + 12f * u);
            PointF p1 = new PointF(ox + 9f * u, oy + 17f * u);
            PointF p2 = new PointF(ox + 20f * u, oy + 6f * u);

            SmoothingMode oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                using (var pen = new Pen(color, strokeWidth))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    if (p <= CheckSeg1Ratio)
                    {
                        float t1 = p / CheckSeg1Ratio;
                        PointF cur = new PointF(
                            p0.X + (p1.X - p0.X) * t1,
                            p0.Y + (p1.Y - p0.Y) * t1);
                        g.DrawLine(pen, p0, cur);
                    }
                    else
                    {
                        float t2 = (p - CheckSeg1Ratio) / (1f - CheckSeg1Ratio);
                        if (t2 > 1f)
                            t2 = 1f;
                        PointF cur = new PointF(
                            p1.X + (p2.X - p1.X) * t2,
                            p1.Y + (p2.Y - p1.Y) * t2);
                        g.DrawLines(pen, new PointF[] { p0, p1, cur });
                    }
                }
            }
            finally
            {
                g.SmoothingMode = oldSmoothing;
            }
        }
    }
}
