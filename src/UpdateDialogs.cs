using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    /// <summary>
    /// Unified Update Announcement & Auto-Update Dialog.
    /// Supports both "What's New / 更新公告" (offline + online release notes)
    /// and "Update Available / 自动下载校验并重启更新".
    /// </summary>
    internal sealed class UpdateDialog : Form
    {
        private readonly UpdatePreferences _prefs;
        private readonly Action _requestAppExitForUpdate;
        private ReleaseInfo _release;
        private bool _isUpdateAvailable;
        private bool _downloading;
        private CancellationTokenSource _downloadCts;

        private readonly Label _titleLabel = new Label();
        private readonly Label _metaLabel = new Label();
        private readonly RichTextBox _notesBox = new RichTextBox();
        private readonly ProgressBar _progressBar = new ProgressBar();
        private readonly Label _statusLabel = new Label();
        private readonly CheckBox _autoCheckBox = new CheckBox();
        private readonly Button _openWebBtn = new Button();
        private readonly Button _secondaryBtn = new Button();
        private readonly Button _primaryBtn = new Button();
        private readonly Button _closeBtn = new Button();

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
            ClientSize = Theme.SSize(540, 486);
            BackColor = Theme.Canvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            Icon = NativeChrome.CreateAppIcon();

            BuildUi();
            ApplyReleaseToUi();
        }

        private void BuildUi()
        {
            int pad = Theme.S(18);
            int innerW = ClientSize.Width - pad * 2;

            // Header
            _titleLabel.Bounds = new Rectangle(pad, Theme.S(16), innerW, Theme.S(26));
            _titleLabel.Font = Theme.FontDisplay;
            _titleLabel.ForeColor = Theme.TextPrimary;
            _titleLabel.AutoEllipsis = true;
            Controls.Add(_titleLabel);

            _metaLabel.Bounds = new Rectangle(pad, Theme.S(46), innerW, Theme.S(20));
            _metaLabel.Font = Theme.FontSmall;
            _metaLabel.ForeColor = Theme.TextSecondary;
            Controls.Add(_metaLabel);

            // Announcement body container
            _notesBox.Bounds = new Rectangle(pad, Theme.S(74), innerW, Theme.S(292));
            _notesBox.ReadOnly = true;
            _notesBox.BorderStyle = BorderStyle.FixedSingle;
            _notesBox.BackColor = Theme.CardSurface;
            _notesBox.ForeColor = Theme.TextPrimary;
            _notesBox.Font = Theme.FontBody;
            _notesBox.DetectUrls = true;
            _notesBox.ScrollBars = RichTextBoxScrollBars.Vertical;
            _notesBox.LinkClicked += delegate(object sender, LinkClickedEventArgs e)
            {
                OpenUrlSafe(e.LinkText);
            };
            Controls.Add(_notesBox);

            // Progress & status band
            _progressBar.Bounds = new Rectangle(pad, Theme.S(376), innerW, Theme.S(8));
            _progressBar.Minimum = 0;
            _progressBar.Maximum = 100;
            _progressBar.Visible = false;
            Controls.Add(_progressBar);

            _statusLabel.Bounds = new Rectangle(pad, Theme.S(388), innerW, Theme.S(20));
            _statusLabel.Font = Theme.FontSmall;
            _statusLabel.ForeColor = Theme.TextSecondary;
            _statusLabel.Text = "";
            Controls.Add(_statusLabel);

            // Footer options row
            _autoCheckBox.Text = "启动时自动检查更新";
            _autoCheckBox.Checked = _prefs.AutoCheckEnabled;
            _autoCheckBox.AutoSize = true;
            _autoCheckBox.Font = Theme.FontSmall;
            _autoCheckBox.ForeColor = Theme.TextSecondary;
            _autoCheckBox.Location = new Point(pad, Theme.S(414));
            _autoCheckBox.CheckedChanged += delegate
            {
                _prefs.AutoCheckEnabled = _autoCheckBox.Checked;
                _prefs.SaveToDisk();
            };
            Controls.Add(_autoCheckBox);

            // Footer action buttons
            int btnY = ClientSize.Height - Theme.S(42);
            int btnH = Theme.S(30);

            StyleButton(_openWebBtn, "GitHub 发布页", false);
            _openWebBtn.Bounds = new Rectangle(pad, btnY, Theme.S(110), btnH);
            _openWebBtn.Click += delegate
            {
                OpenUrlSafe(!string.IsNullOrEmpty(_release.HtmlUrl) ? _release.HtmlUrl : AutoUpdater.ReleasesPageUrl);
            };
            Controls.Add(_openWebBtn);

            StyleButton(_primaryBtn, "立即下载并更新", true);
            _primaryBtn.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(126), btnY, Theme.S(126), btnH);
            _primaryBtn.Click += OnPrimaryButtonClick;
            Controls.Add(_primaryBtn);

            StyleButton(_closeBtn, "稍后提醒", false);
            _closeBtn.Bounds = new Rectangle(_primaryBtn.Left - Theme.S(8) - Theme.S(82), btnY, Theme.S(82), btnH);
            _closeBtn.Click += OnCloseButtonClick;
            Controls.Add(_closeBtn);

            StyleButton(_secondaryBtn, "跳过此版本", false);
            _secondaryBtn.Bounds = new Rectangle(_closeBtn.Left - Theme.S(8) - Theme.S(92), btnY, Theme.S(92), btnH);
            _secondaryBtn.Click += OnSecondaryButtonClick;
            Controls.Add(_secondaryBtn);
        }

        private void ApplyReleaseToUi()
        {
            if (_isUpdateAvailable)
            {
                Text = BrandAsset.AppName + " — 发现新版本 v" + _release.Version;
                _titleLabel.Text = "发现新版本 Kora v" + _release.Version;
                string sizeStr = _release.AssetSizeBytes > 0
                    ? (" · 安装包 " + (_release.AssetSizeBytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB")
                    : "";
                string dateStr = _release.PublishedAtUtc.HasValue
                    ? (" · 发布于 " + _release.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd"))
                    : "";
                _metaLabel.Text = "当前版本 v" + Program.AppVersion + "  →  最新版本 v" + _release.Version + dateStr + sizeStr;

                _primaryBtn.Text = !string.IsNullOrEmpty(_release.DownloadUrl) ? "立即下载并更新" : "前往下载页面";
                _primaryBtn.Visible = true;
                _closeBtn.Text = "稍后提醒";
                _secondaryBtn.Text = "跳过此版本";
                _secondaryBtn.Visible = true;
            }
            else
            {
                Text = BrandAsset.AppName + " — 更新公告";
                _titleLabel.Text = !string.IsNullOrEmpty(_release.Title) ? _release.Title : ("Kora v" + _release.Version + " 更新公告");
                string dateStr = _release.PublishedAtUtc.HasValue && !_release.IsLocalFallback
                    ? (" · 发布于 " + _release.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd"))
                    : "";
                _metaLabel.Text = "当前版本 v" + Program.AppVersion + dateStr + (_release.IsLocalFallback ? " · 本地内置公告" : " · 来自 GitHub Releases");

                _primaryBtn.Text = "知道了";
                _primaryBtn.Visible = true;
                _closeBtn.Text = "检查更新";
                _secondaryBtn.Visible = false;
            }

            RenderMarkdownNotes(_release.Body);
        }

        private void RenderMarkdownNotes(string markdown)
        {
            _notesBox.Clear();
            if (string.IsNullOrEmpty(markdown))
            {
                _notesBox.AppendText("暂无更新说明。");
                return;
            }

            string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].TrimEnd();
                if (raw.Trim().Length == 0)
                {
                    _notesBox.AppendText(Environment.NewLine);
                    continue;
                }

                if (raw.StartsWith("### ", StringComparison.Ordinal))
                {
                    AppendStyledLine(raw.Substring(4).Trim(), Theme.FontBodyMedium, Theme.Accent);
                }
                else if (raw.StartsWith("## ", StringComparison.Ordinal))
                {
                    AppendStyledLine(raw.Substring(3).Trim(), Theme.FontSection, Theme.TextPrimary);
                }
                else if (raw.StartsWith("# ", StringComparison.Ordinal))
                {
                    AppendStyledLine(raw.Substring(2).Trim(), Theme.FontSection, Theme.TextPrimary);
                }
                else if (raw.TrimStart().StartsWith("- ", StringComparison.Ordinal) || raw.TrimStart().StartsWith("* ", StringComparison.Ordinal))
                {
                    int lead = raw.Length - raw.TrimStart().Length;
                    string indent = lead >= 2 ? "    ◦ " : "  • ";
                    string itemText = StripInlineMarkdown(raw.TrimStart().Substring(2).Trim());
                    AppendStyledLine(indent + itemText, Theme.FontBody, Theme.TextPrimary);
                }
                else
                {
                    AppendStyledLine(StripInlineMarkdown(raw.Trim()), Theme.FontBody, Theme.TextSecondary);
                }
            }
            _notesBox.SelectionStart = 0;
            _notesBox.SelectionLength = 0;
        }

        private void AppendStyledLine(string text, Font font, Color color)
        {
            _notesBox.SelectionStart = _notesBox.TextLength;
            _notesBox.SelectionLength = 0;
            _notesBox.SelectionFont = font;
            _notesBox.SelectionColor = color;
            _notesBox.AppendText(text + Environment.NewLine);
        }

        private static string StripInlineMarkdown(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("**", "").Replace("`", "");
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
            _progressBar.Value = 0;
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
                            _progressBar.Value = Math.Max(0, Math.Min(100, prog.Percent));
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

                _statusLabel.ForeColor = Theme.Emerald;
                _statusLabel.Text = "校验通过，正在重启并应用更新…";
                int pid = Process.GetCurrentProcess().Id;
                string installDir = AppDomain.CurrentDomain.BaseDirectory;
                AutoUpdater.LaunchApplyScriptAndPrepareRestart(stagedDir, pid, installDir);

                DialogResult = DialogResult.OK;
                Close();
                if (_requestAppExitForUpdate != null) _requestAppExitForUpdate();
            }
            catch (OperationCanceledException)
            {
                _statusLabel.ForeColor = Theme.TextMuted;
                _statusLabel.Text = "已取消下载。";
            }
            catch (Exception error)
            {
                _statusLabel.ForeColor = Theme.Red;
                _statusLabel.Text = error.Message;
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

            // In Announcement mode, this button is "检查更新"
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
                    if (res.LatestRelease != null && !string.IsNullOrEmpty(res.LatestRelease.Body))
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

        private static void StyleButton(Button b, string text, bool primary)
        {
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.Font = Theme.FontSmall;
            b.Cursor = Cursors.Hand;
            b.BackColor = primary ? Theme.Accent : Theme.CardSurface;
            b.ForeColor = primary ? Color.White : Theme.TextPrimary;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.HairlineStrong;
        }

        private static void OpenUrlSafe(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            try { Process.Start(url); }
            catch (Exception) { }
        }
    }
}
