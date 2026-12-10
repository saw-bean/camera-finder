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
    public override string Glyph => ""; // settings

    public SettingsPage(IShell shell)
    {
        _shell = shell;
        _theme.Items.AddRange(new object[] { "system", "light", "dark" });
        var save = Ui.Btn("Save settings", primary: true);
        save.Click += (_, _) => Save();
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

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top };
        void Row(string label, params Control[] cs)
        {
            int r = grid.RowCount++;
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 8, 16, 4) }, 0, r);
            var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            foreach (var c in cs) { c.Margin = new Padding(0, 4, 10, 4); flow.Controls.Add(c); }
            grid.Controls.Add(flow, 1, r);
        }
        Row("Theme (after restart)", _theme);
        Row("Listen time (s)", _listen, _safe);
        Row("Candidate ranges", _ranges, Ui.Text("Joined and swept on every scan, even if nothing was heard there (/22 or smaller).", secondary: true, maxWidth: 360));
        Row("Ranges joined per scan", _maxRanges, _ping);
        Row("Port timeout (ms)", _timeout, new Label { Text = "Devices at once", AutoSize = true }, _detail, new Label { Text = "ARP at once", AutoSize = true }, _sweep);
        Row("Ports", _ports);
        Row("SNMP", _snmp, new Label { Text = "Community", AutoSize = true }, _community);
        Row("Logins", _reuse, Ui.Text("Off: a camera is only ever tried with the login saved for it. Logins are encrypted for your Windows user (DPAPI).", secondary: true, maxWidth: 420));
        Row("Browser", _browser);
        Row("Isolated mode", _consent);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(Ui.Card("Trusted device certificates", false,
            Ui.Text("Certificates you chose to trust in the built-in browser. Each is trusted only for that device address and only while the device keeps that exact certificate.", secondary: true, maxWidth: 900),
            Ui.Row(removeCert, clearHistory), _certs));
        _certs.Height = 160;
        _certs.Dock = DockStyle.Top;
        var help = Ui.Btn("Tips for the site (F1)");
        help.Click += (_, _) => { if (FindForm() is { } f) TipsWindow.ShowFor(f); };
        scroll.Controls.Add(Ui.Card("Help, service and logs", false, _service, Ui.Row(help, logs)));
        scroll.Controls.Add(Ui.Card("Scanning and security", false, grid, Ui.Row(save)));
        Controls.Add(scroll);
    }

    public override void Activated()
    {
        var s = _shell.Services.Settings;
        _theme.SelectedItem = s.Theme;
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
        _reuse.Checked = s.ReuseSiteLogin;
        _browser.Checked = s.UseIntegratedBrowser;
        _consent.Checked = s.IsolationConsent;
        var svc = _shell.Services;
        _service.Text = $"Network: {svc.Mode switch { NetworkMode.Service => "Camera Finder network service connected", NetworkMode.InProcess => "running as administrator (service not installed)", _ => "not available" }}. " +
                        $"Service log: {ServiceHost.LogDir}. App log: {AppServices.LogDir}. Saved devices: {DeviceStore.DefaultPath}.";
        LoadCerts();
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
            Theme = (string?)_theme.SelectedItem ?? "system",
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
