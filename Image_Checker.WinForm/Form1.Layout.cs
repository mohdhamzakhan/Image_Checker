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

        private void ApplyNoiseCheckerLayout()
        {
            if (_layoutApplied) return;
            _layoutApplied = true;

            SuspendLayout();
            try
            {
                BackColor = AppTheme.Page;
                Font = AppTheme.Body(9.75f);

                // Respect smaller screens like 1366x768 so the form never exceeds the working area
                var workArea = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(1180, workArea.Width), Math.Min(660, workArea.Height));
                if (Width < 1360) Width = Math.Min(1360, workArea.Width);
                if (Height < 840) Height = Math.Min(840, workArea.Height);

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
                Width = 260,                    // narrowed from 296 to give more room to Results
                BackColor = AppTheme.Ink
            };

            // ── Top section (brand + action buttons) ──
            var top = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = AppTheme.Ink,
                Padding = new Padding(12, 14, 12, 10)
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
                Padding = new Padding(4, 0, 0, bottomPad)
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
                    Height = 52,                // 42px button + 10px gap below
                    Padding = new Padding(0, 0, 0, 10),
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

            // ── Bottom section (active model + update the model card) ──
            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 286,
                BackColor = AppTheme.Ink,
                Padding = new Padding(12, 12, 12, 12)
            };
            bottom.Paint += (_, e) =>
            {
                using var p = new Pen(AppTheme.InkLine);
                e.Graphics.DrawLine(p, 12, 0, bottom.Width - 12, 0);
            };

            void AddBottomControl(Control c)
            {
                bottom.Controls.Add(c);
                c.BringToFront();
            }

            AddBottomControl(MakeLabel("ACTIVE MODEL", AppTheme.Body(8f, FontStyle.Bold), AppTheme.InkText, 6));

            var chip = new Card
            {
                OuterColor = AppTheme.Ink,
                Dock = DockStyle.Top,
                Height = 72,
                Padding = new Padding(8),
                Margin = new Padding(0)
            };
            lblModelInfo.Dock = DockStyle.Fill;
            lblModelInfo.AutoSize = false;
            lblModelInfo.AutoEllipsis = true;
            lblModelInfo.MinimumSize = Size.Empty;
            lblModelInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblModelInfo.Font = AppTheme.Body(9.5f, FontStyle.Bold);
            lblModelInfo.Padding = new Padding(4);
            chip.Controls.Add(lblModelInfo);
            AddBottomControl(chip);

            AddBottomControl(new Panel { Dock = DockStyle.Top, Height = 10, BackColor = AppTheme.Ink });

            var updateCard = BuildUpdateCard();
            updateCard.OuterColor = AppTheme.Ink;
            updateCard.Dock = DockStyle.Top;
            updateCard.Height = 158;
            AddBottomControl(updateCard);

            side.Controls.Add(top);             // Fill first, then Bottom
            side.Controls.Add(bottom);
            return side;
        }

        // ─────────────────────────────────────────────────────────────
        //  Header with the filters
        // ─────────────────────────────────────────────────────────────
        private Panel BuildHeader(ComboBox? cbTime)
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = AppTheme.Surface };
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
                Location = new Point(22, 8)
            });
            header.Controls.Add(new Label
            {
                Text = "Check a folder, review the answers and correct the wrong ones",
                AutoSize = true,
                Font = AppTheme.Body(9f),
                ForeColor = AppTheme.Muted,
                BackColor = AppTheme.Surface,
                Location = new Point(24, 42)
            });

            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 0, 12, 0),
                BackColor = AppTheme.Surface
            };
            right.Controls.Add(FilterGroup("FOLDER", cbFolderFilter, 160));
            right.Controls.Add(FilterGroup("PREDICTION", cbPredFilter, 140));
            if (cbTime != null) right.Controls.Add(FilterGroup("TIME", cbTime, 130));
            header.Controls.Add(right);
            return header;
        }

        private static Control FilterGroup(string caption, ComboBox cb, int width)
        {
            var p = new Panel { Size = new Size(width + 10, 56), Margin = new Padding(0, 8, 8, 0), BackColor = AppTheme.Surface };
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
            cb.SetBounds(0, 20, width, 28);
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
                Padding = new Padding(16, 12, 14, 10)
            };
            // KPI row on top; the main content area takes all remaining height
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 82f));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // ── number tiles ──
            var kpi = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 1,
                BackColor = AppTheme.Page,
                Margin = new Padding(0, 0, 0, 10)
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
                tiles[i].Margin = new Padding(0, 0, i == tiles.Length - 1 ? 0 : 10, 0);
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
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 404f));

            // Left column: Results card on top, compact Status card tucked underneath
            var leftCol = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = AppTheme.Page,
                Margin = new Padding(0, 0, 12, 0)
            };
            leftCol.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftCol.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            leftCol.RowStyles.Add(new RowStyle(SizeType.Absolute, 124f));

            var results = new Card
            {
                Dock = DockStyle.Fill,
                Title = "Results",
                Hint = "select a row to see its image",
                Padding = new Padding(8, 50, 8, 8),
                Margin = new Padding(0, 0, 0, 10)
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
                Padding = new Padding(10, 50, 10, 8),
                Margin = new Padding(0)
            };
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.AutoSize = false;
            lblStatus.MinimumSize = Size.Empty;
            lblStatus.BorderStyle = BorderStyle.None;
            lblStatus.Font = AppTheme.Body(9.5f);
            lblStatus.Padding = new Padding(8, 4, 8, 4);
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
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 186f));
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
                Padding = new Padding(12, 54, 12, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            pictureBox.Dock = DockStyle.Fill;
            pictureBox.BackColor = AppTheme.Ink;
            pictureBox.BorderStyle = BorderStyle.None;

            lblInfo.Dock = DockStyle.Bottom;
            lblInfo.AutoSize = false;
            lblInfo.Height = 38;
            lblInfo.BackColor = AppTheme.Surface;
            lblInfo.ForeColor = AppTheme.Muted;
            lblInfo.Font = AppTheme.Body(9f);
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.Padding = new Padding(2, 4, 2, 0);

            lblSingleImageResult.Dock = DockStyle.Top;               // hidden until a single image is predicted
            lblSingleImageResult.AutoSize = false;
            lblSingleImageResult.Height = 48;
            lblSingleImageResult.Font = AppTheme.Body(10.5f, FontStyle.Bold);
            lblSingleImageResult.TextAlign = ContentAlignment.MiddleLeft;
            lblSingleImageResult.Padding = new Padding(10, 0, 8, 0);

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
                Padding = new Padding(12, 54, 12, 10),
                Margin = new Padding(0)
            };

            lblCorrectionCount.Dock = DockStyle.Top;
            lblCorrectionCount.AutoSize = false;
            lblCorrectionCount.Height = 30;
            lblCorrectionCount.Font = AppTheme.Body(9.5f, FontStyle.Bold);
            lblCorrectionCount.TextAlign = ContentAlignment.MiddleLeft;
            lblCorrectionCount.Padding = new Padding(8, 0, 0, 0);

            tlpCorrect.Dock = DockStyle.Top;
            tlpCorrect.Height = 50;                                  // 44px controls + 6px gap below
            tlpCorrect.Padding = new Padding(0, 0, 0, 6);
            tlpCorrect.Margin = new Padding(0);
            cbCorrection.Font = AppTheme.Body(10f);
            ButtonSkin.Apply(btnCorrect, ButtonSkin.Kind.Warning);

            lblSelectLabel.Dock = DockStyle.Top;
            lblSelectLabel.AutoSize = false;
            lblSelectLabel.Height = 22;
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
                Padding = new Padding(10, 46, 10, 10),
                Margin = new Padding(0)
            };

            // Stack buttons vertically so their full labels fit inside the narrow sidebar
            Panel WrapButton(Button b, ButtonSkin.Kind kind, int bottomGap)
            {
                var wrap = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 38 + bottomGap,
                    Padding = new Padding(0, 0, 0, bottomGap),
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
            progressBar.Height = 10;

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