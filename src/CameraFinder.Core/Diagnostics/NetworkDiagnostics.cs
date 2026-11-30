using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Diagnostics;

public enum Severity { Ok, Info, Warning, Problem }

/// <summary>One thing the diagnostics noticed, with what it means and what to do.</summary>
public sealed record Finding(Severity Severity, string Title, string Explanation, string Action);

/// <summary>One IPv4 route.</summary>
public sealed record RouteEntry(string Destination, int Prefix, string NextHop, int InterfaceIndex, int Metric)
{
    public bool IsDefault => Destination == "0.0.0.0" && Prefix == 0;
    public override string ToString() => $"{Destination}/{Prefix} via {(NextHop == "0.0.0.0" ? "on-link" : NextHop)} (if {InterfaceIndex}, metric {Metric})";
}

/// <summary>An adapter with its Windows interface index (to match routes and neighbors).</summary>
public sealed record AdapterInfo(AdapterConfig Config, int IfIndex);

/// <summary>Everything the analysis looks at, collected once (so it can be tested with made-up input).</summary>
public sealed record DiagnosticInput
{
    public required IReadOnlyList<AdapterInfo> Adapters { get; init; }
    public required IReadOnlyList<RouteEntry> Routes { get; init; }
    /// <summary>The Ethernet adapter the devices are on.</summary>
    public string? SelectedAdapterId { get; init; }
    /// <summary>Devices from the last scan (for conflicts and gateway checks).</summary>
    public IReadOnlyCollection<Device> Devices { get; init; } = Array.Empty<Device>();
    /// <summary>The device being diagnosed, if any.</summary>
    public IPAddress? Target { get; init; }
    /// <summary>Addresses isolated mode added (not the adapter's own configuration).</summary>
    public IReadOnlyCollection<string> AddedByCameraFinder { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Network diagnostics in plain words: link, DHCP, duplicate addresses, subnet mismatches, overlapping ranges and
/// gateway conflicts. <see cref="Analyze"/> only reasons about a snapshot, so every rule is tested;
/// <see cref="Collect"/> reads the real machine.
/// </summary>
public static class NetworkDiagnostics
{
    public static DiagnosticInput Collect(string? selectedAdapterId, IReadOnlyCollection<Device>? devices = null, IPAddress? target = null,
        IReadOnlyCollection<string>? added = null)
    {
        var adapters = new List<AdapterInfo>();
        foreach (var c in AdapterConfig.ReadAll())
        {
            int idx = 0;
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == c.Id);
                idx = nic?.GetIPProperties().GetIPv4Properties()?.Index ?? 0;
            }
            catch { }
            adapters.Add(new AdapterInfo(c, idx));
        }
        return new DiagnosticInput
        {
            Adapters = adapters, Routes = RouteTable.Read(), SelectedAdapterId = selectedAdapterId,
            Devices = devices ?? Array.Empty<Device>(), Target = target, AddedByCameraFinder = added ?? Array.Empty<string>(),
        };
    }

    public static List<Finding> Analyze(DiagnosticInput input)
    {
        var f = new List<Finding>();
        var sel = input.Adapters.FirstOrDefault(a => a.Config.Id == input.SelectedAdapterId);
        var others = input.Adapters.Where(a => a != sel && a.Config.Up).ToList();
        var added = input.AddedByCameraFinder.ToHashSet();

        // ---- the Ethernet port
        if (sel == null)
            f.Add(new(Severity.Info, "No Ethernet adapter selected", "Pick the adapter the device is plugged into to check its link and addresses.", "Choose it under Adapter."));
        else
        {
            var c = sel.Config;
            if (!c.Up)
                f.Add(new(Severity.Problem, $"{c.Name}: no link",
                    "Windows sees no signal on the cable. Nothing can be found until there is a link.",
                    "Check the cable is in on both ends, try another cable or switch port, and check the device has power (PoE budget, injector)."));
            else
            {
                if (c.Speed is > 0 and <= 10_000_000)
                    f.Add(new(Severity.Problem, $"{c.Name}: link only {c.SpeedText}",
                        "A 10 Mbit/s link usually means a damaged cable, a bad connector or a port forced to 10 Mbit/s.",
                        "Re-terminate or replace the cable; check the switch port's speed/duplex settings."));
                else if (c.Speed is > 10_000_000 and <= 100_000_000)
                    f.Add(new(Severity.Info, $"{c.Name}: link at {c.SpeedText}",
                        "Many cameras are 100 Mbit/s, so this can be normal. If both ends are gigabit, one damaged pair (of four) forces 100 Mbit/s.",
                        "If the device and switch are gigabit, test or replace the cable."));
                else f.Add(new(Severity.Ok, $"{c.Name}: link up at {c.SpeedText}", "The cable and the port are connected.", ""));

                var own = c.Addresses.Where(a => !added.Contains(a.Ip)).ToList();
                if (own.Count == 0)
                    f.Add(new(Severity.Problem, $"{c.Name} has no IPv4 address", "Windows has not given this adapter an address yet.",
                        "Wait a few seconds after plugging in, or turn on isolated mode so Camera Finder adds addresses in the device ranges."));
                else if (c.Dhcp && own.All(a => a.Ip.StartsWith("169.254.")))
                    f.Add(new(Severity.Info, $"{c.Name}: no DHCP server answered",
                        $"The adapter is set to get an address automatically, but nothing handed one out, so Windows gave itself {own[0].Ip}. " +
                        "That is normal on a direct cable to a device or on a camera network without a DHCP server.",
                        "Nothing to fix for Camera Finder: isolated mode adds an address in each device's range. If the site does have a DHCP server, check its scope and the VLAN of the port."));

                // Duplicate address: the laptop's own address in Windows' "duplicate" state shows as missing; a device answering for it is caught by the scan.
                foreach (var a in own)
                {
                    var clash = input.Devices.FirstOrDefault(d => d.Ip.ToString() == a.Ip);
                    if (clash != null)
                        f.Add(new(Severity.Problem, $"Another device uses this laptop's address {a.Ip}",
                            $"{clash.Mac ?? "A device"} ({clash.Vendor ?? "unknown maker"}) answers for {a.Ip}. Two devices with one address both lose connections.",
                            "Change the laptop's static address, or the device's, so each is unique."));
                }

                if (c.Gateways.Count > 0 && !input.Devices.Any(d => c.Gateways.Contains(d.Ip.ToString())) && input.Devices.Count > 0)
                    f.Add(new(Severity.Warning, $"Gateway {string.Join(", ", c.Gateways)} not found on {c.Name}",
                        "The adapter has a gateway configured, but the scan did not find a device at that address on the cable.",
                        "On a closed camera network a gateway is not needed: remove it from the laptop's static settings so it does not compete with Wi-Fi."));
            }
        }

        // ---- address conflicts between devices
        foreach (var d in input.Devices.Where(d => d.ConflictingMacs.Count > 0))
            f.Add(new(Severity.Problem, $"IP address conflict on {d.Ip}",
                $"More than one device answers for {d.Ip}: {d.Mac} and {string.Join(", ", d.ConflictingMacs)}. Connections to it will drop or reach the wrong device.",
                "Give one of them a different address (check the label MACs to tell them apart)."));

        // ---- ranges shared with another adapter, and gateway competition
        if (sel != null)
        {
            foreach (var mine in sel.Config.Addresses.Where(a => !a.Ip.StartsWith("169.254.")))
            {
                var subnet = Subnet.Of(IPAddress.Parse(mine.Ip), mine.Prefix);
                foreach (var o in others)
                    foreach (var theirs in o.Config.Addresses.Where(a => !a.Ip.StartsWith("169.254.")))
                    {
                        var ts = Subnet.Of(IPAddress.Parse(theirs.Ip), theirs.Prefix);
                        if (ts.Contains(subnet.NetworkAddress) || subnet.Contains(ts.NetworkAddress))
                            f.Add(new(Severity.Warning, $"{sel.Config.Name} and {o.Config.Name} use the same range",
                                $"{mine.Ip}/{mine.Prefix} on {sel.Config.Name} overlaps {theirs.Ip}/{theirs.Prefix} on {o.Config.Name}. Windows sends traffic for that range to only one of them.",
                                $"Disconnect {o.Config.Name} while working on the device, or use isolated mode, which reaches devices in that range through single-device routes."));
                    }
            }

            var defaults = input.Routes.Where(r => r.IsDefault).ToList();
            var selDefault = defaults.Where(r => r.InterfaceIndex == sel.IfIndex).OrderBy(r => r.Metric).FirstOrDefault();
            var otherDefault = defaults.Where(r => r.InterfaceIndex != sel.IfIndex && others.Any(o => o.IfIndex == r.InterfaceIndex)).OrderBy(r => r.Metric).FirstOrDefault();
            if (selDefault != null && otherDefault != null)
            {
                var otherName = others.First(o => o.IfIndex == otherDefault.InterfaceIndex).Config.Name;
                if (selDefault.Metric <= otherDefault.Metric)
                    f.Add(new(Severity.Warning, $"Internet traffic goes through {sel.Config.Name}",
                        $"Both {sel.Config.Name} (gateway {selDefault.NextHop}) and {otherName} (gateway {otherDefault.NextHop}) have a default gateway, and {sel.Config.Name}'s is preferred, so internet traffic is sent into the device network.",
                        $"Remove the gateway from {sel.Config.Name}'s static settings, or raise its interface metric, so the internet stays on {otherName}."));
                else
                    f.Add(new(Severity.Ok, $"Internet stays on {otherName}", $"{sel.Config.Name} also has a gateway, but {otherName}'s is preferred.", ""));
            }
            var gwSet = sel.Config.Gateways.ToHashSet();
            foreach (var o in others.Where(o => o.Config.Gateways.Any(gwSet.Contains)))
                f.Add(new(Severity.Warning, $"Same gateway address on {sel.Config.Name} and {o.Config.Name}",
                    $"Both point to {string.Join(", ", o.Config.Gateways.Where(gwSet.Contains))}, but they are different networks: one of them reaches the wrong device.",
                    $"Remove the gateway from {sel.Config.Name}."));
        }

        // ---- the device being diagnosed
        if (input.Target is { } t)
        {
            var device = input.Devices.FirstOrDefault(d => d.Ip.Equals(t));
            bool inOwnRange = sel != null && sel.Config.Addresses.Any(a => Subnet.Of(IPAddress.Parse(a.Ip), a.Prefix).Contains(t));
            var viaOther = others.FirstOrDefault(o => o.Config.Addresses.Any(a => !a.Ip.StartsWith("169.254.") && Subnet.Of(IPAddress.Parse(a.Ip), a.Prefix).Contains(t)));
            if (viaOther != null && !inOwnRange)
                f.Add(new(Severity.Warning, $"{t} is in {viaOther.Config.Name}'s range",
                    $"Windows would send traffic for {t} to {viaOther.Config.Name}, not to the Ethernet cable.",
                    "Use isolated mode (it adds a route for this one device on the Ethernet adapter), or disconnect the other network."));
            else if (!inOwnRange)
                f.Add(new(Severity.Info, $"{t} is in a different subnet from the laptop",
                    $"The laptop has no address in {Reach.RangeFor(t)}, so the device cannot answer it directly (this is the usual reason a device is \"found but not reachable\").",
                    "Turn on isolated mode: Camera Finder adds an address in that range for as long as you need it, then removes it."));
            else f.Add(new(Severity.Ok, $"The laptop is in {t}'s subnet", "Traffic to the device goes straight over the cable.", ""));
            if (device?.UnreachableReason is { } why)
                f.Add(new(Severity.Info, $"{t} was found but not reached during the scan", $"Reason: {why}.", "Turn off safe mode or start isolated mode, then scan again."));
        }

        return f.OrderByDescending(x => x.Severity).ToList();
    }

    // ------------------------------------------------------------------ TCP check

    /// <summary>Is <paramref name="port"/> open? Returns the connect time, or the error.</summary>
    public static async Task<(bool Open, long Ms, string? Error)> TcpCheckAsync(IPAddress ip, int port, IPAddress? source, TimeSpan timeout, CancellationToken ct)
    {
        using var client = BoundSocket.Tcp(source);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(ip, port, cts.Token);
            return (true, sw.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, sw.ElapsedMilliseconds, "no answer (filtered or device off)"); }
        catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
        { return (false, sw.ElapsedMilliseconds, "refused (device is there, nothing listens on this port)"); }
        catch (Exception ex) { return (false, sw.ElapsedMilliseconds, ex.Message); }
    }
}

/// <summary>Reads the IPv4 routing table. Windows: GetIpForwardTable. Linux: /proc/net/route.</summary>
public static class RouteTable
{
    public static List<RouteEntry> Read()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return ReadWindows();
            if (File.Exists("/proc/net/route")) return ParseProcRoute(File.ReadAllLines("/proc/net/route"));
        }
        catch { }
        return new();
    }

    /// <summary>Linux /proc/net/route: hex little-endian addresses.</summary>
    public static List<RouteEntry> ParseProcRoute(IEnumerable<string> lines)
    {
        var list = new List<RouteEntry>();
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split('\t', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
            if (f.Length < 8) continue;
            try
            {
                IPAddress Hex(string h) => new(BitConverter.GetBytes(Convert.ToUInt32(h, 16)));
                var dest = Hex(f[1]);
                var gw = Hex(f[2]);
                var mask = Hex(f[7]);
                list.Add(new RouteEntry(dest.ToString(), Ipv4.PrefixFromMask(mask), gw.ToString(), 0, int.Parse(f[6])));
            }
            catch (FormatException) { }
        }
        return list;
    }

    // MIB_IPFORWARDROW: 14 DWORDs (dest, mask, policy, nexthop, ifindex, type, proto, age, nexthopAS, metric1-5).
    private static List<RouteEntry> ReadWindows()
    {
        var list = new List<RouteEntry>();
        int size = 0;
        GetIpForwardTable(IntPtr.Zero, ref size, false);
        if (size <= 0) return list;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpForwardTable(buf, ref size, true) != 0) return list;
            int count = Marshal.ReadInt32(buf);
            for (int i = 0; i < count; i++)
            {
                IntPtr row = buf + 4 + i * 56;
                IPAddress A(int off) => new(BitConverter.GetBytes((uint)Marshal.ReadInt32(row, off)));
                list.Add(new RouteEntry(A(0).ToString(), Ipv4.PrefixFromMask(A(4)), A(12).ToString(), Marshal.ReadInt32(row, 16), Marshal.ReadInt32(row, 36)));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpForwardTable(IntPtr table, ref int size, bool order);
}
