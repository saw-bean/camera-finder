using System.Collections.Concurrent;
using System.Net;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Dhcp;

/// <summary>Raw Ethernet frames on one adapter: receive everything, send a frame out of exactly that adapter.</summary>
public interface IFrameIo : IDisposable
{
    /// <summary>Calls <paramref name="onFrame"/> for each frame until cancelled.</summary>
    void Run(Action<byte[]> onFrame, CancellationToken ct);
    void Send(byte[] frame);
}

/// <summary>A device seen asking for an address (DHCP), i.e. found only by its MAC.</summary>
public sealed record DhcpClient
{
    public required string Mac { get; init; }
    public string? Hostname { get; init; }
    public string? VendorClass { get; init; }
    /// <summary>The address it asked for (it had one before), if any.</summary>
    public string? RequestedIp { get; init; }
    public int Requests { get; init; }
    public DateTime FirstSeen { get; init; } = DateTime.Now;
    public DateTime LastSeen { get; init; } = DateTime.Now;
    /// <summary>The address Camera Finder gave it, once it accepted it.</summary>
    public string? LeasedIp { get; init; }

    public bool Matches(string text)
    {
        string hex = new(text.Where(Uri.IsHexDigit).ToArray());
        string mine = new(Mac.Where(Uri.IsHexDigit).ToArray());
        return hex.Length >= 4 && mine.EndsWith(hex, StringComparison.OrdinalIgnoreCase)
               || (Hostname?.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) ?? false);
    }
}

/// <summary>
/// A minimal DHCP server for devices that wait for an address - typically access controllers in their factory
/// "DHCP" mode (Kantech KT-400/KT-1 and others) plugged straight into the laptop, where no DHCP server exists, so
/// they have no IP at all and only show up by MAC.
///
/// Safety rules (it must never compete with a site's real DHCP server):
/// <list type="bullet">
/// <item>It answers only MACs the user approved, one by one. Every other request is only reported.</item>
/// <item>It only runs in isolated mode, on the Ethernet port, from an address in a range no other adapter uses, and
/// sends through Npcap on exactly that adapter (never Wi-Fi).</item>
/// <item>It gives no gateway and no DNS: the device can only talk to this laptop. Leases are short (1 hour).</item>
/// <item>When another DHCP server answers on the cable, it is reported (<see cref="OtherServers"/>) so the user can
/// let the site's server do its job instead.</item>
/// </list>
/// </summary>
public sealed class DhcpResponder : IDisposable
{
    public const uint LeaseSeconds = 3600;
    private readonly IFrameIo _io;
    private readonly byte[] _serverMac;
    private readonly Subnet _subnet;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, bool> _approved = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IPAddress> _leases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DhcpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _otherServers = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public IPAddress ServerIp { get; }
    public Subnet Subnet => _subnet;

    /// <summary>A device asked for an address (approved or not), or accepted one (<see cref="DhcpClient.LeasedIp"/> set).</summary>
    public event Action<DhcpClient>? ClientSeen;
    /// <summary>Another DHCP server answered on the cable.</summary>
    public event Action<IPAddress>? OtherServerSeen;

    public IReadOnlyCollection<DhcpClient> Clients => _clients.Values.ToList();
    public IReadOnlyCollection<IPAddress> OtherServers => _otherServers.Keys.Select(IPAddress.Parse).ToList();

    /// <param name="serverIp">This laptop's address in <paramref name="subnet"/> (added by isolated mode).</param>
    /// <param name="serverMac">The Ethernet adapter's MAC.</param>
    public DhcpResponder(IFrameIo io, IPAddress serverIp, Subnet subnet, byte[] serverMac, Action<string> log)
    {
        if (!subnet.Contains(serverIp)) throw new ArgumentException("The server address must be in the range it hands out.");
        _io = io;
        ServerIp = serverIp;
        _subnet = subnet;
        _serverMac = serverMac;
        _log = log;
    }

    public void Start() => _loop ??= Task.Run(() =>
    {
        try { _io.Run(OnFrame, _cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log("DHCP for devices stopped: " + ex.Message); }
    });

    /// <summary>Lets the device with this MAC get an address. Returns the address it will be offered.</summary>
    public IPAddress Approve(string mac, ISet<IPAddress> inUse)
    {
        mac = Normalize(mac);
        _approved[mac] = true;
        var ip = _leases.GetOrAdd(mac, _ => NextFree(inUse));
        _log($"{mac} may now get {ip} from Camera Finder (DHCP, {LeaseSeconds / 60} min, no gateway). Waiting for it to ask (devices retry every few seconds to a minute).");
        return ip;
    }

    public bool IsApproved(string mac) => _approved.ContainsKey(Normalize(mac));

    private IPAddress NextFree(ISet<IPAddress> inUse)
    {
        var taken = _leases.Values.Select(Ipv4.ToUInt).ToHashSet();
        // .100-.199 of the range, never the laptop's own address or anything seen on the cable.
        for (uint a = _subnet.Network + 100; a <= Math.Min(_subnet.Network + 199, _subnet.Broadcast - 1); a++)
        {
            var ip = Ipv4.FromUInt(a);
            if (!taken.Contains(a) && !ip.Equals(ServerIp) && !inUse.Contains(ip)) return ip;
        }
        throw new InvalidOperationException($"No free address left in {_subnet}.");
    }

    private void OnFrame(byte[] frame)
    {
        var c = DhcpCodec.FromFrame(frame);
        if (c == null) return;
        var m = c.Message;
        if (c.FromServer)
        {
            if (!c.SourceIp.Equals(ServerIp) && m.Type is DhcpType.Offer or DhcpType.Ack && _otherServers.TryAdd(c.SourceIp.ToString(), DateTime.Now))
            {
                _log($"Another DHCP server answers on this cable: {c.SourceIp}. Devices here should get their address from it.");
                OtherServerSeen?.Invoke(c.SourceIp);
            }
            return;
        }
        if (!c.FromClient || m.Op != 1) return;
        string mac = Normalize(m.Mac);
        var client = _clients.AddOrUpdate(mac,
            _ => new DhcpClient { Mac = mac, Hostname = m.Hostname, VendorClass = m.VendorClass, RequestedIp = m.RequestedIp?.ToString(), Requests = 1 },
            (_, old) => old with
            {
                Hostname = m.Hostname ?? old.Hostname, VendorClass = m.VendorClass ?? old.VendorClass,
                RequestedIp = m.RequestedIp?.ToString() ?? old.RequestedIp, Requests = old.Requests + 1, LastSeen = DateTime.Now,
            });
        ClientSeen?.Invoke(client);

        var reply = Handle(m, mac);
        if (reply == null) return;
        try { _io.Send(DhcpCodec.BuildFrame(_serverMac, ServerIp, reply.Value.Packet)); }
        catch (Exception ex) { _log("Could not send the DHCP answer: " + ex.Message); return; }
        if (reply.Value.Type == DhcpType.Ack)
        {
            var leased = _clients.AddOrUpdate(mac, _ => client with { LeasedIp = _leases[mac].ToString() }, (_, old) => old with { LeasedIp = _leases[mac].ToString() });
            _log($"{mac}{(leased.Hostname != null ? $" ({leased.Hostname})" : "")} accepted {leased.LeasedIp}.");
            ClientSeen?.Invoke(leased);
        }
    }

    /// <summary>The answer to one client message, or null (not approved, or not for us).</summary>
    public (byte[] Packet, DhcpType Type)? Handle(DhcpMessage m, string mac)
    {
        if (!_approved.ContainsKey(mac) || !_leases.TryGetValue(mac, out var lease)) return null;
        var mask = _subnet.MaskAddress;
        switch (m.Type)
        {
            case DhcpType.Discover:
                return (DhcpCodec.BuildReply(m, DhcpType.Offer, ServerIp, lease, mask, LeaseSeconds), DhcpType.Offer);
            case DhcpType.Request:
                // Selecting another server's offer: stay out of it.
                if (m.ServerId != null && !m.ServerId.Equals(ServerIp)) return null;
                var wanted = m.RequestedIp ?? (m.ClientIp.Equals(IPAddress.Any) ? null : m.ClientIp);
                if (wanted != null && !wanted.Equals(lease))
                    return (DhcpCodec.BuildReply(m, DhcpType.Nak, ServerIp, null, null, 0), DhcpType.Nak); // its old address: start over with ours
                return (DhcpCodec.BuildReply(m, DhcpType.Ack, ServerIp, lease, mask, LeaseSeconds), DhcpType.Ack);
            case DhcpType.Release:
            case DhcpType.Decline:
                if (m.Type == DhcpType.Decline)
                {
                    _log($"{mac} says {lease} is already used on the cable; it will be offered another address.");
                    _leases.TryRemove(mac, out _);
                    _leases[mac] = NextFree(new HashSet<IPAddress> { lease });
                }
                return null;
            default:
                return null;
        }
    }

    public static string Normalize(string mac)
    {
        string hex = new(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return mac.ToUpperInvariant();
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))).ToUpperInvariant();
    }

    /// <summary>
    /// A range for handing out addresses that no adapter of the laptop uses (so isolated mode can join it): the
    /// first of 192.168.254.0/24, 10.254.254.0/24, 172.31.254.0/24 that is free.
    /// </summary>
    public static Subnet? PickRange(IEnumerable<(IPAddress Ip, int Prefix)> laptopAddresses)
    {
        var used = laptopAddresses.Where(a => !Ipv4.IsLinkLocal(a.Ip)).Select(a => Subnet.Of(a.Ip, a.Prefix)).ToList();
        foreach (var s in new[] { "192.168.254.0/24", "10.254.254.0/24", "172.31.254.0/24" }.Select(Subnet.Parse))
            if (!used.Any(u => u.Contains(s.NetworkAddress) || s.Contains(u.NetworkAddress))) return s;
        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(3)); } catch { }
        _io.Dispose();
    }
}
