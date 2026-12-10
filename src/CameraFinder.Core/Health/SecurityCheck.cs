using CameraFinder.Core.Model;

namespace CameraFinder.Core.Health;

/// <summary>One open door on a device, in plain words, with what to do.</summary>
public sealed record SecurityFinding(string Code, StatusLevel Level, string Text, string Advice);

/// <summary>
/// The usual open doors on cameras and other site devices: Telnet, FTP, a web page without HTTPS, ONVIF that answers
/// without a login, and UPnP. Only from what the scan and the health check already saw: nothing is tried or guessed.
/// </summary>
public static class SecurityCheck
{
    public static List<SecurityFinding> Run(IReadOnlyCollection<int> openPorts, DiscoverySource sources, OnvifReport? onvif)
    {
        var list = new List<SecurityFinding>();
        if (openPorts.Contains(23))
            list.Add(new("telnet", StatusLevel.Attention, "Telnet is open: anyone on the network can try to log in, and the password crosses the cable unencrypted.",
                "Turn Telnet off in the device's settings (often under Network, Security or Maintenance)."));
        if (onvif?.OpenWithoutLogin == true)
            list.Add(new("onvif-open", StatusLevel.Attention, "ONVIF answers without a login: anyone on the network can read its settings.",
                "Turn on ONVIF user authentication (\"user verification\" or \"ONVIF login\") in the camera's settings."));
        if (openPorts.Contains(21))
            list.Add(new("ftp", StatusLevel.Info, "FTP is open: files and passwords cross the network unencrypted.",
                "Turn FTP off unless something uses it (some recorders use it for snapshots)."));
        bool http = openPorts.Contains(80) || openPorts.Contains(8080) || onvif?.Protocols.TryGetValue("HTTP", out var h) == true && h.Enabled;
        bool https = openPorts.Contains(443) || openPorts.Contains(8443) || onvif?.Protocols.TryGetValue("HTTPS", out var s) == true && s.Enabled;
        if (http && !https)
            list.Add(new("no-https", StatusLevel.Info, "The web page has no HTTPS: its login crosses the network unencrypted.",
                "Turn on HTTPS in the device's network settings (many cameras have a built-in certificate)."));
        if (sources.HasFlag(DiscoverySource.Ssdp))
            list.Add(new("upnp", StatusLevel.Info, "UPnP is on: the device can open ports on the site's router to the internet by itself.",
                "Turn UPnP off unless the customer needs remote access through it."));
        return list;
    }

    /// <summary>The Security line of a device's Overview: the open doors in one sentence, or that none were seen.</summary>
    public static StatusItem Line(IReadOnlyList<SecurityFinding> findings)
    {
        if (findings.Count == 0)
            return new("Security", StatusLevel.Good, "No open doors seen (Telnet, FTP, web page without HTTPS, ONVIF without login, UPnP).");
        var worst = findings.Max(f => f.Level);
        string text = findings.Count == 1 ? findings[0].Text
            : $"{findings.Count} open doors: " + string.Join("; ", findings.Select(f => f.Text.Split(':')[0].ToLowerInvariant().TrimEnd('.'))) + ".";
        return new("Security", worst, text, string.Join(" ", findings.Select(f => f.Advice)));
    }
}
