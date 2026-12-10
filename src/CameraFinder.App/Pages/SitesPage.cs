using CameraFinder.Core.Data;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Sites: one per customer, with its devices, login, SNMP community, notes and service reports. The site is picked by
/// itself when the laptop is plugged into its network and scans (or by hand here). Below: the network the laptop is on.
/// </summary>
internal sealed class SitesPage : Page
{
    private readonly IShell _shell;
    private readonly Label _adapter, _link, _mac, _ip, _dhcp, _gateway, _isolation;
    private readonly Label _found, _online, _cameras, _problems, _lastScan;
    private readonly FluentListView _list = Ui.Table(("Site", 26), ("Address", 24), ("Devices", 9), ("Last visit", 15), ("Recognized by", 26));
    private readonly Panel _banner = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 10) };
    private readonly Label _bannerText = new() { AutoSize = true, Margin = new Padding(0, 8, 16, 0) };
    private readonly FluentButton _bannerAction = new() { Text = "Save as a new site", Primary = true, MinimumSize = new Size(150, 34) };
    private readonly FluentButton _open = Ui.Btn("Open", primary: true), _edit = Ui.Btn("Edit…"), _report = Ui.Btn("Service report…"),
        _export = Ui.Btn("Export…"), _delete = Ui.Btn("Delete");
    private NetworkFingerprint? _suggested;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };

    public override string Title => "Sites";
    public override string Subtitle => "One per customer: its devices, logins, notes and service reports together. Picked by itself when you scan its network.";
    public override string Glyph => "\uE80F"; // home

    public SitesPage(IShell shell)
    {
        _shell = shell;
        // The sites
        var newSite = Ui.Btn("+ New site", primary: true);
        newSite.Click += (_, _) => _shell.EditSite(null);
        var import = Ui.Btn("Import…");
        import.Click += (_, _) => _shell.ImportSite();
        _open.Click += (_, _) => { if (Picked() is { } s) _shell.OpenSite(s); };
        _edit.Click += (_, _) => { if (Picked() is { } s) _shell.EditSite(s); };
        _report.Click += (_, _) => _shell.ShowReport(Picked());
        _export.Click += (_, _) => { if (Picked() is { } s) _shell.ExportSite(s); };
        _delete.Click += (_, _) => { if (Picked() is { } s) _shell.DeleteSite(s); };
        _list.DoubleClick += (_, _) => { if (Picked() is { } s) _shell.OpenSite(s); };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && Picked() is { } s) { e.SuppressKeyPress = true; _shell.OpenSite(s); } };
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.EmptyText = "No sites yet.\nPlug into a customer's network and Scan: Camera Finder offers to save it as a site. Or press + New site, or Import a site file from a coworker.";
        var sitesCard = Ui.Card("Customer sites", true,
            Ui.Row(newSite, _open, _edit, _report, _export, import, _delete), _list);

        // "This network looks new" / "You are at …"
        var bannerRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        bannerRow.Controls.AddRange(new Control[] { _bannerText, _bannerAction });
        _banner.Controls.Add(bannerRow);
        _bannerAction.Click += (_, _) =>
        {
            if (_shell.CurrentSite is { } cur && _suggested == null) _shell.ShowReport(cur);
            else _shell.EditSite(null);
        };

        var adapterPairs = Ui.Pairs(out var a1);
        _adapter = a1("Adapter"); _link = a1("Link"); _mac = a1("MAC address"); _ip = a1("IPv4"); _dhcp = a1("Addressing"); _gateway = a1("Gateway"); _isolation = a1("Isolated mode");
        var toNetwork = Ui.Btn("Network");
        toNetwork.Click += (_, _) => _shell.ShowPage(_shell.NetworkPage);
        var adapterCard = Ui.Card("Ethernet connection", false, adapterPairs, Ui.Row(toNetwork));

        var devPairs = Ui.Pairs(out var a3);
        _found = a3("Found"); _online = a3("Reachable"); _cameras = a3("Cameras / recorders"); _problems = a3("Need attention"); _lastScan = a3("Last scan");
        var scan = Ui.Btn("Scan now", primary: true);
        scan.Click += async (_, _) => await _shell.ScanAsync();
        var devices = Ui.Btn("Device Manager");
        devices.Click += (_, _) => _shell.ShowPage(_shell.DiscoveryPage);
        var devCard = Ui.Card("Devices", false, devPairs, Ui.Row(scan, devices));

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        for (int i = 0; i < 2; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        adapterCard.Margin = new Padding(0, 0, 5, 10);
        devCard.Margin = new Padding(5, 0, 0, 10);
        adapterCard.Dock = devCard.Dock = DockStyle.Fill;
        top.Controls.Add(adapterCard, 0, 0);
        top.Controls.Add(devCard, 1, 0);

        Controls.Add(sitesCard);
        Controls.Add(top);
        Controls.Add(_banner);
        _timer.Tick += (_, _) => { if (Visible) UpdateView(); };
        VisibleChanged += (_, _) => { if (Visible) _timer.Start(); else _timer.Stop(); };
    }

    /// <summary>The sites again (after a change, a scan, or switching site).</summary>
    public void Reload()
    {
        long? keep = Picked()?.Id;
        List<Site> sites;
        try { sites = _shell.Services.Store.Sites(); } catch (Exception) { sites = new(); }
        long? current = _shell.CurrentSite?.Id;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var site in sites)
        {
            string by = site.GatewayMac != null ? $"router {site.Gateway} ({site.GatewayMac})"
                : site.Gateway != null ? $"gateway {site.Gateway}" + (site.Ranges.Count > 0 ? $", {string.Join(", ", site.Ranges.Take(2))}" : "")
                : site.Ranges.Count > 0 ? string.Join(", ", site.Ranges.Take(3)) : "not yet (scan there once)";
            var item = Ui.Item(site, (site.Id == current ? "● " : "") + site.Name, site.Address ?? "", site.DeviceCount.ToString(),
                site.LastVisit?.ToString("yyyy-MM-dd") ?? "never", by);
            if (site.Id == current) { item.ForeColor = Theme.Accent; item.Font = Theme.BodyStrong; }
            _list.Items.Add(item);
            if (site.Id == (keep ?? current)) item.Selected = true;
        }
        _list.EndUpdate();
        if (_suggested != null && current != null) _suggested = null;
        UpdateBanner();
        UpdateButtons();
    }

    /// <summary>A scan found a network that is not a saved site: offer to save it.</summary>
    public void Suggest(NetworkFingerprint net)
    {
        _suggested = net;
        UpdateBanner();
    }

    private void UpdateBanner()
    {
        if (_shell.CurrentSite is { } cur)
        {
            _bannerText.Text = $"Working on {cur.Name}." + (cur.LastVisit is { } v ? $" Last scanned {v:yyyy-MM-dd HH:mm}." : "");
            _bannerAction.Text = "Service report…";
            _banner.Visible = true;
        }
        else if (_suggested is { } net)
        {
            string gw = net.Gateways.FirstOrDefault() is { } g ? $"gateway {g}" : "no gateway";
            _bannerText.Text = $"This network is not a saved site yet ({gw}, {string.Join(", ", net.Ranges.Take(3))}). Save it, so its logins and devices are kept together.";
            _bannerAction.Text = "Save as a new site";
            _banner.Visible = true;
        }
        else _banner.Visible = false;
        _banner.BackColor = Theme.Dark ? Color.FromArgb(31, 42, 58) : Color.FromArgb(232, 241, 252);
    }

    private Site? Picked() => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as Site : null;

    private void UpdateButtons()
    {
        bool one = Picked() != null;
        _open.Enabled = _edit.Enabled = _export.Enabled = _delete.Enabled = one;
    }

    public override void Activated() { _ = _shell.Services.RefreshNetworkAsync(); Reload(); UpdateView(); }

    private void UpdateView()
    {
        var a = _shell.ChosenAdapter;
        var config = a == null ? null : AdapterConfig.Read(a.Id);
        _adapter.Text = config == null ? "None selected (pick it in Device Manager)" : $"{config.Name} - {config.Description}";
        _link.Text = config == null ? "-" : config.Up ? $"Connected, {config.SpeedText}" : "No link (cable unplugged?)";
        _link.ForeColor = config?.Up == true ? Theme.Good : Theme.Bad;
        _mac.Text = config?.Mac ?? "-";
        _ip.Text = config == null || config.Addresses.Count == 0 ? "-" : string.Join(", ", config.Addresses.Select(x => $"{x.Ip}/{x.Prefix}"));
        _dhcp.Text = config == null ? "-" : config.Dhcp ? "DHCP (automatic)" : "Static";
        _gateway.Text = config == null || config.Gateways.Count == 0 ? "none" : string.Join(", ", config.Gateways);

        var st = _shell.Services.NetworkStatus;
        _isolation.Text = st.Active ? $"On ({st.Addresses.Count} address(es) added)" : "Off";
        _isolation.ForeColor = st.Active ? Theme.Accent : Theme.Text;

        var devices = _shell.ScannedDevices.ToList();
        _found.Text = devices.Count.ToString();
        _online.Text = devices.Count(d => d.ReachedFrom != null).ToString();
        _cameras.Text = devices.Count(d => d.Kind == DeviceKind.Camera).ToString();
        int problems = _shell.ProblemCount;
        _problems.Text = problems == 0 ? "none" : problems.ToString();
        _problems.ForeColor = problems == 0 ? Theme.Text : Theme.Bad;
        _lastScan.Text = _shell.LastScan?.ToString("HH:mm:ss") ?? "not yet";

        UpdateBanner();
    }
}
