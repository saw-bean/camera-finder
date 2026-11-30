using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>At a glance: the Ethernet adapter, isolated mode, what the last scan found, and quick actions.</summary>
internal sealed class DashboardPage : Page
{
    private readonly IShell _shell;
    private readonly Label _adapter, _link, _mac, _ip, _dhcp, _gateway;
    private readonly Label _isoState, _isoAdapter, _isoChanges, _isoSince;
    private readonly Label _found, _online, _cameras, _conflicts, _lastScan;
    private readonly FluentButton _isoButton = Ui.Btn("Start isolated mode", primary: true, minWidth: 170);
    private readonly FluentListView _recent = Ui.Table(("IP address", 15), ("Name / model", 30), ("Type", 18), ("Manufacturer", 22), ("Last seen", 15));
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };

    public override string Title => "Dashboard";
    public override string Glyph => ""; // home

    public DashboardPage(IShell shell)
    {
        _shell = shell;
        var adapterPairs = Ui.Pairs(out var a1);
        _adapter = a1("Adapter"); _link = a1("Link"); _mac = a1("MAC address"); _ip = a1("IPv4"); _dhcp = a1("Addressing"); _gateway = a1("Gateway");
        var toNetwork = Ui.Btn("Network Manager");
        toNetwork.Click += (_, _) => _shell.ShowPage(_shell.NetworkPage);
        var adapterCard = Ui.Card("Ethernet connection", false, adapterPairs, Ui.Row(toNetwork));

        var isoPairs = Ui.Pairs(out var a2);
        _isoState = a2("Isolated mode"); _isoAdapter = a2("On adapter"); _isoChanges = a2("Changes"); _isoSince = a2("Since");
        _isoButton.Click += async (_, _) => await ToggleIsolationAsync();
        var isoCard = Ui.Card("Isolation", false, isoPairs,
            Ui.Text("Adds addresses in the devices' ranges to the Ethernet port only. Wi-Fi and the internet route are never touched.", secondary: true, maxWidth: 420),
            Ui.Row(_isoButton));

        var devPairs = Ui.Pairs(out var a3);
        _found = a3("Discovered"); _online = a3("Online (reachable)"); _cameras = a3("Cameras / recorders"); _conflicts = a3("IP conflicts"); _lastScan = a3("Last scan");
        var scan = Ui.Btn("Scan now", primary: true);
        scan.Click += async (_, _) => await _shell.ScanAsync();
        var diag = Ui.Btn("Diagnostics");
        diag.Click += (_, _) => _shell.ShowPage(_shell.DiagnosticsPage);
        var devCard = Ui.Card("Devices", false, devPairs, Ui.Row(scan, diag));

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        for (int i = 0; i < 3; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        foreach (var (c, i) in new[] { adapterCard, isoCard, devCard }.Select((c, i) => (c, i)))
        {
            c.Margin = new Padding(i == 0 ? 0 : 5, 0, i == 2 ? 0 : 5, 10);
            c.Dock = DockStyle.Fill;
            top.Controls.Add(c, i, 0);
        }

        _recent.DoubleClick += (_, _) => { if (_recent.SelectedItems.Count == 1 && _recent.SelectedItems[0].Tag is Device d) _shell.Select(d); };
        var recentCard = Ui.Card("Most recently discovered", true, Ui.Text("Double-click a device to open it in Device Discovery.", secondary: true), _recent);

        Controls.Add(recentCard);
        Controls.Add(top);
        _timer.Tick += (_, _) => { if (Visible) UpdateView(); };
        VisibleChanged += (_, _) => { if (Visible) _timer.Start(); else _timer.Stop(); };
    }

    public override void Activated() { _ = _shell.Services.RefreshNetworkAsync(); UpdateView(); }

    private void UpdateView()
    {
        var a = _shell.ChosenAdapter;
        var config = a == null ? null : AdapterConfig.Read(a.Id);
        _adapter.Text = config == null ? "None selected (pick it in Device Discovery)" : $"{config.Name} - {config.Description}";
        _link.Text = config == null ? "-" : config.Up ? $"Connected, {config.SpeedText}" : "No link (cable unplugged?)";
        _link.ForeColor = config?.Up == true ? Theme.Good : Theme.Bad;
        _mac.Text = config?.Mac ?? "-";
        _ip.Text = config == null || config.Addresses.Count == 0 ? "-" : string.Join(", ", config.Addresses.Select(x => $"{x.Ip}/{x.Prefix}"));
        _dhcp.Text = config == null ? "-" : config.Dhcp ? "DHCP (automatic)" : "Static";
        _gateway.Text = config == null || config.Gateways.Count == 0 ? "none" : string.Join(", ", config.Gateways);

        var svc = _shell.Services;
        var st = svc.NetworkStatus;
        _isoState.Text = svc.Mode == NetworkMode.None ? "Unavailable - " + svc.NetworkNote : st.Active ? "ON" : "Off";
        _isoState.ForeColor = st.Active ? Theme.Accent : svc.Mode == NetworkMode.None ? Theme.Warn : Theme.Text;
        _isoAdapter.Text = st.AdapterName ?? "-";
        _isoChanges.Text = st.Active || st.HasChanges ? $"{st.Addresses.Count} address(es), {st.HostRoutes.Count} device route(s)" : "none";
        _isoSince.Text = st.StartedUtc?.ToLocalTime().ToString("HH:mm") ?? "-";
        _isoButton.Text = st.Active ? "Restore network" : "Start isolated mode";
        _isoButton.Enabled = svc.Mode != NetworkMode.None && (st.Active || a?.IsWired == true);

        var devices = _shell.ScannedDevices.ToList();
        _found.Text = devices.Count.ToString();
        _online.Text = devices.Count(d => d.ReachedFrom != null).ToString();
        _cameras.Text = devices.Count(d => d.Kind == DeviceKind.Camera).ToString();
        int conflicts = devices.Count(d => d.ConflictingMacs.Count > 0);
        _conflicts.Text = conflicts == 0 ? "none" : conflicts.ToString();
        _conflicts.ForeColor = conflicts == 0 ? Theme.Text : Theme.Bad;
        _lastScan.Text = _shell.LastScan?.ToString("HH:mm:ss") ?? "not yet";

        _recent.BeginUpdate();
        _recent.Items.Clear();
        foreach (var d in devices.OrderByDescending(d => d.LastSeen).Take(15))
            _recent.Items.Add(Ui.Item(d, d.Ip.ToString(), d.Description, d.CategoryText, d.Vendor, d.LastSeen.ToString("HH:mm:ss")));
        _recent.EndUpdate();
    }

    private async Task ToggleIsolationAsync()
    {
        _isoButton.Enabled = false;
        try
        {
            if (_shell.Services.NetworkStatus.Active)
            {
                var r = await _shell.Services.StopIsolationAsync();
                _shell.Log(r.Message);
            }
            else if (_shell.ChosenAdapter is { } a) await _shell.EnsureIsolationAsync(a);
        }
        finally { UpdateView(); }
    }
}
