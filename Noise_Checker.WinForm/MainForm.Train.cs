namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  TRAIN MODEL TAB  -  runs SoundTrainer on <dataset>\OK and <dataset>\NG
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly Label lblDatasetTrain = new() { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(3, 4, 3, 3) };
    private readonly NumericUpDown numSr = new() { Minimum = 8000m, Maximum = 96000m, Increment = 1000m, Value = 22050m, Width = 100 };
    private readonly NumericUpDown numWindow = new() { Minimum = 0.2m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.25m, Value = 1m, Width = 100 };
    private readonly NumericUpDown numHop = new() { Minimum = 0.1m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.25m, Value = 0.5m, Width = 100 };
    private readonly NumericUpDown numRecall = new() { Minimum = 0.5m, Maximum = 1m, DecimalPlaces = 2, Increment = 0.01m, Value = 0.95m, Width = 100 };
    private readonly Button btnTrain = new() { Text = "🧠 Train model", Width = 220, Height = 38 };
    private readonly ProgressBar barTrain = new() { Style = ProgressBarStyle.Marquee, Width = 300, Height = 14, Visible = false };
    private readonly TextBox txtTrainLog = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.5f), Dock = DockStyle.Fill
    };

    private TabPage BuildTrainTab()
    {
        var tab = new TabPage("Train model");

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16)
        };

        top.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(3, 3, 3, 10),
            Text = "Trains on the sounds in the dataset folder (OK and NG). The test uses whole recordings the model has never seen, " +
                   "then picks the NG threshold that still catches the required share of NG clips. " +
                   "The new model is loaded automatically when training finishes."
        });

        var btnDatasetTrain = new Button { Text = "📁 Choose dataset folder...", AutoSize = true };
        btnDatasetTrain.Click += (_, _) => ChooseDataset();
        top.Controls.Add(btnDatasetTrain);
        top.Controls.Add(lblDatasetTrain);

        AddRow(top, "Sample rate (Hz)", numSr);
        AddRow(top, "Window length (seconds)", numWindow);
        AddRow(top, "Step between windows (seconds)", numHop);
        AddRow(top, "NG clips that must be caught (0.95 = 95%)", numRecall);

        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
        buttons.Controls.Add(btnTrain);
        buttons.Controls.Add(barTrain);
        top.Controls.Add(buttons);

        btnTrain.Click += BtnTrain_Click;

        tab.Controls.Add(txtTrainLog);
        tab.Controls.Add(top);
        return tab;
    }

    private void AppendTrainLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => AppendTrainLog(message)));
            return;
        }
        txtTrainLog.AppendText(message.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n");
    }

    private async void BtnTrain_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_s.DatasetRoot) || !Directory.Exists(_s.DatasetRoot))
        {
            ChooseDataset();
            if (string.IsNullOrWhiteSpace(_s.DatasetRoot)) return;
        }

        var cfg = new SoundConfig
        {
            SampleRate = (int)numSr.Value,
            WindowSeconds = (double)numWindow.Value,
            HopSeconds = (double)numHop.Value,
            MinNgRecall = (double)numRecall.Value
        };
        string root = _s.DatasetRoot;
        string outDir = Path.Combine(root, "Models");

        btnTrain.Enabled = false;
        barTrain.Visible = true;
        txtTrainLog.Clear();
        AppendTrainLog($"Training started {DateTime.Now:HH:mm:ss} ...");

        try
        {
            var result = await Task.Run(() => new SoundTrainer(cfg, AppendTrainLog).Train(root, outDir));
            AppendTrainLog("");
            AppendTrainLog(result.Report);

            LoadModel(result.ModelPath);
            MessageBox.Show(
                $"Training finished.\n\nModel: {Path.GetFileName(result.ModelPath)}\nNG threshold: {result.NgThreshold:0.00}\n\n" +
                "The model is loaded. If you changed the sample rate, stop and start the microphone.",
                "Training", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendTrainLog("ERROR: " + ex.Message);
            MessageBox.Show(ex.Message, "Training failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            btnTrain.Enabled = true;
            barTrain.Visible = false;
        }
    }
}
