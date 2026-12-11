using System.Drawing.Drawing2D;

namespace CameraFinder.App;

/// <summary>
/// The left sidebar from the design: the app's mark, three groups (Discover, Act, Records) of entries with line icons
/// and count badges, and at the bottom the current site's card, the network adapter and the version with Help.
/// Several entries can open the same page (Devices, Cameras, Recorders and Problems are views of Device Manager).
/// </summary>
internal sealed class Sidebar : Control
{
    public sealed class Item
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public required string Icon { get; init; }
        public required string Group { get; init; }
        public required Page Page { get; init; }
        public string? Badge { get; set; }
        public Theme.Tone? BadgeTone { get; set; }
    }

    private readonly List<Item> _items = new();
    /// <summary>Pages with no entry of their own (opened from elsewhere): selecting one leaves no entry highlighted.</summary>
    private readonly List<Item> _hidden = new();
    private IEnumerable<Item> All => _items.Concat(_hidden);
    private readonly ToolTip _tip = new();
    private int _hover = -1;
    private bool _hoverSite, _hoverHelp, _compact;
    private const int ItemH = 34, ItemGap = 2, Top0 = 66, GroupH = 30, Pad = 12;
    private Rectangle _siteBox, _helpBox;

    public string? CurrentId { get; private set; }
    public Page? Current => All.FirstOrDefault(i => i.Id == CurrentId)?.Page;
    /// <summary>An entry was chosen (by click, keyboard or <see cref="Select(string)"/>).</summary>
    public event Action<Item>? ItemSelected;
    public event Action? SiteClicked;
    public event Action? HelpClicked;

    // The bottom of the bar.
    public string SiteName { get; set; } = "No site picked";
    public string SiteDetail { get; set; } = "Scan to recognize the site";
    public string? SiteState { get; set; }
    public bool SiteRecognized { get; set; }
    public string AdapterText { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Isolated mode and the like: a short line above the site card, or empty.</summary>
    public string Footer { get; set; } = "";

    public bool Compact
    {
        get => _compact;
        set { if (_compact == value) return; _compact = value; Width = value ? 60 : 232; Invalidate(); }
    }

    public Sidebar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Left;
        Width = 232;
        TabStop = true;
    }

    public Item Add(string id, string label, string icon, string group, Page page)
    {
        var item = new Item { Id = id, Label = label, Icon = icon, Group = group, Page = page };
        _items.Add(item);
        Invalidate();
        return item;
    }

    /// <summary>A page reached from elsewhere (a link, a menu), with no entry in the sidebar.</summary>
    public void AddHidden(string id, Page page) => _hidden.Add(new Item { Id = id, Label = id, Icon = "", Group = "", Page = page });

    public void SetBadge(string id, string? badge, Theme.Tone? tone = null)
    {
        var item = All.FirstOrDefault(i => i.Id == id);
        if (item == null || item.Badge == badge && item.BadgeTone == tone) return;
        item.Badge = badge;
        item.BadgeTone = tone;
        Invalidate();
    }

    public void Select(string id)
    {
        var item = All.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        CurrentId = id;
        Invalidate();
        ItemSelected?.Invoke(item);
    }

    /// <summary>Marks an entry as current without raising <see cref="ItemSelected"/> (the page is already shown).</summary>
    public void MarkCurrent(string id)
    {
        if (CurrentId == id) return;
        CurrentId = id;
        Invalidate();
    }

    /// <summary>Selects the first entry that opens this page.</summary>
    public void Select(Page p)
    {
        if (All.FirstOrDefault(i => i.Page == p) is { } item) Select(item.Id);
    }

    private Rectangle Box(int i)
    {
        int y = Top0;
        string? group = null;
        for (int k = 0; k <= i; k++)
        {
            if (_items[k].Group != group) { y += Compact ? 12 : GroupH; group = _items[k].Group; }
            if (k < i) y += ItemH + ItemGap;
        }
        return new Rectangle(Pad, y, Width - 2 * Pad, ItemH);
    }

    private int IndexAt(Point pt)
    {
        for (int i = 0; i < _items.Count; i++) if (Box(i).Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = IndexAt(e.Location);
        bool site = _siteBox.Contains(e.Location), help = _helpBox.Contains(e.Location);
        if (i != _hover || site != _hoverSite || help != _hoverHelp)
        {
            _hover = i;
            _hoverSite = site;
            _hoverHelp = help;
            Cursor = i >= 0 || site || help ? Cursors.Hand : Cursors.Default;
            Invalidate();
            _tip.SetToolTip(this, Compact && i >= 0 ? _items[i].Label : site ? "Customer sites" : "");
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; _hoverSite = _hoverHelp = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = IndexAt(e.Location);
        if (i >= 0) Select(_items[i].Id);
        else if (_siteBox.Contains(e.Location)) SiteClicked?.Invoke();
        else if (_helpBox.Contains(e.Location)) HelpClicked?.Invoke();
        base.OnMouseClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int i = _items.FindIndex(x => x.Id == CurrentId);
        if (e.KeyCode == Keys.Down && i < _items.Count - 1) Select(_items[i + 1].Id);
        if (e.KeyCode == Keys.Up && i > 0) Select(_items[i - 1].Id);
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Nav);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var line = Theme.Dark ? Color.FromArgb(0x23, 0x2C, 0x38) : Theme.CardBorder;
        using (var border = new Pen(line)) g.DrawLine(border, Width - 1, 0, Width - 1, Height);

        // The mark: a blue tile with the search icon, then the name.
        var tile = new RectangleF(Compact ? 14 : 18, 16, 32, 32);
        using (var path = Theme.RoundedRect(tile, 8))
        using (var blue = new SolidBrush(Color.FromArgb(0x39, 0x94, 0xF7))) g.FillPath(blue, path);
        SvgIcon.Draw(g, "search", RectangleF.Inflate(tile, -7, -7), Color.White, 2.2f);
        if (!Compact)
        {
            TextRenderer.DrawText(g, "Camera Finder", Theme.Subtitle, new Rectangle(60, 14, Width - 66, 20), Theme.Text, TextFormatFlags.Left | TextFormatFlags.Top);
            TextRenderer.DrawText(g, "Field Edition", Theme.Small, new Rectangle(60, 33, Width - 66, 18), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Top);
        }

        Color idle = Theme.Dark ? Color.FromArgb(0xB4, 0xC0, 0xCE) : Theme.TextSecondary;
        Color iconIdle = Theme.Dark ? Color.FromArgb(0x87, 0x96, 0xA9) : Theme.Muted;
        Color iconOn = Theme.Dark ? Color.FromArgb(0x7D, 0xB8, 0xFB) : Theme.Accent;
        Color selBack = Theme.Blend(Theme.Nav, Color.FromArgb(0x39, 0x94, 0xF7), Theme.Dark ? 0.17 : 0.12);
        Color hoverBack = Theme.Dark ? Color.FromArgb(0x1D, 0x25, 0x31) : Theme.Blend(Theme.Nav, Color.Black, 0.04);
        string? group = null;
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var r = Box(i);
            if (item.Group != group)
            {
                group = item.Group;
                if (Compact)
                    using (var sep = new Pen(Theme.CardBorder)) g.DrawLine(sep, 16, r.Top - 7, Width - 16, r.Top - 7);
                else
                    TextRenderer.DrawText(g, group.ToUpperInvariant(), Theme.Caption, new Rectangle(r.Left + 10, r.Top - GroupH + 8, r.Width, GroupH - 10),
                        Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Bottom);
            }
            bool on = item.Id == CurrentId;
            if (on || i == _hover)
            {
                using var path = Theme.RoundedRect(r, 7);
                using var b = new SolidBrush(on ? selBack : hoverBack);
                g.FillPath(b, path);
            }
            var iconBox = Compact ? new RectangleF(r.Left + (r.Width - 18) / 2f, r.Top + 8, 18, 18) : new RectangleF(r.Left + 10, r.Top + 8, 18, 18);
            SvgIcon.Draw(g, item.Icon, iconBox, on ? iconOn : iconIdle, 1.7f);
            if (Compact)
            {
                if (item.Badge != null && item.BadgeTone is Theme.Tone.Crit or Theme.Tone.Warn)
                    using (var dot = new SolidBrush(Theme.ToneDot(item.BadgeTone.Value))) g.FillEllipse(dot, r.Right - 14, r.Top + 6, 7, 7);
                continue;
            }
            int right = r.Right - 8;
            if (item.Badge is { Length: > 0 } badge)
            {
                var tone = item.BadgeTone;
                var (back, fore) = tone is Theme.Tone.Crit or Theme.Tone.Warn ? Theme.ToneColors(tone.Value)
                    : (Theme.Dark ? Color.FromArgb(0x25, 0x30, 0x42) : Theme.Blend(Theme.Nav, Color.Black, 0.07), idle);
                int bw = TextRenderer.MeasureText(g, badge, Theme.ChipFont, Size.Empty, TextFormatFlags.NoPadding).Width + 14;
                var br = new RectangleF(right - bw, r.Top + (r.Height - 18) / 2f, bw, 18);
                using (var path = Theme.RoundedRect(br, 9))
                using (var b = new SolidBrush(back)) g.FillPath(b, path);
                TextRenderer.DrawText(g, badge, Theme.ChipFont, Rectangle.Round(br), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                right -= bw + 6;
            }
            TextRenderer.DrawText(g, item.Label, on ? Theme.BodyStrong : Theme.Body, new Rectangle(r.Left + 39, r.Top, right - r.Left - 39, r.Height),
                on ? Theme.Text : idle, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // Bottom: the current site, the adapter, the version and Help.
        if (Compact) { _siteBox = new Rectangle(Pad, Height - 54, Width - 2 * Pad, 40); DrawCompactSite(g); return; }
        int bottom = Height - 14;
        _helpBox = Rectangle.Empty;
        var helpText = "Help · F1";
        int helpW = TextRenderer.MeasureText(g, helpText, Theme.Small).Width + 20;
        _helpBox = new Rectangle(Width - Pad - helpW, bottom - 20, helpW, 20);
        TextRenderer.DrawText(g, Version, Theme.Small, new Rectangle(Pad + 10, bottom - 20, Width - 2 * Pad - helpW, 20), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        SvgIcon.Draw(g, "help", new RectangleF(_helpBox.Left, _helpBox.Top + 3, 14, 14), Theme.Link, 1.6f);
        TextRenderer.DrawText(g, helpText, _hoverHelp ? Theme.BodyStrong : Theme.Small, new Rectangle(_helpBox.Left + 18, _helpBox.Top, helpW - 18, 20), Theme.Link,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        bottom -= 26;
        if (AdapterText.Length > 0)
        {
            SvgIcon.Draw(g, "ethernet", new RectangleF(Pad + 10, bottom - 18, 16, 16), Theme.Good, 1.6f);
            TextRenderer.DrawText(g, AdapterText, Theme.Small, new Rectangle(Pad + 32, bottom - 20, Width - 2 * Pad - 32, 20), idle,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            bottom -= 28;
        }
        int cardH = 94;
        _siteBox = new Rectangle(Pad, bottom - cardH, Width - 2 * Pad, cardH);
        // Not enough room under the entries (a short window): leave the site card out; the top bar shows the site.
        if (_items.Count > 0 && _siteBox.Top < Box(_items.Count - 1).Bottom + 8) { _siteBox = Rectangle.Empty; return; }
        using (var path = Theme.RoundedRect(_siteBox, 9))
        {
            using var b = new SolidBrush(_hoverSite ? hoverBack : Theme.Dark ? Color.FromArgb(0x1D, 0x25, 0x31) : Theme.Card);
            g.FillPath(b, path);
            using var p = new Pen(Theme.CardBorder);
            g.DrawPath(p, path);
        }
        int x = _siteBox.Left + 12, y = _siteBox.Top + 10, w = _siteBox.Width - 24;
        TextRenderer.DrawText(g, "CURRENT SITE", Theme.Caption, new Rectangle(x, y, w, 16), Theme.Muted, TextFormatFlags.Left);
        TextRenderer.DrawText(g, SiteName, Theme.BodyStrong, new Rectangle(x, y + 18, w, 20), Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, SiteDetail, Theme.Small, new Rectangle(x, y + 39, w, 18), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (SiteState is { Length: > 0 } state)
        {
            var dot = SiteRecognized ? Theme.ToneDot(Theme.Tone.Ok) : Theme.Muted;
            using (var d = new SolidBrush(dot)) g.FillEllipse(d, x, y + 63, 7, 7);
            TextRenderer.DrawText(g, state, Theme.ChipFont, new Rectangle(x + 12, y + 58, w - 12, 18), SiteRecognized ? Theme.Good : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        if (Footer.Length > 0)
            TextRenderer.DrawText(g, Footer, Theme.Small, new Rectangle(Pad + 10, _siteBox.Top - 40, Width - 2 * Pad - 10, 36), Theme.Link,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.WordBreak);
    }

    private void DrawCompactSite(Graphics g)
    {
        SvgIcon.Draw(g, "building", new RectangleF(_siteBox.Left + (_siteBox.Width - 20) / 2f, _siteBox.Top + 8, 20, 20),
            SiteRecognized ? Theme.Good : Theme.Muted, 1.7f);
    }
}
