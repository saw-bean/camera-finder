using System.Net;
using System.Net.Sockets;
using System.Text;
using CameraFinder.Core.Health;

static partial class Tests
{
    // ---------- ONVIF changes: IP address, clock, recorder check (against a fake device on localhost) ----------

    private const string Env = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:tt=\"http://www.onvif.org/ver10/schema\" xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\" xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\" xmlns:tse=\"http://www.onvif.org/ver10/search/wsdl\"><s:Body>";
    private const string EnvEnd = "</s:Body></s:Envelope>";
    private const string Drop = "<<drop>>";

    /// <summary>A fake ONVIF device: <paramref name="answer"/> gets each request and returns the SOAP body (null = 400, Drop = hang up).</summary>
    private static (int Port, List<string> Seen, Func<Task> Stop) FakeOnvif(Func<string, string?> answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var seen = new List<string>();
        var server = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var c = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (c)
                        {
                            var s = c.GetStream();
                            string req = await ReadHttpRequest(s, cts.Token);
                            lock (seen) seen.Add(req);
                            string? body = req.Contains("GetSystemDateAndTime") && !req.Contains("SetSystemDateAndTime") ? NowReply() : answer(req);
                            if (body == Drop) return;
                            body = body == null ? "" : Env + body + EnvEnd;
                            string status = body.Length == 0 ? "400 Bad Request" : "200 OK";
                            string resp = $"HTTP/1.1 {status}\r\nContent-Type: application/soap+xml\r\nConnection: close\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
                            await s.WriteAsync(Encoding.UTF8.GetBytes(resp), cts.Token);
                        }
                    });
                }
            }
            catch (Exception) { }
        });
        return (port, seen, async () => { cts.Cancel(); listener.Stop(); try { await server; } catch { } });
    }

    private static string NowReply()
    {
        var t = DateTime.UtcNow;
        return "<tds:GetSystemDateAndTimeResponse><tds:SystemDateAndTime><tt:DateTimeType>Manual</tt:DateTimeType><tt:DaylightSavings>true</tt:DaylightSavings>" +
               $"<tt:UTCDateTime><tt:Time><tt:Hour>{t.Hour}</tt:Hour><tt:Minute>{t.Minute}</tt:Minute><tt:Second>{t.Second}</tt:Second></tt:Time>" +
               $"<tt:Date><tt:Year>{t.Year}</tt:Year><tt:Month>{t.Month}</tt:Month><tt:Day>{t.Day}</tt:Day></tt:Date></tt:UTCDateTime>" +
               "</tds:SystemDateAndTime></tds:GetSystemDateAndTimeResponse>";
    }

    private static string Inner(string full) => full.Replace(Env, "").Replace(EnvEnd, "")
        .Replace("<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:tt=\"http://www.onvif.org/ver10/schema\" xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\"><s:Body>", "");

    public static async Task TestOnvifSetAddressAndClock()
    {
        var login = new Credentials("admin", "secret");
        var (port, seen, stop) = FakeOnvif(req => req switch
        {
            _ when req.Contains("GetNetworkInterfaces") => Inner(NetworkInterfacesReply),
            _ when req.Contains("SetNetworkDefaultGateway") => "<tds:SetNetworkDefaultGatewayResponse/>",
            _ when req.Contains("SetNetworkInterfaces") => "<tds:SetNetworkInterfacesResponse><tds:RebootNeeded>true</tds:RebootNeeded></tds:SetNetworkInterfacesResponse>",
            _ when req.Contains("SystemReboot") => "<tds:SystemRebootResponse><tds:Message>Rebooting</tds:Message></tds:SystemRebootResponse>",
            _ when req.Contains("SetSystemDateAndTime") => "<tds:SetSystemDateAndTimeResponse/>",
            _ when req.Contains("SetNTP") => "<tds:SetNTPResponse/>",
            _ => null,
        });
        try
        {
            var change = new AddressChange(IPAddress.Parse("10.1.5.101"), 24, IPAddress.Parse("10.1.5.1"));
            var r = await OnvifAdmin.SetAddressAsync(IPAddress.Loopback, port, login, null, change, CancellationToken.None);
            Assert.True(r.Ok && r.RebootNeeded, r.Message);
            Assert.True(r.Message.Contains("10.1.5.101"), r.Message);
            string set, gw;
            lock (seen)
            {
                set = seen.Single(x => x.Contains("SetNetworkInterfaces"));
                gw = seen.Single(x => x.Contains("SetNetworkDefaultGateway"));
                Assert.True(seen.IndexOf(gw) < seen.IndexOf(set), "gateway set before the address moves");
                Assert.True(seen.Any(x => x.Contains("SystemReboot")), "restarted when it said so");
            }
            Assert.True(set.Contains("<tds:InterfaceToken>eth0</tds:InterfaceToken>") && set.Contains("<tt:Address>10.1.5.101</tt:Address>")
                        && set.Contains("<tt:PrefixLength>24</tt:PrefixLength>") && set.Contains("<tt:DHCP>false</tt:DHCP>"), set);
            Assert.True(gw.Contains("<tds:IPv4Address>10.1.5.1</tds:IPv4Address>"), gw);

            var clock = await OnvifAdmin.SetClockAsync(IPAddress.Loopback, port, login, null, ClockChange.ToLaptopTime(), CancellationToken.None);
            Assert.True(clock.Ok && clock.Message.Contains("matches this laptop"), clock.Message);
            string sdt;
            lock (seen) sdt = seen.Single(x => x.Contains("SetSystemDateAndTime"));
            Assert.True(sdt.Contains("<tds:DateTimeType>Manual</tds:DateTimeType>") && sdt.Contains($"<tt:Year>{DateTime.UtcNow.Year}</tt:Year>"), sdt);
            Assert.True(sdt.Contains("<tds:DaylightSavings>true</tds:DaylightSavings>"), "keeps the camera's daylight-saving setting");

            var reboot = await OnvifAdmin.RebootAsync(IPAddress.Loopback, port, login, null, CancellationToken.None);
            Assert.True(reboot.Ok && reboot.Message.Contains("restarting"), reboot.Message);

            var ntp = await OnvifAdmin.SetClockAsync(IPAddress.Loopback, port, login, null, ClockChange.FromServer("10.1.5.2"), CancellationToken.None);
            Assert.True(ntp.Ok, ntp.Message);
            lock (seen) Assert.True(seen.Any(x => x.Contains("<tt:IPv4Address>10.1.5.2</tt:IPv4Address>")), "NTP server sent");
        }
        finally { await stop(); }

        // A camera that moves at once (no reply) and one that refuses.
        var (port2, _, stop2) = FakeOnvif(req => req switch
        {
            _ when req.Contains("GetNetworkInterfaces") => Inner(NetworkInterfacesReply),
            _ when req.Contains("SetNetworkInterfaces") && req.Contains("10.1.5.102") => Drop,
            _ when req.Contains("SetNetworkInterfaces") => "<s:Fault><s:Code><s:Value>s:Sender</s:Value></s:Code><s:Reason><s:Text xml:lang=\"en\">Address in use</s:Text></s:Reason></s:Fault>",
            _ => "<x/>",
        });
        try
        {
            var moved = await OnvifAdmin.SetAddressAsync(IPAddress.Loopback, port2, login, null,
                new AddressChange(IPAddress.Parse("10.1.5.102"), 24, null), CancellationToken.None);
            Assert.True(moved.Ok && moved.Unconfirmed, moved.Message);
            var refused = await OnvifAdmin.SetAddressAsync(IPAddress.Loopback, port2, login, null,
                new AddressChange(IPAddress.Parse("10.1.5.103"), 24, null), CancellationToken.None);
            Assert.True(!refused.Ok && refused.Message.Contains("Address in use"), refused.Message);
        }
        finally { await stop2(); }
    }

    private sealed class UrlDescriber(Func<string, DescribeOutcome> f) : IRtspDescriber
    {
        public Task<(DescribeOutcome Outcome, string Detail)> DescribeAsync(string url, Credentials? login, IPAddress? source, CancellationToken ct) =>
            Task.FromResult((f(url), ""));
    }

    public static async Task TestRecorderCheck()
    {
        string Profile(string tok, string src, string name, int w) =>
            $"<trt:Profiles token=\"{tok}\"><tt:Name>{tok}</tt:Name><tt:VideoSourceConfiguration token=\"vsc{src}\"><tt:Name>{name}</tt:Name><tt:SourceToken>{src}</tt:SourceToken></tt:VideoSourceConfiguration>" +
            $"<tt:VideoEncoderConfiguration token=\"e{tok}\"><tt:Resolution><tt:Width>{w}</tt:Width><tt:Height>{w * 9 / 16}</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration></trt:Profiles>";
        string latest = DateTime.UtcNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        string old = DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        string Rec(string tok, string src, string? status, string last) =>
            $"<tt:RecordingInformation><tt:RecordingToken>{tok}</tt:RecordingToken><tt:Source><tt:SourceId>{src}</tt:SourceId><tt:Name>x</tt:Name></tt:Source>" +
            $"<tt:EarliestRecording>2026-01-01T00:00:00Z</tt:EarliestRecording><tt:LatestRecording>{last}</tt:LatestRecording>" +
            (status != null ? $"<tt:RecordingStatus>{status}</tt:RecordingStatus>" : "") + "</tt:RecordingInformation>";
        var (port, _, stop) = FakeOnvif(req => req switch
        {
            _ when req.Contains("GetServices") =>
                "<tds:GetServicesResponse><tds:Service><tds:Namespace>http://www.onvif.org/ver10/media/wsdl</tds:Namespace><tds:XAddr>http://10.9.9.9/onvif/media</tds:XAddr></tds:Service>" +
                "<tds:Service><tds:Namespace>http://www.onvif.org/ver10/search/wsdl</tds:Namespace><tds:XAddr>http://10.9.9.9/onvif/search</tds:XAddr></tds:Service></tds:GetServicesResponse>",
            _ when req.Contains("GetVideoSources") =>
                "<trt:GetVideoSourcesResponse><trt:VideoSources token=\"S1\"/><trt:VideoSources token=\"S2\"/><trt:VideoSources token=\"S3\"/></trt:GetVideoSourcesResponse>",
            _ when req.Contains("GetProfiles") => "<trt:GetProfilesResponse>" +
                Profile("p1main", "S1", "Lobby", 2560) + Profile("p1sub", "S1", "Lobby", 640) + Profile("p2", "S2", "Door", 1920) + Profile("p3", "S3", "Yard", 1920) +
                "</trt:GetProfilesResponse>",
            _ when req.Contains("GetStreamUri") =>
                $"<trt:GetStreamUriResponse><trt:MediaUri><tt:Uri>rtsp://10.9.9.9:554/{System.Text.RegularExpressions.Regex.Match(req, "<trt:ProfileToken>([^<]+)").Groups[1].Value}</tt:Uri></trt:MediaUri></trt:GetStreamUriResponse>",
            _ when req.Contains("FindRecordings") => "<tse:FindRecordingsResponse><tse:SearchToken>srch1</tse:SearchToken></tse:FindRecordingsResponse>",
            _ when req.Contains("GetRecordingSearchResults") =>
                "<tse:GetRecordingSearchResultsResponse><tse:ResultList><tt:SearchState>Completed</tt:SearchState>" +
                Rec("r1", "S1", "Recording", latest) + Rec("r2", "S2", "Stopped", old) + "</tse:ResultList></tse:GetRecordingSearchResultsResponse>",
            _ when req.Contains("EndSearch") => "<tse:EndSearchResponse/>",
            _ => null,
        });
        try
        {
            var asked = new List<string>();
            var report = await OnvifAdmin.CheckRecorderAsync(IPAddress.Loopback, port, new Credentials("admin", "pw"), null,
                new UrlDescriber(u => { lock (asked) asked.Add(u); return u.EndsWith("/p3") ? DescribeOutcome.NotFound : DescribeOutcome.Video; }),
                CancellationToken.None);
            Assert.Equal(3, report.Channels.Count, "three channels");
            Assert.Equal("Lobby", report.Channels[0].Name, "channel named");
            lock (asked) Assert.True(asked.Contains("rtsp://127.0.0.1:554/p1sub"), "smallest stream checked, at the recorder's own address: " + string.Join(", ", asked));
            Assert.Equal(true, report.Channels[0].Recording, "ch1 recording");
            Assert.Equal(false, report.Channels[1].Recording, "ch2 stopped two days ago");
            Assert.Equal(DescribeOutcome.NotFound, report.Channels[2].Video, "ch3 no camera");
            var (level, text, advice) = report.Summary();
            Assert.Equal(StatusLevel.Problem, level, "a camera that is not recorded is a problem");
            Assert.True(text.StartsWith("3 channels: 2 with a camera sending video, 1 recording.") && text.Contains("Not recording: 2 (Door)"), text);
            Assert.True(advice!.Contains("recording schedule"), advice);
        }
        finally { await stop(); }
    }
}

static partial class Tests
{
    public static void TestAddressPlan()
    {
        var taken = new[] { IPAddress.Parse("10.1.5.102"), IPAddress.Parse("10.1.5.104") };
        var plan = CameraFinder.Core.Net.AddressPlan.Sequential(IPAddress.Parse("10.1.5.101"), 24, 4, taken, IPAddress.Parse("10.1.5.103"));
        Assert.Equal("10.1.5.101,10.1.5.105,10.1.5.106,10.1.5.107", string.Join(",", plan), "skips used addresses and the gateway");
        var end = CameraFinder.Core.Net.AddressPlan.Sequential(IPAddress.Parse("10.1.5.253"), 24, 5, Array.Empty<IPAddress>());
        Assert.Equal("10.1.5.253,10.1.5.254", string.Join(",", end), "stops before the broadcast address");
        Assert.Equal(null, CameraFinder.Core.Net.AddressPlan.Problem(IPAddress.Parse("10.1.5.20"), 24, IPAddress.Parse("10.1.5.1")), "fine");
        Assert.True(CameraFinder.Core.Net.AddressPlan.Problem(IPAddress.Parse("10.1.5.20"), 24, IPAddress.Parse("10.1.6.1"))!.Contains("not in the same network"), "gateway elsewhere");
        Assert.True(CameraFinder.Core.Net.AddressPlan.Problem(IPAddress.Parse("10.1.5.255"), 24, null)!.Contains("network's own address"), "broadcast");
    }
}
