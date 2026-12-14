using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CameraFinder.Core.Health;

namespace CameraFinder.Core.Export;

/// <summary>One device in a service report: what it is and how it was doing.</summary>
public sealed record ReportDevice(string Name, string Ip, string? Mac, string Type, string? Maker, string? Model, StatusLevel Level, string Status, string? Advice);

/// <summary>What goes in a service report.</summary>
public sealed record ReportInput
{
    public string SiteName { get; init; } = "";
    public string? Address { get; init; }
    public string? Contact { get; init; }
    public string? Technician { get; init; }
    public DateTime Visit { get; init; } = DateTime.Now;
    /// <summary>The technician's own words: what was done, what is left, what the customer should do.</summary>
    public string? Notes { get; init; }
    public IReadOnlyList<ReportDevice> Devices { get; init; } = Array.Empty<ReportDevice>();
    /// <summary>Changes made on this visit (from the session log), with the device's answer.</summary>
    public IReadOnlyList<string> Changes { get; init; } = Array.Empty<string>();
    /// <summary>"Service report", "Installation report", "Security audit report".</summary>
    public string? Template { get; init; }
    public string? PreparedFor { get; init; }
    /// <summary>The report's number (null: made from the visit's date and time).</summary>
    public string? Number { get; init; }
    public ReportCompany? Company { get; init; }
    /// <summary>The security audit of the visit, if it is part of the report.</summary>
    public AuditResult? Security { get; init; }
    /// <summary>What the network checks found (DHCP, gateway, conflicts), in a sentence each.</summary>
    public IReadOnlyList<string> NetworkProblems { get; init; } = Array.Empty<string>();
    public ReportSections Sections { get; init; } = new();
}

/// <summary>The company on the report: its name, one line of details, and its logo (a data: URL).</summary>
public sealed record ReportCompany(string? Name, string? Details, string? LogoDataUrl);

/// <summary>Which parts of the report are included.</summary>
public sealed record ReportSections
{
    public bool Summary { get; init; } = true;
    public bool Health { get; init; } = true;
    public bool Security { get; init; } = true;
    public bool Network { get; init; } = true;
    public bool Changes { get; init; } = true;
    public bool Recommendations { get; init; } = true;
    public bool Inventory { get; init; } = true;
    public bool SignOff { get; init; } = true;
}

/// <summary>
/// The service report for a site visit: what is there, what needs attention and why, what was changed, and the
/// technician's notes. A self-contained HTML page (print it, or save it as PDF from the browser) or plain text.
/// </summary>
public static partial class ServiceReport
{
    [GeneratedRegex(@"^\[\d{1,2}:\d{2}:\d{2}\] (?:\S+ is now at \d|\d{1,3}(?:\.\d{1,3}){3}: (?:change address to|restart:|set clock|Configure \(|change password|password of ))")]
    private static partial Regex ChangeLine();

    /// <summary>Is this session-log line a change made to a device (new address, clock, restart, settings, password)?</summary>
    public static bool IsChange(string line) => ChangeLine().IsMatch(line);

    public static List<string> Changes(IEnumerable<string> logLines) => logLines.Where(IsChange).ToList();

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static (string Mark, string Css) Mark(StatusLevel l) => l switch
    {
        StatusLevel.Problem => ("✕", "bad"),
        StatusLevel.Attention => ("!", "warn"),
        StatusLevel.Good => ("✓", "good"),
        _ => ("·", "info"),
    };

    /// <summary>The report's number: "SR-2026-1211-0824" (the visit's date and time, so it is the same every time it is made).</summary>
    public static string Number(ReportInput r) => r.Number ?? $"SR-{r.Visit:yyyy-MMdd-HHmm}";

    public static string Html(ReportInput r)
    {
        var sec = r.Sections;
        var attention = r.Devices.Where(d => d.Level is StatusLevel.Problem or StatusLevel.Attention)
            .OrderByDescending(d => d.Level).ThenBy(d => Sort(d.Ip)).ToList();
        int problems = r.Devices.Count(d => d.Level == StatusLevel.Problem), warnings = r.Devices.Count(d => d.Level == StatusLevel.Attention);
        int inspected = r.Devices.Count(d => d.Level != StatusLevel.Info && d.Level != StatusLevel.Checking);
        var recommendations = attention.Where(d => d.Advice is { Length: > 0 }).Select(d => $"{d.Name}: {d.Advice}").ToList();
        if (r.Security is { } audit)
            recommendations.AddRange(audit.Findings.Where(f => f.Severity >= AuditSeverity.High).Select(f => $"{f.Title} ({f.AffectedText}): {f.Action}"));
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(H(r.Template ?? "Service report")).Append(" - ").Append(H(r.SiteName)).Append("</title><style>")
          .Append("body{font:14px/1.5 'Segoe UI',Inter,Arial,sans-serif;color:#1d2433;margin:0;background:#fff}")
          .Append(".page{max-width:900px;margin:0 auto;padding:44px 52px}")
          .Append(".top{display:flex;justify-content:space-between;align-items:flex-start;border-bottom:2px solid #1f5fa8;padding-bottom:18px}")
          .Append(".co{display:flex;gap:14px;align-items:center}.co img{max-height:52px;max-width:160px}.co .mark{width:42px;height:42px;border-radius:6px;background:#1f5fa8;color:#fff;display:flex;align-items:center;justify-content:center;font-weight:700}")
          .Append(".co b{display:block;font-size:15px}.co span{color:#5b6475;font-size:12px}.title{text-align:right}.title h1{margin:0;color:#1f5fa8;font-size:24px}.title span{color:#5b6475;font-size:12px}")
          .Append(".meta{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;padding:16px 0;border-bottom:1px solid #e3e7ee}.meta span{display:block;color:#5b6475;font-size:12px}.meta b{font-size:13px}")
          .Append("h2{color:#1f5fa8;font-size:16px;margin:26px 0 8px}")
          .Append(".stats{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin:14px 0}.stats div{background:#f2f5f9;border-radius:6px;padding:12px 14px;font-size:12px;color:#5b6475}.stats b{display:block;font-size:22px;color:#1d2433}")
          .Append("table.t{border-collapse:collapse;width:100%;font-size:13px}table.t th,table.t td{border-bottom:1px solid #e3e7ee;padding:7px 8px;text-align:left;vertical-align:top}table.t th{background:#eef1f5}")
          .Append(".bad{color:#b3261e;font-weight:600}.warn{color:#9a6700;font-weight:600}.good{color:#1e7d4f;font-weight:600}.info{color:#5b6475}")
          .Append(".notes{white-space:pre-wrap}.cols{display:grid;grid-template-columns:1fr 1fr;gap:28px}ul,ol{margin:4px 0;padding-left:20px}")
          .Append(".sign{display:grid;grid-template-columns:1fr 1fr;gap:40px;margin-top:56px}.sign div{border-top:1px solid #9aa3b2;padding-top:6px;color:#5b6475;font-size:12px}")
          .Append("code{font:12px Consolas,'JetBrains Mono',monospace}footer{margin-top:36px;color:#8a93a3;font-size:11px}@media print{.page{padding:0}}")
          .Append("</style></head><body><div class=\"page\">");

        // Header: the company (logo, name, details) and the report's title and number.
        sb.Append("<div class=\"top\"><div class=\"co\">");
        if (r.Company?.LogoDataUrl is { Length: > 0 } logo && logo.StartsWith("data:image/", StringComparison.Ordinal)) sb.Append("<img alt=\"\" src=\"").Append(H(logo)).Append("\">");
        else if (r.Company?.Name is { Length: > 0 } cn) sb.Append("<div class=\"mark\">").Append(H(cn[..1].ToUpperInvariant())).Append("</div>");
        if (r.Company is { } company && (company.Name is { Length: > 0 } || company.Details is { Length: > 0 }))
            sb.Append("<div><b>").Append(H(company.Name)).Append("</b><span>").Append(H(company.Details)).Append("</span></div>");
        sb.Append("</div><div class=\"title\"><h1>").Append(H(r.Template ?? "Service report")).Append("</h1><span>").Append(H(Number(r))).Append("</span></div></div>");

        sb.Append("<div class=\"meta\">");
        Meta("Customer", r.SiteName);
        Meta(r.Address is { Length: > 0 } ? "Address" : "Contact", r.Address is { Length: > 0 } ? r.Address : r.Contact ?? "");
        Meta("Technician", r.Technician ?? "");
        Meta("Date", r.Visit.ToString("MMM d, yyyy · HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        if (r.PreparedFor is { Length: > 0 } pf) Meta("Prepared for", pf);
        sb.Append("</div>");

        if (sec.Summary)
        {
            sb.Append("<h2>Summary</h2>");
            if (r.Notes is { Length: > 0 }) sb.Append("<div class=\"notes\">").Append(H(r.Notes.Trim())).Append("</div>");
            sb.Append("<div class=\"stats\"><div><b>").Append(r.Devices.Count).Append("</b>Devices discovered</div><div><b>").Append(inspected).Append("</b>Devices inspected</div>")
              .Append("<div><b class=\"").Append(problems > 0 ? "bad" : "good").Append("\">").Append(problems + warnings).Append("</b>Need attention</div>")
              .Append("<div><b>").Append(r.Changes.Count).Append("</b>Changes made</div></div>");
        }

        if (sec.Health)
        {
            sb.Append("<h2>Health-check results</h2>");
            if (attention.Count == 0) sb.Append("<p class=\"good\">Every device checked is online and working.</p>");
            else
            {
                sb.Append("<table class=\"t\"><tr><th>Device</th><th>Result</th><th>What was found</th><th>What to do</th></tr>");
                foreach (var d in attention)
                {
                    var (_, css) = Mark(d.Level);
                    sb.Append("<tr><td>").Append(H(d.Name)).Append("<br><code>").Append(H(d.Ip)).Append("</code></td><td class=\"").Append(css).Append("\">")
                      .Append(d.Level == StatusLevel.Problem ? "Problem" : "Attention").Append("</td><td>").Append(H(d.Status)).Append("</td><td>").Append(H(d.Advice)).Append("</td></tr>");
                }
                sb.Append("</table>");
            }
        }

        if (sec.Security && r.Security is { } sa)
        {
            sb.Append("<h2>Security findings</h2>");
            if (sa.Findings.Count == 0) sb.Append("<p class=\"good\">No open doors seen (Telnet, FTP, ONVIF without a login, web pages without HTTPS, UPnP). Passive checks only.</p>");
            else
            {
                sb.Append("<ul>");
                foreach (var f in sa.Findings)
                {
                    string css = f.Severity switch { AuditSeverity.Critical => "bad", AuditSeverity.High => "bad", AuditSeverity.Medium => "warn", _ => "info" };
                    sb.Append("<li><span class=\"").Append(css).Append("\">").Append(H(SecurityAudit.SeverityText(f.Severity))).Append(":</span> ")
                      .Append(H(f.Title)).Append(" on ").Append(H(f.AffectedText)).Append(".</li>");
                }
                sb.Append("</ul>");
            }
        }

        bool net = sec.Network && r.NetworkProblems.Count > 0, ch = sec.Changes;
        if (net || ch)
        {
            sb.Append("<div class=\"cols\">");
            if (net)
            {
                sb.Append("<div><h2>Network problems</h2><ul>");
                foreach (var n in r.NetworkProblems) sb.Append("<li>").Append(H(n)).Append("</li>");
                sb.Append("</ul></div>");
            }
            if (ch)
            {
                sb.Append("<div><h2>Changes performed</h2>");
                if (r.Changes.Count == 0) sb.Append("<p class=\"info\">No device settings were changed with Camera Finder.</p>");
                else
                {
                    sb.Append("<ul>");
                    foreach (var c in r.Changes) sb.Append("<li>").Append(H(c)).Append("</li>");
                    sb.Append("</ul>");
                }
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }

        if (sec.Recommendations && recommendations.Count > 0)
        {
            sb.Append("<h2>Outstanding recommendations</h2><ol>");
            foreach (var rec in recommendations.Distinct()) sb.Append("<li>").Append(H(rec)).Append("</li>");
            sb.Append("</ol>");
        }

        if (sec.Inventory)
        {
            sb.Append("<h2>Device inventory</h2><table class=\"t\"><tr><th>Name</th><th>IP address</th><th>MAC</th><th>Type</th><th>Make / model</th><th>Status</th></tr>");
            foreach (var d in r.Devices.OrderBy(d => Sort(d.Ip)))
            {
                var (m, css) = Mark(d.Level);
                sb.Append("<tr><td>").Append(H(d.Name)).Append("</td><td><code>").Append(H(d.Ip)).Append("</code></td><td><code>").Append(H(d.Mac)).Append("</code></td><td>")
                  .Append(H(d.Type)).Append("</td><td>").Append(H(string.Join(" ", new[] { d.Maker, d.Model }.Where(x => !string.IsNullOrWhiteSpace(x)))))
                  .Append("</td><td><span class=\"").Append(css).Append("\">").Append(m).Append("</span> ").Append(H(d.Status)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        if (sec.SignOff) sb.Append("<div class=\"sign\"><div>Technician signature</div><div>Customer signature</div></div>");
        sb.Append("<footer>Made with Camera Finder on ").Append(H(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))).Append(". Passwords are never included.</footer></div></body></html>");
        return sb.ToString();

        void Meta(string k, string v) => sb.Append("<div><span>").Append(H(k)).Append("</span><b>").Append(H(v)).Append("</b></div>");
    }

    public static string Text(ReportInput r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SERVICE REPORT - {r.SiteName}");
        if (r.Address is { Length: > 0 }) sb.AppendLine($"Address: {r.Address}");
        if (r.Contact is { Length: > 0 }) sb.AppendLine($"Contact: {r.Contact}");
        sb.AppendLine($"Visit: {r.Visit:yyyy-MM-dd HH:mm}" + (r.Technician is { Length: > 0 } t ? $"   Technician: {t}" : ""));
        sb.AppendLine($"{r.Devices.Count} devices checked, {r.Devices.Count(d => d.Level == StatusLevel.Problem)} with a problem, " +
                      $"{r.Devices.Count(d => d.Level == StatusLevel.Attention)} need attention, {r.Changes.Count} changes made.");
        if (r.Notes is { Length: > 0 }) sb.AppendLine().AppendLine("NOTES").AppendLine(r.Notes.Trim());
        sb.AppendLine().AppendLine("NEEDS ATTENTION");
        var attention = r.Devices.Where(d => d.Level is StatusLevel.Problem or StatusLevel.Attention).OrderByDescending(d => d.Level).ThenBy(d => Sort(d.Ip)).ToList();
        if (attention.Count == 0) sb.AppendLine("Nothing.");
        foreach (var d in attention) sb.AppendLine($"{Mark(d.Level).Mark} {d.Name} ({d.Ip}): {d.Status}" + (d.Advice is { Length: > 0 } a ? $" -> {a}" : ""));
        sb.AppendLine().AppendLine("CHANGES MADE");
        if (r.Changes.Count == 0) sb.AppendLine("None.");
        foreach (var c in r.Changes) sb.AppendLine(c);
        sb.AppendLine().AppendLine("ALL DEVICES");
        foreach (var d in r.Devices.OrderBy(d => Sort(d.Ip))) sb.AppendLine($"{Mark(d.Level).Mark} {d.Ip,-15} {d.Mac ?? "",-17} {d.Name} - {d.Type} - {d.Status}");
        return sb.ToString();
    }

    private static uint Sort(string ip) => IPAddress.TryParse(ip, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? CameraFinder.Core.Net.Ipv4.ToUInt(a) : uint.MaxValue;
}
