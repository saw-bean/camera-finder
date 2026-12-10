using CameraFinder.Core.Data;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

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
