using Image_Checker.WinForm.Auth;
using Image_Checker.WinForm.Styling;

namespace Image_Checker.WinForm
{
    // FILE -> Image_Checker.WinForm\Form1.Settings.cs
    // Builds the Settings menu in the Noise Checker style. It REUSES the existing menu items and their
    // existing Click handlers (nothing is rewritten); the password is asked inside those handlers,
    // so every way of opening a protected form goes through the same check.
    //
    // Responsive for 1366x768 displays: automatically uses compact typography and tighter vertical
    // padding on screens <= 800px tall so the entire dropdown fits without clipping or scroll arrows.
    public partial class Form1
    {
        private ToolStripMenuItem? _miLockSettings;

        /// <summary>Call once in the constructor, right after InitializeComponent().</summary>
        private void BuildSettingsMenu()
        {
            var renderer = new NoiseMenuRenderer();
            var workArea = Screen.FromControl(this).WorkingArea;

            // Normalize height by DPI so 1920x1200 @ 125%-150% scaling gets the right density
            // without breaking 1366x768 @ 100%
            float dpiScale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
            int ScalePx(int px) => (int)Math.Round(px * dpiScale);
            bool compact = (workArea.Height / dpiScale) <= 820f;

            // ── Menu bar ──
            menuStrip.Renderer = renderer;
            menuStrip.GripStyle = ToolStripGripStyle.Hidden;
            menuStrip.BackColor = AppTheme.Ink;
            menuStrip.ForeColor = Color.White;
            menuStrip.Padding = compact
                ? new Padding(ScalePx(8), ScalePx(2), 0, ScalePx(2))
                : new Padding(ScalePx(8), ScalePx(4), 0, ScalePx(4));

            menuFile.Text = "Settings";
            menuFile.Tag = new MenuMeta { Glyph = "⚙", TopLevel = true };
            menuFile.Font = AppTheme.F(AppTheme.BodyFont, compact ? 9.75f : 10.5f, FontStyle.Bold);
            menuFile.Padding = compact
                ? new Padding(ScalePx(8), 0, ScalePx(14), ScalePx(2))
                : new Padding(ScalePx(8), 0, ScalePx(18), ScalePx(3));
            menuFile.Overflow = ToolStripItemOverflow.Never;

            // Measure "Settings" and add room for the custom gear glyph so the trailing 's' never clips/overlaps
            var topTextSize = TextRenderer.MeasureText(menuFile.Text, menuFile.Font);
            menuFile.AutoSize = false;
            menuFile.Size = new Size(
                topTextSize.Width + ScalePx(52),
                topTextSize.Height + ScalePx(compact ? 10 : 12));

            // ── Drop-down container ──
            var dd = (ToolStripDropDownMenu)menuFile.DropDown;
            dd.Renderer = renderer;
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = false;
            dd.BackColor = AppTheme.Ink;
            dd.AutoClose = true;
            dd.Padding = compact
                ? new Padding(0, ScalePx(4), 0, ScalePx(4))
                : new Padding(0, ScalePx(6), 0, ScalePx(8));
            dd.AutoSize = true;
            menuFile.DropDownItems.Clear();

            // Helper to keep separators tight on compact/high-DPI screens
            ToolStripSeparator Separator() => new()
            {
                Margin = compact
                    ? new Padding(0, ScalePx(1), 0, ScalePx(1))
                    : new Padding(0, ScalePx(3), 0, ScalePx(3)),
                Padding = Padding.Empty
            };

            // ── MODEL ──
            menuFile.DropDownItems.Add(Header("MODEL", compact, dpiScale));
            menuFile.DropDownItems.Add(Style(menuBuildModel, "Build New Model", "✦", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Style(menuSelectModel, "Select Base Folder", "⌂", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Style(menuEvaluateModel, "Evaluate Model (OK/NG)", "◎", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Style(screwPositionToolStripMenuItem, "Screw Position", "⌖", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Separator());

            // ── DATA ──
            menuFile.DropDownItems.Add(Header("DATA", compact, dpiScale));
            menuFile.DropDownItems.Add(Style(menuChangeBasePath, "Change Base Path", "⇄", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Style(manageCorrectionsToolStripMenuItem, "Manage Corrections", "✎", locked: true, compact: compact, dpiScale: dpiScale));
            var miDuplicates = Style(new ToolStripMenuItem(), "Remove Duplicate Images", "❐", locked: true, compact: compact, dpiScale: dpiScale);
            miDuplicates.Click += (_, _) => OpenDuplicateCleaner();
            menuFile.DropDownItems.Add(miDuplicates);
            menuFile.DropDownItems.Add(Separator());

            // ── SYSTEM ──
            menuFile.DropDownItems.Add(Header("SYSTEM", compact, dpiScale));
            menuFile.DropDownItems.Add(Style(verifyAllSettingToolStripMenuItem, "Verify All Settings", "✔", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Style(MenuConnectUsbLight, "Connect USB Light", "⚡", locked: true, compact: compact, dpiScale: dpiScale));
            menuFile.DropDownItems.Add(Separator());

            // ── REPORTS (no password) ──
            menuFile.DropDownItems.Add(Header("REPORTS", compact, dpiScale));
            var miReport = Style(new ToolStripMenuItem(), "Daily Report", "▥", locked: false, compact: compact, dpiScale: dpiScale);
            miReport.Click += (_, _) => OpenDailyReport();
            menuFile.DropDownItems.Add(miReport);
            var miLogs = Style(new ToolStripMenuItem(), "Log Viewer", "☰", locked: false, compact: compact, dpiScale: dpiScale);
            miLogs.Click += (_, _) => OpenLogViewer();
            menuFile.DropDownItems.Add(miLogs);
            menuFile.DropDownItems.Add(Separator());

            // ── ACCESS ──
            menuFile.DropDownItems.Add(Header("ACCESS", compact, dpiScale));
            _miLockSettings = Style(new ToolStripMenuItem(), "Lock Settings", "", locked: false, leftLock: true, compact: compact, dpiScale: dpiScale);
            _miLockSettings.Click += (_, _) =>
            {
                AdminAuth.Lock();
                lblStatus.Text = "🔒 Settings locked. The administrator password is needed again.";
            };
            menuFile.DropDownItems.Add(_miLockSettings);
            var miPassword = Style(new ToolStripMenuItem(), "Change Admin Password", "✎", locked: true, compact: compact, dpiScale: dpiScale);
            miPassword.Click += (_, _) =>
            {
                if (AdminAuth.ChangePassword(this)) lblStatus.Text = "✅ Administrator password saved.";
            };
            menuFile.DropDownItems.Add(miPassword);

            // Size every item and separator to the full dropdown width so custom left glyphs + right
            // lock icons never truncate labels with "..." or leave empty space on the right
            int maxTextWidth = 0;
            foreach (ToolStripItem entry in menuFile.DropDownItems)
            {
                if (entry is ToolStripMenuItem mi && !string.IsNullOrEmpty(mi.Text))
                {
                    int w = TextRenderer.MeasureText(mi.Text, mi.Font).Width;
                    if (w > maxTextWidth) maxTextWidth = w;
                }
            }

            int itemWidth = Math.Max(ScalePx(compact ? 250 : 280), maxTextWidth + ScalePx(96));

            // Ensure the dropdown container is at least itemWidth wide so right-aligned lock icons aren't clipped
            dd.MinimumSize = new Size(itemWidth + ScalePx(4), 0);

            foreach (ToolStripItem entry in menuFile.DropDownItems)
            {
                if (entry is ToolStripMenuItem mi)
                {
                    int textHeight = TextRenderer.MeasureText(mi.Text, mi.Font).Height;
                    bool isHeader = mi.Tag is MenuMeta { Header: true };
                    int extraH = ScalePx(isHeader ? 2 : 4);
                    mi.AutoSize = false;
                    mi.Size = new Size(itemWidth, textHeight + mi.Padding.Vertical + extraH);
                }
                else if (entry is ToolStripSeparator sep)
                {
                    sep.AutoSize = false;
                    sep.Size = new Size(itemWidth, ScalePx(compact ? 6 : 10));
                }
            }

            // Sync lock state and cap dropdown height to the active monitor's working area and DPI
            menuFile.DropDownOpening += (_, _) =>
            {
                if (_miLockSettings != null) _miLockSettings.Enabled = AdminAuth.IsUnlocked;
                var currentArea = Screen.FromControl(this).WorkingArea;
                float currentScale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
                int margin = (int)Math.Round(40 * currentScale);
                int minHeight = (int)Math.Round(420 * currentScale);
                dd.MaximumSize = new Size(0, Math.Max(minHeight, currentArea.Height - menuStrip.Height - margin));
            };
        }

        private static ToolStripMenuItem Style(ToolStripMenuItem item, string text, string glyph,
                                               bool locked, bool leftLock = false, bool compact = false, float dpiScale = 1f)
        {
            int vPad = (int)Math.Round((compact ? 4 : 7) * dpiScale);
            item.Text = text;                                   // the old emoji prefix is replaced by a proper icon
            item.Tag = new MenuMeta { Glyph = glyph, Locked = locked, LeftLock = leftLock };
            item.Font = AppTheme.F(AppTheme.BodyFont, compact ? 9.5f : 10.25f);
            item.ForeColor = Color.White;
            item.BackColor = AppTheme.Ink;
            item.Padding = new Padding(0, vPad, 0, vPad);
            item.AutoSize = true;
            item.Image = null;
            return item;
        }

        private static ToolStripMenuItem Header(string text, bool compact = false, float dpiScale = 1f)
        {
            int hPad = (int)Math.Round((compact ? 10 : 12) * dpiScale);
            int topPad = (int)Math.Round((compact ? 5 : 8) * dpiScale);
            int botPad = (int)Math.Round((compact ? 2 : 4) * dpiScale);
            return new ToolStripMenuItem(text.ToUpperInvariant())
            {
                Tag = new MenuMeta { Header = true },
                Font = AppTheme.F(AppTheme.BodyFont, compact ? 7.75f : 8.5f, FontStyle.Bold),
                Padding = new Padding(hPad, topPad, hPad, botPad),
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