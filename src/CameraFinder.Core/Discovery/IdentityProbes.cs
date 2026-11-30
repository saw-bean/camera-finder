using System.Net;
using System.Net.Sockets;
using System.Text;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Discovery;

/// <summary>
/// Small, bounded, read-only probes that tell what a device is: its NetBIOS name, the greeting a service sends on
/// connect (SSH, FTP, Telnet - nothing is sent to it), and whether port 554 is really RTSP (an OPTIONS request, which
/// needs no login). None of them logs in or sends credentials.
/// </summary>
public static class IdentityProbes
{
    /// <summary>Ports whose service speaks first: connecting and reading is enough.</summary>
    public static readonly int[] BannerPorts = { 21, 22, 23 };

    // ---------------------------------------------------------------- NetBIOS name (UDP 137 node status)

    /// <summary>NBSTAT node status request for "*" (RFC 1002 4.2.17).</summary>
    public static byte[] NetbiosRequest(ushort id)
    {
        var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x00, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0, 0x20 };
        // Encoded name "*" padded with NULs: each nibble + 'A'.
        var name = new byte[16];
        name[0] = (byte)'*';
        foreach (var c in name) { b.Add((byte)('A' + (c >> 4))); b.Add((byte)('A' + (c & 0xF))); }
        b.AddRange(new byte[] { 0x00, 0x00, 0x21, 0x00, 0x01 }); // end of name, type NBSTAT, class IN
        return b.ToArray();
    }

    /// <summary>The machine name (unique name, suffix 0x00) from a node status response, or null.</summary>
    public static string? ParseNetbios(byte[] data)
    {
        try
        {
            if (data.Length < 57 || (data[2] & 0x80) == 0) return null; // must be a response
            int pos = 12;
            while (pos < data.Length && data[pos] != 0) pos += data[pos] + 1; // skip the question name
            pos += 1 + 2 + 2 + 4 + 2; // end, type, class, TTL, rdlength
            if (pos >= data.Length) return null;
            int count = data[pos++];
            for (int i = 0; i < count && pos + 18 <= data.Length; i++, pos += 18)
            {
                string name = Encoding.ASCII.GetString(data, pos, 15).TrimEnd(' ', '\0');
                byte suffix = data[pos + 15];
                bool group = (data[pos + 16] & 0x80) != 0;
                if (suffix == 0x00 && !group && name.Length > 0 && name.All(c => c >= 0x20 && c < 0x7F)) return name;
            }
        }
        catch (IndexOutOfRangeException) { }
        return null;
    }

    public static async Task<string?> NetbiosNameAsync(IPAddress ip, IPAddress? source, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(source ?? IPAddress.Any, 0));
            var req = NetbiosRequest((ushort)Random.Shared.Next(1, 0xFFFF));
            await udp.SendAsync(req, req.Length, new IPEndPoint(ip, 137));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var r = await udp.ReceiveAsync(cts.Token);
            return r.RemoteEndPoint.Address.Equals(ip) ? ParseNetbios(r.Buffer) : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    // ---------------------------------------------------------------- reverse DNS

    public static async Task<string?> ReverseDnsAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            var done = await Task.WhenAny(lookup, Task.Delay(timeout, ct));
            if (done != lookup) return null;
            string name = (await lookup).HostName;
            return string.IsNullOrWhiteSpace(name) || name == ip.ToString() ? null : name;
        }
        catch (Exception) { return null; }
    }

    // ---------------------------------------------------------------- service greetings

    /// <summary>Connects and reads what the service sends first (up to 256 bytes, one line), sending nothing.</summary>
    public static async Task<string?> BannerAsync(IPAddress ip, int port, IPAddress? source, TimeSpan timeout, CancellationToken ct)
    {
        using var client = BoundSocket.Tcp(source);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(ip, port, cts.Token);
            var stream = client.GetStream();
            var buf = new byte[256];
            int n = await stream.ReadAsync(buf, cts.Token);
            return n <= 0 ? null : CleanBanner(buf.AsSpan(0, n).ToArray());
        }
        catch (Exception) { return null; }
    }

    /// <summary>First printable line, without Telnet option negotiation (IAC sequences) or control characters.</summary>
    public static string? CleanBanner(byte[] raw)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < raw.Length; i++)
        {
            byte b = raw[i];
            if (b == 0xFF) { i += i + 1 < raw.Length && raw[i + 1] is >= 251 and <= 254 ? 2 : 1; continue; } // IAC WILL/WONT/DO/DONT x
            if (b == '\r' || b == '\n') { if (sb.Length > 0) break; continue; }
            if (b is >= 0x20 and < 0x7F) sb.Append((char)b);
        }
        string s = sb.ToString().Trim();
        return s.Length == 0 ? null : s.Length > 120 ? s[..120] : s;
    }

    // ---------------------------------------------------------------- RTSP

    /// <summary>
    /// RTSP OPTIONS: any RTSP server answers it, usually without a login (a 401 also proves it is RTSP).
    /// Returns (isRtsp, Server header).
    /// </summary>
    public static async Task<(bool IsRtsp, string? Server)> RtspOptionsAsync(IPAddress ip, int port, IPAddress? source, TimeSpan timeout, CancellationToken ct)
    {
        using var client = BoundSocket.Tcp(source);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(ip, port, cts.Token);
            var stream = client.GetStream();
            var req = Encoding.ASCII.GetBytes($"OPTIONS rtsp://{ip}:{port}/ RTSP/1.0\r\nCSeq: 1\r\nUser-Agent: CameraFinder\r\n\r\n");
            await stream.WriteAsync(req, cts.Token);
            var buf = new byte[2048];
            int total = 0, n;
            while (total < buf.Length && (n = await stream.ReadAsync(buf.AsMemory(total), cts.Token)) > 0)
            {
                total += n;
                if (Encoding.ASCII.GetString(buf, 0, total).Contains("\r\n\r\n")) break;
            }
            return ParseRtspOptions(Encoding.ASCII.GetString(buf, 0, total));
        }
        catch (Exception) { return (false, null); }
    }

    public static (bool IsRtsp, string? Server) ParseRtspOptions(string response)
    {
        if (!response.StartsWith("RTSP/1.", StringComparison.Ordinal)) return (false, null);
        string? server = null;
        foreach (var line in response.Split("\r\n"))
            if (line.StartsWith("Server:", StringComparison.OrdinalIgnoreCase)) { server = line[7..].Trim(); break; }
        return (true, server is { Length: > 0 } ? (server.Length > 80 ? server[..80] : server) : null);
    }

    // ---------------------------------------------------------------- operating system, only when stated

    /// <summary>
    /// The operating system when a banner or header says so outright, else null. "Debian" in an SSH banner is
    /// stated; a TTL or a port pattern is a guess, and guesses are not shown.
    /// </summary>
    public static string? OsFrom(IEnumerable<string?> statements)
    {
        foreach (var raw in statements)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string s = raw.ToLowerInvariant();
            if (s.Contains("ubuntu")) return "Linux (Ubuntu)";
            if (s.Contains("debian")) return "Linux (Debian)";
            if (s.Contains("raspbian")) return "Linux (Raspberry Pi OS)";
            if (s.Contains("openwrt")) return "Linux (OpenWrt)";
            if (s.Contains("microsoft-iis") || s.Contains("microsoft-httpapi") || s.Contains("windows")) return "Windows";
            if (s.Contains("freebsd")) return "FreeBSD";
            if (s.Contains("routeros") || s.Contains("mikrotik")) return "MikroTik RouterOS";
            if (s.Contains("cisco ios")) return "Cisco IOS";
            if (s.Contains("vxworks")) return "VxWorks";
            if (s.Contains("dropbear") || s.Contains("busybox")) return "Embedded Linux";
            if (s.StartsWith("linux") || s.Contains(" linux/") || s.Contains("linux ")) return "Linux";
        }
        return null;
    }
}
