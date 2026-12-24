using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using Image_Checker.Services;

namespace Image_Checker.WinForm
{
    public enum ShiftKind { All = 0, A = 1, B = 2, C = 3, CalendarDay = 4 }

    /// <summary>
    /// Shift A 06:00-14:30, B 14:30-23:00, C 23:00-06:00 (next day).
    /// A shift belongs to the date it STARTS on: shift C of 26 Nov runs 26 Nov 23:00 to 27 Nov 06:00.
    /// </summary>
    public static class Shifts
    {
        public static readonly TimeSpan AStart = new(6, 0, 0);
        public static readonly TimeSpan BStart = new(14, 30, 0);
        public static readonly TimeSpan CStart = new(23, 0, 0);

        public static string ShiftOf(TimeSpan timeOfDay) =>
            timeOfDay >= AStart && timeOfDay < BStart ? "A"
            : timeOfDay >= BStart && timeOfDay < CStart ? "B"
            : "C";

        /// <summary>The production date now: before 06:00 we are still in the previous day's shift C.</summary>
        public static DateTime ProductionDate(DateTime now) =>
            now.TimeOfDay < AStart ? now.Date.AddDays(-1) : now.Date;

        public static (DateTime Start, DateTime End, string Title) Window(DateTime date, ShiftKind kind)
        {
            date = date.Date;
            switch (kind)
            {
                case ShiftKind.A: return (date + AStart, date + BStart, "Shift A (06:00 - 14:30)");
                case ShiftKind.B: return (date + BStart, date + CStart, "Shift B (14:30 - 23:00)");
                case ShiftKind.C: return (date + CStart, date.AddDays(1) + AStart, "Shift C (23:00 - 06:00)");
                case ShiftKind.CalendarDay: return (date, date.AddDays(1), "Calendar day (00:00 - 24:00)");
                default: return (date + AStart, date.AddDays(1) + AStart, "All shifts (06:00 - 06:00)");
            }
        }
    }

    /// <summary>Everything the report shows for one time window.</summary>
    public sealed class DayStats
    {
        public DateTime Start, End;
        public string WindowTitle = "";

        public string[] BucketLabels = Array.Empty<string>();   // one bar per clock hour of the window
        public int[] OkPerBucket = Array.Empty<int>();
        public int[] NgPerBucket = Array.Empty<int>();
        public int[] OtherPerBucket = Array.Empty<int>();

        public Dictionary<string, int> Results = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Secondary = new(StringComparer.OrdinalIgnoreCase);
        public string SecondaryTitle = "";
        public int Overrides;
        public string Note = "";

        // how the report was produced (shown in the status line)
        public double FoldersSeconds, PredictionSeconds, TotalSeconds;
        public int ScannedDays, CachedDays;

        public string TimingNote()
        {
            if (TotalSeconds <= 0) return "";
            string days = ScannedDays + CachedDays > 0
                ? $" ({ScannedDays} day(s) read from the folders, {CachedDays} from saved results; " +
                  $"folders {FoldersSeconds:0.0} s, prediction logs {PredictionSeconds:0.0} s)"
                : "";
            return $"Ready in {TotalSeconds:0.0} s{days}.";
        }

        /// <summary>What the system predicted versus the folder (actual), from the prediction log. Null = not read.</summary>
        public PredictionStats? Prediction;

        private DateTime _firstBucket;

        public int Total => Results.Values.Sum();
        public int Count(string name) => Results.TryGetValue(name, out var n) ? n : 0;
        public int Other => Total - Count("OK") - Count("NG");

        public static DayStats ForWindow(DateTime start, DateTime end, string title)
        {
            var first = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0);
            int n = Math.Max(1, (int)Math.Ceiling((end - first).TotalHours));
            var s = new DayStats { Start = start, End = end, WindowTitle = title, _firstBucket = first };
            s.BucketLabels = Enumerable.Range(0, n).Select(i => first.AddHours(i).Hour.ToString("00")).ToArray();
            s.OkPerBucket = new int[n];
            s.NgPerBucket = new int[n];
            s.OtherPerBucket = new int[n];
            return s;
        }

        public void Add(string result, DateTime t, int count = 1)
        {
            if (count <= 0 || t < Start || t >= End) return;

            if (result.Equals("OK", StringComparison.OrdinalIgnoreCase)) result = "OK";
            else if (result.Equals("NG", StringComparison.OrdinalIgnoreCase)) result = "NG";

            Results[result] = Count(result) + count;
            int b = Math.Clamp((int)(t - _firstBucket).TotalHours, 0, OkPerBucket.Length - 1);
            if (result == "OK") OkPerBucket[b] += count;
            else if (result == "NG") NgPerBucket[b] += count;
            else OtherPerBucket[b] += count;
        }
    }

    /// <summary>Counts of (actual = folder, predicted = system answer) pairs for a time window.</summary>
    public sealed class PredictionStats
    {
        /// <summary>(actual, predicted) pairs of images that HAVE an actual label (a class folder).</summary>
        public Dictionary<(string Actual, string Predicted), int> Pairs = new();
        public int Total;

        /// <summary>Predicted label to count, for images with NO actual label (everything arrives in one folder).</summary>
        public Dictionary<string, int> Unlabeled = new(StringComparer.Ordinal);
        public int UnlabeledTotal;

        /// <summary>Every image the system checked, with or without an actual label.</summary>
        public int AllChecked => Total + UnlabeledTotal;

        private static string Norm(string s)
        {
            s = (s ?? "").Trim().Trim('"');
            if (s.Equals("OK", StringComparison.OrdinalIgnoreCase)) return "OK";
            if (s.Equals("NG", StringComparison.OrdinalIgnoreCase)) return "NG";
            return s;
        }

        public void Add(string actual, string predicted) => Add(actual, predicted, 1);

        /// <summary>Adds 'count' images with the same (actual, predicted) pair.</summary>
        public void Add(string actual, string predicted, int count)
        {
            if (count <= 0) return;
            string a = Norm(actual), p = Norm(predicted);
            if (a.Length == 0)   // no folder label: only the system's answer is known
            {
                Unlabeled[p] = Unlabeled.TryGetValue(p, out var u) ? u + count : count;
                UnlabeledTotal += count;
                return;
            }
            var key = (a, p);
            Pairs[key] = Pairs.TryGetValue(key, out var n) ? n + count : count;
            Total += count;
        }

        public int Count(string actual, string predicted) => Pairs.TryGetValue((actual, predicted), out var n) ? n : 0;
        public int ActualTotal(string actual) => Pairs.Where(kv => kv.Key.Actual == actual).Sum(kv => kv.Value);
        public int PredictedTotal(string predicted) =>
            Pairs.Where(kv => kv.Key.Predicted == predicted).Sum(kv => kv.Value) +
            (Unlabeled.TryGetValue(predicted, out var u) ? u : 0);

        /// <summary>The folder says OK, the system said NG.</summary>
        public int FalseAlarms => Count("OK", "NG");

        /// <summary>The folder says NG, the system said OK.</summary>
        public int CriticalMisses => Count("NG", "OK");

        public int Correct => Pairs.Where(kv => kv.Key.Actual == kv.Key.Predicted).Sum(kv => kv.Value);

        public Dictionary<string, int> PredictedTotals()
        {
            var d = Pairs.GroupBy(kv => kv.Key.Predicted).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
            foreach (var kv in Unlabeled) d[kv.Key] = d.TryGetValue(kv.Key, out var n) ? n + kv.Value : kv.Value;
            return d;
        }

        /// <summary>All class names that appear, OK and NG first.</summary>
        public List<string> Classes()
        {
            var all = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in Pairs.Keys) { all.Add(k.Actual); all.Add(k.Predicted); }
            var list = new List<string>();
            if (all.Remove("OK")) list.Add("OK");
            if (all.Remove("NG")) list.Add("NG");
            list.AddRange(all.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            return list;
        }
    }

    /// <summary>Raw counts of ONE calendar day: per source and class, per minute of the day. Cached once the day is over.</summary>
    public sealed class DayScan
    {
        public DateTime Date;
        public int Files;
        public string Note = "";
        public bool FromCache;      // true = taken from saved results, the folders were not read
        public Dictionary<(string Source, string Class), int[]> Minutes = new();

        /// <summary>The 1440 per-minute counters of (source, class). "ok" / "Ng" are normalised to "OK" / "NG".</summary>
        public int[] GetMinutes(string source, string cls)
        {
            if (cls.Equals("OK", StringComparison.OrdinalIgnoreCase)) cls = "OK";
            else if (cls.Equals("NG", StringComparison.OrdinalIgnoreCase)) cls = "NG";

            var key = (source, cls);
            if (!Minutes.TryGetValue(key, out var arr)) Minutes[key] = arr = new int[1440];
            return arr;
        }

        public void Add(string source, string cls, DateTime t)
        {
            GetMinutes(source, cls)[t.Hour * 60 + t.Minute]++;
            Files++;
        }

        /// <summary>Adds the counts of another scan of the same day (used to join the parallel folder scans).</summary>
        public void Merge(DayScan other)
        {
            Files += other.Files;
            foreach (var kv in other.Minutes)
            {
                var dst = GetMinutes(kv.Key.Source, kv.Key.Class);
                for (int m = 0; m < 1440; m++) dst[m] += kv.Value[m];
            }
        }
    }

    public static class DailyStatsReader
    {
        private static readonly Dictionary<string, DayScan> Cache = new();
        private static readonly Dictionary<string, Dictionary<(DateTime Date, string Actual, string Predicted), int[]>> PredCache = new();

        private static int Workers => Math.Clamp(Environment.ProcessorCount, 2, 8);

        private sealed class ScanState
        {
            public Action<int>? Progress;
            public int Total;
            public long LastReport;

            /// <summary>Counts files and tells the screen at most 5 times a second (a flood of UI messages is slow).</summary>
            public void Add(int n)
            {
                if (n <= 0) return;
                int total = Interlocked.Add(ref Total, n);
                long now = Stopwatch.GetTimestamp();
                long last = Volatile.Read(ref LastReport);
                if (now - last > Stopwatch.Frequency / 5 &&
                    Interlocked.CompareExchange(ref LastReport, now, last) == last)
                    Progress?.Invoke(total);
            }
        }

        private static string ProfileKey(MonitorProfile p) =>
            $"{p.Id}|{p.FolderPath}|{p.UseDateFolders}|{p.DateFormat}|{p.FlatFolder}";

        /// <summary>
        /// Counts the images of one calendar day in the monitored folders.
        ///
        ///  * The file time comes from the folder listing itself (no disk request per file, no FileInfo objects).
        ///  * The class sub-folders (OK, NG, ...) and the monitored sources are listed IN PARALLEL: on a network drive
        ///    the time is spent waiting for the server, so several listings at once are much faster than one after the other.
        ///  * A finished day never changes: it is kept in memory, and (from two days back) also on disk, so the
        ///    next report - even after a restart - does not read the folders again.
        ///  * forceRescan ignores all saved results.
        /// </summary>
        public static DayScan ScanDay(IEnumerable<MonitorProfile> profiles, DateTime day,
                                      Action<int>? progress, CancellationToken ct, bool forceRescan = false)
        {
            var list = profiles.ToList();
            string key = day.ToString("yyyyMMdd") + "|" +
                         string.Join(";", list.Select(ProfileKey).OrderBy(x => x, StringComparer.Ordinal));
            bool finishedDay = day.Date < DateTime.Today;
            // one day of grace before a day is saved to disk, in case the production system still copies late files
            bool persistable = day.Date <= DateTime.Today.AddDays(-2);

            if (finishedDay && !forceRescan)
            {
                lock (Cache)
                    if (Cache.TryGetValue(key, out var hit)) { hit.FromCache = true; return hit; }

                if (persistable)
                {
                    var saved = DailyReportCache.TryLoadScan(key);
                    if (saved != null)
                    {
                        saved.FromCache = true;
                        lock (Cache) Cache[key] = saved;
                        return saved;
                    }
                }
            }

            var scan = new DayScan { Date = day.Date };
            var state = new ScanState { Progress = progress };
            var missing = new List<string>();
            var work = new List<(string Source, string Path, string Cls)>();

            // 1) the files directly in the day folder, and the list of class sub-folders
            foreach (var p in list)
            {
                ct.ThrowIfCancellationRequested();
                string root;
                try { root = p.ResolveRoot(day); } catch { continue; }
                if (!Directory.Exists(root)) { missing.Add(p.Name); continue; }

                var local = new DayScan();
                foreach (var sub in ScanFiles(root, p.Name, "(not classified)", local, state, ct))
                    work.Add((p.Name, sub, Path.GetFileName(sub)));
                scan.Merge(local);
            }

            // 2) every class sub-folder (with everything below it) on its own worker
            Parallel.ForEach(work,
                new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct },
                w =>
                {
                    var local = new DayScan();
                    ScanTree(w.Path, w.Source, w.Cls, local, state, ct);
                    lock (scan) scan.Merge(local);
                });

            if (missing.Count > 0) scan.Note = "No folder on " + day.ToString("dd MMM") + " for: " + string.Join(", ", missing) + ".";

            if (finishedDay)
            {
                lock (Cache) Cache[key] = scan;
                // a day with missing folders or no image at all is not saved to disk: it may simply not have arrived yet
                if (persistable && missing.Count == 0 && scan.Files > 0) DailyReportCache.SaveScan(key, scan);
            }
            return scan;
        }

        private static bool IsImage(ReadOnlySpan<char> name) =>
            name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase);

        /// <summary>Counts the images of ONE folder (not its sub-folders) and returns the sub-folders.</summary>
        private static List<string> ScanFiles(string dir, string source, string cls,
                                              DayScan scan, ScanState st, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var subDirs = new List<string>();
            int[]? minutes = null;
            int counted = 0;

            try
            {
                // One pass over the listing; only images and sub-folders are looked at, nothing else is allocated.
                var entries = new FileSystemEnumerable<(bool IsDir, string? FullPath, long Ticks)>(
                    dir,
                    (ref FileSystemEntry e) =>
                    {
                        if (e.IsDirectory) return (true, (string?)e.ToFullPath(), 0L);
                        return (false, (string?)null, e.LastWriteTimeUtc.UtcTicks);
                    },
                    new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory || IsImage(e.FileName)
                };

                foreach (var (isDir, fullPath, ticks) in entries)
                {
                    if (isDir) { subDirs.Add(fullPath!); continue; }

                    var t = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();    // same as FileInfo.LastWriteTime
                    minutes ??= scan.GetMinutes(source, cls);
                    minutes[t.Hour * 60 + t.Minute]++;
                    counted++;

                    if ((counted & 255) == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        st.Add(256);
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }

            scan.Files += counted;
            st.Add(counted & 255);
            return subDirs;
        }

        /// <summary>A folder and everything below it. The class is the name of the folder the image is in.</summary>
        private static void ScanTree(string dir, string source, string cls, DayScan scan, ScanState st, CancellationToken ct)
        {
            foreach (var sub in ScanFiles(dir, source, cls, scan, st, ct))
                ScanTree(sub, source, Path.GetFileName(sub), scan, st, ct);
        }

        /// <summary>Cuts the window [start, end) out of the scanned days (a shift can span two calendar days).</summary>
        public static DayStats Build(IEnumerable<DayScan> scans, DateTime start, DateTime end, string title, bool splitByShift)
        {
            var stats = DayStats.ForWindow(start, end, title);
            stats.SecondaryTitle = splitByShift ? "Scans by shift" : "Scans by source";
            var notes = new List<string>();

            foreach (var scan in scans)
            {
                if (scan.FromCache) stats.CachedDays++; else stats.ScannedDays++;
                if (scan.Note.Length > 0) notes.Add(scan.Note);
                foreach (var kv in scan.Minutes)
                {
                    var (source, cls) = kv.Key;
                    var minutes = kv.Value;
                    for (int m = 0; m < 1440; m++)
                    {
                        int n = minutes[m];
                        if (n == 0) continue;
                        var t = scan.Date.AddMinutes(m);
                        if (t < start || t >= end) continue;

                        stats.Add(cls, t, n);
                        string key = splitByShift ? "Shift " + Shifts.ShiftOf(t.TimeOfDay) : source;
                        stats.Secondary[key] = stats.Secondary.TryGetValue(key, out var old) ? old + n : n;
                    }
                }
            }

            if (end > DateTime.Now) notes.Add("Still running: figures until " + DateTime.Now.ToString("HH:mm") + ".");
            stats.Note = string.Join("  ", notes.Distinct());
            return stats;
        }

        /// <summary>
        /// Reads the main app's PredictionHistory\&lt;source&gt;\yyyy-MM-dd.csv files for the window (a shift can span
        /// two days) and counts (actual folder, predicted label) pairs.
        /// Columns: Timestamp,Source,FileName,ImagePath,ActualLabel,PredictedLabel,Confidence,Verdict,...
        /// An empty ActualLabel (one-folder source) is counted as "no actual label".
        ///
        /// Each file is read once and reduced to counts per date / minute / (actual, predicted); that small result is
        /// what is cached (in memory, and on disk once the file has not changed for an hour). The old pop-up message
        /// that stopped this method until somebody clicked OK is gone.
        /// </summary>
        public static PredictionStats ReadPredictions(string? rootDir, IEnumerable<string> sourceNames,
                                                      DateTime start, DateTime end,
                                                      CancellationToken ct = default, bool forceRescan = false)
        {
            var ps = new PredictionStats();
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return ps;

            var files = new List<string>();
            foreach (var name in sourceNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                string dir = Path.Combine(rootDir, safe);
                if (!Directory.Exists(dir)) continue;

                for (var d = start.Date; d < end; d = d.AddDays(1))
                {
                    string file = Path.Combine(dir, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");
                    if (File.Exists(file)) files.Add(file);
                }
            }

            var perFile = new Dictionary<(DateTime Date, string Actual, string Predicted), int[]>?[files.Count];
            Parallel.For(0, files.Count,
                new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct },
                i => perFile[i] = LoadPredictionFile(files[i], forceRescan, ct));

            foreach (var counts in perFile)
            {
                if (counts == null) continue;
                foreach (var kv in counts)
                {
                    var (date, actual, predicted) = kv.Key;
                    var minutes = kv.Value;
                    for (int m = 0; m < 1440; m++)
                    {
                        int n = minutes[m];
                        if (n == 0) continue;
                        var t = date.AddMinutes(m);
                        if (t < start || t >= end) continue;
                        ps.Add(actual, predicted, n);
                    }
                }
            }
            return ps;
        }

        private static Dictionary<(DateTime Date, string Actual, string Predicted), int[]>? LoadPredictionFile(
            string path, bool forceRescan, CancellationToken ct)
        {
            try
            {
                var fi = new FileInfo(path);
                // the file's size and time are part of the key: a log that grew is read again, an unchanged one never
                string key = $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";

                if (!forceRescan)
                {
                    lock (PredCache)
                        if (PredCache.TryGetValue(key, out var hit)) return hit;

                    var saved = DailyReportCache.TryLoadPredictions(key);
                    if (saved != null) { lock (PredCache) PredCache[key] = saved; return saved; }
                }

                var counts = ParsePredictionFile(path, ct);
                lock (PredCache) PredCache[key] = counts;
                if (fi.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))     // not being written to any more
                    DailyReportCache.SavePredictions(key, counts);
                return counts;
            }
            catch (IOException) { return null; }
        }

        private static Dictionary<(DateTime Date, string Actual, string Predicted), int[]> ParsePredictionFile(
            string path, CancellationToken ct)
        {
            var result = new Dictionary<(DateTime Date, string Actual, string Predicted), int[]>();

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                          FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var reader = new StreamReader(fs, Encoding.UTF8, true, 1 << 16);

            int actualCol = 4, predictedCol = 5;                       // the layout the monitor writes
            string? header = reader.ReadLine();
            if (header != null) DetectColumns(header, ref actualCol, ref predictedCol);

            void Count(DateTime ts, string actual, string predicted)
            {
                var key = (ts.Date, actual, predicted);
                if (!result.TryGetValue(key, out var arr)) result[key] = arr = new int[1440];
                arr[ts.Hour * 60 + ts.Minute]++;
            }

            string lastActual = "", lastPredicted = "";
            int lines = 0;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if ((++lines & 4095) == 0) ct.ThrowIfCancellationRequested();

                if (TryParseRow(line, actualCol, predictedCol, lastActual, lastPredicted,
                                out var ts, out var actual, out var predicted))
                {
                    lastActual = actual;
                    lastPredicted = predicted;
                    Count(ts, actual, predicted);
                    continue;
                }

                // unusual row (a quote inside a label, a damaged line ...): the general reader decides, as before
                var f = SplitCsv(line);
                if (f.Count > Math.Max(actualCol, predictedCol) &&
                    DateTime.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t2))
                    Count(t2, f[actualCol], f[predictedCol]);
            }
            return result;
        }

        /// <summary>Finds the ActualLabel / PredictedLabel columns by their names (the older log layout differs).</summary>
        private static void DetectColumns(string header, ref int actualCol, ref int predictedCol)
        {
            var h = SplitCsv(header);
            for (int i = 0; i < h.Count; i++)
            {
                string name = h[i].Trim().Trim('"').Trim('\ufeff');
                if (name.Equals("ActualLabel", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Actual", StringComparison.OrdinalIgnoreCase)) actualCol = i;
                else if (name.Equals("PredictedLabel", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("Predicted", StringComparison.OrdinalIgnoreCase)) predictedCol = i;
            }
        }

        /// <summary>
        /// Reads only the first columns of a row, without building a list of every field of the line.
        /// false = the row needs the general reader.
        /// </summary>

        private static bool TryParseRow(
            string line,
            int actualCol,
            int predictedCol,
            string lastActual,
            string lastPredicted,
            out DateTime ts,
            out string actual,
            out string predicted)
        {
            ts = default;
            actual = lastActual;
            predicted = lastPredicted;

            ReadOnlySpan<char> s = line.AsSpan();

            ReadOnlySpan<char> a = default;
            ReadOnlySpan<char> p = default;

            int maxCol = Math.Max(actualCol, predictedCol);
            int pos = 0;

            for (int col = 0; col <= maxCol; col++)
            {
                if (!TryGetField(s, ref pos, out int fieldStart,
                                 out int fieldLength, out bool escaped))
                    return false;

                ReadOnlySpan<char> field =
                    s.Slice(fieldStart, fieldLength);

                if (col == 0)
                {
                    var t = field.Trim();

                    if (!(DateTime.TryParseExact(
                              t, "yyyy-MM-dd HH:mm:ss.fff",
                              CultureInfo.InvariantCulture,
                              DateTimeStyles.None, out ts) ||
                          DateTime.TryParseExact(
                              t, "yyyy-MM-dd HH:mm:ss",
                              CultureInfo.InvariantCulture,
                              DateTimeStyles.None, out ts) ||
                          DateTime.TryParse(
                              t, CultureInfo.InvariantCulture,
                              DateTimeStyles.None, out ts)))
                        return false;
                }

                if (col == actualCol)
                {
                    if (escaped) return false;
                    a = field.Trim();
                }

                if (col == predictedCol)
                {
                    if (escaped) return false;
                    p = field.Trim();
                }
            }

            actual = a.SequenceEqual(lastActual.AsSpan())
                ? lastActual
                : a.ToString();

            predicted = p.SequenceEqual(lastPredicted.AsSpan())
                ? lastPredicted
                : p.ToString();

            return true;
        }


        private static bool TryGetField(
            ReadOnlySpan<char> s,
            ref int pos,
            out int fieldStart,
            out int fieldLength,
            out bool escaped)
        {
            fieldStart = 0;
            fieldLength = 0;
            escaped = false;

            int n = s.Length;

            if (pos > n)
                return false;

            if (pos == n)
            {
                pos = n + 1;
                return true;
            }

            if (s[pos] == '"')
            {
                int start = pos + 1;
                int i = start;

                while (i < n)
                {
                    if (s[i] == '"')
                    {
                        if (i + 1 < n && s[i + 1] == '"')
                        {
                            escaped = true;
                            i += 2;
                            continue;
                        }

                        break;
                    }

                    i++;
                }

                if (i >= n)
                    return false;

                fieldStart = start;
                fieldLength = i - start;

                pos = i + 1;

                while (pos < n && s[pos] != ',')
                    pos++;

                pos = pos < n ? pos + 1 : n + 1;

                return true;
            }

            int comma = s.Slice(pos).IndexOf(',');

            if (comma < 0)
            {
                fieldStart = pos;
                fieldLength = n - pos;
                pos = n + 1;
                return true;
            }

            fieldStart = pos;
            fieldLength = comma;

            pos += comma + 1;

            return true;
        }


        /// <summary>The next CSV field of a row: "quoted" (with "" for a quote) or plain.</summary>
        private static bool NextField(ReadOnlySpan<char> s, ref int pos, out ReadOnlySpan<char> field, out bool escaped)
        {
            field = default;
            escaped = false;
            int n = s.Length;

            if (pos > n) return false;
            if (pos == n) { pos = n + 1; return true; }               // empty last field after a trailing comma

            if (s[pos] == '"')
            {
                int i = pos + 1;
                while (i < n)
                {
                    if (s[i] == '"')
                    {
                        if (i + 1 < n && s[i + 1] == '"') { escaped = true; i += 2; continue; }
                        break;
                    }
                    i++;
                }
                if (i >= n) return false;                                // quote never closed

                field = s.Slice(pos + 1, i - pos - 1);
                pos = i + 1;
                while (pos < n && s[pos] != ',') pos++;                  // tolerate anything after the closing quote
                pos = pos < n ? pos + 1 : n + 1;
                return true;
            }

            int comma = s.Slice(pos).IndexOf(',');
            if (comma < 0) { field = s.Slice(pos); pos = n + 1; return true; }
            field = s.Slice(pos, comma);
            pos += comma + 1;
            return true;
        }

        /// <summary>Reads Results\inspection_log.csv written by the inspection app.</summary>
        public static DayStats FromInspectionLog(string csvPath, DateTime start, DateTime end, string title)
        {
            var stats = DayStats.ForWindow(start, end, title);
            stats.SecondaryTitle = "Parts (final result)";
            if (!File.Exists(csvPath)) { stats.Note = "Log file not found."; return stats; }

            using var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            reader.ReadLine();   // header

            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                var f = SplitCsv(line);
                // Timestamp,Product,Serial,Step,StepName,Verdict,NgScore,Image,Note
                if (f.Count < 6) continue;
                if (!DateTime.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) continue;
                if (t < start || t >= end) continue;
                if (!int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int step)) continue;

                string verdict = f[5].Trim();
                if (step == 0)   // the final result of a part
                {
                    string name = verdict switch
                    {
                        "FINAL_PASS" => "Passed",
                        "FINAL_PASS_WITH_OVERRIDE" => "Passed (override)",
                        "FINAL_FAIL" => "Rejected",
                        _ => verdict
                    };
                    stats.Secondary[name] = stats.Secondary.TryGetValue(name, out var n) ? n + 1 : 1;
                    continue;
                }
                if (verdict == "OVERRIDE_OK") { stats.Overrides++; continue; }

                stats.Add(verdict, t);   // OK, NG, CHECK, ERROR: one line per check
            }

            if (end > DateTime.Now) stats.Note = "Still running: figures until " + DateTime.Now.ToString("HH:mm") + ".";
            return stats;
        }

        private static List<string> SplitCsv(string line)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = !quoted;
                }
                else if (c == ',' && !quoted) { result.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            result.Add(sb.ToString());
            return result;
        }
    }
}

