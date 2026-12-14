using System.Drawing.Drawing2D;
using CameraFinder.Core.Data;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Customer sites: one per customer, with its network, saved login, notes and devices. The site is picked by itself
/// when the laptop scans its network (or by hand here). Left: the sites with a search; right: the chosen site.
/// </summary>
internal sealed class SitesPage : Page
{
    private readonly IShell _shell;
    private readonly Banner _banner = new() { Icon = "checkCircle", Height = 58, Visible = false };
    private readonly FluentButton _bannerAction = new() { MinimumSize = new Size(120, 32) };
    private readonly TextBox _search = new() { PlaceholderText = "Search customers and sites", Dock = DockStyle.Top };
    private readonly SiteList _list = new() { Dock = DockStyle.Fill };
    private readonly Label _customerCaption = new() { Text = "CUSTOMER", AutoSize = true, Font = Theme.Caption, Tag = "secondary", Margin = Padding.Empty };
    private readonly Label _name = new() { AutoSize = true, Font = Theme.Subtitle, Margin = new Padding(0, 2, 0, 2) };
    private readonly Label _address = new() { AutoSize = true, Tag = "secondary", Margin = Padding.Empty };
    private readonly FluentButton _open = new() { Text = "Open site", Primary = true, MinimumSize = new Size(120, 36) };
    private readonly FluentButton _edit = Ui.Btn("Edit…"), _report = Ui.Btn("Service report"), _export = Ui.Btn("Export…"), _delete = Ui.Btn("Delete");
    private readonly Label _network = Value(), _credentials = Value(), _notes = Value(), _visits = Value();
    private readonly FluentListView _devices = Ui.Table(("Name", 30), ("IP address", 20), ("MAC", 22), ("Type", 14), ("Make", 14));
    private readonly Panel _detail = new() { Dock = DockStyle.Fill };
    private readonly Label _none = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "secondary",
        Text = "No sites yet.\n\nPlug into a customer's network and scan: Camera Finder offers to save it as a site.\nOr press New site, or Import a site file from a coworker." };
    private NetworkFingerprint? _suggested;
    private List<Site> _all = new();
    private Site? _picked;

    public override string Title => "Customer sites";
    public override string NavTitle => "Customer Sites";
    public override string Subtitle => $"{_all.Count} site{(_all.Count == 1 ? "" : "s")} · stored on this laptop, logins encrypted for your Windows account";
    public override string Glyph => "sites";

    private static Label Value() => new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 6, 0, 0) };

    public SitesPage(IShell shell)
    {
        _shell = shell;
        var import = Ui.Btn("Import site file…");
        import.Click += (_, _) => _shell.ImportSite();
        var exportBtn = Ui.Btn("Export site file…");
        exportBtn.Click += (_, _) => { if ((_picked ?? _shell.CurrentSite) is { } s) _shell.ExportSite(s); };
        var newSite = Ui.Btn("New site", primary: true);
        newSite.Click += (_, _) => _shell.EditSite(null);
        Buttons.AddRange(new Control[] { import, exportBtn, newSite });

        _open.Click += (_, _) => { if (_picked is { } s) _shell.OpenSite(s); };
        _edit.Click += (_, _) => { if (_picked is { } s) _shell.EditSite(s); };
        _report.Click += (_, _) => _shell.ShowReport(_picked);
        _export.Click += (_, _) => { if (_picked is { } s) _shell.ExportSite(s); };
        _delete.Click += (_, _) => { if (_picked is { } s) _shell.DeleteSite(s); };
        _bannerAction.Click += (_, _) =>
        {
            if (_suggested != null && _shell.CurrentSite == null) _shell.EditSite(null);
            else _shell.SetSite(null);
        };
        _search.TextChanged += (_, _) => FillList();
        _list.Picked += s => { _picked = s; ShowSite(); };
        _list.Opened += s => _shell.OpenSite(s);

        // The banner over everything: this network is a known site, or a new one.
        var bannerHost = new Panel { Dock = DockStyle.Top, Height = 58 };
        _bannerAction.Anchor = AnchorStyles.Right;
        bannerHost.Controls.Add(_bannerAction);
        bannerHost.Controls.Add(_banner);
        _banner.Dock = DockStyle.Fill;
        bannerHost.Resize += (_, _) => _bannerAction.Location = new Point(bannerHost.Width - _bannerAction.Width - 14, (bannerHost.Height - _bannerAction.Height) / 2);
        _bannerAction.BringToFront();
        bannerHost.Tag = "banner";

        // Left: search and the sites.
        var listCard = new FluentCard { Dock = DockStyle.Left, Width = 320, RowCount = 2, Padding = new Padding(10) };
        listCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        listCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _search.Margin = new Padding(0, 0, 0, 8);
        listCard.Controls.Add(_search, 0, 0);
        listCard.Controls.Add(_list, 0, 1);

        // Right: the site.
        var head = new FluentCard { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(18, 14, 18, 14) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        titles.Controls.AddRange(new Control[] { _customerCaption, _name, _address });
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        foreach (var b in new Control[] { _delete, _export, _edit, _report, _open }) b.Margin = new Padding(8, 0, 0, 0);
        actions.Controls.AddRange(new Control[] { _delete, _export, _edit, _report, _open });
        head.Controls.Add(titles, 0, 0);
        head.Controls.Add(actions, 1, 0);

        var networkCard = InfoCard("Network information", _network);
        var reveal = new LinkLabel { Text = "Unlock with Windows Hello or PIN to view", AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        reveal.LinkClicked += async (_, _) =>
        {
            if (_picked is not { } site) return;
            var login = _shell.Services.Logins.Get(CredentialStore.SiteLoginKey(site.Id));
            if (login == null) { _shell.Log($"{site.Name} has no saved camera login."); return; }
            if (!await VaultGate.UnlockAsync(this, $"Show the saved login of {site.Name}")) return;
            MessageBox.Show(this, $"{site.Name}\n\nUser: {login.User}\nPassword: {login.Password}", "Site login", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        var credsCard = InfoCard("Device credentials", _credentials);
        credsCard.Controls.Add(reveal);
        var notesCard = InfoCard("Technician notes", _notes);
        var visitsCard = InfoCard("Visits", _visits);
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        foreach (var (c, col, row) in new[] { (networkCard, 0, 0), (credsCard, 1, 0), (notesCard, 0, 1), (visitsCard, 1, 1) })
        {
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(col == 0 ? 0 : 7, 14, col == 0 ? 7 : 0, 0);
            grid.Controls.Add(c, col, row);
        }
        _devices.EmptyText = "No devices saved for this site yet. After a scan, tick devices and use More ▾ → Save to the site.";
        _devices.MonoColumns = new HashSet<int> { 1, 2 };
        _devices.StrongColumns = new HashSet<int> { 0 };
        _devices.DoubleClick += (_, _) =>
        {
            if (_devices.SelectedItems.Count == 1 && _devices.SelectedItems[0].Tag is DeviceProfile p
                && _shell.ScannedDevices.FirstOrDefault(d => d.Mac != null && string.Equals(d.Mac, p.Mac, StringComparison.OrdinalIgnoreCase)) is { } dev)
                _shell.Select(dev);
        };
        var devicesCard = Lay.ListCard(_devices);
        Lay.Stack(_detail, head, grid, Lay.Gap(14), devicesCard);

        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 0, 0) };
        right.Controls.Add(_detail);
        right.Controls.Add(_none);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(right);
        body.Controls.Add(listCard);
        Lay.Stack(this, bannerHost, Lay.Gap(14), body);
    }

    private static FluentCard InfoCard(string title, Control content)
    {
        var card = new FluentCard { AutoSize = true, ColumnCount = 1, Padding = new Padding(16, 14, 16, 14), MinimumSize = new Size(0, 120) };
        card.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.BodyStrong, Margin = Padding.Empty });
        card.Controls.Add(content);
        return card;
    }

    /// <summary>The sites again (after a change, a scan, or switching site).</summary>
    public void Reload()
    {
        try { _all = _shell.Services.Store.Sites(); } catch (Exception) { _all = new(); }
        if (_picked != null) _picked = _all.FirstOrDefault(s => s.Id == _picked.Id);
        _picked ??= _all.FirstOrDefault(s => s.Id == _shell.CurrentSite?.Id) ?? _all.OrderByDescending(s => s.LastVisit ?? s.Created).FirstOrDefault();
        if (_suggested != null && _shell.CurrentSite != null) _suggested = null;
        FillList();
        ShowSite();
        UpdateBanner();
        HeaderChanged();
    }

    /// <summary>A scan found a network that is not a saved site: offer to save it.</summary>
    public void Suggest(NetworkFingerprint net)
    {
        _suggested = net;
        UpdateBanner();
    }

    public override void Activated() { _ = _shell.Services.RefreshNetworkAsync(); Reload(); }

    private void FillList()
    {
        string q = _search.Text.Trim();
        var shown = _all.Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (s.Address?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(s => s.Id == _shell.CurrentSite?.Id).ThenByDescending(s => s.LastVisit ?? s.Created).ToList();
        _list.Sites = shown;
        _list.Current = _shell.CurrentSite?.Id;
        _list.Selected = _picked?.Id;
        _list.Invalidate();
    }

    private void ShowSite()
    {
        _none.Visible = _picked == null;
        _detail.Visible = _picked != null;
        _list.Selected = _picked?.Id;
        _list.Invalidate();
        if (_picked is not { } s) return;
        _name.Text = s.Name;
        _address.Text = string.Join(" · ", new[] { s.Address, s.Contact }.Where(x => !string.IsNullOrWhiteSpace(x)));
        _address.Visible = _address.Text.Length > 0;
        bool here = s.Id == _shell.CurrentSite?.Id;
        _open.Text = here ? "Open devices" : "Open site";

        var lines = new List<string>();
        if (s.Ranges.Count > 0) lines.Add("Ranges:  " + string.Join(", ", s.Ranges));
        lines.Add("Gateway:  " + (s.Gateway ?? "not known yet"));
        if (s.GatewayMac != null) lines.Add("Gateway MAC:  " + s.GatewayMac);
        lines.Add($"Saved devices:  {s.DeviceCount}");
        lines.Add("Recognized by:  " + (s.GatewayMac != null ? "the router's MAC address" : s.Gateway != null ? "the gateway's address" : s.Ranges.Count > 0 ? "its address ranges" : "not yet (scan there once)"));
        _network.Text = string.Join("\n", lines);

        var logins = _shell.Services.Logins;
        var login = logins.Get(CredentialStore.SiteLoginKey(s.Id));
        bool snmp = logins.Get(CredentialStore.SiteSnmpKey(s.Id)) != null;
        _credentials.Text = (login != null ? $"Camera login:  {login.User}  ••••••••" : "Camera login:  none saved") + "\n" +
                            (snmp ? "SNMP community:  ••••••••" : "SNMP community:  none saved") + "\n\n" +
                            "Encrypted for your Windows account. Edit… to change them.";
        _notes.Text = string.IsNullOrWhiteSpace(s.Notes) ? "No notes yet. Edit… to add where the switches are, keys, the customer's wishes." : s.Notes.Trim();
        _notes.ForeColor = string.IsNullOrWhiteSpace(s.Notes) ? Theme.TextSecondary : Theme.Text;
        _visits.Text = $"Created:  {s.Created:yyyy-MM-dd}\nLast visit:  {(s.LastVisit is { } v ? v.ToString("yyyy-MM-dd HH:mm") : "never")}" +
                       (here ? "\n\nThis is the site you are working on." : "");

        List<DeviceProfile> devices;
        try { devices = _shell.Services.Store.SiteDevices(s.Id); } catch (Exception) { devices = new(); }
        _devices.BeginUpdate();
        _devices.Items.Clear();
        foreach (var p in devices) _devices.Items.Add(Ui.Item(p, p.DisplayName, p.Ip, p.Mac ?? "", p.Category ?? "", p.Vendor ?? ""));
        _devices.EndUpdate();
    }

    private void UpdateBanner()
    {
        if (_shell.CurrentSite is { } cur)
        {
            _banner.Lead = $"Working on {cur.Name}. ";
            _banner.Text = cur.LastVisit is { } v ? $"Last scanned {v:yyyy-MM-dd HH:mm}. Its saved login is used for its cameras." : "Its saved login is used for its cameras.";
            _banner.Icon = "checkCircle";
            _banner.Tone = Theme.Tone.Ok;
            _bannerAction.Text = "Not this site";
            _banner.Parent!.Visible = true;
        }
        else if (_suggested is { } net)
        {
            string gw = net.Gateways.FirstOrDefault() is { } g ? $"gateway {g}" : "no gateway";
            _banner.Lead = "New network. ";
            _banner.Text = $"Not a saved site yet ({gw}, {string.Join(", ", net.Ranges.Take(3))}). Save it, so its logins and devices are kept together.";
            _banner.Icon = "info";
            _banner.Tone = Theme.Tone.Info;
            _bannerAction.Text = "Save as a new site";
            _banner.Parent!.Visible = true;
        }
        else _banner.Parent!.Visible = false;
        _banner.Invalidate();
    }

    /// <summary>The sites as cards: name, address and devices, "Here now" on the current one.</summary>
    private sealed class SiteList : Control
    {
        public List<Site> Sites { get; set; } = new();
        public long? Current { get; set; }
        public long? Selected { get; set; }
        public event Action<Site>? Picked;
        public event Action<Site>? Opened;
        private int _hover = -1, _scroll;
        private const int H = 60;

        public SiteList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
        }

        private int At(Point p) => p.Y + _scroll < 0 ? -1 : (p.Y + _scroll) / H is var i && i < Sites.Count ? i : -1;

        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hover) { _hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e) { Focus(); if (At(e.Location) is var i && i >= 0) Picked?.Invoke(Sites[i]); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { if (At(e.Location) is var i && i >= 0) Opened?.Invoke(Sites[i]); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll = Math.Clamp(_scroll - e.Delta / 2, 0, Math.Max(0, Sites.Count * H - Height));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < Sites.Count; i++)
            {
                var s = Sites[i];
                var box = new Rectangle(0, i * H - _scroll, Width - 1, H - 4);
                if (box.Bottom < 0 || box.Top > Height) continue;
                bool sel = s.Id == Selected;
                if (sel || i == _hover)
                    using (var path = Theme.RoundedRect(box, 7))
                    using (var b = new SolidBrush(sel ? Theme.SelectedRow : Theme.RowHover)) g.FillPath(b, path);
                int right = box.Right - 10;
                if (s.Id == Current)
                {
                    int w = TextRenderer.MeasureText(g, "Here now", Theme.ChipFont).Width + 16;
                    Theme.DrawChip(g, "Here now", new Point(right - w, box.Y + 9), 20, Theme.Tone.Ok);
                    right -= w + 6;
                }
                TextRenderer.DrawText(g, s.Name, Theme.BodyStrong, new Rectangle(box.X + 12, box.Y + 8, right - box.X - 12, 22), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string sub = string.Join(" · ", new[]
                {
                    s.Address, $"{s.DeviceCount} device{(s.DeviceCount == 1 ? "" : "s")}", s.LastVisit is { } v ? $"visited {v:MMM d}" : "not visited yet",
                }.Where(x => !string.IsNullOrWhiteSpace(x)));
                TextRenderer.DrawText(g, sub, Theme.Small, new Rectangle(box.X + 12, box.Y + 30, box.Width - 22, 20), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            if (Sites.Count == 0)
                TextRenderer.DrawText(g, "No sites match.", Theme.Body, new Rectangle(0, 10, Width, 30), Theme.TextSecondary, TextFormatFlags.HorizontalCenter);
        }
    }
}
