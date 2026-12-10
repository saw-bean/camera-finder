using System.Collections.Concurrent;
using System.Net;
using CameraFinder.Core.Capture;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Discovery;

public sealed class ScanOptions
{
    /// <summary>How long to listen passively for devices announcing themselves.</summary>
    public TimeSpan ListenTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait for replies to ONVIF/SSDP probes.</summary>
    public TimeSpan ProbeTime { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Safe mode: only listen and send discovery probes. Never adds addresses to the laptop and never sweeps.
    /// Use on sensitive client networks.
    /// </summary>
    public bool SafeMode { get; init; }

    /// <summary>Maximum number of extra ranges to join automatically.</summary>
    public int MaxExtraRanges { get; init; } = 6;
    /// <summary>At most this many devices with public-looking addresses get a one-device route during a scan.</summary>
    public int MaxHostRoutes { get; init; } = 16;

    /// <summary>
    /// Also ask with manufacturer discovery protocols (Hikvision SADP, Dahua, Hanwha, Bosch, i-PRO, Vivotek, Sony,
    /// Ubiquiti, Axis/Arecont mDNS). These are read-only "who is there?" requests, allowed in safe mode too.
    /// </summary>
    public bool VendorProtocols { get; init; } = true;

    /// <summary>Send ONVIF, SSDP and manufacturer discovery probes. Off in demo mode (nothing is sent).</summary>
    public bool SendProbes { get; init; } = true;

    /// <summary>Check ports and read web pages of found devices (step 4). Only turned off in tests.</summary>
    public bool ReadDetails { get; init; } = true;

    /// <summary>Hide the laptop itself (Windows answers its own SSDP searches). Only turned off in tests.</summary>
    public bool HideOwnAddresses { get; init; } = true;

    /// <summary>Ranges the user expects devices in (Settings), joined and swept even if nothing was heard there.</summary>
    public IReadOnlyList<Subnet> CandidateRanges { get; init; } = Array.Empty<Subnet>();

    /// <summary>Read the adapter's neighbor (ARP) cache first: devices the laptop has talked to recently.</summary>
    public bool ReadNeighborTable { get; init; } = true;

    /// <summary>After the ARP sweep, ping the addresses that did not answer (finds devices behind a router on the cable).</summary>
    public bool PingSweep { get; init; } = true;

    /// <summary>Parallel ARP requests per range.</summary>
    public int SweepConcurrency { get; init; } = 48;

    /// <summary>Devices whose details are read at the same time.</summary>
    public int DetailConcurrency { get; init; } = 16;

    /// <summary>Ports, timeouts, names and SNMP for step 4.</summary>
    public EnrichOptions Enrich { get; init; } = new();
}

/// <summary>
/// Runs the whole discovery: listen, probe, join ranges, ARP sweep, then read details.
///   1. Listen passively (Npcap) and send ONVIF + SSDP probes at the same time.
///   2. Work out which IP ranges are in use on the cable.
///   3. (not in safe mode) Add a temporary address in each new range and ARP-sweep every range.
///   4. Probe again from the new addresses, then check ports and read web page titles.
/// </summary>
public sealed class ScanEngine
{
    private readonly IArpResolver _arp;
    private readonly IAddressJoiner? _temp;
    private readonly IPinger? _pinger;
    private readonly Func<int, List<Neighbor>>? _neighbors;
    private readonly OuiDatabase _oui;
    private readonly IPassiveCapture _capture;
    private readonly Func<Device, string?, CancellationToken, Task>? _readDetails;
    private readonly ConcurrentDictionary<IPAddress, Device> _devices = new();
    private readonly ConcurrentDictionary<IPAddress, string> _ssdpDescriptions = new();
    private readonly ConcurrentDictionary<IPAddress, byte> _mentioned = new(); // IPs seen without a MAC (range hints)
    private HashSet<IPAddress> _own = new();
    private bool _hideOwn = true;

    public event Action<string>? Log;
    public event Action<Device>? DeviceChanged;
    public event Action<string, int>? Progress; // phase text, percent 0-100

    /// <param name="readDetails">Step 4 for one device (device, UPnP description URL). Default: <see cref="DeviceEnricher"/>.</param>
    public ScanEngine(IArpResolver arp, IAddressJoiner? temp, OuiDatabase? oui = null, IPassiveCapture? capture = null,
        Func<Device, string?, CancellationToken, Task>? readDetails = null, IPinger? pinger = null,
        Func<int, List<Neighbor>>? neighbors = null)
    {
        // The real pinger and neighbor table only go with the real network; simulated sites bring their own (or none).
        _pinger = pinger ?? (arp is WindowsArpResolver ? new IcmpPinger() : arp as IPinger);
        _neighbors = neighbors ?? (arp is WindowsArpResolver ? NeighborTable.Read : null);
        _readDetails = readDetails;
        _arp = arp;
        _temp = temp;
        _oui = oui ?? OuiDatabase.Default;
        _capture = capture ?? NpcapCapture.Instance;
    }

    public IReadOnlyCollection<Device> Devices => _devices.Values.ToList();

    public async Task RunAsync(Adapter adapter, ScanOptions options, CancellationToken ct)
    {
        _devices.Clear();
        _ssdpDescriptions.Clear();
        _mentioned.Clear();
        var ownAddresses = adapter.Addresses.Select(a => a.Address).ToHashSet();
        _own = ownAddresses;
        _hideOwn = options.HideOwnAddresses;
        Say($"Scanning on {adapter}.");

        // ---- 0. What the laptop already knows ------------------------------------------------------------
        var gateways = adapter.Gateways.ToHashSet();
        if (options.ReadNeighborTable) ReadNeighbors(adapter, ownAddresses);

        // ---- 1. Listen + probe -------------------------------------------------------------------------
        Report("Listening and probing", 0);
        Task listen = Task.CompletedTask;
        if (_capture.IsAvailable(out var why))
        {
            string? dev = _capture.FindDevice(adapter.Id, adapter.Name);
            if (dev != null)
            {
                Say($"Listening passively for {options.ListenTime.TotalSeconds:0} s...");
                listen = Task.Run(() =>
                {
                    try { _capture.Listen(dev, options.ListenTime, ct, o => OnObservation(o, ownAddresses)); }
                    catch (Exception ex) { Say("Passive listening stopped: " + ex.Message); }
                }, ct);
            }
            else Say("Npcap is installed but this adapter was not found for capture; skipping passive listening.");
        }
        else Say(why!);

        await ProbeAllAsync(adapter.Addresses.Select(a => a.Address), options, ct);

        // Show a countdown while the passive listener runs.
        var started = DateTime.UtcNow;
        while (!listen.IsCompleted)
        {
            int pct = (int)Math.Min(40, 40 * (DateTime.UtcNow - started) / options.ListenTime);
            Report("Listening for devices", pct);
            await Task.WhenAny(listen, Task.Delay(500, ct));
        }
        ct.ThrowIfCancellationRequested();

        // ---- 2. Which ranges are on this cable? ---------------------------------------------------------
        var ownSubnets = adapter.Addresses.Select(a => (Subnet: Subnet.Of(a.Address, a.Prefix), a.Address))
            .Where(s => !Ipv4.IsLinkLocal(s.Address) || adapter.Addresses.Count == 1).ToList();
        var seenIps = _devices.Keys.Concat(_mentioned.Keys).ToList();
        var heardRanges = seenIps
            .Where(ip => !Ipv4.IsLinkLocal(ip) && Ipv4.IsJoinable(ip) && !adapter.Addresses.Any(a => Subnet.Of(a.Address, a.Prefix).Contains(ip)))
            .Select(ip => Subnet.Of(ip, 24))
            .Distinct()
            .OrderByDescending(s => seenIps.Count(ip => s.Contains(ip)))
            .ToList();
        // The user's own candidate ranges first (they asked for them), then what was heard on the cable.
        var userRanges = options.CandidateRanges
            .Where(r => r.Prefix >= ArpSweeper.MaxPrefixToSweepWhole && !adapter.Addresses.Any(a => r.Contains(a.Address)))
            .ToList();
        var newRanges = userRanges.Concat(heardRanges.Where(h => !userRanges.Any(u => u.Contains(h.NetworkAddress)))).ToList();
        if (userRanges.Count > 0) Say("Your candidate ranges: " + string.Join(", ", userRanges));
        var linkLocalDevices = _devices.Keys.Where(Ipv4.IsLinkLocal).ToList();

        if (newRanges.Count > 0) Say("Other ranges seen on this cable: " + string.Join(", ", newRanges));
        if (linkLocalDevices.Count > 0) Say($"{linkLocalDevices.Count} device(s) with a self-assigned 169.254.x.x address.");

        // ---- 3. Join ranges and sweep ---------------------------------------------------------------------
        var sweepPlan = new List<(Subnet Range, IPAddress Source, List<IPAddress> Only)>();
        var joinedRanges = new List<(Subnet Range, IPAddress Source)>();           // temporary addresses: bind to them
        var hostSources = new Dictionary<IPAddress, IPAddress>();               // public-looking devices: one-device routes
        foreach (var (subnet, addr) in ownSubnets.Where(s => !Ipv4.IsLinkLocal(s.Address)))
            sweepPlan.Add((ArpSweeper.SweepRange(subnet, addr), addr, new()));

        var notJoined = new List<(Subnet Range, string Why)>();
        if (options.SafeMode)
        {
            Say("Safe mode: not adding addresses and not sweeping. Only listening and probe replies are shown.");
            notJoined.AddRange(newRanges.Select(r => (r, "safe mode is on, so the laptop did not join this range")));
        }
        else if (!_arp.IsSupported || _temp == null)
        {
            Say(_temp == null && _arp.IsSupported
                ? "Isolated mode is off, so only this adapter's own ranges are swept."
                : "ARP sweep is only available on Windows.");
            if (!_arp.IsSupported) sweepPlan.Clear();
            notJoined.AddRange(newRanges.Select(r => (r, "isolated mode is off, so the laptop has no address in this range")));
        }
        else
        {
            var avoid = new HashSet<IPAddress>(seenIps);
            foreach (var range in newRanges.Take(options.MaxExtraRanges))
            {
                Report($"Joining {range}", 42);
                var ip = await _temp.AddFreeAddressAsync(adapter, range, avoid, ct);
                if (ip != null)
                {
                    // A /32 means the range belongs to another adapter (Wi-Fi): only reach what was heard, never sweep it.
                    bool hostOnly = !range.Contains(ip) || (_temp is INetworkManager m && m.Status.Addresses.Any(a => a.Ip == ip.ToString() && a.Mask == "255.255.255.255"));
                    if (!hostOnly) sweepPlan.Add((range, ip, new()));
                    joinedRanges.Add((range, ip));
                    ownAddresses.Add(ip);
                }
                else notJoined.Add((range, "the laptop could not get an address in this range (see the log)"));
            }
            if (newRanges.Count > options.MaxExtraRanges)
            {
                Say($"Skipped {newRanges.Count - options.MaxExtraRanges} more range(s) (limit {options.MaxExtraRanges}).");
                notJoined.AddRange(newRanges.Skip(options.MaxExtraRanges).Select(r => (r, $"more than {options.MaxExtraRanges} ranges were found; raise the limit in Settings")));
            }

            if (linkLocalDevices.Count > 0)
            {
                var ll = adapter.Addresses.FirstOrDefault(a => Ipv4.IsLinkLocal(a.Address)).Address
                    ?? await _temp.AddFreeAddressAsync(adapter, Subnet.Parse("169.254.0.0/16"), avoid, ct);
                if (ll != null) { sweepPlan.Add((Subnet.Parse("169.254.0.0/16"), ll, linkLocalDevices)); joinedRanges.Add((Subnet.Parse("169.254.0.0/16"), ll)); ownAddresses.Add(ll); }
            }

            // Devices with public-looking addresses (set by hand on a closed camera network): a route for each one
            // only, so the laptop's internet traffic to the rest of that range is not touched.
            var publicDevices = _devices.Keys.Where(Reach.NeedsHostRoute).Take(options.MaxHostRoutes).ToList();
            if (publicDevices.Count > 0) Say($"{publicDevices.Count} device(s) with a public-looking address: reaching each through its own route.");
            foreach (var ip in publicDevices)
            {
                var src = await _temp.AddHostRouteAsync(adapter, ip, avoid, ct);
                if (src != null) { hostSources[ip] = src; ownAddresses.Add(src); }
            }
        }

        if (!options.SafeMode && _arp.IsSupported)
        {
            for (int i = 0; i < sweepPlan.Count; i++)
            {
                var (range, source, only) = sweepPlan[i];
                Say(only.Count > 0 ? $"Checking {only.Count} self-assigned device(s)..." : $"ARP sweep of {range} from {source}...");
                int baseline = 45 + 30 * i / sweepPlan.Count;
                var found = await ArpSweeper.SweepAsync(_arp, range, source, only, Math.Clamp(options.SweepConcurrency, 1, 256),
                    (done, total) => Report($"Sweeping {range}", baseline + 30 * done / Math.Max(1, total) / sweepPlan.Count), ct);
                foreach (var (ip, mac) in found)
                    if (!ownAddresses.Contains(ip)) Upsert(ip, mac, DiscoverySource.ArpSweep);
                Say($"  {found.Count} device(s) answered in {range}.");

                if (options.PingSweep && only.Count == 0 && range.HostCount <= 1024)
                {
                    var silent = range.Hosts().Where(h => !_devices.ContainsKey(h) && !ownAddresses.Contains(h)).ToList();
                    int answered = await PingSweepAsync(silent, source, ct);
                    if (answered > 0) Say($"  {answered} more answered a ping in {range}.");
                }
            }
            if (options.PingSweep && options.ReadNeighborTable) ReadNeighbors(adapter, ownAddresses); // MACs of the ping answers

            // Probe again from the new addresses: devices in those ranges can now reply to us directly.
            var extra = sweepPlan.Select(p => p.Source).Where(s => !adapter.Addresses.Any(a => a.Address.Equals(s))).ToList();
            if (extra.Count > 0)
            {
                Report("Probing new ranges", 76);
                await ProbeAllAsync(extra, options, ct);
            }
        }

        // ---- 4. Details -------------------------------------------------------------------------------------
        var list = _devices.Values.ToList();
        if (!options.ReadDetails) list.Clear();
        else Say($"Reading details from {list.Count} device(s)...");
        int doneCount = 0;
        using (var enricher = new DeviceEnricher(options.Enrich))
        using (var gate = new SemaphoreSlim(Math.Clamp(options.DetailConcurrency, 1, 64)))
        {
            await Task.WhenAll(list.Select(async d =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    _ssdpDescriptions.TryGetValue(d.Ip, out var desc);
                    // Connect from the temporary address in the device's range: Windows never picks it by itself.
                    var source = hostSources.GetValueOrDefault(d.Ip) ?? joinedRanges.FirstOrDefault(j => j.Range.Contains(d.Ip)).Source;
                    await (_readDetails?.Invoke(d, desc, ct) ?? enricher.EnrichAsync(d, desc, ct, source));
                    DeviceClassifier.Classify(d);
                    DeviceChanged?.Invoke(d);
                }
                finally
                {
                    gate.Release();
                    Report("Reading device details", 80 + 20 * Interlocked.Increment(ref doneCount) / Math.Max(1, list.Count));
                }
            }));
        }

        // ---- 5. Who is it, and can the laptop talk to it? ------------------------------------------------
        var reachable = adapter.Addresses.Select(a => (Range: Subnet.Of(a.Address, a.Prefix), Source: a.Address))
            .Concat(joinedRanges).ToList();
        foreach (var d in _devices.Values)
        {
            lock (d)
            {
                d.IsGateway = gateways.Contains(d.Ip);
                d.ReachedFrom = hostSources.GetValueOrDefault(d.Ip) ?? reachable.FirstOrDefault(r => r.Range.Contains(d.Ip)).Source;
                d.UnreachableReason = d.ReachedFrom != null ? null
                    : notJoined.FirstOrDefault(n => n.Range.Contains(d.Ip)).Why is { } reason ? reason
                    : options.SafeMode ? "safe mode is on, so the laptop did not join its range"
                    : "the laptop has no address in its range";
            }
            DeviceClassifier.Classify(d); // again, now that gateways and reachability are known
            DeviceChanged?.Invoke(d);
        }
        var cut = _devices.Values.Where(d => d.UnreachableReason != null).ToList();
        if (cut.Count > 0)
            Say($"{cut.Count} device(s) cannot be reached with the current configuration: " +
                string.Join("; ", cut.GroupBy(d => d.UnreachableReason).Select(g => $"{string.Join(", ", g.Take(5).Select(d => d.Ip))}{(g.Count() > 5 ? " ..." : "")} - {g.Key}")));
        var waiting = WaitingForAddress;
        if (waiting.Count > 0)
            Say($"{waiting.Count} device(s) have no IP address and are waiting for one from a DHCP server" +
                (_dhcpServers.IsEmpty ? " (there is none on this cable)" : "") + ": " +
                string.Join(", ", waiting.Select(w => w.Mac + (w.Hostname != null ? $" ({w.Hostname})" : ""))) +
                ". Right-click one → \"Give it an address (DHCP)\" to reach it.");
        var conflicts = _devices.Values.Where(d => d.ConflictingMacs.Count > 0).ToList();
        foreach (var d in conflicts) Say($"IP address conflict: {d.Ip} is used by {d.Mac} and {string.Join(", ", d.ConflictingMacs)}.");

        Report("Done", 100);
        var all = _devices.Values.ToList();
        Say($"Scan finished: {all.Count} device(s), {all.Count(d => d.Kind == DeviceKind.Camera)} camera(s).");
    }

    /// <summary>Ranges the scan wanted but could not reach, with the reason (for the UI).</summary>
    public IReadOnlyList<Device> Unreachable => _devices.Values.Where(d => d.UnreachableReason != null).ToList();

    private void ReadNeighbors(Adapter adapter, HashSet<IPAddress> own)
    {
        if (_neighbors == null) return;
        var entries = _neighbors(adapter.IfIndex);
        int n = 0;
        foreach (var e in entries.V4())
        {
            if (own.Contains(e.Ip) || !Ipv4.IsUsableHost(e.Ip)) continue;
            if (!_devices.ContainsKey(e.Ip)) n++;
            Upsert(e.Ip, e.Mac, DiscoverySource.Neighbor);
        }
        // IPv6: a link-local neighbor with the same MAC is the same device.
        foreach (var e in entries.Where(x => x.Ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6))
            foreach (var d in _devices.Values.Where(d => d.Mac != null && d.Mac.Equals(e.Mac, StringComparison.OrdinalIgnoreCase)))
                lock (d) d.Ipv6 ??= e.Ip.ToString();
        if (n > 0) Say($"{n} device(s) already in the laptop's neighbor table.");
    }

    private async Task<int> PingSweepAsync(List<IPAddress> targets, IPAddress source, CancellationToken ct)
    {
        if (targets.Count == 0 || _pinger == null) return 0;
        int answered = 0;
        using var gate = new SemaphoreSlim(64);
        await Task.WhenAll(targets.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var r = await _pinger.PingAsync(ip, source, TimeSpan.FromMilliseconds(600), ct);
                if (r.Success)
                {
                    Interlocked.Increment(ref answered);
                    var d = _devices.GetOrAdd(ip, i => new Device(i));
                    lock (d) d.Sources |= DiscoverySource.Ping;
                    DeviceChanged?.Invoke(d);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            finally { gate.Release(); }
        }));
        return answered;
    }

    private async Task ProbeAllAsync(IEnumerable<IPAddress> sources, ScanOptions options, CancellationToken ct)
    {
        if (!options.SendProbes) return;
        var tasks = new List<Task>();
        foreach (var src in sources)
        {
            tasks.Add(MulticastProbe.RunAsync(src, OnvifProbe.Group, OnvifProbe.Probes(), options.ProbeTime, (from, data) =>
            {
                var hit = OnvifProbe.Parse(from.Address, data);
                if (hit != null) Merge(hit, hit.Camera ? DiscoverySource.Onvif : DiscoverySource.WsDiscovery);
            }, ct));
            tasks.Add(MulticastProbe.RunAsync(src, SsdpProbe.Group, SsdpProbe.Probes(), options.ProbeTime, (from, data) =>
            {
                var hit = SsdpProbe.Parse(from.Address, data);
                if (hit != null) Merge(hit, DiscoverySource.Ssdp);
            }, ct));
            if (options.VendorProtocols)
            {
                foreach (var protocol in VendorProbes.All)
                {
                    tasks.Add(MulticastProbe.RunVendorAsync(src, protocol, options.ProbeTime, (from, data) =>
                    {
                        ProbeHit? hit;
                        try { hit = protocol.Parse(from.Address, data); }
                        catch (Exception) { return; } // malformed reply: ignore
                        if (hit != null) Merge(hit, DiscoverySource.Vendor);
                    }, ct));
                }
            }
        }
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Say("Probe error: " + ex.Message); }
    }

    /// <summary>Devices heard asking for an address (DHCP) that have none: found by MAC only.</summary>
    public IReadOnlyCollection<Dhcp.DhcpClient> WaitingForAddress =>
        _waiting.Values.Where(w => !_devices.Values.Any(d => d.Mac != null && d.Mac.Equals(w.Mac, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>
    /// A device that has just got an address from Camera Finder's DHCP responder: added to the results (it was only
    /// known by MAC), keeping its DHCP name.
    /// </summary>
    public Device AddLeased(IPAddress ip, string mac, string? hostname)
    {
        Upsert(ip, mac, DiscoverySource.Passive);
        var d = _devices[ip];
        lock (d) { d.Hostname ??= hostname; d.UnreachableReason = null; }
        _waiting.TryRemove(mac, out _);
        DeviceChanged?.Invoke(d);
        return d;
    }

    /// <summary>
    /// A device typed in by hand (Add by IP): listed straight away, then checked like any other. Adding an address
    /// that is already listed returns that device.
    /// </summary>
    public Device AddManual(IPAddress ip)
    {
        var d = _devices.GetOrAdd(ip, i => new Device(i));
        lock (d) { d.Sources |= DiscoverySource.Manual; d.LastSeen = DateTime.Now; }
        DeviceChanged?.Invoke(d);
        return d;
    }

    /// <summary>
    /// A device that Camera Finder moved to another address (ONVIF): it leaves the old address and appears at the new
    /// one with what was known about it (maker, model, type), so it can be checked there.
    /// </summary>
    public Device MoveDevice(Device old, IPAddress newIp)
    {
        _devices.TryRemove(old.Ip, out _);
        var d = _devices.GetOrAdd(newIp, i => new Device(i));
        lock (old) lock (d)
        {
            d.Mac ??= old.Mac;
            d.Vendor ??= old.Vendor;
            d.Model ??= old.Model;
            d.Name ??= old.Name;
            d.Hostname ??= old.Hostname;
            d.Sources |= old.Sources;
            d.CameraProtocol |= old.CameraProtocol;
            if (d.Category == DeviceCategory.Unknown) { d.Category = old.Category; d.Confidence = old.Confidence; d.Evidence.AddRange(old.Evidence); }
            d.LastSeen = DateTime.Now;
        }
        DeviceChanged?.Invoke(d);
        return d;
    }

    /// <summary>DHCP servers that answered on the cable during the scan.</summary>
    public IReadOnlyCollection<IPAddress> DhcpServers => _dhcpServers.Keys.ToList();

    /// <summary>A device without an address asked for one (it can be given one with the DHCP responder).</summary>
    public event Action<Dhcp.DhcpClient>? WaitingClientSeen;

    private readonly ConcurrentDictionary<string, Dhcp.DhcpClient> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<IPAddress, byte> _dhcpServers = new();

    private void OnDhcp(Dhcp.DhcpCodec.Captured c, HashSet<IPAddress> own)
    {
        var m = c.Message;
        if (c.FromServer)
        {
            if (!own.Contains(c.SourceIp) && Ipv4.IsUsableHost(c.SourceIp) && _dhcpServers.TryAdd(c.SourceIp, 0))
                Say($"A DHCP server answers on this cable: {c.SourceIp}.");
            return;
        }
        if (!c.FromClient || m.Op != 1) return;
        string mac = Dhcp.DhcpResponder.Normalize(m.Mac);
        if (Ipv4.IsUsableHost(m.ClientIp) && !own.Contains(m.ClientIp))
        {
            // Renewing: it has an address already.
            Upsert(m.ClientIp, mac, DiscoverySource.Passive);
            if (m.Hostname != null && _devices.TryGetValue(m.ClientIp, out var d)) lock (d) d.Hostname ??= m.Hostname;
            return;
        }
        bool isNew = !_waiting.ContainsKey(mac);
        var client = _waiting.AddOrUpdate(mac,
            _ => new Dhcp.DhcpClient { Mac = mac, Hostname = m.Hostname, VendorClass = m.VendorClass, RequestedIp = m.RequestedIp?.ToString(), Requests = 1 },
            (_, old) => old with { Hostname = m.Hostname ?? old.Hostname, VendorClass = m.VendorClass ?? old.VendorClass, Requests = old.Requests + 1, LastSeen = DateTime.Now });
        if (isNew)
            Say($"{mac}{(client.Hostname != null ? $" ({client.Hostname})" : "")} has no IP address and is asking for one (DHCP).");
        WaitingClientSeen?.Invoke(client);
    }

    private void OnObservation(Observation o, HashSet<IPAddress> own)
    {
        if (o.Dhcp != null) { OnDhcp(o.Dhcp, own); return; }
        if (own.Contains(o.Ip) || !Ipv4.IsUsableHost(o.Ip)) return;
        if (o.Mac == null) { _mentioned.TryAdd(o.Ip, 0); return; }
        Upsert(o.Ip, o.Mac, DiscoverySource.Passive);
    }

    private void Merge(ProbeHit hit, DiscoverySource source)
    {
        if (!Ipv4.IsUsableHost(hit.Ip)) return;
        if (_hideOwn && _own.Contains(hit.Ip)) return;
        var d = _devices.GetOrAdd(hit.Ip, ip => new Device(ip));
        lock (d)
        {
            d.Sources |= source;
            d.Model ??= hit.Model;
            d.Name ??= hit.Name;
            d.Server ??= hit.Server;
            if (hit.Camera) d.CameraProtocol = true;
            if (hit.Types != null)
                foreach (var t in hit.Types.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    d.AnnouncedTypes.Add(t.Contains(':') ? t[(t.LastIndexOf(':') + 1)..] : t);
            d.LastSeen = DateTime.Now;
            if (hit.Protocol != null) d.Protocols.Add(hit.Protocol);
            if (hit.Mac != null && d.Mac == null)
            {
                d.Mac = hit.Mac;
                d.Vendor ??= _oui.Lookup(hit.Mac);
            }
            if (hit.Manufacturer != null && d.Vendor == null) d.Vendor = hit.Manufacturer;
        }
        if (hit.DescriptionUrl != null) _ssdpDescriptions.TryAdd(hit.Ip, hit.DescriptionUrl);
        DeviceChanged?.Invoke(d);
    }

    private void Upsert(IPAddress ip, string mac, DiscoverySource source)
    {
        var d = _devices.GetOrAdd(ip, i => new Device(i));
        bool changed;
        lock (d)
        {
            changed = d.Mac == null || !d.Sources.HasFlag(source);
            if (d.Mac != null && !d.Mac.Equals(mac, StringComparison.OrdinalIgnoreCase) && NeighborTable.IsRealMac(mac))
                changed |= d.ConflictingMacs.Add(mac); // two devices answer for this IP: an address conflict
            d.Mac ??= mac;
            d.LastSeen = DateTime.Now;
            d.Sources |= source;
            var vendor = _oui.Lookup(d.Mac);
            if (vendor != null && d.Vendor == null) d.Vendor = vendor;
        }
        if (changed) DeviceChanged?.Invoke(d);
    }

    private void Say(string message) => Log?.Invoke(message);
    private void Report(string phase, int percent) => Progress?.Invoke(phase, Math.Clamp(percent, 0, 100));
}
