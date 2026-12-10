using System.Diagnostics;
using CameraFinder.Core.Data;
using CameraFinder.Core.Export;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>Shared pieces of the site dialogs: a form that fills the window and a button bar at the bottom.</summary>
internal static class DialogParts
{
    public static (Form Form, FluentButton Ok) Make(Form owner, string title, int width, int height, Control body, string ok = "Save")
    {
        var f = CameraTools.Dialog(owner, title, width, height);
        var okBtn = new FluentButton { Text = ok, Primary = true, MinimumSize = new Size(110, 34) };
        var cancel = new FluentButton { Text = "Cancel", MinimumSize = new Size(90, 34), DialogResult = DialogResult.Cancel };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
        bar.Controls.AddRange(new Control[] { okBtn, cancel });
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        body.Dock = DockStyle.Top;
        scroll.Controls.Add(body);
        f.Controls.Add(scroll);
        f.Controls.Add(bar);
        f.CancelButton = cancel;
        f.AcceptButton = body is FormGrid g && g.Controls.OfType<TextBox>().Any(t => t.Multiline) ? null : okBtn;
        if (body is FormGrid grid)
            f.Shown += (_, _) => { grid.FitTo(Math.Max(300, scroll.ClientSize.Width - 4)); scroll.Resize += (_, _) => grid.FitTo(Math.Max(300, scroll.ClientSize.Width - 4)); };
        Theme.Apply(f);
        return (f, okBtn);
    }

    public static Label Hint(string text) => new() { Text = text, AutoSize = true, Tag = "secondary" };

    public static Label Error() => new() { AutoSize = true, ForeColor = Theme.Bad };
}

/// <summary>New site / edit site: name, address, contact, notes, how it is recognized, its login and SNMP community.</summary>
internal static class SiteDialog
{
    public static Site? Show(Form owner, Site site, CredentialStore logins, DeviceStore store)
    {
        var name = new TextBox { Text = site.Name };
        var address = new TextBox { Text = site.Address ?? "" };
        var contact = new TextBox { Text = site.Contact ?? "" };
        var notes = new TextBox { Text = site.Notes ?? "", Multiline = true, Height = 100, ScrollBars = ScrollBars.Vertical };
        var gateway = new TextBox { Text = site.Gateway ?? "" };
        var ranges = new TextBox { Text = string.Join(", ", site.Ranges) };
        var gatewayMac = DialogParts.Hint(site.GatewayMac != null ? $"Router's MAC address: {site.GatewayMac} (learned on a visit)" : "The router's MAC address is learned on the first scan here.");
        Credentials? saved = site.Id > 0 ? logins.Get(CredentialStore.SiteLoginKey(site.Id)) : null;
        var user = new TextBox { Text = saved?.User ?? "", PlaceholderText = "e.g. admin" };
        var password = new TextBox { Text = saved?.Password ?? "", UseSystemPasswordChar = true };
        var community = new TextBox { Text = site.Id > 0 ? logins.Get(CredentialStore.SiteSnmpKey(site.Id))?.Password ?? "" : "", PlaceholderText = "public" };
        var error = DialogParts.Error();

        var grid = new FormGrid()
            .Row("Name", name).Row("Address", address).Row("Contact", contact).Row("Notes", notes)
            .Heading("Recognize it by").Row("Gateway (router)", gateway).Row("Address ranges", ranges).Line(gatewayMac)
            .Line(DialogParts.Hint("When you plug into this network and scan, Camera Finder picks this site by itself. Ranges like 10.0.5.0/24, separated by commas."))
            .Heading("Logins").Row("Site login: user", user).Row("Password", password).Row("SNMP community", community)
            .Line(DialogParts.Hint("Tried on this site's devices after each device's own login. Kept encrypted for your Windows user only. Camera Finder never guesses passwords."))
            .Line(error);
        var (f, ok) = DialogParts.Make(owner, site.Id > 0 ? $"Site - {site.Name}" : "New site", 720, 720, grid);
        Site? result = null;
        ok.Click += (_, _) =>
        {
            try
            {
                var list = ranges.Text.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var bad = list.FirstOrDefault(r => !Subnet.TryParse(r, out _));
                if (bad != null) { error.Text = $"\"{bad}\" is not a range like 10.0.5.0/24."; return; }
                if (user.Text.Trim().Length > 0 != password.Text.Length > 0) { error.Text = "Enter both the user name and the password of the site login, or neither."; return; }
                result = SaveSite(site with
                {
                    Name = name.Text, Address = address.Text, Contact = contact.Text, Notes = notes.Text,
                    Gateway = string.IsNullOrWhiteSpace(gateway.Text) ? null : gateway.Text.Trim(), Ranges = list,
                });
                if (user.Text.Trim().Length > 0) logins.Save(CredentialStore.SiteLoginKey(result.Id), new Credentials(user.Text.Trim(), password.Text));
                else logins.Forget(CredentialStore.SiteLoginKey(result.Id));
                if (community.Text.Length > 0) logins.Save(CredentialStore.SiteSnmpKey(result.Id), new Credentials("snmp", community.Text));
                else logins.Forget(CredentialStore.SiteSnmpKey(result.Id));
                f.DialogResult = DialogResult.OK;
            }
            catch (ArgumentException ex) { error.Text = ex.Message; }
        };
        f.Shown += (_, _) => name.Focus();
        using (f) f.ShowDialog(owner);
        return result;

        Site SaveSite(Site s) => store.SaveSite(s);
    }
}

/// <summary>The password of a site file: chosen twice when exporting (and whether logins go in), typed once when importing.</summary>
internal static class SiteFilePassword
{
    public static (string Password, bool IncludeLogins)? Ask(Form owner, bool export, string siteName)
    {
        var pass = new TextBox { UseSystemPasswordChar = true };
        var again = new TextBox { UseSystemPasswordChar = true };
        var include = new CheckBox { Text = "Include the site's logins and SNMP community", Checked = true, AutoSize = true };
        var error = DialogParts.Error();
        var grid = new FormGrid();
        if (export)
            grid.Line(new Label { Text = $"The file holds {siteName}: its devices, names and notes, and (if ticked) its logins. It is encrypted with this password.", AutoSize = true })
                .Row("Password", pass).Row("Type it again", again).Line(include)
                .Line(DialogParts.Hint($"At least {SiteFile.MinPasswordLength} characters. Give it to the other person separately (by phone, not in the same e-mail)."));
        else
            grid.Line(new Label { Text = $"Enter the password {siteName} was saved with.", AutoSize = true }).Row("Password", pass);
        grid.Line(error);
        var (f, ok) = DialogParts.Make(owner, export ? "Export site" : "Import site", 620, export ? 400 : 260, grid, export ? "Export" : "Open");
        (string, bool)? result = null;
        ok.Click += (_, _) =>
        {
            if (export && SiteFile.PasswordProblem(pass.Text) is { } why) { error.Text = why; return; }
            if (export && pass.Text != again.Text) { error.Text = "The two passwords are not the same."; return; }
            if (pass.Text.Length == 0) { error.Text = "Enter the password."; return; }
            result = (pass.Text, include.Checked);
            f.DialogResult = DialogResult.OK;
        };
        f.Shown += (_, _) => pass.Focus();
        using (f) f.ShowDialog(owner);
        return result;
    }
}

/// <summary>A new password for one user, for several cameras at once.</summary>
internal static class NewPasswordDialog
{
    public static (string User, string Password)? Ask(Form owner, int cameras)
    {
        var user = new TextBox { Text = "admin" };
        var pass = new TextBox { UseSystemPasswordChar = true };
        var again = new TextBox { UseSystemPasswordChar = true };
        var error = DialogParts.Error();
        var grid = new FormGrid()
            .Line(new Label { Text = $"Change the password of one user on {cameras} camera(s). Each camera is changed with its saved login (cameras without one are skipped).", AutoSize = true })
            .Row("User", user).Row("New password", pass).Row("Type it again", again)
            .Line(DialogParts.Hint("At least 8 characters with letters and numbers. When it is the user Camera Finder logs in as, the new password is saved for each camera."))
            .Line(error);
        var (f, ok) = DialogParts.Make(owner, "Change password", 620, 400, grid, "Change");
        (string, string)? result = null;
        ok.Click += (_, _) =>
        {
            string u = user.Text.Trim();
            if (u.Length == 0) { error.Text = "Enter the user name."; return; }
            if (OnvifAdmin.PasswordProblem(u, pass.Text) is { } why) { error.Text = why; return; }
            if (pass.Text != again.Text) { error.Text = "The two passwords are not the same."; return; }
            if (MessageBox.Show(f, $"Change the password of \"{u}\" on {cameras} camera(s)?\n\nRecorders and software that log in as \"{u}\" need the new password too.",
                    "Change password", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            result = (u, pass.Text);
            f.DialogResult = DialogResult.OK;
        };
        f.Shown += (_, _) => pass.Focus();
        using (f) f.ShowDialog(owner);
        return result;
    }
}

/// <summary>The service report: the technician's name and notes, then save it as a web page (print or PDF from there) or copy it as text.</summary>
internal static class ReportDialog
{
    public static void Show(Form owner, ReportInput input, Action<string?> technicianChanged, Action<string> log)
    {
        var tech = new TextBox { Text = input.Technician ?? "" };
        var notes = new TextBox { Multiline = true, Height = 160, ScrollBars = ScrollBars.Vertical, PlaceholderText = "What was done, what is left, what the customer should do." };
        var changes = new CheckBox { Text = $"Include the changes made with Camera Finder in this session ({input.Changes.Count})", Checked = true, AutoSize = true };
        int problems = input.Devices.Count(d => d.Level == StatusLevel.Problem), attention = input.Devices.Count(d => d.Level == StatusLevel.Attention);
        var grid = new FormGrid()
            .Line(new Label { Text = $"{input.SiteName}: {input.Devices.Count} device(s), {problems} with a problem, {attention} needing attention.", AutoSize = true, Font = Theme.BodyStrong })
            .Row("Technician", tech).Row("Notes", notes).Line(changes)
            .Line(DialogParts.Hint("Save it as a web page, then print it or save it as PDF from the browser (Ctrl+P). The report is not sent anywhere."));
        var (f, save) = DialogParts.Make(owner, "Service report", 720, 560, grid, "Save report…");
        var copy = new FluentButton { Text = "Copy as text", MinimumSize = new Size(110, 34) };
        save.Parent!.Controls.Add(copy);
        ReportInput Build() => input with
        {
            Technician = string.IsNullOrWhiteSpace(tech.Text) ? null : tech.Text.Trim(),
            Notes = notes.Text, Changes = changes.Checked ? input.Changes : Array.Empty<string>(),
        };
        copy.Click += (_, _) => { Ui.Copy(ServiceReport.Text(Build())); technicianChanged(Build().Technician); };
        save.Click += (_, _) =>
        {
            var r = Build();
            technicianChanged(r.Technician);
            string safe = string.Concat(r.SiteName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            using var dlg = new SaveFileDialog { Filter = "Web page (*.html)|*.html", FileName = $"Service report {safe} {r.Visit:yyyy-MM-dd}.html", Title = "Save the service report" };
            if (dlg.ShowDialog(f) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(dlg.FileName, ServiceReport.Html(r), new System.Text.UTF8Encoding(true));
                log($"Service report for {r.SiteName} saved to {dlg.FileName}.");
                try { Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); } catch { }
                f.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { MessageBox.Show(f, "Not saved: " + ex.Message, "Service report", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        using (f) f.ShowDialog(owner);
    }
}

/// <summary>Names for several cameras at once (saved in Camera Finder, like Configure → Name &amp; notes).</summary>
internal static class NameCamerasDialog
{
    public static void Show(Form owner, IReadOnlyList<Device> cams, Func<Device, DeviceProfile?> profile, Action<DeviceProfile> save)
    {
        var grid = new FormGrid().Line(DialogParts.Hint("Type a name for each camera (e.g. \"Front entrance\"). It shows in the device list and the service report."));
        var boxes = new List<(Device, TextBox)>();
        foreach (var d in cams.OrderBy(d => Ipv4.ToUInt(d.Ip)))
        {
            string? model;
            lock (d) model = d.Model ?? d.Vendor;
            var box = new TextBox { Text = profile(d)?.FriendlyName ?? "" };
            grid.Row($"{d.Ip}{(model != null ? "  " + model : "")}", box);
            boxes.Add((d, box));
        }
        var (f, ok) = DialogParts.Make(owner, "Name the cameras", 720, Math.Min(760, 220 + 44 * cams.Count), grid);
        ok.Click += (_, _) =>
        {
            foreach (var (d, box) in boxes)
            {
                string name = box.Text.Trim();
                var existing = profile(d);
                if (name.Length == 0 && existing?.FriendlyName == null) continue;
                string? vendor, model, host;
                lock (d) { vendor = d.Vendor; model = d.Model ?? d.Name; host = d.Hostname; }
                try
                {
                    save((existing ?? new DeviceProfile { Ip = d.Ip.ToString(), Mac = d.Mac }) with
                    {
                        FriendlyName = name.Length > 0 ? name : null, Saved = true,
                        Vendor = existing?.Vendor ?? vendor, Model = existing?.Model ?? model, Hostname = existing?.Hostname ?? host,
                        Category = existing?.Category ?? Device.CategoryName(d.Category),
                    });
                }
                catch (ArgumentException ex) { MessageBox.Show(f, $"{d.Ip}: {ex.Message}", "Name the cameras", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            }
            f.DialogResult = DialogResult.OK;
        };
        using (f) f.ShowDialog(owner);
    }
}

/// <summary>What the new-install helper's buttons do.</summary>
internal sealed class NewInstallSteps
{
    public required Func<Task> Addresses { get; init; }
    public required Func<Task> Clocks { get; init; }
    public required Func<Task> Passwords { get; init; }
    public required Func<Task> Names { get; init; }
    public required Func<Task> FileUnderSite { get; init; }
    public required Func<Task> Report { get; init; }
    public required Func<string?> SiteName { get; init; }
}

/// <summary>
/// New install: the usual steps for freshly installed cameras, in order, one button each, with a tick once done.
/// Each step uses the same tools as everywhere else (and can be skipped).
/// </summary>
internal sealed class NewInstallWindow : Form
{
    public static void ShowFor(Form owner, IReadOnlyList<Device> cams, NewInstallSteps steps)
    {
        var w = new NewInstallWindow(cams, steps) { Icon = owner.Icon };
        w.Show(owner);
    }

    private NewInstallWindow(IReadOnlyList<Device> cams, NewInstallSteps steps)
    {
        Text = $"New install - {cams.Count} camera(s)";
        Width = 760;
        Height = 620;
        MinimumSize = new Size(600, 480);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = Theme.Body;
        Padding = new Padding(20, 16, 20, 16);

        var list = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        list.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var intro = new Label
        {
            Text = $"For {string.Join(", ", cams.Take(6).Select(c => c.Ip))}{(cams.Count > 6 ? $" and {cams.Count - 6} more" : "")}. " +
                   "Go top to bottom; skip what is already done. Each step asks before it changes anything.",
            AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 12),
        };
        void Step(int n, string title, string what, string button, Func<Task> run)
        {
            var mark = new Label { Text = n.ToString(), AutoSize = false, Size = new Size(28, 28), TextAlign = ContentAlignment.MiddleCenter, Font = Theme.BodyStrong, Margin = new Padding(0, 6, 6, 0) };
            var text = new Label { Text = $"{title}\n{what}", AutoSize = true, Margin = new Padding(0, 4, 12, 14) };
            var go = new FluentButton { Text = button, MinimumSize = new Size(150, 34), Margin = new Padding(0, 4, 0, 14) };
            go.Click += async (_, _) =>
            {
                go.Enabled = false;
                try { await run(); mark.Text = "✓"; mark.ForeColor = Theme.Good; }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { if (!IsDisposed) go.Enabled = true; }
            };
            int row = list.RowCount++;
            list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            list.Controls.Add(mark, 0, row);
            list.Controls.Add(text, 1, row);
            list.Controls.Add(go, 2, row);
        }
        Step(1, "Addresses", "Give each camera its permanent IP address, in order (e.g. .101, .102…), with the site's mask and gateway.", "Change IP…", steps.Addresses);
        Step(2, "Clocks", "Set every clock to this laptop's time, so recordings show the right time. Then point them to the recorder as time server (Configure → Date & time).", "Sync time…", steps.Clocks);
        Step(3, "Passwords", "Replace the factory or temporary password with the site's own.", "Change password…", steps.Passwords);
        Step(4, "Names", "Name each camera by where it is (\"Front entrance\"), for the list and the report.", "Name them…", steps.Names);
        Step(5, "Save to the site", $"Keep them under {steps.SiteName() ?? "this site"} with their names, so next visit finds them.", "Save to site", steps.FileUnderSite);
        Step(6, "Service report", "What was installed and how each camera is doing, to leave with the customer.", "Service report…", steps.Report);
        Controls.Add(list);
        Controls.Add(intro);
        foreach (Control c in list.Controls) if (c is Label l && l.Text.Contains('\n')) l.MaximumSize = new Size(480, 0);
        Theme.Apply(this);
    }
}
