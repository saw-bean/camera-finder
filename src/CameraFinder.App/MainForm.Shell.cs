using CameraFinder.Core.Data;
using CameraFinder.Core.Dhcp;
using CameraFinder.Core.Diagnostics;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;
using Finding = CameraFinder.Core.Diagnostics.Finding;

namespace CameraFinder.App;

/// <summary>
/// The window's frame from the design: the top bar (site, adapter, search, Scan, problems, technician), the page
/// header with its buttons, the Dashboard's figures and the status chips in the device list.
/// </summary>
internal sealed partial class MainForm
{
    private DateTime? _scanStarted;
    private bool _auditDirty;
    private readonly System.Windows.Forms.Timer _auditTimer = new() { Interval = 3000 };
    private TimeSpan? _scanTook;
    private IReadOnlyList<Finding> _netFindings = Array.Empty<Finding>();

    // ------------------------------------------------------------------ page header

    private readonly Label _pageTitle = new() { AutoSize = true, Margin = Padding.Empty };
    private readonly Label _pageSub = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(1, 4, 0, 0) };

    /// <summary>The title over every page, one line on what it is for, and the page's own buttons on the right.</summary>
    private void UpdateHeader()
    {
        if (_nav.Current is not { } page) return;
        string title = page.HeaderTitle, sub = page.Subtitle;
        if (page == _discovery)
        {
            string f = _filters.Current ?? FilterAll;
            title = f switch { FilterAll => "Devices", FilterProblems => "Problems", _ => f };
            int shown = _list.Items.Count, all = _rows.Count;
            string where = _scanAdapter is { Addresses.Count: > 0 } sa ? $" on {sa.Subnets.First()}" : "";
            sub = all == 0 ? "Nothing found yet. Press Scan network (F5)." :
                (f == FilterAll ? $"{all} device{(all == 1 ? "" : "s")}{where}" : $"{shown} of {all} devices{where}") + " · problems are sorted to the top";
            if (_site != null) sub = _site.Name + " · " + sub;
        }
        _pageTitle.Text = title;
        _pageSub.Text = sub;
        _pageSub.Visible = sub.Length > 0;
        var buttons = page.Buttons;
        if (!_headerButtons.Controls.Cast<Control>().SequenceEqual(buttons))
        {
            _headerButtons.SuspendLayout();
            _headerButtons.Controls.Clear();
            foreach (var b in buttons) { b.Margin = new Padding(8, 0, 0, 0); _headerButtons.Controls.Add(b); }
            _headerButtons.ResumeLayout();
        }
        // A device's own page has Back and its name: the header would only repeat them.
        _pageHeader.Visible = !(page == _discovery && DeviceViewShown);
    }

    // ------------------------------------------------------------------ top bar

    private void WireTopBar()
    {
        _topBar.Scan.Click += async (_, _) =>
        {
            if (_stop.Enabled) { _cts?.Cancel(); return; }
            if (!_scan.Enabled) return;
            _scanUi = ScanAsync();
            await _scanUi;
        };
        _topBar.SiteClicked += c => ShowSiteMenu(c, new Point(0, c.Height));
        _topBar.AdapterClicked += ShowScanOptions;
        _topBar.SafeClicked += ShowScanOptions;
        _topBar.BellClicked += () =>
        {
            _nav.Select("problems");
        };
        _topBar.AvatarClicked += c =>
        {
            var m = new ContextMenuStrip();
            string who = string.IsNullOrWhiteSpace(_svc.Settings.Technician) ? "Technician not set" : _svc.Settings.Technician!;
            m.Items.Add(new ToolStripMenuItem(who) { Enabled = false });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Settings", null, (_, _) => _nav.Select("settings"));
            m.Items.Add("Activity", null, (_, _) => _nav.Select("activity"));
            m.Items.Add("Tips (F1)", null, (_, _) => TipsWindow.ShowFor(this));
            m.Show(c, new Point(c.Width - m.PreferredSize.Width, c.Height));
        };
        // The top bar's search is the list's search: typing shows the devices that match.
        var box = _topBar.SearchText;
        box.TextChanged += (_, _) =>
        {
            if (box.Text.Length > 0 && (_nav.Current != _discovery || DeviceViewShown))
            {
                if (_nav.Current != _discovery) _nav.Select("devices");
                ShowList();
                box.Focus();
                box.SelectionStart = box.Text.Length;
            }
            if (_search.Text != box.Text) _search.Text = box.Text;
        };
        _search.TextChanged += (_, _) => { if (box.Text != _search.Text) box.Text = _search.Text; };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; box.Text = ""; _list.Focus(); }
            if (e.KeyCode is Keys.Down or Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (_nav.Current != _discovery) _nav.Select("devices");
                ShowList();
                if (_list.Items.Count > 0) { _list.Focus(); if (_list.SelectedItems.Count == 0) _list.Items[0].Selected = true; }
            }
        };
        _topBar.SetInitials(Initials(_svc.Settings.Technician));
    }

    private static string Initials(string? name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant(),
        };
    }

    /// <summary>The top bar's adapter, address, Safe Mode and Demo, as they are now.</summary>
    private void ShowTopBarState()
    {
        bool demo = _demo.Checked && DemoAvailable;
        var adapter = _adapters.SelectedItem as Adapter;
        _topBar.SetAdapter(demo ? "Demo site" : adapter?.Name ?? "No adapter", demo || adapter != null, wifi: !demo && adapter is { IsWired: false });
        (System.Net.IPAddress Address, int Prefix)? ip = null;
        if (!demo && adapter != null)
            foreach (var entry in adapter.Addresses)
                if (!Ipv4.IsLinkLocal(entry.Address)) { ip = entry; break; }
        _topBar.SetAddress(ip is { } own ? $"{own.Address}/{own.Prefix}" : null);
        _topBar.SetSafeMode(_safeMode.Checked);
        _topBar.SetDemo(demo);
        _nav.AdapterText = demo ? "Demo site" : adapter != null ? $"{adapter.Name}{(ip is { } mine ? " · " + mine.Address : "")}" : "No adapter";
        _nav.Invalidate();
        _topBar.SetInitials(Initials(_svc.Settings.Technician));
    }

    /// <summary>The site button: the saved sites (most recently visited first), none, and the Sites page.</summary>
    private void ShowSiteMenu(Control at, Point where)
    {
        var m = new ContextMenuStrip();
        List<Site> sites;
        try { sites = _svc.Store.Sites().OrderByDescending(x => x.LastVisit ?? DateTime.MinValue).Take(12).ToList(); }
        catch (Exception) { sites = new(); }
        foreach (var site in sites)
        {
            var s = site;
            m.Items.Add(new ToolStripMenuItem(s.Name, null, (_, _) => SetSite(s)) { Checked = _site?.Id == s.Id });
        }
        if (sites.Count > 0) m.Items.Add(new ToolStripSeparator());
        m.Items.Add(new ToolStripMenuItem("No site", null, (_, _) => SetSite(null)) { Enabled = _site != null });
        m.Items.Add("Manage sites…", null, (_, _) => _nav.Select("sites"));
        m.Show(at, where);
    }

    // ------------------------------------------------------------------ the list's status chip

    /// <summary>A row's status as a chip of a few words; the full sentence stays in the tooltip.</summary>
    private (string Text, Theme.Tone Tone, bool Dot)? ChipFor(ListViewItem item)
    {
        switch (item.Tag)
        {
            case DhcpClient c:
                return c.LeasedIp != null ? ("Got an address", Theme.Tone.Info, true) : ("No IP address", Theme.Tone.Warn, true);
            case Device d:
                if (d.ConflictingMacs.Count > 0) return ("IP conflict", Theme.Tone.Crit, true);
                if (d.UnreachableReason != null) return ("Not reachable", Theme.Tone.Unk, true);
                if (_plain.TryGetValue(d, out var s))
                {
                    var tone = DashboardPage.ToneOf(s.Level);
                    string text = s.Level == StatusLevel.Good ? "Online" : ChipText(s.Headline);
                    return (text, tone, true);
                }
                return (_stop.Enabled ? "Found" : "Checking", Theme.Tone.Info, true);
            default:
                return null;
        }
    }

    /// <summary>"The camera's clock is 3 hours behind." → "Clock is 3 hours behind" (short enough for a chip).</summary>
    private static string ChipText(string headline)
    {
        string t = headline.Trim().TrimEnd('.', '…');
        foreach (var lead in new[] { "The camera's ", "The device's ", "The recorder's ", "This camera ", "This device ", "The camera ", "The device ", "It " })
            if (t.StartsWith(lead, StringComparison.Ordinal)) { t = t[lead.Length..]; break; }
        if (t.Length > 0) t = char.ToUpperInvariant(t[0]) + t[1..];
        return t.Length > 34 ? t[..33].TrimEnd() + "…" : t;
    }

    // ------------------------------------------------------------------ for the pages

    public string NameOf(Device d)
    {
        string? saved = _profiles.GetValueOrDefault(ProfileKey(d))?.FriendlyName;
        if (saved is { Length: > 0 }) return saved;
        lock (d) return string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description;
    }

    public void RecheckAll()
    {
        if (_engine == null) { AppendLog("Run a scan first."); return; }
        _sweeper?.Check(_engine.Devices);
        AppendLog("Checking every device again.");
    }

    public void ShowDevicesToTick()
    {
        _nav.Select("devices");
        ShowList();
        if (_ticked.Count == 0) AppendLog("Tick devices (their box, or Ctrl-click), then go back to Bulk operations.");
    }

    public void ShowSettings() => _nav.Select("settings");

    public void FilterDevices(string text)
    {
        _nav.Select("devices");
        _filters.Select(FilterAll);
        ShowList();
        _topBar.SearchText.Text = text;
    }

    // IBulkHost

    (IReadOnlyList<Device> Devices, bool Ticked) IBulkHost.BulkSelection()
    {
        var ticked = TickedDevices();
        return ticked.Count > 0 ? (ticked, true) : (_engine?.Devices.ToList() ?? new List<Device>(), false);
    }

    (Credentials? Login, System.Net.IPAddress? Source, int Port)? IBulkHost.OnvifTarget(Device d)
    {
        if (_engine == null || _panel.Tools is not { } tools) return null;
        int port;
        lock (d) port = HealthCheck.OnvifPort(d.OpenPorts.ToList());
        return (DevicePanel.PickLogin(d, tools, LoginService.Onvif), tools.SourceFor(d.Ip), port);
    }

    void IBulkHost.LoginChanged(Device d, Credentials login)
    {
        if (_panel.Tools is { } tools) DevicePanel.SaveChangedLogin(d, tools, login);
    }

    Task IBulkHost.SequentialAddressesAsync(IReadOnlyList<Device> devices) => BatchCamerasAsync(clocks: false, devices);

    void IBulkHost.NameDevices(IReadOnlyList<Device> devices) =>
        NameCamerasDialog.Show(this, devices, d => _profiles.GetValueOrDefault(ProfileKey(d)), SaveProfileQuietly);

    // ------------------------------------------------------------------ Dashboard

    private void WireDashboard()
    {
        _dashboard.ScanRequested += async () =>
        {
            if (!_scan.Enabled) return;
            _scanUi = ScanAsync();
            await _scanUi;
        };
        _dashboard.AddByIpRequested += async () => await AddByIpAsync();
        _dashboard.SafeModeChanged += on => { if (_safeMode.Enabled) _safeMode.Checked = on; else _dashboard.Reload(); };
        _dashboard.DemoChanged += on => { if (_demo.Enabled && DemoAvailable) _demo.Checked = on; else _dashboard.Reload(); };
        _dashboard.DeviceClicked += d => { _nav.Select("devices"); ShowDeviceView(d); };
        _dashboard.ReportRequested += () => ShowReport(null);
        _dashboard.Navigate += target =>
        {
            switch (target)
            {
                case "Cameras": _nav.Select("cameras"); break;
                case "Recorders": _nav.Select("recorders"); break;
                case "Problems": _nav.Select("problems"); break;
                case "Network": _nav.Select("network"); _networkPage.ShowDiagnosis(); break;
                case "Unknown": _nav.Select("devices"); _filters.Select(FilterUnknown); break;
                case "Security": _nav.Select("security"); break;
                default: _nav.Select("devices"); _filters.Select(FilterAll); break;
            }
        };
        _safeMode.CheckedChanged += (_, _) => _dashboard.Reload();
        _demo.CheckedChanged += (_, _) => _dashboard.Reload();
    }

    /// <summary>What the Dashboard shows, from the last scan and the checks so far (nothing made up).</summary>
    private DashboardData DashboardInput()
    {
        var devices = _engine?.Devices.ToList() ?? new List<Device>();
        var rows = new List<DashDevice>();
        int secAttention = 0, secInfo = 0;
        foreach (var d in devices)
        {
            string name, type;
            string? maker;
            int[] ports;
            DiscoverySource sources;
            OnvifReport? onvif;
            lock (d)
            {
                name = _profiles.GetValueOrDefault(ProfileKey(d))?.FriendlyName is { Length: > 0 } fn ? fn
                    : string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : d.Description;
                type = d.CategoryText;
                maker = d.Vendor;
                ports = d.OpenPorts.ToArray();
                sources = d.Sources;
                onvif = d.Onvif;
            }
            rows.Add(new DashDevice(d, name, type, maker, _plain.GetValueOrDefault(d), d.UnreachableReason == null));
            // What the scan itself saw (open ports, how it answered). The device page checks more once it is opened.
            foreach (var f in SecurityCheck.Run(ports, sources, onvif))
                if (f.Level == StatusLevel.Attention) secAttention++; else secInfo++;
        }
        var subnet = _scanAdapter is { Addresses.Count: > 0 } sa ? sa.Subnets.First().ToString() : null;
        return new DashboardData
        {
            SiteName = _site?.Name ?? "This network",
            Subnet = subnet,
            LastScan = LastScan,
            ScanTook = _scanTook,
            Scanning = _stop.Enabled,
            ScanPercent = _progress.Value,
            ScanPhase = _stop.Enabled ? _status.Text : null,
            Devices = rows,
            TotalNote = TotalNote(devices),
            NetworkFindings = _netFindings,
            SecurityAttention = secAttention,
            SecurityInfo = secInfo,
            SafeMode = _safeMode.Checked,
            Demo = _demo.Checked && DemoAvailable,
            DemoAvailable = DemoAvailable,
        };
    }

    /// <summary>Under "Total devices": how many are not saved for the current site yet (by MAC), when there is a site.</summary>
    private string? TotalNote(List<Device> devices)
    {
        if (devices.Count == 0) return null;
        if (_site == null) return $"{devices.Count(d => d.Category != DeviceCategory.Unknown)} identified";
        try
        {
            var saved = _svc.Store.SiteDevices(_site.Id).Select(p => p.Mac).Where(m => m != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int fresh = devices.Count(d => d.Mac != null && !saved.Contains(d.Mac));
            return fresh == 0 ? "All saved for this site" : $"{fresh} not saved for this site";
        }
        catch (Exception) { return null; }
    }

    /// <summary>After a scan: the network checks the Dashboard's health card lists (DHCP, gateway, conflicts).</summary>
    private void RefreshNetworkFindings()
    {
        var adapterId = ChosenAdapter?.Id;
        var devices = ScannedDevices.ToList();
        var added = _svc.NetworkStatus.Addresses.Select(a => a.Ip).ToList();
        bool demo = _demo.Checked && DemoAvailable;
        _ = Task.Run<IReadOnlyList<Finding>>(() =>
        {
            try
            {
                if (demo) return Array.Empty<Finding>();
                return NetworkDiagnostics.Analyze(NetworkDiagnostics.Collect(adapterId, devices, null, added));
            }
            catch (Exception) { return Array.Empty<Finding>(); }
        }).ContinueWith(t =>
        {
            if (IsDisposed) return;
            try { BeginInvoke(() => { _netFindings = t.Result; _dashboard.Reload(); }); } catch (InvalidOperationException) { }
        });
    }
}
