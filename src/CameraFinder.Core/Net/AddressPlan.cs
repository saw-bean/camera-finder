using System.Net;

namespace CameraFinder.Core.Net;

/// <summary>Works out new addresses for several devices at once: "give these 12 cameras .101 onwards".</summary>
public static class AddressPlan
{
    /// <summary>
    /// The next <paramref name="count"/> free host addresses from <paramref name="start"/> upwards, inside the subnet
    /// (<paramref name="prefix"/>), skipping addresses in <paramref name="taken"/> and the gateway. Fewer are returned
    /// when the subnet runs out.
    /// </summary>
    public static List<IPAddress> Sequential(IPAddress start, int prefix, int count, IEnumerable<IPAddress> taken, IPAddress? gateway = null)
    {
        var used = new HashSet<IPAddress>(taken);
        if (gateway != null) used.Add(gateway);
        var net = Subnet.Of(start, prefix);
        var list = new List<IPAddress>();
        uint lastHost = prefix >= 31 ? net.Broadcast : net.Broadcast - 1;
        for (uint a = Math.Max(Ipv4.ToUInt(start), prefix >= 31 ? net.Network : net.Network + 1); a <= lastHost && list.Count < count; a++)
        {
            var ip = Ipv4.FromUInt(a);
            if (!used.Contains(ip)) list.Add(ip);
            if (a == uint.MaxValue) break;
        }
        return list;
    }

    /// <summary>Why these settings will not work, in plain words, or null when they are fine.</summary>
    public static string? Problem(IPAddress? address, int prefix, IPAddress? gateway)
    {
        if (address == null) return "Enter the new IP address.";
        if (prefix is < 8 or > 30) return "The subnet mask does not look right (for most sites it is 255.255.255.0).";
        if (!Ipv4.IsUsableHost(address)) return $"{address} cannot be used for a device.";
        var net = Subnet.Of(address, prefix);
        uint a = Ipv4.ToUInt(address);
        if (a == net.Network || a == net.Broadcast) return $"{address} is the network's own address (it ends in .0 or .255 here); pick another.";
        if (gateway != null && !net.Contains(gateway)) return $"The gateway {gateway} is not in the same network as {address}/{prefix}.";
        if (gateway != null && gateway.Equals(address)) return "The camera cannot have the gateway's address.";
        return null;
    }
}
