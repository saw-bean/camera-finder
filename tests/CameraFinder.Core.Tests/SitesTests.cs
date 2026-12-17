using System.Net;
using CameraFinder.Core.Data;
using CameraFinder.Core.Export;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

static partial class Tests
{
    // ---------- Sites, site files, service report, security check, camera passwords ----------

    public static void TestSitesAreStoredAndDevicesFiled()
    {
        string path = TempDb();
        using var store = new DeviceStore(path);
        var mall = store.SaveSite(new Site { Name = "Northgate Mall", Address = "1 Main St", Ranges = new() { "172.30.1.0/24" }, Gateway = "172.30.1.1" });
        Assert.True(mall.Id > 0 && mall.Ranges.Single() == "172.30.1.0/24", "site saved");
        var cam = new Device(IPAddress.Parse("172.30.1.129")) { Mac = "00:40:8c:00:01:29", Vendor = "Axis" };
        store.RecordScan(DateTime.Now, "Ethernet", new[] { Subnet.Parse("172.30.1.0/24") }, false, new[] { cam }, mall.Id);
        Assert.Equal(1, store.GetSite(mall.Id)!.DeviceCount, "the scan's devices are filed under the site");
        Assert.Equal(mall.Id, store.SiteDevices(mall.Id).Single().SiteId ?? 0, "device knows its site");

        // A scan without a site keeps the device where it is.
        store.RecordScan(DateTime.Now, "Ethernet", Array.Empty<Subnet>(), false, new[] { cam });
        Assert.Equal(1, store.GetSite(mall.Id)!.DeviceCount, "still filed under the site");

        bool threw = false;
        try { store.SaveSite(new Site { Name = "X", Ranges = new() { "not a range" } }); } catch (ArgumentException) { threw = true; }
        Assert.True(threw, "bad ranges refused");
        threw = false;
        try { store.SaveSite(new Site { Name = "  " }); } catch (ArgumentException) { threw = true; }
        Assert.True(threw, "a site needs a name");

        store.DeleteSite(mall.Id);
        Assert.True(store.Sites().Count == 0 && store.Devices(false).Single().SiteId == null, "deleting a site keeps its devices");
    }

    public static void TestSiteIsRecognizedFromTheNetwork()
    {
        var mall = new Site { Id = 1, Name = "Mall", Gateway = "192.168.1.1", GatewayMac = "00:11:22:33:44:55", Ranges = new() { "192.168.1.0/24" } };
        var clinic = new Site { Id = 2, Name = "Clinic", Gateway = "192.168.1.1", GatewayMac = "AA:BB:CC:DD:EE:FF", Ranges = new() { "192.168.1.0/24" } };
        var plaza = new Site { Id = 3, Name = "Plaza", Gateway = "10.8.0.1", Ranges = new() { "10.8.0.0/16" } };
        var sites = new[] { mall, clinic, plaza };
        var home = new[] { Subnet.Parse("192.168.1.0/24") };

        var m = SiteMatcher.Match(sites, new NetworkFingerprint(new[] { "192.168.1.1" }, "aa-bb-cc-dd-ee-ff", home));
        Assert.True(m?.Site.Name == "Clinic" && m.Score == 3, "the router's MAC tells two look-alike networks apart");
        Assert.True(SiteMatcher.Match(sites, new NetworkFingerprint(new[] { "192.168.1.1" }, null, home)) == null,
            "same gateway and range at two sites: no guess");
        var p = SiteMatcher.Match(sites, new NetworkFingerprint(new[] { "10.8.0.1" }, null, new[] { Subnet.Parse("10.8.4.0/24") }));
        Assert.True(p?.Site.Name == "Plaza" && p.Score == 2, "gateway and an overlapping range");
        Assert.True(SiteMatcher.Match(sites, new NetworkFingerprint(Array.Empty<string>(), null, new[] { Subnet.Parse("172.16.0.0/24") })) == null, "unknown network");

        var learned = SiteMatcher.Learn(plaza, new NetworkFingerprint(new[] { "10.8.0.1" }, "00:aa:00:bb:00:cc", new[] { Subnet.Parse("10.9.0.0/24") }));
        Assert.True(learned.GatewayMac == "00:AA:00:BB:00:CC" && learned.Ranges.Contains("10.9.0.0/24") && learned.Ranges.Count == 2, "a visit teaches the site");
    }

    public static void TestSiteFileIsEncryptedAndChecked()
    {
        var package = new SitePackage
        {
            Site = new Site { Name = "Riverside Clinic", Notes = "Key at front desk" },
            Devices = new() { new DeviceProfile { Ip = "10.1.1.20", Mac = "00:11:22:33:44:20", FriendlyName = "Lobby", Saved = true } },
            Logins = new() { new SavedLogin("mac:001122334420", "admin", "S3cret-pass") },
            SnmpCommunity = "clinic-ro",
        };
        string file = SiteFile.Write(package, "correct horse 42", iterations: 100_000);
        Assert.True(!file.Contains("Riverside") && !file.Contains("S3cret") && !file.Contains("clinic-ro"), "nothing readable without the password");
        var back = SiteFile.Read(file, "correct horse 42");
        Assert.True(back.Site.Name == "Riverside Clinic" && back.Logins.Single().Password == "S3cret-pass" && back.Devices.Single().FriendlyName == "Lobby"
                    && back.SnmpCommunity == "clinic-ro", "everything comes back");

        bool Refused(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
        Assert.True(Refused(() => SiteFile.Read(file, "wrong password")), "wrong password refused");
        string tampered = file.Replace("\"data\":\"", "\"data\":\"A");
        Assert.True(Refused(() => SiteFile.Read(tampered, "correct horse 42")), "a changed file is refused");
        Assert.True(Refused(() => SiteFile.Read("{}", "x")), "not a site file");
        Assert.True(Refused(() => SiteFile.Write(package, "short")), "too short a password");

        // Importing it: a site of the same name gets "(imported)".
        using var store = new DeviceStore(TempDb());
        store.SaveSite(new Site { Name = "Riverside Clinic" });
        var (site, skipped) = store.ImportSite(back.Site, back.Devices);
        Assert.True(site.Name == "Riverside Clinic (imported)" && site.DeviceCount == 1 && skipped.Count == 0, site.Name);
        Assert.True(store.Devices(true).Single().FriendlyName == "Lobby", "devices imported and saved");
    }

    public static void TestServiceReport()
    {
        var log = new[]
        {
            "[09:01:02] Scan started on Ethernet.",
            "[09:05:10] 10.0.5.21: change address to 10.0.5.101/24: Done. The camera now uses 10.0.5.101.",
            "[09:06:00] 10.0.5.22: set clock (NTP 10.0.5.2): Done.",
            "[09:07:00] 10.0.5.23: restart: The camera is restarting.",
            "[09:08:00] 10.0.5.24: Configure (Video): Saved.",
            "[09:09:00] 10.0.5.25: change password of \"admin\": Done.",
            "[09:10:00] 00:01:02:03:04:05 is now at 192.168.254.100: double-click it to open http://192.168.254.100/.",
            "[09:11:00] 10.0.5.21: found the video stream at rtsp://10.0.5.21/live (asked 3 address(es)).",
        };
        var changes = ServiceReport.Changes(log);
        Assert.Equal(6, changes.Count, "changes picked from the log: " + string.Join(" | ", changes));
        var input = new ReportInput
        {
            SiteName = "Northgate <Mall>", Technician = "Sabin", Notes = "Replaced patch cable on Gi1/0/14.",
            Devices = new[]
            {
                new ReportDevice("Front entrance", "10.0.5.101", "00:40:8C:00:00:21", "Camera", "Axis", "P3245", StatusLevel.Problem, "The link runs at 10 Mbit/s.", "Re-terminate the cable."),
                new ReportDevice("Lobby", "10.0.5.9", null, "Camera", "Hanwha", null, StatusLevel.Good, "Online, no problems.", null),
            },
            Changes = changes,
        };
        string html = ServiceReport.Html(input);
        Assert.True(html.Contains("Northgate &lt;Mall&gt;") && !html.Contains("<Mall>"), "text is escaped");
        Assert.True(html.Contains("Re-terminate the cable.") && html.Contains("Replaced patch cable") && html.Contains("10.0.5.101"), "content in the report");
        Assert.True(html.IndexOf("10.0.5.9<", StringComparison.Ordinal) < html.LastIndexOf("10.0.5.101<", StringComparison.Ordinal), "devices sorted by address");
        var audit = SecurityAudit.Run(new[] { new AuditInput("NVR", "10.0.5.2", DeviceCategory.Recorder, new[] { 23, 80 }, DiscoverySource.None, null) });
        string full = ServiceReport.Html(input with { Security = audit, Company = new ReportCompany("Acme <Security>", "1 Main St", "javascript:alert(1)"), PreparedFor = "R. Laine" });
        Assert.True(full.Contains("Telnet enabled") && full.Contains("Acme &lt;Security&gt;") && !full.Contains("javascript:") && full.Contains("R. Laine"), "security, company, prepared for");
        string lean = ServiceReport.Html(input with { Sections = new ReportSections { Inventory = false, SignOff = false } });
        Assert.True(!lean.Contains("10.0.5.9<") && !lean.Contains("Customer signature") && ServiceReport.Number(input).StartsWith("SR-"), "sections can be left out");
        string text = ServiceReport.Text(input);
        Assert.True(text.Contains("2 devices checked, 1 with a problem") && text.Contains("-> Re-terminate"), text);
    }

    public static void TestSecurityCheck()
    {
        var onvif = new OnvifReport { Answered = true, OpenWithoutLogin = true };
        var all = SecurityCheck.Run(new[] { 21, 23, 80, 554 }, DiscoverySource.Ssdp | DiscoverySource.Onvif, onvif);
        Assert.True(all.Select(f => f.Code).SequenceEqual(new[] { "telnet", "onvif-open", "ftp", "no-https", "upnp" }), string.Join(",", all.Select(f => f.Code)));
        var line = SecurityCheck.Line(all);
        Assert.True(line.Level == StatusLevel.Attention && line.Text.StartsWith("5 open doors"), line.Text);

        var clean = SecurityCheck.Run(new[] { 80, 443, 554 }, DiscoverySource.Onvif, new OnvifReport { Answered = true, OpenWithoutLogin = false });
        Assert.True(clean.Count == 0 && SecurityCheck.Line(clean).Level == StatusLevel.Good, "nothing open");
        var https = new OnvifReport { Answered = true };
        https.Protocols["HTTPS"] = (true, 443);
        Assert.True(SecurityCheck.Run(new[] { 80 }, DiscoverySource.None, https).Count == 0, "HTTPS turned on (ONVIF says so) counts");
    }

    public static void TestSecurityAudit()
    {
        var open = new OnvifReport { Answered = true, OpenWithoutLogin = true };
        var devices = new[]
        {
            new AuditInput("Lobby", "10.0.0.11", DeviceCategory.Camera, new[] { 80, 554 }, DiscoverySource.Onvif, open),
            new AuditInput("Door", "10.0.0.12", DeviceCategory.Camera, new[] { 80, 554 }, DiscoverySource.Onvif, null),
            new AuditInput("NVR", "10.0.0.20", DeviceCategory.Recorder, new[] { 21, 23, 80, 443 }, DiscoverySource.Ssdp, null),
        };
        var r = SecurityAudit.Run(devices);
        Assert.True(r.Findings.Select(f => f.Code).SequenceEqual(new[] { "onvif-open", "ftp", "telnet", "no-https", "upnp" }), string.Join(",", r.Findings.Select(f => f.Code)));
        var https = r.Findings.Single(f => f.Code == "no-https");
        Assert.True(https.Devices.Count == 2 && https.AffectedText == "Lobby +1 more" && https.AffectedDetail == "2 devices", https.AffectedText);
        Assert.True(r.OverallRisk == "High" && r.Count(AuditSeverity.High) == 2 && r.DevicesAudited == 3 && r.DevicesAskedOverOnvif == 1, r.OverallRisk);
        Assert.True(SecurityAudit.Csv(r).Split('\n').Length == 1 + 6 + 1, SecurityAudit.Csv(r));
        Assert.True(SecurityAudit.Run(new[] { new AuditInput("Cam", "10.0.0.5", DeviceCategory.Camera, new[] { 443 }, DiscoverySource.None, null) }).OverallRisk == "Low", "clean");
    }

    public static async Task TestOnvifChangePassword()
    {
        Assert.True(OnvifAdmin.PasswordProblem("admin", "admin123") != null && OnvifAdmin.PasswordProblem("admin", "short1") != null
                    && OnvifAdmin.PasswordProblem("admin", "onlyletters") != null && OnvifAdmin.PasswordProblem("admin", "Site-2026-cam") == null, "password rules");
        var login = new Credentials("admin", "old-pass-1");
        const string users = "<tds:GetUsersResponse><tds:User><tt:Username>admin</tt:Username><tt:UserLevel>Administrator</tt:UserLevel></tds:User>" +
                             "<tds:User><tt:Username>viewer</tt:Username><tt:UserLevel>User</tt:UserLevel></tds:User></tds:GetUsersResponse>";
        var (port, seen, stop) = FakeOnvif(req => req switch
        {
            _ when req.Contains("GetUsers") => users,
            _ when req.Contains("SetUser") => "<tds:SetUserResponse/>",
            _ => null,
        });
        try
        {
            var (list, problem) = await OnvifAdmin.GetUsersAsync(IPAddress.Loopback, port, login, null, CancellationToken.None);
            Assert.True(problem == null && list!.Count == 2 && list[1].Level == "User", problem ?? "");
            var r = await OnvifAdmin.SetPasswordAsync(IPAddress.Loopback, port, login, null, "viewer", "New<Pass>99", CancellationToken.None);
            Assert.True(r.Ok, r.Message);
            string set;
            lock (seen) set = seen.Single(x => x.Contains("SetUser"));
            Assert.True(set.Contains("<tt:Username>viewer</tt:Username>") && set.Contains("<tt:Password>New&lt;Pass&gt;99</tt:Password>")
                        && set.Contains("<tt:UserLevel>User</tt:UserLevel>"), "keeps the user's level, escapes the password");
            var none = await OnvifAdmin.SetPasswordAsync(IPAddress.Loopback, port, login, null, "ghost", "Another-pass-7", CancellationToken.None);
            Assert.True(!none.Ok && none.Message.Contains("no user"), none.Message);
        }
        finally { await stop(); }
    }
}

static partial class Tests
{
    public static void TestCameraAids()
    {
        const int w = 64, h = 48;
        var sharp = new byte[w * h];
        var flat = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                sharp[y * w + x] = (byte)(((x / 4) + (y / 4)) % 2 == 0 ? 20 : 230);
                flat[y * w + x] = (byte)(100 + x); // a smooth ramp: no edges
            }
        Assert.True(CameraFinder.Core.Health.CameraAids.Sharpness(sharp, w, h) > 10 * CameraFinder.Core.Health.CameraAids.Sharpness(flat, w, h) + 1, "edges are sharper than a ramp");
        Assert.True(CameraFinder.Core.Health.CameraAids.Sharpness(new byte[10], 2, 5) == 0, "too small");
        double ppm = CameraFinder.Core.Health.CameraAids.PixelsPerMetre(2688, 12, 90);
        Assert.True(Math.Abs(ppm - 112) < 0.5 && CameraFinder.Core.Health.CameraAids.Purpose(ppm) == "Observation", $"{ppm}");
        Assert.True(CameraFinder.Core.Health.CameraAids.Purpose(260) == "Identification" && CameraFinder.Core.Health.CameraAids.Purpose(130) == "Recognition", "purposes");
        double angle = CameraFinder.Core.Health.CameraAids.AngleFromLens(2.8, 5.37);
        Assert.True(angle > 87 && angle < 89, $"2.8 mm on 1/2.7\" is about 88°: {angle}");
        var args = CameraFinder.Core.Health.ClipRecorder.Arguments("rtsp://10.0.5.21/live", 999, "clip.mp4");
        Assert.True(args.Contains("copy") && args[args.IndexOf("-t") + 1] == "300" && args[^1] == "clip.mp4", string.Join(" ", args));
    }
}

static partial class Tests
{
    public static void TestVendorApiParsing()
    {
        const string hik = "<?xml version=\"1.0\"?><DeviceInfo version=\"2.0\" xmlns=\"http://www.hikvision.com/ver20/XMLSchema\">" +
            "<deviceName>Lobby</deviceName><model>DS-2CD2387G2-LU</model><serialNumber>DS-2CD2387G2-LU20230101AAWRJ12345678</serialNumber>" +
            "<macAddress>44:a6:42:9c:01:12</macAddress><firmwareVersion>V5.7.12</firmwareVersion><firmwareReleasedDate>build 230215</firmwareReleasedDate></DeviceInfo>";
        var h = CameraFinder.Core.Health.VendorApi.ParseHikvision(hik)!;
        Assert.True(h.Model == "DS-2CD2387G2-LU" && h.Firmware == "V5.7.12 build 230215" && h.Name == "Lobby" && h.Serial!.EndsWith("5678"), $"{h}");
        Assert.True(CameraFinder.Core.Health.VendorApi.ParseHikvision("<ResponseStatus/>") == null && CameraFinder.Core.Health.VendorApi.ParseHikvision("not xml") == null, "not device info");
        var d = CameraFinder.Core.Health.VendorApi.ParseDahua("deviceType=IPC-HFW5442E-ZE\r\nserialNumber=7J0A5B2PAZ91C3E\r\n", "version=2.840.0000000.12.R, Build Date 2022-03-10\r\n", null)!;
        Assert.True(d.Model == "IPC-HFW5442E-ZE" && d.Serial == "7J0A5B2PAZ91C3E" && d.Firmware!.StartsWith("2.840"), $"{d}");
        Assert.True(CameraFinder.Core.Health.VendorApi.IsHikvision("Hangzhou Hikvision Digital Technology") && CameraFinder.Core.Health.VendorApi.IsDahua("Zhejiang Dahua Technology")
                    && !CameraFinder.Core.Health.VendorApi.IsDahua("Axis"), "makers");
    }
}

static partial class Tests
{
    public static void TestLagCheck()
    {
        var cable = CameraFinder.Core.Health.LagCheck.Explain(new CameraFinder.Core.Health.LagInput
        {
            PingsSent = 150, PingsLost = 9, AvgMs = 3, MaxMs = 40, JitterMs = 4, PortNewErrors = 212, PortSpeedMbps = 100, PortDuplex = "full",
            Fps = 9, SetFps = 15, StreamLossPercent = 4, Kbps = 4000, SetKbps = 4096,
        });
        Assert.True(cable[0].Title == "Damaged cable or connector" && cable.Any(c => c.Title.StartsWith("Pings are lost")) && cable.Any(c => c.Title == "Fewer frames than set"), string.Join(" | ", cable.Select(c => c.Title)));
        Assert.True(CameraFinder.Core.Health.LagCheck.Verdict(cable).StartsWith("Most likely: damaged cable"), CameraFinder.Core.Health.LagCheck.Verdict(cable));

        var wifi = CameraFinder.Core.Health.LagCheck.Explain(new CameraFinder.Core.Health.LagInput { PingsSent = 150, PingsLost = 3, AvgMs = 30, MaxMs = 400, JitterMs = 45, LaptopWired = false });
        Assert.True(wifi.All(c => !c.Serious) && wifi.Any(c => c.Advice.Contains("Wi-Fi")), string.Join(" | ", wifi.Select(c => c.Title + ":" + c.Serious)));

        var slowCamera = CameraFinder.Core.Health.LagCheck.Explain(new CameraFinder.Core.Health.LagInput { PingsSent = 150, AvgMs = 1, MaxMs = 3, JitterMs = 0.5, Fps = 6, SetFps = 25, KeyframeSeconds = 8 });
        Assert.True(slowCamera[0].Title == "Fewer frames than set" && slowCamera[0].Advice.Contains("cannot keep up"), slowCamera[0].Advice);
        Assert.True(CameraFinder.Core.Health.LagCheck.Explain(new CameraFinder.Core.Health.LagInput { PingsSent = 150, AvgMs = 1, MaxMs = 2, JitterMs = 0.3, Fps = 15, SetFps = 15 }).Count == 0, "all fine");
        Assert.True(Math.Abs(CameraFinder.Core.Health.LagCheck.Jitter(new double[] { 1, 3, 1, 3 }) - 2) < 0.01, "jitter");

        var cams = Enumerable.Range(1, 20).Select(i => new CameraFinder.Core.Health.BandwidthCamera($"Cam {i}", $"10.0.5.{i}", 2688, 1520, 20, "H.264", 6144, null, i == 1 ? 10 : 2)).ToList();
        cams.Add(new CameraFinder.Core.Health.BandwidthCamera("Old", "10.0.5.99", null, null, null, null, null, null, null));
        var plan = CameraFinder.Core.Health.LagCheck.Plan(cams, laptopWired: false);
        Assert.True(Math.Abs(plan.TotalKbps - 20 * 6144) < 1 && plan.Unknown == 1, $"{plan.TotalKbps}");
        Assert.True(plan.Notes.Any(n => n.Contains("100 Mbit/s link")) && plan.Notes.Any(n => n.StartsWith("Cam 1:")) && plan.Notes.Any(n => n.Contains("Wi-Fi")) && plan.Notes.Any(n => n.Contains("did not say")),
            string.Join(" | ", plan.Notes));
    }
}
