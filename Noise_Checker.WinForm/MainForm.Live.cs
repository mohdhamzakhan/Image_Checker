using System.Globalization;
using System.Text;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  LIVE CHECK PAGE
//  Continuous : analyses the last N seconds every second, logs only NG / Review
//  Triggered  : a loud event starts a recording of one cycle, then one verdict
//  Manual     : press "Check now"
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private enum LiveState { Ready, Listening, Recording, Quiet, Ok, Ng, Review, Error, Stopped }

    // settings
    private readonly Segmented segMode = new() { Items = new[] { "Continuous", "Triggered", "Manual" } };
    private readonly NumericUpDown numCycle = new() { Minimum = 0.5m, Maximum = 30m, DecimalPlaces = 1, Increment = 0.5m, Value = 2m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numTrigger = new() { Minimum = -90m, Maximum = 0m, Value = -35m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numSilence = new() { Minimum = -90m, Maximum = 0m, Value = -60m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numCooldown = new() { Minimum = 0m, Maximum = 60m, DecimalPlaces = 1, Increment = 0.5m, Value = 1m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numNgOverride = new() { Minimum = 0m, Maximum = 0.99m, DecimalPlaces = 2, Increment = 0.05m, Value = 0m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numSaveOk = new() { Minimum = 0m, Maximum = 1000m, Value = 0m, Font = Theme.Body(10f) };
    private readonly CheckBox chkReview = new()
    {
        Text = "Use the Review band (borderline or unknown sounds)",
        AutoSize = false,
        Width = 296,
        Height = 40,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface,
        Margin = new Padding(0, 6, 0, 0)
    };
    private readonly CheckBox chkBeep = new()
    {
        Text = "Beep on NG",
        AutoSize = false,
        Width = 296,
        Height = 30,
        Checked = true,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface
    };
    private readonly Label lblModeHint = new()
    {
        AutoSize = false,
        Width = 296,
        Height = 62,
        Font = Theme.Body(9f),
        ForeColor = Theme.Muted,
        BackColor = Theme.Surface,
        Margin = new Padding(0, 4, 0, 0)
    };
    private Control rowTrigger = null!, rowSilence = null!;

    // actions + result
    private readonly FlatButton btnLive = new() { Text = "▶  Start checking", Font = Theme.Display(13f), Height = 64 };
    private readonly FlatButton btnCheckNow = new() { Text = "Check now", Kind = FlatButton.Kinds.Secondary, Height = 46 };
    private readonly VerdictBanner banner = new() { Dock = DockStyle.Fill };
    private readonly StatTile tileChecked = new() { Caption = "Checked", Accent = Theme.Info, Dock = DockStyle.Fill };
    private readonly StatTile tileOk = new() { Caption = "OK", Accent = Theme.Ok, Dock = DockStyle.Fill };
    private readonly StatTile tileNg = new() { Caption = "NG", Accent = Theme.Ng, Dock = DockStyle.Fill };
    private readonly StatTile tileReview = new() { Caption = "Review", Accent = Theme.Review, Dock = DockStyle.Fill };
    private readonly StatTile tileRate = new() { Caption = "NG rate", Accent = Theme.Idle, Dock = DockStyle.Fill };
    private readonly SpectrogramView specLive = new() { Dock = DockStyle.Fill };
    private readonly DataGridView gridRecent = GridStyle.Create();

    // state
    private bool _checking;
    private bool _busy;
    private DateTime _lastContinuous = DateTime.MinValue;
    private DateTime _nextTriggerAllowed = DateTime.MinValue;
    private DateTime _lastEventLogged = DateTime.MinValue;
    private DateTime _holdUntil = DateTime.MinValue;
    private int _cntOk, _cntNg, _cntReview, _okSinceSave;
    private static readonly object _logLock = new();

    private int Mode => segMode.SelectedIndex < 0 ? 1 : segMode.SelectedIndex;
    private double CycleSec => (double)numCycle.Value;

    // ─────────────────────────────────────────────────────────────
    //  Layout
    // ─────────────────────────────────────────────────────────────
    private Panel BuildLivePage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page, Visible = false };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = Theme.Page
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 356f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 158f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 230f));

        // row 0: big answer + start / check-now buttons
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Page,
            Margin = new Padding(0, 0, 14, 14)
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230f));
        banner.Margin = new Padding(0, 0, 14, 0);

        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Page,
            Margin = new Padding(0)
        };
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        buttons.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        btnLive.Dock = DockStyle.Fill;
        btnLive.Margin = new Padding(0, 0, 0, 10);
        btnCheckNow.Dock = DockStyle.Fill;
        btnCheckNow.Margin = new Padding(0);
        buttons.Controls.Add(btnLive, 0, 0);
        buttons.Controls.Add(btnCheckNow, 0, 1);

        top.Controls.Add(banner, 0, 0);
        top.Controls.Add(buttons, 1, 0);
        root.Controls.Add(top, 0, 0);

        // row 1: numbers of the session
        var kpi = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Theme.Page,
            Margin = new Padding(0, 0, 14, 14)
        };
        for (int i = 0; i < 5; i++) kpi.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        var tiles = new[] { tileChecked, tileOk, tileNg, tileReview, tileRate };
        for (int i = 0; i < tiles.Length; i++)
        {
            tiles[i].Margin = new Padding(0, 0, i == tiles.Length - 1 ? 0 : 12, 0);
            kpi.Controls.Add(tiles[i], i, 0);
        }
        root.Controls.Add(kpi, 0, 1);

        // row 2: sound picture
        var pic = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Sound picture",
            Hint = "last check",
            Padding = new Padding(10, 46, 10, 10),
            Margin = new Padding(0, 0, 14, 14)
        };
        pic.Controls.Add(specLive);
        root.Controls.Add(pic, 0, 2);

        // row 3: recent checks
        var hist = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Recent checks",
            Hint = "double-click a row to listen",
            Padding = new Padding(8, 46, 8, 8),
            Margin = new Padding(0, 0, 14, 0)
        };
        GridStyle.AddColumns(gridRecent,
            ("Time", "TIME", 100), ("Result", "RESULT", 120), ("Score", "NG SCORE", 130),
            ("Unusual", "UNUSUAL", 100), ("Peak", "PEAK (S)", 120), ("Mode", "MODE", 130));
        gridRecent.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) PlayWav(gridRecent.Rows[e.RowIndex].Tag as string);
        };
        hist.Controls.Add(gridRecent);
        root.Controls.Add(hist, 0, 3);

        // right column: settings
        var settings = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Settings",
            Padding = new Padding(18, 50, 12, 12),
            Margin = new Padding(0)
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.Surface
        };
        segMode.Width = 296;
        segMode.Margin = new Padding(0, 2, 0, 0);
        segMode.SelectedIndexChanged += (_, _) => { if (!_loadingUi) UpdateModeUi(); };

        rowTrigger = Field("Trigger level (dB)", numTrigger);
        rowSilence = Field("Quiet level (dB)", numSilence);

        flow.Controls.Add(Section("MODE"));
        flow.Controls.Add(segMode);
        flow.Controls.Add(lblModeHint);
        flow.Controls.Add(Section("TIMING"));
        flow.Controls.Add(Field("Cycle / analysis length (s)", numCycle));
        flow.Controls.Add(Field("Wait after a check (s)", numCooldown));
        flow.Controls.Add(Section("DETECTION"));
        flow.Controls.Add(rowTrigger);
        flow.Controls.Add(rowSilence);
        flow.Controls.Add(Section("DECISION"));
        flow.Controls.Add(Field("NG threshold override (0 = model's own)", numNgOverride));
        flow.Controls.Add(chkReview);
        flow.Controls.Add(Section("SAVING AND ALERTS"));
        flow.Controls.Add(Field("Save every Nth OK clip (0 = never)", numSaveOk));
        flow.Controls.Add(chkBeep);
        settings.Controls.Add(flow);
        root.Controls.Add(settings, 1, 0);
        root.SetRowSpan(settings, 4);

        btnLive.Click += BtnLive_Click;
        btnCheckNow.Click += (_, _) => _ = ManualCheck();

        page.Controls.Add(root);
        return page;
    }

    private void UpdateModeUi()
    {
        int m = Mode;
        rowTrigger.Visible = m == 1;
        rowSilence.Visible = m == 0;
        lblModeHint.Text = m switch
        {
            0 => "Listens all the time and checks the last few seconds every second. Only NG and Review events are logged.",
            1 => "Waits for a loud sound, records one cycle, then gives one verdict. Best for a tester or a machine cycle.",
            _ => "You press 'Check now' for every part. Nothing runs by itself."
        };
        btnLive.Enabled = m != 2;
        if (m == 2 && _checking) { _checking = false; UpdateLiveButtons(); }
        meter.ShowTrigger = _page == 0 && m == 1;
    }

    private void UpdateLiveButtons()
    {
        btnLive.Text = _checking ? "■  Stop checking" : "▶  Start checking";
        btnLive.Kind = _checking ? FlatButton.Kinds.Danger : FlatButton.Kinds.Primary;
    }

    // ─────────────────────────────────────────────────────────────
    //  State -> banner
    // ─────────────────────────────────────────────────────────────
    private void SetState(LiveState st, string detail, float? score = null, float? threshold = null)
    {
        switch (st)
        {
            case LiveState.Ok: banner.Set("OK", Theme.Ok, detail, "✔", false, score, threshold); break;
            case LiveState.Ng: banner.Set("NG", Theme.Ng, detail, "✖", false, score, threshold); break;
            case LiveState.Review: banner.Set("REVIEW", Theme.Review, detail, "!", false, score, threshold); break;
            case LiveState.Listening: banner.Set("LISTENING", Theme.Info, detail, "◉", true); break;
            case LiveState.Recording: banner.Set("RECORDING", Theme.Info, detail, "●", true); break;
            case LiveState.Quiet: banner.Set("QUIET", Theme.Idle, detail, "◌"); break;
            case LiveState.Error: banner.Set("ERROR", Theme.Idle, detail, "!"); break;
            case LiveState.Stopped: banner.Set("STOPPED", Theme.Idle, detail, "■"); break;
            default: banner.Set("READY", Theme.Idle, detail, "♪"); break;
        }
    }

    private void UpdateCounts()
    {
        int total = _cntOk + _cntNg + _cntReview;
        tileChecked.Value = total.ToString();
        tileOk.Value = _cntOk.ToString();
        tileNg.Value = _cntNg.ToString();
        tileReview.Value = _cntReview.ToString();
        tileRate.Value = total > 0 ? (_cntNg * 100.0 / total).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "-";
    }

    private void BtnLive_Click(object? sender, EventArgs e)
    {
        if (_checking)
        {
            _checking = false;
            UpdateLiveButtons();
            SetState(LiveState.Stopped, "Checking stopped.");
            return;
        }
        if (_predictor == null)
        {
            MessageBox.Show("Load or train a model first.", "Live check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_mic.IsRunning)
        {
            MessageBox.Show("Start the microphone first (top right).", "Live check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _cntOk = _cntNg = _cntReview = 0;
        UpdateCounts();
        _checking = true;
        UpdateLiveButtons();
        SetState(LiveState.Listening, Mode == 0
            ? "Continuous mode: checking the last few seconds every second."
            : $"Triggered mode: waiting for a sound above {numTrigger.Value} dB.");
    }

    // ─────────────────────────────────────────────────────────────
    //  Timer: meters + scheduling
    // ─────────────────────────────────────────────────────────────
    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        double db = _mic.IsRunning ? _mic.CurrentDb : -120;
        meter.Db = db;
        meter.DecayPeak();
        meter.TriggerDb = (double)numTrigger.Value;
        lblDb.Text = _mic.IsRunning ? $"{db:0} dB" : "-- dB";

        UpdateCollectVisuals();

        double peak = _mic.ConsumePeakDb();
        if (!_checking || _predictor == null || !_mic.IsRunning || _busy) return;

        var now = DateTime.Now;
        if (Mode == 0)
        {
            if ((now - _lastContinuous).TotalSeconds >= Math.Max(1.0, (double)numCooldown.Value))
            {
                _lastContinuous = now;
                _ = RunGuarded(() => AnalyseAsync(CycleSec, "Continuous"));
            }
        }
        else if (Mode == 1 && now >= _nextTriggerAllowed && peak >= (double)numTrigger.Value)
        {
            _ = RunGuarded(TriggeredCycleAsync);
        }
    }

    private async Task RunGuarded(Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        try { await work(); }
        catch (Exception ex) { SetState(LiveState.Error, ex.Message); }
        finally { _busy = false; }
    }

    private async Task TriggeredCycleAsync()
    {
        SetState(LiveState.Recording, "Sound detected - recording the cycle ...");
        await Task.Delay(TimeSpan.FromSeconds(CycleSec));
        await AnalyseAsync(CycleSec + 0.3, "Triggered");
        _nextTriggerAllowed = DateTime.Now.AddSeconds((double)numCooldown.Value);
    }

    private async Task ManualCheck()
    {
        if (_predictor == null || !_mic.IsRunning)
        {
            MessageBox.Show("Load a model and start the microphone first.", "Check now",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await RunGuarded(async () =>
        {
            SetState(LiveState.Recording, $"Recording {CycleSec:0.#} s ...");
            await Task.Delay(TimeSpan.FromSeconds(CycleSec));
            await AnalyseAsync(CycleSec, "Manual");
        });
    }

    // ─────────────────────────────────────────────────────────────
    //  Analysis
    // ─────────────────────────────────────────────────────────────
    private static double RmsDb(float[] x)
    {
        double e = 0;
        foreach (var v in x) e += (double)v * v;
        return 10 * Math.Log10(e / Math.Max(1, x.Length) + 1e-12);
    }

    private async Task AnalyseAsync(double seconds, string modeName)
    {
        var predictor = _predictor;
        var fx = _fx;
        if (predictor == null || fx == null) return;

        int rate = predictor.Info.Config.SampleRate;
        var samples = _mic.GetLast(seconds, rate);
        if (samples.Length < rate / 5) return;                 // not enough sound recorded yet

        double rms = RmsDb(samples);
        if (modeName == "Continuous" && rms < (double)numSilence.Value)
        {
            if (DateTime.Now >= _holdUntil)
                SetState(LiveState.Quiet, $"Level {rms:0} dB is below the quiet level - nothing to check.");
            return;
        }

        (SoundResult R, float[,] Db) outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                var r = predictor.PredictSamples(samples);
                var db = fx.LogMel(samples);
                return (r, db);
            });
        }
        catch (Exception ex)
        {
            SetState(LiveState.Error, ex.Message);
            return;
        }

        ShowResult(outcome.R, outcome.Db, samples, rate, modeName);
    }

    private void ShowResult(SoundResult r, float[,] db, float[] samples, int rate, string modeName)
    {
        var info = _predictor!.Info;
        float threshold = numNgOverride.Value > 0 ? (float)numNgOverride.Value : info.NgThreshold;

        string label;
        if (r.NgScore >= threshold) label = "NG";
        else if (chkReview.Checked && (r.UnknownNoise || r.NgScore >= threshold - 0.15f)) label = "REVIEW";
        else label = "OK";

        if (label == "NG") _cntNg++;
        else if (label == "REVIEW") _cntReview++;
        else _cntOk++;
        UpdateCounts();

        bool continuous = modeName == "Continuous";
        bool loud = label != "OK";

        // in continuous mode an OK result must not wipe a fresh NG from the screen
        if (!(continuous && !loud && DateTime.Now < _holdUntil))
        {
            specLive.SetData(db, info.Config, samples.Length / (double)rate, r.WindowScores, threshold, r.PeakWindow);

            string unknown = r.UnknownNoise ? "   ·   unknown noise" : "";
            string detail = $"Unusualness {r.Anomaly:0.0}x{unknown}   ·   peak at {r.PeakSecond:0.0} s   ·   {modeName}";
            SetState(label == "NG" ? LiveState.Ng : label == "REVIEW" ? LiveState.Review : LiveState.Ok,
                detail, r.NgScore, threshold);
        }

        if (continuous && loud) _holdUntil = DateTime.Now.AddSeconds(8);

        // what gets logged
        if (continuous && !loud) return;                                              // normal sound: not logged
        if (continuous && (DateTime.Now - _lastEventLogged).TotalSeconds < 5) return; // same event: log once
        _lastEventLogged = DateTime.Now;

        var t = DateTime.Now;
        string wavPath = "";
        bool saveOk = false;
        if (!loud && numSaveOk.Value > 0)
        {
            _okSinceSave++;
            if (_okSinceSave >= (int)numSaveOk.Value) { saveOk = true; _okSinceSave = 0; }
        }
        if (loud || saveOk)
        {
            try
            {
                wavPath = Path.Combine(LogDir, "Clips", t.ToString("yyyy-MM-dd"),
                    t.ToString("HHmmss_fff") + "_" + label + "_" +
                    r.NgScore.ToString("0.00", CultureInfo.InvariantCulture) + ".wav");
                WavUtil.Save(wavPath, samples, rate);
            }
            catch { wavPath = ""; }
        }

        AppendLogLine(t, label, r, modeName, wavPath);

        GridStyle.AddRow(gridRecent, new object[]
        {
            t.ToString("HH:mm:ss"), label, r.NgScore.ToString("P0"),
            r.Anomaly.ToString("0.0") + "x", r.PeakSecond.ToString("0.0"), modeName
        }, label, wavPath, true);
        while (gridRecent.Rows.Count > 300) gridRecent.Rows.RemoveAt(gridRecent.Rows.Count - 1);

        if (label == "NG" && chkBeep.Checked) System.Media.SystemSounds.Hand.Play();
        if (_page == 3 && dtpLog.Value.Date == DateTime.Today) LoadLog();
    }

    private void AppendLogLine(DateTime t, string label, SoundResult r, string mode, string wavPath)
    {
        try
        {
            lock (_logLock)
            {
                Directory.CreateDirectory(LogDir);
                string path = Path.Combine(LogDir, t.ToString("yyyy-MM-dd") + ".csv");
                bool header = !File.Exists(path) || new FileInfo(path).Length == 0;
                using var w = new StreamWriter(path, true, new UTF8Encoding(true));
                if (header) w.WriteLine("Timestamp,Result,NgScore,Anomaly,PeakSecond,Mode,WavPath");
                w.WriteLine(string.Join(",",
                    t.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                    label,
                    r.NgScore.ToString("F4", CultureInfo.InvariantCulture),
                    r.Anomaly.ToString("F2", CultureInfo.InvariantCulture),
                    r.PeakSecond.ToString("F2", CultureInfo.InvariantCulture),
                    mode,
                    "\"" + wavPath + "\""));
            }
        }
        catch { /* logging must never stop the checking */ }
    }
}
