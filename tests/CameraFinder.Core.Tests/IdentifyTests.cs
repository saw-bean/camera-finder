using System.Net;
using System.Net.Sockets;
using System.Text;
using CameraFinder.Core.Capture;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

static partial class Tests
{
    // ---------- Universal discovery and identification ----------

    public static void TestNeighborTableParsing()
    {
        var lines = new[]
        {
            "IP address       HW type     Flags       HW address            Mask     Device",
            "10.0.5.21        0x1         0x2         00:40:8c:00:00:21     *        eth0",
            "10.0.5.22        0x1         0x0         00:00:00:00:00:00     *        eth0", // incomplete
            "224.0.0.251      0x1         0x2         01:00:5e:00:00:fb     *        eth0", // multicast MAC
        };
        var n = NeighborTable.ParseProcArp(lines);
        Assert.Equal(1, n.Count, "only the complete unicast entry");
        Assert.Equal("00:40:8C:00:00:21", n[0].Mac);
        Assert.True(!NeighborTable.IsRealMac("FF-FF-FF-FF-FF-FF") && !NeighborTable.IsRealMac("33:33:00:00:00:01"), "broadcast/IPv6 multicast refused");
    }

    public static void TestNetbiosNodeStatusRoundTrip()
    {
        var req = IdentityProbes.NetbiosRequest(0x1234);
        Assert.Equal(50, req.Length, "request length");
        // Build a response: header, the same question name, then one name "NVR-LOBBY" <00> unique and a group name.
        var resp = new List<byte> { 0x12, 0x34, 0x84, 0x00, 0, 0, 0, 1, 0, 0, 0, 0 };
        resp.AddRange(req.Skip(12).Take(34));           // name
        resp.AddRange(new byte[] { 0, 0x21, 0, 1, 0, 0, 0, 0, 0, 65 }); // type, class, TTL, rdlength
        resp.Add(2);
        void Name(string name, byte suffix, byte flags) { resp.AddRange(Encoding.ASCII.GetBytes(name.PadRight(15))); resp.Add(suffix); resp.Add(flags); resp.Add(0); }
        Name("WORKGROUP", 0x00, 0x80);
        Name("NVR-LOBBY", 0x00, 0x04);
        resp.AddRange(new byte[6]);
        Assert.Equal("NVR-LOBBY", IdentityProbes.ParseNetbios(resp.ToArray()), "unique machine name, not the workgroup");
        Assert.Equal(null, IdentityProbes.ParseNetbios(new byte[10]), "short packet");
        Assert.Equal(null, IdentityProbes.ParseNetbios(req), "a request is not a response");
    }

    public static void TestBannersAndOsOnlyWhenStated()
    {
        Assert.Equal("SSH-2.0-OpenSSH_8.4p1 Debian-5+deb11u1", IdentityProbes.CleanBanner(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_8.4p1 Debian-5+deb11u1\r\n")));
        Assert.Equal("BusyBox on cam login:", IdentityProbes.CleanBanner(new byte[] { 0xFF, 0xFB, 0x01, 0xFF, 0xFD, 0x1F }.Concat(Encoding.ASCII.GetBytes("\r\nBusyBox on cam login:")).ToArray()), "telnet negotiation stripped");
        Assert.Equal(null, IdentityProbes.CleanBanner(new byte[] { 0xFF, 0xFB, 0x01 }));
        Assert.Equal("Linux (Debian)", IdentityProbes.OsFrom(new[] { null, "SSH-2.0-OpenSSH_8.4p1 Debian-5" }));
        Assert.Equal("Embedded Linux", IdentityProbes.OsFrom(new[] { "SSH-2.0-dropbear_2019.78" }));
        Assert.Equal("Windows", IdentityProbes.OsFrom(new[] { "Microsoft-IIS/10.0" }));
        Assert.Equal(null, IdentityProbes.OsFrom(new[] { "220 FTP server ready", "App-webs/" }), "no statement, no guess");
    }

    public static void TestRtspOptionsParsing()
    {
        var (ok, server) = IdentityProbes.ParseRtspOptions("RTSP/1.0 200 OK\r\nCSeq: 1\r\nServer: Hikvision RTSP Server\r\nPublic: OPTIONS, DESCRIBE\r\n\r\n");
        Assert.True(ok, "200 is RTSP");
        Assert.Equal("Hikvision RTSP Server", server);
        Assert.True(IdentityProbes.ParseRtspOptions("RTSP/1.0 401 Unauthorized\r\nCSeq: 1\r\n\r\n").IsRtsp, "401 is still RTSP");
        Assert.True(!IdentityProbes.ParseRtspOptions("HTTP/1.1 400 Bad Request\r\n\r\n").IsRtsp, "a web server on 554 is not RTSP");
    }

    public static async Task TestRtspOptionsAgainstALocalServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            var s = c.GetStream();
            var buf = new byte[1024];
            int n = await s.ReadAsync(buf);
            string req = Encoding.ASCII.GetString(buf, 0, n);
            if (!req.StartsWith("OPTIONS rtsp://")) return;
            await s.WriteAsync(Encoding.ASCII.GetBytes("RTSP/1.0 200 OK\r\nCSeq: 1\r\nServer: TestCam\r\n\r\n"));
        });
        var (ok, srv) = await IdentityProbes.RtspOptionsAsync(IPAddress.Loopback, port, null, TimeSpan.FromSeconds(3), CancellationToken.None);
        await server;
        listener.Stop();
        Assert.True(ok && srv == "TestCam", "OPTIONS answered");
    }

    public static void TestSsdpDeviceTypeIsKept()
    {
        var hit = SsdpProbe.Parse(IPAddress.Parse("192.168.1.1"), Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\nLOCATION: http://192.168.1.1:1900/igd.xml\r\nSERVER: Linux/4.4 UPnP/1.0\r\n\r\n"));
        Assert.Equal("InternetGatewayDevice", hit?.Types);
        Assert.Equal(null, SsdpProbe.DeviceType("upnp:rootdevice"));
    }

    static Device Dev(string ip, string? vendor = null, params int[] ports)
    {
        var d = new Device(IPAddress.Parse(ip)) { Mac = "00:11:22:33:44:55", Vendor = vendor };
        foreach (var p in ports) d.OpenPorts.Add(p);
        return d;
    }

    public static void TestClassifierCategoriesAndConfidence()
    {
        var cam = Dev("10.0.0.2", "Hangzhou Hikvision Digital Technology", 80, 554);
        cam.Sources |= DiscoverySource.Onvif;
        cam.RtspConfirmed = true;
        DeviceClassifier.Classify(cam);
        Assert.True(cam.Category == DeviceCategory.Camera && cam.Confidence == Confidence.High, $"ONVIF camera: {cam.Category} {cam.Confidence}");
        Assert.True(cam.Evidence.Any(e => e.Contains("ONVIF")), "evidence lists ONVIF");

        var nvr = Dev("10.0.0.3", "Dahua", 80, 554);
        nvr.Sources |= DiscoverySource.Onvif;
        nvr.AnnouncedTypes.Add("NetworkVideoStorage");
        DeviceClassifier.Classify(nvr);
        Assert.Equal(DeviceCategory.Recorder, nvr.Category, "ONVIF storage = recorder");

        var plc = Dev("10.0.0.4", "Siemens AG", 80, 102);
        DeviceClassifier.Classify(plc);
        Assert.True(plc.Category == DeviceCategory.Plc && plc.Confidence == Confidence.High, $"S7 port + Siemens: {plc.Category} {plc.Confidence}");

        var io = Dev("10.0.0.5", "WAGO Kontakttechnik", 80, 502);
        DeviceClassifier.Classify(io);
        Assert.Equal(DeviceCategory.IoModule, io.Category, "Modbus from WAGO = I/O module");

        var printer = Dev("10.0.0.6", "Brother Industries", 80, 631, 9100);
        DeviceClassifier.Classify(printer);
        Assert.True(printer.Category == DeviceCategory.Printer && printer.Confidence == Confidence.High, "printer ports");

        var gw = Dev("10.0.0.1", null, 80);
        gw.IsGateway = true;
        DeviceClassifier.Classify(gw);
        Assert.Equal(DeviceCategory.Router, gw.Category, "the gateway");

        var weak = Dev("10.0.0.7", "Cisco Systems");
        DeviceClassifier.Classify(weak);
        Assert.True(weak.Confidence == Confidence.Low && weak.CategoryText.StartsWith("Possibly"), "a maker alone is only a hint: " + weak.CategoryText);

        var nothing = Dev("10.0.0.8");
        DeviceClassifier.Classify(nothing);
        Assert.True(nothing.Category == DeviceCategory.Unknown && nothing.CategoryText == "Unknown", "no evidence, no label");

        var web = Dev("10.0.0.9", null, 80);
        web.WebUrl = "http://10.0.0.9/";
        DeviceClassifier.Classify(web);
        Assert.Equal(DeviceCategory.WebDevice, web.Category, "only a web page");

        Assert.True(DeviceClassifier.ContainsWord("hikvision nvr ds-7608", "nvr") && !DeviceClassifier.ContainsWord("advrt", "dvr"), "whole words only");
    }

    public static async Task TestScanFlagsIpConflictsAndUnreachableRanges()
    {
        var world = new Dictionary<string, string> { ["192.168.1.10"] = "00:40:8C:00:00:10" };
        var heard = new[]
        {
            Heard("192.168.1.10", "00:40:8C:00:00:10"),
            Heard("192.168.1.10", "00:40:8C:00:00:99"),  // a second device answers for the same IP
            Heard("10.0.5.21", "00:40:8C:00:00:21"),     // another range, but no joiner (isolated mode off)
        };
        var engine = new ScanEngine(new SimArp(world), null, capture: new SimCapture(heard));
        var log = new List<string>();
        engine.Log += m => { lock (log) log.Add(m); };
        await engine.RunAsync(SimLaptop(), SimOptions, CancellationToken.None);
        var nvr = engine.Devices.First(d => d.Ip.ToString() == "192.168.1.10");
        Assert.True(nvr.ConflictingMacs.Contains("00:40:8C:00:00:99"), "conflict recorded");
        Assert.True(log.Any(l => l.Contains("IP address conflict")), "conflict logged");
        var far = engine.Devices.First(d => d.Ip.ToString() == "10.0.5.21");
        Assert.True(far.ReachedFrom == null && far.UnreachableReason!.Contains("isolated mode is off"), "clear reason: " + far.UnreachableReason);
        Assert.True(nvr.ReachedFrom?.ToString() == "192.168.1.50", "own-range device reachable from the laptop's address");
    }

    public static async Task TestScanJoinsUserCandidateRanges()
    {
        var world = new Dictionary<string, string> { ["10.20.30.40"] = "00:40:8C:00:30:40" };
        var joiner = new SimJoiner();
        var engine = new ScanEngine(new SimArp(world), joiner, capture: new SimCapture(Array.Empty<Observation>()));
        var opts = new ScanOptions
        {
            ListenTime = TimeSpan.FromMilliseconds(50), ProbeTime = TimeSpan.FromMilliseconds(100), VendorProtocols = false, ReadDetails = false,
            CandidateRanges = new[] { Subnet.Parse("10.20.30.0/24"), Subnet.Parse("10.0.0.0/8") }, // the /8 is too big to sweep: ignored
        };
        await engine.RunAsync(SimLaptop(), opts, CancellationToken.None);
        Assert.True(joiner.Joined.Contains(Subnet.Parse("10.20.30.0/24")), "candidate range joined though nothing was heard there");
        Assert.True(!joiner.Joined.Any(j => j.Prefix == 8), "huge range not joined");
        Assert.True(engine.Devices.Any(d => d.Ip.ToString() == "10.20.30.40"), "quiet device in the candidate range found");
    }
}
