using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.5", FrameworkDisplayName = ".NET Framework 4.5")]

namespace PcActivityMonitor
{
    internal sealed class ActivityEvent
    {
        public readonly Guid Id = Guid.NewGuid();
        public DateTime Time;
        public string Kind, Subject, Where;
    }

    internal static class Program
    {
        public const string AppVersion = "3.3.3";
        private const string SingleInstanceMutexName = "Local\\KoraActivityMonitorSingleInstance";
        internal static readonly int WakeExistingMessage = RegisterWindowMessageSafe("KoraActivityMonitor_WakeExisting");
        private static int _crashDialogShown;
        private static int _legacyMigrated;

        internal static string GetAppDataDirectory()
        {
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localAppData))
                {
                    string koraDir = Path.Combine(localAppData, "Kora");
                    if (Interlocked.Exchange(ref _legacyMigrated, 1) == 0)
                    {
                        TryMigrateLegacyAppData(Path.Combine(localAppData, "PcActivityMonitor"), koraDir);
                    }
                    return koraDir;
                }
            }
            catch (Exception) { }

            try
            {
                string tempDir = Path.GetTempPath();
                if (!string.IsNullOrEmpty(tempDir))
                    return Path.Combine(tempDir, "Kora");
            }
            catch (Exception) { }

            return AppDomain.CurrentDomain.BaseDirectory ?? ".";
        }

        private static void TryMigrateLegacyAppData(string legacyDir, string koraDir)
        {
            try
            {
                if (!Directory.Exists(legacyDir)) return;
                if (!Directory.Exists(koraDir)) Directory.CreateDirectory(koraDir);

                string[] files = { "events.log", "device_profiles.tsv", "project_rules.tsv", "daily-activity.tsv" };
                for (int i = 0; i < files.Length; i++)
                {
                    string src = Path.Combine(legacyDir, files[i]);
                    string dst = Path.Combine(koraDir, files[i]);
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        try { File.Copy(src, dst, false); } catch (Exception) { }
                    }
                }

                string legacyDays = Path.Combine(legacyDir, "activity-days");
                if (Directory.Exists(legacyDays))
                {
                    string koraDays = Path.Combine(koraDir, "activity-days");
                    if (!Directory.Exists(koraDays)) Directory.CreateDirectory(koraDays);
                    string[] dayFiles = Directory.GetFiles(legacyDays, "*.tsv");
                    for (int i = 0; i < dayFiles.Length; i++)
                    {
                        string dst = Path.Combine(koraDays, Path.GetFileName(dayFiles[i]));
                        if (!File.Exists(dst))
                        {
                            try { File.Copy(dayFiles[i], dst, false); } catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        internal static string LogException(string stage, Exception error)
        {
            if (error == null) return null;
            string payload = FormatCrashReport(stage, error);
            string[] candidates = new string[]
            {
                SafeCombine(GetAppDataDirectory(), "crash.log"),
                SafeCombine(SafeTempPath(), "Kora_crash.log"),
                SafeCombine(AppDomain.CurrentDomain.BaseDirectory, "Kora_crash.log")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                if (string.IsNullOrEmpty(path)) continue;
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(path, payload, new UTF8Encoding(false));
                    return path;
                }
                catch (Exception) { }
            }
            return null;
        }

        private static string SafeTempPath()
        {
            try { return Path.GetTempPath(); }
            catch (Exception) { return null; }
        }

        private static string SafeCombine(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;
            try { return Path.Combine(dir, name); }
            catch (Exception) { return null; }
        }

        private static string FormatCrashReport(string stage, Exception error)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("============================================================");
            sb.AppendLine("Time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
            sb.AppendLine("App: Kora " + AppVersion + " | Stage: " + (stage ?? "Unknown"));
            sb.AppendLine("OS: " + Environment.OSVersion.VersionString +
                " | 64BitOS=" + Environment.Is64BitOperatingSystem +
                " | 64BitProc=" + Environment.Is64BitProcess +
                " | CLR=" + Environment.Version);
            sb.AppendLine("Exception: " + error.ToString());
            sb.AppendLine();
            return sb.ToString();
        }

        private static void ShowFatalDialog(string stage, Exception error)
        {
            string logPath = LogException(stage, error);
            if (Interlocked.Exchange(ref _crashDialogShown, 1) != 0) return;
            try
            {
                string detail = error != null ? (error.GetType().Name + ": " + error.Message) : "未知错误";
                var sb = new StringBuilder();
                sb.AppendLine("Kora 启动或运行时遇到未处理异常，程序将退出。");
                sb.AppendLine();
                sb.AppendLine("阶段：" + (stage ?? "未知"));
                sb.AppendLine("错误：" + detail);
                if (!string.IsNullOrEmpty(logPath))
                {
                    sb.AppendLine();
                    sb.AppendLine("详细崩溃日志已写入：");
                    sb.AppendLine(logPath);
                }
                MessageBox.Show(sb.ToString(), "Kora 错误报告", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception) { }
        }

        private static int RegisterWindowMessageSafe(string name)
        {
            try { return RegisterWindowMessage(name); }
            catch (Exception) { return 0; }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            EnableDpiAwareness();

            int initialTab = 0;
            Size? initialSize = null;
            bool startDark = false;
            bool selectFirstDevice = false;
            bool disableTray = false;
            bool startInBackground = false;
            bool justUpdated = false;
            bool elevatedRestart = false;
            bool showHelp = false;
            bool showVersion = false;
            bool exportRequested = false;
            string exportJsonPath = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (string.IsNullOrEmpty(arg)) continue;

                    if (arg == "--help" || arg == "-h" || arg == "/?")
                    {
                        showHelp = true;
                    }
                    else if (arg == "--version" || arg == "-v")
                    {
                        showVersion = true;
                    }
                    else if (arg == "--no-tray")
                    {
                        disableTray = true;
                    }
                    else if (arg == "--background" || arg == "--hud-only" || arg == "--minimized")
                    {
                        startInBackground = true;
                    }
                    else if (arg == "--updated")
                    {
                        justUpdated = true;
                    }
                    else if (arg == "--elevated-restart")
                    {
                        elevatedRestart = true;
                    }
                    else if (arg == "--export-json")
                    {
                        exportRequested = true;
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        {
                            exportJsonPath = args[i + 1];
                            i++;
                        }
                    }
                    else if (arg.StartsWith("--export-json=", StringComparison.Ordinal))
                    {
                        exportRequested = true;
                        exportJsonPath = arg.Substring("--export-json=".Length);
                    }
                    else if (arg == "--tab" && i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                            initialTab = parsed;
                        i++;
                    }
                    else if (arg == "--size" && i + 1 < args.Length)
                    {
                        string[] parts = args[i + 1].Split('x', 'X');
                        int w;
                        int h;
                        if (parts.Length == 2 &&
                            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out w) &&
                            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out h))
                        {
                            initialSize = new Size(w, h);
                        }
                        i++;
                    }
                    else if (arg == "--theme" && i + 1 < args.Length)
                    {
                        startDark = string.Equals(args[i + 1], "dark", StringComparison.OrdinalIgnoreCase);
                        i++;
                    }
                    else if (arg == "--select-device")
                    {
                        selectFirstDevice = true;
                    }
                }
            }

            if (showHelp)
            {
                WriteCliOutput(BuildHelpText());
                return 0;
            }

            if (showVersion)
            {
                WriteCliOutput(BrandAsset.AppName + " " + AppVersion);
                return 0;
            }

            if (exportRequested)
            {
                if (string.IsNullOrEmpty(exportJsonPath))
                {
                    WriteCliOutput("参数错误: --export-json 需要指定输出文件路径。");
                    return 1;
                }
                return RunHeadlessExport(exportJsonPath);
            }

            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            }
            catch (Exception) { }

            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                ShowFatalDialog("界面线程", e.Exception);
                Environment.Exit(1);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception ?? new Exception(Convert.ToString(e.ExceptionObject));
                if (e.IsTerminating) ShowFatalDialog("未处理异常", ex);
                else LogException("AppDomainUnhandledException", ex);
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e)
            {
                LogException("UnobservedTaskException", e.Exception);
                e.SetObserved();
            };

            Mutex instanceMutex = null;
            bool ownsMutex = false;
            try
            {
                bool createdNew = true;
                try
                {
                    MutexSecurity mutexSec = null;
                    try
                    {
                        using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                        {
                            if (id != null && id.User != null)
                            {
                                mutexSec = new MutexSecurity();
                                mutexSec.AddAccessRule(new MutexAccessRule(id.User, MutexRights.FullControl, AccessControlType.Allow));
                            }
                        }
                    }
                    catch (Exception) { mutexSec = null; }

                    instanceMutex = mutexSec != null
                        ? new Mutex(true, SingleInstanceMutexName, out createdNew, mutexSec)
                        : new Mutex(true, SingleInstanceMutexName, out createdNew);
                    ownsMutex = createdNew;
                }
                catch (UnauthorizedAccessException)
                {
                    // Another instance (typically elevated) owns the mutex with a stricter DACL.
                    createdNew = false;
                    instanceMutex = null;
                }
                catch (Exception)
                {
                    createdNew = true;
                    instanceMutex = null;
                }

                if (!createdNew && elevatedRestart && instanceMutex != null)
                {
                    // Give the previous non-elevated instance up to 3.5s to exit and release the mutex
                    try
                    {
                        createdNew = instanceMutex.WaitOne(3500, false);
                        ownsMutex = createdNew;
                    }
                    catch (AbandonedMutexException)
                    {
                        createdNew = true;
                        ownsMutex = true;
                    }
                    catch (Exception) { }
                }

                if (!createdNew)
                {
                    // Wake existing background/tray instance instead of spawning duplicate HUDs.
                    if (WakeExistingMessage != 0)
                    {
                        PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, WakeExistingMessage,
                            new IntPtr(startInBackground ? 1 : 0), IntPtr.Zero);
                    }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ApplicationExit += delegate { HudNativeGlassBackdrop.ShutdownEngine(); };

                if (startDark) Theme.ApplyMode(true);
                Application.Run(new MonitorWindow(initialTab, initialSize, selectFirstDevice, disableTray, startInBackground, justUpdated));
                if (instanceMutex != null) GC.KeepAlive(instanceMutex);
                return 0;
            }
            catch (Exception error)
            {
                ShowFatalDialog("启动初始化", error);
                return 1;
            }
            finally
            {
                if (instanceMutex != null)
                {
                    if (ownsMutex)
                    {
                        try { instanceMutex.ReleaseMutex(); }
                        catch (Exception) { }
                    }
                    try { instanceMutex.Dispose(); }
                    catch (Exception) { }
                }
            }
        }

        private static string BuildHelpText()
        {
            var sb = new StringBuilder();
            sb.AppendLine(BrandAsset.AppName + " (" + AppVersion + ") - " + BrandAsset.AppSubtitle);
            sb.AppendLine("用法: Kora.exe [选项]");
            sb.AppendLine();
            sb.AppendLine("选项:");
            sb.AppendLine("  --tab <0|1|2|3|4|5|6>   启动后打开指定页面 (0 首页 | 1 硬件与电源 | 2 USB 拓扑 | 3 后台进程 | 4 剪贴板 | 5 活动记录 | 6 时间分布)");
            sb.AppendLine("  --size <宽x高>          指定初始窗口逻辑尺寸，例如 --size 1320x820");
            sb.AppendLine("  --theme <light|dark>    指定初始主题 (默认 light)");
            sb.AppendLine("  --select-device         首页加载完成后自动选中首个外设");
            sb.AppendLine("  --background, --hud-only 无主窗口静默启动，直接驻留后台并开启液态玻璃悬浮岛");
            sb.AppendLine("  --no-tray               禁用系统托盘图标与告警气泡");
            sb.AppendLine("  --export-json <路径>    无窗口快速采样两次并导出 UTF-8 JSON 诊断报告后退出");
            sb.AppendLine("  --version, -v           输出程序版本号并退出");
            sb.AppendLine("  --help, -h              显示此帮助信息并退出");
            return sb.ToString().TrimEnd();
        }

        private static int RunHeadlessExport(string targetPath)
        {
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                var sampler = new ActivitySampler();
                sampler.Capture();

                UsbSnapshot usb = null;
                try
                {
                    usb = UsbSampler.Capture();
                }
                catch (Exception) { }

                int remainingMs = 350 - (int)sw.ElapsedMilliseconds;
                if (remainingMs > 0) Thread.Sleep(remainingMs);

                ActivitySnapshot activity = sampler.Capture();
                List<ActivityEvent> events = EventLogStore.Load();

                DiagnosticExporter.WriteReport(targetPath, activity, usb, events);
                WriteCliOutput(Path.GetFullPath(targetPath));
                return 0;
            }
            catch (Exception error)
            {
                WriteCliOutput("导出诊断报告失败: " + error.Message);
                return 1;
            }
        }

        private static void WriteCliOutput(string text)
        {
            bool attached = false;
            try
            {
                IntPtr stdOut = GetStdHandle(-11);
                bool hasStdOut = stdOut != IntPtr.Zero && stdOut != new IntPtr(-1) && GetFileType(stdOut) != 0;
                if (!hasStdOut)
                {
                    attached = AttachConsole(-1);
                }
                Console.Out.WriteLine(text);
                Console.Out.Flush();
            }
            catch (Exception) { }
            finally
            {
                if (attached)
                {
                    try { FreeConsole(); }
                    catch (Exception) { }
                }
            }
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext((IntPtr)(-4))) return;
            }
            catch (Exception) { }

            try
            {
                SetProcessDPIAware();
            }
            catch (Exception) { }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetFileType(IntPtr hFile);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }

    internal static class EventLogStore
    {
        public const int MaxPersistedEvents = 500;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string GetLogPath()
        {
            try
            {
                string dir = Program.GetAppDataDirectory();
                if (string.IsNullOrEmpty(dir)) return null;
                return Path.Combine(dir, "events.log");
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<ActivityEvent> Load()
        {
            bool loadFailed;
            return Load(out loadFailed);
        }

        public static List<ActivityEvent> Load(out bool loadFailed)
        {
            loadFailed = false;
            var loaded = new List<ActivityEvent>();
            try
            {
                string path = GetLogPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return loaded;

                string[] lines = File.ReadAllLines(path, Utf8NoBom);
                int nonEmptyLines = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!string.IsNullOrEmpty(lines[i]) && lines[i].Trim().Length > 0)
                    {
                        nonEmptyLines++;
                    }
                    ActivityEvent item = ParseLine(lines[i]);
                    if (item != null) loaded.Add(item);
                }

                if (nonEmptyLines > 0 && loaded.Count == 0)
                {
                    loadFailed = true;
                }

                if (loaded.Count > MaxPersistedEvents)
                {
                    loaded.RemoveRange(0, loaded.Count - MaxPersistedEvents);
                }

                // File is stored oldest-to-newest; runtime list keeps newest at index 0.
                loaded.Reverse();
            }
            catch (Exception)
            {
                loadFailed = true;
                loaded.Clear();
            }
            return loaded;
        }

        public static bool Save(IList<ActivityEvent> newestFirstEvents)
        {
            string tempPath = null;
            try
            {
                string path = GetLogPath();
                if (string.IsNullOrEmpty(path)) return false;

                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir)) return false;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var sb = new StringBuilder();
                if (newestFirstEvents != null)
                {
                    int count = Math.Min(MaxPersistedEvents, newestFirstEvents.Count);
                    for (int i = count - 1; i >= 0; i--)
                    {
                        ActivityEvent item = newestFirstEvents[i];
                        if (item == null || string.IsNullOrEmpty(item.Kind)) continue;

                        sb.Append("{\"time\":");
                        DiagnosticExporter.AppendJsonString(sb, item.Time.ToString("o", CultureInfo.InvariantCulture));
                        sb.Append(",\"kind\":");
                        DiagnosticExporter.AppendJsonString(sb, item.Kind);
                        sb.Append(",\"subject\":");
                        DiagnosticExporter.AppendJsonString(sb, item.Subject ?? "");
                        sb.Append(",\"where\":");
                        DiagnosticExporter.AppendJsonString(sb, item.Where ?? "");
                        sb.AppendLine("}");
                    }
                }

                tempPath = Path.Combine(dir, "events." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(tempPath, sb.ToString(), Utf8NoBom);

                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, null, true);
                }
                else
                {
                    try
                    {
                        File.Move(tempPath, path);
                    }
                    catch (IOException)
                    {
                        if (File.Exists(path))
                        {
                            File.Replace(tempPath, path, null, true);
                        }
                        else
                        {
                            throw;
                        }
                    }
                }

                tempPath = null;
                return true;
            }
            catch (Exception)
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    try
                    {
                        if (File.Exists(tempPath)) File.Delete(tempPath);
                    }
                    catch (Exception) { }
                }
                return false;
            }
        }

        private static ActivityEvent ParseLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            string raw = line.TrimEnd('\r', '\n');
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) return null;

            if (trimmed[0] == '{')
            {
                Dictionary<string, string> fields = ParseFlatJsonObject(trimmed);
                if (fields == null) return null;

                string timeText, kind, subject, where;
                if (!fields.TryGetValue("time", out timeText) || !fields.TryGetValue("kind", out kind)) return null;
                if (string.IsNullOrEmpty(kind)) return null;

                DateTime parsedTime;
                if (!DateTime.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsedTime))
                    return null;

                fields.TryGetValue("subject", out subject);
                fields.TryGetValue("where", out where);
                return new ActivityEvent
                {
                    Time = parsedTime.ToLocalTime(),
                    Kind = kind,
                    Subject = subject ?? "",
                    Where = where ?? ""
                };
            }

            // Fallback support for tab-separated lines (split before trimming so empty trailing Where is preserved)
            string[] parts = raw.Split('\t');
            if (parts.Length >= 4)
            {
                DateTime parsedTime;
                if (!DateTime.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsedTime))
                    return null;
                string kind = parts[1].Trim();
                if (string.IsNullOrEmpty(kind)) return null;
                return new ActivityEvent
                {
                    Time = parsedTime.ToLocalTime(),
                    Kind = kind,
                    Subject = parts[2],
                    Where = parts[3]
                };
            }

            return null;
        }

        private static Dictionary<string, string> ParseFlatJsonObject(string json)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            int idx = 0;
            int len = json.Length;

            SkipWs(json, ref idx);
            if (idx >= len || json[idx] != '{') return null;
            idx++;

            while (idx < len)
            {
                SkipWs(json, ref idx);
                if (idx >= len) return null;
                if (json[idx] == '}') return dict;

                string key;
                if (!ReadJsonString(json, ref idx, out key)) return null;

                SkipWs(json, ref idx);
                if (idx >= len || json[idx] != ':') return null;
                idx++;

                SkipWs(json, ref idx);
                if (idx >= len) return null;

                string val = null;
                if (json[idx] == '"')
                {
                    if (!ReadJsonString(json, ref idx, out val)) return null;
                }
                else if (idx + 4 <= len && string.Compare(json, idx, "null", 0, 4, StringComparison.Ordinal) == 0)
                {
                    val = "";
                    idx += 4;
                }
                else
                {
                    return null;
                }

                dict[key] = val;

                SkipWs(json, ref idx);
                if (idx >= len) return null;
                if (json[idx] == ',')
                {
                    idx++;
                    continue;
                }
                if (json[idx] == '}') return dict;
                return null;
            }

            return null;
        }

        private static void SkipWs(string text, ref int idx)
        {
            while (idx < text.Length && char.IsWhiteSpace(text[idx])) idx++;
        }

        private static bool ReadJsonString(string text, ref int idx, out string value)
        {
            value = null;
            if (idx >= text.Length || text[idx] != '"') return false;
            idx++;

            var sb = new StringBuilder();
            while (idx < text.Length)
            {
                char ch = text[idx++];
                if (ch == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (ch == '\\')
                {
                    if (idx >= text.Length) return false;
                    char esc = text[idx++];
                    switch (esc)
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
                            if (idx + 4 > text.Length) return false;
                            ushort code;
                            if (!ushort.TryParse(text.Substring(idx, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                return false;
                            sb.Append((char)code);
                            idx += 4;
                            break;
                        default:
                            return false;
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return false;
        }
    }

    internal static class DiagnosticExporter
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string FormatBcdUsb(ushort bcdUsb)
        {
            if (bcdUsb == 0) return "—";
            int major = ((bcdUsb >> 12) & 0xF) * 10 + ((bcdUsb >> 8) & 0xF);
            int minor = (bcdUsb >> 4) & 0xF;
            int sub = bcdUsb & 0xF;
            if (sub == 0)
            {
                return "USB " + major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture);
            }
            return "USB " + major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture) + sub.ToString(CultureInfo.InvariantCulture);
        }

        public static void WriteReport(string filePath, ActivitySnapshot activity, UsbSnapshot usb, IList<ActivityEvent> events)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("输出路径不能为空。", "filePath");

            string fullPath = Path.GetFullPath(filePath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = BuildReportJson(activity, usb, events);
            File.WriteAllText(fullPath, json, Utf8NoBom);
        }

        public static string BuildReportJson(ActivitySnapshot activity, UsbSnapshot usb, IList<ActivityEvent> events)
        {
            var sb = new StringBuilder(16384);
            sb.AppendLine("{");

            WriteKeyValLong(sb, 1, "schemaVersion", 1, true);
            WriteKeyValString(sb, 1, "appVersion", Program.AppVersion, true);
            WriteKeyValString(sb, 1, "exportedAt", DateTime.Now.ToString("o", CultureInfo.InvariantCulture), true);

            // Machine & Environment
            Indent(sb, 1);
            sb.AppendLine("\"machine\": {");
            WriteKeyValString(sb, 2, "machineName", Environment.MachineName, true);
            WriteKeyValString(sb, 2, "userName", Environment.UserName, true);
            WriteKeyValString(sb, 2, "osVersion", Environment.OSVersion.VersionString, true);
            WriteKeyValBool(sb, 2, "is64BitOperatingSystem", Environment.Is64BitOperatingSystem, true);
            WriteKeyValLong(sb, 2, "processorCount", Environment.ProcessorCount, true);
            WriteKeyValDouble(sb, 2, "dpiScale", Theme.DpiScale, true);
            WriteKeyValLong(sb, 2, "dpi", (long)Math.Round(Theme.DpiScale * 96.0), false);
            Indent(sb, 1);
            sb.AppendLine("},");

            // System Telemetry
            Indent(sb, 1);
            if (activity == null)
            {
                sb.AppendLine("\"system\": null,");
            }
            else
            {
                sb.AppendLine("\"system\": {");
                WriteKeyValString(sb, 2, "capturedAt", activity.CapturedAt.ToString("o", CultureInfo.InvariantCulture), true);
                WriteKeyValNullableDouble(sb, 2, "cpuPercent", activity.Cpu, true);
                WriteKeyValNullableDouble(sb, 2, "memoryPercent", activity.Memory, true);
                WriteKeyValNullableUlong(sb, 2, "memoryUsedBytes", activity.MemoryUsedBytes, true);
                WriteKeyValNullableUlong(sb, 2, "memoryTotalBytes", activity.MemoryTotalBytes, true);
                double? diskRead = activity.DiskRead;
                double? diskWrite = activity.DiskWrite;
                WriteKeyValNullableDouble(sb, 2, "diskReadBytesPerSec", diskRead, true);
                WriteKeyValNullableDouble(sb, 2, "diskWriteBytesPerSec", diskWrite, true);
                WriteKeyValNullableDouble(sb, 2, "gpuPercent", activity.GpuPercent, true);
                WriteKeyValBool(sb, 2, "hasBattery", activity.HasBattery, true);
                WriteKeyValNullableInt(sb, 2, "batteryPercent", activity.BatteryPercent, true);
                WriteKeyValBool(sb, 2, "batteryCharging", activity.BatteryCharging, true);
                WriteKeyValLong(sb, 2, "processCount", activity.Processes != null ? activity.Processes.Count : 0, true);
                WriteKeyValLong(sb, 2, "socketCount", activity.SocketCount, true);
                WriteKeyValLong(sb, 2, "tcpCount", activity.TcpCount, true);
                WriteKeyValLong(sb, 2, "udpCount", activity.UdpCount, true);
                WriteKeyValLong(sb, 2, "networkTablesReadable", activity.NetworkTables, false);
                Indent(sb, 1);
                sb.AppendLine("},");
            }

            // USB Topology & Forensics
            Indent(sb, 1);
            if (usb == null)
            {
                sb.AppendLine("\"usb\": null,");
            }
            else
            {
                int connectedCount = 0;
                int warningCount = 0;
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    if (usb.Ports[i].Connected) connectedCount++;
                    if (usb.Ports[i].HasWarning) warningCount++;
                }

                sb.AppendLine("\"usb\": {");
                WriteKeyValLong(sb, 2, "hubCount", usb.HubCount, true);
                WriteKeyValLong(sb, 2, "unreadableHubs", usb.UnreadableHubs, true);
                WriteKeyValLong(sb, 2, "unreadablePorts", usb.UnreadablePorts, true);
                WriteKeyValBool(sb, 2, "usedFallback", usb.UsedFallback, true);
                WriteKeyValLong(sb, 2, "connectedCount", connectedCount, true);
                WriteKeyValLong(sb, 2, "totalPortCount", usb.Ports.Count, true);
                WriteKeyValLong(sb, 2, "warningCount", warningCount, true);

                Indent(sb, 2);
                sb.AppendLine("\"ports\": [");
                for (int i = 0; i < usb.Ports.Count; i++)
                {
                    UsbPort port = usb.Ports[i];
                    bool hasMore = i < usb.Ports.Count - 1;
                    Indent(sb, 3);
                    sb.AppendLine("{");
                    WriteKeyValString(sb, 4, "hub", port.Hub, true);
                    WriteKeyValLong(sb, 4, "hubIndex", port.HubIndex, true);
                    WriteKeyValLong(sb, 4, "portNumber", port.Number, true);
                    WriteKeyValString(sb, 4, "shortPortTag", port.ShortPortTag, true);
                    WriteKeyValBool(sb, 4, "connected", port.Connected, true);
                    WriteKeyValString(sb, 4, "status", port.Status, true);
                    WriteKeyValString(sb, 4, "device", port.Device, true);
                    WriteKeyValString(sb, 4, "productName", string.IsNullOrEmpty(port.ProductName) ? null : port.ProductName, true);
                    WriteKeyValString(sb, 4, "manufacturer", string.IsNullOrEmpty(port.Manufacturer) ? null : port.Manufacturer, true);
                    WriteKeyValString(sb, 4, "speed", port.Speed, true);
                    WriteKeyValString(sb, 4, "bcdUsb", port.BcdUsb == 0 ? null : ("0x" + port.BcdUsb.ToString("X4", CultureInfo.InvariantCulture)), true);
                    WriteKeyValString(sb, 4, "usbVersion", port.BcdUsb == 0 ? null : FormatBcdUsb(port.BcdUsb), true);
                    WriteKeyValString(sb, 4, "deviceClass", port.DeviceClass == 0 ? null : ("0x" + port.DeviceClass.ToString("X2", CultureInfo.InvariantCulture)), true);
                    WriteKeyValBool(sb, 4, "isTypeC", port.IsTypeC, true);
                    WriteKeyValLong(sb, 4, "companionPortNumber", port.CompanionPortNumber, true);
                    WriteKeyValString(sb, 4, "hardwareId", port.HardwareId, true);
                    WriteKeyValString(sb, 4, "instanceId", port.InstanceId, true);
                    WriteKeyValString(sb, 4, "location", port.Location, true);
                    WriteKeyValBool(sb, 4, "hasWarning", port.HasWarning, true);
                    WriteKeyValString(sb, 4, "diagnosticHint", string.IsNullOrEmpty(port.DiagnosticHint) ? null : port.DiagnosticHint, false);
                    Indent(sb, 3);
                    sb.AppendLine(hasMore ? "}," : "}");
                }
                Indent(sb, 2);
                sb.AppendLine("]");
                Indent(sb, 1);
                sb.AppendLine("},");
            }

            // Top 25 Processes
            var topProcesses = new List<ProcessSample>();
            if (activity != null && activity.Processes != null)
            {
                topProcesses = activity.Processes
                    .OrderByDescending(p => p.Cpu ?? -1.0)
                    .ThenByDescending(p => p.WorkingSet ?? 0L)
                    .ThenBy(p => p.Id)
                    .Take(25)
                    .ToList();
            }

            Indent(sb, 1);
            sb.AppendLine("\"topProcesses\": [");
            for (int i = 0; i < topProcesses.Count; i++)
            {
                ProcessSample proc = topProcesses[i];
                bool hasMore = i < topProcesses.Count - 1;
                string procImagePath = null;
                try
                {
                    procImagePath = ActivitySampler.ImagePath(proc.Id, proc.Started);
                }
                catch (Exception) { }

                Indent(sb, 2);
                sb.AppendLine("{");
                WriteKeyValLong(sb, 3, "pid", proc.Id, true);
                WriteKeyValString(sb, 3, "name", proc.Name, true);
                WriteKeyValNullableDouble(sb, 3, "cpuPercent", proc.Cpu, true);
                WriteKeyValNullableLong(sb, 3, "workingSetBytes", proc.WorkingSet, true);
                WriteKeyValNullableDouble(sb, 3, "readBytesPerSec", proc.ReadRate, true);
                WriteKeyValNullableDouble(sb, 3, "writeBytesPerSec", proc.WriteRate, true);
                WriteKeyValLong(sb, 3, "connectionCount", proc.Connections != null ? proc.Connections.Count : 0, true);
                WriteKeyValString(sb, 3, "imagePath", procImagePath, false);
                Indent(sb, 2);
                sb.AppendLine(hasMore ? "}," : "}");
            }
            Indent(sb, 1);
            sb.AppendLine("],");

            // Recent Events
            var validEvents = new List<ActivityEvent>();
            if (events != null)
            {
                int eventLimit = Math.Min(EventLogStore.MaxPersistedEvents, events.Count);
                for (int i = 0; i < eventLimit; i++)
                {
                    if (events[i] != null) validEvents.Add(events[i]);
                }
            }

            Indent(sb, 1);
            sb.AppendLine("\"recentEvents\": [");
            for (int i = 0; i < validEvents.Count; i++)
            {
                ActivityEvent ev = validEvents[i];
                bool hasMore = i < validEvents.Count - 1;
                Indent(sb, 2);
                sb.AppendLine("{");
                WriteKeyValString(sb, 3, "time", ev.Time.ToString("o", CultureInfo.InvariantCulture), true);
                WriteKeyValString(sb, 3, "kind", ev.Kind, true);
                WriteKeyValString(sb, 3, "subject", ev.Subject, true);
                WriteKeyValString(sb, 3, "where", ev.Where, false);
                Indent(sb, 2);
                sb.AppendLine(hasMore ? "}," : "}");
            }
            Indent(sb, 1);
            sb.AppendLine("]");

            sb.AppendLine("}");
            return sb.ToString();
        }

        public static void AppendJsonString(StringBuilder sb, string value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private static void Indent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++) sb.Append("  ");
        }

        private static void WriteKeyValString(StringBuilder sb, int level, string key, string value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            AppendJsonString(sb, value);
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValBool(StringBuilder sb, int level, string key, bool value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(value ? ": true" : ": false");
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValLong(StringBuilder sb, int level, string key, long value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValNullableLong(StringBuilder sb, int level, string key, long? value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            sb.Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null");
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValNullableInt(StringBuilder sb, int level, string key, int? value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            sb.Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null");
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValNullableUlong(StringBuilder sb, int level, string key, ulong? value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            sb.Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null");
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValDouble(StringBuilder sb, int level, string key, double value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            if (double.IsNaN(value) || double.IsInfinity(value))
                sb.Append("null");
            else
                sb.Append(Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture));
            sb.AppendLine(comma ? "," : "");
        }

        private static void WriteKeyValNullableDouble(StringBuilder sb, int level, string key, double? value, bool comma)
        {
            Indent(sb, level);
            AppendJsonString(sb, key);
            sb.Append(": ");
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                sb.Append("null");
            else
                sb.Append(Math.Round(value.Value, 2).ToString("0.##", CultureInfo.InvariantCulture));
            sb.AppendLine(comma ? "," : "");
        }
    }
}
