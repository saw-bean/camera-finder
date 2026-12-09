using System.Net;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// The device panel's Settings tab: a camera configuration tool. Reads what the camera has (over ONVIF, with its
/// login), shows it in five sections, and saves a section back to the camera when asked, so its web page is not needed.
/// All controls are made once (so the theme applies to them); loading a camera only fills in values.
/// </summary>
internal sealed class CameraSettingsView : Panel
{
    private readonly Func<CameraTarget?> _target;
    private readonly Action<string> _log;
    private readonly Action<Device, IPAddress> _moved;
    private CameraSettings? _cs;
    private Device? _loadedFor;
    private bool _busy;

    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 2, 0, 6) };
    private readonly FluentButton _reload = new() { Text = "Read from camera", MinimumSize = new Size(130, 30) };
    private readonly ComboBox _section = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(3, 4, 3, 3) };
    private readonly Dictionary<string, Control> _sections = new();
    private readonly FluentButton _save = new() { Text = "Save to camera", Primary = true, MinimumSize = new Size(130, 32) };
    private readonly FluentButton _undo = new() { Text = "Undo changes", MinimumSize = new Size(110, 32) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 6, 0, 0) };

    // General
    private readonly TextBox _name = Box(), _location = Box(), _hostname = Box();
    private readonly Label _identity = Info();
    // Network
    private readonly RadioButton _fixedIp = new() { Text = "Fixed address", AutoSize = true }, _dhcp = new() { Text = "DHCP (automatic)", AutoSize = true };
    private readonly TextBox _ip = Box(150), _mask = Box(150), _gateway = Box(150), _dns = Box(220);
    private readonly CheckBox _dnsDhcp = new() { Text = "DNS from DHCP", AutoSize = true };
    private readonly Label _ports = Info();
    // Date & time
    private readonly RadioButton _ntp = new() { Text = "Time server (NTP) - stays right", AutoSize = true }, _manual = new() { Text = "Set to this laptop's time when saved", AutoSize = true };
    private readonly TextBox _ntpServer = Box(200);
    private readonly ComboBox _zone = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 260, Margin = new Padding(3, 4, 3, 3) };
    private readonly Label _clock = Info();
    // Video
    private readonly ComboBox _stream = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Margin = new Padding(3, 4, 3, 3) };
    private readonly ComboBox _resolution = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(3, 4, 3, 3) };
    private readonly NumericUpDown _fps = Num(), _bitrate = Num(), _gov = Num();
    private readonly Label _encoding = Info(), _videoHint = Info();
    // Picture
    private readonly TrackBar _brightness = Slider(), _saturation = Slider(), _contrast = Slider(), _sharpness = Slider();
    private readonly ComboBox _dayNight = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(3, 4, 3, 3) };
    private readonly CheckBox _wdr = new() { Text = "Wide dynamic range (bright windows, doorways)", AutoSize = true };
    private readonly CheckBox _blc = new() { Text = "Backlight compensation", AutoSize = true };

    private const string General = "General", Network = "Network", Time = "Date & time", Video = "Video", Picture = "Picture";

    public CameraSettingsView(Func<CameraTarget?> target, Action<string> log, Action<Device, IPAddress> moved)
    {
        _target = target;
        _log = log;
        _moved = moved;
        AutoScroll = true;

        _sections[General] = Form(
            Row("Name", _name), Row("Location", _location), Row("Host name", _hostname), _identity,
            Hint("The name and location show in recorders and VMS software that read them over ONVIF."));
        var mode = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        mode.Controls.AddRange(new Control[] { _fixedIp, _dhcp });
        _sections[Network] = Form(mode, Row("IP address", _ip), Row("Subnet mask", _mask), Row("Gateway", _gateway),
            Row("DNS servers", _dns), _dnsDhcp, _ports,
            Hint("Saving a new IP address moves the camera straight away; Camera Finder then finds it there."));
        foreach (var (n, _) in OnvifAdmin.TimeZones) _zone.Items.Add(n);
        _sections[Time] = Form(_ntp, Row("Time server", _ntpServer), _manual, Row("Time zone", _zone), _clock,
            Hint("Most recorders are time servers: use the recorder's IP address so every camera keeps the same time."));
        _sections[Video] = Form(Row("Stream", _stream), _encoding, Row("Resolution", _resolution), Row("Frame rate (fps)", _fps),
            Row("Max bitrate (kbit/s)", _bitrate), Row("Key frame every (frames)", _gov), _videoHint);
        foreach (var t in new[] { "Auto (switches by itself)", "Day (colour)", "Night (black and white)" }) _dayNight.Items.Add(t);
        _sections[Picture] = Form(Row("Brightness", _brightness), Row("Colour", _saturation), Row("Contrast", _contrast), Row("Sharpness", _sharpness),
            Row("Day / night", _dayNight), _wdr, _blc,
            Hint("Changes show in Live view once saved."));
        foreach (var n in _sections.Keys) _section.Items.Add(n);
        _section.SelectedIndex = 0;

        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        head.Controls.AddRange(new Control[] { new Label { Text = "Section", AutoSize = true, Margin = new Padding(0, 9, 4, 0) }, _section, _reload });
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _save, _undo });
        var body = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Top, Padding = new Padding(16, 10, 16, 10) };
        foreach (var c in new Control[] { _status, head }.Concat(_sections.Values).Concat(new Control[] { buttons, _result }))
        {
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            c.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            body.Controls.Add(c);
        }
        Controls.Add(body);

        _section.SelectedIndexChanged += (_, _) => ShowSection();
        _reload.Click += async (_, _) => await LoadAsync(force: true);
        _undo.Click += (_, _) => { if (_cs != null) Fill(_cs); _result.Text = "Back to what the camera has."; };
        _save.Click += async (_, _) => await SaveAsync();
        _stream.SelectedIndexChanged += (_, _) => FillEncoder();
        _fixedIp.CheckedChanged += (_, _) => { _ip.Enabled = _mask.Enabled = _gateway.Enabled = _fixedIp.Checked; };
        _ntp.CheckedChanged += (_, _) => _ntpServer.Enabled = _ntp.Checked;
        _dnsDhcp.CheckedChanged += (_, _) => _dns.Enabled = !_dnsDhcp.Checked;
        foreach (var t in new[] { _brightness, _saturation, _contrast, _sharpness })
            t.ValueChanged += (_, _) => (t.Tag as Label)!.Text = t.Value.ToString();
        ShowSection();
        Clear();
    }

    // ---------- layout helpers ----------

    private static TextBox Box(int w = 260) => new() { Width = w, Margin = new Padding(3, 4, 3, 3) };
    private static Label Info() => new() { AutoSize = true, MaximumSize = new Size(420, 0), Tag = "secondary", Margin = new Padding(0, 4, 0, 4) };
    private static Label Hint(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(420, 0), Tag = "secondary", Margin = new Padding(0, 8, 0, 0) };
    private static NumericUpDown Num() => new() { Width = 100, Maximum = 100000, Margin = new Padding(3, 4, 3, 3) };
    private static TrackBar Slider() => new() { Width = 200, TickStyle = TickStyle.None, Minimum = 0, Maximum = 100, AutoSize = false, Height = 30 };

    private static FlowLayoutPanel Row(string caption, Control c)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 1, 0, 1) };
        row.Controls.Add(new Label { Text = caption, Width = 150, Margin = new Padding(0, 8, 4, 0) });
        row.Controls.Add(c);
        if (c is TrackBar t)
        {
            var value = new Label { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
            t.Tag = value;
            row.Controls.Add(value);
        }
        return row;
    }

    private static TableLayoutPanel Form(params Control[] rows)
    {
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 6, 0, 0) };
        foreach (var r in rows) { t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.Controls.Add(r); }
        return t;
    }

    private void ShowSection()
    {
        string cur = (string)_section.SelectedItem!;
        foreach (var (n, c) in _sections) c.Visible = n == cur;
        _result.Text = "";
    }

    // ---------- loading ----------

    /// <summary>The camera's settings have been read.</summary>
    public bool HasSettings => _cs != null;

    /// <summary>No camera, or another camera: forget what was read.</summary>
    public void Clear()
    {
        _cs = null;
        _loadedFor = null;
        foreach (var c in _sections.Values) c.Enabled = false;
        _save.Enabled = _undo.Enabled = false;
        _status.Text = "Reads the camera's settings when this tab opens.";
        _result.Text = "";
    }

    /// <summary>Reads the camera's settings (once per camera unless <paramref name="force"/>).</summary>
    public async Task LoadAsync(bool force = false)
    {
        if (_busy || _target() is not { } t) return;
        if (!force && ReferenceEquals(_loadedFor, t.Device) && _cs != null) return;
        _busy = true;
        _reload.Enabled = false;
        _status.ForeColor = Theme.TextSecondary;
        _status.Text = $"Reading the settings of {t.Name}…";
        try
        {
            var (cs, problem) = await Task.Run(() => OnvifAdmin.ReadSettingsAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, CancellationToken.None));
            if (_target()?.Device != t.Device) return; // moved on to another device meanwhile
            _loadedFor = t.Device;
            _cs = cs;
            if (cs == null)
            {
                _status.ForeColor = Theme.Warn;
                _status.Text = problem;
                foreach (var c in _sections.Values) c.Enabled = false;
                _save.Enabled = _undo.Enabled = false;
                return;
            }
            Fill(cs);
            _status.ForeColor = Theme.TextSecondary;
            _status.Text = $"Read from the camera{(t.Login != null ? $" with the login \"{t.Login.User}\"" : "")}. Change what you need and press Save to camera." +
                           (cs.Missing.Count > 0 ? $" Not shared by this camera: {string.Join(", ", cs.Missing.Distinct())}." : "");
            foreach (var (n, c) in _sections) c.Enabled = n switch { Video => cs.Encoders.Count > 0, Picture => cs.Image != null, _ => true };
            _save.Enabled = _undo.Enabled = true;
        }
        catch (Exception ex) { _status.ForeColor = Theme.Bad; _status.Text = "Could not read the settings: " + ex.Message; }
        finally { _busy = false; _reload.Enabled = true; }
    }

    private void Fill(CameraSettings cs)
    {
        _name.Text = cs.Name ?? "";
        _location.Text = cs.Location ?? "";
        _hostname.Text = cs.Hostname ?? "";
        _identity.Text = string.Join("  ·  ", new[] { cs.Manufacturer, cs.Model, cs.Firmware != null ? "firmware " + cs.Firmware : null, cs.Serial != null ? "serial " + cs.Serial : null }
            .Where(x => !string.IsNullOrWhiteSpace(x)));

        var n = cs.Network;
        if (n?.Dhcp == true) _dhcp.Checked = true; else _fixedIp.Checked = true;
        _ip.Text = n?.Address?.ToString() ?? _target()?.Device.Ip.ToString() ?? "";
        _mask.Text = n?.Prefix is { } p ? Ipv4.FromUInt(Ipv4.MaskFromPrefix(p)).ToString() : "255.255.255.0";
        _gateway.Text = n?.Gateways.FirstOrDefault()?.ToString() ?? "";
        _dnsDhcp.Checked = cs.DnsFromDhcp == true;
        _dns.Text = string.Join(", ", cs.Dns);
        _ports.Text = cs.Protocols.Count == 0 ? "" : "Ports: " + string.Join(", ", cs.Protocols.Select(x => $"{x.Name} {x.Port}{(x.Enabled ? "" : " (off)")}"));
        _ip.Enabled = _mask.Enabled = _gateway.Enabled = _fixedIp.Checked;
        _dns.Enabled = !_dnsDhcp.Checked;

        bool ntp = string.Equals(cs.DateTimeType, "NTP", StringComparison.OrdinalIgnoreCase);
        _ntp.Checked = ntp;
        _manual.Checked = !ntp;
        _ntpServer.Text = cs.NtpServers.FirstOrDefault() ?? "";
        _ntpServer.Enabled = ntp;
        var known = OnvifAdmin.TimeZones.FirstOrDefault(z => string.Equals(z.Tz, cs.TimeZone, StringComparison.OrdinalIgnoreCase));
        _zone.Text = known.Name ?? cs.TimeZone ?? "";
        _clock.Text = cs.ClockOffset is { } off
            ? Math.Abs(off.TotalSeconds) < 60 ? "The camera's clock is right." : $"The camera's clock is {CameraTools.Human(off)} {(off > TimeSpan.Zero ? "ahead" : "behind")}."
            : "";

        _stream.Items.Clear();
        foreach (var e in cs.Encoders) _stream.Items.Add(e.Name.Length > 0 ? e.Name : e.Token);
        if (_stream.Items.Count > 0) _stream.SelectedIndex = 0;
        FillEncoder();

        if (cs.Image is { } i)
        {
            SetSlider(_brightness, i.Brightness, i.BrightnessRange);
            SetSlider(_saturation, i.Saturation, i.SaturationRange);
            SetSlider(_contrast, i.Contrast, i.ContrastRange);
            SetSlider(_sharpness, i.Sharpness, i.SharpnessRange);
            _dayNight.SelectedIndex = (i.IrCut ?? "AUTO").ToUpperInvariant() switch { "ON" => 1, "OFF" => 2, _ => 0 };
            _dayNight.Enabled = i.IrCut != null;
            _wdr.Checked = string.Equals(i.Wdr, "ON", StringComparison.OrdinalIgnoreCase);
            _wdr.Enabled = i.Wdr != null;
            _blc.Checked = string.Equals(i.Backlight, "ON", StringComparison.OrdinalIgnoreCase);
            _blc.Enabled = i.Backlight != null;
        }
    }

    private static void SetSlider(TrackBar t, float? value, (float Min, float Max)? range)
    {
        var (min, max) = range ?? (0f, 100f);
        t.Minimum = (int)Math.Floor(min);
        t.Maximum = Math.Max(t.Minimum + 1, (int)Math.Ceiling(max));
        t.Value = Math.Clamp((int)Math.Round(value ?? (min + max) / 2), t.Minimum, t.Maximum);
        t.Enabled = value != null;
        (t.Tag as Label)!.Text = value != null ? t.Value.ToString() : "-";
    }

    private VideoEncoderSettings? Encoder() => _cs != null && _stream.SelectedIndex >= 0 && _stream.SelectedIndex < _cs.Encoders.Count ? _cs.Encoders[_stream.SelectedIndex] : null;

    private void FillEncoder()
    {
        if (Encoder() is not { } e) return;
        _encoding.Text = $"Encoding: {e.Encoding ?? "?"}" + (e.Encoding is "H264" ? "" : " (H.265 settings may need the camera's web page)");
        _resolution.Items.Clear();
        var list = e.Resolutions.ToList();
        if (e.Width is { } w && e.Height is { } h && !list.Contains((w, h))) list.Insert(0, (w, h));
        foreach (var (rw, rh) in list.OrderByDescending(r => r.Width * r.Height)) _resolution.Items.Add($"{rw} x {rh}");
        _resolution.Text = e.Width != null ? $"{e.Width} x {e.Height}" : "";
        if (_resolution.SelectedIndex < 0 && _resolution.Items.Count > 0) _resolution.SelectedItem = $"{e.Width} x {e.Height}";
        SetNum(_fps, e.FrameRate, e.FrameRateRange ?? (1, 60));
        SetNum(_bitrate, e.BitrateKbps, e.BitrateRange ?? (32, 32768));
        SetNum(_gov, e.GovLength, e.GovRange ?? (1, 400));
        _videoHint.Text = "Tip: 1080p at 15 fps needs about 2-4 Mbit/s. A key frame every 1-2 seconds (frame rate x 2) keeps recordings easy to search.";
    }

    private static void SetNum(NumericUpDown n, int? value, (int Min, int Max) range)
    {
        n.Minimum = range.Min;
        n.Maximum = Math.Max(range.Min, range.Max);
        n.Value = Math.Clamp(value ?? range.Min, range.Min, (int)n.Maximum);
        n.Enabled = value != null;
    }

    // ---------- saving ----------

    private async Task SaveAsync()
    {
        if (_cs is not { } cs || _target() is not { } t || _busy) return;
        string section = (string)_section.SelectedItem!;
        _busy = true;
        _save.Enabled = false;
        _result.ForeColor = Theme.TextSecondary;
        _result.Text = "Saving…";
        OnvifChangeResult r;
        IPAddress? movedTo = null;
        try
        {
            switch (section)
            {
                case General:
                    r = await Task.Run(() => OnvifAdmin.SaveGeneralAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs,
                        Blank(_name.Text), Blank(_location.Text), Blank(_hostname.Text), CancellationToken.None));
                    break;
                case Network:
                    r = await SaveNetworkAsync(t, cs);
                    if (r.Ok) movedTo = MovedTo(t);
                    break;
                case Time:
                {
                    string? tz = OnvifAdmin.TimeZones.FirstOrDefault(z => z.Name == _zone.Text).Tz ?? Blank(_zone.Text);
                    string? server = _ntp.Checked ? Blank(_ntpServer.Text) : null;
                    if (_ntp.Checked && server == null) { r = new(false, "Enter the time server's address."); break; }
                    r = await Task.Run(() => OnvifAdmin.SaveTimeAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, server, tz, cs.DaylightSavings, CancellationToken.None));
                    break;
                }
                case Video:
                {
                    if (Encoder() is not { } e || cs.MediaUrl == null) { r = new(false, "This camera did not share its video settings."); break; }
                    var parts = (_resolution.Text ?? "").Split('x', StringSplitOptions.TrimEntries);
                    if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h)) { e.Width = w; e.Height = h; }
                    if (_fps.Enabled) e.FrameRate = (int)_fps.Value;
                    if (_bitrate.Enabled) e.BitrateKbps = (int)_bitrate.Value;
                    if (_gov.Enabled) e.GovLength = (int)_gov.Value;
                    r = await Task.Run(() => OnvifAdmin.SaveEncoderAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs.MediaUrl, e, CancellationToken.None));
                    break;
                }
                default:
                {
                    if (cs.Image is not { } i || cs.ImagingUrl == null || cs.VideoSourceToken == null) { r = new(false, "This camera did not share its picture settings."); break; }
                    var edited = new ImageSettings
                    {
                        Brightness = _brightness.Enabled ? _brightness.Value : null,
                        Saturation = _saturation.Enabled ? _saturation.Value : null,
                        Contrast = _contrast.Enabled ? _contrast.Value : null,
                        Sharpness = _sharpness.Enabled ? _sharpness.Value : null,
                        IrCut = _dayNight.Enabled ? _dayNight.SelectedIndex switch { 1 => "ON", 2 => "OFF", _ => "AUTO" } : null,
                        Wdr = _wdr.Enabled ? (_wdr.Checked ? "ON" : "OFF") : null,
                        Backlight = _blc.Enabled ? (_blc.Checked ? "ON" : "OFF") : null,
                    };
                    r = await Task.Run(() => OnvifAdmin.SaveImageAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs.ImagingUrl, cs.VideoSourceToken, edited, CancellationToken.None));
                    break;
                }
            }
        }
        catch (Exception ex) { r = new(false, ex.Message); }
        finally { _busy = false; _save.Enabled = true; }

        _log($"{t.Device.Ip}: camera settings ({section}): {r.Message}");
        _result.ForeColor = r.Ok ? Theme.Good : Theme.Bad;
        _result.Text = r.Message + (r.Ok ? "" : " (Changing settings usually needs an administrator login.)");
        if (movedTo != null) { _moved(t.Device, movedTo); return; }
        if (r.Ok && section != Network) await LoadAsync(force: true); // show what the camera actually kept
    }

    private IPAddress? MovedTo(CameraTarget t) =>
        _fixedIp.Checked && IPAddress.TryParse(_ip.Text.Trim(), out var a) && !a.Equals(t.Device.Ip) ? a : null;

    private async Task<OnvifChangeResult> SaveNetworkAsync(CameraTarget t, CameraSettings cs)
    {
        // DNS first (the camera is still at its address), then the address itself if it changed.
        var dns = new List<IPAddress>();
        foreach (var part in _dns.Text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            if (IPAddress.TryParse(part, out var a)) dns.Add(a); else return new(false, $"\"{part}\" is not an IP address.");
        bool dnsChanged = _dnsDhcp.Checked != (cs.DnsFromDhcp == true) || !dns.Select(x => x.ToString()).SequenceEqual(cs.Dns);
        if (dnsChanged)
        {
            var d = await Task.Run(() => OnvifAdmin.SaveDnsAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, _dnsDhcp.Checked, dns, CancellationToken.None));
            if (!d.Ok) return d;
        }

        AddressChange change;
        if (_dhcp.Checked)
        {
            if (cs.Network?.Dhcp == true) return new(true, dnsChanged ? "Saved the DNS servers to the camera." : "Nothing changed.");
            change = AddressChange.UseDhcp();
        }
        else
        {
            IPAddress.TryParse(_ip.Text.Trim(), out var ip);
            int? prefix = CameraTools.ParseMask(_mask.Text);
            IPAddress? gw = _gateway.Text.Trim().Length == 0 ? null : IPAddress.TryParse(_gateway.Text.Trim(), out var g) ? g : null;
            if (_gateway.Text.Trim().Length > 0 && gw == null) return new(false, "The gateway is not a valid IP address.");
            if (prefix == null) return new(false, "The subnet mask is not valid (for example 255.255.255.0).");
            if (AddressPlan.Problem(ip, prefix.Value, gw) is { } why) return new(false, why);
            bool same = cs.Network?.Dhcp != true && ip!.Equals(cs.Network?.Address ?? t.Device.Ip) && prefix == (cs.Network?.Prefix ?? 24)
                        && Equals(gw, cs.Network?.Gateways.FirstOrDefault());
            if (same) return new(true, dnsChanged ? "Saved the DNS servers to the camera." : "Nothing changed.");
            if (!ip!.Equals(t.Device.Ip) &&
                MessageBox.Show(FindForm(), $"Move the camera to {ip}? It changes straight away.", "Change IP address",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return new(false, "Not changed.");
            change = new AddressChange(ip, prefix.Value, gw);
        }
        return await Task.Run(() => OnvifAdmin.SetAddressAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, change, CancellationToken.None));
    }

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
