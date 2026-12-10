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

    public static string Html(ReportInput r)
    {
        var attention = r.Devices.Where(d => d.Level is StatusLevel.Problem or StatusLevel.Attention)
            .OrderByDescending(d => d.Level).ThenBy(d => Sort(d.Ip)).ToList();
        int problems = r.Devices.Count(d => d.Level == StatusLevel.Problem), warnings = r.Devices.Count(d => d.Level == StatusLevel.Attention);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Service report - ").Append(H(r.SiteName)).Append("</title><style>")
          .Append("body{font:14px/1.45 'Segoe UI',Arial,sans-serif;color:#1d1f23;margin:32px auto;max-width:1000px;padding:0 20px}")
          .Append("h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;margin:28px 0 8px;border-bottom:2px solid #1f4e78;padding-bottom:4px;color:#1f4e78}")
          .Append(".meta{color:#555}.meta td{padding:2px 16px 2px 0}table.t{border-collapse:collapse;width:100%}")
          .Append("table.t th,table.t td{border-bottom:1px solid #ddd;padding:6px 8px;text-align:left;vertical-align:top}table.t th{background:#f2f4f7}")
          .Append(".bad{color:#b3261e;font-weight:600}.warn{color:#9a6700;font-weight:600}.good{color:#1e7d4f}.info{color:#555}")
          .Append(".sum{display:flex;gap:28px;margin:10px 0}.sum div{font-size:13px;color:#555}.sum b{display:block;font-size:24px;color:#1d1f23}")
          .Append(".notes{white-space:pre-wrap;background:#f7f8fa;border-left:3px solid #1f4e78;padding:10px 14px}")
          .Append("code{font:12px Consolas,monospace}footer{margin-top:36px;color:#888;font-size:12px}@media print{body{margin:0}}")
          .Append("</style></head><body>");
        sb.Append("<h1>Service report</h1><table class=\"meta\">");
        Row("Site", r.SiteName);
        if (r.Address is { Length: > 0 }) Row("Address", r.Address);
        if (r.Contact is { Length: > 0 }) Row("Contact", r.Contact);
        Row("Visit", r.Visit.ToString("dddd d MMMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        if (r.Technician is { Length: > 0 }) Row("Technician", r.Technician);
        sb.Append("</table>");

        sb.Append("<div class=\"sum\"><div><b>").Append(r.Devices.Count).Append("</b>devices checked</div>")
          .Append("<div><b class=\"").Append(problems > 0 ? "bad" : "good").Append("\">").Append(problems).Append("</b>with a problem</div>")
          .Append("<div><b class=\"").Append(warnings > 0 ? "warn" : "good").Append("\">").Append(warnings).Append("</b>need attention</div>")
          .Append("<div><b>").Append(r.Changes.Count).Append("</b>changes made</div></div>");

        if (r.Notes is { Length: > 0 }) sb.Append("<h2>Notes</h2><div class=\"notes\">").Append(H(r.Notes.Trim())).Append("</div>");

        sb.Append("<h2>Needs attention</h2>");
        if (attention.Count == 0) sb.Append("<p class=\"good\">Nothing: every device checked is online and working.</p>");
        else
        {
            sb.Append("<table class=\"t\"><tr><th></th><th>Device</th><th>What was found</th><th>What to do</th></tr>");
            foreach (var d in attention)
            {
                var (m, css) = Mark(d.Level);
                sb.Append("<tr><td class=\"").Append(css).Append("\">").Append(m).Append("</td><td>").Append(H(d.Name)).Append("<br><code>").Append(H(d.Ip)).Append("</code></td><td>")
                  .Append(H(d.Status)).Append("</td><td>").Append(H(d.Advice)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        sb.Append("<h2>Changes made on this visit</h2>");
        if (r.Changes.Count == 0) sb.Append("<p class=\"info\">No device settings were changed with Camera Finder.</p>");
        else
        {
            sb.Append("<ul>");
            foreach (var c in r.Changes) sb.Append("<li>").Append(H(c)).Append("</li>");
            sb.Append("</ul>");
        }

        sb.Append("<h2>All devices</h2><table class=\"t\"><tr><th></th><th>Name</th><th>IP address</th><th>MAC</th><th>Type</th><th>Make / model</th><th>Status</th></tr>");
        foreach (var d in r.Devices.OrderBy(d => Sort(d.Ip)))
        {
            var (m, css) = Mark(d.Level);
            sb.Append("<tr><td class=\"").Append(css).Append("\">").Append(m).Append("</td><td>").Append(H(d.Name)).Append("</td><td><code>").Append(H(d.Ip))
              .Append("</code></td><td><code>").Append(H(d.Mac)).Append("</code></td><td>").Append(H(d.Type)).Append("</td><td>")
              .Append(H(string.Join(" ", new[] { d.Maker, d.Model }.Where(x => !string.IsNullOrWhiteSpace(x))))).Append("</td><td>").Append(H(d.Status)).Append("</td></tr>");
        }
        sb.Append("</table><footer>Made with Camera Finder on ").Append(H(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))).Append(".</footer></body></html>");
        return sb.ToString();

        void Row(string k, string v) => sb.Append("<tr><td>").Append(H(k)).Append("</td><td><b>").Append(H(v)).Append("</b></td></tr>");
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
