using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace CameraFinder.Core.Net;

/// <summary>Gives the laptop an address in another range on the same cable, so it can talk to devices there.</summary>
public interface IAddressJoiner
{
    /// <summary>
    /// Adds a free address in <paramref name="subnet"/> to the adapter and returns it, or null. With
    /// <paramref name="near"/> (the device to reach), addresses close to it are tried first, so the laptop is inside the
    /// device's own subnet even when its mask is smaller than /24.
    /// </summary>
    Task<IPAddress?> AddFreeAddressAsync(Adapter adapter, Subnet subnet, ISet<IPAddress> avoid, CancellationToken ct, IPAddress? near = null);

    /// <summary>
    /// Reaches one device without taking over its whole range (a public-looking address, or a range Wi-Fi already
    /// uses): adds a /32 address in the device's /24 and a route for that one device on the adapter. Returns the
    /// address to send from, or null.
    /// </summary>
    Task<IPAddress?> AddHostRouteAsync(Adapter adapter, IPAddress device, ISet<IPAddress> avoid, CancellationToken ct);
}

/// <summary>An address this app added. <paramref name="ByUser"/>: typed in the Network Manager rather than added by a scan.</summary>
public sealed record AddedAddress(string AdapterName, string Ip, string Mask, bool ByUser = false);

/// <summary>A route to one device, sent from <paramref name="Source"/> (a /32 address this app added).</summary>
/// <param name="Owned">False when the route was there already: it is used but never removed.</param>
public sealed record HostRoute(string AdapterName, string Target, string Source, bool Owned = true);

/// <summary>Everything isolated mode has changed, as saved in the journal and shown in the Network Manager.</summary>
public sealed record NetworkStatus
{
    public bool Active { get; init; }
    public string? AdapterId { get; init; }
    public string? AdapterName { get; init; }
    public DateTime? StartedUtc { get; init; }
    /// <summary>The adapter as it was before anything was changed.</summary>
    public AdapterConfig? Backup { get; init; }
    public List<AddedAddress> Addresses { get; init; } = new();
    public List<HostRoute> HostRoutes { get; init; } = new();
    /// <summary>Adapters where DHCP/static coexistence was switched on (DHCP adapters) and must be switched off again.</summary>
    public List<string> CoexistenceEnabledOn { get; init; } = new();

    public bool HasChanges => Addresses.Count + HostRoutes.Count + CoexistenceEnabledOn.Count > 0;

    /// <summary><paramref name="adapter"/> with the one-device routes added on it (for <see cref="Reach.SourceFor(Adapter, IPAddress)"/>).</summary>
    public Adapter Apply(Adapter adapter) => adapter with
    {
        HostRoutes = HostRoutes.Where(r => r.AdapterName == adapter.Name).Select(r => (IPAddress.Parse(r.Target), IPAddress.Parse(r.Source))).ToList(),
    };

    /// <summary>Is <paramref name="ip"/> an address this app added?</summary>
    public bool IsOurs(IPAddress? ip) => ip != null && Addresses.Any(a => a.Ip == ip.ToString());
}

/// <summary>Outcome of starting or ending isolated mode.</summary>
/// <param name="Differences">After ending: what still differs from the backup (empty = adapter back exactly as it was).</param>
public sealed record IsolationResult(bool Ok, string Message, List<string>? Differences = null);

/// <summary>What the app uses to change the network: in this process (administrator) or through the Camera Finder service.</summary>
public interface INetworkManager : IAddressJoiner
{
    /// <summary>The last known state (refreshed by every call).</summary>
    NetworkStatus Status { get; }
    Task<NetworkStatus> RefreshAsync(CancellationToken ct);
    Task<IsolationResult> StartAsync(string adapterId, CancellationToken ct);
    /// <summary>Removes everything this app added and checks the adapter is back as it was before <see cref="StartAsync"/>.</summary>
    Task<IsolationResult> StopAsync(CancellationToken ct);
    /// <summary>Adds an address the user typed (e.g. the laptop address a device's manual asks for).</summary>
    Task<IsolationResult> AddUserAddressAsync(string adapterId, IPAddress ip, int prefix, CancellationToken ct);
    Task<IsolationResult> RemoveAddressAsync(IPAddress ip, CancellationToken ct);
}

/// <summary>
/// Isolated network mode on one Ethernet adapter: the laptop gets addresses in the ranges of the devices on the cable,
/// and gives them back afterwards.
///
/// Rules (the whole point of the mode):
/// <list type="bullet">
/// <item>Only wired adapters. Wi-Fi and virtual/VPN adapters are never changed.</item>
/// <item>Only additions: addresses (and, for single devices, /32 routes in the active store). The adapter's own
/// address, DHCP, gateway, DNS and metric are never touched, so the internet route stays exactly as it was.</item>
/// <item>A range that another adapter (Wi-Fi) already uses is never taken over: such devices get a one-device route
/// instead, so the laptop's traffic to the rest of that range still goes where it went before.</item>
/// <item>Every change is written to the journal BEFORE it is made. If the app, the service or Windows stops, the
/// next start undoes it (<see cref="Recover"/>).</item>
/// <item>The adapter is snapshotted first; ending the mode compares it with the snapshot and reports any difference.</item>
/// </list>
/// </summary>
public sealed class IsolatedNetwork : INetworkManager
{
    private readonly INetworkControl _net;
    private readonly Action<string> _log;
    private readonly string _journal;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<IEnumerable<AdapterConfig>> _allAdapters;
    private State _state;

    private sealed class State
    {
        public bool Active { get; set; }
        public string? AdapterId { get; set; }
        public string? AdapterName { get; set; }
        public DateTime? StartedUtc { get; set; }
        public AdapterConfig? Backup { get; set; }
        public List<AddedAddress> Addresses { get; set; } = new();
        public List<HostRoute> HostRoutes { get; set; } = new();
        public List<string> CoexistenceEnabledOn { get; set; } = new();
    }

    /// <param name="stateDir">Where the journal lives (the service uses a folder only LocalSystem can write).</param>
    /// <param name="allAdapters">The laptop's adapters now (for conflict checks); default: the real ones.</param>
    public IsolatedNetwork(INetworkControl net, Action<string> log, string stateDir, Func<IEnumerable<AdapterConfig>>? allAdapters = null)
    {
        AllowVirtualAdapters = Environment.GetEnvironmentVariable("CAMERAFINDER_ALLOW_VIRTUAL_ADAPTER") == "1";
        _net = net;
        _log = log;
        _allAdapters = allAdapters ?? AdapterConfig.ReadAll;
        Directory.CreateDirectory(stateDir);
        _journal = Path.Combine(stateDir, "network-journal.json");
        _state = Load();
    }

    /// <summary>The service only trusts a journal owned by Administrators/SYSTEM (see <see cref="Service.SecureDirectory"/>).</summary>
    public bool RequireTrustedJournal { get; init; }

    /// <summary>At most this many addresses and device routes at once (a scan needs a handful).</summary>
    public const int MaxAddresses = 64, MaxHostRoutes = 64;

    /// <summary>Accept Hyper-V/VM adapters as "Ethernet" (CI machines and test VMs only have those).</summary>
    public bool AllowVirtualAdapters { get; init; }

    public static string DefaultStateDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CameraFinder", "network");

    /// <summary>The adapter as the network layer sees it now (the service never trusts names or addresses from the app).</summary>
    public Adapter? ReadAdapter(string id)
    {
        if (_net.ReadConfig(id) is not { } c) return null;
        return new Adapter(c.Id, c.Name, c.Description, 0, c.Mac, c.IsWired, c.Dhcp,
            c.Addresses.Select(a => (IPAddress.Parse(a.Ip), a.Prefix)).ToList(), c.Gateways.Select(IPAddress.Parse).ToList());
    }

    public NetworkStatus Status
    {
        get
        {
            lock (_state)
            {
                return new NetworkStatus
                {
                    Active = _state.Active, AdapterId = _state.AdapterId, AdapterName = _state.AdapterName, StartedUtc = _state.StartedUtc,
                    Backup = _state.Backup, Addresses = _state.Addresses.ToList(), HostRoutes = _state.HostRoutes.ToList(),
                    CoexistenceEnabledOn = _state.CoexistenceEnabledOn.ToList(),
                };
            }
        }
    }

    public Task<NetworkStatus> RefreshAsync(CancellationToken ct) => Task.FromResult(Status);

    // ------------------------------------------------------------------ start / stop

    public async Task<IsolationResult> StartAsync(string adapterId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return StartLocked(adapterId); }
        finally { _gate.Release(); }
    }

    private IsolationResult StartLocked(string adapterId)
    {
        if (_state.Active && _state.AdapterId == adapterId) return new IsolationResult(true, $"Isolated mode is already on for {_state.AdapterName}.");
        var config = _net.ReadConfig(adapterId);
        if (config == null) return new IsolationResult(false, "That network adapter was not found.");
        if (!config.IsWired || (Adapter.LooksVirtual(config.Description) && !AllowVirtualAdapters))
            return new IsolationResult(false, $"{config.Name} is not a physical Ethernet adapter. Isolated mode only changes the Ethernet port the device is plugged into; Wi-Fi and VPN adapters are never changed.");
        if (_state.Active) { var stop = StopLocked(); if (!stop.Ok) return stop; }

        Mutate(s =>
        {
            s.Active = true;
            s.AdapterId = config.Id;
            s.AdapterName = config.Name;
            s.StartedUtc = DateTime.UtcNow;
            s.Backup = config;
        });
        _log($"Isolated mode on for {config.Name}. Original settings saved: {Describe(config)}.");
        return new IsolationResult(true, $"Isolated mode is on for {config.Name}.");
    }

    public async Task<IsolationResult> StopAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return StopLocked(); }
        finally { _gate.Release(); }
    }

    private IsolationResult StopLocked()
    {
        var problems = new List<string>();
        var ours = _state.Addresses.Select(a => a.Ip).ToList();
        foreach (var r in _state.HostRoutes.ToList())
        {
            if (r.Owned)
            {
                var res = _net.RemoveHostRoute(r.AdapterName, IPAddress.Parse(r.Target));
                if (!res.Ok) problems.Add($"route to {r.Target}: {res.Output}");
            }
            Mutate(s => s.HostRoutes.Remove(r));
        }
        foreach (var a in _state.Addresses.ToList())
        {
            var res = _net.RemoveAddress(a.AdapterName, IPAddress.Parse(a.Ip));
            if (!res.Ok) problems.Add($"address {a.Ip}: {res.Output}");
            Mutate(s => s.Addresses.Remove(a));
        }
        foreach (var name in _state.CoexistenceEnabledOn.ToList())
        {
            var res = _net.SetDhcpStaticCoexistence(name, false);
            if (!res.Ok) problems.Add($"DHCP/static coexistence on {name}: {res.Output}");
            Mutate(s => s.CoexistenceEnabledOn.Remove(name));
        }

        var backup = _state.Backup;
        var name0 = _state.AdapterName;
        List<string> diffs = new();
        if (backup != null && _net.ReadConfig(backup.Id) is { } now) diffs = AdapterConfig.Differences(backup, now, ours);
        Mutate(s => { s.Active = false; s.AdapterId = null; s.AdapterName = null; s.StartedUtc = null; s.Backup = null; });
        try { if (!Status.HasChanges && File.Exists(_journal)) File.Delete(_journal); } catch { }

        if (problems.Count > 0)
        {
            foreach (var p in problems) _log("Could not undo " + p);
            return new IsolationResult(false, "Some changes could not be undone: " + string.Join("; ", problems), diffs);
        }
        if (name0 == null && ours.Count == 0) return new IsolationResult(true, "Isolated mode was not on.", diffs);
        string msg = diffs.Count == 0
            ? $"{name0 ?? "The adapter"} is back to its original settings."
            : $"{name0 ?? "The adapter"}: all Camera Finder changes were removed, but its settings differ from the backup (changed outside Camera Finder?): " + string.Join(" ", diffs);
        _log(msg);
        return new IsolationResult(true, msg, diffs);
    }

    /// <summary>At start-up: undoes changes a crash, power loss or restart left behind. Returns how many there were.</summary>
    public int Recover()
    {
        var st = Status;
        int n = st.Addresses.Count + st.HostRoutes.Count + st.CoexistenceEnabledOn.Count;
        if (n > 0 || st.Active)
        {
            _log($"Restoring the network after an unexpected stop: undoing {n} change(s).");
            _gate.Wait();
            try { StopLocked(); }
            finally { _gate.Release(); }
        }
        return n;
    }

    // ------------------------------------------------------------------ addresses and routes

    public async Task<IPAddress?> AddFreeAddressAsync(Adapter adapter, Subnet subnet, ISet<IPAddress> avoid, CancellationToken ct, IPAddress? near = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var config = CheckActive(adapter.Id);
            if (config == null) return null;
            var conflict = ConflictingAdapter(subnet, config.Id);
            if (conflict != null)
            {
                _log($"{subnet} is already used by {conflict} - not taking it over on {config.Name}.{(near != null ? " Reaching the device through its own route instead." : "")}");
                return near != null ? await AddHostRouteLocked(config, near, avoid, ct) : null;
            }
            // Already have one in this range (from an earlier scan or the user)?
            var have = _state.Addresses.FirstOrDefault(a => a.AdapterName == config.Name && a.Mask != "255.255.255.255" && subnet.Contains(IPAddress.Parse(a.Ip)));
            if (have != null) return IPAddress.Parse(have.Ip);
            return await AddLocked(config, subnet, subnet.MaskAddress, avoid, near, false, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IPAddress?> AddHostRouteAsync(Adapter adapter, IPAddress device, ISet<IPAddress> avoid, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var config = CheckActive(adapter.Id);
            return config == null ? null : await AddHostRouteLocked(config, device, avoid, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<IPAddress?> AddHostRouteLocked(AdapterConfig config, IPAddress device, ISet<IPAddress> avoid, CancellationToken ct)
    {
        var existing = _state.HostRoutes.FirstOrDefault(r => r.AdapterName == config.Name && r.Target == device.ToString());
        if (existing != null) return IPAddress.Parse(existing.Source);
        if (_state.HostRoutes.Count >= MaxHostRoutes) { _log($"Not adding a route to {device}: {MaxHostRoutes} device routes are already in place."); return null; }
        if (_net.IsUsedByLaptop(device))
        {
            _log($"Not adding a route to {device}: this laptop uses that address itself (DNS server or gateway), and the route would cut it off.");
            return null;
        }

        // One /32 address per /24 is enough: every device in it gets its own route from that address.
        var block = Subnet.Of(device, 24);
        var source = _state.Addresses.FirstOrDefault(a => a.AdapterName == config.Name && a.Mask == "255.255.255.255" && block.Contains(IPAddress.Parse(a.Ip))) is { } a0
            ? IPAddress.Parse(a0.Ip)
            : await AddLocked(config, block, IPAddress.Parse("255.255.255.255"), avoid, device, false, ct);
        if (source == null) return null;

        var route = new HostRoute(config.Name, device.ToString(), source.ToString());
        Mutate(s => s.HostRoutes.Add(route));
        var res = await Task.Run(() => _net.AddHostRoute(config.Name, device), ct);
        if (!res.Ok && !res.AlreadyThere)
        {
            Mutate(s => s.HostRoutes.Remove(route));
            _log($"Could not add a route to {device} on {config.Name}: {res.Output}");
            return null;
        }
        if (res.AlreadyThere) Mutate(s => { s.HostRoutes.Remove(route); s.HostRoutes.Add(route with { Owned = false }); });
        _log($"Reaching {device} through a route for that device only, from {source}.");
        return source;
    }

    public async Task<IsolationResult> AddUserAddressAsync(string adapterId, IPAddress ip, int prefix, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var config = CheckActive(adapterId);
            if (config == null) return new IsolationResult(false, "Start isolated mode on the Ethernet adapter first.");
            if (!Ipv4.IsUsableHost(ip) || prefix is < 8 or > 32) return new IsolationResult(false, $"{ip}/{prefix} is not a usable host address.");
            var subnet = Subnet.Of(ip, prefix);
            if (prefix < 32 && (Ipv4.ToUInt(ip) == subnet.Network || Ipv4.ToUInt(ip) == subnet.Broadcast))
                return new IsolationResult(false, $"{ip} is the network or broadcast address of {subnet}.");
            if (!Reach.MayJoin(ip)) return new IsolationResult(false, $"{ip} is a public address. Isolated mode only adds private (10.x, 172.16-31.x, 192.168.x), 192.0.0.x and 169.254.x addresses.");
            if (ConflictingAdapter(subnet, config.Id) is { } other)
                return new IsolationResult(false, $"{subnet} overlaps {other}. Adding it would take that range away from {other}.");
            if (config.Addresses.Any(a => a.Ip == ip.ToString())) return new IsolationResult(false, $"{config.Name} already has {ip}.");
            var added = await AddLocked(config, subnet, subnet.MaskAddress, new HashSet<IPAddress>(), null, true, ct, exactly: ip);
            return added != null
                ? new IsolationResult(true, $"Added {ip}/{prefix} to {config.Name}.")
                : new IsolationResult(false, $"{ip} could not be added (another device on the cable may already use it - see the log).");
        }
        finally { _gate.Release(); }
    }

    public async Task<IsolationResult> RemoveAddressAsync(IPAddress ip, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var a = _state.Addresses.FirstOrDefault(x => x.Ip == ip.ToString());
            if (a == null) return new IsolationResult(false, $"{ip} was not added by Camera Finder, so it is left alone.");
            foreach (var r in _state.HostRoutes.Where(r => r.Source == a.Ip).ToList())
            {
                if (r.Owned) _net.RemoveHostRoute(r.AdapterName, IPAddress.Parse(r.Target));
                Mutate(s => s.HostRoutes.Remove(r));
            }
            var res = _net.RemoveAddress(a.AdapterName, ip);
            Mutate(s => s.Addresses.Remove(a));
            return res.Ok ? new IsolationResult(true, $"Removed {ip}.") : new IsolationResult(false, $"Could not remove {ip}: {res.Output}");
        }
        finally { _gate.Release(); }
    }

    /// <summary>The active adapter's config if <paramref name="adapterId"/> is it, else null (and a log line).</summary>
    private AdapterConfig? CheckActive(string adapterId)
    {
        if (!_state.Active || _state.AdapterId != adapterId)
        {
            _log("Isolated mode is not on for this adapter, so no address was added.");
            return null;
        }
        var config = _net.ReadConfig(adapterId);
        if (config == null) _log("The Ethernet adapter has disappeared (unplugged USB adapter?).");
        return config;
    }

    /// <summary>Name of another adapter with an address in <paramref name="subnet"/>, or null.</summary>
    private string? ConflictingAdapter(Subnet subnet, string adapterId)
    {
        foreach (var other in _allAdapters().Where(a => a.Id != adapterId && a.Up))
            foreach (var addr in other.Addresses)
            {
                var ip = IPAddress.Parse(addr.Ip);
                if (Ipv4.IsLinkLocal(ip)) continue; // every adapter without DHCP has one; not a real range
                var theirs = Subnet.Of(ip, addr.Prefix);
                if (theirs.Contains(subnet.NetworkAddress) || subnet.Contains(theirs.NetworkAddress)) return $"{other.Name} ({addr.Ip}/{addr.Prefix})";
            }
        return null;
    }

    private async Task<IPAddress?> AddLocked(AdapterConfig config, Subnet subnet, IPAddress mask, ISet<IPAddress> avoid, IPAddress? near,
        bool byUser, CancellationToken ct, IPAddress? exactly = null)
    {
        if (config.Dhcp && !_state.CoexistenceEnabledOn.Contains(config.Name))
        {
            Mutate(s => s.CoexistenceEnabledOn.Add(config.Name));
            var res = _net.SetDhcpStaticCoexistence(config.Name, true);
            if (!res.Ok)
            {
                Mutate(s => s.CoexistenceEnabledOn.Remove(config.Name));
                _log($"Could not enable DHCP/static coexistence on {config.Name} (needs Windows 10 2004 or later): {res.Output}");
                return null;
            }
        }

        if (_state.Addresses.Count >= MaxAddresses) { _log($"Not adding an address in {subnet}: {MaxAddresses} are already in place."); return null; }
        var own = config.Addresses.Select(a => a.Ip).ToHashSet();
        var candidates = exactly != null ? new[] { exactly } : Candidates(subnet, near).Where(c => !avoid.Contains(c) && !own.Contains(c.ToString())).Take(6);
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var entry = new AddedAddress(config.Name, candidate.ToString(), mask.ToString(), byUser);
            Mutate(s => s.Addresses.Add(entry));
            var res = await Task.Run(() => _net.AddAddress(config.Name, candidate, mask), ct);
            if (!res.Ok)
            {
                Mutate(s => s.Addresses.Remove(entry));
                _log($"Could not add {candidate}: {res.Output}");
                return null;
            }

            var dad = await _net.WaitForAddressAsync(config.Id, candidate, ct);
            if (dad == DuplicateAddressDetectionState.Duplicate)
            {
                _log($"{candidate} is already used by another device on the cable{(exactly != null ? "" : " - trying another address")}.");
                _net.RemoveAddress(config.Name, candidate);
                Mutate(s => s.Addresses.Remove(entry));
                continue;
            }
            _log(mask.ToString() == "255.255.255.255" ? $"Added {candidate} (this address only)." : $"Joined {subnet} as {candidate}.");
            return candidate;
        }
        return null;
    }

    /// <summary>
    /// Candidate addresses. With <paramref name="near"/> (the device to reach), first the top of the /26 around it,
    /// then of the /27 and /28: whatever the device's own mask (/24 down to /28), the laptop then sits inside the
    /// device's subnet and the device answers it directly instead of sending the reply to its gateway. Then the top of
    /// the whole subnet down, avoiding the very last address (.254 is often a gateway).
    /// </summary>
    public static IEnumerable<IPAddress> Candidates(Subnet subnet, IPAddress? near = null)
    {
        var seen = new HashSet<uint>();
        if (near != null && subnet.Contains(near) && !Ipv4.IsLinkLocal(subnet.NetworkAddress) && subnet.Prefix < 28)
        {
            uint dev = Ipv4.ToUInt(near);
            foreach (int prefix in new[] { 26, 27, 28 })
            {
                if (prefix <= subnet.Prefix) continue;
                var block = Subnet.Of(near, prefix);
                for (uint a = block.Broadcast - 1, n = 0; a > block.Network && n < 4; a--)
                    if (a != dev && seen.Add(a)) { n++; yield return Ipv4.FromUInt(a); }
            }
        }
        foreach (var c in WholeRange(subnet))
            if (seen.Add(Ipv4.ToUInt(c))) yield return c;
    }

    private static IEnumerable<IPAddress> WholeRange(Subnet subnet)
    {
        if (Ipv4.IsLinkLocal(subnet.NetworkAddress))
        {
            // 169.254.0.0/16: pick from the middle of the range, away from the reserved first/last /24.
            var rnd = new Random();
            for (int i = 0; i < 20; i++)
                yield return Ipv4.FromUInt(0xA9FE0000u | (uint)rnd.Next(1, 254) << 8 | (uint)rnd.Next(10, 250));
            yield break;
        }
        if (subnet.Broadcast - subnet.Network < 6) yield break; // too small to leave room for devices
        uint top = subnet.Broadcast - 4; // .251 in a /24
        for (uint a = top; a > subnet.Network && top - a < 40; a--) yield return Ipv4.FromUInt(a);
    }

    private static string Describe(AdapterConfig c) =>
        $"{(c.Dhcp ? "DHCP" : "static")}, {(c.Addresses.Count == 0 ? "no IPv4" : string.Join(", ", c.Addresses.Select(a => $"{a.Ip}/{a.Prefix}")))}" +
        (c.Gateways.Count > 0 ? $", gateway {string.Join(", ", c.Gateways)}" : "");

    // ------------------------------------------------------------------ journal

    private void Mutate(Action<State> change)
    {
        lock (_state)
        {
            change(_state);
            try
            {
                string tmp = _journal + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_state, JsonOptions));
                File.Move(tmp, _journal, overwrite: true); // atomic: a crash mid-write never leaves half a journal
            }
            catch (Exception ex) { _log("Could not save the network journal: " + ex.Message); }
        }
    }

    private State Load()
    {
        try
        {
            if (File.Exists(_journal) && RequireTrustedJournal && !Service.SecureDirectory.Trusted(_journal))
            {
                _log("Ignored a network journal not written by Camera Finder (not owned by Administrators).");
                File.Delete(_journal);
                return new State();
            }
            if (File.Exists(_journal)) return JsonSerializer.Deserialize<State>(File.ReadAllText(_journal), JsonOptions) ?? new State();
        }
        catch (Exception ex) { _log("The network journal could not be read: " + ex.Message); }
        return new State();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
}
