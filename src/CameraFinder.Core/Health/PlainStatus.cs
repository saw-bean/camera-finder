using CameraFinder.Core.Model;

namespace CameraFinder.Core.Health;

/// <summary>How a status line reads at a glance: grey while checking, green, amber or red.</summary>
public enum StatusLevel { Checking, Good, Info, Attention, Problem }

/// <summary>Where the video stream is: drives the "Video" line of the plain-language status.</summary>
public enum VideoPhase { NotStarted, NotCamera, Searching, Connecting, Playing, NeedsLogin, LoginRefused, NotFound, NoRtsp, Failed,
    /// <summary>Video is not part of this check (the background check behind the device list's Status column).</summary>
    Skipped }

/// <summary>What the device panel knows about the video right now (updated every second while it plays).</summary>
public sealed class VideoState
{
    public VideoPhase Phase { get; set; }
    /// <summary>Error text for Failed / NoRtsp, as the camera or the network said it.</summary>
    public string? Detail { get; set; }
    public double? Kbps { get; set; }
    public double? Fps { get; set; }
    public double LossPercent { get; set; }
}

/// <summary>One line of the status: an area ("Video"), its level, a sentence anyone can read, and what to do about it.</summary>
public sealed record StatusItem(string Area, StatusLevel Level, string Text, string? Advice = null);

/// <summary>The headline (one sentence, coloured), what to do next, and the lines behind it.</summary>
public sealed record StatusSummary(StatusLevel Level, string Headline, string? Advice, IReadOnlyList<StatusItem> Items);

/// <summary>Everything the plain-language status is worked out from.</summary>
public sealed class PlainStatusInput
{
    /// <summary>The checks are still running.</summary>
    public bool Checking { get; init; }
    /// <summary>What the check is doing right now ("Asking the camera over ONVIF…").</summary>
    public string? Progress { get; init; }
    public bool IsCamera { get; init; } = true;
    /// <summary>Why the laptop cannot talk to the device yet (other range in safe mode, address could not be added…).</summary>
    public string? ReachProblem { get; init; }
    public HealthResult? Result { get; init; }
    public VideoState Video { get; init; } = new();
    /// <summary>User name of the login in use, if any.</summary>
    public string? LoginUser { get; init; }

    // What the device is, as the scan worked it out.
    public DeviceCategory Category { get; init; }
    public Confidence Confidence { get; init; }
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    /// <summary>Why the scan thinks so ("Answers ONVIF as a video device").</summary>
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
    /// <summary>The scan is still running, so what it is may still change.</summary>
    public bool Scanning { get; init; }
    /// <summary>Recorders: the channel check (null while not done).</summary>
    public RecorderReport? Recorder { get; init; }
    /// <summary>How the device was found (UPnP answers count as a security finding).</summary>
    public DiscoverySource Sources { get; init; }
    /// <summary>Recorders: the channel check is running.</summary>
    public bool RecorderChecking { get; init; }
}

/// <summary>
/// Turns the health check, the login and the live video into a few plain sentences for people who do not read
/// bandwidth graphs: "The camera is online and its video is coming through", with what to do when something is wrong.
/// </summary>
public static class PlainStatus
{
    // Findings already covered by a line of their own.
    private static readonly HashSet<string> Covered = new() { "offline", "stream-failed", "ping-blocked" };

    public static StatusSummary Build(PlainStatusInput i)
    {
        var items = new List<StatusItem>();
        var snap = i.Result?.Snapshot;
        string thing = i.IsCamera ? "camera" : Thing(i.Category, i.Confidence);
        items.Add(WhatItIs(i, snap));

        // Connection
        if (i.ReachProblem != null)
            items.Add(new("Connection", StatusLevel.Attention, i.ReachProblem,
                "Use \"Add temporary IP\" so the laptop can talk to it, or put the laptop in the same network."));
        else if (snap?.Ping is not { } ping)
            items.Add(new("Connection", StatusLevel.Checking, $"Checking that the laptop can reach the {thing}…"));
        else if (ping.Received == 0 && !(snap.OpenPorts.Count > 0 || snap.Onvif?.Answered == true))
            items.Add(new("Connection", StatusLevel.Problem, $"The {thing} is not answering at all.",
                "Check that it has power (PoE light on the switch port) and that its cable is plugged in at both ends."));
        else if (ping.Received == 0)
            items.Add(new("Connection", StatusLevel.Good, $"Connected. The {thing} answers (it ignores ping, which is normal for some models)."));
        else if (ping.LossPercent >= 5)
            items.Add(new("Connection", StatusLevel.Attention, $"Connected, but {ping.LossPercent:0}% of messages get lost on the way.",
                "A cable, connector or switch port may be faulty. Try another port or patch cable."));
        else if (ping.AvgMs > 100)
            items.Add(new("Connection", StatusLevel.Attention, $"Connected, but slow to answer ({ping.AvgMs:0} ms).",
                "The network on the way may be busy or a link may be slow."));
        else
            items.Add(new("Connection", StatusLevel.Good, $"Connected. The {thing} answers quickly."));

        if (i.IsCamera)
        {
            // Login
            var onvif = snap?.Onvif;
            bool loginWorks = onvif?.LoginAccepted == true || snap?.VideoLoginAccepted == true || i.Video.Phase == VideoPhase.Playing && i.LoginUser != null;
            if (onvif?.LoginAccepted == false && snap?.VideoLoginAccepted != true || i.Video.Phase == VideoPhase.LoginRefused)
                items.Add(new("Login", StatusLevel.Problem,
                    i.LoginUser != null ? $"The camera did not accept the login \"{i.LoginUser}\"." : "The camera did not accept the login.",
                    "Press \"Log in\" and enter the camera's user name and password (the ones you use on its web page)."));
            else if (i.Video.Phase == VideoPhase.NeedsLogin)
                items.Add(new("Login", StatusLevel.Attention, "The camera needs its user name and password to show video.",
                    "Press \"Log in\" and enter the camera's login."));
            else if (loginWorks)
                items.Add(new("Login", StatusLevel.Good, i.LoginUser != null ? $"Logged in as \"{i.LoginUser}\"." : "The login works."));
            else if (snap != null && i.LoginUser == null)
                items.Add(new("Login", StatusLevel.Info, "No login entered. Some details (camera log, settings) need one.",
                    "Press \"Log in\" if you know the camera's user name and password."));
            else if (snap == null)
                items.Add(new("Login", StatusLevel.Checking, "Checking the login…"));

            // Video
            if (i.Video.Phase != VideoPhase.Skipped) items.Add(VideoItem(i.Video));

            // Picture and network use, once it plays
            if (i.Video.Phase == VideoPhase.Playing)
            {
                var (w, h) = Resolution(snap);
                string size = w is { } ww && h is { } hh ? $"{SizeName(ww, hh)} ({ww}×{hh})" : "";
                double fps = i.Video.Fps ?? snap?.Stream?.MeasuredFps ?? 0;
                if (i.Video.LossPercent >= 1)
                    items.Add(new("Picture", StatusLevel.Attention,
                        $"{i.Video.LossPercent:0.#}% of the video is lost on the way. The picture may smear or freeze.",
                        "Usually a bad cable or a busy link between the camera and the recorder. Check the cable and switch port."));
                else if (fps > 0 && fps < 8)
                    items.Add(new("Picture", StatusLevel.Attention, $"{Join(size, "choppy")} ({fps:0} pictures a second).",
                        "The camera may be set to a low frame rate, or it is struggling. Check its video settings."));
                else if (fps > 0 || size.Length > 0)
                    items.Add(new("Picture", StatusLevel.Good,
                        Join(size, fps >= 20 ? "smooth" : fps > 0 ? "a little slow" : "") + (fps > 0 ? $" ({fps:0} pictures a second)." : ".")));

                if (i.Video.Kbps is { } kbps && kbps > 0)
                {
                    double mbps = kbps / 1000;
                    items.Add(mbps > 16
                        ? new("Network use", StatusLevel.Attention, $"Uses a lot of network: about {mbps:0} Mbps.",
                            "That is high for one camera. Lower its bitrate or frame rate if the recorder or switch is struggling.")
                        : new("Network use", StatusLevel.Good, $"Uses about {Mbps(mbps)} of network, {(mbps < 0.5 ? "very little" : "normal for a camera")}."));
                }
            }

            // Clock
            if (onvif?.ClockOffset is { } off && Math.Abs(off.TotalMinutes) >= 1)
                items.Add(new("Clock", StatusLevel.Attention, $"The camera's clock is {Ago(off)} {(off > TimeSpan.Zero ? "ahead" : "behind")}.",
                    "Recordings will show the wrong time. Set the camera to get its time from the recorder or a time server (NTP)."));
            else if (onvif?.ClockOffset != null)
                items.Add(new("Clock", StatusLevel.Good, "The camera's clock is right."));
        }

        // Recorders: their channels and recording
        if (i.Category == DeviceCategory.Recorder)
        {
            if (i.Recorder is { } rec)
            {
                var (lvl, text, advice) = rec.Summary();
                items.Add(new("Channels", lvl, text, advice));
            }
            else if (i.RecorderChecking) items.Add(new("Channels", StatusLevel.Checking, "Checking every channel and whether it records…"));
        }

        // Security: open doors seen by the scan and the check (never tried or guessed).
        if (snap != null) items.Add(SecurityCheck.Line(SecurityCheck.Run(snap.OpenPorts, i.Sources, snap.Onvif)));

        // Anything else the health check found
        if (i.Result != null)
            foreach (var f in i.Result.Findings.Where(f => f.Severity >= Severity.Warning && !Covered.Contains(f.Code)))
                items.Add(new("Found", f.Severity == Severity.Problem ? StatusLevel.Problem : StatusLevel.Attention,
                    f.Title, f.Advice.FirstOrDefault()));

        return Summarise(i, items, thing);
    }

    private static StatusSummary Summarise(PlainStatusInput i, List<StatusItem> items, string thing)
    {
        var worst = items.Where(x => x.Level is StatusLevel.Problem or StatusLevel.Attention)
                         .OrderByDescending(x => x.Level).FirstOrDefault();
        if (worst is { Level: StatusLevel.Problem })
            return new(StatusLevel.Problem, worst.Text, worst.Advice, items);
        if (worst != null)
            return new(StatusLevel.Attention, worst.Text, worst.Advice, items);
        if (items[0].Level == StatusLevel.Checking && !items.Skip(1).Any(x => x.Level == StatusLevel.Good))
            return new(StatusLevel.Checking, "Finding out what this device is…", i.Progress, items);
        if (i.Checking || items.Any(x => x.Level == StatusLevel.Checking))
        {
            bool online = items.Any(x => x.Area == "Connection" && x.Level == StatusLevel.Good);
            return new(StatusLevel.Checking,
                online ? $"The {thing} is online. Still checking{(i.IsCamera ? " its video" : "")}…" : $"Checking this {thing}…",
                i.Progress, items);
        }
        if (i.IsCamera && i.Video.Phase == VideoPhase.Playing)
            return new(StatusLevel.Good, "Everything looks good. The camera is online and its video is coming through.", null, items);
        return new(StatusLevel.Good, $"The {thing} is online and answering. No problems found.", null, items);
    }

    /// <summary>
    /// The device list's Status column: a mark and a few words ("✓ Online, no problems", "✕ The camera's clock is 3 hours
    /// behind"). The full sentence and what to do go in the row's tooltip.
    /// </summary>
    public static string Short(StatusSummary s) => s.Level switch
    {
        StatusLevel.Good => "✓ Online, no problems found",
        StatusLevel.Problem => "✕ " + s.Headline.TrimEnd('.'),
        StatusLevel.Attention => "! " + s.Headline.TrimEnd('.'),
        StatusLevel.Checking => "… " + s.Headline.TrimEnd('.', '…'),
        _ => s.Headline.TrimEnd('.'),
    };

    /// <summary>"A camera (Dahua IPC-HFW2431S). It answers ONVIF as a video device." or "Finding out what this device is…".</summary>
    private static StatusItem WhatItIs(PlainStatusInput i, HealthSnapshot? snap)
    {
        string maker = string.Join(" ", new[] { i.Vendor, i.Model }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase));
        string Named(string what) => maker.Length > 0 ? $"{what} ({maker})." : what + ".";

        // Proof from the checks themselves beats any guess from the scan.
        if (i.IsCamera && i.Video.Phase == VideoPhase.Playing)
            return new("What it is", StatusLevel.Good, Named("A camera") + " Confirmed: its video plays.");
        if (snap?.Onvif is { Answered: true } && i.Category is DeviceCategory.Camera or DeviceCategory.Recorder)
            return new("What it is", StatusLevel.Good, Named(Article(i.Category)) + " Confirmed: it answers as one over ONVIF.");

        bool known = i.Category is not (DeviceCategory.Unknown or DeviceCategory.WebDevice);
        string why = i.Evidence.FirstOrDefault(e => !e.StartsWith("Also:", StringComparison.Ordinal)) is { } e ? $" {e.TrimEnd('.')}." : "";
        if (known && i.Confidence >= Confidence.Medium)
            return new("What it is", StatusLevel.Good, Named(Article(i.Category)) + why);
        if (i.Scanning || i.Checking)
            return new("What it is", StatusLevel.Checking, known
                ? $"Probably {Article(i.Category).ToLowerInvariant()}. Still finding out…"
                : "Finding out what this device is…");
        if (known)
            return new("What it is", StatusLevel.Info, $"Probably {Article(i.Category).ToLowerInvariant()}{(maker.Length > 0 ? $" ({maker})" : "")}, not confirmed.{why}");
        return new("What it is", StatusLevel.Info,
            i.Category == DeviceCategory.WebDevice ? Named("A device with a web page") + " What kind is not known." : "Could not tell what this device is.",
            "Open its web page: it usually says what it is.");
    }

    /// <summary>"A camera", "A network switch"…</summary>
    public static string Article(DeviceCategory c) => c switch
    {
        DeviceCategory.Camera => "A camera",
        DeviceCategory.Recorder => "A video recorder (NVR/DVR)",
        DeviceCategory.AccessControl => "A door access controller",
        DeviceCategory.Plc => "A PLC (industrial controller)",
        DeviceCategory.IoModule => "An I/O module",
        DeviceCategory.Industrial => "An industrial controller",
        DeviceCategory.Sensor => "A sensor",
        DeviceCategory.Switch => "A network switch",
        DeviceCategory.Router => "A router",
        DeviceCategory.AccessPoint => "A Wi-Fi access point",
        DeviceCategory.Printer => "A printer",
        DeviceCategory.Server => "A server",
        DeviceCategory.Computer => "A computer",
        DeviceCategory.EmbeddedLinux => "A small Linux device",
        DeviceCategory.WebDevice => "A device with a web page",
        _ => "A device",
    };

    /// <summary>The word used in sentences: "The switch is online…".</summary>
    private static string Thing(DeviceCategory c, Confidence conf) => conf < Confidence.Medium ? "device" : c switch
    {
        DeviceCategory.Camera => "camera",
        DeviceCategory.Recorder => "recorder",
        DeviceCategory.AccessControl or DeviceCategory.Plc or DeviceCategory.Industrial => "controller",
        DeviceCategory.Switch => "switch",
        DeviceCategory.Router => "router",
        DeviceCategory.AccessPoint => "access point",
        DeviceCategory.Printer => "printer",
        DeviceCategory.Server => "server",
        DeviceCategory.Computer => "computer",
        _ => "device",
    };

    private static StatusItem VideoItem(VideoState v) => v.Phase switch
    {
        VideoPhase.Playing => new("Video", StatusLevel.Good, "Video is coming through."),
        VideoPhase.Searching => new("Video", StatusLevel.Checking, "Looking for the camera's video…"),
        VideoPhase.Connecting => new("Video", StatusLevel.Checking, "Connecting to the video…"),
        VideoPhase.NeedsLogin => new("Video", StatusLevel.Attention, "Waiting for the camera's login to show video.", "Press \"Log in\"."),
        VideoPhase.LoginRefused => new("Video", StatusLevel.Problem, "No video: the camera refused the login.", "Press \"Log in\" and enter the right user name and password."),
        VideoPhase.NotFound => new("Video", StatusLevel.Problem, "Could not find the camera's video stream.",
            "Open the camera's web page and look for its RTSP or stream address (often under Network), then enter it in Diagnosis (Video stream)."),
        VideoPhase.NoRtsp => new("Video", StatusLevel.Problem, "The camera does not offer video to other programs (RTSP is off or on another port).",
            "Open the camera's web page and turn RTSP on (usually under Network or Advanced)."),
        VideoPhase.Failed => new("Video", StatusLevel.Problem, "The video did not open" + (v.Detail is { Length: > 0 } d ? $" ({d})." : "."),
            "Check the stream address in Diagnosis, or try the camera's web page."),
        VideoPhase.NotCamera => new("Video", StatusLevel.Info, "Not a camera, so there is no video to check."),
        _ => new("Video", StatusLevel.Checking, "Video not checked yet…"),
    };

    private static (int? W, int? H) Resolution(HealthSnapshot? s)
    {
        if (s?.Stream is { Width: { } w, Height: { } h }) return (w, h);
        if (s?.Onvif?.Profiles.FirstOrDefault() is { Width: { } pw, Height: { } ph }) return (pw, ph);
        return (null, null);
    }

    /// <summary>"Full HD", "4K"… from the picture size.</summary>
    public static string SizeName(int w, int h)
    {
        double mp = w * (double)h / 1_000_000;
        return mp switch
        {
            >= 7.5 => "4K",
            >= 4.5 => "5 MP",
            >= 3.5 => "4 MP",
            >= 2.8 => "3 MP",
            >= 1.9 => "Full HD",
            >= 0.85 => "HD",
            _ => "Low resolution",
        };
    }

    private static string Join(string a, string b) =>
        a.Length == 0 ? Cap(b) : b.Length == 0 ? a : $"{a}, {b}";

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Mbps(double mbps) => mbps < 1 ? $"{mbps * 1000:0} kbps" : $"{mbps:0.#} Mbps";

    private static string Ago(TimeSpan t)
    {
        t = t.Duration();
        if (t.TotalDays >= 1) return $"{t.TotalDays:0} day{(t.TotalDays >= 1.5 ? "s" : "")}";
        if (t.TotalHours >= 1) return $"{t.TotalHours:0} hour{(t.TotalHours >= 1.5 ? "s" : "")}";
        return $"{t.TotalMinutes:0} minute{(t.TotalMinutes >= 1.5 ? "s" : "")}";
    }
}
