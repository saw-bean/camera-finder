using CameraFinder.Core.Data;
using CameraFinder.Core.Health;
using CameraFinder.Core.Service;

namespace CameraFinder.App;

/// <summary>Scan, identification, browser and security settings; trusted certificates; logs.</summary>
internal sealed class SettingsPage : Page
{
    private readonly IShell _shell;
    private readonly ComboBox _theme = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly NumericUpDown _listen = new() { Minimum = 1, Maximum = 600, Width = 80 };
    private readonly CheckBox _safe = new() { Text = "Start in safe mode", AutoSize = true };
    private readonly TextBox _ranges = new() { Multiline = true, Height = 60, Width = 360, ScrollBars = ScrollBars.Vertical, PlaceholderText = "One per line, e.g. 192.168.0.0/24" };
    private readonly NumericUpDown _maxRanges = new() { Minimum = 0, Maximum = 32, Width = 80 };
    private readonly CheckBox _ping = new() { Text = "Ping addresses that did not answer ARP", AutoSize = true };
    private readonly NumericUpDown _timeout = new() { Minimum = 100, Maximum = 10000, Increment = 100, Width = 80 };
    private readonly NumericUpDown _detail = new() { Minimum = 1, Maximum = 64, Width = 80 };
    private readonly NumericUpDown _sweep = new() { Minimum = 1, Maximum = 256, Width = 80 };
    private readonly TextBox _ports = new() { Width = 360, PlaceholderText = "Extra ports to check, e.g. 37777 34567" };
    private readonly CheckBox _snmp = new() { Text = "Ask devices over SNMP (read only)", AutoSize = true };
    private readonly TextBox _community = new() { Width = 180, UseSystemPasswordChar = true, PlaceholderText = "public" };
    private readonly CheckBox _reuse = new() { Text = "Also try the last working camera login on other cameras", AutoSize = true };
    private readonly CheckBox _browser = new() { Text = "Open device pages in the built-in browser", AutoSize = true };
    private readonly CheckBox _consent = new() { Text = "Start isolated mode without asking", AutoSize = true };
    private readonly FluentListView _certs = Ui.Table(("Device", 30), ("Certificate SHA-256", 50), ("Trusted on", 20));
    private readonly Label _service = Ui.Text("", secondary: true, maxWidth: 900);

    public override string Title => "Settings";
    public override string Subtitle => "How Camera Finder scans, logs in and looks. Nothing here touches customer devices.";
    private readonly FluentListView _logins = Ui.Table(("Saved for", 45), ("User", 20), ("Kind", 35));
    private readonly TextBox _technician = new() { Width = 260, PlaceholderText = "Your name, for service reports" };
    private readonly TextBox _company = new() { Width = 260, PlaceholderText = "Company name" };
    private readonly TextBox _companyDetails = new() { Width = 360, PlaceholderText = "Address · phone · licence number" };
    private readonly PictureBox _logo = new() { Size = new Size(120, 48), SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
    private string? _logoPath;
    private readonly RadioButton _dark = new() { Text = "Dark (default)", AutoSize = true }, _light = new() { Text = "Light", AutoSize = true },
        _system = new() { Text = "Match Windows", AutoSize = true };
    public override string Glyph => "settings";

    public SettingsPage(IShell shell)
    {
        _shell = shell;
        _theme.Items.AddRange(new object[] { "system", "light", "dark" });
        var save = Ui.Btn("Save settings", primary: true);
        save.Click += (_, _) => Save();
        Buttons.Add(save);
        var removeCert = Ui.Btn("Remove trust");
        removeCert.Click += (_, _) =>
        {
            if (_certs.SelectedItems.Count == 1 && _certs.SelectedItems[0].Tag is ValueTuple<string, string, DateTime> c)
            { _shell.Services.Store.RemoveCertificate(c.Item1, c.Item2); LoadCerts(); }
        };
        var clearHistory = Ui.Btn("Clear browser history");
        clearHistory.Click += (_, _) => { _shell.Services.Store.ClearVisits(); _shell.Log("Browser history cleared."); };
        var logs = Ui.Btn("Open log folder");
        logs.Click += (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", AppServices.LogDir); } catch { } };

        TableLayoutPanel Grid()
        {
            var g = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return g;
        }
        void Row(TableLayoutPanel grid, string label, params Control[] cs)
        {
            int r = grid.RowCount++;
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 9, 16, 4) }, 0, r);
            var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            foreach (var c in cs) { c.Margin = new Padding(0, 4, 10, 4); flow.Controls.Add(c); }
            grid.Controls.Add(flow, 1, r);
        }

        // Left column: scanning, logins, saved logins, certificates.
        var scanning = Grid();
        Row(scanning, "Safe Mode", _safe);
        Row(scanning, "Listen time (s)", _listen);
        Row(scanning, "Extra ranges", _ranges, Ui.Text("Joined and swept on every scan, even if nothing was heard there (/22 or smaller).", secondary: true, maxWidth: 360));
        Row(scanning, "Ranges per scan", _maxRanges, _ping);
        Row(scanning, "Probe timeout (ms)", _timeout, new Label { Text = "Devices at once", AutoSize = true }, _detail, new Label { Text = "ARP at once", AutoSize = true }, _sweep);
        Row(scanning, "Extra ports", _ports);
        Row(scanning, "SNMP", _snmp, new Label { Text = "Community", AutoSize = true }, _community);
        var access = Grid();
        Row(access, "Logins", _reuse, Ui.Text("Off: a camera is only ever tried with the login saved for it. Passwords are never guessed.", secondary: true, maxWidth: 420));
        Row(access, "Browser", _browser);
        Row(access, "Isolated mode", _consent);

        _certs.Height = 150;
        _certs.Dock = DockStyle.Top;
        var forget = Ui.Btn("Forget");
        forget.Click += (_, _) =>
        {
            var keys = _logins.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as string).OfType<string>().ToList();
            if (keys.Count == 0) return;
            foreach (var k in keys) _shell.Services.Logins.Forget(k);
            _shell.Log($"Forgot {keys.Count} saved login(s).");
            LoadLogins();
        };
        var show = Ui.Btn("Show password…");
        show.Click += async (_, _) =>
        {
            if (_logins.SelectedItems.Count != 1 || _logins.SelectedItems[0].Tag is not string key) { _shell.Log("Pick one saved login first."); return; }
            if (!await VaultGate.UnlockAsync(this, "Show a saved password in Camera Finder")) return;
            var c = _shell.Services.Logins.Get(key);
            if (c == null) return;
            if (MessageBox.Show(this, $"User: {c.User}\nPassword: {c.Password}\n\nCopy the password?", "Saved login", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Ui.Copy(c.Password);
        };
        var forgetAll = Ui.Btn("Forget all");
        forgetAll.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Forget every saved login and SNMP community?\n\nCameras will ask for their login again (Log in on the device's page).",
                    "Saved logins", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            _shell.Services.Logins.ForgetAll();
            _shell.Log("Forgot every saved login.");
            LoadLogins();
        };
        _logins.Height = 190;
        _logins.Dock = DockStyle.Top;
        _logins.EmptyText = "No saved logins. A login is saved when a device accepts it (Log in on the device's page), or for a site (Customer sites → Edit).";

        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 0, 8, 0) };
        // Right column: appearance, reports, shortcuts, about.
        var appearance = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        foreach (var rb in new[] { _dark, _light, _system }) { rb.Margin = new Padding(0, 4, 24, 4); appearance.Controls.Add(rb); }
        var chooseLogo = Ui.Btn("Choose logo…");
        chooseLogo.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg", Title = "Your company's logo, for service reports" };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            if (new FileInfo(dlg.FileName).Length > 1_000_000) { MessageBox.Show(this, "Pick a logo under 1 MB.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            _logoPath = dlg.FileName;
            ShowLogo();
        };
        var clearLogo = Ui.Btn("Remove");
        clearLogo.Click += (_, _) => { _logoPath = null; ShowLogo(); };
        var reports = Grid();
        Row(reports, "Technician", _technician);
        Row(reports, "Company", _company);
        Row(reports, "Details", _companyDetails);
        Row(reports, "Logo", _logo, chooseLogo, clearLogo);
        var shortcuts = Grid();
        foreach (var (what, key) in new[] { ("Scan network", "F5"), ("Search", "Ctrl+F"), ("Tips", "F1"), ("Back to the list", "Esc / Backspace"), ("Tick a device", "Space"), ("Tick all shown", "Ctrl+A") })
            Row(shortcuts, what, new Label { Text = key, AutoSize = true, Font = Theme.Mono, Tag = "secondary" });
        var help = Ui.Btn("Tips for the site (F1)");
        help.Click += (_, _) => { if (FindForm() is { } f) TipsWindow.ShowFor(f); };
        var version = new Label { Text = $"Camera Finder {UpdateChecker.CurrentVersion.ToString(3)}", AutoSize = true, Font = Theme.BodyStrong };

        var right = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 520, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8, 0, 0, 0) };
        var cards = new (FlowLayoutPanel Column, Control Card)[]
        {
            (left, Ui.Card("Scanning", false, scanning)),
            (left, Ui.Card("Logins and access", false, access)),
            (left, Ui.Card("Saved logins", false,
                Ui.Text("Encrypted for your Windows user only (DPAPI). A password is only shown after Windows Hello or your PIN, and never goes in exports or reports.", secondary: true, maxWidth: 640),
                Ui.Row(show, forget, forgetAll), _logins)),
            (left, Ui.Card("Trusted device certificates", false,
                Ui.Text("Certificates you chose to trust in the built-in browser, each only for that device address and that exact certificate.", secondary: true, maxWidth: 640),
                Ui.Row(removeCert, clearHistory), _certs)),
            (right, Ui.Card("Appearance", false, appearance, Ui.Text("The theme changes after a restart.", secondary: true))),
            (right, Ui.Card("Service reports", false, reports)),
            (right, Ui.Card("Keyboard shortcuts", false, shortcuts)),
            (right, Ui.Card("About", false, version, _service, Ui.Row(help, logs))),
        };
        foreach (var (column, card) in cards)
        {
            card.Dock = DockStyle.None;
            card.Margin = new Padding(0, 0, 0, 14);
            column.Controls.Add(card);
        }
        void Fit(FlowLayoutPanel column)
        {
            int w = column.ClientSize.Width - column.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            foreach (Control c in column.Controls) c.MinimumSize = c.MaximumSize = new Size(Math.Max(300, w), 0);
        }
        left.Resize += (_, _) => Fit(left);
        right.Resize += (_, _) => Fit(right);
        Controls.Add(left);
        Controls.Add(right);
    }

    private void ShowLogo()
    {
        var old = _logo.Image;
        try { _logo.Image = _logoPath != null && File.Exists(_logoPath) ? Image.FromStream(new MemoryStream(File.ReadAllBytes(_logoPath))) : null; }
        catch (Exception) { _logo.Image = null; }
        old?.Dispose();
    }

    public override void Activated()
    {
        var s = _shell.Services.Settings;
        _theme.SelectedItem = s.Theme;
        (s.Theme switch { "light" => _light, "system" => _system, _ => _dark }).Checked = true;
        _company.Text = s.CompanyName ?? "";
        _companyDetails.Text = s.CompanyDetails ?? "";
        _logoPath = s.CompanyLogo;
        ShowLogo();
        _listen.Value = Math.Clamp(s.ListenSeconds, 1, 600);
        _safe.Checked = s.SafeModeByDefault;
        _ranges.Text = string.Join(Environment.NewLine, s.CandidateRanges);
        _maxRanges.Value = Math.Clamp(s.MaxExtraRanges, 0, 32);
        _ping.Checked = s.PingSweep;
        _timeout.Value = Math.Clamp(s.PortTimeoutMs, 100, 10000);
        _detail.Value = Math.Clamp(s.DetailConcurrency, 1, 64);
        _sweep.Value = Math.Clamp(s.SweepConcurrency, 1, 256);
        _ports.Text = string.Join(" ", s.ExtraPorts);
        _snmp.Checked = s.SnmpEnabled;
        _community.Text = _shell.Services.Logins.Get("snmp:community")?.Password ?? "";
        _technician.Text = s.Technician ?? "";
        LoadLogins();
        _reuse.Checked = s.ReuseSiteLogin;
        _browser.Checked = s.UseIntegratedBrowser;
        _consent.Checked = s.IsolationConsent;
        var svc = _shell.Services;
        _service.Text = $"Network: {svc.Mode switch { NetworkMode.Service => "Camera Finder network service connected", NetworkMode.InProcess => "running as administrator (service not installed)", _ => "not available" }}. " +
                        $"Service log: {ServiceHost.LogDir}. App log: {AppServices.LogDir}. Saved devices: {DeviceStore.DefaultPath}.";
        LoadCerts();
    }

    /// <summary>The saved logins: what each is for (device by name, site, SNMP) and its user name. Never the password.</summary>
    private void LoadLogins()
    {
        var logins = _shell.Services.Logins;
        Dictionary<string, string> devices = new(), sites = new();
        try
        {
            foreach (var p in _shell.Services.Store.Devices(savedOnly: false))
                devices[CredentialStore.KeyFor(p.Mac, p.Ip)] = p.FriendlyName is { Length: > 0 } n ? $"{n} ({p.Ip})" : $"{p.DisplayName} ({p.Ip})";
            foreach (var site in _shell.Services.Store.Sites()) { sites[CredentialStore.SiteLoginKey(site.Id)] = site.Name; sites[CredentialStore.SiteSnmpKey(site.Id)] = site.Name; }
        }
        catch (Exception) { }
        _logins.BeginUpdate();
        _logins.Items.Clear();
        foreach (var key in logins.Keys())
        {
            var c = logins.Get(key);
            string device = key.Split('#')[0];
            string service = key.Contains('#') ? key[(key.IndexOf('#') + 1)..] : "";
            string what, kind;
            if (key == "snmp:community") { what = "Every site"; kind = "SNMP read community"; }
            else if (key.StartsWith("site:", StringComparison.Ordinal))
            {
                what = sites.GetValueOrDefault(key, "A deleted site");
                kind = key.EndsWith(":snmp", StringComparison.Ordinal) ? "Site's SNMP community" : "Site login";
            }
            else
            {
                what = devices.GetValueOrDefault(device, device.StartsWith("mac:", StringComparison.Ordinal) ? "MAC " + device[4..] : device[3..]);
                kind = service.Length > 0 ? $"Device login ({service})" : "Device login";
            }
            bool snmp = key.EndsWith(":snmp", StringComparison.Ordinal) || key == "snmp:community";
            _logins.Items.Add(Ui.Item(key, what, snmp ? "" : c?.User ?? "(unreadable)", kind));
        }
        _logins.EndUpdate();
    }

    private void LoadCerts()
    {
        _certs.Items.Clear();
        foreach (var c in _shell.Services.Store.TrustedCertificates())
            _certs.Items.Add(Ui.Item(c, c.Host, c.Thumbprint, c.Added.ToString("yyyy-MM-dd HH:mm")));
    }

    private void Save()
    {
        var ports = new List<int>();
        foreach (var p in _ports.Text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(p, out int n)) { MessageBox.Show(this, $"\"{p}\" is not a port number.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            ports.Add(n);
        }
        var s = _shell.Services.Settings with
        {
            Theme = _light.Checked ? "light" : _system.Checked ? "system" : "dark",
            CompanyName = string.IsNullOrWhiteSpace(_company.Text) ? null : _company.Text.Trim(),
            CompanyDetails = string.IsNullOrWhiteSpace(_companyDetails.Text) ? null : _companyDetails.Text.Trim(),
            CompanyLogo = _logoPath,
            Technician = string.IsNullOrWhiteSpace(_technician.Text) ? null : _technician.Text.Trim(),
            ListenSeconds = (int)_listen.Value,
            SafeModeByDefault = _safe.Checked,
            CandidateRanges = _ranges.Text.Split(new[] { '\r', '\n', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Distinct().ToList(),
            MaxExtraRanges = (int)_maxRanges.Value,
            PingSweep = _ping.Checked,
            PortTimeoutMs = (int)_timeout.Value,
            DetailConcurrency = (int)_detail.Value,
            SweepConcurrency = (int)_sweep.Value,
            ExtraPorts = ports.Distinct().ToList(),
            SnmpEnabled = _snmp.Checked,
            ReuseSiteLogin = _reuse.Checked,
            UseIntegratedBrowser = _browser.Checked,
            IsolationConsent = _consent.Checked,
        };
        var problems = s.Validate();
        if (problems.Count > 0) { MessageBox.Show(this, string.Join("\n", problems), Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        _shell.Services.SaveSettings(s);
        if (_community.Text.Length > 0) _shell.Services.Logins.Save("snmp:community", new Credentials("snmp", _community.Text));
        else _shell.Services.Logins.Forget("snmp:community");
        _shell.Log("Settings saved.");
    }
}
