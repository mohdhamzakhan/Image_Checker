using System.Text.RegularExpressions;
using Image_Checker.WinForm.Styling;

namespace Image_Checker.WinForm
{
    // FILE -> Image_Checker.WinForm\Form1.Layout.cs
    //
    // Rebuilds the MAIN WINDOW in the Noise Checker layout:
    //     dark sidebar (brand, actions, active model)  |  header (title + filters)  |  number tiles
    //     results card + selected image / correction / model-update cards  |  status card
    //
    // Responsive for 1366x768 laptop displays as well as larger monitors:
    //   - Caps initial/minimum window bounds to the current screen's working area.
    //   - Uses compact vertical chrome (header, KPI row, status bar) so the main content gets more space.
    //   - Places the right-hand card stack inside an auto-scrolling host so "Selected image" never
    //     collapses to 0px and "Correct a result" / "Update the model" never clip on shorter screens.
    public partial class Form1
    {
        private bool _layoutApplied;
        private StatTile? _tImages, _tOk, _tNg, _tReview, _tCorrections;
        private System.Windows.Forms.Timer? _kpiTimer;

        private T? FindControl<T>(string name) where T : Control =>
            Controls.Find(name, true).FirstOrDefault() as T;

        // Scales 96-DPI pixel values so controls built after InitializeComponent() match Windows DPI scaling
        // (keeps 1366x768 @ 100% identical while preventing clipping on 1920x1200 @ 125%-150% displays)
        private float DpiScale => DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        private int S(int px) => (int)Math.Round(px * DpiScale);

        private void ApplyNoiseCheckerLayout()
        {
            if (_layoutApplied) return;
            _layoutApplied = true;

            SuspendLayout();
            try
            {
                BackColor = AppTheme.Page;
                Font = AppTheme.Body(9.75f);

                // Respect both 1366x768 and high-DPI 1920x1200 screens without exceeding the working area
                var workArea = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(S(1180), workArea.Width), Math.Min(S(660), workArea.Height));
                if (Width < S(1360)) Width = Math.Min(S(1360), workArea.Width);
                if (Height < S(840)) Height = Math.Min(S(840), workArea.Height);

                // Controls created by code (not in the designer) are found by name
                var btnSources = FindControl<Button>("btnMonitorSources");
                var cbTime = FindControl<ComboBox>("cbTimeFilter");

                var sidebar = BuildSidebar(btnSources);
                var header = BuildHeader(cbTime);
                var body = BuildBody();

                var main = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Page };
                main.Controls.Add(body);        // fill first, then the band on top
                main.Controls.Add(header);

                Controls.Remove(tlpRoot);       // old layout is no longer used (controls were moved out)
                Controls.Add(main);
                Controls.Add(sidebar);
                Controls.SetChildIndex(menuStrip, Controls.Count - 1);   // docked first = menu bar spans full width

                StartKpiTimer();
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        // ─────────────────────────────────────────────────────────────
        //  Sidebar (docked top-to-bottom so DPI scaling never causes overlaps)
        // ─────────────────────────────────────────────────────────────
        private Panel BuildSidebar(Button? btnSources)
        {
            var side = new Panel
            {
                Dock = DockStyle.Left,
                Width = S(260),                 // scales cleanly on 1920x1200 high-DPI while staying 260px on 1366x768
                BackColor = AppTheme.Ink
            };

            // ── Top section (brand + action buttons) ──
            var top = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = AppTheme.Ink,
                Padding = new Padding(S(12), S(14), S(12), S(10))
            };

            void AddTopControl(Control c)
            {
                top.Controls.Add(c);
                c.BringToFront(); // keeps Dock.Top controls stacked top-to-bottom in call order
            }

            Label MakeLabel(string text, Font font, Color color, int bottomPad) => new()
            {
                Text = text,
                AutoSize = true,
                Dock = DockStyle.Top,
                Font = font,
                ForeColor = color,
                BackColor = AppTheme.Ink,
                Padding = new Padding(S(4), 0, 0, S(bottomPad))
            };

            AddTopControl(MakeLabel("IMAGE", AppTheme.Display(21f), Color.White, 0));
            AddTopControl(MakeLabel("CHECKER", AppTheme.Display(21f), AppTheme.AccentBright, 2));
            AddTopControl(MakeLabel("Visual inspection", AppTheme.Body(9f), AppTheme.InkText, 18));
            AddTopControl(MakeLabel("INSPECT", AppTheme.Body(8f, FontStyle.Bold), AppTheme.InkText, 6));

            void AddAction(Button b, ButtonSkin.Kind kind, string glyph)
            {
                var wrap = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = S(52),             // 42px button + 10px gap below (scaled for DPI)
                    Padding = new Padding(0, 0, 0, S(10)),
                    BackColor = AppTheme.Ink
                };
                b.Dock = DockStyle.Fill;
                b.MinimumSize = Size.Empty;
                b.Margin = new Padding(0);
                ButtonSkin.Apply(b, kind, glyph, leftAlign: true);
                wrap.Controls.Add(b);
                AddTopControl(wrap);
            }

            AddAction(btnSelectFolder, ButtonSkin.Kind.Primary, "▶");
            AddAction(btnSelectSingleImage, ButtonSkin.Kind.Dark, "◎");
            AddAction(btnMonitorFolder, ButtonSkin.Kind.Toggle, "◉");
            if (btnSources != null) AddAction(btnSources, ButtonSkin.Kind.Dark, "⚙");

            // Hide USB light status so it is not shown in the sidebar
            lblUsbLightStatus.Visible = false;

            // ── Bottom section (auto-sized so ACTIVE MODEL + Update card are never clipped at high DPI) ──
            var bottom = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = AppTheme.Ink,
                Padding = new Padding(S(12), S(12), S(12), S(12)),
                Margin = new Padding(0)
            };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.Paint += (_, e) =>
            {
                using var p = new Pen(AppTheme.InkLine);
                e.Graphics.DrawLine(p, S(12), 0, bottom.Width - S(12), 0);
            };

            var lblModelTitle = new Label
            {
                Text = "ACTIVE MODEL",
                AutoSize = true,
                Font = AppTheme.Body(8f, FontStyle.Bold),
                ForeColor = AppTheme.InkText,
                BackColor = AppTheme.Ink,
                Margin = new Padding(S(4), 0, 0, S(6))
            };
            bottom.Controls.Add(lblModelTitle, 0, 0);

            var chip = new Card
            {
                OuterColor = AppTheme.Ink,
                Dock = DockStyle.Fill,
                Height = S(72),
                MinimumSize = new Size(0, S(72)),
                Padding = new Padding(S(8)),
                Margin = new Padding(0, 0, 0, S(10))
            };
            lblModelInfo.Dock = DockStyle.Fill;
            lblModelInfo.AutoSize = false;
            lblModelInfo.AutoEllipsis = true;
            lblModelInfo.MinimumSize = Size.Empty;
            lblModelInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblModelInfo.Font = AppTheme.Body(9.5f, FontStyle.Bold);
            lblModelInfo.Padding = new Padding(S(4));
            chip.Controls.Add(lblModelInfo);
            bottom.Controls.Add(chip, 0, 1);

            var updateCard = BuildUpdateCard();
            updateCard.OuterColor = AppTheme.Ink;
            updateCard.Dock = DockStyle.Fill;
            updateCard.Height = S(162);
            updateCard.MinimumSize = new Size(0, S(162));
            updateCard.Margin = new Padding(0);
            bottom.Controls.Add(updateCard, 0, 2);

            side.Controls.Add(top);             // Fill first, then Bottom
            side.Controls.Add(bottom);
            return side;
        }

        // ─────────────────────────────────────────────────────────────
        //  Header with the filters
        // ─────────────────────────────────────────────────────────────
        private Panel BuildHeader(ComboBox? cbTime)
        {
            var header = new Panel { Dock = DockStyle.Top, Height = S(72), BackColor = AppTheme.Surface };
            header.Paint += (_, e) =>
            {
                using var p = new Pen(AppTheme.Line);
                e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };

            header.Controls.Add(new Label
            {
                Text = "Inspection results",
                AutoSize = true,
                Font = AppTheme.Display(18f),
                ForeColor = AppTheme.Text,
                BackColor = AppTheme.Surface,
                Location = new Point(S(22), S(8))
            });
            header.Controls.Add(new Label
            {
                Text = "Check a folder, review the answers and correct the wrong ones",
                AutoSize = true,
                Font = AppTheme.Body(9f),
                ForeColor = AppTheme.Muted,
                BackColor = AppTheme.Surface,
                Location = new Point(S(24), S(42))
            });

            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 0, S(12), 0),
                BackColor = AppTheme.Surface
            };
            right.Controls.Add(FilterGroup("FOLDER", cbFolderFilter, 160));
            right.Controls.Add(FilterGroup("PREDICTION", cbPredFilter, 140));
            if (cbTime != null) right.Controls.Add(FilterGroup("TIME", cbTime, 130));
            header.Controls.Add(right);
            return header;
        }

        private Control FilterGroup(string caption, ComboBox cb, int width)
        {
            var p = new Panel { Size = new Size(S(width + 10), S(56)), Margin = new Padding(0, S(8), S(8), 0), BackColor = AppTheme.Surface };
            p.Controls.Add(new Label
            {
                Text = caption,
                AutoSize = true,
                Location = new Point(0, 0),
                Font = AppTheme.Body(8f, FontStyle.Bold),
                ForeColor = AppTheme.Muted,
                BackColor = AppTheme.Surface
            });
            p.Controls.Add(cb);                                  // moves the combo out of its old panel
            cb.Dock = DockStyle.None;
            cb.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            cb.Margin = new Padding(0);
            cb.Font = AppTheme.Body(9.5f);
            cb.SetBounds(0, S(20), S(width), S(28));
            return p;
        }

        // ─────────────────────────────────────────────────────────────
        //  Body: number tiles, results + status (left), side cards (right)
        // ─────────────────────────────────────────────────────────────
        private Control BuildBody()
        {
            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = AppTheme.Page,
                Padding = new Padding(S(16), S(12), S(14), S(10))
            };
            // KPI row on top; the main content area takes all remaining height
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, S(82)));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // ── number tiles ──
            var kpi = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 1,
                BackColor = AppTheme.Page,
                Margin = new Padding(0, 0, 0, S(10))
            };
            for (int i = 0; i < 5; i++) kpi.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
            _tImages = new StatTile { Caption = "In the list", Accent = AppTheme.Info, Dock = DockStyle.Fill };
            _tOk = new StatTile { Caption = "OK", Accent = AppTheme.Ok, Dock = DockStyle.Fill };
            _tNg = new StatTile { Caption = "NG", Accent = AppTheme.Ng, Dock = DockStyle.Fill };
            _tReview = new StatTile { Caption = "Review", Accent = AppTheme.Review, Dock = DockStyle.Fill };
            _tCorrections = new StatTile { Caption = "Corrections pending", Accent = AppTheme.Idle, Dock = DockStyle.Fill };
            var tiles = new[] { _tImages, _tOk, _tNg, _tReview, _tCorrections };
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i].Margin = new Padding(0, 0, i == tiles.Length - 1 ? 0 : S(10), 0);
                kpi.Controls.Add(tiles[i], i, 0);
            }
            body.Controls.Add(kpi, 0, 0);

            // ── content: left column (results + status) | right column (full-height cards) ──
            var content = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = AppTheme.Page,
                Margin = new Padding(0)
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(404)));

            // Left column: Results card on top, compact Status card tucked underneath
            var leftCol = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = AppTheme.Page,
                Margin = new Padding(0, 0, S(12), 0)
            };
            leftCol.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftCol.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            leftCol.RowStyles.Add(new RowStyle(SizeType.Absolute, S(124)));

            var results = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Results",
                Hint = "select a row to see its image",
                Padding = new Padding(S(8), S(50), S(8), S(8)),
                Margin = new Padding(0, 0, 0, S(10))
            };
            grid.Dock = DockStyle.Fill;
            GridSkin.Apply(grid);
            results.Controls.Add(grid);                              // fill first,
            groupBoxUsbPortControl.Dock = DockStyle.Bottom;          // then the (normally hidden) USB tools at the bottom
            groupBoxUsbPortControl.AutoSize = true;
            groupBoxUsbPortControl.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            results.Controls.Add(groupBoxUsbPortControl);
            leftCol.Controls.Add(results, 0, 0);

            var status = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Status",
                Hint = "monitoring, alerts and messages",
                Padding = new Padding(S(10), S(50), S(10), S(8)),
                Margin = new Padding(0)
            };
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.AutoSize = false;
            lblStatus.MinimumSize = Size.Empty;
            lblStatus.BorderStyle = BorderStyle.None;
            lblStatus.Font = AppTheme.Body(9.5f);
            lblStatus.Padding = new Padding(S(8), S(4), S(8), S(4));
            status.Controls.Add(lblStatus);
            leftCol.Controls.Add(status, 0, 1);

            content.Controls.Add(leftCol, 0, 0);

            // Right column holds Selected image (fills remaining height) + Correct a result (flush at bottom)
            var right = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = AppTheme.Page,
                Margin = new Padding(0)
            };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, S(186)));
            right.Controls.Add(BuildImageCard(), 0, 0);
            right.Controls.Add(BuildCorrectionCard(), 0, 1);
            content.Controls.Add(right, 1, 0);

            body.Controls.Add(content, 0, 1);
            return body;
        }

        private Card BuildImageCard()
        {
            var card = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Selected image",
                Padding = new Padding(S(12), S(54), S(12), S(10)),
                Margin = new Padding(0, 0, 0, S(10))
            };
            pictureBox.Dock = DockStyle.Fill;
            pictureBox.BackColor = AppTheme.Ink;
            pictureBox.BorderStyle = BorderStyle.None;

            lblInfo.Dock = DockStyle.Bottom;
            lblInfo.AutoSize = false;
            lblInfo.Height = S(38);
            lblInfo.BackColor = AppTheme.Surface;
            lblInfo.ForeColor = AppTheme.Muted;
            lblInfo.Font = AppTheme.Body(9f);
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.Padding = new Padding(S(2), S(4), S(2), 0);

            lblSingleImageResult.Dock = DockStyle.Top;               // hidden until a single image is predicted
            lblSingleImageResult.AutoSize = false;
            lblSingleImageResult.Height = S(48);
            lblSingleImageResult.Font = AppTheme.Body(10.5f, FontStyle.Bold);
            lblSingleImageResult.TextAlign = ContentAlignment.MiddleLeft;
            lblSingleImageResult.Padding = new Padding(S(10), 0, S(8), 0);

            card.Controls.Add(pictureBox);                           // fill first, then bottom, then top
            card.Controls.Add(lblInfo);
            card.Controls.Add(lblSingleImageResult);
            return card;
        }

        private Card BuildCorrectionCard()
        {
            var card = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Correct a result",
                Padding = new Padding(S(12), S(54), S(12), S(10)),
                Margin = new Padding(0)
            };

            lblCorrectionCount.Dock = DockStyle.Top;
            lblCorrectionCount.AutoSize = false;
            lblCorrectionCount.Height = S(30);
            lblCorrectionCount.Font = AppTheme.Body(9.5f, FontStyle.Bold);
            lblCorrectionCount.TextAlign = ContentAlignment.MiddleLeft;
            lblCorrectionCount.Padding = new Padding(S(8), 0, 0, 0);

            tlpCorrect.Dock = DockStyle.Top;
            tlpCorrect.Height = S(50);                               // 44px controls + 6px gap below
            tlpCorrect.Padding = new Padding(0, 0, 0, S(6));
            tlpCorrect.Margin = new Padding(0);
            cbCorrection.Font = AppTheme.Body(10f);
            ButtonSkin.Apply(btnCorrect, ButtonSkin.Kind.Warning);

            lblSelectLabel.Dock = DockStyle.Top;
            lblSelectLabel.AutoSize = false;
            lblSelectLabel.Height = S(22);
            lblSelectLabel.ForeColor = AppTheme.Muted;
            lblSelectLabel.Font = AppTheme.Body(9f);
            lblSelectLabel.TextAlign = ContentAlignment.MiddleLeft;

            card.Controls.Add(lblCorrectionCount);                   // stacked bottom-up: last added is on top
            card.Controls.Add(tlpCorrect);
            card.Controls.Add(lblSelectLabel);
            return card;
        }

        private Card BuildUpdateCard()
        {
            var card = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Update the model",
                Padding = new Padding(S(10), S(48), S(10), S(10)),
                Margin = new Padding(0)
            };

            // Stack buttons vertically so their full labels fit inside the narrow sidebar
            Panel WrapButton(Button b, ButtonSkin.Kind kind, int bottomGap)
            {
                var wrap = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = S(38 + bottomGap),
                    Padding = new Padding(0, 0, 0, S(bottomGap)),
                    BackColor = AppTheme.Surface
                };
                b.MinimumSize = Size.Empty;
                b.Dock = DockStyle.Fill;
                b.Margin = new Padding(0);
                ButtonSkin.Apply(b, kind);
                wrap.Controls.Add(b);
                return wrap;
            }

            var quickWrap = WrapButton(btnQuickUpdate, ButtonSkin.Kind.Primary, 6);
            var retrainWrap = WrapButton(btnRetrain, ButtonSkin.Kind.Ink, 6);

            progressBar.Dock = DockStyle.Bottom;
            progressBar.MinimumSize = Size.Empty;
            progressBar.Height = S(10);

            // Add bottom-to-top for Dock.Top stacking (last added appears on top)
            card.Controls.Add(retrainWrap);
            card.Controls.Add(quickWrap);
            card.Controls.Add(progressBar);
            return card;
        }

        // ─────────────────────────────────────────────────────────────
        //  Number tiles (updated from the list currently on screen)
        // ─────────────────────────────────────────────────────────────
        private void StartKpiTimer()
        {
            _kpiTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _kpiTimer.Tick += (_, _) => UpdateKpis();
            _kpiTimer.Start();
            FormClosed += (_, _) => _kpiTimer?.Stop();
            UpdateKpis();
        }

        private void UpdateKpis()
        {
            if (_tImages == null || _tOk == null || _tNg == null || _tReview == null || _tCorrections == null) return;

            int ok = 0, ng = 0, review = 0;
            foreach (var r in _results)
            {
                string? p = r.PredictedLabel;
                if (p == null) continue;
                if (p.Equals("OK", StringComparison.OrdinalIgnoreCase)) ok++;
                else if (p.Equals("NG", StringComparison.OrdinalIgnoreCase)) ng++;
                else if (p.Equals("Review", StringComparison.OrdinalIgnoreCase)) review++;
            }

            _tImages.Value = _results.Count.ToString();
            _tOk.Value = ok.ToString();
            _tNg.Value = ng.ToString();
            _tReview.Value = review.ToString();

            var m = Regex.Match(lblCorrectionCount.Text ?? "", @"\d+");     // "Corrections pending: 3"
            _tCorrections.Value = m.Success ? m.Value : "-";
        }
    }
}