using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;

namespace Image_Checker.WinForm.Styling;

// ═════════════════════════════════════════════════════════════════════════════
//  The building blocks of the Noise Checker look, for the Image Checker forms:
//    Card, StatTile      new controls (used by the new Form1 layout)
//    ButtonSkin          gives the EXISTING buttons the rounded Noise Checker look (names / handlers untouched)
//    GridSkin            flat grid with a quiet header
//    FormSkin            one line that restyles any other form: dark title band + the same buttons / grids
// ═════════════════════════════════════════════════════════════════════════════

internal abstract class PaintControl : Control
{
    protected PaintControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected float K => DeviceDpi / 96f;
    protected Color ParentBack => Parent?.BackColor ?? AppTheme.Page;
}

/// <summary>White rounded panel with a title; children go inside the padding.</summary>
internal class Card : Panel
{
    private string _title = "", _hint = "";

    public string Title { get => _title; set { _title = value; Invalidate(); } }
    public string Hint { get => _hint; set { _hint = value; Invalidate(); } }
    public int Radius { get; set; } = 12;

    /// <summary>The colour behind the rounded corners (the colour of whatever the card sits on).</summary>
    public Color OuterColor { get; set; } = AppTheme.Page;

    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = AppTheme.Surface;
        Padding = new Padding(16, 50, 16, 16);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(OuterColor);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        AppTheme.Smooth(g);
        float k = DeviceDpi / 96f;

        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = AppTheme.RoundedRect(r, Radius * k))
        {
            using (var b = new SolidBrush(BackColor)) g.FillPath(b, path);
            using (var p = new Pen(AppTheme.Line)) g.DrawPath(p, path);
        }

        if (_title.Length > 0)
            TextRenderer.DrawText(g, _title, AppTheme.Display(12f), new Point((int)(18 * k), (int)(13 * k)), AppTheme.Text);

        if (_hint.Length > 0)
        {
            var f = AppTheme.Body(9f);
            var sz = TextRenderer.MeasureText(g, _hint, f);
            TextRenderer.DrawText(g, _hint, f, new Point(Width - sz.Width - (int)(18 * k), (int)(17 * k)), AppTheme.Muted);
        }
    }
}

/// <summary>One big number with a caption and a colour bar.</summary>
internal sealed class StatTile : PaintControl
{
    private string _value = "0", _caption = "";
    private Color _accent = AppTheme.Accent;

    public string Value { get => _value; set { if (_value != value) { _value = value; Invalidate(); } } }
    public string Caption { get => _caption; set { _caption = value; Invalidate(); } }
    public Color Accent { get => _accent; set { _accent = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        AppTheme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = AppTheme.RoundedRect(r, 12 * k))
        {
            using (var b = new SolidBrush(AppTheme.Surface)) g.FillPath(b, path);
            using (var p = new Pen(AppTheme.Line)) g.DrawPath(p, path);
        }
        using (var path = AppTheme.RoundedRect(new RectangleF(14 * k, 16 * k, 4 * k, Height - 32 * k), 2 * k))
        using (var b = new SolidBrush(_accent))
            g.FillPath(b, path);

        TextRenderer.DrawText(g, _value, AppTheme.Display(Math.Clamp(Height * 0.30f * 72f / DeviceDpi, 14f, 30f)),
            new Rectangle((int)(30 * k), (int)(8 * k), Width - (int)(36 * k), (int)(Height * 0.58f)), AppTheme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _caption, AppTheme.Body(9f),
            new Rectangle((int)(30 * k), (int)(Height * 0.60f), Width - (int)(36 * k), (int)(Height * 0.32f)), AppTheme.Muted,
            TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  ButtonSkin: repaints an existing Button (rounded, flat, hover / pressed). Nothing else about the button changes:
//  same name, same Click handler, same Text / BackColor changes made by the code.
// ─────────────────────────────────────────────────────────────────────────────
internal static class ButtonSkin
{
    public enum Kind { Primary, Secondary, Dark, Danger, Warning, Ink, Toggle }

    private sealed class State
    {
        public Kind Kind;
        public string? Glyph;
        public bool LeftAlign, Hover, Down;
    }

    private static readonly ConditionalWeakTable<Button, State> States = new();

    public static void Apply(Button b, Kind kind, string? glyph = null, bool leftAlign = false)
    {
        bool isNew = !States.TryGetValue(b, out var st);
        if (isNew) { st = new State(); States.Add(b, st); }
        st!.Kind = kind;
        st.Glyph = glyph;
        st.LeftAlign = leftAlign;

        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.UseVisualStyleBackColor = false;
        b.Cursor = Cursors.Hand;
        b.Font = AppTheme.Body(10f, FontStyle.Bold);
        SetDoubleBuffered(b);

        if (!isNew) { b.Invalidate(); return; }

        b.MouseEnter += (_, _) => { st.Hover = true; b.Invalidate(); };
        b.MouseLeave += (_, _) => { st.Hover = false; st.Down = false; b.Invalidate(); };
        b.MouseDown += (_, _) => { st.Down = true; b.Invalidate(); };
        b.MouseUp += (_, _) => { st.Down = false; b.Invalidate(); };
        b.EnabledChanged += (_, _) => b.Invalidate();
        b.TextChanged += (_, _) => b.Invalidate();
        b.BackColorChanged += (_, _) => b.Invalidate();
        b.Paint += (_, e) => Draw(b, st, e.Graphics);
        b.Invalidate();
    }

    public static bool IsSkinned(Button b) => States.TryGetValue(b, out _);

    private static void SetDoubleBuffered(Control c) =>
        typeof(Control).GetProperty("DoubleBuffered",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(c, true);

    private static bool IsGreen(Color c) => c.G > c.R + 40 && c.G > c.B + 40;

    private static string StripLeadingSymbols(string s)
    {
        int i = 0;
        while (i < s.Length && !char.IsLetterOrDigit(s[i]) && s[i] != '(' && s[i] != '[') i++;
        return i >= s.Length ? s : s.Substring(i);      // "📁 Select Folder"  ->  "Select Folder"
    }

    private static void Draw(Button b, State st, Graphics g)
    {
        AppTheme.Smooth(g);
        float k = b.DeviceDpi / 96f;
        g.Clear(b.Parent?.BackColor ?? AppTheme.Page);

        Color back, fore, border = Color.Empty, icon;
        switch (st.Kind)
        {
            case Kind.Secondary: back = Color.White; fore = AppTheme.Text; border = AppTheme.Line; icon = AppTheme.Accent; break;
            case Kind.Dark: back = AppTheme.InkSoft; fore = Color.White; border = AppTheme.InkLine; icon = AppTheme.AccentBright; break;
            case Kind.Danger: back = AppTheme.Danger; fore = Color.White; icon = Color.White; break;
            case Kind.Warning: back = AppTheme.Review; fore = Color.White; icon = Color.White; break;
            case Kind.Ink: back = AppTheme.Ink; fore = Color.White; icon = AppTheme.AccentBright; break;
            case Kind.Toggle:
                if (IsGreen(b.BackColor)) { back = AppTheme.Ok; fore = Color.White; icon = Color.White; }
                else { back = AppTheme.InkSoft; fore = Color.White; border = AppTheme.InkLine; icon = AppTheme.AccentBright; }
                break;
            default: back = AppTheme.Accent; fore = Color.White; icon = Color.White; break;
        }

        if (!b.Enabled) { back = AppTheme.Line; fore = AppTheme.Muted; icon = AppTheme.Muted; border = Color.Empty; }
        else if (st.Down) back = AppTheme.Darken(back, 0.16f);
        else if (st.Hover) back = st.Kind == Kind.Secondary ? AppTheme.Page : AppTheme.Darken(back, 0.08f);

        var rect = new RectangleF(0.5f, 0.5f, b.Width - 2, b.Height - 2);
        using (var path = AppTheme.RoundedRect(rect, 9 * k))
        {
            using (var br = new SolidBrush(back)) g.FillPath(br, path);
            if (border != Color.Empty)
                using (var p = new Pen(border)) g.DrawPath(p, path);
        }

        string text = StripLeadingSymbols(b.Text);
        const TextFormatFlags Common = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        if (st.LeftAlign)
        {
            if (!string.IsNullOrEmpty(st.Glyph))
                TextRenderer.DrawText(g, st.Glyph, AppTheme.F(AppTheme.SymbolFont, 12f),
                    new Rectangle((int)(14 * k), 0, (int)(28 * k), b.Height), icon,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, text, b.Font, new Rectangle((int)(52 * k), 0, b.Width - (int)(60 * k), b.Height),
                fore, TextFormatFlags.Left | Common);
        }
        else
        {
            TextRenderer.DrawText(g, text, b.Font, new Rectangle(0, 0, b.Width, b.Height),
                fore, TextFormatFlags.HorizontalCenter | Common);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  GridSkin: flat table, quiet header, teal selection. The grid's data, columns and handlers are not touched.
// ─────────────────────────────────────────────────────────────────────────────
internal static class GridSkin
{
    public static void Apply(DataGridView g)
    {
        g.BackgroundColor = AppTheme.Surface;
        g.BorderStyle = BorderStyle.None;
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        g.GridColor = AppTheme.Line;
        g.RowHeadersVisible = false;
        g.AllowUserToResizeRows = false;
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        g.ColumnHeadersHeight = 36;
        g.RowTemplate.Height = 34;

        g.ColumnHeadersDefaultCellStyle.BackColor = AppTheme.Surface;
        g.ColumnHeadersDefaultCellStyle.ForeColor = AppTheme.Muted;
        g.ColumnHeadersDefaultCellStyle.Font = AppTheme.Body(8.5f, FontStyle.Bold);
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = AppTheme.Surface;
        g.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 0, 0);

        g.DefaultCellStyle.Font = AppTheme.Body(10f);
        g.DefaultCellStyle.ForeColor = AppTheme.Text;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 251, 241);
        g.DefaultCellStyle.SelectionForeColor = AppTheme.Text;
        g.DefaultCellStyle.Padding = new Padding(8, 0, 0, 0);

        typeof(DataGridView).GetProperty("DoubleBuffered",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(g, true);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  FormSkin: ONE line at the end of a form's constructor gives it the Noise Checker look:
//      FormSkin.Apply(this, "Manage Corrections", "Review the corrected images before they are used");
//  A dark title band is added on top (the form grows by the band's height, so nothing is squeezed),
//  buttons and grids get the new look, default label colours follow the theme. Handlers, names and layout
//  stay as they were. If anything goes wrong the form simply opens in its old look.
// ─────────────────────────────────────────────────────────────────────────────
internal static class FormSkin
{
    private const int BandHeight = 64;

    public static void Apply(Form f, string title, string subtitle = "")
    {
        try
        {
            f.SuspendLayout();
            f.BackColor = AppTheme.Page;
            MakeRoomForBand(f);
            AddBand(f, title, subtitle);
            StyleTree(f, f);
            f.ResumeLayout(true);
        }
        catch { /* a skin problem must never stop a form from opening */ }
    }

    private static void MakeRoomForBand(Form f)
    {
        f.ClientSize = new Size(f.ClientSize.Width, f.ClientSize.Height + BandHeight);
        if (f.MinimumSize.Height > 0)
            f.MinimumSize = new Size(f.MinimumSize.Width, f.MinimumSize.Height + BandHeight);

        // docked controls make room by themselves; free-standing ones are moved down
        foreach (Control c in f.Controls)
            if (c.Dock == DockStyle.None && c is not MenuStrip && c is not ToolStrip && c is not StatusStrip)
                c.Top += BandHeight;
    }

    private static void AddBand(Form f, string title, string subtitle)
    {
        var band = new Panel { Dock = DockStyle.Top, Height = BandHeight, BackColor = AppTheme.Ink };
        band.Paint += (_, e) =>
        {
            var g = e.Graphics;
            AppTheme.Smooth(g);
            float k = band.DeviceDpi / 96f;
            using (var b = new SolidBrush(AppTheme.AccentBright))
                g.FillRectangle(b, 0, 0, 5 * k, band.Height);
            TextRenderer.DrawText(g, title, AppTheme.Display(15f), new Rectangle((int)(22 * k), (int)(10 * k), band.Width - (int)(30 * k), (int)(28 * k)),
                Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            if (subtitle.Length > 0)
                TextRenderer.DrawText(g, subtitle, AppTheme.Body(9f), new Rectangle((int)(22 * k), (int)(38 * k), band.Width - (int)(30 * k), (int)(20 * k)),
                    AppTheme.InkText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        };

        // docking works from the LAST control backwards: the band is added last so it is docked first (on top),
        // and a menu bar, if the form has one, is moved to the very end so it stays above the band
        f.Controls.Add(band);
        f.Controls.SetChildIndex(band, f.Controls.Count - 1);
        foreach (Control c in f.Controls)
            if (c is MenuStrip || c is ToolStrip) f.Controls.SetChildIndex(c, f.Controls.Count - 1);
    }

    private static void StyleTree(Control root, Form f)
    {
        foreach (Control c in root.Controls)
        {
            try
            {
                switch (c)
                {
                    case Button b when !ButtonSkin.IsSkinned(b):
                        ButtonSkin.Apply(b, GuessKind(b, f));
                        break;
                    case DataGridView g:
                        GridSkin.Apply(g);
                        break;
                    case Label l when l.ForeColor == SystemColors.ControlText:
                        l.ForeColor = AppTheme.Text;
                        break;
                }
            }
            catch { /* skip this one control */ }

            if (c.HasChildren) StyleTree(c, f);
        }
    }

    private static ButtonSkin.Kind GuessKind(Button b, Form f)
    {
        if (b.DialogResult == DialogResult.Cancel || f.CancelButton == b) return ButtonSkin.Kind.Secondary;
        if (b.DialogResult == DialogResult.OK || f.AcceptButton == b) return ButtonSkin.Kind.Primary;

        // an explicit colour chosen in the designer keeps its meaning
        if (!b.UseVisualStyleBackColor && b.BackColor != SystemColors.Control && b.BackColor != Color.Transparent)
        {
            var c = b.BackColor;
            if (c.R > 180 && c.G < 90 && c.B < 90) return ButtonSkin.Kind.Danger;
            if (c.R > 200 && c.G > 100 && c.G < 190 && c.B < 80) return ButtonSkin.Kind.Warning;
            if (c.R > 110 && c.B > 110 && c.G < 90) return ButtonSkin.Kind.Ink;
            if ((c.G > c.R + 40 && c.G > c.B + 40) || (c.B > c.R + 80)) return ButtonSkin.Kind.Primary;
        }

        string t = b.Text.ToLowerInvariant();
        if (t.Contains("delete") || t.Contains("remove") || t.Contains("reject") || t.Contains("discard")) return ButtonSkin.Kind.Danger;
        if (t.Contains("cancel") || t.Contains("close") || t.Contains("browse") || t.Contains("refresh") ||
            t.Contains("clear") || t.Contains("reset") || t.Contains("back")) return ButtonSkin.Kind.Secondary;
        if (t.Contains("save") || t.Contains("apply") || t.Contains("start") || t.Contains("train") || t.Contains("build") ||
            t.Contains("create") || t.Contains("load") || t.Contains("select") || t.Contains("run") || t.Contains("export") ||
            t.Contains("generate") || t.Contains("ok") || t.Contains("add") || t.Contains("merge") || t.Contains("scan") ||
            t.Contains("show")) return ButtonSkin.Kind.Primary;
        return ButtonSkin.Kind.Secondary;
    }
}