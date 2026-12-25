using Image_Checker.Services;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using static Image_Checker.Services.IncrementalModelTrainer;
using Image_Checker.WinForm.Auth;


namespace Image_Checker.WinForm
{
    public partial class Form1 : Form
    {
        private Predictor _predictor;
        private List<ImageResult> _results = new();
        private string _basePath;
        private string _modelPath;
        private string _monitorBasePath;
        private IncrementalModelTrainer _incrementalTrainer;
        private CorrectionManager _correctionManager;
        private const string CONFIG_FILE = "app_config.txt";
        private Button btnManageCorrections;
        private SingleImagePredictor _singlePredictor;
        //Hamza 16-11-26
        //private FileSystemWatcher _folderWatcher;
        private string _monitoredFolder;
        private System.Windows.Forms.Timer _processingTimer;
        //Hamza 16-11-26
        //private Queue<string> _newImageQueue = new Queue<string>();
        private bool _isProcessingQueue = false;
        private float _ngThreshold = 0.5f;
        // Add these fields at the top of Form1 class
        private UsbLightController _usbLight;
        //private Label lblUsbLightStatus; // You'll need to add this to your form designer
        private UsbPortPowerController _usbPortController;

        private int _abnormalCount = 0;
        private int _criticalMissCount = 0;
        private int _falseAlarmCount = 0;
        private Size _trainingImageSize = new Size(224, 224); // default fallback

        private TorchImageChecker? _torchChecker;
        private OnnxImageChecker? _onnxChecker;

        private enum ModelType { MlNet, TorchSharp, Onnx, OneClass }
        private ModelType _activeModelType = ModelType.MlNet;
        private CnnIncrementalTrainer? _cnnIncrementalTrainer;
        private OneClassChecker? _oneClassChecker;
        private CheckCuda _checkCuda;
        string appDirectory = AppDomain.CurrentDomain.BaseDirectory;
        private static float NG_SURE = 0.80f;   // NG score at/above this = sure NG. Tune from your data.
        private int _reviewCount;              // borderline results in the current monitor session
        private static bool ReviewBandEnabled = false;
        private static float NgThresholdOverride = 0f;

        public Form1()
        {
            InitializeComponent();

            // Remove Duplicate Images
            var miDuplicates = new ToolStripMenuItem("🧹 Remove Duplicate Images...");
            miDuplicates.Click += (s, e) =>
            {
                using var f = new DuplicateCleanerForm(_basePath);
                f.ShowDialog(this);
            };

            menuFile.DropDownItems.Add(miDuplicates);


            var miReport = new ToolStripMenuItem("📈 Daily Report...");
            miReport.Click += (s, e) =>
            {
                using var f = new DailyReportForm(_profiles, predictionLogDir: null);
                f.ShowDialog(this);
            };
            menuFile.DropDownItems.Add(miReport);


            var miLogs = new ToolStripMenuItem("🗂️ Log Viewer...");
            miLogs.Click += (s, e) =>
            {
                var f = new LogViewerForm(rows =>
                {
                    int added = 0;
                    foreach (var r in rows)
                    {
                        if (_results.Any(x => x.ImagePath == r.ImagePath)) continue;
                        AddMonitoredRow(r);
                        added++;
                    }
                    lblStatus.Text = $"📥 {added} row(s) loaded from the log into the grid";
                });
                f.Show(this);
            };
            menuFile.DropDownItems.Add(miLogs);
            BuildSettingsMenu();
            EnsureMonitorSourcesButton();
            EnsureTimeFilter();
            LoadConfiguration();

            _usbLight = new UsbLightController();
            ApplyNoiseCheckerLayout();      // <-- new, last
        }

        private const float OK_NG_BELOW = 0.50f;     // OK score below this           -> NG
        private const float OK_SURE_FROM = 0.80f;    // OK score from this upwards    -> OK  

        private static string OkVerdict(float okScore) =>
                 okScore < OK_NG_BELOW ? "NG"
               : okScore < OK_SURE_FROM ? "Review"
               : "OK";

        private static string NgVerdict(float ngScore, float threshold)
        {
            float okScore = 1.0f - ngScore;
            return OkVerdict(okScore);
        }

        // Add USB light connection menu/button
        private void MenuConnectUsbLight_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            ConnectUsbLight();
        }
        private List<MonitorProfile> LoadMonitorProfilesForStatistics()
        {
            string configPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "monitor_profiles.json"
            );

            if (!File.Exists(configPath))
            {
                MessageBox.Show(
                    $"Configuration file not found:\n{configPath}",
                    "Statistics",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );

                return new List<MonitorProfile>();
            }

            string json = File.ReadAllText(configPath);

            return JsonSerializer.Deserialize<List<MonitorProfile>>(json)
                   ?? new List<MonitorProfile>();
        }

        private static (string Label, float Confidence) DecideFromScores(string[]? classNames, float[] scores, string predictedLabel)
        {
            if (classNames == null)
                return (predictedLabel, scores.Length == 0 ? 0f : scores.Max());

            int ng = Array.FindIndex(classNames, n => n.Equals("NG", StringComparison.OrdinalIgnoreCase));
            if (ng < 0 || ng >= scores.Length)
                return (predictedLabel, scores.Length == 0 ? 0f : scores.Max());

            int ok = Array.FindIndex(classNames, n => n.Equals("OK", StringComparison.OrdinalIgnoreCase));
            float ngScore = scores[ng];
            float okScore = ok >= 0 && ok < scores.Length ? scores[ok] : 1f - ngScore;   // two-class model: OK = 1 - NG

            // another class (for example NoPart) that beats both OK and NG keeps its label
            int other = -1;
            for (int i = 0; i < scores.Length; i++)
                if (i != ng && i != ok && (other < 0 || scores[i] > scores[other])) other = i;
            if (other >= 0 && other < classNames.Length && scores[other] >= Math.Max(okScore, ngScore))
                return (classNames[other], scores[other]);

            string verdict = OkVerdict(okScore);
            return verdict == "NG" ? ("NG", ngScore) : (verdict, okScore);
        }

        private void MenuCorrections_Click(object? sender, EventArgs e)
        {
            throw new NotImplementedException();
        }

        private void MenuManageCorrections_Click(object sender, EventArgs e)
        {
            OpenCorrectionsManager();
        }

        // ══════════════════════════════════════════════════════════════
        //  EVALUATE MODEL AGAINST REAL OK/NG DATA
        // ══════════════════════════════════════════════════════════════

        private string? PromptForFolder(string description)
        {
            using var dlg = new FolderBrowserDialog { Description = description };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.SelectedPath : null;
        }

        private void MenuEvaluateModel_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            if (_activeModelType == ModelType.MlNet)
            {
                MessageBox.Show(
                    "The Evaluate Model report currently covers the TorchSharp CNN, ONNX, " +
                    "and One-Class checkers. For the classical ML.NET model, use the existing " +
                    "Full Retrain / Quick Update reports, which already print accuracy metrics.",
                    "Not Available for This Model Type",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string? okFolder = PromptForFolder("Select the folder of known OK images to test against");
            if (okFolder == null) return;

            string? ngFolder = PromptForFolder("Select the folder of known NG images to test against");
            if (ngFolder == null) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                string report;
                switch (_activeModelType)
                {
                    case ModelType.OneClass:
                        if (_oneClassChecker == null)
                            throw new InvalidOperationException("No one-class model loaded.");
                        report = _oneClassChecker.Evaluate(okFolder, ngFolder).ToString();
                        break;

                    case ModelType.TorchSharp:
                        if (_torchChecker == null)
                            throw new InvalidOperationException("No TorchSharp model loaded.");
                        report = _torchChecker.Evaluate(okFolder, ngFolder).ToString();
                        break;

                    case ModelType.Onnx:
                        if (_onnxChecker == null)
                            throw new InvalidOperationException("No ONNX model loaded.");
                        report = _onnxChecker.Evaluate(okFolder, ngFolder).ToString();
                        break;

                    default:
                        throw new InvalidOperationException("Unsupported model type.");
                }

                MessageBox.Show(
                    $"Evaluation against real OK/NG images:\n\n{report}\n\n" +
                    "NG-Recall is the number that matters most for QC — it's the % of real " +
                    "defects the model actually catches.",
                    "Model Evaluation", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Evaluation failed:\n\n{ex.Message}",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void BtnManageCorrections_Click(object sender, EventArgs e)
        {
            OpenCorrectionsManager();
        }

        //private readonly HashSet<string> _seenImages = new(StringComparer.OrdinalIgnoreCase);
        //private DateTime _lastScanUtc = DateTime.MinValue;
        //private int _rootIgnoredCount = 0;
        //private int _rootIgnoredReported = 0;
        private void BtnTestUsbPortControl_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            Console.WriteLine("\n" + new string('=', 60));
            Console.WriteLine("STARTING USB PORT POWER CONTROL TEST");
            Console.WriteLine(new string('=', 60) + "\n");

            // Run full diagnostics
            UsbPortPowerController.RunDiagnostics();

            MessageBox.Show(
                "Diagnostic test complete!\n\n" +
                "Check the console output for detailed results.\n\n" +
                "If successful, you can proceed to test actual port control.",
                "Diagnostics Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void BtnCheckUsbSupport_Click(object sender, EventArgs e)
        {
            bool supported = UsbPortPowerController.IsSupported();

            if (supported)
            {
                MessageBox.Show(
                    "✅ USB Port Power Control MAY be supported!\n\n" +
                    "Hubs detected on your system.\n\n" +
                    "Note: Final confirmation requires actual testing.\n" +
                    "Not all hubs support per-port power control.",
                    "Possibly Supported",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    "❌ USB Port Power Control is NOT supported\n\n" +
                    "No USB hubs detected on your system.\n\n" +
                    "Recommended alternatives:\n" +
                    "• Arduino + Relay (most reliable)\n" +
                    "• USB smart plugs\n" +
                    "• DevCon tool for device disable/enable",
                    "Not Supported",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void BtnConnectUsbHub_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            if (_usbPortController != null && _usbPortController.IsConnected)
            {
                MessageBox.Show(
                    "Already connected to USB hub.\n\n" +
                    $"Device: {_usbPortController.DevicePath}",
                    "Already Connected",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            _usbPortController = new UsbPortPowerController();

            if (_usbPortController.AutoConnect())
            {
                MessageBox.Show(
                    $"✅ Connected to USB hub!\n\n" +
                    $"Device: {_usbPortController.DevicePath}\n\n" +
                    "You can now test port control.",
                    "Connection Successful",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    "❌ Failed to connect to USB hub\n\n" +
                    "Make sure you're running as Administrator!\n\n" +
                    "Right-click the application → Run as Administrator",
                    "Connection Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);

                _usbPortController?.Dispose();
                _usbPortController = null;
            }
        }

        private void BtnTestConnection_Click(object sender, EventArgs e)
        {
            if (_usbPortController == null || !_usbPortController.IsConnected)
            {
                MessageBox.Show(
                    "Not connected to USB hub.\n\n" +
                    "Click 'Connect to USB Hub' first.",
                    "Not Connected",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            bool valid = _usbPortController.TestConnection();

            if (valid)
            {
                MessageBox.Show(
                    "✅ Connection test PASSED!\n\n" +
                    $"Device: {_usbPortController.DevicePath}\n\n" +
                    "Connection is valid and ready for use.\n" +
                    "Check console for detailed info.",
                    "Test Passed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    "❌ Connection test FAILED\n\n" +
                    "Connection is not valid.\n" +
                    "Try reconnecting.",
                    "Test Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        //Hamza 16-11-26
        // Ready = nobody is still WRITING the file. Readers (antivirus, indexer, preview) are fine.
        //private static bool IsFileReady(string path)
        //{
        //    try
        //    {
        //        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        //        return fs.Length > 0;
        //    }
        //    catch (IOException) { return false; }
        //    catch (UnauthorizedAccessException) { return false; }
        //}
        //Hamza 16-11-26
        //private bool TryEnqueueImage(string fullPath, string source)
        //{
        //    var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        //    if (ext != ".jpg" && ext != ".jpeg" && ext != ".png" && ext != ".bmp")
        //    {
        //        if (source != "scan")
        //            LogMonitor($"IGNORED (unsupported type '{ext}'): {fullPath}");
        //        return false;
        //    }

        //    var parent = Path.GetDirectoryName(fullPath);
        //    var root = _monitoredFolder;
        //    if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(root) ||
        //        string.Equals(parent.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'),
        //                      StringComparison.OrdinalIgnoreCase))
        //    {
        //        if (source != "scan")
        //        {
        //            Interlocked.Increment(ref _rootIgnoredCount);
        //            LogMonitor($"IGNORED (file is in the monitored root, not in a class subfolder): {fullPath}");
        //        }
        //        return false;
        //    }

        //    lock (_newImageQueue)
        //    {
        //        if (!_seenImages.Add(fullPath)) return false;   // already queued or processed
        //        _newImageQueue.Enqueue(fullPath);
        //    }
        //    LogMonitor($"QUEUED ({source}): {fullPath}");
        //    return true;
        //}

        // Remember what is already in the folder so only NEW images are predicted
        //Hamza 16-11-26
        //private void SeedSeenImages()
        //{
        //    lock (_newImageQueue)
        //    {
        //        _seenImages.Clear();
        //        try
        //        {
        //            foreach (var f in Directory.EnumerateFiles(_monitoredFolder!, "*.*", SearchOption.AllDirectories))
        //                _seenImages.Add(f);
        //        }
        //        catch (Exception ex) { LogMonitor($"SEED ERROR: {ex.Message}"); }
        //    }
        //}

        // Safety net in case the FileSystemWatcher misses events
        //Hamza 16-11-26
        //private void ScanForNewImages()
        //{
        //    if (string.IsNullOrEmpty(_monitoredFolder) || !Directory.Exists(_monitoredFolder)) return;

        //    var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        //    try
        //    {
        //        foreach (var f in Directory.EnumerateFiles(_monitoredFolder, "*.*", SearchOption.AllDirectories))
        //        {
        //            present.Add(f);
        //            TryEnqueueImage(f, "scan");
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        LogMonitor($"SCAN ERROR: {ex.Message}");
        //        return;
        //    }

        //    // forget deleted files so a re-created file with the same name is predicted again
        //    lock (_newImageQueue) { _seenImages.RemoveWhere(p => !present.Contains(p)); }
        //}
        //Hamza 16-11-26
        //private void OnNewImageDetected(object sender, FileSystemEventArgs e)
        //{
        //    LogMonitor($"EVENT {e.ChangeType}: {e.FullPath}");
        //    TryEnqueueImage(e.FullPath, "watcher");
        //}
        //Hamza 16-11-26
        //private void OnImageRenamed(object sender, RenamedEventArgs e)
        //{
        //    LogMonitor($"EVENT Renamed: {e.OldFullPath} -> {e.FullPath}");
        //    TryEnqueueImage(e.FullPath, "watcher-rename");
        //}
        //Hamza 16-11-26
        //private void OnImageDeleted(object sender, FileSystemEventArgs e)
        //{
        //    lock (_newImageQueue) { _seenImages.Remove(e.FullPath); }
        //}
        //Hamza 16-11-26
        //private void OnWatcherError(object sender, ErrorEventArgs e)
        //{
        //    LogMonitor($"WATCHER ERROR: {e.GetException().Message} (the 5 s rescan keeps monitoring working)");
        //}

        //Hamza 16-11-26
        // TEMP: lets you see timings/errors, since Console output is invisible in a WinExe
        //private static void LogMonitor(string message)
        //{
        //    try
        //    {
        //        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "monitor.log"),
        //            $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        //    }
        //    catch { }
        //}

        //Hamza 16-11-26
        /// Adds one monitored image to the grid with ONE grid refresh (not five).
        //private void AddMonitoredRow(ImageResult row)
        //{
        //    string? selectedPath = grid.SelectedRows.Count > 0
        //        ? grid.SelectedRows[0].Cells["ImagePath"].Value?.ToString()
        //        : null;

        //    _results.Add(row);

        //    // Rebuild the filter lists only when a new folder/label appears
        //    bool newFolder = !cbFolderFilter.Items.Contains(row.Subfolder ?? "");
        //    bool newLabel = !cbPredFilter.Items.Contains(row.PredictedLabel ?? "");
        //    if (newFolder || newLabel)
        //        PopulateFilters();
        //    else
        //        ApplyFilters(this, EventArgs.Empty);   // one refresh, honouring current filters

        //    PopulateCorrectionComboBox();

        //    if (selectedPath != null)
        //    {
        //        // keep the row the operator is working on
        //        foreach (DataGridViewRow r in grid.Rows)
        //        {
        //            if (r.Cells["ImagePath"].Value?.ToString() == selectedPath)
        //            {
        //                r.Selected = true;
        //                break;
        //            }
        //        }
        //    }
        //    else if (grid.Rows.Count > 0)
        //    {
        //        grid.ClearSelection();   // binding auto-selects row 0; undo that
        //        try { grid.FirstDisplayedScrollingRowIndex = grid.Rows.Count - 1; }
        //        catch { /* grid too small to scroll - ignore */ }
        //    }
        //}

        private void BtnCyclePort_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            if (_usbPortController == null || !_usbPortController.IsConnected)
            {
                MessageBox.Show(
                    "Not connected to USB hub.\n\n" +
                    "Click 'Connect to USB Hub' first.",
                    "Not Connected",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            // Get port number from user
            var inputDialog = new Form
            {
                Text = "Enter USB Port Number",
                Width = 400,
                Height = 200,
                StartPosition = FormStartPosition.CenterParent
            };

            var label = new Label
            {
                Text = "Enter the USB port number to cycle (1-8):\n\n" +
                       "⚠️ WARNING: This will disconnect any device on that port!\n" +
                       "The device should reconnect automatically.",
                AutoSize = false,
                Width = 350,
                Height = 80,
                Left = 20,
                Top = 20
            };

            var textBox = new TextBox
            {
                Text = "1",
                Left = 20,
                Top = 110,
                Width = 100
            };

            var buttonOk = new Button
            {
                Text = "Cycle Port",
                Left = 130,
                Top = 105,
                DialogResult = DialogResult.OK
            };

            var buttonCancel = new Button
            {
                Text = "Cancel",
                Left = 230,
                Top = 105,
                DialogResult = DialogResult.Cancel
            };

            inputDialog.Controls.AddRange(new Control[] { label, textBox, buttonOk, buttonCancel });
            inputDialog.AcceptButton = buttonOk;
            inputDialog.CancelButton = buttonCancel;

            if (inputDialog.ShowDialog() == DialogResult.OK)
            {
                if (int.TryParse(textBox.Text, out int portNumber))
                {
                    if (portNumber < 1 || portNumber > 8)
                    {
                        MessageBox.Show(
                            "Invalid port number.\n\n" +
                            "Please enter a number between 1 and 8.",
                            "Invalid Input",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    // Final confirmation
                    var confirm = MessageBox.Show(
                        $"⚠️ CONFIRM PORT CYCLE\n\n" +
                        $"You are about to cycle USB port {portNumber}.\n\n" +
                        $"This will:\n" +
                        $"• Disconnect any device on port {portNumber}\n" +
                        $"• The device should reconnect in 2-3 seconds\n\n" +
                        $"Do NOT cycle ports with:\n" +
                        $"• Keyboard or mouse\n" +
                        $"• Critical storage devices\n\n" +
                        $"Continue?",
                        "Confirm Port Cycle",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (confirm == DialogResult.Yes)
                    {
                        lblStatus.Text = $"⚡ Cycling USB port {portNumber}...";
                        Application.DoEvents();

                        bool success = _usbPortController.CyclePort(portNumber);

                        if (success)
                        {
                            lblStatus.Text = $"✅ USB port {portNumber} cycled successfully";
                            MessageBox.Show(
                                $"✅ Port {portNumber} cycled successfully!\n\n" +
                                "The device should reconnect automatically.\n" +
                                "Check the console for detailed output.",
                                "Success",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            lblStatus.Text = $"❌ Failed to cycle USB port {portNumber}";
                            MessageBox.Show(
                                $"❌ Failed to cycle port {portNumber}\n\n" +
                                "Possible reasons:\n" +
                                "• Port number doesn't exist\n" +
                                "• Hub doesn't support per-port control\n" +
                                "• Insufficient permissions\n" +
                                "• Wrong hub selected\n\n" +
                                "Check console for error details.\n\n" +
                                "Try using Arduino + Relay instead.",
                                "Failed",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
                        }
                    }
                }
                else
                {
                    MessageBox.Show(
                        "Invalid port number format.\n\n" +
                        "Please enter a valid number.",
                        "Invalid Input",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
        }

        private void BtnDisconnectUsbHub_Click(object sender, EventArgs e)
        {
            if (_usbPortController == null)
            {
                MessageBox.Show("Not connected.", "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _usbPortController.Dispose();
            _usbPortController = null;

            lblStatus.Text = "⏹️ Disconnected from USB hub";
            MessageBox.Show(
                "Disconnected from USB hub.",
                "Disconnected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }


        private void ConnectUsbLight()
        {
            if (_usbLight.IsConnected)
            {
                MessageBox.Show("USB Light is already connected.",
                    "Already Connected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Try to connect
            bool connected = _usbLight.Connect();

            if (connected)
            {
                lblUsbLightStatus.Text = $"💡 USB Light: Connected ({_usbLight.PortName})";
                lblUsbLightStatus.BackColor = Color.FromArgb(220, 255, 220); // Light green

                // Test blink
                MessageBox.Show(
                    $"USB Light connected successfully on {_usbLight.PortName}!\n\n" +
                    "The light will blink 3 times to confirm.",
                    "Connection Successful",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                _usbLight.Blink(3);
            }
            else
            {
                lblUsbLightStatus.Text = "💡 USB Light: Not Connected";
                lblUsbLightStatus.BackColor = Color.FromArgb(255, 220, 220); // Light red

                MessageBox.Show(
                    "Failed to connect USB light.\n\n" +
                    "Troubleshooting:\n" +
                    "• Check if USB device is plugged in\n" +
                    "• Verify COM port is available\n" +
                    "• Check device drivers are installed\n" +
                    "• Try reconnecting the USB device",
                    "Connection Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void OpenCorrectionsManager()
        {
            if (!AdminAuth.Require(this)) return;
            if (string.IsNullOrEmpty(_basePath))
            {
                MessageBox.Show(
                    "Base path not configured.\n\n" +
                    "Please load a model or configure the base path from the Settings menu.",
                    "Configuration Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            var correctionsPath = Path.Combine(_basePath, "corrections.csv");
            if (!File.Exists(correctionsPath))
            {
                var result = MessageBox.Show(
                    "No corrections file found.\n\n" +
                    "Would you like to create an empty corrections file?",
                    "No Corrections",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (result == DialogResult.Yes)
                {
                    try
                    {
                        File.WriteAllLines(correctionsPath, new[]
                        {
                    "Timestamp,ImagePath,OriginalLabel,Confidence,CorrectedLabel"
                });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to create corrections file:\n{ex.Message}",
                            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }
                else
                {
                    return;
                }
            }

            // Open the Corrections Manager form
            var managerForm = new CorrectionsManagerForm(_basePath);
            managerForm.FormClosed += (s, e) =>
            {
                // Refresh correction count after closing the manager
                UpdateCorrectionCount();
            };
            managerForm.ShowDialog(this);
        }
        private void LoadConfiguration()
        {
            try
            {
                if (File.Exists(CONFIG_FILE))
                {
                    var lines = File.ReadAllLines(CONFIG_FILE);
                    foreach (var line in lines)
                    {
                        var parts = line.Split('=', 2);
                        if (parts.Length != 2) continue;

                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        if (key.Equals("BasePath", StringComparison.OrdinalIgnoreCase))
                            _basePath = value;
                        else if (key.Equals("ModelPath", StringComparison.OrdinalIgnoreCase))
                            _modelPath = value;
                        else if (key.Equals("MonitorBasePath", StringComparison.OrdinalIgnoreCase) ||
                                 key.Equals("ModelBasePath", StringComparison.OrdinalIgnoreCase))
                            _monitorBasePath = value;
                        else if (key.Equals("EnableReviewBand", StringComparison.OrdinalIgnoreCase))
                            ReviewBandEnabled = value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
                        else if (key.Equals("NgSure", StringComparison.OrdinalIgnoreCase) &&
                                 float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ns) &&
                                 ns > 0f && ns < 1f)
                            NG_SURE = ns;
                        else if (key.Equals("NgThresholdOverride", StringComparison.OrdinalIgnoreCase) &&
                                 float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var nto) &&
                                 nto >= 0f && nto < 1f)
                            NgThresholdOverride = nto;
                    }
                }

                // If config doesn't exist or is incomplete, prompt user
                if (string.IsNullOrEmpty(_basePath) || string.IsNullOrEmpty(_modelPath))
                {
                    ShowSetupDialog();
                }
                else
                {
                    LoadModel();
                }
            }
            catch (Exception ex)
            {
                lblStatus.Text = $"❌ Configuration load failed: {ex.Message}";
            }
        }

        private void MenuVerifySetup_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            if (string.IsNullOrEmpty(_basePath))
            {
                MessageBox.Show("Base path not configured.", "Setup Check",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var checks = new StringBuilder();
            checks.AppendLine("🔍 TRUE INCREMENTAL LEARNING SETUP CHECK\n");

            // Check 1: Model exists
            bool hasModel = !string.IsNullOrEmpty(_modelPath) && File.Exists(_modelPath);
            checks.AppendLine(hasModel
                ? "✅ Model loaded: " + Path.GetFileName(_modelPath)
                : "❌ No model loaded");

            // Check 2: images.csv exists
            var csvPath = Path.Combine(_basePath, "images.csv");
            bool hasCsv = File.Exists(csvPath);
            checks.AppendLine(hasCsv
                ? "✅ Original training data found (images.csv)"
                : "❌ Missing images.csv - True incremental will not work!");

            // Check 3: corrections.csv exists
            var correctionsPath = Path.Combine(_basePath, "corrections.csv");
            bool hasCorrections = File.Exists(correctionsPath);
            int correctionCount = hasCorrections ? _correctionManager.GetCorrectionCount() : 0;
            checks.AppendLine(hasCorrections
                ? $"✅ Corrections file exists ({correctionCount} pending)"
                : "ℹ️ No corrections yet");

            // Overall status
            checks.AppendLine();
            if (hasModel && hasCsv)
            {
                checks.AppendLine("✅ READY FOR TRUE INCREMENTAL LEARNING!");
            }
            else if (hasModel && !hasCsv)
            {
                checks.AppendLine("⚠️ WARNING: Missing original training data");
                checks.AppendLine($"\nTo fix: Copy images.csv to:\n{_basePath}");
            }
            else
            {
                checks.AppendLine("❌ Setup incomplete - load a model first");
            }

            MessageBox.Show(checks.ToString(), "Setup Verification",
                MessageBoxButtons.OK,
                hasModel && hasCsv ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        private void ShowSetupDialog()
        {
            var result = MessageBox.Show(
                "No model configuration found.\n\n" +
                "Would you like to:\n" +
                "• YES: Build a new model\n" +
                "• NO: Select an existing model",
                "Initial Setup",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
            {
                OpenModelBuilder();
            }
            else if (result == DialogResult.No)
            {
                SelectExistingModel();
            }
        }

        private void SelectExistingModel()
        {
            if (!AdminAuth.Require(this)) return;
            using var dialog = new OpenFileDialog
            {
                Filter = "All Supported Models (*.zip;*.bin;*.onnx)|*.zip;*.bin;*.onnx" +
                         "|ML.NET Model (*.zip)|*.zip" +
                         "|TorchSharp Model (*.bin)|*.bin" +
                         "|ONNX Model (*.onnx)|*.onnx",
                Title = "Select Trained Model"
            };

            if (dialog.ShowDialog() != DialogResult.OK) return;

            var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();

            // Dispose previous checkers
            _torchChecker?.Dispose(); _torchChecker = null;
            _onnxChecker?.Dispose(); _onnxChecker = null;

            try
            {
                switch (ext)
                {
                    case ".zip":
                        _modelPath = dialog.FileName;
                        _basePath = Path.GetDirectoryName(_modelPath)!;
                        _activeModelType = ModelType.MlNet;
                        SaveConfiguration();
                        InitializeTrainer();
                        LoadModel();               // existing method, untouched
                        break;

                    // In SelectExistingModel, inside the ".bin" case,
                    // read the sidecar to decide which checker to use:
                    case ".bin":
                        {
                            var jsonPath = Path.ChangeExtension(dialog.FileName, ".json");
                            bool isOneClass = false;
                            if (File.Exists(jsonPath))
                            {
                                var doc = System.Text.Json.JsonDocument.Parse(
                                    File.ReadAllText(jsonPath));
                                if (doc.RootElement.TryGetProperty(
                                        "ModelType", out var mt) &&
                                    mt.GetString() == "OneClassAutoencoder")
                                    isOneClass = true;
                            }

                            if (isOneClass)
                            {
                                _oneClassChecker?.Dispose();
                                _oneClassChecker = new OneClassChecker(dialog.FileName);
                                _activeModelType = ModelType.OneClass;
                                lblStatus.Text =
                                    $"✅ One-Class model loaded: " +
                                    $"{Path.GetFileName(dialog.FileName)}";
                            }
                            else
                            {
                                _torchChecker?.Dispose();
                                _torchChecker = new TorchImageChecker(dialog.FileName);
                                _activeModelType = ModelType.TorchSharp;
                                lblStatus.Text =
                                    $"✅ TorchSharp model loaded: " +
                                    $"{Path.GetFileName(dialog.FileName)}";
                            }

                            _modelPath = dialog.FileName;
                            _basePath = Path.GetDirectoryName(_modelPath)!;
                            LoadSidecarConfig(dialog.FileName);
                            SaveConfiguration();
                            break;
                        }

                    case ".onnx":
                        _onnxChecker = new OnnxImageChecker(dialog.FileName);
                        _modelPath = dialog.FileName;
                        _basePath = Path.GetDirectoryName(_modelPath)!;
                        _activeModelType = ModelType.Onnx;
                        LoadSidecarConfig(dialog.FileName);
                        // Inside the ".bin" and ".onnx" cases, after LoadSidecarConfig():
                        RebuildCnnIncrementalTrainer();
                        SaveConfiguration();
                        lblStatus.Text = $"✅ ONNX model loaded: {Path.GetFileName(_modelPath)}";
                        break;

                    default:
                        MessageBox.Show("Unsupported model format.", "Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                }

                InitializeTrainer();
            }
            catch (Exception ex)
            {
                lblStatus.Text = $"❌ Model load failed: {ex.Message}";
                MessageBox.Show($"Failed to load model:\n\n{ex.Message}",
                    "Load Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        private void RebuildCnnIncrementalTrainer()
        {
            string arch = "MiniCNN";
            var jsonPath = Path.ChangeExtension(_modelPath, ".json");
            if (File.Exists(jsonPath))
            {
                try
                {
                    var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
                    if (doc.RootElement.TryGetProperty("Architecture", out var a))
                        arch = a.GetString() ?? "MiniCNN";
                }
                catch { }
            }

            var config = new CnnTrainer.CnnConfig
            {
                Architecture = arch,
                ImageWidth = _trainingImageSize.Width,
                ImageHeight = _trainingImageSize.Height,
                Epochs = 20,
                BatchSize = 16,
                LearningRate = 0.001f,
                Augment = true,
                FlipProbability = 0.0,      // 0 = never flip; use 0.5 only if the part can appear mirrored
                EarlyStopPatience = 5
            };

            _cnnIncrementalTrainer = new CnnIncrementalTrainer(
                _basePath,
                config,
                _roiRect,
                msg => AppendLog(msg));
        }

        /// <summary>
        /// Thread-safe log writer for Form1.
        /// Writes to Console (captured by TextBoxWriter) and updates lblStatus.
        /// </summary>
        private void AppendLog(string msg)
        {
            if (InvokeRequired)
            {
                Invoke(new Action(() => AppendLog(msg)));
                return;
            }

            // Console output is already redirected to your RichTextBox via TextBoxWriter
            Console.WriteLine(msg);

            // Also push the last line to lblStatus so the user sees live progress
            if (!string.IsNullOrWhiteSpace(msg))
                lblStatus.Text = msg.Length > 120 ? msg[..120] + "…" : msg;
        }
        private void LoadSidecarConfig(string modelPath)
        {
            RoiMask.Enabled = RoiMask.ReadFlag(modelPath);
            var jsonPath = Path.ChangeExtension(modelPath, ".json");
            if (!File.Exists(jsonPath)) return;

            try
            {
                var cfg = System.Text.Json.JsonSerializer.Deserialize<RoiConfig>(
                    File.ReadAllText(jsonPath),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (cfg == null) return;

                _roiRect = new Rectangle(cfg.RoiX, cfg.RoiY, cfg.RoiW, cfg.RoiH);
                _trainingImageSize = new Size(
                    cfg.ImageWidth > 0 ? cfg.ImageWidth : 224,
                    cfg.ImageHeight > 0 ? cfg.ImageHeight : 224);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Could not read sidecar config: {ex.Message}");
            }
        }

        /// <summary>
        /// Routes inference to whichever engine owns the active model.
        /// Returns (label, confidence) exactly like PredictWithConfidence.
        /// </summary>
        private (string Label, float Confidence) PredictAny(string imagePath)
        {
            switch (_activeModelType)
            {
                case ModelType.TorchSharp:
                    {
                        if (_torchChecker == null)
                            throw new InvalidOperationException("TorchSharp model not loaded.");
                        var tp = _torchChecker.Predict(imagePath);
                        return TorchWithReview(tp, NG_SURE, _ngThreshold);
                    }

                case ModelType.Onnx:
                    {
                        if (_onnxChecker == null)
                            throw new InvalidOperationException("ONNX model not loaded.");
                        var op = _onnxChecker.Predict(imagePath);
                        return (op.Label, op.Confidence);
                    }

                case ModelType.OneClass:
                    {
                        if (_oneClassChecker == null)
                            throw new InvalidOperationException("One-class model not loaded.");
                        var ocp = _oneClassChecker.Predict(imagePath);
                        return (ocp.Label, ocp.Confidence);
                    }

                default: // MlNet
                    if (_predictor == null) throw new InvalidOperationException("ML.NET model not loaded.");
                    return PredictMlNetWithLimit(imagePath);
            }
        }
        private (string Label, float Confidence) PredictMlNetWithLimit(string imagePath)
        {
            var s = _predictor.PredictScores(imagePath);
            return DecideFromScores(s.ClassNames, s.Scores, s.PredictedLabel);
        }

        private static float ReadNgThreshold(string modelPath)
        {
            if (NgThresholdOverride > 0f && NgThresholdOverride < 1f) return NgThresholdOverride;
            try
            {
                var json = Path.ChangeExtension(modelPath, ".json");
                if (!File.Exists(json)) return 0.5f;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json));
                if (doc.RootElement.TryGetProperty("NgThreshold", out var t) && t.TryGetSingle(out var f) && f > 0f && f < 1f)
                    return f;
            }
            catch { }
            return 0.5f;
        }
        private void SaveConfiguration()
        {
            File.WriteAllLines(CONFIG_FILE, new[]
            {
                $"BasePath={_basePath}",
                $"ModelPath={_modelPath}",
                $"MonitorBasePath={_monitorBasePath}",
                $"EnableReviewBand={(ReviewBandEnabled ? "true" : "false")}",
                $"NgSure={NG_SURE.ToString("0.00", CultureInfo.InvariantCulture)}",
                $"NgThresholdOverride={NgThresholdOverride.ToString("0.00", CultureInfo.InvariantCulture)}",
            });
        }

        private void InitializeTrainer()
        {
            if (!string.IsNullOrEmpty(_basePath))
            {

                var config = new RoiConfig
                {
                    RoiX = _roiRect.X,
                    RoiY = _roiRect.Y,
                    RoiW = _roiRect.Width,
                    RoiH = _roiRect.Height,
                    ImageWidth = _trainingImageSize.Width,
                    ImageHeight = _trainingImageSize.Height
                };

                _incrementalTrainer = new IncrementalModelTrainer(new Microsoft.ML.MLContext(), _basePath, config);
                _correctionManager = new CorrectionManager(_basePath);
            }
        }

        private void LoadModel()
        {
            try
            {
                if (string.IsNullOrEmpty(_modelPath) || !File.Exists(_modelPath))
                {
                    lblStatus.Text = "❌ Model file not found. Please configure.";
                    return;
                }

                _predictor = new Predictor(_modelPath);
                lblStatus.Text = $"✅ Model loaded: {Path.GetFileName(_modelPath)}";
                InitializeTrainer();

                var cfgPath = Path.ChangeExtension(_modelPath, ".json");
                if (File.Exists(cfgPath))
                {
                    var json = File.ReadAllText(cfgPath);
                    var cfg = System.Text.Json.JsonSerializer.Deserialize<RoiConfig>(json);
                    _roiRect = new Rectangle(cfg.RoiX, cfg.RoiY, cfg.RoiW, cfg.RoiH);
                    _trainingImageSize = new Size(cfg.ImageWidth, cfg.ImageHeight);
                    _ngThreshold = ReadNgThreshold(_modelPath);
                    RoiMask.Enabled = RoiMask.ReadFlag(_modelPath);
                }
            }
            catch (Exception ex)
            {
                lblStatus.Text = $"❌ Model load failed: {ex.Message}";
            }
        }

        private string PreprocessForPrediction(string imagePath)
        {
            // If ROI is not set, just use original
            if (_roiRect == Rectangle.Empty)
                return imagePath;

            using var bmp = new Bitmap(imagePath);

            int x = Math.Max(0, Math.Min(_roiRect.X, bmp.Width - _roiRect.Width));
            int y = Math.Max(0, Math.Min(_roiRect.Y, bmp.Height - _roiRect.Height));
            var safeRoi = new Rectangle(
                x,
                y,
                Math.Min(_roiRect.Width, bmp.Width),
                Math.Min(_roiRect.Height, bmp.Height));

            using var cropped = RoiMask.Replace(bmp.Clone(safeRoi, bmp.PixelFormat));

            using var resized = new Bitmap(cropped, _trainingImageSize);

            // Here you could also resize to training size if needed

            string tmpPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
            cropped.Save(tmpPath, System.Drawing.Imaging.ImageFormat.Png);
            return tmpPath;
        }


        // === Menu Actions ===
        private void MenuBuildModel_Click(object sender, EventArgs e)
        {
            OpenModelBuilder();
        }

        private void OpenModelBuilder()
        {
            if (!AdminAuth.Require(this)) return;
            var builderForm = new ModelBuilderForm();
            builderForm.ShowDialog();

            // After building, prompt to load the new model
            var result = MessageBox.Show(
                "Model training completed. Load the new model?",
                "Load Model",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
            {
                SelectExistingModel();
            }
        }

        private void MenuSelectModel_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            LoadConfiguration();
            SelectExistingModel();
        }

        private void MenuChangeBasePath_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select base folder for corrections and incremental training"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                _basePath = dialog.SelectedPath;
                SaveConfiguration();
                InitializeTrainer();
                MessageBox.Show($"Base path updated to:\n{_basePath}", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // === Folder selection and prediction ===
        private void BtnSelectFolder_Click(object sender, EventArgs e)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select folder containing subfolders with images to classify"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                ProcessImages(dialog.SelectedPath);
            }
        }
        private void ProcessImages(string rootFolder)
        {
            bool hasModel = _activeModelType == ModelType.MlNet ? _predictor != null
                          : _activeModelType == ModelType.TorchSharp ? _torchChecker != null
                          : _activeModelType == ModelType.OneClass ? _oneClassChecker != null
                          : _onnxChecker != null;

            if (!hasModel)
            {
                MessageBox.Show("Model not loaded. Please configure a model first.",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _checkCuda = new CheckCuda();

            lblStatus.Text = "🔍 Scanning folders...";
            Application.DoEvents();

            // Use SearchOption.AllDirectories to catch images in the root folder AND subfolders
            var imageFiles = Directory.GetFiles(rootFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (!imageFiles.Any())
            {
                MessageBox.Show("No images found in the selected folder or its subfolders.",
                    "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                lblStatus.Text = "❌ No images found";
                return;
            }

            _results.Clear();
            lblStatus.Text = $"📊 Found {imageFiles.Count} images. Starting prediction...";
            Application.DoEvents();

            int processed = 0;
            var startTime = DateTime.Now;

            foreach (var file in imageFiles)
            {
                string subfolder = new DirectoryInfo(Path.GetDirectoryName(file)).Name;

                string processedPath = PreprocessForPrediction(file);
                bool isTempFile = processedPath != file;

                try
                {

                    // Use PredictWithConfidence to get both label and confidence
                    var (pred, confidence) = PredictAny(processedPath);

                    // Clean the prediction label - remove any quotes
                    string cleanPred = pred?.Trim().Trim('"') ?? "Unknown";

                    _results.Add(new ImageResult
                    {
                        FileName = Path.GetFileName(file),
                        ImagePath = file,
                        Subfolder = subfolder,
                        PredictedLabel = cleanPred,
                        CorrectedLabel = cleanPred,
                        Confidence = confidence
                    });
                }
                finally
                {
                    // ← Clean up temp file
                    if (isTempFile && File.Exists(processedPath))
                        File.Delete(processedPath);
                }

                processed++;
                if (processed % 10 == 0)
                {
                    lblStatus.Text = $"⚙️ Processing... {processed}/{imageFiles.Count} ({(processed * 100 / imageFiles.Count)}%)";
                    Application.DoEvents();
                }
            }

            var duration = DateTime.Now - startTime;
            lblStatus.Text = $"💾 Saving results...";
            Application.DoEvents();

            SaveResults(rootFolder);
            PopulateGrid(_results);
            PopulateFilters();
            PopulateCorrectionComboBox(); // ← Add this line
            UpdateCorrectionCount();

            var okCount = _results.Count(r => r.PredictedLabel == "OK");
            var ngCount = _results.Count(r => r.PredictedLabel == "NG");
            var reviewCount = _results.Count(r => r.PredictedLabel == "Review");

            lblStatus.Text = $"✅ Processed {imageFiles.Count} images in {duration.TotalSeconds:F1}s\n" +
               $"   OK: {okCount} | NG: {ngCount}" +
               (ReviewBandEnabled ? $" | Review: {reviewCount}" : "");
        }



        private void SaveResults(string folder)
        {
            string csvPath = Path.Combine(folder, "predictions.csv");
            using var sw = new StreamWriter(csvPath);
            sw.WriteLine("FileName,ImagePath,SubFolder,Prediction,Confidence");

            foreach (var r in _results)
            {
                // Escape CSV values properly - only wrap in quotes if they contain commas
                string fileName = EscapeCsvValue(r.FileName);
                string imagePath = EscapeCsvValue(r.ImagePath);
                string subfolder = EscapeCsvValue(r.Subfolder);
                string prediction = r.PredictedLabel; // No quotes needed for OK/NG

                sw.WriteLine($"{fileName},{imagePath},{subfolder},{prediction},{r.Confidence:F4}");
            }
        }

        /// <summary>
        /// Escapes a CSV value by wrapping it in quotes only if it contains commas, quotes, or newlines
        /// </summary>
        private string EscapeCsvValue(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            // Remove any existing quotes from the value first
            value = value.Trim('"');

            // Only wrap in quotes if the value contains commas, quotes, or newlines
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            {
                // Escape any internal quotes by doubling them
                value = value.Replace("\"", "\"\"");
                return $"\"{value}\"";
            }

            return value;
        }

        // === Filtering ===
        private void ApplyFilters(object sender, EventArgs e)
        {
            PopulateGrid(FilterResults());
        }

        private List<ImageResult> FilterResults()
        {
            var subSel = cbFolderFilter.SelectedItem?.ToString();
            var predSel = cbPredFilter.SelectedItem?.ToString();

            int hours = cbTimeFilter?.SelectedIndex ?? 0;          // 0 = all time, 1..4 = last N hours
            DateTime? since = hours > 0 ? DateTime.Now.AddHours(-hours) : null;

            return _results.Where(r =>
                (subSel == "All" || subSel == null || r.Subfolder == subSel) &&
                (predSel == "All" || predSel == null || r.PredictedLabel == predSel) &&
                (since == null || r.ScannedAt >= since)).ToList();
        }
        private void PopulateGrid(List<ImageResult> results)
        {
            grid.DataSource = results
                .Select(r => new
                {
                    r.FileName,
                    Scanned = r.ScannedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    r.ImagePath,
                    r.Subfolder,
                    Prediction = r.PredictedLabel,
                    Confidence = $"{r.Confidence:P2}",
                    Corrected = r.CorrectedLabel,
                    Verdict = r.Verdict ?? "",
                    Why = r.Why ?? ""
                }).ToList();
            var whyCol = grid.Columns["Why"]; if (whyCol != null) whyCol.FillWeight = 450;
            var pathCol = grid.Columns["ImagePath"]; if (pathCol != null) pathCol.FillWeight = 120;
            var timeCol = grid.Columns["Scanned"]; if (timeCol != null) timeCol.FillWeight = 110;
        }

        private void PopulateFilters()
        {
            cbFolderFilter.Items.Clear();
            cbPredFilter.Items.Clear();

            // Folder filter
            cbFolderFilter.Items.Add("All");
            var uniqueFolders = _results
                .Select(r => r.Subfolder)
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .OrderBy(s => s);

            foreach (var f in uniqueFolders)
                cbFolderFilter.Items.Add(f);

            cbFolderFilter.SelectedIndex = 0;

            // Prediction filter - FIXED: Remove duplicates
            cbPredFilter.Items.Add("All");
            var uniquePredictions = _results
                .Select(r => r.PredictedLabel)
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()                    // ← This removes duplicates
                .OrderBy(s => s);              // ← Optional: sort alphabetically

            foreach (var p in uniquePredictions)
                cbPredFilter.Items.Add(p);

            cbPredFilter.SelectedIndex = 0;
        }

        private void Grid_SelectionChanged(object sender, EventArgs e)
        {
            if (grid.SelectedRows.Count > 0)
            {
                var path = grid.SelectedRows[0].Cells["ImagePath"].Value.ToString();
                if (File.Exists(path))
                {
                    pictureBox.Image?.Dispose();

                    // Load image without locking the file
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        pictureBox.Image = Image.FromStream(fs);
                    }

                    var result = _results.FirstOrDefault(r => r.ImagePath == path);
                    if (result != null)
                    {
                        lblInfo.Text = $"{Path.GetFileName(path)} | Prediction: {result.PredictedLabel} ({result.Confidence:P2})";
                    }
                    else
                    {
                        lblInfo.Text = Path.GetFileName(path);
                    }
                }
            }
        }
        [SupportedOSPlatform("Windows10.0.19041")]
        private async void MenuTrainScrewModel_Click(object? sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            string? raw = PromptForFolder("Select the ScrewRaw folder (contains positions.json and OK / Missing_S1 ... folders)");
            if (raw == null) return;

            string dataset = Path.Combine(raw, "Dataset");
            try
            {
                var cfg = ScrewDatasetBuilder.LoadConfig(raw);

                if (Directory.Exists(dataset) &&
                    MessageBox.Show("Dataset folder exists and will be rebuilt. Continue?", "Train",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (Directory.Exists(dataset)) Directory.Delete(dataset, true);

                progressBar.Visible = true; progressBar.Style = ProgressBarStyle.Marquee;
                lblStatus.Text = "✂️ Cutting crops...";
                var startedAt = DateTime.Now;
                string? model = null;

                await Task.Run(() =>
                {
                    var counts = ScrewDatasetBuilder.Build(raw, dataset, cfg, m => Console.WriteLine(m));
                    foreach (var kv in counts) Console.WriteLine($"   {kv.Key}: {kv.Value} crops");
                    if (counts.Count < 2)
                        throw new InvalidOperationException("Need at least two classes (OK plus Missing or Other).");

                    DataValidator.CreateCsv(dataset);        // images.csv from the class folders
                    new ModelTrainer(new Microsoft.ML.MLContext(), dataset, Rectangle.Empty)
                        .TrainAndEvaluate(imageWidth: cfg.ImageWidth, imageHeight: cfg.ImageHeight);

                    model = Directory.GetFiles(dataset, "bestModel-*.zip")
                        .Select(f => new FileInfo(f)).Where(f => f.LastWriteTime >= startedAt.AddSeconds(-1))
                        .OrderByDescending(f => f.LastWriteTime).Select(f => f.FullName).FirstOrDefault();
                    if (model == null) throw new InvalidOperationException("No model file was produced.");

                    ScrewDatasetBuilder.PatchModelJson(model, cfg);
                });

                lblStatus.Text = $"✅ Screw model trained: {Path.GetFileName(model)}";
                MessageBox.Show($"Model saved:\n{model}\n\nAdd it in 'Monitor Folders…' as the model for the screw-line folder.",
                    "Training complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                lblStatus.Text = $"❌ Training failed: {ex.Message}";
                MessageBox.Show(ex.Message, "Training failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { progressBar.Visible = false; }
        }
        private void BtnCorrect_Click(object sender, EventArgs e)
        {
            if (_correctionManager == null)
            {
                MessageBox.Show("Correction manager not initialized. Please configure base path from Settings menu.",
                    "Configuration Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (grid.SelectedRows.Count == 0)
            {
                MessageBox.Show("Please select a row to correct.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var row = grid.SelectedRows[0];
            var path = row.Cells["ImagePath"].Value.ToString();
            var result = _results.FirstOrDefault(r => r.ImagePath == path);

            // Get the label and remove any quotes
            var newLabel = cbCorrection.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(newLabel))
            {
                newLabel = newLabel.Trim().Trim('"');
            }

            if (result == null || string.IsNullOrEmpty(newLabel))
            {
                MessageBox.Show("Select a valid label (OK/NG).", "Invalid Selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (result.PredictedLabel == newLabel)
            {
                MessageBox.Show("The selected label is the same as the prediction. No correction needed.",
                    "No Change", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Disable button while saving
            btnCorrect.Enabled = false;
            btnCorrect.Text = "Saving...";
            lblStatus.Text = "💾 Saving correction...";
            Application.DoEvents();

            try
            {
                bool success = _correctionManager.SaveCorrection(
                    result.ImagePath,
                    result.PredictedLabel,
                    result.Confidence,
                    newLabel,
                    out string errorMessage);

                if (success)
                {
                    // Update the result in memory
                    result.CorrectedLabel = newLabel;

                    // Show success message
                    lblStatus.Text = $"✅ Correction saved: {result.FileName} → {newLabel}";
                    MessageBox.Show($"✅ Correction saved successfully!\n\n" +
                                  $"File: {result.FileName}\n" +
                                  $"Original: {result.PredictedLabel} ({result.Confidence:P2})\n" +
                                  $"Corrected to: {newLabel}",
                        "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);

                    // Update UI
                    UpdateCorrectionCount();

                    // Refresh grid to show updated actual classification
                    //var currentFilter = new
                    //{
                    //    Subfolder = cbFolderFilter.SelectedItem?.ToString(),
                    //    Prediction = cbPredFilter.SelectedItem?.ToString()
                    //};

                    //var filtered = _results.Where(r =>
                    //    (currentFilter.Subfolder == "All" || string.IsNullOrEmpty(currentFilter.Subfolder) || r.Subfolder == currentFilter.Subfolder) &&
                    //    (currentFilter.Prediction == "All" || string.IsNullOrEmpty(currentFilter.Prediction) || r.PredictedLabel == currentFilter.Prediction)
                    //).ToList();

                    //PopulateGrid(filtered);

                    ApplyFilters(this, EventArgs.Empty);

                    // Re-select the same row if possible
                    foreach (DataGridViewRow gridRow in grid.Rows)
                    {
                        if (gridRow.Cells["ImagePath"].Value?.ToString() == path)
                        {
                            gridRow.Selected = true;
                            grid.FirstDisplayedScrollingRowIndex = gridRow.Index;
                            break;
                        }
                    }
                }
                else
                {
                    lblStatus.Text = "❌ Failed to save correction";
                    MessageBox.Show($"Failed to save correction:\n\n{errorMessage}\n\n" +
                                  "Possible causes:\n" +
                                  "• The corrections.csv file is open in Excel or another program\n" +
                                  "• The file is being used by another process\n" +
                                  "• Insufficient disk space or permissions\n\n" +
                                  "Please close any programs using the file and try again.",
                        "Save Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                lblStatus.Text = "❌ Unexpected error during correction save";
                MessageBox.Show($"Unexpected error while saving correction:\n\n{ex.Message}\n\n" +
                              "Please check the application logs for more details.",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                btnCorrect.Enabled = true;
                btnCorrect.Text = "Save Correction";
            }
        }
        // === BONUS: Add visual indicator for corrected items ===

        private void Grid_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (grid.Columns[e.ColumnIndex].Name == "ActualClass" ||
                grid.Columns[e.ColumnIndex].Name == "ActualLabel")
            {
                var row = grid.Rows[e.RowIndex];
                var imagePath = row.Cells["ImagePath"].Value?.ToString();
                var result = _results.FirstOrDefault(r => r.ImagePath == imagePath);

                if (result != null && result.CorrectedLabel != result.PredictedLabel)
                {
                    // Highlight corrected rows
                    e.CellStyle.BackColor = Color.FromArgb(255, 248, 220); // Light yellow
                    e.CellStyle.ForeColor = Color.DarkOrange;
                    e.CellStyle.Font = new Font(e.CellStyle.Font, FontStyle.Bold);
                }
            }
        }

        /// <summary>
        /// Safely reads all lines from a file with retry logic
        /// </summary>
        private List<string> ReadFileWithRetry(string filePath, int maxRetries = 3, int delayMs = 500)
        {
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sr = new StreamReader(fs))
                    {
                        var lines = new List<string>();
                        while (!sr.EndOfStream)
                        {
                            lines.Add(sr.ReadLine());
                        }
                        return lines;
                    }
                }
                catch (IOException) when (i < maxRetries - 1)
                {
                    Console.WriteLine($"⏳ File is locked, retrying in {delayMs}ms... (attempt {i + 1}/{maxRetries})");
                    Thread.Sleep(delayMs);
                }
            }
            throw new IOException($"Could not access file after {maxRetries} attempts: {filePath}");
        }

        /// <summary>
        /// Safely writes all lines to a file with retry logic
        /// </summary>
        private void WriteFileWithRetry(string filePath, IEnumerable<string> lines, int maxRetries = 3, int delayMs = 500)
        {
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var sw = new StreamWriter(fs))
                    {
                        foreach (var line in lines)
                        {
                            sw.WriteLine(line);
                        }
                    }
                    return;
                }
                catch (IOException) when (i < maxRetries - 1)
                {
                    Console.WriteLine($"⏳ File is locked, retrying in {delayMs}ms... (attempt {i + 1}/{maxRetries})");
                    Thread.Sleep(delayMs);
                }
            }
            throw new IOException($"Could not write to file after {maxRetries} attempts: {filePath}");
        }



        private void UpdateCorrectionCount()
        {
            if (_correctionManager == null)
            {
                lblCorrectionCount.Text = "Corrections pending: N/A";
                lblCorrectionCount.BackColor = Color.LightGray;
                return;
            }

            try
            {
                int count = _correctionManager.GetCorrectionCount();
                lblCorrectionCount.Text = $"Corrections pending: {count}";
                lblCorrectionCount.BackColor = count > 0
                    ? Color.FromArgb(255, 248, 220) // Light yellow
                    : Color.FromArgb(220, 255, 220); // Light green
            }
            catch (Exception ex)
            {
                lblCorrectionCount.Text = "Corrections pending: Error";
                lblCorrectionCount.BackColor = Color.FromArgb(255, 220, 220); // Light red
                Console.WriteLine($"Error updating correction count: {ex.Message}");
            }
        }

        /// <summary>
        /// Moves corrected images to their designated folders based on corrections.csv
        /// </summary>
        private bool MoveCorrectionsToFolders(out string statusMessage)
        {
            statusMessage = "";
            var correctionPath = Path.Combine(_basePath, "corrections.csv");

            if (!File.Exists(correctionPath))
            {
                statusMessage = "No corrections file found.";
                return false;
            }

            List<string> lines;
            try
            {
                lines = ReadFileWithRetry(correctionPath);
                if (lines.Count <= 1) // Only header or empty
                {
                    statusMessage = "No corrections to move.";
                    return true;
                }
                lines = lines.Skip(1).ToList(); // Skip header
            }
            catch (Exception ex)
            {
                statusMessage = $"Failed to read corrections file: {ex.Message}";
                return false;
            }

            int movedCount = 0;
            int skippedCount = 0;
            int errorCount = 0;
            var errorMessages = new List<string>();
            var movedFiles = new List<(string oldPath, string newPath)>();

            Console.WriteLine($"\n📦 Moving {lines.Count} corrected images to designated folders...\n");

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                try
                {
                    var parts = line.Split(',');
                    if (parts.Length < 5)
                    {
                        Console.WriteLine($"⚠️  Invalid line format, skipping");
                        skippedCount++;
                        continue;
                    }

                    var imagePath = parts[1].Trim().Trim('"');
                    var correctedLabel = parts[4].Trim().Trim('"');

                    if (!File.Exists(imagePath))
                    {
                        Console.WriteLine($"⚠️  File not found: {Path.GetFileName(imagePath)}");
                        skippedCount++;
                        continue;
                    }

                    // Get current folder and target folder
                    var currentFolder = Path.GetDirectoryName(imagePath);
                    var parentFolder = Directory.GetParent(currentFolder)?.FullName;

                    if (string.IsNullOrEmpty(parentFolder))
                    {
                        Console.WriteLine($"⚠️  Cannot determine parent folder for: {imagePath}");
                        skippedCount++;
                        continue;
                    }

                    var currentFolderName = new DirectoryInfo(currentFolder).Name;
                    var targetFolder = Path.Combine(parentFolder, correctedLabel);

                    // Check if already in correct folder
                    if (currentFolderName.Equals(correctedLabel, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"✓  Already in correct folder: {Path.GetFileName(imagePath)} ({correctedLabel})");
                        skippedCount++;
                        continue;
                    }

                    // Create target folder if it doesn't exist
                    if (!Directory.Exists(targetFolder))
                    {
                        Directory.CreateDirectory(targetFolder);
                        Console.WriteLine($"📁 Created folder: {correctedLabel}");
                    }

                    // Move the file
                    var fileName = Path.GetFileName(imagePath);
                    var targetPath = Path.Combine(targetFolder, fileName);

                    // Handle duplicate filenames
                    if (File.Exists(targetPath))
                    {
                        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
                        var extension = Path.GetExtension(fileName);
                        var counter = 1;

                        while (File.Exists(targetPath))
                        {
                            fileName = $"{nameWithoutExt}_corrected{counter}{extension}";
                            targetPath = Path.Combine(targetFolder, fileName);
                            counter++;
                        }
                        Console.WriteLine($"⚠️  Duplicate filename, renaming to: {fileName}");
                    }

                    // Ensure file is not locked before moving
                    try
                    {
                        using (var fs = File.Open(imagePath, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                            // File is accessible
                        }
                    }
                    catch (IOException)
                    {
                        Console.WriteLine($"⚠️  File is locked, skipping: {Path.GetFileName(imagePath)}");
                        skippedCount++;
                        continue;
                    }

                    File.Move(imagePath, targetPath);
                    movedFiles.Add((imagePath, targetPath));

                    Console.WriteLine($"✅ Moved: {Path.GetFileName(imagePath)}");
                    Console.WriteLine($"   From: {currentFolderName} → To: {correctedLabel}");
                    movedCount++;
                }
                catch (Exception ex)
                {
                    errorCount++;
                    var fileName = "Unknown";
                    try
                    {
                        var parts = line.Split(',');
                        if (parts.Length > 1)
                            fileName = Path.GetFileName(parts[1].Trim().Trim('"'));
                    }
                    catch { }

                    errorMessages.Add($"{fileName}: {ex.Message}");
                    Console.WriteLine($"❌ Error moving {fileName}: {ex.Message}");
                }
            }

            // Update corrections.csv with new paths
            if (movedFiles.Count > 0)
            {
                try
                {
                    UpdateCorrectionsWithNewPaths(movedFiles, correctionPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"⚠️  Warning: Could not update corrections.csv: {ex.Message}");
                    Console.WriteLine($"   This won't affect training, but archive may have old paths.");
                }
            }

            Console.WriteLine($"\n📊 Move Summary:");
            Console.WriteLine($"   ✅ Moved: {movedCount}");
            Console.WriteLine($"   ⚠️  Skipped: {skippedCount}");
            Console.WriteLine($"   ❌ Errors: {errorCount}");

            statusMessage = $"Moved: {movedCount}, Skipped: {skippedCount}, Errors: {errorCount}";

            if (errorMessages.Any())
            {
                statusMessage += $"\n\nErrors:\n{string.Join("\n", errorMessages.Take(5))}";
                if (errorMessages.Count > 5)
                    statusMessage += $"\n... and {errorMessages.Count - 5} more";
            }

            return errorCount == 0;
        }

        /// <summary>
        /// Updates corrections.csv with new file paths after moving
        /// </summary>
        private void UpdateCorrectionsWithNewPaths(List<(string oldPath, string newPath)> movedFiles, string correctionPath)
        {
            try
            {
                // Read current CSV with retry
                var lines = ReadFileWithRetry(correctionPath);

                if (lines.Count == 0)
                {
                    Console.WriteLine($"⚠️  Corrections file is empty, skipping update");
                    return;
                }

                // Create a dictionary of old path -> new path
                var pathMap = movedFiles.ToDictionary(
                    f => f.oldPath,
                    f => f.newPath,
                    StringComparer.OrdinalIgnoreCase);

                // Update paths in CSV (skip header at index 0)
                for (int i = 1; i < lines.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;

                    var parts = lines[i].Split(',');
                    if (parts.Length >= 2)
                    {
                        var oldPath = parts[1].Trim().Trim('"');
                        if (pathMap.ContainsKey(oldPath))
                        {
                            // Update the path while preserving CSV format
                            parts[1] = pathMap[oldPath].Contains(',')
                                ? $"\"{pathMap[oldPath]}\""
                                : pathMap[oldPath];
                            lines[i] = string.Join(",", parts);
                        }
                    }
                }

                // Write updated CSV with retry
                WriteFileWithRetry(correctionPath, lines);
                Console.WriteLine($"✅ Updated corrections.csv with new paths ({movedFiles.Count} entries)");
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to update corrections.csv: {ex.Message}", ex);
            }
        }


        /// <summary>
        /// Updates corrections.csv with new file paths after moving
        /// </summary>
        private void UpdateCorrectionsWithNewPaths(List<string> movedFiles)
        {
            try
            {
                var correctionPath = Path.Combine(_basePath, "corrections.csv");
                var lines = File.ReadAllLines(correctionPath).ToList();

                // Create a dictionary of old path -> new path
                var pathMap = movedFiles
                    .Select(f => f.Split('|'))
                    .Where(parts => parts.Length == 2)
                    .ToDictionary(parts => parts[0], parts => parts[1]);

                // Update paths in CSV
                for (int i = 1; i < lines.Count; i++) // Skip header
                {
                    var parts = lines[i].Split(',');
                    if (parts.Length >= 2)
                    {
                        var oldPath = parts[1].Trim();
                        if (pathMap.ContainsKey(oldPath))
                        {
                            parts[1] = pathMap[oldPath];
                            lines[i] = string.Join(",", parts);
                        }
                    }
                }

                // Write updated CSV
                File.WriteAllLines(correctionPath, lines);
                Console.WriteLine($"✅ Updated corrections.csv with new paths ({movedFiles.Count} entries)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️  Failed to update corrections.csv: {ex.Message}");
            }
        }

        // === UPDATED Quick Update Handler with Image Moving ===

        private async void BtnQuickUpdate_Click(object sender, EventArgs e)
        {
            // Validation
            if (_predictor == null || string.IsNullOrEmpty(_basePath))
            {
                MessageBox.Show("Please load a model first.",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (_correctionManager == null)
            {
                MessageBox.Show("Correction manager not initialized.",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            int correctionCount = _correctionManager.GetCorrectionCount();
            if (correctionCount == 0)
            {
                MessageBox.Show("No corrections to apply.",
                    "No Corrections", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Check dataset size
            var originalCsvPath = Path.Combine(_basePath, "images.csv");
            bool hasOriginalData = File.Exists(originalCsvPath);
            int originalCount = hasOriginalData ? File.ReadLines(originalCsvPath).Count() : 0;

            // Build confirmation message
            string confirmMessage;
            string strategy;

            if (!hasOriginalData)
            {
                confirmMessage =
                    $"⚠️ WARNING: Original training data not found!\n\n" +
                    $"Training will use ONLY {correctionCount} corrections.\n" +
                    $"This will cause catastrophic forgetting.\n\n" +
                    $"Continue anyway (NOT RECOMMENDED)?";
                strategy = "Corrections Only";
            }
            else if (originalCount > 10000)
            {
                int estimatedSamples = Math.Min(3000, originalCount / 10) + correctionCount;
                confirmMessage =
                    $"🔄 IN-PLACE MODEL UPDATE\n\n" +
                    $"Dataset: {originalCount:N0} original samples\n" +
                    $"Corrections: {correctionCount}\n\n" +
                    $"⚡ Strategy: Smart Sampling (Fast)\n" +
                    $"• Training samples: ~{estimatedSamples:N0}\n" +
                    $"• Estimated time: 2-4 minutes\n" +
                    $"• Model file: {Path.GetFileName(_modelPath)}\n\n" +
                    $"✅ Original model will be updated (not replaced)\n" +
                    $"✅ Corrected images will be moved to proper folders\n" +
                    $"✅ Backup created automatically\n" +
                    $"✅ All corrections will be learned\n\n" +
                    $"Continue?";
                strategy = "Smart Sampling";
            }
            else if (originalCount > 1000)
            {
                int estimatedSamples = Math.Min(5000, originalCount / 2) + correctionCount;
                confirmMessage =
                    $"🔄 IN-PLACE MODEL UPDATE\n\n" +
                    $"Dataset: {originalCount:N0} original samples\n" +
                    $"Corrections: {correctionCount}\n\n" +
                    $"📊 Strategy: Balanced Sampling\n" +
                    $"• Training samples: ~{estimatedSamples:N0}\n" +
                    $"• Estimated time: 1-2 minutes\n" +
                    $"• Model file: {Path.GetFileName(_modelPath)}\n\n" +
                    $"✅ Original model will be updated\n" +
                    $"✅ Corrected images will be moved to proper folders\n" +
                    $"✅ Backup created automatically\n\n" +
                    $"Continue?";
                strategy = "Balanced";
            }
            else
            {
                confirmMessage =
                    $"🔄 IN-PLACE MODEL UPDATE\n\n" +
                    $"Dataset: {originalCount:N0} original samples\n" +
                    $"Corrections: {correctionCount}\n\n" +
                    $"📊 Strategy: Full Dataset\n" +
                    $"• Training samples: {originalCount + correctionCount:N0}\n" +
                    $"• Estimated time: 30-60 seconds\n" +
                    $"• Model file: {Path.GetFileName(_modelPath)}\n\n" +
                    $"✅ Original model will be updated\n" +
                    $"✅ Corrected images will be moved to proper folders\n" +
                    $"✅ Backup created automatically\n\n" +
                    $"Continue?";
                strategy = "Full Dataset";
            }

            var confirmResult = MessageBox.Show(
                confirmMessage,
                "Confirm In-Place Update",
                MessageBoxButtons.YesNo,
                hasOriginalData ? MessageBoxIcon.Question : MessageBoxIcon.Warning);

            if (confirmResult != DialogResult.Yes)
                return;

            // Disable UI during training
            progressBar.Visible = true;
            progressBar.Style = ProgressBarStyle.Marquee;
            btnQuickUpdate.Enabled = false;
            btnRetrain.Enabled = false;
            btnCorrect.Enabled = false;
            btnSelectFolder.Enabled = false;

            try
            {
                // STEP 1: Move corrected images to proper folders
                lblStatus.Text = $"📦 Step 1/3: Moving corrected images to proper folders...";
                Application.DoEvents();

                string moveStatus = "(CNN: images are copied into the dataset during training)";
                if (_activeModelType != ModelType.MlNet || MoveCorrectionsToFolders(out moveStatus))
                {
                    lblStatus.Text = $"✅ Images moved successfully\n   {moveStatus}";
                    Console.WriteLine($"✅ {moveStatus}");
                }
                else
                {
                    lblStatus.Text = $"⚠️ Some images could not be moved\n   {moveStatus}";
                    Console.WriteLine($"⚠️ {moveStatus}");

                    // Ask if user wants to continue
                    var continueResult = MessageBox.Show(
                        $"Some images could not be moved:\n\n{moveStatus}\n\n" +
                        $"Continue with training anyway?",
                        "Image Move Warning",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (continueResult != DialogResult.Yes)
                    {
                        lblStatus.Text = "❌ Update cancelled by user";
                        return;
                    }
                }

                System.Threading.Thread.Sleep(1000); // Brief pause to show status

                // STEP 2: Train model
                // STEP 2: Train model — route to correct engine
                lblStatus.Text = $"🔄 Step 2/3: Training model ({strategy})...";
                Application.DoEvents();

                if (_activeModelType == ModelType.MlNet)
                {
                    // Existing ML.NET path — untouched
                    var trueTrainer = new TrueIncrementalTrainer(
                        new Microsoft.ML.MLContext(), _basePath);
                    trueTrainer.IncrementalUpdateInPlace(_predictor.ModelPath);
                }
                else if (_activeModelType == ModelType.OneClass)
                {
                    // One-class autoencoder — genuine warm-start fine-tune,
                    // then validate the new threshold against real NG images
                    // before accepting it (see OneClassIncrementalTrainer).
                    if (_oneClassChecker == null)
                        throw new InvalidOperationException(
                            "One-class model not loaded. Reload the model.");

                    string? okFolder = PromptForFolder(
                        "Select the OK images folder (used for fine-tuning)");
                    if (okFolder == null)
                        throw new OperationCanceledException("OK folder selection cancelled.");

                    string? ngFolder = PromptForFolder(
                        "Select the NG images folder (used to validate the new threshold)");
                    if (ngFolder == null)
                        throw new OperationCanceledException("NG folder selection cancelled.");

                    using var fineTuneSettings = new FineTuneSettingsForm(
                        defaultEpochs: 5, defaultLrMultiplier: 0.1f);
                    if (fineTuneSettings.ShowDialog(this) != DialogResult.OK)
                        throw new OperationCanceledException("Fine-tune settings cancelled.");

                    int fineTuneEpochs = fineTuneSettings.FineTuneEpochs;
                    float lrMultiplier = fineTuneSettings.LearningRateMultiplier;

                    var occConfig = new OneClassTrainer.Config();
                    var occTrainer = new OneClassIncrementalTrainer(
                        okFolder, ngFolder, okFolder, occConfig, _roiRect,
                        msg => Console.WriteLine(msg));

                    var correctionPath2 = Path.Combine(_basePath, "corrections.csv");
                    var occCts = new CancellationTokenSource();
                    var occResult = await Task.Run(() =>
                        occTrainer.IncrementalUpdate(
                            correctionPath2, _modelPath, fineTuneEpochs, lrMultiplier, occCts.Token),
                        occCts.Token);

                    _oneClassChecker?.Dispose();
                    _oneClassChecker = new OneClassChecker(occResult.ModelPath);
                    _modelPath = occResult.ModelPath;

                    SaveConfiguration();

                    MessageBox.Show(
                        $"One-class model fine-tuned and validated.\n\n{occResult.Evaluation}" +
                        (occResult.ThresholdAdjusted
                            ? "\n\nThreshold was automatically adjusted to improve NG recall."
                            : ""),
                        "Incremental Update Complete",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (_activeModelType == ModelType.Onnx)
                {
                    // ONNX is inference-only in this build (ONNX export in
                    // CnnTrainer is currently disabled), so there is no safe
                    // way to refresh the active .onnx file automatically yet.
                    // Retraining the underlying .bin here would silently
                    // leave the active ONNX predictions stale, so we stop
                    // and tell the user instead of pretending it worked.
                    MessageBox.Show(
                        "The active model is an ONNX file. Incremental updates in this build " +
                        "retrain the underlying TorchSharp (.bin) model, but ONNX export is " +
                        "currently disabled, so the loaded .onnx file can't be refreshed " +
                        "automatically.\n\n" +
                        "Switch to loading the corresponding .bin (TorchSharp) model to apply " +
                        "this update, then re-export to ONNX separately.",
                        "Not Supported for ONNX",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                else
                {
                    // CNN path (.bin)
                    if (_cnnIncrementalTrainer == null)
                        throw new InvalidOperationException(
                            "CNN trainer not initialized. Reload the model.");
                    CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
                    var correctionPath1 = Path.Combine(_basePath, "corrections.csv");
                    var cnnResult = await Task.Run(() =>
                        _cnnIncrementalTrainer.IncrementalUpdate(
                            correctionPath1,
                            cancellationTokenSource!.Token),
                        cancellationTokenSource!.Token);

                    // Reload the new model
                    _torchChecker?.Dispose();
                    _torchChecker = new TorchImageChecker(cnnResult.ModelPath);
                    _modelPath = cnnResult.ModelPath;

                    // Rebuild trainer pointing at the new model
                    RebuildCnnIncrementalTrainer();

                    SaveConfiguration();
                }

                // STEP 3: Reload model and cleanup
                lblStatus.Text = $"📥 Step 3/3: Reloading updated model...";
                Application.DoEvents();

                if (_activeModelType == ModelType.MlNet)
                {
                    _predictor.Dispose();
                    _predictor = new Predictor(_modelPath);
                }

                // Archive corrections
                var correctionPath = Path.Combine(_basePath, "corrections.csv");
                var archivePath = Path.Combine(_basePath, $"corrections_archive_{DateTime.Now:yyyyMMddHHmmss}.csv");

                if (File.Exists(correctionPath))
                {
                    File.Copy(correctionPath, archivePath, true);
                }

                // Clear corrections
                _correctionManager.ClearCorrections(createBackup: false, out _);

                // Update UI
                lblStatus.Text = $"✅ Model updated successfully!\n" +
                                $"   Strategy: {strategy}\n" +
                                $"   Corrections applied: {correctionCount}\n" +
                                $"   Images moved to correct folders\n" +
                                $"   Model: {Path.GetFileName(_modelPath)}";

                UpdateCorrectionCount();

                // Show detailed success message
                MessageBox.Show(
                    $"🎉 Model Updated Successfully!\n\n" +
                    $"✅ Step 1: Images moved to correct folders\n" +
                    $"   {moveStatus}\n\n" +
                    $"✅ Step 2: Model trained\n" +
                    $"   Strategy: {strategy}\n" +
                    $"   Corrections applied: {correctionCount}\n\n" +
                    $"✅ Step 3: Cleanup completed\n" +
                    $"   Corrections archived: {Path.GetFileName(archivePath)}\n" +
                    $"   Model file: {Path.GetFileName(_modelPath)}\n\n" +
                    $"The model is ready to use!",
                    "Success",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                lblStatus.Text = $"❌ Update failed: {ex.Message}";

                MessageBox.Show(
                    $"Model update failed:\n\n{ex.Message}\n\n" +
                    $"Your original model has been restored from backup.\n\n" +
                    $"Possible causes:\n" +
                    $"• Not enough corrections (need both OK and NG)\n" +
                    $"• Corrupted image files\n" +
                    $"• Disk space issues\n" +
                    $"• Model file locked by another process\n" +
                    $"• Images locked by another program\n\n" +
                    $"Try:\n" +
                    $"1. Close any programs using the images or model\n" +
                    $"2. Verify corrections are valid\n" +
                    $"3. Check disk space\n" +
                    $"4. Restart the application if needed",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                // Restore UI
                progressBar.Visible = false;
                btnQuickUpdate.Enabled = true;
                btnRetrain.Enabled = true;
                btnCorrect.Enabled = true;
                btnSelectFolder.Enabled = true;
            }
        }

        // Helper to estimate time based on dataset size
        private string EstimateTime(int samples)
        {
            if (samples == 0) return "30 seconds";
            if (samples < 1000) return "30-60 seconds";
            if (samples < 5000) return "1-2 minutes";
            if (samples < 10000) return "2-3 minutes";
            return "2-4 minutes";
        }



        private class TextBoxWriter : TextWriter
        {
            private readonly RichTextBox _textBox;

            public TextBoxWriter(RichTextBox textBox)
            {
                _textBox = textBox;
            }

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                if (_textBox.InvokeRequired)
                {
                    _textBox.Invoke(new Action(() => Write(value)));
                    return;
                }
                _textBox.AppendText(value.ToString());
                _textBox.SelectionStart = _textBox.TextLength;
                _textBox.ScrollToCaret();
            }

            public override void WriteLine(string value)
            {
                if (_textBox.InvokeRequired)
                {
                    _textBox.Invoke(new Action(() => WriteLine(value)));
                    return;
                }
                _textBox.AppendText(value + Environment.NewLine);
                _textBox.SelectionStart = _textBox.TextLength;
                _textBox.ScrollToCaret();
            }
        }

        private class MultiWriter : TextWriter
        {
            private readonly TextWriter[] _writers;

            public MultiWriter(params TextWriter[] writers)
            {
                _writers = writers;
            }

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                foreach (var writer in _writers)
                    writer.Write(value);
            }

            public override void WriteLine(string value)
            {
                foreach (var writer in _writers)
                    writer.WriteLine(value);
            }
        }


        // Helper class for capturing console output
        private class MultiTextWriter : TextWriter
        {
            private readonly TextWriter[] _writers;

            public MultiTextWriter(params TextWriter[] writers)
            {
                _writers = writers;
            }

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                foreach (var writer in _writers)
                    writer.Write(value);
            }

            public override void WriteLine(string value)
            {
                foreach (var writer in _writers)
                    writer.WriteLine(value);
            }
        }

        // === Full Retrain ===
        //private async void BtnRetrain_Click(object sender, EventArgs e)
        //{
        //    if (string.IsNullOrEmpty(_basePath))
        //    {
        //        MessageBox.Show("Base path not configured.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //        return;
        //    }

        //    var result = MessageBox.Show(
        //        "Full retrain will take several minutes and processes the entire dataset.\n\n" +
        //        "Quick Update is much faster and recommended for small corrections.\n\n" +
        //        "Continue with full retrain?",
        //        "Confirm Full Retrain",
        //        MessageBoxButtons.YesNo,
        //        MessageBoxIcon.Question);

        //    if (result != DialogResult.Yes)
        //        return;

        //    lblStatus.Text = "🔄 Full retraining (this may take several minutes)...";
        //    progressBar.Visible = true;
        //    progressBar.Style = ProgressBarStyle.Marquee;
        //    btnQuickUpdate.Enabled = false;
        //    btnRetrain.Enabled = false;
        //    btnCorrect.Enabled = false;

        //    await Task.Run(() =>
        //    {
        //        try
        //        {
        //            var trainer = new ModelTrainer(new Microsoft.ML.MLContext(), _basePath, _roiRect);
        //            trainer.TrainAndEvaluate();
        //        }
        //        catch (Exception ex)
        //        {
        //            Invoke(new Action(() =>
        //            {
        //                lblStatus.Text = $"❌ Full retrain failed: {ex.Message}";
        //                MessageBox.Show($"Retrain failed:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //            }));
        //        }
        //    });

        //    progressBar.Visible = false;
        //    lblStatus.Text = "✅ Full retrain completed! Reloading model...";
        //    btnQuickUpdate.Enabled = true;
        //    btnRetrain.Enabled = true;
        //    btnCorrect.Enabled = true;

        //    LoadModel();
        //    MessageBox.Show("Full retrain completed successfully!", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        //}

        // === Full Retrain (includes saved corrections) ===
        private async void BtnRetrain_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_basePath))
            {
                MessageBox.Show("Base path not configured.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (_activeModelType != ModelType.MlNet)
            {
                MessageBox.Show(
                    "Full Retrain rebuilds the ML.NET model, but the loaded model is a different type " +
                    "(TorchSharp / ONNX / One-Class).\n\n" +
                    "Use Quick Update, or Settings → Build New Model.",
                    "Not Available for This Model Type",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Saved corrections are folded into the training set before training starts
            var pendingCorrections = new List<CorrectionRecord>();
            if (_correctionManager != null && _correctionManager.GetCorrectionCount() > 0)
            {
                pendingCorrections = _correctionManager.GetAllCorrections(out string readError);
                if (!string.IsNullOrEmpty(readError))
                {
                    MessageBox.Show($"Could not read corrections.csv:\n\n{readError}",
                        "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            // Corrections are added as ROI crops (same as predictions). That only makes sense if
            // the existing training images are ROI crops too - warn if they are not.
            if (pendingCorrections.Count > 0 &&
                CorrectionsMerger.DatasetLooksCropped(_basePath, _roiRect) == false)
            {
                var warn = MessageBox.Show(
                    "Your training images do not look ROI-cropped (they are a different size from the " +
                    $"ROI {_roiRect.Width}x{_roiRect.Height}), but predictions are made on ROI crops.\n\n" +
                    "The corrections would be added as ROI crops, so the training set would be a mix of " +
                    "full photos and crops.\n\n" +
                    "Recommended: Settings → Build New Model → \"Apply ROI and Create Cropped Dataset\", " +
                    "and train on that dataset.\n\n" +
                    "Add the corrections anyway?",
                    "Training Images Are Not Cropped",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (warn != DialogResult.Yes)
                    return;
            }

            string correctionLine = pendingCorrections.Count > 0
                ? $"• {pendingCorrections.Count} saved correction(s) will be cropped to the ROI, added to the " +
                  "training set and recorded in images.csv first.\n"
                : "• No saved corrections are pending.\n";

            var confirm = MessageBox.Show(
                "Full retrain rebuilds the model from the whole dataset and takes several minutes.\n\n" +
                correctionLine +
                "• The new model is loaded automatically when it finishes.\n\n" +
                "Quick Update is much faster for a handful of corrections.\n\n" +
                "Continue with full retrain?",
                "Confirm Full Retrain",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes)
                return;

            // Copy what the background thread needs (never touch UI/fields from Task.Run)
            string basePath = _basePath;
            Rectangle roi = _roiRect;
            Size imageSize = _trainingImageSize;
            var startedAt = DateTime.Now;

            CorrectionsMerger.MergeResult? merge = null;
            string? newModelPath = null;
            string? failure = null;

            lblStatus.Text = pendingCorrections.Count > 0
                ? $"🔄 Adding {pendingCorrections.Count} correction(s), then full retraining (several minutes)..."
                : "🔄 Full retraining (this may take several minutes)...";
            progressBar.Visible = true;
            progressBar.Style = ProgressBarStyle.Marquee;
            btnQuickUpdate.Enabled = false;
            btnRetrain.Enabled = false;
            btnCorrect.Enabled = false;

            try
            {
                await Task.Run(() =>
                {
                    if (pendingCorrections.Count > 0)
                        merge = CorrectionsMerger.Merge(basePath, pendingCorrections, roi,
                                                        msg => Console.WriteLine(msg));

                    var trainer = new ModelTrainer(new Microsoft.ML.MLContext(), basePath, roi);
                    trainer.TrainAndEvaluate(imageWidth: imageSize.Width, imageHeight: imageSize.Height);
                });

                // TrainAndEvaluate returns quietly when it cannot train, so success means
                // "a new model file appeared". It always saves a NEW bestModel-*.zip.
                newModelPath = Directory.GetFiles(basePath, "bestModel-*.zip")
                    .Select(f => new FileInfo(f))
                    .Where(f => f.LastWriteTime >= startedAt.AddSeconds(-1))
                    .OrderByDescending(f => f.LastWriteTime)
                    .Select(f => f.FullName)
                    .FirstOrDefault();

                if (newModelPath == null)
                    failure = "Training finished but no new model file was produced.\n\n" +
                              "Check that images.csv lists at least two classes and that the image paths exist.";
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }
            finally
            {
                progressBar.Visible = false;
                btnQuickUpdate.Enabled = true;
                btnRetrain.Enabled = true;
                btnCorrect.Enabled = true;
            }

            if (failure != null)
            {
                lblStatus.Text = $"❌ Full retrain failed: {failure}";
                MessageBox.Show(
                    $"Full retrain failed:\n\n{failure}" +
                    (merge != null
                        ? "\n\nYour corrections were already added to images.csv and are still saved, so retrying is safe."
                        : ""),
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Training consumed the corrections: archive them, then clear the pending list
            string correctionSummary = "";
            if (merge != null && _correctionManager != null)
            {
                var correctionPath = Path.Combine(basePath, "corrections.csv");
                if (File.Exists(correctionPath))
                {
                    File.Copy(correctionPath,
                        Path.Combine(basePath, $"corrections_archive_{DateTime.Now:yyyyMMddHHmmss}.csv"), true);
                }
                _correctionManager.ClearCorrections(createBackup: false, out _);
                UpdateCorrectionCount();

                correctionSummary =
                    $"\n\nCorrections added to the training set: {merge.Added} new, " +
                    $"{merge.Relabeled} relabeled, {merge.Unchanged} already present" +
                    (merge.Skipped > 0 ? $", {merge.Skipped} skipped" : "") + ".";
                if (merge.Warnings.Count > 0)
                    correctionSummary += "\n\nNotes:\n• " + string.Join("\n• ", merge.Warnings.Take(5));
            }

            // Switch to the NEW model (the old code reloaded the old file, so a retrain never took effect)
            _predictor?.Dispose();
            _predictor = null;
            _modelPath = newModelPath!;
            SaveConfiguration();
            LoadModel();

            if (_predictor == null)
            {
                MessageBox.Show(
                    "The model was trained but could not be loaded:\n\n" + lblStatus.Text + correctionSummary,
                    "Model Not Loaded", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            lblStatus.Text = $"✅ Full retrain completed - loaded {Path.GetFileName(_modelPath)}";
            MessageBox.Show(
                $"Full retrain completed.\n\nNew model loaded: {Path.GetFileName(_modelPath)}" + correctionSummary,
                "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }


        private void PopulateCorrectionComboBox()
        {
            var previous = cbCorrection.SelectedItem?.ToString();
            cbCorrection.Items.Clear();

            // "Review" is a status, not a class, so it is never offered as a correction label
            var labels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "NG", "OK" };
            foreach (var l in _results.Select(r => r.PredictedLabel))
                if (!string.IsNullOrWhiteSpace(l) && l != Predictor.UNKNOWN_LABEL && l != "Review")
                    labels.Add(l);

            foreach (var l in labels) cbCorrection.Items.Add(l);

            int idx = previous != null ? cbCorrection.Items.IndexOf(previous) : -1;
            cbCorrection.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private void BtnSelectSingleImage_Click(object sender, EventArgs e)
        {
            if (_predictor == null)
            {
                MessageBox.Show("Model not loaded. Please configure a model first.",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using var dialog = new OpenFileDialog
            {
                Filter = "Image Files (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp",
                Title = "Select Image for Prediction"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                PredictSingleImage(dialog.FileName);
            }
        }

        // =============================================================================
        // ONLY ONE METHOD CHANGES IN Form1.cs — PredictSingleImage
        // Replace your existing PredictSingleImage with this complete version.
        // Everything else in Form1.cs stays exactly as it was in the last full file.
        // =============================================================================

        private void PredictSingleImage(string imagePath)
        {

            try
            {
                lblSingleImageResult.Visible = true;
                lblSingleImageResult.Text = "🔍 Analyzing image...";
                lblSingleImageResult.BackColor = Color.FromArgb(255, 248, 220);
                Application.DoEvents();

                var preprocessedPath = PreprocessForPrediction(imagePath);

                // ── DEBUG: Show raw OOD numbers in a message box ──────────────────
                // Remove this block once you confirm OOD is working correctly.
                var debug = _predictor.PredictDetailed(preprocessedPath);
                MessageBox.Show(
                    $"File:          {Path.GetFileName(imagePath)}\n\n" +
                    $"Confidence:    {debug.Confidence:P2}\n" +
                    $"Margin:        {debug.Margin:P2}\n" +
                    $"Entropy Ratio: {debug.EntropyRatio:P2}\n\n" +
                    $"OOD Rejected:  {debug.IsOutOfDistribution}\n" +
                    $"Reason:        {debug.RejectionReason ?? "none — image looks like a weld"}",
                    "OOD Diagnostics",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                // ── END DEBUG ─────────────────────────────────────────────────────

                // THIS IS THE KEY LINE — uses _predictor (with OOD), NOT _singlePredictor
                string label;
                float confidence;
                if (_activeModelType == ModelType.MlNet && _predictor != null)
                {
                    // OOD check first (keeps "not a valid weld image"), then the NG limit for the rest
                    (label, confidence) = _predictor.PredictWithConfidenceAndOodCheck(preprocessedPath);
                    if (label != Predictor.UNKNOWN_LABEL)
                        (label, confidence) = PredictAny(preprocessedPath);
                }
                else
                {
                    (label, confidence) = PredictAny(preprocessedPath);
                }

                // Display the original image
                pictureBox.Image?.Dispose();
                using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                pictureBox.Image = Image.FromStream(fs);

                // ── Image rejected as not a weld ──────────────────────────────────
                if (label == Predictor.UNKNOWN_LABEL)
                {
                    lblSingleImageResult.BackColor = Color.FromArgb(224, 224, 224); // grey
                    lblSingleImageResult.ForeColor = Color.FromArgb(66, 66, 66);
                    lblSingleImageResult.Text =
                        $"⚠️ Not a valid weld image — prediction rejected\n" +
                        $"   Raw confidence: {confidence:P2} — failed OOD checks.\n" +
                        $"   Please select a weld photo.";

                    lblInfo.Text = $"{Path.GetFileName(imagePath)} | Rejected: not a valid weld image";
                    lblStatus.Text = $"⚠️ Image rejected — does not look like a weld ({confidence:P2} raw confidence)";
                    lblStatus.BackColor = Color.FromArgb(224, 224, 224);
                    lblStatus.ForeColor = Color.FromArgb(66, 66, 66);
                    return;
                }

                // ── Valid weld image ──────────────────────────────────────────────
                string confidenceText = $"{confidence:P2}";
                bool isReviewResult = label == "Review";
                Color resultColor;
                string emoji;

                if (isReviewResult)
                {
                    resultColor = Color.FromArgb(255, 243, 224);
                    emoji = "🟠";
                }

                else if(confidence >= 0.90f)
                {
                    resultColor = Color.FromArgb(232, 245, 233);
                    emoji = "✅";
                }
                else if (confidence >= 0.70f)
                {
                    resultColor = Color.FromArgb(255, 248, 220);
                    emoji = "⚠️";
                }
                else
                {
                    resultColor = Color.FromArgb(255, 235, 238);
                    emoji = "❓";
                }

                lblSingleImageResult.BackColor = resultColor;
                lblSingleImageResult.ForeColor = confidence >= 0.70f
                    ? Color.FromArgb(46, 125, 50)
                    : Color.FromArgb(211, 47, 47);
                lblSingleImageResult.Text = $"{emoji} Prediction: {label} ({confidenceText} confidence)";

                lblInfo.Text = $"{Path.GetFileName(imagePath)} | Prediction: {label} ({confidenceText})";
                lblStatus.Text = $"✅ Single image predicted: {label} ({confidenceText})";
                lblStatus.BackColor = resultColor;
                lblStatus.ForeColor = SystemColors.ControlText;
            }
            catch (Exception ex)
            {
                lblSingleImageResult.Visible = true;
                lblSingleImageResult.Text = $"❌ Prediction failed: {ex.Message}";
                lblSingleImageResult.BackColor = Color.FromArgb(255, 235, 238);
                lblSingleImageResult.ForeColor = Color.FromArgb(211, 47, 47);
                lblStatus.Text = $"❌ Prediction failed: {ex.Message}";
                MessageBox.Show($"Failed to predict image:\n\n{ex.Message}",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Add after BtnSelectSingleImage_Click method:

        //private void BtnMonitorFolder_Click(object sender, EventArgs e)
        //{
        //    if (_folderWatcher == null)
        //    {
        //        // Start monitoring
        //        StartFolderMonitoring();
        //    }
        //    else
        //    {
        //        // Stop monitoring
        //        StopFolderMonitoring();
        //    }
        //}

        //private void StartFolderMonitoring()
        //{
        //    if (_predictor == null)
        //    {
        //        MessageBox.Show("Model not loaded. Please configure a model first.",
        //            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //        return;
        //    }

        //    using var dialog = new FolderBrowserDialog
        //    {
        //        Description = "Select root folder containing class subfolders (OK, NG, etc.)"
        //    };

        //    if (dialog.ShowDialog() != DialogResult.OK)
        //        return;

        //    _monitoredFolder = dialog.SelectedPath;

        //    // Verify it has subfolders
        //    var classFolders = Directory.GetDirectories(_monitoredFolder);
        //    if (classFolders.Length == 0)
        //    {
        //        MessageBox.Show("Selected folder has no subfolders.\n\n" +
        //                       "Please select a folder containing class subfolders like 'OK', 'NG', etc.",
        //            "No Class Folders", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        //        return;
        //    }

        //    try
        //    {
        //        // Initialize timer for batch processing
        //        _processingTimer = new System.Windows.Forms.Timer();
        //        _processingTimer.Interval = 2000; // Process queue every 2 seconds
        //        _processingTimer.Tick += ProcessImageQueue;
        //        _processingTimer.Start();

        //        // Setup FileSystemWatcher
        //        _folderWatcher = new FileSystemWatcher(_monitoredFolder)
        //        {
        //            IncludeSubdirectories = true,
        //            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        //            Filter = "*.*"
        //        };

        //        _folderWatcher.Created += OnNewImageDetected;
        //        _folderWatcher.EnableRaisingEvents = true;

        //        btnMonitorFolder.Text = "👁️ Monitor Folder (ON)";
        //        btnMonitorFolder.BackColor = Color.FromArgb(76, 175, 80); // Green

        //        lblStatus.Text = $"✅ Monitoring: {_monitoredFolder}\n" +
        //                        $"   Class folders: {string.Join(", ", classFolders.Select(f => Path.GetFileName(f)))}";

        //        MessageBox.Show($"Folder monitoring started!\n\n" +
        //                       $"Monitoring: {_monitoredFolder}\n" +
        //                       $"Class folders: {classFolders.Length}\n\n" +
        //                       $"New images will be automatically predicted.",
        //            "Monitoring Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
        //    }
        //    catch (Exception ex)
        //    {
        //        MessageBox.Show($"Failed to start monitoring:\n{ex.Message}",
        //            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //        StopFolderMonitoring();
        //    }
        //}
        //Hamza 16-11-26
        //private int _checkedCount = 0;
        //private int _correctCount = 0;

        //private void StartFolderMonitoring()
        //{
        //    if (_predictor == null)
        //    {
        //        MessageBox.Show("Model not loaded. Please configure a model first.",
        //            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //        return;
        //    }

        //    using var dialog = new FolderBrowserDialog
        //    {
        //        Description = "Select root folder containing class subfolders (OK, NG, etc.)"
        //    };

        //    if (dialog.ShowDialog() != DialogResult.OK) return;

        //    _monitoredFolder = dialog.SelectedPath;

        //    var classFolders = Directory.GetDirectories(_monitoredFolder);
        //    if (classFolders.Length == 0)
        //    {
        //        MessageBox.Show(
        //            "Selected folder has no subfolders.\n\n" +
        //            "Please select a folder containing class subfolders like 'OK', 'NG', etc.",
        //            "No Class Folders", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        //        return;
        //    }

        //    try
        //    {
        //        // Reset session state
        //        _criticalMissCount = 0;
        //        _falseAlarmCount = 0;
        //        _abnormalCount = 0;
        //        _checkedCount = 0;
        //        _correctCount = 0;
        //        _rootIgnoredCount = 0;
        //        _rootIgnoredReported = 0;
        //        _fileRetryCount.Clear();
        //        lock (_newImageQueue) { _newImageQueue.Clear(); }

        //        _folderWatcher = new FileSystemWatcher(_monitoredFolder)
        //        {
        //            IncludeSubdirectories = true,
        //            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        //            Filter = "*.*",
        //            InternalBufferSize = 65536
        //        };
        //        _folderWatcher.Created += OnNewImageDetected;
        //        _folderWatcher.Renamed += OnImageRenamed;
        //        _folderWatcher.Deleted += OnImageDeleted;
        //        _folderWatcher.Error += OnWatcherError;

        //        SeedSeenImages();                       // images already there are NOT re-predicted
        //        _folderWatcher.EnableRaisingEvents = true;

        //        _lastScanUtc = DateTime.UtcNow;
        //        _processingTimer = new System.Windows.Forms.Timer();
        //        _processingTimer.Interval = 2000;
        //        _processingTimer.Tick += ProcessImageQueue;
        //        _processingTimer.Start();

        //        btnMonitorFolder.Text = "👁️ Monitor Folder (ON)";
        //        btnMonitorFolder.BackColor = Color.FromArgb(76, 175, 80);

        //        lblStatus.Text = $"✅ Monitoring: {_monitoredFolder}\n" +
        //                         $"   Class folders: {string.Join(", ", classFolders.Select(f => Path.GetFileName(f)))}\n" +
        //                         $"   Waiting for NEW images (existing ones are ignored)...";
        //        lblStatus.BackColor = SystemColors.Control;
        //        lblStatus.ForeColor = SystemColors.ControlText;

        //        LogMonitor($"=== Monitoring started: {_monitoredFolder} ===");

        //        MessageBox.Show(
        //            $"Folder monitoring started!\n\n" +
        //            $"Monitoring: {_monitoredFolder}\n" +
        //            $"Class folders: {classFolders.Length}\n\n" +
        //            $"New images placed inside a class subfolder (OK, NG...) will be predicted.\n" +
        //            $"Only mismatches are listed in the grid.\n" +
        //            $"🔴 Critical misses (NG→OK) trigger the USB light + red alert.",
        //            "Monitoring Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
        //    }
        //    catch (Exception ex)
        //    {
        //        MessageBox.Show($"Failed to start monitoring:\n{ex.Message}",
        //            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        //        StopFolderMonitoring();
        //    }
        //}
        //Hamza 16-11-26
        //private void ShowMonitorSummary(string lastLine, Color back)
        //{
        //    lblStatus.Text =
        //        $"👁️ Monitoring: {_checkedCount} checked | ✅ {_correctCount} correct | " +
        //        $"🟡 {_falseAlarmCount} false alarms | 🔴 {_criticalMissCount} critical misses\n" +
        //        lastLine;
        //    lblStatus.BackColor = back;
        //    lblStatus.ForeColor = SystemColors.ControlText;
        //}

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopFolderMonitoring();
            _usbPortController?.Dispose();
            _usbLight?.Dispose();
            _torchChecker?.Dispose();
            _oneClassChecker?.Dispose();
            _onnxChecker?.Dispose();
            base.OnFormClosing(e);
        }

        //Hamza 16-11-26
        // Update StopFolderMonitoring
        //private void StopFolderMonitoring()
        //{
        //    if (_folderWatcher != null)
        //    {
        //        _folderWatcher.EnableRaisingEvents = false;
        //        _folderWatcher.Dispose();
        //        _folderWatcher = null;
        //    }

        //    if (_processingTimer != null)
        //    {
        //        _processingTimer.Stop();
        //        _processingTimer.Dispose();
        //        _processingTimer = null;
        //    }

        //    lock (_newImageQueue) { _newImageQueue.Clear(); _seenImages.Clear(); }
        //    _fileRetryCount.Clear();
        //    _monitoredFolder = null;
        //    _abnormalCount = 0;

        //    // Turn off USB light when stopping
        //    if (_usbLight.IsConnected)
        //    {
        //        _usbLight.TurnOff();
        //    }

        //    btnMonitorFolder.Text = "👁️ Monitor Folder (OFF)";
        //    btnMonitorFolder.BackColor = Color.FromArgb(156, 39, 176); // Purple

        //    lblStatus.Text = "⏹️ Folder monitoring stopped";
        //}

        //private void OnNewImageDetected(object sender, FileSystemEventArgs e)
        //{
        //    var ext = Path.GetExtension(e.FullPath).ToLower();
        //    if (ext != ".jpg" && ext != ".jpeg" && ext != ".png" && ext != ".bmp")
        //        return;

        //    var parentFolder = Path.GetDirectoryName(e.FullPath);
        //    if (parentFolder == _monitoredFolder)
        //        return; // only process files inside class subfolders

        //    bool added = false;
        //    lock (_newImageQueue)
        //    {
        //        if (!_newImageQueue.Contains(e.FullPath))
        //        {
        //            _newImageQueue.Enqueue(e.FullPath);
        //            added = true;
        //        }
        //    }

        //    if (added)
        //        Console.WriteLine($"📥 New image detected: {Path.GetFileName(e.FullPath)}");
        //}

        // Updated ProcessImageQueue with USB light control
        //private void ProcessImageQueue(object sender, EventArgs e)
        //{
        //    if (_isProcessingQueue || _predictor == null)
        //        return;

        //    string imagePath = null;
        //    lock (_newImageQueue)
        //    {
        //        if (_newImageQueue.Count == 0)
        //            return;
        //        imagePath = _newImageQueue.Dequeue();
        //    }

        //    _isProcessingQueue = true;

        //    try
        //    {
        //        // Verify file still exists and is accessible
        //        if (!File.Exists(imagePath))
        //        {
        //            Console.WriteLine($"⚠️ File no longer exists: {Path.GetFileName(imagePath)}");
        //            return;
        //        }

        //        // Wait for file to be fully written
        //        for (int i = 0; i < 3; i++)
        //        {
        //            try
        //            {
        //                using (var fs = File.Open(imagePath, FileMode.Open, FileAccess.Read, FileShare.None))
        //                {
        //                    break; // File is accessible
        //                }
        //            }
        //            catch (IOException)
        //            {
        //                if (i == 2) throw;
        //                Thread.Sleep(500);
        //            }
        //        }

        //        // Get class folder name
        //        var classFolder = new DirectoryInfo(Path.GetDirectoryName(imagePath)).Name;

        //        // Predict
        //        var (label, confidence) = _predictor.PredictWithConfidence(imagePath);
        //        string cleanLabel = label?.Trim().Trim('"') ?? "Unknown";

        //        // Check for mismatch (abnormal)
        //        bool isAbnormal = !classFolder.Equals(cleanLabel, StringComparison.OrdinalIgnoreCase);

        //        // Log to console
        //        Console.WriteLine($"🔍 Auto-predicted: {Path.GetFileName(imagePath)}");
        //        Console.WriteLine($"   Folder: {classFolder} | Prediction: {cleanLabel} ({confidence:P2})");

        //        if (isAbnormal)
        //        {
        //            _abnormalCount++;
        //            Console.WriteLine($"⚠️ ABNORMAL DETECTED! Count: {_abnormalCount}");

        //            // Turn ON USB light for abnormal detection
        //            if (_usbLight.IsConnected)
        //            {
        //                _usbLight.TurnOn();
        //            }
        //        }
        //        else
        //        {
        //            Console.WriteLine($"✅ Normal classification");

        //            // Turn OFF USB light if no more abnormals in queue
        //            if (_abnormalCount == 0 && _usbLight.IsConnected)
        //            {
        //                _usbLight.TurnOff();
        //            }
        //        }

        //        // Update status
        //        string statusEmoji = isAbnormal ? "⚠️" : "✅";
        //        Color statusColor = isAbnormal
        //            ? Color.FromArgb(255, 235, 238)  // Light red
        //            : Color.FromArgb(232, 245, 233); // Light green

        //        Invoke(new Action(() =>
        //        {
        //            lblStatus.Text = $"{statusEmoji} Auto-prediction:\n" +
        //                           $"   File: {Path.GetFileName(imagePath)}\n" +
        //                           $"   Folder: {classFolder} → Predicted: {cleanLabel} ({confidence:P2})\n" +
        //                           $"   Abnormal detections: {_abnormalCount}";
        //            lblStatus.BackColor = statusColor;
        //        }));

        //        // Add to results if mismatch detected
        //        if (isAbnormal)
        //        {
        //            Invoke(new Action(() =>
        //            {
        //                _results.Add(new ImageResult
        //                {
        //                    FileName = Path.GetFileName(imagePath),
        //                    ImagePath = imagePath,
        //                    Subfolder = classFolder,
        //                    PredictedLabel = cleanLabel,
        //                    CorrectedLabel = cleanLabel,
        //                    Confidence = confidence
        //                });

        //                // Refresh grid
        //                PopulateGrid(_results);
        //                PopulateFilters();

        //                // Show notification for high-confidence mismatches
        //                if (confidence > 0.7f)
        //                {
        //                    // Play alert sound
        //                    System.Media.SystemSounds.Exclamation.Play();

        //                    MessageBox.Show(
        //                        $"⚠️ ABNORMAL DETECTION!\n\n" +
        //                        $"File: {Path.GetFileName(imagePath)}\n" +
        //                        $"Current Folder: {classFolder}\n" +
        //                        $"Predicted: {cleanLabel} ({confidence:P2})\n\n" +
        //                        $"USB Light has been turned ON.\n" +
        //                        $"Total abnormals: {_abnormalCount}\n\n" +
        //                        $"Please review and correct.",
        //                        "Quality Alert",
        //                        MessageBoxButtons.OK,
        //                        MessageBoxIcon.Warning);
        //                }
        //            }));
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        Console.WriteLine($"❌ Failed to process {Path.GetFileName(imagePath)}: {ex.Message}");
        //    }
        //    finally
        //    {
        //        _isProcessingQueue = false;
        //    }
        //}
        //Hamza 16-11-26
        //private readonly Dictionary<string, int> _fileRetryCount = new();
        //private void ProcessImageQueue(object sender, EventArgs e)
        //{
        //    if (_isProcessingQueue || _predictor == null) return;

        //    // Safety net: pick up files the watcher missed
        //    if ((DateTime.UtcNow - _lastScanUtc).TotalSeconds >= 5)
        //    {
        //        _lastScanUtc = DateTime.UtcNow;
        //        ScanForNewImages();
        //    }

        //    string imagePath = null;
        //    bool queueEmpty;
        //    lock (_newImageQueue)
        //    {
        //        queueEmpty = _newImageQueue.Count == 0;
        //        if (!queueEmpty) imagePath = _newImageQueue.Dequeue();
        //    }

        //    if (queueEmpty)
        //    {
        //        int ignored = Volatile.Read(ref _rootIgnoredCount);
        //        if (ignored > _rootIgnoredReported)
        //        {
        //            _rootIgnoredReported = ignored;
        //            lblStatus.Text = $"⚠️ {ignored} image(s) were put directly in the monitored folder and ignored.\n" +
        //                             $"   Put images inside a class subfolder such as OK or NG.";
        //            lblStatus.BackColor = Color.FromArgb(255, 235, 238);
        //            lblStatus.ForeColor = SystemColors.ControlText;
        //        }
        //        return;
        //    }

        //    _isProcessingQueue = true;
        //    var sw = System.Diagnostics.Stopwatch.StartNew();

        //    try
        //    {
        //        if (!File.Exists(imagePath))
        //        {
        //            _fileRetryCount.Remove(imagePath);
        //            return;
        //        }

        //        // Still being written? Put it back and try on a later tick - never block the UI.
        //        if (!IsFileReady(imagePath))
        //        {
        //            _fileRetryCount.TryGetValue(imagePath, out int tries);
        //            if (tries < 15)   // about 30 s at a 2 s tick
        //            {
        //                _fileRetryCount[imagePath] = tries + 1;
        //                lock (_newImageQueue) { _newImageQueue.Enqueue(imagePath); }
        //                lblStatus.Text = $"⏳ Waiting for {Path.GetFileName(imagePath)} to finish writing " +
        //                                 $"(attempt {tries + 1}/15)...";
        //                if (tries == 0) LogMonitor($"NOT READY (still being written): {imagePath}");
        //            }
        //            else
        //            {
        //                _fileRetryCount.Remove(imagePath);
        //                LogMonitor($"GAVE UP (file stayed locked by a writer): {imagePath}");
        //                lblStatus.Text = $"❌ Gave up on {Path.GetFileName(imagePath)} - file stayed locked.";
        //            }
        //            return;
        //        }
        //        _fileRetryCount.Remove(imagePath);

        //        // Ground truth = the subfolder the image was placed in BEFORE prediction
        //        string groundTruth = new DirectoryInfo(Path.GetDirectoryName(imagePath)).Name;

        //        // Same ROI-cropped input that Select Folder uses
        //        string processedPath = PreprocessForPrediction(imagePath);
        //        bool isTempFile = processedPath != imagePath;

        //        (string Label, float Confidence) prediction;
        //        try
        //        {
        //            prediction = PredictAny(processedPath);
        //        }
        //        finally
        //        {
        //            if (isTempFile && File.Exists(processedPath))
        //                File.Delete(processedPath);
        //        }
        //        var (label, confidence) = prediction;
        //        string cleanLabel = label?.Trim().Trim('"') ?? "Unknown";
        //        string fileName = Path.GetFileName(imagePath);

        //        // CRITICAL MISS: NG folder predicted OK | FALSE ALARM: OK folder predicted NG
        //        bool isCriticalMiss = groundTruth.Equals("NG", StringComparison.OrdinalIgnoreCase)
        //                           && cleanLabel.Equals("OK", StringComparison.OrdinalIgnoreCase);
        //        bool isFalseAlarm = groundTruth.Equals("OK", StringComparison.OrdinalIgnoreCase)
        //                           && cleanLabel.Equals("NG", StringComparison.OrdinalIgnoreCase);
        //        bool isCorrect = !isCriticalMiss && !isFalseAlarm;

        //        string verdict = isCriticalMiss ? "🔴 Critical miss"
        //                       : isFalseAlarm ? "🟡 False alarm"
        //                       : "✅ Correct";

        //        _checkedCount++;
        //        if (isCorrect) _correctCount++;

        //        // Only MISMATCHES go into the grid
        //        if (!isCorrect)
        //        {
        //            Invoke(new Action(() => AddMonitoredRow(new ImageResult
        //            {
        //                FileName = fileName,
        //                ImagePath = imagePath,
        //                Subfolder = groundTruth,
        //                PredictedLabel = cleanLabel,
        //                CorrectedLabel = cleanLabel,
        //                Confidence = confidence,
        //                Verdict = verdict
        //            })));
        //        }

        //        if (isCriticalMiss)
        //        {
        //            _criticalMissCount++;
        //            _abnormalCount++;
        //            if (_usbLight.IsConnected)
        //                _usbLight.TurnOn();

        //            Invoke(new Action(() => FlashCriticalAlert(imagePath, fileName, confidence)));
        //        }
        //        else if (isFalseAlarm)
        //        {
        //            _falseAlarmCount++;
        //            Invoke(new Action(() => ShowMonitorSummary(
        //                $"   Last: {fileName} is in OK but predicted NG ({confidence:P1}) - see grid",
        //                Color.FromArgb(255, 248, 220))));
        //        }
        //        else
        //        {
        //            if (_criticalMissCount == 0 && _usbLight.IsConnected)
        //                _usbLight.TurnOff();

        //            Invoke(new Action(() => ShowMonitorSummary(
        //                $"   Last: {fileName} → {cleanLabel} ({confidence:P1}) matches folder {groundTruth}",
        //                Color.FromArgb(232, 245, 233))));
        //        }

        //        LogMonitor($"{fileName} folder={groundTruth} pred={cleanLabel} " +
        //                   $"{confidence:P1} {verdict} | {sw.ElapsedMilliseconds} ms | rows={_results.Count}");
        //    }
        //    catch (Exception ex)
        //    {
        //        LogMonitor($"ERROR {Path.GetFileName(imagePath)}: {ex}");
        //        lblStatus.Text = $"❌ Error on {Path.GetFileName(imagePath)}: {ex.Message}";
        //    }
        //    finally
        //    {
        //        _isProcessingQueue = false;
        //    }
        //}

        private async void FlashCriticalAlert(string imagePath, string fileName, float confidence)
        {
            // Show the offending image immediately so the operator can see it
            if (File.Exists(imagePath))
            {
                pictureBox.Image?.Dispose();
                using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                pictureBox.Image = Image.FromStream(fs);
            }

            // Set status to urgent red with white text
            lblStatus.Text = $"🔴 CRITICAL MISS #{_criticalMissCount} — DEFECTIVE PRODUCT PASSED AS OK!\n" +
                                  $"   File: {fileName}  |  Confidence: {confidence:P2}\n" +
                                  $"   USB alert light is ON — inspect this product immediately.\n" +
                                  $"   Click 'Clear Alerts' once the product has been removed.";
            lblStatus.BackColor = Color.FromArgb(211, 47, 47);  // strong red
            lblStatus.ForeColor = Color.White;

            // Pulse 6 times (red ↔ darker red) to catch the operator's eye
            for (int i = 0; i < 6; i++)
            {
                lblStatus.BackColor = i % 2 == 0
                    ? Color.FromArgb(211, 47, 47)   // red
                    : Color.FromArgb(183, 28, 28);  // darker red
                await Task.Delay(250);
            }

            // Settle on steady red — stays until operator clicks Clear Alerts
            lblStatus.BackColor = Color.FromArgb(211, 47, 47);
            lblStatus.ForeColor = Color.White;
        }

        // Add button to clear abnormal count and turn off light
        private void BtnClearAbnormals_Click(object sender, EventArgs e)
        {
            if (_criticalMissCount == 0 && _falseAlarmCount == 0 && _abnormalCount == 0)
            {
                MessageBox.Show("No alerts to clear.", "Nothing to Clear",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var result = MessageBox.Show(
                $"Clear all alerts and turn off USB light?\n\n" +
                $"🔴 Critical misses (NG→OK):  {_criticalMissCount}\n" +
                $"🟡 False alarms   (OK→NG):   {_falseAlarmCount}\n\n" +
                $"Session counters will reset. Monitoring continues.",
                "Clear Alerts", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
            {
                _criticalMissCount = 0;
                _falseAlarmCount = 0;
                _abnormalCount = 0;

                if (_usbLight.IsConnected)
                    _usbLight.TurnOff();

                lblStatus.Text = "✅ Alerts cleared — monitoring continues.";
                lblStatus.BackColor = Color.FromArgb(232, 245, 233); // soft green
                lblStatus.ForeColor = SystemColors.ControlText;       // restore default
            }
        }


        private Rectangle _roiRect = Rectangle.Empty;

        //private class RoiConfig
        //{
        //    public int RoiX { get; set; }
        //    public int RoiY { get; set; }
        //    public int RoiW { get; set; }
        //    public int RoiH { get; set; }
        //    public int ImageWidth { get; set; } = 224;   // add these
        //    public int ImageHeight { get; set; } = 224;  // add these
        //}
        public class ImageResult
        {
            public string? FileName { get; set; }
            public string? ImagePath { get; set; }
            public string? Subfolder { get; set; }
            public string? PredictedLabel { get; set; }
            public string? CorrectedLabel { get; set; }
            public float Confidence { get; set; }
            public string? Verdict { get; set; }
            public string? Why { get; set; }
            public string? SourceId { get; set; }
            public DateTime ScannedAt { get; set; } = DateTime.Now;
        }
        private static (string Label, float Confidence) TorchWithReview(
     TorchImageChecker.Prediction r, float sure, float low)
        {
            var names = r.ScoreMap.Keys.ToArray();
            var scores = r.ScoreMap.Values.ToArray();
            return DecideFromScores(names, scores, r.Label);
        }
        private void screwPositionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!AdminAuth.Require(this)) return;
            using var f = new Image_Checker.WinForm.ScrewPositionEditorForm();
            f.ShowDialog(this);
        }

        private ComboBox? cbTimeFilter;
        private void EnsureTimeFilter()
        {
            if (cbTimeFilter != null) return;

            cbTimeFilter = new ComboBox
            {
                Name = "cbTimeFilter",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 120,
                Font = cbPredFilter.Font,
                Margin = cbPredFilter.Margin
            };
            cbTimeFilter.Items.AddRange(new object[]
                { "All time", "Last 1 hour", "Last 2 hours", "Last 3 hours", "Last 4 hours" });
            cbTimeFilter.SelectedIndex = 0;
            cbTimeFilter.SelectedIndexChanged += ApplyFilters;

            var parent = cbPredFilter.Parent!;
            if (parent is FlowLayoutPanel)
            {
                parent.Controls.Add(cbTimeFilter);
                parent.Controls.SetChildIndex(cbTimeFilter, parent.Controls.GetChildIndex(cbPredFilter) + 1);
            }
            else
            {
                // absolute layout: to the right of the prediction filter.
                // If it overlaps another control, change this Location (or drag it in the designer later).
                cbTimeFilter.Location = new Point(cbPredFilter.Right + 8, cbPredFilter.Top);
                parent.Controls.Add(cbTimeFilter);
                cbTimeFilter.BringToFront();
            }
        }
    }
}