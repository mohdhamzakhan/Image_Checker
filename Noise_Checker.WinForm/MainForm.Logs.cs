using System.Diagnostics;
using System.Globalization;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  HISTORY PAGE: pick a date, see every NG / Review (and saved OK) of that day,
//  select a row to see the sound picture and listen to the recorded clip
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly DateTimePicker dtpLog = new() { Format = DateTimePickerFormat.Short, Width = 130, Font = Theme.Body(10.5f) };
    private readonly Segmented segLogFilter = new() { Items = new[] { "All", "NG", "Review", "OK" }, Width = 300, Height = 40 };
    private readonly DataGridView gridLog = GridStyle.Create();
    private readonly StatTile tileLogEvents = new() { Caption = "Events logged", Accent = Theme.Info, Dock = DockStyle.Fill };
    private readonly StatTile tileLogNg = new() { Caption = "NG", Accent = Theme.Ng, Dock = DockStyle.Fill };
    private readonly StatTile tileLogReview = new() { Caption = "Review", Accent = Theme.Review, Dock = DockStyle.Fill };
    private readonly StatTile tileLogOk = new() { Caption = "OK clips saved", Accent = Theme.Ok, Dock = DockStyle.Fill };
    private readonly SpectrogramView logSpec = new() { Dock = DockStyle.Fill, EmptyText = "Select a row to see its sound picture" };
    private readonly Label lblLogClip = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Muted,
        BackColor = Theme.Surface
    };
    private readonly FlatButton btnPlayClip = new() { Text = "▶  Play clip", Dock = DockStyle.Fill };
    private bool _loadingLog;

    private Panel BuildLogPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page, Visible = false };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Page };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // toolbar
        var bar = new Card
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 12, 14, 8),
            Margin = new Padding(0, 0, 14, 12)
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Theme.Surface
        };
        var prev = new FlatButton { Text = "◀", Kind = FlatButton.Kinds.Secondary, Width = 44, Height = 40, Margin = new Padding(0, 0, 8, 0) };
        var next = new FlatButton { Text = "▶", Kind = FlatButton.Kinds.Secondary, Width = 44, Height = 40, Margin = new Padding(8, 0, 20, 0) };
        dtpLog.Margin = new Padding(0, 6, 0, 0);
        segLogFilter.Margin = new Padding(0, 0, 20, 0);
        var refresh = new FlatButton { Text = "Refresh", Kind = FlatButton.Kinds.Secondary, Width = 110, Height = 40, Margin = new Padding(0, 0, 8, 0) };
        var folder = new FlatButton { Text = "Open log folder", Kind = FlatButton.Kinds.Secondary, Width = 150, Height = 40 };
        flow.Controls.AddRange(new Control[] { prev, dtpLog, next, segLogFilter, refresh, folder });
        bar.Controls.Add(flow);
        root.Controls.Add(bar, 0, 0);

        // numbers
        var kpi = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.Page,
            Margin = new Padding(0, 0, 14, 12)
        };
        for (int i = 0; i < 4; i++) kpi.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        var tiles = new[] { tileLogEvents, tileLogNg, tileLogReview, tileLogOk };
        for (int i = 0; i < tiles.Length; i++)
        {
            tiles[i].Margin = new Padding(0, 0, i == tiles.Length - 1 ? 0 : 12, 0);
            kpi.Controls.Add(tiles[i], i, 0);
        }
        root.Controls.Add(kpi, 0, 1);

        // grid + clip preview
        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Page };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 470f));

        var events = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Events of the day",
            Hint = "double-click to listen",
            Padding = new Padding(8, 46, 8, 8),
            Margin = new Padding(0, 0, 14, 0)
        };
        GridStyle.AddColumns(gridLog,
            ("Time", "TIME", 100), ("Result", "RESULT", 120), ("Score", "NG SCORE", 130),
            ("Unusual", "UNUSUAL", 90), ("Peak", "PEAK (S)", 120), ("Mode", "MODE", 110), ("Clip", "CLIP", 520));
        events.Controls.Add(gridLog);
        main.Controls.Add(events, 0, 0);

        var clip = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Selected clip",
            Padding = new Padding(10, 46, 10, 12),
            Margin = new Padding(0)
        };
        var c = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Surface };
        c.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        c.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
        c.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        c.Controls.Add(logSpec, 0, 0);
        lblLogClip.Padding = new Padding(8, 6, 8, 0);
        c.Controls.Add(lblLogClip, 0, 1);
        btnPlayClip.Margin = new Padding(8, 6, 8, 0);
        c.Controls.Add(btnPlayClip, 0, 2);
        clip.Controls.Add(c);
        main.Controls.Add(clip, 1, 0);

        root.Controls.Add(main, 0, 2);

        // wiring
        prev.Click += (_, _) => dtpLog.Value = dtpLog.Value.AddDays(-1);
        next.Click += (_, _) => dtpLog.Value = dtpLog.Value.AddDays(1);
        dtpLog.ValueChanged += (_, _) => LoadLog();
        segLogFilter.SelectedIndexChanged += (_, _) => LoadLog();
        refresh.Click += (_, _) => LoadLog();
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + LogDir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Logs"); }
        };
        gridLog.SelectionChanged += (_, _) => { if (!_loadingLog) ShowLogClip(); };
        gridLog.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) PlayWav(gridLog.Rows[e.RowIndex].Tag as string);
        };
        btnPlayClip.Click += (_, _) =>
        {
            if (gridLog.CurrentRow != null) PlayWav(gridLog.CurrentRow.Tag as string);
        };

        page.Controls.Add(root);
        return page;
    }

    private void LoadLog()
    {
        string day = dtpLog.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path = Path.Combine(LogDir, day + ".csv");
        string filter = segLogFilter.SelectedIndex switch { 1 => "NG", 2 => "REVIEW", 3 => "OK", _ => "All" };
        int total = 0, ng = 0, rev = 0, ok = 0;

        _loadingLog = true;
        gridLog.SuspendLayout();
        gridLog.Rows.Clear();
        try
        {
            if (File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                sr.ReadLine();                                   // header
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    var c = line.Split(',', 7);
                    if (c.Length < 7 || c[0].Length < 19) continue;

                    string res = c[1];
                    total++;
                    if (res == "NG") ng++;
                    else if (res == "REVIEW") rev++;
                    else ok++;

                    if (filter != "All" && !res.Equals(filter, StringComparison.OrdinalIgnoreCase)) continue;

                    float.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float score);
                    string wav = c[6].Trim().Trim('"');
                    GridStyle.AddRow(gridLog, new object[]
                    {
                        c[0].Substring(11, 8), res, score.ToString("P0"), c[3] + "x", c[4], c[5],
                        string.IsNullOrEmpty(wav) ? "(no clip saved)" : wav
                    }, res, wav, false);
                }
            }
        }
        catch (Exception ex)
        {
            lblLogClip.Text = "Could not read the log: " + ex.Message;
        }
        gridLog.ResumeLayout();
        _loadingLog = false;

        tileLogEvents.Value = total.ToString();
        tileLogNg.Value = ng.ToString();
        tileLogReview.Value = rev.ToString();
        tileLogOk.Value = ok.ToString();

        gridLog.ClearSelection();
        logSpec.Clear();
        lblLogClip.Text = File.Exists(path)
            ? "Select a row to see its sound picture."
            : $"No log for {day}.";
    }

    private void ShowLogClip()
    {
        var row = gridLog.CurrentRow;
        string? wav = row?.Tag as string;
        if (row == null || !row.Selected) return;

        if (string.IsNullOrEmpty(wav) || !File.Exists(wav))
        {
            logSpec.Clear();
            lblLogClip.Text = "No audio saved for this row (only NG, Review and every Nth OK are saved).";
            return;
        }

        try
        {
            var cfg = _predictor?.Info.Config ?? new SoundConfig();
            var fx = _fx ?? new FeatureExtractor(cfg);
            var samples = AudioIO.LoadMono(wav, cfg.SampleRate);
            logSpec.SetClip(fx.LogMel(samples), cfg, samples.Length / (double)cfg.SampleRate);
            lblLogClip.Text = Path.GetFileName(wav) + $"   ·   {samples.Length / (double)cfg.SampleRate:0.0} s";
        }
        catch (Exception ex)
        {
            logSpec.Clear();
            lblLogClip.Text = "Cannot show this clip: " + ex.Message;
        }
    }
}