using System.Globalization;
using System.Net;
using System.Xml.Linq;

namespace CameraFinder.Core.Health;

/// <summary>New network settings for a camera: a fixed address (with mask and gateway), or DHCP.</summary>
public sealed record AddressChange(IPAddress? Address, int PrefixLength, IPAddress? Gateway, bool Dhcp = false)
{
    public static AddressChange UseDhcp() => new(null, 0, null, Dhcp: true);
}

/// <summary>How to set a camera's clock: to the laptop's time now, or to follow a time server (NTP).</summary>
public sealed record ClockChange(string? NtpServer)
{
    public static ClockChange ToLaptopTime() => new((string?)null);
    public static ClockChange FromServer(string server) => new(server);
}

/// <param name="Ok">The camera accepted the change.</param>
/// <param name="Message">What happened, in plain words.</param>
/// <param name="Unconfirmed">The camera did not answer after the change (often because it moved to the new address straight away).</param>
public sealed record OnvifChangeResult(bool Ok, string Message, bool RebootNeeded = false, bool Unconfirmed = false, TimeSpan? ClockOffsetAfter = null);

/// <summary>One recorder channel: the camera behind it (does video come through) and whether it is recorded.</summary>
public sealed class RecorderChannel
{
    public int Number { get; init; }
    public string Name { get; set; } = "";
    public string SourceToken { get; init; } = "";
    public string? ProfileToken { get; set; }
    public string? StreamUrl { get; set; }
    /// <summary>Video from the camera on this channel: Video = a camera is connected and sending.</summary>
    public DescribeOutcome? Video { get; set; }
    public string? VideoDetail { get; set; }
    /// <summary>ONVIF recording status: Recording, Stopped, Initiated…</summary>
    public string? RecordingStatus { get; set; }
    public DateTime? LatestRecordingUtc { get; set; }
    public DateTime? EarliestRecordingUtc { get; set; }
    /// <summary>Recording now (status says so, or something was recorded in the last few minutes); null = not known.</summary>
    public bool? Recording { get; set; }
}

public sealed class RecorderReport
{
    public bool Answered { get; set; }
    public bool? LoginAccepted { get; set; }
    public List<RecorderChannel> Channels { get; } = new();
    /// <summary>The recorder shares its recordings over ONVIF (Profile G search).</summary>
    public bool SearchSupported { get; set; }
    public string? Problem { get; set; }

    /// <summary>"16 channels: 14 with video, 13 recording." and the channels that need a look.</summary>
    public (StatusLevel Level, string Text, string? Advice) Summary()
    {
        if (!Answered) return (StatusLevel.Problem, "The recorder does not answer over ONVIF.", "Turn ONVIF on in the recorder's network settings, or check it in its own web page.");
        if (LoginAccepted == false) return (StatusLevel.Attention, "The recorder needs its login to show its channels.", "Press \"Log in\" and enter the recorder's user name and password.");
        if (Channels.Count == 0) return (StatusLevel.Info, Problem ?? "The recorder did not list any channels over ONVIF.", "Check the channels in its own web page.");
        int video = Channels.Count(c => c.Video == DescribeOutcome.Video);
        int noVideo = Channels.Count(c => c.Video is DescribeOutcome.NoVideo or DescribeOutcome.NotFound or DescribeOutcome.Unreachable);
        int rec = Channels.Count(c => c.Recording == true);
        var notRecording = Channels.Where(c => c.Video == DescribeOutcome.Video && c.Recording == false).ToList();
        string text = $"{Channels.Count} channel{(Channels.Count == 1 ? "" : "s")}: {video} with a camera sending video";
        if (SearchSupported) text += $", {rec} recording";
        text += ".";
        if (notRecording.Count > 0)
            return (StatusLevel.Problem, text + $" Not recording: {Names(notRecording)}.",
                "Check the recording schedule for these channels in the recorder (and that its disk is working).");
        if (noVideo > 0 && video > 0)
            return (StatusLevel.Attention, text + $" No video: {Names(Channels.Where(c => c.Video is DescribeOutcome.NoVideo or DescribeOutcome.NotFound or DescribeOutcome.Unreachable))}.",
                "These channels may have no camera, or their camera is offline. Check the camera and its cable.");
        if (!SearchSupported)
            return (StatusLevel.Info, text + " Whether it records is not shared over ONVIF.", "Check recording in the recorder's own web page or software.");
        return (StatusLevel.Good, text, null);
    }

    private static string Names(IEnumerable<RecorderChannel> cs)
    {
        var list = cs.Select(c => c.Name.Length > 0 && c.Name != c.Number.ToString(CultureInfo.InvariantCulture) ? $"{c.Number} ({c.Name})" : c.Number.ToString(CultureInfo.InvariantCulture)).ToList();
        return list.Count <= 6 ? string.Join(", ", list) : string.Join(", ", list.Take(6)) + $" and {list.Count - 6} more";
    }
}

/// <summary>
/// Changes on a camera over ONVIF: its IP address, its clock, and (for recorders) a check of every channel and its
/// recording. Uses the same login and clock-corrected WS-Security as <see cref="OnvifClient"/>.
/// </summary>
public static partial class OnvifAdmin
{
    private const string Tds = "http://www.onvif.org/ver10/device/wsdl";
    private const string Tt = "http://www.onvif.org/ver10/schema";

    private sealed class Session : IDisposable
    {
        public required HttpClient Http { get; init; }
        public required string Url { get; init; }
        public required Credentials? Login { get; init; }
        public TimeSpan Clock { get; set; }
        public XDocument? Time { get; set; }
        public void Dispose() => Http.Dispose();
        public Task<OnvifClient.SoapResult> Call(string url, string body, CancellationToken ct) => OnvifClient.CallAsync(Http, url, body, Login, Clock, ct);
        public Task<OnvifClient.SoapResult> Call(string body, CancellationToken ct) => Call(Url, body, ct);
    }

    private static async Task<Session?> OpenAsync(IPAddress camera, int port, Credentials? login, IPAddress? source, CancellationToken ct)
    {
        string url = $"http://{(port == 80 ? camera.ToString() : $"{camera}:{port}")}/onvif/device_service";
        var s = new Session { Http = OnvifClient.CreateHttp(login, source), Url = url, Login = login };
        var time = await s.Call(OnvifClient.Device("GetSystemDateAndTime"), ct);
        if (!time.IsOnvif) { s.Dispose(); return null; }
        if (time.Doc != null)
        {
            s.Time = time.Doc;
            var r = new OnvifReport();
            OnvifClient.ReadTime(time.Doc, r);
            if (r.ClockOffset is { } off) s.Clock = off;
        }
        return s;
    }

    private static string Refused(OnvifClient.SoapResult r, string what) =>
        r.AuthFailed ? $"The camera refused to {what}: the login is wrong, or it is not an administrator login."
        : r.Fault != null ? $"The camera refused to {what}: {r.Fault}."
        : $"The camera did not {what}.";

    // ---------- IP address ----------

    public static async Task<OnvifChangeResult> SetAddressAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        AddressChange change, CancellationToken ct)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return new(false, "The camera does not answer over ONVIF.");
        var nics = await s.Call(OnvifClient.Device("GetNetworkInterfaces"), ct);
        if (nics.Doc == null) return new(false, Refused(nics, "share its network settings"));
        string? token = InterfaceToken(nics.Doc, camera);
        if (token == null) return new(false, "The camera did not name its network interface.");

        // The gateway first, while the camera still answers on its old address.
        if (!change.Dhcp && change.Gateway != null)
        {
            var gw = await s.Call(SetGatewayBody(change.Gateway), ct);
            if (gw.Doc == null) return new(false, Refused(gw, "change its gateway"));
        }
        var set = await s.Call(SetInterfaceBody(token, change), ct);
        if (set.NoReply)
            return new(true, change.Dhcp
                ? "Sent. The camera stopped answering on its old address, which usually means it switched to DHCP."
                : $"Sent. The camera stopped answering on its old address, which usually means it moved to {change.Address}.", Unconfirmed: true);
        if (set.Doc == null) return new(false, Refused(set, "change its address"));
        bool reboot = RebootNeeded(set.Doc);
        if (reboot)
        {
            await s.Call(OnvifClient.Device("SystemReboot"), ct);
            return new(true, change.Dhcp ? "Done. The camera is restarting to use DHCP (about a minute)."
                : $"Done. The camera is restarting with address {change.Address} (about a minute).", RebootNeeded: true);
        }
        return new(true, change.Dhcp ? "Done. The camera now gets its address from DHCP." : $"Done. The camera now uses {change.Address}.");
    }

    public static string? InterfaceToken(XDocument doc, IPAddress camera)
    {
        var nics = doc.Descendants().Where(e => e.Name.LocalName == "NetworkInterfaces").ToList();
        string? Tok(XElement e) => e.Attribute("token")?.Value;
        var parsed = nics.Select(n => (Token: Tok(n), Net: OnvifClient.ReadNetworkInterfaces(new XDocument(new XElement("r", n)), camera))).ToList();
        return parsed.FirstOrDefault(p => camera.Equals(p.Net?.Address)).Token ?? parsed.FirstOrDefault(p => p.Token != null).Token;
    }

    public static string SetInterfaceBody(string token, AddressChange c)
    {
        string v4 = c.Dhcp
            ? "<tt:Enabled>true</tt:Enabled><tt:DHCP>true</tt:DHCP>"
            : "<tt:Enabled>true</tt:Enabled>" +
              $"<tt:Manual><tt:Address>{c.Address}</tt:Address><tt:PrefixLength>{c.PrefixLength}</tt:PrefixLength></tt:Manual>" +
              "<tt:DHCP>false</tt:DHCP>";
        return $"<tds:SetNetworkInterfaces xmlns:tds=\"{Tds}\" xmlns:tt=\"{Tt}\">" +
               $"<tds:InterfaceToken>{OnvifClient.SecurityElement(token)}</tds:InterfaceToken>" +
               $"<tds:NetworkInterface><tt:Enabled>true</tt:Enabled><tt:IPv4>{v4}</tt:IPv4></tds:NetworkInterface>" +
               "</tds:SetNetworkInterfaces>";
    }

    public static string SetGatewayBody(IPAddress gateway) =>
        $"<tds:SetNetworkDefaultGateway xmlns:tds=\"{Tds}\"><tds:IPv4Address>{gateway}</tds:IPv4Address></tds:SetNetworkDefaultGateway>";

    public static bool RebootNeeded(XDocument doc) =>
        OnvifClient.Bool(doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "RebootNeeded")) == true;

    // ---------- Restart ----------

    /// <summary>Restarts the camera (ONVIF SystemReboot). It is gone for about a minute.</summary>
    public static async Task<OnvifChangeResult> RebootAsync(IPAddress camera, int port, Credentials? login, IPAddress? source, CancellationToken ct)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return new(false, "The camera does not answer over ONVIF.");
        var r = await s.Call(OnvifClient.Device("SystemReboot"), ct);
        if (r.NoReply) return new(true, "Sent. The camera stopped answering, which usually means it is restarting.", Unconfirmed: true);
        if (r.Doc == null) return new(false, Refused(r, "restart"));
        return new(true, "The camera is restarting. It will be back in about a minute.", RebootNeeded: true);
    }

    // ---------- Clock ----------

    public static async Task<OnvifChangeResult> SetClockAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        ClockChange change, CancellationToken ct)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return new(false, "The camera does not answer over ONVIF.");
        bool dst = OnvifClient.Bool(s.Time?.Descendants().FirstOrDefault(e => e.Name.LocalName == "DaylightSavings")) == true;
        if (change.NtpServer is { } server)
        {
            var ntp = await s.Call(SetNtpBody(server), ct);
            if (ntp.Doc == null) return new(false, Refused(ntp, "use that time server"));
            var mode = await s.Call(SetDateTimeBody(null, dst), ct);
            if (mode.Doc == null) return new(false, Refused(mode, "switch to the time server"));
        }
        else
        {
            var set = await s.Call(SetDateTimeBody(DateTime.UtcNow, dst), ct);
            if (set.Doc == null) return new(false, Refused(set, "set its clock"));
        }
        // Read it back.
        await Task.Delay(change.NtpServer != null ? 3000 : 300, ct);
        var after = await s.Call(OnvifClient.Device("GetSystemDateAndTime"), ct);
        var r = new OnvifReport();
        if (after.Doc != null) OnvifClient.ReadTime(after.Doc, r);
        var off = r.ClockOffset;
        string msg = change.NtpServer is { } srv
            ? off is { } o && Math.Abs(o.TotalSeconds) < 60
                ? $"Done. The camera now gets its time from {srv}, and its clock is right."
                : $"Done. The camera now gets its time from {srv}. It may take a few minutes to catch up; check it can reach that server."
            : off is { } o2 && Math.Abs(o2.TotalSeconds) < 30
                ? "Done. The camera's clock now matches this laptop."
                : "Sent. The camera did not confirm its new time yet.";
        return new(true, msg, ClockOffsetAfter: off);
    }

    /// <param name="utc">The time to set, or null to switch the camera to NTP.</param>
    /// <param name="timeZone">POSIX time zone ("EST5EDT,M3.2.0,M11.1.0"), or null to leave the camera's as it is.</param>
    public static string SetDateTimeBody(DateTime? utc, bool daylightSavings, string? timeZone = null)
    {
        string body = $"<tds:SetSystemDateAndTime xmlns:tds=\"{Tds}\" xmlns:tt=\"{Tt}\">" +
                      $"<tds:DateTimeType>{(utc == null ? "NTP" : "Manual")}</tds:DateTimeType>" +
                      $"<tds:DaylightSavings>{(daylightSavings ? "true" : "false")}</tds:DaylightSavings>";
        if (!string.IsNullOrWhiteSpace(timeZone))
            body += $"<tds:TimeZone><tt:TZ>{OnvifClient.SecurityElement(timeZone.Trim())}</tt:TZ></tds:TimeZone>";
        if (utc is { } t)
            body += "<tds:UTCDateTime>" +
                    $"<tt:Time><tt:Hour>{t.Hour}</tt:Hour><tt:Minute>{t.Minute}</tt:Minute><tt:Second>{t.Second}</tt:Second></tt:Time>" +
                    $"<tt:Date><tt:Year>{t.Year}</tt:Year><tt:Month>{t.Month}</tt:Month><tt:Day>{t.Day}</tt:Day></tt:Date>" +
                    "</tds:UTCDateTime>";
        return body + "</tds:SetSystemDateAndTime>";
    }

    public static string SetNtpBody(string server)
    {
        bool ip = IPAddress.TryParse(server, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
        string entry = ip ? $"<tt:Type>IPv4</tt:Type><tt:IPv4Address>{a}</tt:IPv4Address>"
                          : $"<tt:Type>DNS</tt:Type><tt:DNSname>{OnvifClient.SecurityElement(server)}</tt:DNSname>";
        return $"<tds:SetNTP xmlns:tds=\"{Tds}\" xmlns:tt=\"{Tt}\"><tds:FromDHCP>false</tds:FromDHCP><tds:NTPManual>{entry}</tds:NTPManual></tds:SetNTP>";
    }

    // ---------- Recorder ----------

    /// <param name="describer">Checks each channel's stream for video (RTSP DESCRIBE).</param>
    public static async Task<RecorderReport> CheckRecorderAsync(IPAddress recorder, int port, Credentials? login, IPAddress? source,
        IRtspDescriber describer, CancellationToken ct, int maxChannels = 64)
    {
        var report = new RecorderReport();
        using var s = await OpenAsync(recorder, port, login, source, ct);
        if (s == null) return report;
        report.Answered = true;

        // Where its services are.
        var svc = await s.Call($"<tds:GetServices xmlns:tds=\"{Tds}\"><tds:IncludeCapability>false</tds:IncludeCapability></tds:GetServices>", ct);
        if (svc.AuthFailed) { report.LoginAccepted = false; return report; }
        var addrs = svc.Doc != null ? ServiceAddresses(svc.Doc) : new Dictionary<string, string>();
        if (!addrs.ContainsKey("media"))
        {
            var caps = await s.Call($"<tds:GetCapabilities xmlns:tds=\"{Tds}\"><tds:Category>All</tds:Category></tds:GetCapabilities>", ct);
            if (caps.AuthFailed) { report.LoginAccepted = false; return report; }
            if (caps.Doc != null) foreach (var (k, v) in CapabilityAddresses(caps.Doc)) addrs.TryAdd(k, v);
        }
        if (login is { IsEmpty: false }) report.LoginAccepted = true;
        string Fix(string url) => Repoint(url, recorder, port);
        if (!addrs.TryGetValue("media", out var media)) { report.Problem = "The recorder did not say where its video service is."; return report; }
        media = Fix(media);

        // Channels = video sources; each gets the profile with the smallest picture for the video check.
        var sources = await s.Call(media, "<trt:GetVideoSources xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\"/>", ct);
        if (sources.AuthFailed) { report.LoginAccepted = false; return report; }
        var tokens = sources.Doc == null ? new List<string>() : VideoSourceTokens(sources.Doc).ToList();
        var profiles = await s.Call(media, "<trt:GetProfiles xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\"/>", ct);
        var ps = profiles.Doc == null ? new List<ProfileSource>() : ProfileSources(profiles.Doc).ToList();
        if (tokens.Count == 0) tokens = ps.Select(p => p.SourceToken).Where(t => t.Length > 0).Distinct().ToList();
        int n = 0;
        foreach (var t in tokens.Take(maxChannels))
        {
            var mine = ps.Where(p => p.SourceToken == t).ToList();
            var pick = mine.OrderBy(p => (p.Width ?? int.MaxValue) * (long)(p.Height ?? 1)).FirstOrDefault();
            report.Channels.Add(new RecorderChannel
            {
                Number = ++n, SourceToken = t, ProfileToken = pick?.Token,
                Name = mine.Select(p => p.SourceName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? n.ToString(CultureInfo.InvariantCulture),
            });
        }
        if (report.Channels.Count == 0) { report.Problem = "The recorder did not list any channels over ONVIF."; return report; }

        // Stream addresses, then a video check per channel (a few at a time).
        foreach (var c in report.Channels.Where(c => c.ProfileToken != null))
        {
            var uri = await s.Call(media,
                "<trt:GetStreamUri xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\" xmlns:tt=\"http://www.onvif.org/ver10/schema\">" +
                "<trt:StreamSetup><tt:Stream>RTP-Unicast</tt:Stream><tt:Transport><tt:Protocol>RTSP</tt:Protocol></tt:Transport></trt:StreamSetup>" +
                $"<trt:ProfileToken>{OnvifClient.SecurityElement(c.ProfileToken!)}</trt:ProfileToken></trt:GetStreamUri>", ct);
            if (uri.Doc != null && OnvifClient.Text(uri.Doc, "Uri") is { } u) c.StreamUrl = HealthCheck.Repoint(u, recorder);
        }
        using (var gate = new SemaphoreSlim(4))
            await Task.WhenAll(report.Channels.Where(c => c.StreamUrl != null).Select(async c =>
            {
                await gate.WaitAsync(ct);
                try { (c.Video, c.VideoDetail) = await describer.DescribeAsync(c.StreamUrl!, login, source, ct); }
                finally { gate.Release(); }
            }));

        // Recordings (ONVIF Profile G search).
        if (addrs.TryGetValue("search", out var search))
        {
            search = Fix(search);
            var find = await s.Call(search,
                "<tse:FindRecordings xmlns:tse=\"http://www.onvif.org/ver10/search/wsdl\"><tse:Scope/><tse:KeepAliveTime>PT20S</tse:KeepAliveTime></tse:FindRecordings>", ct);
            string? searchToken = find.Doc == null ? null : OnvifClient.Text(find.Doc, "SearchToken");
            if (searchToken != null)
            {
                var recs = new List<RecordingInfo>();
                for (int i = 0; i < 6; i++)
                {
                    var res = await s.Call(search,
                        "<tse:GetRecordingSearchResults xmlns:tse=\"http://www.onvif.org/ver10/search/wsdl\">" +
                        $"<tse:SearchToken>{OnvifClient.SecurityElement(searchToken)}</tse:SearchToken><tse:MaxResults>256</tse:MaxResults><tse:WaitTime>PT3S</tse:WaitTime>" +
                        "</tse:GetRecordingSearchResults>", ct);
                    if (res.Doc == null) break;
                    recs.AddRange(Recordings(res.Doc));
                    if (OnvifClient.Text(res.Doc, "SearchState") is not ("Searching" or "Queued")) break;
                }
                await s.Call(search, $"<tse:EndSearch xmlns:tse=\"http://www.onvif.org/ver10/search/wsdl\"><tse:SearchToken>{OnvifClient.SecurityElement(searchToken)}</tse:SearchToken></tse:EndSearch>", ct);
                report.SearchSupported = true;
                Match(report.Channels, recs, DateTime.UtcNow + s.Clock);
            }
        }
        return report;
    }

    public sealed record ProfileSource(string Token, string SourceToken, string? SourceName, int? Width, int? Height);
    public sealed record RecordingInfo(string Token, string? SourceId, string? SourceName, DateTime? Earliest, DateTime? Latest, string? Status);

    public static Dictionary<string, string> ServiceAddresses(XDocument doc)
    {
        var map = new Dictionary<string, string>();
        foreach (var svc in doc.Descendants().Where(e => e.Name.LocalName == "Service"))
        {
            string ns = OnvifClient.Child(svc, "Namespace")?.Value.Trim() ?? "";
            string? x = OnvifClient.Child(svc, "XAddr")?.Value.Trim();
            if (string.IsNullOrEmpty(x)) continue;
            string? key = ns switch
            {
                "http://www.onvif.org/ver10/media/wsdl" => "media",
                "http://www.onvif.org/ver10/search/wsdl" => "search",
                "http://www.onvif.org/ver10/recording/wsdl" => "recording",
                "http://www.onvif.org/ver20/imaging/wsdl" => "imaging",
                _ => null,
            };
            if (key != null) map.TryAdd(key, x);
        }
        return map;
    }

    public static Dictionary<string, string> CapabilityAddresses(XDocument doc)
    {
        var map = new Dictionary<string, string>();
        foreach (var (key, local) in new[] { ("media", "Media"), ("search", "Search"), ("recording", "Recording"), ("imaging", "Imaging") })
        {
            var x = doc.Descendants().Where(e => e.Name.LocalName == local)
                .Select(e => OnvifClient.Child(e, "XAddr")?.Value.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));
            if (x != null) map[key] = x;
        }
        return map;
    }

    public static IEnumerable<string> VideoSourceTokens(XDocument doc) =>
        doc.Descendants().Where(e => e.Name.LocalName == "VideoSources").Select(e => e.Attribute("token")?.Value).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!);

    public static IEnumerable<ProfileSource> ProfileSources(XDocument doc)
    {
        foreach (var p in doc.Descendants().Where(e => e.Name.LocalName == "Profiles"))
        {
            string? token = p.Attribute("token")?.Value;
            var vsc = OnvifClient.Child(p, "VideoSourceConfiguration");
            string? source = OnvifClient.Child(vsc, "SourceToken")?.Value.Trim();
            if (token == null || source == null) continue;
            var res = OnvifClient.Child(OnvifClient.Child(p, "VideoEncoderConfiguration"), "Resolution");
            int? Num(string l) => int.TryParse(OnvifClient.Child(res, l)?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
            yield return new ProfileSource(token, source, OnvifClient.Child(vsc, "Name")?.Value.Trim(), Num("Width"), Num("Height"));
        }
    }

    public static IEnumerable<RecordingInfo> Recordings(XDocument doc)
    {
        foreach (var r in doc.Descendants().Where(e => e.Name.LocalName == "RecordingInformation"))
        {
            var src = OnvifClient.Child(r, "Source");
            DateTime? T(string l) => DateTime.TryParse(OnvifClient.Child(r, l)?.Value.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var v) ? v : null;
            yield return new RecordingInfo(
                OnvifClient.Child(r, "RecordingToken")?.Value.Trim() ?? "",
                OnvifClient.Child(src, "SourceId")?.Value.Trim(),
                OnvifClient.Child(src, "Name")?.Value.Trim(),
                T("EarliestRecording"), T("LatestRecording"),
                OnvifClient.Child(r, "RecordingStatus")?.Value.Trim());
        }
    }

    /// <summary>Pairs recordings with channels: by source token, then by name, then by order when the counts match.</summary>
    public static void Match(List<RecorderChannel> channels, List<RecordingInfo> recs, DateTime recorderNowUtc)
    {
        var left = new List<RecordingInfo>(recs);
        var pairs = new Dictionary<RecorderChannel, RecordingInfo>();
        foreach (var c in channels)
        {
            var r = left.FirstOrDefault(x => x.SourceId != null && (x.SourceId == c.SourceToken || x.SourceId.EndsWith("/" + c.SourceToken, StringComparison.Ordinal)))
                 ?? left.FirstOrDefault(x => !string.IsNullOrEmpty(x.SourceName) && string.Equals(x.SourceName, c.Name, StringComparison.OrdinalIgnoreCase));
            if (r != null) { pairs[c] = r; left.Remove(r); }
        }
        var unmatched = channels.Where(c => !pairs.ContainsKey(c)).ToList();
        if (unmatched.Count > 0 && unmatched.Count == left.Count)
            for (int i = 0; i < unmatched.Count; i++) pairs[unmatched[i]] = left[i];
        foreach (var c in channels)
        {
            if (!pairs.TryGetValue(c, out var r)) { c.Recording = false; continue; }
            c.RecordingStatus = r.Status;
            c.LatestRecordingUtc = r.Latest;
            c.EarliestRecordingUtc = r.Earliest;
            c.Recording = string.Equals(r.Status, "Recording", StringComparison.OrdinalIgnoreCase)
                          || r.Latest is { } l && (recorderNowUtc - l).Duration() < TimeSpan.FromMinutes(10);
        }
    }

    private static string Repoint(string url, IPAddress host, int port)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        return new UriBuilder(u) { Host = host.ToString(), Port = port }.Uri.ToString();
    }
}
