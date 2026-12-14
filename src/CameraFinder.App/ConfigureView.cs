using System.Net;
using CameraFinder.Core.Data;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>Vertical list of sections with group captions (like a settings app): the chosen one has an accent bar.</summary>
internal sealed class SideNav : Control
{
    private readonly List<(string? Group, string Name)> _items = new();
    private readonly HashSet<string> _hidden = new();
    private readonly List<(string Name, Rectangle Box)> _boxes = new();
    private string? _selected, _hover;
    public event Action<string>? Selected;
    public string? Current => _selected;

    public SideNav()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Width = 210;
        Cursor = Cursors.Hand;
    }

    public void Clear() { _items.Clear(); _hidden.Clear(); _selected = null; Invalidate(); }
    public void Add(string name, string? group = null) { _items.Add((group, name)); Invalidate(); }
    public bool Has(string name) => _items.Any(i => i.Name == name);

    public void Select(string name)
    {
        if (!Has(name)) name = _items.FirstOrDefault().Name;
        if (name == null) return;
        _selected = name;
        Invalidate();
        Selected?.Invoke(name);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var h = _boxes.FirstOrDefault(b => b.Box.Contains(e.Location)).Name;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = null; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (_boxes.FirstOrDefault(b => b.Box.Contains(e.Location)).Name is { } hit) Select(hit);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        _boxes.Clear();
        int y = 8;
        string? lastGroup = null;
        foreach (var (group, name) in _items)
        {
            if (group != null && group != lastGroup)
            {
                y += lastGroup == null && y == 8 ? 0 : 10;
                TextRenderer.DrawText(g, group.ToUpperInvariant(), Theme.Body, new Rectangle(14, y, Width - 20, 22), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += 24;
            }
            lastGroup = group ?? lastGroup;
            var box = new Rectangle(6, y, Width - 14, 34);
            _boxes.Add((name, box));
            bool on = name == _selected;
            if (on || name == _hover)
                using (var b = new SolidBrush(on ? Theme.SelectedRow : Color.FromArgb(Theme.Dark ? 30 : 14, Theme.Text))) g.FillRectangle(b, box);
            if (on) using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, box.X, box.Y + 8, 3, box.Height - 16);
            TextRenderer.DrawText(g, name, on ? Theme.BodyStrong : Theme.Body, new Rectangle(box.X + 14, box.Y, box.Width - 16, box.Height),
                Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            y += 36;
        }
        using var line = new Pen(Theme.CardBorder);
        g.DrawLine(line, Width - 1, 0, Width - 1, Height);
    }
}

/// <summary>A form: captions on the left, fields that use the width (up to a readable maximum) on the right.</summary>
internal sealed class FormGrid : TableLayoutPanel
{
    public const int FieldMax = 520;

    public FormGrid()
    {
        ColumnCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AutoSize = false;
        Margin = Padding.Empty;
    }

    /// <summary>A caption and its field (the field stretches up to <see cref="FieldMax"/>).</summary>
    public FormGrid Row(string caption, Control field, bool stretch = true)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 9, 8, 4), Anchor = AnchorStyles.Left | AnchorStyles.Top };
        field.Margin = new Padding(0, 4, 0, 4);
        if (stretch) { field.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; field.MaximumSize = new Size(FieldMax, field.MaximumSize.Height); }
        else field.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        Controls.Add(label, 0, RowCount);
        Controls.Add(field, 1, RowCount);
        RowCount++;
        return this;
    }

    /// <summary>A line across both columns (a choice, a note, a heading).</summary>
    public FormGrid Line(Control c, int top = 4)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        c.Margin = new Padding(0, top, 0, 4);
        c.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        Controls.Add(c, 0, RowCount);
        SetColumnSpan(c, 2);
        RowCount++;
        return this;
    }

    /// <summary>A small heading inside a section ("Address", "DNS").</summary>
    public FormGrid Heading(string text) => Line(new Label { Text = text, AutoSize = true, Font = Theme.BodyStrong }, top: 14);

    public void FitTo(int width)
    {
        Width = width;
        foreach (Control c in Controls)
            if (c is Label { AutoSize: true } l && GetColumnSpan(c) == 2) l.MaximumSize = new Size(width, 0);
        Height = GetPreferredSize(new Size(width, 0)).Height + 4;
    }
}

/// <summary>
/// The device view's Configure tab: a settings tool for any device, without its web page.
/// - Name &amp; notes (every device): how it is named and described in Camera Finder.
/// - Cameras (ONVIF, with the camera's login): General, Network, Date &amp; time, Video, Picture, read from the camera
///   and saved back section by section.
/// - Switches, routers, printers… (SNMP): their name, location and contact.
/// - Web page: everything else, in the device's own page.
/// Sections are listed on the left; the form uses the width on the right; Save sits in a bar at the bottom.
/// </summary>
internal sealed class ConfigureView : Panel
{
    private readonly Func<CameraTarget?> _target;
    private readonly Func<DeviceTools?> _tools;
    private readonly Action<Device, IPAddress> _moved;
    private readonly Action<Device> _openWeb, _openCompat;
    private Device? _device;
    private CameraSettings? _cs;
    private SnmpSystemInfo? _sys;
    private bool _camLoaded, _snmpLoaded, _busy;

    private readonly SideNav _nav = new() { Dock = DockStyle.Left };
    private readonly Label _title = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _about = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 8, 24, 16) };
    private readonly FlowLayoutPanel _head = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24, 16, 24, 4) };
    private readonly Panel _bar = new() { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(24, 10, 24, 10) };
    private readonly FluentButton _save = new() { Text = "Save to device", Primary = true, MinimumSize = new Size(130, 34) };
    private readonly FluentButton _undo = new() { Text = "Undo changes", MinimumSize = new Size(120, 34) };
    private readonly FluentButton _reload = new() { Text = "Read again", MinimumSize = new Size(100, 34) };
    private readonly Label _result = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Dictionary<string, FormGrid> _forms = new();

    // Sections
    private const string Notes = "Name & notes", General = "General", Network = "Network", Time = "Date & time", Video = "Video",
        Picture = "Picture", Users = "Users & passwords", SnmpSys = "System (SNMP)", Web = "Web page";
    private const string GroupApp = "In Camera Finder", GroupCamera = "Camera (ONVIF)", GroupSnmp = "Device (SNMP)", GroupMore = "More";

    // Name & notes
    private readonly TextBox _friendly = new(), _webUrl = new();
    private readonly TextBox _notes = new() { Multiline = true, Height = 110, ScrollBars = ScrollBars.Vertical };
    // Camera: general
    private readonly TextBox _name = new(), _location = new(), _hostname = new();
    private readonly Label _identity = Info();
    // Camera: network
    private readonly RadioButton _fixedIp = new() { Text = "Fixed address", AutoSize = true }, _dhcp = new() { Text = "Automatic (DHCP)", AutoSize = true };
    private readonly TextBox _ip = new(), _mask = new(), _gateway = new(), _dns = new();
    private readonly CheckBox _dnsDhcp = new() { Text = "DNS servers from DHCP", AutoSize = true };
    private readonly Label _ports = Info();
    // Camera: time
    private readonly RadioButton _ntp = new() { Text = "From a time server (NTP) - stays right", AutoSize = true }, _manual = new() { Text = "Set to this laptop's time when saved", AutoSize = true };
    private readonly TextBox _ntpServer = new();
    private readonly ComboBox _zone = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Label _clock = Info();
    // Camera: video
    private readonly ComboBox _stream = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _resolution = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _fps = Num(), _bitrate = Num(), _gov = Num();
    private readonly Label _encoding = Info();
    // Camera: picture
    private readonly TrackBar _brightness = Slider(), _saturation = Slider(), _contrast = Slider(), _sharpness = Slider();
    private readonly ComboBox _dayNight = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _wdr = new() { Text = "Wide dynamic range (bright windows, doorways)", AutoSize = true };
    private readonly CheckBox _blc = new() { Text = "Backlight compensation", AutoSize = true };
    // Camera: users and passwords
    private readonly FluentListView _users = Ui.Table(("User", 60), ("Level", 40));
    private readonly TextBox _newPass = new() { UseSystemPasswordChar = true }, _newPass2 = new() { UseSystemPasswordChar = true };
    private readonly Label _passCheck = Info();
    private List<OnvifUser>? _userList;
    private bool _usersLoaded;
    /// <summary>A camera password was changed: the device and the user's new login.</summary>
    public event Action<Device, Credentials>? PasswordChanged;
    // SNMP
    private readonly TextBox _sysName = new(), _sysLocation = new(), _sysContact = new(), _readCommunity = new();
    private readonly TextBox _writeCommunity = new() { UseSystemPasswordChar = true };
    private readonly Label _sysInfo = Info();
    // Web page
    private readonly FluentButton _openWebBtn = new() { Text = "Open web page", Primary = true, MinimumSize = new Size(140, 34) };
    private readonly FluentButton _compatBtn = new() { Text = "Open in compatibility mode", MinimumSize = new Size(200, 34) };

    /// <summary>A device's change history, newest first (null: no history kept).</summary>
    public Func<Device, IReadOnlyList<CameraFinder.Core.Data.DeviceChange>>? History { get; set; }
    private readonly FluentCard _historyCard = new() { Dock = DockStyle.Right, Width = 290, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(12, 0, 0, 0) };
    private readonly Label _history = new() { AutoSize = true, MaximumSize = new Size(250, 0) };
    private readonly System.Windows.Forms.Timer _historyTimer = new() { Interval = 3000 };
    private string? _historyKey;

    private void ShowHistory()
    {
        if (_target()?.Device is not { } d || History == null) { _history.Text = ""; return; }
        IReadOnlyList<CameraFinder.Core.Data.DeviceChange> list;
        try { list = History(d); } catch (Exception) { return; }
        string key = d.Ip + "|" + string.Join("|", list.Select(c => c.Time.Ticks));
        if (key == _historyKey) return;
        _historyKey = key;
        _history.Text = list.Count == 0 ? "No changes recorded for this device yet."
            : string.Join("\n\n", list.Take(12).Select(c =>
                $"{c.Text}\n{(c.Time.Date == DateTime.Today ? "Today " + c.Time.ToString("HH:mm") : c.Time.ToString("yyyy-MM-dd HH:mm"))}" +
                (c.Technician is { Length: > 0 } t ? " · " + t : "") + (c.Ip != d.Ip.ToString() ? $" · at {c.Ip}" : "")));
        _history.ForeColor = list.Count == 0 ? Theme.TextSecondary : Theme.Text;
    }

    public ConfigureView(Func<CameraTarget?> target, Func<DeviceTools?> tools, Action<Device, IPAddress> moved, Action<Device> openWeb, Action<Device> openCompat)
    {
        _target = target;
        _tools = tools;
        _moved = moved;
        _openWeb = openWeb;
        _openCompat = openCompat;

        _forms[Notes] = new FormGrid()
            .Row("Name", _friendly).Row("Web page address", _webUrl).Row("Notes", _notes)
            .Line(Hint("Saved in Camera Finder (Device Manager → Saved devices), not on the device. The name shows in the device list."));
        _forms[General] = new FormGrid()
            .Row("Camera name", _name).Row("Location", _location).Row("Host name", _hostname).Line(_identity)
            .Line(Hint("The camera name and location are what recorders and VMS software see over ONVIF."));
        var mode = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        mode.Controls.AddRange(new Control[] { _fixedIp, _dhcp });
        _forms[Network] = new FormGrid()
            .Heading("Address").Line(mode).Row("IP address", _ip).Row("Subnet mask", _mask).Row("Gateway", _gateway)
            .Heading("DNS").Line(_dnsDhcp).Row("DNS servers", _dns).Line(_ports)
            .Line(Hint("A new IP address takes effect straight away; Camera Finder follows the camera to it."));
        foreach (var (n, _) in OnvifAdmin.TimeZones) _zone.Items.Add(n);
        _forms[Time] = new FormGrid()
            .Line(_clock).Line(_ntp).Row("Time server", _ntpServer).Line(_manual).Row("Time zone", _zone)
            .Line(Hint("Most recorders are time servers: use the recorder's IP address so every camera keeps the same time."));
        _forms[Video] = new FormGrid()
            .Row("Stream", _stream).Line(_encoding).Row("Resolution", _resolution).Row("Frame rate (fps)", _fps, stretch: false)
            .Row("Max bitrate (kbit/s)", _bitrate, stretch: false).Row("Key frame every (frames)", _gov, stretch: false)
            .Line(Hint("1080p at 15 fps needs about 2-4 Mbit/s. A key frame every 1-2 seconds (frame rate × 2) keeps recordings easy to search."));
        foreach (var t in new[] { "Auto (switches by itself)", "Day (colour)", "Night (black and white)" }) _dayNight.Items.Add(t);
        _forms[Picture] = new FormGrid()
            .Row("Brightness", SliderRow(_brightness)).Row("Colour", SliderRow(_saturation)).Row("Contrast", SliderRow(_contrast)).Row("Sharpness", SliderRow(_sharpness))
            .Row("Day / night", _dayNight).Line(_wdr).Line(_blc).Line(Hint("Changes show in Live view once saved."));
        _users.Height = 150;
        _users.MinimumSize = new Size(200, 150);
        _forms[Users] = new FormGrid()
            .Row("Users", _users).Row("New password", _newPass).Row("Type it again", _newPass2).Line(_passCheck)
            .Line(Hint("Pick a user, type the new password twice and press Save to device. When it is the login Camera Finder uses, " +
                       "the new password is saved for this camera. At least 8 characters, letters and numbers; cameras may have stricter rules."));
        _forms[SnmpSys] = new FormGrid()
            .Line(_sysInfo).Row("Name", _sysName).Row("Location", _sysLocation).Row("Contact", _sysContact)
            .Heading("Communities").Row("Read community", _readCommunity).Row("Write community", _writeCommunity)
            .Line(Hint("Changes need the device's SNMP write community (set in its web page). Camera Finder never guesses it."));
        var webButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        webButtons.Controls.AddRange(new Control[] { _openWebBtn, _compatBtn });
        _forms[Web] = new FormGrid()
            .Line(new Label { Text = "Everything Camera Finder cannot set for this device is in its own web page: users and passwords, " +
                "firmware, recording schedules, events and alarms, and the maker's own features.", AutoSize = true })
            .Line(webButtons, top: 12)
            .Line(Hint("Compatibility mode is for pages that ask for an old video plugin (webplugin.exe, ActiveX)."));

        foreach (var f in _forms.Values) { f.Visible = false; _body.Controls.Add(f); f.Location = new Point(_body.Padding.Left, _body.Padding.Top); }
        _head.Controls.AddRange(new Control[] { _title, _about, _status });
        var barButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        barButtons.Controls.AddRange(new Control[] { _reload, _undo, _save });
        _bar.Controls.Add(_result);
        _bar.Controls.Add(barButtons);
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_body);
        right.Controls.Add(_bar);
        right.Controls.Add(_head);
        Controls.Add(right);
        Controls.Add(_nav);
        Controls.Add(_historyCard);
        _historyCard.Controls.Add(new Label { Text = "Change history", AutoSize = true, Font = Theme.BodyStrong, Margin = new Padding(0, 0, 0, 6) });
        _historyCard.Controls.Add(_history);
        _historyCard.Controls.Add(new Label { Text = "Changes made with Camera Finder, on this laptop. Kept by the device's MAC address, so moving it to a new address keeps its history.",
            AutoSize = true, MaximumSize = new Size(250, 0), Tag = "secondary", Font = Theme.Small, Margin = new Padding(0, 10, 0, 0) });
        _historyTimer.Tick += (_, _) => { if (Visible) ShowHistory(); };
        VisibleChanged += (_, _) => { if (Visible) { ShowHistory(); _historyTimer.Start(); } else _historyTimer.Stop(); };

        _nav.Selected += ShowSection;
        _body.Resize += (_, _) => FitForm();
        _save.Click += async (_, _) => await SaveAsync();
        _undo.Click += (_, _) => { FillAll(); _newPass.Text = _newPass2.Text = ""; _result.ForeColor = Theme.TextSecondary; _result.Text = "Back to what the device has."; };
        _reload.Click += async (_, _) => await LoadSectionAsync(force: true);
        _stream.SelectedIndexChanged += (_, _) => FillEncoder();
        _fixedIp.CheckedChanged += (_, _) => { _ip.Enabled = _mask.Enabled = _gateway.Enabled = _fixedIp.Checked; };
        _ntp.CheckedChanged += (_, _) => _ntpServer.Enabled = _ntp.Checked;
        _dnsDhcp.CheckedChanged += (_, _) => _dns.Enabled = !_dnsDhcp.Checked;
        _newPass.TextChanged += (_, _) => CheckPassword();
        _newPass2.TextChanged += (_, _) => CheckPassword();
        _users.SelectedIndexChanged += (_, _) => CheckPassword();
        _openWebBtn.Click += (_, _) => { if (_device != null) _openWeb(_device); };
        _compatBtn.Click += (_, _) => { if (_device != null) _openCompat(_device); };
        Clear();
    }

    public void ApplyTheme()
    {
        _title.Font = new Font(Theme.Subtitle.FontFamily, 13F, FontStyle.Bold);
        _bar.BackColor = Theme.Card;
        _nav.Invalidate();
    }

    // ---------- layout helpers ----------

    private static Label Info() => new() { AutoSize = true, Tag = "secondary" };
    private static Label Hint(string t) => new() { Text = t, AutoSize = true, Tag = "secondary" };
    private static NumericUpDown Num() => new() { Width = 120, Maximum = 100000 };
    private static TrackBar Slider() => new() { TickStyle = TickStyle.None, Minimum = 0, Maximum = 100, AutoSize = false, Height = 30, Dock = DockStyle.Fill };

    private static Control SliderRow(TrackBar t)
    {
        var value = new Label { AutoSize = false, Width = 44, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight };
        t.Tag = value;
        t.ValueChanged += (_, _) => value.Text = t.Enabled ? t.Value.ToString() : "-";
        var p = new Panel { Height = 32 };
        p.Controls.Add(t);
        p.Controls.Add(value);
        return p;
    }

    private void FitForm()
    {
        int w = Math.Max(300, Math.Min(_body.ClientSize.Width - _body.Padding.Horizontal, 760));
        foreach (var f in _forms.Values.Where(f => f.Visible)) f.FitTo(w);
        foreach (var l in new[] { _about, _status }) l.MaximumSize = new Size(Math.Max(300, _head.ClientSize.Width - _head.Padding.Horizontal), 0);
    }

    // ---------- device ----------

    /// <summary>The device shown changed (or was checked again): forget what was read and list its sections.</summary>
    public void Clear()
    {
        _device = _target()?.Device;
        _cs = null;
        _sys = null;
        _userList = null;
        _camLoaded = _snmpLoaded = _usersLoaded = false;
        _newPass.Text = _newPass2.Text = "";
        string? keep = _nav.Current;
        _nav.Clear();
        _result.Text = "";
        if (_device is not { } d) { _title.Text = "Configure"; _about.Text = "Select a device."; _status.Text = ""; return; }
        bool camera = d.Kind == DeviceKind.Camera;
        _nav.Add(Notes, GroupApp);
        if (camera) foreach (var s in new[] { General, Network, Time, Video, Picture, Users }) _nav.Add(s, GroupCamera);
        else _nav.Add(SnmpSys, GroupSnmp);
        _nav.Add(Web, GroupMore);
        _nav.Select(keep != null && _nav.Has(keep) ? keep : camera ? General : Notes);
    }

    /// <summary>Reads what the open section needs (once per device, unless forced).</summary>
    public Task LoadAsync(bool force = false) => LoadSectionAsync(force);

    /// <summary>The camera's settings have been read.</summary>
    public bool HasSettings => _cs != null;

    private bool IsCameraSection(string s) => s is General or Network or Time or Video or Picture;
    // (Users is read and saved on its own: ONVIF GetUsers / SetUser.)

    private async void ShowSection(string name)
    {
        foreach (var (n, f) in _forms) f.Visible = n == name;
        _title.Text = name;
        _about.Text = name switch
        {
            Notes => "How this device is named and described in Camera Finder.",
            General => "The camera's name, location and host name.",
            Network => "The camera's IP address, subnet, gateway and DNS.",
            Time => "Where the camera gets its time, and its time zone.",
            Video => "Resolution, frame rate and bitrate of each stream.",
            Picture => "Brightness, colour, day/night and backlight.",
            Users => "The camera's user accounts, and a new password for one of them.",
            SnmpSys => "The name, location and contact that switches, routers and printers share over SNMP.",
            _ => "The device's own web page, for everything else.",
        };
        bool editable = name != Web;
        _save.Visible = _undo.Visible = editable;
        _reload.Visible = name != Notes && name != Web;
        _result.Text = "";
        FitForm();
        await LoadSectionAsync(false);
    }

    private async Task LoadSectionAsync(bool force)
    {
        string? section = _nav.Current;
        if (section == null || _target() is not { } t) return;
        if (section == Notes) { FillNotes(); SetEnabled(true); _status.Text = ""; return; }
        if (section == Web) { _status.Text = ""; return; }
        if (_busy) return;
        if (section == Users)
        {
            if (_usersLoaded && !force) { SetEnabled(_userList != null); return; }
            _busy = true;
            Status(StatusLevel.Checking, $"Reading the users of {t.Name} (ONVIF)…");
            SetEnabled(false);
            try
            {
                var (list, problem) = await Task.Run(() => OnvifAdmin.GetUsersAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, CancellationToken.None));
                if (_target()?.Device != t.Device) return;
                _userList = list;
                _usersLoaded = true;
                FillUsers(t);
                if (list == null) Status(StatusLevel.Attention, (problem ?? "The camera did not list its users.") + " Users need an administrator login (Log in).");
                else Status(StatusLevel.Good, $"{list.Count} user{(list.Count == 1 ? "" : "s")} on the camera.");
            }
            catch (Exception ex) { Status(StatusLevel.Problem, "Could not read the users: " + ex.Message); }
            finally { _busy = false; SetEnabled(_userList != null); }
            return;
        }
        if (IsCameraSection(section))
        {
            if (_camLoaded && !force) { SetEnabled(_cs != null); return; }
            _busy = true;
            Status(StatusLevel.Checking, $"Reading the settings of {t.Name} (ONVIF)…");
            SetEnabled(false);
            try
            {
                var (cs, problem) = await Task.Run(() => OnvifAdmin.ReadSettingsAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, CancellationToken.None));
                if (_target()?.Device != t.Device) return;
                _cs = cs;
                _camLoaded = true;
                if (cs == null) { Status(StatusLevel.Attention, problem ?? "The camera did not share its settings."); return; }
                FillCamera(cs);
                Status(StatusLevel.Good, $"Read from the camera{(t.Login != null ? $" with the login \"{t.Login.User}\"" : "")}." +
                    (cs.Missing.Count > 0 ? $" Not shared by this camera: {string.Join(", ", cs.Missing.Distinct())}." : ""));
            }
            catch (Exception ex) { Status(StatusLevel.Problem, "Could not read the settings: " + ex.Message); }
            finally { _busy = false; SetEnabled(_cs != null); }
        }
        else if (section == SnmpSys)
        {
            if (_snmpLoaded && !force) { SetEnabled(_sys != null); return; }
            if (_tools() is not { } tools) return;
            if (!tools.SnmpEnabled()) { Status(StatusLevel.Info, "SNMP is turned off in Settings."); SetEnabled(false); return; }
            _busy = true;
            Status(StatusLevel.Checking, "Asking the device over SNMP…");
            SetEnabled(false);
            try
            {
                var communities = (_readCommunity.Text.Trim() is { Length: > 0 } typed ? new[] { typed } : Array.Empty<string>()).Concat(tools.Communities()).ToList();
                var sys = await Task.Run(() => SnmpSystem.ReadAsync(tools.Snmp, t.Device.Ip, communities, t.Source, CancellationToken.None));
                if (_target()?.Device != t.Device) return;
                _sys = sys;
                _snmpLoaded = true;
                if (sys == null)
                {
                    Status(StatusLevel.Info, $"The device did not answer SNMP with the read community \"{string.Join("\", \"", communities.Distinct())}\". " +
                        "Enter its read community and press Read again, or use its web page.");
                    _readCommunity.Enabled = true;
                    return;
                }
                FillSnmp(sys);
                Status(StatusLevel.Good, "Read from the device over SNMP.");
            }
            catch (Exception ex) { Status(StatusLevel.Problem, "Could not read it: " + ex.Message); }
            finally { _busy = false; SetEnabled(_sys != null); _readCommunity.Enabled = true; }
        }
    }

    private void SetEnabled(bool on)
    {
        if (_nav.Current is { } s && _forms.TryGetValue(s, out var f)) f.Enabled = on || s == SnmpSys;
        if (_nav.Current == SnmpSys)
            foreach (var c in new Control[] { _sysName, _sysLocation, _sysContact, _writeCommunity }) c.Enabled = on;
        _save.Enabled = _undo.Enabled = on;
    }

    private void Status(StatusLevel level, string text)
    {
        _status.ForeColor = level switch { StatusLevel.Good => Theme.Good, StatusLevel.Attention => Theme.Warn, StatusLevel.Problem => Theme.Bad, _ => Theme.TextSecondary };
        _status.Text = text;
        FitForm();
    }

    // ---------- filling ----------

    private void FillAll()
    {
        FillNotes();
        if (_cs != null) FillCamera(_cs);
        if (_sys != null) FillSnmp(_sys);
    }

    private void FillUsers(CameraTarget t)
    {
        _users.BeginUpdate();
        _users.Items.Clear();
        foreach (var u in _userList ?? new List<OnvifUser>())
        {
            var item = Ui.Item(u, u.Name, u.Level + (t.Login?.User == u.Name ? "  (Camera Finder logs in as this user)" : ""));
            _users.Items.Add(item);
            if (t.Login?.User == u.Name) item.Selected = true;
        }
        if (_users.SelectedItems.Count == 0 && _users.Items.Count > 0) _users.Items[0].Selected = true;
        _users.EndUpdate();
        CheckPassword();
    }

    private OnvifUser? PickedUser() => _users.SelectedItems.Count == 1 ? _users.SelectedItems[0].Tag as OnvifUser : null;

    private string? PasswordIssue()
    {
        if (PickedUser() is not { } u) return "Pick a user.";
        if (_newPass.Text.Length == 0) return "";
        if (OnvifAdmin.PasswordProblem(u.Name, _newPass.Text) is { } why) return why;
        if (_newPass.Text != _newPass2.Text) return _newPass2.Text.Length == 0 ? "Type it again below." : "The two passwords are not the same.";
        return null;
    }

    private void CheckPassword()
    {
        var issue = PasswordIssue();
        _passCheck.Text = issue switch { null => "✓ Ready to save.", "" => "", _ => issue };
        _passCheck.ForeColor = issue == null ? Theme.Good : Theme.TextSecondary;
    }

    private void FillNotes()
    {
        if (_device is not { } d || _tools() is not { } tools) return;
        var p = tools.Profile?.Invoke(d);
        _friendly.Text = p?.FriendlyName ?? "";
        _webUrl.Text = p?.WebUrl ?? d.WebUrl ?? "";
        _notes.Text = p?.Notes ?? "";
    }

    private void FillSnmp(SnmpSystemInfo s)
    {
        _sysInfo.Text = string.Join("  ·  ", new[] { s.Description, s.Uptime is { } u ? $"running for {CameraTools.Human(u)}" : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
        _sysName.Text = s.Name ?? "";
        _sysLocation.Text = s.Location ?? "";
        _sysContact.Text = s.Contact ?? "";
        _readCommunity.Text = s.Community;
    }

    private void FillCamera(CameraSettings cs)
    {
        _name.Text = cs.Name ?? "";
        _location.Text = cs.Location ?? "";
        _hostname.Text = cs.Hostname ?? "";
        _identity.Text = string.Join("  ·  ", new[] { cs.Manufacturer, cs.Model, cs.Firmware != null ? "firmware " + cs.Firmware : null, cs.Serial != null ? "serial " + cs.Serial : null }
            .Where(x => !string.IsNullOrWhiteSpace(x)));

        var n = cs.Network;
        if (n?.Dhcp == true) _dhcp.Checked = true; else _fixedIp.Checked = true;
        _ip.Text = n?.Address?.ToString() ?? _device?.Ip.ToString() ?? "";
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
        FitForm();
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
        _resolution.SelectedItem = $"{e.Width} x {e.Height}";
        SetNum(_fps, e.FrameRate, e.FrameRateRange ?? (1, 60));
        SetNum(_bitrate, e.BitrateKbps, e.BitrateRange ?? (32, 32768));
        SetNum(_gov, e.GovLength, e.GovRange ?? (1, 400));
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
        if (_nav.Current is not { } section || _target() is not { } t || _busy) return;
        _busy = true;
        _save.Enabled = false;
        _result.ForeColor = Theme.TextSecondary;
        _result.Text = "Saving…";
        (bool Ok, string Message) r;
        IPAddress? movedTo = null;
        try
        {
            switch (section)
            {
                case Notes: r = SaveNotes(t); break;
                case Users: r = await SavePasswordAsync(t); break;
                case SnmpSys: r = await SaveSnmpAsync(t); break;
                default:
                    if (_cs is not { } cs) { r = (false, "Read the camera's settings first."); break; }
                    var c = await SaveCameraAsync(section, t, cs);
                    r = (c.Ok, c.Message);
                    if (section == Network && c.Ok && _fixedIp.Checked && IPAddress.TryParse(_ip.Text.Trim(), out var a) && !a.Equals(t.Device.Ip)) movedTo = a;
                    break;
            }
        }
        catch (Exception ex) { r = (false, ex.Message); }
        finally { _busy = false; _save.Enabled = true; }

        if (section != Users) _tools()?.Log($"{t.Device.Ip}: Configure ({section}): {r.Message}");
        _result.ForeColor = r.Ok ? Theme.Good : Theme.Bad;
        _result.Text = r.Message;
        if (movedTo != null) { _moved(t.Device, movedTo); return; }
        if (r.Ok && IsCameraSection(section) && section != Network) await LoadSectionAsync(force: true); // show what the camera kept
    }

    private (bool, string) SaveNotes(CameraTarget t)
    {
        if (_tools() is not { SaveProfile: { } save } tools) return (false, "Saving notes is not available here.");
        var d = t.Device;
        var existing = tools.Profile?.Invoke(d);
        var p = (existing ?? new DeviceProfile { Ip = d.Ip.ToString(), Mac = d.Mac }) with
        {
            FriendlyName = Blank(_friendly.Text), WebUrl = Blank(_webUrl.Text), Notes = Blank(_notes.Text), Saved = true,
            Vendor = existing?.Vendor ?? d.Vendor, Model = existing?.Model ?? d.Model ?? d.Name, Hostname = existing?.Hostname ?? d.Hostname,
            Category = existing?.Category ?? (d.Category == DeviceCategory.Unknown ? null : Device.CategoryName(d.Category)),
        };
        try { save(p); return (true, "Saved in Camera Finder (Saved devices)."); }
        catch (ArgumentException ex) { return (false, ex.Message); }
    }

    private async Task<(bool, string)> SavePasswordAsync(CameraTarget t)
    {
        if (PasswordIssue() is { } issue) return (false, issue.Length > 0 ? issue : "Type the new password.");
        var u = PickedUser()!;
        string pw = _newPass.Text;
        if (MessageBox.Show(FindForm(), $"Change the password of \"{u.Name}\" on {t.Name}?\n\nRecorders and software that log in as \"{u.Name}\" " +
                "need the new password too, or they lose the camera.", "Change password", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return (false, "Not changed.");
        var r = await Task.Run(() => OnvifAdmin.SetPasswordAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, u.Name, pw, CancellationToken.None));
        _tools()?.Log($"{t.Device.Ip}: change password of \"{u.Name}\": {r.Message}");
        if (r.Ok)
        {
            _newPass.Text = _newPass2.Text = "";
            if (t.Login?.User == u.Name) PasswordChanged?.Invoke(t.Device, new Credentials(u.Name, pw));
        }
        return (r.Ok, r.Message + (r.Ok && t.Login?.User == u.Name ? " Camera Finder now uses the new password for this camera." : ""));
    }

    private async Task<(bool, string)> SaveSnmpAsync(CameraTarget t)
    {
        if (_sys is not { } sys) return (false, "Read the device over SNMP first.");
        if (_tools()?.Snmp is not SnmpClient snmp) return (false, "Changing SNMP settings is not available in the demo.");
        string write = _writeCommunity.Text;
        if (write.Length == 0) return (false, "Enter the device's SNMP write community.");
        string? why = await Task.Run(() => SnmpSystem.SaveAsync(snmp, t.Device.Ip, write, sys,
            Blank(_sysName.Text), Blank(_sysLocation.Text), Blank(_sysContact.Text), t.Source, CancellationToken.None));
        if (why != null) return (false, "Not saved: " + why + ".");
        _sys = sys with { Name = Blank(_sysName.Text), Location = Blank(_sysLocation.Text), Contact = Blank(_sysContact.Text) };
        return (true, "Saved to the device.");
    }

    private async Task<OnvifChangeResult> SaveCameraAsync(string section, CameraTarget t, CameraSettings cs)
    {
        switch (section)
        {
            case General:
                return await Task.Run(() => OnvifAdmin.SaveGeneralAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs,
                    Blank(_name.Text), Blank(_location.Text), Blank(_hostname.Text), CancellationToken.None));
            case Network:
                return await SaveNetworkAsync(t, cs);
            case Time:
            {
                string? tz = OnvifAdmin.TimeZones.FirstOrDefault(z => z.Name == _zone.Text).Tz ?? Blank(_zone.Text);
                string? server = _ntp.Checked ? Blank(_ntpServer.Text) : null;
                if (_ntp.Checked && server == null) return new(false, "Enter the time server's address.");
                return await Task.Run(() => OnvifAdmin.SaveTimeAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, server, tz, cs.DaylightSavings, CancellationToken.None));
            }
            case Video:
            {
                if (Encoder() is not { } e || cs.MediaUrl == null) return new(false, "This camera did not share its video settings.");
                var parts = (_resolution.Text ?? "").Split('x', StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h)) { e.Width = w; e.Height = h; }
                if (_fps.Enabled) e.FrameRate = (int)_fps.Value;
                if (_bitrate.Enabled) e.BitrateKbps = (int)_bitrate.Value;
                if (_gov.Enabled) e.GovLength = (int)_gov.Value;
                return await Task.Run(() => OnvifAdmin.SaveEncoderAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs.MediaUrl, e, CancellationToken.None));
            }
            default:
            {
                if (cs.Image == null || cs.ImagingUrl == null || cs.VideoSourceToken == null) return new(false, "This camera did not share its picture settings.");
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
                return await Task.Run(() => OnvifAdmin.SaveImageAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, cs.ImagingUrl, cs.VideoSourceToken, edited, CancellationToken.None));
            }
        }
    }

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
