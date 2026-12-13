using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PcActivityMonitor
{
    internal sealed class DailyActivitySession
    {
        public DateTime Start, End;
        public string App, Title;
    }

    internal sealed class DailyActivitySnapshot
    {
        public DateTime Date;
        public DateTime? FirstInput;
        public readonly List<DailyActivitySession> Sessions = new List<DailyActivitySession>();
        public readonly double[] HourlyActiveSeconds = new double[24];
        public double ActiveSeconds;
        public string StorageMessage;
    }

    // All calls are made on the form thread. A second Kora window can read the
    // same day, but only the instance owning the writer file samples it.
    internal sealed class DailyActivityTracker : IDisposable
    {
        private const int IdleSeconds = 300;
        private const int MaxSampleGapSeconds = 10;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly string directory, archiveDirectory, legacyPath;
        private readonly Dictionary<DateTime, DailyActivitySnapshot> pending = new Dictionary<DateTime, DailyActivitySnapshot>();
        private readonly Dictionary<DateTime, CachedDay> readCache = new Dictionary<DateTime, CachedDay>();
        private DailyActivitySnapshot current;
        private DateTime previousTime, previousInput, nextOpen, nextSave;
        private string previousApp, previousTitle, storageMessage;
        private uint previousInputTick;
        private FileStream writer;

        private sealed class CachedDay
        {
            public DateTime Modified;
            public DailyActivitySnapshot Data;
        }

        public DailyActivityTracker() : this(Program.GetAppDataDirectory()) { }

        internal DailyActivityTracker(string directory)
        {
            this.directory = directory;
            archiveDirectory = Path.Combine(directory, "activity-days");
            legacyPath = Path.Combine(directory, "daily-activity.tsv");
        }

        public void Sample()
        {
            DateTime now = DateTime.Now;
            if (writer == null && !TryOpenWriter(now)) return;
            var input = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            string app = null, title = null;
            bool hasInput = GetLastInputInfo(ref input);
            if (!hasInput)
            {
                previousTime = DateTime.MinValue;
                return;
            }
            if (CanReadDesktop())
                ReadForeground(out app, out title);
            int signedDelta = unchecked((int)((uint)Environment.TickCount - input.Time));
            uint idleMilliseconds = signedDelta > 0 ? (uint)signedDelta : 0u;
            bool rolledOver = current != null && current.Date != now.Date;
            try
            {
                Observe(now, now.AddMilliseconds(-(double)idleMilliseconds), input.Time, app, title);
            }
            catch (IOException) { ReadFailed(); }
            catch (UnauthorizedAccessException) { ReadFailed(); }
            if (rolledOver || now >= nextSave) Flush();
        }

        private void ReadFailed()
        {
            previousTime = DateTime.MinValue;
            storageMessage = "暂时无法读取活动记录";
        }

        private void Observe(DateTime now, DateTime lastInput, uint inputTick, string app, string title)
        {
            bool consecutive = previousTime < now && (now - previousTime).TotalSeconds <= MaxSampleGapSeconds;
            if (consecutive)
            {
                DateTime cutoff = previousInput.AddSeconds(IdleSeconds);
                AddInterval(previousTime, cutoff < now ? cutoff : now, previousApp, previousTitle);
                if (app != null && inputTick != previousInputTick)
                {
                    DateTime resumed = lastInput < previousTime ? previousTime : lastInput;
                    DateTime tail = previousApp == null || cutoff < resumed ? resumed : cutoff;
                    AddInterval(tail, now, app, title);
                    if (lastInput >= previousTime && lastInput <= now)
                    {
                        EnsureDay(lastInput);
                        if (!current.FirstInput.HasValue || lastInput < current.FirstInput.Value)
                        {
                            current.FirstInput = lastInput;
                            pending[current.Date] = current;
                        }
                    }
                }
            }
            EnsureDay(now);
            previousTime = now;
            previousInput = lastInput;
            previousInputTick = inputTick;
            previousApp = app;
            previousTitle = title;
        }

        private void AddInterval(DateTime start, DateTime end, string app, string title)
        {
            if (app == null) return;
            while (start < end)
            {
                EnsureDay(start);
                DateTime midnight = start.Date.AddDays(1);
                DateTime stop = end < midnight ? end : midnight;
                Append(current, start, stop, app, title);
                pending[current.Date] = current;
                start = stop;
            }
        }

        private static void Append(DailyActivitySnapshot data, DateTime start, DateTime end, string app, string title)
        {
            int count = data.Sessions.Count;
            DailyActivitySession last = count > 0 ? data.Sessions[count - 1] : null;
            if (last != null && last.End == start && last.App == app && last.Title == title)
                last.End = end;
            else
                data.Sessions.Add(new DailyActivitySession { Start = start, End = end, App = app, Title = title });
            data.ActiveSeconds += (end - start).TotalSeconds;
            while (start < end)
            {
                DateTime nextHour = start.Date.AddHours(start.Hour + 1);
                DateTime stop = end < nextHour ? end : nextHour;
                data.HourlyActiveSeconds[start.Hour] += (stop - start).TotalSeconds;
                start = stop;
            }
        }

        private void EnsureDay(DateTime time)
        {
            DateTime date = time.Date;
            if (current != null && current.Date == date) return;
            DailyActivitySnapshot data;
            if (!pending.TryGetValue(date, out data))
                data = ReadDayFile(ArchivePath(date), date);
            current = data;
        }

        private bool TryOpenWriter(DateTime now)
        {
            if (now < nextOpen) return false;
            nextOpen = now.AddSeconds(5);
            try
            {
                Directory.CreateDirectory(archiveDirectory);
                writer = new FileStream(Path.Combine(directory, "daily-activity.lock"), FileMode.OpenOrCreate,
                    FileAccess.Write, FileShare.Read);
                MigrateLegacyFile();
                current = null;
                EnsureDay(now);
                storageMessage = null;
                previousTime = DateTime.MinValue;
                return true;
            }
            catch (IOException) { storageMessage = "活动记录暂不可写"; }
            catch (UnauthorizedAccessException) { storageMessage = "无权写入活动记录"; }
            CloseWriter();
            return false;
        }

        private string ArchivePath(DateTime date)
        {
            return Path.Combine(archiveDirectory, date.ToString("yyyy-MM-dd", Invariant) + ".tsv");
        }

        private static FileStream OpenForRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        private void MigrateLegacyFile()
        {
            if (!File.Exists(legacyPath)) return;
            DateTime date;
            using (var reader = new StreamReader(OpenForRead(legacyPath), Encoding.UTF8))
            {
                string header = (reader.ReadLine() ?? "").Split('\t')[0];
                if (!DateTime.TryParseExact(header, "yyyyMMdd", Invariant, DateTimeStyles.None, out date)) return;
            }
            string target = ArchivePath(date);
            if (!File.Exists(target))
            {
                File.Move(legacyPath, target);
                return;
            }

            // An older version may have run again after migration. Import only
            // the intervals not already covered by the archived day's sessions.
            DailyActivitySnapshot archived = ReadDayFile(target, date);
            DailyActivitySnapshot legacy = ReadDayFile(legacyPath, date);
            var merged = MergeMissingIntervals(archived, legacy);
            WriteDayFile(target, merged);
            File.Delete(legacyPath);
        }

        private static DailyActivitySnapshot MergeMissingIntervals(DailyActivitySnapshot archive, DailyActivitySnapshot legacy)
        {
            var merged = new DailyActivitySnapshot { Date = archive.Date, FirstInput = archive.FirstInput };
            if (legacy.FirstInput.HasValue && (!merged.FirstInput.HasValue || legacy.FirstInput < merged.FirstInput))
                merged.FirstInput = legacy.FirstInput;
            var pieces = new List<DailyActivitySession>(archive.Sessions);
            archive.Sessions.Sort(delegate(DailyActivitySession a, DailyActivitySession b) { return a.Start.CompareTo(b.Start); });
            legacy.Sessions.Sort(delegate(DailyActivitySession a, DailyActivitySession b) { return a.Start.CompareTo(b.Start); });
            int i = 0;
            foreach (DailyActivitySession item in legacy.Sessions)
            {
                DateTime start = item.Start;
                while (i < archive.Sessions.Count && archive.Sessions[i].End <= start) i++;
                for (int j = i; j < archive.Sessions.Count && archive.Sessions[j].Start < item.End; j++)
                {
                    DailyActivitySession existing = archive.Sessions[j];
                    if (start < existing.Start) pieces.Add(new DailyActivitySession { Start = start,
                        End = existing.Start, App = item.App, Title = item.Title });
                    if (start < existing.End) start = existing.End;
                }
                if (start < item.End) pieces.Add(new DailyActivitySession { Start = start,
                    End = item.End, App = item.App, Title = item.Title });
            }
            pieces.Sort(delegate(DailyActivitySession a, DailyActivitySession b) { return a.Start.CompareTo(b.Start); });
            foreach (DailyActivitySession item in pieces)
                Append(merged, item.Start, item.End, item.App, item.Title);
            return merged;
        }

        public DailyActivitySnapshot GetToday() { return GetDay(DateTime.Today); }

        public DailyActivitySnapshot GetDay(DateTime localDate)
        {
            DateTime date = localDate.Date;
            DailyActivitySnapshot data;
            if (!pending.TryGetValue(date, out data))
            {
                if (writer != null && current != null && current.Date == date) data = current;
                else
                {
                    try { data = ReadCachedDay(date); }
                    catch (IOException) { return new DailyActivitySnapshot { Date = date, StorageMessage = "暂时无法读取活动记录" }; }
                    catch (UnauthorizedAccessException) { return new DailyActivitySnapshot { Date = date, StorageMessage = "无权读取活动记录" }; }
                }
            }
            var result = new DailyActivitySnapshot { Date = date, FirstInput = data.FirstInput,
                ActiveSeconds = data.ActiveSeconds, StorageMessage = date == DateTime.Today ? storageMessage : null };
            Array.Copy(data.HourlyActiveSeconds, result.HourlyActiveSeconds, 24);
            foreach (DailyActivitySession s in data.Sessions)
                result.Sessions.Add(new DailyActivitySession { Start = s.Start, End = s.End, App = s.App, Title = s.Title });
            return result;
        }

        public List<DailyActivitySnapshot> GetRange(DateTime firstDate, DateTime lastDate)
        {
            var days = new List<DailyActivitySnapshot>();
            for (DateTime date = firstDate.Date; date <= lastDate.Date; date = date.AddDays(1))
            {
                days.Add(GetDay(date));
                if (date == lastDate.Date) break;
            }
            return days;
        }

        private DailyActivitySnapshot ReadCachedDay(DateTime date)
        {
            string path = ArchivePath(date);
            // Read-only instances can also display data from a still-running legacy writer.
            if (!File.Exists(path) && File.Exists(legacyPath)) return ReadDayFile(legacyPath, date);
            DateTime modified = File.GetLastWriteTimeUtc(path);
            CachedDay cached;
            if (readCache.TryGetValue(date, out cached) && cached.Modified == modified) return cached.Data;
            DailyActivitySnapshot data = ReadDayFile(path, date);
            if (readCache.Count >= 64 && !readCache.ContainsKey(date))
            {
                DateTime oldest = DateTime.MaxValue;
                foreach (DateTime k in readCache.Keys)
                {
                    if (k < oldest) oldest = k;
                }
                if (oldest != DateTime.MaxValue) readCache.Remove(oldest);
            }
            readCache[date] = new CachedDay { Modified = modified, Data = data };
            return data;
        }

        public void Break()
        {
            previousTime = DateTime.MinValue;
            previousApp = null;
            Flush();
            if (pending.Count == 0) CloseWriter();
            nextOpen = DateTime.MinValue;
        }

        public void Flush()
        {
            nextSave = DateTime.Now.AddSeconds(20);
            if (pending.Count == 0 || writer == null) return;
            foreach (DateTime date in new List<DateTime>(pending.Keys))
            {
                try
                {
                    WriteDayFile(ArchivePath(date), pending[date]);
                    pending.Remove(date);
                    readCache.Remove(date);
                    if (pending.Count == 0) storageMessage = null;
                }
                catch (IOException) { storageMessage = "活动记录尚未保存"; }
                catch (UnauthorizedAccessException) { storageMessage = "无权保存活动记录"; }
            }
        }

        private static void WriteDayFile(string path, DailyActivitySnapshot data)
        {
            string temp = path + ".tmp";
            using (var output = new StreamWriter(temp, false, Encoding.UTF8))
            {
                output.WriteLine(data.Date.ToString("yyyyMMdd", Invariant) + "\t" +
                    (data.FirstInput.HasValue ? data.FirstInput.Value.Ticks.ToString(Invariant) : ""));
                foreach (DailyActivitySession s in data.Sessions)
                    output.WriteLine(s.Start.Ticks.ToString(Invariant) + "\t" + s.End.Ticks.ToString(Invariant) +
                        "\t" + Encode(s.App) + "\t" + Encode(s.Title));
            }
            if (File.Exists(path)) File.Replace(temp, path, null, true);
            else File.Move(temp, path);
        }

        private static DailyActivitySnapshot ReadDayFile(string path, DateTime date)
        {
            var data = new DailyActivitySnapshot { Date = date };
            try
            {
                using (var reader = new StreamReader(OpenForRead(path), Encoding.UTF8))
                {
                    string[] header = (reader.ReadLine() ?? "").Split('\t');
                    if (header[0] != date.ToString("yyyyMMdd", Invariant)) return data;
                    DateTime stamp;
                    if (header.Length == 2 && TryDayTime(header[1], date, false, out stamp)) data.FirstInput = stamp;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string[] fields = line.Split('\t');
                        DateTime start, end;
                        if (fields.Length != 4 || !TryDayTime(fields[0], date, false, out start) ||
                            !TryDayTime(fields[1], date, true, out end) || end <= start) continue;
                        try
                        {
                            string app = Decode(fields[2]);
                            if (app.Length > 0) Append(data, start, end, app, Decode(fields[3]));
                        }
                        catch (FormatException) { }
                    }
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return data;
        }

        private static bool TryDayTime(string value, DateTime date, bool allowMidnightEnd, out DateTime result)
        {
            result = date;
            long ticks;
            if (!long.TryParse(value, NumberStyles.None, Invariant, out ticks) || ticks < date.Ticks ||
                ticks > DateTime.MaxValue.Ticks) return false;
            long offset = ticks - date.Ticks;
            if (offset > TimeSpan.TicksPerDay || (offset == TimeSpan.TicksPerDay && !allowMidnightEnd)) return false;
            result = new DateTime(ticks, DateTimeKind.Local);
            return true;
        }

        private static string Encode(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? ""));
        }

        private static string Decode(string text)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(text));
        }

        private void CloseWriter()
        {
            if (writer == null) return;
            writer.Dispose();
            writer = null;
        }

        public void Dispose() { Break(); CloseWriter(); }

        private static bool CanReadDesktop()
        {
            IntPtr desktop = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
            if (desktop == IntPtr.Zero) return false;
            try
            {
                uint needed;
                var name = new StringBuilder(256);
                return GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name, (uint)(name.Capacity * 2), out needed)
                    && !string.Equals(name.ToString(), "Winlogon", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name.ToString(), "Disconnect", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desktop); }
        }

        private static void ReadForeground(out string app, out string title)
        {
            app = title = null;
            IntPtr window = GetForegroundWindow();
            int pid;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0) return;
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    string name = process.ProcessName;
                    if (string.IsNullOrEmpty(name) || string.Equals(name, "LockApp", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "LogonUI", StringComparison.OrdinalIgnoreCase)) return;
                    var caption = new StringBuilder(1024);
                    GetWindowText(window, caption, caption.Capacity);
                    app = name;
                    title = caption.ToString();
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo { public uint Size, Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr desktop, int index, StringBuilder text,
            uint bytes, out uint needed);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    }
}
