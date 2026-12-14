using CameraFinder.Core.Model;

namespace CameraFinder.Core.Health;

/// <summary>How urgent a security finding is, from the security audit's point of view.</summary>
public enum AuditSeverity { Informational, Medium, High, Critical }

/// <summary>One device the audit looked at: what the scan saw of it, and its ONVIF answer when it was checked.</summary>
public sealed record AuditInput(string Name, string Ip, DeviceCategory Category, IReadOnlyCollection<int> OpenPorts, DiscoverySource Sources, OnvifReport? Onvif);

/// <summary>One kind of problem, on one or more devices.</summary>
public sealed record AuditFinding(string Code, AuditSeverity Severity, string Title, string Why, string Action, IReadOnlyList<AuditInput> Devices)
{
    /// <summary>"Annex NVR", "Parking Lot North +6 more".</summary>
    public string AffectedText => Devices.Count == 1 ? Devices[0].Name : $"{Devices[0].Name} +{Devices.Count - 1} more";
    /// <summary>The first address, or "7 devices".</summary>
    public string AffectedDetail => Devices.Count == 1 ? Devices[0].Ip : $"{Devices.Count} devices";
}

/// <summary>The audit of a whole site.</summary>
public sealed record AuditResult(IReadOnlyList<AuditFinding> Findings, int DevicesAudited, int DevicesAskedOverOnvif)
{
    public int Count(AuditSeverity s) => Findings.Count(f => f.Severity == s);

    /// <summary>Low, Moderate, Elevated or High: the worst finding decides.</summary>
    public string OverallRisk => Findings.Count == 0 ? "Low" : Findings.Max(f => f.Severity) switch
    {
        AuditSeverity.Critical => "High",
        AuditSeverity.High => "Elevated",
        AuditSeverity.Medium => "Moderate",
        _ => "Low",
    };
}

/// <summary>
/// The security audit: the open doors <see cref="SecurityCheck"/> finds on each device, given a severity and grouped
/// by kind across the site. Passive: it uses only what the scan and the health checks already saw. Nothing is logged
/// into, tried or guessed.
/// </summary>
public static class SecurityAudit
{
    private static readonly Dictionary<string, (AuditSeverity Severity, string Title, string Why)> Kinds = new()
    {
        ["onvif-open"] = (AuditSeverity.Critical, "ONVIF without authentication",
            "Anyone on the network can read the device's settings and, on many models, change them without a password."),
        ["telnet"] = (AuditSeverity.High, "Telnet enabled", "Telnet sends logins in plain text and is a common way in for attackers."),
        ["ftp"] = (AuditSeverity.High, "FTP enabled", "FTP passwords and exported footage cross the network unencrypted."),
        ["upnp"] = (AuditSeverity.Medium, "UPnP enabled", "The device can open ports on the site's router to the internet by itself."),
        ["no-https"] = (AuditSeverity.Medium, "HTTP without HTTPS", "Web logins can be read by anyone capturing traffic on this network."),
    };

    public static AuditResult Run(IEnumerable<AuditInput> devices)
    {
        var list = devices.ToList();
        var byCode = new Dictionary<string, (string Action, List<AuditInput> Devices)>();
        foreach (var d in list)
            foreach (var f in SecurityCheck.Run(d.OpenPorts, d.Sources, d.Onvif))
            {
                if (!byCode.TryGetValue(f.Code, out var entry)) byCode[f.Code] = entry = (f.Advice, new List<AuditInput>());
                entry.Devices.Add(d);
            }
        var findings = byCode.Select(kv =>
        {
            var (severity, title, why) = Kinds.TryGetValue(kv.Key, out var k) ? k : (AuditSeverity.Informational, kv.Key, "");
            return new AuditFinding(kv.Key, severity, title, why, kv.Value.Action, kv.Value.Devices);
        })
        .OrderByDescending(f => f.Severity).ThenByDescending(f => f.Devices.Count).ThenBy(f => f.Title).ToList();
        return new AuditResult(findings, list.Count, list.Count(d => d.Onvif?.Answered == true));
    }

    public static string SeverityText(AuditSeverity s) => s switch
    {
        AuditSeverity.Critical => "Critical",
        AuditSeverity.High => "High",
        AuditSeverity.Medium => "Medium",
        _ => "Info",
    };

    /// <summary>The findings as CSV (one line per finding and device), for the customer or the ticket.</summary>
    public static string Csv(AuditResult r)
    {
        static string Q(string? s) => s == null ? "" : s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new System.Text.StringBuilder("Severity,Finding,Device,IP address,Why it matters,Recommended action\n");
        foreach (var f in r.Findings)
            foreach (var d in f.Devices)
                sb.Append(string.Join(",", Q(SeverityText(f.Severity)), Q(f.Title), Q(d.Name), Q(d.Ip), Q(f.Why), Q(f.Action))).Append('\n');
        return sb.ToString();
    }
}
