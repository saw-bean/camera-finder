using System.Net;
using CameraFinder.Core.Health;

static partial class Tests
{
    // ---------- Plain-language status ----------

    static HealthResult Result(PingSample ping, OnvifReport? onvif = null, params Finding[] findings)
    {
        var snap = new HealthSnapshot { Ip = IPAddress.Parse("10.0.0.5"), Ping = ping, Onvif = onvif, OpenPorts = new[] { 80, 554 } };
        return new HealthResult(snap, Array.Empty<HealthEvent>(), findings, "");
    }

    static PingSample Ping(int sent, int received, long ms = 2) => new(sent, received, Enumerable.Repeat(ms, received).ToList());

    public static void TestPlainStatusAllGood()
    {
        var onvif = new OnvifReport { Answered = true, LoginAccepted = true, CameraUtc = DateTime.UtcNow, LaptopUtc = DateTime.UtcNow };
        onvif.Profiles.Add(new OnvifProfile("p1", "Main", "H264", 1920, 1080, 30, 4096));
        var s = PlainStatus.Build(new PlainStatusInput
        {
            Result = Result(Ping(10, 10), onvif),
            LoginUser = "admin",
            Video = new VideoState { Phase = VideoPhase.Playing, Kbps = 4200, Fps = 30 },
        });
        Assert.Equal(StatusLevel.Good, s.Level, "all good");
        Assert.True(s.Headline.Contains("video is coming through"), s.Headline);
        Assert.True(s.Items.Any(x => x.Area == "Picture" && x.Text.StartsWith("Full HD (1920×1080), smooth")), "picture in words");
        Assert.True(s.Items.Any(x => x.Area == "Network use" && x.Text.Contains("4.2 Mbps")), "bandwidth in words");
        Assert.True(s.Items.Any(x => x.Area == "Login" && x.Text.Contains("admin")), "login named");
    }

    public static void TestPlainStatusPicksTheWorstAndSaysWhatToDo()
    {
        var onvif = new OnvifReport { Answered = true, LoginAccepted = true, CameraUtc = DateTime.UtcNow.AddHours(3), LaptopUtc = DateTime.UtcNow };
        var s = PlainStatus.Build(new PlainStatusInput
        {
            Result = Result(Ping(10, 10), onvif),
            Video = new VideoState { Phase = VideoPhase.NotFound },
        });
        Assert.Equal(StatusLevel.Problem, s.Level, "no video is a problem");
        Assert.True(s.Headline.Contains("video stream"), s.Headline);
        Assert.True(s.Advice != null && s.Advice.Contains("web page"), "says what to do");
        Assert.True(s.Items.Any(x => x.Area == "Clock" && x.Level == StatusLevel.Attention && x.Text.Contains("3 hours ahead")), "clock in words");
    }

    public static void TestPlainStatusOfflineAndChecking()
    {
        var off = PlainStatus.Build(new PlainStatusInput { Result = new HealthResult(
            new HealthSnapshot { Ip = IPAddress.Parse("10.0.0.5"), Ping = Ping(5, 0) }, Array.Empty<HealthEvent>(), Array.Empty<Finding>(), "") });
        Assert.Equal(StatusLevel.Problem, off.Level, "offline");
        Assert.True(off.Advice!.Contains("power"), "check power and cable");

        var checking = PlainStatus.Build(new PlainStatusInput { Checking = true, Progress = "Tracing the path…" });
        Assert.Equal(StatusLevel.Checking, checking.Level, "checking");
        Assert.Equal("Tracing the path…", checking.Advice, "shows what it is doing");

        var login = PlainStatus.Build(new PlainStatusInput
        {
            Result = Result(Ping(10, 10), new OnvifReport { Answered = true }),
            Video = new VideoState { Phase = VideoPhase.NeedsLogin },
        });
        Assert.Equal(StatusLevel.Attention, login.Level, "needs login");
        Assert.True(login.Advice!.Contains("Log in"), "points at the Log in button");

        var found = PlainStatus.Build(new PlainStatusInput
        {
            IsCamera = false,
            Result = Result(Ping(10, 10), null, new Finding("link-flap", Severity.Warning, "The network cable keeps dropping", "", new[] { "Replace the cable." })),
        });
        Assert.Equal("The network cable keeps dropping", found.Headline, "health-check findings show up");
        Assert.Equal("Replace the cable.", found.Advice, "with their advice");
        Assert.Equal("4K", PlainStatus.SizeName(3840, 2160), "4K");
        Assert.Equal("4 MP", PlainStatus.SizeName(2688, 1520), "4 MP");
    }
}

static partial class Tests
{
    public static void TestPlainStatusSaysWhatTheDeviceIs()
    {
        var finding = PlainStatus.Build(new PlainStatusInput { Scanning = true, IsCamera = false });
        Assert.Equal("Finding out what this device is…", finding.Headline, "unknown while scanning");

        var sw = PlainStatus.Build(new PlainStatusInput
        {
            IsCamera = false, Category = CameraFinder.Core.Model.DeviceCategory.Switch, Confidence = CameraFinder.Core.Model.Confidence.High,
            Vendor = "Cisco", Evidence = new[] { "Answers SNMP as a switch" },
            Result = Result(Ping(10, 10)),
        });
        Assert.Equal("A network switch (Cisco). Answers SNMP as a switch.", sw.Items[0].Text, "switch named with the reason");
        Assert.True(sw.Headline.StartsWith("The switch is online"), sw.Headline);
        Assert.True(!sw.Items.Any(x => x.Area is "Video" or "Login"), "no camera lines for a switch");

        var maybe = PlainStatus.Build(new PlainStatusInput
        {
            IsCamera = false, Category = CameraFinder.Core.Model.DeviceCategory.Computer, Confidence = CameraFinder.Core.Model.Confidence.Low,
            Result = Result(Ping(10, 10)),
        });
        Assert.True(maybe.Items[0].Text.StartsWith("Probably a computer"), maybe.Items[0].Text);

        var onvif = new OnvifReport { Answered = true };
        var cam = PlainStatus.Build(new PlainStatusInput
        {
            Category = CameraFinder.Core.Model.DeviceCategory.Camera, Confidence = CameraFinder.Core.Model.Confidence.Low, Vendor = "Dahua",
            Result = Result(Ping(10, 10), onvif),
        });
        Assert.True(cam.Items[0].Text.Contains("Confirmed") && cam.Items[0].Level == StatusLevel.Good, cam.Items[0].Text);
    }
}

static partial class Tests
{
    public static void TestPlainStatusForTheDeviceList()
    {
        var onvif = new OnvifReport { Answered = true, LoginAccepted = true, CameraUtc = DateTime.UtcNow.AddHours(-3), LaptopUtc = DateTime.UtcNow };
        var s = PlainStatus.Build(new PlainStatusInput
        {
            Category = CameraFinder.Core.Model.DeviceCategory.Camera, Confidence = CameraFinder.Core.Model.Confidence.High,
            Result = Result(Ping(8, 8), onvif), LoginUser = "admin",
            Video = new VideoState { Phase = VideoPhase.Skipped },
        });
        Assert.True(!s.Items.Any(x => x.Area == "Video"), "no video line when video is not checked");
        Assert.Equal("! The camera's clock is 3 hours behind", PlainStatus.Short(s), "short status");
        var ok = PlainStatus.Build(new PlainStatusInput
        {
            Category = CameraFinder.Core.Model.DeviceCategory.Switch, Confidence = CameraFinder.Core.Model.Confidence.High, IsCamera = false,
            Result = Result(Ping(8, 8)), Video = new VideoState { Phase = VideoPhase.Skipped },
        });
        Assert.Equal("✓ Online, no problems found", PlainStatus.Short(ok), "ok status");
    }
}
