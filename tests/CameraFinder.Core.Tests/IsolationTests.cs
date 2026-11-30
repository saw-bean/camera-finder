using System.Net;
using System.Net.NetworkInformation;
using CameraFinder.Core.Net;
using CameraFinder.Core.Service;

static partial class Tests
{
    // ---------- Isolated mode with a fake network (every platform) ----------

    /// <summary>Records what would be done to Windows; holds the adapter's live config.</summary>
    const string EthId = "{11111111-1111-1111-1111-111111111111}", WifiId = "{22222222-2222-2222-2222-222222222222}";

    sealed class FakeNet : INetworkControl
    {
        public readonly List<string> Calls = new();
        public AdapterConfig Eth = new()
        {
            Id = EthId, Name = "Ethernet", Description = "Intel(R) Ethernet Connection", IsWired = true, Up = true, Dhcp = true,
            Addresses = new() { new AddressInfo("169.254.10.20", 16, "WellKnown") },
        };
        public AdapterConfig Wifi = new()
        {
            Id = WifiId, Name = "Wi-Fi", Description = "Intel(R) Wi-Fi 6", IsWireless = true, Up = true, Dhcp = true,
            Addresses = new() { new AddressInfo("192.168.1.20", 24, "Dhcp") }, Gateways = new() { "192.168.1.1" },
        };
        public HashSet<string> InUse = new(); // addresses another device on the cable already has (DAD fails)
        public bool FailAdd;

        public ChangeResult SetDhcpStaticCoexistence(string a, bool on) { Calls.Add($"coexist {a} {on}"); return ChangeResult.Success; }
        public ChangeResult AddAddress(string a, IPAddress ip, IPAddress mask)
        {
            Calls.Add($"add {a} {ip}/{Ipv4.PrefixFromMask(mask)}");
            if (FailAdd) return new ChangeResult(false, "Access is denied.");
            Eth = Eth with { Addresses = Eth.Addresses.Append(new AddressInfo(ip.ToString(), Ipv4.PrefixFromMask(mask), "Manual")).ToList() };
            return ChangeResult.Success;
        }
        public ChangeResult RemoveAddress(string a, IPAddress ip)
        {
            Calls.Add($"remove {a} {ip}");
            Eth = Eth with { Addresses = Eth.Addresses.Where(x => x.Ip != ip.ToString()).ToList() };
            return ChangeResult.Success;
        }
        public ChangeResult AddHostRoute(string a, IPAddress t) { Calls.Add($"route {a} {t}"); return ChangeResult.Success; }
        public ChangeResult RemoveHostRoute(string a, IPAddress t) { Calls.Add($"unroute {a} {t}"); return ChangeResult.Success; }
        public Task<DuplicateAddressDetectionState?> WaitForAddressAsync(string id, IPAddress ip, CancellationToken ct) =>
            Task.FromResult<DuplicateAddressDetectionState?>(InUse.Contains(ip.ToString()) ? DuplicateAddressDetectionState.Duplicate : DuplicateAddressDetectionState.Preferred);
        public AdapterConfig? ReadConfig(string id) => id == Eth.Id ? Eth : id == Wifi.Id ? Wifi : null;
        public bool IsUsedByLaptop(IPAddress ip) => ip.ToString() == "192.168.1.1";
        public IEnumerable<AdapterConfig> All() => new[] { Eth, Wifi };
    }

    static (IsolatedNetwork Net, FakeNet Fake, string Dir) NewIsolation(FakeNet? fake = null, string? dir = null)
    {
        fake ??= new FakeNet();
        dir ??= Path.Combine(Path.GetTempPath(), "cf-iso-" + Guid.NewGuid().ToString("N")[..8]);
        return (new IsolatedNetwork(fake, _ => { }, dir, fake.All), fake, dir);
    }

    static Adapter EthAdapter(FakeNet f) => new(f.Eth.Id, f.Eth.Name, f.Eth.Description, 1, "", true, f.Eth.Dhcp,
        f.Eth.Addresses.Select(a => (IPAddress.Parse(a.Ip), a.Prefix)).ToList(), new List<IPAddress>());

    public static async Task TestIsolationRefusesWifiAndChangesNothingBeforeStart()
    {
        var (net, fake, _) = NewIsolation();
        var r = await net.StartAsync(WifiId, CancellationToken.None);
        Assert.True(!r.Ok && r.Message.Contains("Wi-Fi"), "Wi-Fi refused: " + r.Message);
        Assert.True(!(await net.StartAsync("nope", CancellationToken.None)).Ok, "unknown adapter refused");
        var virt = new FakeNet();
        virt.Eth = virt.Eth with { Description = "Hyper-V Virtual Ethernet Adapter" };
        Assert.True(!(await NewIsolation(virt).Net.StartAsync(EthId, CancellationToken.None)).Ok, "virtual adapter refused");

        var ip = await net.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("10.0.5.0/24"), new HashSet<IPAddress>(), CancellationToken.None);
        Assert.True(ip == null && fake.Calls.Count == 0, "nothing changed before isolated mode is on");
    }

    public static async Task TestIsolationJoinsThenRestoresExactly()
    {
        var (net, fake, _) = NewIsolation();
        Assert.True((await net.StartAsync(EthId, CancellationToken.None)).Ok, "started");
        Assert.True(net.Status.Backup?.Addresses.Single().Ip == "169.254.10.20", "backup taken");

        var avoid = new HashSet<IPAddress> { IPAddress.Parse("10.0.5.62") };
        fake.InUse.Add("10.0.5.61"); // another device has it: DAD says duplicate, next one is tried
        var ip = await net.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("10.0.5.0/24"), avoid, CancellationToken.None, near: IPAddress.Parse("10.0.5.21"));
        Assert.Equal("10.0.5.60", ip?.ToString(), "skips the address in use and the avoided one");
        Assert.True(fake.Calls.Contains("coexist Ethernet True"), "DHCP/static coexistence switched on for a DHCP adapter");
        Assert.True(fake.Calls.Contains("remove Ethernet 10.0.5.61"), "duplicate removed again");
        var again = await net.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("10.0.5.0/24"), avoid, CancellationToken.None);
        Assert.Equal(ip?.ToString(), again?.ToString(), "second join of the same range reuses the address");

        var src = await net.AddHostRouteAsync(EthAdapter(fake), IPAddress.Parse("11.0.0.64"), avoid, CancellationToken.None);
        Assert.True(src != null && fake.Calls.Contains("route Ethernet 11.0.0.64"), "one-device route");
        Assert.True(await net.AddHostRouteAsync(EthAdapter(fake), IPAddress.Parse("192.168.1.1"), avoid, CancellationToken.None) == null,
            "never routes the laptop's own gateway away");

        var stop = await net.StopAsync(CancellationToken.None);
        Assert.True(stop.Ok && stop.Differences!.Count == 0, "restored with no differences: " + stop.Message);
        Assert.True(fake.Eth.Addresses.Single().Ip == "169.254.10.20", "adapter back to its own address only");
        Assert.True(fake.Calls.Contains("coexist Ethernet False") && fake.Calls.Contains("unroute Ethernet 11.0.0.64"), "every change undone");
        Assert.True(!net.Status.HasChanges && !net.Status.Active, "journal empty");
    }

    public static async Task TestIsolationNeverTakesOverTheWifiRange()
    {
        var (net, fake, _) = NewIsolation();
        await net.StartAsync(EthId, CancellationToken.None);
        // A camera on the cable at 192.168.1.64 while Wi-Fi is on 192.168.1.0/24: one-device route, not the whole range.
        var ip = await net.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("192.168.1.0/24"), new HashSet<IPAddress>(), CancellationToken.None, near: IPAddress.Parse("192.168.1.64"));
        Assert.True(ip != null, "reachable anyway");
        Assert.True(fake.Calls.Any(c => c.StartsWith("add Ethernet 192.168.1.") && c.EndsWith("/32")), "only a /32 address: " + string.Join(", ", fake.Calls));
        Assert.True(fake.Calls.Contains("route Ethernet 192.168.1.64"), "route for that one device");
        var user = await net.AddUserAddressAsync(EthId, IPAddress.Parse("192.168.1.50"), 24, CancellationToken.None);
        Assert.True(!user.Ok && user.Message.Contains("Wi-Fi"), "typed address overlapping Wi-Fi refused: " + user.Message);
        Assert.True(!(await net.AddUserAddressAsync(EthId, IPAddress.Parse("10.9.9.0"), 24, CancellationToken.None)).Ok, "network address refused");
        Assert.True((await net.AddUserAddressAsync(EthId, IPAddress.Parse("10.9.9.9"), 24, CancellationToken.None)).Ok, "private address accepted");
        Assert.True(net.Status.Addresses.Any(a => a.Ip == "10.9.9.9" && a.ByUser), "marked as typed by the user");
    }

    public static async Task TestIsolationJournalSurvivesACrash()
    {
        var fake = new FakeNet();
        var (net, _, dir) = NewIsolation(fake);
        await net.StartAsync(EthId, CancellationToken.None);
        await net.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("10.0.7.0/24"), new HashSet<IPAddress>(), CancellationToken.None);
        // "Crash": a new instance reads the journal, as the service does when it starts again.
        var (after, _, _) = NewIsolation(fake, dir);
        Assert.True(after.Status.Active && after.Status.Addresses.Count == 1, "journal read back");
        Assert.True(after.Recover() >= 2, "address and coexistence undone");
        Assert.True(fake.Eth.Addresses.Count == 1 && !after.Status.HasChanges, "adapter clean");
        Assert.True(!File.Exists(Path.Combine(dir, "network-journal.json")), "journal removed when empty");

        var failing = new FakeNet { FailAdd = true };
        var (n2, _, _) = NewIsolation(failing);
        await n2.StartAsync(EthId, CancellationToken.None);
        Assert.True(await n2.AddFreeAddressAsync(EthAdapter(failing), Subnet.Parse("10.0.8.0/24"), new HashSet<IPAddress>(), CancellationToken.None) == null, "netsh failure reported");
        Assert.True(n2.Status.Addresses.Count == 0, "failed change not left in the journal");
    }

    public static async Task TestIsolationCapsHowMuchItAdds()
    {
        var (net, fake, _) = NewIsolation();
        await net.StartAsync(EthId, CancellationToken.None);
        int routes = 0;
        for (int i = 1; i <= IsolatedNetwork.MaxHostRoutes + 5; i++)
            if (await net.AddHostRouteAsync(EthAdapter(fake), IPAddress.Parse($"11.0.{i / 200}.{i % 200 + 1}"), new HashSet<IPAddress>(), CancellationToken.None) != null) routes++;
        Assert.Equal(IsolatedNetwork.MaxHostRoutes, routes, "device routes capped");
        await net.StopAsync(CancellationToken.None);
        Assert.True(fake.Eth.Addresses.Count == 1, "all removed again");
    }

    public static void TestAdapterDifferencesIgnoreOurAddresses()
    {
        var before = new AdapterConfig { Id = "x", Name = "Ethernet", Dhcp = false, Addresses = new() { new("10.0.0.5", 24, "Manual") }, Gateways = new() { "10.0.0.1" } };
        var same = before with { Addresses = new() { new("10.0.0.5", 24, "Manual"), new("192.168.0.251", 24, "Manual") } };
        Assert.Equal(0, AdapterConfig.Differences(before, same, new[] { "192.168.0.251" }).Count, "our own address ignored");
        var changed = before with { Gateways = new() { "10.0.0.254" }, Addresses = new() { new("10.0.0.6", 24, "Manual") } };
        var d = AdapterConfig.Differences(before, changed);
        Assert.True(d.Count == 3, "gateway + extra + missing address: " + string.Join(" | ", d));
    }

    public static void TestServiceRequestValidation()
    {
        string guid = "{" + Guid.NewGuid() + "}";
        Assert.Equal(null, RequestValidator.Validate(new PipeRequest { Method = "join", AdapterId = guid, Subnet = "10.0.5.0/24", Near = "10.0.5.9" }));
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "exec" }) != null, "unknown method");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "start", AdapterId = "\"Ethernet\" & calc" }) != null, "adapter id must be a GUID");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "join", AdapterId = guid, Subnet = "8.8.8.0/24" }) != null, "public range");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "join", AdapterId = guid, Subnet = "10.0.0.0/8" }) != null, "huge range");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "join", AdapterId = guid, Subnet = "10.0.5.0/24", Near = "10.0.6.1" }) != null, "near outside range");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "hostRoute", AdapterId = guid, Device = "224.0.0.1" }) != null, "multicast device");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "addUser", AdapterId = guid, Ip = "10.1.1.1", Prefix = 40 }) != null, "bad prefix");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "remove", Ip = "::1" }) != null, "IPv6 refused");
        Assert.True(RequestValidator.Validate(new PipeRequest { Method = "status", Avoid = Enumerable.Repeat("10.0.0.1", 5000).ToList() }) != null, "list too long");
    }

    /// <summary>App ↔ service over a real local pipe: start, join, status, and the owner disconnecting restores everything.</summary>
    public static async Task TestServiceRoundTripAndRestoreOnDisconnect()
    {
        var (net, fake, _) = NewIsolation();
        string pipe = "cf-test-" + Guid.NewGuid().ToString("N")[..8];
        await using var service = new NetworkService(net, _ => { }, pipe, checkCaller: false) { OwnerGrace = TimeSpan.FromMilliseconds(50) };
        service.Start();
        var client = await NetworkServiceClient.TryConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None, pipe);
        Assert.True(client != null, "connected");
        Assert.True((await client!.StartAsync(EthId, CancellationToken.None)).Ok, "start");
        var ip = await client.AddFreeAddressAsync(EthAdapter(fake), Subnet.Parse("10.0.5.0/24"), new HashSet<IPAddress>(), CancellationToken.None);
        Assert.True(ip != null && client.Status.IsOurs(ip), "join through the pipe, status comes back with it");
        bool refused = false;
        try { await client.RemoveAddressAsync(IPAddress.Parse("10.0.5.1"), CancellationToken.None); }
        catch (InvalidOperationException) { refused = true; }
        Assert.True(!refused, "a 'not ours' answer is a normal result, not an error");

        await client.DisposeAsync();
        for (int i = 0; i < 50 && net.Status.HasChanges; i++) await Task.Delay(50);
        Assert.True(!net.Status.HasChanges, "owner gone: network restored");
        Assert.True(await NetworkServiceClient.TryConnectAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None, "cf-no-such-pipe") == null, "no service: null, not an exception");
    }
}
