using System.Net;

namespace CameraFinder.Core.Health;

/// <summary>A device's SNMP "system" information: what it is, its name, where it is and who to call.</summary>
public sealed record SnmpSystemInfo(string Community, string? Description, string? Name, string? Location, string? Contact, TimeSpan? Uptime);

/// <summary>Reads and changes the SNMP system group (RFC 1213): sysDescr, sysUpTime, sysContact, sysName, sysLocation.</summary>
public static class SnmpSystem
{
    public const string Descr = "1.3.6.1.2.1.1.1.0", UpTime = "1.3.6.1.2.1.1.3.0", Contact = "1.3.6.1.2.1.1.4.0",
        Name = "1.3.6.1.2.1.1.5.0", Location = "1.3.6.1.2.1.1.6.0";

    /// <summary>Tries the read communities in order; null when none answers.</summary>
    public static async Task<SnmpSystemInfo?> ReadAsync(ISnmpClient snmp, IPAddress device, IEnumerable<string> communities, IPAddress? source, CancellationToken ct)
    {
        foreach (var c in communities.Where(c => !string.IsNullOrEmpty(c)).Distinct())
        {
            var vars = await snmp.GetAsync(device, c, new[] { Descr, UpTime, Contact, Name, Location }, source, ct);
            if (vars == null || vars.All(v => v.Missing)) continue;
            string? T(string oid) => vars.FirstOrDefault(v => v.Oid == oid) is { Missing: false } v ? v.Text : null;
            long? ticks = vars.FirstOrDefault(v => v.Oid == UpTime)?.Long;
            return new SnmpSystemInfo(c, T(Descr), T(Name), T(Location), T(Contact), ticks is { } t ? TimeSpan.FromMilliseconds(t * 10) : null);
        }
        return null;
    }

    /// <summary>Saves name, location and contact (only those that changed). Null on success, else why not.</summary>
    public static Task<string?> SaveAsync(SnmpClient snmp, IPAddress device, string writeCommunity, SnmpSystemInfo current,
        string? name, string? location, string? contact, IPAddress? source, CancellationToken ct)
    {
        var values = new List<(string, string)>();
        if ((name ?? "") != (current.Name ?? "")) values.Add((Name, name ?? ""));
        if ((location ?? "") != (current.Location ?? "")) values.Add((Location, location ?? ""));
        if ((contact ?? "") != (current.Contact ?? "")) values.Add((Contact, contact ?? ""));
        return values.Count == 0 ? Task.FromResult<string?>(null) : snmp.SetAsync(device, writeCommunity, values, source, ct);
    }
}
