using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Image_Checker.WinForm.Auth;

namespace Image_Checker.WinForm.Styling;

/// <summary>What the renderer needs to know about a menu item (kept in item.Tag).</summary>
internal sealed class MenuMeta
{
    public string Glyph = "";
    public bool Locked;        // needs the administrator password: padlock on the right
    public bool Header;        // a small section title, not clickable
    public bool TopLevel;      // the "Settings" entry of the menu bar
    public bool LeftLock;      // draw the padlock as the item's own icon
}

/// <summary>Dark "ink" menu with teal accents, an icon column, section titles and padlocks (Noise Checker style).</summary>
internal sealed class NoiseMenuRenderer : ToolStripProfessionalRenderer
{
    public NoiseMenuRenderer() : base(new ProfessionalColorTable { UseSystemColors = false })
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(AppTheme.Ink);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is not ToolStripDropDown) return;
        using var p = new Pen(AppTheme.InkLine);
        e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderLabelBackground(ToolStripItemRenderEventArgs e) { }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        if (!(item.Selected || item.Pressed) || !item.Enabled) return;

        var meta = item.Tag as MenuMeta;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool top = meta?.TopLevel == true;
        var r = top
            ? new RectangleF(2, 3, item.Width - 4, item.Height - 6)
            : new RectangleF(6, 2, item.Width - 12, item.Height - 4);

        using (var path = AppTheme.RoundedRect(r, 8))
        using (var b = new SolidBrush(AppTheme.InkSoft))
            g.FillPath(b, path);

        if (!top)
            using (var ab = new SolidBrush(AppTheme.AccentBright))
                g.FillRectangle(ab, 6, item.Height / 2f - 9, 3, 18);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var p = new Pen(AppTheme.InkLine);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(p, 16, y, e.Item.Width - 16, y);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var item = e.Item;
        var meta = item.Tag as MenuMeta;
        var g = e.Graphics;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        int h = item.Height;

        const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        const TextFormatFlags Left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;

        if (meta?.Header == true)
        {
            TextRenderer.DrawText(g, item.Text.ToUpperInvariant(), AppTheme.F(AppTheme.BodyFont, 8f, FontStyle.Bold),
                new Rectangle(18, 0, item.Width - 24, h), AppTheme.InkText, Left);
            return;
        }

        Color fore = item.Enabled ? Color.White : AppTheme.InkText;

        if (meta?.TopLevel == true)
        {
            TextRenderer.DrawText(g, meta.Glyph, AppTheme.F(AppTheme.SymbolFont, 11f),
                new Rectangle(8, 0, 22, h), AppTheme.AccentBright, Center);
            TextRenderer.DrawText(g, item.Text, item.Font,
                new Rectangle(32, 0, item.Width - 36, h), fore, Left);
            return;
        }

        // icon column
        var iconRect = new Rectangle(14, 0, 26, h);
        if (meta?.LeftLock == true)
            AppTheme.DrawLock(g, new RectangleF(21, (h - 16) / 2f, 14, 16),
                item.Enabled ? AppTheme.AccentBright : AppTheme.InkText, false);
        else
            TextRenderer.DrawText(g, meta?.Glyph ?? "", AppTheme.F(AppTheme.SymbolFont, 12f), iconRect,
                item.Enabled ? AppTheme.AccentBright : AppTheme.InkText, Center);

        // text
        TextRenderer.DrawText(g, item.Text, item.Font,
            new Rectangle(48, 0, Math.Max(10, item.Width - 48 - 44), h), fore, Left | TextFormatFlags.EndEllipsis);

        // padlock on the right: closed = password needed now, open = unlocked session
        if (meta?.Locked == true)
        {
            bool open = AdminAuth.IsUnlocked;
            AppTheme.DrawLock(g, new RectangleF(item.Width - 34, (h - 16) / 2f, 14, 16),
                open ? AppTheme.AccentBright : AppTheme.InkText, open);
        }
    }
}
