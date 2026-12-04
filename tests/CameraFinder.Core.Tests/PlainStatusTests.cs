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
