namespace CameraFinder.App;

/// <summary>
/// Activity: what Camera Finder did and found in this session (the log), and every past scan with what it found.
/// </summary>
internal sealed class ActivityPage : Page
{
    private const string TabSession = "This session", TabScans = "Past scans";
    private readonly TabStrip _tabs = new() { Dock = DockStyle.Top };
    private readonly ScanHistoryView _history;
    private readonly Panel _session = new() { Dock = DockStyle.Fill };

    public override string Title => "Activity";
    public override string Subtitle => "What Camera Finder did and found, every past scan, and the service report.";
    public override string Glyph => ""; // history

    /// <param name="log">The session log (written to by the main window).</param>
    public ActivityPage(IShell shell, TextBox log)
    {
        _history = new ScanHistoryView(shell) { Visible = false };
        var copy = Ui.Btn("Copy");
        copy.Click += (_, _) => { if (log.TextLength > 0) Ui.Copy(log.Text); };
        var report = Ui.Btn("Service report…", primary: true);
        report.Click += (_, _) => shell.ShowReport(null);
        var folder = Ui.Btn("Open log folder");
        folder.Click += (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", AppServices.LogDir); } catch { } };
        log.Dock = DockStyle.Fill;
        _session.Controls.Add(Ui.Card(null, true,
            Ui.Text("Everything Camera Finder did and found since it started, newest at the bottom. A device's own lines are also at the bottom of its Health tab. " +
                    "The service report lists the devices, what needs attention and the changes made here.", secondary: true, maxWidth: 1000),
            Ui.Row(report, copy, folder), log));
        _session.Padding = new Padding(0, 10, 0, 0);
        _history.Padding = new Padding(0, 10, 0, 0);

        Controls.Add(_session);
        Controls.Add(_history);
        Controls.Add(_tabs);
        _tabs.Add(TabSession);
        _tabs.Add(TabScans);
        _tabs.Selected += name =>
        {
            _session.Visible = name == TabSession;
            _history.Visible = name == TabScans;
            if (name == TabScans) _history.Reload();
        };
        _tabs.Select(TabSession);
    }

    public override void Activated() { if (_tabs.Current == TabScans) _history.Reload(); }
}
