using System.Diagnostics;
using System.Net;
using CameraFinder.Core.Capture;
using CameraFinder.Core.Data;
using CameraFinder.Core.Dhcp;
using CameraFinder.Core.Discovery;
using CameraFinder.Core.Export;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>What the pages may ask of the main window.</summary>
internal interface IShell
{
    AppServices Services { get; }
    IReadOnlyCollection<Device> ScannedDevices { get; }
    Adapter? ChosenAdapter { get; }
    Device? SelectedDevice { get; }
    DateTime? LastScan { get; }
    void ShowPage(Page page);
    Page DiscoveryPage { get; }
    Page NetworkPage { get; }
    /// <summary>Devices whose status is a problem or needs attention (Status column).</summary>
    int ProblemCount { get; }
    void Log(string message);
    /// <summary>Opens a device page: in the built-in browser or the default browser (Settings).</summary>
    void OpenWeb(string url, Device? device = null, bool external = false);
    Task ScanAsync();
    Task<bool> EnsureIsolationAsync(Adapter adapter);
    void Select(Device device);
    /// <summary>Edit (and save) the inventory profile of a device.</summary>
    void EditProfile(Device device);
    /// <summary>Runs one of the device tools (browser bar).</summary>
    Task RunDeviceToolAsync(Device device, DeviceTool tool);
    /// <summary>Opens a device page in compatibility mode (Internet Explorer engine, for old camera plugins).</summary>
    void OpenCompatibility(string url);

    // Customer sites
    CameraFinder.Core.Data.Site? CurrentSite { get; }
    void OpenSite(CameraFinder.Core.Data.Site site);
    /// <summary>New site (null) or edit one.</summary>
    void EditSite(CameraFinder.Core.Data.Site? site);
    void DeleteSite(CameraFinder.Core.Data.Site site);
    /// <summary>The service report for a site (null: the current one, or this network).</summary>
    void ShowReport(CameraFinder.Core.Data.Site? site);
    void ExportSite(CameraFinder.Core.Data.Site site);
    void ImportSite();
    void SetSite(CameraFinder.Core.Data.Site? site);

    /// <summary>A device's name as the list shows it (its saved name, or what it calls itself).</summary>
    string NameOf(Device device);
    /// <summary>Checks every device found again (status, login, ONVIF).</summary>
    void RecheckAll();
    /// <summary>The Devices page, to tick devices for Bulk operations.</summary>
    void ShowDevicesToTick();
    void ShowSettings();
    /// <summary>The Devices page with this in its search box.</summary>
    void FilterDevices(string text);
}

/// <summary>What the browser (and other pages) can do to a device.</summary>
internal enum DeviceTool
{
    Overview, LiveView, Channels, Technical, Details, Ping, Trace, RtspInfo, WebPage, Compatibility,
    ChangeAddress, SetClock, Restart, Reconnect,
}

/// <summary>
/// Main window: a sidebar with six areas - Sites, Device Manager, Network, Web pages, Activity, Settings. Device
/// Manager is the scan screen: pick the adapter, Scan, filter and search the device list, work on several devices at
/// once; clicking a device opens its page (Overview, Live view, Configure, Health, Logs) in place of the list.
/// </summary>
internal sealed partial class MainForm : Form, IShell, IBulkHost
{
    // Buttons size themselves to their text (AutoSize) so nothing is cut off at 125% / 150% Windows scaling.
    private readonly ComboBox _adapters = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(3, 4, 3, 3) };
    private readonly FluentButton _refresh = Btn("↻", minWidth: 32);
    private readonly CheckBox _safeMode = new() { Text = "Safe mode", AutoSize = true, Margin = new Padding(14, 6, 3, 0) };
    private readonly TextBox _find = new() { Width = 190, PlaceholderText = "IP, MAC or its last digits", Margin = new Padding(3, 4, 3, 3) };
    private readonly CheckBox _demo = new() { Text = "Demo (training site)", AutoSize = true, Margin = new Padding(10, 6, 3, 0) };
    private readonly ComboBox _listen = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70, Margin = new Padding(3, 5, 3, 3) };
    private int ListenSeconds => _listen.SelectedItem is int s ? s : 30;
    private readonly FluentButton _scan = Btn("Scan", minWidth: 90, bold: true);
    private readonly FluentButton _stop = Btn("Stop", minWidth: 70, enabled: false);
    private readonly Label _isolation = new() { AutoSize = true, Margin = new Padding(14, 9, 3, 0), Tag = "secondary" };

    private readonly FluentListView _list = new() { MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly FluentButton _addIp = Btn("Add by IP…", minWidth: 100);
    private readonly FluentButton _scanMore = Btn("▾", minWidth: 30);
    private readonly FluentButton _overflow = Btn("⋯", minWidth: 36);
    private readonly ContextMenuStrip _overflowMenu = new();
    private readonly ContextMenuStrip _selMoreMenu = new();
    private Control? _topRow;
    private Form? _scanOptions;
    /// <summary>Devices ticked in the list (the action bar works on these). Clicking a row elsewhere opens it.</summary>
    private readonly HashSet<ListViewItem> _ticked = new();
    private readonly ToolStripStatusLabel _lastLine = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline };
    private readonly ToolStripStatusLabel _adapterLabel = new() { IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline, ToolTipText = "Scan options" };
    private readonly HashSet<int> _extraColumns = new();
    private readonly TableLayoutPanel _pageHeader = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Padding = new Padding(28, 22, 28, 16) };
    private readonly FlowLayoutPanel _headerButtons = new() { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right | AnchorStyles.Top, Margin = new Padding(0, 4, 0, 0) };

    // Device Manager: filters, search, the bar for several selected devices, the empty state, the latest log line.
    private const string FilterAll = "All devices", FilterCameras = "Cameras", FilterRecorders = "Recorders", FilterNetwork = "Network equipment",
        FilterAccess = "Access control", FilterUnknown = "Unknown", FilterProblems = "Problems only";
    private static readonly string[] AllFilters = { FilterAll, FilterCameras, FilterRecorders, FilterNetwork, FilterAccess, FilterUnknown, FilterProblems };
    private readonly TabStrip _filters = new() { Dock = DockStyle.Fill, Margin = new Padding(0), Segmented = true, DangerTab = FilterProblems, Height = 40 };
    private readonly TextBox _search = new() { PlaceholderText = "Search IP, name, MAC, maker  (Ctrl+F)" };
    private readonly FlowLayoutPanel _selBar = new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(0) };
    private readonly FluentCard _selCard = new() { Dock = DockStyle.Top, Height = 56, RowCount = 1, Padding = new Padding(14, 6, 14, 6), Visible = false };
    private readonly Label _selNames = new() { AutoSize = true, Margin = new Padding(0, 11, 16, 0), Tag = "secondary", MaximumSize = new Size(420, 0) };
    private readonly Label _selCount = new() { AutoSize = true, Margin = new Padding(0, 9, 12, 0) };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "secondary",
        Text = "No devices yet.\n\nPlug the laptop into the device or its switch and press Scan (F5).\nThe adapter and other options are under Scan ▾. Know the address? Add by IP." };
    private readonly ContextMenuStrip _multiMenu = new();
    private readonly Label _crumb = new() { AutoSize = true, Margin = new Padding(12, 9, 0, 0), Tag = "secondary" };
    private readonly List<string> _logLines = new();
    private readonly ContextMenuStrip _menu = new();

    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
    private readonly DevicePanel _panel = new();
    private readonly FluentButton _removeIps = Btn("Restore network");
    private readonly ToolStripStatusLabel _npcap = new() { Margin = new Padding(12, 3, 0, 2) };
    private readonly ToolStripStatusLabel _netState = new() { Margin = new Padding(12, 3, 0, 2) };

    private readonly ToolStripStatusLabel _status = new() { Text = "Ready", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripProgressBar _progress = new() { Width = 160 };
    private readonly ToolStripStatusLabel _update = new() { IsLink = true, Visible = false };
    private UpdateChecker.Update? _available;

    private readonly Dictionary<string, ListViewItem> _rows = new();
    private readonly AppServices _svc;
    private ScanEngine? _engine;
    private CancellationTokenSource? _cts;
    private int _sortColumn = -1; // -1: problems first, then by address
    private Dictionary<string, DeviceProfile> _profiles = new();

    // Set per scan: how "Open web page" reaches a device (real network, or the demo site).
    private WebPageAccess? _web;
    private DemoSite? _demoSite;
    private bool _opening;
    private Task? _scanUi;        // the whole ScanAsync, including its clean-up
    private Task? _scanEngineTask; // the engine itself (runs off the UI thread)
    private Device? _foundTarget;
    private Func<Adapter?>? _adapterNow; // the scan adapter as it is now (real network)
    private Adapter? _scanAdapter;

    // Pages
    private readonly Sidebar _nav = new();
    private readonly TopBar _topBar = new();
    private readonly DashboardPage _dashboard;
    private readonly SecurityPage _security;
    private readonly BulkPage _bulk;
    private readonly WizardPage _wizard;
    private readonly ReportsPage _reports;
    private readonly ConfigurePage _configure;
    private readonly Panel _host = new() { Dock = DockStyle.Fill, Padding = new Padding(28, 0, 28, 20) };
    private readonly DiscoveryHostPage _discovery = new();
    private readonly SitesPage _sites;
    private readonly NetworkManagerPage _networkPage;
    private readonly BrowserPage _browser;
    private readonly ActivityPage _activity;
    private readonly SettingsPage _settings;

    /// <summary>Set by --screenshot: run the demo and save screenshots there, then exit.</summary>
    public string? ScreenshotFolder { get; init; }
    /// <summary>Show the simulated training site (--demo, --screenshot). Hidden in normal use: no simulated results in production.</summary>
    public bool DemoAvailable { get; init; }

    internal MainForm(AppServices services)
    {
        _svc = services;
        Text = $"Camera Finder {UpdateChecker.CurrentVersion.ToString(3)}";
        Width = 1400;
        Height = 820;
        MinimumSize = new Size(1080, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Body;
        using (var ico = typeof(MainForm).Assembly.GetManifestResourceStream("CameraFinder.App.app.ico"))
            if (ico != null) Icon = new Icon(ico);

        _dashboard = new DashboardPage(DashboardInput);
        _security = new SecurityPage(this);
        _bulk = new BulkPage(this, this);
        _wizard = new WizardPage(this, StepsFor);
        _reports = new ReportsPage(this, ReportData);
        _configure = new ConfigurePage(this, () => _panel.Tools, async (old, ip) => await DeviceMovedAsync(old, ip, select: false),
            async d => { ((IShell)this).Select(d); await OpenSelectedAsync(); }, d => ((IShell)this).OpenCompatibility(d.WebUrl ?? $"http://{d.Ip}/"));
        _sites = new SitesPage(this);
        _networkPage = new NetworkManagerPage(this);
        _browser = new BrowserPage(this);
        _activity = new ActivityPage(this, _log);
        _settings = new SettingsPage(this);

        BuildLayout();
        Wire();
        KeyPreview = true;
        KeyDown += OnShortcut;

        Shown += async (_, _) =>
        {
            _demo.Visible = DemoAvailable;
            _safeMode.Checked = _svc.Settings.SafeModeByDefault;
            _listen.SelectedItem = new[] { 5, 10, 20, 30, 60, 120, 300 }.OrderBy(x => Math.Abs(x - _svc.Settings.ListenSeconds)).First();
            LoadAdapters();
            ShowNpcapStatus();
            AppendLog("Plug the laptop into the device (or its switch), pick the Ethernet adapter and press Scan.");
            await _svc.ConnectNetworkAsync();
            if (_svc.Mode == NetworkMode.None) AppendLog(_svc.NetworkNote);
            ShowNetworkState();
            if (ScreenshotFolder == null) _ = CheckForUpdateAsync(); // never update the copy CI is testing
            if (ScreenshotFolder != null) _ = TakeScreenshotsAsync(ScreenshotFolder);
        };
    }

    // ------------------------------------------------------------------ IShell

    public AppServices Services => _svc;
    public IReadOnlyCollection<Device> ScannedDevices => _engine?.Devices ?? (IReadOnlyCollection<Device>)Array.Empty<Device>();
    public Adapter? ChosenAdapter => _adapters.SelectedItem as Adapter;
    public Device? SelectedDevice => Selected();
    public DateTime? LastScan { get; private set; }
    Page IShell.DiscoveryPage => _discovery;
    Page IShell.NetworkPage => _networkPage;
    public int ProblemCount => _rows.Values.Count(IsProblem);
    void IShell.Log(string message) => AppendLog(message);
    Task IShell.ScanAsync() { ShowPage(_discovery); if (_scan.Enabled) { _scanUi = ScanAsync(); return _scanUi; } return Task.CompletedTask; }
    void IShell.Select(Device device) { ShowPage(_discovery); ShowDeviceView(device); }

    async Task IShell.RunDeviceToolAsync(Device d, DeviceTool tool)
    {
        void Show(string tab) { ShowPage(_discovery); ShowDeviceView(d); _panel.ShowTab(tab); }
        switch (tool)
        {
            case DeviceTool.Overview: Show("Overview"); break;
            case DeviceTool.LiveView: Show("Live view"); break;
            case DeviceTool.Channels: Show("Channels"); break;
            case DeviceTool.Technical: Show("Health"); break;
            case DeviceTool.Details: new DeviceDetailsWindow(d, _profiles.GetValueOrDefault(ProfileKey(d)), this).Show(this); break;
            case DeviceTool.Ping: SelectRow(d); await PingSelectedAsync(); break;
            case DeviceTool.Trace: SelectRow(d); await TraceSelectedAsync(); break;
            case DeviceTool.RtspInfo: ShowRtspInfo(d); break;
            case DeviceTool.WebPage: SelectRow(d); await OpenSelectedAsync(); break;
            case DeviceTool.Compatibility: ((IShell)this).OpenCompatibility(d.WebUrl ?? $"http://{d.Ip}/"); break;
            case DeviceTool.Reconnect: await TryReconnectAsync(d); break;
            case DeviceTool.ChangeAddress or DeviceTool.SetClock or DeviceTool.Restart:
            {
                if (_panel.Tools is not { } tools) { AppendLog("Run a scan first."); return; }
                var t = new CameraTarget(d, DevicePanel.PickLogin(d, tools, LoginService.Onvif), tools.SourceFor(d.Ip));
                if (tool == DeviceTool.ChangeAddress)
                {
                    if (CameraTools.ChangeAddress(this, t, null, AppendLog) is { } moved) await DeviceMovedAsync(d, moved, select: true);
                }
                else if (tool == DeviceTool.SetClock) CameraTools.SetClock(this, t, null, AppendLog);
                else CameraTools.Restart(this, t, AppendLog);
                break;
            }
        }
    }

    void IShell.OpenCompatibility(string url)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "legacy", "CameraFinder.Legacy.exe");
        if (!File.Exists(exe))
        {
            MessageBox.Show(this, "Compatibility mode is not installed. Reinstall Camera Finder to get it.", "Camera Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add(url);
            Process.Start(psi);
            AppendLog($"Opened {url} in compatibility mode (Internet Explorer engine, for the camera's own video plugin).");
        }
        catch (Exception ex) { AppendLog("Compatibility mode did not start: " + ex.Message); }
    }
    void IShell.EditProfile(Device device) => EditProfile(device);

    public void ShowPage(Page page)
    {
        if (_nav.Current != page) _nav.Select(page);
    }

    /// <summary>A sidebar entry: its page, and for Devices / Cameras / Recorders / Problems the list's filter.</summary>
    private void OnNavItem(Sidebar.Item item)
    {
        if (item.Page == _discovery)
        {
            string filter = item.Id switch { "cameras" => FilterCameras, "recorders" => FilterRecorders, "problems" => FilterProblems, _ => FilterAll };
            if (_filters.Current != filter) _filters.Select(filter);
            if (DeviceViewShown) ShowList();
        }
        OnPageSelected(item.Page);
    }

    private void OnPageSelected(Page page)
    {
        foreach (Control c in _host.Controls) c.Visible = c == page;
        UpdateHeader();
        page.Activated();
    }

    /// <summary>The sidebar entry that goes with the list's filter.</summary>
    private static string NavIdFor(string? filter) => filter switch
    {
        FilterCameras => "cameras", FilterRecorders => "recorders", FilterProblems => "problems", _ => "devices",
    };

    // ------------------------------------------------------------------ layout

    private static FluentButton Btn(string text, int minWidth = 80, bool bold = false, bool enabled = true) => new()
    {
        Text = text, MinimumSize = new Size(minWidth, 32), Enabled = enabled, Primary = bold,
    };

    private static Label Caption(string text, int left = 0) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(left, 9, 4, 0) };

    // Column share of the list width (percent). Columns are re-fitted whenever the list is resized,
    // so the whole table is visible without a horizontal scroll bar.
    private const int ColIp = 0, ColName = 1, ColType = 2, ColStatus = 3, ColMaker = 4, ColMac = 5, ColPorts = 6, ColModel = 7, ColRange = 8, ColFirmware = 9;
    /// <summary>The list's columns (by data index): header, share of the width, and where it shows (Status first, as in the design).</summary>
    private static readonly (string Name, int Share, int Order)[] Columns =
    {
        ("IP address", 13, 5), ("Name", 21, 1), ("Type", 12, 2), ("Status", 19, 0), ("Manufacturer", 12, 3), ("MAC", 15, 6), ("Ports", 10, 9),
        ("Model", 14, 4), ("Range", 12, 7), ("Firmware", 12, 8),
    };
    private static readonly int[] OptionalColumns = { ColPorts, ColRange, ColFirmware };

    private void BuildLayout()
    {
        // Device Manager is where most of the time is spent, so it shows only what is needed to decide what to do:
        // one row on top (search, filters, Add by IP, Scan), the list, and nothing else. Settings for the scan are
        // behind Scan ▾, rarely used things behind ⋯, and the action bar takes the top row's place while devices
        // are ticked.
        // The design: the page's title with its buttons (Columns, Export, Add by IP, ⋯), then the kind of device as a
        // segmented filter with a filter box, the bar for ticked devices, and the table. Scan is in the top bar.
        _search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _search.Margin = new Padding(12, 8, 0, 0);
        _search.PlaceholderText = "Filter this list";
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 52, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 0, 0, 10) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        top.Controls.Add(_filters, 0, 0);
        top.Controls.Add(_search, 1, 0);
        _stop.Visible = false;
        _topRow = top;
        var columnsBtn = new FluentButton { Text = "Columns", Icon = "columns", MinimumSize = new Size(0, 34) };
        var exportBtn = new FluentButton { Text = "Export", Icon = "download", MinimumSize = new Size(0, 34) };
        _addIp.Icon = "plus";
        _addIp.Text = "Add by IP";
        _addIp.MinimumSize = new Size(0, 34);
        _overflow.MinimumSize = new Size(38, 34);
        exportBtn.Click += (_, _) => Export(ShownDevices());
        _discovery.Buttons.AddRange(new Control[] { columnsBtn, exportBtn, _addIp, _overflow });

        // Scan ▾: how to scan (set once per site, if ever).
        foreach (int sec in new[] { 5, 10, 20, 30, 60, 120, 300 }) _listen.Items.Add(sec);
        _listen.SelectedItem = 30;
        BuildScanOptions();

        var tips = new ToolTip { AutoPopDelay = 15000 };
        tips.SetToolTip(_find, "Type the IP or MAC you are looking for (or the last digits of the MAC on the device's label). " +
            "The scan stops as soon as that device is found. Leave empty to scan everything.");
        tips.SetToolTip(_safeMode, "Safe mode: only listen and send discovery requests. Never changes the laptop's network and never sweeps. " +
            "Use on sensitive client networks.");
        tips.SetToolTip(_demo, "Scans a simulated site with devices in several IP ranges. Sends nothing and changes nothing - for training.");
        tips.SetToolTip(_removeIps, "End isolated mode: remove every address and route Camera Finder added and put the Ethernet adapter back as it was.");
        tips.SetToolTip(_refresh, "Reload the list of network adapters.");
        tips.SetToolTip(_addIp, "Add a device by its address, when you know it but the scan does not list it (another VLAN, behind a router).");
        tips.SetToolTip(_scanMore, "Scan options: adapter, listen time, find one device, safe mode, demo.");
        tips.SetToolTip(_overflow, "Export, saved devices, columns, restore network.");

        // Filters: counts on each, the list follows.
        foreach (var f in AllFilters) _filters.Add(f);

        // Ticked devices: the action bar takes the top row's place.
        FluentButton SelBtn(string text, Func<Task> run, bool primary = false)
        {
            var b = Btn(text);
            b.Primary = primary;
            b.Click += async (_, _) => { try { await run(); } catch (Exception ex) { AppendLog($"{text}: {ex.Message}"); } };
            return b;
        }
        var selMore = Btn("More ▾");
        selMore.Click += (_, _) => _selMoreMenu.Show(selMore, new Point(0, selMore.Height));
        _selMoreMenu.Items.Add("New install helper…", null, (_, _) => NewInstall(TickedDevices()));
        _selMoreMenu.Items.Add("Save to the site", null, (_, _) => FileUnderSite(TickedDevices()));
        _selMoreMenu.Items.Add(new ToolStripSeparator());
        _selMoreMenu.Items.Add("Export…", null, (_, _) => Export(TickedDevices()));
        _selMoreMenu.Items.Add("Copy IP addresses", null, (_, _) => Ui.Copy(string.Join(Environment.NewLine, TickedDevices().Select(d => d.Ip))));
        var clear = new LinkLabel { Text = "Clear", AutoSize = true, Margin = new Padding(14, 11, 0, 0) };
        clear.LinkClicked += (_, _) => ClearTicks();
        var all = new LinkLabel { Text = "Tick all shown", AutoSize = true, Margin = new Padding(14, 11, 0, 0) };
        all.LinkClicked += (_, _) => TickAllShown();
        _selCount.Font = Theme.BodyStrong;
        _selBar.WrapContents = false;
        _selBar.Controls.AddRange(new Control[]
        {
            _selCount, _selNames,
            SelBtn("Sync clocks", () => BatchCamerasAsync(clocks: true, TickedDevices())),
            SelBtn("Change IP…", () => BatchCamerasAsync(clocks: false, TickedDevices())),
            SelBtn("Restart…", () => RestartSeveralAsync(TickedDevices())),
            SelBtn("Change passwords…", () => ChangePasswordSeveralAsync(TickedDevices())),
            selMore, all, clear,
        });
        _selCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _selCard.Controls.Add(_selBar, 0, 0);
        _selCard.Margin = new Padding(0, 0, 0, 10);

        // The list: a tick box and a status dot on each row; Name, Status, IP, Type. Make, MAC and ports on request (⋯ → Columns).
        foreach (var (name, _, _) in Columns) _list.Columns.Add(name, 100);
        for (int i = 0; i < Columns.Length; i++) _list.Columns[i].DisplayIndex = Columns[i].Order;
        _list.ClientSizeChanged += (_, _) => FitColumns();
        _list.HighlightColumn = -1;
        _list.TickColumn = ColStatus;
        _list.Ticked = item => _ticked.Contains(item);
        _list.ChipColumn = ColStatus;
        _list.Chip = ChipFor;
        _list.MonoColumns = new HashSet<int> { ColIp, ColMac, ColRange };
        _list.StrongColumns = new HashSet<int> { ColName };
        _list.MutedColumns = new HashSet<int> { ColType, ColPorts, ColFirmware };
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, 40) }; // roomy rows
        _list.ContextMenuStrip = _menu;
        var listHost = new Panel { Dock = DockStyle.Fill };
        listHost.Controls.Add(_list);
        listHost.Controls.Add(_empty);
        _list.Visible = false;
        var devicesCard = new FluentCard { Dock = DockStyle.Fill, RowCount = 1, Padding = new Padding(1) };
        devicesCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        devicesCard.Controls.Add(listHost, 0, 0);

        // A device's own page: Back and where you are, then the device (filled in automatically).
        var deviceCard = new FluentCard { Dock = DockStyle.Fill, RowCount = 1, Padding = new Padding(2) };
        deviceCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        deviceCard.Controls.Add(_panel, 0, 0);
        var back = Ui.Btn("←", minWidth: 40);
        back.Click += (_, _) => ShowList();
        tips.SetToolTip(back, "Back to the list (Backspace or Esc)");
        var backBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        backBar.Controls.AddRange(new Control[] { back, _crumb });
        _deviceView.Controls.Add(deviceCard);
        _deviceView.Controls.Add(backBar);
        _deviceView.Visible = false;

        // Docking is applied from the last control added to the first.
        _listView.Controls.Add(devicesCard);
        _listView.Controls.Add(_selCard);
        _listView.Controls.Add(top);
        BuildOverflowMenu();
        _discovery.Controls.Add(_listView);
        _discovery.Controls.Add(_deviceView);

        var statusStrip = new StatusStrip { ShowItemToolTips = true, Padding = new Padding(0, 2, 0, 2) };
        statusStrip.Items.Add(_status);
        statusStrip.Items.Add(_lastLine);
        statusStrip.Items.Add(_adapterLabel);
        statusStrip.Items.Add(_netState);
        statusStrip.Items.Add(_npcap);
        statusStrip.Items.Add(_update);
        statusStrip.Items.Add(_progress);
        _progress.Visible = false;

        // Sidebar: Discover (what is on the network), Act (work on devices), Records (sites, the log, settings).
        foreach (var p in new Page[] { _dashboard, _discovery, _networkPage, _configure, _security, _bulk, _wizard, _browser, _reports, _sites, _activity, _settings })
        {
            p.Visible = false;
            _host.Controls.Add(p);
            p.HeaderUpdate += () => { if (_nav.Current == p) UpdateHeader(); };
        }
        _nav.Add("dashboard", "Dashboard", "dashboard", "Discover", _dashboard);
        _nav.Add("devices", "All devices", "devices", "Discover", _discovery);
        _nav.Add("cameras", "Cameras", "cameras", "Discover", _discovery);
        _nav.Add("recorders", "Recorders", "recorders", "Discover", _discovery);
        _nav.Add("network", "Network", "network", "Discover", _networkPage);
        _nav.Add("problems", "Problems", "problems", "Discover", _discovery);
        // Work: a camera's settings. Security audit, bulk operations, the install wizard and web pages are reached
        // from elsewhere (the report, the device list's selection, the device page) and stay out of the sidebar.
        _nav.Add("configure", "Configure", "settings", "Work", _configure);
        _nav.AddHidden("security", _security);
        _nav.AddHidden("bulk", _bulk);
        _nav.AddHidden("wizard", _wizard);
        _nav.AddHidden("web", _browser);
        _nav.Add("reports", "Service Reports", "reports", "Records", _reports);
        _nav.Add("sites", "Customer Sites", "sites", "Records", _sites);
        _nav.AddHidden("activity", _activity);
        _nav.Add("settings", "Settings", "settings", "Records", _settings);
        _nav.Version = "v" + UpdateChecker.CurrentVersion.ToString(3);
        _nav.ItemSelected += OnNavItem;
        _nav.SiteClicked += () => ShowSiteMenu(_nav, new Point(16, _nav.Height - 150));
        _nav.HelpClicked += () => TipsWindow.ShowFor(this);
        WireDashboard();
        _security.Changed += () => _nav.SetBadge("security", _security.FindingCount > 0 ? _security.FindingCount.ToString() : null, Theme.Tone.Warn);
        _auditTimer.Tick += (_, _) => { if (_auditDirty) { _auditDirty = false; _security.Reload(); } };
        _auditTimer.Start();
        WireTopBar();

        // The same header over every page: its title, one line on what it is for, and its buttons on the right.
        _pageTitle.Font = Theme.PageTitle;
        var titles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        titles.Controls.AddRange(new Control[] { _pageTitle, _pageSub });
        _pageHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _pageHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pageHeader.Controls.Add(titles, 0, 0);
        _pageHeader.Controls.Add(_headerButtons, 1, 0);
        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(_host);
        content.Controls.Add(_pageHeader);
        content.Controls.Add(_topBar);
        Controls.Add(content);
        Controls.Add(_nav);
        Controls.Add(statusStrip);

        BuildMenu();
        Theme.Apply(this);
        _panel.ApplyTheme();
        _topBar.ApplyTheme();
        _empty.ForeColor = Theme.TextSecondary;
        _crumb.ForeColor = Theme.TextSecondary;
        Resize += (_, _) => _nav.Compact = ClientSize.Width < 1280;
        Load += (_, _) =>
        {
            _nav.Compact = ClientSize.Width < 1280;
            _nav.Select("dashboard");
            UpdateFooter();
            _sites.Reload();
            FitColumns();
            UpdateFilterCounts();
        };
    }

    /// <summary>⋯ on the top row: things you need now and then, not on every visit.</summary>
    private void BuildOverflowMenu()
    {
        _overflowMenu.Items.Add("Export the list (CSV)…", null, (_, _) => Export(ShownDevices()));
        _overflowMenu.Items.Add("Export every device found (CSV)…", null, (_, _) => Export(_engine?.Devices.ToList() ?? new List<Device>()));
        _overflowMenu.Items.Add("Saved devices…", null, (_, _) => InventoryPage.ShowWindow(this, this));
        _overflowMenu.Items.Add(new ToolStripSeparator());
        var columns = new ToolStripMenuItem("Columns");
        foreach (int c in OptionalColumns)
        {
            int col = c;
            var item = new ToolStripMenuItem(Columns[col].Name) { CheckOnClick = true };
            item.CheckedChanged += (_, _) => { if (item.Checked) _extraColumns.Add(col); else _extraColumns.Remove(col); FitColumns(); };
            columns.DropDownItems.Add(item);
        }
        _overflowMenu.Items.Add(columns);
        if (_discovery.Buttons.OfType<FluentButton>().FirstOrDefault(b => b.Text == "Columns") is { } colBtn)
            colBtn.Click += (_, _) => { var m = new ContextMenuStrip(); foreach (ToolStripMenuItem i in columns.DropDownItems.Cast<ToolStripMenuItem>().ToList()) m.Items.Add(new ToolStripMenuItem(i.Text, null, (_, _) => i.Checked = !i.Checked) { Checked = i.Checked }); m.Show(colBtn, new Point(0, colBtn.Height)); };
        _overflowMenu.Items.Add(new ToolStripSeparator());
        var restore = (ToolStripMenuItem)_overflowMenu.Items.Add("Restore network (end isolated mode)", null, async (_, _) => await RestoreNetworkAsync());
        _overflowMenu.Items.Add("Scan options…", null, (_, _) => ShowScanOptions());
        _overflowMenu.Opening += (_, _) => restore.Enabled = _removeIps.Enabled;
        _overflow.Click += (_, _) => _overflowMenu.Show(_overflow, new Point(_overflow.Width - _overflowMenu.Width, _overflow.Height));

        // Right-click on a ticked device: the same actions as the action bar, for every ticked device.
        _multiMenu.Items.Add("Change IP addresses…", null, async (_, _) => await BatchCamerasAsync(clocks: false, TickedDevices()));
        _multiMenu.Items.Add("Sync time", null, async (_, _) => await BatchCamerasAsync(clocks: true, TickedDevices()));
        _multiMenu.Items.Add("Change password…", null, async (_, _) => await ChangePasswordSeveralAsync(TickedDevices()));
        _multiMenu.Items.Add("Restart…", null, async (_, _) => await RestartSeveralAsync(TickedDevices()));
        _multiMenu.Items.Add(new ToolStripSeparator());
        _multiMenu.Items.Add("New install helper…", null, (_, _) => NewInstall(TickedDevices()));
        _multiMenu.Items.Add("Save to the site", null, (_, _) => FileUnderSite(TickedDevices()));
        _multiMenu.Items.Add("Export…", null, (_, _) => Export(TickedDevices()));
        _multiMenu.Items.Add("Copy IP addresses", null, (_, _) => Ui.Copy(string.Join(Environment.NewLine, TickedDevices().Select(d => d.Ip))));
    }

    /// <summary>Scan ▾: the adapter and how to scan, in a small window under the button. Settings, not every-visit controls.</summary>
    private void BuildScanOptions()
    {
        var f = new Form
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow, Text = "Scan options", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Font = Theme.Body, Padding = new Padding(16, 12, 16, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, KeyPreview = true,
        };
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        void Row(string caption, params Control[] cs)
        {
            int r = grid.RowCount++;
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 9, 14, 3) }, 0, r);
            var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            flow.Controls.AddRange(cs);
            grid.Controls.Add(flow, 1, r);
        }
        _adapters.Width = 380;
        _refresh.MinimumSize = new Size(36, 32);
        if (Theme.Icons != null) { _refresh.Font = Theme.Icons; _refresh.Text = "\uE72C"; } // Refresh icon
        Row("Adapter", _adapters, _refresh);
        Row("Listen for (s)", _listen);
        Row("Stop when found", _find);
        Row("", _safeMode);
        Row("", _demo);
        Row("Isolated mode", _isolation, _removeIps);
        var done = new FluentButton { Text = "Done", Primary = true, MinimumSize = new Size(90, 32), Margin = new Padding(0, 12, 0, 0) };
        done.Click += (_, _) => f.Hide();
        int last = grid.RowCount++;
        grid.Controls.Add(done, 1, last);
        f.Controls.Add(grid);
        f.FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; f.Hide(); } };
        f.Deactivate += (_, _) => f.Hide();
        f.KeyDown += (_, e) => { if (e.KeyCode is Keys.Escape or Keys.Enter && !_find.Focused) f.Hide(); };
        f.VisibleChanged += (_, _) => { if (!f.Visible) ShowAdapterLabel(); };
        _scanOptions = f;
        _scanMore.Click += (_, _) => ShowScanOptions();
        _adapterLabel.Click += (_, _) => ShowScanOptions();
        _adapters.SelectedIndexChanged += (_, _) => ShowAdapterLabel();
        _safeMode.CheckedChanged += (_, _) => ShowAdapterLabel();
        _demo.CheckedChanged += (_, _) => ShowAdapterLabel();
    }

    private void ShowScanOptions()
    {
        if (_scanOptions is not { } f) return;
        if (f.Visible) { f.Hide(); return; }
        Theme.Apply(f);
        var at = _topBar.PointToScreen(new Point(Math.Min(_topBar.Width - 20, 760), _topBar.Height));
        f.Show(this);
        f.Location = new Point(Math.Max(0, at.X - f.Width), at.Y);
        f.Activate();
    }

    /// <summary>The status bar's adapter line: what Scan will use, in a few words (click it for the options).</summary>
    private void ShowAdapterLabel()
    {
        string what = _demo.Checked && DemoAvailable ? "Demo site" : _adapters.SelectedItem is Adapter a ? a.Name : "No adapter";
        _adapterLabel.Text = what + (_safeMode.Checked ? " · safe mode" : "") + (_find.Text.Trim().Length > 0 ? $" · find {_find.Text.Trim()}" : "");
        ShowTopBarState();
    }

    // ------------------------------------------------------------------ ticks

    private List<Device> TickedDevices() => _ticked.Where(i => i.ListView != null).Select(i => i.Tag).OfType<Device>().ToList();

    private void ToggleTick(ListViewItem item)
    {
        if (!_ticked.Remove(item)) _ticked.Add(item);
        if (item.ListView != null) _list.Invalidate(item.Bounds);
        UpdateSelectionBar();
    }

    private void TickAllShown()
    {
        foreach (ListViewItem i in _list.Items) if (i.Tag is Device) _ticked.Add(i);
        _list.Invalidate();
        UpdateSelectionBar();
    }

    private void ClearTicks()
    {
        _ticked.Clear();
        _list.Invalidate();
        UpdateSelectionBar();
    }

    /// <summary>The dot before a device's name: its status at a glance.</summary>
    private Color? DotColor(ListViewItem item)
    {
        if (item.Tag is DhcpClient) return Theme.Warn;
        if (item.Tag is not Device d) return null;
        if (d.ConflictingMacs.Count > 0) return Theme.Bad;
        if (!_plain.TryGetValue(d, out var s)) return Theme.CardBorder;
        return s.Level switch
        {
            StatusLevel.Problem => Theme.Bad,
            StatusLevel.Attention => Theme.Warn,
            StatusLevel.Good => Theme.Good,
            _ => Theme.TextSecondary,
        };
    }

    /// <summary>Right-click on a device: every action for it in one place.</summary>
    private void BuildMenu()
    {
        ToolStripMenuItem Item(string text, Func<Device, Task> run, Func<Device, bool>? enabled = null)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += async (_, _) => { if (Selected() is { } d) { try { await run(d); } catch (Exception ex) { AppendLog($"{text}: {ex.Message}"); } } };
            item.Tag = enabled;
            return item;
        }
        // Short and plain: open, diagnose, camera changes (one submenu), copy, profile.
        var camera = new ToolStripMenuItem("Camera") { Tag = (Func<Device, bool>)(d => d.Kind == DeviceKind.Camera) };
        camera.DropDownItems.AddRange(new ToolStripItem[]
        {
            new ToolStripMenuItem("Change IP address…", null, (_, _) => _panel.ChangeAddress()),
            new ToolStripMenuItem("Set the clock…", null, (_, _) => _panel.SetClock()),
            new ToolStripMenuItem("Restart…", null, (_, _) => _panel.Restart()),
            new ToolStripMenuItem("Change password…", null, async (_, _) => { if (Selected() is { } d) await ChangePasswordSeveralAsync(new[] { d }); }),
        });
        var copy = new ToolStripMenuItem("Copy");
        copy.DropDownItems.AddRange(new ToolStripItem[]
        {
            new ToolStripMenuItem("IP address", null, (_, _) => { if (Selected() is { } d) Ui.Copy(d.Ip.ToString()); }),
            new ToolStripMenuItem("MAC address", null, (_, _) => { if (Selected()?.Mac is { } m) Ui.Copy(m); }),
        });
        _menu.Items.AddRange(new ToolStripItem[]
        {
            Item("Open web page", _ => OpenSelectedAsync()),
            Item("Open web page (HTTPS)", d => OpenSelectedAsync(https: true), d => d.OpenPorts.Contains(443) || d.OpenPorts.Contains(8443)),
            Item("Open in my browser", d => OpenSelectedAsync(external: true)),
            new ToolStripSeparator(),
            Item("Health checks", d => { ShowDeviceView(d); _panel.ShowTab("Health"); return Task.CompletedTask; }),
            Item("Check again", ReconnectAsync),
            camera,
            new ToolStripSeparator(),
            copy,
            Item("Save profile / notes…", d => { EditProfile(d); return Task.CompletedTask; }),
            Item("Forget device", d => { ForgetDevice(d); return Task.CompletedTask; }),
        });
        // Devices with no IP (heard only by MAC, asking for an address): their own two actions.
        var give = new ToolStripMenuItem("Give it an address (DHCP)…", null, async (_, _) => { if (SelectedWaiting() is { } c) await GiveAddressAsync(c); });
        var copyMac = new ToolStripMenuItem("Copy MAC address", null, (_, _) => { if (SelectedWaiting() is { } c) Ui.Copy(c.Mac); });
        _menu.Items.Insert(0, give);
        _menu.Items.Insert(1, copyMac);
        _menu.Opening += (_, e) =>
        {
            if (_ticked.Count > 1 && _list.SelectedItems.Count == 1 && _ticked.Contains(_list.SelectedItems[0]))
            {
                // Right-click on one of several ticked devices: the actions for all of them.
                e.Cancel = true;
                BeginInvoke(() => _multiMenu.Show(Cursor.Position));
                return;
            }
            var w = SelectedWaiting();
            var d = Selected();
            if (d == null && w == null) { e.Cancel = true; return; }
            foreach (ToolStripItem i in _menu.Items)
            {
                bool forWaiting = i == give || i == copyMac;
                i.Visible = w != null ? forWaiting : !forWaiting;
                if (d != null && i.Tag is Func<Device, bool> ok) i.Enabled = ok(d);
            }
            give.Enabled = w?.LeasedIp == null;
            camera.Visible = w == null && d?.Kind == DeviceKind.Camera;
        };
    }

    private void UpdateDeviceCount()
    {
        int n = _rows.Count;
        bool any = n > 0;
        if (_list.Visible != any) { _list.Visible = any; _empty.Visible = !any; }
        UpdateFilterCounts();
    }

    // ------------------------------------------------------------------ filters and search

    private static bool IsNetworkGear(Device d) => d.Category is DeviceCategory.Switch or DeviceCategory.Router or DeviceCategory.AccessPoint;

    /// <summary>A device with a problem or something that needs attention (red or amber Status), or one asking for an address.</summary>
    private bool IsProblem(ListViewItem item) => item.Tag switch
    {
        DhcpClient => true,
        Device d => d.ConflictingMacs.Count > 0 || _plain.TryGetValue(d, out var s) && s.Level is StatusLevel.Problem or StatusLevel.Attention,
        _ => false,
    };

    private bool InFilter(ListViewItem item, string filter) => filter switch
    {
        FilterCameras => item.Tag is Device { Kind: DeviceKind.Camera } c && c.Category != DeviceCategory.Recorder,
        FilterRecorders => item.Tag is Device { Category: DeviceCategory.Recorder },
        FilterNetwork => item.Tag is Device n && IsNetworkGear(n),
        FilterAccess => item.Tag is Device { Category: DeviceCategory.AccessControl },
        FilterUnknown => item.Tag is DhcpClient || item.Tag is Device { Category: DeviceCategory.Unknown } u && u.Kind != DeviceKind.Camera,
        FilterProblems => IsProblem(item),
        _ => true,
    };

    /// <summary>Does the row match the search box (any of its cells, so IP, name, type, maker, MAC)?</summary>
    private bool MatchesSearch(ListViewItem item)
    {
        string q = _search.Text.Trim();
        if (q.Length == 0) return true;
        foreach (ListViewItem.ListViewSubItem cell in item.SubItems)
            if (cell.Text.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        return item.Tag is Device d && (d.Mac?.Replace(":", "").Contains(q.Replace(":", "").Replace("-", ""), StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private bool Shows(ListViewItem item) => InFilter(item, _filters.Current ?? FilterAll) && MatchesSearch(item);

    /// <summary>Puts a row in the list or takes it out, after its contents changed.</summary>
    private void Place(ListViewItem item)
    {
        bool show = Shows(item);
        if (show && item.ListView == null) _list.Items.Add(item);
        else if (!show && item.ListView != null) _list.Items.Remove(item);
    }

    /// <summary>Shows the rows that match the filter and the search (the filter or the search changed).</summary>
    private void ApplyFilter()
    {
        var keep = _list.SelectedItems.Cast<ListViewItem>().ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in _rows.Values) if (Shows(item)) _list.Items.Add(item);
        foreach (var item in keep) if (item.ListView != null) item.Selected = true;
        _ticked.RemoveWhere(i => i.ListView == null); // never act on a device you cannot see
        _list.EndUpdate();
        UpdateDeviceCount();
        UpdateSelectionBar();
    }

    private void UpdateFilterCounts()
    {
        foreach (var f in AllFilters)
        {
            int n = _rows.Values.Count(i => InFilter(i, f));
            _filters.SetBadge(f, _rows.Count == 0 ? null : n.ToString());
            string? id = f switch { FilterAll => "devices", FilterCameras => "cameras", FilterRecorders => "recorders", FilterProblems => "problems", _ => null };
            if (id != null) _nav.SetBadge(id, _rows.Count == 0 || (f == FilterProblems && n == 0) ? null : n.ToString(), f == FilterProblems ? Theme.Tone.Crit : null);
            if (f == FilterProblems) _topBar.SetProblems(n);
        }
        if (_nav.Current == _discovery) UpdateHeader();
    }

    // ------------------------------------------------------------------ several devices selected


    private List<Device> ShownDevices() => _list.Items.Cast<ListViewItem>().Select(i => i.Tag).OfType<Device>().ToList();

    private void UpdateSelectionBar()
    {
        _ticked.RemoveWhere(i => i.ListView == null && !_rows.ContainsValue(i));
        int n = _ticked.Count;
        _selCount.Text = $"{n} device{(n == 1 ? "" : "s")} selected";
        _selCount.Margin = new Padding(0, 11, 8, 0);
        var names = TickedDevices().Select(d => _profiles.GetValueOrDefault(ProfileKey(d))?.FriendlyName is { Length: > 0 } fn ? fn : d.Ip.ToString()).ToList();
        _selNames.Text = names.Count == 0 ? "" : string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" +{names.Count - 3}" : "");
        bool show = n > 0;
        if (_selCard.Visible != show) _selCard.Visible = show;
    }

    private void FitColumns()
    {
        // Always leave room for the vertical scroll bar, so adding rows never brings up a horizontal one. Optional
        // columns (make, MAC, ports) take no room until turned on under ⋯ → Columns.
        int width = _list.Width - SystemInformation.VerticalScrollBarWidth - 4;
        if (width < 200 || _list.Columns.Count != Columns.Length) return;
        bool Shown(int i) => !OptionalColumns.Contains(i) || _extraColumns.Contains(i);
        int total = Enumerable.Range(0, Columns.Length).Where(Shown).Sum(i => Columns[i].Share);
        for (int i = 0; i < Columns.Length; i++)
            _list.Columns[i].Width = Shown(i) ? Math.Max(50, width * Columns[i].Share / total) : 0;
    }

    /// <summary>Problems first, then what needs attention, then the rest (each by address).</summary>
    private int Rank(ListViewItem item) => item.Tag switch
    {
        DhcpClient => 1,
        Device d when d.ConflictingMacs.Count > 0 => 0,
        Device d when _plain.TryGetValue(d, out var s) => s.Level switch { StatusLevel.Problem => 0, StatusLevel.Attention => 1, _ => 2 },
        _ => 2,
    };

    private void Wire()
    {
        _refresh.Click += (_, _) => LoadAdapters();
        _scan.Click += async (_, _) => { _scanUi = ScanAsync(); await _scanUi; };
        _stop.Click += (_, _) => _cts?.Cancel();
        _find.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter && _scan.Enabled) { e.SuppressKeyPress = true; _scanOptions?.Hide(); _scanUi = ScanAsync(); await _scanUi; } };
        _list.SelectedIndexChanged += (_, _) => { UpdateButtons(); UpdateSelectionBar(); };
        // Click a device: open it full-page. Its tick box (or Ctrl-click) ticks it instead. A device with no IP: give it one.
        _list.MouseClick += async (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _list.GetItemAt(e.X, e.Y) is not { } it) return;
            if (it.Tag is Device && (_list.TickHit(e.Location) || (ModifierKeys & (Keys.Control | Keys.Shift)) != 0)) { ToggleTick(it); return; }
            if (it.Tag is Device d) ShowDeviceView(d);
            else if (it.Tag is DhcpClient { LeasedIp: null } c) await GiveAddressAsync(c);
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && Selected() is { } d) { e.SuppressKeyPress = true; ShowDeviceView(d); }
            if (e.KeyCode == Keys.A && e.Control) { e.SuppressKeyPress = true; TickAllShown(); }
            if (e.KeyCode == Keys.Space && _list.FocusedItem is { Tag: Device } f) { e.SuppressKeyPress = true; ToggleTick(f); }
        };
        _filters.Selected += f => { ApplyFilter(); if (_nav.Current == _discovery) _nav.MarkCurrent(NavIdFor(f)); UpdateHeader(); };
        _search.TextChanged += (_, _) => ApplyFilter();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; _search.Text = ""; _list.Focus(); }
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (_list.Items.Count > 0) { _list.Focus(); if (_list.SelectedItems.Count == 0) _list.Items[0].Selected = true; } }
        };
        _addIp.Click += async (_, _) => await AddByIpAsync();
        _lastLine.Click += (_, _) => ShowPage(_activity);
        _panel.OpenWebPageWith += async (_, https, external) => await OpenSelectedAsync(https, external);
        _panel.DetailsRequested += d => new DeviceDetailsWindow(d, _profiles.GetValueOrDefault(ProfileKey(d)), this).Show(this);
        _panel.LogFor = d => string.Join(Environment.NewLine, _logLines.Where(l => DevicePanel.LogMentions(l, d)));
        _list.ShowItemToolTips = true;
        _list.ColumnClick += (_, e) => Sort(e.Column);
        _panel.OpenWebPage += async _ => await OpenSelectedAsync();
        _panel.PingRequested += async (_, _) => await PingSelectedAsync();
        _panel.TraceRequested += async (_, _) => await TraceSelectedAsync();
        _panel.AddressChanged += async (old, ip) => await DeviceMovedAsync(old, ip, select: true);
        _panel.StatusChanged += ReportStatus;
        _panel.ConfigureRequested += d => { _nav.Select("configure"); _configure.Show(d); };
        _panel.LaptopWired = () => (_demo.Checked && DemoAvailable) || (ChosenAdapter?.IsWired ?? true);
        _configure.History = d => _svc.Store.Changes(d.Mac, d.Ip.ToString());
        _panel.HistoryFor = d => _svc.Store.Changes(d.Mac, d.Ip.ToString());
        _panel.CompatibilityRequested += d => ((IShell)this).OpenCompatibility(d.WebUrl ?? $"http://{d.Ip}/");
        _sweeper = new StatusSweeper(() => _panel.Tools, ReportStatus);
        _removeIps.Click += async (_, _) => await RestoreNetworkAsync();
        _npcap.Click += (_, _) => { if (_npcap.IsLink) OpenWeb(PassiveListener.NpcapDownloadUrl, external: true); };
        _netState.Click += (_, _) => ShowPage(_networkPage);
        _update.Click += (_, _) => InstallUpdateNow();
        _svc.NetworkChanged += () => Post(ShowNetworkState);
        FormClosing += OnClosing;
    }

    private void ShowNetworkState()
    {
        var st = _svc.NetworkStatus;
        _netState.IsLink = true;
        if (_svc.Mode == NetworkMode.None) { _netState.Text = "Isolated mode: unavailable"; _netState.ToolTipText = _svc.NetworkNote; }
        else if (st.Active) { _netState.Text = $"Isolated mode: ON ({st.AdapterName}, {st.Addresses.Count} address(es))"; _netState.ToolTipText = "Click to see the changes in Network."; }
        else { _netState.Text = "Isolated mode: off"; _netState.ToolTipText = "Starts automatically when you scan an Ethernet adapter (not in safe mode)."; }
        _isolation.Text = st.Active ? $"Isolated mode on {st.AdapterName}" : "";
        _isolation.ForeColor = Theme.Accent;
        _removeIps.Enabled = !_stop.Enabled && (st.Active || st.HasChanges);
        _isoFooter = st.Active ? $"● Isolated: {st.AdapterName}" : "";
        UpdateFooter();
        _nav.Invalidate();
    }

    // ------------------------------------------------------------------ updates

    /// <summary>Installer of a newer version, downloaded and checked in the background; installed when the app closes.</summary>
    private string? _downloadedUpdate;
    private bool _relaunchAfterUpdate;

    /// <summary>
    /// Automatic updates: if GitHub has a newer release, download it quietly in the background (SHA-256 checked) and
    /// install it when Camera Finder is closed, so the next start is the new version. Clicking the status bar note
    /// installs it right away and restarts the app.
    /// </summary>
    private async Task CheckForUpdateAsync()
    {
        _available = await UpdateChecker.CheckAsync(CancellationToken.None);
        if (_available is not { } update || IsDisposed) return;
        string v = update.Version.ToString(3);
        try
        {
            _downloadedUpdate = await Task.Run(() => UpdateChecker.DownloadAsync(update, new Progress<int>(), CancellationToken.None));
        }
        catch (Exception ex)
        {
            // Offline or interrupted: try again next start. Keep a manual route.
            AppendLog($"Version {v} is available but could not be downloaded ({ex.Message}). It will be tried again next start.");
            if (IsDisposed) return;
            _update.Text = $"Update {v} available - open download page";
            _update.Visible = true;
            return;
        }
        if (IsDisposed) return;
        _update.Text = $"Update {v} installs when you close Camera Finder - click to install now";
        _update.Visible = true;
        AppendLog($"Version {v} has been downloaded. It installs when you close Camera Finder (Windows asks for permission).");
    }

    private void InstallUpdateNow()
    {
        if (_downloadedUpdate == null) { OpenWeb(UpdateChecker.ReleasesPage, external: true); return; }
        if (_stop.Enabled)
        {
            MessageBox.Show(this, "Stop the scan first, then install the update.", "Camera Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _relaunchAfterUpdate = true;
        Close(); // OnClosing restores the network, then starts the installer
    }

    // ------------------------------------------------------------------ adapters, isolation

    private void LoadAdapters()
    {
        string? keep = (_adapters.SelectedItem as Adapter)?.Id;
        _adapters.Items.Clear();
        foreach (var a in Adapter.List()) _adapters.Items.Add(a);
        var again = _adapters.Items.Cast<Adapter>().FirstOrDefault(a => a.Id == keep);
        if (again != null) _adapters.SelectedItem = again;
        else if (_adapters.Items.Count > 0) _adapters.SelectedIndex = 0;
        else AppendLog("No active network adapter found. Plug in the Ethernet cable and press ↻.");
    }

    private void ShowNpcapStatus()
    {
        bool on = PassiveListener.IsAvailable(out _);
        _npcap.IsLink = !on;
        _npcap.Text = on ? "Passive listening: on" : "Passive listening: off - install Npcap";
        _npcap.ToolTipText = on
            ? "Npcap found: the app hears devices in IP ranges you don't know."
            : "Without Npcap, devices in unknown IP ranges are only found if they answer discovery requests. Click to download Npcap.";
    }

    /// <summary>
    /// Makes sure isolated mode is on for <paramref name="adapter"/> (asking the user the first time). Only Ethernet
    /// adapters; never in safe mode or the demo.
    /// </summary>
    public async Task<bool> EnsureIsolationAsync(Adapter adapter)
    {
        if (_demoSite != null) return true;
        var st = _svc.NetworkStatus;
        if (st.Active && st.AdapterId == adapter.Id) return true;
        if (!adapter.IsWired)
        {
            AppendLog($"{adapter.Name} is not an Ethernet adapter: Camera Finder never changes Wi-Fi, so only its own range is reachable.");
            return false;
        }
        if (_svc.Network == null) await _svc.ConnectNetworkAsync();
        if (_svc.Network == null) { AppendLog(_svc.NetworkNote); return false; }

        if (!_svc.Settings.IsolationConsent && ScreenshotFolder == null)
        {
            var page = new TaskDialogPage
            {
                Caption = "Camera Finder",
                Heading = $"Start isolated network mode on {adapter.Name}?",
                Text = "To reach devices in other IP ranges, Camera Finder adds temporary addresses to this Ethernet port " +
                       "(and, for single devices, a route).\n\n" +
                       "• Wi-Fi and your internet route are never changed.\n" +
                       "• The adapter's own settings are saved first and checked again afterwards.\n" +
                       "• Everything is removed when you press Restore network or close Camera Finder - and after a crash or restart.",
                Icon = TaskDialogIcon.ShieldBlueBar,
                Verification = new TaskDialogVerificationCheckBox("Don't ask again"),
                Buttons = { new TaskDialogButton("Start isolated mode") { Tag = true }, TaskDialogButton.Cancel },
            };
            var answer = TaskDialog.ShowDialog(this, page);
            if (answer.Tag is not true) { AppendLog("Isolated mode not started: only the adapter's own range is scanned."); return false; }
            if (page.Verification?.Checked == true) _svc.SaveSettings(_svc.Settings with { IsolationConsent = true });
        }
        var r = await _svc.StartIsolationAsync(adapter.Id);
        AppendLog(r.Message);
        return r.Ok;
    }

    private async Task RestoreNetworkAsync()
    {
        if (_stop.Enabled) { AppendLog("Stop the scan first."); return; }
        if (_demoSite != null && _demoSite.Joined.Count > 0)
        {
            AppendLog($"DEMO: forgot {_demoSite.Joined.Count} simulated address(es).");
            _demoSite.ForgetJoined();
        }
        _browser.CloseAll();
        StopDhcp();
        var r = await _svc.StopIsolationAsync();
        AppendLog(r.Message);
        if (r.Differences is { Count: > 0 } d) AppendLog("Differences from the saved settings: " + string.Join(" ", d));
    }

    // ------------------------------------------------------------------ scan

    private ScanOptions BuildOptions(bool safe)
    {
        var s = _svc.Settings;
        string? community = null;
        if (s.SnmpEnabled)
            community = (_site != null ? _svc.Logins.Get(CredentialStore.SiteSnmpKey(_site.Id))?.Password : null) is { Length: > 0 } sc ? sc
                : _svc.Logins.Get("snmp:community")?.Password is { Length: > 0 } c ? c : "public";
        return new ScanOptions
        {
            SafeMode = safe,
            ListenTime = TimeSpan.FromSeconds(ListenSeconds),
            CandidateRanges = s.ParsedRanges(),
            MaxExtraRanges = s.MaxExtraRanges,
            PingSweep = s.PingSweep,
            SweepConcurrency = s.SweepConcurrency,
            DetailConcurrency = s.DetailConcurrency,
            Enrich = new EnrichOptions { Ports = s.Ports(), PortTimeout = TimeSpan.FromMilliseconds(s.PortTimeoutMs), SnmpCommunity = community },
        };
    }

    /// <summary>
    /// Gets ready to reach devices: the real network on the chosen adapter (isolated mode, asking the first time) or
    /// the demo site. Used by Scan and by Add by IP before the first scan. Null when no adapter is picked.
    /// </summary>
    private async Task<(Adapter Adapter, ScanOptions Options)?> SetUpSessionAsync(bool demo)
    {
        Adapter adapter;
        ScanOptions options;
        if (demo)
        {
            _demoSite = new DemoSite();
            adapter = _demoSite.Laptop;
            options = DemoSite.Options(TimeSpan.FromSeconds(Math.Min(8, ListenSeconds)), _safeMode.Checked);
            _engine = new ScanEngine(_demoSite, _demoSite, capture: _demoSite, readDetails: _demoSite.ReadDetailsAsync);
            var site = _demoSite;
            _web = new WebPageAccess(site, () => site.Laptop, site.ReadDetailsAsync);
            AppendLog("DEMO: scanning a simulated site. Nothing is sent and the laptop's settings are not changed.");
        }
        else
        {
            if (_adapters.SelectedItem is not Adapter picked) { AppendLog("Pick an adapter first."); return null; }
            // Refresh the adapter: its addresses may have changed since the list was loaded.
            adapter = Adapter.List().FirstOrDefault(a => a.Id == picked.Id) ?? picked;
            if (!adapter.IsWired && Adapter.List().FirstOrDefault(a => a.IsWired) is { } wired)
                AppendLog($"Note: scanning {adapter.Name} (Wi-Fi) while {wired.Name} (Ethernet) is connected. To reach devices on the cable, pick {wired.Name} above.");
            else if (!adapter.IsWired)
                AppendLog($"Scanning {adapter.Name} (Wi-Fi): no Ethernet cable is connected. Plug in the cable and press ↻ to scan the device network.");
            _demoSite = null;
            options = BuildOptions(_safeMode.Checked);
            bool isolated = !_safeMode.Checked && await EnsureIsolationAsync(adapter);
            ShowNetworkState();
            _engine = new ScanEngine(new WindowsArpResolver(), isolated ? _svc.Network : null);
            string adapterId = adapter.Id;
            // The scan adapter as it is now, with the one-device routes isolated mode added on it.
            _adapterNow = () => Adapter.List().FirstOrDefault(a => a.Id == adapterId) is { } now ? _svc.NetworkStatus.Apply(now) : null;
            var adapterNow = _adapterNow;
            _web = new WebPageAccess(new IsolationJoiner(this, adapter), adapterNow, async (d, source, ct) =>
            {
                using var enricher = new DeviceEnricher(options.Enrich);
                await enricher.EnrichAsync(d, null, ct, source);
                DeviceClassifier.Classify(d);
            });
        }
        _scanAdapter = adapter;
        _profiles = LoadProfiles();

        return (adapter, options);
    }

    private async Task ScanAsync()
    {
        bool demo = _demo.Checked && DemoAvailable;
        var started = DateTime.Now;
        if (await SetUpSessionAsync(demo) is not { } setup) return;
        var (adapter, options) = setup;

        _sweeper?.Stop();
        _plain.Clear();
        _logged.Clear();
        ShowList();
        _panel.Tools = CreateDeviceTools();
        _list.Items.Clear();
        _rows.Clear();
        _ticked.Clear();
        UpdateSelectionBar();
        UpdateDeviceCount();
        SetScanning(true);
        _cts = new CancellationTokenSource();

        _engine!.Log += AppendLog; // set by SetUpSessionAsync
        var engine = _engine;
        string? wanted = string.IsNullOrWhiteSpace(_find.Text) ? null : _find.Text.Trim();
        _foundTarget = null;
        if (wanted != null) AppendLog($"The scan will stop as soon as {wanted} is found.");
        _engine.DeviceChanged += d => Post(() =>
        {
            if (_engine != engine) return;
            UpsertRow(d);
            if (wanted != null && _foundTarget == null && _cts is { IsCancellationRequested: false } && d.Matches(wanted)) StopAtFound(d);
        });
        _engine.WaitingClientSeen += c => Post(() =>
        {
            if (_engine != engine) return;
            UpsertWaitingRow(c);
            if (wanted != null && _foundTarget == null && _cts is { IsCancellationRequested: false } && c.Matches(wanted))
            {
                AppendLog($"Found {c.Mac}{(c.Hostname != null ? $" ({c.Hostname})" : "")}: it has no IP address and is asking for one. Double-click it to give it an address.");
                if (_rows.TryGetValue(WaitingKey(c.Mac), out var row)) { _list.SelectedItems.Clear(); row.Selected = true; row.EnsureVisible(); }
                _foundTarget = new Device(IPAddress.Any) { Mac = c.Mac };
                _cts.Cancel();
            }
        });
        _engine.Progress += (phase, pct) => Post(() => { if (_engine == engine) { _status.Text = phase; _progress.Value = pct; } });

        try
        {
            // Run the engine off the UI thread: network changes (netsh) block, and the window must stay responsive.
            var token = _cts.Token;
            _scanEngineTask = Task.Run(() => engine.RunAsync(adapter, options, token));
            await _scanEngineTask;
            foreach (var d in _engine.Devices) UpsertRow(d);
            _status.Text = $"Done - {_engine.Devices.Count} device(s)";
            if (wanted != null)
            {
                var hit = _foundTarget ?? _engine.Devices.FirstOrDefault(x => x.Matches(wanted));
                if (hit != null) { AppendLog($"Found {hit.Ip} ({hit.Description})."); SelectRow(hit); }
                else if (_engine.WaitingForAddress.FirstOrDefault(w => w.Matches(wanted)) is { } w)
                    AppendLog($"Found {w.Mac}: it has no IP address and is asking for one. Double-click it to give it an address.");
                else AppendLog($"{wanted} was not found. Check the cable/VLAN, try a longer listen time, or leave the box empty to see everything.");
            }
        }
        catch (OperationCanceledException)
        {
            int n = _engine.Devices.Count;
            foreach (var d in _engine.Devices) UpsertRow(d);
            if (_foundTarget?.Ip.Equals(IPAddress.Any) == true)
            {
                // A device with no IP (found by MAC): its row is already selected.
                AppendLog($"Scan stopped at {_foundTarget.Mac}. {n} other device(s) found so far are listed.");
                if (_rows.TryGetValue(WaitingKey(_foundTarget.Mac!), out var row)) { _list.SelectedItems.Clear(); row.Selected = true; row.EnsureVisible(); }
            }
            else if (_foundTarget != null)
            {
                AppendLog($"Found {_foundTarget.Ip} ({_foundTarget.Description}) - scan stopped. {n} device(s) found so far are listed.");
                SelectRow(_foundTarget);
            }
            else AppendLog($"Scan stopped. {n} device(s) found so far are listed.");
            _status.Text = "Stopped";
        }
        catch (Exception ex)
        {
            AppendLog("Scan failed: " + ex.Message);
            _svc.Log.Error("Scan failed: " + ex);
            _status.Text = "Error";
        }
        finally
        {
            SetScanning(false);
            LastScan = DateTime.Now;
            RecognizeSite();
            RefreshNetworkFindings();
            if (!demo) RecordScan(started, adapter, options);
            if (!demo && _svc.NetworkStatus.Active)
                AppendLog($"Isolated mode stays on so you can open devices. Press Restore network (or close Camera Finder) to put {adapter.Name} back as it was.");
            ShowNetworkState();
        }
    }

    private void RecordScan(DateTime started, Adapter adapter, ScanOptions options)
    {
        if (_engine == null) return;
        try
        {
            var st = _svc.NetworkStatus;
            var ranges = adapter.Subnets.Concat(st.Addresses.Where(a => a.Mask != "255.255.255.255")
                .Select(a => Subnet.Of(IPAddress.Parse(a.Ip), Ipv4.PrefixFromMask(IPAddress.Parse(a.Mask))))).Distinct();
            _svc.Store.RecordScan(started, adapter.Name, ranges, options.SafeMode, _engine.Devices, _site?.Id);
            _profiles = LoadProfiles();
            foreach (var d in _engine.Devices) UpsertRow(d);
        }
        catch (Exception ex) { _svc.Log.Error("Could not save the scan: " + ex.Message); }
    }

    private Dictionary<string, DeviceProfile> LoadProfiles()
    {
        try { return _svc.Store.Devices(savedOnly: true).GroupBy(p => p.Mac ?? "ip:" + p.Ip).ToDictionary(g => g.Key, g => g.First()); }
        catch (Exception) { return new(); }
    }

    private static string ProfileKey(Device d) => d.Mac?.ToUpperInvariant() ?? "ip:" + d.Ip;

    private void UpsertRow(Device d)
    {
        string key = d.Ip.ToString();
        if (!_rows.TryGetValue(key, out var item))
        {
            item = new ListViewItem(key) { Tag = d };
            for (int i = 1; i < _list.Columns.Count; i++) item.SubItems.Add("");
            _rows[key] = item;
        }
        var profile = _profiles.GetValueOrDefault(ProfileKey(d));
        item.SubItems[ColName].Text = profile?.FriendlyName is { Length: > 0 } fn ? fn : d.Description;
        item.SubItems[ColType].Text = d.ConflictingMacs.Count > 0 ? "IP CONFLICT" : d.CategoryText;
        item.SubItems[ColMaker].Text = d.Vendor ?? "";
        item.SubItems[ColMac].Text = d.Mac ?? "";
        item.SubItems[ColPorts].Text = d.OpenPortsText;
        item.SubItems[ColModel].Text = d.Model ?? "";
        item.SubItems[ColRange].Text = Ipv4.IsLinkLocal(d.Ip) ? "link-local" : Subnet.Of(d.Ip, 24).ToString();
        item.SubItems[ColFirmware].Text = d.Firmware ?? "";
        item.UseItemStyleForSubItems = false;
        var status = item.SubItems[ColStatus];
        if (d.ConflictingMacs.Count > 0) SetStatus(status, StatusLevel.Problem, $"✕ Two devices use this IP ({string.Join(", ", d.ConflictingMacs)})",
            "Give one of them another address (right-click → Camera → Change IP address).");
        else if (d.UnreachableReason != null) SetStatus(status, StatusLevel.Info, "Not reachable - " + d.UnreachableReason, null);
        else if (_plain.TryGetValue(d, out var known))
        {
            SetStatus(status, known.Level, PlainStatus.Short(known), null);
            item.ToolTipText = known.Headline + (known.Advice != null ? "\n→ " + known.Advice : "");
        }
        else SetStatus(status, StatusLevel.Checking, _stop.Enabled ? "… Found, checks when the scan ends" : "… Checking", null);
        item.ForeColor = d.ConflictingMacs.Count > 0 ? Theme.Bad : d.UnreachableReason != null ? Theme.TextSecondary : d.Kind == DeviceKind.Camera ? Theme.CameraText : Theme.Text;
        Place(item);
        UpdateDeviceCount();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ Status column (plain words)

    private readonly Dictionary<Device, StatusSummary> _plain = new(ReferenceEqualityComparer.Instance);
    private StatusSweeper? _sweeper;

    private static void SetStatus(ListViewItem.ListViewSubItem cell, StatusLevel level, string text, string? tip)
    {
        cell.Text = text;
        // Only what needs you is coloured; "all fine" stays quiet (the green dot already says so).
        cell.Tag = level switch
        {
            StatusLevel.Good => Theme.TextSecondary,
            StatusLevel.Attention => Theme.Warn,
            StatusLevel.Problem => Theme.Bad,
            _ => Theme.TextSecondary,
        };
    }

    /// <summary>A status worked out by the background check or by the device view (which also checks the video).</summary>
    private void ReportStatus(Device d, StatusSummary s)
    {
        if (InvokeRequired) { try { BeginInvoke(() => ReportStatus(d, s)); } catch (InvalidOperationException) { } return; }
        _plain[d] = s;
        _auditDirty = true;
        if (_rows.TryGetValue(d.Ip.ToString(), out var item) && ReferenceEquals(item.Tag, d))
        {
            SetStatus(item.SubItems[ColStatus], s.Level, PlainStatus.Short(s), s.Headline + (s.Advice != null ? "\n→ " + s.Advice : ""));
            item.ToolTipText = s.Headline + (s.Advice != null ? "\n→ " + s.Advice : "");
            lock (d) { item.SubItems[ColFirmware].Text = d.Firmware ?? ""; item.SubItems[ColModel].Text = d.Model ?? ""; }
            if (item.ListView != null) _list.Invalidate(item.Bounds);
            Place(item);
            UpdateDeviceCount();
        }
        // Worth a line in the activity log when something is wrong (once per device and message).
        if (s.Level is StatusLevel.Problem or StatusLevel.Attention && _logged.Add($"{d.Ip}|{s.Headline}"))
            AppendLog($"{d.Ip}: {s.Headline}" + (s.Advice != null ? $" → {s.Advice}" : ""));
    }

    private readonly HashSet<string> _logged = new();

    private Device? Selected() => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as Device : null;

    /// <summary>The selected row when it is a device that has no IP (heard asking for one), else null.</summary>
    private DhcpClient? SelectedWaiting() => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as DhcpClient : null;

    /// <summary>Shows the selected device in the device panel, which checks it automatically.</summary>
    private void UpdateButtons() => _panel.ShowDevice(Selected(), scanning: _stop.Enabled);

    /// <summary>How the device panel reaches and checks devices during this scan: the real network, or the demo site.</summary>
    // ------------------------------------------------------------------ list ↔ full-page device view

    private readonly Panel _deviceView = new() { Dock = DockStyle.Fill };
    private readonly Panel _listView = new() { Dock = DockStyle.Fill };

    private void ShowDeviceView(Device d)
    {
        // The device's row may be hidden by the filter or the search: show everything again so it can be selected.
        if (_rows.TryGetValue(d.Ip.ToString(), out var row) && row.ListView == null)
        {
            _search.Text = "";
            _filters.Select(FilterAll);
        }
        if (!ReferenceEquals(Selected(), d)) SelectRow(d);
        string name = _profiles.GetValueOrDefault(ProfileKey(d))?.FriendlyName is { Length: > 0 } fn ? fn
            : string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description;
        _crumb.Text = (_site != null ? $"{_site.Name}  ›  " : "") + $"Devices  ›  {name}";
        _listView.Visible = false;
        _deviceView.Visible = true;
        _deviceView.BringToFront();
        UpdateHeader();
    }

    private bool DeviceViewShown => _deviceView.Visible;

    private void ShowList()
    {
        _deviceView.Visible = false;
        _listView.Visible = true;
        UpdateHeader();
        _list.Focus();
        if (_list.SelectedItems.Count == 1) _list.SelectedItems[0].EnsureVisible();
    }

    // ------------------------------------------------------------------ keyboard

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        bool typing = ActiveControl is TextBoxBase or ComboBox || FindFocused(this) is TextBoxBase or ComboBox or NumericUpDown;
        if (e.KeyCode == Keys.F1) { e.Handled = true; TipsWindow.ShowFor(this); }
        else if (e.KeyCode == Keys.F5)
        {
            e.Handled = true;
            ShowPage(_discovery);
            ShowList();
            if (_scan.Enabled) { _scanUi = ScanAsync(); }
        }
        else if (e.KeyCode == Keys.F && e.Control)
        {
            e.Handled = e.SuppressKeyPress = true;
            _topBar.SearchText.Focus();
            _topBar.SearchText.SelectAll();
        }
        else if ((e.KeyCode == Keys.Back && !typing || e.KeyCode == Keys.Escape) && _nav.Current == _discovery && DeviceViewShown)
        {
            e.Handled = e.SuppressKeyPress = true;
            ShowList();
        }
    }

    private static Control? FindFocused(Control root)
    {
        var c = root;
        while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl;
        return c;
    }

    // ------------------------------------------------------------------ Add by IP

    /// <summary>
    /// Add by IP: a device the scan does not list (another VLAN, behind a router, no reply to discovery). It is listed
    /// at once, reached (a temporary address is added if the laptop is not in its range) and checked like the others.
    /// </summary>
    private async Task AddByIpAsync()
    {
        if (_stop.Enabled) { AppendLog("Wait for the scan to finish (or press Stop), then add the device."); return; }
        if (CameraTools.Ask(this, "IP address of the device to add:", "") is not { } text) return;
        string t = text.Trim();
        if (t.Count(c => c == '.') != 3 || !IPAddress.TryParse(t, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast))
        {
            MessageBox.Show(this, $"\"{t}\" is not a device address. Type it like 192.168.1.64.", "Add by IP", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_engine == null || _web == null)
        {
            if (await SetUpSessionAsync(_demo.Checked && DemoAvailable) is null) return;
            _plain.Clear();
            _logged.Clear();
            _panel.Tools = CreateDeviceTools();
            _engine!.Log += AppendLog;
        }
        if (_engine!.Devices.FirstOrDefault(x => x.Ip.Equals(ip)) is { } known)
        {
            AppendLog($"{ip} is already in the list.");
            UpsertRow(known);
            ShowDeviceView(known);
            return;
        }
        var d = _engine.AddManual(ip);
        UpsertRow(d);
        AppendLog($"Added {ip} by hand. Checking it…");
        bool answered = await TryReconnectAsync(d);
        if (!answered) AppendLog($"{ip} did not answer yet. Check the address, the cable or VLAN, then press ↻ on its page.");
        _sweeper?.Check(new[] { d });
        ShowDeviceView(d);
    }

    private DeviceTools CreateDeviceTools()
    {
        const string CommunityKey = "snmp:community";
        IReadOnlyList<string> Communities()
        {
            var list = new List<string>();
            if (_demoSite == null && _site != null && _svc.Logins.Get(CredentialStore.SiteSnmpKey(_site.Id))?.Password is { Length: > 0 } siteCommunity) list.Add(siteCommunity);
            if (_demoSite == null && _svc.Logins.Get(CommunityKey)?.Password is { Length: > 0 } saved) list.Add(saved);
            if (list.Count == 0) list.Add("public");
            return list.Distinct().ToList();
        }
        Credentials? SiteLogin() => _site != null ? _svc.Logins.Get(CredentialStore.SiteLoginKey(_site.Id)) : null;
        void SiteLoginWorked(Credentials c)
        {
            if (_site is { } s && SiteLogin() == null) { _svc.Logins.Save(CredentialStore.SiteLoginKey(s.Id), c); AppendLog($"The login \"{c.User}\" is now the site login of {s.Name}."); }
        }
        IEnumerable<IPAddress> Candidates() => _engine?.Devices.Select(x => x.Ip).ToList() ?? new List<IPAddress>();
        Func<Adapter?> adapterNow = _demoSite is { } ds ? () => ds.Laptop : () => _adapterNow?.Invoke();
        IPAddress? SourceFor(IPAddress ip) => adapterNow() is { } a ? CameraFinder.Core.Net.Reach.SourceFor(a, ip) : null;

        async Task<WebPageResult> Reach(Device d, bool mayJoin)
        {
            if (_web == null || _engine == null) return new WebPageResult(WebPageStatus.JoinFailed);
            var avoid = _engine.Devices.Select(x => x.Ip).ToHashSet();
            return await _web.EnsureReachableAsync(d.Ip, mayJoin, avoid, CancellationToken.None);
        }
        if (_demoSite is { } site)
        {
            var demo = new DemoHealth(site);
            return new DeviceTools
            {
                Reach = Reach, IsTemporary = _ => false, Health = () => new HealthCheck(demo, demo, demo, demo), Live = demo,
                DemoLogin = new Credentials("admin", "demo"), SafeMode = () => _safeMode.Checked, Log = AppendLog,
                Switches = new SwitchDirectory(new DemoSwitch()), SwitchCandidates = Candidates, SourceFor = SourceFor, Communities = Communities,
                Profile = d => _profiles.GetValueOrDefault(ProfileKey(d)), SaveProfile = SaveProfile, Snmp = new DemoSwitch(),
            };
        }
        return new DeviceTools
        {
            Reach = Reach,
            // Isolated mode adds normal addresses: only the /32 one-device addresses need the app to send from them explicitly.
            IsTemporary = ip => ip != null && _svc.NetworkStatus.Addresses.Any(a => a.Ip == ip.ToString() && a.Mask == "255.255.255.255"),
            Health = HealthCheck.CreateDefault,
            Live = new RtspLiveSource(),
            Store = _svc.Logins,
            SafeMode = () => _safeMode.Checked,
            Log = AppendLog,
            Switches = new SwitchDirectory(new SnmpClient()),
            SwitchCandidates = Candidates,
            SourceFor = SourceFor,
            Communities = Communities,
            SaveCommunity = c => _svc.Logins.Save(CommunityKey, new Credentials("snmp", c)),
            ReuseSiteLogin = () => _svc.Settings.ReuseSiteLogin,
            SiteLogin = SiteLogin,
            SiteLoginWorked = SiteLoginWorked,
            SnmpEnabled = () => _svc.Settings.SnmpEnabled,
            Profile = d => _profiles.GetValueOrDefault(ProfileKey(d)),
            SaveProfile = SaveProfile,
        };
    }

    // ------------------------------------------------------------------ device actions

    /// <summary>
    /// Opens the selected device's web page. If the laptop is not in the device's range, isolated mode adds an address
    /// in that range first (asking in safe mode), then the device's ports are checked again.
    /// </summary>
    private async Task OpenSelectedAsync(bool https = false, bool external = false)
    {
        var d = Selected();
        if (d == null || _opening) return;
        if (_web == null || _engine == null) { AppendLog("Run a scan first."); return; }
        if (_stop.Enabled) await StopScanAsync($"Stopping the scan to open {d.Ip}…");

        _opening = true;
        UpdateButtons();
        _status.Text = $"Checking {d.Ip}…";
        try
        {
            var avoid = _engine.Devices.Select(x => x.Ip).ToHashSet();
            var result = await _web.PrepareAsync(d, mayJoin: !_safeMode.Checked, avoid, CancellationToken.None);
            if (result.Status == WebPageStatus.NeedsTemporaryAddress)
            {
                var answer = MessageBox.Show(this,
                    $"{d.Ip} is in {result.Range}, a range this laptop is not in.\n\n" +
                    "Add a temporary address in that range (isolated mode) so its web page can be opened?\n\n" +
                    "Safe mode is on: this changes the Ethernet adapter until you press \"Restore network\" or close the app.",
                    "Open web interface", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) { AppendLog($"{d.Ip}: not opened (no address added)."); return; }
                result = await _web.PrepareAsync(d, mayJoin: true, avoid, CancellationToken.None);
            }

            if (result.TemporaryAddress != null)
                AppendLog($"Added {result.TemporaryAddress} in {result.Range} to reach {d.Ip}{(_demoSite != null ? " (demo)" : "")}.");
            UpsertRow(d);
            ShowNetworkState();

            switch (result.Status)
            {
                case WebPageStatus.Ready when _demoSite != null:
                    AppendLog($"DEMO: would open {result.Url} ({d.Description}). Demo devices have no real web page.");
                    break;
                case WebPageStatus.Ready:
                    string url = https && d.OpenPorts.Contains(443) ? $"https://{d.Ip}/" : https && d.OpenPorts.Contains(8443) ? $"https://{d.Ip}:8443/" : result.Url!;
                    AppendLog($"Opening {url}");
                    OpenWeb(url, d, external);
                    break;
                case WebPageStatus.NoWebPage:
                    AppendLog($"{d.Ip} has no web interface on ports 80/443/8080/8443. Use the manufacturer's tool, or add its port in the device profile.");
                    if (_profiles.GetValueOrDefault(ProfileKey(d)) is { CustomUrls.Count: > 0 } p) OpenWeb(p.CustomUrls[0], d, external);
                    break;
                case WebPageStatus.JoinFailed:
                    AppendLog($"Could not reach {d.Ip}: isolated mode could not add an address in {result.Range}. See Network.");
                    break;
                case WebPageStatus.NotJoinable:
                    AppendLog($"{d.Ip} is not a device address (broadcast, multicast or loopback).");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Could not open {d.Ip}: {ex.Message}");
        }
        finally
        {
            _opening = false;
            _status.Text = "Ready";
            UpdateButtons();
        }
    }

    public void OpenWeb(string url, Device? device = null, bool external = false)
    {
        if (!external && _svc.Settings.UseIntegratedBrowser && ScreenshotFolder == null && BrowserPage.Available)
        {
            ShowPage(_browser);
            _browser.Open(url, device);
            return;
        }
        OpenExternal(url);
    }

    /// <summary>Opens a URL in the user's normal browser (through explorer.exe, so it never inherits this process).</summary>
    internal static void OpenExternal(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + url + "\"") { UseShellExecute = false }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Could not open " + url + ": " + ex.Message, "Camera Finder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }

    private void ShowRtspInfo(Device d)
    {
        string text = $"RTSP (video) on {d.Ip}:554\n\n" +
            (d.RtspConfirmed ? $"The device answered as an RTSP server{(d.RtspServer != null ? $" ({d.RtspServer})" : "")}.\n" : "Port 554 is open (not confirmed as RTSP).\n") +
            $"\nBase address: rtsp://{d.Ip}:554/\n\n" +
            "The stream path depends on the maker and model. Select the device: its panel asks the camera over ONVIF for the exact stream address " +
            "and plays it to measure bandwidth (a login is needed for that).";
        var r = MessageBox.Show(this, text + "\n\nCopy the base address?", "RTSP information", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (r == DialogResult.Yes) Ui.Copy($"rtsp://{d.Ip}:554/");
    }

    /// <summary>Configure → Name &amp; notes: save in the inventory and show the new name in the list.</summary>
    private void SaveProfile(DeviceProfile p)
    {
        var saved = _svc.Store.Save(p);
        AppendLog($"Saved {saved.DisplayName} ({saved.Ip}) in the inventory.");
        _profiles = LoadProfiles();
        if (_engine?.Devices.FirstOrDefault(d => d.Ip.ToString() == saved.Ip) is { } dev) UpsertRow(dev);
    }

    private void EditProfile(Device d)
    {
        var existing = _svc.Store.Find(d.Mac, d.Ip.ToString());
        var profile = (existing ?? new DeviceProfile { Ip = d.Ip.ToString(), Mac = d.Mac }) with
        {
            Vendor = existing?.Vendor ?? d.Vendor, Model = existing?.Model ?? d.Model ?? d.Name, Hostname = existing?.Hostname ?? d.Hostname,
            WebUrl = existing?.WebUrl ?? d.WebUrl, Category = existing?.Category ?? (d.Category == DeviceCategory.Unknown ? null : Device.CategoryName(d.Category)),
        };
        using var dlg = new ProfileDialog(profile);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var saved = _svc.Store.Save(dlg.Result);
            AppendLog($"Saved {saved.DisplayName} ({saved.Ip}) in the inventory.");
            _profiles = LoadProfiles();
            UpsertRow(d);
        }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Device profile", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void ForgetDevice(Device d)
    {
        var p = _svc.Store.Find(d.Mac, d.Ip.ToString());
        string what = p?.Saved == true ? $"its saved profile \"{p.DisplayName}\" and notes" : "it from the inventory";
        if (MessageBox.Show(this, $"Forget {d.Ip}? This removes {what} and hides it from the list until the next scan.",
                "Forget device", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (p != null) _svc.Store.Forget(p.Id);
        if (_rows.Remove(d.Ip.ToString(), out var item) && item.ListView != null) _list.Items.Remove(item);
        _profiles = LoadProfiles();
        UpdateDeviceCount();
        AppendLog($"Forgot {d.Ip}.");
    }

    private Task ReconnectAsync(Device d) => TryReconnectAsync(d);

    /// <summary>Checks a device again (reaching it, with a temporary address if needed). True when it answered.</summary>
    private async Task<bool> TryReconnectAsync(Device d)
    {
        if (_web == null || _engine == null) { AppendLog("Run a scan first."); return false; }
        _status.Text = $"Checking {d.Ip} again…";
        var avoid = _engine.Devices.Select(x => x.Ip).ToHashSet();
        var r = await _web.EnsureReachableAsync(d.Ip, !_safeMode.Checked, avoid, CancellationToken.None);
        if (r.Status == WebPageStatus.Ready)
        {
            lock (d) { d.WebUrl = null; d.ReachedFrom = r.Source; d.UnreachableReason = null; }
            using var enricher = new DeviceEnricher(BuildOptions(_safeMode.Checked).Enrich);
            if (_demoSite == null) await enricher.EnrichAsync(d, null, CancellationToken.None, r.Source);
            DeviceClassifier.Classify(d);
            AppendLog($"{d.Ip}: reachable from {r.Source}. Ports {d.OpenPortsText}{(d.WebUrl != null ? ", web " + d.WebUrl : "")}.");
        }
        else AppendLog($"{d.Ip}: still not reachable ({r.Status}).");
        UpsertRow(d);
        _status.Text = "Ready";
        return r.Status == WebPageStatus.Ready;
    }

    // ------------------------------------------------------------------ cameras moved to a new address (ONVIF)

    /// <summary>A camera took a new address: move its row, then wait for it to come up there (it may restart) and check it.</summary>
    private async Task DeviceMovedAsync(Device old, IPAddress ip, bool select)
    {
        if (_engine == null) return;
        var d = _engine.MoveDevice(old, ip);
        if (_rows.Remove(old.Ip.ToString(), out var item) && item.ListView != null) _list.Items.Remove(item);
        UpsertRow(d);
        if (select) SelectRow(d);
        AppendLog($"{old.Ip} moved to {ip}. Waiting for it to answer there (a camera can take a minute to restart)…");
        await Task.Delay(6000);
        for (int i = 0; i < 8; i++)
        {
            if (await TryReconnectAsync(d)) { AppendLog($"{ip}: found at its new address."); if (select) UpdateButtons(); return; }
            await Task.Delay(10000);
        }
        AppendLog($"{ip}: not answering at its new address yet. Run a scan in a minute, or check its cable and power.");
    }

    /// <summary>The selected cameras: new addresses in order, or all clocks set to this laptop's time.</summary>
    private async Task BatchCamerasAsync(bool clocks, IReadOnlyList<Device> picked)
    {
        if (_engine == null || _panel.Tools is not { } tools) { AppendLog("Run a scan first."); return; }
        var cams = picked.Where(d => d.Kind == DeviceKind.Camera && d.Category != DeviceCategory.Recorder).ToList();
        if (cams.Count == 0)
        {
            MessageBox.Show(this, "None of the selected devices is a camera. Select cameras (Ctrl-click, or the Cameras filter and Ctrl+A) and try again.",
                clocks ? "Sync time" : "Change IP addresses", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (cams.Count < picked.Count) AppendLog($"{picked.Count - cams.Count} selected device(s) are not cameras and were left out.");
        var targets = cams.Select(d => new CameraTarget(d, DevicePanel.PickLogin(d, tools, LoginService.Onvif), tools.SourceFor(d.Ip))).ToList();
        var taken = _engine.Devices.Select(d => d.Ip).ToList();
        var moved = CameraTools.Batch(this, targets, taken, clocks, AppendLog, (t, typed) => t.Login != null ? t : t with { Login = typed });
        foreach (var (old, ip) in moved) await DeviceMovedAsync(old, ip, select: false);
        UpdateButtons();
    }

    /// <summary>Restarts the selected cameras (over ONVIF, with their saved logins), after one question.</summary>
    private async Task RestartSeveralAsync(IReadOnlyList<Device> picked)
    {
        if (_engine == null || _panel.Tools is not { } tools) { AppendLog("Run a scan first."); return; }
        var cams = picked.Where(d => d.Kind == DeviceKind.Camera).ToList();
        if (cams.Count == 0) { MessageBox.Show(this, "None of the selected devices is a camera.", "Restart", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (MessageBox.Show(this, $"Restart {cams.Count} camera(s)?\n\nEach stops recording and streaming for about a minute while it restarts. " +
                "Cameras without a saved login are skipped (log in on the camera's page first).", "Restart",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        int ok = 0, skipped = 0;
        foreach (var d in cams)
        {
            var t = new CameraTarget(d, DevicePanel.PickLogin(d, tools, LoginService.Onvif), tools.SourceFor(d.Ip));
            if (t.Login == null) { skipped++; AppendLog($"{d.Ip}: not restarted (no saved login)."); continue; }
            var r = await Task.Run(() => OnvifAdmin.RebootAsync(d.Ip, t.OnvifPort, t.Login, t.Source, CancellationToken.None));
            AppendLog($"{d.Ip}: restart: {r.Message}");
            if (r.Ok) ok++;
        }
        MessageBox.Show(this, $"{ok} of {cams.Count} camera(s) are restarting." + (skipped > 0 ? $" {skipped} had no saved login and were skipped." : ""),
            "Restart", MessageBoxButtons.OK, ok == cams.Count ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    // ------------------------------------------------------------------ devices found by MAC only (no IP)

    private DhcpResponder? _dhcp;

    private static string WaitingKey(string mac) => "mac:" + mac.ToUpperInvariant();

    /// <summary>A row for a device that has no IP: it is only known by its MAC (it is asking for an address).</summary>
    private void UpsertWaitingRow(DhcpClient c)
    {
        string key = WaitingKey(c.Mac);
        if (!_rows.TryGetValue(key, out var item))
        {
            item = new ListViewItem("") { Tag = c };
            for (int i = 1; i < _list.Columns.Count; i++) item.SubItems.Add("");
            _rows[key] = item;
        }
        item.Tag = c;
        string? vendor = OuiDatabase.Default.Lookup(c.Mac);
        var (type, _) = DeviceClassifier.Describe(c, vendor);
        item.Text = c.LeasedIp ?? "no IP";
        item.SubItems[ColName].Text = c.Hostname ?? c.VendorClass ?? "";
        item.SubItems[ColType].Text = type;
        item.SubItems[ColMaker].Text = vendor ?? "";
        item.SubItems[ColMac].Text = c.Mac;
        item.SubItems[ColPorts].Text = "";
        item.UseItemStyleForSubItems = false;
        SetStatus(item.SubItems[ColStatus], StatusLevel.Attention, c.LeasedIp != null ? $"Got {c.LeasedIp} from Camera Finder (DHCP)" :
            _dhcp?.IsApproved(c.Mac) == true ? "Waiting for it to ask again (DHCP)…" : "! Has no IP: click to give it one",
            "It is asking for an address. Click it (or right-click → Give it an address) to give it one.");
        item.ForeColor = Theme.Warn;
        Place(item);
        UpdateDeviceCount();
    }

    /// <summary>
    /// Gives a device that has no IP an address with Camera Finder's DHCP responder, so it can be reached: picks a
    /// free private range, joins it in isolated mode, answers that device's MAC only, then checks it like any other
    /// device once it has accepted the address.
    /// </summary>
    private async Task GiveAddressAsync(DhcpClient c)
    {
        if (_demoSite != null)
        {
            AppendLog($"DEMO: would give {c.Mac} ({c.Hostname}) an address such as 192.168.254.100 and then open its page. Demo devices have no real network.");
            return;
        }
        if (_engine == null || _scanAdapter is not { } scanAdapter) { AppendLog("Run a scan first."); return; }
        if (_safeMode.Checked)
        {
            MessageBox.Show(this, "Safe mode is on: Camera Finder will not give addresses to devices. Turn safe mode off to do this.",
                "Give it an address", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!PassiveListener.IsAvailable(out _))
        {
            MessageBox.Show(this, "Giving a device an address needs Npcap (it answers on the Ethernet port only). Install Npcap from npcap.com, then try again.",
                "Give it an address", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_engine.DhcpServers.Count > 0 && MessageBox.Show(this,
                $"This cable already has a DHCP server ({string.Join(", ", _engine.DhcpServers)}). Normally it gives the device its address, " +
                $"and a second server can confuse other devices.\n\nCamera Finder only answers {c.Mac}. Give it an address anyway?",
                "Give it an address", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        var adapter = Adapter.List().FirstOrDefault(a => a.Id == scanAdapter.Id) ?? scanAdapter;
        if (!await EnsureIsolationAsync(adapter) || _svc.Network == null) return;
        try
        {
            if (_dhcp == null)
            {
                var laptop = AdapterConfig.ReadAll().SelectMany(a => a.Addresses.Select(x => (IPAddress.Parse(x.Ip), x.Prefix)));
                var range = DhcpResponder.PickRange(laptop) ?? throw new InvalidOperationException("No free private range to hand out addresses from.");
                var avoid = _engine.Devices.Select(d => d.Ip).ToHashSet();
                var serverIp = await _svc.Network.AddFreeAddressAsync(adapter, range, avoid, CancellationToken.None)
                    ?? throw new InvalidOperationException($"Isolated mode could not add an address in {range} (see the log).");
                string? dev = PassiveListener.FindDevice(adapter.Id, adapter.Name) ?? throw new InvalidOperationException("Npcap does not see this adapter.");
                var mac = Convert.FromHexString(new string(adapter.Mac.Where(Uri.IsHexDigit).ToArray()));
                _dhcp = new DhcpResponder(PassiveListener.OpenFrameIo(dev), serverIp, range, mac, AppendLog);
                _dhcp.ClientSeen += client => Post(() => OnDhcpClient(client));
                _dhcp.OtherServerSeen += ip => Post(() => AppendLog($"Note: a DHCP server at {ip} also answers on this cable."));
                _dhcp.Start();
                AppendLog($"Camera Finder answers DHCP on {adapter.Name} from {serverIp} ({range}), for the devices you choose only.");
                ShowNetworkState();
            }
            var ip = _dhcp.Approve(c.Mac, _engine.Devices.Select(d => d.Ip).ToHashSet());
            UpsertWaitingRow(c);
            AppendLog($"{c.Mac} will get {ip} as soon as it asks again - most devices retry within a minute; power-cycling it makes it ask at once.");
        }
        catch (Exception ex)
        {
            AppendLog("Could not give it an address: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Give it an address", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void OnDhcpClient(DhcpClient c)
    {
        if (_engine == null) return;
        if (c.LeasedIp == null)
        {
            if (!_engine.Devices.Any(d => string.Equals(d.Mac, c.Mac, StringComparison.OrdinalIgnoreCase))) UpsertWaitingRow(c);
            return;
        }
        // It took the address: now it is a normal device. Check it (ports, web page, type) and select it.
        var d = _engine.AddLeased(IPAddress.Parse(c.LeasedIp), c.Mac, c.Hostname);
        if (_rows.Remove(WaitingKey(c.Mac), out var old) && old.ListView != null) _list.Items.Remove(old);
        UpsertRow(d);
        SelectRow(d);
        await Task.Delay(2000); // let it finish starting its services
        await ReconnectAsync(d);
        AppendLog(d.WebUrl != null
            ? $"{c.Mac} is now at {d.Ip}: double-click it to open {d.WebUrl}. Set its permanent address there (or in the maker's software) before you leave."
            : $"{c.Mac} is now at {d.Ip}, but has no web page on the usual ports. Use the maker's software (e.g. Kantech's KT-Finder or EntraPass) to configure it.");
    }

    private void StopDhcp()
    {
        if (_dhcp == null) return;
        _dhcp.Dispose();
        _dhcp = null;
        AppendLog("Stopped answering DHCP. Devices keep the address they were given until their lease runs out (1 hour) or they restart.");
    }

    /// <summary>Adds addresses through isolated mode, starting it first (with consent) when needed. UI thread only.</summary>
    private sealed class IsolationJoiner(MainForm form, Adapter adapter) : IAddressJoiner
    {
        private async Task<IAddressJoiner?> ReadyAsync() =>
            form._svc.Network != null && await form.EnsureIsolationAsync(adapter) ? form._svc.Network : null;

        public async Task<IPAddress?> AddFreeAddressAsync(Adapter a, Subnet subnet, ISet<IPAddress> avoid, CancellationToken ct, IPAddress? near = null) =>
            await ReadyAsync() is { } j ? await j.AddFreeAddressAsync(a, subnet, avoid, ct, near) : null;

        public async Task<IPAddress?> AddHostRouteAsync(Adapter a, IPAddress device, ISet<IPAddress> avoid, CancellationToken ct) =>
            await ReadyAsync() is { } j ? await j.AddHostRouteAsync(a, device, avoid, ct) : null;
    }

    /// <summary>The selected device and the laptop address to reach it from (null = let Windows choose).</summary>
    private sealed record Reachable(Device Device, IPAddress? Source);

    /// <summary>
    /// Gets the selected device ready for a ping or trace: stops a running scan and, if the laptop is not in the
    /// device's range, adds an address first (asking in safe mode). Null if the user cancelled.
    /// </summary>
    private async Task<Reachable?> ReachSelectedAsync(string action)
    {
        var d = Selected();
        if (d == null) return null; // OpenToolAsync has already set _opening: do not check it here
        if (_web == null || _engine == null) { AppendLog("Run a scan first."); return null; }
        if (_stop.Enabled) await StopScanAsync($"Stopping the scan to {action.ToLowerInvariant()} {d.Ip}…");

        var avoid = _engine.Devices.Select(x => x.Ip).ToHashSet();
        var reach = await _web.EnsureReachableAsync(d.Ip, mayJoin: !_safeMode.Checked, avoid, CancellationToken.None);
        if (reach.Status == WebPageStatus.NeedsTemporaryAddress)
        {
            var answer = MessageBox.Show(this,
                $"{d.Ip} is in {reach.Range}, a range this laptop is not in, so it will not answer.\n\n" +
                "Add a temporary address in that range first (isolated mode)?\n\n" +
                "Safe mode is on: this changes the Ethernet adapter until you press \"Restore network\" or close the app.",
                action, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return null;
            if (answer == DialogResult.Yes) reach = await _web.EnsureReachableAsync(d.Ip, mayJoin: true, avoid, CancellationToken.None);
        }
        if (reach.TemporaryAddress != null)
            AppendLog($"Added {reach.TemporaryAddress} in {reach.Range} to reach {d.Ip}{(_demoSite != null ? " (demo)" : "")}.");
        if (reach.Status == WebPageStatus.JoinFailed)
            AppendLog($"Could not add an address in {reach.Range}; trying anyway (replies are unlikely).");
        ShowNetworkState();
        return new Reachable(d, reach.Source);
    }

    private async Task OpenToolAsync(string action, Func<Reachable, Form> create)
    {
        if (_opening) return;
        _opening = true;
        UpdateButtons();
        try
        {
            if (await ReachSelectedAsync(action) is { } r) create(r).Show(this);
        }
        catch (Exception ex)
        {
            AppendLog($"{action} failed: {ex.Message}");
        }
        finally
        {
            _opening = false;
            UpdateButtons();
        }
    }

    /// <summary>Opens a continuous-ping window for the selected device.</summary>
    private Task PingSelectedAsync() => OpenToolAsync("Ping", r =>
        new PingWindow(_demoSite != null ? _demoSite : new IcmpPinger(), r.Device.Ip, r.Source, r.Device.Description, this));

    /// <summary>mtr-style trace window for the selected device.</summary>
    private Task TraceSelectedAsync() => OpenToolAsync("Trace", r =>
        new TraceWindow(_demoSite != null ? new DemoHealth(_demoSite) : new IcmpHopProber(), r.Device.Ip, r.Source, r.Device.Description, this));

    private void Export(IReadOnlyCollection<Device> devices)
    {
        if (devices.Count == 0) { AppendLog("Nothing to export: no devices in the list (run a scan first) or none selected."); return; }
        using var dlg = new SaveFileDialog
        {
            Filter = "CSV (Excel)|*.csv",
            FileName = $"devices-{DateTime.Now:yyyy-MM-dd-HHmm}.csv",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, CsvExporter.ToCsv(devices), new System.Text.UTF8Encoding(true));
            AppendLog("Saved " + dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Typically the previous export is still open in Excel, which locks the file.
            AppendLog("Could not save: " + ex.Message);
            MessageBox.Show(this, "Could not save the file. If it is open in Excel, close it and try again.\n\n" + ex.Message,
                "Export CSV", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Sort(int column)
    {
        _sortColumn = column;
        _list.ListViewItemSorter = new RowComparer(_sortColumn);
        _list.Sort();
    }

    private void SetScanning(bool scanning)
    {
        _scan.Enabled = !scanning;
        _stop.Enabled = scanning;
        _scan.Visible = !scanning;
        _stop.Visible = scanning;
        _adapters.Enabled = !scanning;
        _refresh.Enabled = !scanning;
        _safeMode.Enabled = !scanning;
        _demo.Enabled = !scanning;
        _find.Enabled = !scanning;
        _listen.Enabled = !scanning;
        if (!scanning) _progress.Value = 0;
        _progress.Visible = scanning;
        _topBar.Scan.Text = scanning ? "Stop scan" : "Scan network";
        _topBar.Scan.Icon = scanning ? "pause" : "refresh";
        _topBar.Scan.Primary = !scanning;
        _topBar.Scan.Invalidate();
        if (scanning) _scanStarted = DateTime.Now; else if (_scanStarted is { } st) _scanTook = DateTime.Now - st;
        _dashboard.Reload();
        if (!scanning)
        {
            if (_sortColumn < 0) { _list.ListViewItemSorter = new RowComparer(-1, Rank); _list.Sort(); }
            _panel.ScanFinished();
            if (_engine != null) _sweeper?.Check(_engine.Devices);
        }
        ShowNetworkState();
    }

    /// <summary>The device the user is looking for has appeared: stop the scan, keep the list, select it.</summary>
    private void StopAtFound(Device d)
    {
        _foundTarget = d;
        _status.Text = $"Found {d.Ip} - stopping…";
        SelectRow(d);
        _cts?.Cancel();
    }

    private void SelectRow(Device d)
    {
        if (!_rows.TryGetValue(d.Ip.ToString(), out var item)) return;
        _list.SelectedItems.Clear();
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
        _list.Focus();
    }

    /// <summary>Stops a running scan and waits until it has wrapped up (the list keeps what was found).</summary>
    private async Task StopScanAsync(string message)
    {
        if (_scanUi == null || _scanUi.IsCompleted) return;
        AppendLog(message);
        _cts?.Cancel();
        try { await _scanUi; } catch { /* ScanAsync reports its own errors */ }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        _cts?.Cancel();
        // Let the engine wind down before undoing its network changes, so it cannot add an address afterwards.
        try { _scanEngineTask?.Wait(TimeSpan.FromSeconds(8)); } catch { /* cancelled or failed: fine */ }
        _browser.CloseAll();
        StopDhcp();
        if (_svc.NetworkStatus.Active || _svc.NetworkStatus.HasChanges)
        {
            _status.Text = "Restoring the network…";
            Refresh();
        }
        try { Task.Run(_svc.ShutdownAsync).Wait(TimeSpan.FromSeconds(25)); } catch (Exception ex) { _svc.Log.Warn("Shutdown: " + ex.Message); }
        _panel.Stop();
        if (_downloadedUpdate != null && File.Exists(_downloadedUpdate))
        {
            // The installer waits for this process to exit before replacing its files.
            try { UpdateChecker.StartSilentInstall(_downloadedUpdate, _relaunchAfterUpdate); }
            catch (Exception) { /* e.g. UAC declined or blocked by antivirus: the update is tried again next start */ }
        }
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired) { Post(() => AppendLog(message)); return; }
        _svc.Log.Info(message);
        if (IsDisposed || _log.IsDisposed) return;
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _log.AppendText(line + Environment.NewLine);
        _logLines.Add(line);
        if (_logLines.Count > 5000) _logLines.RemoveRange(0, 1000);
        _lastLine.Text = message.Replace(Environment.NewLine, " ");
        _panel.LogAdded(line);
        if (ServiceReport.IsChange(line)) RecordChange(message);
    }

    /// <summary>A change made to a device goes in its change history (kept in the inventory, by its MAC).</summary>
    private void RecordChange(string message)
    {
        int colon = message.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0 || !IPAddress.TryParse(message[..colon], out var ip) || _demo.Checked && DemoAvailable) return;
        var device = _engine?.Devices.FirstOrDefault(d => d.Ip.Equals(ip));
        string text = message[(colon + 2)..].Trim();
        if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text[1..];
        try { _svc.Store.RecordChange(device?.Mac, ip.ToString(), text, _svc.Settings.Technician, _site?.Id); }
        catch (Exception ex) { _svc.Log.Error("Change history: " + ex.Message); }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread. Scan threads can still report for a moment after the window
    /// closes; BeginInvoke on a closed window throws, which would otherwise crash the app on a background thread.
    /// </summary>
    private void Post(Action action)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke(new MethodInvoker(() => { if (!IsDisposed) action(); })); }
        catch (InvalidOperationException) { /* window is closing */ }
    }

    // ------------------------------------------------------------------ CI screenshots

    private async Task TakeScreenshotsAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        string theme = Theme.Dark ? "dark" : "light";
        try
        {
            await Task.Delay(1500);
            Snap(this, Path.Combine(folder, $"{theme}-1-start.png"));
            _demo.Checked = true;
            _listen.SelectedItem = 5;
            _find.Text = "";
            _scanUi = ScanAsync();
            await Task.Delay(2500);
            Snap(this, Path.Combine(folder, $"{theme}-2-scanning.png"));
            await _scanUi;
            ShowPage(_dashboard);
            await Task.Delay(1500);
            Snap(this, Path.Combine(folder, $"{theme}-2a-dashboard.png"));
            _nav.Select("devices");
            if (_engine?.Devices.FirstOrDefault(d => d.Ip.ToString() == "10.0.5.21") is { } cam) SelectRow(cam);
            await Task.Delay(700);
            Snap(this, Path.Combine(folder, $"{theme}-3-results.png"));

            await Task.Delay(15000); // the device is checked on its own: health, live bandwidth, video; the list's Status column fills in
            Snap(this, Path.Combine(folder, $"{theme}-3a-status-column.png"));
            if (Selected() is { } shown) ShowDeviceView(shown);
            await Task.Delay(700);
            Snap(this, Path.Combine(folder, $"{theme}-3b-device-view.png"));

            // The device view's tabs.
            foreach (var (tab, file) in new[] { ("Live view", "3c-live-view"), ("Configure", "3e-configure"), ("Health", "3d-health"), ("Overview", "3f-overview") })
            {
                _panel.ShowTab(tab);
                await Task.Delay(tab == "Live view" ? 4000 : 600);
                Snap(this, Path.Combine(folder, $"{theme}-{file}.png"));
            }

            // Device Manager: a filter, then several devices selected.
            ShowList();
            _filters.Select(FilterProblems);
            await Task.Delay(500);
            Snap(this, Path.Combine(folder, $"{theme}-3h-filter-problems.png"));
            _filters.Select(FilterCameras);
            TickAllShown();
            await Task.Delay(500);
            Snap(this, Path.Combine(folder, $"{theme}-3i-several-selected.png"));
            ClearTicks();
            _filters.Select(FilterAll);
            ShowScanOptions();
            await Task.Delay(500);
            if (_scanOptions is { Visible: true } opts) { Snap(opts, Path.Combine(folder, $"{theme}-3j-scan-options.png")); opts.Hide(); }
            if (_engine?.Devices.FirstOrDefault(d => d.Ip.ToString() == "10.0.5.21") is { } again) SelectRow(again);
            await PingSelectedAsync();
            await Task.Delay(5000);
            if (OwnedForms.LastOrDefault() is { } ping) { Snap(ping, Path.Combine(folder, $"{theme}-4-ping.png")); ping.Close(); }

            if (_engine?.Devices.FirstOrDefault(d => d.Ip.ToString() == "192.168.1.108") is { } dahua) SelectRow(dahua);
            await Task.Delay(15000);
            Snap(this, Path.Combine(folder, $"{theme}-6-restart-loop.png"));
            await TraceSelectedAsync();
            await Task.Delay(4000);
            if (OwnedForms.LastOrDefault() is { } trace) { Snap(trace, Path.Combine(folder, $"{theme}-7-trace.png")); trace.Close(); }

            if (Selected() is { } sel)
            {
                var details = new DeviceDetailsWindow(sel, null, this);
                details.Show(this);
                await Task.Delay(800);
                Snap(details, Path.Combine(folder, $"{theme}-9-details.png"));
                details.Close();
            }

            // A customer site for the demo network, and the new-install helper for its cameras.
            try
            {
                if (CurrentNetwork() is { } net)
                {
                    var demoSite = _svc.Store.SaveSite(SiteMatcher.Learn(new Site { Name = "Demo site", Address = "Training network", Contact = "Front desk" }, net) with { LastVisit = DateTime.Now });
                    _svc.Store.SaveSite(new Site { Name = "Riverside Clinic, Wing C", Address = "200 River Rd", Ranges = new() { "10.20.0.0/24" }, LastVisit = DateTime.Now.AddDays(-12) });
                    SetSite(demoSite);
                }
            }
            catch (Exception ex) { AppendLog("Demo site: " + ex.Message); }
            var newCams = _engine?.Devices.Where(d => d.Kind == DeviceKind.Camera).Take(4).ToList() ?? new List<Device>();
            if (newCams.Count > 0)
            {
                NewInstall(newCams);
                await Task.Delay(800);
                if (OwnedForms.OfType<NewInstallWindow>().LastOrDefault() is { } install) { Snap(install, Path.Combine(folder, $"{theme}-8-new-install.png")); install.Close(); }
            }

            // Every page of the sidebar.
            int n = 10;
            foreach (var page in new Page[] { _sites, _networkPage, _browser, _activity, _settings, _configure, _reports })
            {
                ShowPage(page);
                await Task.Delay(page == _browser || page == _reports ? 3000 : 1200);
                Snap(this, Path.Combine(folder, $"{theme}-{n++}-{page.Title.ToLowerInvariant().Replace(' ', '-')}.png"));
            }
            ShowPage(_networkPage);
            _networkPage.ShowDiagnosis();
            await Task.Delay(1500);
            Snap(this, Path.Combine(folder, $"{theme}-{n++}-network-diagnosis.png"));
            _networkPage.ShowMap();
            await Task.Delay(1200);
            Snap(this, Path.Combine(folder, $"{theme}-{n++}-network-bandwidth.png"));
            ShowPage(_discovery);

            WindowState = FormWindowState.Normal;
            Size = MinimumSize;
            await Task.Delay(800);
            Snap(this, Path.Combine(folder, $"{theme}-5-smallest.png"));
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(folder, $"{theme}-error.txt"), ex.ToString()); }
        finally { Close(); }
    }

    private static void Snap(Form f, string path)
    {
        f.TopMost = true;
        f.Activate();
        f.Refresh();
        Application.DoEvents();
        Thread.Sleep(300);
        var b = f.Bounds;
        using var bmp = new Bitmap(b.Width, b.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        f.TopMost = false;
    }

    private sealed class RowComparer(int column, Func<ListViewItem, int>? rank = null) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (ListViewItem)x!;
            var b = (ListViewItem)y!;
            if (column >= 0) return ByColumn(a, b, column);
            int r = rank != null ? rank(a).CompareTo(rank(b)) : 0;
            return r != 0 ? r : ByColumn(a, b, 0);
        }

        private static int ByColumn(ListViewItem a, ListViewItem b, int col)
        {
            if (col == 0 && IPAddress.TryParse(a.Text, out var ia) && IPAddress.TryParse(b.Text, out var ib))
                return Ipv4.ToUInt(ia).CompareTo(Ipv4.ToUInt(ib));
            return string.Compare(a.SubItems[col].Text, b.SubItems[col].Text, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>Device Manager: the scan screen and the device pages, hosted as a page.</summary>
internal sealed class DiscoveryHostPage : Page
{
    public override string Title => "Device Manager";
    public override string Subtitle => "Scan (F5), find and work on the devices of this network. Ctrl-click to pick several.";
    public override string Glyph => ""; // search
}
