using System.Net;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Data;

/// <summary>Settings the user can change (Settings page). Stored as JSON in the inventory database.</summary>
public sealed record AppSettings
{
    /// <summary>"system", "light" or "dark".</summary>
    public string Theme { get; init; } = "dark"; // the design's default; "system" follows Windows
    public bool SafeModeByDefault { get; init; }
    public int ListenSeconds { get; init; } = 30;
    /// <summary>Ranges to join and sweep even if nothing was heard there, e.g. "192.168.0.0/24".</summary>
    public List<string> CandidateRanges { get; init; } = new();
    public int MaxExtraRanges { get; init; } = 6;
    public bool PingSweep { get; init; } = true;
    public int PortTimeoutMs { get; init; } = 900;
    public int DetailConcurrency { get; init; } = 16;
    public int SweepConcurrency { get; init; } = 48;
    /// <summary>Ports checked on top of the standard list.</summary>
    public List<int> ExtraPorts { get; init; } = new();
    /// <summary>Ask devices over SNMP (read only). Off by default: the community is a password and is never guessed.</summary>
    public bool SnmpEnabled { get; init; }
    /// <summary>Also try the last login that worked on another camera (off: only logins saved for that device are used).</summary>
    public bool ReuseSiteLogin { get; init; }
    /// <summary>Open device pages in the built-in browser (else the default browser).</summary>
    public bool UseIntegratedBrowser { get; init; } = true;
    /// <summary>The user agreed once that Camera Finder may change the Ethernet adapter in isolated mode.</summary>
    public bool IsolationConsent { get; init; }
    /// <summary>The technician's name, for service reports.</summary>
    public string? Technician { get; init; }
    /// <summary>The company on service reports: its name, one line of details (address, phone, licence) and a logo file.</summary>
    public string? CompanyName { get; init; }
    public string? CompanyDetails { get; init; }
    public string? CompanyLogo { get; init; }

    public const int MinPrefix = ArpSweeper.MaxPrefixToSweepWhole;

    /// <summary>Checks and normalises what the user typed. Returns the problems (empty = fine).</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();
        foreach (var r in CandidateRanges)
        {
            try
            {
                var s = Subnet.Parse(r);
                if (s.Prefix < MinPrefix) problems.Add($"{r}: ranges larger than /{MinPrefix} (1024 addresses) cannot be swept.");
                else if (!Reach.MayJoin(s.NetworkAddress) && !Ipv4.IsLinkLocal(s.NetworkAddress)) problems.Add($"{r}: only private, 192.0.0.x and 169.254.x ranges can be joined.");
            }
            catch (FormatException) { problems.Add($"{r}: not a range like 192.168.0.0/24."); }
        }
        if (ListenSeconds is < 1 or > 600) problems.Add("Listen time must be 1-600 seconds.");
        if (PortTimeoutMs is < 100 or > 10000) problems.Add("Port timeout must be 100-10000 ms.");
        if (DetailConcurrency is < 1 or > 64) problems.Add("Devices checked at once must be 1-64.");
        if (SweepConcurrency is < 1 or > 256) problems.Add("ARP requests at once must be 1-256.");
        if (MaxExtraRanges is < 0 or > 32) problems.Add("Extra ranges must be 0-32.");
        if (ExtraPorts.Any(p => p is < 1 or > 65535)) problems.Add("Ports must be 1-65535.");
        if (ExtraPorts.Count > 50) problems.Add("At most 50 extra ports.");
        if (Theme is not ("system" or "light" or "dark")) problems.Add("Theme must be system, light or dark.");
        if ((Technician?.Length ?? 0) > 120) problems.Add("The technician's name is too long.");
        if ((CompanyName?.Length ?? 0) > 120 || (CompanyDetails?.Length ?? 0) > 300) problems.Add("The company's name or details are too long.");
        return problems;
    }

    public IReadOnlyList<Subnet> ParsedRanges() =>
        CandidateRanges.Select(r => { try { return (Subnet?)Subnet.Parse(r); } catch (FormatException) { return null; } })
            .Where(s => s != null).Select(s => s!.Value).ToList();

    public IReadOnlyList<int> Ports() => DeviceEnricher.DefaultPorts.Concat(ExtraPorts).Distinct().OrderBy(p => p).ToList();
}
