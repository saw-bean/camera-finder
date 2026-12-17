using System.Drawing.Drawing2D;

namespace CameraFinder.App;

/// <summary>
/// The top bar from the design: the site switcher, the network adapter and the laptop's address, search (Ctrl+F),
/// the Safe Mode badge, Scan network (F5), the problems bell and the technician's initials.
/// </summary>
internal sealed class TopBar : Panel
{
    private readonly TableLayoutPanel _row = new() { Dock = DockStyle.Fill, ColumnCount = 10, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
    private readonly SiteButton _site = new();
    private readonly Chip _adapter = new() { Dot = true };
    private readonly Chip _ip = new() { MonoFont = true };
    private readonly SearchBox _search = new();
    private readonly Chip _safe = new() { Tone = Theme.Tone.Ok, Icon = "shield", Pill = true, Visible = false, Cursor = Cursors.Hand };
    private readonly Chip _demo = new() { Tone = Theme.Tone.Demo, Pill = true, Visible = false, Text = "DEMO" };
    private readonly BellButton _bell = new();
    private readonly AvatarButton _avatar = new();

    public FluentButton Scan { get; } = new() { Text = "Scan network", Primary = true, Icon = "refresh", Hint = "F5", MinimumSize = new Size(150, 34), Margin = new Padding(8, 0, 4, 0) };
    public TextBox SearchText => _search.Box;
    public event Action<Control>? SiteClicked;
    public event Action? AdapterClicked;
    public event Action? SafeClicked;
    public event Action? BellClicked;
    public event Action<Control>? AvatarClicked;

    public TopBar()
    {
        Dock = DockStyle.Top;
        Height = 60;
        Padding = new Padding(22, 12, 20, 12);
        _row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // site
        _row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 21));   // separator
        _row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // adapter
        _row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // ip
        _row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // space
        for (int i = 0; i < 5; i++) _row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var sep = new Separator { Dock = DockStyle.Fill };
        _adapter.Margin = new Padding(0, 3, 8, 3);
        _ip.Margin = new Padding(0, 3, 8, 3);
        _search.Margin = new Padding(8, 0, 8, 0);
        _safe.Margin = new Padding(0, 2, 4, 2);
        _demo.Margin = new Padding(0, 4, 4, 4);
        _row.Controls.Add(_site, 0, 0);
        _row.Controls.Add(sep, 1, 0);
        _row.Controls.Add(_adapter, 2, 0);
        _row.Controls.Add(_ip, 3, 0);
        _row.Controls.Add(_search, 5, 0);
        var badges = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        badges.Controls.AddRange(new Control[] { _demo, _safe });
        _row.Controls.Add(badges, 6, 0);
        _row.Controls.Add(Scan, 7, 0);
        _row.Controls.Add(_bell, 8, 0);
        _row.Controls.Add(_avatar, 9, 0);
        Controls.Add(_row);
        _site.Click += (_, _) => SiteClicked?.Invoke(_site);
        _adapter.Click += (_, _) => AdapterClicked?.Invoke();
        _adapter.Cursor = Cursors.Hand;
        _safe.Click += (_, _) => SafeClicked?.Invoke();
        _bell.Click += (_, _) => BellClicked?.Invoke();
        _avatar.Click += (_, _) => AvatarClicked?.Invoke(_avatar);
        var tips = new ToolTip();
        tips.SetToolTip(_adapter, "The network adapter Camera Finder scans on (click to change, and for the other scan options)");
        tips.SetToolTip(_ip, "This laptop's address on that adapter");
        tips.SetToolTip(_safe, "Safe Mode: Camera Finder only listens and asks. It changes nothing on the network or on devices.");
        tips.SetToolTip(_bell, "Devices with a problem or that need attention");
    }

    public void SetSite(string name, string? detail) { _site.SiteName = name; _site.Detail = detail; _site.Fit(); }
    /// <param name="wifi">On Wi-Fi: an amber dot, since measurements then include the Wi-Fi's own delays.</param>
    public void SetAdapter(string text, bool up, bool wifi = false)
    {
        _adapter.Text = wifi ? text + " · Wi-Fi: plug in for true numbers" : text;
        _adapter.DotTone = !up ? Theme.Tone.Unk : wifi ? Theme.Tone.Warn : Theme.Tone.Ok;
        _adapter.Fit();
    }
    public void SetAddress(string? text) { _ip.Text = text ?? ""; _ip.Visible = !string.IsNullOrEmpty(text); _ip.Fit(); }
    public void SetSafeMode(bool on) { _safe.Text = "Safe Mode · Read-only"; _safe.Visible = on; _safe.Fit(); }
    public void SetDemo(bool on) { _demo.Visible = on; _demo.Fit(); }
    public void SetProblems(int n) { _bell.Count = n; _bell.Invalidate(); }
    public void SetInitials(string initials) { _avatar.Initials = initials; _avatar.Invalidate(); }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.TopBar);
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x23, 0x2C, 0x38) : Theme.CardBorder);
        e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }

    public void ApplyTheme()
    {
        BackColor = Theme.TopBar;
        foreach (Control c in _row.Controls) { c.BackColor = Theme.TopBar; c.Invalidate(); }
        _row.BackColor = Theme.TopBar;
        _search.ApplyTheme();
        Invalidate(true);
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>The thin vertical line between the site and the chips.</summary>
    private sealed class Separator : Control
    {
        public Separator() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.TopBar);
            using var p = new Pen(Theme.CardBorder);
            e.Graphics.DrawLine(p, Width / 2, (Height - 22) / 2, Width / 2, (Height + 22) / 2);
        }
    }

    /// <summary>The site switcher: building icon, site name, "/ detail", chevron.</summary>
    private sealed class SiteButton : Control
    {
        public string SiteName { get; set; } = "No site";
        public string? Detail { get; set; }
        private bool _hover;

        public SiteButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Height = 36;
            Margin = new Padding(0, 0, 4, 0);
            Fit();
        }

        public void Fit()
        {
            int w = 10 + 26 + TextRenderer.MeasureText(SiteName, Theme.BodyStrong).Width
                    + (Detail is { Length: > 0 } d ? TextRenderer.MeasureText(" / " + d, Theme.Body).Width : 0) + 26;
            Width = Math.Min(460, w);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.TopBar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hover)
            {
                using var path = Theme.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 7);
                using var b = new SolidBrush(Theme.ControlHover);
                g.FillPath(b, path);
            }
            SvgIcon.Draw(g, "building", new RectangleF(10, (Height - 18) / 2f, 18, 18), Theme.Link, 1.7f);
            int x = 36;
            int nameW = TextRenderer.MeasureText(g, SiteName, Theme.BodyStrong).Width;
            TextRenderer.DrawText(g, SiteName, Theme.BodyStrong, new Rectangle(x, 0, Math.Min(nameW, Width - x - 24), Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            x += nameW;
            if (Detail is { Length: > 0 } d && x < Width - 30)
                TextRenderer.DrawText(g, " / " + d, Theme.Body, new Rectangle(x, 0, Width - x - 24, Height), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            SvgIcon.Draw(g, "chevron", new RectangleF(Width - 22, (Height - 14) / 2f, 14, 14), Theme.TextSecondary, 1.8f);
        }
    }

    /// <summary>The search box: icon, text box, "Ctrl F".</summary>
    private sealed class SearchBox : Panel
    {
        public TextBox Box { get; } = new() { BorderStyle = BorderStyle.None, PlaceholderText = "Search name, IP, MAC, model…" };

        public SearchBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(300, 34);
            Controls.Add(Box);
            Resize += (_, _) => Arrange();
            Click += (_, _) => Box.Focus();
            Arrange();
        }

        private void Arrange()
        {
            int hint = 46;
            Box.Location = new Point(32, (Height - Box.Height) / 2);
            Box.Width = Width - 32 - hint;
        }

        public void ApplyTheme()
        {
            Box.BackColor = Theme.Card;
            Box.ForeColor = Theme.Text;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.TopBar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 7))
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Box.Focused ? Theme.Accent : Theme.CardBorder);
                g.DrawPath(p, path);
            }
            SvgIcon.Draw(g, "search", new RectangleF(10, (Height - 16) / 2f, 16, 16), Theme.TextSecondary, 1.8f);
            var hint = new RectangleF(Width - 42, (Height - 18) / 2f, 34, 18);
            using (var hp = Theme.RoundedRect(hint, 4))
            using (var pen = new Pen(Theme.ControlBorder)) g.DrawPath(pen, hp);
            TextRenderer.DrawText(g, "Ctrl F", Theme.Caption, Rectangle.Round(hint), Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            e.Control!.GotFocus += (_, _) => Invalidate();
            e.Control.LostFocus += (_, _) => Invalidate();
        }
    }

    /// <summary>The bell, with a red count of the devices that need attention.</summary>
    private sealed class BellButton : Control
    {
        public int Count { get; set; }
        private bool _hover;

        public BellButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(36, 36);
            Cursor = Cursors.Hand;
            Margin = new Padding(4, 0, 2, 0);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.TopBar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hover)
            {
                using var path = Theme.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 7);
                using var b = new SolidBrush(Theme.ControlHover);
                g.FillPath(b, path);
            }
            SvgIcon.Draw(g, "bell", new RectangleF(9, 9, 18, 18), Theme.Dark ? Color.FromArgb(0xC9, 0xD3, 0xDF) : Theme.TextSecondary, 1.7f);
            if (Count <= 0) return;
            string n = Count > 99 ? "99+" : Count.ToString();
            int w = Math.Max(16, TextRenderer.MeasureText(n, Theme.Caption).Width + 6);
            var r = new RectangleF(Width - w - 2, 3, w, 16);
            using (var path = Theme.RoundedRect(r, 8))
            using (var b = new SolidBrush(Color.FromArgb(0xC8, 0x3A, 0x3A))) g.FillPath(b, path);
            TextRenderer.DrawText(g, n, Theme.Caption, Rectangle.Round(r), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>The technician's initials in a circle, with a chevron (menu).</summary>
    private sealed class AvatarButton : Control
    {
        public string Initials { get; set; } = "";

        public AvatarButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(54, 36);
            Cursor = Cursors.Hand;
            Margin = new Padding(2, 0, 0, 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.TopBar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var circle = new RectangleF(4, 4, 28, 28);
            using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x2B, 0x4C, 0x74) : Color.FromArgb(0xD6, 0xE8, 0xFF))) g.FillEllipse(b, circle);
            if (Initials.Length > 0)
                TextRenderer.DrawText(g, Initials, Theme.ChipFont, Rectangle.Round(circle), Theme.Dark ? Color.FromArgb(0xD6, 0xE8, 0xFF) : Color.FromArgb(0x1A, 0x60, 0xB8),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            else SvgIcon.Draw(g, "settings", RectangleF.Inflate(circle, -6, -6), Theme.Dark ? Color.FromArgb(0xD6, 0xE8, 0xFF) : Theme.Accent, 1.6f);
            SvgIcon.Draw(g, "chevron", new RectangleF(37, 11, 14, 14), Theme.TextSecondary, 1.8f);
        }
    }
}

/// <summary>
/// A small rounded label from the design: a chip ("Ethernet 2 · 1 Gbps", "192.168.10.57 / 24") with an optional dot, or
/// a tinted pill ("Safe Mode · Read-only") with an optional icon.
/// </summary>
internal sealed class Chip : Control
{
    public bool Dot { get; set; }
    public Theme.Tone DotTone { get; set; } = Theme.Tone.Ok;
    public bool MonoFont { get; set; }
    /// <summary>A tinted pill in the tone's colours (instead of a bordered chip).</summary>
    public bool Pill { get; set; }
    public Theme.Tone Tone { get; set; } = Theme.Tone.Unk;
    public string? Icon { get; set; }

    public Chip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 28;
    }

    private Font TextFont => MonoFont ? Theme.Mono : Pill ? Theme.ChipFont : Theme.Small;

    public void Fit()
    {
        int w = TextRenderer.MeasureText(Text, TextFont).Width + 16 + (Dot ? 14 : 0) + (Icon != null ? 20 : 0);
        Width = w;
        if (Pill) Height = 30;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.TopBar);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color fore;
        using (var path = Theme.RoundedRect(r, Pill ? Height / 2f : 6))
        {
            if (Pill)
            {
                var (back, f) = Theme.ToneColors(Tone);
                using var b = new SolidBrush(back);
                g.FillPath(b, path);
                fore = f;
            }
            else
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Theme.CardBorder);
                g.DrawPath(p, path);
                fore = Theme.Dark ? Color.FromArgb(0xC9, 0xD3, 0xDF) : Theme.TextSecondary;
            }
        }
        int x = 8;
        if (Dot)
        {
            using var d = new SolidBrush(Theme.ToneDot(DotTone));
            g.FillEllipse(d, x + 1, (Height - 7) / 2f, 7, 7);
            x += 14;
        }
        if (Icon != null)
        {
            SvgIcon.Draw(g, Icon, new RectangleF(x, (Height - 14) / 2f, 14, 14), fore, 1.8f);
            x += 20;
        }
        TextRenderer.DrawText(g, Text, TextFont, new Rectangle(x, 0, Width - x - 4, Height), fore,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}
