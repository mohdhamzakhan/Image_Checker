using System.Security.Cryptography;
using System.Text;
using Image_Checker.Services;

namespace Image_Checker.WinForm;

/// <summary>
/// Saves the result of the slow part of the Daily Report (counting the images of a day, reading a prediction log)
/// so the next report - even after the program was restarted - does not have to read the same files again.
/// Everything here is optional: any problem simply means "no cache", the report is then built the normal way.
/// </summary>
internal static class DailyReportCache
{
    private const byte Version = 1;
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "DailyReportCache");

    private static string PathFor(string kind, string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(Dir, kind + "_" + Convert.ToHexString(hash, 0, 12) + ".bin");
    }

    private static void WriteAtomic(string path, Action<BinaryWriter> write)
    {
        Directory.CreateDirectory(Dir);
        string tmp = path + "." + Environment.ProcessId + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            write(bw);
        File.Move(tmp, path, true);
    }

    // ── image counts of one day ───────────────────────────────────────────────
    public static DayScan? TryLoadScan(string key)
    {
        try
        {
            string path = PathFor("scan", key);
            if (!File.Exists(path)) return null;

            using var br = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (br.ReadByte() != Version) return null;
            if (br.ReadString() != key) return null;               // another day / other folders

            var scan = new DayScan { Date = new DateTime(br.ReadInt64()), Files = br.ReadInt32(), Note = br.ReadString() };
            int count = br.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string source = br.ReadString(), cls = br.ReadString();
                int nonZero = br.ReadInt32();
                var minutes = scan.GetMinutes(source, cls);
                for (int k = 0; k < nonZero; k++)
                {
                    short minute = br.ReadInt16();
                    int n = br.ReadInt32();
                    if (minute >= 0 && minute < 1440) minutes[minute] = n;
                }
            }
            return scan;
        }
        catch { return null; }
    }

    public static void SaveScan(string key, DayScan scan)
    {
        try
        {
            WriteAtomic(PathFor("scan", key), bw =>
            {
                bw.Write(Version);
                bw.Write(key);
                bw.Write(scan.Date.Ticks);
                bw.Write(scan.Files);
                bw.Write(scan.Note ?? "");
                bw.Write(scan.Minutes.Count);
                foreach (var kv in scan.Minutes)
                {
                    bw.Write(kv.Key.Source);
                    bw.Write(kv.Key.Class);
                    int nonZero = kv.Value.Count(v => v != 0);
                    bw.Write(nonZero);
                    for (int m = 0; m < kv.Value.Length; m++)
                        if (kv.Value[m] != 0) { bw.Write((short)m); bw.Write(kv.Value[m]); }
                }
            });
        }
        catch { /* cache is optional */ }
    }

    // ── one prediction log file, counted per date / minute / (actual, predicted) ─────────────
    public static Dictionary<(DateTime Date, string Actual, string Predicted), int[]>? TryLoadPredictions(string key)
    {
        try
        {
            string path = PathFor("pred", key);
            if (!File.Exists(path)) return null;

            using var br = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (br.ReadByte() != Version) return null;
            if (br.ReadString() != key) return null;               // the file changed (size / time are part of the key)

            var result = new Dictionary<(DateTime Date, string Actual, string Predicted), int[]>();
            int count = br.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var date = new DateTime(br.ReadInt64());
                string actual = br.ReadString(), predicted = br.ReadString();
                int nonZero = br.ReadInt32();
                var minutes = new int[1440];
                for (int k = 0; k < nonZero; k++)
                {
                    short minute = br.ReadInt16();
                    int n = br.ReadInt32();
                    if (minute >= 0 && minute < 1440) minutes[minute] = n;
                }
                result[(date, actual, predicted)] = minutes;
            }
            return result;
        }
        catch { return null; }
    }

    public static void SavePredictions(string key, Dictionary<(DateTime Date, string Actual, string Predicted), int[]> data)
    {
        try
        {
            WriteAtomic(PathFor("pred", key), bw =>
            {
                bw.Write(Version);
                bw.Write(key);
                bw.Write(data.Count);
                foreach (var kv in data)
                {
                    bw.Write(kv.Key.Date.Ticks);
                    bw.Write(kv.Key.Actual);
                    bw.Write(kv.Key.Predicted);
                    int nonZero = kv.Value.Count(v => v != 0);
                    bw.Write(nonZero);
                    for (int m = 0; m < kv.Value.Length; m++)
                        if (kv.Value[m] != 0) { bw.Write((short)m); bw.Write(kv.Value[m]); }
                }
            });
        }
        catch { /* cache is optional */ }
    }
}
