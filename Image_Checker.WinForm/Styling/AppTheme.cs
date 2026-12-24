using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Image_Checker.WinForm.Styling;

/// <summary>Colours, fonts and small drawing helpers shared with the Noise Checker design (dark ink + teal).</summary>
internal static class AppTheme
{
    public static readonly Color Ink = Color.FromArgb(15, 23, 42);
    public static readonly Color InkSoft = Color.FromArgb(30, 41, 59);
    public static readonly Color InkLine = Color.FromArgb(51, 65, 85);
    public static readonly Color InkText = Color.FromArgb(148, 163, 184);
    public static readonly Color Line = Color.FromArgb(226, 232, 240);
    public static readonly Color Text = Color.FromArgb(15, 23, 42);
    public static readonly Color Muted = Color.FromArgb(100, 116, 139);
    public static readonly Color Accent = Color.FromArgb(13, 148, 136);
    public static readonly Color AccentBright = Color.FromArgb(45, 212, 191);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);

    private static readonly HashSet<string> Installed = LoadInstalled();

    private static HashSet<string> LoadInstalled()
    {
        using var c = new InstalledFontCollection();
        return new HashSet<string>(c.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
    }

    private static string Pick(params string[] names) =>
        names.FirstOrDefault(Installed.Contains) ?? SystemFonts.DefaultFont.Name;

    public static readonly string BodyFont = Pick("Segoe UI", "Tahoma");
    public static readonly string DisplayFont = Pick("Bahnschrift", "Segoe UI Semibold", "Segoe UI");
    public static readonly string SymbolFont = Pick("Segoe UI Symbol", "Segoe UI");

    private static readonly Dictionary<string, Font> FontCache = new();

    public static Font F(string family, float size, FontStyle style = FontStyle.Regular)
    {
        string key = family + "|" + size.ToString("0.0") + "|" + (int)style;
        lock (FontCache)
        {
            if (!FontCache.TryGetValue(key, out var f))
                FontCache[key] = f = new Font(family, size, style, GraphicsUnit.Point);
            return f;
        }
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = Math.Max(1f, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>A padlock drawn with vectors (no icon font needed). open = unlocked.</summary>
    public static void DrawLock(Graphics g, RectangleF r, Color color, bool open)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = r.Width, h = r.Height;

        var body = new RectangleF(r.X + w * 0.10f, r.Y + h * 0.46f, w * 0.80f, h * 0.54f);
        using (var path = RoundedRect(body, Math.Max(1.5f, w * 0.14f)))
        using (var b = new SolidBrush(color))
            g.FillPath(b, path);

        float pw = Math.Max(1.6f, w * 0.14f);
        using var pen = new Pen(color, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float sx = r.X + w * 0.27f, sw = w * 0.46f;
        float sy = r.Y + h * (open ? 0.00f : 0.04f), sh = h * 0.62f;

        g.DrawArc(pen, new RectangleF(sx, sy, sw, sh), 180, 180);
        float legTop = sy + sh / 2;
        g.DrawLine(pen, sx, legTop, sx, body.Y);
        if (!open) g.DrawLine(pen, sx + sw, legTop, sx + sw, body.Y);
        else g.DrawLine(pen, sx + sw, legTop, sx + sw, legTop + h * 0.07f);   // right leg lifted = open
        g.SmoothingMode = old;
    }
}
