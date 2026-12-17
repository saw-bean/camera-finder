using System.Drawing.Drawing2D;
using CameraFinder.Core.Health;
using NetFinding = CameraFinder.Core.Diagnostics.Finding;
using NetSeverity = CameraFinder.Core.Diagnostics.Severity;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>One device as the Dashboard shows it.</summary>
internal sealed record DashDevice(Device Device, string Name, string Type, string? Maker, StatusSummary? Status, bool Online);

/// <summary>Everything the Dashboard shows, gathered by the main window.</summary>
internal sealed record DashboardData
{
    public string SiteName { get; init; } = "This network";
    public string? Subnet { get; init; }
    public DateTime? LastScan { get; init; }
    public TimeSpan? ScanTook { get; init; }
    public bool Scanning { get; init; }
    public int ScanPercent { get; init; }
    public string? ScanPhase { get; init; }
    public int Addresses { get; init; }
    public IReadOnlyList<DashDevice> Devices { get; init; } = Array.Empty<DashDevice>();
    /// <summary>The line under "Total devices" ("3 not saved for this site"), or null.</summary>
    public string? TotalNote { get; init; }
    /// <summary>Demo Mode exists in this build (--demo); otherwise its switch is hidden.</summary>
    public bool DemoAvailable { get; init; }
    public IReadOnlyList<NetFinding> NetworkFindings { get; init; } = Array.Empty<NetFinding>();
    public int SecurityAttention { get; init; }
    public int SecurityInfo { get; init; }
    public bool SafeMode { get; init; }
    public bool Demo { get; init; }
}

/// <summary>
/// Dashboard ("Network overview"): the scan and its four discovery stages, six numbers that matter, what was found,
/// the network's health, the latest problems and the devices found most recently.
/// </summary>
internal sealed class DashboardPage : Page
{
    private readonly Func<DashboardData> _data;
    private readonly TableLayoutPanel _grid = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
    private readonly ScanCard _scan;
    private readonly StatTile[] _tiles = Enumerable.Range(0, 6).Select(_ => new StatTile()).ToArray();
    private readonly DiscoveryCard _discovery = new();
    private readonly HealthCard _health = new();
    private readonly ProblemsCard _problems = new();
    private readonly FluentListView _recent = Ui.Table(("Device", 24), ("IP address", 15), ("Manufacturer", 18), ("Type", 14), ("Status", 18), ("Found", 11));
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private DashboardData _last = new();

    public override string Title => "Dashboard";
    public override string HeaderTitle => "Network overview";
    public override string NavTitle => "Dashboard";
    public override string Subtitle
    {
        get
        {
            var d = _last;
            var parts = new List<string> { d.SiteName };
            if (d.Subnet != null) parts.Add(d.Subnet);
            parts.Add(d.LastScan is { } t ? $"Last scan {(t.Date == DateTime.Today ? "today" : t.ToString("yyyy-MM-dd"))} at {t:HH:mm} ({Ago(t)})" : "Not scanned yet");
            return string.Join(" · ", parts);
        }
    }
    public override string Glyph => "dashboard";

    public event Action? ScanRequested;
    public event Action? AddByIpRequested;
    public event Action<bool>? SafeModeChanged;
    public event Action<bool>? DemoChanged;
    public event Action<Device>? DeviceClicked;
    /// <summary>"Problems", "Cameras", "Devices", "Security", "Network", "Unknown": a tile or link was clicked.</summary>
    public event Action<string>? Navigate;
    public event Action? ReportRequested;

    public DashboardPage(Func<DashboardData> data)
    {
        _data = data;
        var all = Ui.Btn("View all devices");
        all.Click += (_, _) => Navigate?.Invoke("Devices");
        var report = Ui.Btn("Generate report");
        report.Click += (_, _) => ReportRequested?.Invoke();
        Buttons.AddRange(new Control[] { all, report });

        _scan = new ScanCard();
        _scan.Scan.Click += (_, _) => ScanRequested?.Invoke();
        _scan.AddIp.Click += (_, _) => AddByIpRequested?.Invoke();
        _scan.Safe.CheckedChanged += (_, _) => { if (!_filling) SafeModeChanged?.Invoke(_scan.Safe.Checked); };
        _scan.Demo.CheckedChanged += (_, _) => { if (!_filling) DemoChanged?.Invoke(_scan.Demo.Checked); };

        var tiles = Row(6, _tiles);
        string[] targets = { "Devices", "Cameras", "Recorders", "Problems", "Security", "Unknown" };
        for (int i = 0; i < _tiles.Length; i++) { string t = targets[i]; _tiles[i].Click += (_, _) => Navigate?.Invoke(t); }

        _health.LinkClicked += () => Navigate?.Invoke("Network");
        _problems.LinkClicked += () => Navigate?.Invoke("Problems");
        _problems.DeviceClicked += d => DeviceClicked?.Invoke(d);

        _recent.Height = 260;
        _recent.MonoColumns = new HashSet<int> { 1 };
        _recent.StrongColumns = new HashSet<int> { 0 };
        _recent.MutedColumns = new HashSet<int> { 5 };
        _recent.ChipColumn = 4;
        _recent.Chip = item => item.Tag is DashDevice dd ? StatusChip(dd) : null;
        _recent.EmptyText = "No devices yet. Press Start scan (F5).";
        _recent.DoubleClick += (_, _) => { if (_recent.SelectedItems.Count == 1 && _recent.SelectedItems[0].Tag is DashDevice dd) DeviceClicked?.Invoke(dd.Device); };
        _recent.MouseClick += (_, e) => { if (_recent.GetItemAt(e.X, e.Y)?.Tag is DashDevice dd) DeviceClicked?.Invoke(dd.Device); };
        var open = new LinkLabel { Text = "Open device list", AutoSize = true, Anchor = AnchorStyles.Right };
        open.LinkClicked += (_, _) => Navigate?.Invoke("Devices");
        var recentHead = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2 };
        recentHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        recentHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        recentHead.Controls.Add(new Label { Text = "Recently discovered devices", AutoSize = true, Font = Theme.BodyStrong, Margin = new Padding(4, 8, 0, 0) }, 0, 0);
        recentHead.Controls.Add(open, 1, 0);
        var recentCard = new FluentCard { Dock = DockStyle.Top, Height = 320, RowCount = 2, Padding = new Padding(14, 10, 14, 4) };
        recentCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        recentCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        recentHead.Dock = DockStyle.Fill;
        _recent.Dock = DockStyle.Fill;
        recentCard.Controls.Add(recentHead, 0, 0);
        recentCard.Controls.Add(_recent, 0, 1);

        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // Kept to what matters on site: the scan, six numbers, and the problems. The device list has the rest.
        var problemsRow = Row(1, _problems);
        problemsRow.Height = 330;
        foreach (var c in new Control[] { _scan, tiles, problemsRow })
        {
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(0, 0, 0, 16);
            _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _grid.Controls.Add(c);
        }
        _scan.Height = 196;
        tiles.Height = 116;
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(_grid);
        scroll.Resize += (_, _) => _grid.Width = scroll.ClientSize.Width;
        Controls.Add(scroll);
        _timer.Tick += (_, _) => { if (Visible) Reload(); };
        VisibleChanged += (_, _) => { if (Visible) _timer.Start(); else _timer.Stop(); };
    }

    private static TableLayoutPanel Row(int n, params Control[] cs)
    {
        var t = new TableLayoutPanel { ColumnCount = n, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        for (int i = 0; i < n; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / n));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < cs.Length; i++)
        {
            cs[i].Dock = DockStyle.Fill;
            cs[i].Margin = new Padding(i == 0 ? 0 : 8, 0, i == cs.Length - 1 ? 0 : 8, 0);
            t.Controls.Add(cs[i], i, 0);
        }
        return t;
    }

    public override void Activated() => Reload();

    private bool _filling;

    public void Reload()
    {
        DashboardData d;
        try { d = _data(); } catch { return; }
        _last = d;
        _filling = true;
        _scan.Show(d);
        _filling = false;

        var devs = d.Devices;
        bool IsCam(DashDevice x) => x.Device.Kind == DeviceKind.Camera && x.Device.Category != DeviceCategory.Recorder;
        var cams = devs.Where(IsCam).ToList();
        var recs = devs.Where(x => x.Device.Category == DeviceCategory.Recorder).ToList();
        int crit = devs.Count(x => x.Status?.Level == StatusLevel.Problem || x.Device.ConflictingMacs.Count > 0);
        int warn = devs.Count(x => x.Status?.Level == StatusLevel.Attention && x.Device.ConflictingMacs.Count == 0);
        int unknown = devs.Count(x => x.Device.Category == DeviceCategory.Unknown);
        _tiles[0].Set("Total devices", devs.Count.ToString(), null, d.TotalNote ?? (devs.Count == 0 ? "Press Start scan" : ""), null);
        int camOff = cams.Count(x => !x.Online);
        _tiles[1].Set("Cameras online", cams.Count(x => x.Online).ToString(), $"/ {cams.Count}", camOff > 0 ? $"{camOff} offline or unstable" : cams.Count > 0 ? "All reachable" : "None found",
            camOff > 0 ? Theme.Tone.Warn : cams.Count > 0 ? Theme.Tone.Ok : null);
        int recOff = recs.Count(x => !x.Online);
        _tiles[2].Set("Recorders online", recs.Count(x => x.Online).ToString(), $"/ {recs.Count}", recOff > 0 ? $"{recOff} not reachable" : recs.Count > 0 ? "All reachable" : "None found",
            recOff > 0 ? Theme.Tone.Warn : recs.Count > 0 ? Theme.Tone.Ok : null);
        _tiles[3].Set("Devices with problems", (crit + warn).ToString(), null, crit + warn == 0 ? "None" : $"{crit} critical · {warn} warning{(warn == 1 ? "" : "s")}",
            crit > 0 ? Theme.Tone.Crit : warn > 0 ? Theme.Tone.Warn : Theme.Tone.Ok, highlight: crit > 0);
        _tiles[4].Set("Security warnings", (d.SecurityAttention + d.SecurityInfo).ToString(), null,
            d.SecurityAttention + d.SecurityInfo == 0 ? "None seen" : $"{d.SecurityAttention} to fix · {d.SecurityInfo} good to know",
            d.SecurityAttention > 0 ? Theme.Tone.Warn : null, numberTone: d.SecurityAttention > 0 ? Theme.Tone.Warn : null);
        _tiles[5].Set("Unknown devices", unknown.ToString(), null, unknown > 0 ? "Need identification" : "Every device identified", null);

        _discovery.Show(devs);
        _health.Show(devs, d.NetworkFindings);
        _problems.Show(devs);

        var recent = devs.OrderByDescending(x => x.Device.FirstSeen).Take(6).ToList();
        _recent.BeginUpdate();
        _recent.Items.Clear();
        foreach (var x in recent)
            _recent.Items.Add(Ui.Item(x, x.Name, x.Device.Ip.ToString(), x.Maker ?? "", x.Type, "", x.Device.FirstSeen.ToString("HH:mm")));
        _recent.EndUpdate();
        HeaderChanged();
    }

    /// <summary>The chip for a device's status in short words.</summary>
    internal static (string, Theme.Tone, bool)? StatusChip(DashDevice d)
    {
        if (d.Device.ConflictingMacs.Count > 0) return ("IP conflict", Theme.Tone.Crit, false);
        if (d.Status is not { } s) return d.Online ? ("Online", Theme.Tone.Ok, false) : ("Not checked", Theme.Tone.Unk, false);
        return (PlainStatus.Short(s), ToneOf(s.Level), false);
    }

    internal static Theme.Tone ToneOf(StatusLevel l) => l switch
    {
        StatusLevel.Problem => Theme.Tone.Crit,
        StatusLevel.Attention => Theme.Tone.Warn,
        StatusLevel.Good => Theme.Tone.Ok,
        StatusLevel.Checking => Theme.Tone.Info,
        _ => Theme.Tone.Unk,
    };

    private static string Ago(DateTime t)
    {
        var span = DateTime.Now - t;
        return span.TotalMinutes < 1 ? "just now" : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes} min ago" : span.TotalHours < 24 ? $"{(int)span.TotalHours} h ago" : $"{(int)span.TotalDays} d ago";
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>A card painted by hand: rounded background, a title and an optional link on the right.</summary>
    internal abstract class PaintCard : Control
    {
        public string CardTitle { get; set; } = "";
        public string? Link { get; set; }
        public event Action? LinkClicked;
        protected Rectangle LinkBox;
        protected bool Hovering;

        protected PaintCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseMove(MouseEventArgs e) { Cursor = LinkBox.Contains(e.Location) || HotAt(e.Location) ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        protected override void OnMouseEnter(EventArgs e) { Hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hovering = false; Invalidate(); base.OnMouseLeave(e); }
        protected virtual bool HotAt(Point p) => false;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (LinkBox.Contains(e.Location)) LinkClicked?.Invoke();
            base.OnMouseClick(e);
        }

        protected Color Border { get; set; } = Color.Empty;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Border.IsEmpty ? Theme.CardBorder : Border);
                g.DrawPath(p, path);
            }
            int top = 16;
            if (CardTitle.Length > 0)
            {
                TextRenderer.DrawText(g, CardTitle, Theme.BodyStrong, new Rectangle(18, top, Width - 36, 22), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                if (Link is { Length: > 0 } link)
                {
                    int w = TextRenderer.MeasureText(g, link, Theme.Body).Width;
                    LinkBox = new Rectangle(Width - 18 - w, top, w, 22);
                    TextRenderer.DrawText(g, link, Theme.Body, LinkBox, Theme.Link, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }
                top += 34;
            }
            PaintBody(g, new Rectangle(18, top, Width - 36, Height - top - 14));
        }

        protected abstract void PaintBody(Graphics g, Rectangle r);
    }

    /// <summary>One number: caption, value (and "/ total"), and a line under it.</summary>
    internal sealed class StatTile : PaintCard
    {
        private string _caption = "", _value = "", _sub = "";
        private string? _of;
        private Theme.Tone? _subTone, _numberTone;

        public StatTile() { Cursor = Cursors.Hand; }

        public void Set(string caption, string value, string? of, string sub, Theme.Tone? subTone, bool highlight = false, Theme.Tone? numberTone = null, Theme.Tone? border = null)
        {
            if (_caption == caption && _value == value && _of == of && _sub == sub && _subTone == subTone && _numberTone == (highlight ? Theme.Tone.Crit : numberTone) && border == null) return;
            _caption = caption; _value = value; _of = of; _sub = sub; _subTone = subTone;
            _numberTone = highlight ? Theme.Tone.Crit : numberTone;
            var edge = border ?? (highlight ? Theme.Tone.Crit : null);
            Border = edge is { } t ? Theme.Blend(Theme.CardBorder, Theme.ToneDot(t), 0.55) : Color.Empty;
            Invalidate();
        }

        protected override void PaintBody(Graphics g, Rectangle r)
        {
            if (Hovering) { using var p = new Pen(Theme.ControlBorder); g.DrawRectangle(p, 1, 1, Width - 3, Height - 3); }
            TextRenderer.DrawText(g, _caption.ToUpperInvariant(), Theme.Caption, new Rectangle(r.X, 2, r.Width, 32), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            var numColor = _numberTone is { } nt ? Theme.ToneColors(nt).Fore : Theme.Text;
            int w = TextRenderer.MeasureText(g, _value, Theme.Big).Width;
            TextRenderer.DrawText(g, _value, Theme.Big, new Rectangle(r.X - 4, 34, w + 4, 40), numColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            if (_of != null)
                TextRenderer.DrawText(g, _of, Theme.Subtitle, new Rectangle(r.X + w - 4, 42, r.Width - w, 30), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, _sub, Theme.Small, new Rectangle(r.X, 78, r.Width, 22), _subTone is { } t ? Theme.ToneColors(t).Fore : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private static readonly (string Name, Color Color)[] Categories =
    {
        ("Cameras", Color.FromArgb(0x39, 0x94, 0xF7)), ("Recorders (NVR/DVR)", Color.FromArgb(0xA7, 0x8B, 0xFA)),
        ("Network equipment", Color.FromArgb(0x2D, 0xB3, 0xC4)), ("Access control", Color.FromArgb(0xE9, 0xA2, 0x3B)),
        ("Other", Color.FromArgb(0x6B, 0x7A, 0x8C)), ("Unknown", Color.FromArgb(0x98, 0xA6, 0xB8)),
    };

    internal static int CategoryIndex(Device d) => d.Category switch
    {
        DeviceCategory.Recorder => 1,
        DeviceCategory.Switch or DeviceCategory.Router or DeviceCategory.AccessPoint => 2,
        DeviceCategory.AccessControl => 3,
        DeviceCategory.Unknown when d.Kind != DeviceKind.Camera => 5,
        _ when d.Kind == DeviceKind.Camera || d.Category == DeviceCategory.Camera => 0,
        _ => 4,
    };

    /// <summary>What was found: a stacked bar by kind, the counts, and the makers.</summary>
    private sealed class DiscoveryCard : PaintCard
    {
        private int[] _counts = new int[Categories.Length];
        private string _brands = "";

        public DiscoveryCard() { CardTitle = "Device discovery overview"; }

        public void Show(IReadOnlyList<DashDevice> devs)
        {
            var counts = new int[Categories.Length];
            foreach (var d in devs) counts[CategoryIndex(d.Device)]++;
            string brands = string.Join(" · ", devs.Where(d => !string.IsNullOrWhiteSpace(d.Maker) && !d.Maker!.StartsWith("(")).GroupBy(d => d.Maker!.Split(' ')[0])
                .OrderByDescending(g => g.Count()).Take(7).Select(g => $"{g.Key} {g.Count()}"));
            if (counts.SequenceEqual(_counts) && brands == _brands) return;
            _counts = counts;
            _brands = brands;
            Invalidate();
        }

        protected override void PaintBody(Graphics g, Rectangle r)
        {
            int total = _counts.Sum();
            var bar = new RectangleF(r.X, r.Y, r.Width, 10);
            using (var path = Theme.RoundedRect(bar, 5))
            using (var b = new SolidBrush(Theme.Tile)) g.FillPath(b, path);
            if (total > 0)
            {
                var old = g.Clip;
                using (var clipPath = Theme.RoundedRect(bar, 5)) g.SetClip(clipPath);
                float x = bar.X;
                for (int i = 0; i < _counts.Length; i++)
                {
                    float w = bar.Width * _counts[i] / total;
                    if (w <= 0) continue;
                    using var b = new SolidBrush(Categories[i].Color);
                    g.FillRectangle(b, x, bar.Y, Math.Max(1, w - 2), bar.Height);
                    x += w;
                }
                g.Clip = old;
            }
            int y = r.Y + 24;
            for (int i = 0; i < Categories.Length; i++)
            {
                if (i == 4 && _counts[4] == 0) continue;
                using (var b = new SolidBrush(Categories[i].Color)) g.FillEllipse(b, r.X, y + 7, 8, 8);
                TextRenderer.DrawText(g, Categories[i].Name, Theme.Body, new Rectangle(r.X + 18, y, r.Width - 120, 22), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                string pct = total == 0 ? "-" : $"{100.0 * _counts[i] / total:0}%";
                TextRenderer.DrawText(g, pct, Theme.Body, new Rectangle(r.Right - 100, y, 56, 22), Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, _counts[i].ToString(), Theme.BodyStrong, new Rectangle(r.Right - 40, y, 40, 22), Theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                y += 25;
            }
            if (_brands.Length > 0)
            {
                y += 14;
                TextRenderer.DrawText(g, "Brands: " + _brands, Theme.Small, new Rectangle(r.X, y, r.Width, r.Bottom - y), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.WordBreak);
            }
        }
    }

    /// <summary>
    /// Network health: a score out of 100 (the share of checked devices without problems; warnings count for half),
    /// the split by status, and the network checks (DHCP, gateway, conflicts, slow links).
    /// </summary>
    private sealed class HealthCard : PaintCard
    {
        private int _good, _warn, _crit;
        private List<NetFinding> _findings = new();

        public HealthCard() { CardTitle = "Network health"; Link = "Diagnostics"; }

        public void Show(IReadOnlyList<DashDevice> devs, IReadOnlyList<NetFinding> findings)
        {
            int good = devs.Count(d => d.Status?.Level == StatusLevel.Good && d.Device.ConflictingMacs.Count == 0);
            int warn = devs.Count(d => d.Status?.Level == StatusLevel.Attention && d.Device.ConflictingMacs.Count == 0);
            int crit = devs.Count(d => d.Status?.Level == StatusLevel.Problem || d.Device.ConflictingMacs.Count > 0);
            var f = findings.OrderByDescending(x => x.Severity).Take(5).ToList();
            if (good == _good && warn == _warn && crit == _crit && f.Select(x => x.Title).SequenceEqual(_findings.Select(x => x.Title))) return;
            (_good, _warn, _crit, _findings) = (good, warn, crit, f);
            Invalidate();
        }

        /// <summary>The score, or null before any device was checked.</summary>
        public static int? Score(int good, int warn, int crit) => good + warn + crit == 0 ? null : (int)Math.Round(100.0 * (good + 0.5 * warn) / (good + warn + crit));

        protected override void PaintBody(Graphics g, Rectangle r)
        {
            int? score = Score(_good, _warn, _crit);
            string s = score?.ToString() ?? "-";
            int w = TextRenderer.MeasureText(g, s, Theme.Big).Width;
            TextRenderer.DrawText(g, s, Theme.Big, new Rectangle(r.X - 4, r.Y - 2, w + 4, 40), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "/ 100", Theme.Body, new Rectangle(r.X + w + 2, r.Y + 6, 60, 30), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            int issues = _warn + _crit + _findings.Count(f => f.Severity is NetSeverity.Problem or NetSeverity.Warning);
            if (score is { } sc)
            {
                var tone = sc >= 90 ? Theme.Tone.Ok : sc >= 70 ? Theme.Tone.Warn : Theme.Tone.Crit;
                string label = (sc >= 90 ? "Good" : sc >= 70 ? "Fair" : "Poor") + (issues > 0 ? $" — {issues} issue{(issues == 1 ? "" : "s")} to fix" : "");
                int cw = TextRenderer.MeasureText(g, label, Theme.ChipFont).Width + 16;
                Theme.DrawChip(g, label, new Point(r.Right - cw, r.Y + 8), 22, tone);
            }
            int total = Math.Max(1, _good + _warn + _crit);
            var bar = new RectangleF(r.X, r.Y + 46, r.Width, 6);
            float x = bar.X;
            foreach (var (n, tone) in new[] { (_good, Theme.Tone.Ok), (_warn, Theme.Tone.Warn), (_crit, Theme.Tone.Crit) })
            {
                float bw = bar.Width * n / total;
                if (bw <= 0) continue;
                using var b = new SolidBrush(Theme.ToneDot(tone));
                g.FillRectangle(b, x, bar.Y, Math.Max(1, bw - 2), bar.Height);
                x += bw;
            }
            if (_good + _warn + _crit == 0) { using var b = new SolidBrush(Theme.Tile); g.FillRectangle(b, bar); }
            int lx = r.X, ly = r.Y + 60;
            foreach (var (n, tone, word) in new[] { (_good, Theme.Tone.Ok, "good"), (_warn, Theme.Tone.Warn, "warning"), (_crit, Theme.Tone.Crit, "critical") })
            {
                using (var b = new SolidBrush(Theme.ToneDot(tone))) g.FillEllipse(b, lx, ly + 7, 7, 7);
                string t = $"{n} {word}";
                TextRenderer.DrawText(g, t, Theme.Small, new Rectangle(lx + 11, ly, 110, 22), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                lx += TextRenderer.MeasureText(g, t, Theme.Small).Width + 24;
            }
            int y = ly + 34;
            using (var line = new Pen(Theme.RowLine)) g.DrawLine(line, r.X, y - 6, r.Right, y - 6);
            if (_findings.Count == 0)
                TextRenderer.DrawText(g, "Network checks appear after a scan on a real adapter.", Theme.Small, new Rectangle(r.X, y, r.Width, 22), Theme.TextSecondary, TextFormatFlags.Left);
            foreach (var f in _findings)
            {
                if (y > r.Bottom - 20) break;
                var (icon, color) = f.Severity switch
                {
                    NetSeverity.Problem => ("cross", Theme.Bad),
                    NetSeverity.Warning => ("warning", Theme.Warn),
                    NetSeverity.Ok => ("check", Theme.Good),
                    _ => ("info", Theme.Info),
                };
                SvgIcon.Draw(g, icon, new RectangleF(r.X, y + 3, 14, 14), color, 2f);
                TextRenderer.DrawText(g, f.Title, Theme.Body, new Rectangle(r.X + 22, y, r.Width - 22, 22), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += 23;
            }
        }
    }

    /// <summary>The latest problems: chip, what it is and where, and what to do. Click one to open the device.</summary>
    private sealed class ProblemsCard : PaintCard
    {
        private List<DashDevice> _items = new();
        private readonly List<(Rectangle Box, Device Device)> _boxes = new();
        public event Action<Device>? DeviceClicked;

        public ProblemsCard() { CardTitle = "Recent problems"; }

        public void Show(IReadOnlyList<DashDevice> devs)
        {
            var items = devs.Where(d => d.Status?.Level is StatusLevel.Problem or StatusLevel.Attention || d.Device.ConflictingMacs.Count > 0)
                .OrderBy(d => d.Device.ConflictingMacs.Count > 0 || d.Status?.Level == StatusLevel.Problem ? 0 : 1).ToList();
            Link = items.Count > 0 ? $"All {items.Count} problem{(items.Count == 1 ? "" : "s")}" : null;
            _items = items;
            Invalidate();
        }

        protected override bool HotAt(Point p) => _boxes.Any(b => b.Box.Contains(p));

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var hit = _boxes.FirstOrDefault(b => b.Box.Contains(e.Location));
            if (hit.Device != null) DeviceClicked?.Invoke(hit.Device);
            base.OnMouseClick(e);
        }

        protected override void PaintBody(Graphics g, Rectangle r)
        {
            _boxes.Clear();
            if (_items.Count == 0)
            {
                TextRenderer.DrawText(g, "No problems found.", Theme.Body, new Rectangle(r.X, r.Y, r.Width, 24), Theme.TextSecondary, TextFormatFlags.Left);
                return;
            }
            int y = r.Y;
            foreach (var d in _items)
            {
                if (y + 66 > r.Bottom + 10) break;
                var box = new Rectangle(r.X, y, r.Width, 70);
                using (var path = Theme.RoundedRect(box, 8))
                using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x22, 0x2D, 0x3B) : Theme.Tile)) g.FillPath(b, path);
                bool crit = d.Device.ConflictingMacs.Count > 0 || d.Status?.Level == StatusLevel.Problem;
                int cw = Theme.DrawChip(g, crit ? "Critical" : "Warning", new Point(box.X + 12, box.Y + 12), 22, crit ? Theme.Tone.Crit : Theme.Tone.Warn);
                int tx = box.X + 12 + Math.Max(cw, 66) + 10;
                TextRenderer.DrawText(g, d.Name, Theme.BodyStrong, new Rectangle(tx, box.Y + 10, box.Right - tx - 10, 22), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string sub = d.Status is { } st ? (st.Advice is { Length: > 0 } a ? $"{st.Headline} {a}" : st.Headline) : "";
                TextRenderer.DrawText(g, sub, Theme.Small, new Rectangle(tx, box.Y + 32, box.Right - tx - 10, 34), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                _boxes.Add((box, d.Device));
                y += 78;
            }
        }
    }

    /// <summary>The scan: Start scan and Add by IP, how it went with its four stages, and the Safe / Demo switches.</summary>
    private sealed class ScanCard : Panel
    {
        public FluentButton Scan { get; } = new() { Text = "Start scan", Primary = true, Icon = "refresh", Hint = "F5", MinimumSize = new Size(230, 56), Font = Theme.Subtitle };
        public FluentButton AddIp { get; } = new() { Text = "Add device by IP", Icon = "plus", MinimumSize = new Size(230, 36) };
        public ToggleSwitch Safe { get; } = new();
        public ToggleSwitch Demo { get; } = new();
        private readonly ScanSummary _summary = new();
        private readonly Control _demoText;

        public ScanCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Padding = new Padding(20, 18, 20, 18);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty };
            Scan.Margin = new Padding(0, 0, 0, 10);
            AddIp.Margin = Padding.Empty;
            Scan.AutoSize = AddIp.AutoSize = false;
            Scan.Size = new Size(230, 56);
            AddIp.Size = new Size(230, 36);
            left.Controls.AddRange(new Control[] { Scan, AddIp });
            _summary.Dock = DockStyle.Fill;
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(20, 0, 0, 0) };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.Controls.Add(Safe, 0, 0);
            right.Controls.Add(Describe("Safe Mode", "Only listens and asks. Nothing on the network or on devices is changed."), 1, 0);
            right.Controls.Add(Demo, 0, 1);
            _demoText = Describe("Demo Mode", "A simulated site for training. Sends nothing, changes nothing.");
            right.Controls.Add(_demoText, 1, 1);
            layout.Controls.Add(left, 0, 0);
            layout.Controls.Add(_summary, 1, 0);
            layout.Controls.Add(right, 2, 0);
            Controls.Add(layout);
        }

        private static Control Describe(string title, string text)
        {
            var f = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
            f.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.BodyStrong, Margin = Padding.Empty });
            f.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(230, 0), Tag = "secondary", Font = Theme.Small, Margin = new Padding(0, 2, 0, 0) });
            return f;
        }

        /// <summary>The theme paints panels in the page colour; inside this card they take the card's colour.</summary>
        private static void CardBack(Control c)
        {
            foreach (Control child in c.Controls)
            {
                if (child is FluentButton or ToggleSwitch) continue;
                if (child.BackColor != Theme.Card) child.BackColor = Theme.Card;
                CardBack(child);
            }
        }

        public void Show(DashboardData d)
        {
            CardBack(this);
            _summary.Data = d;
            _summary.Invalidate();
            Scan.Text = d.Scanning ? "Scanning…" : "Start scan";
            Scan.Enabled = !d.Scanning;
            if (Safe.Checked != d.SafeMode) Safe.Checked = d.SafeMode;
            if (Demo.Checked != d.Demo) Demo.Checked = d.Demo;
            Demo.Visible = _demoText.Visible = d.DemoAvailable;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10);
            using var b = new SolidBrush(Theme.Card);
            g.FillPath(b, path);
            using var p = new Pen(Theme.CardBorder);
            g.DrawPath(p, path);
            // the line between the scan's result and the switches
            int x = Width - Padding.Right - 300 + 4;
            g.DrawLine(p, x, Padding.Top, x, Height - Padding.Bottom);
        }
    }

    /// <summary>How the scan went: a chip, the addresses checked, the devices found, a bar, and the four stages.</summary>
    private sealed class ScanSummary : Control
    {
        public DashboardData Data { get; set; } = new();

        public ScanSummary()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Margin = new Padding(24, 0, 0, 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var d = Data;
            var (chip, tone) = d.Scanning ? ("Scanning", Theme.Tone.Info) : d.LastScan != null ? ("Scan complete", Theme.Tone.Ok) : ("Not scanned yet", Theme.Tone.Unk);
            int cw = Theme.DrawChip(g, chip, new Point(0, 6), 22, tone);
            string what = d.Scanning ? d.ScanPhase ?? "Looking for devices…"
                : d.LastScan != null ? $"{(d.Addresses > 0 ? $"{d.Addresses} addresses checked" : "Scan finished")}{(d.ScanTook is { } t ? $" in {t.TotalSeconds:0} s" : "")}"
                : "Plug into the site's network and press Start scan.";
            TextRenderer.DrawText(g, what, Theme.Body, new Rectangle(cw + 10, 4, Width - cw - 230, 26), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            string n = d.Devices.Count.ToString();
            int nw = TextRenderer.MeasureText(g, "devices discovered", Theme.Body).Width;
            TextRenderer.DrawText(g, "devices discovered", Theme.Body, new Rectangle(Width - nw, 6, nw, 26), Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            int bw = TextRenderer.MeasureText(g, n, Theme.Big).Width;
            TextRenderer.DrawText(g, n, Theme.Big, new Rectangle(Width - nw - bw - 4, -4, bw + 4, 40), Theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            var bar = new RectangleF(0, 42, Width, 6);
            using (var path = Theme.RoundedRect(bar, 3))
            using (var b = new SolidBrush(Theme.Tile)) g.FillPath(b, path);
            float pct = d.Scanning ? Math.Clamp(d.ScanPercent, 2, 100) / 100f : d.LastScan != null ? 1 : 0;
            if (pct > 0)
                using (var path = Theme.RoundedRect(new RectangleF(0, 42, Math.Max(6, Width * pct), 6), 3))
                using (var b = new SolidBrush(Theme.ToneDot(d.Scanning ? Theme.Tone.Info : Theme.Tone.Ok))) g.FillPath(b, path);

            // The four stages, from how each device was found.
            var devs = d.Devices.Select(x => x.Device).ToList();
            int arp = devs.Count(x => (x.Sources & (DiscoverySource.ArpSweep | DiscoverySource.Passive | DiscoverySource.Neighbor | DiscoverySource.Ping)) != 0);
            int onvif = devs.Count(x => x.Sources.HasFlag(DiscoverySource.Onvif));
            int vendor = devs.Count(x => x.Sources.HasFlag(DiscoverySource.Vendor));
            int ssdp = devs.Count(x => (x.Sources & (DiscoverySource.Ssdp | DiscoverySource.WsDiscovery)) != 0);
            var stages = new[]
            {
                ("1 · ARP sweep", $"{arp} replied"), ("2 · ONVIF", $"{onvif} found"),
                ("3 · Maker probes", $"{vendor} answered"), ("4 · UPnP / WS-Disc.", $"{ssdp} announced"),
            };
            int gap = 10, tw = (Width - 3 * gap) / 4, ty = 62;
            for (int i = 0; i < 4; i++)
            {
                var box = new Rectangle(i * (tw + gap), ty, tw, Height - ty - 2);
                using (var path = Theme.RoundedRect(box, 8))
                using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x22, 0x2D, 0x3B) : Theme.Tile)) g.FillPath(b, path);
                TextRenderer.DrawText(g, stages[i].Item1.ToUpperInvariant(), Theme.Caption, new Rectangle(box.X + 12, box.Y + 10, box.Width - 20, 30), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak);
                TextRenderer.DrawText(g, stages[i].Item2, Theme.Body, new Rectangle(box.X + 12, box.Y + 40, box.Width - 20, box.Height - 44), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak);
            }
        }
    }
}

/// <summary>The design's on/off switch.</summary>
internal sealed class ToggleSwitch : Control
{
    private bool _checked;
    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(40, 22);
        Cursor = Cursors.Hand;
        TabStop = true;
        Margin = new Padding(0, 2, 8, 0);
    }

    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space && Enabled) Checked = !Checked; base.OnKeyDown(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(r, r.Height / 2))
        using (var b = new SolidBrush(!Enabled ? Theme.Control : Checked ? Theme.ToneDot(Theme.Tone.Ok) : Theme.ControlBorder)) g.FillPath(b, path);
        float d = Height - 6;
        float x = Checked ? Width - d - 3 : 3;
        using var knob = new SolidBrush(Color.White);
        g.FillEllipse(knob, x, 3, d, d);
    }
}
