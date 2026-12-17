namespace CameraFinder.Core.Health;

/// <summary>One camera's video, as set over ONVIF and, when measured, as it arrives.</summary>
public sealed record BandwidthCamera(string Name, string Ip, int? Width, int? Height, double? FrameRate, string? Codec,
    int? SetKbps, double? MeasuredKbps, double? KeyframeSeconds);

/// <summary>The site's video load: every camera's main stream added up, and what that means for the links.</summary>
public sealed record BandwidthPlan(IReadOnlyList<BandwidthCamera> Cameras, double TotalKbps, int Unknown, IReadOnlyList<string> Notes)
{
    /// <summary>How full a link of this speed would be with every camera streaming to one place (the recorder).</summary>
    public double Share(int linkMbps) => linkMbps <= 0 ? 0 : TotalKbps / (linkMbps * 1000.0);
}

/// <summary>What a lag test found, plain: the main cause first, each with what to do.</summary>
public sealed record LagCause(string Title, string Evidence, string Advice, bool Serious);

/// <summary>What a lag test measured for one device (any part may be missing).</summary>
public sealed record LagInput
{
    public int PingsSent { get; init; }
    public int PingsLost { get; init; }
    public double AvgMs { get; init; }
    public double MaxMs { get; init; }
    /// <summary>Average change between one reply time and the next (ms).</summary>
    public double JitterMs { get; init; }
    public bool LaptopWired { get; init; } = true;
    public bool SameRange { get; init; } = true;
    // the video, while the test ran
    public double? Fps { get; init; }
    public double? SetFps { get; init; }
    public double? StreamLossPercent { get; init; }
    public double? Kbps { get; init; }
    public int? SetKbps { get; init; }
    public double? KeyframeSeconds { get; init; }
    // the switch port, when the switch answers SNMP
    public long? PortSpeedMbps { get; init; }
    public string? PortDuplex { get; init; }
    public long? PortNewErrors { get; init; }
    public bool? PortUp { get; init; }
}

/// <summary>
/// Explains lag and dropped pings from what was measured: the cable and switch port, the network, the laptop's own
/// connection, and the camera's video settings. Each cause names the numbers it rests on.
/// </summary>
public static class LagCheck
{
    public static BandwidthPlan Plan(IEnumerable<BandwidthCamera> cameras, bool laptopWired)
    {
        var list = cameras.ToList();
        double total = 0;
        int unknown = 0;
        foreach (var c in list)
        {
            double? kbps = c.MeasuredKbps is > 0 ? c.MeasuredKbps : c.SetKbps;
            if (kbps is { } k) total += k; else unknown++;
        }
        var notes = new List<string>();
        var plan = new BandwidthPlan(list, total, unknown, notes);
        if (total > 0)
        {
            if (plan.Share(100) >= 0.7)
                notes.Add($"All cameras together send about {total / 1000:0.#} Mbit/s: a 100 Mbit/s link to the recorder (an old switch, an uplink port, the recorder's port) would be {plan.Share(100) * 100:0}% full. Use gigabit uplinks.");
            if (plan.Share(1000) >= 0.6)
                notes.Add($"About {total / 1000:0} Mbit/s in total is {plan.Share(1000) * 100:0}% of a gigabit link: split the cameras over two uplinks or lower the bitrates.");
        }
        if (unknown > 0)
            notes.Add($"{unknown} camera{(unknown == 1 ? "" : "s")} did not say their bitrate (no ONVIF login yet), so the total is low.");
        foreach (var c in list)
        {
            if (c.KeyframeSeconds is > 4)
                notes.Add($"{c.Name}: a key frame only every {c.KeyframeSeconds:0} s. After any glitch the picture freezes until the next one; set it to 1–2 s (key frame interval = frame rate × 2).");
            if (c.SetKbps is > 16000 && c.Codec?.Contains("264", StringComparison.Ordinal) == true)
                notes.Add($"{c.Name}: {c.SetKbps / 1000.0:0} Mbit/s in H.264. H.265 gives the same picture at about half.");
        }
        if (!laptopWired)
            notes.Add("This laptop is on Wi-Fi: what it measures includes the Wi-Fi's own delays and losses. Plug into the camera switch for true numbers.");
        return plan;
    }

    public static IReadOnlyList<LagCause> Explain(LagInput m)
    {
        var causes = new List<LagCause>();
        double loss = m.PingsSent == 0 ? 0 : 100.0 * m.PingsLost / m.PingsSent;

        if (m.PortUp == false)
            causes.Add(new("The switch port is down", "The switch reports the link as down.", "Check the cable and the PoE power at the switch.", true));
        if (m.PortNewErrors is > 0)
            causes.Add(new("Damaged cable or connector", $"The switch port counted {m.PortNewErrors} errors during the test.",
                "Re-terminate the ends or replace the patch cable; try another switch port.", true));
        if (m.PortDuplex is "half")
            causes.Add(new("Half duplex link", "The switch port runs half duplex, which collides under load.",
                "Set both ends to auto-negotiate (or both to the same fixed speed and full duplex).", true));
        if (m.PortSpeedMbps is > 0 and <= 10)
            causes.Add(new("Link only at 10 Mbit/s", "The port negotiated 10 Mbit/s: too slow for HD video.",
                "Usually a bad pair in the cable; re-terminate or replace it.", true));
        else if (m.PortSpeedMbps is 100 && m.Kbps is > 60000)
            causes.Add(new("100 Mbit/s link nearly full", $"The camera sends {m.Kbps / 1000:0} Mbit/s on a 100 Mbit/s link.",
                "Lower the bitrate, or check why the link did not reach 1 Gbit/s.", false));

        if (m.PingsSent >= 10 && loss >= 1)
        {
            bool cable = m.PortNewErrors is > 0;
            causes.Add(new($"Pings are lost ({loss:0.#}%)", $"{m.PingsLost} of {m.PingsSent} pings had no answer.",
                !m.LaptopWired ? "The laptop is on Wi-Fi: test again plugged into the switch before blaming the camera."
                : cable ? "Matches the errors on the switch port: fix the cable first."
                : "Check the cable and the switch port; if other cameras on the same switch also lose pings, the switch or its uplink is overloaded.",
                loss >= 5 && m.LaptopWired));
        }
        if (m.PingsSent - m.PingsLost >= 10)
        {
            if (m.JitterMs >= 20 || m.MaxMs >= 200 && m.SameRange)
                causes.Add(new("Replies jump around", $"Average {m.AvgMs:0} ms, worst {m.MaxMs:0} ms, jitter {m.JitterMs:0} ms.",
                    m.LaptopWired ? "A busy uplink or a loop in the network. Check the switch's uplink load and for spanning-tree changes."
                                  : "Typical of Wi-Fi. Plug in to see the camera's real numbers.",
                    m.LaptopWired && m.JitterMs >= 50));
            else if (m.AvgMs >= 10 && m.SameRange && m.LaptopWired)
                causes.Add(new("Slow replies for a local network", $"Average {m.AvgMs:0} ms (a local camera normally answers in 1–2 ms).",
                    "The camera is overloaded (too many streams or viewers) or the network is congested.", false));
        }

        if (m.Fps is { } fps && m.SetFps is > 0 && fps < m.SetFps.Value * 0.8)
        {
            bool network = m.StreamLossPercent is >= 1 || loss >= 1;
            causes.Add(new("Fewer frames than set", $"{fps:0.#} of {m.SetFps:0.#} frames per second arrive.",
                network ? "Frames are lost on the way: fix the losses above first."
                        : "The camera cannot keep up: lower the resolution or frame rate, turn off extra streams or analytics, or check the light (slow shutter at night).",
                fps < m.SetFps.Value * 0.5));
        }
        if (m.StreamLossPercent is >= 1)
            causes.Add(new($"Video packets lost ({m.StreamLossPercent:0.#}%)", "Parts of the video stream did not arrive.",
                "Same causes as lost pings: cable, switch port or a full uplink.", m.StreamLossPercent >= 3));
        if (m.KeyframeSeconds is > 4)
            causes.Add(new("Key frames far apart", $"A key frame only every {m.KeyframeSeconds:0} s.",
                "After any glitch the picture freezes until the next key frame: set the interval to 1–2 s.", false));
        if (m.SetKbps is > 0 && m.Kbps is { } kbps && kbps > m.SetKbps * 1.3)
            causes.Add(new("Sends more than its limit", $"{kbps / 1000:0.#} Mbit/s arrive; the limit is {m.SetKbps / 1000.0:0.#} Mbit/s.",
                "The camera uses variable bitrate: set a lower maximum or constant bitrate.", false));

        if (!m.LaptopWired && causes.All(c => !c.Title.Contains("Wi-Fi", StringComparison.Ordinal)))
            causes.Add(new("Measured over Wi-Fi", "This laptop is connected by Wi-Fi.",
                "Wi-Fi adds its own delay and losses. Plug into the camera switch for numbers you can trust.", false));

        return causes.OrderByDescending(c => c.Serious).ToList();
    }

    /// <summary>One line: the answer to "why is it laggy?".</summary>
    public static string Verdict(IReadOnlyList<LagCause> causes) =>
        causes.Count == 0 ? "Nothing found: pings, video and the link all look normal during the test."
        : causes[0].Serious ? $"Most likely: {causes[0].Title.ToLowerInvariant()}. {causes[0].Advice}"
        : $"Nothing serious. Worth a look: {causes[0].Title.ToLowerInvariant()}.";

    /// <summary>Jitter from reply times in order: the average change from one reply to the next.</summary>
    public static double Jitter(IReadOnlyList<double> replyMs)
    {
        if (replyMs.Count < 2) return 0;
        double sum = 0;
        for (int i = 1; i < replyMs.Count; i++) sum += Math.Abs(replyMs[i] - replyMs[i - 1]);
        return sum / (replyMs.Count - 1);
    }
}
