using Image_Checker.WinForm.Auth;
using Image_Checker.WinForm.Styling;

namespace Image_Checker.WinForm
{
    // NEW FILE -> Image_Checker.WinForm\Form1.Settings.cs
    // Builds the Settings menu in the Noise Checker style. It REUSES the existing menu items and their
    // existing Click handlers (nothing is rewritten); the password is asked inside those handlers
    // (see EDITS_TO_MAKE.txt), so every way of opening a protected form goes through the same check.
    public partial class Form1
    {
        private ToolStripMenuItem? _miLockSettings;

        /// <summary>Call once in the constructor, right after InitializeComponent().</summary>
        private void BuildSettingsMenu()
        {
            var renderer = new NoiseMenuRenderer();

            // menu bar
            menuStrip.Renderer = renderer;
            menuStrip.GripStyle = ToolStripGripStyle.Hidden;
            menuStrip.BackColor = AppTheme.Ink;
            menuStrip.ForeColor = Color.White;
            menuStrip.Padding = new Padding(8, 4, 0,4);

            menuFile.Text = "Settings";
            menuFile.Tag = new MenuMeta { Glyph = "⚙", TopLevel = true };
            menuFile.Font = AppTheme.F(AppTheme.BodyFont, 10.5f, FontStyle.Bold);
            menuFile.AutoSize = true;
            menuFile.Padding = new Padding(8, 0, 18, 3);
            menuFile.Overflow = ToolStripItemOverflow.Never;

            // drop-down
            var dd = (ToolStripDropDownMenu)menuFile.DropDown;
            dd.Renderer = renderer;
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = false;
            dd.BackColor = AppTheme.Ink;
            dd.Padding = new Padding(0, 6, 0, 8);
            dd.MinimumSize = new Size(380, 0);
            dd.AutoSize = true;
            dd.Padding = new Padding(0, 6, 0, 8);
            menuFile.DropDownItems.Clear();

            // ── MODEL ──
            menuFile.DropDownItems.Add(Header("MODEL"));
            menuFile.DropDownItems.Add(Style(menuBuildModel, "Build New Model", "✦", locked: true));
            menuFile.DropDownItems.Add(Style(menuSelectModel, "Select Base Folder", "⌂", locked: true));
            menuFile.DropDownItems.Add(Style(menuEvaluateModel, "Evaluate Model (OK/NG)", "◎", locked: true));
            menuFile.DropDownItems.Add(Style(screwPositionToolStripMenuItem, "Screw Position", "⌖", locked: true));
            menuFile.DropDownItems.Add(new ToolStripSeparator());

            // ── DATA ──
            menuFile.DropDownItems.Add(Header("DATA"));
            menuFile.DropDownItems.Add(Style(menuChangeBasePath, "Change Base Path", "⇄", locked: true));
            menuFile.DropDownItems.Add(Style(manageCorrectionsToolStripMenuItem, "Manage Corrections", "✎", locked: true));
            var miDuplicates = Style(new ToolStripMenuItem(), "Remove Duplicate Images", "❐", locked: true);
            miDuplicates.Click += (_, _) => OpenDuplicateCleaner();
            menuFile.DropDownItems.Add(miDuplicates);
            menuFile.DropDownItems.Add(new ToolStripSeparator());

            // ── SYSTEM ──
            menuFile.DropDownItems.Add(Header("SYSTEM"));
            menuFile.DropDownItems.Add(Style(verifyAllSettingToolStripMenuItem, "Verify All Settings", "✔", locked: true));
            menuFile.DropDownItems.Add(Style(MenuConnectUsbLight, "Connect USB Light", "⚡", locked: true));
            menuFile.DropDownItems.Add(new ToolStripSeparator());

            // ── REPORTS (no password) ──
            menuFile.DropDownItems.Add(Header("REPORTS"));
            var miReport = Style(new ToolStripMenuItem(), "Daily Report", "▥", locked: false);
            miReport.Click += (_, _) => OpenDailyReport();
            menuFile.DropDownItems.Add(miReport);
            var miLogs = Style(new ToolStripMenuItem(), "Log Viewer", "☰", locked: false);
            miLogs.Click += (_, _) => OpenLogViewer();
            menuFile.DropDownItems.Add(miLogs);
            menuFile.DropDownItems.Add(new ToolStripSeparator());

            // ── ACCESS ──
            menuFile.DropDownItems.Add(Header("ACCESS"));
            _miLockSettings = Style(new ToolStripMenuItem(), "Lock Settings", "", locked: false, leftLock: true);
            _miLockSettings.Click += (_, _) =>
            {
                AdminAuth.Lock();
                lblStatus.Text = "🔒 Settings locked. The administrator password is needed again.";
            };
            menuFile.DropDownItems.Add(_miLockSettings);
            var miPassword = Style(new ToolStripMenuItem(), "Change Admin Password", "✎", locked: true);
            miPassword.Click += (_, _) =>
            {
                if (AdminAuth.ChangePassword(this)) lblStatus.Text = "✅ Administrator password saved.";
            };
            menuFile.DropDownItems.Add(miPassword);

            // "Lock Settings" only makes sense while a session is open
            menuFile.DropDownOpening += (_, _) => _miLockSettings.Enabled = AdminAuth.IsUnlocked;
        }

        private static ToolStripMenuItem Style(ToolStripMenuItem item, string text, string glyph,
                                               bool locked, bool leftLock = false)
        {
            item.Text = text;                                   // the old emoji prefix is replaced by a proper icon
            item.Tag = new MenuMeta { Glyph = glyph, Locked = locked, LeftLock = leftLock };
            item.Font = AppTheme.F(AppTheme.BodyFont, 10.5f);
            item.ForeColor = Color.White;
            item.BackColor = AppTheme.Ink;
            item.Padding = new Padding(0, 9, 0, 9);
            item.AutoSize = true;
            item.Image = null;
            return item;
        }

        private static ToolStripMenuItem Header(string text)
        {
            return new ToolStripMenuItem(text.ToUpperInvariant())
            {
                Tag = new MenuMeta { Header = true },
                Font = AppTheme.F(AppTheme.BodyFont, 8.5f, FontStyle.Bold),
                Padding = new Padding(12, 8, 12, 4),
                AutoSize = true,
                Enabled = false,
                ForeColor = Color.FromArgb(150, 160, 175),
                BackColor = AppTheme.Ink
            };
        }

        // ─────────────────────────────────────────────────────────────
        //  Entries that used to be lambdas in the constructor
        // ─────────────────────────────────────────────────────────────

        /// <summary>Protected: it deletes files.</summary>
        private void OpenDuplicateCleaner()
        {
            if (!AdminAuth.Require(this)) return;
            using var f = new DuplicateCleanerForm(_basePath);
            f.ShowDialog(this);
        }

        /// <summary>Open to everyone.</summary>
        private void OpenDailyReport()
        {
            // the report needs the saved monitor folders even when monitoring was never started in this session
            if (_profiles.Count == 0)
            {
                try { LoadProfiles(); } catch { /* the report then shows its own "no sources" message */ }
            }
            using var f = new DailyReportForm(_profiles, predictionLogDir: null);
            f.ShowDialog(this);
        }

        /// <summary>Open to everyone. (Same behaviour as the block you had in the constructor.)</summary>
        private void OpenLogViewer()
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
        }
    }
}
