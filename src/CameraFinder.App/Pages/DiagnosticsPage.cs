using System.Net;
using System.Text;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Network diagnostics: a check of the cable, addresses, DHCP, conflicts, overlapping ranges and gateways, with what
/// each finding means and what to do; plus ping, TCP port check, and the ARP, route and adapter tables.
/// </summary>
internal sealed class DiagnosticsPage : Page
{
    private readonly IShell _shell;
    private readonly TextBox _target = Ui.Box(150, "Device IP (optional)");
    private readonly TextBox _port = Ui.Box(70, "Port");
    private readonly FluentListView _findings = Ui.Table(("", 9), ("Finding", 30), ("What it means", 36), ("What to do", 25));
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };

    public override string Title => "Network Diagnostics";
    public override string Glyph => ""; // diagnostic

    public DiagnosticsPage(IShell shell)
    {
        _shell = shell;
        var run = Ui.Btn("Run diagnosis", primary: true);
        var ping = Ui.Btn("Ping");
        var tcp = Ui.Btn("Check port");
        var arp = Ui.Btn("ARP table");
        var routes = Ui.Btn("Routes");
        var adapters = Ui.Btn("Adapters");
        var copy = Ui.Btn("Copy report");
        run.Click += (_, _) => RunDiagnosis();
        ping.Click += (_, _) => Ping();
        tcp.Click += async (_, _) => await CheckPortAsync();
        arp.Click += (_, _) => ShowArp();
        routes.Click += (_, _) => ShowRoutes();
        adapters.Click += (_, _) => ShowAdapters();
        copy.Click += (_, _) => Ui.Copy(Report());
        _port.Text = "80";
        _findings.SelectedIndexChanged += (_, _) =>
        {
            if (_findings.SelectedItems.Count == 1 && _findings.SelectedItems[0].Tag is Finding f)
                _output.Text = $"{f.Severity}: {f.Title}\r\n\r\n{f.Explanation}\r\n\r\nWhat to do: {(f.Action.Length > 0 ? f.Action : "nothing")}";
        };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
        split.Panel1.Controls.Add(Ui.Card("Diagnosis", true,
            Ui.Row(Ui.Caption("Device"), _target, run, ping, Ui.Caption("TCP"), _port, tcp, arp, routes, adapters, copy), _findings));
        split.Panel2.Controls.Add(Ui.Card("Details", true, _output));
        Controls.Add(split);
        HandleCreated += (_, _) => { try { split.SplitterDistance = Math.Max(200, split.Height * 55 / 100); } catch { } };
    }

    public override void Activated()
    {
        if (_target.Text.Length == 0 && _shell.SelectedDevice is { } d) _target.Text = d.Ip.ToString();
        if (_findings.Items.Count == 0) RunDiagnosis();
    }

    /// <summary>Diagnose one device (from the device list's menu).</summary>
    public void Diagnose(IPAddress ip) { _target.Text = ip.ToString(); RunDiagnosis(); }

    private IPAddress? Target() =>
        RequestIp(_target.Text.Trim()) is { } ip ? ip : null;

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

    private void Ping()
    {
        if (Target() is not { } ip) { _output.Text = "Type the device's IP address first."; return; }
        var device = _shell.ScannedDevices.FirstOrDefault(d => d.Ip.Equals(ip));
        new PingWindow(new IcmpPinger(), ip, SourceFor(ip), device?.Description ?? "", FindForm()).Show(FindForm());
    }

    private async Task CheckPortAsync()
    {
        if (Target() is not { } ip) { _output.Text = "Type the device's IP address first."; return; }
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
