using System.Net;
using System.Text;
using System.Text.Json;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Service;

/// <summary>
/// The app ↔ network service protocol: one JSON object per line over a local named pipe. Deliberately tiny: the only
/// requests are the handful of network operations isolated mode needs, each with typed, validated arguments.
/// </summary>
public static class PipeProtocol
{
    public const string PipeName = "CameraFinder.NetworkService.v1";
    public const int Version = 1;
    /// <summary>Longest line accepted either way. A request is a few hundred bytes; a status can list a few hundred addresses.</summary>
    public const int MaxLine = 256 * 1024;

    public static readonly string[] Methods = { "hello", "status", "start", "stop", "join", "hostRoute", "addUser", "remove" };

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Reads one line, refusing anything longer than <see cref="MaxLine"/>. Null at end of stream.</summary>
    public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>(512);
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) return buf.Count == 0 ? null : Encoding.UTF8.GetString(buf.ToArray());
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buf.ToArray());
            if (buf.Count >= MaxLine) throw new InvalidDataException("Message too long.");
            buf.Add(one[0]);
        }
    }

    public static async Task WriteLineAsync(Stream s, string line, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await s.WriteAsync(bytes, ct);
        await s.FlushAsync(ct);
    }
}

/// <summary>A request from the app. Only the fields the method needs are set.</summary>
public sealed class PipeRequest
{
    public int Id { get; set; }
    public string Method { get; set; } = "";
    public string? AdapterId { get; set; }
    public string? Subnet { get; set; }
    public string? Near { get; set; }
    public string? Device { get; set; }
    public string? Ip { get; set; }
    public int Prefix { get; set; }
    public List<string>? Avoid { get; set; }
}

public sealed class PipeResponse
{
    public int Id { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public NetworkStatus? Status { get; set; }
    public IsolationResult? Result { get; set; }
    /// <summary>The laptop address added (join, hostRoute), or null.</summary>
    public string? Address { get; set; }
    public int ServiceVersion { get; set; } = PipeProtocol.Version;
}

/// <summary>Checks every field of a request before the service acts on it. Returns an error message, or null when valid.</summary>
public static class RequestValidator
{
    public const int MaxAvoid = 4096;

    public static string? Validate(PipeRequest r)
    {
        if (!PipeProtocol.Methods.Contains(r.Method)) return "Unknown request.";
        bool needsAdapter = r.Method is "start" or "join" or "hostRoute" or "addUser";
        if (needsAdapter && !ValidAdapterId(r.AdapterId)) return "Invalid adapter.";
        if (r.Avoid is { Count: > MaxAvoid }) return "Too many addresses.";
        if (r.Avoid != null && !r.Avoid.All(a => ParseV4(a) != null)) return "Invalid address in list.";
        switch (r.Method)
        {
            case "join":
                if (r.Subnet == null) return "Missing range.";
                Subnet s;
                try { s = Net.Subnet.Parse(r.Subnet); } catch (FormatException) { return "Invalid range."; }
                if (s.Prefix is < 16 or > 30) return "Range size not allowed.";
                if (!Reach.MayJoin(s.NetworkAddress) && !Ipv4.IsLinkLocal(s.NetworkAddress)) return "Only private, 192.0.0.x and 169.254.x ranges can be joined.";
                if (r.Near != null && (ParseV4(r.Near) is not { } near || !s.Contains(near))) return "Invalid device address.";
                break;
            case "hostRoute":
                if (ParseV4(r.Device) is not { } d || !Ipv4.IsUsableHost(d)) return "Invalid device address.";
                break;
            case "addUser":
                if (ParseV4(r.Ip) is not { } ip || !Ipv4.IsUsableHost(ip)) return "Invalid address.";
                if (r.Prefix is < 8 or > 32) return "Invalid prefix length.";
                break;
            case "remove":
                if (ParseV4(r.Ip) == null) return "Invalid address.";
                break;
        }
        return null;
    }

    /// <summary>Windows adapter ids are GUIDs in braces; anything else (paths, quotes, names) is refused.</summary>
    public static bool ValidAdapterId(string? id) =>
        id != null && id.Length <= 64 && (Guid.TryParseExact(id, "B", out _) || (!OperatingSystem.IsWindows() && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')));

    public static IPAddress? ParseV4(string? s) =>
        s != null && s.Length <= 15 && s.Count(c => c == '.') == 3 && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? ip : null;
}
