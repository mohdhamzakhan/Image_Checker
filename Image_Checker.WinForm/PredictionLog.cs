using System.Globalization;
using System.Text;

namespace Image_Checker.WinForm
{
    /// <summary>
    /// Saves what the system predicted for every monitored image, next to what the folder says (the actual).
    /// One file per day: prediction_log\2026-11-26.csv  with  Timestamp,Source,Actual,Predicted,Confidence,Image.
    /// The daily report reads these files to show predicted versus actual.
    /// </summary>
    public static class PredictionLog
    {
        private static readonly object Gate = new();

        public static string DefaultDir(string basePath) => Path.Combine(basePath, "prediction_log");

        /// <param name="source">Name of the monitor source (profile).</param>
        /// <param name="actual">The class folder the image sits in (OK / NG ...).</param>
        /// <param name="predicted">The label the system decided on.</param>
        public static void Append(string dir, string source, string actual, string predicted,
                                  float confidence, string imagePath)
        {
            try
            {
                var now = DateTime.Now;
                lock (Gate)
                {
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");
                    bool isNew = !File.Exists(file);

                    using var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var w = new StreamWriter(fs, new UTF8Encoding(false));
                    if (isNew) w.WriteLine("Timestamp,Source,Actual,Predicted,Confidence,Image");
                    w.WriteLine(string.Join(",",
                        now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        Q(source), Q(actual), Q(predicted),
                        confidence.ToString("0.0000", CultureInfo.InvariantCulture),
                        Q(imagePath)));
                }
            }
            catch
            {
                // logging must never stop the inspection
            }
        }

        private static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    }
}