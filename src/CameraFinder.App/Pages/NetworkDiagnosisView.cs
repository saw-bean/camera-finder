using System.Net;
using System.Text;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Network → Diagnosis: cable, addresses, DHCP and conflicts in plain words; the neighbour (ARP) table, routes and
/// adapters; and ping, trace or a port check to any address (also ones the scan did not find).
/// </summary>
internal sealed class NetworkDiagnosisView : Panel
{
    private readonly IShell _shell;
    private readonly FluentListView _findings = Ui.Table(("", 9), ("Finding", 30), ("What it means", 36), ("What to do", 25));
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
    private readonly TextBox _address = Ui.Box(150, "Any IP address");
    private readonly TextBox _port = Ui.Box(60, "Port");
    private bool _ran;

    public NetworkDiagnosisView(IShell shell)
    {
        _shell = shell;
        Dock = DockStyle.Fill;
        _port.Text = "80";
        _findings.EmptyText = "Press Diagnose the network: the cable, addresses, DHCP, conflicts and gateways, each with what to do.";
        FluentButton Btn(string text, Action run, bool primary = false)
        {
            var b = Ui.Btn(text, primary, 100);
            b.Click += (_, _) => { try { run(); } catch (Exception ex) { _output.Text = $"{text}: {ex.Message}"; } };
            return b;
        }
        _findings.SelectedIndexChanged += (_, _) =>
        {
            if (_findings.SelectedItems.Count == 1 && _findings.SelectedItems[0].Tag is Finding f)
                _output.Text = $"{f.Severity}: {f.Title}\r\n\r\n{f.Explanation}\r\n\r\nWhat to do: {(f.Action.Length > 0 ? f.Action : "nothing")}";
        };
        var tools = Ui.Row(
            Btn("Diagnose the network", RunDiagnosis, primary: true),
            Btn("Neighbours (ARP)", ShowArp),
            Btn("Routes", ShowRoutes),
            Btn("Adapters", ShowAdapters),
            Btn("Copy report", () => Ui.Copy(Report())));
        var anyAddress = Ui.Row(Ui.Caption("Any address"), _address,
            Btn("Ping", () => ByIp(ip => new PingWindow(new IcmpPinger(), ip, SourceFor(ip), "", FindForm()))),
            Btn("Trace the path", () => ByIp(ip => new TraceWindow(new CameraFinder.Core.Health.IcmpHopProber(), ip, SourceFor(ip), "", FindForm()))),
            Btn("Check port", () => _ = CheckPortAsync()), _port);
        tools.Padding = new Padding(0, 10, 0, 0);
        anyAddress.Padding = new Padding(0, 0, 0, 6);
        var results = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 10 };
        results.Panel1.Controls.Add(Ui.Card("Findings", true, _findings));
        results.Panel2.Controls.Add(Ui.Card("Details", true, _output));
        Controls.Add(results);
        Controls.Add(anyAddress);
        Controls.Add(tools);
        HandleCreated += (_, _) => { try { results.SplitterDistance = Math.Max(300, results.Width * 55 / 100); } catch { } };
        _address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = CheckPortAsync(); } };
    }

    /// <summary>Runs the diagnosis the first time the tab is shown.</summary>
    public void Shown() { if (!_ran) RunDiagnosis(); }

    private void RunDiagnosis()
    {
        _ran = true;
        var input = NetworkDiagnostics.Collect(_shell.ChosenAdapter?.Id, _shell.ScannedDevices, null,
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
        _shell.Log($"Network diagnosis: {findings.Count(f => f.Severity == Severity.Problem)} problem(s), {findings.Count(f => f.Severity == Severity.Warning)} warning(s).");
    }

    private IPAddress? Address()
    {
        string s = _address.Text.Trim();
        return s.Count(c => c == '.') == 3 && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? ip : null;
    }

    private void ByIp(Func<IPAddress, Form> window)
    {
        if (Address() is not { } ip) { _output.Text = "Type an IPv4 address such as 192.168.1.64 first."; _address.Focus(); return; }
        window(ip).Show(FindForm());
    }

    private IPAddress? SourceFor(IPAddress ip) =>
        _shell.ChosenAdapter is { } a ? Reach.SourceFor(_shell.Services.NetworkStatus.Apply(Adapter.List().FirstOrDefault(x => x.Id == a.Id) ?? a), ip) : null;

    private async Task CheckPortAsync()
    {
        if (Address() is not { } ip) { _output.Text = "Type an IPv4 address such as 192.168.1.64 first."; _address.Focus(); return; }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is < 1 or > 65535) { _output.Text = "Type a port number 1-65535."; return; }
        _output.Text = $"Connecting to {ip}:{port}…";
        var source = SourceFor(ip);
        var (open, ms, error) = await NetworkDiagnostics.TcpCheckAsync(ip, port, source, TimeSpan.FromSeconds(3), CancellationToken.None);
        _output.Text = open
            ? $"{ip}:{port} is OPEN (connected in {ms} ms{(source != null ? $" from {source}" : "")})."
            : $"{ip}:{port} is not reachable: {error} ({ms} ms).{(source == null ? "\r\n\r\nThe laptop has no address in this device's range: start isolated mode (Network → Connection)." : "")}";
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
        var sb = new StringBuilder($"Camera Finder network diagnosis {DateTime.Now:yyyy-MM-dd HH:mm}\r\n\r\n");
        foreach (ListViewItem i in _findings.Items)
            if (i.Tag is Finding f) sb.AppendLine($"[{f.Severity}] {f.Title}\r\n  {f.Explanation}\r\n  To do: {f.Action}\r\n");
        return sb.ToString();
    }
}
