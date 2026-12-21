using System.Diagnostics;
using System.Globalization;

namespace Noise_Checker.WinForm;

// ─────────────────────────────────────────────────────────────────────────────
//  LOGS TAB  -  pick a date, see every NG / Review (and saved OK) of that day,
//  double-click a row to hear the recorded clip
// ─────────────────────────────────────────────────────────────────────────────
public sealed partial class MainForm
{
    private readonly DateTimePicker dtpLog = new() { Format = DateTimePickerFormat.Short, Width = 120 };
    private readonly ComboBox cbLogFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ListView lvLog = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
    private readonly Label lblLogSummary = new() { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 8, 0, 0), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };

    private TabPage BuildLogTab()
    {
        var tab = new TabPage("Logs");

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8) };
        var prev = new Button { Text = "◀", Width = 34 };
        var next = new Button { Text = "▶", Width = 34 };
        var refresh = new Button { Text = "⟳ Refresh", AutoSize = true };
        var play = new Button { Text = "▶ Play selected", AutoSize = true };
        var folder = new Button { Text = "📂 Open log folder", AutoSize = true };

        cbLogFilter.Items.AddRange(new object[] { "All", "NG", "REVIEW", "OK" });
        cbLogFilter.SelectedIndex = 0;

        bar.Controls.Add(MakeLabel("Date:"));
        bar.Controls.Add(prev);
        bar.Controls.Add(dtpLog);
        bar.Controls.Add(next);
        bar.Controls.Add(MakeLabel("Show:"));
        bar.Controls.Add(cbLogFilter);
        bar.Controls.Add(refresh);
        bar.Controls.Add(play);
        bar.Controls.Add(folder);

        lvLog.Columns.Add("Time", 80);
        lvLog.Columns.Add("Result", 80);
        lvLog.Columns.Add("NG score", 80);
        lvLog.Columns.Add("Unusual", 80);
        lvLog.Columns.Add("Peak (s)", 70);
        lvLog.Columns.Add("Mode", 110);
        lvLog.Columns.Add("Clip", 600);

        prev.Click += (_, _) => dtpLog.Value = dtpLog.Value.AddDays(-1);
        next.Click += (_, _) => dtpLog.Value = dtpLog.Value.AddDays(1);
        dtpLog.ValueChanged += (_, _) => LoadLog();
        cbLogFilter.SelectedIndexChanged += (_, _) => LoadLog();
        refresh.Click += (_, _) => LoadLog();
        play.Click += (_, _) =>
        {
            if (lvLog.SelectedItems.Count > 0) PlayWav(lvLog.SelectedItems[0].Tag as string);
        };
        lvLog.DoubleClick += (_, _) =>
        {
            if (lvLog.SelectedItems.Count > 0) PlayWav(lvLog.SelectedItems[0].Tag as string);
        };
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + LogDir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Logs"); }
        };

        tab.Controls.Add(lvLog);
        tab.Controls.Add(lblLogSummary);
        tab.Controls.Add(bar);
        return tab;
    }

    private void LoadLog()
    {
        string day = dtpLog.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path = Path.Combine(LogDir, day + ".csv");
        string filter = cbLogFilter.SelectedItem?.ToString() ?? "All";
        int total = 0, ng = 0, rev = 0, ok = 0;

        lvLog.BeginUpdate();
        lvLog.Items.Clear();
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
                    lvLog.Items.Add(new ListViewItem(new[]
                    {
                        c[0].Substring(11, 8), res, score.ToString("P0"), c[3] + "x", c[4], c[5], wav
                    })
                    {
                        Tag = wav,
                        BackColor = res == "NG" ? Color.FromArgb(255, 235, 238)
                                  : res == "REVIEW" ? Color.FromArgb(255, 243, 224) : Color.White
                    });
                }
            }
        }
        catch (Exception ex)
        {
            lblLogSummary.Text = "Could not read the log: " + ex.Message;
            lvLog.EndUpdate();
            return;
        }
        lvLog.EndUpdate();

        lblLogSummary.Text = File.Exists(path)
            ? $"{day}    logged events: {total}    |    NG {ng}    |    Review {rev}    |    saved OK clips {ok}"
            : $"{day}    no log for this date.";
    }
}
