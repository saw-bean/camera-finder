using CameraFinder.Core.Data;

namespace CameraFinder.App;

/// <summary>Every scan, with what it found: compare a site visit with the last one (Activity → Past scans).</summary>
internal sealed class ScanHistoryView : Panel
{
    private const string Title = "Past scans";
    private readonly IShell _shell;
    private readonly FluentListView _scans = Ui.Table(("When", 22), ("Adapter", 18), ("Ranges", 34), ("Devices", 9), ("Cameras", 9), ("Mode", 8));
    private readonly FluentListView _devices = Ui.Table(("IP address", 12), ("Type", 14), ("Manufacturer", 17), ("Name / model", 22), ("MAC", 14), ("Ports", 11), ("Found by", 10));
    private readonly Label _summary = Ui.Text("", secondary: true, maxWidth: 1000);


    public ScanHistoryView(IShell shell)
    {
        _shell = shell;
        Dock = DockStyle.Fill;
        _scans.EmptyText = "No scans yet. Scan in Device Manager (F5): every scan is kept here, with what it found.";
        _devices.EmptyText = "Pick a scan above to see what it found.";
        var delete = Ui.Btn("Delete scan");
        var clear = Ui.Btn("Clear history");
        var export = Ui.Btn("Export scan CSV…");
        delete.Click += (_, _) => { if (SelectedScan() is { } s) { _shell.Services.Store.DeleteScan(s.Id); Reload(); } };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Delete the whole discovery history? Saved devices are kept.", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            { _shell.Services.Store.ClearHistory(); Reload(); }
        };
        export.Click += (_, _) => Export();
        _scans.SelectedIndexChanged += (_, _) => ShowScan();

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
        split.Panel1.Controls.Add(Ui.Card("Scans", true, Ui.Row(delete, clear, export), _scans));
        split.Panel2.Controls.Add(Ui.Card("Devices in this scan", true, _summary, _devices));
        Controls.Add(split);
        HandleCreated += (_, _) => { try { split.SplitterDistance = Math.Max(160, split.Height / 3); } catch { } };
    }

    private ScanRecord? SelectedScan() => _scans.SelectedItems.Count == 1 ? _scans.SelectedItems[0].Tag as ScanRecord : null;

    public void Reload()
    {
        _scans.BeginUpdate();
        _scans.Items.Clear();
        foreach (var s in _shell.Services.Store.Scans())
            _scans.Items.Add(Ui.Item(s, s.Started.ToString("yyyy-MM-dd HH:mm"), s.Adapter, s.Ranges, s.Devices.ToString(), s.Cameras.ToString(), s.SafeMode ? "Safe" : "Full"));
        _scans.EndUpdate();
        if (_scans.Items.Count > 0) _scans.Items[0].Selected = true;
        else { _devices.Items.Clear(); _summary.Text = "No scans yet. Every scan is recorded here."; }
    }

    private void ShowScan()
    {
        if (SelectedScan() is not { } s) return;
        var list = _shell.Services.Store.ScanDevices(s.Id);
        // Compared with the scan before: what is new, what is gone.
        var all = _shell.Services.Store.Scans();
        int i = all.FindIndex(x => x.Id == s.Id);
        string diff = "";
        if (i >= 0 && i + 1 < all.Count)
        {
            var before = _shell.Services.Store.ScanDevices(all[i + 1].Id).Select(d => d.Mac ?? d.Ip).ToHashSet();
            var now = list.Select(d => d.Mac ?? d.Ip).ToHashSet();
            diff = $" Compared with {all[i + 1].Started:yyyy-MM-dd HH:mm}: {now.Except(before).Count()} new, {before.Except(now).Count()} gone.";
        }
        _summary.Text = $"{s.Started:dddd yyyy-MM-dd HH:mm} on {s.Adapter}, {(s.Finished - s.Started).TotalSeconds:0} s.{diff}";
        _devices.BeginUpdate();
        _devices.Items.Clear();
        foreach (var d in list) _devices.Items.Add(Ui.Item(d, d.Ip, d.Category, d.Vendor, d.Description, d.Mac, d.Ports, d.FoundBy));
        _devices.EndUpdate();
    }

    private void Export()
    {
        if (SelectedScan() is not { } s) return;
        using var dlg = new SaveFileDialog { Filter = "CSV (Excel)|*.csv", FileName = $"scan-{s.Started:yyyy-MM-dd-HHmm}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        static string Cell(string? v)
        {
            v ??= "";
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
            return v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }
        var lines = new List<string> { "IP,MAC,Manufacturer,Type,Confidence,Name / model,Ports,Found by,Web page" };
        lines.AddRange(_shell.Services.Store.ScanDevices(s.Id).Select(d =>
            string.Join(",", new[] { d.Ip, d.Mac, d.Vendor, d.Category, d.Confidence, d.Description, d.Ports, d.FoundBy, d.WebUrl }.Select(Cell))));
        try { File.WriteAllLines(dlg.FileName, lines, new System.Text.UTF8Encoding(true)); _shell.Log("Saved " + dlg.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, "Could not save (open in Excel?).\n\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
