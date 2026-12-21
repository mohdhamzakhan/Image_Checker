using System.Globalization;

namespace Noise_Checker.WinForm;

// Main window: top bar (microphone + model) and four tabs.
// Live check / Collect sounds / Train model / Logs   (each tab lives in its own MainForm.*.cs file)
public sealed partial class MainForm : Form
{
    private readonly AppSettings _s;
    private readonly MicService _mic = new();
    private SoundPredictor? _predictor;
    private FeatureExtractor? _fx;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 100 };
    private bool _loadingUi;
    private System.Media.SoundPlayer? _player;

    // top bar
    private readonly ComboBox cbDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Button btnMic = new() { Text = "🎤 Start microphone", AutoSize = true };
    private readonly ProgressBar barLevel = new() { Width = 240, Height = 18, Minimum = 0, Maximum = 100 };
    private readonly Label lblDb = new() { AutoSize = true, Text = "-- dB", Margin = new Padding(6, 8, 12, 0) };
    private readonly Button btnLoadModel = new() { Text = "📂 Load model...", AutoSize = true };
    private readonly Label lblModel = new() { AutoSize = true, Text = "No model loaded", Margin = new Padding(8, 8, 0, 0) };

    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };

    private static string LogDir => Path.Combine(AppContext.BaseDirectory, "NoiseLogs");

    public MainForm()
    {
        Text = "Noise Checker";
        Width = 1280;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        _s = AppSettings.Load();

        var top = BuildTopBar();
        tabs.TabPages.Add(BuildLiveTab());
        tabs.TabPages.Add(BuildCollectTab());
        tabs.TabPages.Add(BuildTrainTab());
        tabs.TabPages.Add(BuildLogTab());
        Controls.Add(tabs);
        Controls.Add(top);

        _loadingUi = true;
        LoadDevices();
        ApplySettingsToUi();
        _loadingUi = false;

        btnMic.Click += BtnMic_Click;
        btnLoadModel.Click += (_, _) => BrowseModel();
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        Shown += (_, _) =>
        {
            if (File.Exists(_s.ModelPath)) LoadModel(_s.ModelPath);
            UpdateDatasetCounts();
            LoadLog();
        };

        FormClosing += (_, _) =>
        {
            _uiTimer.Stop();
            _mic.Stop();
            ReadSettingsFromUi();
            _s.Save();
        };
    }

    // ─────────────────────────────────────────────────────────────
    //  Layout helpers
    // ─────────────────────────────────────────────────────────────
    private static Label MakeLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(6, 8, 2, 0) };

    private Control BuildTopBar()
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8),
            BackColor = Color.FromArgb(240, 244, 248)
        };
        barLevel.Margin = new Padding(12, 6, 0, 0);
        p.Controls.Add(MakeLabel("Microphone:"));
        p.Controls.Add(cbDevice);
        p.Controls.Add(btnMic);
        p.Controls.Add(barLevel);
        p.Controls.Add(lblDb);
        p.Controls.Add(btnLoadModel);
        p.Controls.Add(lblModel);
        return p;
    }

    private static void AddSetting(FlowLayoutPanel panel, string caption, Control c)
    {
        panel.Controls.Add(new Label
        {
            Text = caption,
            AutoSize = true,
            MaximumSize = new Size(260, 0),
            Margin = new Padding(3, 10, 3, 2)
        });
        c.Width = 250;
        panel.Controls.Add(c);
    }

    // ─────────────────────────────────────────────────────────────
    //  Settings <-> controls
    // ─────────────────────────────────────────────────────────────
    private static void SetNum(NumericUpDown n, double v) =>
        n.Value = (decimal)Math.Clamp(v, (double)n.Minimum, (double)n.Maximum);

    private void ApplySettingsToUi()
    {
        cbMode.SelectedIndex = Math.Clamp(_s.ModeIndex, 0, 2);
        SetNum(numCycle, _s.CycleSeconds);
        SetNum(numTrigger, _s.TriggerDb);
        SetNum(numSilence, _s.SilenceDb);
        SetNum(numCooldown, _s.CooldownSeconds);
        SetNum(numNgOverride, _s.NgThresholdOverride);
        SetNum(numSaveOk, _s.SaveOkEvery);
        chkReview.Checked = _s.ReviewEnabled;
        chkBeep.Checked = _s.Beep;

        SetNum(numSr, _s.SampleRate);
        SetNum(numWindow, _s.WindowSeconds);
        SetNum(numHop, _s.HopSeconds);
        SetNum(numRecall, _s.MinRecall);

        lblDataset.Text = string.IsNullOrWhiteSpace(_s.DatasetRoot) ? "(not set)" : _s.DatasetRoot;
        lblDatasetTrain.Text = lblDataset.Text;
    }

    private void ReadSettingsFromUi()
    {
        _s.ModeIndex = cbMode.SelectedIndex < 0 ? 1 : cbMode.SelectedIndex;
        _s.CycleSeconds = (double)numCycle.Value;
        _s.TriggerDb = (double)numTrigger.Value;
        _s.SilenceDb = (double)numSilence.Value;
        _s.CooldownSeconds = (double)numCooldown.Value;
        _s.NgThresholdOverride = (double)numNgOverride.Value;
        _s.SaveOkEvery = (int)numSaveOk.Value;
        _s.ReviewEnabled = chkReview.Checked;
        _s.Beep = chkBeep.Checked;

        _s.SampleRate = (int)numSr.Value;
        _s.WindowSeconds = (double)numWindow.Value;
        _s.HopSeconds = (double)numHop.Value;
        _s.MinRecall = (double)numRecall.Value;

        _s.DeviceName = cbDevice.SelectedIndex > 0 ? cbDevice.SelectedItem?.ToString() ?? "" : "";
    }

    // ─────────────────────────────────────────────────────────────
    //  Microphone + model
    // ─────────────────────────────────────────────────────────────
    private void LoadDevices()
    {
        cbDevice.Items.Clear();
        cbDevice.Items.Add("Default microphone");
        foreach (var d in MicService.Devices()) cbDevice.Items.Add(d);
        int idx = cbDevice.Items.IndexOf(_s.DeviceName);
        cbDevice.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private int PreferredRate => _predictor?.Info.Config.SampleRate ?? (int)numSr.Value;

    private void BtnMic_Click(object? sender, EventArgs e)
    {
        if (_mic.IsRunning)
        {
            _checking = false;
            UpdateLiveButtons();
            _mic.Stop();
            btnMic.Text = "🎤 Start microphone";
            return;
        }

        try
        {
            _mic.Start(cbDevice.SelectedIndex - 1, PreferredRate);
            btnMic.Text = "⏹ Stop microphone";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Microphone", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void BrowseModel()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Select a noise model",
            Filter = "Noise model (noise_model_*.zip)|*.zip|All files|*.*",
            InitialDirectory = Directory.Exists(Path.GetDirectoryName(_s.ModelPath) ?? "")
                ? Path.GetDirectoryName(_s.ModelPath)! : AppContext.BaseDirectory
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadModel(dlg.FileName);
    }

    private void LoadModel(string path)
    {
        try
        {
            var p = new SoundPredictor(path);
            _predictor = p;
            _fx = new FeatureExtractor(p.Info.Config);
            _s.ModelPath = path;
            _s.Save();

            lblModel.Text = $"Model: {Path.GetFileName(path)}   |   NG threshold {p.Info.NgThreshold:0.00}   |   " +
                            $"{p.Info.Config.SampleRate} Hz   |   trained on {p.Info.OkClips} OK + {p.Info.NgClips} NG clips";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load the model:\n\n" + ex.Message, "Model",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ─────────────────────────────────────────────────────────────
    //  Shared helpers
    // ─────────────────────────────────────────────────────────────
    private void PlayWav(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            _player?.Stop();
            _player = new System.Media.SoundPlayer(path);
            _player.Play();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Play", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string Inv(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    private static bool IsAudio(string file) =>
        new[] { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".aiff" }
            .Contains(Path.GetExtension(file).ToLowerInvariant());
}
