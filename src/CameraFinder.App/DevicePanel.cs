using System.Drawing.Drawing2D;
using System.Net;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>What the panel needs from the main window for the current scan (real network or demo site).</summary>
internal sealed class DeviceTools
{
    /// <summary>Makes the device reachable; mayJoin = allowed to add a temporary IP.</summary>
    public required Func<Device, bool, Task<WebPageResult>> Reach { get; init; }
    /// <summary>Is this laptop address a temporary one (added with skipassource)?</summary>
    public required Func<IPAddress?, bool> IsTemporary { get; init; }
    public required Func<HealthCheck> Health { get; init; }
    public required ILiveStreamSource Live { get; init; }
    public CredentialStore? Store { get; init; }
    /// <summary>Login the demo cameras accept.</summary>
    public Credentials? DemoLogin { get; init; }
    public required Func<bool> SafeMode { get; init; }
    public required Action<string> Log { get; init; }

    /// <summary>Managed switches of this site (found once per scan over SNMP).</summary>
    public required SwitchDirectory Switches { get; init; }
    /// <summary>Addresses to ask whether they are a switch: every device found by the scan.</summary>
    public required Func<IEnumerable<IPAddress>> SwitchCandidates { get; init; }
    /// <summary>Laptop address to ask a device from, or null when it is not reachable without adding an address.</summary>
    public required Func<IPAddress, IPAddress?> SourceFor { get; init; }
    /// <summary>SNMP read communities to try, the saved one first.</summary>
    public required Func<IReadOnlyList<string>> Communities { get; init; }
    public Action<string>? SaveCommunity { get; init; }
    /// <summary>Settings: also try the last login that worked on another camera of this site.</summary>
    public Func<bool> ReuseSiteLogin { get; init; } = () => false;
    /// <summary>The login saved for the current customer site (Sites), tried after the device's own.</summary>
    public Func<Credentials?> SiteLogin { get; init; } = () => null;
    /// <summary>A login worked on a device of the current site: the site keeps it when it has none yet.</summary>
    public Action<Credentials>? SiteLoginWorked { get; init; }
    /// <summary>Saved name and notes of a device, for the Details tab.</summary>
    public Func<Device, CameraFinder.Core.Data.DeviceProfile?>? Profile { get; init; }
    /// <summary>Saves a device's name and notes (Configure → Name &amp; notes) in the inventory.</summary>
    public Action<CameraFinder.Core.Data.DeviceProfile>? SaveProfile { get; init; }
    /// <summary>SNMP for Configure → System (switches, routers, printers).</summary>
    public ISnmpClient Snmp { get; init; } = new SnmpClient();
    /// <summary>Settings: SNMP turned on (the switch-port lookup asks switches over SNMP only then).</summary>
    public Func<bool> SnmpEnabled { get; init; } = () => true;
}

/// <summary>
/// Everything about the selected device, filled in automatically when it is selected: who it is, its health
/// diagnosis, the bandwidth its video stream is using right now (live graph), the ffmpeg stream check, and a button to
/// its web page. Selecting another device stops the checks for this one.
/// </summary>
internal sealed class DevicePanel : Panel
{
    public event Action<Device>? OpenWebPage;
    /// <summary>Open web page ▾: with HTTPS (true, false) or in the technician's own browser (false, true).</summary>
    public event Action<Device, bool, bool>? OpenWebPageWith;
    public event Action<Device, IPAddress?>? PingRequested;
    public event Action<Device, IPAddress?>? TraceRequested;
    /// <summary>The plain-language status of the device shown, once checked (for the device list's Status column).</summary>
    public event Action<Device, StatusSummary>? StatusChanged;
    /// <summary>Configure: the device's settings, on the Configure page.</summary>
    public event Action<Device>? ConfigureRequested;
    /// <summary>A device's change history (Configure shows it beside the settings).</summary>
    public Func<Device, IReadOnlyList<CameraFinder.Core.Data.DeviceChange>>? HistoryFor { set => _settings.History = value; }
    /// <summary>Configure → Web page → compatibility mode (old camera plugins).</summary>
    public event Action<Device>? CompatibilityRequested;
    /// <summary>The live measurements and full diagnosis of the device shown (video bandwidth, delay, switch port,
    /// path, diagnosis text): the Health tab.</summary>
    private Control DeviceMeasurements { get; set; } = null!;
    /// <summary>The session log's lines about a device (bottom of its Health tab).</summary>
    public Func<Device, string>? LogFor { get; set; }
    /// <summary>The camera took a new address (Change IP address): find it there.</summary>
    public event Action<Device, IPAddress>? AddressChanged;

    // Stream addresses typed in by hand, per device IP (cameras with ONVIF off, phones, encoders...).
    private static readonly Dictionary<string, string> CustomUrls = new();
    /// <summary>Stream addresses found automatically (asked the camera), per device, for this session.</summary>
    private static readonly Dictionary<string, string> FoundUrls = new();

    // Logins a camera refused this session, per service (ONVIF and video keep separate users on many cameras): never
    // retried automatically on that service, so clicking through cameras cannot lock accounts.
    private static readonly LoginBook Logins = new();

    private readonly Label _title = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
    /// <summary>"Health 58 · Needs attention": the share of the device's checks that pass (a warning counts half).</summary>
    private readonly Chip _healthChip = new() { Pill = true, Visible = false, Margin = new Padding(12, 6, 0, 0) };
    private readonly Label _subtitle = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _state = new() { AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
    private readonly FluentButton _open = new() { Text = "Open web page", Primary = true, MinimumSize = new Size(140, 34) };
    private readonly FluentButton _again = new() { Text = "↻", MinimumSize = new Size(36, 32) };
    private readonly FluentButton _loginBtn = new() { Text = "Log in", MinimumSize = new Size(90, 34) };
    private readonly FluentButton _more = new() { Text = "More ▾", MinimumSize = new Size(90, 34) };
    private readonly ContextMenuStrip _moreMenu = new();
    private readonly FluentButton _openMore = new() { Text = "▾", MinimumSize = new Size(30, 34), Margin = new Padding(0, 3, 8, 3) };
    private readonly ContextMenuStrip _openMenu = new();
    private readonly FluentButton _toolsBtn = new() { Text = "Tools ▾", MinimumSize = new Size(90, 34) };
    private readonly ContextMenuStrip _toolsMenu = new();
    // Overview, right side: the newest live picture (if any), the key facts, and "All details".
    private readonly PictureBox _thumb = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Size = new Size(320, 180), Visible = false, Cursor = Cursors.Hand, Margin = new Padding(0, 2, 0, 10) };
    private readonly TableLayoutPanel _facts = new() { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
    private readonly LinkLabel _allDetails = new() { Text = "All details…", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    /// <summary>"All details…": the device's full details window.</summary>
    public event Action<Device>? DetailsRequested;
    private readonly ConfigureView _settings;
    private readonly FluentButton _copyDetails = new() { Text = "Copy details", MinimumSize = new Size(100, 30) };
    private readonly Label _measureTitle = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 6), Text = "Select a device to see its live measurements." };
    private readonly FluentButton _fixClock = new() { Text = "Fix clock", MinimumSize = new Size(100, 34), Visible = false };

    // Recorders: every channel, whether its camera sends video and whether it is recorded.
    private const string TabChannels = "Channels";
    private readonly FluentListView _channels = Ui.Table(("Ch", 8), ("Name", 30), ("Camera video", 22), ("Recording", 40));
    private readonly Label _channelsNote = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 4, 0, 6) };
    private readonly FluentButton _channelsAgain = new() { Text = "Check channels again", MinimumSize = new Size(150, 30) };
    private RecorderReport? _recorder;
    private bool _recorderChecking;

    // Plain-language status: one coloured sentence with what to do, and a line per area (connection, login, video…).
    private readonly StatusBanner _banner = new();
    private readonly StatusList _statusList = new();
    private readonly VideoState _vstate = new();
    private string? _progress;            // what the check is doing now
    private string? _checkError;          // the check itself failed
    private string? _reachProblem;        // why the laptop cannot talk to it yet
    private bool _checking;
    private bool _isCamera;
    private readonly TextBox _details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = false };
    // Tabs: Overview (plain words and the device's facts), Live view (cameras), Channels (recorders), Configure,
    // Health (checks, numbers, graphs and the full diagnosis) and Logs (the session log's lines about it).
    private readonly TabStrip _tabStrip = new();
    private readonly Dictionary<string, Control> _pages = new();
    private static string _lastTab = TabOverview;
    private const string TabOverview = "Overview", TabLive = "Live view", TabSettings = "Configure", TabHealth = "Health", TabTools = "Tools";
    /// <summary>Overview shows only the checks that need attention, unless the technician asks for all.</summary>
    private bool _allChecks;
    private readonly LinkLabel _checksToggle = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _allGood = new() { AutoSize = true, Visible = false, Margin = new Padding(0, 4, 0, 8), Text = "✓ Nothing needs attention. Every check that finished passed." };
    private readonly FlowLayoutPanel _shortcuts = new() { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 14) };
    private readonly Label _changeNote = new() { AutoSize = true, Tag = "secondary", MaximumSize = new Size(560, 0), Margin = new Padding(0, 6, 0, 0) };
    private readonly List<FluentButton> _changeButtons = new();
    private readonly TextBox _logs = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Height = 180, MinimumSize = new Size(100, 180) };
    private readonly Label _logTitle = Heading("Log for this device");
    private Control? _overviewAside;
    private readonly Label _healthOut = new() { AutoSize = true, Visible = false, Margin = new Padding(0, 4, 0, 6) };
    private readonly TextBox _checkPort = new() { Width = 60, Text = "80", PlaceholderText = "Port", Margin = new Padding(3, 4, 3, 3) };

    // Live view: the camera's picture, played by ffmpeg (no browser plugin needed).
    private readonly PictureBox _liveBox = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Height = 250, Margin = new Padding(0, 8, 0, 6) };
    private readonly Label _liveNote = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) };
    private readonly FluentButton _livePlay = new() { Text = "Play", Primary = true, MinimumSize = new Size(80, 32) };
    private readonly LiveInfoView _liveInfo = new();
    // Aids for aiming and focusing (Live view): a clip of the stream, the sharpness, the pixel density.
    private readonly FluentButton _liveRecord = new() { Text = "Record clip ▾", MinimumSize = new Size(120, 32), Icon = "record" };
    private readonly FluentButton _liveFocus = new() { Text = "Focus assist", MinimumSize = new Size(110, 32) };
    private readonly FluentButton _liveDensity = new() { Text = "Pixel density", MinimumSize = new Size(110, 32) };
    private readonly NumericUpDown _densityDistance = new() { Minimum = 1, Maximum = 300, Value = 10, Width = 64, DecimalPlaces = 0 };
    private readonly NumericUpDown _densityAngle = new() { Minimum = 5, Maximum = 180, Value = 90, Width = 64, DecimalPlaces = 0 };
    private readonly FlowLayoutPanel _densityRow = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 4, 0, 0) };
    private CancellationTokenSource? _recordCts;
    private bool _focusOn;
    private double _sharpness, _sharpPeak;
    private readonly FrameChart _frameChart = new() { Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0) };
    private readonly System.Windows.Forms.Timer _liveTimer = new() { Interval = 1000 };
    private readonly FluentButton _liveSnap = new() { Text = "Snapshot", MinimumSize = new Size(96, 32), Enabled = false };
    private byte[]? _lastJpeg; // the newest live picture, for Snapshot and the Overview picture
    private bool _thumbStale;
    private string? _factsKey;
    private readonly ComboBox _liveStream = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(6, 4, 3, 3) };
    private readonly FfmpegLivePreview? _preview = FfmpegLivePreview.Find();
    private CancellationTokenSource? _previewCts;
    private string? _workingUrl;          // the stream address that is known to play
    private int _framePending;
    private bool _previewStoppedByUser;

    private readonly FlowLayoutPanel _reachRow = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _reachNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 8, 6, 0) };
    private readonly FluentButton _join = new() { Text = "Add temporary IP" };

    private readonly FlowLayoutPanel _loginRow = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _loginNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 2) };
    private readonly TextBox _user = new() { Width = 170, PlaceholderText = "user", Margin = new Padding(0, 4, 3, 3) };
    private readonly TextBox _password = new() { Width = 170, PlaceholderText = "password", UseSystemPasswordChar = true, Margin = new Padding(3, 4, 3, 3) };
    private readonly FluentButton _useLogin = new() { Text = "Use", Primary = true, MinimumSize = new Size(60, 32) };

    private readonly Label _pathTitle = Heading("Path (trace)");
    private readonly Label _path = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _portTitle = Heading("Switch port bandwidth (SNMP)");
    private readonly Label _port = new() { AutoSize = true, MaximumSize = new Size(400, 0), Tag = "secondary", Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _portKbps = new() { AutoSize = true, Text = "", Margin = new Padding(0, 0, 0, 0) };
    private readonly Sparkline _portGraph = new() { Height = 56, Margin = new Padding(0, 2, 0, 4), Visible = false };
    private readonly FlowLayoutPanel _snmpRow = new() { AutoSize = true, WrapContents = true, Visible = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _snmpNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 2, 0, 2) };
    private readonly TextBox _community = new() { Width = 220, PlaceholderText = "SNMP community", Margin = new Padding(0, 4, 3, 3) };
    private readonly FluentButton _useCommunity = new() { Text = "Use", Primary = true, MinimumSize = new Size(60, 32) };
    private readonly Label _delayTitle = Heading("Live view delay");
    private readonly Label _delay = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _diagTitle = Heading("Diagnosis");
    private readonly Label _bwTitle = new() { Text = "Video stream", AutoSize = true, Margin = new Padding(0, 10, 8, 2) };
    // One status line for the whole video section: finding the address, connecting, playing, needs login, not found.
    private readonly Label _videoStatus = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 2, 0, 2) };
    // The address in use and where it came from, with a small link to change it.
    private readonly Label _urlText = new() { AutoSize = true, MaximumSize = new Size(330, 0), Tag = "secondary", Margin = new Padding(0, 0, 6, 0) };
    private readonly LinkLabel _changeUrl = new() { Text = "Change", AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
    private readonly FlowLayoutPanel _urlLine = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 4) };
    private readonly FluentButton _findUrl = new() { Text = "Find automatically", MinimumSize = new Size(120, 32) };
    private readonly ComboBox _streams = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Margin = new Padding(0, 0, 0, 0) };
    private readonly Label _kbps = new() { AutoSize = true, Text = "-", Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _bwDetails = new() { AutoSize = true, MaximumSize = new Size(400, 0), Tag = "secondary", Margin = new Padding(0, 0, 0, 4) };
    private readonly Sparkline _graph = new() { Height = 70, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 6) };
    private readonly FlowLayoutPanel _urlRow = new() { AutoSize = true, WrapContents = true, Visible = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _urlNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 2) };
    private readonly ComboBox _url = new() { Width = 460, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0, 4, 3, 3) };
    private readonly FluentButton _useUrl = new() { Text = "Use", Primary = true, MinimumSize = new Size(60, 32) };
    private readonly Label _video = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 2, 0, 8) };

    private readonly FluentButton _showDiagnosis = new() { Text = "Diagnosis", MinimumSize = new Size(80, 28), Primary = true };
    private readonly FluentButton _showEvents = new() { Text = "Events", MinimumSize = new Size(64, 28) };
    private readonly FluentButton _showRaw = new() { Text = "Data", MinimumSize = new Size(56, 28) };
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true };

    private static Label Heading(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 10, 0, 2) };

    private DeviceTools? _tools;
    private CancellationTokenSource? _portCts;
    private SwitchPortReport? _portReport;
    /// <summary>Errors the switch port counted since its monitoring started (for the lag test).</summary>
    private long _portErrorsTotal;
    private readonly FluentButton _lagRun = new() { Text = "Run the 30-second test", Primary = true, MinimumSize = new Size(190, 36), Margin = new Padding(0, 8, 10, 0) };
    private readonly Label _lagVerdict = new() { AutoSize = true, Font = Theme.BodyStrong, MaximumSize = new Size(760, 0), Margin = new Padding(0, 12, 0, 0) };
    private readonly Label _lagCauses = new() { AutoSize = true, MaximumSize = new Size(760, 0), Margin = new Padding(0, 6, 0, 0) };
    private CancellationTokenSource? _lagCts;
    private readonly List<LiveSample> _portHistory = new();
    private Device? _device;
    private CancellationTokenSource? _cts;      // the whole check for the current device
    private CancellationTokenSource? _liveCts;  // just the live bandwidth (restarted when another stream is picked)
    private HealthResult? _result;
    private HealthSnapshot? _snapshot;
    private WebPageResult? _reach;
    private Credentials? _login;      // given to ONVIF
    private Credentials? _videoLogin; // given to the RTSP stream (live bandwidth, delay, ffmpeg)
    private LiveStats? _live;
    private bool _streamFromLive;
    private int _view;
    private bool _waitingForScan;
    private bool _fillingStreams;
    private bool _searched;            // the automatic stream search has run for this check
    private string? _videoCheckUrl;    // the address ffmpeg was started on
    private string? _liveError;         // what the live stream said, so the ffmpeg line does not repeat it
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 350 };

    public DevicePanel()
    {
        Dock = DockStyle.Fill;
        _open.Margin = new Padding(0, 3, 0, 3);
        // Header: only the web page (and Fix clock when the clock is off). Everything else is on the Tools tab.
        var buttons = Flow(_open, _openMore, _fixClock);
        // Open web page ▾: the other ways to open it.
        _openMenu.Items.Add("Open with HTTPS", null, (_, _) => { if (_device != null) OpenWebPageWith?.Invoke(_device, true, false); });
        _openMenu.Items.Add("Open in my own browser", null, (_, _) => { if (_device != null) OpenWebPageWith?.Invoke(_device, false, true); });
        _openMenu.Items.Add("Compatibility mode (old camera plugins)", null, (_, _) => { if (_device != null) CompatibilityRequested?.Invoke(_device); });
        _openMore.Click += (_, _) => _openMenu.Show(_openMore, new Point(0, _openMore.Height));
        // Tools ▾: checks you run by hand. The results show on the Health tab or in their own window.
        _toolsMenu.Items.Add("Check again", null, (_, _) => { if (_device != null) Start(); });
        _toolsMenu.Items.Add(new ToolStripSeparator());
        _toolsMenu.Items.Add("Ping…", null, (_, _) => { if (_device != null) PingRequested?.Invoke(_device, null); });
        _toolsMenu.Items.Add("Trace the path…", null, (_, _) => { if (_device != null) TraceRequested?.Invoke(_device, null); });
        _toolsMenu.Items.Add("Check a port…", null, (_, _) => { if (_device != null) AskAndCheckPort(); });
        _toolsMenu.Items.Add("Open ports", null, (_, _) => { if (_device != null) { ShowTab(TabHealth); ShowPorts(); } });
        _toolsMenu.Items.Add("Security details", null, (_, _) => { if (_device != null) { ShowTab(TabHealth); ShowSecurity(); } });
        _toolsBtn.Click += (_, _) => _toolsMenu.Show(_toolsBtn, new Point(0, _toolsBtn.Height));
        // More ▾: changes to the device, and copying.
        var changeIp = (ToolStripMenuItem)_moreMenu.Items.Add("Change IP address…", null, (_, _) => ChangeAddress());
        var setClock = (ToolStripMenuItem)_moreMenu.Items.Add("Set the camera's clock…", null, (_, _) => SetClock());
        var restart = (ToolStripMenuItem)_moreMenu.Items.Add("Restart the camera…", null, (_, _) => Restart());
        _moreMenu.Items.Add(new ToolStripSeparator());
        _moreMenu.Items.Add("Copy IP address", null, (_, _) => { if (_device != null) Ui.Copy(_device.Ip.ToString()); });
        _moreMenu.Items.Add("Copy all details", null, (_, _) => { if (_device != null) { UpdateDetails(force: true); Ui.Copy(_details.Text); } });
        _moreMenu.Opening += (_, _) =>
        {
            bool onvif = _snapshot?.Onvif?.Answered == true;
            changeIp.Enabled = setClock.Enabled = restart.Enabled = onvif;
            changeIp.ToolTipText = setClock.ToolTipText = restart.ToolTipText = onvif ? null : "Needs a camera that answers over ONVIF (wait for the check to finish).";
        };
        _fixClock.Click += (_, _) => SetClock();
        _more.Click += (_, _) => _moreMenu.Show(_more, new Point(0, _more.Height));
        var titleRow = Flow(_title, _healthChip, _again);
        _again.Margin = new Padding(10, 0, 0, 0);
        _reachRow.Controls.AddRange(new Control[] { _reachNote, _join });
        var loginFields = Flow(_user, _password, _useLogin);
        _loginRow.FlowDirection = FlowDirection.TopDown;
        _loginRow.Controls.AddRange(new Control[] { _loginNote, loginFields });
        var bwHeader = Flow(_bwTitle, _streams);
        _snmpRow.Controls.AddRange(new Control[] { _snmpNote, Flow(_community, _useCommunity) });
        _urlRow.Controls.AddRange(new Control[] { _urlNote, Flow(_url, _useUrl, _findUrl) });
        _urlLine.Controls.AddRange(new Control[] { _urlText, _changeUrl });
        var views = Flow(_showDiagnosis, _showEvents, _showRaw);
        _graph.MinimumSize = new Size(100, 70);
        _portGraph.MinimumSize = new Size(100, 56);
        _output.MinimumSize = new Size(100, 320);
        _details.MinimumSize = new Size(100, 380);
        _details.Height = 380;

        // Header: name, plain-language status, the main actions. Always visible.
        var top = Stack(new Padding(16, 12, 16, 0), fillLast: false, titleRow, _subtitle, _banner, buttons, _reachRow, _loginRow, _tabStrip);

        // Tabs.
        void Page(string name, Control content)
        {
            var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Visible = false };
            scroll.Controls.Add(content);
            _pages[name] = scroll;
            _tabStrip.Add(name);
        }
        var toHealth = new LinkLabel { Text = "Numbers, graphs and more checks: Health →", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        toHealth.LinkClicked += (_, _) => { if (_device != null) ShowTab(TabHealth); };
        var aboutTitle = Heading("About");
        aboutTitle.Margin = new Padding(0, 0, 0, 6);
        _aboutTitle = aboutTitle;
        _details.Dock = DockStyle.None;
        _details.Visible = false; // its text is for "Copy all details"; the details window shows everything
        _allDetails.LinkClicked += (_, _) => { if (_device != null) DetailsRequested?.Invoke(_device); };
        _thumb.Click += (_, _) => ShowTab(TabLive);
        _facts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _facts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // The design's Overview: "Device information" in a card on the left (with the latest picture), and one card
        // per check on the right.
        aboutTitle.Text = "Device information";
        var aside = new FluentCard { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 16, 0) };
        foreach (var c in new Control[] { aboutTitle, _thumb, _facts, _allDetails }) aside.Controls.Add(c);
        _statusList.Cards = true;
        var left = Stack(Padding.Empty, fillLast: false, _statusList, toHealth);
        var overview = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Padding = new Padding(16, 12, 16, 10) };
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.Dock = DockStyle.Fill;
        overview.Controls.Add(aside, 0, 0);
        overview.Controls.Add(left, 1, 0);
        overview.Controls.Add(_details, 1, 1);
        _overviewAside = aside;
        // Overview: shortcuts to the other tabs first, then only what needs attention.
        void Shortcut(string text, string icon, Action go)
        {
            var b = new FluentButton { Text = text, Icon = icon, MinimumSize = new Size(130, 40), Margin = new Padding(0, 0, 8, 8) };
            b.Click += (_, _) => { if (_device != null) go(); };
            _shortcuts.Controls.Add(b);
        }
        Shortcut("Live view", "play", () => ShowTab(TabLive));
        Shortcut("Health", "activity", () => ShowTab(TabHealth));
        Shortcut("Configure", "settings", () => ConfigureRequested?.Invoke(_device!));
        Shortcut("Tools", "bulk", () => ShowTab(TabTools));
        Shortcut("Web page", "web", () => OpenWebPage?.Invoke(_device!));
        _checksToggle.LinkClicked += (_, _) => { _allChecks = !_allChecks; RefreshStatus(); };
        left.Controls.Clear();
        left.RowStyles.Clear();
        left.RowCount = 0;
        foreach (var c in new Control[] { _shortcuts, _allGood, _statusList, _checksToggle, toHealth })
        {
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Controls.Add(c, 0, left.RowCount++);
        }
        Page(TabOverview, overview);
        Page(TabTools, BuildToolsTab());
        // Live view: the picture with what arrives written on it, the controls, the frames chart; beside it the stream,
        // the camera and the commissioning checklist.
        _liveBox.Paint += PaintLiveOverlay;
        _densityRow.Controls.AddRange(new Control[]
        {
            new Label { Text = "Distance (m)", AutoSize = true, Margin = new Padding(0, 8, 4, 0) }, _densityDistance,
            new Label { Text = "Lens angle (°, from its data sheet)", AutoSize = true, Margin = new Padding(14, 8, 4, 0) }, _densityAngle,
        });
        _densityDistance.ValueChanged += (_, _) => _liveBox.Invalidate();
        _densityAngle.ValueChanged += (_, _) => _liveBox.Invalidate();
        _liveFocus.Click += (_, _) => { _focusOn = !_focusOn; _sharpPeak = 0; _liveFocus.Primary = _focusOn; _liveFocus.Invalidate(); _liveBox.Invalidate(); };
        _liveDensity.Click += (_, _) => { _densityRow.Visible = !_densityRow.Visible; _liveDensity.Primary = _densityRow.Visible; _liveDensity.Invalidate(); _liveBox.Invalidate(); };
        var recordMenu = new ContextMenuStrip();
        foreach (int sec in new[] { 15, 30, 60, 120 }) { int n = sec; recordMenu.Items.Add($"{n} seconds", null, async (_, _) => await RecordClipAsync(n)); }
        _liveRecord.Click += (_, _) => { if (_recordCts != null) _recordCts.Cancel(); else recordMenu.Show(_liveRecord, new Point(0, _liveRecord.Height)); };
        var liveLeft = Stack(Padding.Empty, fillLast: false, _liveBox, Flow(_livePlay, _liveSnap, _liveStream), _liveNote, _frameChart);
        var live = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Padding = new Padding(16, 8, 16, 10) };
        live.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        live.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
        liveLeft.Dock = DockStyle.Fill;
        _liveInfo.Dock = DockStyle.Fill;
        _liveInfo.Margin = new Padding(16, 8, 0, 0);
        _liveInfo.MinimumSize = new Size(0, 520);
        live.Controls.Add(liveLeft, 0, 0);
        live.Controls.Add(_liveInfo, 1, 0);
        Page(TabLive, live);
        _liveTimer.Tick += (_, _) => UpdateLiveInfo();
        _channels.MinimumSize = new Size(100, 360);
        Page(TabChannels, Stack(new Padding(16, 10, 16, 10), fillLast: false, _channelsNote, _channels, _channelsAgain));
        _settings = new ConfigureView(Target, () => _tools, (d, ip) => AddressChanged?.Invoke(d, ip),
            d => OpenWebPage?.Invoke(d), d => CompatibilityRequested?.Invoke(d));
        _settings.Dock = DockStyle.Fill;
        _settings.PasswordChanged += (d, login) =>
        {
            if (_tools is { } t) SaveChangedLogin(d, t, login);
            if (!ReferenceEquals(d, _device)) return;
            if (_login?.User == login.User) _login = login;
            if (_videoLogin?.User == login.User) _videoLogin = login;
        };
        _pages[TabSettings] = _settings;
        _settings.Visible = false;
        _tabStrip.Add(TabSettings);
        _copyDetails.Click += (_, _) => { UpdateDetails(force: true); Ui.Copy(_details.Text); };
        _channelsAgain.Click += (_, _) => _ = CheckRecorderAsync();
        var measurements = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
        measurements.Resize += (_, _) => FitText();
        measurements.Controls.Add(Stack(new Padding(4, 6, 16, 10), fillLast: false,
            _measureTitle, bwHeader, _videoStatus, _urlLine, _urlRow, _kbps, _bwDetails, _graph, _video, _delayTitle, _delay,
            _portTitle, _portKbps, _port, _snmpRow, _portGraph, _pathTitle, _path,
            _diagTitle, views, _output, _logTitle, _logs));
        DeviceMeasurements = measurements;

        // Health: what a quick check found (Tools ▾), the live measurements, the full diagnosis, and the device's log.
        var healthTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16, 6, 12, 0) };
        healthTop.Controls.Add(_healthOut);
        var healthPage = new Panel { Dock = DockStyle.Fill, Visible = false };
        var measureHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 0, 0) };
        measureHost.Controls.Add(measurements);
        healthPage.Controls.Add(measureHost);
        healthPage.Controls.Add(healthTop);
        _pages[TabHealth] = healthPage;
        _tabStrip.Add(TabHealth);

        foreach (var pg in _pages.Values) Controls.Add(pg);
        Controls.Add(top);
        _top = top;
        Resize += (_, _) => FitText();
        _tabStrip.Selected += name =>
        {
            foreach (var (n, pg) in _pages) pg.Visible = n == name;
            if (_device != null) _lastTab = name;
            if (name == TabLive) { StartPreview(); UpdateLiveInfo(); _liveTimer.Start(); } else { StopPreview(); _liveTimer.Stop(); }
            if (name == TabOverview) { UpdateDetails(force: true); UpdateFacts(); ShowThumb(); }
            if (name == TabHealth) RefreshLogs();
            if (name == TabTools) UpdateToolsTab();
            if (name == TabChannels && _recorder == null && !_recorderChecking) _ = CheckRecorderAsync();
            if (name == TabSettings) _ = _settings.LoadAsync();
        };
        _tabStrip.Select(TabOverview);
        _liveBox.SizeChanged += (_, _) => { int h = Math.Clamp(_liveBox.Width * 9 / 16, 160, 640); if (_liveBox.Height != h) _liveBox.Height = h; };
        _livePlay.Click += (_, _) => { if (_previewCts != null) StopPreview(userStopped: true); else StartPreview(); };
        _liveSnap.Click += (_, _) => SaveSnapshot();
        _liveStream.SelectedIndexChanged += (_, _) => { if (_previewCts != null) StartPreview(); };

        var tips = new ToolTip { AutoPopDelay = 15000 };
        tips.SetToolTip(_kbps, "Bandwidth the camera's video stream uses right now, measured on the wire every second.");
        tips.SetToolTip(_streams, "Which of the camera's streams to measure (the NVR usually records the main stream).");
        tips.SetToolTip(_findUrl, "Ask the camera about the usual stream addresses for its brand (and common ones) and use the first that has video.");
        tips.SetToolTip(_again, "Run all checks again.");

        _open.Click += (_, _) => { if (_device != null) OpenWebPage?.Invoke(_device); };
        _again.Click += (_, _) => Start();
        _loginBtn.Click += (_, _) =>
        {
            if (_device == null) return;
            if (_loginRow.Visible && _loginNote.Text == LoginPrompt) { _loginRow.Visible = false; return; }
            AskLogin(LoginPrompt);
            _user.Focus();
        };

        _join.Click += (_, _) => Start(joinAllowed: true);
        _useLogin.Click += (_, _) =>
        {
            if (_device == null || _user.Text.Trim().Length == 0) return;
            var typed = new Credentials(_user.Text.Trim(), _password.Text);
            Logins.Allow(DeviceId(_device), typed);
            Start(loginOverride: typed);
        };
        _useUrl.Click += (_, _) =>
        {
            string u = _url.Text.Trim();
            if (_device == null || !u.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase)) { _urlNote.Text = "Enter an address starting with rtsp://"; return; }
            CustomUrls[_device.Ip.ToString()] = u;
            Start();
        };
        _findUrl.Click += (_, _) =>
        {
            if (_device == null) return;
            CustomUrls.Remove(_device.Ip.ToString());
            FoundUrls.Remove(DeviceId(_device));
            _url.Text = "";
            Start();
        };
        _changeUrl.LinkClicked += (_, _) => AskUrl("Stream address to use (pick a usual one for this brand, or type it):");
        _useCommunity.Click += (_, _) =>
        {
            string c = _community.Text.Trim();
            if (c.Length == 0 || _tools == null) return;
            _tools.SaveCommunity?.Invoke(c);
            _tools.Switches.Reset();
            Start();
        };
        _community.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _useCommunity.PerformClick(); } };
        _url.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _useUrl.PerformClick(); } };
        _password.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _useLogin.PerformClick(); } };
        _streams.SelectedIndexChanged += (_, _) => { if (!_fillingStreams) StartLive(); };
        _showDiagnosis.Click += (_, _) => ShowView(0);
        _showEvents.Click += (_, _) => ShowView(1);
        _showRaw.Click += (_, _) => ShowView(2);
        _debounce.Tick += (_, _) => { _debounce.Stop(); Start(); };
        Disposed += (_, _) => { _cts?.Cancel(); _liveCts?.Cancel(); _debounce.Dispose(); };

        Clear();
    }

    private Control? _top;
    private Label? _aboutTitle;

    /// <summary>
    /// Sizes follow the window: text wraps at the width there is (not at a fixed 330-420 px), and on a wide screen the
    /// content keeps a readable width, centred, instead of running across the whole monitor.
    /// </summary>
    private void FitText()
    {
        const int MaxContent = 1040;
        int side = Math.Max(0, (ClientSize.Width - MaxContent) / 2);
        if (_top != null) _top.Padding = new Padding(16 + side, 12, 16 + side, 0);
        foreach (var (name, page) in _pages)
            if (name != TabSettings) page.Padding = new Padding(side, 0, side, 0);
        int panelText = Math.Clamp(Math.Min(ClientSize.Width, MaxContent) - 48, 360, 980);
        foreach (var l in new[] { _reachNote, _loginNote, _channelsNote, _liveNote, _healthOut }) l.MaximumSize = new Size(panelText, 0);
        // Narrow window: the Overview shows only the status lines (the facts stay under "All details…").
        if (_overviewAside != null) _overviewAside.Visible = ClientSize.Width >= 820;
        int measure = Math.Clamp((DeviceMeasurements?.ClientSize.Width ?? 600) - 48, 360, 980);
        foreach (var l in new[] { _path, _port, _snmpNote, _delay, _videoStatus, _bwDetails, _urlNote, _video }) l.MaximumSize = new Size(measure, 0);
        _urlText.MaximumSize = new Size(Math.Max(300, measure - 80), 0);
    }

    private const string LoginPrompt = "The camera's user name and password (the ones for its web page). Used for its details and video:";

    /// <summary>Rows stacked top to bottom; the last one fills the rest when <paramref name="fillLast"/>.</summary>
    private static TableLayoutPanel Stack(Padding padding, bool fillLast, params Control[] rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = padding, RowCount = rows.Length };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rows.Length; i++)
        {
            bool fill = fillLast && i == rows.Length - 1;
            t.RowStyles.Add(new RowStyle(fill ? SizeType.Percent : SizeType.AutoSize, 100));
            if (fill) rows[i].Dock = DockStyle.Fill;
            else if (rows[i] is Sparkline or StatusBanner or StatusList or TabStrip or PictureBox or TextBox or ListView) rows[i].Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            else rows[i].Anchor = AnchorStyles.Left | AnchorStyles.Top;
            t.Controls.Add(rows[i], 0, i);
        }
        if (!fillLast) { t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.Dock = DockStyle.Top; }
        return t;
    }

    /// <summary>Shows the tab with this name ("Live view"…).</summary>
    public void ShowTab(string name) => _tabStrip.Select(name);

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
        f.Controls.AddRange(controls);
        return f;
    }

    /// <summary>Call after Theme.Apply on the main window: fonts and colours the theme does not set.</summary>
    public void ApplyTheme()
    {
        _title.Font = Theme.Subtitle;
        foreach (var h in new[] { _bwTitle, _pathTitle, _portTitle, _delayTitle, _diagTitle, _logTitle }) h.Font = Theme.BodyStrong;
        if (_aboutTitle != null) _aboutTitle.Font = Theme.Subtitle;
        _logs.Font = Theme.Mono;
        _logs.ForeColor = Theme.Text;
        _portKbps.Font = new Font(Theme.Subtitle.FontFamily, 14F, FontStyle.Bold);
        _portGraph.BackColor = Theme.Card;
        _path.Font = Theme.Body;
        _kbps.Font = new Font(Theme.Subtitle.FontFamily, 20F, FontStyle.Bold);
        _output.Font = Theme.Body;
        _output.ForeColor = Theme.Text;
        _graph.BackColor = Theme.Card;
        if (Theme.Icons != null) { _again.Font = Theme.Icons; _again.Text = "\uE72C"; } // Refresh icon
        _banner.ApplyTheme();
        _settings.ApplyTheme();
        _measureTitle.Font = Theme.Subtitle;
        _tabStrip.Invalidate();
        _liveNote.ForeColor = Theme.TextSecondary;
        _details.Font = Theme.Mono;
        _details.ForeColor = Theme.Text;
        _statusList.Invalidate();
    }

    public DeviceTools? Tools
    {
        get => _tools;
        set { _tools = value; Clear(); }
    }

    /// <summary>Show a device (null = nothing selected). Checks start after a short pause, so arrowing through the list does not flood the network.</summary>
    public void ShowDevice(Device? d, bool scanning)
    {
        if (ReferenceEquals(d, _device))
        {
            // Same device (its row was updated): keep the checks running, just refresh the header.
            RefreshInfo();
            if (!scanning) ScanFinished();
            return;
        }
        Stop();
        _device = d;
        _workingUrl = null;
        _url.Text = "";
        _result = null;
        _snapshot = null;
        _vendorInfo = null;
        _reach = null;
        _login = null;
        _videoLogin = null;
        if (d == null) { Clear(); return; }
        ResetSections();
        RefreshInfo();
        _waitingForScan = scanning;
        if (scanning) { SetState("Checks start when the scan finishes.", Theme.TextSecondary); return; }
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>The scan finished: start the checks that were waiting for it.</summary>
    public void ScanFinished()
    {
        if (_device != null && _waitingForScan) { _waitingForScan = false; Start(); }
    }

    /// <summary>Stops everything (e.g. before a new scan).</summary>
    public void Stop()
    {
        _debounce.Stop();
        StopPreview();
        _cts?.Cancel();
        _cts = null;
        StopLive();
        _portCts?.Cancel();
        _portCts = null;
    }

    public void RefreshInfo()
    {
        if (_device is not { } d) return;
        string name = string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description;
        _title.Text = name;
        _subtitle.Text = string.Join("  ·  ", new[] { d.CategoryText is { Length: > 0 } c && c != "Unknown" ? c : null, d.Vendor, d.Ip.ToString() }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        _open.Enabled = true;
        _measureTitle.Text = $"Live measurements of {(string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description + " (" + d.Ip + ")")}";
        bool camera = _isCamera || d.Kind == DeviceKind.Camera;
        _tabStrip.SetVisible(TabLive, camera);
        _tabStrip.SetVisible(TabSettings, false); // settings live on the Configure page
        _tabStrip.SetVisible(TabChannels, d.Category == DeviceCategory.Recorder);
        if (!_tabStrip.IsShown(_tabStrip.Current ?? TabOverview)) _tabStrip.Select(TabOverview);
        UpdateDetails();
        RefreshStatus();
    }

    /// <summary>Details tab: everything known about the device, plus what the camera told over ONVIF.</summary>
    private void UpdateDetails(bool force = false)
    {
        if (_tabStrip.Current == TabOverview) { UpdateFacts(); ShowThumb(); }
        if (_device is not { } d || !force && _tabStrip.Current != TabOverview) return;
        var sb = new System.Text.StringBuilder(DeviceDetailsWindow.Describe(d, _tools?.Profile?.Invoke(d)));
        void Line(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.AppendLine($"{k,-22}{v}"); }
        if (_snapshot?.Onvif is { Answered: true } o)
        {
            sb.AppendLine().AppendLine("From the camera (ONVIF)");
            Line("Manufacturer", o.Manufacturer);
            Line("Model", o.Model);
            Line("Firmware", o.Firmware);
            Line("Serial number", o.Serial);
            if (o.Network is { } n)
            {
                Line("Address", n.Address != null ? $"{n.Address}/{n.Prefix}" + (n.Dhcp == true ? " (DHCP)" : n.Dhcp == false ? " (fixed)" : "") : null);
                Line("Gateway", n.Gateways.Count > 0 ? string.Join(", ", n.Gateways) : null);
                Line("Link", n.LinkSpeedMbps is { } sp ? $"{sp} Mbps {n.Duplex}".Trim() : null);
            }
            Line("Time source", o.TimeSource);
            Line("Clock", o.ClockOffset is { } off ? (Math.Abs(off.TotalSeconds) < 60 ? "right" : $"off by {off.Duration():d\\.hh\\:mm\\:ss}") : null);
            foreach (var p in o.Profiles)
                Line("Stream " + (p.Name ?? p.Token), string.Join(", ", new[] { p.Encoding, p.Width is { } w ? $"{w}x{p.Height}" : null,
                    p.FrameRate is { } f ? $"{f:0.#} fps" : null, p.BitrateKbps is { } b ? $"max {LogNormalizer.Mbps(b)}" : null }.Where(x => x != null)));
            if (o.LoginAccepted == null) sb.AppendLine("  (Log in to read more: firmware, serial, network and video settings.)");
        }
        if (_urlText.Text.Length > 0) Line("Video address", _urlText.Text);
        string text = sb.ToString().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        if (_details.Text != text) _details.Text = text;
    }

    private void Clear()
    {
        Stop();
        _device = null;
        _title.Text = "No device selected";
        _subtitle.Text = "Select a device in the list to see how it is doing. Double-click it to open its web page.";
        SetState("", Theme.TextSecondary);
        foreach (var b in new[] { _open, _again, _loginBtn, _more }) b.Enabled = false;
        _tabStrip.Visible = false;
        foreach (var pg in _pages.Values) pg.Visible = false;
        _measureTitle.Text = "Select a device to see its live measurements.";
        ResetSections();
        _output.Text = "";
    }

    private void ResetSections()
    {
        foreach (var b in new[] { _again, _loginBtn, _more }) b.Enabled = _device != null;
        if (_device != null && !_tabStrip.Visible)
        {
            _tabStrip.Visible = true;
            _tabStrip.SetVisible(TabLive, _device.Kind == DeviceKind.Camera);
            _tabStrip.SetVisible(TabSettings, false); // settings live on the Configure page
            _tabStrip.SetVisible(TabChannels, _device.Category == DeviceCategory.Recorder);
            _tabStrip.Select(_lastTab);
        }
        _settings.Clear();
        _recorder = null;
        _recorderChecking = false;
        _channels.Items.Clear();
        _channelsNote.Text = "";
        _fixClock.Visible = false;
        StopPreview();
        _liveBox.Image?.Dispose();
        _liveBox.Image = null;
        _lastJpeg = null;
        _liveSnap.Enabled = false;
        _thumb.Image?.Dispose();
        _thumb.Image = null;
        _thumb.Visible = false;
        _factsKey = null;
        _liveNote.Text = "";
        _vstate.Phase = VideoPhase.NotStarted;
        _vstate.Detail = null;
        _vstate.Kbps = null;
        _vstate.Fps = null;
        _vstate.LossPercent = 0;
        _reachProblem = null;
        _checkError = null;
        _isCamera = _device?.Kind == DeviceKind.Camera;
        _reachRow.Visible = false;
        _loginRow.Visible = false;
        _urlRow.Visible = false;
        _snmpRow.Visible = false;
        _path.Text = _device == null ? "" : "Tracing…";
        _port.Text = _device == null ? "" : "Looking for the switch port…";
        _portKbps.Text = "";
        _portGraph.Visible = false;
        _portGraph.Data = Array.Empty<LiveSample>();
        lock (_portHistory) _portHistory.Clear();
        _portReport = null;
        _kbps.Text = "-";
        _kbps.Visible = false;
        _bwDetails.Text = "";
        _video.Text = "";
        _videoStatus.Text = _device == null ? "" : "Waiting for the camera check…";
        _videoStatus.ForeColor = Theme.TextSecondary;
        _urlLine.Visible = false;
        _graph.Visible = false;
        _searched = false;
        _videoCheckUrl = null;
        _liveError = null;
        _delay.Text = _device == null ? "" : "Measured from the live stream once it plays.";
        _graph.Data = Array.Empty<LiveSample>();
        _fillingStreams = true;
        _streams.Items.Clear();
        _streams.Visible = false;
        _fillingStreams = false;
        _streamFromLive = false;
        _output.Text = _device == null ? "" : "Checking…";
        RefreshStatus();
    }

    // ------------------------------------------------------------------ the checks

    private void Start(bool joinAllowed = false, Credentials? loginOverride = null)
    {
        if (_device is not { } d || _tools is not { } tools) return;
        _debounce.Stop();
        _cts?.Cancel();
        StopLive();
        _portCts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _checking = true;
        ResetSections();
        _ = RunAsync(d, tools, joinAllowed, loginOverride, ct);
        _ = RunPortAsync(d, tools, ct);
    }

    private async Task RunAsync(Device d, DeviceTools tools, bool joinAllowed, Credentials? loginOverride, CancellationToken ct)
    {
        try
        {
            SetState("Checking…", Theme.TextSecondary);

            // 1. Reach it. Outside safe mode a temporary IP is added automatically, like Open web page does.
            bool mayJoin = joinAllowed || !tools.SafeMode();
            var reach = await Task.Run(() => tools.Reach(d, mayJoin), ct); // adding a temporary IP runs netsh: keep it off the UI thread
            if (ct.IsCancellationRequested) return;
            _reach = reach;
            if (reach.TemporaryAddress != null) tools.Log($"Added temporary IP {reach.TemporaryAddress} in {reach.Range} to check {d.Ip}.");
            if (reach.Status == WebPageStatus.NeedsTemporaryAddress)
            {
                ShowReach($"{d.Ip} is in {reach.Range}, a range this laptop is not in. Safe mode is on, so no temporary IP was added.", join: true);
                SetState("Not reachable from this laptop yet.", Theme.TextSecondary);
                _output.Text = "";
                return;
            }
            if (reach.Status == WebPageStatus.JoinFailed)
                ShowReach($"Could not add a temporary IP in {reach.Range} (run as administrator?). Checking anyway; replies are unlikely.", join: false);
            if (reach.Status == WebPageStatus.NotJoinable)
                ShowReach($"{d.Ip} is not a device address (broadcast, multicast or loopback).", join: false);

            // 2. Health: ping, path, ONVIF. Video is measured by the live stream and ffmpeg below.
            //    Devices that are not cameras get ping and path only: no ONVIF, so no camera password is sent to them.
            string? customUrl = CustomUrls.GetValueOrDefault(d.Ip.ToString());
            bool camera = d.Kind == DeviceKind.Camera || customUrl != null;
            _isCamera = camera;
            _tabStrip.SetVisible(TabLive, camera);
            _tabStrip.SetVisible(TabSettings, false); // settings live on the Configure page
            _login = loginOverride ?? (camera ? PickLogin(d, tools, LoginService.Onvif) : null);
            _videoLogin = loginOverride ?? (camera ? PickLogin(d, tools, LoginService.Video) : null);
            var check = tools.Health();
            var progress = new Progress<string>(s => { if (!ct.IsCancellationRequested) SetState(s, Theme.TextSecondary); });
            var options = new HealthCheckOptions { Login = _login, CheckStream = false, CheckOnvif = camera, SourceIsTemporary = tools.IsTemporary(reach.Source) };
            var result = await Task.Run(() => check.RunAsync(d, reach.Source, options, progress, ct), ct);
            if (ct.IsCancellationRequested) return;
            _snapshot = result.Snapshot;
            lock (d)
            {
                if (_snapshot.Onvif?.Firmware is { Length: > 0 } fw) d.Firmware = fw;
                if (_snapshot.Onvif is { Answered: true } onvif) d.Onvif = onvif;
            }
            _snapshot.NotChecked.RemoveAll(n => n.StartsWith("Video stream not checked"));
            _snapshot.Port = _portReport;
            ShowPath(_snapshot.Path);
            UpdateLogin(d, tools, _snapshot.Onvif);
            // No login of its own for video yet: try the one ONVIF was given (even if ONVIF refused it - ONVIF users are
            // often separate - unless the video already refused it).
            if (_videoLogin == null && _login != null && !Logins.IsRefused(DeviceId(d), LoginService.Video, _login)) _videoLogin = _login;
            _ffprobeSource = options.SourceIsTemporary ? reach.Source : null;
            // Hikvision and Dahua: their own API fills what ONVIF did not say (firmware, serial), with the same login.
            if (_login is { } vendorLogin && (_snapshot.Onvif?.Firmware == null || _snapshot.Onvif?.Serial == null))
                _ = ReadVendorAsync(d, vendorLogin, reach.Source, ct);
            // The Settings tab reads with this login and route (again, if a new login was just entered).
            if (_tabStrip.Current == TabSettings && (loginOverride != null || !_settings.HasSettings)) _ = _settings.LoadAsync(force: true);
            ShowResult(HealthCheck.Analyse(_snapshot));
            _fixClock.Visible = _snapshot.Onvif?.ClockOffset is { } skew && Math.Abs(skew.TotalMinutes) >= 1;
            if (d.Category == DeviceCategory.Recorder && _snapshot.Onvif?.Answered == true) _ = CheckRecorderAsync();

            if (!camera)
            {
                SetVideo(VideoPhase.NotCamera, "Not a camera, so there is no video to measure (its total traffic is under Switch port).");
                _urlText.Text = "Streams video anyway (an encoder)?";
                _changeUrl.Text = "Enter its address";
                _urlLine.Visible = true;
                return;
            }

            // 3. Live bandwidth and the ffmpeg check, side by side, once the stream address is known: from ONVIF,
            //    typed in, or found by asking the camera (in the background).
            _prober = check.StreamProber;
            _proberMissing = check.StreamMissingReason;
            FillStreams(_snapshot);
            StartLive();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) { SetState("The check failed: " + ex.Message, Red); }
        }
        finally
        {
            if (!ct.IsCancellationRequested) { _checking = false; RefreshStatus(); UpdateDetails(); }
        }
    }

    // ------------------------------------------------------------------ path and switch port

    private void ShowPath(TraceReport? t)
    {
        if (t == null) { _path.Text = "Not traced."; return; }
        var lines = new List<string> { PathTracer.Summary(t) };
        if (t.Hops.Count > 1 || !t.ReachedTarget)
            lines.AddRange(t.Hops.Select(h =>
                $"  {h.Ttl}.  {h.Address?.ToString() ?? "(no reply)",-15}  {(h.Received == 0 ? "-" : $"{h.AvgMs:0} ms")}  {h.LossPercent:0.#}% loss"));
        _path.Text = string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Finds the device's switch port over SNMP (asking the site's devices once per scan which of them are managed
    /// switches) and watches its traffic every 2 s - for any device, not just cameras.
    /// </summary>
    private async Task RunPortAsync(Device d, DeviceTools tools, CancellationToken ct)
    {
        try
        {
            if (d.Mac == null) { _port.Text = "The device's MAC address is not known, so its switch port cannot be found."; return; }
            if (!tools.SnmpEnabled())
            {
                _port.Text = "Switch port lookup uses SNMP, which is off. Turn it on (with the site's read community) in Settings.";
                return;
            }
            if (!tools.Switches.Discovered) _port.Text = "Asking the site's devices which are managed switches (SNMP)…";
            await tools.Switches.DiscoverAsync(tools.SwitchCandidates(), tools.Communities(), tools.SourceFor, CancellationToken.None);
            if (ct.IsCancellationRequested) return;
            if (tools.Switches.Switches.Count == 0)
            {
                _port.Text = "No managed switch answered SNMP, so per-port bandwidth is not available.";
                _snmpNote.Text = $"Tried community \"{string.Join("\", \"", tools.Communities())}\". If the switch has SNMP on with another read community, enter it (it is saved):";
                _snmpRow.Visible = true;
                return;
            }
            var port = await Task.Run(() => tools.Switches.LocateAsync(d.Mac, ct), ct);
            if (ct.IsCancellationRequested) return;
            if (port == null)
            {
                _port.Text = $"None of the managed switches ({string.Join(", ", tools.Switches.Switches.Select(s => s.Name ?? s.Ip.ToString()))}) has learned this device's MAC. It may be behind an unmanaged switch, or idle.";
                return;
            }
            _portReport = port;
            if (_snapshot != null) _snapshot.Port = port;
            _port.Text = PortLine(port);
            _portGraph.Visible = true;

            _portCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pct = _portCts.Token;
            int samples = 0;
            _ = Task.Run(() => tools.Switches.MonitorAsync(port, TimeSpan.FromSeconds(2), s => Post(() =>
            {
                if (pct.IsCancellationRequested) return;
                List<LiveSample> hist;
                lock (_portHistory)
                {
                    _portHistory.Add(new LiveSample(s.Time, s.FromDeviceKbps, 0, s.NewErrors > 0, 0));
                    _portErrorsTotal += Math.Max(0, s.NewErrors);
                    if (_portHistory.Count > 60) _portHistory.RemoveAt(0);
                    hist = _portHistory.ToList();
                }
                _portGraph.Data = hist;
                _portKbps.Text = $"↑ {LogNormalizer.Mbps(s.FromDeviceKbps)} from device   ↓ {LogNormalizer.Mbps(s.ToDeviceKbps)} to device";
                _port.Text = PortLine(port);
                // Errors only mean something once watched for a while: update the diagnosis after ~10 s, then every minute.
                if (_snapshot != null && (++samples == 5 || samples % 30 == 0))
                {
                    _snapshot.Port = port;
                    ShowResult(HealthCheck.Analyse(_snapshot));
                }
            }), pct), pct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) _port.Text = "Switch port: " + ex.Message; }
    }

    private static string PortLine(SwitchPortReport p) =>
        p.Describe() +
        (p.SpeedMbps is { } sp ? $" · {(sp >= 1000 ? $"{sp / 1000.0:0.#} Gbit/s" : $"{sp} Mbit/s")}" : "") +
        (p.Duplex != null ? $" {p.Duplex} duplex" : "") +
        (p.Up == false ? " · LINK DOWN" : "") +
        (p.ErrorsDuringCheck is > 0 ? $" · {p.ErrorsDuringCheck} CRC errors while watched" : "") +
        (p.MacsOnPort > 3 ? $" · shared by {p.MacsOnPort} devices (traffic includes theirs)" : "") +
        "\nWhat the device sends (↑) and receives (↓) on the wire, all traffic, read from the switch every 2 s.";

    /// <param name="source">The temporary address to connect from (ffprobe then goes through a local relay), or null.</param>
    private async Task RunFfprobeAsync(IStreamProber ffprobe, string url, IPAddress? source, CancellationToken ct)
    {
        _video.Text = "Video check: watching the stream for a few seconds…";
        try
        {
            var report = await Task.Run(() => ffprobe.ProbeAsync(url, _videoLogin, TimeSpan.FromSeconds(6), ct, source), ct);
            if (ct.IsCancellationRequested || _snapshot == null) return;
            if (url != _videoCheckUrl) return; // another address is being checked now
            _video.Text = "Video check: " + (report.Opened
                ? $"{report.Codec?.ToUpperInvariant()} {report.Width}x{report.Height}, {report.MeasuredFps:0.#} fps received" +
                  (report.NominalFps is { } n ? $" (stream says {n:0.#})" : "") +
                  (report.KeyframeInterval is { } k ? $", key frame every {k:0.#} s" : "") +
                  (report.LongestGap is { } g && g > 0.5 ? $", longest pause {g:0.#} s" : "")
                : "could not open the stream" + (_liveError != null && report.Error != null && _liveError.Contains(report.Error.Split(':').Last().Trim()) ? " (same problem as above)." : " - " + report.Error));
            _snapshot.Stream = report;
            _streamFromLive = false;
            ShowResult(HealthCheck.Analyse(_snapshot));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) _video.Text = "Video check: " + ex.Message; }
    }

    private IStreamProber? _prober;
    private string? _proberMissing;
    private IPAddress? _ffprobeSource;

    /// <summary>Starts the ffmpeg check on <paramref name="url"/> (once per address).</summary>
    private void StartVideoCheck(string url)
    {
        if (_cts is not { } parent || _videoCheckUrl == url) return;
        _videoCheckUrl = url;
        if (_prober is { } ffprobe) _ = RunFfprobeAsync(ffprobe, url, _ffprobeSource, parent.Token);
        else _video.Text = "Video check: " + (_proberMissing ?? "ffmpeg is not available.");
    }

    private void SetVideo(VideoPhase phase, string text, string? detail = null)
    {
        _videoStatus.Text = text;
        _videoStatus.ForeColor = phase switch
        {
            VideoPhase.Playing => Green,
            VideoPhase.NeedsLogin or VideoPhase.NotFound => Amber,
            VideoPhase.LoginRefused or VideoPhase.NoRtsp or VideoPhase.Failed => Red,
            _ => Theme.TextSecondary,
        };
        _vstate.Phase = phase;
        _vstate.Detail = detail;
        RefreshStatus();
        // The live view waits for the video address: start it (or update its note) as soon as there is news.
        if (_tabStrip.Current == TabLive && _previewCts == null && !_previewStoppedByUser) StartPreview();
    }

    /// <summary>The stream address and where it came from, under the status line.</summary>
    private void ShowUrl(string url, string origin)
    {
        _urlText.Text = $"{FfprobeStreamProber.Redact(url)}  ·  {origin}";
        _changeUrl.Text = "Change";
        _urlLine.Visible = true;
    }

    /// <summary>
    /// Asks the camera which stream address it has (in the background): its brand's usual ones first, then common
    /// ones. Used when ONVIF gave no address, or the one in use was not found. On success the live view starts on it.
    /// </summary>
    private async Task FindStreamAsync(string? failedUrl)
    {
        if (_device is not { } d || _tools is not { } tools || _snapshot is not { } snap || _cts is not { } parent || _searched) return;
        _searched = true;
        var ct = parent.Token;
        var candidates = RtspPaths.Candidates(d.Ip.ToString(), d.Vendor, d.Description is { Length: > 0 } desc ? desc : snap.Onvif?.Model, HealthCheck.RtspPort(snap))
            .Where(u => u != failedUrl).ToList();
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (!ct.IsCancellationRequested) SetVideo(VideoPhase.Searching, $"Looking for the video stream address… (asking the camera, {p.Done} of {p.Total})");
        });
        _urlRow.Visible = false;
        _urlLine.Visible = false;
        StreamSearch r;
        try { r = await Task.Run(() => new RtspStreamFinder(new RtspDescriber()).FindAsync(candidates, _videoLogin, _reach?.Source, progress, ct), ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || !ReferenceEquals(d, _device)) return;
        switch (r.Stop)
        {
            case DescribeOutcome.Video:
                FoundUrls[DeviceId(d)] = r.Url!;
                tools.Log($"{d.Ip}: found the video stream at {FfprobeStreamProber.Redact(r.Url!)} (asked {r.Tried} address(es)).");
                FillStreams(snap);
                StartLive();
                break;
            case DescribeOutcome.LoginNeeded:
                SetVideo(_videoLogin == null ? VideoPhase.NeedsLogin : VideoPhase.LoginRefused,
                    _videoLogin == null ? "The camera needs its login to show video." : $"The camera refused the login \"{_videoLogin.User}\" for video.");
                if (_videoLogin != null) Logins.Refuse(DeviceId(d), LoginService.Video, _videoLogin);
                AskLogin(_videoLogin == null
                    ? "Enter the camera's user name and password to find and measure its video stream:"
                    : $"The camera refused \"{_videoLogin.User}\". It will not be tried again automatically. Enter the right login:");
                break;
            case DescribeOutcome.Unreachable:
                SetVideo(VideoPhase.NoRtsp, $"No answer on the camera's RTSP port {HealthCheck.RtspPort(snap)} ({r.Detail}). RTSP may be off in the camera, or on another port.");
                AskUrl("If RTSP is on another port, enter the full address (rtsp://address:port/path):");
                break;
            default:
                SetVideo(VideoPhase.NotFound, $"Could not find the video stream address automatically (asked {r.Tried} usual addresses).");
                AskUrl("Enter it from the camera's manual or web page (Network → RTSP), or pick one:");
                break;
        }
    }

    private void FillStreams(HealthSnapshot s)
    {
        _fillingStreams = true;
        _streams.Items.Clear();
        if (s.Onvif is { } o)
            foreach (var p in o.Profiles.Where(p => o.StreamUris.ContainsKey(p.Token)))
                _streams.Items.Add(new StreamChoice(p.Token, $"{p.Name ?? p.Token} ({LogNormalizer.ProfileText(p)})", p));
        if (CustomUrls.ContainsKey(s.Ip.ToString()))
        {
            _streams.Items.Clear();
            _streams.Items.Add(new StreamChoice(null, "Address typed in", null));
        }
        if (_streams.Items.Count == 0 && FoundUrls.ContainsKey(DeviceId(_device!)))
            _streams.Items.Add(new StreamChoice(null, "Main stream (found automatically)", null));
        if (_streams.Items.Count > 0) _streams.SelectedIndex = 0;
        _streams.Visible = _streams.Items.Count > 1;
        _fillingStreams = false;
    }

    private sealed record StreamChoice(string? Token, string Label, OnvifProfile? Profile)
    {
        public override string ToString() => Label;
    }

    // ---------- Camera changes (ONVIF) ----------

    private CameraTarget? Target() =>
        _device is { } d ? new CameraTarget(d, _login, _ffprobeSource) : null;

    /// <summary>Change IP address… for the device shown (it has the login and the way to reach it).</summary>
    public void ChangeAddress()
    {
        if (Target() is not { } t || _tools is not { } tools) return;
        var moved = CameraTools.ChangeAddress(FindForm(), t, _snapshot?.Onvif?.Network, tools.Log);
        if (moved != null) AddressChanged?.Invoke(t.Device, moved);
    }

    public void SetClock()
    {
        if (Target() is not { } t || _tools is not { } tools) return;
        if (CameraTools.SetClock(FindForm(), t, _snapshot?.Onvif, tools.Log)) Start(); // check again: the clock line turns green
    }

    public void Restart()
    {
        if (Target() is not { } t || _tools is not { } tools) return;
        if (CameraTools.Restart(FindForm(), t, tools.Log)) _vstate.Phase = VideoPhase.NotStarted;
    }

    // ---------- Recorder channels ----------

    private async Task CheckRecorderAsync()
    {
        if (_device is not { } d || _cts is not { } parent || _recorderChecking) return;
        _recorderChecking = true;
        _channelsAgain.Enabled = false;
        _channelsNote.Text = "Checking every channel: is a camera sending video, and is it recorded…";
        RefreshStatus();
        var ct = parent.Token;
        int port;
        lock (d) port = HealthCheck.OnvifPort(d.OpenPorts.ToList());
        RecorderReport r;
        try { r = await Task.Run(() => OnvifAdmin.CheckRecorderAsync(d.Ip, port, _login, _ffprobeSource, new RtspDescriber(), ct), ct); }
        catch (OperationCanceledException) { return; }
        finally { if (ReferenceEquals(d, _device)) { _recorderChecking = false; _channelsAgain.Enabled = true; } }
        if (ct.IsCancellationRequested || !ReferenceEquals(d, _device)) return;
        _recorder = r;
        ShowChannels(r);
        RefreshStatus();
        _tools?.Log($"{d.Ip}: recorder check - {r.Summary().Text}");
    }

    private void ShowChannels(RecorderReport r)
    {
        var (_, text, advice) = r.Summary();
        _channelsNote.Text = text + (advice != null ? " " + advice : "");
        _channels.BeginUpdate();
        _channels.Items.Clear();
        foreach (var c in r.Channels)
        {
            string video = c.Video switch
            {
                DescribeOutcome.Video => "✓ Video",
                DescribeOutcome.NotFound or DescribeOutcome.NoVideo => "✕ No video",
                DescribeOutcome.LoginNeeded => "Needs login",
                DescribeOutcome.Unreachable => "✕ No answer",
                _ => "-",
            };
            string rec = c.Recording switch
            {
                true => "✓ Recording" + (c.LatestRecordingUtc is { } l && c.RecordingStatus != "Recording" ? $" (last {LocalTime(l)})" : ""),
                false when c.LatestRecordingUtc is { } l => $"✕ Not recording (last {LocalTime(l)})",
                false => "✕ No recording",
                _ => r.SearchSupported ? "-" : "Not shared over ONVIF",
            };
            var item = Ui.Item(c, c.Number.ToString(), c.Name, video, rec);
            if (c.Video == DescribeOutcome.Video && c.Recording == false) item.ForeColor = Theme.Bad;
            else if (c.Video is DescribeOutcome.NotFound or DescribeOutcome.NoVideo or DescribeOutcome.Unreachable) item.ForeColor = Theme.Warn;
            _channels.Items.Add(item);
        }
        _channels.EndUpdate();
    }

    private static string LocalTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var ago = DateTime.Now - local;
        return ago.TotalHours < 20 ? local.ToString("HH:mm") : ago.TotalDays < 7 ? local.ToString("ddd HH:mm") : local.ToString("yyyy-MM-dd");
    }

    // ---------- Live view ----------

    /// <summary>The streams the live view can show: the camera's own (ONVIF) ones, smallest first, else the working address.</summary>
    private List<(string Name, string Url)> PreviewStreams()
    {
        var list = new List<(string, string)>();
        if (_snapshot?.Onvif is { } o)
            foreach (var p in o.Profiles.OrderBy(p => p.Width ?? int.MaxValue))
                if (HealthCheck.OnvifStreamUrl(_snapshot, p.Token) is { } u && list.All(x => x.Item2 != u))
                    list.Add(($"{p.Name ?? p.Token}{(p.Width is { } w ? $" ({w}x{p.Height})" : "")}", u));
        if (_workingUrl != null && list.All(x => x.Item2 != _workingUrl))
            list.Add((list.Count == 0 ? "Main stream" : "The measured stream", _workingUrl));
        return list;
    }

    private void StartPreview()
    {
        StopPreview();
        _previewStoppedByUser = false;
        if (_device is not { } d || _tabStrip.Current != TabLive) return;
        if (_preview == null)
        {
            _liveNote.Text = "Live view needs ffmpeg.exe in Camera Finder's tools folder. Reinstall Camera Finder to get it.";
            return;
        }
        var streams = PreviewStreams();
        if (streams.Count == 0)
        {
            _liveNote.Text = _vstate.Phase switch
            {
                VideoPhase.NeedsLogin or VideoPhase.LoginRefused => "The camera needs its login to show video. Press Log in.",
                VideoPhase.NotFound or VideoPhase.NoRtsp or VideoPhase.Failed => "The video stream was not found, so there is nothing to play. Its address can be entered in Diagnosis.",
                _ => "Waiting for the camera's video address… It starts by itself.",
            };
            _livePlay.Text = "Play";
            return;
        }
        // Keep the stream list in step without losing the choice.
        string? chosen = (_liveStream.SelectedItem as string) ?? null;
        var names = streams.Select(x => x.Name).ToList();
        if (!_liveStream.Items.Cast<string>().SequenceEqual(names))
        {
            _liveStream.Items.Clear();
            foreach (var n in names) _liveStream.Items.Add(n);
            _liveStream.SelectedIndex = chosen != null && names.IndexOf(chosen) is >= 0 and var ix ? ix : 0;
        }
        _liveStream.Visible = streams.Count > 1;
        string url = streams[Math.Max(0, _liveStream.SelectedIndex)].Url;

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        _livePlay.Text = "Stop";
        _liveNote.Text = "Connecting to the camera…";
        var login = _videoLogin;
        var source = _ffprobeSource;
        bool first = true;
        _ = Task.Run(async () =>
        {
            string? why = await _preview.RunAsync(url, login, source, jpeg =>
            {
                // Show the newest picture; drop pictures while the screen is still busy with the last one.
                _lastJpeg = jpeg;
                _thumbStale = true;
                if (Interlocked.Exchange(ref _framePending, 1) == 1) return;
                Bitmap? bmp = null;
                try { using var ms = new MemoryStream(jpeg); bmp = new Bitmap(ms); }
                catch (ArgumentException) { Interlocked.Exchange(ref _framePending, 0); return; }
                Post(() =>
                {
                    Interlocked.Exchange(ref _framePending, 0);
                    if (cts.IsCancellationRequested || !ReferenceEquals(d, _device)) { bmp.Dispose(); return; }
                    var old = _liveBox.Image;
                    _liveBox.Image = bmp;
                    old?.Dispose();
                    if (_focusOn) MeasureSharpness(bmp);
                    if (first)
                    {
                        first = false;
                        _liveSnap.Enabled = true;
                        _liveNote.Text = "Live from the camera. Plays here without the plugin its web page may ask for.";
                    }
                });
            }, cts.Token);
            Post(() =>
            {
                if (!ReferenceEquals(_previewCts, cts)) return;
                _previewCts = null;
                _livePlay.Text = "Play";
                if (why != null) _liveNote.Text = "The live view stopped: " + why + " Press Play to try again.";
            });
        });
    }

    /// <summary>Saves the picture on screen as a JPEG (Pictures\Camera Finder by default), named after the device and the time.</summary>
    private void SaveSnapshot()
    {
        if (_lastJpeg is not { } jpeg || _device is not { } d) return;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Camera Finder");
        try { Directory.CreateDirectory(folder); } catch { folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); }
        string name = (_tools?.Profile?.Invoke(d)?.FriendlyName is { Length: > 0 } fn ? fn : d.Ip.ToString());
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        using var dlg = new SaveFileDialog
        {
            Filter = "JPEG picture (*.jpg)|*.jpg", InitialDirectory = folder, FileName = $"{name} {DateTime.Now:yyyy-MM-dd HHmmss}.jpg",
            Title = "Save the live picture",
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllBytes(dlg.FileName, jpeg);
            _liveNote.Text = $"Snapshot saved: {dlg.FileName}";
            _tools?.Log($"{d.Ip}: snapshot saved to {dlg.FileName}.");
        }
        catch (Exception ex) { _liveNote.Text = "The snapshot was not saved: " + ex.Message; }
    }

    private void StopPreview(bool userStopped = false)
    {
        _previewCts?.Cancel();
        _previewCts = null;
        _livePlay.Text = "Play";
        if (userStopped) { _previewStoppedByUser = true; _liveNote.Text = "Stopped. Press Play to watch again."; }
    }

    private void StopLive()
    {
        _liveCts?.Cancel();
        _liveCts = null;
    }

    private void StartLive()
    {
        StopLive();
        if (_device is not { } d || _tools is not { } tools || _snapshot is not { } snap || _cts is not { } parent) return;
        var choice = _streams.SelectedItem as StreamChoice;
        string? typed = CustomUrls.GetValueOrDefault(d.Ip.ToString());
        string? onvif = HealthCheck.OnvifStreamUrl(snap, choice?.Token);
        string? found = FoundUrls.GetValueOrDefault(DeviceId(d));
        string? url = typed ?? onvif ?? found;
        if (url == null)
        {
            // ONVIF gave no address (no login, ONVIF off, or not supported): ask the camera which one it has.
            _ = FindStreamAsync(null);
            return;
        }
        string origin = typed != null ? "typed in" : onvif != null ? "from the camera (ONVIF)" : "found automatically";
        bool mayRetry = typed == null; // a typed address is the user's choice: never replaced behind their back
        _kbps.Visible = false;
        _graph.Visible = false;
        _urlRow.Visible = false;
        ShowUrl(url, origin);
        SetVideo(VideoPhase.Connecting, "Connecting to the video stream…");
        StartVideoCheck(url);
        _liveCts = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
        var ct = _liveCts.Token;
        var stats = _live = new LiveStats();
        var login = _videoLogin;
        var onvifLogin = _login;
        var device = d;
        bool playing = false; // only touched on the UI thread
        var source = _reach?.Source;
        _graph.Data = Array.Empty<LiveSample>();
        _kbps.Text = "…";
        _bwDetails.Text = "";
        double? configured = choice?.Profile?.BitrateKbps;
        double? nominalFps = choice?.Profile?.FrameRate;
        bool main = choice == null || ReferenceEquals(_streams.Items[0], choice);

        _ = Task.Run(async () =>
        {
            try
            {
                await tools.Live.RunAsync(url, login, source, stats, sample => Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    if (!playing)
                    {
                        playing = true;
                        VideoLoginWorked(device, tools, login, onvifLogin);
                        _workingUrl = url;
                        SetVideo(VideoPhase.Playing, "Playing - measured live, every second.");
                        UpdateDetails();
                        _kbps.Visible = true;
                        _graph.Visible = true;
                    }
                    _graph.Data = stats.History;
                    _graph.Peak = configured;
                    _kbps.Text = LogNormalizer.Mbps(sample.Kbps);
                    _vstate.Kbps = stats.AverageKbps > 0 ? stats.AverageKbps : sample.Kbps;
                    _vstate.Fps = stats.Fps;
                    _vstate.LossPercent = stats.LossPercent;
                    if (stats.Seconds % 2 == 0) RefreshStatus();
                    _bwDetails.Text = $"{stats.Codec} · {stats.Fps:0} fps · average {LogNormalizer.Mbps(stats.AverageKbps)} · peak {LogNormalizer.Mbps(stats.PeakKbps)}" +
                        (stats.KeyframeInterval is { } k ? $" · key frame every {k:0.#} s" : "") +
                        (configured is { } c ? $" · set to max {LogNormalizer.Mbps(c)}" : "") +
                        (stats.LossPercent >= 0.5 ? $" · {stats.LossPercent:0.#}% packets missing" : "") +
                        $"\nMeasured over the last {Math.Min(stats.Seconds, LiveStats.HistorySeconds)} s. This is one viewer's copy; the NVR pulls its own.";
                    // Live view delay: refresh the numbers every few seconds.
                    if (main && stats.Seconds % 3 == 0)
                    {
                        var delay = stats.Delay.Report();
                        if (_snapshot != null) delay.CameraDelay ??= _snapshot.Delay?.CameraDelay;
                        _delay.Text = string.Join(Environment.NewLine, DiagnosisWriter.DelayLines(delay));
                    }
                    // Without ffprobe (or from a temporary IP), the live measurement is the video check.
                    if (main && stats.Seconds == 10 && _snapshot != null && (_snapshot.Stream == null || _streamFromLive))
                    {
                        _snapshot.Stream = stats.ToReport(FfprobeStreamProber.Redact(url), nominalFps);
                        _streamFromLive = true;
                    }
                    // Update the diagnosis with the delay numbers after 10 s and once it can tell whether delay builds up.
                    if (main && stats.Seconds is 10 or 45 && _snapshot != null)
                    {
                        _snapshot.Delay = stats.Delay.Report();
                        ShowResult(HealthCheck.Analyse(_snapshot));
                    }
                }), ct);
            }
            catch (OperationCanceledException) { }
            catch (LiveStreamException ex)
            {
                Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    _kbps.Visible = false;
                    _graph.Visible = false;
                    _bwDetails.Text = "";
                    _liveError = ex.Message;
                    if (!ex.LoginRefused && mayRetry && !_searched)
                    {
                        // Wrong address (e.g. "404 Profile Not Found"): look for the right one behind the scenes.
                        tools.Log($"{device.Ip}: the stream address {FfprobeStreamProber.Redact(url)} did not work ({ex.Message}); looking for the right one.");
                        _ = FindStreamAsync(url);
                        return;
                    }
                    SetVideo(ex.LoginRefused ? (login == null ? VideoPhase.NeedsLogin : VideoPhase.LoginRefused) : VideoPhase.Failed,
                        ex.LoginRefused
                        ? (login == null ? "The video stream needs the camera's login." : $"The camera refused the login \"{login.User}\" for video.")
                        : $"The video stream did not open: {ex.Message}", ex.Message);
                    if (!ex.LoginRefused) AskUrl(_searched ? "None of the usual addresses worked. Enter the camera's stream address:" : "Wrong stream address? Enter another one:");
                    if (ex.LoginRefused && _device != null && _tools != null)
                    {
                        if (login != null) Logins.Refuse(DeviceId(_device), LoginService.Video, login);
                        if (_snapshot != null && login != null) { _snapshot.VideoLoginAccepted = false; _snapshot.VideoLoginSameAsOnvif = login == onvifLogin; }
                        AskLogin(login == null
                            ? "The video stream needs the camera's user name and password."
                            : $"The camera refused the login \"{login.User}\" for video. It will not be tried again automatically. Enter the right one:");
                    }
                    if (main && _snapshot is { Stream: null })
                    {
                        _snapshot.Stream = new StreamReport { Url = FfprobeStreamProber.Redact(url), Error = ex.Message };
                        ShowResult(HealthCheck.Analyse(_snapshot));
                    }
                });
            }
            catch (Exception ex)
            {
                Post(() => { if (!ct.IsCancellationRequested) { _kbps.Visible = false; _graph.Visible = false; SetVideo(VideoPhase.Failed, "The video stream stopped: " + ex.Message, ex.Message); } });
            }
        }, ct);
    }

    // ------------------------------------------------------------------ live view delay

    // ------------------------------------------------------------------ Health tab: quick checks

    /// <summary>A short result of a quick check (open ports, port check), above the measurements.</summary>
    private void SayHealth(string text)
    {
        _healthOut.Text = text;
        _healthOut.Visible = true;
    }

    private void ShowPorts()
    {
        if (_device is not { } d) return;
        int[] ports;
        lock (d) ports = d.OpenPorts.OrderBy(p => p).ToArray();
        SayHealth(ports.Length == 0
            ? $"No open ports found on {d.Ip}. It may block port scans, or it was found only by its MAC address."
            : $"Open ports on {d.Ip}: " + string.Join(" · ", ports.Select(p => PortName(p) is { Length: > 0 } n ? $"{p} {n}" : p.ToString())));
    }

    /// <summary>The Overview's picture: the last frame Live view showed (click it to watch live).</summary>
    private void ShowThumb()
    {
        if (!_thumbStale || _lastJpeg is not { } jpeg) { _thumb.Visible = _thumb.Image != null && _isCamera; return; }
        _thumbStale = false;
        try
        {
            using var ms = new MemoryStream(jpeg);
            var img = Image.FromStream(ms);
            var old = _thumb.Image;
            _thumb.Image = new Bitmap(img);
            img.Dispose();
            old?.Dispose();
            _thumb.Visible = true;
        }
        catch { _thumb.Visible = false; }
    }

    /// <summary>The Overview's key facts: a few lines, the rest is under "All details…".</summary>
    private void UpdateFacts()
    {
        if (_device is not { } d) return;
        var onvif = _snapshot?.Onvif;
        string? vendor, model, mac;
        lock (d) { vendor = d.Vendor; model = d.Model; mac = d.Mac; }
        var rows = new List<(string, string)>();
        void Add(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) rows.Add((k, v!)); }
        Add("Make / model", string.Join(" ", new[] { onvif?.Manufacturer ?? vendor, onvif?.Model ?? model }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()));
        Add("IP address", d.Ip.ToString());
        Add("MAC", mac);
        Add("Firmware", onvif?.Firmware ?? _vendorInfo?.Firmware);
        Add("Serial", onvif?.Serial ?? _vendorInfo?.Serial);
        if (_vendorInfo is { } vi && (onvif?.Firmware == null || onvif.Serial == null)) Add("Read with", vi.Api);
        if (_portReport is { } port) Add("Switch port", port.PortName ?? $"port {port.IfIndex}");
        string key = string.Join("|", rows.Select(r => r.Item1 + "=" + r.Item2));
        if (key == _factsKey) return;
        _factsKey = key;
        _facts.SuspendLayout();
        _facts.Controls.Clear();
        _facts.RowStyles.Clear();
        _facts.RowCount = 0;
        foreach (var (k, v) in rows)
        {
            int r = _facts.RowCount++;
            _facts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _facts.Controls.Add(new Label { Text = k, AutoSize = true, ForeColor = Theme.TextSecondary, Margin = new Padding(0, 2, 14, 2) }, 0, r);
            _facts.Controls.Add(new Label { Text = v, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 2), MaximumSize = new Size(260, 0) }, 1, r);
        }
        _facts.ResumeLayout();
    }

    /// <summary>Tools ▾ → Check a port: asks which port, then shows the answer on the Health tab.</summary>
    private void AskAndCheckPort()
    {
        if (CameraTools.Ask(FindForm()!, "Port to check (e.g. 80, 443, 554, 8000):", _checkPort.Text) is not { } text) return;
        _checkPort.Text = text.Trim();
        ShowTab(TabHealth);
        _ = CheckPortAsync();
    }

    private void ShowSecurity()
    {
        if (_device is not { } d) return;
        if (_snapshot is not { } snap) { SayHealth("Wait for the check to finish (or press Check again)."); return; }
        var found = SecurityCheck.Run(snap.OpenPorts, Sources(d), snap.Onvif);
        SayHealth(found.Count == 0
            ? "No open doors seen: no Telnet or FTP, the web page has HTTPS (or none), ONVIF needs a login, no UPnP. Nothing was tried or guessed."
            : string.Join("\n", found.Select(f => $"{(f.Level == StatusLevel.Attention ? "!" : "·")} {f.Text} → {f.Advice}")));
    }

    private async Task CheckPortAsync()
    {
        if (_device is not { } d) return;
        if (!int.TryParse(_checkPort.Text.Trim(), out int port) || port is < 1 or > 65535) { SayHealth("Type a port number 1-65535."); return; }
        SayHealth($"Connecting to {d.Ip}:{port}…");
        var source = _tools?.SourceFor(d.Ip);
        var (open, ms, error) = await NetworkDiagnostics.TcpCheckAsync(d.Ip, port, source, TimeSpan.FromSeconds(3), CancellationToken.None);
        if (!ReferenceEquals(d, _device)) return;
        SayHealth(open
            ? $"{d.Ip}:{port} is open (connected in {ms} ms{(source != null ? $" from {source}" : "")})."
            : $"{d.Ip}:{port} is not reachable: {error} ({ms} ms)." + (source == null ? " The laptop has no address in this device's range: start isolated mode (Network)." : ""));
    }

    private static string PortName(int p) => p switch
    {
        21 => "FTP", 22 => "SSH", 23 => "Telnet (not secure)", 80 => "web page", 443 => "web page (HTTPS)", 554 => "video (RTSP)",
        8000 => "Hikvision SDK / web", 37777 => "Dahua SDK", 8080 => "web page (alt.)", 8443 => "web page (HTTPS, alt.)", 161 => "SNMP",
        3702 => "ONVIF discovery", 1883 => "MQTT", 502 => "Modbus", 102 => "Siemens S7", 44818 => "EtherNet/IP", 3389 => "Remote Desktop",
        445 => "file sharing", 139 => "file sharing (old)", 9100 => "printing", 631 => "printing (IPP)", 5000 => "Synology / UPnP / web",
        7070 => "video (alt. RTSP)", 8554 => "video (alt. RTSP)", 10001 => "Kantech / serial-over-IP",
        _ => "",
    };

    // ------------------------------------------------------------------ the device's log (Health tab)

    private void RefreshLogs()
    {
        if (_device is not { } d) { _logs.Text = ""; return; }
        string text = LogFor?.Invoke(d) ?? "";
        _logs.Text = text.Length > 0 ? text : "Nothing logged about this device yet.";
        _logs.SelectionStart = _logs.TextLength;
        _logs.ScrollToCaret();
    }

    /// <summary>A line was added to the session log: show it if it is about the device on screen.</summary>
    public void LogAdded(string line)
    {
        if (_device is { } d && _tabStrip.Current == TabHealth && LogMentions(line, d)) RefreshLogs();
    }

    /// <summary>Is the line about this device (its IP as a whole address, or its MAC)?</summary>
    public static bool LogMentions(string line, Device d)
    {
        string ip = d.Ip.ToString();
        for (int i = line.IndexOf(ip, StringComparison.Ordinal); i >= 0; i = line.IndexOf(ip, i + 1, StringComparison.Ordinal))
        {
            bool before = i == 0 || !(char.IsDigit(line[i - 1]) || line[i - 1] == '.');
            int end = i + ip.Length;
            bool after = end == line.Length || !(char.IsDigit(line[end]) || line[end] == '.' && end + 1 < line.Length && char.IsDigit(line[end + 1]));
            if (before && after) return true;
        }
        return d.Mac is { Length: > 0 } mac && line.Contains(mac, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ logins

    private static string DeviceId(Device d) => $"{d.Ip}|{d.Mac}";

    private static string ServiceKey(Device d, LoginService service) => CredentialStore.KeyFor(d.Mac, d.Ip.ToString()) + "#" + service;

    /// <summary>
    /// Login to try on one service: the one that worked there before, else the one saved for this camera - skipping
    /// any this service refused. The last login that worked on another camera is only tried when the user turned
    /// "reuse the site login" on in Settings: never trying other devices' passwords unasked is the rule.
    /// </summary>
    internal static Credentials? PickLogin(Device d, DeviceTools tools, LoginService service)
    {
        if (tools.DemoLogin != null) return tools.DemoLogin;
        var store = tools.Store;
        return Logins.Pick(DeviceId(d), service, new[]
        {
            store?.Get(ServiceKey(d, service)), store?.Get(CredentialStore.KeyFor(d.Mac, d.Ip.ToString())),
            tools.SiteLogin(),
            tools.ReuseSiteLogin() ? store?.Get(CredentialStore.LastUsedKey) : null,
        });
    }

    /// <summary>A service accepted a login: remember it (encrypted) for this service, this camera and the site.</summary>
    private static void Remember(Device d, DeviceTools tools, LoginService service, Credentials login)
    {
        if (tools.DemoLogin != null || tools.Store is not { } store) return;
        store.Save(ServiceKey(d, service), login);
        store.Save(CredentialStore.KeyFor(d.Mac, d.Ip.ToString()), login); // also becomes the last used
        tools.SiteLoginWorked?.Invoke(login);
    }

    /// <summary>
    /// The camera's password was changed (Configure → Users &amp; passwords, or several cameras at once): save the new
    /// login for every service, so the old password is never tried again.
    /// </summary>
    internal static void SaveChangedLogin(Device d, DeviceTools tools, Credentials login)
    {
        if (tools.DemoLogin != null || tools.Store is not { } store) return;
        foreach (var service in Enum.GetValues<LoginService>()) store.Save(ServiceKey(d, service), login);
        store.Save(CredentialStore.KeyFor(d.Mac, d.Ip.ToString()), login);
    }

    private void UpdateLogin(Device d, DeviceTools tools, OnvifReport? onvif)
    {
        if (onvif == null || !onvif.Answered) return;
        if (onvif.LoginAccepted == true && _login != null)
        {
            Remember(d, tools, LoginService.Onvif, _login);
            _loginRow.Visible = false;
        }
        else if (onvif.LoginAccepted == false)
        {
            if (_login != null) Logins.Refuse(DeviceId(d), LoginService.Onvif, _login);
            AskLogin(_login == null
                ? "Enter the camera's user name and password to read its log, settings and video:"
                : $"ONVIF refused the login \"{_login.User}\". It will not be tried on ONVIF again automatically. Enter the right one:");
        }
    }

    /// <summary>The video stream is playing with this login: remember it, and tell apart "wrong password" from "separate ONVIF users".</summary>
    private void VideoLoginWorked(Device d, DeviceTools tools, Credentials? login, Credentials? onvifLogin)
    {
        if (login == null || _device != d) return;
        Remember(d, tools, LoginService.Video, login);
        if (_snapshot == null) return;
        _snapshot.VideoLoginAccepted = true;
        _snapshot.VideoLoginSameAsOnvif = login == onvifLogin;
        if (_snapshot.Onvif is { LoginAccepted: false })
        {
            if (_snapshot.VideoLoginSameAsOnvif)
                AskLogin($"The video plays with \"{login.User}\" but ONVIF refused it: this camera keeps separate ONVIF users. " +
                         "Enter the ONVIF user to read its log and settings (or add one with this name in the camera's web page):");
            ShowResult(HealthCheck.Analyse(_snapshot));
        }
        else _loginRow.Visible = false;
    }

    private void AskUrl(string note)
    {
        _urlNote.Text = note;
        if (_device is { } d)
        {
            int port = _snapshot != null ? HealthCheck.RtspPort(_snapshot) : 554;
            string current = _url.Text;
            _url.Items.Clear();
            foreach (var c in RtspPaths.Candidates(d.Ip.ToString(), d.Vendor, d.Description, port).Take(15)) _url.Items.Add(c);
            _url.Text = current.Length > 0 ? current
                : CustomUrls.GetValueOrDefault(d.Ip.ToString()) ?? FoundUrls.GetValueOrDefault(DeviceId(d))
                  ?? (_url.Items.Count > 0 ? (string)_url.Items[0]! : $"rtsp://{d.Ip}:{port}/");
        }
        _urlRow.Visible = true;
        _urlLine.Visible = false;
    }

    private void AskLogin(string note)
    {
        _loginNote.Text = note;
        if (_login != null && _user.Text.Length == 0) _user.Text = _login.User;
        _password.Text = "";
        _loginRow.Visible = true;
    }

    // ------------------------------------------------------------------ showing results

    private void ShowResult(HealthResult r)
    {
        _result = r;
        RefreshStatus();
        UpdateDetails();
        ShowView(_view);
    }

    private void ShowView(int view)
    {
        _view = view;
        _showDiagnosis.Primary = view == 0;
        _showEvents.Primary = view == 1;
        _showRaw.Primary = view == 2;
        foreach (var b in new[] { _showDiagnosis, _showEvents, _showRaw }) b.Invalidate();
        if (_result == null) return;
        _output.Font = view == 0 ? Theme.Body : Theme.Mono;
        _output.WordWrap = view == 0;
        string text = view switch
        {
            0 => _result.Diagnosis,
            1 => DiagnosisWriter.Timeline(_result.Events),
            _ => DiagnosisWriter.CollectedData(_result.Snapshot),
        };
        _output.Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        _output.SelectionStart = 0;
        _output.ScrollToCaret();
    }

    private void ShowReach(string text, bool join)
    {
        _reachNote.Text = text;
        _join.Visible = join;
        _reachRow.Visible = true;
        _reachProblem = join ? "The laptop is not in this device's network yet, so it cannot talk to it." : text;
        RefreshStatus();
    }

    private static Color Green => Theme.Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(15, 123, 15);
    private static Color Red => Theme.Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28);
    private static Color Amber => Theme.Dark ? Color.FromArgb(252, 225, 0) : Color.FromArgb(157, 93, 0);

    private void SetState(string text, Color color)
    {
        _state.Text = text;
        _state.ForeColor = color;
        _progress = text.Length > 0 ? text : null;
        if (color == Red) _checkError = text;
        RefreshStatus();
    }

    private static string[] Evidence(Device d) { lock (d) return d.Evidence.ToArray(); }

    private static DiscoverySource Sources(Device d) { lock (d) return d.Sources; }

    /// <summary>Plain-language status: the coloured sentence on top and the line per area, from everything known so far.</summary>
    private void RefreshStatus()
    {
        if (_device is not { } d)
        {
            _banner.Show(StatusLevel.Info, "", null);
            _statusList.Items = Array.Empty<StatusItem>();
            _healthChip.Visible = false;
            return;
        }
        if (_checkError != null && _result == null)
        {
            _banner.Show(StatusLevel.Problem, _checkError, "Press ↻ to check again.");
            return;
        }
        var s = PlainStatus.Build(new PlainStatusInput
        {
            Checking = _checking || _waitingForScan,
            Progress = _progress,
            IsCamera = _isCamera,
            ReachProblem = _reachProblem,
            Result = _result,
            Video = _vstate,
            LoginUser = (_videoLogin ?? _login)?.User,
            Category = d.Category,
            Confidence = d.Confidence,
            Vendor = _snapshot?.Onvif?.Manufacturer ?? d.Vendor,
            Model = _snapshot?.Onvif?.Model ?? d.Model,
            Evidence = Evidence(d),
            Scanning = _waitingForScan,
            Recorder = _recorder,
            RecorderChecking = _recorderChecking,
            Sources = Sources(d),
        });
        _banner.Show(s.Level, s.Headline, s.Advice);
        var attention = s.Items.Where(i => i.Level is StatusLevel.Problem or StatusLevel.Attention).ToList();
        _statusList.Items = _allChecks ? s.Items : attention;
        _allGood.Visible = !_allChecks && attention.Count == 0 && s.Level != StatusLevel.Checking && s.Items.Count > 0;
        _checksToggle.Text = _allChecks ? "Show only what needs attention" : $"Show all {s.Items.Count} checks";
        _checksToggle.Visible = s.Items.Count > attention.Count || _allChecks;
        UpdateToolsTab();
        ShowHealth(s);
        if (s.Level != StatusLevel.Checking && _result != null) StatusChanged?.Invoke(d, s);
    }

    /// <summary>The Live view's side panel and frames chart, once a second while the tab is shown.</summary>
    private void UpdateLiveInfo()
    {
        if (_device is not { } d || _tabStrip.Current != TabLive) return;
        var onvif = _snapshot?.Onvif;
        // The measurement follows the stream picked on the Health tab (the same order as the camera's profiles).
        int index = Math.Max(0, _streams.SelectedIndex);
        _liveInfo.Show(d, _live, onvif, index, "RTSP");
        _frameChart.Show(_live?.History ?? (IReadOnlyList<LiveSample>)Array.Empty<LiveSample>(), LiveInfoView.ProfileFor(onvif, index)?.FrameRate);
        _liveBox.Invalidate();
    }

    /// <summary>On the picture: LIVE and the stream (top left), the time (top right), what arrives (bottom right).</summary>
    private void PaintLiveOverlay(object? sender, PaintEventArgs e)
    {
        if (_liveBox.Image == null) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        void Pill(string text, Point at, Color back, Color fore, bool right = false)
        {
            var size = TextRenderer.MeasureText(g, text, Theme.ChipFont);
            var r = new Rectangle(right ? at.X - size.Width - 14 : at.X, at.Y, size.Width + 14, 22);
            using (var path = Theme.RoundedRect(r, 5))
            using (var b = new SolidBrush(back)) g.FillPath(b, path);
            TextRenderer.DrawText(g, text, Theme.ChipFont, r, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        bool playing = _previewCts != null;
        Pill(playing ? "● LIVE" : "PAUSED", new Point(10, 10), playing ? Color.FromArgb(0xC8, 0x3A, 0x3A) : Color.FromArgb(160, 30, 30, 30), Color.White);
        if (_liveStream.SelectedItem is string stream) Pill(stream, new Point(78, 10), Color.FromArgb(170, 17, 21, 28), Color.White);
        var p = LiveInfoView.ProfileFor(_snapshot?.Onvif, Math.Max(0, _streams.SelectedIndex));
        var parts = new List<string>();
        if (p?.Width is { } w && p.Height is { } h) parts.Add($"{w}×{h}");
        if (_live is { Seconds: > 2 } l)
        {
            parts.Add(p?.FrameRate is { } f ? $"{l.Fps:0.#}/{f:0.#} fps" : $"{l.Fps:0.#} fps");
            parts.Add($"{l.CurrentKbps / 1000:0.0} Mbit/s");
        }
        if (parts.Count > 0) Pill(string.Join("  ·  ", parts), new Point(_liveBox.Width - 10, _liveBox.Height - 32), Color.FromArgb(170, 17, 21, 28), Color.White, right: true);
        if (_focusOn && _sharpness > 0)
        {
            // Focus: the sharpness now against the best seen since Focus assist was turned on. Turn the focus until it peaks.
            double share = _sharpPeak > 0 ? _sharpness / _sharpPeak : 0;
            string word = share >= 0.95 ? "at its sharpest" : share >= 0.8 ? "close" : "turn the focus";
            Pill($"Focus {share * 100:0}% of best · {word}", new Point(10, _liveBox.Height - 32), share >= 0.95 ? Color.FromArgb(0x1E, 0x7D, 0x4F) : Color.FromArgb(170, 17, 21, 28), Color.White);
            using var frame = new Pen(Color.FromArgb(160, 255, 255, 255)) { DashStyle = DashStyle.Dash };
            var img = ImageArea();
            g.DrawRectangle(frame, img.X + img.Width / 4, img.Y + img.Height / 4, img.Width / 2, img.Height / 2);
        }
        if (_densityRow.Visible && p?.Width is { } pw)
        {
            double ppm = CameraAids.PixelsPerMetre(pw, (double)_densityDistance.Value, (double)_densityAngle.Value);
            double scene = CameraAids.SceneWidth((double)_densityDistance.Value, (double)_densityAngle.Value);
            Pill($"At {_densityDistance.Value} m: {ppm:0} px/m · {CameraAids.Purpose(ppm)} · scene {scene:0.#} m wide", new Point(10, 40), Color.FromArgb(200, 0x1F, 0x6F, 0xD1), Color.White);
        }
        else if (_densityRow.Visible)
            Pill("Pixel density needs the stream's resolution (log in so the camera tells it)", new Point(10, 40), Color.FromArgb(170, 17, 21, 28), Color.White);
    }

    private VendorInfo? _vendorInfo;

    /// <summary>
    /// The Tools tab: what used to be under Tools ▾ and More ▾, as cards with a line on what each does.
    /// Changes to the camera need it to answer over ONVIF; until then they say why they are greyed out.
    /// </summary>
    private Control BuildToolsTab()
    {
        FluentButton Btn(string text, Action act, bool change = false)
        {
            var b = new FluentButton { Text = text, MinimumSize = new Size(150, 36), Margin = new Padding(0, 0, 10, 8) };
            b.Click += (_, _) => { if (_device != null) act(); };
            if (change) _changeButtons.Add(b);
            return b;
        }
        FlowLayoutPanel Row(params Control[] cs) { var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 8, 0, 0) }; f.Controls.AddRange(cs); return f; }
        Label Note(string t) => new() { Text = t, AutoSize = true, Tag = "secondary", MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 0) };

        var check = Ui.Card("Check", false,
            Note("Runs from this laptop. Results show on the Health tab or in their own window."),
            Row(Btn("Check again", () => Start()), Btn("Ping…", () => PingRequested?.Invoke(_device!, null)),
                Btn("Trace the path…", () => TraceRequested?.Invoke(_device!, null)), Btn("Check a port…", AskAndCheckPort),
                Btn("Open ports", () => { ShowTab(TabHealth); ShowPorts(); }), Btn("Security details", () => { ShowTab(TabHealth); ShowSecurity(); })));
        var change = Ui.Card("Change the camera", false,
            Note("These change the camera itself and ask first. Restarting stops recording for about a minute."),
            Row(Btn("Log in…", () => { AskLogin(LoginPrompt); _user.Focus(); }),
                Btn("Change IP address…", ChangeAddress, change: true), Btn("Set the clock…", SetClock, change: true),
                Btn("Restart…", Restart, change: true)),
            _changeNote);
        var copy = Ui.Card("Copy", false,
            Row(Btn("Copy IP address", () => Ui.Copy(_device!.Ip.ToString())),
                Btn("Copy all details", () => { UpdateDetails(force: true); Ui.Copy(_details.Text); }),
                Btn("All details…", () => DetailsRequested?.Invoke(_device!))));
        _lagRun.Click += async (_, _) => { if (_lagCts != null) _lagCts.Cancel(); else if (_device != null) await RunLagTestAsync(); };
        var lag = Ui.Card("Why is it laggy?", false,
            Note("Pings the device 5 times a second for 30 seconds while its video is measured and, when the switch answers SNMP, its switch port is watched. Then says what most likely causes lag or dropped pings."),
            _lagRun, _lagVerdict, _lagCauses);
        var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, Padding = new Padding(16, 12, 16, 10) };
        foreach (var card in new Control[] { lag, check, change, copy })
        {
            card.Dock = DockStyle.None;
            card.Margin = new Padding(0, 0, 0, 14);
            stack.Controls.Add(card);
        }
        stack.Resize += (_, _) =>
        {
            int w = Math.Max(320, stack.ClientSize.Width - stack.Padding.Horizontal);
            foreach (Control c in stack.Controls) c.MinimumSize = c.MaximumSize = new Size(w, 0);
        };
        return stack;
    }

    /// <summary>The lag test: 150 pings over 30 s, the video and the switch port meanwhile, then the likely causes.</summary>
    private async Task RunLagTestAsync()
    {
        if (_device is not { } d || _tools is not { } tools) return;
        if (tools.DemoLogin != null) { _lagVerdict.Text = "The lag test needs a real network (Demo mode is on)."; _lagCauses.Text = ""; return; }
        var cts = _lagCts = new CancellationTokenSource();
        _lagRun.Text = "Stop";
        _lagCauses.Text = "";
        var source = tools.SourceFor(d.Ip);
        var pinger = new IcmpPinger();
        var replies = new List<double>();
        int sent = 0, lost = 0;
        long errorsBefore = _portErrorsTotal;
        var started = DateTime.Now;
        try
        {
            while (DateTime.Now - started < TimeSpan.FromSeconds(30) && !cts.IsCancellationRequested && ReferenceEquals(d, _device))
            {
                var tick = Task.Delay(200, cts.Token);
                PingResult r;
                try { r = await pinger.PingAsync(d.Ip, source, TimeSpan.FromSeconds(1), cts.Token); }
                catch (OperationCanceledException) { break; }
                sent++;
                if (r.Success) replies.Add(r.RoundTripMs); else lost++;
                _lagVerdict.Text = $"Testing… {(int)(DateTime.Now - started).TotalSeconds} of 30 s · {sent} pings, {lost} lost";
                try { await tick; } catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            _lagCts = null;
            _lagRun.Text = "Run the 30-second test";
        }
        if (!ReferenceEquals(d, _device) || sent < 10) { _lagVerdict.Text = "Stopped before there was enough to go on."; return; }
        var profile = LiveInfoView.ProfileFor(_snapshot?.Onvif, Math.Max(0, _streams.SelectedIndex));
        var live = _live is { Seconds: > 5 } l ? l : null;
        var port = _portReport;
        var input = new LagInput
        {
            PingsSent = sent,
            PingsLost = lost,
            AvgMs = replies.Count > 0 ? replies.Average() : 0,
            MaxMs = replies.Count > 0 ? replies.Max() : 0,
            JitterMs = LagCheck.Jitter(replies),
            LaptopWired = LaptopWired?.Invoke() ?? true,
            Fps = live?.Fps,
            SetFps = profile?.FrameRate,
            StreamLossPercent = live?.LossPercent,
            Kbps = live?.CurrentKbps,
            SetKbps = profile?.BitrateKbps,
            KeyframeSeconds = live?.KeyframeInterval ?? profile?.KeyframeSeconds,
            PortSpeedMbps = port?.SpeedMbps,
            PortDuplex = port?.Duplex,
            PortUp = port?.Up,
            PortNewErrors = port != null ? _portErrorsTotal - errorsBefore : null,
        };
        var causes = LagCheck.Explain(input);
        _lagVerdict.Text = LagCheck.Verdict(causes);
        var measured = new List<string>
        {
            $"Pings: {sent} sent, {lost} lost, average {input.AvgMs:0} ms, worst {input.MaxMs:0} ms, jitter {input.JitterMs:0.#} ms",
            live != null ? $"Video: {live.Fps:0.#} fps{(profile?.FrameRate is { } f ? $" of {f:0.#} set" : "")}, {live.CurrentKbps / 1000:0.#} Mbit/s, {live.LossPercent:0.#}% lost"
                         : "Video: not measured (the stream is not known yet; log in so the camera tells it)",
            port != null ? $"Switch port: {port.SpeedMbps} Mbit/s {port.Duplex}, {input.PortNewErrors} errors during the test"
                         : "Switch port: not checked (needs the switch to answer SNMP; set the community in Settings)",
        };
        _lagCauses.Text = string.Join("\n", causes.Select(c => $"•  {c.Title}: {c.Evidence} {c.Advice}")) + (causes.Count > 0 ? "\n\n" : "") +
                          "Measured: " + string.Join(" · ", measured);
        tools.Log($"{d.Ip}: lag test: {_lagVerdict.Text}");
    }

    /// <summary>Whether the laptop is plugged in (false: on Wi-Fi), for the lag test.</summary>
    public Func<bool>? LaptopWired { get; set; }

    /// <summary>Greys out the camera changes until it answers over ONVIF, and says why.</summary>
    private void UpdateToolsTab()
    {
        bool onvif = _snapshot?.Onvif?.Answered == true;
        foreach (var b in _changeButtons) b.Enabled = onvif;
        _changeNote.Text = onvif ? "" : _snapshot == null ? "Wait for the check to finish." : "Needs a camera that answers over ONVIF. Log in first if it asks for a password.";
        _changeNote.Visible = _changeNote.Text.Length > 0;
    }

    private async Task ReadVendorAsync(Device d, Credentials login, IPAddress? source, CancellationToken ct)
    {
        string? vendor;
        int port;
        lock (d)
        {
            vendor = _snapshot?.Onvif?.Manufacturer ?? d.Vendor;
            port = d.OpenPorts.Contains(80) ? 80 : d.OpenPorts.Contains(8080) ? 8080 : 80;
        }
        if (!VendorApi.IsHikvision(vendor) && !VendorApi.IsDahua(vendor)) return;
        VendorInfo? info;
        try { info = await Task.Run(() => VendorApi.ReadAsync(d.Ip, port, login, vendor, source, ct), ct); }
        catch (Exception) { return; }
        if (info == null || ct.IsCancellationRequested || !ReferenceEquals(d, _device)) return;
        _vendorInfo = info;
        lock (d)
        {
            if (d.Firmware == null && info.Firmware != null) d.Firmware = info.Firmware;
            if (d.Model == null && info.Model != null) d.Model = info.Model;
        }
        _factsKey = null;
        UpdateFacts();
    }

    /// <summary>Where the picture is drawn inside the box (Zoom keeps its shape).</summary>
    private Rectangle ImageArea()
    {
        if (_liveBox.Image is not { } img || img.Width == 0 || img.Height == 0) return _liveBox.ClientRectangle;
        double scale = Math.Min((double)_liveBox.Width / img.Width, (double)_liveBox.Height / img.Height);
        int w = (int)(img.Width * scale), h = (int)(img.Height * scale);
        return new Rectangle((_liveBox.Width - w) / 2, (_liveBox.Height - h) / 2, w, h);
    }

    /// <summary>The picture's sharpness, on a small grey copy (fast enough for every frame).</summary>
    private void MeasureSharpness(Bitmap frame)
    {
        try
        {
            const int w = 192, h = 108;
            using var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(frame, 0, 0, w, h);
            }
            var data = small.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var grey = new byte[w * h];
            try
            {
                var row = new byte[data.Stride];
                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                    for (int x = 0; x < w; x++) grey[y * w + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8);
                }
            }
            finally { small.UnlockBits(data); }
            _sharpness = CameraAids.Sharpness(grey, w, h);
            _sharpPeak = Math.Max(_sharpPeak, _sharpness);
        }
        catch (Exception) { /* a frame that cannot be read is skipped */ }
    }

    /// <summary>Records a clip of the stream shown in Live view to an MP4 file (as the camera sends it).</summary>
    private async Task RecordClipAsync(int seconds)
    {
        if (_device is not { } d) return;
        var streams = PreviewStreams();
        string? ffmpeg = ExternalTool.Find(FfmpegLivePreview.FfmpegExe);
        if (streams.Count == 0 || ffmpeg == null)
        {
            _liveNote.Text = ffmpeg == null ? "Recording needs ffmpeg.exe in Camera Finder's tools folder." : "The video stream is not known yet, so there is nothing to record.";
            return;
        }
        var (name, url) = streams[Math.Clamp(_liveStream.SelectedIndex, 0, streams.Count - 1)];
        string safe = string.Concat(_title.Text.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        using var dlg = new SaveFileDialog { Filter = "Video (*.mp4)|*.mp4", FileName = $"{safe} {DateTime.Now:yyyy-MM-dd HHmmss}.mp4", Title = "Save the clip" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        var cts = _recordCts = new CancellationTokenSource();
        _liveRecord.Text = "Stop recording";
        _liveRecord.Danger = true;
        _liveRecord.Invalidate();
        _liveNote.Text = $"Recording {seconds} s of {name}…";
        var started = DateTime.Now;
        string? why;
        try { why = await ClipRecorder.RecordAsync(ffmpeg, url, _videoLogin, _ffprobeSource, seconds, dlg.FileName, cts.Token); }
        catch (Exception ex) { why = ex.Message; }
        _recordCts = null;
        _liveRecord.Text = "Record clip ▾";
        _liveRecord.Danger = false;
        _liveRecord.Invalidate();
        if (!ReferenceEquals(d, _device)) return;
        _liveNote.Text = why == null ? $"Saved {(DateTime.Now - started).TotalSeconds:0} s of video to {dlg.FileName}." : "Not recorded: " + why;
        _tools?.Log($"{d.Ip}: clip " + (why == null ? $"saved to {dlg.FileName}" : "not recorded: " + why));
    }

    /// <summary>The health chip after the device's name, from its checks (only once some have finished).</summary>
    private void ShowHealth(StatusSummary s)
    {
        var scored = s.Items.Where(i => i.Level is StatusLevel.Good or StatusLevel.Attention or StatusLevel.Problem).ToList();
        if (scored.Count == 0 || s.Level == StatusLevel.Checking) { _healthChip.Visible = false; return; }
        int score = (int)Math.Round(100.0 * scored.Sum(i => i.Level == StatusLevel.Good ? 1.0 : i.Level == StatusLevel.Attention ? 0.5 : 0) / scored.Count);
        var (word, tone) = s.Level switch
        {
            StatusLevel.Problem => ("Problem", Theme.Tone.Crit),
            StatusLevel.Attention => ("Needs attention", Theme.Tone.Warn),
            _ => ("Good", Theme.Tone.Ok),
        };
        _healthChip.Text = $"Health {score} · {word}";
        _healthChip.Tone = tone;
        _healthChip.Fit();
        _healthChip.Visible = true;
        _healthChip.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) StopPreview();
        base.Dispose(disposing);
    }

    private void Post(Action action)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke(new MethodInvoker(() => { if (!IsDisposed) action(); })); }
        catch (InvalidOperationException) { /* closing */ }
    }
}

/// <summary>Bandwidth over the last two minutes as a filled line, with key frames marked and the configured maximum as a dashed line.</summary>
internal sealed class Sparkline : Control
{
    private IReadOnlyList<LiveSample> _data = Array.Empty<LiveSample>();

    public Sparkline()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public IReadOnlyList<LiveSample> Data { get => _data; set { _data = value; Invalidate(); } }
    /// <summary>Configured maximum bitrate (kbit/s), drawn as a dashed line.</summary>
    public double? Peak { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var area = new RectangleF(1, 4, Width - 2, Height - 18);
        using (var axis = new Pen(Theme.CardBorder)) g.DrawLine(axis, area.Left, area.Bottom, area.Right, area.Bottom);
        if (_data.Count < 2)
        {
            TextRenderer.DrawText(g, "waiting for video…", Font, ClientRectangle, Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        double max = Math.Max(_data.Max(s => s.Kbps), Peak ?? 0) * 1.15;
        if (max <= 0) max = 1;
        // Fill the width from the start: 30 s at first, growing to the full two minutes.
        int window = Math.Clamp(_data.Count, 30, LiveStats.HistorySeconds);
        float step = area.Width / (window - 1);
        float x0 = area.Right - step * (_data.Count - 1);
        PointF At(int i) => new(x0 + step * i, area.Bottom - (float)(_data[i].Kbps / max) * area.Height);

        var pts = Enumerable.Range(0, _data.Count).Select(At).ToArray();
        using (var fill = new GraphicsPath())
        {
            fill.AddLines(pts);
            fill.AddLine(pts[^1], new PointF(pts[^1].X, area.Bottom));
            fill.AddLine(new PointF(pts[^1].X, area.Bottom), new PointF(pts[0].X, area.Bottom));
            fill.CloseFigure();
            using var brush = new SolidBrush(Color.FromArgb(Theme.Dark ? 70 : 45, Theme.Accent));
            g.FillPath(brush, fill);
        }
        using (var line = new Pen(Theme.Accent, 1.8f)) g.DrawLines(line, pts);
        using (var key = new SolidBrush(Theme.Accent))
            for (int i = 0; i < _data.Count; i++)
                if (_data[i].KeyFrame) g.FillEllipse(key, pts[i].X - 1.5f, pts[i].Y - 1.5f, 3, 3);
        if (Peak is { } p && p > 0)
        {
            float y = area.Bottom - (float)(p / max) * area.Height;
            using var dash = new Pen(Theme.TextSecondary) { DashStyle = DashStyle.Dash };
            g.DrawLine(dash, area.Left, y, area.Right, y);
        }
        string scale = $"{LogNormalizer.Mbps(max / 1.15)} max shown · last {_data.Count} s";
        TextRenderer.DrawText(g, scale, Font, new Point(0, Height - 15), Theme.TextSecondary);
    }
}
