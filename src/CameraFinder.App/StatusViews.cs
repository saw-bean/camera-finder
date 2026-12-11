using System.Drawing.Drawing2D;
using CameraFinder.Core.Health;

namespace CameraFinder.App;

internal static class StatusColors
{
    public static Color For(StatusLevel l) => l switch
    {
        StatusLevel.Good => Theme.Good,
        StatusLevel.Attention => Theme.Warn,
        StatusLevel.Problem => Theme.Bad,
        StatusLevel.Info => Theme.Accent,
        _ => Theme.TextSecondary,
    };

    /// <summary>Segoe Fluent Icons glyph, or a plain character when that font is missing.</summary>
    public static string Glyph(StatusLevel l, bool fluent) => l switch
    {
        StatusLevel.Good => fluent ? "" : "✓",       // check mark
        StatusLevel.Attention => fluent ? "" : "!",  // warning
        StatusLevel.Problem => fluent ? "" : "✕",    // cancel
        StatusLevel.Info => fluent ? "" : "i",       // info
        _ => fluent ? "" : "…",                       // sync
    };

    public static Color Tint(Color c, int alpha) => Color.FromArgb(alpha, c);

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>
/// The one-sentence status at the top of a device ("Everything looks good…", "The camera did not accept the login"),
/// coloured by how serious it is, with what to do next underneath.
/// </summary>
internal sealed class StatusBanner : Control
{
    private StatusLevel _level = StatusLevel.Checking;
    private string _headline = "";
    private string? _advice;
    private Font _big = SystemFonts.MessageBoxFont!;

    public StatusBanner()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(0, 4, 0, 8);
        Height = 56;
    }

    public void Show(StatusLevel level, string headline, string? advice)
    {
        if (level == _level && headline == _headline && advice == _advice) return;
        _level = level;
        _headline = headline;
        _advice = advice;
        Fit();
        Invalidate();
    }

    public void ApplyTheme()
    {
        _big = new Font(Theme.Subtitle.FontFamily, 12F, FontStyle.Bold);
        Fit();
        Invalidate();
    }

    private const int Pad = 12, IconW = 34;
    private int TextWidth => Math.Max(60, Width - Pad * 2 - IconW - 4);
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    private void Fit()
    {
        if (_headline.Length == 0) { Height = 0; return; }
        int h = TextRenderer.MeasureText(_headline, _big, new Size(TextWidth, 0), Wrap).Height;
        if (_advice is { Length: > 0 }) h += 4 + TextRenderer.MeasureText(_advice, Theme.Body, new Size(TextWidth, 0), Wrap).Height;
        Height = Math.Max(48, h + Pad * 2);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        if (_headline.Length == 0) return;
        var c = StatusColors.For(_level);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = StatusColors.Round(r, 6))
        using (var fill = new SolidBrush(StatusColors.Tint(c, Theme.Dark ? 40 : 28)))
        using (var pen = new Pen(StatusColors.Tint(c, 110)))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        using (var bar = new SolidBrush(c)) g.FillRectangle(bar, 0, 6, 4, Height - 12);

        bool fluent = Theme.Icons != null;
        using (var icon = new Font(fluent ? Theme.Icons!.FontFamily : Font.FontFamily, 16F, fluent ? FontStyle.Regular : FontStyle.Bold))
            TextRenderer.DrawText(g, StatusColors.Glyph(_level, fluent), icon, new Rectangle(Pad, Pad - 2, IconW, 30), c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);

        int x = Pad + IconW + 4;
        int hh = TextRenderer.MeasureText(_headline, _big, new Size(TextWidth, 0), Wrap).Height;
        TextRenderer.DrawText(g, _headline, _big, new Rectangle(x, Pad, TextWidth, hh), Theme.Text, Wrap);
        if (_advice is { Length: > 0 })
            TextRenderer.DrawText(g, _advice, Theme.Body, new Rectangle(x, Pad + hh + 4, TextWidth, Height - Pad - hh - 4), Theme.TextSecondary, Wrap);
    }
}

/// <summary>The lines behind the status, one per area (Connection, Login, Video, Picture…): a coloured mark, the area, a sentence, and what to do.</summary>
internal sealed class StatusList : Control
{
    private IReadOnlyList<StatusItem> _items = Array.Empty<StatusItem>();

    public StatusList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(0, 2, 0, 6);
        Height = 20;
    }

    public IReadOnlyList<StatusItem> Items
    {
        get => _items;
        set
        {
            if (_items.SequenceEqual(value)) return;
            _items = value;
            Fit();
            Invalidate();
        }
    }

    private const int Mark = 22, Gap = 8, RowGap = 10;
    private int AreaW => Math.Max(90, TextRenderer.MeasureText("Network use", Theme.BodyStrong).Width + 6);
    private int TextW => Math.Max(60, Width - Mark - AreaW - Gap);
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    private (int Text, int Advice) RowHeights(StatusItem it)
    {
        int t = TextRenderer.MeasureText(it.Text, Theme.Body, new Size(TextW, 0), Wrap).Height;
        int a = it.Advice is { Length: > 0 } && it.Level is StatusLevel.Problem or StatusLevel.Attention or StatusLevel.Info
            ? TextRenderer.MeasureText("→ " + it.Advice, Theme.Body, new Size(TextW, 0), Wrap).Height + 2 : 0;
        return (t, a);
    }

    /// <summary>
    /// The design's device page: one card per check (title, Good / Warning / Critical badge, what was found,
    /// "Recommended:" what to do), two columns when there is room.
    /// </summary>
    public bool Cards { get; set; }

    private const int CardGap = 14, CardPad = 16;
    private int Columns => Cards && Width >= 620 ? 2 : 1;
    private int CardW => (Width - (Columns - 1) * CardGap) / Columns;
    private int CardTextW => Math.Max(60, CardW - 2 * CardPad);

    private static bool ShowsAdvice(StatusItem it) => it.Advice is { Length: > 0 } && it.Level is StatusLevel.Problem or StatusLevel.Attention or StatusLevel.Info;

    private int CardHeight(StatusItem it)
    {
        int h = CardPad + 24 + 6 + TextRenderer.MeasureText(it.Text, Theme.Body, new Size(CardTextW, 0), Wrap).Height;
        if (ShowsAdvice(it)) h += 10 + 18 + TextRenderer.MeasureText(it.Advice!, Theme.Body, new Size(CardTextW, 0), Wrap).Height;
        return h + CardPad;
    }

    private List<int> CardRows()
    {
        var rows = new List<int>();
        for (int i = 0; i < _items.Count; i += Columns)
            rows.Add(Enumerable.Range(i, Math.Min(Columns, _items.Count - i)).Max(k => CardHeight(_items[k])));
        return rows;
    }

    private void Fit()
    {
        if (Cards) { Height = Math.Max(10, CardRows().Sum(h => h + CardGap)); return; }
        int h = 0;
        foreach (var it in _items) { var (t, a) = RowHeights(it); h += t + a + RowGap; }
        Height = Math.Max(10, h);
    }

    internal static (string Text, Theme.Tone Tone) Badge(StatusLevel l) => l switch
    {
        StatusLevel.Good => ("Good", Theme.Tone.Ok),
        StatusLevel.Attention => ("Warning", Theme.Tone.Warn),
        StatusLevel.Problem => ("Critical", Theme.Tone.Crit),
        StatusLevel.Checking => ("Checking", Theme.Tone.Info),
        _ => ("Info", Theme.Tone.Info),
    };

    private void PaintCards(Graphics g)
    {
        var rows = CardRows();
        int y = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            for (int c = 0; c < Columns; c++)
            {
                int i = r * Columns + c;
                if (i >= _items.Count) break;
                var it = _items[i];
                var box = new Rectangle(c * (CardW + CardGap), y, CardW - 1, rows[r] - 1);
                using (var path = Theme.RoundedRect(box, 10))
                {
                    using var b = new SolidBrush(Theme.Card);
                    g.FillPath(b, path);
                    using var p = new Pen(it.Level == StatusLevel.Problem ? Theme.Blend(Theme.CardBorder, Theme.ToneDot(Theme.Tone.Crit), 0.45) : Theme.CardBorder);
                    g.DrawPath(p, path);
                }
                var (label, tone) = Badge(it.Level);
                int bw = TextRenderer.MeasureText(g, label, Theme.ChipFont).Width + 16;
                Theme.DrawChip(g, label, new Point(box.Right - CardPad - bw, box.Y + CardPad), 22, tone);
                TextRenderer.DrawText(g, it.Area, Theme.BodyStrong, new Rectangle(box.X + CardPad, box.Y + CardPad, box.Width - 2 * CardPad - bw - 8, 24), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                int ty = box.Y + CardPad + 30;
                int th = TextRenderer.MeasureText(it.Text, Theme.Body, new Size(CardTextW, 0), Wrap).Height;
                TextRenderer.DrawText(g, it.Text, Theme.Body, new Rectangle(box.X + CardPad, ty, CardTextW, th), Theme.Text, Wrap);
                if (ShowsAdvice(it))
                {
                    ty += th + 10;
                    TextRenderer.DrawText(g, "RECOMMENDED", Theme.Caption, new Rectangle(box.X + CardPad, ty, CardTextW, 16), Theme.Link, TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                    int ah = TextRenderer.MeasureText(it.Advice!, Theme.Body, new Size(CardTextW, 0), Wrap).Height;
                    TextRenderer.DrawText(g, it.Advice, Theme.Body, new Rectangle(box.X + CardPad, ty + 18, CardTextW, ah), Theme.TextSecondary, Wrap);
                }
            }
            y += rows[r] + CardGap;
        }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        if (Cards) { PaintCards(g); return; }
        int y = 0;
        bool fluent = Theme.Icons != null;
        using var icon = new Font(fluent ? Theme.Icons!.FontFamily : Font.FontFamily, 10F, fluent ? FontStyle.Regular : FontStyle.Bold);
        foreach (var it in _items)
        {
            var (t, a) = RowHeights(it);
            var c = StatusColors.For(it.Level);
            TextRenderer.DrawText(g, StatusColors.Glyph(it.Level, fluent), icon, new Rectangle(0, y + 1, Mark, 20), c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, it.Area, Theme.BodyStrong, new Rectangle(Mark, y, AreaW, t), Theme.Text, TextFormatFlags.NoPrefix);
            int x = Mark + AreaW + Gap;
            TextRenderer.DrawText(g, it.Text, Theme.Body, new Rectangle(x, y, TextW, t), Theme.Text, Wrap);
            if (a > 0)
                TextRenderer.DrawText(g, "→ " + it.Advice, Theme.Body, new Rectangle(x, y + t + 2, TextW, a), Theme.TextSecondary, Wrap);
            y += t + a + RowGap;
        }
    }
}

/// <summary>Simple tabs: names in a row, the chosen one bold with an accent line under it.</summary>
internal sealed class TabStrip : Control
{
    private readonly List<string> _tabs = new();
    private readonly HashSet<string> _hidden = new();
    private string? _selected;
    private string? _hover;
    private readonly List<(string Name, Rectangle Box)> _boxes = new();

    public event Action<string>? Selected;
    /// <summary>A small count after a tab's name ("All 24"), or nothing.</summary>
    private readonly Dictionary<string, string> _badges = new();

    public void SetBadge(string name, string? badge)
    {
        if (badge == null) { if (_badges.Remove(name)) Invalidate(); return; }
        if (_badges.TryGetValue(name, out var old) && old == badge) return;
        _badges[name] = badge;
        Invalidate();
    }

    public TabStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 34;
        Margin = new Padding(0, 6, 0, 0);
        Cursor = Cursors.Hand;
    }

    public void Add(string name) { _tabs.Add(name); _selected ??= name; Invalidate(); }

    public string? Current => _selected;

    public void SetVisible(string name, bool visible)
    {
        if (visible ? _hidden.Remove(name) : _hidden.Add(name)) Invalidate();
    }

    public bool IsShown(string name) => _tabs.Contains(name) && !_hidden.Contains(name);

    public void Select(string name)
    {
        if (!IsShown(name)) name = _tabs.First(IsShown);
        _selected = name;
        Invalidate();
        Selected?.Invoke(name);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var h = _boxes.FirstOrDefault(b => b.Box.Contains(e.Location)).Name;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = null; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var hit = _boxes.FirstOrDefault(b => b.Box.Contains(e.Location)).Name;
        if (hit != null) Select(hit);
    }

    /// <summary>The design's segmented filter: a bordered group with the chosen tab filled (Devices' categories).</summary>
    public bool Segmented { get; set; }
    /// <summary>A tab whose name is drawn in the critical colour ("Problems only").</summary>
    public string? DangerTab { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        _boxes.Clear();
        var shown = _tabs.Where(IsShown).ToList();
        int Width_(string name)
        {
            int w = TextRenderer.MeasureText(name, Theme.BodyStrong).Width + (Segmented ? 26 : 18);
            if (_badges.TryGetValue(name, out var b)) w += TextRenderer.MeasureText(b, Theme.ChipFont).Width + (Segmented ? 18 : 8);
            return w;
        }
        if (Segmented)
        {
            int total = shown.Sum(Width_) + 8;
            using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Math.Min(total, Width - 1.5f), Height - 1.5f), 9))
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Theme.CardBorder);
                g.DrawPath(p, path);
            }
        }
        else using (var line = new Pen(Theme.CardBorder)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        int x = Segmented ? 4 : 0;
        foreach (var name in shown)
        {
            bool on = name == _selected;
            int w = Width_(name);
            var box = Segmented ? new Rectangle(x, 4, w, Height - 8) : new Rectangle(x, 0, w, Height);
            _boxes.Add((name, box));
            if (Segmented && (on || name == _hover))
            {
                using var path = Theme.RoundedRect(box, 7);
                using var b = new SolidBrush(on ? Theme.Control : Theme.RowHover);
                g.FillPath(b, path);
                if (on) { using var p = new Pen(Theme.ControlBorder); g.DrawPath(p, path); }
            }
            var color = name == DangerTab ? Theme.Bad : on || name == _hover ? Theme.Text : Theme.TextSecondary;
            var font = on ? Theme.BodyStrong : Theme.Body;
            int textW = TextRenderer.MeasureText(name, font).Width;
            bool badge = _badges.TryGetValue(name, out var count);
            int badgeW = badge ? TextRenderer.MeasureText(count, Theme.ChipFont).Width + (Segmented ? 10 : 0) : 0;
            int start = box.X + (box.Width - textW - (badge ? badgeW + 6 : 0)) / 2;
            TextRenderer.DrawText(g, name, font, new Rectangle(start, box.Y, textW + 2, box.Height - (Segmented ? 0 : 4)), color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (badge)
            {
                int bx = start + textW + 6;
                if (Segmented)
                {
                    var br = new RectangleF(bx, box.Y + (box.Height - 18) / 2f, badgeW, 18);
                    var back = name == DangerTab ? Theme.ToneColors(Theme.Tone.Crit).Back : Theme.Dark ? Color.FromArgb(0x25, 0x30, 0x42) : Theme.Tile;
                    using var bp = Theme.RoundedRect(br, 9);
                    using var bb = new SolidBrush(back);
                    g.FillPath(bb, bp);
                    TextRenderer.DrawText(g, count, Theme.ChipFont, Rectangle.Round(br), name == DangerTab ? Theme.Bad : Theme.TextSecondary,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                else
                    TextRenderer.DrawText(g, count, Theme.Body, new Rectangle(bx, box.Y, badgeW + 10, box.Height - 4), Theme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (on && !Segmented)
                using (var accent = new SolidBrush(Color.FromArgb(0x39, 0x94, 0xF7))) g.FillRectangle(accent, x + 8, Height - 2, w - 16, 2);
            x += w + (Segmented ? 2 : 0);
        }
    }
}
