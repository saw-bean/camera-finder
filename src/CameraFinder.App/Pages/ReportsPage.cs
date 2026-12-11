using System.Diagnostics;
using CameraFinder.Core.Export;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CameraFinder.App;

/// <summary>
/// Service reports: the report's details and sections on the left, the report itself on the right as the customer
/// will see it (rendered by Edge WebView2). Print, save as a web page, or export a PDF.
/// </summary>
internal sealed class ReportsPage : Page
{
    private static readonly string PreviewFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraFinder", "report-preview");

    private readonly IShell _shell;
    private readonly Func<ReportInput> _input;
    private readonly ComboBox _template = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly TextBox _technician = new() { Dock = DockStyle.Top };
    private readonly TextBox _preparedFor = new() { Dock = DockStyle.Top, PlaceholderText = "Who the report is for" };
    private readonly TextBox _notes = new() { Dock = DockStyle.Top, Multiline = true, Height = 90, ScrollBars = ScrollBars.Vertical, PlaceholderText = "Summary: what was done, what is left" };
    private readonly CheckBox _summary = Box("Summary"), _health = Box("Health-check results"), _security = Box("Security findings"),
        _network = Box("Network problems"), _changes = Box("Changes performed"), _recs = Box("Outstanding recommendations"),
        _inventory = Box("Full device inventory appendix", false), _signoff = Box("Customer sign-off");
    private readonly WebView2? _view;
    private readonly Label _noPreview = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "secondary", Visible = false,
        Text = "The preview needs the Microsoft Edge WebView2 runtime.\nSave the report and open it in your browser instead." };
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 400 };
    private bool _ready;
    private string _html = "";

    public override string Title => "Service report";
    public override string NavTitle => "Service Reports";
    public override string Glyph => "reports";
    public override string Subtitle
    {
        get
        {
            var r = Build();
            return $"{ServiceReport.Number(r)} · {r.SiteName} · {r.Devices.Count} devices";
        }
    }

    private static CheckBox Box(string text, bool on = true) => new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };

    public ReportsPage(IShell shell, Func<ReportInput> input)
    {
        _shell = shell;
        _input = input;
        var preview = Ui.Btn("Open in browser");
        preview.Click += (_, _) => OpenInBrowser();
        var print = Ui.Btn("Print");
        print.Click += (_, _) => { if (_ready && _view?.CoreWebView2 != null) _view.CoreWebView2.ShowPrintUI(); else OpenInBrowser(); };
        var save = Ui.Btn("Save report");
        save.Click += (_, _) => SaveHtml();
        var pdf = Ui.Btn("Export PDF", primary: true);
        pdf.Click += async (_, _) => await ExportPdfAsync();
        Buttons.AddRange(new Control[] { preview, print, save, pdf });

        foreach (var t in new[] { "Service report", "Installation report", "Security audit report" }) _template.Items.Add(t);
        _template.SelectedIndex = 0;
        _technician.Text = shell.Services.Settings.Technician ?? "";
        _template.SelectedIndexChanged += (_, _) =>
        {
            // A sensible set of sections for each kind of report (each can still be changed).
            bool audit = _template.SelectedIndex == 2, install = _template.SelectedIndex == 1;
            _health.Checked = !audit;
            _security.Checked = true;
            _inventory.Checked = install;
            _changes.Checked = !audit;
            Changed();
        };
        foreach (var c in new Control[] { _template, _technician, _preparedFor, _notes }) c.TextChanged += (_, _) => Changed();
        foreach (var c in new[] { _summary, _health, _security, _network, _changes, _recs, _inventory, _signoff }) c.CheckedChanged += (_, _) => Changed();
        _technician.Leave += (_, _) =>
        {
            string? t = string.IsNullOrWhiteSpace(_technician.Text) ? null : _technician.Text.Trim();
            if (t != _shell.Services.Settings.Technician)
                try { _shell.Services.SaveSettings(_shell.Services.Settings with { Technician = t }); } catch (ArgumentException) { }
        };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Render(); };

        // Left: details, sections, a note on where the company comes from.
        var details = Card("Report details",
            Caption("Template"), _template, Caption("Technician"), _technician, Caption("Prepared for"), _preparedFor, Caption("Summary"), _notes);
        var sections = Card("Sections", _summary, _health, _security, _network, _changes, _recs, _inventory, _signoff);
        var settingsLink = new LinkLabel { Text = "Your company's name, details and logo come from Settings. Passwords are never included in reports.", AutoSize = true, MaximumSize = new Size(270, 0) };
        settingsLink.LinkArea = new LinkArea(settingsLink.Text.IndexOf("Settings", StringComparison.Ordinal), "Settings".Length);
        settingsLink.LinkClicked += (_, _) => _shell.ShowSettings();
        var note = Card(null, settingsLink);
        var left = new Panel { Dock = DockStyle.Left, Width = 320, AutoScroll = true, Padding = new Padding(0, 0, 16, 0) };
        Layout.Stack(left, details, Layout.Gap(14), sections, Layout.Gap(14), note);

        // Right: the report as the customer sees it.
        var paper = new FluentCard { Dock = DockStyle.Fill, RowCount = 1, Padding = new Padding(1) };
        paper.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var host = new Panel { Dock = DockStyle.Fill };
        if (BrowserPage.Available)
        {
            _view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
            host.Controls.Add(_view);
        }
        else _noPreview.Visible = true;
        host.Controls.Add(_noPreview);
        paper.Controls.Add(host, 0, 0);
        Controls.Add(paper);
        Controls.Add(left);
    }

    private static Label Caption(string text) => new() { Text = text.ToUpperInvariant(), AutoSize = true, Font = Theme.Caption, Tag = "secondary", Margin = new Padding(0, 10, 0, 4), Dock = DockStyle.Top };

    private static FluentCard Card(string? title, params Control[] content)
    {
        var card = new FluentCard { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(16, 14, 16, 14) };
        if (title != null) card.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.BodyStrong, Margin = new Padding(0, 0, 0, 4) });
        foreach (var c in content) { if (c is TextBox or ComboBox) { c.Dock = DockStyle.Fill; c.Margin = new Padding(0, 0, 0, 2); } card.Controls.Add(c); }
        return card;
    }

    public override async void Activated()
    {
        _technician.Text = _shell.Services.Settings.Technician ?? _technician.Text;
        UpdateCounts();
        await EnsureViewAsync();
        Render();
        HeaderChanged();
    }

    private async Task EnsureViewAsync()
    {
        if (_view == null || _view.CoreWebView2 != null) { _ready = _view?.CoreWebView2 != null; return; }
        try
        {
            Directory.CreateDirectory(PreviewFolder);
            var env = await CoreWebView2Environment.CreateAsync(null, PreviewFolder);
            await _view.EnsureCoreWebView2Async(env);
            var s = _view.CoreWebView2.Settings;
            s.AreDevToolsEnabled = false;
            s.IsScriptEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            _view.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
            _view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("data:", StringComparison.Ordinal) && e.Uri != "about:blank") e.Cancel = true; };
            _ready = true;
        }
        catch (Exception ex)
        {
            _shell.Log("Report preview: " + ex.Message);
            _view.Visible = false;
            _noPreview.Visible = true;
        }
    }

    /// <summary>The counts after each section's name ("Security findings (9)").</summary>
    private void UpdateCounts()
    {
        var r = _input();
        _summary.Text = "Summary";
        _health.Text = $"Health-check results ({r.Devices.Count(d => d.Level is Core.Health.StatusLevel.Problem or Core.Health.StatusLevel.Attention)} to look at)";
        _security.Text = $"Security findings ({r.Security?.Findings.Count ?? 0})";
        _network.Text = $"Network problems ({r.NetworkProblems.Count})";
        _changes.Text = $"Changes performed ({r.Changes.Count})";
        _inventory.Text = $"Full device inventory appendix ({r.Devices.Count})";
    }

    private void Changed() { _debounce.Stop(); _debounce.Start(); }

    private ReportInput Build() => _input() with
    {
        Template = _template.SelectedItem as string,
        Technician = string.IsNullOrWhiteSpace(_technician.Text) ? null : _technician.Text.Trim(),
        PreparedFor = string.IsNullOrWhiteSpace(_preparedFor.Text) ? null : _preparedFor.Text.Trim(),
        Notes = string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text,
        Sections = new ReportSections
        {
            Summary = _summary.Checked, Health = _health.Checked, Security = _security.Checked, Network = _network.Checked,
            Changes = _changes.Checked, Recommendations = _recs.Checked, Inventory = _inventory.Checked, SignOff = _signoff.Checked,
        },
    };

    private void Render()
    {
        _html = ServiceReport.Html(Build());
        if (_ready && _view?.CoreWebView2 != null)
            try { _view.CoreWebView2.NavigateToString(_html); } catch (ArgumentException) { /* too large for a data URL: Save report still works */ }
    }

    private string FileStem()
    {
        var r = Build();
        string safe = string.Concat(r.SiteName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return $"{r.Template ?? "Service report"} {safe} {r.Visit:yyyy-MM-dd}";
    }

    private void SaveHtml()
    {
        using var dlg = new SaveFileDialog { Filter = "Web page (*.html)|*.html", FileName = FileStem() + ".html", Title = "Save the report" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, ServiceReport.Html(Build()), new System.Text.UTF8Encoding(true));
            _shell.Log($"Report saved to {dlg.FileName}.");
        }
        catch (Exception ex) { _shell.Log("Report not saved: " + ex.Message); }
    }

    private async Task ExportPdfAsync()
    {
        if (!_ready || _view?.CoreWebView2 == null)
        {
            MessageBox.Show(FindForm(), "PDF export needs the Microsoft Edge WebView2 runtime. Save the report and print it to PDF from your browser instead.",
                "Export PDF", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = FileStem() + ".pdf", Title = "Export the report as PDF" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            Render();
            await Task.Delay(400); // let the latest version finish drawing
            bool ok = await _view.CoreWebView2.PrintToPdfAsync(dlg.FileName);
            _shell.Log(ok ? $"Report exported to {dlg.FileName}." : "The PDF could not be written.");
            if (ok) try { Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); } catch { }
        }
        catch (Exception ex) { _shell.Log("PDF export failed: " + ex.Message); }
    }

    private void OpenInBrowser()
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "CameraFinder report.html");
            File.WriteAllText(path, ServiceReport.Html(Build()), new System.Text.UTF8Encoding(true));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { _shell.Log("Could not open the report: " + ex.Message); }
    }
}
