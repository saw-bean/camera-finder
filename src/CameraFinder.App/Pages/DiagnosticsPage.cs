using System.Net;
using System.Text;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Device &amp; Network Diagnosis: every check, fix and trick in one place, grouped by what you want to do. Pick a device
/// at the top (or leave it empty for the network), then:
/// - Check the device: status, live view, ping, path, port, video address, details.
/// - Fix the device: check again, change its IP, set its clock, restart it, several cameras at once.
/// - Check the network: diagnosis of cable, addresses, DHCP and conflicts; speed test; ARP, routes, adapters.
/// - Good to know: short tricks for the usual problems on site.
/// Results show at the bottom.
/// </summary>
internal sealed class DiagnosticsPage : Page
{
    private readonly IShell _shell;
    private readonly ComboBox _target = new() { Width = 340, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(3, 4, 3, 3) };
    private readonly TextBox _port = Ui.Box(60, "Port");
    private readonly Label _targetNote = Ui.Text("", secondary: true);
    private readonly FluentListView _findings = Ui.Table(("", 9), ("Finding", 30), ("What it means", 36), ("What to do", 25));
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
    private readonly List<(FluentButton Button, bool NeedsDevice, bool CameraOnly)> _deviceButtons = new();

    public override string Title => "Device & Network Diagnosis";
    public override string Glyph => "\uE9D9"; // diagnostic

    private const string Tricks =
        "• Device not found? Make sure the laptop's cable is in the same switch/VLAN, then Scan. Isolated mode (Network Manager) reaches devices in any address range.\r\n" +
        "• A device shows only a MAC address (no IP)? It is asking for one: right-click it in Device Discovery → Give it an address (DHCP).\r\n" +
        "• The camera's web page asks for a plugin (webplugin.exe…)? Use Live view here, or open the page in compatibility mode.\r\n" +
        "• Live view or bandwidth says \"needs login\"? Press Log in in the device panel: the same user name and password as its web page.\r\n" +
        "• Wrong time on recordings? Set the camera's clock, best to a time server (most recorders are one).\r\n" +
        "• Video smears or freezes? Look at Picture and Network use in the Overview, then the switch port in Technical: errors there mean a bad cable or port.\r\n" +
        "• Two devices with the same IP (conflict)? Run Diagnose the network: it names both MAC addresses. Change one with Change IP address.\r\n" +
        "• Camera not recording? Select the recorder: its Channels tab shows every channel that is not recorded.\r\n" +
        "• Lost a camera's password? Use the maker's reset (button or tool). Camera Finder never tries to guess passwords.";

    public DiagnosticsPage(IShell shell)
    {
        _shell = shell;
        _port.Text = "80";

        // Which device.
        var useSelected = Ui.Btn("Use the selected device");
        useSelected.Click += (_, _) => { if (_shell.SelectedDevice is { } d) SetTarget(d.Ip); };
        _target.DropDown += (_, _) => FillTargets();
        _target.TextChanged += (_, _) => UpdateTarget();
        var header = Ui.Card("Device & Network Diagnosis", false,
            Ui.Text("Pick a device to check or fix it, or leave it empty to check the network. Results show at the bottom.", secondary: true),
            Ui.Row(Ui.Caption("Device"), _target, useSelected), _targetNote);

        // Groups of tools.
        FlowLayoutPanel Tool(string text, string what, Func<Task> run, bool needsDevice = true, bool cameraOnly = false, bool primary = false)
        {
            var b = Ui.Btn(text, primary, 170);
            b.Click += async (_, _) =>
            {
                try { await run(); }
                catch (Exception ex) { _output.Text = $"{text}: {ex.Message}"; }
            };
            if (needsDevice) _deviceButtons.Add((b, true, cameraOnly));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 1, 0, 1) };
            row.Controls.Add(b);
            row.Controls.Add(new Label { Text = what, AutoSize = true, MaximumSize = new Size(210, 0), Tag = "secondary", Margin = new Padding(6, 4, 0, 0) });
            return row;
        }
        Task Dev(DeviceTool t) => PickedDevice() is { } d ? _shell.RunDeviceToolAsync(d, t) : NoDevice();
        var portBtn = Ui.Btn("Check a port", minWidth: 100);
        portBtn.Click += async (_, _) => await CheckPortAsync();
        _deviceButtons.Add((portBtn, true, false));

        var check = Ui.Card("Check the device", false,
            Tool("Status (plain words)", "Is it online, the login, the video, the clock", () => Dev(DeviceTool.Overview), primary: true),
            Tool("Live view", "Its video in Camera Finder, no plugin needed", () => Dev(DeviceTool.LiveView), cameraOnly: true),
            Tool("Recorder channels", "Every channel: camera video and recording", () => Dev(DeviceTool.Channels), cameraOnly: true),
            Tool("Ping (continuous)", "Answers or drops, like ping -t", () => PickedDevice() != null ? Dev(DeviceTool.Ping) : ByIp(ip => new PingWindow(new IcmpPinger(), ip, SourceFor(ip), "", FindForm()))),
            Tool("Trace the path", "Every hop to it, with losses", () => PickedDevice() != null ? Dev(DeviceTool.Trace) : ByIp(ip => new TraceWindow(new CameraFinder.Core.Health.IcmpHopProber(), ip, SourceFor(ip), "", FindForm()))),
            Ui.Row(portBtn, _port,
                new Label { Text = "Is that port open?", AutoSize = true, Tag = "secondary", Margin = new Padding(6, 9, 0, 0) }),
            Tool("Open ports", "What it offers: web, video, ONVIF…", () => { ShowPorts(); return Task.CompletedTask; }),
            Tool("Video address (RTSP)", "The base stream address", () => Dev(DeviceTool.RtspInfo), cameraOnly: true),
            Tool("Bandwidth & numbers", "Live graph, delay, switch port", () => Dev(DeviceTool.Technical), cameraOnly: true),
            Tool("All details", "Maker, model, MAC, firmware, serial", () => Dev(DeviceTool.Details)));

        var fix = Ui.Card("Fix the device", false,
            Tool("Check again", "Reach it again (adds a temporary IP if needed)", () => Dev(DeviceTool.Reconnect), primary: true),
            Tool("Open its web page", "In the built-in browser", () => Dev(DeviceTool.WebPage)),
            Tool("Compatibility mode", "Its page in the old engine, for its own plugin", () => Dev(DeviceTool.Compatibility)),
            Tool("Change IP address…", "New address, mask, gateway or DHCP (ONVIF)", () => Dev(DeviceTool.ChangeAddress), cameraOnly: true),
            Tool("Set the clock…", "To this laptop's time or a time server", () => Dev(DeviceTool.SetClock), cameraOnly: true),
            Tool("Restart the camera…", "Back in about a minute", () => Dev(DeviceTool.Restart), cameraOnly: true),
            Tool("IPs of several cameras…", "New addresses in order, from a first one", () => _shell.BatchCamerasAsync(clocks: false), needsDevice: false),
            Tool("Clocks of several cameras…", "All set to this laptop's time", () => _shell.BatchCamerasAsync(clocks: true), needsDevice: false));

        var net = Ui.Card("Check the network", false,
            Tool("Diagnose the network", "Cable, addresses, DHCP, conflicts, gateways", () => { RunDiagnosis(); return Task.CompletedTask; }, needsDevice: false, primary: true),
            Tool("Speed test (iperf3)…", "Bandwidth of a cable run, laptop to laptop", () => { new SpeedTestWindow(FindForm()).Show(FindForm()); return Task.CompletedTask; }, needsDevice: false),
            Tool("Neighbours (ARP)", "Devices this laptop talked to, with makers", () => { ShowArp(); return Task.CompletedTask; }, needsDevice: false),
            Tool("Routes", "Which adapter each network goes through", () => { ShowRoutes(); return Task.CompletedTask; }, needsDevice: false),
            Tool("Adapters", "This laptop's cards, addresses, gateways", () => { ShowAdapters(); return Task.CompletedTask; }, needsDevice: false),
            Tool("Copy report", "The findings, ready to paste in a ticket", () => { Ui.Copy(Report()); return Task.CompletedTask; }, needsDevice: false));

        var tips = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Text = Tricks, Height = 300, Width = 360, WordWrap = true, ScrollBars = ScrollBars.Vertical };
        var good = Ui.Card("Good to know", false, tips);
        foreach (var c in new Control[] { check, fix, net, good }) { c.Dock = DockStyle.None; c.Width = 410; c.Margin = new Padding(0, 0, 10, 10); }
        var groups = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top };
        groups.Controls.AddRange(new Control[] { check, fix, net, good });

        var top = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        top.Controls.Add(groups);
        top.Controls.Add(header);
        _findings.SelectedIndexChanged += (_, _) =>
        {
            if (_findings.SelectedItems.Count == 1 && _findings.SelectedItems[0].Tag is Finding f)
                _output.Text = $"{f.Severity}: {f.Title}\r\n\r\n{f.Explanation}\r\n\r\nWhat to do: {(f.Action.Length > 0 ? f.Action : "nothing")}";
        };
        var results = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 10 };
        results.Panel1.Controls.Add(Ui.Card("Findings", true, _findings));
        results.Panel2.Controls.Add(Ui.Card("Details", true, _output));
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
        split.Panel1.Controls.Add(top);
        split.Panel2.Controls.Add(results);
        Controls.Add(split);
        HandleCreated += (_, _) =>
        {
            try { split.SplitterDistance = Math.Max(260, split.Height * 62 / 100); results.SplitterDistance = Math.Max(300, results.Width * 55 / 100); } catch { }
        };
        UpdateTarget();
    }

    /// <summary>Ping or trace an address that the scan did not find.</summary>
    private Task ByIp(Func<IPAddress, Form> window)
    {
        if (Target() is not { } ip) return NoDevice();
        var w = window(ip);
        w.Show(FindForm());
        return Task.CompletedTask;
    }

    private Task NoDevice()
    {
        _output.Text = "Pick a device at the top first (or press \"Use the selected device\").";
        return Task.CompletedTask;
    }

    private void FillTargets()
    {
        string current = _target.Text;
        _target.Items.Clear();
        foreach (var d in _shell.ScannedDevices.OrderBy(d => Ipv4.ToUInt(d.Ip)))
            _target.Items.Add($"{d.Ip}   {d.CategoryText}  {d.Description}".TrimEnd());
        _target.Text = current;
    }

    private void SetTarget(IPAddress ip)
    {
        var d = _shell.ScannedDevices.FirstOrDefault(x => x.Ip.Equals(ip));
        _target.Text = d != null ? $"{d.Ip}   {d.CategoryText}  {d.Description}".TrimEnd() : ip.ToString();
    }

    private Device? PickedDevice() => Target() is { } ip ? _shell.ScannedDevices.FirstOrDefault(d => d.Ip.Equals(ip)) : null;

    private void UpdateTarget()
    {
        var ip = Target();
        var d = PickedDevice();
        _targetNote.Text = ip == null
            ? (_target.Text.Trim().Length == 0 ? "No device picked: the network tools still work." : "That is not an IP address.")
            : d == null ? $"{ip} was not found by the last scan: ping, trace and the port check still work."
            : $"{CameraFinder.Core.Health.PlainStatus.Article(d.Category)}{(d.Vendor != null ? $" ({d.Vendor})" : "")}{(d.Mac != null ? $", MAC {d.Mac}" : "")}.";
        bool camera = d?.Kind == DeviceKind.Camera;
        foreach (var (b, needs, camOnly) in _deviceButtons)
        {
            b.Enabled = !needs || (d != null || ip != null && !camOnly) && (!camOnly || camera);
        }
    }

    public override void Activated()
    {
        if (_target.Text.Length == 0 && _shell.SelectedDevice is { } d) SetTarget(d.Ip);
        UpdateTarget();
        if (_findings.Items.Count == 0) RunDiagnosis();
    }

    /// <summary>Diagnose one device (from the device list's menu).</summary>
    public void Diagnose(IPAddress ip) { SetTarget(ip); RunDiagnosis(); }

    /// <summary>The IP at the start of the device box ("192.168.1.64   Camera  DS-2CD…").</summary>
    private IPAddress? Target() =>
        RequestIp(_target.Text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "") is { } ip ? ip : null;

    private static IPAddress? RequestIp(string s) =>
        s.Count(c => c == '.') == 3 && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? ip : null;

    private void RunDiagnosis()
    {
        var input = NetworkDiagnostics.Collect(_shell.ChosenAdapter?.Id, _shell.ScannedDevices, Target(),
            _shell.Services.NetworkStatus.Addresses.Select(a => a.Ip).ToList());
        var findings = NetworkDiagnostics.Analyze(input);
        _findings.BeginUpdate();
        _findings.Items.Clear();
        foreach (var f in findings)
        {
            var item = Ui.Item(f, f.Severity switch { Severity.Problem => "Problem", Severity.Warning => "Warning", Severity.Info => "Info", _ => "OK" },
                f.Title, f.Explanation, f.Action);
            item.ForeColor = f.Severity switch { Severity.Problem => Theme.Bad, Severity.Warning => Theme.Warn, Severity.Ok => Theme.Good, _ => Theme.Text };
            _findings.Items.Add(item);
        }
        _findings.EndUpdate();
        _output.Text = findings.Count == 0 ? "Nothing to report." : "Select a finding to read it in full.";
        _shell.Log($"Diagnosis: {findings.Count(f => f.Severity == Severity.Problem)} problem(s), {findings.Count(f => f.Severity == Severity.Warning)} warning(s).");
    }

    private IPAddress? SourceFor(IPAddress ip) =>
        _shell.ChosenAdapter is { } a ? Reach.SourceFor(_shell.Services.NetworkStatus.Apply(Adapter.List().FirstOrDefault(x => x.Id == a.Id) ?? a), ip) : null;

    private void ShowPorts()
    {
        if (PickedDevice() is not { } d) { _output.Text = Target() == null ? "Pick a device at the top first." : "That device was not found by the last scan: use Check a port."; return; }
        int[] ports;
        lock (d) ports = d.OpenPorts.OrderBy(p => p).ToArray();
        var sb = new StringBuilder($"Open ports on {d.Ip} (from the scan)\r\n\r\n");
        if (ports.Length == 0) sb.AppendLine("None found. The device may block port scans, or it was found only by its MAC address.");
        foreach (int p in ports) sb.AppendLine($"{p,6}  {PortName(p)}");
        _output.Text = sb.ToString();
    }

    private static string PortName(int p) => p switch
    {
        21 => "FTP (file transfer)", 22 => "SSH (remote console)", 23 => "Telnet (old remote console, not secure)", 80 => "Web page (HTTP)",
        443 => "Web page (HTTPS, secure)", 554 => "Video stream (RTSP)", 8000 => "Hikvision SDK / web", 37777 => "Dahua SDK",
        8080 => "Web page (alternative port)", 8443 => "Web page (HTTPS, alternative port)", 161 => "SNMP (network monitoring)",
        3702 => "ONVIF discovery", 1883 => "MQTT", 502 => "Modbus (industrial)", 102 => "Siemens S7 (industrial)", 44818 => "EtherNet/IP (industrial)",
        3389 => "Remote Desktop", 445 => "Windows file sharing", 139 => "Windows file sharing (old)", 9100 => "Printing (RAW)", 631 => "Printing (IPP)",
        5000 => "Synology / UPnP / web", 7070 => "Video (alternative RTSP)", 8554 => "Video (alternative RTSP)", 10001 => "Kantech / serial-over-IP",
        _ => "",
    };

    private async Task CheckPortAsync()
    {
        if (Target() is not { } ip) { _output.Text = "Pick a device at the top first."; return; }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is < 1 or > 65535) { _output.Text = "Type a port number 1-65535."; return; }
        _output.Text = $"Connecting to {ip}:{port}…";
        var source = SourceFor(ip);
        var (open, ms, error) = await NetworkDiagnostics.TcpCheckAsync(ip, port, source, TimeSpan.FromSeconds(3), CancellationToken.None);
        _output.Text = open
            ? $"{ip}:{port} is OPEN (connected in {ms} ms{(source != null ? $" from {source}" : "")})."
            : $"{ip}:{port} is not reachable: {error} ({ms} ms).{(source == null ? "\r\n\r\nThe laptop has no address in this device's range: start isolated mode (Network Manager)." : "")}";
    }

    private void ShowArp()
    {
        var sb = new StringBuilder("Neighbor (ARP) table - devices this laptop has talked to recently\r\n\r\n");
        var names = AdapterIndexNames();
        foreach (var n in NeighborTable.Read(0).OrderBy(n => n.InterfaceIndex).ThenBy(n => n.Ip.ToString()))
            sb.AppendLine($"{n.Ip,-40} {n.Mac,-18} {OuiDatabase.Default.Lookup(n.Mac) ?? "",-30} {names.GetValueOrDefault(n.InterfaceIndex, "if " + n.InterfaceIndex)}");
        _output.Text = sb.ToString();
    }

    private void ShowRoutes()
    {
        var names = AdapterIndexNames();
        var sb = new StringBuilder("IPv4 routes (default routes first; the lowest metric wins)\r\n\r\n");
        sb.AppendLine($"{"Destination",-20} {"Next hop",-16} {"Metric",7}  Adapter");
        foreach (var r in RouteTable.Read().OrderByDescending(r => r.IsDefault).ThenBy(r => r.Metric))
            sb.AppendLine($"{r.Destination + "/" + r.Prefix,-20} {(r.NextHop == "0.0.0.0" ? "on-link" : r.NextHop),-16} {r.Metric,7}  {names.GetValueOrDefault(r.InterfaceIndex, "if " + r.InterfaceIndex)}");
        _output.Text = sb.ToString();
    }

    private void ShowAdapters()
    {
        var sb = new StringBuilder();
        foreach (var c in AdapterConfig.ReadAll())
        {
            sb.AppendLine($"{c.Name}  ({c.Description})");
            sb.AppendLine($"  {(c.IsWired ? "Ethernet" : "Wi-Fi")}, {(c.Up ? "link up " + c.SpeedText : "no link")}, MAC {c.Mac}, MTU {c.Mtu}");
            sb.AppendLine($"  {(c.Dhcp ? "DHCP" : "Static")}: {string.Join(", ", c.Addresses.Select(a => $"{a.Ip}/{a.Prefix} ({a.Origin})"))}");
            sb.AppendLine($"  Gateway: {(c.Gateways.Count == 0 ? "none" : string.Join(", ", c.Gateways))}   DNS: {(c.Dns.Count == 0 ? "none" : string.Join(", ", c.Dns))}");
            sb.AppendLine();
        }
        _output.Text = sb.ToString();
    }

    private static Dictionary<int, string> AdapterIndexNames()
    {
        var d = new Dictionary<int, string>();
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                try { if (n.GetIPProperties().GetIPv4Properties() is { } p) d[p.Index] = n.Name; } catch { }
            }
        }
        catch { }
        return d;
    }

    private string Report()
    {
        var sb = new StringBuilder($"Camera Finder diagnosis {DateTime.Now:yyyy-MM-dd HH:mm}\r\n\r\n");
        foreach (ListViewItem i in _findings.Items)
            if (i.Tag is Finding f) sb.AppendLine($"[{f.Severity}] {f.Title}\r\n  {f.Explanation}\r\n  To do: {f.Action}\r\n");
        return sb.ToString();
    }
}
