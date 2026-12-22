using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Noise_Checker.WinForm;

// ═════════════════════════════════════════════════════════════════════════════
//  Custom-drawn controls: everything looks the same on every PC and every DPI.
// ═════════════════════════════════════════════════════════════════════════════

/// <summary>Base class: double-buffered, owner-drawn, DPI factor helper.</summary>
internal abstract class PaintControl : Control
{
    protected PaintControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected float K => DeviceDpi / 96f;
    protected Color ParentBack => Parent?.BackColor ?? Theme.Page;
}

// ─────────────────────────────────────────────────────────────────────────────
//  Card: white rounded panel with a title (children go inside the padding)
// ─────────────────────────────────────────────────────────────────────────────
internal class Card : Panel
{
    private string _title = "";
    private string _hint = "";

    public string Title { get => _title; set { _title = value; Invalidate(); } }
    public string Hint { get => _hint; set { _hint = value; Invalidate(); } }
    public int Radius { get; set; } = 12;

    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        Padding = new Padding(16, 50, 16, 16);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Theme.Page);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = DeviceDpi / 96f;

        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = Theme.RoundedRect(r, Radius * k))
        {
            using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
            using (var p = new Pen(Theme.Line)) g.DrawPath(p, path);
        }

        if (_title.Length > 0)
            TextRenderer.DrawText(g, _title, Theme.Display(12f), new Point((int)(18 * k), (int)(13 * k)), Theme.Text);

        if (_hint.Length > 0)
        {
            var f = Theme.Body(9f);
            var sz = TextRenderer.MeasureText(g, _hint, f);
            TextRenderer.DrawText(g, _hint, f, new Point(Width - sz.Width - (int)(18 * k), (int)(17 * k)), Theme.Muted);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  FlatButton: rounded, four looks
// ─────────────────────────────────────────────────────────────────────────────
internal class FlatButton : Button
{
    public enum Kinds { Primary, Secondary, Danger, Dark }

    private Kinds _kind = Kinds.Primary;
    private bool _hover, _down;

    public Kinds Kind { get => _kind; set { _kind = value; Invalidate(); } }
    public int Radius { get; set; } = 9;

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body(10f, FontStyle.Bold);
        Height = 40;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Parent?.BackColor ?? Theme.Page);

        Color back, fore, border = Color.Empty;
        switch (_kind)
        {
            case Kinds.Secondary: back = Color.White; fore = Theme.Text; border = Theme.Line; break;
            case Kinds.Danger: back = Theme.Ng; fore = Color.White; break;
            case Kinds.Dark: back = Theme.InkSoft; fore = Color.White; border = Theme.InkLine; break;
            default: back = Theme.Accent; fore = Color.White; break;
        }

        if (!Enabled) { back = Theme.Line; fore = Theme.Muted; border = Color.Empty; }
        else if (_down) back = Theme.Darken(back, 0.16f);
        else if (_hover) back = _kind == Kinds.Secondary ? Theme.Page : Theme.Darken(back, 0.08f);

        float k = DeviceDpi / 96f;
        var rect = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = Theme.RoundedRect(rect, Radius * k))
        {
            using (var b = new SolidBrush(back)) g.FillPath(b, path);
            if (border != Color.Empty)
                using (var p = new Pen(border)) g.DrawPath(p, path);
        }

        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  NavButton: sidebar item
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class NavButton : PaintControl
{
    private bool _active, _hover;
    public string Glyph { get; set; } = "";
    public bool Active { get => _active; set { _active = value; Invalidate(); } }

    public NavButton()
    {
        Height = 48;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(_active || _hover ? Theme.InkSoft : Theme.Ink);

        if (_active)
            using (var b = new SolidBrush(Theme.AccentBright))
                g.FillRectangle(b, 0, 0, 4 * k, Height);

        Color fore = _active ? Color.White : Color.FromArgb(203, 213, 225);
        TextRenderer.DrawText(g, Glyph, Theme.F(Theme.SymbolFont, 13f), new Rectangle((int)(22 * k), 0, (int)(30 * k), Height),
            _active ? Theme.AccentBright : Theme.InkText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Text, Theme.Body(11f, _active ? FontStyle.Bold : FontStyle.Regular),
            new Rectangle((int)(62 * k), 0, Width - (int)(70 * k), Height), fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  StatTile: one big number with a caption and a colour bar
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class StatTile : PaintControl
{
    private string _value = "0";
    private string _caption = "";
    private Color _accent = Theme.Accent;

    public string Value { get => _value; set { _value = value; Invalidate(); } }
    public string Caption { get => _caption; set { _caption = value; Invalidate(); } }
    public Color Accent { get => _accent; set { _accent = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = Theme.RoundedRect(r, 12 * k))
        {
            using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
            using (var p = new Pen(Theme.Line)) g.DrawPath(p, path);
        }
        using (var path = Theme.RoundedRect(new RectangleF(14 * k, 16 * k, 4 * k, Height - 32 * k), 2 * k))
        using (var b = new SolidBrush(_accent))
            g.FillPath(b, path);

        TextRenderer.DrawText(g, _value, Theme.Display(Math.Clamp(Height * 0.30f * 72f / DeviceDpi, 14f, 30f)),
            new Rectangle((int)(30 * k), (int)(8 * k), Width - (int)(36 * k), (int)(Height * 0.58f)), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _caption, Theme.Body(9f),
            new Rectangle((int)(30 * k), (int)(Height * 0.60f), Width - (int)(36 * k), (int)(Height * 0.32f)), Theme.Muted,
            TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  LevelMeter: segmented microphone level with peak hold and trigger marker
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class LevelMeter : PaintControl
{
    private double _db = -120, _peak = -120;

    public bool Active { get; set; }
    public bool ShowTrigger { get; set; }
    public double TriggerDb { get; set; } = -35;

    public double Db
    {
        get => _db;
        set { _db = value; if (value > _peak) _peak = value; Invalidate(); }
    }

    public void DecayPeak()
    {
        _peak = Math.Max(_db, _peak - 1.5);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 7 * k))
        using (var b = new SolidBrush(Theme.Ink))
            g.FillPath(b, path);

        const int n = 40;
        float pad = 4 * k, gap = 2 * k;
        float segW = (Width - pad * 2 - gap * (n - 1)) / n;
        float h = Height - pad * 2;
        int peakSeg = (int)Math.Clamp((_peak + 80) / 80 * n, 0, n - 1);

        for (int i = 0; i < n; i++)
        {
            double dbAt = -80 + (i + 0.5) * 80.0 / n;
            Color c = Theme.InkLine;
            if (Active && dbAt <= _db)
                c = dbAt > -12 ? Theme.Ng : dbAt > -28 ? Color.FromArgb(251, 191, 36) : Theme.AccentBright;
            if (Active && i == peakSeg && _peak > -78) c = Color.White;

            using var br = new SolidBrush(c);
            g.FillRectangle(br, pad + i * (segW + gap), pad, segW, h);
        }

        if (ShowTrigger)
        {
            float tx = pad + (float)((Math.Clamp(TriggerDb, -80, 0) + 80) / 80 * (Width - pad * 2));
            using var pen = new Pen(Color.White, 2f * k);
            g.DrawLine(pen, tx, 1, tx, Height - 2);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  VerdictBanner: the big answer (OK / NG / REVIEW / state) with a score gauge
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class VerdictBanner : PaintControl
{
    private string _verdict = "READY", _detail = "", _glyph = "♪";
    private Color _color = Theme.Idle;
    private bool _pulse, _showScore;
    private float _score, _thr;
    private int _tick;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 50 };

    public VerdictBanner()
    {
        _timer.Tick += (_, _) => { if (_pulse) { _tick++; Invalidate(); } };
        _timer.Start();
    }

    public void Set(string verdict, Color color, string detail, string glyph,
                    bool pulse = false, float? score = null, float? threshold = null)
    {
        _verdict = verdict;
        _color = color;
        _detail = detail;
        _glyph = glyph;
        _pulse = pulse;
        _showScore = score.HasValue;
        _score = score ?? 0f;
        _thr = threshold ?? 0f;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        var rect = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Theme.RoundedRect(rect, 14 * k))
        using (var br = new LinearGradientBrush(rect, _color, Theme.Darken(_color, 0.24f), 25f))
            g.FillPath(br, path);

        // badge with glyph (pulses while listening / recording)
        float d = Math.Min(Height - 44 * k, 104 * k);
        var badge = new RectangleF(28 * k, (Height - d) / 2f, d, d);
        if (_pulse)
        {
            float grow = (float)(Math.Sin(_tick * 0.16) * 0.5 + 0.5) * 9 * k;
            using var ring = new Pen(Color.FromArgb(130, Color.White), 2f * k);
            g.DrawEllipse(ring, badge.X - grow, badge.Y - grow, d + grow * 2, d + grow * 2);
        }
        using (var bb = new SolidBrush(Color.FromArgb(48, Color.White)))
            g.FillEllipse(bb, badge);

        float glyphPt = (float)Math.Round(d * 0.42f * 72f / DeviceDpi * 2) / 2f;
        TextRenderer.DrawText(g, _glyph, Theme.F(Theme.SymbolFont, Math.Max(10f, glyphPt), FontStyle.Bold),
            Rectangle.Round(badge), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        // text block
        int textX = (int)(badge.Right + 28 * k);
        int textW = Math.Max(10, Width - textX - (int)(24 * k));

        float verdictPt = (float)Math.Round(Math.Clamp(Height * 0.27f * 72f / DeviceDpi, 20f, 44f));
        var vf = Theme.Display(verdictPt);
        int vh = TextRenderer.MeasureText(g, "Ag", vf).Height;
        int y = (int)(_showScore ? 12 * k : (Height - vh - 26 * k) / 2f);

        TextRenderer.DrawText(g, _verdict, vf, new Rectangle(textX, y, textW, vh), Color.White,
            TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        var df = Theme.Body(10.5f);
        TextRenderer.DrawText(g, _detail, df, new Rectangle(textX, y + vh + (int)(2 * k), textW, (int)(24 * k)),
            Color.FromArgb(235, 255, 255, 255),
            TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

        if (_showScore)
        {
            float bw = Math.Min(textW, 440 * k), bh = 8 * k, by = Height - 26 * k;
            TextRenderer.DrawText(g, $"NG score {_score:P0}    ·    limit {_thr:P0}", Theme.Body(9.5f),
                new Point(textX, (int)(by - 22 * k)), Color.FromArgb(230, 255, 255, 255));

            using (var tp = Theme.RoundedRect(new RectangleF(textX, by, bw, bh), bh / 2))
            using (var tb = new SolidBrush(Color.FromArgb(70, Color.White)))
                g.FillPath(tb, tp);

            float fw = Math.Max(bh, bw * Math.Clamp(_score, 0f, 1f));
            using (var fp = Theme.RoundedRect(new RectangleF(textX, by, fw, bh), bh / 2))
            using (var fb = new SolidBrush(Color.White))
                g.FillPath(fb, fp);

            float tx = textX + bw * Math.Clamp(_thr, 0f, 1f);
            using var pen = new Pen(Color.White, 2f * k);
            g.DrawLine(pen, tx, by - 5 * k, tx, by + bh + 5 * k);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  Segmented: a row of choices (like radio buttons, but readable)
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class Segmented : PaintControl
{
    private string[] _items = Array.Empty<string>();
    private int _sel;

    public Color[]? ItemColors { get; set; }
    public event EventHandler? SelectedIndexChanged;

    public string[] Items { get => _items; set { _items = value; Invalidate(); } }

    public int SelectedIndex
    {
        get => _sel;
        set
        {
            if (_sel == value) return;
            _sel = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Segmented()
    {
        Height = 42;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_items.Length == 0) return;
        float k = K;
        float w = (Width - 6 * k) / _items.Length;
        int idx = (int)Math.Clamp((e.X - 3 * k) / w, 0, _items.Length - 1);
        SelectedIndex = idx;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 10 * k))
        using (var b = new SolidBrush(Theme.Line))
            g.FillPath(b, path);

        if (_items.Length == 0) return;
        float w = (Width - 6 * k) / _items.Length;

        for (int i = 0; i < _items.Length; i++)
        {
            var seg = new RectangleF(3 * k + i * w, 3 * k, w, Height - 6 * k);
            bool on = i == _sel;
            Color fore = Theme.Muted;

            if (on)
            {
                Color fill = ItemColors != null && i < ItemColors.Length ? ItemColors[i] : Color.White;
                fore = ItemColors != null && i < ItemColors.Length ? Color.White : Theme.Text;
                using var sp = Theme.RoundedRect(seg, 8 * k);
                using var sb = new SolidBrush(fill);
                g.FillPath(sb, sp);
            }

            TextRenderer.DrawText(g, _items[i], Theme.Body(10f, on ? FontStyle.Bold : FontStyle.Regular),
                Rectangle.Round(seg), fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  ProgressStrip: thin progress bar (value, or moving block when busy)
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class ProgressStrip : PaintControl
{
    private double _value;
    private bool _busy;
    private int _tick;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };

    public Color BarColor { get; set; } = Theme.Accent;

    public double Value { get => _value; set { _value = Math.Clamp(value, 0, 1); Invalidate(); } }

    public bool Busy
    {
        get => _busy;
        set { _busy = value; Invalidate(); }
    }

    public ProgressStrip()
    {
        Height = 10;
        _timer.Tick += (_, _) => { if (_busy) { _tick += 3; Invalidate(); } };
        _timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(ParentBack);
        float h = Height - 2;
        float r = h / 2;

        using (var track = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, h), r))
        using (var tb = new SolidBrush(Theme.Line))
            g.FillPath(tb, track);

        float x = 0.5f, w;
        if (_busy)
        {
            float blockW = Width * 0.28f;
            float pos = (_tick % 200) / 200f * (Width + blockW) - blockW;
            x = Math.Max(0.5f, pos);
            w = Math.Min(Width - 1, pos + blockW) - x;
        }
        else w = (Width - 2) * (float)_value;

        if (w < 2) return;
        g.SetClip(new RectangleF(0.5f, 0.5f, Width - 2, h));
        using var fill = Theme.RoundedRect(new RectangleF(x, 0.5f, w, h), r);
        using var fb = new SolidBrush(BarColor);
        g.FillPath(fb, fill);
        g.ResetClip();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  SpectrogramView: sound picture with frequency axis, time axis and a
//  per-window NG score strip underneath (shows WHEN in the clip the trouble was)
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class SpectrogramView : PaintControl
{
    private Bitmap? _bmp;
    private SoundConfig _cfg = new();
    private double _duration = 1;
    private float[]? _scores;
    private float _thr = 0.5f;
    private int _peak = -1;

    public string EmptyText { get; set; } = "Waiting for the first check ...";

    public void SetData(float[,] db, SoundConfig cfg, double durationSeconds,
                        float[]? windowScores, float threshold, int peakWindow)
    {
        _bmp?.Dispose();
        _bmp = Render(db);
        _cfg = cfg;
        _duration = Math.Max(0.1, durationSeconds);
        _scores = windowScores;
        _thr = threshold;
        _peak = peakWindow;
        Invalidate();
    }

    public void SetClip(float[,] db, SoundConfig cfg, double durationSeconds) =>
        SetData(db, cfg, durationSeconds, null, 0.5f, -1);

    public void Clear()
    {
        _bmp?.Dispose();
        _bmp = null;
        _scores = null;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _bmp?.Dispose();
        base.Dispose(disposing);
    }

    private static Bitmap Render(float[,] db)
    {
        int frames = db.GetLength(0), mels = db.GetLength(1);
        var bmp = new Bitmap(Math.Max(1, frames), Math.Max(1, mels), PixelFormat.Format32bppArgb);

        float max = float.NegativeInfinity;
        foreach (var v in db) if (v > max) max = v;
        float min = max - 75f;

        for (int f = 0; f < frames; f++)
            for (int m = 0; m < mels; m++)
                bmp.SetPixel(f, mels - 1 - m, Theme.Magma((db[f, m] - min) / (max - min)));
        return bmp;
    }

    private static double HzToMel(double f) => 2595.0 * Math.Log10(1.0 + f / 700.0);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(Theme.Surface);

        if (_bmp == null)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body(11f), ClientRectangle, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }

        int left = (int)(54 * k), right = (int)(14 * k), top = (int)(6 * k), axisH = (int)(24 * k);
        int stripH = _scores != null ? (int)(66 * k) : 0;
        int plotH = Height - top - axisH - stripH - (stripH > 0 ? (int)(6 * k) : 0);
        var plot = new Rectangle(left, top, Width - left - right, plotH);
        if (plot.Width < 40 || plot.Height < 30) return;

        // picture
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_bmp, plot);
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var frame = new Pen(Theme.Line)) g.DrawRectangle(frame, plot);

        // frequency axis (mel scale, like the picture itself)
        double fmin = _cfg.MinFreq;
        double fmax = _cfg.MaxFreq > 0 ? Math.Min(_cfg.MaxFreq, _cfg.SampleRate / 2.0) : _cfg.SampleRate / 2.0;
        double mlo = HzToMel(fmin), mhi = HzToMel(fmax);
        var axisFont = Theme.Body(8.5f);
        foreach (double hz in new double[] { 100, 250, 500, 1000, 2000, 4000, 8000, 16000 })
        {
            if (hz <= fmin * 1.05 || hz >= fmax * 0.97) continue;
            float y = plot.Bottom - (float)((HzToMel(hz) - mlo) / (mhi - mlo)) * plot.Height;
            using (var gp = new Pen(Color.FromArgb(50, Color.White)))
                g.DrawLine(gp, plot.Left, y, plot.Right, y);
            string label = hz >= 1000 ? (hz / 1000).ToString("0.#") + "k" : hz.ToString("0");
            TextRenderer.DrawText(g, label, axisFont, new Rectangle(0, (int)y - 9, left - 6, 18), Theme.Muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        TextRenderer.DrawText(g, "Hz", axisFont, new Rectangle(0, plot.Top - 2, left - 6, 16), Theme.Muted,
            TextFormatFlags.Right | TextFormatFlags.NoPadding);

        // time axis
        double step = _duration <= 3 ? 0.5 : _duration <= 8 ? 1 : 2;
        for (double t = 0; t <= _duration + 1e-6; t += step)
        {
            float x = plot.Left + (float)(t / _duration) * plot.Width;
            using (var tp = new Pen(Theme.Line)) g.DrawLine(tp, x, plot.Bottom, x, plot.Bottom + 4 * k);
            TextRenderer.DrawText(g, t.ToString("0.#") + " s", axisFont,
                new Rectangle((int)x - 24, plot.Bottom + (int)(5 * k), 48, (int)(16 * k)), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }

        // NG score per window
        if (_scores != null && stripH > 0)
        {
            var strip = new Rectangle(plot.Left, plot.Bottom + axisH + (int)(6 * k), plot.Width, stripH - (int)(6 * k));
            using (var sb = new SolidBrush(Theme.Page)) g.FillRectangle(sb, strip);

            double win = _cfg.WindowSeconds, hop = _cfg.HopSeconds;
            float barW = Math.Max(3f, (float)(hop / _duration) * strip.Width - 3f);
            for (int i = 0; i < _scores.Length; i++)
            {
                double centre = i * hop + win / 2;
                float cx = strip.Left + (float)(centre / _duration) * strip.Width;
                float h = Math.Max(2f, Math.Clamp(_scores[i], 0f, 1f) * (strip.Height - 4));
                var bar = new RectangleF(cx - barW / 2, strip.Bottom - 2 - h, barW, h);
                Color c = _scores[i] >= _thr ? Theme.Ng : Theme.Accent;
                using var bp = Theme.RoundedRect(bar, Math.Min(3f, barW / 2));
                using (var bb = new SolidBrush(c)) g.FillPath(bb, bp);
                if (i == _peak)
                    using (var pp = new Pen(Theme.Text, 1.5f)) g.DrawPath(pp, bp);
            }

            float ty = strip.Bottom - 2 - Math.Clamp(_thr, 0f, 1f) * (strip.Height - 4);
            using (var dash = new Pen(Theme.Review, 1.5f) { DashStyle = DashStyle.Dash })
                g.DrawLine(dash, strip.Left, ty, strip.Right, ty);

            TextRenderer.DrawText(g, "NG score", axisFont, new Rectangle(0, strip.Top, left - 6, 16), Theme.Muted,
                TextFormatFlags.Right | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "limit", axisFont, new Rectangle(0, (int)ty - 8, left - 6, 16), Theme.Review,
                TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  WaveformView: live oscilloscope of the microphone
// ─────────────────────────────────────────────────────────────────────────────
internal sealed class WaveformView : PaintControl
{
    private float[] _s = Array.Empty<float>();
    public string EmptyText { get; set; } = "Start the microphone to see the signal";

    public void SetSamples(float[] samples)
    {
        _s = samples;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        float k = K;
        g.Clear(ParentBack);

        var rect = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using (var path = Theme.RoundedRect(rect, 10 * k))
        using (var b = new SolidBrush(Theme.Ink))
            g.FillPath(b, path);

        float mid = Height / 2f;
        using (var mp = new Pen(Theme.InkLine)) g.DrawLine(mp, 8 * k, mid, Width - 8 * k, mid);

        if (_s.Length == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body(10f), ClientRectangle, Theme.InkText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        float peak = 0.02f;
        foreach (var v in _s) { float a = Math.Abs(v); if (a > peak) peak = a; }
        float amp = (Height / 2f - 8 * k) * Math.Min(1f / peak, 40f) * 0.95f;
        amp = Math.Min(amp, Height / 2f - 8 * k);
        float scale = Math.Min(1f / peak, 40f) * 0.95f;

        int x0 = (int)(8 * k), x1 = Width - (int)(8 * k);
        int w = Math.Max(1, x1 - x0);
        using var pen = new Pen(Theme.AccentBright, 1f);
        for (int x = 0; x < w; x++)
        {
            int i0 = (int)((long)x * _s.Length / w);
            int i1 = Math.Max(i0 + 1, (int)((long)(x + 1) * _s.Length / w));
            float mn = 0, mx = 0;
            for (int i = i0; i < i1 && i < _s.Length; i++)
            {
                float v = _s[i];
                if (v < mn) mn = v;
                if (v > mx) mx = v;
            }
            float half = Height / 2f - 8 * k;
            float y1 = mid - Math.Min(1f, mx * scale) * half;
            float y2 = mid - Math.Max(-1f, mn * scale) * half;
            g.DrawLine(pen, x0 + x, y1, x0 + x, Math.Max(y2, y1 + 1));
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  Grid styling (flat table with coloured result chips)
// ─────────────────────────────────────────────────────────────────────────────
internal static class GridStyle
{
    public static DataGridView Create()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Theme.Surface,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Theme.Line,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToResizeColumns = true,
            ReadOnly = true,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            EnableHeadersVisualStyles = false,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 34,
            ScrollBars = ScrollBars.Vertical
        };
        g.RowTemplate.Height = 36;

        g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Surface;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Muted;
        g.ColumnHeadersDefaultCellStyle.Font = Theme.Body(8.5f, FontStyle.Bold);
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Surface;
        g.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 0, 0);

        g.DefaultCellStyle.BackColor = Theme.Surface;
        g.DefaultCellStyle.ForeColor = Theme.Text;
        g.DefaultCellStyle.Font = Theme.Body(10f);
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 251, 241);
        g.DefaultCellStyle.SelectionForeColor = Theme.Text;
        g.DefaultCellStyle.Padding = new Padding(8, 0, 0, 0);

        typeof(DataGridView).GetProperty("DoubleBuffered",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(g, true);

        g.CellPainting += ChipPaint;
        return g;
    }

    public static void AddColumns(DataGridView g, params (string Name, string Header, int Width)[] cols)
    {
        foreach (var c in cols)
            g.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = c.Name,
                HeaderText = c.Header,
                Width = c.Width,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
    }

    /// <summary>Adds a row (newest first when atTop) and tints it by result. The row's Tag holds the wav path.</summary>
    public static void AddRow(DataGridView g, object[] values, string result, string tag, bool atTop)
    {
        int idx;
        if (atTop) { g.Rows.Insert(0, values); idx = 0; }
        else idx = g.Rows.Add(values);

        var row = g.Rows[idx];
        row.Tag = tag;
        if (result == "NG") row.DefaultCellStyle.BackColor = Color.FromArgb(254, 242, 242);
        else if (result == "REVIEW") row.DefaultCellStyle.BackColor = Color.FromArgb(255, 247, 237);
    }

    private static void ChipPaint(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (sender is not DataGridView g || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (g.Columns[e.ColumnIndex].Name != "Result") return;

        e.PaintBackground(e.CellBounds, true);
        string t = Convert.ToString(e.Value) ?? "";
        Color c = t == "NG" ? Theme.Ng : t == "REVIEW" ? Theme.Review : t == "OK" ? Theme.Ok : Theme.Muted;

        var font = Theme.Body(8.5f, FontStyle.Bold);
        var size = TextRenderer.MeasureText(t, font);
        var chip = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + (e.CellBounds.Height - 22) / 2, size.Width + 18, 22);

        var gr = e.Graphics!;
        gr.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.RoundedRect(chip, 11))
        using (var b = new SolidBrush(Theme.Tint(c, 0.86f)))
            gr.FillPath(b, path);
        TextRenderer.DrawText(gr, t, font, chip, c,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        e.Handled = true;
    }
}