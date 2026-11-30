using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CameraFinder.Core.Net;

/// <summary>One IPv4 address of an adapter and where it came from.</summary>
/// <param name="Origin">"Manual", "Dhcp", "WellKnown" (169.254 self-assigned) or "Other".</param>
public sealed record AddressInfo(string Ip, int Prefix, string Origin);

/// <summary>
/// A snapshot of an adapter's IPv4 configuration: what the Network Manager shows, and the backup taken before
/// isolated mode changes anything, so the app can prove afterwards that the adapter is back as it was.
/// </summary>
public sealed record AdapterConfig
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string Mac { get; init; } = "";
    public bool IsWired { get; init; }
    public bool IsWireless { get; init; }
    /// <summary>Hyper-V, VPN, VM or similar: listed for reference, never changed.</summary>
    public bool IsVirtual { get; init; }
    public bool Up { get; init; }
    /// <summary>Link speed in bit/s (0 when unknown or no link).</summary>
    public long Speed { get; init; }
    public bool Dhcp { get; init; }
    public List<AddressInfo> Addresses { get; init; } = new();
    public List<string> Gateways { get; init; } = new();
    public List<string> Dns { get; init; } = new();
    public int Mtu { get; init; }
    public DateTime TakenUtc { get; init; } = DateTime.UtcNow;

    public string SpeedText => Speed <= 0 ? "-" : Speed >= 1_000_000_000 ? $"{Speed / 1_000_000_000.0:0.#} Gbit/s" : $"{Speed / 1_000_000} Mbit/s";

    /// <summary>Reads the adapter with this id, or null if it does not exist.</summary>
    public static AdapterConfig? Read(string adapterId)
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == adapterId);
            return nic == null ? null : From(nic);
        }
        catch (NetworkInformationException) { return null; }
    }

    /// <summary>All Ethernet and Wi-Fi adapters, connected or not (Network Manager list). Physical ones first.</summary>
    public static List<AdapterConfig> ReadAll()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => IsEthernet(n.NetworkInterfaceType) || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                .Select(From)
                .OrderBy(a => a.IsVirtual).ThenByDescending(a => a.Up).ThenByDescending(a => a.IsWired).ThenBy(a => a.Name)
                .ToList();
        }
        catch (NetworkInformationException) { return new(); }
    }

    public static bool IsEthernet(NetworkInterfaceType t) => t is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
        or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit;

    private static AdapterConfig From(NetworkInterface nic)
    {
        IPInterfaceProperties? p = null;
        try { p = nic.GetIPProperties(); } catch { }
        bool dhcp = false;
        int mtu = 0;
        try
        {
            var v4 = p?.GetIPv4Properties();
            if (v4 != null) { dhcp = OperatingSystem.IsWindows() && v4.IsDhcpEnabled; mtu = v4.Mtu; }
        }
        catch { }
        long speed = 0;
        try { speed = nic.OperationalStatus == OperationalStatus.Up ? Math.Max(0, nic.Speed) : 0; } catch { }

        return new AdapterConfig
        {
            Id = nic.Id,
            Name = nic.Name,
            Description = nic.Description,
            Mac = OuiDatabase.FormatMac(nic.GetPhysicalAddress().GetAddressBytes()),
            IsWired = IsEthernet(nic.NetworkInterfaceType),
            IsWireless = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
            IsVirtual = Adapter.LooksVirtual(nic.Description),
            Up = nic.OperationalStatus == OperationalStatus.Up,
            Speed = speed,
            Dhcp = dhcp,
            Mtu = mtu,
            Addresses = p?.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(u => new AddressInfo(u.Address.ToString(), u.PrefixLength, Origin(u))).ToList() ?? new(),
            Gateways = p?.GatewayAddresses.Select(g => g.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                .Select(a => a.ToString()).ToList() ?? new(),
            Dns = p?.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList() ?? new(),
        };
    }

    private static string Origin(UnicastIPAddressInformation u)
    {
        if (!OperatingSystem.IsWindows()) return "Manual";
        try
        {
            return u.PrefixOrigin switch
            {
                PrefixOrigin.Manual => "Manual",
                PrefixOrigin.Dhcp => "Dhcp",
                PrefixOrigin.WellKnown => "WellKnown",
                _ => "Other",
            };
        }
        catch { return "Other"; }
    }

    /// <summary>
    /// What differs between a backup and the adapter now, ignoring <paramref name="ignoreAddresses"/> (addresses this
    /// app added and is about to remove) and DHCP-assigned values that the DHCP server may legitimately renew.
    /// Empty means the adapter is back as it was.
    /// </summary>
    public static List<string> Differences(AdapterConfig before, AdapterConfig after, IEnumerable<string>? ignoreAddresses = null)
    {
        var ignore = new HashSet<string>(ignoreAddresses ?? Array.Empty<string>());
        var diffs = new List<string>();
        if (before.Dhcp != after.Dhcp) diffs.Add($"DHCP was {(before.Dhcp ? "on" : "off")}, is now {(after.Dhcp ? "on" : "off")}.");

        static IEnumerable<string> Fixed(AdapterConfig c, HashSet<string> ignore) =>
            c.Addresses.Where(a => a.Origin == "Manual" && !ignore.Contains(a.Ip)).Select(a => $"{a.Ip}/{a.Prefix}");
        var b = Fixed(before, ignore).ToHashSet();
        var a = Fixed(after, ignore).ToHashSet();
        foreach (var x in a.Except(b)) diffs.Add($"Extra address {x}.");
        foreach (var x in b.Except(a)) diffs.Add($"Missing address {x}.");
        if (!before.Dhcp)
        {
            if (!before.Gateways.SequenceEqual(after.Gateways)) diffs.Add($"Gateway was {Join(before.Gateways)}, is now {Join(after.Gateways)}.");
            if (!before.Dns.SequenceEqual(after.Dns)) diffs.Add($"DNS was {Join(before.Dns)}, is now {Join(after.Dns)}.");
        }
        return diffs;
    }

    private static string Join(List<string> l) => l.Count == 0 ? "none" : string.Join(", ", l);
}
