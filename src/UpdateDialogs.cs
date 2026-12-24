using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Unified Update Announcement & Auto-Update Dialog styled 1:1 with Kora's
    /// Warm Paper Light / Obsidian Dark architectural card system:
    /// - DWM-matched dark/light native titlebar & border (NativeChrome.Apply)
    /// - Custom scrollable Markdown release-notes card with Kora's floating thin scrollbar
    /// - AnimatedSwitchControl toggle & rounded ActionButtonControl footer buttons
    /// </summary>
    internal sealed class UpdateDialog : Form
    {
        private readonly UpdatePreferences _prefs;
        private readonly Action _requestAppExitForUpdate;
        private ReleaseInfo _release;
        private bool _isUpdateAvailable;
        private bool _downloading;
        private CancellationTokenSource _downloadCts;

        private readonly KoraMarkdownNotesView _notesView = new KoraMarkdownNotesView();
        private readonly KoraFlatProgressBar _progressBar = new KoraFlatProgressBar();
        private readonly Label _statusLabel = new Label();
        private readonly AnimatedSwitchControl _autoCheckSwitch = new AnimatedSwitchControl();
        private readonly ActionButtonControl _openWebBtn = new ActionButtonControl();
        private readonly ActionButtonControl _secondaryBtn = new ActionButtonControl();
        private readonly ActionButtonControl _closeBtn = new ActionButtonControl();
        private readonly ActionButtonControl _primaryBtn = new ActionButtonControl();

        private string _headerBadge = "";
        private string _headerTitle = "";
        private string _headerMeta = "";
        private int _headerHeight;
        private int _footerTopY;
        private Icon _appIcon;

        public UpdateDialog(ReleaseInfo release, bool isUpdateAvailable, UpdatePreferences prefs, Action requestAppExitForUpdate)
        {
            _release = release ?? AutoUpdater.GetLocalCurrentAnnouncement();
            _isUpdateAvailable = isUpdateAvailable;
            _prefs = prefs ?? UpdatePreferences.LoadFromDisk();
            _requestAppExitForUpdate = requestAppExitForUpdate;

            Text = isUpdateAvailable ? (BrandAsset.AppName + " — 发现新版本") : (BrandAsset.AppName + " — 更新公告");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

            ClientSize = Theme.SSize(580, 520);
            BackColor = Theme.Canvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            _appIcon = NativeChrome.CreateAppIcon();
            Icon = _appIcon;

            BuildUi();
            ApplyReleaseToUi();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeChrome.Apply(this, Theme.IsDark);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            NativeChrome.Apply(this, Theme.IsDark);
            AnimationScheduler.Wake();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && !_downloading)
            {
                e.Handled = true;
                Close();
            }
            else if (e.KeyCode == Keys.Enter && !_downloading && !_isUpdateAvailable)
            {
                e.Handled = true;
                OnPrimaryButtonClick(this, EventArgs.Empty);
            }
        }

        private void BuildUi()
        {
            int pad = Theme.S(20);
            int innerW = ClientSize.Width - pad * 2;
            _headerHeight = Theme.S(76);
            _footerTopY = ClientSize.Height - Theme.S(60);

            // Release notes card with generous padding & floating Kora scrollbar
            int notesTop = _headerHeight + Theme.S(14);
            int notesBottom = _footerTopY - Theme.S(34);
            _notesView.Bounds = new Rectangle(pad, notesTop, innerW, Math.Max(Theme.S(180), notesBottom - notesTop));
            Controls.Add(_notesView);

            // Sleek thin progress track (visible only while downloading)
            _progressBar.Bounds = new Rectangle(pad, notesBottom + Theme.S(8), innerW, Theme.S(5));
            _progressBar.Visible = false;
            Controls.Add(_progressBar);

            // Inline status line between notes card and footer
            _statusLabel.Bounds = new Rectangle(pad, notesBottom + Theme.S(14), innerW, Theme.S(18));
            _statusLabel.Font = Theme.FontMicro;
            _statusLabel.ForeColor = Theme.TextMuted;
            _statusLabel.BackColor = Color.Transparent;
            _statusLabel.AutoEllipsis = true;
            _statusLabel.Text = "";
            Controls.Add(_statusLabel);

            // Footer bar controls
            int btnH = Theme.S(32);
            int btnY = _footerTopY + (ClientSize.Height - _footerTopY - btnH) / 2;

            _autoCheckSwitch.Text = "启动时自动检查更新";
            _autoCheckSwitch.Checked = _prefs.AutoCheckEnabled;
            _autoCheckSwitch.Bounds = new Rectangle(pad, btnY, Theme.S(162), btnH);
            _autoCheckSwitch.CheckedChanged += delegate
            {
                _prefs.AutoCheckEnabled = _autoCheckSwitch.Checked;
                _prefs.SaveToDisk();
            };
            Controls.Add(_autoCheckSwitch);

            _openWebBtn.Text = "GitHub";
            _openWebBtn.Variant = ActionButtonControl.ButtonVariant.Subtle;
            _openWebBtn.Icon = IconKind.Export;
            _openWebBtn.Bounds = new Rectangle(_autoCheckSwitch.Right + Theme.S(6), btnY, Theme.S(84), btnH);
            _openWebBtn.Click += delegate
            {
                OpenUrlSafe(!string.IsNullOrEmpty(_release.HtmlUrl) ? _release.HtmlUrl : AutoUpdater.ReleasesPageUrl);
            };
            Controls.Add(_openWebBtn);

            _primaryBtn.Text = "知道了";
            _primaryBtn.Variant = ActionButtonControl.ButtonVariant.Primary;
            _primaryBtn.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(98), btnY, Theme.S(98), btnH);
            _primaryBtn.Click += OnPrimaryButtonClick;
            Controls.Add(_primaryBtn);

            _closeBtn.Text = "检查更新";
            _closeBtn.Variant = ActionButtonControl.ButtonVariant.Secondary;
            _closeBtn.Icon = IconKind.Refresh;
            _closeBtn.Bounds = new Rectangle(_primaryBtn.Left - Theme.S(8) - Theme.S(94), btnY, Theme.S(94), btnH);
            _closeBtn.Click += OnCloseButtonClick;
            Controls.Add(_closeBtn);

            _secondaryBtn.Text = "跳过此版本";
            _secondaryBtn.Variant = ActionButtonControl.ButtonVariant.Subtle;
            _secondaryBtn.Bounds = new Rectangle(_closeBtn.Left - Theme.S(6) - Theme.S(84), btnY, Theme.S(84), btnH);
            _secondaryBtn.Click += OnSecondaryButtonClick;
            Controls.Add(_secondaryBtn);
        }

        private void LayoutFooterButtons()
        {
            int pad = Theme.S(20);
            int btnH = Theme.S(32);
            int btnY = _footerTopY + (ClientSize.Height - _footerTopY - btnH) / 2;

            int primW = _isUpdateAvailable ? Theme.S(126) : Theme.S(88);
            _primaryBtn.Bounds = new Rectangle(ClientSize.Width - pad - primW, btnY, primW, btnH);

            int closeW = _isUpdateAvailable ? Theme.S(80) : Theme.S(96);
            _closeBtn.Bounds = new Rectangle(_primaryBtn.Left - Theme.S(8) - closeW, btnY, closeW, btnH);

            int secW = Theme.S(82);
            _secondaryBtn.Bounds = new Rectangle(_closeBtn.Left - Theme.S(6) - secW, btnY, secW, btnH);

            // Keep left controls tidy when update-available shows 3 right buttons
            int leftRightEdge = (_secondaryBtn.Visible ? _secondaryBtn.Left : _closeBtn.Left) - Theme.S(10);
            int webW = Theme.S(78);
            if (_autoCheckSwitch.Right + Theme.S(6) + webW <= leftRightEdge)
            {
                _openWebBtn.Visible = true;
                _openWebBtn.Bounds = new Rectangle(_autoCheckSwitch.Right + Theme.S(6), btnY, webW, btnH);
            }
            else
            {
                _openWebBtn.Visible = false;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = Theme.S(20);

            // Clean architectural header band matching MonitorWindow top bar
            var headerRect = new Rectangle(0, 0, ClientSize.Width, _headerHeight);
            using (var hBg = new SolidBrush(Theme.CardSurface))
            {
                g.FillRectangle(hBg, headerRect);
            }
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, 0, _headerHeight - 1, ClientSize.Width, _headerHeight - 1);
            }

            // Version pill badge on the right of title row
            int badgeW = 0;
            int badgeH = Theme.S(22);
            int titleY = Theme.S(15);
            int titleH = Theme.S(26);
            if (!string.IsNullOrEmpty(_headerBadge))
            {
                int textW = TextRenderer.MeasureText(_headerBadge, Theme.FontMonoMicro, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                badgeW = textW + Theme.S(16);
                var badgeRect = new RectangleF(ClientSize.Width - pad - badgeW, titleY + (titleH - badgeH) * 0.5f, badgeW, badgeH);
                Color bFill = _isUpdateAvailable ? Theme.EmeraldFill : Theme.AccentFill;
                Color bBorder = _isUpdateAvailable ? Theme.EmeraldBorder : Theme.AccentBorder;
                Color bInk = _isUpdateAvailable ? Theme.Emerald : Theme.Accent;
                using (GraphicsPath bp = KoraChrome.Chamfer(badgeRect, Theme.Sf(4f))) // Kora creative v9: chamfered version tag
                using (var bg = new SolidBrush(bFill))
                using (var pen = new Pen(bBorder, 1f))
                {
                    g.FillPath(bg, bp);
                    g.DrawPath(pen, bp);
                }
                TextRenderer.DrawText(g, _headerBadge, Theme.FontMonoMicro, Rectangle.Round(badgeRect), bInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }

            int titleAvailW = Math.Max(Theme.S(80), ClientSize.Width - pad * 2 - (badgeW > 0 ? badgeW + Theme.S(10) : 0));
            TextRenderer.DrawText(g, _headerTitle, Theme.FontCardTitle,
                new Rectangle(pad, titleY, titleAvailW, titleH),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(g, _headerMeta, Theme.FontMicro,
                new Rectangle(pad, Theme.S(45), ClientSize.Width - pad * 2, Theme.S(18)),
                Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            // Subtle architectural footer band
            var footerRect = new Rectangle(0, _footerTopY, ClientSize.Width, ClientSize.Height - _footerTopY);
            using (var fBg = new SolidBrush(Theme.CardSurface))
            {
                g.FillRectangle(fBg, footerRect);
            }
            using (var sep = new Pen(Theme.Hairline, 1f))
            {
                g.DrawLine(sep, 0, _footerTopY, ClientSize.Width, _footerTopY);
            }
        }

        private void ApplyReleaseToUi()
        {
            if (_isUpdateAvailable)
            {
                Text = BrandAsset.AppName + " — 发现新版本 v" + _release.Version;
                _headerBadge = "NEW v" + _release.Version;
                _headerTitle = "发现新版本 Kora v" + _release.Version;
                string sizeStr = _release.AssetSizeBytes > 0
                    ? (" · 安装包 " + (_release.AssetSizeBytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB")
                    : "";
                string dateStr = _release.PublishedAtUtc.HasValue
                    ? (" · 发布于 " + _release.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd"))
                    : "";
                _headerMeta = "当前版本 v" + Program.AppVersion + "  →  最新版本 v" + _release.Version + dateStr + sizeStr;

                _primaryBtn.Text = !string.IsNullOrEmpty(_release.DownloadUrl) ? "立即下载并更新" : "前往下载页面";
                _primaryBtn.Icon = IconKind.None;
                _primaryBtn.Visible = true;
                _closeBtn.Text = "稍后提醒";
                _closeBtn.Icon = IconKind.None;
                _secondaryBtn.Text = "跳过此版本";
                _secondaryBtn.Visible = true;
            }
            else
            {
                Text = BrandAsset.AppName + " — 更新公告";
                _headerBadge = "v" + (!string.IsNullOrEmpty(_release.Version) ? _release.Version : Program.AppVersion);
                _headerTitle = !string.IsNullOrEmpty(_release.Title) ? _release.Title : ("Kora v" + Program.AppVersion + " 更新公告");
                string dateStr = _release.PublishedAtUtc.HasValue && !_release.IsLocalFallback
                    ? (" · 发布于 " + _release.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd"))
                    : "";
                _headerMeta = "当前版本 v" + Program.AppVersion + dateStr + (_release.IsLocalFallback ? " · 本地内置说明" : " · GitHub Releases");

                _primaryBtn.Text = "知道了";
                _primaryBtn.Icon = IconKind.Check;
                _primaryBtn.Visible = true;
                _closeBtn.Text = "检查更新";
                _closeBtn.Icon = IconKind.Refresh;
                _secondaryBtn.Visible = false;
            }

            LayoutFooterButtons();
            _notesView.SetMarkdown(_release.Body);
            Invalidate();
        }

        private async void OnPrimaryButtonClick(object sender, EventArgs e)
        {
            if (!_isUpdateAvailable)
            {
                _prefs.LastSeenAnnouncementVersion = Program.AppVersion;
                _prefs.SaveToDisk();
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            if (_downloading)
            {
                if (_downloadCts != null) _downloadCts.Cancel();
                return;
            }

            if (string.IsNullOrEmpty(_release.DownloadUrl))
            {
                OpenUrlSafe(_release.HtmlUrl);
                return;
            }

            _downloading = true;
            _downloadCts = new CancellationTokenSource();
            _primaryBtn.Text = "取消下载";
            _closeBtn.Enabled = false;
            _secondaryBtn.Enabled = false;
            _progressBar.Visible = true;
            _progressBar.Progress = 0f;
            _statusLabel.ForeColor = Theme.TextSecondary;
            _statusLabel.Text = "正在准备下载…";

            try
            {
                string stagedDir = await AutoUpdater.DownloadAndStageUpdateAsync(_release, delegate(UpdateDownloadProgress prog)
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            if (IsDisposed) return;
                            _progressBar.Progress = Math.Max(0f, Math.Min(1f, prog.Percent / 100f));
                            if (prog.TotalBytes > 0)
                            {
                                double mbCur = prog.BytesReceived / (1024.0 * 1024.0);
                                double mbTot = prog.TotalBytes / (1024.0 * 1024.0);
                                _statusLabel.Text = prog.Stage + " " +
                                    mbCur.ToString("0.00", CultureInfo.InvariantCulture) + " / " +
                                    mbTot.ToString("0.00", CultureInfo.InvariantCulture) + " MB (" + prog.Percent + "%)";
                            }
                            else
                            {
                                _statusLabel.Text = prog.Stage;
                            }
                        });
                    }
                    catch (Exception) { }
                }, _downloadCts.Token);

                if (IsDisposed || _downloadCts == null || _downloadCts.IsCancellationRequested) return;

                _statusLabel.ForeColor = Theme.Emerald;
                _statusLabel.Text = "校验通过，正在重启并应用更新…";
                int pid = Process.GetCurrentProcess().Id;
                string installDir = AppDomain.CurrentDomain.BaseDirectory;
                bool launched = AutoUpdater.LaunchApplyScriptAndPrepareRestart(stagedDir, pid, installDir);
                if (!launched)
                {
                    _statusLabel.ForeColor = Theme.Red;
                    _statusLabel.Text = "无法启动更新替换脚本，请前往 GitHub 手动下载安装包。";
                    return;
                }

                DialogResult = DialogResult.OK;
                Close();
                if (_requestAppExitForUpdate != null) _requestAppExitForUpdate();
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed)
                {
                    _statusLabel.ForeColor = Theme.TextMuted;
                    _statusLabel.Text = "已取消下载。";
                }
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    _statusLabel.ForeColor = Theme.Red;
                    _statusLabel.Text = error.Message;
                }
            }
            finally
            {
                _downloading = false;
                if (_downloadCts != null) { _downloadCts.Dispose(); _downloadCts = null; }
                if (!IsDisposed)
                {
                    _primaryBtn.Text = "立即下载并更新";
                    _closeBtn.Enabled = true;
                    _secondaryBtn.Enabled = true;
                }
            }
        }

        private async void OnCloseButtonClick(object sender, EventArgs e)
        {
            if (_isUpdateAvailable)
            {
                Close();
                return;
            }

            _closeBtn.Enabled = false;
            _statusLabel.ForeColor = Theme.TextSecondary;
            _statusLabel.Text = "正在向 GitHub 检查最新版本…";
            try
            {
                UpdateCheckResult res = await AutoUpdater.CheckLatestAsync();
                if (IsDisposed) return;
                if (!res.Success)
                {
                    _statusLabel.ForeColor = Theme.Amber;
                    _statusLabel.Text = res.ErrorMessage;
                }
                else if (res.HasUpdate && res.LatestRelease != null)
                {
                    _release = res.LatestRelease;
                    _isUpdateAvailable = true;
                    _statusLabel.ForeColor = Theme.Emerald;
                    _statusLabel.Text = "已检测到新版本 v" + res.LatestRelease.Version + "，可立即自动更新。";
                    ApplyReleaseToUi();
                }
                else
                {
                    if (res.LatestRelease != null &&
                        !string.IsNullOrEmpty(res.LatestRelease.Body) &&
                        AutoUpdater.CompareVersions(res.LatestRelease.Version, Program.AppVersion) >= 0)
                    {
                        _release = res.LatestRelease;
                        ApplyReleaseToUi();
                    }
                    _statusLabel.ForeColor = Theme.Emerald;
                    _statusLabel.Text = "当前已是最新版本（v" + Program.AppVersion + "）。";
                }
            }
            finally
            {
                if (!IsDisposed) _closeBtn.Enabled = true;
            }
        }

        private void OnSecondaryButtonClick(object sender, EventArgs e)
        {
            if (_isUpdateAvailable && _release != null && !string.IsNullOrEmpty(_release.Version))
            {
                _prefs.SkippedVersion = _release.Version;
                _prefs.SaveToDisk();
            }
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_downloading && _downloadCts != null)
            {
                _downloadCts.Cancel();
            }
            if (!_isUpdateAvailable)
            {
                _prefs.LastSeenAnnouncementVersion = Program.AppVersion;
                _prefs.SaveToDisk();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _appIcon != null)
            {
                Icon = null;
            }
            base.Dispose(disposing);
            if (disposing && _appIcon != null)
            {
                _appIcon.Dispose();
                _appIcon = null;
            }
        }

        private static void OpenUrlSafe(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception) { }
        }

        private sealed class KoraFlatProgressBar : Control
        {
            private float _progress;
            public float Progress
            {
                get { return _progress; }
                set
                {
                    float next = value < 0f ? 0f : (value > 1f ? 1f : value);
                    if (Math.Abs(next - _progress) < 0.001f) return;
                    _progress = next;
                    Invalidate();
                }
            }

            public KoraFlatProgressBar()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Canvas;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var track = new RectangleF(0f, 0f, Math.Max(4f, Width - 1f), Math.Max(3f, Height - 1f));
                float r = track.Height * 0.5f;
                using (GraphicsPath tp = Theme.CreateRoundedRect(track, r))
                using (var tb = new SolidBrush(Theme.IsDark ? Theme.Hairline : Theme.Field))
                {
                    g.FillPath(tb, tp);
                }
                if (_progress > 0.005f)
                {
                    float fw = Math.Max(track.Height, track.Width * _progress);
                    if (fw > track.Width) fw = track.Width;
                    using (GraphicsPath fp = Theme.CreateRoundedRect(new RectangleF(0f, 0f, fw, track.Height), r))
                    using (var fb = new SolidBrush(Theme.Accent))
                    {
                        g.FillPath(fb, fp);
                    }
                }
            }
        }

        /// <summary>
        /// Custom owner-drawn scrollable release notes card with crisp Markdown typography
        /// and Kora's floating thin scrollbar (zero legacy Win32 RichTextBox border/scrollbar).
        /// </summary>
        private sealed class KoraMarkdownNotesView : Control, IAnimatable
        {
            private enum BlockKind { Heading, SubHeading, Bullet, Paragraph }

            private sealed class NoteBlock
            {
                public BlockKind Kind;
                public string LeadTitle;
                public string Body;
                public int TopY;
                public int Height;
                public int LeadHeight;
            }

            private readonly CustomScrollbarHelper _scroll = new CustomScrollbarHelper();
            private readonly List<NoteBlock> _blocks = new List<NoteBlock>();
            private string _rawMarkdown = "";
            private int _contentHeight;

            public KoraMarkdownNotesView()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = Theme.Canvas;
                AnimationScheduler.Register(this);
            }

            public void SetMarkdown(string markdown)
            {
                _rawMarkdown = markdown ?? "";
                ParseBlocks();
                _scroll.ScrollOffset = 0;
                RelayoutBlocks();
                Invalidate();
            }

            private void ParseBlocks()
            {
                _blocks.Clear();
                if (string.IsNullOrEmpty(_rawMarkdown))
                {
                    _blocks.Add(new NoteBlock { Kind = BlockKind.Paragraph, Body = "暂无更新说明。" });
                    return;
                }

                string[] lines = _rawMarkdown.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string raw = lines[i].TrimEnd();
                    string trimmed = raw.Trim();
                    if (trimmed.Length == 0) continue;

                    if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                    {
                        _blocks.Add(new NoteBlock { Kind = BlockKind.SubHeading, Body = StripInline(trimmed.Substring(4).Trim()) });
                    }
                    else if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                    {
                        _blocks.Add(new NoteBlock { Kind = BlockKind.Heading, Body = StripInline(trimmed.Substring(3).Trim()) });
                    }
                    else if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                    {
                        _blocks.Add(new NoteBlock { Kind = BlockKind.Heading, Body = StripInline(trimmed.Substring(2).Trim()) });
                    }
                    else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
                    {
                        string content = trimmed.Substring(2).Trim();
                        string lead = "";
                        string rest = content;
                        if (content.StartsWith("**", StringComparison.Ordinal))
                        {
                            int endBold = content.IndexOf("**", 2, StringComparison.Ordinal);
                            if (endBold > 2)
                            {
                                lead = StripInline(content.Substring(2, endBold - 2).Trim());
                                rest = content.Substring(endBold + 2).Trim();
                                if (rest.StartsWith("：", StringComparison.Ordinal) || rest.StartsWith(":", StringComparison.Ordinal))
                                    rest = rest.Substring(1).Trim();
                                rest = StripInline(rest);
                            }
                            else
                            {
                                rest = StripInline(content);
                            }
                        }
                        else
                        {
                            rest = StripInline(content);
                        }
                        _blocks.Add(new NoteBlock { Kind = BlockKind.Bullet, LeadTitle = lead, Body = rest });
                    }
                    else
                    {
                        _blocks.Add(new NoteBlock { Kind = BlockKind.Paragraph, Body = StripInline(trimmed) });
                    }
                }
            }

            private static string StripInline(string text)
            {
                if (string.IsNullOrEmpty(text)) return "";
                return text.Replace("**", "").Replace("`", "");
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                RelayoutBlocks();
            }

            private void RelayoutBlocks()
            {
                int padX = Theme.S(16);
                int padRight = Theme.S(20);
                int availW = Math.Max(Theme.S(100), Width - padX - padRight);
                int y = Theme.S(16);
                TextFormatFlags wrapFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

                for (int i = 0; i < _blocks.Count; i++)
                {
                    NoteBlock blk = _blocks[i];
                    if (blk.Kind == BlockKind.Heading)
                    {
                        if (i > 0) y += Theme.S(10);
                        Size sz = TextRenderer.MeasureText(blk.Body, Theme.FontSection, new Size(availW - Theme.S(10), int.MaxValue), wrapFlags);
                        blk.TopY = y;
                        blk.Height = Math.Max(Theme.S(22), sz.Height);
                        y += blk.Height + Theme.S(10);
                    }
                    else if (blk.Kind == BlockKind.SubHeading)
                    {
                        if (i > 0) y += Theme.S(8);
                        Size sz = TextRenderer.MeasureText(blk.Body, Theme.FontBodyMedium, new Size(availW, int.MaxValue), wrapFlags);
                        blk.TopY = y;
                        blk.Height = Math.Max(Theme.S(20), sz.Height);
                        y += blk.Height + Theme.S(6);
                    }
                    else if (blk.Kind == BlockKind.Bullet)
                    {
                        int textW = Math.Max(Theme.S(60), availW - Theme.S(16));
                        int h = 0;
                        blk.LeadHeight = 0;
                        if (!string.IsNullOrEmpty(blk.LeadTitle))
                        {
                            Size leadSz = TextRenderer.MeasureText(blk.LeadTitle, Theme.FontBodyMedium, new Size(textW, int.MaxValue), wrapFlags);
                            blk.LeadHeight = leadSz.Height;
                            h += leadSz.Height + Theme.S(2);
                        }
                        if (!string.IsNullOrEmpty(blk.Body))
                        {
                            Size bodySz = TextRenderer.MeasureText(blk.Body, Theme.FontSmall, new Size(textW, int.MaxValue), wrapFlags);
                            h += bodySz.Height;
                        }
                        blk.TopY = y;
                        blk.Height = Math.Max(Theme.S(20), h);
                        y += blk.Height + Theme.S(12);
                    }
                    else
                    {
                        Size sz = TextRenderer.MeasureText(blk.Body, Theme.FontSmall, new Size(availW, int.MaxValue), wrapFlags);
                        blk.TopY = y;
                        blk.Height = Math.Max(Theme.S(18), sz.Height);
                        y += blk.Height + Theme.S(8);
                    }
                }

                _contentHeight = y + Theme.S(8);
                _scroll.UpdateMetrics(_contentHeight, Math.Max(1, Height - Theme.S(4)));
            }

            public bool Advance(float dt)
            {
                if (IsDisposed || !Visible) return false;
                if (_scroll.StepWheel(dt))
                {
                    Invalidate();
                    return true;
                }
                return false;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                if (_scroll.HandleMouseWheel(e.Delta, Theme.S(54)))
                {
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                if (e.Button == MouseButtons.Left && _scroll.HandleMouseDown(e.Location, _scroll.GetTrackBounds(ClientRectangle)))
                {
                    Capture = true;
                    Invalidate();
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (_scroll.HandleMouseMove(e.Location, _scroll.GetTrackBounds(ClientRectangle)))
                {
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (_scroll.HandleMouseUp())
                {
                    Capture = false;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_scroll.HandleMouseLeave()) Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                var cardRect = new Rectangle(0, 0, Math.Max(4, Width - 1), Math.Max(4, Height - 1));
                Theme.DrawRoundedCard(g, cardRect, Theme.Sf(8f), Theme.CardSurface, Theme.Hairline, false);

                Rectangle clipInner = new Rectangle(Theme.S(2), Theme.S(2), Math.Max(1, Width - Theme.S(4)), Math.Max(1, Height - Theme.S(4)));
                GraphicsState saved = g.Save();
                g.SetClip(clipInner);

                int padX = Theme.S(16);
                int padRight = Theme.S(20);
                int availW = Math.Max(Theme.S(100), Width - padX - padRight);
                int scrollY = _scroll.ScrollOffset;
                TextFormatFlags wrapFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;

                for (int i = 0; i < _blocks.Count; i++)
                {
                    NoteBlock blk = _blocks[i];
                    int drawY = blk.TopY - scrollY;
                    if (drawY + blk.Height < 0 || drawY > Height) continue;

                    if (blk.Kind == BlockKind.Heading)
                    {
                        // Subtle 3px cobalt accent bar to anchor section title
                        using (var bar = new SolidBrush(Theme.Accent))
                        using (GraphicsPath bp = Theme.CreateRoundedRect(new RectangleF(padX, drawY + Theme.Sf(3f), Theme.Sf(3f), Theme.Sf(14f)), Theme.Sf(1.5f)))
                        {
                            g.FillPath(bar, bp);
                        }
                        TextRenderer.DrawText(g, blk.Body, Theme.FontSection,
                            new Rectangle(padX + Theme.S(10), drawY, availW - Theme.S(10), blk.Height + Theme.S(2)),
                            Theme.TextPrimary, wrapFlags);
                    }
                    else if (blk.Kind == BlockKind.SubHeading)
                    {
                        TextRenderer.DrawText(g, blk.Body, Theme.FontBodyMedium,
                            new Rectangle(padX, drawY, availW, blk.Height + Theme.S(2)),
                            Theme.Accent, wrapFlags);
                    }
                    else if (blk.Kind == BlockKind.Bullet)
                    {
                        float dotS = Theme.Sf(5f);
                        using (var db = new SolidBrush(Theme.Accent))
                        {
                            g.FillEllipse(db, padX + Theme.Sf(2f), drawY + Theme.Sf(7f), dotS, dotS);
                        }
                        int tx = padX + Theme.S(16);
                        int tw = Math.Max(Theme.S(60), availW - Theme.S(16));
                        int curY = drawY;
                        if (!string.IsNullOrEmpty(blk.LeadTitle))
                        {
                            int leadH = blk.LeadHeight > 0 ? blk.LeadHeight : Theme.S(18);
                            TextRenderer.DrawText(g, blk.LeadTitle, Theme.FontBodyMedium,
                                new Rectangle(tx, curY, tw, leadH + Theme.S(2)),
                                Theme.TextPrimary, wrapFlags);
                            curY += leadH + Theme.S(2);
                        }
                        if (!string.IsNullOrEmpty(blk.Body))
                        {
                            TextRenderer.DrawText(g, blk.Body, Theme.FontSmall,
                                new Rectangle(tx, curY, tw, Math.Max(Theme.S(18), blk.Height - (curY - drawY) + Theme.S(4))),
                                Theme.TextSecondary, wrapFlags);
                        }
                    }
                    else
                    {
                        TextRenderer.DrawText(g, blk.Body, Theme.FontSmall,
                            new Rectangle(padX, drawY, availW, blk.Height + Theme.S(2)),
                            Theme.TextSecondary, wrapFlags);
                    }
                }

                g.Restore(saved);
                _scroll.Draw(g, _scroll.GetTrackBounds(ClientRectangle));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) AnimationScheduler.Unregister(this);
                base.Dispose(disposing);
            }
        }
    }
}
