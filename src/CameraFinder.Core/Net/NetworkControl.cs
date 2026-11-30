using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace CameraFinder.Core.Net;

/// <summary>Result of one network change.</summary>
/// <param name="AlreadyThere">The change was not made because it was already in place (e.g. the route existed).</param>
public readonly record struct ChangeResult(bool Ok, string Output, bool AlreadyThere = false)
{
    public static ChangeResult Success => new(true, "");
}

/// <summary>
/// The only privileged operations the app performs on Windows' network settings. Every one is narrow (one address, one
/// route, one adapter flag) and reversible. Runs inside the Camera Finder network service (LocalSystem); tests use a fake.
/// </summary>
public interface INetworkControl
{
    ChangeResult SetDhcpStaticCoexistence(string adapterName, bool enabled);
    ChangeResult AddAddress(string adapterName, IPAddress ip, IPAddress mask);
    ChangeResult RemoveAddress(string adapterName, IPAddress ip);
    ChangeResult AddHostRoute(string adapterName, IPAddress target);
    ChangeResult RemoveHostRoute(string adapterName, IPAddress target);

    /// <summary>Waits for Windows' duplicate address detection on a new address.</summary>
    Task<DuplicateAddressDetectionState?> WaitForAddressAsync(string adapterId, IPAddress ip, CancellationToken ct);

    /// <summary>The adapter's configuration as it is now (null if the adapter is gone).</summary>
    AdapterConfig? ReadConfig(string adapterId);

    /// <summary>Is <paramref name="ip"/> a DNS server or gateway of any adapter (a route to it would cut the laptop off)?</summary>
    bool IsUsedByLaptop(IPAddress ip);
}

/// <summary>
/// <see cref="INetworkControl"/> with Windows' built-in netsh. Arguments are only ever built from parsed
/// <see cref="IPAddress"/> values and adapter names that the caller has checked against the real adapter list, and
/// netsh is started directly (no shell), so nothing a device or user types can become a command.
/// Routes go in the active store only: they never survive a restart.
/// </summary>
public sealed class NetshControl : INetworkControl
{
    public static readonly NetshControl Instance = new();

    public ChangeResult SetDhcpStaticCoexistence(string adapterName, bool enabled) =>
        Netsh($"interface ipv4 set interface interface={Quote(adapterName)} dhcpstaticipcoexistence={(enabled ? "enabled" : "disabled")}");

    public ChangeResult AddAddress(string adapterName, IPAddress ip, IPAddress mask) =>
        // skipassource=false: the address is a normal address of the adapter, so the browser and every other program
        // reach devices in its range from it. Traffic to anywhere else keeps the adapter's own address (Windows picks
        // the source closest to the next hop) and the internet route is never touched.
        Netsh($"interface ipv4 add address name={Quote(adapterName)} address={V4(ip)} mask={V4(mask)} skipassource=false");

    public ChangeResult RemoveAddress(string adapterName, IPAddress ip)
    {
        var r = Netsh($"interface ipv4 delete address name={Quote(adapterName)} address={V4(ip)}");
        return r.Ok || !NotFound(r.Output) ? r : r with { Ok = true, AlreadyThere = true };
    }

    public ChangeResult AddHostRoute(string adapterName, IPAddress target)
    {
        var r = Netsh($"interface ipv4 add route prefix={V4(target)}/32 interface={Quote(adapterName)} nexthop=0.0.0.0 metric=1 store=active");
        return r.Ok || !r.Output.Contains("already exists", StringComparison.OrdinalIgnoreCase) ? r : r with { AlreadyThere = true };
    }

    public ChangeResult RemoveHostRoute(string adapterName, IPAddress target)
    {
        var r = Netsh($"interface ipv4 delete route prefix={V4(target)}/32 interface={Quote(adapterName)} nexthop=0.0.0.0 store=active");
        return r.Ok || !NotFound(r.Output) ? r : r with { Ok = true, AlreadyThere = true };
    }

    public async Task<DuplicateAddressDetectionState?> WaitForAddressAsync(string adapterId, IPAddress ip, CancellationToken ct)
    {
        DuplicateAddressDetectionState? last = null;
        for (int i = 0; i < 25; i++)
        {
            await Task.Delay(200, ct);
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == adapterId);
            var ua = nic?.GetIPProperties().UnicastAddresses.FirstOrDefault(u => u.Address.Equals(ip));
            if (ua == null) continue;
            if (!OperatingSystem.IsWindows()) return DuplicateAddressDetectionState.Preferred;
            last = ua.DuplicateAddressDetectionState;
            if (last is DuplicateAddressDetectionState.Preferred or DuplicateAddressDetectionState.Duplicate) return last;
        }
        return last;
    }

    public AdapterConfig? ReadConfig(string adapterId) => AdapterConfig.Read(adapterId);

    public bool IsUsedByLaptop(IPAddress ip)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            {
                var p = n.GetIPProperties();
                return p.DnsAddresses.Contains(ip) || p.GatewayAddresses.Any(g => g.Address.Equals(ip));
            });
        }
        catch (NetworkInformationException) { return false; }
    }

    private static bool NotFound(string output) =>
        output.Contains("not found", StringComparison.OrdinalIgnoreCase) || output.Contains("cannot find", StringComparison.OrdinalIgnoreCase);

    /// <summary>netsh quoting for an adapter name. Names containing a quote are refused (Windows does not allow them).</summary>
    private static string Quote(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException("Invalid adapter name.", nameof(name));
        return "\"" + name + "\"";
    }

    private static string V4(IPAddress ip) =>
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? ip.ToString() : throw new ArgumentException("IPv4 only.");

    private static ChangeResult Netsh(string args)
    {
        if (!OperatingSystem.IsWindows()) return new ChangeResult(false, "Network changes are only supported on Windows.");
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return new ChangeResult(false, "netsh did not finish in 15 s."); }
            return new ChangeResult(p.ExitCode == 0, (stdout.Result + stderr.Result).Trim());
        }
        catch (Exception ex) { return new ChangeResult(false, ex.Message); }
    }
}
