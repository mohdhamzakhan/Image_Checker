using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Noise_Checker.WinForm;

/// <summary>
/// Design language: "control-room". Dark ink sidebar, light workspace, white cards,
/// one accent (teal) and three status colours that always mean the same thing.
/// </summary>
internal static class Theme
{
    // ── surfaces ──
    public static readonly Color Ink = Color.FromArgb(15, 23, 42);
    public static readonly Color InkSoft = Color.FromArgb(30, 41, 59);
    public static readonly Color InkLine = Color.FromArgb(51, 65, 85);
    public static readonly Color InkText = Color.FromArgb(148, 163, 184);
    public static readonly Color Page = Color.FromArgb(241, 245, 249);
    public static readonly Color Surface = Color.White;
    public static readonly Color Line = Color.FromArgb(226, 232, 240);

    // ── text ──
    public static readonly Color Text = Color.FromArgb(15, 23, 42);
    public static readonly Color Muted = Color.FromArgb(100, 116, 139);

    // ── colours ──
    public static readonly Color Accent = Color.FromArgb(13, 148, 136);
    public static readonly Color AccentBright = Color.FromArgb(45, 212, 191);
    public static readonly Color Ok = Color.FromArgb(22, 163, 74);
    public static readonly Color Ng = Color.FromArgb(220, 38, 38);
    public static readonly Color Review = Color.FromArgb(217, 119, 6);
    public static readonly Color Info = Color.FromArgb(37, 99, 235);
    public static readonly Color Idle = Color.FromArgb(71, 85, 105);

    // ── fonts (the first installed one wins) ──
    private static readonly HashSet<string> Installed = LoadInstalled();

    private static HashSet<string> LoadInstalled()
    {
        using var c = new InstalledFontCollection();
        return new HashSet<string>(c.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
    }

    private static string Pick(params string[] names) =>
        names.FirstOrDefault(Installed.Contains) ?? SystemFonts.DefaultFont.Name;

    /// <summary>Industrial DIN-style face for headings and big numbers (Windows 10+).</summary>
    public static readonly string DisplayFont = Pick("Bahnschrift", "Segoe UI Semibold", "Segoe UI");
    public static readonly string BodyFont = Pick("Segoe UI", "Tahoma");
    public static readonly string MonoFont = Pick("Cascadia Mono", "Consolas", "Courier New");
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

    public static Font Body(float size, FontStyle style = FontStyle.Regular) => F(BodyFont, size, style);
    public static Font Display(float size, FontStyle style = FontStyle.Bold) => F(DisplayFont, size, style);
    public static Font Mono(float size) => F(MonoFont, size);

    // ── colour helpers ──
    public static Color Tint(Color c, float t) => Color.FromArgb(
        c.A, (int)(c.R + (255 - c.R) * t), (int)(c.G + (255 - c.G) * t), (int)(c.B + (255 - c.B) * t));

    public static Color Darken(Color c, float t) => Color.FromArgb(
        c.A, (int)(c.R * (1 - t)), (int)(c.G * (1 - t)), (int)(c.B * (1 - t)));

    // ── drawing helpers ──
    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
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

    // ── spectrogram colour map (magma-like: black → purple → orange → pale yellow) ──
    private static readonly (double T, int R, int G, int B)[] MagmaStops =
    {
        (0.00, 0, 0, 4), (0.13, 28, 16, 68), (0.25, 79, 18, 123), (0.38, 129, 37, 129),
        (0.50, 181, 54, 122), (0.63, 229, 80, 100), (0.75, 251, 135, 97),
        (0.88, 254, 194, 135), (1.00, 252, 253, 191)
    };

    public static Color Magma(double t)
    {
        t = Math.Clamp(t, 0, 1);
        for (int i = 1; i < MagmaStops.Length; i++)
        {
            if (t > MagmaStops[i].T) continue;
            var a = MagmaStops[i - 1];
            var b = MagmaStops[i];
            double u = (t - a.T) / (b.T - a.T);
            return Color.FromArgb((int)(a.R + (b.R - a.R) * u),
                                  (int)(a.G + (b.G - a.G) * u),
                                  (int)(a.B + (b.B - a.B) * u));
        }
        return Color.FromArgb(252, 253, 191);
    }
}