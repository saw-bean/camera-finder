using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Security audit: the open doors on the site's devices (Telnet, FTP, ONVIF without a login, no HTTPS, UPnP), by
/// severity, with why each matters and what to do. Passive: only what the scan and the health checks saw.
/// </summary>
internal sealed class SecurityPage : Page
{
    private readonly IShell _shell;
    private readonly DashboardPage.StatTile[] _tiles = Enumerable.Range(0, 5).Select(_ => new DashboardPage.StatTile()).ToArray();
    private readonly TabStrip _filter = new() { Segmented = true, Height = 40 };
    private readonly FluentListView _list = Ui.Table(("Severity", 10), ("Finding", 17), ("Affected device", 16), ("Why it matters", 27), ("Recommended action", 30));
    private AuditResult _result = new(Array.Empty<AuditFinding>(), 0, 0);
    private DateTime? _audited;
    private const string All = "All", Critical = "Critical", High = "High", Medium = "Medium", Informational = "Informational";

    public override string Title => "Security audit";
    public override string NavTitle => "Security Audit";
    public override string Glyph => "security";
    public override string Subtitle => _audited is { } t
        ? $"Audited {(t.Date == DateTime.Today ? "today" : t.ToString("yyyy-MM-dd"))} at {t:HH:mm} · {_result.DevicesAudited} devices · passive checks only"
        : "Run a scan first: the audit uses what the scan and the health checks saw.";

    /// <summary>The number of findings, for the sidebar's badge.</summary>
    public int FindingCount => _result.Findings.Count;
    public event Action? Changed;

    public SecurityPage(IShell shell)
    {
        _shell = shell;
        var export = Ui.Btn("Export findings");
        export.Click += (_, _) => Export();
        var rerun = Ui.Btn("Re-run audit", primary: true);
        rerun.Click += (_, _) => { _shell.RecheckAll(); Refresh(); };
        Buttons.AddRange(new Control[] { export, rerun });

        var banner = new Banner { Icon = "shield", Tone = Theme.Tone.Ok, Text = "Camera Finder only reads which services are open and how they are set up. It never guesses or tests passwords." };
        foreach (var f in new[] { All, Critical, High, Medium, Informational }) _filter.Add(f);
        _filter.DangerTab = null;
        _filter.Selected += _ => Fill();
        var sorted = new Label { Text = "Sorted by severity", AutoSize = true, Tag = "secondary", Margin = new Padding(0, 12, 0, 0) };

        _list.ChipColumn = 0;
        _list.Chip = item => item.Tag is AuditFinding f ? (SecurityAudit.SeverityText(f.Severity), ToneOf(f.Severity), false) : null;
        _list.StrongColumns = new HashSet<int> { 1 };
        _list.WrapColumns = new HashSet<int> { 1, 3, 4 };
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, 58) };
        _list.EmptyText = "No open doors seen. Telnet, FTP, ONVIF without a login, web pages without HTTPS and UPnP are checked.";
        _list.ShowItemToolTips = true;
        _list.DoubleClick += (_, _) =>
        {
            if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is AuditFinding f
                && _shell.ScannedDevices.FirstOrDefault(d => d.Ip.ToString() == f.Devices[0].Ip) is { } dev)
                _shell.Select(dev);
        };

        Layout.Stack(this, banner, Layout.Gap(16), Layout.Columns(104, _tiles), Layout.Gap(16), Layout.FilterRow(_filter, sorted), Layout.ListCard(_list));
        _list.Parent!.Dock = DockStyle.Fill;
        _list.Parent.BringToFront();
    }

    private static Theme.Tone ToneOf(AuditSeverity s) => s switch
    {
        AuditSeverity.Critical => Theme.Tone.Crit,
        AuditSeverity.High => Theme.Tone.Warn,
        AuditSeverity.Medium => Theme.Tone.Warn,
        _ => Theme.Tone.Info,
    };

    public override void Activated() => Refresh();

    /// <summary>Runs the audit again on what is known now (after a scan or a check).</summary>
    public void Refresh()
    {
        var inputs = new List<AuditInput>();
        foreach (var d in _shell.ScannedDevices.ToList())
        {
            lock (d)
                inputs.Add(new AuditInput(_shell.NameOf(d), d.Ip.ToString(), d.Category, d.OpenPorts.ToArray(), d.Sources, d.Onvif));
        }
        _result = SecurityAudit.Run(inputs);
        _audited = inputs.Count > 0 ? _shell.LastScan ?? DateTime.Now : null;
        int c = _result.Count(AuditSeverity.Critical), h = _result.Count(AuditSeverity.High), m = _result.Count(AuditSeverity.Medium), i = _result.Count(AuditSeverity.Informational);
        _tiles[0].Set("Critical", c.ToString(), null, "Fix before you leave site", null, numberTone: c > 0 ? Theme.Tone.Crit : null, border: c > 0 ? Theme.Tone.Crit : null);
        _tiles[1].Set("High", h.ToString(), null, "Fix this visit if possible", null, numberTone: h > 0 ? Theme.Tone.Warn : null);
        _tiles[2].Set("Medium", m.ToString(), null, "Plan to fix", null, numberTone: m > 0 ? Theme.Tone.Warn : null);
        _tiles[3].Set("Informational", i.ToString(), null, "Good to know", null, numberTone: i > 0 ? Theme.Tone.Info : null);
        string risk = inputs.Count == 0 ? "-" : _result.OverallRisk;
        var riskTone = risk switch { "High" => Theme.Tone.Crit, "Elevated" => Theme.Tone.Warn, "Moderate" => Theme.Tone.Warn, "Low" => Theme.Tone.Ok, _ => (Theme.Tone?)null };
        string asked = _result.DevicesAskedOverOnvif > 0 ? $"{_result.DevicesAskedOverOnvif} checked over ONVIF" : "Open a camera to check ONVIF";
        _tiles[4].Set("Overall risk", risk, null, asked, null, numberTone: riskTone);
        _filter.SetBadge(All, _result.Findings.Count.ToString());
        _filter.SetBadge(Critical, c > 0 ? c.ToString() : null);
        _filter.SetBadge(High, h > 0 ? h.ToString() : null);
        _filter.SetBadge(Medium, m > 0 ? m.ToString() : null);
        _filter.SetBadge(Informational, i > 0 ? i.ToString() : null);
        Fill();
        HeaderChanged();
        Changed?.Invoke();
    }

    private void Fill()
    {
        string f = _filter.Current ?? All;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var finding in _result.Findings)
        {
            if (f != All && f != (finding.Severity == AuditSeverity.Informational ? Informational : SecurityAudit.SeverityText(finding.Severity))) continue;
            var item = Ui.Item(finding, "", finding.Title, $"{finding.AffectedText}\n{finding.AffectedDetail}", finding.Why, finding.Action);
            item.ToolTipText = string.Join("\n", finding.Devices.Select(d => $"{d.Name}  {d.Ip}"));
            _list.Items.Add(item);
        }
        _list.EndUpdate();
    }

    private void Export()
    {
        if (_result.Findings.Count == 0) { _shell.Log("The audit found nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = $"security-audit-{DateTime.Now:yyyy-MM-dd}.csv" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, SecurityAudit.Csv(_result));
            _shell.Log($"Saved the security audit to {dlg.FileName}.");
        }
        catch (Exception ex) { _shell.Log("Could not save the audit: " + ex.Message); }
    }
}
