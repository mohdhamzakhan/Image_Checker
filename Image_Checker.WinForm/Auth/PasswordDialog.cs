using Image_Checker.WinForm.Styling;

namespace Image_Checker.WinForm.Auth;

/// <summary>
/// Sign-in / set-up / change-password dialog in the Noise Checker look.
/// It never checks the password itself: it hands the typed values to the validator that AdminAuth supplies
/// (null = accepted, otherwise the text to show) and stays open until it is accepted or cancelled.
/// </summary>
internal sealed class PasswordDialog : Form
{
    public enum Mode { Login, Setup, Change }

    private readonly Func<string[], string?> _validate;
    private readonly List<TextBox> _boxes = new();
    private readonly Label _error = new();
    private readonly Button _ok = new();
    private readonly Button _cancel = new();

    public PasswordDialog(Mode mode, Func<string[], string?> validate)
    {
        _validate = validate;

        string title, subtitle, okText;
        string[] captions;
        switch (mode)
        {
            case Mode.Setup:
                title = "Set administrator password";
                subtitle = $"No password has been set yet. Choose one with at least {AdminAuth.MinPasswordLength} characters.";
                captions = new[] { "New password", "Confirm password" };
                okText = "Save password";
                break;
            case Mode.Change:
                title = "Change administrator password";
                subtitle = "Enter the current password, then choose a new one.";
                captions = new[] { "Current password", "New password", "Confirm new password" };
                okText = "Change password";
                break;
            default:
                title = "Administrator access";
                subtitle = "Enter the administrator password to continue.";
                captions = new[] { "Password" };
                okText = "Unlock";
                break;
        }

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppTheme.F(AppTheme.BodyFont, 10f);

        // header (dark band with the padlock)
        var header = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = AppTheme.Ink };
        header.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var badge = new SolidBrush(AppTheme.InkSoft)) g.FillEllipse(badge, 24, 20, 52, 52);
            AppTheme.DrawLock(g, new RectangleF(40, 33, 20, 26), AppTheme.AccentBright, false);
            TextRenderer.DrawText(g, title, AppTheme.F(AppTheme.DisplayFont, 14f, FontStyle.Bold),
                new Rectangle(92, 16, header.Width - 104, 30), Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, subtitle, AppTheme.F(AppTheme.BodyFont, 9f),
                new Rectangle(92, 46, header.Width - 104, 36), AppTheme.InkText,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
        };

        // fields
        int y = 112;
        foreach (var caption in captions)
        {
            Controls.Add(new Label
            {
                Text = caption,
                Location = new Point(28, y),
                AutoSize = true,
                ForeColor = AppTheme.Muted,
                Font = AppTheme.F(AppTheme.BodyFont, 9f)
            });
            var tb = new TextBox
            {
                Location = new Point(28, y + 22),
                Width = 384,
                UseSystemPasswordChar = true,
                Font = AppTheme.F(AppTheme.BodyFont, 11f)
            };
            _boxes.Add(tb);
            Controls.Add(tb);
            y += 68;
        }

        _error.Location = new Point(28, y - 4);
        _error.Size = new Size(384, 40);
        _error.ForeColor = AppTheme.Danger;
        _error.Font = AppTheme.F(AppTheme.BodyFont, 9.5f);
        Controls.Add(_error);

        int by = y + 42;
        _cancel.Text = "Cancel";
        _cancel.SetBounds(212, by, 92, 38);
        _cancel.FlatStyle = FlatStyle.Flat;
        _cancel.BackColor = Color.White;
        _cancel.ForeColor = AppTheme.Text;
        _cancel.FlatAppearance.BorderColor = AppTheme.Line;
        _cancel.UseVisualStyleBackColor = false;
        _cancel.DialogResult = DialogResult.Cancel;

        _ok.Text = okText;
        _ok.SetBounds(312, by, 100, 38);
        _ok.FlatStyle = FlatStyle.Flat;
        _ok.BackColor = AppTheme.Accent;
        _ok.ForeColor = Color.White;
        _ok.FlatAppearance.BorderSize = 0;
        _ok.UseVisualStyleBackColor = false;
        _ok.Font = AppTheme.F(AppTheme.BodyFont, 10f, FontStyle.Bold);
        _ok.Click += (_, _) => Submit();

        Controls.Add(_cancel);
        Controls.Add(_ok);
        Controls.Add(header);

        AcceptButton = _ok;
        CancelButton = _cancel;
        ClientSize = new Size(440, by + 38 + 24);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _boxes[0].Focus();
    }

    private void Submit()
    {
        string? error = _validate(_boxes.Select(b => b.Text).ToArray());
        if (error == null)
        {
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        _error.Text = error;                       // shown in red; nothing is logged here
        foreach (var b in _boxes) b.Clear();
        _boxes[0].Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        foreach (var b in _boxes) b.Clear();       // do not leave the typed password in the control
        base.OnFormClosed(e);
    }
}