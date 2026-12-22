using System.Diagnostics;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  TRAIN MODEL PAGE: runs SoundTrainer on <dataset>\OK and <dataset>\NG
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly Label lblDatasetPathTrain = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body(9.5f),
        ForeColor = Theme.Text,
        BackColor = Theme.Surface,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true
    };
    private readonly StatTile tileTrainOk = new() { Caption = "OK clips", Accent = Theme.Ok, Dock = DockStyle.Fill };
    private readonly StatTile tileTrainNg = new() { Caption = "NG clips", Accent = Theme.Ng, Dock = DockStyle.Fill };
    private readonly NumericUpDown numSr = new() { Minimum = 8000m, Maximum = 96000m, Increment = 1000m, Value = 22050m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numWindow = new() { Minimum = 0.2m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.25m, Value = 1m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numHop = new() { Minimum = 0.1m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.25m, Value = 0.5m, Font = Theme.Body(10f) };
    private readonly NumericUpDown numRecall = new() { Minimum = 0.5m, Maximum = 1m, DecimalPlaces = 2, Increment = 0.01m, Value = 0.95m, Font = Theme.Body(10f) };
    private readonly FlatButton btnTrain = new() { Text = "Train model", Font = Theme.Display(13f), Height = 54 };
    private readonly ProgressStrip progTrain = new() { Height = 10 };
    private readonly TextBox txtTrainLog = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Ink,
        ForeColor = Color.FromArgb(203, 213, 225),
        Font = Theme.Mono(9.5f)
    };
    private readonly StatTile tileResThr = new() { Caption = "NG threshold", Accent = Theme.Accent, Dock = DockStyle.Fill, Value = "-" };
    private readonly StatTile tileResClips = new() { Caption = "Clips used (OK + NG)", Accent = Theme.Info, Dock = DockStyle.Fill, Value = "-" };
    private readonly FlatButton btnOpenReport = new() { Text = "Open training report", Kind = FlatButton.Kinds.Secondary, Enabled = false, Dock = DockStyle.Fill };
    private string _lastReport = "";

    private Panel BuildTrainPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page, Visible = false };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Page };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 440f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Page };
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 210f));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 176f));

        // dataset
        var ds = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Dataset",
            Padding = new Padding(20, 52, 20, 14),
            Margin = new Padding(0, 0, 14, 14)
        };
        var d = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.Surface };
        d.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        d.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
        d.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        d.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        d.Controls.Add(lblDatasetPathTrain, 0, 0);
        var browse = new FlatButton { Text = "Choose ...", Kind = FlatButton.Kinds.Secondary, Dock = DockStyle.Fill, Margin = new Padding(8, 4, 0, 4) };
        browse.Click += (_, _) => ChooseDataset();
        d.Controls.Add(browse, 1, 0);
        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface };
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tileTrainOk.Margin = new Padding(0, 6, 8, 4);
        tileTrainNg.Margin = new Padding(8, 6, 0, 4);
        tiles.Controls.Add(tileTrainOk, 0, 0);
        tiles.Controls.Add(tileTrainNg, 1, 0);
        d.Controls.Add(tiles, 0, 1);
        d.SetColumnSpan(tiles, 2);
        ds.Controls.Add(d);
        left.Controls.Add(ds, 0, 0);

        // settings
        var st = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Training settings",
            Padding = new Padding(20, 52, 20, 14),
            Margin = new Padding(0, 0, 14, 14)
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Theme.Surface
        };
        flow.Controls.Add(Field("Sample rate (Hz)", numSr, 380, 42));
        flow.Controls.Add(Field("Window length (s)", numWindow, 380, 42));
        flow.Controls.Add(Field("Step between windows (s)", numHop, 380, 42));
        flow.Controls.Add(Field("NG clips that must be caught (0.95 = 95%)", numRecall, 380, 42));
        btnTrain.Width = 380;
        btnTrain.Margin = new Padding(0, 14, 0, 8);
        progTrain.Width = 380;
        flow.Controls.Add(btnTrain);
        flow.Controls.Add(progTrain);
        st.Controls.Add(flow);
        left.Controls.Add(st, 0, 1);

        // result
        var rs = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Last training",
            Padding = new Padding(20, 50, 20, 14),
            Margin = new Padding(0, 0, 14, 0)
        };
        var r = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.Surface };
        r.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        r.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        r.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        r.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        tileResThr.Margin = new Padding(0, 0, 8, 6);
        tileResClips.Margin = new Padding(8, 0, 0, 6);
        r.Controls.Add(tileResThr, 0, 0);
        r.Controls.Add(tileResClips, 1, 0);
        btnOpenReport.Margin = new Padding(0, 4, 0, 0);
        r.Controls.Add(btnOpenReport, 0, 1);
        r.SetColumnSpan(btnOpenReport, 2);
        rs.Controls.Add(r);
        left.Controls.Add(rs, 0, 2);

        root.Controls.Add(left, 0, 0);

        // log
        var log = new Card
        {
            Dock = DockStyle.Fill,
            Title = "Training log",
            Hint = "cross-validation and the final model",
            Padding = new Padding(14, 48, 14, 14),
            Margin = new Padding(0)
        };
        log.Controls.Add(txtTrainLog);
        root.Controls.Add(log, 1, 0);

        btnTrain.Click += BtnTrain_Click;
        btnOpenReport.Click += (_, _) =>
        {
            try
            {
                if (File.Exists(_lastReport))
                    Process.Start(new ProcessStartInfo(_lastReport) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Report"); }
        };

        page.Controls.Add(root);
        return page;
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
        progTrain.Busy = true;
        txtTrainLog.Clear();
        AppendTrainLog($"Training started {DateTime.Now:HH:mm:ss} ...");

        try
        {
            var result = await Task.Run(() => new SoundTrainer(cfg, AppendTrainLog).Train(root, outDir));
            AppendTrainLog("");
            AppendTrainLog(result.Report);

            LoadModel(result.ModelPath);
            _lastReport = Path.ChangeExtension(result.ModelPath, ".report.txt");
            btnOpenReport.Enabled = File.Exists(_lastReport);
            tileResThr.Value = result.NgThreshold.ToString("0.00");
            tileResClips.Value = _predictor != null ? $"{_predictor.Info.OkClips} + {_predictor.Info.NgClips}" : "-";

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
            progTrain.Busy = false;
        }
    }
}