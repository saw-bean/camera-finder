using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Discovery;

/// <summary>What step 4 of the scan checks on each device, and how long it waits.</summary>
public sealed record EnrichOptions
{
    /// <summary>TCP ports checked on every device (see <see cref="DeviceEnricher.DefaultPorts"/>).</summary>
    public IReadOnlyList<int> Ports { get; init; } = DeviceEnricher.DefaultPorts;
    public TimeSpan PortTimeout { get; init; } = TimeSpan.FromMilliseconds(900);
    /// <summary>Read NetBIOS names and reverse DNS.</summary>
    public bool Names { get; init; } = true;
    /// <summary>SNMP v2c read community to ask with, or null for no SNMP (the default: no guessing of communities).</summary>
    public string? SnmpCommunity { get; init; }
}

/// <summary>
/// Adds details to a found device: which ports are open, the web page title and server name, the UPnP description,
/// service greetings, whether 554 is really RTSP, its name. Read-only: it never logs in or sends credentials.
/// </summary>
public sealed class DeviceEnricher : IDisposable
{
    /// <summary>
    /// Web (80, 443, 8080, 8443), video (554 RTSP, 8000 camera SDK), management (21 FTP, 22 SSH, 23 Telnet),
    /// industrial (102 S7, 502 Modbus, 4840 OPC UA, 20000 DNP3, 44818 EtherNet/IP), printers (515, 631, 9100),
    /// computers (445, 3389), IoT (1883 MQTT).
    /// </summary>
    public static readonly int[] DefaultPorts = { 21, 22, 23, 80, 102, 443, 445, 502, 515, 554, 631, 1883, 3389, 4840, 8000, 8080, 8443, 9100, 20000, 44818 };

    /// <summary>Kept for older callers: the web/video ports.</summary>
    public static readonly int[] Ports = { 80, 443, 554, 8000, 8080 };

    private readonly EnrichOptions _options;

    public DeviceEnricher(EnrichOptions? options = null) => _options = options ?? new EnrichOptions();

    // One client per laptop address to send from (null = the laptop's normal address).
    private readonly ConcurrentDictionary<string, HttpClient> _clients = new();

    private HttpClient ClientFor(IPAddress? source) => _clients.GetOrAdd(source?.ToString() ?? "", _ =>
    {
        var handler = BoundSocket.Http(source);
        // Devices use self-signed certificates. We only read the page title, never send credentials.
        handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true };
        handler.AllowAutoRedirect = true;
        handler.MaxAutomaticRedirections = 3;
        handler.UseCookies = false;
        handler.UseProxy = false;
        handler.ConnectTimeout = TimeSpan.FromSeconds(3);
        var http = new HttpClient(handler) { Timeout = RequestTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CameraFinder/1.0");
        return http;
    });

    /// <param name="source">The laptop address to connect from: the temporary address in the device's range, if any.</param>
    public async Task EnrichAsync(Device d, string? ssdpDescriptionUrl, CancellationToken ct, IPAddress? source = null)
    {
        var http = ClientFor(source);
        var open = await OpenPortsAsync(d.Ip, _options.Ports, _options.PortTimeout, ct, source);
        lock (d) foreach (var p in open) d.OpenPorts.Add(p);

        var extras = new List<Task>();
        foreach (int port in IdentityProbes.BannerPorts.Where(open.Contains))
            extras.Add(Task.Run(async () =>
            {
                var banner = await IdentityProbes.BannerAsync(d.Ip, port, source, TimeSpan.FromSeconds(2), ct);
                if (banner != null) lock (d) d.Banners[port] = banner;
            }, ct));
        if (open.Contains(554))
            extras.Add(Task.Run(async () =>
            {
                var (rtsp, server) = await IdentityProbes.RtspOptionsAsync(d.Ip, 554, source, TimeSpan.FromSeconds(3), ct);
                lock (d) { d.RtspConfirmed |= rtsp; d.RtspServer ??= server; }
            }, ct));
        if (_options.Names)
            extras.Add(Task.Run(async () =>
            {
                var name = await IdentityProbes.NetbiosNameAsync(d.Ip, source, TimeSpan.FromSeconds(1), ct)
                    ?? await IdentityProbes.ReverseDnsAsync(d.Ip, TimeSpan.FromSeconds(1.5), ct);
                if (name != null) lock (d) d.Hostname ??= name;
            }, ct));
        if (_options.SnmpCommunity is { Length: > 0 } community)
            extras.Add(Task.Run(async () =>
            {
                var vars = await new CameraFinder.Core.Health.SnmpClient { Timeout = TimeSpan.FromSeconds(1) }
                    .GetAsync(d.Ip, community, new[] { "1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.2.0", "1.3.6.1.2.1.1.5.0" }, source, ct);
                if (vars == null) return;
                lock (d)
                {
                    d.SnmpDescription ??= vars.FirstOrDefault(v => v.Oid == "1.3.6.1.2.1.1.1.0")?.Text;
                    d.SnmpObjectId ??= vars.FirstOrDefault(v => v.Oid == "1.3.6.1.2.1.1.2.0")?.Text;
                    d.Hostname ??= vars.FirstOrDefault(v => v.Oid == "1.3.6.1.2.1.1.5.0")?.Text is { Length: > 0 } n ? n : null;
                }
            }, ct));

        string? url = PickWebUrl(d.Ip, open);
        if (url != null)
        {
            d.WebUrl = url;
            var (title, server) = await ReadPageAsync(http, url, ct);
            d.WebTitle ??= title;
            d.Server ??= server;
        }

        if (ssdpDescriptionUrl != null && Uri.TryCreate(ssdpDescriptionUrl, UriKind.Absolute, out var u)
            && IPAddress.TryParse(u.Host, out var host) && host.Equals(d.Ip))
        {
            try
            {
                string xml = await GetLimitedAsync(http, ssdpDescriptionUrl, 64 * 1024, ct);
                var (name, mfr, model) = SsdpProbe.ParseDescription(xml);
                d.Name ??= name;
                d.Model ??= model;
                if (mfr != null && d.Vendor == null) d.Vendor = mfr;
            }
            catch { /* description not reachable */ }
        }

        try { await Task.WhenAll(extras); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        lock (d)
        {
            d.OsHint ??= IdentityProbes.OsFrom(d.Banners.Values.Append(d.Server).Append(d.SnmpDescription));
            d.LastSeen = DateTime.Now;
        }
    }

    public static string? PickWebUrl(IPAddress ip, ICollection<int> open)
    {
        if (open.Contains(80)) return $"http://{ip}/";
        if (open.Contains(443)) return $"https://{ip}/";
        if (open.Contains(8080)) return $"http://{ip}:8080/";
        if (open.Contains(8443)) return $"https://{ip}:8443/";
        return null;
    }

    public static async Task<List<int>> OpenPortsAsync(IPAddress ip, IEnumerable<int> ports, TimeSpan timeout, CancellationToken ct, IPAddress? source = null)
    {
        var checks = ports.Select(async port =>
        {
            using var client = BoundSocket.Tcp(source);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                await client.ConnectAsync(ip, port, cts.Token);
                return (port, open: true);
            }
            catch { return (port, open: false); }
        });
        var results = await Task.WhenAll(checks);
        return results.Where(r => r.open).Select(r => r.port).OrderBy(p => p).ToList();
    }

    /// <summary>
    /// Whole-request limit. HttpClient.Timeout only covers the headers when reading with ResponseHeadersRead, so a
    /// device that sends its page very slowly would otherwise hold up the scan forever.
    /// </summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static async Task<(string? Title, string? Server)> ReadPageAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(RequestTimeout);
            ct = limit.Token;
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            string? server = resp.Headers.Server.Count > 0 ? resp.Headers.Server.ToString() : null;
            string html = await ReadLimitedAsync(resp, 64 * 1024, ct);
            return (ExtractTitle(html), server);
        }
        catch { return (null, null); }
    }

    private static async Task<string> GetLimitedAsync(HttpClient http, string url, int max, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestTimeout);
        ct = limit.Token;
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        return await ReadLimitedAsync(resp, max, ct);
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage resp, int max, CancellationToken ct)
    {
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        var buf = new byte[max];
        int total = 0, n;
        while (total < max && (n = await s.ReadAsync(buf.AsMemory(total, max - total), ct)) > 0) total += n;
        return Encoding.UTF8.GetString(buf, 0, total);
    }

    /// <summary>
    /// Text of the first &lt;title&gt; element, whitespace collapsed, at most 80 characters.
    /// Plain index search, not a backtracking regex: a hostile or broken page must not hang the scan.
    /// </summary>
    public static string? ExtractTitle(string html)
    {
        int open = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase);
        while (open >= 0)
        {
            int after = open + "<title".Length;
            if (after < html.Length && (html[after] == '>' || char.IsWhiteSpace(html[after]))) break;
            open = html.IndexOf("<title", after, StringComparison.OrdinalIgnoreCase);
        }
        if (open < 0) return null;
        int gt = html.IndexOf('>', open);
        if (gt < 0) return null;
        int close = html.IndexOf("</title", gt + 1, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return null;
        string t = WebUtility.HtmlDecode(WhitespaceRun.Replace(html[(gt + 1)..close], " ")).Trim();
        return t.Length == 0 ? null : t.Length > 80 ? t[..80] : t;
    }

    private static readonly Regex WhitespaceRun = new(@"\s+", RegexOptions.Compiled);

    public void Dispose() { foreach (var c in _clients.Values) c.Dispose(); }
}
