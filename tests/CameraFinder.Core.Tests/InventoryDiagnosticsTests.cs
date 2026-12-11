using System.Net;
using CameraFinder.Core.Data;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

static partial class Tests
{
    // ---------- SQLite inventory ----------

    static string TempDb() => Path.Combine(Path.GetTempPath(), "cf-db-" + Guid.NewGuid().ToString("N")[..8], "inventory.db");

    public static void TestChangeHistory()
    {
        string path = TempDb();
        using (var store = new DeviceStore(path))
        {
            store.RecordChange(null, "10.0.5.21", "Restarted", "Sabin", null, new DateTime(2026, 12, 1, 9, 0, 0));
            store.RecordChange("00:40:8c:00:00:21", "10.0.5.21", "Address changed to 10.0.5.101", "Sabin", 3, new DateTime(2026, 12, 2, 9, 0, 0));
            store.RecordChange("00:40:8C:00:00:21", "10.0.5.101", "Clock set to this laptop's time", null, 3, new DateTime(2026, 12, 3, 9, 0, 0));
            store.RecordChange("00:40:8c:00:00:99", "10.0.5.30", "Another camera", null, null);
        }
        using (var reopened = new DeviceStore(path))
        {
            var h = reopened.Changes("00:40:8C:00:00:21", "10.0.5.21");
            Assert.True(h.Count == 3 && h[0].Text.StartsWith("Clock") && h[2].Text == "Restarted" && h[1].Technician == "Sabin", string.Join(" | ", h.Select(x => x.Text)));
            Assert.True(reopened.Changes("00:40:8c:00:00:21", "10.0.5.101").Count == 2, "by MAC after the address changed");
        }
    }

    public static void TestInventoryMigratesAndSavesProfiles()
    {
        string path = TempDb();
        using (var store = new DeviceStore(path))
        {
            Assert.Equal(DeviceStore.LatestSchema, store.SchemaVersion, "schema migrated to the latest version");
            var cam = new Device(IPAddress.Parse("10.0.5.21")) { Mac = "00:40:8c:00:00:21", Vendor = "Axis", Model = "P3245" };
            cam.Sources |= DiscoverySource.Onvif;
            long scan = store.RecordScan(DateTime.Now.AddMinutes(-1), "Ethernet", new[] { Subnet.Parse("10.0.5.0/24") }, false, new[] { cam });
            Assert.True(scan > 0 && store.Scans().Single().Devices == 1, "scan recorded in the history");
            Assert.Equal("10.0.5.21", store.ScanDevices(scan).Single().Ip);

            var seen = store.Find("00:40:8C:00:00:21", "10.0.5.21");
            Assert.True(seen != null && !seen.Saved, "seen devices are cached, not saved");
            var saved = store.Save(seen! with { FriendlyName = "Lobby camera", Notes = "Ceiling, above door 3", CustomUrls = new() { "rtsp://10.0.5.21/axis-media/media.amp" }, CustomPorts = new() { 8443 } });
            Assert.True(saved.Saved && saved.FriendlyName == "Lobby camera" && saved.CustomPorts.Single() == 8443, "profile saved");

            // The camera moves to a new address: same MAC, same profile.
            var moved = new Device(IPAddress.Parse("10.0.5.99")) { Mac = "00:40:8C:00:00:21" };
            store.RecordScan(DateTime.Now, "Ethernet", Array.Empty<Subnet>(), false, new[] { moved });
            var after = store.Devices(savedOnly: true).Single();
            Assert.True(after.Ip == "10.0.5.99" && after.FriendlyName == "Lobby camera", "profile follows the MAC to the new IP");

            bool threw = false;
            try { store.Save(after with { CustomUrls = new() { "javascript:alert(1)" } }); } catch (ArgumentException) { threw = true; }
            Assert.True(threw, "only http/https/rtsp links");

            string json = store.ExportJson();
            string csv = store.ExportCsv();
            Assert.True(csv.Contains("Lobby camera") && csv.Contains("\"Ceiling, above door 3\""), "CSV export");
            Assert.True(store.Forget(after.Id) && store.Devices(false).Count == 0, "forgotten");
            var (n, skipped) = store.ImportJson(json);
            Assert.True(n == 1 && skipped.Count == 0 && store.Devices(true).Single().Notes == "Ceiling, above door 3", "imported back");
            threw = false;
            try { store.ImportJson("{\"devices\":[]}"); } catch (ArgumentException) { threw = true; }
            Assert.True(threw, "foreign JSON refused");
        }
        using (var reopened = new DeviceStore(path))
            Assert.True(reopened.Devices(true).Count == 1 && reopened.SchemaVersion == DeviceStore.LatestSchema, "data survives reopening; no migration re-run");
    }

    public static void TestInventorySettingsAndCertificates()
    {
        using var store = new DeviceStore(TempDb());
        Assert.Equal(30, store.LoadSettings().ListenSeconds, "defaults when nothing saved");
        store.SaveSettings(new AppSettings { CandidateRanges = new() { "192.168.0.0/24" }, SnmpEnabled = true });
        Assert.True(store.LoadSettings().SnmpEnabled && store.LoadSettings().ParsedRanges().Single().ToString() == "192.168.0.0/24", "settings round trip");
        bool threw = false;
        try { store.SaveSettings(new AppSettings { CandidateRanges = new() { "10.0.0.0/8" } }); } catch (ArgumentException) { threw = true; }
        Assert.True(threw, "a range too big to sweep is refused");
        Assert.True(new AppSettings { CandidateRanges = new() { "8.8.8.0/24", "nonsense" } }.Validate().Count == 2, "public and malformed ranges refused");

        Assert.True(!store.IsTrusted("10.0.5.21:443", "AB12"), "untrusted by default");
        store.TrustCertificate("10.0.5.21:443", "ab12");
        Assert.True(store.IsTrusted("10.0.5.21:443", "AB12"), "exception for exactly that certificate");
        Assert.True(!store.IsTrusted("10.0.5.21:443", "CD34"), "a different certificate on the same host is not trusted");
        store.RemoveCertificate("10.0.5.21:443", "AB12");
        Assert.True(store.TrustedCertificates().Count == 0, "exception removed");

        store.AddVisit("http://10.0.5.21/", "AXIS");
        Assert.Equal("AXIS", store.Visits().Single().Title);
    }

    // ---------- diagnostics ----------

    static AdapterInfo Ad(string id, string name, bool wired, int idx, string ip, int prefix, string? gw = null, bool dhcp = false, long speed = 1_000_000_000, bool up = true) =>
        new(new AdapterConfig
        {
            Id = id, Name = name, IsWired = wired, IsWireless = !wired, Up = up, Speed = speed, Dhcp = dhcp,
            Addresses = new() { new AddressInfo(ip, prefix, ip.StartsWith("169.254") ? "WellKnown" : "Manual") },
            Gateways = gw == null ? new() : new() { gw },
        }, idx);

    public static void TestDiagnosticsFindsTheUsualProblems()
    {
        var eth = Ad("e", "Ethernet", true, 5, "169.254.3.4", 16, dhcp: true, speed: 100_000_000);
        var wifi = Ad("w", "Wi-Fi", false, 9, "192.168.1.20", 24, "192.168.1.1");
        var dup = new Device(IPAddress.Parse("192.168.1.64")) { Mac = "AA:00:00:00:00:01" };
        dup.ConflictingMacs.Add("AA:00:00:00:00:02");
        var input = new DiagnosticInput
        {
            Adapters = new[] { eth, wifi }, Routes = new[] { new RouteEntry("0.0.0.0", 0, "192.168.1.1", 9, 35) },
            SelectedAdapterId = "e", Devices = new[] { dup }, Target = IPAddress.Parse("192.168.1.64"),
        };
        var f = NetworkDiagnostics.Analyze(input);
        string all = string.Join("\n", f.Select(x => $"{x.Severity}: {x.Title}"));
        Assert.True(f.Any(x => x.Title.Contains("no DHCP server")), "DHCP failure explained:\n" + all);
        Assert.True(f.Any(x => x.Title.Contains("100 Mbit")), "100 Mbit link noted:\n" + all);
        Assert.True(f.Any(x => x.Severity == Severity.Problem && x.Title.Contains("conflict on 192.168.1.64")), "duplicate IP:\n" + all);
        Assert.True(f.Any(x => x.Title.Contains("Wi-Fi's range")), "target in Wi-Fi's range:\n" + all);
        Assert.True(f.First().Severity == Severity.Problem, "worst first");
        Assert.True(f.All(x => x.Severity == Severity.Ok || x.Action.Length > 0), "every problem says what to do");

        var down = NetworkDiagnostics.Analyze(input with { Adapters = new[] { Ad("e", "Ethernet", true, 5, "10.0.0.5", 24, up: false), wifi } });
        Assert.True(down.Any(x => x.Title.Contains("no link")), "cable unplugged");
    }

    public static void TestDiagnosticsGatewayCompetition()
    {
        var eth = Ad("e", "Ethernet", true, 5, "192.168.1.50", 24, "192.168.1.1");
        var wifi = Ad("w", "Wi-Fi", false, 9, "192.168.1.20", 24, "192.168.1.1");
        var routes = new[] { new RouteEntry("0.0.0.0", 0, "192.168.1.1", 5, 25), new RouteEntry("0.0.0.0", 0, "192.168.1.1", 9, 35) };
        var f = NetworkDiagnostics.Analyze(new DiagnosticInput { Adapters = new[] { eth, wifi }, Routes = routes, SelectedAdapterId = "e" });
        string all = string.Join("\n", f.Select(x => x.Title));
        Assert.True(f.Any(x => x.Title.Contains("Internet traffic goes through Ethernet")), "Ethernet wins the default route:\n" + all);
        Assert.True(f.Any(x => x.Title.Contains("same range")), "overlapping ranges:\n" + all);
        Assert.True(f.Any(x => x.Title.Contains("Same gateway address")), "same gateway on two networks:\n" + all);

        var good = NetworkDiagnostics.Analyze(new DiagnosticInput
        {
            Adapters = new[] { Ad("e", "Ethernet", true, 5, "10.0.5.50", 24, "10.0.5.1"), wifi },
            Routes = new[] { new RouteEntry("0.0.0.0", 0, "10.0.5.1", 5, 50), new RouteEntry("0.0.0.0", 0, "192.168.1.1", 9, 35) }, SelectedAdapterId = "e",
        });
        Assert.True(good.Any(x => x.Severity == Severity.Ok && x.Title.Contains("Internet stays on Wi-Fi")), "Wi-Fi keeps the internet");
    }

    public static void TestRouteTableParsing()
    {
        var r = RouteTable.ParseProcRoute(new[]
        {
            "Iface\tDestination\tGateway \tFlags\tRefCnt\tUse\tMetric\tMask\t\tMTU\tWindow\tIRTT",
            "eth0\t00000000\t0102A8C0\t0003\t0\t0\t100\t00000000\t0\t0\t0",
            "eth0\t0002A8C0\t00000000\t0001\t0\t0\t100\t00FFFFFF\t0\t0\t0",
        });
        Assert.True(r[0].IsDefault && r[0].NextHop == "192.168.2.1", "default route via 192.168.2.1");
        Assert.Equal("192.168.2.0/24", $"{r[1].Destination}/{r[1].Prefix}");
    }

    public static async Task TestTcpCheckOpenAndRefused()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        var open = await NetworkDiagnostics.TcpCheckAsync(IPAddress.Loopback, port, null, TimeSpan.FromSeconds(2), CancellationToken.None);
        l.Stop();
        var closed = await NetworkDiagnostics.TcpCheckAsync(IPAddress.Loopback, port, null, TimeSpan.FromSeconds(8), CancellationToken.None); // Windows retries a refused connect for ~2 s
        Assert.True(open.Open && !closed.Open && closed.Error!.Contains("refused"), $"open {open.Open}, closed: {closed.Error}");
    }
}
