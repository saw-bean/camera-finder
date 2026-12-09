using System.Globalization;
using System.Net;
using System.Xml.Linq;

namespace CameraFinder.Core.Health;

/// <summary>A camera's video encoder (one stream): what it is set to, and what it allows.</summary>
public sealed class VideoEncoderSettings
{
    public string Token { get; init; } = "";
    public string Name { get; set; } = "";
    public string? Encoding { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? FrameRate { get; set; }
    public int? BitrateKbps { get; set; }
    /// <summary>Key frame every this many frames (H.264 GOP).</summary>
    public int? GovLength { get; set; }
    public float? Quality { get; set; }
    public List<(int Width, int Height)> Resolutions { get; } = new();
    public (int Min, int Max)? FrameRateRange { get; set; }
    public (int Min, int Max)? BitrateRange { get; set; }
    public (int Min, int Max)? GovRange { get; set; }
    /// <summary>The configuration as the camera sent it: saved back with only the edited values changed.</summary>
    public XElement? Raw { get; set; }
}

/// <summary>Picture settings (imaging service) with the ranges the camera allows.</summary>
public sealed class ImageSettings
{
    public float? Brightness { get; set; }
    public float? Saturation { get; set; }
    public float? Contrast { get; set; }
    public float? Sharpness { get; set; }
    /// <summary>Day/night filter: ON (day, colour), OFF (night, black and white), AUTO.</summary>
    public string? IrCut { get; set; }
    /// <summary>Wide dynamic range: ON / OFF.</summary>
    public string? Wdr { get; set; }
    /// <summary>Backlight compensation: ON / OFF.</summary>
    public string? Backlight { get; set; }
    public (float Min, float Max)? BrightnessRange { get; set; }
    public (float Min, float Max)? SaturationRange { get; set; }
    public (float Min, float Max)? ContrastRange { get; set; }
    public (float Min, float Max)? SharpnessRange { get; set; }
    public List<string> IrCutModes { get; } = new();
    public List<string> WdrModes { get; } = new();
    public List<string> BacklightModes { get; } = new();
}

/// <summary>Everything a camera shares about its settings over ONVIF, read in one go.</summary>
public sealed class CameraSettings
{
    // General
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Firmware { get; set; }
    public string? Serial { get; set; }
    public string? Name { get; set; }
    public string? Location { get; set; }
    public string? Hostname { get; set; }
    /// <summary>All scopes the camera lets us change; kept when the name or location is saved.</summary>
    public List<string> ConfigurableScopes { get; } = new();

    // Network
    public OnvifNetwork? Network { get; set; }
    public bool? DnsFromDhcp { get; set; }
    public List<string> Dns { get; } = new();
    /// <summary>HTTP, HTTPS, RTSP… and their ports (shown, not changed: changing them can lock you out).</summary>
    public List<(string Name, bool Enabled, int Port)> Protocols { get; } = new();

    // Date and time
    public string? DateTimeType { get; set; }
    public string? TimeZone { get; set; }
    public bool DaylightSavings { get; set; }
    public TimeSpan? ClockOffset { get; set; }
    public List<string> NtpServers { get; } = new();
    public bool? NtpFromDhcp { get; set; }

    // Video and picture
    public List<VideoEncoderSettings> Encoders { get; } = new();
    public ImageSettings? Image { get; set; }
    public string? VideoSourceToken { get; set; }
    public string? MediaUrl { get; set; }
    public string? ImagingUrl { get; set; }

    /// <summary>Parts the camera did not share (not supported, or the login is not an administrator).</summary>
    public List<string> Missing { get; } = new();
}

/// <summary>
/// Camera settings tool: reads a camera's settings over ONVIF and saves changes back, section by section (general,
/// network, date and time, video, picture), so nothing needs the camera's web page. Needs the camera's login; changes
/// usually need an administrator login.
/// </summary>
public static partial class OnvifAdmin
{
    private const string Trt = "http://www.onvif.org/ver10/media/wsdl";
    private const string Timg = "http://www.onvif.org/ver20/imaging/wsdl";
    private static readonly XNamespace TtNs = Tt, TrtNs = Trt;

    public static async Task<(CameraSettings? Settings, string? Problem)> ReadSettingsAsync(IPAddress camera, int port, Credentials? login,
        IPAddress? source, CancellationToken ct)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return (null, "The camera does not answer over ONVIF. Turn ONVIF on in the camera (it is off on some brands by default).");
        var c = new CameraSettings();

        var info = await s.Call(OnvifClient.Device("GetDeviceInformation"), ct);
        if (info.AuthFailed) return (null, login == null
            ? "The camera needs its login. Press Log in and enter its user name and password."
            : "The camera refused the login. Press Log in and enter its user name and password.");
        if (info.Doc != null)
        {
            c.Manufacturer = OnvifClient.Text(info.Doc, "Manufacturer");
            c.Model = OnvifClient.Text(info.Doc, "Model");
            c.Firmware = OnvifClient.Text(info.Doc, "FirmwareVersion");
            c.Serial = OnvifClient.Text(info.Doc, "SerialNumber");
        }

        if (s.Time != null) ReadTimeSettings(s.Time, c);
        var tmp = new OnvifReport();
        if (s.Time != null) OnvifClient.ReadTime(s.Time, tmp);
        c.ClockOffset = tmp.ClockOffset;

        async Task<XDocument?> Get(string what, string body, string? url = null)
        {
            var r = await s.Call(url ?? s.Url, body, ct);
            if (r.Doc == null) c.Missing.Add(what);
            return r.Doc;
        }

        if (await Get("name and location", OnvifClient.Device("GetScopes")) is { } scopes) ReadScopes(scopes, c);
        if (await Get("host name", OnvifClient.Device("GetHostname")) is { } host) c.Hostname = OnvifClient.Text(host, "Name");
        if (await Get("network settings", OnvifClient.Device("GetNetworkInterfaces")) is { } nics) c.Network = OnvifClient.ReadNetworkInterfaces(nics, camera);
        if (c.Network != null && await Get("gateway", OnvifClient.Device("GetNetworkDefaultGateway")) is { } gw)
            foreach (var a in gw.Descendants().Where(e => e.Name.LocalName == "IPv4Address"))
                if (IPAddress.TryParse(a.Value.Trim(), out var ip) && !c.Network.Gateways.Contains(ip)) c.Network.Gateways.Add(ip);
        if (await Get("DNS", OnvifClient.Device("GetDNS")) is { } dns) ReadDns(dns, c);
        if (await Get("NTP", OnvifClient.Device("GetNTP")) is { } ntp) ReadNtp(ntp, c);
        if (await Get("ports", OnvifClient.Device("GetNetworkProtocols")) is { } protos) ReadProtocols(protos, c);

        // Where the video and picture services are.
        var svc = await s.Call($"<tds:GetServices xmlns:tds=\"{Tds}\"><tds:IncludeCapability>false</tds:IncludeCapability></tds:GetServices>", ct);
        var addrs = svc.Doc != null ? ServiceAddresses(svc.Doc) : new Dictionary<string, string>();
        if (!addrs.ContainsKey("media") || !addrs.ContainsKey("imaging"))
        {
            var caps = await s.Call($"<tds:GetCapabilities xmlns:tds=\"{Tds}\"><tds:Category>All</tds:Category></tds:GetCapabilities>", ct);
            if (caps.Doc != null) foreach (var (k, v) in CapabilityAddresses(caps.Doc)) addrs.TryAdd(k, v);
        }
        if (addrs.TryGetValue("media", out var media))
        {
            c.MediaUrl = media = Repoint(media, camera, port);
            if (await Get("video", $"<trt:GetVideoEncoderConfigurations xmlns:trt=\"{Trt}\"/>", media) is { } enc)
                foreach (var e in ReadEncoders(enc))
                {
                    var opt = await s.Call(media, $"<trt:GetVideoEncoderConfigurationOptions xmlns:trt=\"{Trt}\">" +
                        $"<trt:ConfigurationToken>{OnvifClient.SecurityElement(e.Token)}</trt:ConfigurationToken></trt:GetVideoEncoderConfigurationOptions>", ct);
                    if (opt.Doc != null) ReadEncoderOptions(opt.Doc, e);
                    c.Encoders.Add(e);
                }
            var vs = await s.Call(media, $"<trt:GetVideoSources xmlns:trt=\"{Trt}\"/>", ct);
            c.VideoSourceToken = vs.Doc == null ? null : VideoSourceTokens(vs.Doc).FirstOrDefault();
        }
        else c.Missing.Add("video");
        if (addrs.TryGetValue("imaging", out var imaging) && c.VideoSourceToken != null)
        {
            c.ImagingUrl = imaging = Repoint(imaging, camera, port);
            string tok = OnvifClient.SecurityElement(c.VideoSourceToken);
            if (await Get("picture", $"<timg:GetImagingSettings xmlns:timg=\"{Timg}\"><timg:VideoSourceToken>{tok}</timg:VideoSourceToken></timg:GetImagingSettings>", imaging) is { } img)
            {
                c.Image = ReadImage(img);
                var opt = await s.Call(imaging, $"<timg:GetOptions xmlns:timg=\"{Timg}\"><timg:VideoSourceToken>{tok}</timg:VideoSourceToken></timg:GetOptions>", ct);
                if (opt.Doc != null) ReadImageOptions(opt.Doc, c.Image);
            }
        }
        else c.Missing.Add("picture");
        return (c, null);
    }

    // ---------- reading ----------

    public static void ReadScopes(XDocument doc, CameraSettings c)
    {
        foreach (var sc in doc.Descendants().Where(e => e.Name.LocalName == "Scopes"))
        {
            string? def = OnvifClient.Child(sc, "ScopeDef")?.Value.Trim();
            string? item = OnvifClient.Child(sc, "ScopeItem")?.Value.Trim();
            if (string.IsNullOrEmpty(item)) continue;
            if (def == "Configurable") c.ConfigurableScopes.Add(item);
            const string name = "onvif://www.onvif.org/name/", loc = "onvif://www.onvif.org/location/";
            if (item.StartsWith(name, StringComparison.OrdinalIgnoreCase) && c.Name == null) c.Name = Uri.UnescapeDataString(item[name.Length..]);
            if (item.StartsWith(loc, StringComparison.OrdinalIgnoreCase) && c.Location == null) c.Location = Uri.UnescapeDataString(item[loc.Length..]);
        }
    }

    private static void ReadTimeSettings(XDocument doc, CameraSettings c)
    {
        c.DateTimeType = OnvifClient.Text(doc, "DateTimeType");
        c.DaylightSavings = OnvifClient.Bool(doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "DaylightSavings")) == true;
        c.TimeZone = OnvifClient.Text(doc, "TZ");
    }

    public static void ReadDns(XDocument doc, CameraSettings c)
    {
        var info = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "DNSInformation");
        c.DnsFromDhcp = OnvifClient.Bool(OnvifClient.Child(info, "FromDHCP"));
        foreach (var d in (info?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName is "DNSManual" or "DNSFromDHCP"))
            if (OnvifClient.Child(d, "IPv4Address")?.Value.Trim() is { Length: > 0 } a && !c.Dns.Contains(a)) c.Dns.Add(a);
    }

    public static void ReadNtp(XDocument doc, CameraSettings c)
    {
        var info = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "NTPInformation");
        c.NtpFromDhcp = OnvifClient.Bool(OnvifClient.Child(info, "FromDHCP"));
        foreach (var d in (info?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName is "NTPManual" or "NTPFromDHCP"))
        {
            string? v = OnvifClient.Child(d, "IPv4Address")?.Value.Trim() ?? OnvifClient.Child(d, "DNSname")?.Value.Trim();
            if (!string.IsNullOrEmpty(v) && !c.NtpServers.Contains(v)) c.NtpServers.Add(v);
        }
    }

    private static void ReadProtocols(XDocument doc, CameraSettings c)
    {
        foreach (var p in doc.Descendants().Where(e => e.Name.LocalName == "NetworkProtocols"))
            if (OnvifClient.Child(p, "Name")?.Value.Trim() is { Length: > 0 } n && int.TryParse(OnvifClient.Child(p, "Port")?.Value.Trim(), out int port))
                c.Protocols.Add((n, OnvifClient.Bool(OnvifClient.Child(p, "Enabled")) != false, port));
    }

    private static int? Int(XElement? e) => int.TryParse(e?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static float? Float(XElement? e) => float.TryParse(e?.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static IEnumerable<VideoEncoderSettings> ReadEncoders(XDocument doc)
    {
        foreach (var c in doc.Descendants().Where(e => e.Name.LocalName == "Configurations" && e.Attribute("token") != null))
        {
            var res = OnvifClient.Child(c, "Resolution");
            var rate = OnvifClient.Child(c, "RateControl");
            yield return new VideoEncoderSettings
            {
                Token = c.Attribute("token")!.Value,
                Name = OnvifClient.Child(c, "Name")?.Value.Trim() ?? "",
                Encoding = OnvifClient.Child(c, "Encoding")?.Value.Trim(),
                Width = Int(OnvifClient.Child(res, "Width")),
                Height = Int(OnvifClient.Child(res, "Height")),
                FrameRate = Int(OnvifClient.Child(rate, "FrameRateLimit")),
                BitrateKbps = Int(OnvifClient.Child(rate, "BitrateLimit")),
                GovLength = Int(OnvifClient.Child(OnvifClient.Child(c, "H264"), "GovLength")),
                Quality = Float(OnvifClient.Child(c, "Quality")),
                Raw = new XElement(c),
            };
        }
    }

    private static (int, int)? IntRange(XElement? e) => Int(OnvifClient.Child(e, "Min")) is { } a && Int(OnvifClient.Child(e, "Max")) is { } b ? (a, b) : null;
    private static (float, float)? FloatRange(XElement? e) => Float(OnvifClient.Child(e, "Min")) is { } a && Float(OnvifClient.Child(e, "Max")) is { } b ? (a, b) : null;

    public static void ReadEncoderOptions(XDocument doc, VideoEncoderSettings e)
    {
        var opts = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "Options");
        // The options of this encoder's own encoding (H264 / JPEG / MPEG4).
        string enc = (e.Encoding ?? "H264").ToUpperInvariant() switch { "JPEG" => "JPEG", "MPEG4" => "MPEG4", _ => "H264" };
        var main = OnvifClient.Child(opts, enc);
        if (main == null) return;
        foreach (var r in main.Elements().Where(x => x.Name.LocalName == "ResolutionsAvailable"))
            if (Int(OnvifClient.Child(r, "Width")) is { } w && Int(OnvifClient.Child(r, "Height")) is { } h && !e.Resolutions.Contains((w, h)))
                e.Resolutions.Add((w, h));
        e.FrameRateRange = IntRange(OnvifClient.Child(main, "FrameRateRange"));
        e.GovRange = IntRange(OnvifClient.Child(main, "GovLengthRange"));
        e.BitrateRange = IntRange(OnvifClient.Child(OnvifClient.Child(OnvifClient.Child(opts, "Extension"), enc), "BitrateRange"));
    }

    public static ImageSettings ReadImage(XDocument doc)
    {
        var s = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ImagingSettings");
        return new ImageSettings
        {
            Brightness = Float(OnvifClient.Child(s, "Brightness")),
            Saturation = Float(OnvifClient.Child(s, "ColorSaturation")),
            Contrast = Float(OnvifClient.Child(s, "Contrast")),
            Sharpness = Float(OnvifClient.Child(s, "Sharpness")),
            IrCut = OnvifClient.Child(s, "IrCutFilter")?.Value.Trim(),
            Wdr = OnvifClient.Child(OnvifClient.Child(s, "WideDynamicRange"), "Mode")?.Value.Trim(),
            Backlight = OnvifClient.Child(OnvifClient.Child(s, "BacklightCompensation"), "Mode")?.Value.Trim(),
        };
    }

    public static void ReadImageOptions(XDocument doc, ImageSettings i)
    {
        var o = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ImagingOptions");
        i.BrightnessRange = FloatRange(OnvifClient.Child(o, "Brightness"));
        i.SaturationRange = FloatRange(OnvifClient.Child(o, "ColorSaturation"));
        i.ContrastRange = FloatRange(OnvifClient.Child(o, "Contrast"));
        i.SharpnessRange = FloatRange(OnvifClient.Child(o, "Sharpness"));
        foreach (var m in (o?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName == "IrCutFilterModes")) i.IrCutModes.Add(m.Value.Trim());
        foreach (var m in (OnvifClient.Child(o, "WideDynamicRange")?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName == "Mode")) i.WdrModes.Add(m.Value.Trim());
        foreach (var m in (OnvifClient.Child(o, "BacklightCompensation")?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName == "Mode")) i.BacklightModes.Add(m.Value.Trim());
    }

    // ---------- saving ----------

    private static async Task<OnvifChangeResult> Save(IPAddress camera, int port, Credentials? login, IPAddress? source,
        string what, CancellationToken ct, params (string? Url, string Body)[] calls)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return new(false, "The camera does not answer over ONVIF.");
        foreach (var (url, body) in calls)
        {
            var r = await s.Call(url ?? s.Url, body, ct);
            if (r.Doc == null) return new(false, Refused(r, "save the " + what));
        }
        return new(true, $"Saved the {what} to the camera.");
    }

    /// <summary>Name and location (ONVIF scopes, kept with the camera's other changeable scopes) and the host name.</summary>
    public static Task<OnvifChangeResult> SaveGeneralAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        CameraSettings current, string? name, string? location, string? hostname, CancellationToken ct)
    {
        var calls = new List<(string?, string)>();
        if (name != current.Name || location != current.Location)
            calls.Add((null, SetScopesBody(current.ConfigurableScopes, name, location)));
        if (hostname != current.Hostname && !string.IsNullOrWhiteSpace(hostname))
            calls.Add((null, $"<tds:SetHostname xmlns:tds=\"{Tds}\"><tds:Name>{OnvifClient.SecurityElement(hostname.Trim())}</tds:Name></tds:SetHostname>"));
        return calls.Count == 0 ? Task.FromResult(new OnvifChangeResult(true, "Nothing changed.")) : Save(camera, port, login, source, "name", ct, calls.ToArray());
    }

    public static string SetScopesBody(IEnumerable<string> configurable, string? name, string? location)
    {
        const string n = "onvif://www.onvif.org/name/", l = "onvif://www.onvif.org/location/";
        var keep = configurable.Where(x => !x.StartsWith(n, StringComparison.OrdinalIgnoreCase) && !x.StartsWith(l, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(name)) keep.Add(n + Uri.EscapeDataString(name.Trim()));
        if (!string.IsNullOrWhiteSpace(location)) keep.Add(l + Uri.EscapeDataString(location.Trim()));
        return $"<tds:SetScopes xmlns:tds=\"{Tds}\">" + string.Concat(keep.Select(x => $"<tds:Scopes>{OnvifClient.SecurityElement(x)}</tds:Scopes>")) + "</tds:SetScopes>";
    }

    public static Task<OnvifChangeResult> SaveDnsAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        bool fromDhcp, IReadOnlyList<IPAddress> servers, CancellationToken ct) =>
        Save(camera, port, login, source, "DNS servers", ct, (null, SetDnsBody(fromDhcp, servers)));

    public static string SetDnsBody(bool fromDhcp, IReadOnlyList<IPAddress> servers) =>
        $"<tds:SetDNS xmlns:tds=\"{Tds}\" xmlns:tt=\"{Tt}\"><tds:FromDHCP>{(fromDhcp ? "true" : "false")}</tds:FromDHCP>" +
        (fromDhcp ? "" : string.Concat(servers.Select(a => $"<tds:DNSManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>{a}</tt:IPv4Address></tds:DNSManual>"))) +
        "</tds:SetDNS>";

    /// <summary>Date and time: NTP (with a server) or manual (set to this laptop's time now), and the time zone.</summary>
    public static Task<OnvifChangeResult> SaveTimeAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        string? ntpServer, string? timeZone, bool daylightSavings, CancellationToken ct)
    {
        var calls = new List<(string?, string)>();
        if (ntpServer is { Length: > 0 } srv) calls.Add((null, SetNtpBody(srv)));
        calls.Add((null, SetDateTimeBody(ntpServer is { Length: > 0 } ? null : DateTime.UtcNow, daylightSavings, timeZone)));
        return Save(camera, port, login, source, "date and time", ct, calls.ToArray());
    }

    /// <summary>A stream's resolution, frame rate, bitrate and key frame interval: the camera's own configuration with those values changed.</summary>
    public static Task<OnvifChangeResult> SaveEncoderAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        string mediaUrl, VideoEncoderSettings edited, CancellationToken ct) =>
        Save(camera, port, login, source, $"video settings of {edited.Name}", ct, (mediaUrl, SetEncoderBody(edited)));

    public static string SetEncoderBody(VideoEncoderSettings e)
    {
        if (e.Raw == null) throw new InvalidOperationException("The camera's own configuration is needed to save it.");
        // Same prefixes as every ONVIF client (trt:, tt:), so strict camera parsers are happy.
        var cfg = new XElement(TrtNs + "Configuration",
            new XAttribute(XNamespace.Xmlns + "trt", Trt), new XAttribute(XNamespace.Xmlns + "tt", Tt),
            e.Raw.Attributes().Where(a => !a.IsNamespaceDeclaration), e.Raw.Nodes());
        foreach (var el in cfg.Descendants()) el.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        void Set(string path, object? value)
        {
            if (value == null) return;
            XElement? el = cfg;
            foreach (var part in path.Split('/')) el = OnvifClient.Child(el, part);
            if (el != null) el.Value = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }
        Set("Resolution/Width", e.Width);
        Set("Resolution/Height", e.Height);
        Set("RateControl/FrameRateLimit", e.FrameRate);
        Set("RateControl/BitrateLimit", e.BitrateKbps);
        Set("H264/GovLength", e.GovLength);
        Set("Quality", e.Quality);
        return $"<trt:SetVideoEncoderConfiguration xmlns:trt=\"{Trt}\" xmlns:tt=\"{Tt}\">" +
               cfg.ToString(SaveOptions.DisableFormatting | SaveOptions.OmitDuplicateNamespaces) +
               "<trt:ForcePersistence>true</trt:ForcePersistence></trt:SetVideoEncoderConfiguration>";
    }

    /// <summary>Picture settings: only the fields shown in the app are sent (all are optional in ONVIF), in the order ONVIF wants.</summary>
    public static Task<OnvifChangeResult> SaveImageAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        string imagingUrl, string videoSourceToken, ImageSettings edited, CancellationToken ct) =>
        Save(camera, port, login, source, "picture settings", ct, (imagingUrl, SetImageBody(videoSourceToken, edited)));

    public static string SetImageBody(string videoSourceToken, ImageSettings i)
    {
        string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        if (i.Backlight is { Length: > 0 } b) parts.Add($"<tt:BacklightCompensation><tt:Mode>{b}</tt:Mode></tt:BacklightCompensation>");
        if (i.Brightness is { } br) parts.Add($"<tt:Brightness>{F(br)}</tt:Brightness>");
        if (i.Saturation is { } sa) parts.Add($"<tt:ColorSaturation>{F(sa)}</tt:ColorSaturation>");
        if (i.Contrast is { } co) parts.Add($"<tt:Contrast>{F(co)}</tt:Contrast>");
        if (i.IrCut is { Length: > 0 } ir) parts.Add($"<tt:IrCutFilter>{ir}</tt:IrCutFilter>");
        if (i.Sharpness is { } sh) parts.Add($"<tt:Sharpness>{F(sh)}</tt:Sharpness>");
        if (i.Wdr is { Length: > 0 } w) parts.Add($"<tt:WideDynamicRange><tt:Mode>{w}</tt:Mode></tt:WideDynamicRange>");
        return $"<timg:SetImagingSettings xmlns:timg=\"{Timg}\" xmlns:tt=\"{Tt}\">" +
               $"<timg:VideoSourceToken>{OnvifClient.SecurityElement(videoSourceToken)}</timg:VideoSourceToken>" +
               $"<timg:ImagingSettings>{string.Concat(parts)}</timg:ImagingSettings>" +
               "<timg:ForcePersistence>true</timg:ForcePersistence></timg:SetImagingSettings>";
    }

    /// <summary>Common time zones (POSIX strings, as cameras store them).</summary>
    public static readonly (string Name, string Tz)[] TimeZones =
    {
        ("Newfoundland (St. John's)", "NST3:30NDT,M3.2.0,M11.1.0"),
        ("Atlantic (Halifax)", "AST4ADT,M3.2.0,M11.1.0"),
        ("Eastern (Toronto, New York)", "EST5EDT,M3.2.0,M11.1.0"),
        ("Central (Winnipeg, Chicago)", "CST6CDT,M3.2.0,M11.1.0"),
        ("Saskatchewan (no DST)", "CST6"),
        ("Mountain (Edmonton, Denver)", "MST7MDT,M3.2.0,M11.1.0"),
        ("Arizona (no DST)", "MST7"),
        ("Pacific (Vancouver, Los Angeles)", "PST8PDT,M3.2.0,M11.1.0"),
        ("Alaska", "AKST9AKDT,M3.2.0,M11.1.0"),
        ("UTC", "UTC0"),
        ("United Kingdom (London)", "GMT0BST,M3.5.0/1,M10.5.0"),
        ("Central Europe (Paris, Berlin)", "CET-1CEST,M3.5.0,M10.5.0/3"),
        ("India", "IST-5:30"),
        ("Nepal", "NPT-5:45"),
        ("Australia East (Sydney)", "AEST-10AEDT,M10.1.0,M4.1.0/3"),
    };
}
