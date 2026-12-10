using System.Net;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>A camera to change: where it is, the login to use and the address to talk to it from.</summary>
internal sealed record CameraTarget(Device Device, Credentials? Login, IPAddress? Source)
{
    public int OnvifPort
    {
        get { lock (Device) return HealthCheck.OnvifPort(Device.OpenPorts.ToList()); }
    }

    public string Name => string.IsNullOrWhiteSpace(Device.Description) ? Device.Ip.ToString() : $"{Device.Description} ({Device.Ip})";
}

/// <summary>Small dialogs for changing cameras over ONVIF: one camera's address, one camera's clock, or several at once.</summary>
internal static class CameraTools
{
    internal static Form Dialog(Form? owner, string title, int width, int height)
    {
        var f = new Form
        {
            Text = title, Width = width, Height = height, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            Padding = new Padding(20, 16, 20, 16), Font = Theme.Body, AutoScaleMode = AutoScaleMode.Dpi,
        };
        f.MinimumSize = new Size(width, height); // never smaller than designed; can grow (large text, high DPI)
        if (owner?.Icon != null) f.Icon = owner.Icon;
        return f;
    }

    private static TableLayoutPanel Grid(params Control[] rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true };
        foreach (var r in rows)
        {
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            r.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            t.Controls.Add(r);
        }
        return t;
    }

    private static Label Note(string text, bool secondary = false) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(520, 0), Tag = secondary ? "secondary" : null, Margin = new Padding(0, 4, 0, 6) };

    private static TextBox Box(string text, int width = 200) => new() { Text = text, Width = width, Margin = new Padding(3, 4, 3, 3) };

    private static FlowLayoutPanel Row(string caption, Control c, int captionWidth = 110)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        row.Controls.Add(new Label { Text = caption, Width = captionWidth, Margin = new Padding(0, 8, 6, 0) });
        row.Controls.Add(c);
        return row;
    }

    /// <summary>"255.255.255.0" or "24" → 24.</summary>
    public static int? ParseMask(string text)
    {
        text = text.Trim().TrimStart('/');
        if (int.TryParse(text, out int p) && p is >= 0 and <= 32) return p;
        if (IPAddress.TryParse(text, out var m))
        {
            try { return Ipv4.PrefixFromMask(m); } catch (Exception) { return null; }
        }
        return null;
    }

    private static IPAddress? Ip(string text) =>
        IPAddress.TryParse(text.Trim(), out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? a : null;

    // ---------------------------------------------------------------- one camera's address

    /// <summary>Shows the change-address dialog. Returns the new address when the camera took it, else null.</summary>
    public static IPAddress? ChangeAddress(Form? owner, CameraTarget t, OnvifNetwork? current, Action<string> log)
    {
        using var f = Dialog(owner, "Change IP address - " + t.Name, 600, 500);
        var fixedIp = new RadioButton { Text = "Fixed address (recommended for cameras)", AutoSize = true, Checked = current?.Dhcp != true };
        var dhcp = new RadioButton { Text = "Get an address from DHCP", AutoSize = true, Checked = current?.Dhcp == true };
        var addr = Box((current?.Address ?? t.Device.Ip).ToString());
        var mask = Box(Ipv4.FromUInt(Ipv4.MaskFromPrefix(current?.Prefix ?? 24)).ToString());
        var gw = Box(current?.Gateways.FirstOrDefault()?.ToString() ?? "");
        var problem = Note("", secondary: false);
        problem.ForeColor = Theme.Bad;
        var apply = new FluentButton { Text = "Change address", Primary = true, MinimumSize = new Size(130, 32) };
        var cancel = new FluentButton { Text = "Cancel", MinimumSize = new Size(80, 32) };
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { apply, cancel });
        f.Controls.Add(Grid(
            Note($"The camera is at {t.Device.Ip} now." + (current?.Address != null ? $" Its settings: {current.Address}/{current.Prefix}" +
                 (current.Gateways.Count > 0 ? $", gateway {current.Gateways[0]}" : "") + (current.Dhcp == true ? " (DHCP)." : ".") : "")),
            fixedIp, Row("New IP address", addr), Row("Subnet mask", mask), Row("Gateway", gw), dhcp,
            Note("The camera moves to the new address straight away (some restart, about a minute). Camera Finder then finds it there, " +
                 "and adds a temporary address on this laptop if it is in another range.", secondary: true),
            problem, buttons));
        void Sync() { addr.Enabled = mask.Enabled = gw.Enabled = fixedIp.Checked; }
        fixedIp.CheckedChanged += (_, _) => Sync();
        Sync();
        Theme.Apply(f);
        cancel.Click += (_, _) => f.Close();

        IPAddress? result = null;
        apply.Click += async (_, _) =>
        {
            AddressChange change;
            if (dhcp.Checked) change = AddressChange.UseDhcp();
            else
            {
                var a = Ip(addr.Text);
                int? p = ParseMask(mask.Text);
                var g = gw.Text.Trim().Length == 0 ? null : Ip(gw.Text);
                string? why = gw.Text.Trim().Length > 0 && g == null ? "The gateway is not a valid IP address."
                    : p == null ? "The subnet mask is not valid (for example 255.255.255.0)."
                    : AddressPlan.Problem(a, p.Value, g);
                if (why != null) { problem.Text = why; return; }
                change = new AddressChange(a, p!.Value, g);
            }
            apply.Enabled = cancel.Enabled = false;
            problem.ForeColor = Theme.TextSecondary;
            problem.Text = "Changing…";
            var r = await Task.Run(() => OnvifAdmin.SetAddressAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, change, CancellationToken.None));
            log($"{t.Device.Ip}: change address to {(change.Dhcp ? "DHCP" : change.Address + "/" + change.PrefixLength)}: {r.Message}");
            problem.ForeColor = r.Ok ? Theme.Good : Theme.Bad;
            problem.Text = r.Message;
            cancel.Enabled = true;
            cancel.Text = "Close";
            if (r.Ok)
            {
                result = change.Dhcp ? null : change.Address;
                if (result != null) { await Task.Delay(1200); f.Close(); }
            }
            else apply.Enabled = true;
        };
        f.ShowDialog(owner);
        return result;
    }

    // ---------------------------------------------------------------- restart

    public static bool Restart(Form? owner, CameraTarget t, Action<string> log)
    {
        if (MessageBox.Show(owner, $"Restart {t.Name}?\n\nIt stops recording and streaming for about a minute while it restarts.",
                "Restart the camera", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return false;
        var r = Task.Run(() => OnvifAdmin.RebootAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, CancellationToken.None)).GetAwaiter().GetResult();
        log($"{t.Device.Ip}: restart: {r.Message}");
        MessageBox.Show(owner, r.Message, "Restart the camera", MessageBoxButtons.OK, r.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return r.Ok;
    }

    // ---------------------------------------------------------------- one camera's clock

    public static bool SetClock(Form? owner, CameraTarget t, OnvifReport? onvif, Action<string> log)
    {
        using var f = Dialog(owner, "Set the camera's clock - " + t.Name, 600, 440);
        string now = onvif?.ClockOffset is { } off
            ? Math.Abs(off.TotalSeconds) < 60 ? "The camera's clock is right."
              : $"The camera's clock is off by {Human(off)} ({(off > TimeSpan.Zero ? "ahead" : "behind")})."
            : "The camera's time is not known yet.";
        var laptop = new RadioButton { Text = "Set it to this laptop's time now", AutoSize = true, Checked = true };
        var ntp = new RadioButton { Text = "Keep it right with a time server (NTP):", AutoSize = true };
        string suggested = onvif?.Network?.NtpServers.FirstOrDefault() ?? onvif?.Network?.Gateways.FirstOrDefault()?.ToString() ?? "";
        var server = Box(suggested, 200);
        var result = Note("");
        var apply = new FluentButton { Text = "Set clock", Primary = true, MinimumSize = new Size(110, 32) };
        var cancel = new FluentButton { Text = "Cancel", MinimumSize = new Size(80, 32) };
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { apply, cancel });
        f.Controls.Add(Grid(Note(now), laptop, ntp, Row("Time server", server),
            Note("A time server keeps it right for good: use the recorder's address (most recorders are time servers) or one the site uses. " +
                 "The camera must be able to reach it.", secondary: true),
            result, buttons));
        server.Enabled = false;
        ntp.CheckedChanged += (_, _) => server.Enabled = ntp.Checked;
        Theme.Apply(f);
        cancel.Click += (_, _) => f.Close();
        bool ok = false;
        apply.Click += async (_, _) =>
        {
            if (ntp.Checked && server.Text.Trim().Length == 0) { result.ForeColor = Theme.Bad; result.Text = "Enter the time server's address."; return; }
            var change = ntp.Checked ? ClockChange.FromServer(server.Text.Trim()) : ClockChange.ToLaptopTime();
            apply.Enabled = cancel.Enabled = false;
            result.ForeColor = Theme.TextSecondary;
            result.Text = "Setting…";
            var r = await Task.Run(() => OnvifAdmin.SetClockAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, change, CancellationToken.None));
            log($"{t.Device.Ip}: set clock ({(change.NtpServer != null ? "NTP " + change.NtpServer : "laptop time")}): {r.Message}");
            result.ForeColor = r.Ok ? Theme.Good : Theme.Bad;
            result.Text = r.Message;
            ok |= r.Ok;
            apply.Enabled = !r.Ok;
            cancel.Enabled = true;
            cancel.Text = "Close";
        };
        f.ShowDialog(owner);
        return ok;
    }

    /// <summary>A one-line question with a text box.</summary>
    internal static string? Ask(Form owner, string question, string value)
    {
        using var d = Dialog(owner, "Camera Finder", 380, 170);
        var box = Box(value, 200);
        var ok = new FluentButton { Text = "OK", Primary = true, MinimumSize = new Size(70, 30) };
        var row = new FlowLayoutPanel { AutoSize = true };
        row.Controls.AddRange(new Control[] { box, ok });
        d.Controls.Add(Grid(Note(question), row));
        d.AcceptButton = null;
        Theme.Apply(d);
        string? answer = null;
        ok.Click += (_, _) => { answer = box.Text; d.Close(); };
        box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { answer = box.Text; d.Close(); } };
        d.ShowDialog(owner);
        return answer;
    }

    public static string Human(TimeSpan t)
    {
        t = t.Duration();
        if (t.TotalDays >= 1) return $"{t.TotalDays:0.#} days";
        if (t.TotalHours >= 1) return $"{t.TotalHours:0.#} hours";
        if (t.TotalMinutes >= 1) return $"{t.TotalMinutes:0} minutes";
        return $"{t.TotalSeconds:0} seconds";
    }

    // ---------------------------------------------------------------- several cameras

    /// <summary>
    /// Several cameras at once: new addresses in order ("from .101 up"), or every clock set to this laptop's time.
    /// Returns the cameras that moved (old device, new address).
    /// </summary>
    /// <param name="withLogin">The camera with its saved login, or the typed one when it has none saved.</param>
    public static List<(Device Old, IPAddress New)> Batch(Form owner, IReadOnlyList<CameraTarget> cameras,
        IReadOnlyCollection<IPAddress> taken, bool clocks, Action<string> log, Func<CameraTarget, Credentials?, CameraTarget> withLogin)
    {
        var moved = new List<(Device, IPAddress)>();
        using var f = Dialog(owner, clocks ? "Set the clocks of several cameras" : "Change the IP addresses of several cameras", 860, 640);
        f.FormBorderStyle = FormBorderStyle.Sizable;
        f.MaximizeBox = true;
        var list = Ui.Table(("Camera", 34), ("Now", 16), (clocks ? "Clock" : "New address", 18), ("Result", 32));
        list.CheckBoxes = true;
        list.Dock = DockStyle.Fill;
        foreach (var c in cameras.OrderBy(c => Ipv4.ToUInt(c.Device.Ip)))
            list.Items.Add(new ListViewItem(new[] { c.Name, c.Device.Ip.ToString(), "", "" }) { Tag = c, Checked = true });

        var first = cameras.Select(c => c.Device.Ip).OrderBy(Ipv4.ToUInt).FirstOrDefault();
        var start = Box(first?.ToString() ?? "", 130);
        var mask = Box("255.255.255.0", 130);
        var gw = Box("", 130);
        var fill = new FluentButton { Text = "Fill in", MinimumSize = new Size(70, 30) };
        var user = Box("", 120);
        user.PlaceholderText = "user name";
        var pass = new TextBox { Width = 120, UseSystemPasswordChar = true, PlaceholderText = "password", Margin = new Padding(3, 4, 3, 3) };
        var status = Note("");
        var apply = new FluentButton { Text = clocks ? "Set clocks" : "Change addresses", Primary = true, MinimumSize = new Size(140, 32) };
        var close = new FluentButton { Text = "Close", MinimumSize = new Size(80, 32) };

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        top.Controls.Add(Note(clocks
            ? "Sets each ticked camera's clock to this laptop's time now (over ONVIF). For a lasting fix, point each camera at a time server from its own panel."
            : "Gives the ticked cameras new addresses in order, skipping addresses already in use. Double-click a new address to change it. " +
              "Each camera moves straight away; Camera Finder then finds it at its new address."));
        if (!clocks)
        {
            var plan = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            plan.Controls.AddRange(new Control[] { new Label { Text = "First address", AutoSize = true, Margin = new Padding(0, 9, 4, 0) }, start,
                new Label { Text = "Mask", AutoSize = true, Margin = new Padding(8, 9, 4, 0) }, mask,
                new Label { Text = "Gateway", AutoSize = true, Margin = new Padding(8, 9, 4, 0) }, gw, fill });
            top.Controls.Add(plan);
        }
        var loginRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        loginRow.Controls.AddRange(new Control[] { new Label { Text = "Login (when a camera has none saved)", AutoSize = true, Margin = new Padding(0, 9, 6, 0) }, user, pass });
        top.Controls.Add(loginRow);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var btns = new FlowLayoutPanel { AutoSize = true };
        btns.Controls.AddRange(new Control[] { apply, close });
        bottom.Controls.AddRange(new Control[] { status, btns });
        var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 6) };
        middle.Controls.Add(list);
        f.Controls.Add(middle);
        f.Controls.Add(bottom);
        f.Controls.Add(top);
        Theme.Apply(f);
        close.Click += (_, _) => f.Close();

        void FillIn()
        {
            if (clocks) return;
            var s = Ip(start.Text);
            int? p = ParseMask(mask.Text);
            if (s == null || p == null) { status.ForeColor = Theme.Bad; status.Text = "Enter a valid first address and mask."; return; }
            var ticked = list.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
            // Addresses in use by cameras that are not being moved stay taken; the ticked ones are being freed.
            var movingFrom = ticked.Select(i => ((CameraTarget)i.Tag!).Device.Ip).ToHashSet();
            var plan = AddressPlan.Sequential(s, p.Value, ticked.Count, taken.Where(a => !movingFrom.Contains(a)), Ip(gw.Text));
            for (int i = 0; i < ticked.Count; i++) ticked[i].SubItems[2].Text = i < plan.Count ? plan[i].ToString() : "(no free address)";
            foreach (var i in list.Items.Cast<ListViewItem>().Where(i => !i.Checked)) i.SubItems[2].Text = "";
            status.ForeColor = Theme.TextSecondary;
            status.Text = plan.Count < ticked.Count ? "There are not enough free addresses from that one." : "";
        }
        fill.Click += (_, _) => FillIn();
        list.ItemChecked += (_, _) => FillIn();
        f.Shown += (_, _) => FillIn();
        list.DoubleClick += (_, _) =>
        {
            if (clocks || list.SelectedItems.Count != 1) return;
            var it = list.SelectedItems[0];
            if (Ask(f, $"New address for {it.SubItems[0].Text}:", it.SubItems[2].Text) is { } v && Ip(v) is { } a) it.SubItems[2].Text = a.ToString();
        };

        apply.Click += async (_, _) =>
        {
            var ticked = list.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
            if (ticked.Count == 0) { status.Text = "Tick at least one camera."; return; }
            int? prefix = ParseMask(mask.Text);
            var gateway = Ip(gw.Text);
            if (!clocks)
            {
                if (prefix == null) { status.ForeColor = Theme.Bad; status.Text = "The subnet mask is not valid."; return; }
                var targets = ticked.Select(i => Ip(i.SubItems[2].Text)).ToList();
                if (targets.Any(a => a == null)) { status.ForeColor = Theme.Bad; status.Text = "Every ticked camera needs a new address (press Fill in)."; return; }
                if (targets.Distinct().Count() != targets.Count) { status.ForeColor = Theme.Bad; status.Text = "Two cameras have the same new address."; return; }
                foreach (var a in targets)
                    if (AddressPlan.Problem(a, prefix.Value, gateway) is { } why) { status.ForeColor = Theme.Bad; status.Text = why; return; }
                if (MessageBox.Show(f, $"Change the address of {ticked.Count} camera(s)? They move straight away.", "Change addresses",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }
            var typed = user.Text.Trim().Length > 0 ? new Credentials(user.Text.Trim(), pass.Text) : null;
            apply.Enabled = close.Enabled = false;
            int ok = 0;
            foreach (var it in ticked)
            {
                var t = withLogin((CameraTarget)it.Tag!, typed);
                it.SubItems[3].Text = "Working…";
                it.EnsureVisible();
                OnvifChangeResult r;
                if (clocks)
                    r = await Task.Run(() => OnvifAdmin.SetClockAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source, ClockChange.ToLaptopTime(), CancellationToken.None));
                else
                {
                    var to = Ip(it.SubItems[2].Text)!;
                    if (to.Equals(t.Device.Ip)) { it.SubItems[3].Text = "Already at that address"; ok++; continue; }
                    r = await Task.Run(() => OnvifAdmin.SetAddressAsync(t.Device.Ip, t.OnvifPort, t.Login, t.Source,
                        new AddressChange(to, prefix!.Value, gateway), CancellationToken.None));
                    if (r.Ok) moved.Add((t.Device, to));
                }
                log($"{t.Device.Ip}: {(clocks ? "set clock" : "change address to " + it.SubItems[2].Text)}: {r.Message}");
                it.SubItems[3].Text = r.Message;
                it.ForeColor = r.Ok ? Theme.Good : Theme.Bad;
                if (r.Ok) { ok++; it.Checked = false; }
            }
            status.ForeColor = ok == ticked.Count ? Theme.Good : Theme.Warn;
            status.Text = $"{ok} of {ticked.Count} done." + (ok < ticked.Count ? " The others are still ticked: fix their login and try again." : "");
            apply.Enabled = close.Enabled = true;
        };
        f.ShowDialog(owner);
        return moved;
    }
}
