using System.Net;
using System.Text;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Device &amp; Network Diagnosis: the checks and fixes, out of the device panel so that stays simple. Pick a device at
/// the top, then one of four tabs:
/// - This device: quick checks (check again, ping, path, port) and its live measurements (video bandwidth, delay,
///   switch port, path, full diagnosis).
/// - Fix cameras: change IP, set clock, restart, several cameras at once.
/// - Network: diagnosis of cable, addresses, DHCP and conflicts; speed test; ARP, routes, adapters.
/// - Tips: short tricks for the usual problems on site.
/// </summary>
internal sealed class DiagnosticsPage : Page
{
    private readonly IShell _shell;
    private readonly ComboBox _target = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(3, 4, 3, 3) };
    private readonly TextBox _port = Ui.Box(60, "Port");
    private readonly Label _targetNote = Ui.Text("", secondary: true);
    private readonly FluentListView _findings = Ui.Table(("", 9), ("Finding", 30), ("What it means", 36), ("What to do", 25));
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
    private readonly TextBox _deviceOutput = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 0, Width = 600, Visible = false };
    private readonly List<(FluentButton Button, bool NeedsDevice, bool CameraOnly)> _deviceButtons = new();
    private readonly TabStrip _tabs = new();
    private readonly Dictionary<string, Control> _pages = new();
    private const string TabDevice = "This device", TabFix = "Fix cameras", TabNetwork = "Network", TabTips = "Tips";

    public override string Title => "Device & Network Diagnosis";
    public override string NavTitle => "Diagnosis";
    public override string Glyph => "\uE9D9"; // diagnostic

    private const string Tricks =
        "Device not found?\r\n   Make sure the laptop's cable is in the same switch or VLAN, then Scan. Isolated mode (Network Manager) reaches devices in any address range.\r\n\r\n" +
        "A device shows only a MAC address, no IP?\r\n   It is asking for an address: right-click it in Device Discovery → Give it an address (DHCP).\r\n\r\n" +
        "The camera's web page asks for a plugin (webplugin.exe…)?\r\n   Use Live view in the device panel, or open its page in compatibility mode.\r\n\r\n" +
        "Live view says \"needs login\"?\r\n   Press Log in in the device panel: the same user name and password as its web page.\r\n\r\n" +
        "Wrong time on recordings?\r\n   Fix cameras → Set the clock, best to a time server (most recorders are one).\r\n\r\n" +
        "Video smears or freezes?\r\n   This device → look at the switch port: errors there mean a bad cable or port. A link at 10 or 100 Mbit/s usually means a bad termination.\r\n\r\n" +
        "Two devices with the same IP (conflict)?\r\n   Network → Diagnose the network names both MAC addresses. Change one with Fix cameras → Change IP address.\r\n\r\n" +
        "Camera not recording?\r\n   Select the recorder: its Channels tab shows every channel that is not recorded.\r\n\r\n" +
        "Lost a camera's password?\r\n   Use the maker's reset (button or tool). Camera Finder never tries to guess passwords.";

    public DiagnosticsPage(IShell shell)
    {
        _shell = shell;
        _port.Text = "80";

        // Which device: the one selected in Device Discovery, or any address.
        _target.DropDown += (_, _) => FillTargets();
        _target.TextChanged += (_, _) => UpdateTarget();
        _target.SelectionChangeCommitted += (_, _) => BeginInvoke(() => { if (PickedDevice() is { } d) _shell.SelectQuietly(d); });
        _target.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && PickedDevice() is { } d) { e.SuppressKeyPress = true; _shell.SelectQuietly(d); } };
        var header = Ui.Card(null, false,
            Ui.Row(Ui.Caption("Device"), _target, _targetNote),
            _tabs);
        header.Margin = new Padding(0, 0, 0, 6);

        FluentButton Btn(string text, Func<Task> run, bool needsDevice = true, bool cameraOnly = false, bool primary = false)
        {
            var b = Ui.Btn(text, primary, 100);
            b.Click += async (_, _) =>
            {
                try { await run(); }
                catch (Exception ex) { Say($"{text}: {ex.Message}"); }
            };
            if (needsDevice) _deviceButtons.Add((b, true, cameraOnly));
            return b;
        }
        FlowLayoutPanel Tool(string text, string what, Func<Task> run, bool needsDevice = true, bool cameraOnly = false, bool primary = false)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            var b = Btn(text, run, needsDevice, cameraOnly, primary);
            b.MinimumSize = new Size(210, 32);
            row.Controls.Add(b);
            row.Controls.Add(new Label { Text = what, AutoSize = true, MaximumSize = new Size(420, 0), Tag = "secondary", Margin = new Padding(8, 8, 0, 0) });
            return row;
        }
        Task Dev(DeviceTool t) => PickedDevice() is { } d ? _shell.RunDeviceToolAsync(d, t) : NoDevice();
        void Page(string name, Control content)
        {
            content.Dock = DockStyle.Fill;
            content.Visible = false;
            _pages[name] = content;
            _tabs.Add(name);
        }

        // This device: quick checks in one row, then its live measurements (from the device panel).
        var quick = Ui.Row(
            Btn("Check again", () => Dev(DeviceTool.Reconnect), primary: true),
            Btn("Ping", () => PickedDevice() != null ? Dev(DeviceTool.Ping) : ByIp(ip => new PingWindow(new IcmpPinger(), ip, SourceFor(ip), "", FindForm()))),
            Btn("Trace the path", () => PickedDevice() != null ? Dev(DeviceTool.Trace) : ByIp(ip => new TraceWindow(new CameraFinder.Core.Health.IcmpHopProber(), ip, SourceFor(ip), "", FindForm()))),
            Btn("Open ports", () => { ShowPorts(); return Task.CompletedTask; }),
            Btn("Check port", () => CheckPortAsync()), _port,
            Btn("Compatibility mode", () => Dev(DeviceTool.Compatibility)));
        var deviceTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12, 8, 12, 0) };
        deviceTop.Controls.AddRange(new Control[] { quick, _deviceOutput });
        var devicePage = new Panel();
        var measurements = _shell.DeviceMeasurements;
        measurements.Dock = DockStyle.Fill;
        var measureHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 0, 0) };
        measureHost.Controls.Add(measurements);
        devicePage.Controls.Add(measureHost);
        devicePage.Controls.Add(deviceTop);
        Page(TabDevice, devicePage);

        // Fix cameras.
        var fixPage = new Panel { AutoScroll = true };
        fixPage.Controls.Add(Ui.Card(null, false,
            Ui.Text("Changes made over ONVIF with the camera's login. Works with any brand that supports ONVIF.", secondary: true),
            Tool("Change IP address…", "Give the picked camera a new address, mask and gateway, or DHCP.", () => Dev(DeviceTool.ChangeAddress), cameraOnly: true, primary: true),
            Tool("Set the clock…", "To this laptop's time now, or keep it right with a time server.", () => Dev(DeviceTool.SetClock), cameraOnly: true),
            Tool("Restart the camera…", "It is back in about a minute.", () => Dev(DeviceTool.Restart), cameraOnly: true),
            Tool("IPs of several cameras…", "New addresses in order from a first one, skipping used ones.", () => _shell.BatchCamerasAsync(clocks: false), needsDevice: false),
            Tool("Clocks of several cameras…", "Set them all to this laptop's time.", () => _shell.BatchCamerasAsync(clocks: true), needsDevice: false)));
        Page(TabFix, fixPage);

        // Network.
        _findings.SelectedIndexChanged += (_, _) =>
        {
            if (_findings.SelectedItems.Count == 1 && _findings.SelectedItems[0].Tag is Finding f)
                _output.Text = $"{f.Severity}: {f.Title}\r\n\r\n{f.Explanation}\r\n\r\nWhat to do: {(f.Action.Length > 0 ? f.Action : "nothing")}";
        };
        var netTools = Ui.Row(
            Btn("Diagnose the network", () => { RunDiagnosis(); return Task.CompletedTask; }, needsDevice: false, primary: true),
            Btn("Speed test (iperf3)…", () => { new SpeedTestWindow(FindForm()).Show(FindForm()); return Task.CompletedTask; }, needsDevice: false),
            Btn("Neighbours (ARP)", () => { ShowArp(); return Task.CompletedTask; }, needsDevice: false),
            Btn("Routes", () => { ShowRoutes(); return Task.CompletedTask; }, needsDevice: false),
            Btn("Adapters", () => { ShowAdapters(); return Task.CompletedTask; }, needsDevice: false),
            Btn("Copy report", () => { Ui.Copy(Report()); return Task.CompletedTask; }, needsDevice: false));
        netTools.Padding = new Padding(12, 8, 12, 4);
        var results = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 10 };
        results.Panel1.Controls.Add(Ui.Card("Findings", true, _findings));
        results.Panel2.Controls.Add(Ui.Card("Details", true, _output));
        var netPage = new Panel();
        netPage.Controls.Add(results);
        netPage.Controls.Add(netTools);
        Page(TabNetwork, netPage);
        HandleCreated += (_, _) => { try { results.SplitterDistance = Math.Max(300, results.Width * 55 / 100); } catch { } };

        // Tips.
        var tips = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Text = Tricks, WordWrap = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        var tipsPage = new Panel { Padding = new Padding(16, 12, 16, 12) };
        tipsPage.Controls.Add(tips);
        Page(TabTips, tipsPage);

        foreach (var pg in _pages.Values) Controls.Add(pg);
        Controls.Add(header);
        _tabs.Selected += name => { foreach (var (n, pg) in _pages) pg.Visible = n == name; };
        _tabs.Select(TabDevice);
        UpdateTarget();
    }

    /// <summary>Opens the page on "This device" with this device picked (and selected, so its checks run).</summary>
    public void ShowDevice(Device d)
    {
        SetTarget(d.Ip);
        _tabs.Select(TabDevice);
    }

    /// <summary>A short result of a device tool (ports, port check), above the measurements.</summary>
    private void Say(string text)
    {
        if (_tabs.Current == TabNetwork) { _output.Text = text; return; }
        _deviceOutput.Text = text;
        int lines = Math.Clamp(text.Split('\n').Length, 2, 10);
        _deviceOutput.Height = lines * (_deviceOutput.Font.Height + 2) + 8;
        _deviceOutput.Width = Math.Max(400, Width - 60);
        _deviceOutput.Visible = true;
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
        Say("Pick a device at the top first.");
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
        // Follow the device selected in Device Discovery: its live measurements are the ones shown here.
        if (_shell.SelectedDevice is { } d && !d.Ip.Equals(Target())) SetTarget(d.Ip);
        UpdateTarget();
        if (_findings.Items.Count == 0) RunDiagnosis();
    }

    /// <summary>Diagnose one device (from the device list's menu).</summary>
    public void Diagnose(IPAddress ip) { SetTarget(ip); _tabs.Select(TabDevice); }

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
        if (PickedDevice() is not { } d) { Say(Target() == null ? "Pick a device at the top first." : "That device was not found by the last scan: use Check port."); return; }
        int[] ports;
        lock (d) ports = d.OpenPorts.OrderBy(p => p).ToArray();
        var sb = new StringBuilder($"Open ports on {d.Ip} (from the scan)\r\n\r\n");
        if (ports.Length == 0) sb.AppendLine("None found. The device may block port scans, or it was found only by its MAC address.");
        foreach (int p in ports) sb.AppendLine($"{p,6}  {PortName(p)}");
        Say(sb.ToString().TrimEnd());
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
        if (Target() is not { } ip) { Say("Pick a device at the top first."); return; }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is < 1 or > 65535) { Say("Type a port number 1-65535."); return; }
        Say($"Connecting to {ip}:{port}…");
        var source = SourceFor(ip);
        var (open, ms, error) = await NetworkDiagnostics.TcpCheckAsync(ip, port, source, TimeSpan.FromSeconds(3), CancellationToken.None);
        Say(open
            ? $"{ip}:{port} is OPEN (connected in {ms} ms{(source != null ? $" from {source}" : "")})."
            : $"{ip}:{port} is not reachable: {error} ({ms} ms).{(source == null ? "\r\n\r\nThe laptop has no address in this device's range: start isolated mode (Network Manager)." : "")}");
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
