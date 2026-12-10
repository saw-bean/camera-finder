using CameraFinder.Core.Data;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Saved devices with names, categories, notes, links and ports; everything seen before; export and import. Opened
/// from Device Manager (Saved devices…) in its own window.
/// </summary>
internal sealed class InventoryPage : Page
{
    /// <summary>Opens the saved devices in a window of their own (Device Manager → Saved devices…).</summary>
    public static void ShowWindow(IShell shell, Form owner)
    {
        var f = new Form
        {
            Text = "Saved devices", Width = 1100, Height = 660, MinimumSize = new Size(760, 420), StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, Font = Theme.Body, Padding = new Padding(14, 12, 14, 12), Icon = owner.Icon,
        };
        var page = new InventoryPage(shell);
        f.Controls.Add(page);
        Theme.Apply(f);
        page.Activated();
        f.Show(owner);
    }

    private readonly IShell _shell;
    private readonly FluentListView _list = Ui.Table(("Name", 18), ("IP address", 11), ("Type", 12), ("Manufacturer", 15), ("MAC", 13), ("Notes", 19), ("Last seen", 12));
    private readonly CheckBox _all = new() { Text = "Include devices seen but not saved", AutoSize = true, Margin = new Padding(10, 7, 3, 0) };
    private readonly TextBox _filter = Ui.Box(200, "Filter");
    private readonly Label _count = Ui.Text("", secondary: true);

    public override string Title => "Saved devices";
    public override string NavTitle => "Inventory";
    public override string Glyph => ""; // library

    public InventoryPage(IShell shell)
    {
        _shell = shell;
        _list.EmptyText = "No saved devices yet. Give a device a name or notes (its Configure tab → Name & notes), or save new cameras to a site.";
        var edit = Ui.Btn("Edit…", primary: true);
        var open = Ui.Btn("Open web interface");
        var forget = Ui.Btn("Forget");
        var csv = Ui.Btn("Export CSV…");
        var json = Ui.Btn("Export JSON…");
        var import = Ui.Btn("Import JSON…");
        edit.Click += (_, _) => Edit();
        open.Click += (_, _) =>
        {
            if (Selected() is { } p)
            {
                var url = p.WebUrl ?? p.CustomUrls.FirstOrDefault(u => u.StartsWith("http"));
                if (url != null) _shell.OpenWeb(url, _shell.ScannedDevices.FirstOrDefault(d => d.Ip.ToString() == p.Ip));
                else _shell.Log($"{p.DisplayName} has no web address saved.");
            }
        };
        forget.Click += (_, _) => Forget();
        csv.Click += (_, _) => Export("CSV (Excel)|*.csv", "csv", () => _shell.Services.Store.ExportCsv(!_all.Checked));
        json.Click += (_, _) => Export("Camera Finder inventory|*.json", "json", () => _shell.Services.Store.ExportJson(!_all.Checked));
        import.Click += (_, _) => Import();
        _all.CheckedChanged += (_, _) => Reload();
        _filter.TextChanged += (_, _) => Reload();
        _list.DoubleClick += (_, _) => Edit();

        Controls.Add(Ui.Card("Saved devices", true,
            Ui.Text("Saved devices keep their name, notes, links and ports, and follow the device when its IP changes (matched by MAC). " +
                    "Passwords are never stored here.", secondary: true, maxWidth: 1000),
            Ui.Row(_filter, _all, _count),
            Ui.Row(edit, open, forget, csv, json, import),
            _list));
    }

    public override void Activated() => Reload();

    public void Reload()
    {
        List<DeviceProfile> items;
        try { items = _shell.Services.Store.Devices(savedOnly: !_all.Checked); }
        catch (Exception ex) { _shell.Log("Inventory: " + ex.Message); return; }
        string f = _filter.Text.Trim();
        if (f.Length > 0)
            items = items.Where(p => new[] { p.FriendlyName, p.Ip, p.Mac, p.Vendor, p.Model, p.Notes, p.Category, p.Hostname }
                .Any(x => x?.Contains(f, StringComparison.OrdinalIgnoreCase) == true)).ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var p in items)
        {
            var item = Ui.Item(p, (p.Saved ? "★ " : "") + p.DisplayName, p.Ip, p.Category, p.Vendor, p.Mac,
                p.Notes?.Replace("\r", " ").Replace("\n", " "), p.LastSeen == default ? "" : p.LastSeen.ToString("yyyy-MM-dd HH:mm"));
            if (!p.Saved) item.ForeColor = Theme.TextSecondary;
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _count.Text = $"{items.Count} device(s)";
    }

    private DeviceProfile? Selected() => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as DeviceProfile : null;

    private void Edit()
    {
        if (Selected() is not { } p) return;
        using var dlg = new ProfileDialog(p);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { _shell.Services.Store.Save(dlg.Result); Reload(); }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Device profile", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Forget()
    {
        if (Selected() is not { } p) return;
        if (MessageBox.Show(this, $"Forget {p.DisplayName} ({p.Ip})? Its name, notes and links are deleted.", "Forget device",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _shell.Services.Store.Forget(p.Id);
        Reload();
    }

    private void Export(string filter, string ext, Func<string> content)
    {
        using var dlg = new SaveFileDialog { Filter = filter, FileName = $"inventory-{DateTime.Now:yyyy-MM-dd}.{ext}" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, content(), new System.Text.UTF8Encoding(true));
            _shell.Log("Saved " + dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save the file (open in Excel?).\n\n" + ex.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Import()
    {
        using var dlg = new OpenFileDialog { Filter = "Camera Finder inventory|*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 10 * 1024 * 1024) throw new ArgumentException("File too large (over 10 MB).");
            var (n, skipped) = _shell.Services.Store.ImportJson(File.ReadAllText(dlg.FileName));
            string msg = $"Imported {n} device profile(s)." + (skipped.Count > 0 ? $"\n\nSkipped {skipped.Count}:\n" + string.Join("\n", skipped.Take(10)) : "");
            MessageBox.Show(this, msg, "Import", MessageBoxButtons.OK, skipped.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            _all.Checked = false;
            Reload();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException or IOException)
        {
            MessageBox.Show(this, "Could not import: " + ex.Message, "Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
