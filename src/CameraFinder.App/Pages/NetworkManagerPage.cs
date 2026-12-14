using CameraFinder.Core.Model;
using System.Net;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Network: the laptop's side. Connection = every adapter with its full configuration, isolated mode (start, stop,
/// the backup and every change) and addresses typed in by hand (with conflict checks). Diagnosis = the network
/// diagnosis, ARP, routes, and ping / trace / port checks to any address.
/// </summary>
internal sealed class NetworkManagerPage : Page
{
    private readonly IShell _shell;
    private readonly FluentListView _adapters = Ui.Table(("Adapter", 15), ("Type", 9), ("Status", 13), ("MAC", 14), ("IPv4", 20), ("DHCP", 7), ("Gateway", 11), ("DNS", 11));
    private readonly FluentListView _changes = Ui.Table(("Change", 22), ("Address", 22), ("Details", 56));
    private readonly Label _mode = Ui.Text("", secondary: true, maxWidth: 900);
    private readonly Label _state = Ui.Text("");
    private readonly Label _backup = Ui.Text("", secondary: true, maxWidth: 900);
    private readonly FluentButton _start = Ui.Btn("Start isolated mode", primary: true, minWidth: 170);
    private readonly FluentButton _stop = Ui.Btn("Restore network", minWidth: 150);
    private readonly TextBox _ip = Ui.Box(130, "192.168.1.200");
    private readonly ComboBox _prefix = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64, Margin = new Padding(3, 4, 3, 3) };
    private readonly FluentButton _add = Ui.Btn("Add address");
    private readonly FluentButton _remove = Ui.Btn("Remove selected");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 4000 };

    private const string TabConnection = "Connection", TabDiagnosis = "Diagnosis", TabMap = "Map";
    private readonly NetworkMap _map = new() { Dock = DockStyle.Top };
    private readonly TabStrip _tabs = new() { Dock = DockStyle.Top };
    private readonly NetworkDiagnosisView _diagnosis;

    public override string Title => "Network";
    public override string Subtitle => "This laptop's Ethernet connection, isolated mode, and checks of the network.";
    public override string Glyph => ""; // ethernet

    public NetworkManagerPage(IShell shell)
    {
        _shell = shell;
        for (int p = 8; p <= 32; p++) _prefix.Items.Add("/" + p);
        _prefix.SelectedItem = "/24";
        var refresh = Ui.Btn("Refresh");
        refresh.Click += async (_, _) => { await _shell.Services.RefreshNetworkAsync(); Reload(); };
        var adaptersCard = Ui.Card("Network adapters", true,
            Ui.Text("Pick the Ethernet port the device is plugged into. Camera Finder only ever changes that port; Wi-Fi and VPN adapters are listed for reference.", secondary: true, maxWidth: 1000),
            Ui.Row(refresh), _adapters);
        adaptersCard.Height = 260;
        adaptersCard.Dock = DockStyle.Top;

        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += async (_, _) =>
        {
            var r = await _shell.Services.StopIsolationAsync();
            _shell.Log(r.Message);
            if (r.Differences is { Count: > 0 } d) MessageBox.Show(this, r.Message, "Restore network", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload();
        };
        _add.Click += async (_, _) => await AddAsync();
        _remove.Click += async (_, _) => await RemoveAsync();
        var isoCard = Ui.Card("Isolated mode", true, _mode, _state, _backup, Ui.Row(_start, _stop),
            Ui.Row(Ui.Caption("Add an address by hand (e.g. what the device manual asks for):"), _ip, _prefix, _add, _remove), _changes);

        var connection = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 0) };
        connection.Controls.Add(isoCard);
        connection.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        connection.Controls.Add(adaptersCard);
        _diagnosis = new NetworkDiagnosisView(shell) { Visible = false };
        var mapNote = Ui.Text("Drawn from the scan: this laptop, the gateway and network equipment that answered, and the devices by address range. " +
            "Click a range to list its devices. Which switch port a device uses shows on its page when the switch answers SNMP.", secondary: true, maxWidth: 1000);
        var mapCard = Ui.Card("Network map", false, mapNote, _map);
        var mapPage = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 10, 0, 0), Visible = false };
        mapPage.Controls.Add(mapCard);
        _map.Picked += tag =>
        {
            if (tag is Subnet range) _shell.FilterDevices(range.Prefix >= 24 ? string.Join(".", range.NetworkAddress.ToString().Split('.').Take(3)) + "." : "169.254.");
            else if (tag is Device d) _shell.Select(d);
        };
        Controls.Add(mapPage);
        Controls.Add(connection);
        Controls.Add(_diagnosis);
        Controls.Add(_tabs);
        _tabs.Add(TabConnection);
        _tabs.Add(TabDiagnosis);
        _tabs.Add(TabMap);
        _tabs.Selected += name =>
        {
            connection.Visible = name == TabConnection;
            _diagnosis.Visible = name == TabDiagnosis;
            mapPage.Visible = name == TabMap;
            if (name == TabMap) _map.Show(_shell.ChosenAdapter, _shell.ScannedDevices);
            if (name == TabDiagnosis) _diagnosis.Shown();
        };
        _tabs.Select(TabConnection);
        _shell.Services.NetworkChanged += () => { if (IsHandleCreated) BeginInvoke(Reload); };
        _timer.Tick += (_, _) => { if (Visible) ReloadAdapters(); };
        VisibleChanged += (_, _) => { if (Visible) _timer.Start(); else _timer.Stop(); };
    }

    public override void Activated() { _ = _shell.Services.RefreshNetworkAsync(); Reload(); }

    /// <summary>Opens the Diagnosis tab (from the Sites page or the status bar).</summary>
    public void ShowDiagnosis() => _tabs.Select(TabDiagnosis);

    /// <summary>Opens the Map tab.</summary>
    public void ShowMap() => _tabs.Select(TabMap);

    private void Reload()
    {
        ReloadAdapters();
        var svc = _shell.Services;
        var st = svc.NetworkStatus;
        _mode.Text = svc.Mode switch
        {
            NetworkMode.Service => "Changes are made by the Camera Finder network service (the app itself runs without administrator rights).",
            NetworkMode.InProcess => "The network service is not running; changes are made by this window, which runs as administrator.",
            _ => svc.NetworkNote,
        };
        _state.Text = st.Active ? $"ON for {st.AdapterName} since {st.StartedUtc?.ToLocalTime():HH:mm}" : st.HasChanges ? "Off, but changes are still in place (press Restore network)" : "Off";
        _state.ForeColor = st.Active ? Theme.Accent : Theme.Text;
        var b = st.Backup;
        _backup.Text = b == null ? "" :
            $"Original settings saved {b.TakenUtc.ToLocalTime():HH:mm:ss}: {(b.Dhcp ? "DHCP" : "static")}, " +
            $"{(b.Addresses.Count == 0 ? "no address" : string.Join(", ", b.Addresses.Select(a => $"{a.Ip}/{a.Prefix}")))}" +
            $"{(b.Gateways.Count > 0 ? ", gateway " + string.Join(", ", b.Gateways) : "")}{(b.Dns.Count > 0 ? ", DNS " + string.Join(", ", b.Dns) : "")}. " +
            "Restore network removes every change below and checks the adapter matches this again.";
        _start.Enabled = svc.Mode != NetworkMode.None && !st.Active;
        _stop.Enabled = svc.Mode != NetworkMode.None && (st.Active || st.HasChanges);
        _add.Enabled = _remove.Enabled = st.Active;

        _changes.BeginUpdate();
        _changes.Items.Clear();
        foreach (var a in st.Addresses)
            _changes.Items.Add(Ui.Item(a, a.ByUser ? "Address (added by you)" : "Address", $"{a.Ip}/{Ipv4.PrefixFromMask(IPAddress.Parse(a.Mask))}",
                a.Mask == "255.255.255.255" ? $"On {a.AdapterName}; sends to single devices only (their range is used by another adapter or is public)" : $"On {a.AdapterName}"));
        foreach (var r in st.HostRoutes)
            _changes.Items.Add(Ui.Item(r, "Device route", r.Target + "/32", $"Through {r.AdapterName}, from {r.Source}{(r.Owned ? "" : " (route already existed; left in place)")}"));
        foreach (var c in st.CoexistenceEnabledOn)
            _changes.Items.Add(Ui.Item(null, "DHCP/static coexistence", c, "Lets the DHCP adapter carry extra fixed addresses; switched off again on restore"));
        _changes.EndUpdate();
    }

    private void ReloadAdapters()
    {
        string? sel = _adapters.SelectedItems.Count == 1 ? (_adapters.SelectedItems[0].Tag as AdapterConfig)?.Id : _shell.ChosenAdapter?.Id;
        _adapters.BeginUpdate();
        _adapters.Items.Clear();
        foreach (var c in AdapterConfig.ReadAll())
        {
            var item = Ui.Item(c, c.Name, c.IsVirtual ? "Virtual" : c.IsWired ? "Ethernet" : "Wi-Fi", c.Up ? $"Up {c.SpeedText}" : "No link", c.Mac,
                c.Addresses.Count == 0 ? "-" : string.Join(", ", c.Addresses.Select(a => $"{a.Ip}/{a.Prefix}")),
                c.Dhcp ? "Yes" : "No", c.Gateways.Count == 0 ? "-" : string.Join(", ", c.Gateways), c.Dns.Count == 0 ? "-" : string.Join(", ", c.Dns));
            item.ForeColor = !c.Up || c.IsWireless || c.IsVirtual ? Theme.TextSecondary : Theme.Text;
            _adapters.Items.Add(item);
            if (c.Id == sel) item.Selected = true;
        }
        _adapters.EndUpdate();
    }

    private Adapter? PickedEthernet()
    {
        var c = _adapters.SelectedItems.Count == 1 ? _adapters.SelectedItems[0].Tag as AdapterConfig : null;
        var id = c?.Id ?? _shell.ChosenAdapter?.Id;
        return Adapter.List().FirstOrDefault(a => a.Id == id);
    }

    private async Task StartAsync()
    {
        var a = PickedEthernet();
        if (a == null) { MessageBox.Show(this, "Select the Ethernet adapter (it must be connected).", "Isolated mode", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        await _shell.EnsureIsolationAsync(a);
        Reload();
    }

    private async Task AddAsync()
    {
        var st = _shell.Services.NetworkStatus;
        if (!st.Active || _shell.Services.Network == null) return;
        if (!IPAddress.TryParse(_ip.Text.Trim(), out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || _ip.Text.Count(c => c == '.') != 3)
        {
            MessageBox.Show(this, "Type an IPv4 address such as 192.168.1.200.", "Add address", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int prefix = int.Parse(((string)_prefix.SelectedItem!)[1..]);
        // Before applying: is that address already answering on the cable?
        var known = _shell.ScannedDevices.FirstOrDefault(d => d.Ip.Equals(ip));
        if (known != null && MessageBox.Show(this, $"{ip} is already used by {known.Mac} ({known.Description}). Adding it would cause an IP conflict. Add it anyway?",
                "Add address", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            var r = await _shell.Services.Network.AddUserAddressAsync(st.AdapterId!, ip, prefix, CancellationToken.None);
            _shell.Log(r.Message);
            if (!r.Ok) MessageBox.Show(this, r.Message, "Add address", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Add address", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        _shell.Services.RaiseNetworkChanged();
    }

    private async Task RemoveAsync()
    {
        if (_changes.SelectedItems.Count != 1 || _changes.SelectedItems[0].Tag is not AddedAddress a || _shell.Services.Network == null) return;
        try
        {
            var r = await _shell.Services.Network.RemoveAddressAsync(IPAddress.Parse(a.Ip), CancellationToken.None);
            _shell.Log(r.Message);
        }
        catch (Exception ex) { _shell.Log("Remove: " + ex.Message); }
        _shell.Services.RaiseNetworkChanged();
    }
}
