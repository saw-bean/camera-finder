using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Health;

/// <summary>What a camera's own maker API says about it.</summary>
public sealed record VendorInfo(string Api, string? Model, string? Firmware, string? Serial, string? Name, string? Mac);

/// <summary>
/// The makers' own HTTP APIs, read only: Hikvision ISAPI (/ISAPI/System/deviceInfo) and Dahua's HTTP API
/// (magicBox.cgi). They answer some questions ONVIF does not (or not with ONVIF off). Uses the camera's saved login
/// (HTTP Digest or Basic, as the camera asks); nothing is changed and no password is guessed.
/// </summary>
public static class VendorApi
{
    public static bool IsHikvision(string? vendor) => vendor?.Contains("Hikvision", StringComparison.OrdinalIgnoreCase) == true
                                                      || vendor?.Contains("HIKVISION", StringComparison.Ordinal) == true;
    public static bool IsDahua(string? vendor) => vendor is not null && (vendor.Contains("Dahua", StringComparison.OrdinalIgnoreCase) || vendor.Contains("Zhejiang Dahua", StringComparison.OrdinalIgnoreCase));

    /// <summary>Asks the maker's API, or returns null when the maker has none here or the camera did not answer.</summary>
    public static async Task<VendorInfo?> ReadAsync(IPAddress ip, int port, Credentials login, string? vendor, IPAddress? source, CancellationToken ct)
    {
        if (IsHikvision(vendor)) return await HikvisionAsync(ip, port, login, source, ct);
        if (IsDahua(vendor)) return await DahuaAsync(ip, port, login, source, ct);
        return null;
    }

    private static HttpClient Client(Credentials login, IPAddress? source)
    {
        var handler = BoundSocket.Http(source);
        // The camera picks Digest or Basic; the credential cache answers either.
        handler.Credentials = new NetworkCredential(login.User, login.Password);
        handler.PreAuthenticate = false;
        handler.AllowAutoRedirect = false;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
    }

    private static async Task<string?> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var r = await http.GetAsync(url, ct);
            if (!r.IsSuccessStatusCode) return null;
            var body = await r.Content.ReadAsStringAsync(ct);
            return body.Length > 200_000 ? body[..200_000] : body;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public static async Task<VendorInfo?> HikvisionAsync(IPAddress ip, int port, Credentials login, IPAddress? source, CancellationToken ct)
    {
        using var http = Client(login, source);
        string? xml = await GetAsync(http, $"http://{ip}:{port}/ISAPI/System/deviceInfo", ct);
        return xml == null ? null : ParseHikvision(xml);
    }

    /// <summary>Hikvision's deviceInfo XML (namespace-agnostic).</summary>
    public static VendorInfo? ParseHikvision(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            string? V(string name) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
            if (doc.Root?.Name.LocalName != "DeviceInfo") return null;
            string? fw = V("firmwareVersion");
            if (fw != null && V("firmwareReleasedDate") is { } date) fw += " " + date;
            return new VendorInfo("Hikvision ISAPI", V("model"), fw, V("serialNumber"), V("deviceName"), V("macAddress"));
        }
        catch (System.Xml.XmlException) { return null; }
    }

    public static async Task<VendorInfo?> DahuaAsync(IPAddress ip, int port, Credentials login, IPAddress? source, CancellationToken ct)
    {
        using var http = Client(login, source);
        string? system = await GetAsync(http, $"http://{ip}:{port}/cgi-bin/magicBox.cgi?action=getSystemInfo", ct);
        if (system == null) return null;
        string? software = await GetAsync(http, $"http://{ip}:{port}/cgi-bin/magicBox.cgi?action=getSoftwareVersion", ct);
        string? type = await GetAsync(http, $"http://{ip}:{port}/cgi-bin/magicBox.cgi?action=getDeviceType", ct);
        return ParseDahua(system, software, type);
    }

    /// <summary>Dahua's "key=value" lines.</summary>
    public static VendorInfo? ParseDahua(string system, string? software, string? type)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in new[] { system, software, type })
            foreach (Match m in Regex.Matches(text ?? "", @"^\s*([\w.]+)\s*=\s*(.*?)\s*$", RegexOptions.Multiline))
                map[m.Groups[1].Value] = m.Groups[2].Value;
        if (map.Count == 0) return null;
        string? V(params string[] keys) => keys.Select(k => map.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        return new VendorInfo("Dahua HTTP API", V("deviceType", "type"), V("version"), V("serialNumber"), null, null);
    }
}
