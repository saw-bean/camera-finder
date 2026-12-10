using System.Net;
using System.Text.Json;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Data;

/// <summary>
/// A customer site: its devices, logins, SNMP community and notes belong together. Recognized again when the laptop
/// is plugged into its network (by the gateway's MAC address, the gateway's address or the address ranges).
/// </summary>
public sealed record Site
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string? Address { get; init; }
    public string? Contact { get; init; }
    public string? Notes { get; init; }
    /// <summary>The network's gateway (router) address, as the laptop sees it there.</summary>
    public string? Gateway { get; init; }
    /// <summary>The gateway's MAC address: the surest way to recognize the network.</summary>
    public string? GatewayMac { get; init; }
    /// <summary>The address ranges its devices are in ("10.0.5.0/24").</summary>
    public List<string> Ranges { get; init; } = new();
    public DateTime Created { get; init; }
    public DateTime? LastVisit { get; init; }
    /// <summary>Devices filed under the site (read from the database, not saved).</summary>
    public int DeviceCount { get; init; }
}

/// <summary>What the laptop sees of the network it is plugged into, to recognize the site.</summary>
public sealed record NetworkFingerprint(IReadOnlyCollection<string> Gateways, string? GatewayMac, IReadOnlyCollection<Subnet> Ranges);

/// <summary>Which saved site this network is, and why.</summary>
public sealed record SiteMatch(Site Site, int Score, string Reason);

public static class SiteMatcher
{
    /// <summary>
    /// The saved site this network belongs to, or null. The gateway's MAC address is the surest sign; a matching
    /// gateway address together with a shared address range comes next; a shared range alone is only a guess, and is
    /// returned only when exactly one site shares it (192.168.1.0/24 is everywhere).
    /// </summary>
    public static SiteMatch? Match(IEnumerable<Site> sites, NetworkFingerprint net)
    {
        var scored = new List<SiteMatch>();
        string? mac = Mac(net.GatewayMac);
        foreach (var s in sites)
        {
            var ranges = s.Ranges.Select(r => Subnet.TryParse(r, out var sn) ? sn : (Subnet?)null).OfType<Subnet>().ToList();
            bool shared = ranges.Any(r => net.Ranges.Any(n => Overlaps(r, n)));
            bool gateway = s.Gateway != null && net.Gateways.Contains(s.Gateway);
            if (mac != null && Mac(s.GatewayMac) == mac)
                scored.Add(new(s, 3, $"its router ({s.Gateway ?? "gateway"}, {s.GatewayMac}) is here"));
            else if (gateway && shared)
                scored.Add(new(s, 2, $"same gateway ({s.Gateway}) and address range"));
            else if (shared || gateway)
                scored.Add(new(s, 1, shared ? $"same address range ({string.Join(", ", ranges.Where(r => net.Ranges.Any(n => Overlaps(r, n))))})" : $"same gateway ({s.Gateway})"));
        }
        if (scored.Count == 0) return null;
        int best = scored.Max(x => x.Score);
        var top = scored.Where(x => x.Score == best).ToList();
        return top.Count == 1 ? top[0] : null; // two sites look the same: let the technician pick
    }

    /// <summary>The site with what this visit showed added: gateway, its MAC, and ranges it did not have yet.</summary>
    public static Site Learn(Site s, NetworkFingerprint net)
    {
        var ranges = s.Ranges.ToList();
        foreach (var r in net.Ranges.Select(x => x.ToString()))
            if (!ranges.Contains(r) && ranges.Count < 20) ranges.Add(r);
        return s with
        {
            Gateway = net.Gateways.FirstOrDefault() ?? s.Gateway,
            GatewayMac = net.GatewayMac is { Length: > 0 } m ? m.ToUpperInvariant() : s.GatewayMac,
            Ranges = ranges,
        };
    }

    private static bool Overlaps(Subnet a, Subnet b) => a.Contains(b.NetworkAddress) || b.Contains(a.NetworkAddress);

    private static string? Mac(string? m) => m == null ? null : new string(m.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant() is { Length: 12 } x ? x : null;
}

public sealed partial class DeviceStore
{
    public List<Site> Sites() =>
        _db.Query("SELECT s.*, (SELECT COUNT(*) FROM devices d WHERE d.site_id = s.id) AS device_count FROM sites s ORDER BY COALESCE(s.last_visit, s.created) DESC")
            .Select(ToSite).ToList();

    public Site? GetSite(long id) =>
        _db.Query("SELECT s.*, (SELECT COUNT(*) FROM devices d WHERE d.site_id = s.id) AS device_count FROM sites s WHERE s.id = ?", id).Select(ToSite).FirstOrDefault();

    /// <summary>Creates (Id 0) or updates a site. Returns it as stored.</summary>
    public Site SaveSite(Site s)
    {
        string name = s.Name.Trim();
        if (name.Length is 0 or > 120) throw new ArgumentException("A site needs a name (up to 120 characters).");
        if ((s.Address?.Length ?? 0) > 300 || (s.Contact?.Length ?? 0) > 300 || (s.Notes?.Length ?? 0) > 20000) throw new ArgumentException("Text too long.");
        if (s.Gateway is { Length: > 0 } g && (!IPAddress.TryParse(g, out var gip) || gip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
            throw new ArgumentException($"{g} is not an IPv4 address.");
        var bad = s.Ranges.FirstOrDefault(r => !Subnet.TryParse(r, out _));
        if (bad != null) throw new ArgumentException($"{bad} is not an address range like 10.0.5.0/24.");
        string ranges = JsonSerializer.Serialize(s.Ranges.Select(r => Subnet.Parse(r).ToString()).Distinct().ToList());
        if (s.Id == 0)
        {
            _db.Execute("INSERT INTO sites (name, address, contact, notes, gateway, gateway_mac, ranges, created, last_visit) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                name, Blank(s.Address), Blank(s.Contact), Blank(s.Notes), Blank(s.Gateway), Blank(s.GatewayMac)?.ToUpperInvariant(), ranges,
                s.Created == default ? DateTime.Now : s.Created, s.LastVisit);
            return GetSite(_db.LastInsertId)!;
        }
        _db.Execute("UPDATE sites SET name = ?, address = ?, contact = ?, notes = ?, gateway = ?, gateway_mac = ?, ranges = ?, last_visit = ? WHERE id = ?",
            name, Blank(s.Address), Blank(s.Contact), Blank(s.Notes), Blank(s.Gateway), Blank(s.GatewayMac)?.ToUpperInvariant(), ranges, s.LastVisit, s.Id);
        return GetSite(s.Id) ?? throw new ArgumentException("The site was deleted.");
    }

    /// <summary>Deletes a site. Its devices stay saved, just no longer filed under it.</summary>
    public void DeleteSite(long id) => _db.InTransaction(() =>
    {
        _db.Execute("UPDATE devices SET site_id = NULL WHERE site_id = ?", id);
        _db.Execute("UPDATE scans SET site_id = NULL WHERE site_id = ?", id);
        _db.Execute("DELETE FROM sites WHERE id = ?", id);
    });

    /// <summary>The devices filed under a site (saved or only seen there).</summary>
    public List<DeviceProfile> SiteDevices(long siteId) =>
        _db.Query("SELECT * FROM devices WHERE site_id = ? ORDER BY saved DESC, last_seen DESC", siteId).Select(ToProfile).ToList();

    /// <summary>Files a device profile under a site (import, or moving a device between sites).</summary>
    public void FileUnderSite(long deviceId, long? siteId) => _db.Execute("UPDATE devices SET site_id = ? WHERE id = ?", siteId, deviceId);

    /// <summary>
    /// Adds an imported site and its devices. A site of the same name gets " (imported)" added. Returns the new site
    /// and devices that could not be added, with why.
    /// </summary>
    public (Site Site, List<string> Skipped) ImportSite(Site site, IEnumerable<DeviceProfile> devices)
    {
        string name = site.Name.Trim();
        var names = Sites().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Contains(name)) name = name.Length > 100 ? name[..100] + " (imported)" : name + " (imported)";
        for (int n = 2; names.Contains(name); n++) name = $"{site.Name.Trim()} (imported {n})";
        var added = SaveSite(site with { Id = 0, Name = name, DeviceCount = 0 });
        var skipped = new List<string>();
        foreach (var p in devices)
        {
            try { Save(p with { Id = 0, SiteId = added.Id }); }
            catch (ArgumentException ex) { skipped.Add($"{p.Ip}: {ex.Message}"); }
        }
        return (GetSite(added.Id)!, skipped);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static Site ToSite(Dictionary<string, object?> r) => new()
    {
        Id = (long)r["id"]!,
        Name = (string)r["name"]!,
        Address = r["address"] as string,
        Contact = r["contact"] as string,
        Notes = r["notes"] as string,
        Gateway = r["gateway"] as string,
        GatewayMac = r["gateway_mac"] as string,
        Ranges = JsonSerializer.Deserialize<List<string>>((string?)r["ranges"] ?? "[]") ?? new(),
        Created = Date(r["created"]),
        LastVisit = r["last_visit"] is string ? Date(r["last_visit"]) : null,
        DeviceCount = r.TryGetValue("device_count", out var n) && n is long c ? (int)c : 0,
    };
}
