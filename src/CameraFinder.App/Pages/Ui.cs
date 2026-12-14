using System.Drawing.Drawing2D;

namespace CameraFinder.App;

/// <summary>One page of the main window (Sites, Device Manager, ...). Built once; <see cref="Activated"/> runs each time it is shown.</summary>
internal abstract class Page : Panel
{
    protected Page() { Dock = DockStyle.Fill; Padding = new Padding(0); }
    public abstract string Title { get; }
    /// <summary>One line under the page title: what the page is for.</summary>
    public virtual string Subtitle => "";
    /// <summary>Shorter name for the sidebar.</summary>
    public virtual string NavTitle => Title;
    /// <summary>Segoe Fluent Icons glyph for the sidebar.</summary>
    public abstract string Glyph { get; }
    public virtual void Activated() { }
    /// <summary>The big title at the top of the page (the design's "Network overview"); the sidebar keeps <see cref="NavTitle"/>.</summary>
    public virtual string HeaderTitle => Title;
    /// <summary>Buttons on the right of the page's title.</summary>
    public List<Control> Buttons { get; } = new();
    /// <summary>The title or the line under it changed (the main window redraws the header).</summary>
    public event Action? HeaderUpdate;
    protected void HeaderChanged() => HeaderUpdate?.Invoke();
}

/// <summary>Small factory helpers so every page looks the same.</summary>
internal static class Ui
{
    public static FluentButton Btn(string text, bool primary = false, int minWidth = 80) =>
        new() { Text = text, Primary = primary, MinimumSize = new Size(minWidth, 32) };

    public static Label Title(string text) => new() { Text = text, AutoSize = true, Font = Theme.Subtitle, Margin = new Padding(0, 0, 0, 6) };

    public static Label Text(string text, bool secondary = false, int maxWidth = 0) => new()
    {
        Text = text, AutoSize = true, Tag = secondary ? "secondary" : null, Margin = new Padding(0, 2, 0, 4),
        MaximumSize = maxWidth > 0 ? new Size(maxWidth, 0) : Size.Empty,
    };

    public static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 9, 6, 0) };

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 2) };
        p.Controls.AddRange(controls);
        return p;
    }

    /// <summary>A card with a title and rows stacked top to bottom; the last control may fill (set <paramref name="fillLast"/>).</summary>
    public static FluentCard Card(string? title, bool fillLast, params Control[] rows)
    {
        var card = new FluentCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
        int r = 0;
        if (title != null)
        {
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(Title(title), 0, r++);
        }
        foreach (var c in rows)
        {
            bool fill = fillLast && c == rows[^1];
            card.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            if (fill) c.Dock = DockStyle.Fill;
            else if (c.Dock == DockStyle.None) c.Dock = DockStyle.Top;
            card.Controls.Add(c, 0, r++);
        }
        card.RowCount = r;
        if (!fillLast) { card.AutoSize = true; card.AutoSizeMode = AutoSizeMode.GrowAndShrink; card.Dock = DockStyle.Top; }
        return card;
    }

    /// <summary>A details list whose columns share the width by percent (no horizontal scroll bar).</summary>
    public static FluentListView Table(params (string Name, int Share)[] columns)
    {
        var lv = new FluentListView { MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
        foreach (var (n, _) in columns) lv.Columns.Add(n, 100);
        lv.SmallImageList = new ImageList { ImageSize = new Size(1, 28) };
        void Fit()
        {
            int width = lv.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            if (width < 100) return;
            int used = 0;
            for (int i = 0; i < columns.Length; i++)
            {
                int w = i == columns.Length - 1 ? width - used : width * columns[i].Share / 100;
                lv.Columns[i].Width = Math.Max(30, w);
                used += w;
            }
        }
        lv.ClientSizeChanged += (_, _) => Fit();
        lv.HandleCreated += (_, _) => Fit();
        return lv;
    }

    public static ListViewItem Item(object? tag, params string?[] cells)
    {
        var item = new ListViewItem(cells.Length > 0 ? cells[0] ?? "" : "") { Tag = tag };
        foreach (var c in cells.Skip(1)) item.SubItems.Add(c ?? "");
        return item;
    }

    public static TextBox Box(int width = 160, string placeholder = "") =>
        new() { Width = width, PlaceholderText = placeholder, Margin = new Padding(3, 4, 3, 3) };

    /// <summary>A two-column grid of "label: value" pairs.</summary>
    public static TableLayoutPanel Pairs(out Func<string, Label> add)
    {
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 4) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        add = name =>
        {
            int row = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(new Label { Text = name, AutoSize = true, Tag = "secondary", Margin = new Padding(0, 3, 14, 3) }, 0, row);
            var value = new Label { Text = "-", AutoSize = true, Margin = new Padding(0, 3, 0, 3), MaximumSize = new Size(700, 0) };
            t.Controls.Add(value, 1, row);
            return value;
        };
        return t;
    }

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text); } catch (Exception) { /* clipboard held by another program */ }
    }
}

/// <summary>The left sidebar: one entry per page, the current one highlighted with an accent bar.</summary>
internal sealed class NavBar : Control
{
    private readonly List<Page> _pages = new();
    private readonly Dictionary<Page, string> _groups = new();   // group caption shown above the first page of a group
    private Page? _bottom;                                       // one page kept at the bottom of the bar (Settings)
    private int _hover = -1;
    private const int ItemHeight = 40, Top0 = 64, GroupHeight = 28;

    private readonly ToolTip _tip = new();
    private bool _compact;

    public Page? Current { get; private set; }
    public event Action<Page>? Selected;
    public string Footer { get; set; } = "";

    /// <summary>Icons only (narrow windows): more room for the pages.</summary>
    public bool Compact
    {
        get => _compact;
        set { if (_compact == value) return; _compact = value; Width = value ? 56 : 196; Invalidate(); }
    }

    public NavBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Left;
        Width = 196;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    /// <param name="group">Starts a group with this caption ("Devices"), shown above this page.</param>
    public void Add(Page p, string? group = null, bool bottom = false)
    {
        _pages.Add(p);
        if (bottom) _bottom = p;
        if (group != null) _groups[p] = group;
        Invalidate();
    }

    /// <summary>Where each page's entry is (group captions take room above their first page).</summary>
    private Rectangle Box(int i)
    {
        if (_pages[i] == _bottom) return new Rectangle(8, Height - ItemHeight - 8, Width - 16, ItemHeight - 4);
        int y = Top0;
        for (int k = 0; k <= i; k++)
        {
            if (_groups.ContainsKey(_pages[k])) y += Compact ? 10 : GroupHeight;
            if (k < i) y += ItemHeight;
        }
        return new Rectangle(8, y, Width - 16, ItemHeight - 4);
    }

    public void Select(Page p)
    {
        Current = p;
        Invalidate();
        Selected?.Invoke(p);
    }

    private int IndexAt(Point pt)
    {
        for (int i = 0; i < _pages.Count; i++) if (Box(i).Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = IndexAt(e.Location);
        if (i != _hover)
        {
            _hover = i;
            Invalidate();
            _tip.SetToolTip(this, Compact && i >= 0 ? _pages[i].NavTitle : "");
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { int i = IndexAt(e.Location); if (i >= 0) Select(_pages[i]); base.OnMouseClick(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int i = Current == null ? -1 : _pages.IndexOf(Current);
        if (e.KeyCode == Keys.Down && i < _pages.Count - 1) Select(_pages[i + 1]);
        if (e.KeyCode == Keys.Up && i > 0) Select(_pages[i - 1]);
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Nav);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!Compact) TextRenderer.DrawText(g, "Camera Finder", Theme.Subtitle, new Rectangle(18, 18, Width - 24, 28), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        for (int i = 0; i < _pages.Count; i++)
        {
            var p = _pages[i];
            var r = Box(i);
            if (_groups.TryGetValue(p, out var caption))
            {
                if (Compact)
                    using (var line = new Pen(Theme.CardBorder)) g.DrawLine(line, 14, r.Top - 6, Width - 14, r.Top - 6);
                else
                    TextRenderer.DrawText(g, caption.ToUpperInvariant(), Theme.Body, new Rectangle(22, r.Top - GroupHeight + 4, Width - 30, GroupHeight - 4),
                        Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Bottom);
            }
            bool sel = p == Current;
            if (sel || i == _hover)
            {
                using var path = Theme.RoundedRect(r, 6);
                using var b = new SolidBrush(sel ? Theme.SelectedRow : Theme.ControlHover);
                g.FillPath(b, path);
            }
            if (sel)
            {
                using var bar = new SolidBrush(Theme.Accent);
                g.FillRectangle(bar, r.Left, r.Top + 9, 3, r.Height - 18);
            }
            int x = Compact ? r.Left + (r.Width - 22) / 2 : r.Left + 14;
            if (Compact)
            {
                TextRenderer.DrawText(g, Theme.Icons != null ? p.Glyph : p.NavTitle[..1], Theme.Icons ?? Theme.BodyStrong, new Rectangle(x, r.Top, 22, r.Height),
                    sel ? Theme.Accent : Theme.TextSecondary, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                continue;
            }
            if (Theme.Icons != null)
            {
                TextRenderer.DrawText(g, p.Glyph, Theme.Icons, new Rectangle(x, r.Top, 22, r.Height), sel ? Theme.Accent : Theme.TextSecondary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                x += 30;
            }
            TextRenderer.DrawText(g, p.NavTitle, sel ? Theme.BodyStrong : Theme.Body, new Rectangle(x, r.Top, r.Right - x, r.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
        if (Footer.Length > 0 && !Compact)
            TextRenderer.DrawText(g, Footer, Theme.Body, new Rectangle(14, Height - 64 - (_bottom != null ? ItemHeight : 0), Width - 22, 56), Theme.TextSecondary,
                TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Bottom);
    }
}
