using System.Globalization;
using System.Text;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  LIVE CHECK TAB
//  Continuous : analyses the last N seconds every second, logs only NG / Review
//  Triggered  : a loud event starts a recording of one cycle, then one verdict
//  Manual     : press "Check now"
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    // settings controls
    private readonly ComboBox cbMode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown numCycle = new() { Minimum = 0.5m, Maximum = 30m, DecimalPlaces = 1, Increment = 0.5m, Value = 2m };
    private readonly NumericUpDown numTrigger = new() { Minimum = -90m, Maximum = 0m, Value = -35m };
    private readonly NumericUpDown numSilence = new() { Minimum = -90m, Maximum = 0m, Value = -60m };
    private readonly NumericUpDown numCooldown = new() { Minimum = 0m, Maximum = 60m, DecimalPlaces = 1, Increment = 0.5m, Value = 1m };
    private readonly NumericUpDown numNgOverride = new() { Minimum = 0m, Maximum = 0.99m, DecimalPlaces = 2, Increment = 0.05m, Value = 0m };
    private readonly NumericUpDown numSaveOk = new() { Minimum = 0m, Maximum = 1000m, Value = 0m };
    private readonly CheckBox chkReview = new() { Text = "Enable Review band (borderline / unknown noise)", AutoSize = true, MaximumSize = new Size(260, 0), Margin = new Padding(3, 14, 3, 2) };
    private readonly CheckBox chkBeep = new() { Text = "Beep on NG", AutoSize = true, Checked = true, Margin = new Padding(3, 6, 3, 2) };
    private readonly Button btnLive = new() { Text = "▶ Start checking", Width = 250, Height = 36 };
    private readonly Button btnCheckNow = new() { Text = "🎯 Check now (one cycle)", Width = 250, Height = 32 };

    // result area
    private readonly Label lblVerdict = new()
    {
        Dock = DockStyle.Left, Width = 330, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 36f, FontStyle.Bold), ForeColor = Color.White,
        BackColor = Color.Gray, Text = "READY"
    };
    private readonly Label lblDetail = new() { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12f), Padding = new Padding(14, 10, 8, 8) };
    private readonly Label lblCounts = new() { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(14, 4, 0, 0), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
    private readonly PictureBox picSpectro = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.StretchImage, BackColor = Color.Black };
    private readonly ListView lvRecent = new() { Dock = DockStyle.Bottom, Height = 210, View = View.Details, FullRowSelect = true, GridLines = true };

    // state
    private bool _checking;
    private bool _busy;
    private DateTime _lastContinuous = DateTime.MinValue;
    private DateTime _nextTriggerAllowed = DateTime.MinValue;
    private DateTime _lastEventLogged = DateTime.MinValue;
    private DateTime _holdUntil = DateTime.MinValue;
    private int _cntOk, _cntNg, _cntReview, _okSinceSave;
    private static readonly object _logLock = new();

    private int Mode => cbMode.SelectedIndex < 0 ? 1 : cbMode.SelectedIndex;
    private double CycleSec => (double)numCycle.Value;

    private TabPage BuildLiveTab()
    {
        var tab = new TabPage("Live check");

        // ── right: settings ──
        var settings = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, Width = 300, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(10),
            BackColor = Color.FromArgb(248, 249, 251)
        };
        cbMode.Items.AddRange(new object[]
        {
            "Continuous (listen all the time)",
            "Triggered (one check per loud event)",
            "Manual (press Check now)"
        });
        settings.Controls.Add(btnLive);
        settings.Controls.Add(btnCheckNow);
        AddSetting(settings, "Mode", cbMode);
        AddSetting(settings, "Cycle / analysis length (seconds)", numCycle);
        AddSetting(settings, "Trigger level (dB) - triggered mode", numTrigger);
        AddSetting(settings, "Quiet level (dB) - continuous mode ignores sound below", numSilence);
        AddSetting(settings, "Wait after a check (seconds)", numCooldown);
        AddSetting(settings, "NG threshold override (0 = use the model's)", numNgOverride);
        AddSetting(settings, "Save every Nth OK clip (0 = never)", numSaveOk);
        settings.Controls.Add(chkReview);
        settings.Controls.Add(chkBeep);

        // ── result strip ──
        var pnlResult = new Panel { Dock = DockStyle.Top, Height = 190 };
        pnlResult.Controls.Add(lblDetail);
        pnlResult.Controls.Add(lblCounts);
        pnlResult.Controls.Add(lblVerdict);

        // ── sound picture ──
        var pnlPic = new Panel { Dock = DockStyle.Fill };
        pnlPic.Controls.Add(picSpectro);
        pnlPic.Controls.Add(new Label
        {
            Dock = DockStyle.Top, Height = 24, Padding = new Padding(8, 4, 0, 0),
            Text = "Sound picture of the last check  (time → , low pitch at the bottom, red = loud)"
        });

        lvRecent.Columns.Add("Time", 80);
        lvRecent.Columns.Add("Result", 80);
        lvRecent.Columns.Add("NG score", 80);
        lvRecent.Columns.Add("Unusual", 80);
        lvRecent.Columns.Add("Peak (s)", 70);
        lvRecent.Columns.Add("Mode", 100);
        lvRecent.DoubleClick += (_, _) =>
        {
            if (lvRecent.SelectedItems.Count > 0) PlayWav(lvRecent.SelectedItems[0].Tag as string);
        };

        btnLive.Click += BtnLive_Click;
        btnCheckNow.Click += (_, _) => _ = ManualCheck();

        // docking order: fill first, then the edges
        tab.Controls.Add(pnlPic);
        tab.Controls.Add(lvRecent);
        tab.Controls.Add(pnlResult);
        tab.Controls.Add(settings);
        return tab;
    }

    private void UpdateLiveButtons() =>
        btnLive.Text = _checking ? "⏹ Stop checking" : "▶ Start checking";

    private void BtnLive_Click(object? sender, EventArgs e)
    {
        if (_checking)
        {
            _checking = false;
            UpdateLiveButtons();
            SetVerdict("STOPPED", Color.Gray, "Checking stopped.");
            return;
        }
        if (_predictor == null)
        {
            MessageBox.Show("Load or train a model first.", "Live check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_mic.IsRunning)
        {
            MessageBox.Show("Start the microphone first.", "Live check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (Mode == 2)
        {
            MessageBox.Show("Manual mode: press 'Check now' for every cycle.", "Live check",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _cntOk = _cntNg = _cntReview = 0;
        UpdateCounts();
        _checking = true;
        UpdateLiveButtons();
        SetVerdict("LISTENING", Color.SteelBlue,
            Mode == 0 ? "Continuous mode: analysing the last few seconds every second."
                      : $"Triggered mode: waiting for a sound above {numTrigger.Value} dB.");
    }

    // ─────────────────────────────────────────────────────────────
    //  Timer: level meter + scheduling
    // ─────────────────────────────────────────────────────────────
    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        double db = _mic.IsRunning ? _mic.CurrentDb : -120;
        barLevel.Value = (int)Math.Clamp((db + 80.0) / 80.0 * 100.0, 0, 100);
        lblDb.Text = _mic.IsRunning ? $"{db:0} dB" : "-- dB";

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
        catch (Exception ex) { SetVerdict("ERROR", Color.DimGray, ex.Message); }
        finally { _busy = false; }
    }

    private async Task TriggeredCycleAsync()
    {
        SetVerdict("RECORDING", Color.SteelBlue, "Sound detected - recording the cycle...");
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
            SetVerdict("RECORDING", Color.SteelBlue, $"Recording {CycleSec:0.#} s ...");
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
                SetVerdict("QUIET", Color.Gray, $"Level {rms:0} dB - below the quiet level, nothing to check.");
            return;
        }

        (SoundResult R, Bitmap Pic) outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                var r = predictor.PredictSamples(samples);
                var pic = Spectrogram.Render(fx.LogMel(samples));
                return (r, pic);
            });
        }
        catch (Exception ex)
        {
            SetVerdict("ERROR", Color.DimGray, ex.Message);
            return;
        }

        ShowResult(outcome.R, outcome.Pic, samples, rate, modeName);
    }

    private void ShowResult(SoundResult r, Bitmap pic, float[] samples, int rate, string modeName)
    {
        float threshold = numNgOverride.Value > 0 ? (float)numNgOverride.Value : _predictor!.Info.NgThreshold;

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

        // in continuous mode do not let an OK result wipe a fresh NG from the screen
        if (!(continuous && !loud && DateTime.Now < _holdUntil))
        {
            var old = picSpectro.Image;
            picSpectro.Image = pic;
            old?.Dispose();

            Color back = label == "NG" ? Color.FromArgb(211, 47, 47)
                       : label == "REVIEW" ? Color.FromArgb(245, 124, 0)
                       : Color.FromArgb(46, 125, 50);
            string unknown = r.UnknownNoise ? "   - UNKNOWN NOISE" : "";
            SetVerdict(label, back,
                $"NG score {r.NgScore:P0}   (limit {threshold:P0})\r\n" +
                $"Unusualness {r.Anomaly:0.0}x{unknown}\r\n" +
                $"Peak at {r.PeakSecond:0.0} s   |   {modeName}");
        }
        else pic.Dispose();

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
                    t.ToString("HHmmss_fff") + "_" + label + "_" + r.NgScore.ToString("0.00", CultureInfo.InvariantCulture) + ".wav");
                WavUtil.Save(wavPath, samples, rate);
            }
            catch { wavPath = ""; }
        }

        AppendLogLine(t, label, r, modeName, wavPath);

        var item = new ListViewItem(new[]
        {
            t.ToString("HH:mm:ss"), label, r.NgScore.ToString("P0"),
            r.Anomaly.ToString("0.0") + "x", r.PeakSecond.ToString("0.0"), modeName
        })
        {
            Tag = wavPath,
            BackColor = label == "NG" ? Color.FromArgb(255, 235, 238)
                      : label == "REVIEW" ? Color.FromArgb(255, 243, 224) : Color.White
        };
        lvRecent.Items.Insert(0, item);
        while (lvRecent.Items.Count > 300) lvRecent.Items.RemoveAt(lvRecent.Items.Count - 1);

        if (label == "NG" && chkBeep.Checked) System.Media.SystemSounds.Hand.Play();
        if (dtpLog.Value.Date == DateTime.Today) LoadLog();
    }

    private void SetVerdict(string text, Color back, string detail)
    {
        lblVerdict.Text = text;
        lblVerdict.BackColor = back;
        lblDetail.Text = detail;
    }

    private void UpdateCounts() =>
        lblCounts.Text = $"Checked {_cntOk + _cntNg + _cntReview}   |   OK {_cntOk}   |   NG {_cntNg}   |   Review {_cntReview}";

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
