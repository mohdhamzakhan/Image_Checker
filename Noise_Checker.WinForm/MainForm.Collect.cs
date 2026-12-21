namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  COLLECT SOUNDS TAB  -  records clips from the microphone straight into
//  <dataset>\OK  or  <dataset>\NG  (the folders the trainer reads)
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly RadioButton rbOk = new() { Text = "Record OK (normal) sound", AutoSize = true, Checked = true };
    private readonly RadioButton rbNg = new() { Text = "Record NG (bad) sound", AutoSize = true };
    private readonly NumericUpDown numClips = new() { Minimum = 1m, Maximum = 500m, Value = 20m, Width = 90 };
    private readonly NumericUpDown numClipSec = new() { Minimum = 1m, Maximum = 60m, DecimalPlaces = 1, Increment = 0.5m, Value = 4m, Width = 90 };
    private readonly NumericUpDown numGap = new() { Minimum = 0m, Maximum = 30m, DecimalPlaces = 1, Increment = 0.5m, Value = 1m, Width = 90 };
    private readonly Button btnCollect = new() { Text = "⏺ Start recording", Width = 220, Height = 38 };
    private readonly Button btnCollectStop = new() { Text = "⏹ Stop", Width = 120, Height = 38, Enabled = false };
    private readonly Label lblCollect = new() { AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) };
    private readonly Label lblDataset = new() { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(3, 4, 3, 3) };
    private readonly Label lblDatasetCounts = new() { AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(3, 10, 3, 3) };
    private CancellationTokenSource? _collectCts;

    private TabPage BuildCollectTab()
    {
        var tab = new TabPage("Collect sounds");
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(16)
        };

        p.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(3, 3, 3, 12),
            Text = "Build the training data here.\r\n" +
                   "1. Start the microphone (top bar) at the same place and gain you will use on the line.\r\n" +
                   "2. For OK: let the line run normally, choose OK, press Start - the app records clip after clip.\r\n" +
                   "3. For NG: make or play the bad noise, choose NG, press Start.\r\n" +
                   "Record many OK clips (80 or more, from different days and different parts) - they are the cheapest way to cut false alarms."
        });

        var btnDataset = new Button { Text = "📁 Choose dataset folder...", AutoSize = true };
        btnDataset.Click += (_, _) => ChooseDataset();
        p.Controls.Add(btnDataset);
        p.Controls.Add(lblDataset);
        p.Controls.Add(lblDatasetCounts);

        p.Controls.Add(rbOk);
        p.Controls.Add(rbNg);

        AddRow(p, "Number of clips", numClips);
        AddRow(p, "Seconds per clip", numClipSec);
        AddRow(p, "Pause between clips (seconds)", numGap);

        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(3, 14, 3, 3) };
        buttons.Controls.Add(btnCollect);
        buttons.Controls.Add(btnCollectStop);
        p.Controls.Add(buttons);
        p.Controls.Add(lblCollect);

        btnCollect.Click += BtnCollect_Click;
        btnCollectStop.Click += (_, _) => _collectCts?.Cancel();

        tab.Controls.Add(p);
        return tab;
    }

    private static void AddRow(FlowLayoutPanel p, string caption, Control c)
    {
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
        row.Controls.Add(new Label { Text = caption, Width = 230, Margin = new Padding(0, 6, 0, 0) });
        row.Controls.Add(c);
        p.Controls.Add(row);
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
        lblDataset.Text = _s.DatasetRoot;
        lblDatasetTrain.Text = _s.DatasetRoot;
        _s.Save();
        UpdateDatasetCounts();
    }

    private void UpdateDatasetCounts()
    {
        string root = _s.DatasetRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            lblDatasetCounts.Text = "Dataset folder not chosen yet.";
            return;
        }

        int CountOf(string cls)
        {
            string d = Path.Combine(root, cls);
            return Directory.Exists(d)
                ? Directory.GetFiles(d, "*.*", SearchOption.AllDirectories).Count(IsAudio)
                : 0;
        }
        lblDatasetCounts.Text = $"Clips in dataset:   OK {CountOf("OK")}     |     NG {CountOf("NG")}";
    }

    private async void BtnCollect_Click(object? sender, EventArgs e)
    {
        if (!_mic.IsRunning)
        {
            MessageBox.Show("Start the microphone first (top bar).", "Collect sounds",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_s.DatasetRoot))
        {
            ChooseDataset();
            if (string.IsNullOrWhiteSpace(_s.DatasetRoot)) return;
        }

        string cls = rbNg.Checked ? "NG" : "OK";
        string dir = Path.Combine(_s.DatasetRoot, cls);
        int n = (int)numClips.Value;
        double sec = (double)numClipSec.Value;
        double gap = (double)numGap.Value;

        _collectCts = new CancellationTokenSource();
        var ct = _collectCts.Token;
        btnCollect.Enabled = false;
        btnCollectStop.Enabled = true;

        try
        {
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= n && !ct.IsCancellationRequested; i++)
            {
                lblCollect.Text = $"Recording {cls} clip {i} of {n}  ({sec:0.#} s) ...";
                await Task.Delay(TimeSpan.FromSeconds(sec), ct);

                // saved at the microphone's own rate: nothing is thrown away, the trainer converts later
                var samples = _mic.GetLast(sec, _mic.CaptureRate);
                string path = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".wav");
                WavUtil.Save(path, samples, _mic.CaptureRate);
                UpdateDatasetCounts();

                if (gap > 0 && i < n)
                {
                    lblCollect.Text = $"Saved {i} of {n}. Next clip in {gap:0.#} s ...";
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
            btnCollect.Enabled = true;
            btnCollectStop.Enabled = false;
            UpdateDatasetCounts();
        }
    }
}
