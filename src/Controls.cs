using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal static class StatusPillControl
    {
        public enum StatusTone
        {
            Live,
            Paused,
            Error
        }
    }

    internal sealed class ActionButtonControl : Control, IAnimatable
    {
        // Kora creative v9: when true, chamfer corners take the parent background instead of the bar color
        public bool CornerUsesParentBack { get; set; }
        private Color CornerBack { get { return CornerUsesParentBack && Parent != null ? Parent.BackColor : Theme.CardSurface; } }
        public enum ButtonVariant
        {
            Secondary,
            Primary,
            Subtle
        }

        private ButtonVariant _variant = ButtonVariant.Secondary;
        private IconKind _icon = IconKind.None;
        private string _shortcutHint = "";
        private bool _showShortcutHint = true;
        private bool _iconOnly;
        private bool _activeToggle;
        private bool _hovered;
        private bool _pressed;
        private bool _successActive;
        private string _successLabel;
        private Timer _successRevertTimer;
        private ToolTip _tip;
        private readonly ColorTween _bgTween = new ColorTween(Theme.CardSurface);
        private readonly ColorTween _borderTween = new ColorTween(Theme.Hairline);
        private readonly SpringValue _pressScale = SpringValue.ButtonTactile(1f);
        private readonly SpringValue _checkDraw = SpringValue.CheckDraw(0f);
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly PulseWaveList _pulses = new PulseWaveList();
        private readonly TweenValue _iconSpin = new TweenValue(0f, 0.42f, CubicBezier.EaseOutStrong);
        private readonly EventHandler _themeHandler;

        public ActionButtonControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            Size = Theme.SSize(96, 32);
            Cursor = Cursors.Hand;
            AnimationScheduler.Register(this);
            SnapTargets();
            _themeHandler = delegate { SnapTargets(); Invalidate(); };
            Theme.ThemeChanged += _themeHandler;
        }

        public ButtonVariant Variant
        {
            get { return _variant; }
            set
            {
                if (_variant == value) return;
                _variant = value;
                SnapTargets();
                Invalidate();
            }
        }

        public IconKind Icon
        {
            get { return _icon; }
            set
            {
                if (_icon == value) return;
                _icon = value;
                Invalidate();
            }
        }

        public string ShortcutHint
        {
            get { return _shortcutHint; }
            set
            {
                string next = value ?? "";
                if (_shortcutHint == next) return;
                _shortcutHint = next;
                Invalidate();
            }
        }

        public bool ShowShortcutHint
        {
            get { return _showShortcutHint; }
            set
            {
                if (_showShortcutHint == value) return;
                _showShortcutHint = value;
                Invalidate();
            }
        }

        public bool IconOnly
        {
            get { return _iconOnly; }
            set
            {
                if (_iconOnly == value) return;
                _iconOnly = value;
                SyncCompactToolTip();
                Invalidate();
            }
        }

        private void SyncCompactToolTip()
        {
            if (IsDisposed) return;
            if (_iconOnly && !string.IsNullOrEmpty(Text))
            {
                if (_tip == null) _tip = new ToolTip();
                string tipText = string.IsNullOrEmpty(_shortcutHint) ? Text : (Text + " (" + _shortcutHint + ")");
                _tip.SetToolTip(this, tipText);
            }
            else if (_tip != null)
            {
                _tip.SetToolTip(this, "");
            }
        }

        public bool ActiveToggle
        {
            get { return _activeToggle; }
            set
            {
                if (_activeToggle == value) return;
                _activeToggle = value;
                AnimateTargets();
                Invalidate();
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            }
        }

        public override string Text
        {
            get { return base.Text; }
            set
            {
                if (base.Text == value) return;
                base.Text = value;
                AccessibleName = value ?? "";
                SyncCompactToolTip();
                Invalidate();
            }
        }

        public void PerformAction()
        {
            if (IsDisposed || !Enabled || !Visible) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed && Enabled && Visible) OnClick(EventArgs.Empty);
                });
                return;
            }
            OnClick(EventArgs.Empty);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ActionButtonAccessibleObject(this);
        }

        private sealed class ActionButtonAccessibleObject : ControlAccessibleObject
        {
            private readonly ActionButtonControl _owner;

            public ActionButtonAccessibleObject(ActionButtonControl owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.PushButton; }
            }

            public override string Name
            {
                get
                {
                    string text = _owner.Text;
                    if (!string.IsNullOrEmpty(text)) return text;
                    return _owner.AccessibleName ?? "";
                }
            }

            public override string DefaultAction
            {
                get { return "按下"; }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = base.State;
                    if (_owner.ActiveToggle) state |= AccessibleStates.Pressed;
                    return state;
                }
            }

            public override void DoDefaultAction()
            {
                _owner.PerformAction();
            }
        }

        public int PreferredWidth(int minDip)
        {
            return PreferredWidth(minDip, _showShortcutHint, _iconOnly);
        }

        public int PreferredWidth(int minDip, bool showShortcutHint, bool iconOnly)
        {
            if (iconOnly && _icon != IconKind.None)
            {
                return Theme.S(32);
            }
            string label = Text ?? "";
            int textW = string.IsNullOrEmpty(label) ? 0
                : TextRenderer.MeasureText(label, Theme.FontBody, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int iconW = _icon != IconKind.None ? Theme.S(14) : 0;
            int gap = (_icon != IconKind.None && textW > 0) ? Theme.S(6) : 0;
            int kbdW = (showShortcutHint && !string.IsNullOrEmpty(_shortcutHint)) ? (Theme.S(7) + Theme.MeasureKbdWidth(_shortcutHint)) : 0;
            int hPad = kbdW > 0 ? Theme.S(18) : Theme.S(22);
            return Math.Max(Theme.S(minDip), iconW + gap + textW + kbdW + hPad);
        }

        public void TriggerSuccessMorph(string successLabel, int holdMs = 1800)
        {
            if (IsDisposed) return;

            _successActive = true;
            _successLabel = string.IsNullOrEmpty(successLabel) ? (Text ?? "") : successLabel;
            _checkDraw.Snap(0f);
            _checkDraw.Target = 1f;

            _bgTween.AnimateTo(TargetBackground(), 0.16f);
            _borderTween.AnimateTo(TargetBorder(), 0.16f);

            int safeHold = holdMs < 200 ? 200 : holdMs;
            if (_successRevertTimer == null)
            {
                _successRevertTimer = new Timer();
                _successRevertTimer.Tick += OnSuccessRevertTick;
            }
            _successRevertTimer.Stop();
            _successRevertTimer.Interval = safeHold;
            _successRevertTimer.Start();

            AnimationScheduler.Wake();
            Invalidate();
        }

        private void OnSuccessRevertTick(object sender, EventArgs e)
        {
            if (_successRevertTimer != null) _successRevertTimer.Stop();
            if (IsDisposed || !_successActive) return;

            _successActive = false;
            _successLabel = null;
            _checkDraw.Snap(0f);
            AnimateTargets();
            Invalidate();
        }

        public bool Advance(float dt)
        {
            bool a = _bgTween.Step(dt);
            bool b = _borderTween.Step(dt);
            bool c = _pressScale.Step(dt);
            bool d = _checkDraw.Step(dt);
            bool e = _spotlight.Step(dt);
            bool f = _pulses.Step(dt);
            bool g = _iconSpin.Step(dt);
            if (a || b || c || d || e || f || g) Invalidate();
            return a || b || c || d || e || f || g;
        }

        private Color TargetBackground()
        {
            if (_successActive)
            {
                Color emeraldTint = Theme.LerpColor(Theme.CardSurface, Theme.Emerald, Theme.IsDark ? 0.18f : 0.11f);
                return _pressed ? Theme.LerpColor(emeraldTint, Color.Black, 0.06f)
                    : (_hovered ? Theme.LerpColor(emeraldTint, Theme.Emerald, 0.06f) : emeraldTint);
            }
            if (_variant == ButtonVariant.Primary)
            {
                if (Theme.IsDark)
                {
                    return _pressed ? Theme.LerpColor(Theme.Accent, Color.Black, 0.22f)
                        : (_hovered ? Theme.LerpColor(Theme.Accent, Color.Black, 0.08f) : Theme.Accent);
                }
                return _pressed ? Theme.LerpColor(Theme.Accent, Color.Black, 0.2f)
                    : (_hovered ? Theme.LerpColor(Theme.Accent, Color.White, 0.14f) : Theme.Accent);
            }
            if (_variant == ButtonVariant.Subtle)
            {
                if (_activeToggle) return _hovered ? Theme.RaisedHover : Theme.CardSurface;
                return _pressed ? Theme.Picked : (_hovered ? Theme.RowHover : Color.Transparent);
            }
            return _pressed ? Theme.Well : (_hovered ? Theme.RaisedHover : Theme.CardSurface);
        }

        private Color TargetBorder()
        {
            if (Focused && ShowFocusCues) return Theme.Accent;
            if (_successActive) return Theme.LerpColor(Theme.Hairline, Theme.Emerald, Theme.IsDark ? 0.55f : 0.48f);
            if (_variant == ButtonVariant.Primary) return Theme.Accent;
            if (_variant == ButtonVariant.Subtle) return _activeToggle ? Theme.HairlineStrong : Color.Transparent;
            return _hovered ? Theme.HairlineStrong : Theme.Hairline;
        }

        private void SnapTargets()
        {
            _bgTween.Snap(TargetBackground());
            _borderTween.Snap(TargetBorder());
        }

        private void AnimateTargets()
        {
            _bgTween.AnimateTo(TargetBackground(), 0.14f);
            _borderTween.AnimateTo(TargetBorder(), 0.14f);
            AnimationScheduler.Wake();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            AnimateTargets();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _spotlight.OnMove(e.Location);
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _pressed = false;
            _pressScale.Target = 1f;
            _spotlight.OnLeave();
            AnimateTargets();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                _pressScale.Target = 0.962f;
                Color pulseCol = _variant == ButtonVariant.Primary ? (Theme.IsDark ? Theme.OnLime : Color.White) : Theme.Accent;
                _pulses.Spawn(e.X, e.Y, Math.Max(Width, Height) * 0.85f, pulseCol, 0.44f);
                if (_icon == IconKind.Refresh)
                {
                    _iconSpin.Snap(0f);
                    _iconSpin.AnimateTo(360f, 0.46f, CubicBezier.EaseOutStrong);
                }
                Focus();
                AnimateTargets();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_pressed)
            {
                _pressed = false;
                _pressScale.Target = 1f;
                AnimateTargets();
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            AnimateTargets();
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            AnimateTargets();
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                PerformAction();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Kora creative v9: chamfer button on its own bar-colored background
            using (var btnBg = new SolidBrush(CornerBack)) g.FillRectangle(btnBg, ClientRectangle);
            float radius = Theme.Sf(5f);
            var rect = new RectangleF(0f, 0f, Width - 1f, Height - 1f);

            Color fg;
            if (_successActive)
            {
                fg = Theme.Emerald;
            }
            else
            {
                fg = _variant == ButtonVariant.Primary ? (Theme.IsDark ? Theme.OnLime : Color.White)
                    : (_variant == ButtonVariant.Subtle && !_activeToggle && !_hovered ? Theme.TextSecondary : Theme.TextPrimary);
            }
            if (!Enabled) fg = Theme.TextMuted;

            string label = _successActive ? (_successLabel ?? "") : (Text ?? "");
            bool hasIcon = _successActive || _icon != IconKind.None;
            bool compactIconMode = _iconOnly && hasIcon;
            int textW = (compactIconMode || string.IsNullOrEmpty(label)) ? 0
                : TextRenderer.MeasureText(label, Theme.FontBody, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int iconSize = hasIcon ? Theme.S(14) : 0;
            int gap = (hasIcon && textW > 0) ? Theme.S(6) : 0;

            bool drawKbd = !compactIconMode && !_successActive && _showShortcutHint && !string.IsNullOrEmpty(_shortcutHint) && _variant != ButtonVariant.Primary;
            int kbdW = drawKbd ? Theme.MeasureKbdWidth(_shortcutHint) : 0;
            int kbdGap = drawKbd ? Theme.S(7) : 0;
            if (drawKbd && (iconSize + gap + textW + kbdGap + kbdW + Theme.S(12) > Width))
            {
                drawKbd = false;
                kbdW = 0;
                kbdGap = 0;
            }

            int maxTextW = Math.Max(0, Width - iconSize - gap - kbdGap - kbdW - Theme.S(10));
            int drawTextW = Math.Min(textW, maxTextW);
            int totalW = iconSize + gap + drawTextW + kbdGap + kbdW;
            int startX = Math.Max(Theme.S(6), (Width - totalW) / 2);

            float renderScale = Math.Max(0.92f, Math.Min(1.01f, _pressScale.Value));
            GraphicsState scaleState = g.Save();
            try
            {
                if (Math.Abs(renderScale - 1f) > 0.0005f)
                {
                    float cx = Width * 0.5f;
                    float cy = Height * 0.5f;
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(renderScale, renderScale);
                    g.TranslateTransform(-cx, -cy);
                }

                using (GraphicsPath path = KoraChrome.Chamfer(rect, radius))
                {
                    Color bg = _bgTween.Value;
                    if (bg.A > 0)
                    {
                        using (var brush = new SolidBrush(bg))
                        {
                            g.FillPath(brush, path);
                        }
                    }

                    if (_spotlight.Alpha > 0.01f && Enabled)
                    {
                        Color spotCol = _variant == ButtonVariant.Primary ? (Theme.IsDark ? Theme.OnLime : Color.White) : (_successActive ? Theme.Emerald : Theme.Accent);
                        LatticeChrome.DrawSurfaceSpotlightClipped(g, path, _spotlight.X, _spotlight.Y, Theme.Sf(72f), spotCol, _spotlight.Alpha * 0.9f);
                    }

                    if (_pulses.HasActive)
                    {
                        // Avoid g.SetClip(GraphicsPath, Intersect) on OnPaint Graphics (Win11 26H2 GdipGetClip hazard)
                        _pulses.Draw(g, rect);
                    }

                    Color br = _borderTween.Value;
                    if (br.A > 0)
                    {
                        using (var pen = new Pen(br, 1f))
                        {
                            g.DrawPath(pen, path);
                        }
                    }

                    if (_spotlight.Alpha > 0.01f && Enabled && _variant != ButtonVariant.Subtle)
                    {
                        Color edgeCol = _successActive ? Theme.Emerald : Theme.Accent;
                        LatticeChrome.DrawBorderSpotlight(g, path, _spotlight.X, _spotlight.Y, Theme.Sf(68f), edgeCol, _spotlight.Alpha * 0.85f);
                    }
                }

                if (hasIcon)
                {
                    var iconBox = new RectangleF(startX, (Height - iconSize) * 0.5f, iconSize, iconSize);
                    if (_successActive)
                    {
                        MotionPrimitives.DrawProgressiveCheck(g, iconBox, fg, Theme.Sf(1.6f), _checkDraw.Value);
                    }
                    else
                    {
                        float spinDeg = _iconSpin.Value;
                        if (Math.Abs(spinDeg) > 0.2f && Math.Abs(spinDeg - 360f) > 0.2f)
                        {
                            GraphicsState spinSt = g.Save();
                            try
                            {
                                float icx = iconBox.X + iconBox.Width * 0.5f;
                                float icy = iconBox.Y + iconBox.Height * 0.5f;
                                g.TranslateTransform(icx, icy);
                                g.RotateTransform(spinDeg);
                                g.TranslateTransform(-icx, -icy);
                                Icons.Draw(g, _icon, iconBox, fg, Theme.Sf(1.45f));
                            }
                            finally
                            {
                                g.Restore(spinSt);
                            }
                        }
                        else
                        {
                            Icons.Draw(g, _icon, iconBox, fg, Theme.Sf(1.45f));
                        }
                    }
                }
            }
            finally
            {
                g.Restore(scaleState);
            }

            if (drawTextW > 0)
            {
                var textRect = new Rectangle(startX + iconSize + gap, 0, Math.Min(Width - (startX + iconSize + gap) - kbdGap - kbdW - Theme.S(4), drawTextW + 4), Height);
                TextRenderer.DrawText(g, label, Theme.FontBody, textRect, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            if (drawKbd && kbdW > 0)
            {
                float kh = Theme.Sf(18f);
                float kx = startX + iconSize + gap + drawTextW + kbdGap;
                var kbdRect = new RectangleF(kx, (Height - kh) * 0.5f, kbdW, kh);
                Theme.DrawKbdCap(g, kbdRect, _shortcutHint);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_successRevertTimer != null)
                {
                    _successRevertTimer.Stop();
                    _successRevertTimer.Tick -= OnSuccessRevertTick;
                    _successRevertTimer.Dispose();
                    _successRevertTimer = null;
                }
                if (_tip != null)
                {
                    _tip.Dispose();
                    _tip = null;
                }
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class AnimatedSwitchControl : Control, IAnimatable
    {
        private bool _checked;
        private bool _hovered;
        private readonly TweenValue _thumbT = new TweenValue(0f, 0.22f, CubicBezier.EaseSwitch);
        private readonly ColorTween _trackColor = new ColorTween(Theme.HairlineStrong);
        private readonly EventHandler _themeHandler;

        public event EventHandler CheckedChanged;

        public AnimatedSwitchControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            Size = Theme.SSize(148, 32);
            Cursor = Cursors.Hand;
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                _trackColor.Snap(_checked ? Theme.Accent : Theme.HairlineStrong);
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                float duration = _checked ? 0.22f : 0.15f;
                _thumbT.AnimateTo(_checked ? 1f : 0f, duration, CubicBezier.EaseSwitch);
                _trackColor.AnimateTo(_checked ? Theme.Accent : Theme.HairlineStrong, duration);
                AnimationScheduler.Wake();
                Invalidate();
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public override string Text
        {
            get { return base.Text; }
            set
            {
                if (base.Text == value) return;
                base.Text = value;
                AccessibleName = value ?? "";
                Invalidate();
            }
        }

        public void Toggle()
        {
            if (IsDisposed || !Enabled || !Visible) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed && Enabled && Visible) Checked = !Checked;
                });
                return;
            }
            Checked = !Checked;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new AnimatedSwitchAccessibleObject(this);
        }

        private sealed class AnimatedSwitchAccessibleObject : ControlAccessibleObject
        {
            private readonly AnimatedSwitchControl _owner;

            public AnimatedSwitchAccessibleObject(AnimatedSwitchControl owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.CheckButton; }
            }

            public override string Name
            {
                get
                {
                    string text = _owner.Text;
                    if (!string.IsNullOrEmpty(text)) return text;
                    return _owner.AccessibleName ?? "";
                }
            }

            public override string DefaultAction
            {
                get { return "切换"; }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = base.State;
                    if (_owner.Checked) state |= AccessibleStates.Checked;
                    return state;
                }
            }

            public override void DoDefaultAction()
            {
                _owner.Toggle();
            }
        }

        public int PreferredWidth()
        {
            int textW = TextRenderer.MeasureText(Text ?? "", Theme.FontBody, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            return Theme.S(36 + 10) + textW + Theme.S(4);
        }

        public bool Advance(float dt)
        {
            bool a = _thumbT.Step(dt);
            bool b = _trackColor.Step(dt);
            if (a || b) Invalidate();
            return a || b;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                Checked = !Checked;
            }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // Kora creative v9: paint own background (was showing the parent default near-black)
            using (var bgb = new SolidBrush(Theme.CardSurface)) g.FillRectangle(bgb, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float trackW = Theme.Sf(36f);
            float trackH = Theme.Sf(20f);
            float trackY = (Height - trackH) * 0.5f;
            var trackRect = new RectangleF(1f, trackY, trackW, trackH);

            Color fill = _trackColor.Value;
            if (!_checked && _hovered) fill = Theme.LerpColor(fill, Theme.TextMuted, 0.25f);

            using (GraphicsPath path = KoraChrome.Chamfer(trackRect, Theme.Sf(5f)))
            using (var trackBrush = new SolidBrush(fill))
            {
                g.FillPath(trackBrush, path);
                if (Focused && ShowFocusCues)
                {
                    using (var focusPen = new Pen(Theme.AccentBorder, 1.5f))
                    {
                        g.DrawPath(focusPen, path);
                    }
                }
            }

            float thumbSize = Theme.Sf(14f);
            float inset = (trackH - thumbSize) * 0.5f;
            float thumbX = trackRect.X + inset + _thumbT.Value * (trackW - thumbSize - inset * 2f);
            float thumbY = trackRect.Y + inset;
            Color thumbInk = (Theme.IsDark && _checked) ? Theme.OnLime : Color.White;
            using (var thumbBrush = new SolidBrush(thumbInk))
            {
                using (GraphicsPath tpath = KoraChrome.Chamfer(new RectangleF(thumbX, thumbY, thumbSize, thumbSize), Theme.Sf(3f))) g.FillPath(thumbBrush, tpath);
            }

            Color labelInk = _checked || _hovered ? Theme.TextPrimary : Theme.TextSecondary;
            int labelX = Theme.S(46);
            var textRect = new Rectangle(labelX, 0, Math.Max(0, Width - labelX - 2), Height);
            TextRenderer.DrawText(g, Text ?? "", Theme.FontBody, textRect, labelInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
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

    internal sealed class SearchBoxControl : Control, IAnimatable
    {
        private readonly TextBox _input = new TextBox();
        private readonly ColorTween _borderTween = new ColorTween(Theme.Hairline);
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly TweenValue _focusBeamAlpha = new TweenValue(0f, 0.22f, CubicBezier.EaseOutStrong);
        private float _beamPhase;
        private float _beamPaintAccum;
        private string _placeholder = "搜索进程或 PID";
        private string _shortcutHint = "Ctrl+F";
        private bool _hovered;
        private bool _clearHovered;
        private readonly EventHandler _themeHandler;

        public event EventHandler QueryChanged;

        public SearchBoxControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Text;
            AccessibleName = "搜索进程名称或 PID";
            // Kora creative v9: transparent backdrop so chamfer corners show the real parent surface
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = Theme.SSize(280, 34);
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                _input.BackColor = Theme.Well;
                _input.ForeColor = Theme.TextPrimary;
                _input.Font = Theme.FontBody;
                _borderTween.Snap(_input.Focused ? Theme.Accent : (_hovered ? Theme.HairlineStrong : Theme.Hairline));
                LayoutInput();
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;

            _input.BorderStyle = BorderStyle.None;
            _input.BackColor = Theme.Well;
            _input.ForeColor = Theme.TextPrimary;
            _input.Font = Theme.FontBody;
            _input.AccessibleName = "搜索进程名称或 PID";
            _input.TextChanged += delegate
            {
                SyncInputVisibility();
                LayoutInput();
                Invalidate();
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (QueryChanged != null) QueryChanged(this, EventArgs.Empty);
            };
            _input.GotFocus += delegate
            {
                SyncInputVisibility();
                _borderTween.AnimateTo(Theme.Accent, 0.16f);
                _focusBeamAlpha.AnimateTo(1f, 0.20f, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
                Invalidate();
            };
            _input.LostFocus += delegate
            {
                SyncInputVisibility();
                _borderTween.AnimateTo(_hovered ? Theme.HairlineStrong : Theme.Hairline, 0.16f);
                _focusBeamAlpha.AnimateTo(0f, 0.22f, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
                Invalidate();
            };
            _input.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && !string.IsNullOrEmpty(_input.Text))
                {
                    Clear();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            Controls.Add(_input);
            LayoutInput();
            SyncInputVisibility();
        }

        private void SetQueryTextSafe(string value)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed) QueryText = value ?? "";
                });
                return;
            }
            QueryText = value ?? "";
        }

        private void FocusInputSafe()
        {
            if (IsDisposed || !Visible) return;
            if (InvokeRequired)
            {
                Invoke((MethodInvoker)delegate
                {
                    if (!IsDisposed && Visible) FocusInput();
                });
                return;
            }
            FocusInput();
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SearchBoxAccessibleObject(this);
        }

        private sealed class SearchBoxAccessibleObject : ControlAccessibleObject
        {
            private readonly SearchBoxControl _owner;

            public SearchBoxAccessibleObject(SearchBoxControl owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Text; }
            }

            public override string Name
            {
                get
                {
                    string name = _owner.AccessibleName;
                    return !string.IsNullOrEmpty(name) ? name : "搜索进程名称或 PID";
                }
            }

            public override string Value
            {
                get { return _owner.QueryText; }
                set { _owner.SetQueryTextSafe(value); }
            }

            public override string DefaultAction
            {
                get { return "编辑"; }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = base.State | AccessibleStates.Focusable;
                    if (_owner._input.Focused) state |= AccessibleStates.Focused;
                    return state;
                }
            }

            public override void DoDefaultAction()
            {
                _owner.FocusInputSafe();
            }
        }

        private void SyncInputVisibility()
        {
            bool showInput = _input.Focused || !string.IsNullOrEmpty(_input.Text);
            if (_input.Visible != showInput) _input.Visible = showInput;
        }

        public string QueryText
        {
            get { return _input.Text; }
            set
            {
                string safe = value ?? "";
                if (_input.Text == safe) return;
                _input.Text = safe;
                SyncInputVisibility();
                Invalidate();
            }
        }

        public string Placeholder
        {
            get { return _placeholder; }
            set
            {
                _placeholder = value ?? "";
                Invalidate();
            }
        }

        public string ShortcutHint
        {
            get { return _shortcutHint; }
            set
            {
                _shortcutHint = value ?? "";
                Invalidate();
            }
        }

        public void FocusInput()
        {
            _input.Visible = true;
            _input.Focus();
            _input.SelectAll();
        }

        public void Clear()
        {
            _input.Clear();
            _input.Focus();
        }

        public bool Advance(float dt)
        {
            if (!AnimationScheduler.CanAnimate(this)) return false;
            bool a = _borderTween.Step(dt);
            bool b = _spotlight.Step(dt);
            bool c = _focusBeamAlpha.Step(dt);
            bool d = false;
            bool repaint = a || b || c;
            if (_focusBeamAlpha.Value > 0.01f)
            {
                _beamPhase = (_beamPhase + dt * 0.42f) % 1f;
                d = true;
                _beamPaintAccum += dt;
                if (_beamPaintAccum >= 0.033f)
                {
                    _beamPaintAccum = 0f;
                    repaint = true;
                }
            }
            if (repaint) Invalidate();
            return a || b || c || d;
        }

        private Rectangle ClearButtonBounds()
        {
            int btn = Theme.S(20);
            return new Rectangle(Width - Theme.S(28), (Height - btn) / 2, btn, btn);
        }

        private bool ShouldShowShortcutHint()
        {
            return !string.IsNullOrEmpty(_shortcutHint) && Width >= Theme.S(175);
        }

        private void LayoutInput()
        {
            int leftPad = Theme.S(32);
            int rightReserve = string.IsNullOrEmpty(_input.Text)
                ? (ShouldShowShortcutHint() ? Theme.S(64) : Theme.S(12))
                : Theme.S(32);
            int inputHeight = _input.PreferredHeight;
            _input.Bounds = new Rectangle(leftPad, (Height - inputHeight) / 2, Math.Max(36, Width - leftPad - rightReserve), inputHeight);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutInput();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            if (!_input.Focused)
            {
                _borderTween.AnimateTo(Theme.HairlineStrong, 0.14f);
                AnimationScheduler.Wake();
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _clearHovered = false;
            _spotlight.OnLeave();
            if (!_input.Focused)
            {
                _borderTween.AnimateTo(Theme.Hairline, 0.14f);
                AnimationScheduler.Wake();
            }
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _spotlight.OnMove(e.Location);
            bool overClear = !string.IsNullOrEmpty(_input.Text) && ClearButtonBounds().Contains(e.Location);
            if (overClear != _clearHovered)
            {
                _clearHovered = overClear;
                Cursor = overClear ? Cursors.Hand : Cursors.IBeam;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (!string.IsNullOrEmpty(_input.Text) && ClearButtonBounds().Contains(e.Location))
                {
                    Clear();
                }
                else
                {
                    _input.Visible = true;
                    _input.Focus();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            // Kora creative v9: chamfered search field
            using (GraphicsPath path = KoraChrome.Chamfer(rect, Theme.Sf(6f)))
            using (var bgBrush = new SolidBrush(Theme.Well))
            using (var borderPen = new Pen(_borderTween.Value, 1f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
                if (_spotlight.Alpha > 0.01f)
                {
                    LatticeChrome.DrawBorderSpotlight(g, path, _spotlight.X, _spotlight.Y, Theme.Sf(96f), Theme.Accent, _spotlight.Alpha * 0.85f);
                }
            }
            if (_focusBeamAlpha.Value > 0.01f)
            {
                LatticeChrome.DrawFocusedBottomBeam(g, rect, _beamPhase, Theme.Accent, _focusBeamAlpha.Value);
            }

            Color iconColor = _input.Focused ? Theme.Accent : Theme.TextMuted;
            float iconS = Theme.Sf(14f);
            Icons.Draw(g, IconKind.Search, new RectangleF(Theme.Sf(10f), (Height - iconS) * 0.5f, iconS, iconS), iconColor, Theme.Sf(1.4f));

            if (string.IsNullOrEmpty(_input.Text))
            {
                bool showHint = ShouldShowShortcutHint();
                if (!_input.Focused && !string.IsNullOrEmpty(_placeholder))
                {
                    int leftPad = Theme.S(32);
                    int rightPad = showHint ? Theme.S(68) : Theme.S(10);
                    var phRect = new Rectangle(leftPad, 0, Math.Max(0, Width - leftPad - rightPad), Height);
                    TextRenderer.DrawText(g, _placeholder, Theme.FontBody, phRect, Theme.TextMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
                if (showHint)
                {
                    int kw = Theme.MeasureKbdWidth(_shortcutHint);
                    float kh = Theme.Sf(18f);
                    var keycapRect = new RectangleF(Width - kw - Theme.Sf(7f), (Height - kh) * 0.5f, kw, kh);
                    Theme.DrawKbdCap(g, keycapRect, _shortcutHint);
                }
            }
            else
            {
                Rectangle cb = ClearButtonBounds();
                if (_clearHovered)
                {
                    using (GraphicsPath cp = KoraChrome.Chamfer(cb, Theme.Sf(3f)))
                    using (var cBrush = new SolidBrush(Theme.Raised))
                    {
                        g.FillPath(cBrush, cp);
                    }
                }
                float cs = Theme.Sf(12f);
                Icons.Draw(g, IconKind.Clear, new RectangleF(cb.X + (cb.Width - cs) * 0.5f, cb.Y + (cb.Height - cs) * 0.5f, cs, cs),
                    _clearHovered ? Theme.TextPrimary : Theme.TextMuted, Theme.Sf(1.4f));
            }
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

    internal sealed class TelemetryCardControl : Control, IAnimatable
    {
        private const int BarMaxSlots = 40;

        private string _title = "";
        private IconKind _icon = IconKind.None;
        private Color _accentColor = Theme.Accent;
        private bool _useThemeAccent = true;
        private bool _barChartMode;
        private bool _showBar;
        private bool _dualSeries;
        private string _primaryLabel = "读";
        private string _secondaryLabel = "写";

        private string _liveDisplayText = "—";
        private string _liveSubtitle = "";
        private double? _currentPercent;
        private bool _hasDelta;
        private double _deltaValue;

        private readonly RollingNumberAnimator _rolling = new RollingNumberAnimator();
        private readonly TweenValue _barFill = new TweenValue(0f, 0.28f, CubicBezier.EaseOut);
        private readonly TweenValue _morphProgress = new TweenValue(1f, 0.26f, CubicBezier.EaseOut);
        private readonly SpringValue _cursorX = SpringValue.Snappy(1f);
        private readonly TweenValue _scrubAlpha = new TweenValue(0f, 0.14f, CubicBezier.EaseOutStrong);
        private readonly TweenValue[] _barTweens = new TweenValue[BarMaxSlots];
        private readonly PointerSpotlightTracker _spotlight = new PointerSpotlightTracker();
        private readonly PulseWaveList _pulses = new PulseWaveList();
        private readonly EventHandler _themeHandler;
        private float _beaconPhase;
        private float _beaconPaintAccum;
        private float _scanSweepElapsed = 1f;
        private bool _scanSweepActive;
        private bool _drawCrosshairs = true;

        private double[] _primaryRaw = new double[0];
        private double[] _secondaryRaw = new double[0];
        private string[] _timestamps = new string[0];
        private Func<double, string> _formatSingle;
        private Func<double, double, string> _formatDual;

        private PointF[] _fromCurveA;
        private PointF[] _toCurveA;
        private PointF[] _fromCurveB;
        private PointF[] _toCurveB;

        private bool _scrubbing;
        private int _scrubIndex = -1;
        private int _lastHighlightIndex = -1;
        private string _lastScrubText;

        public TelemetryCardControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Grouping;
            Height = Theme.S(142);
            for (int i = 0; i < BarMaxSlots; i++)
            {
                _barTweens[i] = new TweenValue(0f, 0.22f, CubicBezier.EaseTweenly);
            }
            _rolling.Snap("—");
            SyncAccessibleMetadata();
            AnimationScheduler.Register(this);
            _themeHandler = delegate { Invalidate(); };
            Theme.ThemeChanged += _themeHandler;
        }

        private void SyncAccessibleMetadata()
        {
            string title = string.IsNullOrEmpty(_title) ? "监控指标" : _title;
            string headline = string.IsNullOrEmpty(_liveDisplayText) ? "—" : _liveDisplayText;
            string nextName = title + " " + headline;
            if (AccessibleName != nextName)
            {
                AccessibleName = nextName;
            }
            if (AccessibleDescription != _liveSubtitle)
            {
                AccessibleDescription = _liveSubtitle;
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new TelemetryCardAccessibleObject(this);
        }

        private sealed class TelemetryCardAccessibleObject : ControlAccessibleObject
        {
            private readonly TelemetryCardControl _owner;

            public TelemetryCardAccessibleObject(TelemetryCardControl owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.Grouping; }
            }

            public override string Name
            {
                get
                {
                    string title = string.IsNullOrEmpty(_owner._title) ? "监控指标" : _owner._title;
                    string headline = string.IsNullOrEmpty(_owner._liveDisplayText) ? "—" : _owner._liveDisplayText;
                    return title + " " + headline;
                }
            }

            public override string Value
            {
                get { return _owner._liveDisplayText; }
            }

            public override string Description
            {
                get { return _owner._liveSubtitle; }
            }
        }

        public bool UseThemeAccent
        {
            get { return _useThemeAccent; }
            set { _useThemeAccent = value; Invalidate(); }
        }

        public bool BarChartMode
        {
            get { return _barChartMode; }
            set
            {
                if (_barChartMode == value) return;
                _barChartMode = value;
                if (_barChartMode && _primaryRaw.Length > 0)
                {
                    SyncBarTargets(false);
                }
                UpdateDeltaTrend();
                Invalidate();
            }
        }

        public string Title
        {
            get { return _title; }
            set
            {
                _title = value ?? "";
                SyncAccessibleMetadata();
                Invalidate();
            }
        }

        public IconKind Icon
        {
            get { return _icon; }
            set { _icon = value; Invalidate(); }
        }

        public Color AccentColor
        {
            get { return _accentColor; }
            set { _accentColor = value; _useThemeAccent = false; Invalidate(); }
        }

        public bool ShowBar
        {
            get { return _showBar; }
            set { _showBar = value; Invalidate(); }
        }

        public bool DualSeries
        {
            get { return _dualSeries; }
            set { _dualSeries = value; Invalidate(); }
        }

        public string PrimarySeriesLabel
        {
            get { return _primaryLabel; }
            set { _primaryLabel = value ?? "读"; Invalidate(); }
        }

        public string SecondarySeriesLabel
        {
            get { return _secondaryLabel; }
            set { _secondaryLabel = value ?? "写"; Invalidate(); }
        }

        private void UpdateDeltaTrend()
        {
            if (!_dualSeries && (_currentPercent.HasValue || _barChartMode) && _primaryRaw.Length >= 4)
            {
                int count = _primaryRaw.Length;
                double sumEarlier = 0.0;
                for (int i = 0; i < count - 1; i++)
                {
                    sumEarlier += _primaryRaw[i];
                }
                double earlierMean = sumEarlier / (count - 1);
                _deltaValue = _primaryRaw[count - 1] - earlierMean;
                _hasDelta = true;
            }
            else
            {
                _hasDelta = false;
                _deltaValue = 0.0;
            }
        }

        private void SyncBarTargets(bool animate)
        {
            int count = _primaryRaw.Length;
            int visibleCount = Math.Min(count, BarMaxSlots);
            int dataOffset = count - visibleCount;
            int startSlot = BarMaxSlots - visibleCount;

            double scaleMax = (_showBar || _currentPercent.HasValue) ? 100.0 : 10.0;
            if (!_showBar && !_currentPercent.HasValue)
            {
                for (int i = 0; i < count; i++)
                {
                    if (_primaryRaw[i] > scaleMax) scaleMax = _primaryRaw[i];
                }
                scaleMax *= 1.15;
            }

            for (int slot = 0; slot < startSlot; slot++)
            {
                _barTweens[slot].Snap(0f);
            }

            for (int i = 0; i < visibleCount; i++)
            {
                int slot = startSlot + i;
                double v = _primaryRaw[dataOffset + i];
                float frac = scaleMax > 1e-9 ? (float)Math.Max(0.0, Math.Min(1.0, v / scaleMax)) : 0f;
                if (animate)
                {
                    if (Math.Abs(_barTweens[slot].Target - frac) > 0.0005f || Math.Abs(_barTweens[slot].Value - frac) > 0.0005f)
                    {
                        _barTweens[slot].AnimateTo(frac, 0.22f, CubicBezier.EaseTweenly);
                    }
                }
                else
                {
                    _barTweens[slot].Snap(frac);
                }
            }
        }

        public void UpdateSingle(string displayText, string subtitleText, double? currentPercent,
            double[] history, string[] timestamps, Func<double, string> formatPoint)
        {
            _dualSeries = false;
            _liveDisplayText = string.IsNullOrEmpty(displayText) ? "—" : displayText;
            _liveSubtitle = subtitleText ?? "";
            _currentPercent = currentPercent;
            _formatSingle = formatPoint;
            _primaryRaw = history ?? new double[0];
            _secondaryRaw = new double[0];
            _timestamps = timestamps ?? new string[0];
            UpdateDeltaTrend();
            SyncAccessibleMetadata();

            if (!_scrubbing)
            {
                _rolling.SetValue(_liveDisplayText, 0);
            }
            else if (_primaryRaw.Length == 0)
            {
                EndScrub();
            }
            else
            {
                if (_scrubIndex >= _primaryRaw.Length) _scrubIndex = _primaryRaw.Length - 1;
                if (_scrubIndex >= 0 && _formatSingle != null)
                {
                    string preview = _formatSingle(_primaryRaw[_scrubIndex]);
                    if (!string.IsNullOrEmpty(preview) && preview != _lastScrubText)
                    {
                        _lastScrubText = preview;
                        _rolling.SetValue(preview, 0);
                    }
                }
            }

            if (_showBar)
            {
                float targetPct = currentPercent.HasValue ? (float)Math.Max(0.0, Math.Min(100.0, currentPercent.Value)) / 100f : 0f;
                _barFill.AnimateTo(targetPct, 0.28f, CubicBezier.EaseOut);
            }

            if (_barChartMode)
            {
                SyncBarTargets(true);
            }
            else
            {
                PointF[] nextCurve;
                if (!ShowBar && !currentPercent.HasValue)
                {
                    double maxV = 10.0;
                    for (int i = 0; i < _primaryRaw.Length; i++)
                    {
                        if (_primaryRaw[i] > maxV) maxV = _primaryRaw[i];
                    }
                    nextCurve = MonotoneSpline.ComputeCurve(_primaryRaw, 0.0, maxV * 1.15);
                }
                else
                {
                    nextCurve = MonotoneSpline.ComputeCurve(_primaryRaw, 0.0, 100.0);
                }

                StartCurveMorph(nextCurve, null);
            }

            AnimationScheduler.Wake();
            Invalidate();
        }

        public void UpdateDual(string displayText, string subtitleText,
            double[] primaryHistory, double[] secondaryHistory, string[] timestamps,
            Func<double, double, string> formatDualPoint)
        {
            _dualSeries = true;
            _hasDelta = false;
            _deltaValue = 0.0;
            _liveDisplayText = string.IsNullOrEmpty(displayText) ? "—" : displayText;
            _liveSubtitle = subtitleText ?? "";
            _currentPercent = null;
            _formatDual = formatDualPoint;
            _primaryRaw = primaryHistory ?? new double[0];
            _secondaryRaw = secondaryHistory ?? new double[0];
            _timestamps = timestamps ?? new string[0];
            SyncAccessibleMetadata();

            if (!_scrubbing)
            {
                _rolling.SetValue(_liveDisplayText, 0);
            }
            else if (_primaryRaw.Length == 0 || _secondaryRaw.Length == 0)
            {
                EndScrub();
            }
            else
            {
                int maxIdx = Math.Min(_primaryRaw.Length, _secondaryRaw.Length) - 1;
                if (_scrubIndex > maxIdx) _scrubIndex = maxIdx;
                if (_scrubIndex >= 0 && _formatDual != null)
                {
                    string preview = _formatDual(_primaryRaw[_scrubIndex], _secondaryRaw[_scrubIndex]);
                    if (!string.IsNullOrEmpty(preview) && preview != _lastScrubText)
                    {
                        _lastScrubText = preview;
                        _rolling.SetValue(preview, 0);
                    }
                }
            }

            double maxVal = 1024.0;
            for (int i = 0; i < _primaryRaw.Length; i++) if (_primaryRaw[i] > maxVal) maxVal = _primaryRaw[i];
            for (int i = 0; i < _secondaryRaw.Length; i++) if (_secondaryRaw[i] > maxVal) maxVal = _secondaryRaw[i];
            maxVal *= 1.15;

            PointF[] nextA = MonotoneSpline.ComputeCurve(_primaryRaw, 0.0, maxVal);
            PointF[] nextB = MonotoneSpline.ComputeCurve(_secondaryRaw, 0.0, maxVal);
            StartCurveMorph(nextA, nextB);
            AnimationScheduler.Wake();
            Invalidate();
        }

        private void StartCurveMorph(PointF[] nextA, PointF[] nextB)
        {
            if (_toCurveA == null)
            {
                _fromCurveA = nextA;
                _toCurveA = nextA;
                _fromCurveB = nextB;
                _toCurveB = nextB;
                _morphProgress.Snap(1f);
                return;
            }

            _fromCurveA = _morphProgress.IsActive ? MonotoneSpline.Morph(_fromCurveA, _toCurveA, _morphProgress.Value) : _toCurveA;
            _toCurveA = nextA;
            if (nextB != null)
            {
                _fromCurveB = (_fromCurveB != null && _toCurveB != null && _morphProgress.IsActive)
                    ? MonotoneSpline.Morph(_fromCurveB, _toCurveB, _morphProgress.Value)
                    : (_toCurveB ?? nextB);
                _toCurveB = nextB;
            }
            else
            {
                _fromCurveB = null;
                _toCurveB = null;
            }
            _morphProgress.Snap(0f);
            _morphProgress.AnimateTo(1f, 0.26f, CubicBezier.EaseOut);
        }

        public bool DrawCrosshairs
        {
            get { return _drawCrosshairs; }
            set { _drawCrosshairs = value; Invalidate(); }
        }

        public void TriggerScanSweep()
        {
            _scanSweepElapsed = 0f;
            _scanSweepActive = true;
            AnimationScheduler.Wake();
        }

        public bool Advance(float dt)
        {
            if (!AnimationScheduler.CanAnimate(this)) return false;
            bool a = _rolling.Step(dt);
            bool b = _barFill.Step(dt);
            bool c = _morphProgress.Step(dt);
            bool d = _cursorX.Step(dt);
            bool e = _scrubAlpha.Step(dt);
            bool sp = _spotlight.Step(dt);
            bool pw = _pulses.Step(dt);
            bool f = false;
            for (int i = 0; i < BarMaxSlots; i++)
            {
                if (_barTweens[i].Step(dt)) f = true;
            }
            bool sw = false;
            if (_scanSweepActive)
            {
                _scanSweepElapsed += dt;
                if (_scanSweepElapsed >= 0.65f)
                {
                    _scanSweepElapsed = 0.65f;
                    _scanSweepActive = false;
                }
                else
                {
                    sw = true;
                }
            }
            bool beaconTick = _primaryRaw.Length >= 1 && !_scrubbing;
            bool highRate = a || b || c || d || e || f || sp || pw || sw;
            if (beaconTick)
            {
                _beaconPhase = (_beaconPhase + dt * 0.58f) % 1f;
            }
            if (highRate)
            {
                _beaconPaintAccum = 0f;
                Invalidate();
            }
            else if (beaconTick)
            {
                _beaconPaintAccum += dt;
                if (_beaconPaintAccum >= 0.050f)
                {
                    _beaconPaintAccum = 0f;
                    RectangleF plot = PlotBounds();
                    float stripW = Theme.Sf(28f);
                    var tipRect = new RectangleF(plot.Right - stripW, plot.Y - Theme.Sf(10f), stripW + Theme.Sf(12f), plot.Height + Theme.Sf(16f));
                    Invalidate(Rectangle.Ceiling(tipRect));
                }
            }
            return highRate || beaconTick;
        }

        private RectangleF PlotBounds()
        {
            float padX = Theme.Sf(16f);
            float bottomReserve = _showBar ? Theme.Sf(16f) : Theme.Sf(10f);
            float plotTop = Theme.Sf(91f);
            float plotH = Math.Max(Theme.Sf(20f), Height - bottomReserve - plotTop);
            return new RectangleF(padX, plotTop, Math.Max(40f, Width - padX * 2f), plotH);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _spotlight.OnMove(e.Location);
            RectangleF plot = PlotBounds();
            bool hit = false;
            int idx = -1;
            float snappedNorm = 1f;

            if (_barChartMode)
            {
                int count = _primaryRaw.Length;
                int visibleCount = Math.Min(count, BarMaxSlots);
                if (visibleCount >= 1 && plot.Contains(e.Location))
                {
                    int dataOffset = count - visibleCount;
                    int startSlot = BarMaxSlots - visibleCount;
                    float slotW = plot.Width / BarMaxSlots;
                    float barsLeft = plot.X + startSlot * slotW;
                    if (e.X >= barsLeft - slotW * 0.5f)
                    {
                        int relSlot = (int)Math.Floor((e.X - barsLeft) / slotW);
                        if (relSlot < 0) relSlot = 0;
                        if (relSlot >= visibleCount) relSlot = visibleCount - 1;
                        idx = dataOffset + relSlot;
                        snappedNorm = (startSlot + relSlot + 0.5f) / BarMaxSlots;
                        hit = true;
                    }
                }
            }
            else if (_primaryRaw.Length > 1 && plot.Contains(e.Location))
            {
                float norm = (e.X - plot.X) / plot.Width;
                if (norm < 0f) norm = 0f;
                if (norm > 1f) norm = 1f;
                idx = (int)Math.Round(norm * (_primaryRaw.Length - 1));
                idx = Math.Max(0, Math.Min(_primaryRaw.Length - 1, idx));
                snappedNorm = idx / (float)(_primaryRaw.Length - 1);
                hit = true;
            }

            if (hit)
            {
                if (!_scrubbing)
                {
                    _scrubbing = true;
                    _cursorX.Snap(snappedNorm);
                    _scrubAlpha.AnimateTo(1f, 0.12f, CubicBezier.EaseOutStrong);
                }
                else
                {
                    _cursorX.Target = snappedNorm;
                }

                if (idx != _scrubIndex)
                {
                    _scrubIndex = idx;
                    _lastHighlightIndex = idx;
                    string preview = null;
                    if (_dualSeries && _formatDual != null && idx < _secondaryRaw.Length)
                        preview = _formatDual(_primaryRaw[idx], _secondaryRaw[idx]);
                    else if (!_dualSeries && _formatSingle != null)
                        preview = _formatSingle(_primaryRaw[idx]);

                    if (!string.IsNullOrEmpty(preview) && preview != _lastScrubText)
                    {
                        _lastScrubText = preview;
                        _rolling.SetValue(preview, 0);
                    }
                    Invalidate();
                }
                AnimationScheduler.Wake();
            }
            else if (_scrubbing)
            {
                EndScrub();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _spotlight.OnLeave();
            if (_scrubbing) EndScrub();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Color c = _useThemeAccent ? Theme.Accent : _accentColor;
                _pulses.Spawn(e.X, e.Y, Math.Max(Width, Height) * 0.65f, c, 0.52f);
            }
            base.OnMouseDown(e);
        }

        private void EndScrub()
        {
            _scrubbing = false;
            _scrubIndex = -1;
            _lastScrubText = null;
            _cursorX.Target = 1f;
            _scrubAlpha.AnimateTo(0f, 0.14f, CubicBezier.EaseOutStrong);
            _rolling.SetValue(_liveDisplayText, 0);
            AnimationScheduler.Wake();
            Invalidate();
        }

        private Bitmap _halftoneBmp;
        private Color _halftoneColor;
        private float _halftoneDpi;

        private void ReleaseHalftoneCache()
        {
            if (_halftoneBmp != null)
            {
                _halftoneBmp.Dispose();
                _halftoneBmp = null;
            }
        }

        private Bitmap GetHalftoneTile(Color color)
        {
            float dpi = Theme.DpiScale;
            if (_halftoneBmp != null && _halftoneColor == color && Math.Abs(_halftoneDpi - dpi) < 0.01f)
            {
                return _halftoneBmp;
            }
            ReleaseHalftoneCache();
            int cell = Math.Max(4, Theme.S(4));
            var bmp = new Bitmap(cell, cell, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics tg = Graphics.FromImage(bmp))
            {
                tg.SmoothingMode = SmoothingMode.AntiAlias;
                tg.Clear(Color.Transparent);
                float dotD = Math.Max(1.3f, Theme.Sf(1.45f));
                float off = (cell - dotD) * 0.5f;
                int dotAlpha = Theme.IsDark ? 74 : 58;
                using (var db = new SolidBrush(Theme.WithAlpha(color, dotAlpha)))
                {
                    tg.FillEllipse(db, off, off, dotD, dotD);
                }
            }
            _halftoneBmp = bmp;
            _halftoneColor = color;
            _halftoneDpi = dpi;
            return _halftoneBmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color baseAccent = _useThemeAccent ? Theme.Accent : _accentColor;
            Color activeAccent = (_showBar && _currentPercent.HasValue)
                ? Theme.PickThresholdColor(_currentPercent.Value)
                : baseAccent;

            // Kora creative v9: chamfer corners show the parent canvas, not the card color
            using (var cornerBg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Canvas)) g.FillRectangle(cornerBg, ClientRectangle);
            LatticeChrome.DrawLatticeCard(g, ClientRectangle, Theme.CardSurface, Theme.Hairline,
                _spotlight, activeAccent, _scrubbing, _drawCrosshairs, 3f);

            if (_pulses.HasActive)
            {
                _pulses.Draw(g, new RectangleF(1f, 1f, Math.Max(1f, Width - 2f), Math.Max(1f, Height - 2f)));
            }

            if (_scanSweepActive)
            {
                float swT = Math.Max(0f, Math.Min(1f, _scanSweepElapsed / 0.65f));
                float swEased = CubicBezier.EaseOutStrong(swT);
                float sx = swEased * Width;
                float bandW = Theme.Sf(54f);
                int alpha = (int)Math.Round((1f - swT) * (Theme.IsDark ? 42f : 26f));
                if (alpha > 1)
                {
                    var swRect = new RectangleF(sx - bandW, 1f, bandW * 2f, Math.Max(1f, Height - 2f));
                    using (var lg = new LinearGradientBrush(new PointF(swRect.Left, 0f), new PointF(swRect.Right, 0f), Color.Transparent, Color.Transparent))
                    {
                        var cb = new ColorBlend(3);
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        cb.Colors = new Color[] { Color.FromArgb(0, activeAccent), Color.FromArgb(alpha, activeAccent), Color.FromArgb(0, activeAccent) };
                        lg.InterpolationColors = cb;
                        g.FillRectangle(lg, swRect);
                    }
                }
            }

            int padX = Theme.S(16);

            // Header row
            float iconS = Theme.Sf(14f);
            // Kora creative v5: obsidian section tab replaces icon + grey title
            KoraChrome.DrawSectionTab(g, padX, Theme.S(9), _title);

            if (_scrubbing && _scrubIndex >= 0 && _scrubIndex < _timestamps.Length && !string.IsNullOrEmpty(_timestamps[_scrubIndex]))
            {
                string ts = _timestamps[_scrubIndex];
                int tw = TextRenderer.MeasureText(ts, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(10);
                var pill = new RectangleF(Width - padX - tw, Theme.Sf(11f), tw, Theme.Sf(17f));
                Theme.DrawBadge(g, pill, ts, Theme.FontMonoMicro, Theme.Well, Theme.HairlineStrong, activeAccent);
            }
            else if (_dualSeries)
            {
                DrawDualLegend(g, activeAccent, padX);
            }

            // Headline rolling value (dynamically auto-fitted to available width so dual disk rates never clip)
            var headlineRect = new RectangleF(padX, Theme.Sf(33f), Math.Max(40f, Width - padX * 2f), Theme.Sf(32f));
            string measureText = string.IsNullOrEmpty(_rolling.CurrentText) ? _liveDisplayText : _rolling.CurrentText;
            Font heroFont = Theme.PickFittedMonoHeadlineFont(g, measureText, headlineRect.Width, _dualSeries);
            _rolling.Draw(g, headlineRect, heroFont, Theme.TextPrimary, ContentAlignment.MiddleLeft);

            // Automatic Delta Trend Pill on single-series KPI when >= 4 samples exist and space permits
            if (_hasDelta && !_dualSeries)
            {
                float pillAlpha = 1f - _scrubAlpha.Value;
                if (pillAlpha > 0.05f)
                {
                    DrawDeltaTrendPill(g, headlineRect, measureText, heroFont, pillAlpha);
                }
            }

            // Subtitle
            string sub = _liveSubtitle;
            if (_scrubbing && _scrubIndex >= 0 && _scrubIndex < _timestamps.Length && !string.IsNullOrEmpty(_timestamps[_scrubIndex]))
            {
                sub = "采样时间 " + _timestamps[_scrubIndex];
            }
            TextRenderer.DrawText(g, sub, Theme.FontSmall,
                new Rectangle(padX, Theme.S(67), Math.Max(40, Width - padX * 2), Theme.S(18)),
                Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            // Sparkline plot
            RectangleF plot = PlotBounds();
            // Kora creative v5: recorder-tape ruler (dotted guides + tick scale) under the series
            KoraChrome.DrawTapeRuler(g, plot);

            // Sparse-history hint: tell the user the chart is still filling up
            if (_primaryRaw.Length < 3 && !_barChartMode)
            {
                TextRenderer.DrawText(g, "采样积累中…", Theme.FontSmall, Rectangle.Round(plot), Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }

            if (_barChartMode && _primaryRaw.Length >= 1)
            {
                DrawMesoBarChart(g, plot, activeAccent);
            }
            else if (_toCurveA != null && _toCurveA.Length >= 2)
            {
                PointF[] curveA = _morphProgress.IsActive && _fromCurveA != null
                    ? MonotoneSpline.Morph(_fromCurveA, _toCurveA, _morphProgress.Value)
                    : _toCurveA;

                PointF[] curveB = null;
                if (_dualSeries && _toCurveB != null && _toCurveB.Length >= 2)
                {
                    curveB = _morphProgress.IsActive && _fromCurveB != null
                        ? MonotoneSpline.Morph(_fromCurveB, _toCurveB, _morphProgress.Value)
                        : _toCurveB;
                }

                float splitX = plot.X + _cursorX.Value * plot.Width;

                if (curveB != null)
                {
                    DrawSeriesLine(g, plot, curveB, Theme.TextSecondary, Theme.Sf(1.3f), false);
                }

                DrawSeriesArea(g, plot, curveA, activeAccent);

                if (_scrubAlpha.Value > 0.02f)
                {
                    GraphicsState stLit = g.Save();
                    try
                    {
                        g.SetClip(new RectangleF(plot.X - 2f, plot.Y - 4f, Math.Max(1f, splitX - plot.X + 2f), plot.Height + 8f), CombineMode.Intersect);
                        DrawSeriesLine(g, plot, curveA, activeAccent, Theme.Sf(2.0f), false);
                    }
                    finally
                    {
                        g.Restore(stLit);
                    }

                    GraphicsState stDim = g.Save();
                    try
                    {
                        g.SetClip(new RectangleF(splitX, plot.Y - 4f, Math.Max(1f, plot.Right - splitX + 4f), plot.Height + 8f), CombineMode.Intersect);
                        DrawSeriesLine(g, plot, curveA, Theme.WithAlpha(Theme.TextMuted, 120), Theme.Sf(1.6f), false);
                    }
                    finally
                    {
                        g.Restore(stDim);
                    }

                    int lineAlpha = (int)Math.Round(175f * _scrubAlpha.Value);
                    using (var crossPen = new Pen(Theme.WithAlpha(Theme.TextMuted, lineAlpha), 1f))
                    {
                        crossPen.DashStyle = DashStyle.Dash;
                        g.DrawLine(crossPen, splitX, plot.Y, splitX, plot.Bottom);
                    }

                    float cyNorm = MonotoneSpline.HeightAt(curveA, _cursorX.Value);
                    float cy = plot.Bottom - Theme.Sf(2f) - cyNorm * Math.Max(4f, plot.Height - Theme.Sf(5f));
                    float haloR = Theme.Sf(5.2f);
                    float dotR = Theme.Sf(3.3f);
                    using (var haloBrush = new SolidBrush(Theme.CardSurface))
                    using (var dotBrush = new SolidBrush(activeAccent))
                    {
                        g.FillEllipse(haloBrush, splitX - haloR, cy - haloR, haloR * 2f, haloR * 2f);
                        g.FillEllipse(dotBrush, splitX - dotR, cy - dotR, dotR * 2f, dotR * 2f);
                    }
                }
                else
                {
                    DrawSeriesLine(g, plot, curveA, activeAccent, Theme.Sf(2.0f), true, _beaconPhase);
                }
            }

            if (_showBar)
            {
                float barH = Theme.Sf(3f);
                var barTrack = new RectangleF(padX, Height - Theme.Sf(9f), Math.Max(20f, Width - padX * 2f), barH);
                using (GraphicsPath tp = KoraChrome.Chamfer(barTrack, Theme.Sf(1.5f)))
                using (var tBrush = new SolidBrush(Theme.Well))
                {
                    g.FillPath(tBrush, tp);
                }

                float fillW = Math.Max(0f, barTrack.Width * _barFill.Value);
                if (fillW >= 2f)
                {
                    var barFill = new RectangleF(barTrack.X, barTrack.Y, fillW, barTrack.Height);
                    using (GraphicsPath fp = KoraChrome.Flat(barFill))
                    using (var fBrush = new SolidBrush(activeAccent))
                    {
                        g.FillPath(fBrush, fp);
                    }
                }
            }
        }

        private void DrawDualLegend(Graphics g, Color primaryColor, int padX)
        {
            float right = Width - padX;
            int w2 = TextRenderer.MeasureText(_secondaryLabel, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int w1 = TextRenderer.MeasureText(_primaryLabel, Theme.FontMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

            float dotS = Theme.Sf(5f);
            float dotY = Theme.Sf(16f);
            float x2 = right - w2;
            float dot2X = x2 - Theme.Sf(9f);
            float x1 = dot2X - Theme.Sf(10f) - w1;
            float dot1X = x1 - Theme.Sf(9f);

            using (var b1 = new SolidBrush(primaryColor))
            using (var b2 = new SolidBrush(Theme.TextSecondary))
            {
                g.FillEllipse(b1, dot1X, dotY, dotS, dotS);
                g.FillEllipse(b2, dot2X, dotY, dotS, dotS);
            }
            TextRenderer.DrawText(g, _primaryLabel, Theme.FontMicro, new Rectangle((int)x1, Theme.S(11), w1 + 4, Theme.S(16)), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _secondaryLabel, Theme.FontMicro, new Rectangle((int)x2, Theme.S(11), w2 + 4, Theme.S(16)), Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        private void DrawSeriesArea(Graphics g, RectangleF plot, PointF[] curve, Color color)
        {
            float padBottom = Theme.Sf(2f);
            float usableH = Math.Max(4f, plot.Height - Theme.Sf(5f));
            var pts = new PointF[curve.Length + 2];
            for (int i = 0; i < curve.Length; i++)
            {
                pts[i] = new PointF(
                    plot.X + curve[i].X * plot.Width,
                    plot.Bottom - padBottom - curve[i].Y * usableH);
            }
            pts[curve.Length] = new PointF(plot.Right, plot.Bottom - 1f);
            pts[curve.Length + 1] = new PointF(plot.X, plot.Bottom - 1f);

            // 21st.dev #39900 Tweenly Chart KPI: subtle flat wash + crisp 4x4 halftone dot pattern
            using (var wash = new SolidBrush(Theme.WithAlpha(color, Theme.IsDark ? 18 : 14)))
            {
                g.FillPolygon(wash, pts);
            }
            Bitmap tile = GetHalftoneTile(color);
            using (var tex = new TextureBrush(tile, WrapMode.Tile))
            {
                g.FillPolygon(tex, pts);
            }
        }

        private static void DrawSeriesLine(Graphics g, RectangleF plot, PointF[] curve, Color color,
            float width, bool drawEndDot, float beaconPhase = 0f)
        {
            float padBottom = Theme.Sf(2f);
            float usableH = Math.Max(4f, plot.Height - Theme.Sf(5f));
            var pts = new PointF[curve.Length];
            for (int i = 0; i < curve.Length; i++)
            {
                pts[i] = new PointF(
                    plot.X + curve[i].X * plot.Width,
                    plot.Bottom - padBottom - curve[i].Y * usableH);
            }

            using (var pen = new Pen(color, width))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, pts);
            }

            if (drawEndDot && pts.Length > 0)
            {
                PointF last = pts[pts.Length - 1];
                float sonar = beaconPhase % 1f;
                float sonarR = Theme.Sf(3.5f) + sonar * Theme.Sf(8.5f);
                int sonarA = (int)Math.Round((1f - sonar) * (1f - sonar) * (Theme.IsDark ? 165f : 120f));
                if (sonarA > 4)
                {
                    using (var sp = new Pen(Color.FromArgb(sonarA, Theme.IsDark ? Theme.AccentBright : color), Theme.Sf(1.25f)))
                    {
                        g.DrawEllipse(sp, last.X - sonarR, last.Y - sonarR, sonarR * 2f, sonarR * 2f);
                    }
                }
                float haloR = Theme.Sf(5.0f);
                float dotR = Theme.Sf(3.2f);
                using (var halo = new SolidBrush(Theme.CardSurface))
                using (var dot = new SolidBrush(Theme.IsDark ? Theme.AccentBright : color))
                {
                    g.FillEllipse(halo, last.X - haloR, last.Y - haloR, haloR * 2f, haloR * 2f);
                    g.FillEllipse(dot, last.X - dotR, last.Y - dotR, dotR * 2f, dotR * 2f);
                }
            }
        }

        private static float MeasureRollingTextWidth(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                float digitWidth = 0f;
                for (int d = 0; d < 10; d++)
                {
                    float w = g.MeasureString(d.ToString(CultureInfo.InvariantCulture), font, PointF.Empty, format).Width;
                    if (w > digitWidth) digitWidth = w;
                }

                float total = 0f;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c >= '0' && c <= '9')
                        total += digitWidth;
                    else
                        total += g.MeasureString(c.ToString(), font, PointF.Empty, format).Width;
                }
                return total;
            }
        }

        private void DrawDeltaTrendPill(Graphics g, RectangleF headlineRect, string headlineText, Font heroFont, float alpha)
        {
            bool showArrow = Math.Abs(_deltaValue) >= 0.5;
            bool isUp = _deltaValue > 0.0;
            string deltaText = Math.Abs(_deltaValue).ToString("0.0", CultureInfo.InvariantCulture) + "%";

            Color fill;
            Color border;
            Color ink;
            if (!showArrow)
            {
                fill = Theme.MutedFill;
                border = Theme.MutedBorder;
                ink = Theme.TextMuted;
            }
            else if (_deltaValue <= -0.5)
            {
                fill = Theme.EmeraldFill;
                border = Theme.EmeraldBorder;
                ink = Theme.Emerald;
            }
            else if (_deltaValue > 15.0)
            {
                fill = Theme.RedFill;
                border = Theme.RedBorder;
                ink = Theme.Red;
            }
            else
            {
                fill = Theme.AmberFill;
                border = Theme.AmberBorder;
                ink = Theme.Amber;
            }

            float headlineW = MeasureRollingTextWidth(g, headlineText, heroFont) + Theme.Sf(2f);
            int textW = TextRenderer.MeasureText(deltaText, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            float arrowW = showArrow ? Theme.Sf(9f) : 0f;
            float pillW = textW + arrowW + Theme.Sf(12f);
            float pillH = Theme.Sf(18f);
            float pillX = headlineRect.X + headlineW + Theme.Sf(8f);
            float pillY = headlineRect.Y + (headlineRect.Height - pillH) * 0.5f + Theme.Sf(1f);

            if (pillX + pillW > headlineRect.Right)
                return;

            if (alpha < 0.99f)
            {
                fill = Theme.WithAlpha(fill, (int)Math.Round(fill.A * alpha));
                border = Theme.WithAlpha(border, (int)Math.Round(border.A * alpha));
                ink = Theme.LerpColor(Theme.CardSurface, ink, alpha);
            }

            var pillRect = new RectangleF(pillX, pillY, pillW, pillH);
            using (GraphicsPath path = KoraChrome.Chamfer(pillRect, Theme.Sf(4f))) // Kora creative v9: chamfered delta tag
            using (var bg = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(bg, path);
                if (border.A > 0) g.DrawPath(pen, path);
            }

            // 21st.dev #39900 Tweenly directional solid triangle glyph
            if (showArrow)
            {
                float ax = pillRect.X + Theme.Sf(6f);
                float acy = pillRect.Y + pillRect.Height * 0.5f;
                float aw = Theme.Sf(5.6f);
                float ah = Theme.Sf(4.4f);
                PointF[] tri = isUp
                    ? new PointF[]
                    {
                        new PointF(ax + aw * 0.5f, acy - ah * 0.5f),
                        new PointF(ax + aw, acy + ah * 0.5f),
                        new PointF(ax, acy + ah * 0.5f)
                    }
                    : new PointF[]
                    {
                        new PointF(ax, acy - ah * 0.5f),
                        new PointF(ax + aw, acy - ah * 0.5f),
                        new PointF(ax + aw * 0.5f, acy + ah * 0.5f)
                    };
                using (var ab = new SolidBrush(ink))
                {
                    g.FillPolygon(ab, tri);
                }
            }

            var textRect = new Rectangle(
                (int)Math.Round(pillRect.X + Theme.Sf(5f) + arrowW),
                (int)Math.Round(pillRect.Y),
                Math.Max(4, (int)Math.Round(pillRect.Width - Theme.Sf(9f) - arrowW)),
                (int)Math.Round(pillRect.Height));
            TextRenderer.DrawText(g, deltaText, Theme.FontMonoMicro, textRect, ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawMesoBarChart(Graphics g, RectangleF plot, Color activeAccent)
        {
            int count = _primaryRaw.Length;
            int visibleCount = Math.Min(count, BarMaxSlots);
            if (visibleCount <= 0) return;

            int dataOffset = count - visibleCount;
            int startSlot = BarMaxSlots - visibleCount;
            float slotW = plot.Width / BarMaxSlots;
            float usableH = Math.Max(Theme.Sf(8f), plot.Height - Theme.Sf(7f));
            float scrubT = _scrubAlpha.Value;
            int activeIdx = _scrubbing ? _scrubIndex : _lastHighlightIndex;
            int focusSlot = (scrubT > 0.02f && activeIdx >= dataOffset && activeIdx < count)
                ? (startSlot + (activeIdx - dataOffset))
                : (BarMaxSlots - 1);

            // OpenMotion 15-run-cadence-telemetry calibrated 4x4 DIP dot-matrix cadence chart
            float pitchY = Math.Max(Theme.Sf(4.0f), Math.Min(Theme.Sf(5.2f), slotW * 0.72f));
            int maxRows = Math.Max(3, (int)Math.Floor(usableH / pitchY));
            float baseDotR = Math.Max(Theme.Sf(1.15f), Math.Min(Theme.Sf(2.25f), Math.Min(slotW, pitchY) * 0.34f));

            float dotCx = 0f;
            float dotCy = 0f;
            bool hasDot = false;

            using (var br = new SolidBrush(activeAccent))
            for (int i = 0; i < visibleCount; i++)
            {
                int slot = startSlot + i;
                int dataIdx = dataOffset + i;
                float frac = Math.Max(0f, Math.Min(1f, _barTweens[slot].Value));
                float bh = Math.Max(Theme.Sf(3f), frac * usableH);
                float cx = plot.X + slot * slotW + slotW * 0.5f;
                float by = plot.Bottom - 1f - bh;

                int topRow = Math.Max(0, Math.Min(maxRows - 1, (int)Math.Floor((bh / usableH) * maxRows)));
                float distToFocus = Math.Abs(slot - focusSlot);
                float recency = Math.Max(0f, 1f - distToFocus / Math.Max(4f, BarMaxSlots * 0.28f));
                if (scrubT > 0.02f && dataIdx != activeIdx)
                {
                    recency *= (1f - 0.55f * scrubT);
                }

                for (int row = 0; row <= topRow; row++)
                {
                    bool isTop = (row == topRow);
                    float depthFrac = topRow > 0 ? (row / (float)topRow) : 1f;
                    float vRad = 0.64f + 0.36f * depthFrac;
                    float effRadMult = 0.78f + 0.22f * recency;
                    float r = baseDotR * vRad * effRadMult * (isTop ? 1.16f : 0.94f);
                    float cy = plot.Bottom - Theme.Sf(2.5f) - row * pitchY;
                    if (cy < plot.Y + Theme.Sf(1.5f)) continue;

                    float colorMix = Math.Max(0.20f, Math.Min(1.0f, 0.28f + 0.42f * depthFrac + 0.38f * recency + (isTop ? 0.16f : 0f)));
                    br.Color = colorMix >= 0.98f ? activeAccent : Theme.LerpColor(Theme.Well, activeAccent, colorMix);
                    g.FillEllipse(br, cx - r, cy - r, r * 2f, r * 2f);
                }

                // Live frontier breathing beacon on newest column when not scrubbing
                if (i == visibleCount - 1 && scrubT <= 0.05f)
                {
                    float sonar = _beaconPhase % 1f;
                    float bcy = Math.Max(plot.Y + Theme.Sf(2.5f), by - Theme.Sf(3.5f));
                    float sr = Theme.Sf(2.2f) + sonar * Theme.Sf(5.5f);
                    int sa = (int)Math.Round((1f - sonar) * (1f - sonar) * (Theme.IsDark ? 160f : 115f));
                    if (sa > 4)
                    {
                        using (var sp = new Pen(Color.FromArgb(sa, Theme.IsDark ? Theme.AccentBright : activeAccent), Theme.Sf(1.1f)))
                        {
                            g.DrawEllipse(sp, cx - sr, bcy - sr, sr * 2f, sr * 2f);
                        }
                    }
                    float dr = Theme.Sf(2.0f);
                    using (var db = new SolidBrush(Theme.IsDark ? Theme.AccentBright : activeAccent))
                    {
                        g.FillEllipse(db, cx - dr, bcy - dr, dr * 2f, dr * 2f);
                    }
                }

                if (scrubT > 0.02f && dataIdx == activeIdx)
                {
                    dotCx = cx;
                    dotCy = Math.Max(plot.Y + Theme.Sf(2.5f), by - Theme.Sf(4.5f));
                    hasDot = true;
                }
            }

            // 1px dot every 4px dotted live / scrub cursor hairline (15-run-cadence-telemetry)
            if (hasDot)
            {
                int dotAlpha = (int)Math.Round(255f * scrubT);
                if (dotAlpha > 4)
                {
                    using (var hairBr = new SolidBrush(Theme.WithAlpha(Theme.TextMuted, (int)(dotAlpha * 0.55f))))
                    {
                        float stepY = Theme.Sf(4f);
                        for (float py = plot.Y; py <= plot.Bottom - 2f; py += stepY)
                        {
                            g.FillRectangle(hairBr, dotCx - 0.5f, py, Theme.Sf(1.1f), Theme.Sf(1.3f));
                        }
                    }
                    float haloR = Theme.Sf(3.6f);
                    float dotR = Theme.Sf(2.3f);
                    using (var halo = new SolidBrush(Theme.WithAlpha(Theme.CardSurface, dotAlpha)))
                    using (var dot = new SolidBrush(Theme.WithAlpha(activeAccent, dotAlpha)))
                    {
                        g.FillEllipse(halo, dotCx - haloR, dotCy - haloR, haloR * 2f, haloR * 2f);
                        g.FillEllipse(dot, dotCx - dotR, dotCy - dotR, dotR * 2f, dotR * 2f);
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseHalftoneCache();
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ToastOverlayControl : Control, IAnimatable
    {
        private enum ToastPhase
        {
            Hidden,
            Entering,
            Holding,
            Exiting
        }

        private const int WM_NCHITTEST = 0x0084;
        private const int HTTRANSPARENT = -1;

        private readonly TweenValue _animProgress = new TweenValue(0f, 0.22f, CubicBezier.EaseOutStrong);
        private readonly SpringValue _checkDraw = SpringValue.CheckDraw(0f);
        private readonly EventHandler _themeHandler;

        private ToastPhase _phase = ToastPhase.Hidden;
        private string _message = "";
        private IconKind _icon = IconKind.Check;
        private bool _isWarning;
        private int _holdDurationMs = 2200;
        private Timer _holdTimer;
        private Rectangle _lastRegionRect = Rectangle.Empty;

        public ToastOverlayControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
            AccessibleRole = AccessibleRole.Alert;
            AccessibleName = "状态提示";
            BackColor = Theme.Canvas;
            Size = ComputePreferredSize();

            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                BackColor = Theme.Canvas;
                ApplyAutoSize();
                UpdateClipRegionForCurrentState(true);
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return ComputePreferredSize();
        }

        public void ShowToast(string message, IconKind icon = IconKind.Check, bool isWarning = false, int durationMs = 2200)
        {
            if (IsDisposed) return;

            _message = message ?? "";
            _icon = icon;
            _isWarning = isWarning;
            _holdDurationMs = durationMs < 400 ? 400 : durationMs;
            AccessibleName = string.IsNullOrEmpty(_message) ? "状态提示" : _message;

            if (_holdTimer != null) _holdTimer.Stop();

            ApplyAutoSize();

            if (_phase == ToastPhase.Hidden)
            {
                _animProgress.Snap(0f);
                _animProgress.AnimateTo(1f, 0.22f, CubicBezier.EaseOutStrong);
            }
            else if (_phase == ToastPhase.Holding)
            {
                _animProgress.Snap(0.65f);
                _animProgress.AnimateTo(1f, 0.15f, CubicBezier.EaseOutStrong);
            }
            else
            {
                float remain = Math.Max(0.10f, 0.22f * (1f - _animProgress.Value));
                _animProgress.AnimateTo(1f, remain, CubicBezier.EaseOutStrong);
            }

            if (_icon == IconKind.Check)
            {
                _checkDraw.Snap(0f);
                _checkDraw.Target = 1f;
            }
            else
            {
                _checkDraw.Snap(1f);
            }

            _phase = ToastPhase.Entering;
            UpdateClipRegionForCurrentState(true);

            if (!Visible) Visible = true;
            BringToFront();
            AnimationScheduler.Wake();
            Invalidate();
        }

        public bool Advance(float dt)
        {
            if (IsDisposed || _phase == ToastPhase.Hidden)
                return false;

            bool animMoving = _animProgress.Step(dt);
            bool checkMoving = _checkDraw.Step(dt);

            if (_phase == ToastPhase.Entering && !animMoving)
            {
                _phase = ToastPhase.Holding;
                StartHoldTimer();
            }
            else if (_phase == ToastPhase.Exiting && !animMoving)
            {
                _phase = ToastPhase.Hidden;
                if (Visible) Visible = false;
                return false;
            }

            if (animMoving || checkMoving)
            {
                if (animMoving) UpdateClipRegionForCurrentState(false);
                Invalidate();
                return true;
            }

            return false;
        }

        private void StartHoldTimer()
        {
            if (IsDisposed) return;
            if (_holdTimer == null)
            {
                _holdTimer = new Timer();
                _holdTimer.Tick += OnHoldTimerTick;
            }
            _holdTimer.Stop();
            _holdTimer.Interval = _holdDurationMs;
            _holdTimer.Start();
        }

        private void OnHoldTimerTick(object sender, EventArgs e)
        {
            if (_holdTimer != null) _holdTimer.Stop();
            if (IsDisposed || _phase != ToastPhase.Holding) return;

            _phase = ToastPhase.Exiting;
            _animProgress.AnimateTo(0f, 0.16f, CubicBezier.EaseOutStrong);
            AnimationScheduler.Wake();
            Invalidate();
        }

        private Size ComputePreferredSize()
        {
            string msg = _message ?? "";
            int textW = string.IsNullOrEmpty(msg) ? Theme.S(80)
                : TextRenderer.MeasureText(msg, Theme.FontBody, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;

            int padLeft = Theme.S(10);
            int badgeSize = _icon != IconKind.None ? Theme.S(22) : 0;
            int gap = _icon != IconKind.None ? Theme.S(8) : 0;
            int padRight = Theme.S(14);
            int minW = Theme.S(120);
            int maxW = Theme.S(380);
            if (Parent != null && Parent.ClientSize.Width > Theme.S(200))
            {
                maxW = Math.Min(maxW, Math.Max(minW, Parent.ClientSize.Width - Theme.S(64)));
            }

            int pillW = Math.Max(minW, Math.Min(maxW, padLeft + badgeSize + gap + textW + padRight));
            int pillH = Theme.S(38);
            int slideRoom = Theme.S(14);
            return new Size(pillW + 2, pillH + slideRoom + 2);
        }

        private void ApplyAutoSize()
        {
            Size next = ComputePreferredSize();
            if (Parent != null && Parent.ClientSize.Width > 0 && Parent.ClientSize.Height > 0)
            {
                int margin = Theme.S(16);
                int nx = Math.Max(margin, Parent.ClientSize.Width - margin - next.Width);
                int ny = Math.Max(margin, Parent.ClientSize.Height - margin - next.Height);
                Bounds = new Rectangle(nx, ny, next.Width, next.Height);
            }
            else
            {
                Size = next;
            }
        }

        private void ComputePillGeometry(out RectangleF restRect, out RectangleF animRect, out float offsetY, out float scale)
        {
            float eased = Math.Max(0f, Math.Min(1f, _animProgress.Value));
            float desiredPillH = Theme.Sf(38f);
            float maxPillH = Math.Max(Theme.Sf(24f), Height - 2f);
            float pillH = Math.Min(desiredPillH, maxPillH);
            offsetY = Theme.Sf(14f) * (1f - eased);
            scale = 0.95f + 0.05f * eased;

            float rw = Math.Max(Theme.Sf(40f), Width - 2f);
            restRect = new RectangleF(1f, 1f, rw, pillH);

            float cx = restRect.X + restRect.Width * 0.5f;
            float cy = restRect.Y + restRect.Height * 0.5f + offsetY;
            float sw = restRect.Width * scale;
            float sh = restRect.Height * scale;
            animRect = new RectangleF(cx - sw * 0.5f, cy - sh * 0.5f, sw, sh);
        }

        private void UpdateClipRegionForCurrentState(bool force)
        {
            if (IsDisposed || Width <= 4 || Height <= 4) return;

            RectangleF restRect;
            RectangleF animRect;
            float offsetY;
            float scale;
            ComputePillGeometry(out restRect, out animRect, out offsetY, out scale);

            Rectangle regionBounds = Rectangle.Intersect(
                new Rectangle(0, 0, Width, Height),
                new Rectangle(
                    (int)Math.Floor(animRect.X),
                    (int)Math.Floor(animRect.Y),
                    (int)Math.Ceiling(animRect.Width) + 1,
                    (int)Math.Ceiling(animRect.Height) + 1));

            if (regionBounds.Width < 4 || regionBounds.Height < 4) return;
            if (!force && regionBounds == _lastRegionRect) return;
            _lastRegionRect = regionBounds;

            float radius = Theme.Sf(10f) * scale;
            using (GraphicsPath path = KoraChrome.Chamfer(regionBounds, radius)) // Kora creative v9: chamfered toast
            {
                Region next = new Region(path);
                Region prev = Region;
                Region = next;
                if (prev != null) prev.Dispose();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateClipRegionForCurrentState(true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = new IntPtr(HTTRANSPARENT);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float alpha = Math.Max(0f, Math.Min(1f, _animProgress.Value));
            RectangleF restRect;
            RectangleF animRect;
            float offsetY;
            float scale;
            ComputePillGeometry(out restRect, out animRect, out offsetY, out scale);

            Color targetSurface = Theme.IsDark ? Theme.Raised : Theme.CardSurface;
            Color targetIconColor;
            Color targetIconTint;
            Color targetBorder;

            if (_isWarning)
            {
                targetIconColor = Theme.Amber;
                targetIconTint = Theme.AmberFill;
                targetBorder = Theme.LerpColor(Theme.HairlineStrong, Theme.Amber, Theme.IsDark ? 0.45f : 0.35f);
            }
            else if (_icon == IconKind.Check)
            {
                targetIconColor = Theme.Emerald;
                targetIconTint = Theme.EmeraldFill;
                targetBorder = Theme.LerpColor(Theme.HairlineStrong, Theme.Emerald, Theme.IsDark ? 0.42f : 0.32f);
            }
            else
            {
                targetIconColor = Theme.Accent;
                targetIconTint = Theme.AccentFill;
                targetBorder = Theme.HairlineStrong;
            }

            Color surface = Theme.LerpColor(Theme.Canvas, targetSurface, alpha);
            Color border = Theme.LerpColor(Theme.Canvas, targetBorder, alpha);
            Color iconColor = Theme.LerpColor(surface, targetIconColor, alpha);
            Color iconTint = Theme.WithAlpha(targetIconTint, (int)Math.Round(targetIconTint.A * alpha));
            Color textColor = Theme.LerpColor(surface, Theme.TextPrimary, alpha);

            using (var clearBrush = new SolidBrush(surface))
            {
                g.FillRectangle(clearBrush, ClientRectangle);
            }

            float radius = Theme.Sf(10f);
            var shiftedRest = new RectangleF(restRect.X, restRect.Y + offsetY, restRect.Width, restRect.Height);
            float cx = shiftedRest.X + shiftedRest.Width * 0.5f;
            float cy = shiftedRest.Y + shiftedRest.Height * 0.5f;

            float padLeft = Theme.Sf(10f);
            float badgeSize = _icon != IconKind.None ? Theme.Sf(22f) : 0f;
            float gap = _icon != IconKind.None ? Theme.Sf(8f) : 0f;
            float padRight = Theme.Sf(12f);

            GraphicsState st = g.Save();
            try
            {
                if (Math.Abs(scale - 1f) > 0.0005f)
                {
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(scale, scale);
                    g.TranslateTransform(-cx, -cy);
                }

                var strokeRect = new RectangleF(shiftedRest.X + 0.5f, shiftedRest.Y + 0.5f, shiftedRest.Width - 1f, shiftedRest.Height - 1f);
                using (GraphicsPath path = KoraChrome.Chamfer(strokeRect, radius))
                {
                    using (var fillBrush = new SolidBrush(surface))
                    {
                        g.FillPath(fillBrush, path);
                    }

                    if (Theme.IsDark && Theme.TopHighlight.A > 0)
                    {
                        int hlAlpha = (int)Math.Round(Theme.TopHighlight.A * alpha);
                        float inset = Math.Max(2f, Math.Min(radius, strokeRect.Width * 0.45f));
                        if (hlAlpha > 0 && strokeRect.Width > inset * 2f + 1f)
                        {
                            using (var hlPen = new Pen(Theme.WithAlpha(Theme.TopHighlight, hlAlpha), 1f))
                            {
                                g.DrawLine(hlPen, strokeRect.X + inset, strokeRect.Y + 1f,
                                    strokeRect.Right - inset, strokeRect.Y + 1f);
                            }
                        }
                    }

                    using (var borderPen = new Pen(border, 1f))
                    {
                        g.DrawPath(borderPen, path);
                    }
                }

                if (_icon != IconKind.None)
                {
                    float bx = shiftedRest.X + padLeft;
                    float by = shiftedRest.Y + (shiftedRest.Height - badgeSize) * 0.5f;
                    if (iconTint.A > 0)
                    {
                        using (var tintBrush = new SolidBrush(iconTint))
                        {
                            g.FillEllipse(tintBrush, bx, by, badgeSize, badgeSize);
                        }
                    }

                    float iconSize = Theme.Sf(13f);
                    var iconBox = new RectangleF(bx + (badgeSize - iconSize) * 0.5f, by + (badgeSize - iconSize) * 0.5f, iconSize, iconSize);
                    if (_icon == IconKind.Check)
                    {
                        MotionPrimitives.DrawProgressiveCheck(g, iconBox, iconColor, Theme.Sf(1.65f), _checkDraw.Value);
                    }
                    else
                    {
                        Icons.Draw(g, _icon, iconBox, iconColor, Theme.Sf(1.45f));
                    }
                }
            }
            finally
            {
                g.Restore(st);
            }

            if (!string.IsNullOrEmpty(_message))
            {
                int textX = (int)Math.Round(animRect.X + (padLeft + badgeSize + gap) * scale);
                int textRight = (int)Math.Round(animRect.Right - padRight * scale);
                int textW = Math.Max(0, textRight - textX);
                if (textW > 4)
                {
                    var textRect = new Rectangle(textX, (int)Math.Round(animRect.Y), textW, (int)Math.Round(animRect.Height));
                    TextRenderer.DrawText(g, _message, Theme.FontBody, textRect, textColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_holdTimer != null)
                {
                    _holdTimer.Stop();
                    _holdTimer.Tick -= OnHoldTimerTick;
                    _holdTimer.Dispose();
                    _holdTimer = null;
                }
                AnimationScheduler.Unregister(this);
                Theme.ThemeChanged -= _themeHandler;
                Region prev = Region;
                Region = null;
                if (prev != null) prev.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // 21st.dev #26923 Segmented Tabs (by micka_design): pure-flat recessed track,
    // spring-sliding active pill, fluid hover preview, and full native UIA3 support.
    internal sealed class SegmentedTabItem
    {
        public string Value;
        public string Label;
        public IconKind Icon;
    }

    internal sealed class SegmentedTabControl : Control, IAnimatable
    {
        // Kora creative v9: when true, chamfer corners take the parent background instead of the bar color
        public bool CornerUsesParentBack { get; set; }
        private Color CornerBack { get { return CornerUsesParentBack && Parent != null ? Parent.BackColor : Theme.CardSurface; } }
        private readonly List<SegmentedTabItem> _items = new List<SegmentedTabItem>();
        private RectangleF[] _itemRects = new RectangleF[0];
        private int _selectedIndex;
        private int _hoveredIndex = -1;
        private readonly SpringValue _activeX = SpringValue.SidebarGlide(0f);
        private readonly SpringValue _activeW = SpringValue.SidebarGlide(0f);
        private readonly SpringValue _hoverX = SpringValue.SidebarGlide(0f);
        private readonly SpringValue _hoverW = SpringValue.SidebarGlide(0f);
        private readonly TweenValue _hoverAlpha = new TweenValue(0f, 0.10f, CubicBezier.EaseOutStrong);
        private bool _hoverHasPos;
        private bool _compactIconsOnly;
        private readonly EventHandler _themeHandler;
        private readonly UiaHostRoot _uiaRoot;

        public event EventHandler<int> SelectedIndexChanged;

        public SegmentedTabControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "分段切换";
            Size = Theme.SSize(140, 30);
            _uiaRoot = new UiaHostRoot(this, "分段切换", ControlType.Tab.Id, BuildUiaNodes);
            AnimationScheduler.Register(this);
            _themeHandler = delegate
            {
                LayoutItems(true);
                Invalidate();
            };
            Theme.ThemeChanged += _themeHandler;
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set { SelectIndex(value, false, false); }
        }

        public string SelectedValue
        {
            get
            {
                if (_selectedIndex >= 0 && _selectedIndex < _items.Count) return _items[_selectedIndex].Value;
                return "";
            }
        }

        public void SetItems(params SegmentedTabItem[] items)
        {
            _items.Clear();
            if (items != null)
            {
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i] != null) _items.Add(items[i]);
                }
            }
            if (_selectedIndex >= _items.Count) _selectedIndex = Math.Max(0, _items.Count - 1);
            _hoveredIndex = -1;
            _hoverHasPos = false;
            _hoverAlpha.Snap(0f);
            LayoutItems(true);
            Invalidate();
        }

        public void SelectByValue(string value, bool animate)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].Value, value, StringComparison.Ordinal))
                {
                    SelectIndex(i, animate, false);
                    return;
                }
            }
        }

        public void SelectIndex(int index, bool animate, bool raiseEvent)
        {
            if (_items.Count == 0) return;
            int clamped = Math.Max(0, Math.Min(_items.Count - 1, index));
            bool changed = clamped != _selectedIndex;
            _selectedIndex = clamped;
            if (_itemRects.Length == _items.Count)
            {
                RectangleF r = _itemRects[_selectedIndex];
                if (animate)
                {
                    _activeX.Target = r.X;
                    _activeW.Target = r.Width;
                    AnimationScheduler.Wake();
                }
                else
                {
                    _activeX.Snap(r.X);
                    _activeW.Snap(r.Width);
                }
            }
            Invalidate();
            if (changed && raiseEvent && SelectedIndexChanged != null)
            {
                SelectedIndexChanged(this, _selectedIndex);
            }
        }

        public bool CompactIconsOnly
        {
            get { return _compactIconsOnly; }
            set
            {
                if (_compactIconsOnly == value) return;
                _compactIconsOnly = value;
                LayoutItems(true);
                Invalidate();
            }
        }

        public int PreferredWidth()
        {
            return PreferredWidth(_compactIconsOnly);
        }

        public int PreferredWidth(bool iconsOnly)
        {
            if (_items.Count == 0) return Theme.S(60);
            int pad = Theme.S(3);
            int total = pad * 2;
            for (int i = 0; i < _items.Count; i++)
            {
                total += MeasureItemWidth(_items[i], iconsOnly);
                if (i > 0) total += Theme.S(2);
            }
            return total;
        }

        private static int MeasureItemWidth(SegmentedTabItem item, bool compactIconsOnly)
        {
            if (compactIconsOnly && item.Icon != IconKind.None)
            {
                return Theme.S(28);
            }
            string label = item.Label ?? "";
            int textW = string.IsNullOrEmpty(label) ? 0
                : TextRenderer.MeasureText(label, Theme.FontSmall, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int iconW = item.Icon != IconKind.None ? Theme.S(13) : 0;
            int gap = (iconW > 0 && textW > 0) ? Theme.S(5) : 0;
            return Math.Max(Theme.S(28), iconW + gap + textW + Theme.S(16));
        }

        private void LayoutItems(bool snapActive)
        {
            int count = _items.Count;
            if (count == 0 || Width <= 4 || Height <= 4)
            {
                _itemRects = new RectangleF[0];
                return;
            }
            _itemRects = new RectangleF[count];
            float pad = Theme.Sf(3f);
            float gap = Theme.Sf(2f);
            float innerW = Math.Max(10f, Width - pad * 2f - gap * (count - 1));
            float innerH = Math.Max(10f, Height - pad * 2f);

            int[] pref = new int[count];
            int prefSum = 0;
            for (int i = 0; i < count; i++)
            {
                pref[i] = MeasureItemWidth(_items[i], _compactIconsOnly);
                prefSum += pref[i];
            }

            float x = pad;
            for (int i = 0; i < count; i++)
            {
                float w = (i == count - 1)
                    ? Math.Max(10f, Width - pad - x)
                    : (prefSum > 0 ? innerW * (pref[i] / (float)prefSum) : innerW / count);
                _itemRects[i] = new RectangleF(x, pad, w, innerH);
                x += w + gap;
            }

            if (_selectedIndex >= 0 && _selectedIndex < count)
            {
                RectangleF r = _itemRects[_selectedIndex];
                if (snapActive || _activeW.Value <= 1f)
                {
                    _activeX.Snap(r.X);
                    _activeW.Snap(r.Width);
                }
                else
                {
                    _activeX.Target = r.X;
                    _activeW.Target = r.Width;
                }
            }
        }

        public bool Advance(float dt)
        {
            bool a = _activeX.Step(dt);
            bool b = _activeW.Step(dt);
            bool c = _hoverX.Step(dt);
            bool d = _hoverW.Step(dt);
            bool e = _hoverAlpha.Step(dt);
            if (!e && _hoverAlpha.Value <= 0.001f && _hoveredIndex < 0)
            {
                _hoverHasPos = false;
            }
            if (a || b || c || d || e) Invalidate();
            return a || b || c || d || e;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutItems(true);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int hit = -1;
            for (int i = 0; i < _itemRects.Length; i++)
            {
                if (_itemRects[i].Contains(e.X, e.Y))
                {
                    hit = i;
                    break;
                }
            }
            if (hit != _hoveredIndex)
            {
                _hoveredIndex = hit;
                if (hit >= 0 && hit != _selectedIndex && hit < _itemRects.Length)
                {
                    RectangleF hr = _itemRects[hit];
                    if (!_hoverHasPos)
                    {
                        _hoverX.Snap(hr.X);
                        _hoverW.Snap(hr.Width);
                        _hoverHasPos = true;
                    }
                    else
                    {
                        _hoverX.Target = hr.X;
                        _hoverW.Target = hr.Width;
                    }
                    _hoverAlpha.AnimateTo(1f, 0.09f, CubicBezier.EaseOutStrong);
                }
                else
                {
                    _hoverAlpha.AnimateTo(0f, 0.10f, CubicBezier.EaseOutStrong);
                }
                AnimationScheduler.Wake();
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoveredIndex != -1)
            {
                _hoveredIndex = -1;
                _hoverAlpha.AnimateTo(0f, 0.10f, CubicBezier.EaseOutStrong);
                AnimationScheduler.Wake();
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                for (int i = 0; i < _itemRects.Length; i++)
                {
                    if (_itemRects[i].Contains(e.X, e.Y))
                    {
                        SelectIndex(i, true, true);
                        break;
                    }
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_items.Count > 0)
            {
                if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down)
                {
                    SelectIndex((_selectedIndex + 1) % _items.Count, true, true);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up)
                {
                    SelectIndex((_selectedIndex - 1 + _items.Count) % _items.Count, true, true);
                    e.Handled = true;
                }
            }
            base.OnKeyDown(e);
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
            if (_itemRects.Length != _items.Count) LayoutItems(true);
            for (int i = 0; i < _items.Count; i++)
            {
                int idx = i;
                SegmentedTabItem item = _items[i];
                Rectangle bounds = i < _itemRects.Length ? Rectangle.Round(_itemRects[i]) : ClientRectangle;
                nodes.Add(new UiaVirtualNode
                {
                    StableId = "seg:" + (item.Value ?? i.ToString(CultureInfo.InvariantCulture)),
                    Name = item.Label ?? "",
                    ControlTypeId = ControlType.Button.Id,
                    ClientBounds = bounds,
                    IsSelected = i == _selectedIndex,
                    IsOffscreen = !Visible,
                    InvokeAction = delegate
                    {
                        if (!IsDisposed) SelectIndex(idx, true, true);
                    }
                });
            }
            return nodes;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            Graphics g = e.Graphics;
            // Kora creative v9: own background so chamfer corners match the bar
            using (var segBg = new SolidBrush(CornerBack)) g.FillRectangle(segBg, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var outer = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            using (GraphicsPath trackPath = KoraChrome.Chamfer(outer, Theme.Sf(7f)))
            using (var trackBg = new SolidBrush(Theme.Well))
            using (var trackBorder = new Pen(Theme.Hairline, 1f))
            {
                g.FillPath(trackBg, trackPath);
                g.DrawPath(trackBorder, trackPath);
            }

            if (_itemRects.Length != _items.Count) LayoutItems(true);
            float pad = Theme.Sf(3f);
            float itemH = Math.Max(8f, Height - pad * 2f);
            float innerR = Theme.Sf(5f);

            // Fluid hover highlight behind inactive tab
            float hAlpha = _hoverAlpha.Value;
            if (_hoverHasPos && hAlpha > 0.02f && _hoverW.Value > 4f)
            {
                var hRect = new RectangleF(_hoverX.Value, pad, _hoverW.Value, itemH);
                Color hColor = Theme.IsDark
                    ? Color.FromArgb((int)Math.Round(30f * hAlpha), 255, 255, 255)
                    : Theme.WithAlpha(Theme.TextPrimary, (int)Math.Round(18f * hAlpha));
                using (GraphicsPath hp = KoraChrome.Chamfer(hRect, innerR))
                using (var hb = new SolidBrush(hColor))
                {
                    g.FillPath(hb, hp);
                }
            }

            // Sliding active segment pill
            if (_items.Count > 0 && _activeW.Value > 4f)
            {
                var aRect = new RectangleF(_activeX.Value, pad, _activeW.Value - 0.5f, itemH - 0.5f);
                Color activeBg = Theme.IsDark ? Theme.Raised : Theme.CardSurface;
                Color activeBorder = Focused && ShowFocusCues ? Theme.Accent : Theme.HairlineStrong;
                using (GraphicsPath ap = KoraChrome.Chamfer(aRect, innerR))
                using (var ab = new SolidBrush(activeBg))
                using (var aPen = new Pen(activeBorder, 1f))
                {
                    g.FillPath(ab, ap);
                    g.DrawPath(aPen, ap);
                }
            }

            // Segment icons & labels
            for (int i = 0; i < _items.Count && i < _itemRects.Length; i++)
            {
                SegmentedTabItem item = _items[i];
                RectangleF r = _itemRects[i];
                bool selected = i == _selectedIndex;
                bool active = selected || i == _hoveredIndex;
                Color ink = selected ? Theme.TextPrimary : (active ? Theme.TextPrimary : Theme.TextSecondary); // Kora creative v9: readable unselected segment
                Font font = selected ? Theme.FontBodyMedium : Theme.FontSmall;

                bool iconOnlyItem = _compactIconsOnly && item.Icon != IconKind.None;
                string label = iconOnlyItem ? "" : (item.Label ?? "");
                int textW = string.IsNullOrEmpty(label) ? 0
                    : TextRenderer.MeasureText(label, font, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                float iconS = item.Icon != IconKind.None ? Theme.Sf(12.5f) : 0f;
                float gap = (iconS > 0f && textW > 0) ? Theme.Sf(4.5f) : 0f;
                float totalW = iconS + gap + textW;
                float sx = r.X + Math.Max(Theme.Sf(2f), (r.Width - totalW) * 0.5f);

                if (item.Icon != IconKind.None)
                {
                    Icons.Draw(g, item.Icon, new RectangleF(sx, r.Y + (r.Height - iconS) * 0.5f, iconS, iconS),
                        selected ? Theme.Accent : ink, Theme.Sf(selected ? 1.55f : 1.35f));
                }
                if (textW > 0)
                {
                    int tx = (int)Math.Round(sx + iconS + gap);
                    int tw = Math.Max(4, (int)Math.Round(r.Right - Theme.Sf(3f)) - tx);
                    TextRenderer.DrawText(g, label, font, new Rectangle(tx, (int)Math.Round(r.Y), tw, (int)Math.Round(r.Height)), ink,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }
            }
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
