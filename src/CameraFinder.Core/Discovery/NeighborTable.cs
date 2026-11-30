using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Discovery;

/// <summary>One entry of the operating system's neighbor (ARP / NDP) cache.</summary>
public sealed record Neighbor(IPAddress Ip, string Mac, int InterfaceIndex);

/// <summary>
/// Reads the devices Windows already knows on an adapter (its ARP cache, plus IPv6 neighbors), without sending
/// anything. Windows: GetIpNetTable2. Linux (tests and development): /proc/net/arp.
/// </summary>
public static class NeighborTable
{
    /// <param name="ifIndex">Only entries on this interface (0 = all).</param>
    public static List<Neighbor> Read(int ifIndex)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return ReadWindows(ifIndex);
            if (File.Exists("/proc/net/arp")) return ParseProcArp(File.ReadAllLines("/proc/net/arp"));
        }
        catch (Exception) { /* not available: the scan simply has no cache entries */ }
        return new();
    }

    /// <summary>Parses Linux's /proc/net/arp (complete entries only).</summary>
    public static List<Neighbor> ParseProcArp(IEnumerable<string> lines)
    {
        var list = new List<Neighbor>();
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6 || !IPAddress.TryParse(f[0], out var ip)) continue;
            if (f[2] != "0x2" && f[2] != "0x6") continue; // ATF_COM (complete), optionally permanent
            if (!IsRealMac(f[3])) continue;
            list.Add(new Neighbor(ip, f[3].ToUpperInvariant(), 0));
        }
        return list;
    }

    public static bool IsRealMac(string mac)
    {
        string hex = new(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || hex.All(c => c == '0') || hex.All(c => c is 'f' or 'F')) return false;
        return (Convert.ToByte(hex[..2], 16) & 1) == 0; // multicast MACs (01:00:5E..., 33:33...) are not devices
    }

    // ---- Windows: GetIpNetTable2(AF_UNSPEC). MIB_IPNET_ROW2 is 88 bytes; offsets from the Windows SDK.

    private const int RowSize = 88, OffIfIndex = 28, OffPhys = 40, OffPhysLen = 72, OffState = 76;

    private static List<Neighbor> ReadWindows(int ifIndex)
    {
        var list = new List<Neighbor>();
        if (GetIpNetTable2(0 /* AF_UNSPEC */, out IntPtr table) != 0) return list;
        try
        {
            int count = Marshal.ReadInt32(table);
            IntPtr row = table + 8;
            for (int i = 0; i < count; i++, row += RowSize)
            {
                int idx = Marshal.ReadInt32(row, OffIfIndex);
                if (ifIndex != 0 && idx != ifIndex) continue;
                int state = Marshal.ReadInt32(row, OffState);
                if (state is < 2 or > 5) continue; // Probe, Delay, Stale, Reachable (not Unreachable/Incomplete/Permanent)
                int len = Marshal.ReadInt32(row, OffPhysLen);
                if (len != 6) continue;
                var mac = new byte[6];
                Marshal.Copy(row + OffPhys, mac, 0, 6);
                string macText = OuiDatabase.FormatMac(mac);
                if (!IsRealMac(macText)) continue;

                short family = Marshal.ReadInt16(row);
                IPAddress ip;
                if (family == 2) // AF_INET: sin_addr at offset 4
                {
                    var b = new byte[4];
                    Marshal.Copy(row + 4, b, 0, 4);
                    ip = new IPAddress(b);
                }
                else if (family == 23) // AF_INET6: sin6_addr at offset 8
                {
                    var b = new byte[16];
                    Marshal.Copy(row + 8, b, 0, 16);
                    ip = new IPAddress(b);
                }
                else continue;
                list.Add(new Neighbor(ip, macText, idx));
            }
        }
        finally { FreeMibTable(table); }
        return list;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpNetTable2(ushort family, out IntPtr table);
    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr memory);

    /// <summary>IPv4 entries only.</summary>
    public static IEnumerable<Neighbor> V4(this IEnumerable<Neighbor> n) => n.Where(x => x.Ip.AddressFamily == AddressFamily.InterNetwork);
}
