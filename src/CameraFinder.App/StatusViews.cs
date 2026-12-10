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

    private void Fit()
    {
        int h = 0;
        foreach (var it in _items) { var (t, a) = RowHeights(it); h += t + a + RowGap; }
        Height = Math.Max(10, h);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Card);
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

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        _boxes.Clear();
        int x = 0;
        using (var line = new Pen(Theme.CardBorder)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        foreach (var name in _tabs.Where(IsShown))
        {
            bool on = name == _selected;
            var font = on ? Theme.BodyStrong : Theme.Body;
            string text = _badges.TryGetValue(name, out var badge) ? $"{name}  {badge}" : name;
            int w = TextRenderer.MeasureText(text, Theme.BodyStrong).Width + 18;
            var box = new Rectangle(x, 0, w, Height);
            _boxes.Add((name, box));
            TextRenderer.DrawText(g, text, font, new Rectangle(x, 0, w, Height - 4),
                on ? Theme.Text : name == _hover ? Theme.Text : Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (on) using (var accent = new SolidBrush(Theme.Accent)) g.FillRectangle(accent, x + 8, Height - 3, w - 16, 3);
            x += w;
        }
    }
}
