// =====================================================================================
//  LogViewerForm.cs  -  NEW FILE, add it to the Image_Checker.WinForm project
//
//  Shows what the monitor saved to disk, for any date you pick:
//    * PredictionHistory\<source>\<yyyy-MM-dd>.csv   every prediction (correct ones too)
//    * monitor.log / monitor.diag.log (+ their .old.log files)   text logs for that date
//    * DailyInspectionSummary.csv                    the daily counters
//
//  HOW TO OPEN IT - in the Form1 constructor, after the "Daily Report..." menu item, add:
//
//      var miLogs = new ToolStripMenuItem("🗂️ Log Viewer...");
//      miLogs.Click += (s, e) =>
//      {
//          var f = new LogViewerForm(rows =>
//          {
//              int added = 0;
//              foreach (var r in rows)
//              {
//                  if (_results.Any(x => x.ImagePath == r.ImagePath)) continue;
//                  AddMonitoredRow(r);
//                  added++;
//              }
//              lblStatus.Text = $"📥 {added} row(s) loaded from the log into the grid";
//          });
//          f.Show(this);
//      };
//      menuFile.DropDownItems.Add(miLogs);
//
//  The "Send selected to main grid" button uses ImageResult.ScannedAt (item B1 in
//  ThresholdAndTimeFilter.cs). If you did not add B1, delete the "ScannedAt = r.Time," line below.
// =====================================================================================

using Image_Checker.WinForm.Styling;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Image_Checker.WinForm
{
    public sealed class LogViewerForm : Form
    {
        private sealed class LogRow
        {
            public DateTime Time;
            public string Source = "", FileName = "", ImagePath = "", Actual = "",
                          Predicted = "", Verdict = "", Explanation = "";
            public float Confidence;
            public long Ms;

            public bool IsFalseAlarm => Verdict.Contains("False alarm", StringComparison.OrdinalIgnoreCase);
            public bool IsCriticalMiss => Verdict.Contains("Critical miss", StringComparison.OrdinalIgnoreCase);
            public bool IsReview => Predicted.Equals("Review", StringComparison.OrdinalIgnoreCase);
            public bool IsGood => Verdict.Contains("Correct", StringComparison.OrdinalIgnoreCase) ||
                                  Verdict.TrimEnd().EndsWith("OK", StringComparison.OrdinalIgnoreCase);
        }

        private readonly Action<List<Form1.ImageResult>>? _sendToMain;
        private readonly string _historyRoot = Path.Combine(AppContext.BaseDirectory, "PredictionHistory");

        private readonly List<LogRow> _rows = new();
        private List<LogRow> _view = new();
        private readonly List<(bool Diag, string Line)> _logLines = new();
        private bool _loading;

        // ── controls ──
        private readonly DateTimePicker dtp = new() { Format = DateTimePickerFormat.Short, Width = 140 };
        private readonly Button btnPrev = new() { Text = "◀", Width = 32, Height=32 };
        private readonly Button btnNext = new() { Text = "▶", Width = 32, Height=32 };
        private readonly ComboBox cbSource = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        private readonly ComboBox cbPred = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        private readonly CheckBox chkMismatch = new() { Text = "Mismatches only", AutoSize = true };
        private readonly TextBox txtSearch = new() { Width = 160, PlaceholderText = "file / path / verdict" };
        private readonly Button btnRefresh = new() { Text = "⟳ Refresh", AutoSize = true };
        private readonly Button btnOpenFolder = new() { Text = "📂 Open folder", AutoSize = true };
        private readonly Button btnSend = new() { Text = "➕ Send selected to main grid", AutoSize = true };
        private readonly Label lblSummary = new();
        private readonly DataGridView grid = new();
        private readonly PictureBox pic = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private readonly Label lblImgInfo = new();
        private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
        private readonly SplitContainer split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        private readonly ComboBox cbLogKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
        private readonly TextBox txtLogFilter = new() { Width = 220, PlaceholderText = "search in log text" };
        private readonly Label lblLogInfo = new() { AutoSize = true, Margin = new Padding(8, 8, 0, 0) };
        private readonly TextBox txtLog = new()
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Both,
            Font = new Font("Consolas", 9f)
        };

        public LogViewerForm(Action<List<Form1.ImageResult>>? sendToMainGrid = null)
        {
            _sendToMain = sendToMainGrid;

            Text = "Log Viewer - saved predictions by date";
            Width = 1350;
            Height = 820;
            StartPosition = FormStartPosition.CenterParent;

            BuildUi();

            _loading = true;
            cbPred.Items.AddRange(new object[] { "All", "OK", "NG", "Review" });
            cbPred.SelectedIndex = 0;
            cbLogKind.Items.AddRange(new object[]
                { "All logs", "Mismatch log (monitor.log)", "Diagnostics (monitor.diag.log)" });
            cbLogKind.SelectedIndex = 0;
            dtp.Value = DateTime.Today;
            _loading = false;

            LoadSources();
            WireEvents();
            LoadDay();
            FormSkin.Apply(this, "Log Viewer", "Saved predictions by date");
        }

        // ─────────────────────────────────────────────────────────────
        //  UI
        // ─────────────────────────────────────────────────────────────
        private static Label L(string text) =>
            new() { Text = text, AutoSize = true, Margin = new Padding(8, 8, 2, 0) };

        private void BuildUi()
        {
            // top bar
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(6),
                WrapContents = true
            };
            top.Controls.AddRange(new Control[]
            {
                L("Date:"), btnPrev, dtp, btnNext,
                L("Source:"), cbSource,
                L("Prediction:"), cbPred,
                chkMismatch,
                L("Search:"), txtSearch,
                btnRefresh, btnOpenFolder, btnSend
            });
            chkMismatch.Margin = new Padding(10, 7, 0, 0);
            btnSend.Visible = _sendToMain != null;

            // summary
            lblSummary.Dock = DockStyle.Top;
            lblSummary.Height = 60;
            lblSummary.Padding = new Padding(10, 4, 10, 4);
            lblSummary.Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold);
            lblSummary.BackColor = Color.FromArgb(240, 244, 248);

            // grid
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = true;
            grid.RowHeadersVisible = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            grid.BackgroundColor = Color.White;

            // picture + info
            lblImgInfo.Dock = DockStyle.Bottom;
            lblImgInfo.Height = 110;
            lblImgInfo.Padding = new Padding(6);

            split.Panel1.Controls.Add(grid);
            split.Panel2.Controls.Add(pic);
            split.Panel2.Controls.Add(lblImgInfo);

            var tabPred = new TabPage("Predictions");
            tabPred.Controls.Add(split);

            // logs tab
            var logTop = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(6)
            };
            logTop.Controls.AddRange(new Control[] { L("Log:"), cbLogKind, L("Find:"), txtLogFilter, lblLogInfo });

            var tabLog = new TabPage("Monitor logs");
            tabLog.Controls.Add(txtLog);
            tabLog.Controls.Add(logTop);

            tabs.TabPages.Add(tabPred);
            tabs.TabPages.Add(tabLog);

            // order matters for docking: fill first, then the bars
            Controls.Add(tabs);
            Controls.Add(lblSummary);
            Controls.Add(top);

            Shown += (_, _) =>
            {
                try { split.SplitterDistance = Math.Max(300, split.Width - 430); } catch { }
            };
        }

        private void WireEvents()
        {
            dtp.ValueChanged += (_, _) => LoadDay();
            btnPrev.Click += (_, _) => dtp.Value = dtp.Value.AddDays(-1);
            btnNext.Click += (_, _) => dtp.Value = dtp.Value.AddDays(1);
            cbSource.SelectedIndexChanged += (_, _) => LoadDay();
            cbPred.SelectedIndexChanged += (_, _) => ApplyFilters();
            chkMismatch.CheckedChanged += (_, _) => ApplyFilters();
            txtSearch.TextChanged += (_, _) => ApplyFilters();
            btnRefresh.Click += (_, _) => { LoadSources(); LoadDay(); };
            btnOpenFolder.Click += (_, _) => OpenHistoryFolder();
            btnSend.Click += (_, _) => SendSelected();

            grid.SelectionChanged += (_, _) => ShowSelected();
            grid.CellFormatting += Grid_CellFormatting;

            cbLogKind.SelectedIndexChanged += (_, _) => ApplyLogFilter();
            txtLogFilter.TextChanged += (_, _) => ApplyLogFilter();
        }

        // ─────────────────────────────────────────────────────────────
        //  Loading
        // ─────────────────────────────────────────────────────────────
        private void LoadSources()
        {
            _loading = true;
            string? prev = cbSource.SelectedItem?.ToString();
            cbSource.Items.Clear();
            cbSource.Items.Add("All sources");
            if (Directory.Exists(_historyRoot))
                foreach (var d in Directory.GetDirectories(_historyRoot).OrderBy(x => x))
                    cbSource.Items.Add(Path.GetFileName(d));
            int idx = prev != null ? cbSource.Items.IndexOf(prev) : -1;
            cbSource.SelectedIndex = idx >= 0 ? idx : 0;
            _loading = false;
        }

        private List<string> SelectedSourceDirs()
        {
            if (!Directory.Exists(_historyRoot)) return new List<string>();
            if (cbSource.SelectedIndex <= 0) return Directory.GetDirectories(_historyRoot).ToList();
            return new List<string> { Path.Combine(_historyRoot, cbSource.SelectedItem!.ToString()!) };
        }

        private string CurrentDay => dtp.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private void LoadDay()
        {
            if (_loading) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                _rows.Clear();
                var errors = new List<string>();

                foreach (var dir in SelectedSourceDirs())
                {
                    string file = Path.Combine(dir, CurrentDay + ".csv");
                    if (!File.Exists(file)) continue;
                    try { _rows.AddRange(ReadPredictionFile(file, Path.GetFileName(dir))); }
                    catch (Exception ex) { errors.Add(Path.GetFileName(dir) + ": " + ex.Message); }
                }

                UpdateSummary(errors);
                ApplyFilters();
                LoadLogs();
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private static List<LogRow> ReadPredictionFile(string file, string fallbackSource)
        {
            string text;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                text = sr.ReadToEnd();

            var table = ParseCsv(text);
            var result = new List<LogRow>();
            if (table.Count == 0) return result;

            var head = table[0];
            int Col(string n) => head.FindIndex(h => h.Trim().Equals(n, StringComparison.OrdinalIgnoreCase));
            int iTime = Col("Timestamp"), iSrc = Col("Source"), iFile = Col("FileName"),
                iPath = Col("ImagePath"), iAct = Col("ActualLabel"), iPred = Col("PredictedLabel"),
                iConf = Col("Confidence"), iVer = Col("Verdict"), iExp = Col("Explanation"),
                iMs = Col("ProcessingTimeMs");
            if (iTime < 0 || iPred < 0) return result;

            static string Get(List<string> r, int i) => i >= 0 && i < r.Count ? r[i] : "";

            for (int n = 1; n < table.Count; n++)
            {
                var r = table[n];
                if (r.Count <= Math.Max(iTime, iPred)) continue;      // half-written last line

                var row = new LogRow
                {
                    Source = Get(r, iSrc).Length > 0 ? Get(r, iSrc) : fallbackSource,
                    FileName = Get(r, iFile),
                    ImagePath = Get(r, iPath),
                    Actual = Get(r, iAct),
                    Predicted = Get(r, iPred),
                    Verdict = Get(r, iVer),
                    Explanation = Get(r, iExp)
                };

                string ts = Get(r, iTime);
                if (!DateTime.TryParseExact(ts, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture,
                                            DateTimeStyles.None, out row.Time) &&
                    !DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.None, out row.Time))
                    continue;

                float.TryParse(Get(r, iConf), NumberStyles.Float, CultureInfo.InvariantCulture, out row.Confidence);
                long.TryParse(Get(r, iMs), NumberStyles.Integer, CultureInfo.InvariantCulture, out row.Ms);
                result.Add(row);
            }
            return result;
        }

        // Proper CSV parser (quoted fields, doubled quotes, commas and line breaks inside quotes)
        private static List<List<string>> ParseCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"') inQuotes = true;
                else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); }
                else if (c == '\r') { }
                else if (c == '\n')
                {
                    row.Add(sb.ToString()); sb.Clear();
                    if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                    row = new List<string>();
                }
                else sb.Append(c);
            }

            if (sb.Length > 0 || row.Count > 0)
            {
                row.Add(sb.ToString());
                rows.Add(row);
            }
            return rows;
        }

        // ─────────────────────────────────────────────────────────────
        //  Summary line
        // ─────────────────────────────────────────────────────────────
        private void UpdateSummary(List<string> errors)
        {
            int ok = _rows.Count(r => r.Predicted.Equals("OK", StringComparison.OrdinalIgnoreCase));
            int ng = _rows.Count(r => r.Predicted.Equals("NG", StringComparison.OrdinalIgnoreCase));
            int rev = _rows.Count(r => r.IsReview);
            int fa = _rows.Count(r => r.IsFalseAlarm);
            int cm = _rows.Count(r => r.IsCriticalMiss);

            string line1 = $"📅 {CurrentDay}   Source: {cbSource.Text}   |   Images: {_rows.Count}   " +
                           $"✅ OK: {ok}   🔴 NG: {ng}   🟠 Review: {rev}   🟡 False alarms: {fa}   🔴 Critical misses: {cm}";

            string line2;
            if (_rows.Count == 0)
            {
                var dates = AvailableDates();
                line2 = dates.Count == 0
                    ? "No saved prediction logs found yet (PredictionHistory folder is empty or missing)."
                    : "No saved predictions for this date. Dates with logs: " + string.Join(", ", dates.Take(7));
            }
            else
            {
                line2 = ReadDailyCounters();
            }

            if (errors.Count > 0) line2 += "   ⚠️ Could not read: " + string.Join("; ", errors);
            lblSummary.Text = line1 + "\r\n" + line2;
        }

        private List<string> AvailableDates()
        {
            var set = new HashSet<string>();
            foreach (var dir in SelectedSourceDirs())
                foreach (var f in Directory.GetFiles(dir, "*.csv"))
                {
                    string n = Path.GetFileNameWithoutExtension(f);
                    if (DateTime.TryParseExact(n, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        set.Add(n);
                }
            return set.OrderByDescending(x => x).ToList();
        }

        private string ReadDailyCounters()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "DailyInspectionSummary.csv");
                if (!File.Exists(path)) return "";

                string src = cbSource.SelectedIndex > 0 ? cbSource.SelectedItem!.ToString()! : "";
                var parts = new List<string>();

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    var c = line.Split(',');
                    if (c.Length < 5 || c[0].Trim() != CurrentDay) continue;
                    string name = c.Length >= 6 ? c[5].Trim() : "";
                    if (src.Length > 0 && !name.Equals(src, StringComparison.OrdinalIgnoreCase)) continue;
                    parts.Add($"[{(name.Length > 0 ? name : "-")}] checked {c[3]}, correct {c[4]}, false alarms {c[1]}, critical misses {c[2]}");
                }
                return parts.Count == 0 ? "" : "Daily counters: " + string.Join("   |   ", parts);
            }
            catch { return ""; }
        }

        // ─────────────────────────────────────────────────────────────
        //  Grid
        // ─────────────────────────────────────────────────────────────
        private void ApplyFilters()
        {
            if (_loading) return;

            string pred = cbPred.SelectedItem?.ToString() ?? "All";
            string q = txtSearch.Text.Trim();

            _view = _rows.Where(r =>
                    (pred == "All" || r.Predicted.Equals(pred, StringComparison.OrdinalIgnoreCase)) &&
                    (!chkMismatch.Checked || !r.IsGood) &&
                    (q.Length == 0 ||
                     r.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     r.ImagePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     r.Verdict.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(r => r.Time)
                .ToList();

            var t = new DataTable();
            t.Columns.Add("Time", typeof(DateTime));
            t.Columns.Add("Source", typeof(string));
            t.Columns.Add("FileName", typeof(string));
            t.Columns.Add("Folder", typeof(string));
            t.Columns.Add("Prediction", typeof(string));
            t.Columns.Add("Confidence", typeof(double));
            t.Columns.Add("Verdict", typeof(string));
            t.Columns.Add("Why", typeof(string));
            t.Columns.Add("ImagePath", typeof(string));
            t.Columns.Add("ms", typeof(long));
            t.Columns.Add("Idx", typeof(int));

            for (int i = 0; i < _view.Count; i++)
            {
                var r = _view[i];
                t.Rows.Add(r.Time, r.Source, r.FileName, r.Actual, r.Predicted,
                           (double)r.Confidence, r.Verdict, r.Explanation, r.ImagePath, r.Ms, i);
            }

            grid.DataSource = t;

            if (grid.Columns.Count > 0)
            {
                grid.Columns["Idx"]!.Visible = false;
                grid.Columns["Time"]!.DefaultCellStyle.Format = "HH:mm:ss";
                grid.Columns["Confidence"]!.DefaultCellStyle.Format = "P1";
                SetWidth("Time", 75); SetWidth("Source", 90); SetWidth("FileName", 210);
                SetWidth("Folder", 60); SetWidth("Prediction", 80); SetWidth("Confidence", 80);
                SetWidth("Verdict", 150); SetWidth("Why", 420); SetWidth("ImagePath", 320); SetWidth("ms", 55);
            }

            ShowSelected();
        }

        private void SetWidth(string col, int w)
        {
            var c = grid.Columns[col];
            if (c != null) c.Width = w;
        }

        private void Grid_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
            var r = RowAt(grid.Rows[e.RowIndex]);
            if (r == null) return;

            if (r.IsCriticalMiss) e.CellStyle.BackColor = Color.FromArgb(255, 235, 238);
            else if (r.IsFalseAlarm) e.CellStyle.BackColor = Color.FromArgb(255, 248, 220);
            else if (r.IsReview) e.CellStyle.BackColor = Color.FromArgb(255, 243, 224);
        }

        private LogRow? RowAt(DataGridViewRow gridRow)
        {
            if (!grid.Columns.Contains("Idx")) return null;
            if (gridRow.Cells["Idx"].Value is int i && i >= 0 && i < _view.Count) return _view[i];
            return null;
        }

        // ─────────────────────────────────────────────────────────────
        //  Picture + info for the selected row
        // ─────────────────────────────────────────────────────────────
        private void ShowSelected()
        {
            pic.Image?.Dispose();
            pic.Image = null;

            var r = grid.CurrentRow != null ? RowAt(grid.CurrentRow) : null;
            if (r == null) { lblImgInfo.Text = ""; return; }

            lblImgInfo.Text =
                $"{r.FileName}\r\n" +
                $"{r.Time:yyyy-MM-dd HH:mm:ss}  |  folder: {r.Actual}  |  model: {r.Predicted} ({r.Confidence:P1})\r\n" +
                $"{r.Verdict}\r\n{r.Explanation}";

            if (!File.Exists(r.ImagePath))
            {
                lblImgInfo.Text += "\r\n(image file not found - it may have been moved or deleted)";
                return;
            }

            try
            {
                using var fs = new FileStream(r.ImagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var img = Image.FromStream(fs);
                pic.Image = new Bitmap(img);
            }
            catch (Exception ex)
            {
                lblImgInfo.Text += "\r\n(cannot open image: " + ex.Message + ")";
            }
        }

        // ─────────────────────────────────────────────────────────────
        //  Send rows back to the main grid (so Save Correction works on old results)
        // ─────────────────────────────────────────────────────────────
        private void SendSelected()
        {
            if (_sendToMain == null) return;

            var list = new List<Form1.ImageResult>();
            foreach (DataGridViewRow gr in grid.SelectedRows)
            {
                var r = RowAt(gr);
                if (r == null) continue;

                list.Add(new Form1.ImageResult
                {
                    FileName = r.FileName,
                    ImagePath = r.ImagePath,
                    Subfolder = r.Actual.Length > 0 ? r.Actual : "(one folder)",
                    PredictedLabel = r.Predicted,
                    CorrectedLabel = r.Predicted,
                    Confidence = r.Confidence,
                    Verdict = r.Verdict,
                    Why = $"[{r.Source}] {r.Explanation}",
                    ScannedAt = r.Time
                });
            }

            if (list.Count == 0)
            {
                MessageBox.Show("Select one or more rows first.", "Log Viewer",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _sendToMain(list);
        }

        // ─────────────────────────────────────────────────────────────
        //  Text logs
        // ─────────────────────────────────────────────────────────────
        private static IEnumerable<string> ReadLinesShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            string? line;
            while ((line = sr.ReadLine()) != null) yield return line;
        }

        private void LoadLogs()
        {
            _logLines.Clear();
            string day = CurrentDay;

            var files = new (string Name, bool Diag)[]
            {
                ("monitor.log", false), ("monitor.old.log", false),
                ("monitor.diag.log", true), ("monitor.diag.old.log", true)
            };

            foreach (var (name, diag) in files)
            {
                string path = Path.Combine(AppContext.BaseDirectory, name);
                if (!File.Exists(path)) continue;
                try
                {
                    foreach (var line in ReadLinesShared(path))
                        if (line.StartsWith(day, StringComparison.Ordinal))
                            _logLines.Add((diag, line));
                }
                catch { /* a log that is busy or unreadable is skipped */ }
            }

            var sorted = _logLines.OrderBy(x => x.Line, StringComparer.Ordinal).ToList();
            _logLines.Clear();
            _logLines.AddRange(sorted);

            ApplyLogFilter();
        }

        private void ApplyLogFilter()
        {
            if (_loading) return;

            string src = cbSource.SelectedIndex > 0 ? cbSource.SelectedItem!.ToString()! : "";
            string q = txtLogFilter.Text.Trim();
            int kind = cbLogKind.SelectedIndex;           // 0 all, 1 monitor.log, 2 diag

            var lines = _logLines.Where(x =>
                    (kind == 0 || (kind == 1 && !x.Diag) || (kind == 2 && x.Diag)) &&
                    (src.Length == 0 || x.Line.Contains("[" + src + "]", StringComparison.OrdinalIgnoreCase)) &&
                    (q.Length == 0 || x.Line.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .Select(x => x.Line)
                .ToList();

            const int cap = 20000;
            int total = lines.Count;
            string note = "";
            if (total > cap)
            {
                lines = lines.Skip(total - cap).ToList();
                note = $"... showing the last {cap} of {total} lines ...\r\n";
            }

            txtLog.Text = note + string.Join("\r\n", lines);
            lblLogInfo.Text = total + " line(s)";
        }

        // ─────────────────────────────────────────────────────────────
        private void OpenHistoryFolder()
        {
            try
            {
                string dir = cbSource.SelectedIndex > 0
                    ? Path.Combine(_historyRoot, cbSource.SelectedItem!.ToString()!)
                    : _historyRoot;

                if (!Directory.Exists(dir))
                {
                    MessageBox.Show("Folder does not exist yet:\r\n" + dir, "Log Viewer",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Log Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            pic.Image?.Dispose();
            pic.Image = null;
            base.OnFormClosed(e);
        }
    }
}