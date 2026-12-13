using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PcActivityMonitor
{
    internal sealed class UpdatePreferences
    {
        public bool AutoCheckEnabled = true;
        public string SkippedVersion = "";
        public string LastSeenAnnouncementVersion = "";

        private static string GetPath()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                    return Path.Combine(Path.Combine(local, "Kora"), "update_prefs.ini");
            }
            catch (Exception) { }
            return Path.Combine(Program.GetAppDataDirectory(), "update_prefs.ini");
        }

        public static UpdatePreferences LoadFromDisk()
        {
            var prefs = new UpdatePreferences();
            try
            {
                string path = GetPath();
                if (!File.Exists(path)) return prefs;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    bool bVal;
                    if (key == "AutoCheckEnabled" && bool.TryParse(val, out bVal)) prefs.AutoCheckEnabled = bVal;
                    else if (key == "SkippedVersion") prefs.SkippedVersion = val;
                    else if (key == "LastSeenAnnouncementVersion") prefs.LastSeenAnnouncementVersion = val;
                }
            }
            catch (Exception) { }
            return prefs;
        }

        public void SaveToDisk()
        {
            try
            {
                string path = GetPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("AutoCheckEnabled=" + AutoCheckEnabled.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("SkippedVersion=" + (SkippedVersion ?? ""));
                sb.AppendLine("LastSeenAnnouncementVersion=" + (LastSeenAnnouncementVersion ?? ""));
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }

    internal sealed class ReleaseInfo
    {
        public string TagName = "";
        public string Version = "";
        public string Title = "";
        public string Body = "";
        public DateTime? PublishedAtUtc;
        public string HtmlUrl = AutoUpdater.ReleasesPageUrl;
        public string AssetName = "";
        public string DownloadUrl = "";
        public long AssetSizeBytes;
        public string ExpectedSha256 = "";
        public bool IsLocalFallback;
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool HasUpdate;
        public string CurrentVersion = Program.AppVersion;
        public ReleaseInfo LatestRelease;
        public string ErrorMessage = "";
    }

    internal sealed class UpdateDownloadProgress
    {
        public string Stage = "";
        public long BytesReceived;
        public long TotalBytes;
        public int Percent;
    }

    internal static class AutoUpdater
    {
        public const string RepoOwner = "jiuyang5354";
        public const string RepoName = "pc-activity-monitor";
        public const string ReleasesPageUrl = "https://github.com/jiuyang5354/pc-activity-monitor/releases";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/jiuyang5354/pc-activity-monitor/releases/latest";

        private static readonly Regex Sha256HexPattern = new Regex(@"[0-9a-fA-F]{64}", RegexOptions.Compiled);

        static AutoUpdater()
        {
            EnsureTls12();
        }

        public static void EnsureTls12()
        {
            try
            {
                // .NET Framework 4.5-4.6.x on Windows 10 defaults to SSL3/TLS1.0; GitHub requires TLS 1.2 (3072).
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)768;
            }
            catch (Exception) { }
        }

        public static string NormalizeVersion(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "0.0.0";
            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            return s.Trim();
        }

        /// <summary>
        /// Compares two semantic version strings (e.g., "v3.1.0" vs "3.0.1").
        /// Returns &gt;0 if a &gt; b, 0 if equal, &lt;0 if a &lt; b.
        /// </summary>
        public static int CompareVersions(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        private static int[] ParseVersionParts(string raw)
        {
            string norm = NormalizeVersion(raw);
            string[] tokens = norm.Split('.');
            int[] nums = new int[Math.Max(3, tokens.Length)];
            for (int i = 0; i < tokens.Length; i++)
            {
                int v;
                if (int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 0)
                    nums[i] = v;
            }
            return nums;
        }

        public static ReleaseInfo GetLocalCurrentAnnouncement()
        {
            return new ReleaseInfo
            {
                TagName = "v" + Program.AppVersion,
                Version = Program.AppVersion,
                Title = "Kora v" + Program.AppVersion + " — 修复 N 卡录屏拦截、硬件页 GDI+ 闪退与 CPU/硬盘温度多协议采集",
                HtmlUrl = ReleasesPageUrl,
                PublishedAtUtc = DateTime.UtcNow,
                IsLocalFallback = true,
                Body =
                    "## 本次核心更新（v3.3.2 · 集中修复 Issues #1 / #2 / #3）\n" +
                    "- **修复开启桌面监控后阻止 NVIDIA 录屏（Issue #3）**：新增录屏兼容模式（`CaptureCompatMode`，默认自动检测 `NVIDIA Share` / `NVIDIA Overlay` / `nvsphelper64`，也可在桌面监控菜单中一键手动切换），开启后自动撤除 `WDA_EXCLUDEFROMCAPTURE` 并平滑切换至无反捕获毛玻璃渲染，彻底避免触发 N 卡 ShadowPlay 受保护内容禁录机制。\n" +
                    "- **修复 Windows 11 26H2「硬件与电源」页面重绘 `0xC0000005` 闪退（Issue #1）**：重构 `LatticeChrome` 的 `PaintCardSurface`、`DrawSurfaceSpotlightClipped` 与 `DrawBorderSpotlight`，以 `ColorBlend` + `TextureBrush(WrapMode.Clamp)` 直接填充替代 `g.SetClip(GraphicsPath)` / `g.Save()`，彻底消除 Win11 26H2 `gdiplus.dll!GdipGetClip` 内存访问冲突。\n" +
                    "- **全面升级 CPU 与硬盘温度传感器采集（Issue #2）**：新增零管理员原生 Windows 热区采样（`Win32_PerfFormattedData_Counters_ThermalZoneInformation`）+ 提权后 `MSAcpi_ThermalZoneTemperature`、NVMe Health Log（Log Page `0x02`）、`MSFT_StorageReliabilityCounter`、`MSStorageDriver_ATAPISmartData`（SMART `0xC2/0xBE`）、`LibreHardwareMonitor / OpenHardwareMonitor` WMI 与 HWiNFO 磁盘温度全自动桥接；并在「传感器源」页提供一键管理员提权重启入口。"
            };
        }

        public static Task<UpdateCheckResult> CheckLatestAsync()
        {
            return Task.Run(delegate
            {
                return CheckLatestSync();
            });
        }

        private static UpdateCheckResult CheckLatestSync()
        {
            EnsureTls12();
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(LatestReleaseApiUrl);
                req.Method = "GET";
                req.UserAgent = "Kora/" + Program.AppVersion + " (+https://github.com/" + RepoOwner + "/" + RepoName + ")";
                req.Accept = "application/vnd.github+json";
                req.Timeout = 12000;
                req.ReadWriteTimeout = 12000;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                string json;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                }

                ReleaseInfo info = ParseGitHubReleaseJson(json);
                if (info == null || string.IsNullOrEmpty(info.Version))
                {
                    return new UpdateCheckResult
                    {
                        Success = false,
                        ErrorMessage = "无法解析 GitHub Release 元数据。"
                    };
                }

                bool hasUpdate = CompareVersions(info.Version, Program.AppVersion) > 0;
                return new UpdateCheckResult
                {
                    Success = true,
                    HasUpdate = hasUpdate,
                    CurrentVersion = Program.AppVersion,
                    LatestRelease = info
                };
            }
            catch (WebException webEx)
            {
                string detail = webEx.Message;
                using (HttpWebResponse errResp = webEx.Response as HttpWebResponse)
                {
                    if (errResp != null)
                    {
                        if ((int)errResp.StatusCode == 403) detail = "GitHub API 访问频率受限，请稍后再试或直接前往浏览器下载。";
                        else detail = "HTTP " + (int)errResp.StatusCode + " " + errResp.StatusDescription;
                    }
                }
                return new UpdateCheckResult
                {
                    Success = false,
                    ErrorMessage = "检查更新失败：" + detail
                };
            }
            catch (Exception error)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    ErrorMessage = "检查更新失败：" + error.Message
                };
            }
        }

        internal static ReleaseInfo ParseGitHubReleaseJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            object rootObj = MiniJson.Parse(json);
            var root = rootObj as Dictionary<string, object>;
            if (root == null) return null;

            var info = new ReleaseInfo();
            info.TagName = GetStr(root, "tag_name");
            info.Version = NormalizeVersion(info.TagName);
            info.Title = GetStr(root, "name");
            if (string.IsNullOrEmpty(info.Title)) info.Title = "Kora " + info.TagName;
            info.Body = GetStr(root, "body");
            string htmlUrl = GetStr(root, "html_url");
            if (!string.IsNullOrEmpty(htmlUrl)) info.HtmlUrl = htmlUrl;

            string pub = GetStr(root, "published_at");
            DateTime parsedDate;
            if (!string.IsNullOrEmpty(pub) &&
                DateTime.TryParse(pub, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsedDate))
            {
                info.PublishedAtUtc = parsedDate;
            }

            // Pick best Windows x64 zip asset
            object assetsObj;
            if (root.TryGetValue("assets", out assetsObj))
            {
                var assets = assetsObj as List<object>;
                if (assets != null)
                {
                    Dictionary<string, object> picked = null;
                    for (int i = 0; i < assets.Count; i++)
                    {
                        var a = assets[i] as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = GetStr(a, "name");
                        if (string.IsNullOrEmpty(name)) continue;
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            if (picked == null || name.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0)
                                picked = a;
                        }
                    }
                    if (picked != null)
                    {
                        info.AssetName = GetStr(picked, "name");
                        info.DownloadUrl = GetStr(picked, "browser_download_url");
                        info.AssetSizeBytes = GetLong(picked, "size");
                        string digest = GetStr(picked, "digest");
                        if (!string.IsNullOrEmpty(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            info.ExpectedSha256 = digest.Substring(7).Trim().ToLowerInvariant();
                        }
                    }
                }
            }

            // Fallback: extract expected zip SHA-256 from release body if digest field was absent
            if (string.IsNullOrEmpty(info.ExpectedSha256) && !string.IsNullOrEmpty(info.Body) && !string.IsNullOrEmpty(info.AssetName))
            {
                info.ExpectedSha256 = ExtractSha256ForAsset(info.Body, info.AssetName);
            }

            return info;
        }

        internal static string ExtractSha256ForAsset(string body, string assetName)
        {
            if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(assetName)) return "";
            string[] lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf(assetName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Match m = Sha256HexPattern.Match(lines[i]);
                    if (m.Success) return m.Value.ToLowerInvariant();
                }
            }
            return "";
        }

        public static Task<string> DownloadAndStageUpdateAsync(
            ReleaseInfo release,
            Action<UpdateDownloadProgress> onProgress,
            CancellationToken ct)
        {
            return Task.Run(delegate
            {
                if (release == null || string.IsNullOrEmpty(release.DownloadUrl))
                    throw new InvalidOperationException("当前版本未提供可直接下载的安装包。");

                EnsureTls12();
                string workRoot = Path.Combine(Path.GetTempPath(), "KoraUpdate");
                string verFolder = Path.Combine(workRoot, "v" + NormalizeVersion(release.Version) + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                string zipPath = Path.Combine(verFolder, "package.zip");
                string extractDir = Path.Combine(verFolder, "extracted");
                Directory.CreateDirectory(verFolder);
                try
                {
                    Report(onProgress, "正在连接下载服务器…", 0, release.AssetSizeBytes, 0);

                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(release.DownloadUrl);
                    req.Method = "GET";
                    req.UserAgent = "Kora/" + Program.AppVersion;
                    req.Timeout = 20000;
                    req.ReadWriteTimeout = 30000;
                    req.AllowAutoRedirect = true;

                    long totalBytes = release.AssetSizeBytes;
                    long received = 0;
                    using (ct.Register(delegate { try { req.Abort(); } catch (Exception) { } }))
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        if (resp.ContentLength > 0) totalBytes = resp.ContentLength;
                        using (Stream netStream = resp.GetResponseStream())
                        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[32768];
                            int read;
                            var progressSw = Stopwatch.StartNew();
                            long lastReportMs = -80;
                            while ((read = netStream.Read(buf, 0, buf.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                fs.Write(buf, 0, read);
                                received += read;
                                long nowMs = progressSw.ElapsedMilliseconds;
                                if (nowMs - lastReportMs >= 80 || (totalBytes > 0 && received >= totalBytes))
                                {
                                    lastReportMs = nowMs;
                                    int pct = totalBytes > 0 ? (int)Math.Min(100, (received * 100) / totalBytes) : 0;
                                    Report(onProgress, "正在下载安装包…", received, totalBytes, pct);
                                }
                            }
                        }
                    }

                    ct.ThrowIfCancellationRequested();

                    // Verify SHA-256 integrity if expected hash is provided
                    if (!string.IsNullOrEmpty(release.ExpectedSha256))
                    {
                        Report(onProgress, "正在校验安装包 SHA-256 完整性…", received, totalBytes, 100);
                        string actualHash = ComputeFileSha256(zipPath);
                        if (!string.Equals(actualHash, release.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException("安装包 SHA-256 校验不通过，已中止更新以保障安全。");
                        }
                    }

                    Report(onProgress, "正在解压新版本文件…", received, totalBytes, 100);
                    ZipFile.ExtractToDirectory(zipPath, extractDir);

                    string stagedExe = FindExtractedKoraExe(extractDir);
                    if (string.IsNullOrEmpty(stagedExe))
                    {
                        throw new InvalidOperationException("更新包中未找到 Kora.exe，无法继续安装。");
                    }

                    return Path.GetDirectoryName(stagedExe);
                }
                catch
                {
                    try { if (Directory.Exists(verFolder)) Directory.Delete(verFolder, true); } catch (Exception) { }
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    throw;
                }
            }, ct);
        }

        public static bool LaunchApplyScriptAndPrepareRestart(string stagedDir, int currentPid, string targetInstallDir)
        {
            if (string.IsNullOrEmpty(stagedDir) || !Directory.Exists(stagedDir)) return false;
            if (string.IsNullOrEmpty(targetInstallDir)) targetInstallDir = AppDomain.CurrentDomain.BaseDirectory;
            targetInstallDir = targetInstallDir.TrimEnd('\\', '/');
            stagedDir = stagedDir.TrimEnd('\\', '/');

            string workRoot = Path.Combine(Path.GetTempPath(), "KoraUpdate");
            Directory.CreateDirectory(workRoot);
            string scriptPath = Path.Combine(workRoot, "apply_update.cmd");

            string cleanupDir = stagedDir;
            try
            {
                DirectoryInfo cur = new DirectoryInfo(stagedDir);
                while (cur != null && cur.Parent != null)
                {
                    if (string.Equals(cur.Parent.FullName.TrimEnd('\\', '/'), workRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    {
                        cleanupDir = cur.FullName;
                        break;
                    }
                    cur = cur.Parent;
                }
            }
            catch (Exception) { }

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("setlocal");
            sb.AppendLine("set \"PID=" + currentPid.ToString(CultureInfo.InvariantCulture) + "\"");
            sb.AppendLine("set \"SRC=" + stagedDir + "\"");
            sb.AppendLine("set \"DST=" + targetInstallDir + "\"");
            sb.AppendLine("set \"CLEAN=" + cleanupDir + "\"");
            sb.AppendLine("for /L %%i in (1,1,20) do (");
            sb.AppendLine("    tasklist /FI \"PID eq %PID%\" 2>nul | find \"%PID%\" >nul");
            sb.AppendLine("    if errorlevel 1 goto copy_files");
            sb.AppendLine("    ping -n 2 127.0.0.1 >nul");
            sb.AppendLine(")");
            sb.AppendLine(":copy_files");
            sb.AppendLine("ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("set \"COPY_OK=0\"");
            sb.AppendLine("for /L %%r in (1,1,8) do (");
            sb.AppendLine("    copy /Y \"%SRC%\\Kora.exe\" \"%DST%\\Kora.exe\" >nul 2>&1");
            sb.AppendLine("    if not errorlevel 1 (");
            sb.AppendLine("        set \"COPY_OK=1\"");
            sb.AppendLine("        goto copy_extras");
            sb.AppendLine("    )");
            sb.AppendLine("    ping -n 2 127.0.0.1 >nul");
            sb.AppendLine(")");
            sb.AppendLine(":copy_extras");
            sb.AppendLine("for %%F in (KoraLiquidGlassNative.dll Shaders.hlsl) do (");
            sb.AppendLine("    if exist \"%SRC%\\%%F\" copy /Y \"%SRC%\\%%F\" \"%DST%\\%%F\" >nul 2>&1");
            sb.AppendLine(")");
            sb.AppendLine("if \"%COPY_OK%\"==\"1\" (");
            sb.AppendLine("    start \"\" \"%DST%\\Kora.exe\" --updated");
            sb.AppendLine(") else (");
            sb.AppendLine("    start \"\" \"%DST%\\Kora.exe\"");
            sb.AppendLine(")");
            sb.AppendLine("rmdir /S /Q \"%CLEAN%\" >nul 2>&1");
            sb.AppendLine("del /F /Q \"%~f0\" >nul 2>&1");

            File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"" + scriptPath + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
            return true;
        }

        private static string FindExtractedKoraExe(string extractDir)
        {
            string direct = Path.Combine(extractDir, "Kora.exe");
            if (File.Exists(direct)) return direct;
            string[] matches = Directory.GetFiles(extractDir, "Kora.exe", SearchOption.AllDirectories);
            return matches.Length > 0 ? matches[0] : null;
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static void Report(Action<UpdateDownloadProgress> cb, string stage, long received, long total, int pct)
        {
            if (cb == null) return;
            cb(new UpdateDownloadProgress
            {
                Stage = stage,
                BytesReceived = received,
                TotalBytes = total,
                Percent = pct
            });
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
                return Convert.ToString(val, CultureInfo.InvariantCulture);
            return "";
        }

        private static long GetLong(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                try { return Convert.ToInt64(val, CultureInfo.InvariantCulture); }
                catch (Exception) { }
            }
            return 0;
        }

        // ----------------------------------------------------------- Zero-Dependency Minimal JSON Parser
        private sealed class MiniJson
        {
            private readonly string _s;
            private int _pos;

            private MiniJson(string s) { _s = s ?? ""; }

            public static object Parse(string json)
            {
                var p = new MiniJson(json);
                return p.ReadValue();
            }

            private void SkipWs()
            {
                while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
            }

            private object ReadValue()
            {
                SkipWs();
                if (_pos >= _s.Length) return null;
                char c = _s[_pos];
                if (c == '{') return ReadObject();
                if (c == '[') return ReadArray();
                if (c == '"') return ReadString();
                if (c == 't' && MatchLiteral("true")) return true;
                if (c == 'f' && MatchLiteral("false")) return false;
                if (c == 'n' && MatchLiteral("null")) return null;
                return ReadNumber();
            }

            private bool MatchLiteral(string lit)
            {
                if (_pos + lit.Length > _s.Length) return false;
                if (string.Compare(_s, _pos, lit, 0, lit.Length, StringComparison.Ordinal) == 0)
                {
                    _pos += lit.Length;
                    return true;
                }
                return false;
            }

            private Dictionary<string, object> ReadObject()
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                while (_pos < _s.Length)
                {
                    SkipWs();
                    if (_pos >= _s.Length) break;
                    if (_s[_pos] == '}') { _pos++; return dict; }
                    string key = ReadString();
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ':') _pos++;
                    object val = ReadValue();
                    if (key != null) dict[key] = val;
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') { _pos++; continue; }
                    if (_pos < _s.Length && _s[_pos] == '}') { _pos++; return dict; }
                    break;
                }
                return dict;
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                _pos++; // '['
                while (_pos < _s.Length)
                {
                    SkipWs();
                    if (_pos >= _s.Length) break;
                    if (_s[_pos] == ']') { _pos++; return list; }
                    list.Add(ReadValue());
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') { _pos++; continue; }
                    if (_pos < _s.Length && _s[_pos] == ']') { _pos++; return list; }
                    break;
                }
                return list;
            }

            private string ReadString()
            {
                if (_pos >= _s.Length || _s[_pos] != '"') return null;
                _pos++;
                var sb = new StringBuilder();
                while (_pos < _s.Length)
                {
                    char c = _s[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && _pos < _s.Length)
                    {
                        char e = _s[_pos++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 <= _s.Length)
                                {
                                    ushort code;
                                    if (ushort.TryParse(_s.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                        sb.Append((char)code);
                                    _pos += 4;
                                }
                                break;
                            default: sb.Append(e); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private object ReadNumber()
            {
                int start = _pos;
                while (_pos < _s.Length)
                {
                    char c = _s[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        _pos++;
                    else
                        break;
                }
                string token = _s.Substring(start, _pos - start);
                long lVal;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lVal)) return lVal;
                double dVal;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal)) return dVal;
                return 0L;
            }
        }
    }
}
