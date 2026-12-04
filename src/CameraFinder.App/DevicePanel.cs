using System.Drawing.Drawing2D;
using System.Net;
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
    /// <summary>Saved name and notes of a device, for the Details tab.</summary>
    public Func<Device, CameraFinder.Core.Data.DeviceProfile?>? Profile { get; init; }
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
    public event Action<Device, IPAddress?>? PingRequested;
    public event Action<Device, IPAddress?>? TraceRequested;
    /// <summary>"Open in window" (side panel only): show this device in its own window.</summary>
    public event Action<Device>? PopOutRequested;

    // Stream addresses typed in by hand, per device IP (cameras with ONVIF off, phones, encoders...).
    private static readonly Dictionary<string, string> CustomUrls = new();
    /// <summary>Stream addresses found automatically (asked the camera), per device, for this session.</summary>
    private static readonly Dictionary<string, string> FoundUrls = new();

    // Logins a camera refused this session, per service (ONVIF and video keep separate users on many cameras): never
    // retried automatically on that service, so clicking through cameras cannot lock accounts.
    private static readonly LoginBook Logins = new();

    private readonly Label _title = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _subtitle = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _state = new() { AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
    private readonly FluentButton _open = new() { Text = "Open web page", Primary = true, MinimumSize = new Size(120, 32) };
    private readonly FluentButton _ping = new() { Text = "Ping", MinimumSize = new Size(60, 32) };
    private readonly FluentButton _trace = new() { Text = "Trace", MinimumSize = new Size(60, 32) };
    private readonly FluentButton _copy = new() { Text = "Copy IP", MinimumSize = new Size(70, 32) };
    private readonly FluentButton _again = new() { Text = "↻", MinimumSize = new Size(36, 32) };
    private readonly FluentButton _loginBtn = new() { Text = "Log in", MinimumSize = new Size(64, 32) };
    private readonly FluentButton _popOut = new() { Text = "Open in window", MinimumSize = new Size(110, 32) };

    // Plain-language status: one coloured sentence with what to do, and a line per area (connection, login, video…).
    private readonly StatusBanner _banner = new();
    private readonly StatusList _statusList = new();
    private readonly VideoState _vstate = new();
    private readonly bool _full;          // in its own window: tabs (Overview, Video & network, Details, Diagnosis)
    private string? _progress;            // what the check is doing now
    private string? _checkError;          // the check itself failed
    private string? _reachProblem;        // why the laptop cannot talk to it yet
    private bool _checking;
    private bool _isCamera;
    private Device? _elsewhere;           // side panel: this device is open in its own window
    private readonly TextBox _details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = false };
    private readonly FluentButton _copyDetails = new() { Text = "Copy details", MinimumSize = new Size(100, 30) };
    private readonly List<(FluentButton Tab, Control Page)> _tabs = new();
    private readonly Panel _line = new() { Dock = DockStyle.Top, Height = 1 };

    private readonly FlowLayoutPanel _reachRow = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _reachNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 8, 6, 0) };
    private readonly FluentButton _join = new() { Text = "Add temporary IP" };

    private readonly FlowLayoutPanel _loginRow = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _loginNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 2) };
    private readonly TextBox _user = new() { Width = 110, PlaceholderText = "user", Margin = new Padding(0, 4, 3, 3) };
    private readonly TextBox _password = new() { Width = 110, PlaceholderText = "password", UseSystemPasswordChar = true, Margin = new Padding(3, 4, 3, 3) };
    private readonly FluentButton _useLogin = new() { Text = "Use", Primary = true, MinimumSize = new Size(60, 32) };

    private readonly Label _pathTitle = Heading("Path (trace)");
    private readonly Label _path = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _portTitle = Heading("Switch port bandwidth (SNMP)");
    private readonly Label _port = new() { AutoSize = true, MaximumSize = new Size(400, 0), Tag = "secondary", Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _portKbps = new() { AutoSize = true, Text = "", Margin = new Padding(0, 0, 0, 0) };
    private readonly Sparkline _portGraph = new() { Height = 56, Margin = new Padding(0, 2, 0, 4), Visible = false };
    private readonly FlowLayoutPanel _snmpRow = new() { AutoSize = true, WrapContents = true, Visible = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _snmpNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 2, 0, 2) };
    private readonly TextBox _community = new() { Width = 160, PlaceholderText = "SNMP community", Margin = new Padding(0, 4, 3, 3) };
    private readonly FluentButton _useCommunity = new() { Text = "Use", Primary = true, MinimumSize = new Size(60, 32) };
    private readonly Label _delayTitle = Heading("Live view delay");
    private readonly Label _delay = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 0, 0, 4) };
    private readonly FluentButton _flash = new() { Text = "Measure camera delay (flash test)…", MinimumSize = new Size(120, 32), Enabled = false };
    private readonly Label _diagTitle = Heading("Diagnosis");
    private readonly Label _bwTitle = new() { Text = "Video stream", AutoSize = true, Margin = new Padding(0, 10, 8, 2) };
    // One status line for the whole video section: finding the address, connecting, playing, needs login, not found.
    private readonly Label _videoStatus = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 2, 0, 2) };
    // The address in use and where it came from, with a small link to change it.
    private readonly Label _urlText = new() { AutoSize = true, MaximumSize = new Size(330, 0), Tag = "secondary", Margin = new Padding(0, 0, 6, 0) };
    private readonly LinkLabel _changeUrl = new() { Text = "Change", AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
    private readonly FlowLayoutPanel _urlLine = new() { AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 4) };
    private readonly FluentButton _findUrl = new() { Text = "Find automatically", MinimumSize = new Size(120, 32) };
    private readonly ComboBox _streams = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(0, 0, 0, 0) };
    private readonly Label _kbps = new() { AutoSize = true, Text = "-", Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _bwDetails = new() { AutoSize = true, MaximumSize = new Size(400, 0), Tag = "secondary", Margin = new Padding(0, 0, 0, 4) };
    private readonly Sparkline _graph = new() { Height = 70, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 6) };
    private readonly FlowLayoutPanel _urlRow = new() { AutoSize = true, WrapContents = true, Visible = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _urlNote = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 2) };
    private readonly ComboBox _url = new() { Width = 300, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0, 4, 3, 3) };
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

    /// <param name="full">In its own window: a header with the status and buttons, and tabs below. Otherwise one scrolling column (side panel).</param>
    public DevicePanel(bool full = false)
    {
        _full = full;
        Dock = DockStyle.Fill;
        var buttons = full ? Flow(_open, _loginBtn, _ping, _trace, _copy) : Flow(_open, _loginBtn, _ping, _trace, _copy, _popOut);
        var titleRow = Flow(_title, _again);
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
        var header = new Control[] { titleRow, _subtitle, _banner, buttons, _reachRow, _loginRow };
        var video = new Control[] { bwHeader, _videoStatus, _urlLine, _urlRow, _kbps, _bwDetails, _graph, _video, _delayTitle, _delay, _flash };
        var network = new Control[] { _portTitle, _portKbps, _port, _snmpRow, _portGraph, _pathTitle, _path };
        if (!full)
        {
            // Side panel: one column that scrolls on a small screen instead of squeezing the diagnosis out of sight.
            AutoScroll = true;
            AutoScrollMinSize = new Size(0, 1500);
            _output.MinimumSize = new Size(100, 240);
            Controls.Add(Stack(new Padding(14, 10, 14, 10), fillLast: true,
                header.Concat(new Control[] { _statusList }).Concat(video).Concat(network).Concat(new Control[] { _diagTitle, views, _output }).ToArray()));
        }
        else
        {
            // Own window: header (name, plain-language status, buttons, login) fixed on top, tabs below.
            var strip = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            var pages = new Panel { Dock = DockStyle.Fill };
            void Tab(string name, Control page)
            {
                var b = new FluentButton { Text = name, MinimumSize = new Size(110, 32), Margin = new Padding(0, 0, 4, 0) };
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                pages.Controls.Add(page);
                strip.Controls.Add(b);
                _tabs.Add((b, page));
                b.Click += (_, _) => SelectTab(page);
            }
            var overviewNote = new Label { AutoSize = true, Tag = "secondary", MaximumSize = new Size(640, 0), Margin = new Padding(0, 6, 0, 0),
                Text = "Checked automatically. Press ↻ to check again. The Video & network tab has the live numbers and graphs." };
            Tab("Overview", Scroller(Stack(new Padding(14, 12, 14, 10), fillLast: false, _statusList, overviewNote)));
            Tab("Video & network", Scroller(Stack(new Padding(14, 6, 14, 10), fillLast: false, video.Concat(network).ToArray())));
            var detailsPage = Stack(new Padding(14, 10, 14, 10), fillLast: true, Flow(_copyDetails), _details);
            Tab("Details", detailsPage);
            _output.MinimumSize = new Size(100, 100);
            Tab("Diagnosis", Stack(new Padding(14, 10, 14, 10), fillLast: true, views, _output));
            var top = Stack(new Padding(16, 12, 16, 0), fillLast: false, header.Append(strip).ToArray());
            top.AutoSize = true;
            top.Dock = DockStyle.Top;
            Controls.Add(pages);
            Controls.Add(_line);
            Controls.Add(top);
            SelectTab(_tabs[0].Page);
        }

        var tips = new ToolTip { AutoPopDelay = 15000 };
        tips.SetToolTip(_kbps, "Bandwidth the camera's video stream uses right now, measured on the wire every second.");
        tips.SetToolTip(_streams, "Which of the camera's streams to measure (the NVR usually records the main stream).");
        tips.SetToolTip(_findUrl, "Ask the camera about the usual stream addresses for its brand (and common ones) and use the first that has video.");
        tips.SetToolTip(_trace, "Path to the device hop by hop, like mtr.");
        tips.SetToolTip(_again, "Run all checks again.");

        _open.Click += (_, _) => { if (_device != null) OpenWebPage?.Invoke(_device); };
        _ping.Click += (_, _) => { if (_device != null) PingRequested?.Invoke(_device, _reach?.Source); };
        _trace.Click += (_, _) => { if (_device != null) TraceRequested?.Invoke(_device, _reach?.Source); };
        _copy.Click += async (_, _) =>
        {
            if (_device == null) return;
            try { Clipboard.SetText(_device.Ip.ToString()); } catch (Exception) { return; }
            _copy.Text = "Copied ✓";
            await Task.Delay(1500);
            if (!IsDisposed) _copy.Text = "Copy IP";
        };
        _again.Click += (_, _) => Start();
        _loginBtn.Click += (_, _) =>
        {
            if (_device == null) return;
            if (_loginRow.Visible && _loginNote.Text == LoginPrompt) { _loginRow.Visible = false; return; }
            AskLogin(LoginPrompt);
            _user.Focus();
        };
        _popOut.Click += (_, _) => { if ((_elsewhere ?? _device) is { } d) PopOutRequested?.Invoke(d); };
        _copyDetails.Click += (_, _) => Ui.Copy(_details.Text);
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
        _flash.Click += (_, _) => RunFlashTest();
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
            else if (rows[i] is Sparkline or StatusBanner or StatusList) rows[i].Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            else rows[i].Anchor = AnchorStyles.Left | AnchorStyles.Top;
            t.Controls.Add(rows[i], 0, i);
        }
        if (!fillLast) { t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.Dock = DockStyle.Top; }
        return t;
    }

    private static Panel Scroller(Control content)
    {
        var p = new Panel { AutoScroll = true };
        p.Controls.Add(content);
        return p;
    }

    private void SelectTab(Control page)
    {
        foreach (var (tab, pg) in _tabs)
        {
            bool on = pg == page;
            tab.Primary = on;
            tab.Invalidate();
            pg.Visible = on;
        }
    }

    /// <summary>Own window: show the tab with this name ("Video & network"…).</summary>
    public void ShowTab(string name)
    {
        foreach (var (tab, pg) in _tabs) if (tab.Text == name) SelectTab(pg);
    }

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
        foreach (var h in new[] { _bwTitle, _pathTitle, _portTitle, _delayTitle, _diagTitle }) h.Font = Theme.BodyStrong;
        _portKbps.Font = new Font(Theme.Subtitle.FontFamily, 14F, FontStyle.Bold);
        _portGraph.BackColor = Theme.Card;
        _path.Font = Theme.Body;
        _kbps.Font = new Font(Theme.Subtitle.FontFamily, 20F, FontStyle.Bold);
        _output.Font = Theme.Body;
        _output.ForeColor = Theme.Text;
        _graph.BackColor = Theme.Card;
        if (Theme.Icons != null) { _again.Font = Theme.Icons; _again.Text = "\uE72C"; } // Refresh icon
        _banner.ApplyTheme();
        _line.BackColor = Theme.CardBorder;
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
        _elsewhere = null;
        _device = d;
        _url.Text = "";
        _result = null;
        _snapshot = null;
        _flashResult = null;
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

    /// <summary>Side panel: the device is open in its own window, so its checks run there (not twice).</summary>
    public void ShowElsewhere(Device d)
    {
        if (ReferenceEquals(_elsewhere, d)) return;
        Clear();
        _elsewhere = d;
        _title.Text = string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description;
        _subtitle.Text = "Open in its own window. Its checks run there.";
        _popOut.Text = "Show its window";
        _popOut.Enabled = true;
    }

    /// <summary>Stops everything (e.g. before a new scan).</summary>
    public void Stop()
    {
        _debounce.Stop();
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
        _subtitle.Text = string.Join("  ·  ", new[] { d.Ip.ToString(), d.Vendor, d.Mac, d.OpenPorts.Count > 0 ? "ports " + d.OpenPortsText : null }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        _open.Enabled = true;
        _popOut.Text = "Open in window";
        UpdateDetails();
    }

    /// <summary>Details tab: everything known about the device, plus what the camera told over ONVIF.</summary>
    private void UpdateDetails()
    {
        if (!_full || _device is not { } d) return;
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
        _subtitle.Text = "Select a device in the list: it is checked automatically. Double-click it to open it in its own window.";
        SetState("", Theme.TextSecondary);
        foreach (var b in new[] { _open, _ping, _trace, _copy, _again, _loginBtn, _popOut }) b.Enabled = false;
        _elsewhere = null;
        ResetSections();
        _output.Text = "";
    }

    private void ResetSections()
    {
        foreach (var b in new[] { _ping, _trace, _copy, _again, _loginBtn, _popOut }) b.Enabled = _device != null;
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
        _flash.Enabled = false;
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
            _login = loginOverride ?? (camera ? PickLogin(d, tools, LoginService.Onvif) : null);
            _videoLogin = loginOverride ?? (camera ? PickLogin(d, tools, LoginService.Video) : null);
            var check = tools.Health();
            var progress = new Progress<string>(s => { if (!ct.IsCancellationRequested) SetState(s, Theme.TextSecondary); });
            var options = new HealthCheckOptions { Login = _login, CheckStream = false, CheckOnvif = camera, SourceIsTemporary = tools.IsTemporary(reach.Source) };
            var result = await Task.Run(() => check.RunAsync(d, reach.Source, options, progress, ct), ct);
            if (ct.IsCancellationRequested) return;
            _snapshot = result.Snapshot;
            _snapshot.NotChecked.RemoveAll(n => n.StartsWith("Video stream not checked"));
            _snapshot.Port = _portReport;
            ShowPath(_snapshot.Path);
            UpdateLogin(d, tools, _snapshot.Onvif);
            // No login of its own for video yet: try the one ONVIF was given (even if ONVIF refused it - ONVIF users are
            // often separate - unless the video already refused it).
            if (_videoLogin == null && _login != null && !Logins.IsRefused(DeviceId(d), LoginService.Video, _login)) _videoLogin = _login;
            ShowResult(HealthCheck.Analyse(_snapshot));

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
            _ffprobeSource = options.SourceIsTemporary ? reach.Source : null;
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
                        _delay.Text = string.Join(Environment.NewLine, DiagnosisWriter.DelayLines(MergeFlash(delay)));
                        _flash.Enabled = true;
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
                        _snapshot.Delay = MergeFlash(stats.Delay.Report());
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

    private DelayReport? _flashResult;

    /// <summary>Keep the flash test's result when the live numbers are refreshed.</summary>
    private DelayReport MergeFlash(DelayReport r)
    {
        if (_flashResult is { } f && r.CameraDelay == null && r.FlashesShown == 0)
        {
            r.CameraDelay = f.CameraDelay; r.CameraDelayMin = f.CameraDelayMin; r.CameraDelayMax = f.CameraDelayMax;
            r.FlashesSeen = f.FlashesSeen; r.FlashesShown = f.FlashesShown;
        }
        return r;
    }

    private void RunFlashTest()
    {
        if (_live is not { } stats || _snapshot == null) return;
        using var w = new FlashTestWindow(stats.Delay);
        w.ShowDialog(FindForm());
        if (w.Result is not { } r) return;
        _flashResult = r;
        _snapshot.Delay = MergeFlash(stats.Delay.Report());
        _delay.Text = string.Join(Environment.NewLine, DiagnosisWriter.DelayLines(_snapshot.Delay));
        ShowResult(HealthCheck.Analyse(_snapshot));
        ShowView(0);
    }

    // ------------------------------------------------------------------ logins

    private static string DeviceId(Device d) => $"{d.Ip}|{d.Mac}";

    private static string ServiceKey(Device d, LoginService service) => CredentialStore.KeyFor(d.Mac, d.Ip.ToString()) + "#" + service;

    /// <summary>
    /// Login to try on one service: the one that worked there before, else the one saved for this camera - skipping
    /// any this service refused. The last login that worked on another camera is only tried when the user turned
    /// "reuse the site login" on in Settings: never trying other devices' passwords unasked is the rule.
    /// </summary>
    private static Credentials? PickLogin(Device d, DeviceTools tools, LoginService service)
    {
        if (tools.DemoLogin != null) return tools.DemoLogin;
        var store = tools.Store;
        return Logins.Pick(DeviceId(d), service, new[]
        {
            store?.Get(ServiceKey(d, service)), store?.Get(CredentialStore.KeyFor(d.Mac, d.Ip.ToString())),
            tools.ReuseSiteLogin() ? store?.Get(CredentialStore.LastUsedKey) : null,
        });
    }

    /// <summary>A service accepted a login: remember it (encrypted) for this service, this camera and the site.</summary>
    private static void Remember(Device d, DeviceTools tools, LoginService service, Credentials login)
    {
        if (tools.DemoLogin != null || tools.Store is not { } store) return;
        store.Save(ServiceKey(d, service), login);
        store.Save(CredentialStore.KeyFor(d.Mac, d.Ip.ToString()), login); // also becomes the last used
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

    /// <summary>Plain-language status: the coloured sentence on top and the line per area, from everything known so far.</summary>
    private void RefreshStatus()
    {
        if (_device is not { } d)
        {
            _banner.Show(StatusLevel.Info, "", null);
            _statusList.Items = Array.Empty<StatusItem>();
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
        });
        _banner.Show(s.Level, s.Headline, s.Advice);
        _statusList.Items = s.Items;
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
