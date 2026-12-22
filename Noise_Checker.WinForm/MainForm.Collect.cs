namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  COLLECT SOUNDS PAGE: records clips from the microphone straight into
//  <dataset>\OK  or  <dataset>\NG  (the folders the trainer reads)
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly Segmented segClass = new()
    {
        Items = new[] { "OK  ·  normal sound", "NG  ·  bad sound" },
        ItemColors = new[] { Theme.Ok, Theme.Ng },
        Height = 52
    };
    private readonly NumericUpDown numClips = new() { Minimum = 1m, Maximum = 500m, Value = 20m, Font = Theme.Body(11f) };
    private readonly NumericUpDown numClipSec = new() { Minimum = 1m, Maximum = 60m, DecimalPlaces = 1, Increment = 0.5m, Value = 4m, Font = Theme.Body(11f) };
    private readonly NumericUpDown numGap = new() { Minimum = 0m, Maximum = 30m, DecimalPlaces = 1, Increment = 0.5m, Value = 1m, Font = Theme.Body(11f) };
    private readonly FlatButton btnCollect = new() { Text = "●  Start recording", Font = Theme.Display(13f), Dock = DockStyle.Fill };
    private readonly FlatButton btnCollectStop = new() { Text = "Stop", Kind = FlatButton.Kinds.Secondary, Enabled = false, Dock = DockStyle.Fill };
    private readonly WaveformView wave = new() { Dock = DockStyle.Fill };
    private readonly ProgressStrip progCollect = new() { Dock = DockStyle.Top, Height = 10 };
    private readonly Label lblCollect = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body(10.5f, FontStyle.Bold),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "Ready."
    };
    private readonly StatTile tileOkClips = new() { Caption = "OK clips", Accent = Theme.Ok, Dock = DockStyle.Fill };
    private readonly StatTile tileNgClips = new() { Caption = "NG clips", Accent = Theme.Ng, Dock = DockStyle.Fill };
    private readonly Label lblDatasetPath = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true
    };
    private readonly Label lblAdvice = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body(10f),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface
    };

    private CancellationTokenSource? _collectCts;
    private bool _collecting;
    private int _collectIdx, _collectTotal;
    private double _collectSec = 1;
    private DateTime _clipStart = DateTime.Now;

    private static Control Labeled(string caption, Control input)
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 12, 0)
        };
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        t.Controls.Add(new Label
        {
            Text = caption,
            Dock = DockStyle.Fill,
            ForeColor = Theme.Muted,
            Font = Theme.Body(9f),
            BackColor = Theme.Surface,
            TextAlign = ContentAlignment.BottomLeft
        }, 0, 0);
        input.Dock = DockStyle.Top;
        t.Controls.Add(input, 0, 1);
        return t;
    }

    private Panel BuildCollectPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page, Visible = false };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Page };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 410f));

        // ── left: recorder ──
        var rec = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Record training sounds",
            Hint = "the microphone must be on",
            Padding = new Padding(22, 56, 22, 20),
            Margin = new Padding(0, 0, 14, 0)
        };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.Surface };
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 80f));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 20f));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));

        segClass.Dock = DockStyle.Fill;
        segClass.Margin = new Padding(0, 0, 0, 4);
        t.Controls.Add(segClass, 0, 0);

        var ps = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Surface };
        for (int i = 0; i < 3; i++) ps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        ps.Controls.Add(Labeled("Number of clips", numClips), 0, 0);
        ps.Controls.Add(Labeled("Seconds per clip", numClipSec), 1, 0);
        ps.Controls.Add(Labeled("Pause between clips (s)", numGap), 2, 0);
        t.Controls.Add(ps, 0, 1);

        wave.Margin = new Padding(0, 6, 0, 10);
        t.Controls.Add(wave, 0, 2);

        progCollect.Margin = new Padding(0, 4, 0, 0);
        t.Controls.Add(progCollect, 0, 3);
        t.Controls.Add(lblCollect, 0, 4);

        var bt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface };
        bt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130f));
        btnCollect.Margin = new Padding(0, 6, 10, 0);
        btnCollectStop.Margin = new Padding(0, 6, 0, 0);
        bt.Controls.Add(btnCollect, 0, 0);
        bt.Controls.Add(btnCollectStop, 1, 0);
        t.Controls.Add(bt, 0, 5);

        rec.Controls.Add(t);
        root.Controls.Add(rec, 0, 0);

        // ── right: dataset ──
        var ds = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Dataset",
            Padding = new Padding(20, 54, 20, 18),
            Margin = new Padding(0)
        };
        var d = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Theme.Surface };
        d.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        d.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
        d.RowStyles.Add(new RowStyle(SizeType.Absolute, 100f));
        d.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));
        d.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        d.Controls.Add(lblDatasetPath, 0, 0);

        var browse = new FlatButton { Text = "Choose folder ...", Kind = FlatButton.Kinds.Secondary, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        browse.Click += (_, _) => ChooseDataset();
        d.Controls.Add(browse, 0, 1);

        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface };
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tileOkClips.Margin = new Padding(0, 8, 8, 8);
        tileNgClips.Margin = new Padding(8, 8, 0, 8);
        tiles.Controls.Add(tileOkClips, 0, 0);
        tiles.Controls.Add(tileNgClips, 1, 0);
        d.Controls.Add(tiles, 0, 2);

        d.Controls.Add(lblAdvice, 0, 3);

        d.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Font = Theme.Body(9.5f),
            ForeColor = Theme.Muted,
            BackColor = Theme.Surface,
            Text = "How to record\r\n" +
                   "1.  Start the microphone and place it as it will be on the line.\r\n" +
                   "2.  OK: let the line run normally, choose OK, press Start.\r\n" +
                   "3.  NG: make or play the bad noise, choose NG, press Start.\r\n" +
                   "4.  Use clips from different days and different parts."
        }, 0, 4);

        ds.Controls.Add(d);
        root.Controls.Add(ds, 1, 0);

        btnCollect.Click += BtnCollect_Click;
        btnCollectStop.Click += (_, _) => _collectCts?.Cancel();

        page.Controls.Add(root);
        return page;
    }

    // ─────────────────────────────────────────────────────────────
    //  Dataset folder + counts
    // ─────────────────────────────────────────────────────────────
    private void ShowDatasetPath()
    {
        string t = string.IsNullOrWhiteSpace(_s.DatasetRoot) ? "No folder chosen yet" : _s.DatasetRoot;
        lblDatasetPath.Text = t;
        lblDatasetPathTrain.Text = t;
    }

    private void ChooseDataset()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose the dataset folder (it will contain the folders OK and NG)",
            SelectedPath = _s.DatasetRoot
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        _s.DatasetRoot = dlg.SelectedPath;
        try
        {
            Directory.CreateDirectory(Path.Combine(_s.DatasetRoot, "OK"));
            Directory.CreateDirectory(Path.Combine(_s.DatasetRoot, "NG"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Dataset", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        _s.Save();
        ShowDatasetPath();
        UpdateDatasetCounts();
    }

    private void UpdateDatasetCounts()
    {
        string root = _s.DatasetRoot;
        int ok = 0, ng = 0;

        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            int CountOf(string cls)
            {
                string d = Path.Combine(root, cls);
                return Directory.Exists(d)
                    ? Directory.GetFiles(d, "*.*", SearchOption.AllDirectories).Count(IsAudio)
                    : 0;
            }
            ok = CountOf("OK");
            ng = CountOf("NG");
        }

        tileOkClips.Value = ok.ToString();
        tileNgClips.Value = ng.ToString();
        tileTrainOk.Value = ok.ToString();
        tileTrainNg.Value = ng.ToString();

        lblAdvice.Text =
            string.IsNullOrWhiteSpace(root) ? "Choose a dataset folder first."
            : ok < 40 ? "Too few OK clips. Record at least 80 OK clips: normal sound is cheap to collect, and it is what removes false alarms."
            : ng < 15 ? "Record more NG sounds (20 to 100 clips) so every kind of bad noise is covered."
            : "Looks good. Open 'Train model' to build the model.";
    }

    // ─────────────────────────────────────────────────────────────
    //  Live visuals of this page (called by the 100 ms timer)
    // ─────────────────────────────────────────────────────────────
    private void UpdateCollectVisuals()
    {
        if (_page != 1) return;

        wave.SetSamples(_mic.IsRunning ? _mic.GetLast(3.0, _mic.CaptureRate) : Array.Empty<float>());

        if (_collecting)
        {
            double within = Math.Clamp((DateTime.Now - _clipStart).TotalSeconds / _collectSec, 0, 1);
            progCollect.Value = ((_collectIdx - 1) + within) / Math.Max(1, _collectTotal);
        }
    }

    // ─────────────────────────────────────────────────────────────
    //  Recording loop
    // ─────────────────────────────────────────────────────────────
    private async void BtnCollect_Click(object? sender, EventArgs e)
    {
        if (!_mic.IsRunning)
        {
            MessageBox.Show("Start the microphone first (top right).", "Collect sounds",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_s.DatasetRoot))
        {
            ChooseDataset();
            if (string.IsNullOrWhiteSpace(_s.DatasetRoot)) return;
        }

        string cls = segClass.SelectedIndex == 1 ? "NG" : "OK";
        string dir = Path.Combine(_s.DatasetRoot, cls);
        int n = (int)numClips.Value;
        double sec = (double)numClipSec.Value;
        double gap = (double)numGap.Value;

        _collectCts = new CancellationTokenSource();
        var ct = _collectCts.Token;
        btnCollect.Enabled = false;
        btnCollectStop.Enabled = true;
        _collecting = true;
        _collectTotal = n;
        _collectSec = sec;
        progCollect.BarColor = cls == "NG" ? Theme.Ng : Theme.Ok;
        progCollect.Value = 0;

        try
        {
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= n && !ct.IsCancellationRequested; i++)
            {
                _collectIdx = i;
                _clipStart = DateTime.Now;
                lblCollect.Text = $"Recording {cls} clip {i} of {n}  ({sec:0.#} s) ...";
                await Task.Delay(TimeSpan.FromSeconds(sec), ct);

                // saved at the microphone's own rate: nothing is thrown away, the trainer converts later
                var samples = _mic.GetLast(sec, _mic.CaptureRate);
                string path = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".wav");
                WavUtil.Save(path, samples, _mic.CaptureRate);
                UpdateDatasetCounts();

                if (gap > 0 && i < n)
                {
                    lblCollect.Text = $"Saved {i} of {n}.  Next clip in {gap:0.#} s ...";
                    await Task.Delay(TimeSpan.FromSeconds(gap), ct);
                }
            }
            lblCollect.Text = ct.IsCancellationRequested ? "Stopped." : $"Done - {n} {cls} clips saved.";
        }
        catch (OperationCanceledException)
        {
            lblCollect.Text = "Stopped.";
        }
        catch (Exception ex)
        {
            lblCollect.Text = "Error: " + ex.Message;
        }
        finally
        {
            _collecting = false;
            btnCollect.Enabled = true;
            btnCollectStop.Enabled = false;
            UpdateDatasetCounts();
        }
    }
}