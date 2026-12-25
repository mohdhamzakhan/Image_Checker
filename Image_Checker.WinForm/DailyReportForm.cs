using Image_Checker.Services;
using Image_Checker.WinForm.Styling;
using System.Diagnostics;
using System.Drawing.Imaging;

namespace Image_Checker.WinForm
{
    /// <summary>
    /// Pick a shift date and a shift (A, B, C, all shifts, calendar day) and see how many images were scanned:
    /// what the folders say (actual), what the system predicted, the confusion matrix, false alarms and
    /// critical misses, plus scans per hour.
    /// </summary>
    public class DailyReportForm : Form
    {
        private const int Outer = 16, Inner = 8, ControlHeight = 30;

        private static readonly Color Green = Color.FromArgb(46, 125, 50);
        private static readonly Color Red = Color.FromArgb(198, 40, 40);
        private static readonly Color Amber = Color.FromArgb(239, 150, 20);
        private static readonly Color Blue = Color.FromArgb(0, 120, 215);
        private static readonly Color Teal = Color.FromArgb(0, 137, 123);
        private static readonly Color Purple = Color.FromArgb(142, 68, 173);
        private static readonly Color Grey = Color.FromArgb(110, 110, 110);
        private static readonly Color[] Palette = { Blue, Purple, Teal, Color.FromArgb(121, 85, 72), Amber, Grey };

        private readonly List<MonitorProfile> _profiles;
        private readonly string? _predictionDir;
        private CancellationTokenSource? _cts;
        private int _loadId;

        private readonly DateTimePicker dtpDay = new();
        private readonly ComboBox cmbShift = new(), cmbSource = new(), cmbProfile = new();
        private readonly TextBox txtLog = new();
        private readonly Panel pnlMonitor = new(), pnlLog = new();
        private readonly Label lblTitle = new(), lblStatus = new(), lblHint = new();
        private readonly Label lblTotal = new(), lblOk = new(), lblNg = new(), lblOther = new(), lblExtra = new();
        private readonly Label lblPredTotal = new(), lblPredOk = new(), lblPredNg = new(), lblFalse = new(), lblMiss = new();
        private readonly Label capExtra = new();
        private readonly ProgressBar progress = new();
        private readonly CheckBox chkRescan = new() { Text = "Re-scan folders", AutoSize = true };
        private readonly PieChartControl pieActual = new(), piePredicted = new(), pieSecond = new();
        private readonly ConfusionMatrixControl matrix = new();
        private readonly StackedBarChartControl barHours = new();
        private TableLayoutPanel _report = null!;
        private Button btnShow = null!, btnBrowse = null!, btnSave = null!, btnClose = null!;

        /// <param name="inspectionLogPath">Optional inspection_log.csv of the inspection app.</param>
        /// <param name="predictionLogDir">Folder with the saved predictions. Default: PredictionHistory next to the program.</param>
        public DailyReportForm(IEnumerable<MonitorProfile> profiles, string? inspectionLogPath = null,
                               string? predictionLogDir = null)
        {
            _profiles = profiles?.ToList() ?? new List<MonitorProfile>();
            _predictionDir = predictionLogDir ?? Path.Combine(AppContext.BaseDirectory, "PredictionHistory");

            Text = "Daily scan report";
            Font = new Font("Segoe UI", 9f);
            MinimumSize = new Size(1000, 640);
            Size = new Size(1300, 880);
            StartPosition = FormStartPosition.CenterParent;

            BuildLayout();

            cmbProfile.Items.Add("All sources");
            foreach (var p in _profiles) cmbProfile.Items.Add(p.Name);
            cmbProfile.SelectedIndex = 0;

            if (!string.IsNullOrWhiteSpace(inspectionLogPath)) txtLog.Text = inspectionLogPath;
            cmbSource.SelectedIndex = (_profiles.Count == 0 && txtLog.Text.Length > 0) ? 1 : 0;

            Shown += async (_, _) => { if (_profiles.Count > 0 || File.Exists(txtLog.Text)) await ShowDayAsync(); };
            FormClosing += (_, _) => _cts?.Cancel();
            FormSkin.Apply(this, "Daily Report", "Images checked per shift");
        }

        // ══════════════════════════════════════════════════════════════
        //  LAYOUT
        // ══════════════════════════════════════════════════════════════

        private void BuildLayout()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(Outer)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildReport(), 0, 1);
            root.Controls.Add(BuildFooter(), 0, 2);
            Controls.Add(root);
        }

        private Control BuildHeader()
        {
            var grp = new GroupBox
            {
                Text = "1. Choose the shift and the data",
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(Inner),
                Margin = new Padding(0, 0, 0, Inner)
            };

            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 6, RowCount = 3 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            dtpDay.Format = DateTimePickerFormat.Long;
            dtpDay.MaxDate = DateTime.Today;
            dtpDay.Value = Shifts.ProductionDate(DateTime.Now);
            dtpDay.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            dtpDay.Margin = new Padding(0, 0, Inner * 2, Inner);

            cmbShift.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbShift.Items.AddRange(new object[]
            {
                "All shifts (06:00 - 06:00)",
                "Shift A (06:00 - 14:30)",
                "Shift B (14:30 - 23:00)",
                "Shift C (23:00 - 06:00)",
                "Calendar day (00:00 - 24:00)"
            });
            cmbShift.SelectedIndex = 0;   // order matches the ShiftKind enum
            cmbShift.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            cmbShift.Margin = new Padding(0, 0, Inner, Inner);

            cmbSource.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbSource.Items.AddRange(new object[]
            {
                "Monitored date folders (OK / NG folders)",
                "Inspection log (inspection_log.csv)"
            });
            cmbSource.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            cmbSource.Margin = new Padding(0, 0, Inner * 2, Inner);
            cmbSource.SelectedIndexChanged += (_, _) =>
            {
                pnlMonitor.Visible = cmbSource.SelectedIndex == 0;
                pnlLog.Visible = cmbSource.SelectedIndex == 1;
            };

            lblHint.AutoSize = true;
            lblHint.ForeColor = Grey;
            lblHint.Anchor = AnchorStyles.Left;
            lblHint.Text = "A shift belongs to the date it starts on: Shift C of 26 Nov = 26 Nov 23:00 to 27 Nov 06:00.";

            btnShow = MakeButton("Show report", 130, async (_, _) => await ShowDayAsync(), true);
            btnShow.Margin = new Padding(Inner, 0, 0, Inner);

            // ignore the saved results of earlier reports and read the folders / logs again
            chkRescan.Anchor = AnchorStyles.Right;
            chkRescan.Margin = new Padding(0, 0, Inner, Inner);
            new ToolTip().SetToolTip(chkRescan,
                "Finished days are remembered so the next report is quick.\nTick this if images were added to an old day later.");

            t.Controls.Add(HeaderLabel("Shift date"), 0, 0);
            t.Controls.Add(dtpDay, 1, 0);
            t.Controls.Add(HeaderLabel("Shift"), 2, 0);
            t.Controls.Add(cmbShift, 3, 0);
            t.Controls.Add(chkRescan, 4, 0);
            t.Controls.Add(btnShow, 5, 0);
            t.Controls.Add(HeaderLabel("Data"), 0, 1);
            t.Controls.Add(cmbSource, 1, 1);
            t.Controls.Add(lblHint, 2, 1);
            t.SetColumnSpan(lblHint, 4);

            // mode specific row: only one of the two panels is visible
            var pnlMode = new Panel { Dock = DockStyle.Fill, AutoSize = true };

            var tm = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            tm.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tm.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            cmbProfile.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbProfile.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            tm.Controls.Add(HeaderLabel("Source"), 0, 0);
            tm.Controls.Add(cmbProfile, 1, 0);
            pnlMonitor.Dock = DockStyle.Top;
            pnlMonitor.AutoSize = true;
            pnlMonitor.Controls.Add(tm);

            var tl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1 };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtLog.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            btnBrowse = MakeButton("Browse...", 100, (_, _) => BrowseLog());
            tl.Controls.Add(HeaderLabel("Log file"), 0, 0);
            tl.Controls.Add(txtLog, 1, 0);
            tl.Controls.Add(btnBrowse, 2, 0);
            pnlLog.Dock = DockStyle.Top;
            pnlLog.AutoSize = true;
            pnlLog.Visible = false;
            pnlLog.Controls.Add(tl);

            pnlMode.Controls.Add(pnlLog);
            pnlMode.Controls.Add(pnlMonitor);
            t.Controls.Add(pnlMode, 0, 2);
            t.SetColumnSpan(pnlMode, 6);

            grp.Controls.Add(t);
            return grp;
        }

        /// <summary>
        /// Title, two rows of figure cards (actual / predicted) and the charts. The panel scrolls on small screens,
        /// and "Save picture" captures all of it.
        /// </summary>
        private Control BuildReport()
        {
            _report = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                BackColor = Color.White,
                Padding = new Padding(Inner)
            };
            _report.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // title
            _report.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // heading actual
            _report.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // cards actual
            _report.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // heading predicted
            _report.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // cards predicted
            _report.RowStyles.Add(new RowStyle(SizeType.Percent, 100));      // charts

            lblTitle.AutoSize = true;
            lblTitle.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            lblTitle.Margin = new Padding(0, 0, 0, Inner);
            lblTitle.Text = "Daily scan report";

            var cardsActual = CardRow();
            cardsActual.Controls.Add(Card(lblTotal, new Label(), "Scanned (images in the folders)", Blue), 0, 0);
            cardsActual.Controls.Add(Card(lblOk, new Label(), "Actual OK", Green), 1, 0);
            cardsActual.Controls.Add(Card(lblNg, new Label(), "Actual NG", Red), 2, 0);
            cardsActual.Controls.Add(Card(lblOther, new Label(), "Other folders", Amber), 3, 0);
            cardsActual.Controls.Add(Card(lblExtra, capExtra, "-", Grey), 4, 0);

            var cardsPred = CardRow();
            cardsPred.Controls.Add(Card(lblPredTotal, new Label(), "Checked by the system", Blue), 0, 0);
            cardsPred.Controls.Add(Card(lblPredOk, new Label(), "Predicted OK", Green), 1, 0);
            cardsPred.Controls.Add(Card(lblPredNg, new Label(), "Predicted NG", Red), 2, 0);
            cardsPred.Controls.Add(Card(lblFalse, new Label(), "False alarms (actual OK, predicted NG)", Amber), 3, 0);
            cardsPred.Controls.Add(Card(lblMiss, new Label(), "Critical misses (actual NG, predicted OK)", Red), 4, 0);

            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
            charts.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            charts.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            foreach (Control c in new Control[] { pieActual, piePredicted, matrix, barHours, pieSecond })
            {
                c.Dock = DockStyle.Fill;
                c.Margin = new Padding(0, 0, Inner, Inner);
            }
            charts.Controls.Add(pieActual, 0, 0);
            charts.Controls.Add(piePredicted, 1, 0);
            charts.Controls.Add(matrix, 2, 0);
            charts.Controls.Add(barHours, 0, 1);
            charts.SetColumnSpan(barHours, 2);
            charts.Controls.Add(pieSecond, 2, 1);

            _report.Controls.Add(lblTitle, 0, 0);
            _report.Controls.Add(SectionLabel("ACTUAL  -  what the OK / NG folders say"), 0, 1);
            _report.Controls.Add(cardsActual, 0, 2);
            _report.Controls.Add(SectionLabel("SYSTEM  -  what the model predicted (from the prediction log)"), 0, 3);
            _report.Controls.Add(cardsPred, 0, 4);
            _report.Controls.Add(charts, 0, 5);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(1000, 780) };
            scroll.Controls.Add(_report);
            return scroll;
        }

        private static TableLayoutPanel CardRow()
        {
            var cards = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = false, ColumnCount = 5, RowCount = 1 };
            for (int i = 0; i < 5; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            return cards;
        }

        private static Label SectionLabel(string text) => new()
        {
            Text = text,
            AutoSize = true,
            ForeColor = Grey,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, Inner, 0, 4)
        };

        private Control BuildFooter()
        {
            var t = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, Inner, 0, 0)
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.ForeColor = Grey;
            lblStatus.Text = "Choose a shift and press Show report.";

            progress.Dock = DockStyle.Fill;
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            progress.Margin = new Padding(Inner, 8, Inner, 8);
            progress.Visible = false;

            var flow = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            btnClose = MakeButton("Close", 90, (_, _) => Close());
            btnSave = MakeButton("Save picture...", 130, (_, _) => SavePicture());
            flow.Controls.Add(btnClose);
            flow.Controls.Add(btnSave);

            t.Controls.Add(lblStatus, 0, 0);
            t.Controls.Add(progress, 1, 0);
            t.Controls.Add(flow, 2, 0);
            return t;
        }

        private static Label HeaderLabel(string text) => new()
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, Inner, Inner)
        };

        private static Button MakeButton(string text, int width, EventHandler click, bool accent = false)
        {
            var b = new Button
            {
                Text = text,
                Size = new Size(width, ControlHeight),
                Margin = new Padding(Inner, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackColor = accent ? Blue : SystemColors.Control,
                ForeColor = accent ? Color.White : SystemColors.ControlText
            };
            b.FlatAppearance.BorderColor = accent ? Blue : SystemColors.ControlDark;
            b.Click += click;
            return b;
        }

        private static Panel Card(Label value, Label caption, string captionText, Color accent)
        {
            var p = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 66,
                BackColor = Color.FromArgb(244, 247, 250),
                Margin = new Padding(0, 0, Inner, Inner),
                Padding = new Padding(10, 6, 10, 6)
            };
            value.AutoSize = true;
            value.Dock = DockStyle.Top;
            value.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
            value.ForeColor = accent;
            value.Text = "-";
            caption.AutoSize = true;
            caption.Dock = DockStyle.Bottom;
            caption.Font = new Font("Segoe UI", 8.5f);
            caption.ForeColor = Color.DimGray;
            caption.Text = captionText;
            p.Controls.Add(value);
            p.Controls.Add(caption);
            return p;
        }

        // ══════════════════════════════════════════════════════════════
        //  ACTIONS
        // ══════════════════════════════════════════════════════════════

        private void BrowseLog()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Select inspection_log.csv",
                Filter = "Inspection log (*.csv)|*.csv|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == DialogResult.OK) txtLog.Text = dlg.FileName;
        }

        private List<MonitorProfile> SelectedProfiles()
        {
            int i = cmbProfile.SelectedIndex;
            if (i <= 0) return _profiles.Where(p => p.Enabled).ToList();
            return i - 1 < _profiles.Count ? new List<MonitorProfile> { _profiles[i - 1] } : new List<MonitorProfile>();
        }

        private async Task ShowDayAsync()
        {
            DateTime day = dtpDay.Value.Date;
            bool folders = cmbSource.SelectedIndex == 0;
            string logPath = txtLog.Text.Trim();
            var profiles = SelectedProfiles();
            var kind = (ShiftKind)Math.Max(0, cmbShift.SelectedIndex);
            var (start, end, title) = Shifts.Window(day, kind);
            bool splitByShift = kind == ShiftKind.All || kind == ShiftKind.CalendarDay;
            var sourceNames = new HashSet<string>(profiles.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            bool rescan = chkRescan.Checked;

            if (folders && profiles.Count == 0)
            {
                Warn("No monitored sources are saved yet.\n\nAdd them in Monitor Folders first, " +
                     "or switch the data to the inspection log.");
                return;
            }
            if (!folders && !File.Exists(logPath))
            {
                Warn("Select the inspection_log.csv file (in the product's Results folder).");
                return;
            }

            _cts?.Cancel();                    // a newer request replaces a running one
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            int id = ++_loadId;
            var total = Stopwatch.StartNew();

            progress.Visible = true;
            lblStatus.ForeColor = Grey;
            lblStatus.Text = "Step 1 of 3: counting the images in the date folders ...";
            lblTitle.Text = $"Loading {title}, {day:dd MMM yyyy} ...";

            // all status texts go through here: safe from the worker threads, ignored when a newer request runs
            void Post(string text)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (id == _loadId) lblStatus.Text = text;
                    }));
                }
                catch { /* window closed */ }
            }
            void Report(int n) => Post($"Step 1 of 3: counting the images in the date folders ... {n:N0} found so far");

            try
            {
                DayStats stats = await Task.Run(() =>
                {
                    if (!folders) return DailyStatsReader.FromInspectionLog(logPath, start, end, title);

                    var sw = Stopwatch.StartNew();
                    var scans = new List<DayScan>();
                    for (var d = start.Date; d < end && d <= DateTime.Today; d = d.AddDays(1))
                        scans.Add(DailyStatsReader.ScanDay(profiles, d, Report, ct, rescan));
                    var built = DailyStatsReader.Build(scans, start, end, title, splitByShift);
                    built.FoldersSeconds = sw.Elapsed.TotalSeconds;

                    Post("Step 2 of 3: reading the prediction logs ...");
                    sw.Restart();
                    built.Prediction = DailyStatsReader.ReadPredictions(_predictionDir, sourceNames, start, end, ct, rescan);
                    built.PredictionSeconds = sw.Elapsed.TotalSeconds;
                    return built;
                }, ct);

                if (id != _loadId) return;     // a newer request is already running
                stats.TotalSeconds = total.Elapsed.TotalSeconds;
                lblStatus.Text = "Step 3 of 3: drawing the report ...";
                Render(stats, folders);        // writes the final status line, including how long it took
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (id == _loadId)
                {
                    lblStatus.ForeColor = Red;
                    lblStatus.Text = "Could not build the report: " + ex.GetBaseException().Message;
                }
            }
            finally
            {
                if (id == _loadId) progress.Visible = false;
            }
        }

        private void Render(DayStats s, bool folders)
        {
            int total = s.Total, ok = s.Count("OK"), ng = s.Count("NG");

            lblTitle.Text = $"{s.WindowTitle}   |   {s.Start:ddd dd MMM yyyy HH:mm}  to  {s.End:ddd dd MMM yyyy HH:mm}" +
                            (folders ? "   (date folders)" : "   (inspection log)");
            lblTotal.Text = total.ToString("N0");
            lblOk.Text = Describe(ok, total);
            lblNg.Text = Describe(ng, total);
            lblOther.Text = s.Other.ToString("N0");

            // everything in one folder: there is no actual label, so only the system's answers can be counted
            bool noActual = folders && total > 0 && s.Count("OK") == 0 && s.Count("NG") == 0
                            && s.Count("(not classified)") == total;
            if (noActual) { lblOk.Text = "n/a"; lblNg.Text = "n/a"; lblOther.Text = "-"; }
            pieActual.EmptyText = noActual
                ? "The images are not sorted into OK / NG folders,\nso there is no actual label."
                : "No data for this day";
            if (folders)
            {
                capExtra.Text = s.SecondaryTitle.Contains("shift") ? "Shifts with scans" : "Active sources";
                lblExtra.Text = s.Secondary.Count.ToString();
            }
            else
            {
                capExtra.Text = "Parts finished / overrides";
                lblExtra.Text = $"{s.Secondary.Values.Sum()} / {s.Overrides}";
            }

            int palette = 0;
            Color Pick(string name)
            {
                if (name.Equals("OK", StringComparison.OrdinalIgnoreCase) ||
                    (name.StartsWith("Passed", StringComparison.OrdinalIgnoreCase) && !name.Contains("override")))
                    return Green;
                if (name.Equals("NG", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Rejected", StringComparison.OrdinalIgnoreCase))
                    return Red;
                if (name.Equals("CHECK", StringComparison.OrdinalIgnoreCase) || name.Contains("override")) return Amber;
                if (name.Equals("ERROR", StringComparison.OrdinalIgnoreCase)) return Grey;
                if (name.StartsWith("Shift ", StringComparison.OrdinalIgnoreCase))
                    return name.EndsWith("A") ? Blue : name.EndsWith("B") ? Teal : Purple;
                return Palette[palette++ % Palette.Length];
            }

            int Rank(string name) => name.Equals("OK", StringComparison.OrdinalIgnoreCase) ? 0
                                   : name.Equals("NG", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

            pieActual.SetData(noActual ? "Actual (none)" : folders ? "Actual (folder name)" : "Scan results",
                noActual
                    ? Enumerable.Empty<Slice>()
                    : s.Results.OrderBy(kv => Rank(kv.Key)).ThenBy(kv => kv.Key)
                               .Select(kv => new Slice(kv.Key, kv.Value, Pick(kv.Key))));

            var second = s.SecondaryTitle.Contains("shift")
                ? s.Secondary.OrderBy(kv => kv.Key)
                : s.Secondary.OrderByDescending(kv => kv.Value);
            pieSecond.SetData(s.SecondaryTitle, second.Select(kv => new Slice(kv.Key, kv.Value, Pick(kv.Key))));

            barHours.SetData("Scans per hour (clock hour)", s.BucketLabels, new[]
            {
                new BarSeries("OK", Green, s.OkPerBucket),
                new BarSeries("NG", Red, s.NgPerBucket),
                new BarSeries("Other", Amber, s.OtherPerBucket)
            });

            string predictionNote = RenderPredictions(s, folders, Pick, Rank);

            lblStatus.ForeColor = Grey;
            lblStatus.Text = (total == 0 ? "No scans found in this period." : $"{total:N0} scans.") +
                             (predictionNote.Length > 0 ? "  " + predictionNote : "") +
                             (s.Note.Length > 0 ? "  " + s.Note : "") +
                             (s.TimingNote().Length > 0 ? "  " + s.TimingNote() : "");
        }

        /// <summary>Fills the "system" cards, the predicted pie and the matrix. Returns a note for the status line.</summary>
        private string RenderPredictions(DayStats s, bool folders, Func<string, Color> pick, Func<string, int> rank)
        {
            var ps = s.Prediction;
            if (!folders || ps == null || ps.AllChecked == 0)
            {
                foreach (var l in new[] { lblPredTotal, lblPredOk, lblPredNg, lblFalse, lblMiss }) l.Text = "-";
                piePredicted.SetData("Predicted (system)", Enumerable.Empty<Slice>());
                matrix.SetMessage("Actual vs predicted",
                    folders
                        ? "No prediction log for this period.\nPredictions are saved while Monitor Folder is running."
                        : "Not available for the inspection log: it has no actual labels.");
                return folders ? "No predictions were saved in this period." : "";
            }

            int all = ps.AllChecked;
            lblPredTotal.Text = all.ToString("N0");
            lblPredOk.Text = Describe(ps.PredictedTotal("OK"), all);
            lblPredNg.Text = Describe(ps.PredictedTotal("NG"), all);

            piePredicted.SetData("Predicted (system)",
                ps.PredictedTotals().OrderBy(kv => rank(kv.Key)).ThenBy(kv => kv.Key)
                  .Select(kv => new Slice(kv.Key, kv.Value, pick(kv.Key))));

            string note;
            if (ps.Total == 0)   // nothing had a folder label
            {
                lblFalse.Text = "n/a";
                lblMiss.Text = "n/a";
                matrix.SetMessage("Actual vs predicted",
                    "No actual labels in this period: the images are not sorted into OK / NG folders, " +
                    "so there is nothing to compare. The system's answers are shown on the left.");
                note = "No actual labels: only the system's answers are counted.";
            }
            else
            {
                int actualOk = ps.ActualTotal("OK"), actualNg = ps.ActualTotal("NG");
                lblFalse.Text = DescribeOf(ps.FalseAlarms, actualOk, "of OK");
                lblMiss.Text = DescribeOf(ps.CriticalMisses, actualNg, "of NG");
                double agreement = ps.Correct * 100.0 / ps.Total;
                int ngCaught = ps.Count("NG", "NG");
                double ngRecall = actualNg > 0 ? ngCaught * 100.0 / actualNg : 0;
                // agreement alone hides missed defects when almost everything is OK, so NG caught is shown with it
                matrix.SetData("Actual vs predicted",
                    $"agreement {agreement:0.##}%   |   NG caught {ngCaught:N0} of {actualNg:N0} ({ngRecall:0.#}%)",
                    ps.Classes(), ps.Count);
                note = "";
            }

            string coverage = s.Total > 0
                ? $"Prediction log covers {all:N0} of {s.Total:N0} images ({all * 100.0 / s.Total:0.#}%)."
                : "";
            return (note + " " + coverage).Trim();
        }

        private static string Describe(int count, int total) =>
            total > 0 ? $"{count:N0}  ({count * 100.0 / total:0.#}%)" : count.ToString("N0");

        private static string DescribeOf(int count, int denominator, string of) =>
            denominator > 0 ? $"{count:N0}  ({count * 100.0 / denominator:0.##}% {of})" : count.ToString("N0");

        private void SavePicture()
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Save the report as a picture",
                Filter = "PNG image (*.png)|*.png",
                FileName = $"daily_report_{dtpDay.Value:yyyyMMdd}_{ShiftFileTag()}.png"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                using var bmp = new Bitmap(_report.Width, _report.Height);
                _report.DrawToBitmap(bmp, new Rectangle(Point.Empty, _report.Size));
                bmp.Save(dlg.FileName, ImageFormat.Png);
                lblStatus.Text = "Saved: " + dlg.FileName;
            }
            catch (Exception ex)
            {
                Warn("Could not save the picture:\n\n" + ex.Message);
            }
        }

        private string ShiftFileTag() => (ShiftKind)Math.Max(0, cmbShift.SelectedIndex) switch
        {
            ShiftKind.A => "ShiftA",
            ShiftKind.B => "ShiftB",
            ShiftKind.C => "ShiftC",
            ShiftKind.CalendarDay => "CalendarDay",
            _ => "AllShifts"
        };

        private void Warn(string text) =>
            MessageBox.Show(this, text, "Daily report", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}


