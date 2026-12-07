using CameraFinder.Core.Data;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>Saved devices with names, categories, notes, links and ports; everything seen before; export and import.</summary>
internal sealed class InventoryPage : Page
{
    private readonly IShell _shell;
    private readonly FluentListView _list = Ui.Table(("Name", 18), ("IP address", 11), ("Type", 12), ("Manufacturer", 15), ("MAC", 13), ("Notes", 19), ("Last seen", 12));
    private readonly CheckBox _all = new() { Text = "Include devices seen but not saved", AutoSize = true, Margin = new Padding(10, 7, 3, 0) };
    private readonly TextBox _filter = Ui.Box(200, "Filter");
    private readonly Label _count = Ui.Text("", secondary: true);

    public override string Title => "Device Inventory";
    public override string NavTitle => "Inventory";
    public override string Glyph => ""; // library

    public InventoryPage(IShell shell)
    {
        _shell = shell;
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

        Controls.Add(Ui.Card("Device inventory", true,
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

/// <summary>Edit a device profile: friendly name, category, notes, saved links and ports.</summary>
internal sealed class ProfileDialog : Form
{
    private readonly DeviceProfile _p;
    private readonly TextBox _name = new() { Width = 360 };
    private readonly ComboBox _category = new() { Width = 220, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox _notes = new() { Multiline = true, Height = 110, Width = 520, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _urls = new() { Multiline = true, Height = 60, Width = 520, ScrollBars = ScrollBars.Vertical, PlaceholderText = "One per line: http://..., https://..., rtsp://..." };
    private readonly TextBox _ports = new() { Width = 220, PlaceholderText = "e.g. 8443 37777" };

    public DeviceProfile Result { get; private set; }

    public ProfileDialog(DeviceProfile p)
    {
        _p = Result = p;
        Text = $"Device profile - {p.Ip}{(p.Mac != null ? "  " + p.Mac : "")}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        foreach (var c in Enum.GetValues<DeviceCategory>().Where(c => c != DeviceCategory.Unknown)) _category.Items.Add(Device.CategoryName(c));
        _name.Text = p.FriendlyName ?? "";
        _category.Text = p.Category ?? "";
        _notes.Text = p.Notes ?? "";
        _urls.Text = string.Join(Environment.NewLine, p.CustomUrls);
        _ports.Text = string.Join(" ", p.CustomPorts);

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        void Row(string label, Control c)
        {
            int r = grid.RowCount++;
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 6, 12, 6) }, 0, r);
            c.Margin = new Padding(0, 3, 0, 6);
            grid.Controls.Add(c, 1, r);
        }
        Row("Name", _name);
        Row("Type", _category);
        Row("Notes", _notes);
        Row("Links", _urls);
        Row("Ports", _ports);
        Row("Found as", new Label { AutoSize = true, Tag = "secondary", Text = $"{p.Vendor ?? "unknown maker"} {p.Model}  {p.Hostname}".Trim() });
        var ok = Ui.Btn("Save", primary: true);
        var cancel = Ui.Btn("Cancel");
        ok.Click += (_, _) => Save();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        Controls.Add(grid);
        Controls.Add(buttons);
        Theme.Apply(this);
    }

    private void Save()
    {
        var ports = new List<int>();
        foreach (var part in _ports.Text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out int port) || port is < 1 or > 65535)
            {
                MessageBox.Show(this, $"\"{part}\" is not a port number (1-65535).", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ports.Add(port);
        }
        Result = _p with
        {
            FriendlyName = string.IsNullOrWhiteSpace(_name.Text) ? null : _name.Text.Trim(),
            Category = string.IsNullOrWhiteSpace(_category.Text) ? null : _category.Text.Trim(),
            Notes = string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text.Trim(),
            CustomUrls = _urls.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(u => u.Trim()).Where(u => u.Length > 0).ToList(),
            CustomPorts = ports.Distinct().ToList(),
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}
