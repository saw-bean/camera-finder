using System.Net;
using System.Net.Sockets;
using System.Text;
using CameraFinder.Core.Health;

static partial class Tests
{
    // ---------- Finding a camera's stream address when ONVIF gives none ----------

    sealed class FakeDescriber(Func<string, Credentials?, DescribeOutcome> answer) : IRtspDescriber
    {
        public readonly List<string> Asked = new();
        public Task<(DescribeOutcome, string)> DescribeAsync(string url, Credentials? login, IPAddress? source, CancellationToken ct)
        {
            Asked.Add(url);
            return Task.FromResult((answer(url, login), "fake"));
        }
    }

    public static void TestStreamCandidatesPutTheBrandFirst()
    {
        var hanwha = RtspPaths.Candidates("10.34.50.4", "Hanwha Vision", null);
        Assert.Equal("rtsp://10.34.50.4:554/profile2/media.smp", hanwha[0], "Hanwha's usual path first");
        Assert.True(hanwha.IndexOf("rtsp://10.34.50.4:554/profile1/media.smp") is > 0 and < 8, "other Hanwha profiles right after");
        Assert.True(hanwha.Contains("rtsp://10.34.50.4:554/Streaming/Channels/101"), "other brands' paths follow (a rebadged camera)");
        Assert.Equal(hanwha.Count, hanwha.Distinct().Count(), "no address asked twice");
        Assert.True(hanwha.Count <= RtspStreamFinder.MaxTries, "bounded list");
        var unknown = RtspPaths.Candidates("10.0.0.9", null, null, 8554);
        Assert.True(unknown[0].StartsWith("rtsp://10.0.0.9:8554/") && unknown.Count > 10, "unknown brand: every common path, on the camera's port");
        Assert.Equal("rtsp://1.2.3.4:554/Streaming/Channels/101", RtspPaths.Guess("1.2.3.4", "Hikvision", null));
        Assert.Equal(null, RtspPaths.Guess("1.2.3.4", "Acme", null));
    }

    public static async Task TestStreamFinderStepsThrough404s()
    {
        var cands = RtspPaths.Candidates("10.34.50.4", "Hanwha", null);
        var cam = new FakeDescriber((u, _) => u.EndsWith("/profile1/media.smp") ? DescribeOutcome.Video : DescribeOutcome.NotFound);
        var r = await new RtspStreamFinder(cam).FindAsync(cands, new Credentials("admin", "x"), null, null, CancellationToken.None);
        Assert.Equal("rtsp://10.34.50.4:554/profile1/media.smp", r.Url, "found after profile2 was 'Profile Not Found'");
        Assert.Equal(2, r.Tried, "stopped at the first that has video");

        var locked = new FakeDescriber((_, l) => DescribeOutcome.LoginNeeded);
        var noLogin = await new RtspStreamFinder(locked).FindAsync(cands, null, null, null, CancellationToken.None);
        Assert.True(noLogin.Url == null && noLogin.Stop == DescribeOutcome.LoginNeeded && locked.Asked.Count == 1, "no login: asks once, then stops for a login");
        var refused = new FakeDescriber((_, l) => DescribeOutcome.LoginNeeded);
        await new RtspStreamFinder(refused).FindAsync(cands, new Credentials("admin", "wrong"), null, null, CancellationToken.None);
        Assert.Equal(1, refused.Asked.Count, "a refused password is never repeated (no account lockout)");

        var off = new FakeDescriber((_, _) => DescribeOutcome.Unreachable);
        Assert.Equal(DescribeOutcome.Unreachable, (await new RtspStreamFinder(off).FindAsync(cands, null, null, null, CancellationToken.None)).Stop, "RTSP off: stop at once");
        var none = new FakeDescriber((_, _) => DescribeOutcome.NotFound);
        var miss = await new RtspStreamFinder(none).FindAsync(cands, null, null, null, CancellationToken.None);
        Assert.True(miss.Url == null && miss.Tried == cands.Count, "nothing found after asking every address");
    }

    /// <summary>A tiny RTSP server: 401 without a login, 404 for wrong paths, video SDP on the right one.</summary>
    static (TcpListener Listener, Task Server) FakeRtspCamera(string goodPath, string user, string pass, CancellationToken ct)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        string basic = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
        var server = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { return; }
                _ = Task.Run(async () =>
                {
                    using var _ = c;
                    var s = c.GetStream();
                    var buf = new byte[4096];
                    while (true)
                    {
                        int n;
                        try { n = await s.ReadAsync(buf, ct); } catch { return; }
                        if (n <= 0) return;
                        string req = Encoding.ASCII.GetString(buf, 0, n);
                        string cseq = req.Split("\r\n").FirstOrDefault(x => x.StartsWith("CSeq:"))?[5..].Trim() ?? "1";
                        string path = new Uri(req.Split(' ')[1]).PathAndQuery;
                        string reply;
                        if (!req.Contains(basic))
                            reply = $"RTSP/1.0 401 Unauthorized\r\nCSeq: {cseq}\r\nWWW-Authenticate: Basic realm=\"cam\"\r\n\r\n";
                        else if (path != goodPath)
                            reply = $"RTSP/1.0 404 Profile Not Found\r\nCSeq: {cseq}\r\n\r\n";
                        else
                        {
                            string sdp = "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=cam\r\nt=0 0\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\na=control:trackID=1\r\n";
                            reply = $"RTSP/1.0 200 OK\r\nCSeq: {cseq}\r\nContent-Type: application/sdp\r\nContent-Length: {sdp.Length}\r\n\r\n{sdp}";
                        }
                        await s.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
                    }
                });
            }
        });
        return (l, server);
    }

    public static async Task TestStreamFinderAgainstARealRtspServer()
    {
        using var cts = new CancellationTokenSource();
        var (l, _) = FakeRtspCamera("/profile1/media.smp", "admin", "pass", cts.Token);
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        try
        {
            var cands = RtspPaths.Candidates("127.0.0.1", "Hanwha", null, port);
            var finder = new RtspStreamFinder(new RtspDescriber());
            var found = await finder.FindAsync(cands, new Credentials("admin", "pass"), null, null, CancellationToken.None);
            Assert.Equal($"rtsp://127.0.0.1:{port}/profile1/media.smp", found.Url, "the camera's real stream address: " + found.Detail);

            var noLogin = await finder.FindAsync(cands, null, null, null, CancellationToken.None);
            Assert.True(noLogin.Stop == DescribeOutcome.LoginNeeded && noLogin.Tried == 1, "asks for a login instead of stepping on");

            var wrong = await finder.FindAsync(cands, new Credentials("admin", "nope"), null, null, CancellationToken.None);
            Assert.True(wrong.Stop == DescribeOutcome.LoginNeeded && wrong.Tried == 1, "wrong password: stop after one try");
        }
        finally { cts.Cancel(); l.Stop(); }

        var closed = await new RtspDescriber().DescribeAsync($"rtsp://127.0.0.1:{port}/x", null, null, CancellationToken.None);
        Assert.Equal(DescribeOutcome.Unreachable, closed.Item1, "nothing listening");
    }
}

static partial class Tests
{
    // ---------- Live view: JPEG pictures out of ffmpeg's pipe ----------

    public static void TestJpegSplitterCutsPicturesAcrossReads()
    {
        byte[] Pic(byte fill) => new byte[] { 0xFF, 0xD8, 0x01, fill, 0xFF, 0x00, fill, 0xFF, 0xD9 };
        var stream = Pic(1).Concat(Pic(2)).Concat(Pic(3)).ToArray();
        var s = new CameraFinder.Core.Health.JpegSplitter();
        var got = new List<byte[]>();
        // Feed it in awkward pieces, splitting markers in half.
        foreach (var chunk in stream.Chunk(4)) got.AddRange(s.Push(chunk));
        Assert.Equal(3, got.Count, "three pictures");
        Assert.True(got[1].SequenceEqual(Pic(2)), "second picture intact");
        // Junk before a picture is skipped.
        got = s.Push(new byte[] { 0x00, 0x12 }.Concat(Pic(9)).ToArray());
        Assert.Equal(1, got.Count, "after junk");
        Assert.Equal("The camera needs its login to show video.",
            CameraFinder.Core.Health.FfmpegLivePreview.Reason("[rtsp @ 0x1] method DESCRIBE failed: 401 Unauthorized", null), "401 in words");
        var args = CameraFinder.Core.Health.FfmpegLivePreview.Arguments("rtsp://10.0.0.5/live", 8, 960);
        Assert.True(args.Contains("image2pipe") && args.Contains("rtsp://10.0.0.5/live"), "ffmpeg arguments");
    }
}
