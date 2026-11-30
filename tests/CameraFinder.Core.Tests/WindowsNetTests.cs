using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CameraFinder.Core.Health;
using CameraFinder.Core.Net;
using CameraFinder.Core.Service;

static partial class Tests
{
    // ---------- The real Windows network changes (netsh), run by CI on a Windows machine with admin rights ----------

    static AdapterConfig CiAdapter()
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().First(n => n.OperationalStatus == OperationalStatus.Up
            && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));
        return AdapterConfig.Read(nic.Id)!;
    }

    static Adapter ToAdapter(AdapterConfig c) => new(c.Id, c.Name, c.Description, 0, c.Mac, true, c.Dhcp,
        c.Addresses.Select(a => (IPAddress.Parse(a.Ip), a.Prefix)).ToList(), c.Gateways.Select(IPAddress.Parse).ToList());

    /// <summary>
    /// Isolated mode on the machine's real adapter: backup, join a range (the new address is a normal address, so
    /// Windows itself sends to the device from it - what the browser needs), a one-device route for a public-looking
    /// address, a typed-in address, then Stop: everything removed and the adapter identical to the backup. The
    /// internet route must never change. Also a "crash" (journal left behind) undone by Recover. No device is needed:
    /// the checks ask Windows which address and route it would use. Needs admin rights; only runs with NETSH_TEST=1.
    /// </summary>
    public static async Task TestRealWindowsIsolatedNetwork()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("NETSH_TEST") != "1")
            throw new SkipException("NETSH_TEST=1 not set (CI sets it on its Windows machine)");

        var config = CiAdapter();
        var adapter = ToAdapter(config);
        string main = config.Addresses.First(a => !a.Ip.StartsWith("169.254.")).Ip;
        Console.WriteLine($"     adapter {config.Name} ({config.Description}) {main}, DHCP {config.Dhcp}");
        string internetBefore = await Ps("$r = Find-NetRoute -RemoteIPAddress 8.8.8.8; \"$($r[0].IPAddress) $($r[-1].InterfaceAlias) $($r[-1].NextHop)\"");

        string dir = Path.Combine(Path.GetTempPath(), "cf-net-" + Guid.NewGuid().ToString("N")[..8]);
        var log = new List<string>();
        void Log(string l) { lock (log) log.Add(l); Console.WriteLine("     | " + l); }
        var net = new IsolatedNetwork(NetshControl.Instance, Log, dir) { AllowVirtualAdapters = true };
        var device = IPAddress.Parse("10.250.77.10");
        var publicDevice = IPAddress.Parse("11.250.0.64");
        try
        {
            // Not started yet: nothing may be added.
            Assert.True(await net.AddFreeAddressAsync(adapter, Subnet.Parse("10.250.77.0/24"), new HashSet<IPAddress>(), CancellationToken.None) == null, "no change before isolated mode");

            var start = await net.StartAsync(config.Id, CancellationToken.None);
            Assert.True(start.Ok, "started: " + start.Message);
            Assert.True(net.Status.Backup?.Addresses.Any(a => a.Ip == main) == true, "backup holds the original address");

            // 1. Join the device's range: a normal address, which Windows itself uses to reach the device.
            var ip = await net.AddFreeAddressAsync(adapter, Subnet.Parse("10.250.77.0/24"), new HashSet<IPAddress>(), CancellationToken.None, near: device);
            Assert.Equal("10.250.77.62", ip?.ToString(), "address near the device: " + string.Join(" / ", log));
            Assert.Equal("False", await Ps($"(Get-NetIPAddress -IPAddress {ip}).SkipAsSource"), "a normal address (browser can use it)");
            Assert.Equal(ip!.ToString(), await Ps($"(Find-NetRoute -RemoteIPAddress {device} | Select-Object -First 1).IPAddress"), "Windows sends to the device from it");
            Assert.Equal(internetBefore, await Ps("$r = Find-NetRoute -RemoteIPAddress 8.8.8.8; \"$($r[0].IPAddress) $($r[-1].InterfaceAlias) $($r[-1].NextHop)\""),
                "internet route and source address unchanged");

            // 2. Public-looking device: a /32 address and a route for that one device; the rest of the range untouched.
            var src = await net.AddHostRouteAsync(adapter, publicDevice, new HashSet<IPAddress>(), CancellationToken.None);
            Assert.True(src != null && Subnet.Parse("11.250.0.0/24").Contains(src), "address for the public-looking device: " + string.Join(" / ", log));
            Assert.Equal("32", await Ps($"(Get-NetIPAddress -IPAddress {src}).PrefixLength"), "covers only itself");
            Assert.Equal(src!.ToString(), await Ps($"(Find-NetRoute -RemoteIPAddress {publicDevice} | Select-Object -First 1).IPAddress"), "Windows sends to that device from it");
            string neighbour = await Ps("(Find-NetRoute -RemoteIPAddress 11.250.0.65 | Select-Object -First 1).IPAddress");
            Assert.True(neighbour != src.ToString(), "the rest of 11.250.0.0/24 (the internet) is not sent from the new address: " + neighbour);

            // 3. A typed-in address, then removed again.
            var user = await net.AddUserAddressAsync(config.Id, IPAddress.Parse("10.250.90.5"), 24, CancellationToken.None);
            Assert.True(user.Ok, "user address: " + user.Message);
            Assert.Equal("10.250.90.5", await Ps("(Get-NetIPAddress -IPAddress 10.250.90.5).IPAddress"));
            Assert.True(!(await net.AddUserAddressAsync(config.Id, IPAddress.Parse("8.8.4.4"), 24, CancellationToken.None)).Ok, "public address refused");
            Assert.True((await net.RemoveAddressAsync(IPAddress.Parse("10.250.90.5"), CancellationToken.None)).Ok, "removed");
            Assert.True(!(await net.RemoveAddressAsync(IPAddress.Parse(main), CancellationToken.None)).Ok, "the adapter's own address is never removed");

            // 4. Stop: everything gone, adapter identical to the backup.
            var stop = await net.StopAsync(CancellationToken.None);
            Assert.True(stop.Ok && stop.Differences!.Count == 0, "restored: " + stop.Message);
            foreach (var a in new[] { ip, src })
                Assert.Equal("", await Ps($"Get-NetIPAddress -IPAddress {a} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty IPAddress"), $"{a} removed");
            Assert.Equal("", await Ps($"Get-NetRoute -DestinationPrefix {publicDevice}/32 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty DestinationPrefix"), "route removed");
            Assert.True(!net.Status.HasChanges && !net.Status.Active, "nothing left");

            // 5. A crash leaves an address behind: the next start (service start) undoes it.
            await net.StartAsync(config.Id, CancellationToken.None);
            var left = await net.AddFreeAddressAsync(adapter, Subnet.Parse("10.250.78.0/24"), new HashSet<IPAddress>(), CancellationToken.None);
            Assert.True(left != null, "second address");
            var restarted = new IsolatedNetwork(NetshControl.Instance, _ => { }, dir) { AllowVirtualAdapters = true };
            Assert.True(restarted.Recover() >= 1, "leftover found after the 'crash'");
            Assert.Equal("", await Ps($"Get-NetIPAddress -IPAddress {left} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty IPAddress"), "leftover removed");
        }
        finally
        {
            await net.StopAsync(CancellationToken.None);
            new IsolatedNetwork(NetshControl.Instance, _ => { }, dir).Recover();
        }
        Assert.True(await Ps($"(Get-NetIPAddress -IPAddress {main}).IPAddress") == main, "main address untouched");
    }

    /// <summary>
    /// The service over its real Windows pipe (ACL, caller check - the test process is both ends, so the exe path
    /// matches): connect, start, join, then drop the connection like a crashing app: the service must restore the network.
    /// </summary>
    public static async Task TestRealWindowsServicePipe()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("NETSH_TEST") != "1")
            throw new SkipException("NETSH_TEST=1 not set (CI sets it on its Windows machine)");
        var config = CiAdapter();
        string dir = Path.Combine(Path.GetTempPath(), "cf-svc-" + Guid.NewGuid().ToString("N")[..8]);
        var net = new IsolatedNetwork(NetshControl.Instance, l => Console.WriteLine("     | " + l), dir) { AllowVirtualAdapters = true };
        string pipe = "CameraFinder.Test." + Guid.NewGuid().ToString("N")[..8];
        await using var service = new NetworkService(net, l => Console.WriteLine("     svc " + l), pipe, checkCaller: true) { OwnerGrace = TimeSpan.FromMilliseconds(200) };
        service.Start();

        var client = await NetworkServiceClient.TryConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None, pipe);
        Assert.True(client != null, "connected through the ACL'd pipe and passed the caller check");
        Assert.True((await client!.StartAsync(config.Id, CancellationToken.None)).Ok, "started through the service");
        var ip = await client.AddFreeAddressAsync(ToAdapter(config), Subnet.Parse("10.250.79.0/24"), new HashSet<IPAddress>(), CancellationToken.None);
        Assert.True(ip != null && client.Status.IsOurs(ip), "joined through the service");
        bool refused = false;
        try { await client.StartAsync("not-a-guid\" & calc", CancellationToken.None); } catch (InvalidOperationException) { refused = true; }
        Assert.True(refused, "invalid adapter id refused");

        await client.DisposeAsync(); // the app "crashes"
        for (int i = 0; i < 50 && net.Status.HasChanges; i++) await Task.Delay(200);
        Assert.True(!net.Status.HasChanges && !net.Status.Active, "network restored when the app disconnected");
        Assert.Equal("", await Ps($"Get-NetIPAddress -IPAddress {ip} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty IPAddress"), "address removed from Windows");
    }

    private static async Task<string> Ps(string command)
    {
        var r = await ProcessRunner.RunAsync("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-Command", command }, TimeSpan.FromSeconds(60), CancellationToken.None);
        return r.StdOut.Trim();
    }
}
