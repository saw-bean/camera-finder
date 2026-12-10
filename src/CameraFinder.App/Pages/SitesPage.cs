using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Sites: the site you are plugged into right now (Ethernet connection, what the last scan found, the devices most
/// recently seen). Customer sites with their own devices, logins and notes come in the next version.
/// </summary>
internal sealed class SitesPage : Page
{
    private readonly IShell _shell;
    private readonly Label _adapter, _link, _mac, _ip, _dhcp, _gateway, _isolation;
    private readonly Label _found, _online, _cameras, _problems, _lastScan;
    private readonly FluentListView _recent = Ui.Table(("IP address", 15), ("Name / model", 30), ("Type", 18), ("Manufacturer", 22), ("Last seen", 15));
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };

    public override string Title => "Sites";
    public override string Glyph => "\uE80F"; // home

    public SitesPage(IShell shell)
    {
        _shell = shell;
        var coming = Ui.Card("This site", false,
            Ui.Text("Customer sites are coming in the next version: each customer's devices, logins, communities and notes kept together, " +
                    "and picked automatically from the network you plug into. For now this page shows the network you are plugged into.", secondary: true, maxWidth: 1000));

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

        _recent.DoubleClick += (_, _) => { if (_recent.SelectedItems.Count == 1 && _recent.SelectedItems[0].Tag is Device d) _shell.Select(d); };
        var recentCard = Ui.Card("Most recently found", true, Ui.Text("Double-click a device to open it.", secondary: true), _recent);

        Controls.Add(recentCard);
        Controls.Add(top);
        Controls.Add(coming);
        _timer.Tick += (_, _) => { if (Visible) UpdateView(); };
        VisibleChanged += (_, _) => { if (Visible) _timer.Start(); else _timer.Stop(); };
    }

    public override void Activated() { _ = _shell.Services.RefreshNetworkAsync(); UpdateView(); }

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

        _recent.BeginUpdate();
        _recent.Items.Clear();
        foreach (var d in devices.OrderByDescending(d => d.LastSeen).Take(15))
            _recent.Items.Add(Ui.Item(d, d.Ip.ToString(), d.Description, d.CategoryText, d.Vendor, d.LastSeen.ToString("HH:mm:ss")));
        _recent.EndUpdate();
    }
}
