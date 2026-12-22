using System.Globalization;
using System.Windows.Forms;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  Window shell: dark sidebar (navigation + active model), header with the
//  microphone controls, and four pages.
//  Pages live in MainForm.Live.cs / .Collect.cs / .Train.cs / .Logs.cs
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm : Form
{
    private readonly AppSettings _s;
    private readonly MicService _mic = new();
    private SoundPredictor? _predictor;
    private FeatureExtractor? _fx;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 100 };
    private bool _loadingUi;
    private System.Media.SoundPlayer? _player;
    private int _page = -1;

    private static string LogDir => Path.Combine(AppContext.BaseDirectory, "NoiseLogs");

    private static readonly string[] PageTitles = { "Live check", "Collect sounds", "Train model", "History" };
    private static readonly string[] PageSubs =
    {
        "Listen to the line and judge every cycle: OK, NG or Review",
        "Record normal (OK) and bad (NG) sounds straight into the training folders",
        "Teach the model from the recorded sounds and test it honestly",
        "Every NG and Review of a day, with the recorded clip to listen to"
    };

    // ── shell controls ──
    private readonly NavButton[] _nav = new NavButton[4];
    private readonly Panel[] _pages = new Panel[4];
    private readonly Panel pageHost = new() { Dock = DockStyle.Fill, BackColor = Theme.Page, Padding = new Padding(20, 18, 8, 6) };

    private readonly Label lblPageTitle = new()
    {
        AutoSize = true,
        Font = Theme.Display(19f),
        ForeColor = Theme.Text,
        Location = new Point(26, 11)
    };
    private readonly Label lblPageSub = new()
    {
        AutoSize = true,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Muted,
        Location = new Point(28, 48)
    };
    private readonly ComboBox cbDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Font = Theme.Body(10f) };
    private readonly FlatButton btnMic = new() { Text = "🎤  Start microphone", Width = 180, Height = 40 };
    private readonly LevelMeter meter = new() { Width = 230, Height = 26 };
    private readonly Label lblDb = new()
    {
        Width = 60,
        Height = 26,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = Theme.Mono(9.5f),
        ForeColor = Theme.Muted,
        Text = "-- dB"
    };

    private readonly Label lblModelName = new()
    {
        Width = 184,
        Height = 22,
        Font = Theme.Body(10f, FontStyle.Bold),
        ForeColor = Color.White,
        BackColor = Theme.Ink,
        Text = "No model loaded",
        AutoEllipsis = true,
        Location = new Point(24, 40)
    };
    private readonly Label lblModelInfo = new()
    {
        Width = 184,
        Height = 52,
        Font = Theme.Body(9f),
        ForeColor = Theme.InkText,
        BackColor = Theme.Ink,
        Location = new Point(24, 64),
        Text = "Train a model or load one."
    };

    public MainForm()
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "Noise Checker";
        Font = Theme.Body(9.75f);
        BackColor = Theme.Page;
        MinimumSize = new Size(1260, 780);
        Size = new Size(1460, 880);
        StartPosition = FormStartPosition.CenterScreen;

        _s = AppSettings.Load();

        _pages[0] = BuildLivePage();
        _pages[1] = BuildCollectPage();
        _pages[2] = BuildTrainPage();
        _pages[3] = BuildLogPage();
        foreach (var p in _pages) pageHost.Controls.Add(p);

        var header = BuildHeader();
        var sidebar = BuildSidebar();
        Controls.Add(pageHost);      // docking: fill first,
        Controls.Add(header);        // then the top bar,
        Controls.Add(sidebar);       // then the full-height sidebar

        _loadingUi = true;
        LoadDevices();
        ApplySettingsToUi();
        UpdateModeUi();
        _loadingUi = false;

        SetState(LiveState.Ready, "Load a model, start the microphone, then press Start checking.");
        UpdateCounts();
        ShowPage(0);

        btnMic.Click += BtnMic_Click;
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        Shown += (_, _) =>
        {
            if (File.Exists(_s.ModelPath)) LoadModel(_s.ModelPath);
            UpdateDatasetCounts();
        };

        FormClosing += (_, _) =>
        {
            _uiTimer.Stop();
            _mic.Stop();
            ReadSettingsFromUi();
            _s.Save();
        };

        ResumeLayout(true);
    }

    // ─────────────────────────────────────────────────────────────
    //  Sidebar
    // ─────────────────────────────────────────────────────────────
    private Control BuildSidebar()
    {
        var side = new Panel { Dock = DockStyle.Left, Width = 232, BackColor = Theme.Ink };

        side.Controls.Add(new Label
        {
            Text = "NOISE",
            AutoSize = true,
            Font = Theme.Display(24f),
            ForeColor = Color.White,
            BackColor = Theme.Ink,
            Location = new Point(24, 20)
        });
        side.Controls.Add(new Label
        {
            Text = "CHECKER",
            AutoSize = true,
            Font = Theme.Display(24f),
            ForeColor = Theme.AccentBright,
            BackColor = Theme.Ink,
            Location = new Point(24, 54)
        });
        side.Controls.Add(new Label
        {
            Text = "Acoustic inspection",
            AutoSize = true,
            Font = Theme.Body(9f),
            ForeColor = Theme.InkText,
            BackColor = Theme.Ink,
            Location = new Point(26, 96)
        });

        string[] titles = { "Live check", "Collect sounds", "Train model", "History" };
        string[] glyphs = { "◉", "●", "⚙", "☰" };
        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            var b = new NavButton
            {
                Text = titles[i],
                Glyph = glyphs[i],
                Location = new Point(0, 140 + i * 50),
                Size = new Size(232, 48),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            b.Click += (_, _) => ShowPage(idx);
            _nav[i] = b;
            side.Controls.Add(b);
        }

        // active model block (bottom)
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 176, BackColor = Theme.Ink };
        bottom.Paint += (_, e) =>
        {
            using var p = new Pen(Theme.InkLine);
            e.Graphics.DrawLine(p, 20, 0, bottom.Width - 20, 0);
        };
        bottom.Controls.Add(new Label
        {
            Text = "ACTIVE MODEL",
            AutoSize = true,
            Font = Theme.Body(8f, FontStyle.Bold),
            ForeColor = Theme.InkText,
            BackColor = Theme.Ink,
            Location = new Point(24, 18)
        });
        bottom.Controls.Add(lblModelName);
        bottom.Controls.Add(lblModelInfo);
        var btnLoad = new FlatButton
        {
            Text = "Load model...",
            Kind = FlatButton.Kinds.Dark,
            Location = new Point(24, 126),
            Size = new Size(184, 36)
        };
        btnLoad.Click += (_, _) => BrowseModel();
        bottom.Controls.Add(btnLoad);
        side.Controls.Add(bottom);
        return side;
    }

    // ─────────────────────────────────────────────────────────────
    //  Header (page title + microphone)
    // ─────────────────────────────────────────────────────────────
    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 80, BackColor = Theme.Surface };
        header.Paint += (_, e) =>
        {
            using var p = new Pen(Theme.Line);
            e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 0, 18, 0),
            BackColor = Theme.Surface
        };
        cbDevice.Margin = new Padding(0, 25, 10, 0);
        btnMic.Margin = new Padding(0, 20, 16, 0);
        meter.Margin = new Padding(0, 27, 0, 0);
        lblDb.Margin = new Padding(8, 27, 0, 0);
        right.Controls.AddRange(new Control[] { cbDevice, btnMic, meter, lblDb });

        header.Controls.Add(right);
        header.Controls.Add(lblPageTitle);
        header.Controls.Add(lblPageSub);
        return header;
    }

    private void ShowPage(int i)
    {
        if (i == _page) return;
        _page = i;
        for (int p = 0; p < _pages.Length; p++)
        {
            _pages[p].Visible = p == i;
            _nav[p].Active = p == i;
        }
        lblPageTitle.Text = PageTitles[i];
        lblPageSub.Text = PageSubs[i];
        meter.ShowTrigger = i == 0 && Mode == 1;
        if (i == 1) UpdateDatasetCounts();
        if (i == 3) LoadLog();
    }

    // ─────────────────────────────────────────────────────────────
    //  Settings <-> controls
    // ─────────────────────────────────────────────────────────────
    private static void SetNum(NumericUpDown n, double v) =>
        n.Value = (decimal)Math.Clamp(v, (double)n.Minimum, (double)n.Maximum);

    private void ApplySettingsToUi()
    {
        segMode.SelectedIndex = Math.Clamp(_s.ModeIndex, 0, 2);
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

        ShowDatasetPath();
    }

    private void ReadSettingsFromUi()
    {
        _s.ModeIndex = segMode.SelectedIndex < 0 ? 1 : segMode.SelectedIndex;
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

    private void UpdateMicButton()
    {
        bool on = _mic.IsRunning;
        btnMic.Text = on ? "■  Stop microphone" : "🎤  Start microphone";
        btnMic.Kind = on ? FlatButton.Kinds.Danger : FlatButton.Kinds.Primary;
        meter.Active = on;
    }

    private void BtnMic_Click(object? sender, EventArgs e)
    {
        if (_mic.IsRunning)
        {
            _checking = false;
            UpdateLiveButtons();
            _mic.Stop();
            UpdateMicButton();
            return;
        }

        try
        {
            _mic.Start(cbDevice.SelectedIndex - 1, PreferredRate);
            UpdateMicButton();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Microphone", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void BrowseModel()
    {
        string? dir = Path.GetDirectoryName(_s.ModelPath);
        using var dlg = new OpenFileDialog
        {
            Title = "Select a noise model",
            Filter = "Noise model (noise_model_*.zip)|*.zip|All files|*.*",
            InitialDirectory = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : AppContext.BaseDirectory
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

            lblModelName.Text = Path.GetFileName(path);
            lblModelInfo.Text =
                $"NG limit {p.Info.NgThreshold:0.00}  ·  {p.Info.Config.SampleRate / 1000.0:0.#} kHz\r\n" +
                $"Trained on {p.Info.OkClips} OK + {p.Info.NgClips} NG clips\r\n{p.Info.Created}";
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

    private static bool IsAudio(string file) =>
        new[] { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".aiff" }
            .Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <summary>A form row: caption on the left, input on the right.</summary>
    private static Control Field(string caption, Control input, int width = 296, int height = 44)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Width = width,
            Height = height,
            Margin = new Padding(0, 1, 0, 1),
            BackColor = Theme.Surface
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
        row.Controls.Add(new Label
        {
            Text = caption,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.Text,
            Font = Theme.Body(9.5f),
            BackColor = Theme.Surface
        }, 0, 0);
        input.Anchor = AnchorStyles.Right;
        input.Width = 94;
        row.Controls.Add(input, 1, 0);
        return row;
    }

    private static Label Section(string text, int width = 296) => new()
    {
        Text = text,
        AutoSize = false,
        Width = width,
        Height = 28,
        ForeColor = Theme.Muted,
        Font = Theme.Body(8.5f, FontStyle.Bold),
        TextAlign = ContentAlignment.BottomLeft,
        Margin = new Padding(0, 8, 0, 2),
        BackColor = Theme.Surface
    };
}