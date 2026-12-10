using System.Buffers.Binary;
using System.Net;
using System.Text;
using CameraFinder.Core.Capture;
using CameraFinder.Core.Dhcp;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

static partial class Tests
{
    // ---------- Devices found only by MAC: DHCP requests and the DHCP responder ----------

    /// <summary>A frame a DHCP client sends: 0.0.0.0:68 → 255.255.255.255:67.</summary>
    static byte[] ClientFrame(string mac, DhcpType type, string? hostname = null, string? requested = null, string? serverId = null,
        string? vendorClass = null, uint xid = 0x1234, string? clientIp = null)
    {
        var macBytes = mac.Split(':').Select(h => Convert.ToByte(h, 16)).ToArray();
        var opts = new List<byte> { 53, 1, (byte)type };
        void Add(byte code, byte[] v) { opts.Add(code); opts.Add((byte)v.Length); opts.AddRange(v); }
        if (hostname != null) Add(12, Encoding.ASCII.GetBytes(hostname));
        if (vendorClass != null) Add(60, Encoding.ASCII.GetBytes(vendorClass));
        if (requested != null) Add(50, IPAddress.Parse(requested).GetAddressBytes());
        if (serverId != null) Add(54, IPAddress.Parse(serverId).GetAddressBytes());
        opts.Add(255);
        var bootp = new byte[240 + opts.Count];
        bootp[0] = 1; bootp[1] = 1; bootp[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(bootp.AsSpan(4), xid);
        BinaryPrimitives.WriteUInt16BigEndian(bootp.AsSpan(10), 0x8000);
        if (clientIp != null) IPAddress.Parse(clientIp).GetAddressBytes().CopyTo(bootp, 12);
        macBytes.CopyTo(bootp, 28);
        BinaryPrimitives.WriteUInt32BigEndian(bootp.AsSpan(236), 0x63825363);
        opts.CopyTo(bootp, 240);

        var f = new byte[42 + bootp.Length];
        for (int i = 0; i < 6; i++) f[i] = 0xFF;
        macBytes.CopyTo(f, 6);
        f[12] = 0x08;
        f[14] = 0x45; f[23] = 17;
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(16), (ushort)(28 + bootp.Length));
        (clientIp != null ? IPAddress.Parse(clientIp) : IPAddress.Any).GetAddressBytes().CopyTo(f, 26);
        for (int i = 0; i < 4; i++) f[30 + i] = 0xFF;
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(34), 68);
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(36), 67);
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(38), (ushort)(8 + bootp.Length));
        bootp.CopyTo(f, 42);
        return f;
    }

    sealed class FakeFrames : IFrameIo
    {
        public readonly List<byte[]> Sent = new();
        public void Run(Action<byte[]> onFrame, CancellationToken ct) { }
        public void Send(byte[] frame) { lock (Sent) Sent.Add(frame); }
        public void Dispose() { }
    }

    static readonly byte[] LaptopMac = { 0x02, 0, 0, 0, 0, 0x50 };

    public static void TestDhcpCodecRoundTrip()
    {
        var frame = ClientFrame("00:50:F9:12:34:56", DhcpType.Discover, hostname: "KT-12-34-56", vendorClass: "Kantech KT-400");
        var c = DhcpCodec.FromFrame(frame);
        Assert.True(c != null && c.FromClient, "DISCOVER found in the frame");
        Assert.Equal("00:50:F9:12:34:56", c!.Message.Mac);
        Assert.Equal("KT-12-34-56", c.Message.Hostname);
        Assert.Equal("Kantech KT-400", c.Message.VendorClass);
        Assert.True(c.Message.Broadcast && c.Message.Type == DhcpType.Discover, "type and broadcast flag");

        var reply = DhcpCodec.BuildReply(c.Message, DhcpType.Offer, IPAddress.Parse("192.168.254.251"), IPAddress.Parse("192.168.254.100"), IPAddress.Parse("255.255.255.0"), 3600);
        var out1 = DhcpCodec.BuildFrame(LaptopMac, IPAddress.Parse("192.168.254.251"), reply);
        var back = DhcpCodec.FromFrame(out1);
        Assert.True(back != null && back.FromServer && back.Message.Op == 2, "OFFER parses back as a server reply");
        Assert.Equal("192.168.254.100", back!.Message.YourIp.ToString());
        Assert.Equal("192.168.254.251", back.Message.ServerId?.ToString());
        Assert.Equal(3600u, back.Message.LeaseSeconds);
        Assert.Equal("255.255.255.0", back.Message.SubnetMask?.ToString());
        Assert.True(out1.Take(6).All(b => b == 0xFF), "sent to Ethernet broadcast (the device has no address yet)");
        Assert.Equal(DhcpCodec.Checksum(out1.AsSpan(14, 20)), BinaryPrimitives.ReadUInt16BigEndian(out1.AsSpan(24)), "IPv4 header checksum");

        Assert.True(DhcpCodec.FromFrame(new byte[60]) == null, "not DHCP");
        var cut = frame.Take(300).ToArray();
        Assert.True(DhcpCodec.FromFrame(cut) != null, "a capture cut short after the options still parses what is there");
        var hostile = (byte[])frame.Clone();
        hostile[42 + 240 + 4] = 250; // hostname option claims 250 bytes
        var h = DhcpCodec.FromFrame(hostile);
        Assert.True(h != null && h.Message.Hostname == null && h.Message.Type == DhcpType.Discover, "an option longer than the packet is not read past the end");
    }

    public static void TestDhcpResponderOnlyAnswersApprovedDevices()
    {
        var io = new FakeFrames();
        var log = new List<string>();
        var r = new DhcpResponder(io, IPAddress.Parse("192.168.254.251"), Subnet.Parse("192.168.254.0/24"), LaptopMac, log.Add);
        var seen = new List<DhcpClient>();
        r.ClientSeen += seen.Add;
        var handle = typeof(DhcpResponder).GetMethod("OnFrame", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        void Hear(byte[] f) => handle.Invoke(r, new object[] { f });

        // Not approved: only reported.
        Hear(ClientFrame("00:50:F9:12:34:56", DhcpType.Discover, hostname: "KT-12-34-56"));
        Hear(ClientFrame("AA:BB:CC:00:00:01", DhcpType.Discover));
        Assert.Equal(0, io.Sent.Count, "nothing sent to devices nobody approved");
        Assert.True(seen.Any(s => s.Hostname == "KT-12-34-56"), "the Kantech controller is reported by MAC and name");

        // Approved: DISCOVER → OFFER, REQUEST → ACK, with the reserved address.
        var ip = r.Approve("00-50-f9-12-34-56", new HashSet<IPAddress> { IPAddress.Parse("192.168.254.100") });
        Assert.Equal("192.168.254.101", ip.ToString(), "skips an address already seen on the cable");
        Hear(ClientFrame("00:50:F9:12:34:56", DhcpType.Discover));
        var offer = DhcpCodec.FromFrame(io.Sent.Last())!.Message;
        Assert.True(offer.Type == DhcpType.Offer && offer.YourIp.Equals(ip), "offered");
        Hear(ClientFrame("00:50:F9:12:34:56", DhcpType.Request, requested: ip.ToString(), serverId: "192.168.254.251"));
        var ack = DhcpCodec.FromFrame(io.Sent.Last())!.Message;
        Assert.True(ack.Type == DhcpType.Ack && ack.YourIp.Equals(ip), "acknowledged");
        Assert.True(seen.Any(s => s.LeasedIp == ip.ToString()), "lease reported");
        Assert.Equal(null, ack.RequestedIp, "no gateway or DNS options leak in");

        int before = io.Sent.Count;
        Hear(ClientFrame("00:50:F9:12:34:56", DhcpType.Request, requested: "10.0.0.9", serverId: "10.0.0.1"));
        Assert.Equal(before, io.Sent.Count, "it chose another server's offer: stay out of it");
        Hear(ClientFrame("00:50:F9:12:34:56", DhcpType.Request, requested: "10.0.0.9"));
        Assert.Equal(DhcpType.Nak, DhcpCodec.FromFrame(io.Sent.Last())!.Message.Type, "its old address is refused so it starts over");
        Hear(ClientFrame("AA:BB:CC:00:00:01", DhcpType.Request, requested: "192.168.254.150"));
        Assert.Equal(before + 1, io.Sent.Count, "the unapproved device still gets nothing");

        // A real DHCP server on the cable is noticed.
        var other = DhcpCodec.BuildFrame(new byte[] { 2, 0, 0, 0, 0, 1 }, IPAddress.Parse("10.0.0.1"),
            DhcpCodec.BuildReply(offer, DhcpType.Offer, IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.0.50"), null, 600));
        Hear(other);
        Assert.True(r.OtherServers.Any(s => s.ToString() == "10.0.0.1"), "other DHCP server reported");
    }

    public static void TestDhcpRangeAvoidsTheLaptopsNetworks()
    {
        var r = DhcpResponder.PickRange(new[] { (IPAddress.Parse("192.168.254.20"), 24), (IPAddress.Parse("169.254.3.4"), 16) });
        Assert.Equal("10.254.254.0/24", r?.ToString(), "192.168.254.0/24 is taken by Wi-Fi, so the next one");
        Assert.Equal("192.168.254.0/24", DhcpResponder.PickRange(Array.Empty<(IPAddress, int)>())?.ToString());
        Assert.Equal("00:50:F9:12:34:56", DhcpResponder.Normalize("0050.f912.3456"));
    }

    public static void TestKantechFoundByMacIsDescribed()
    {
        Assert.True(OuiDatabase.Default.Lookup("00:50:F9:12:34:56")!.Contains("Kantech"), "Kantech's MAC block named as Kantech");
        var kt = new DhcpClient { Mac = "00:50:F9:12:34:56", Hostname = "KT-12-34-56" };
        var (text, why) = DeviceClassifier.Describe(kt, OuiDatabase.Default.Lookup(kt.Mac));
        Assert.Equal("Access control (Kantech)", text);
        Assert.True(why.Any(w => w.Contains("no IP")), "says it has no address");
        Assert.True(kt.Matches("3456") && kt.Matches("12:34:56") && kt.Matches("KT-12") && !kt.Matches("99"), "found by the last MAC digits or its name");
        Assert.Equal("Unknown (no IP yet)", DeviceClassifier.Describe(new DhcpClient { Mac = "02:00:00:00:00:01" }, null).Text);
    }

    public static async Task TestScanListsDevicesWithoutAnAddress()
    {
        var frames = new[]
        {
            ClientFrame("00:50:F9:12:34:56", DhcpType.Discover, hostname: "KT-12-34-56"),
            ClientFrame("00:40:8C:00:00:10", DhcpType.Request, clientIp: "192.168.1.10"), // has an address (renewing)
        };
        var heard = frames.SelectMany(f => FrameParser.Parse(f)).ToArray();
        Assert.True(heard.Any(h => h.Dhcp != null && h.Ip.Equals(IPAddress.Any)), "the request without an address is reported");
        var engine = new ScanEngine(new SimArp(new Dictionary<string, string> { ["192.168.1.10"] = "00:40:8C:00:00:10" }), null, capture: new SimCapture(heard));
        var log = new List<string>();
        engine.Log += m => { lock (log) log.Add(m); };
        await engine.RunAsync(SimLaptop(), SimOptions, CancellationToken.None);
        var waiting = engine.WaitingForAddress;
        Assert.True(waiting.Count == 1 && waiting.First().Hostname == "KT-12-34-56", "the Kantech controller is listed by MAC");
        Assert.True(engine.Devices.Any(d => d.Ip.ToString() == "192.168.1.10"), "the renewing device is a normal device");
        Assert.True(log.Any(l => l.Contains("Give it an address")), "the log says how to reach it");
    }

    public static void TestAddByIpListsTheDevice()
    {
        var engine = new ScanEngine(new SimArp(new Dictionary<string, string>()), null, capture: new SimCapture(Array.Empty<Observation>()));
        var changed = new List<Device>();
        engine.DeviceChanged += d => changed.Add(d);
        var d = engine.AddManual(IPAddress.Parse("10.20.30.40"));
        Assert.True(engine.Devices.Contains(d), "the typed-in device is listed");
        Assert.True(d.Sources.HasFlag(DiscoverySource.Manual), "it is marked as added by hand");
        Assert.True(d.FoundBy.Contains("Manual"), "Found by says so");
        Assert.True(changed.Count == 1, "the list is told about it");
        Assert.True(ReferenceEquals(engine.AddManual(IPAddress.Parse("10.20.30.40")), d), "adding it again gives the same device");
    }
}
