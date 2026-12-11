using System.Drawing.Drawing2D;
using System.Net;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>What the Bulk operations page needs from the main window.</summary>
internal interface IBulkHost
{
    /// <summary>The devices ticked on the Devices page (or, with none ticked, the cameras found).</summary>
    (IReadOnlyList<Device> Devices, bool Ticked) BulkSelection();
    /// <summary>How to reach a device over ONVIF with its saved login, or null before a scan.</summary>
    (Credentials? Login, IPAddress? Source, int Port)? OnvifTarget(Device d);
    /// <summary>The login of a device changed (its password was changed with the login in use).</summary>
    void LoginChanged(Device d, Credentials login);
    /// <summary>The address and name tools keep their own windows (they ask for the range or the names).</summary>
    Task SequentialAddressesAsync(IReadOnlyList<Device> devices);
    void NameDevices(IReadOnlyList<Device> devices);
}

/// <summary>
/// Bulk operations: one change to many cameras, one at a time, with a row per camera that says how it went. Changes
/// that interrupt recording (restart, new passwords) ask first, with the cameras listed and a box to tick.
/// </summary>
internal sealed class BulkPage : Page
{
    private sealed record Op(string Id, string Name, bool Disruptive, string Confirm, string Button);

    private static readonly Op[] Ops =
    {
        new("ip", "Sequential IP assignment", true, "Each camera moves to its new address and restarts its network. Recording stops for a moment.", "Choose addresses…"),
        new("clock", "Synchronize clocks", false, "Each camera's clock is set to this laptop's time.", "Sync clocks"),
        new("password", "Change passwords", true, "Recorders and software that log in to these cameras need the new password too, or they stop recording.", "Change passwords…"),
        new("restart", "Restart devices", true, "These cameras go offline for about a minute. The recorder does not record them during that time.", "Restart"),
        new("names", "Update device names", false, "Names are saved in Camera Finder (for the list and the service report). The cameras are not changed.", "Name cameras…"),
    };

    private enum RowState { Queued, Running, Done, Failed, Skipped }
    private sealed class Row
    {
        public required Device Device { get; init; }
        public RowState State { get; set; }
        public string Result { get; set; } = "";
        public required ListViewItem Item { get; init; }
    }

    private readonly IShell _shell;
    private readonly IBulkHost _host;
    private Op _op = Ops[1];
    private readonly List<Row> _rows = new();
    private CancellationTokenSource? _cts;
    private bool _paused;
    private bool _running;

    private readonly StepChips _steps = new() { Dock = DockStyle.Top, Height = 34 };
    private readonly JobCard _job = new() { Dock = DockStyle.Top, Height = 172 };
    private readonly FluentListView _list = Ui.Table(("Device", 20), ("Model", 16), ("IP address", 15), ("Progress", 11), ("Result", 38));
    private readonly OpList _ops = new() { Dock = DockStyle.Top, Height = 64 + Ops.Length * 40 };
    private readonly FluentCard _confirm = new() { Dock = DockStyle.Top, AutoSize = false, Height = 300, ColumnCount = 1, Padding = new Padding(16, 14, 16, 14) };
    private readonly Label _confirmTitle = new() { AutoSize = true, Font = Theme.BodyStrong, Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _confirmText = new() { AutoSize = true, MaximumSize = new Size(300, 0), Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _confirmList = new() { AutoSize = true, MaximumSize = new Size(300, 0), Tag = "secondary", Margin = new Padding(0, 0, 0, 8) };
    private readonly CheckBox _understood = new() { AutoSize = true, MaximumSize = new Size(300, 0), Text = "I understand recording may pause for these cameras" };
    private readonly FluentButton _run = new() { Text = "Run", Primary = true, MinimumSize = new Size(120, 34) };
    private readonly FluentButton _cancel = new() { Text = "Cancel", MinimumSize = new Size(90, 34) };

    public override string Title => "Bulk operations";
    public override string NavTitle => "Bulk Operations";
    public override string Glyph => "bulk";
    public override string Subtitle => "Apply one change to many devices. Disruptive actions always ask first.";

    public BulkPage(IShell shell, IBulkHost host)
    {
        _shell = shell;
        _host = host;
        var change = Ui.Btn("Change selection");
        change.Click += (_, _) => _shell.ShowDevicesToTick();
        Buttons.Add(change);

        _list.ChipColumn = 4;
        _list.Chip = item => item.Tag is Row r ? r.State switch
        {
            RowState.Done => ("Done", Theme.Tone.Ok, false),
            RowState.Running => ("Running", Theme.Tone.Info, false),
            RowState.Failed => ("Failed", Theme.Tone.Crit, false),
            RowState.Skipped => ("Skipped", Theme.Tone.Warn, false),
            _ => ("Queued", Theme.Tone.Unk, false),
        } : null;
        _list.ChipWithText = true;
        _list.StrongColumns = new HashSet<int> { 0 };
        _list.MonoColumns = new HashSet<int> { 2 };
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, 42) };
        _list.EmptyText = "No cameras selected. Tick cameras on the Devices page, then come back here.";
        _list.ShowItemToolTips = true;
        _list.DrawProgress = (g, item, r) =>
        {
            if (item.Tag is not Row row) return;
            var bar = new RectangleF(r.X, r.Y + r.Height / 2f - 2, Math.Min(56, r.Width - 4), 4);
            using (var b = new SolidBrush(Theme.Tile)) g.FillRectangle(b, bar);
            float pct = row.State switch { RowState.Done or RowState.Failed or RowState.Skipped => 1f, RowState.Running => 0.5f, _ => 0f };
            var tone = row.State switch { RowState.Failed => Theme.Tone.Crit, RowState.Skipped => Theme.Tone.Warn, RowState.Running => Theme.Tone.Info, _ => Theme.Tone.Ok };
            if (pct > 0) using (var b = new SolidBrush(Theme.ToneDot(tone))) g.FillRectangle(b, bar.X, bar.Y, bar.Width * pct, bar.Height);
        };
        _list.ProgressColumn = 3;

        _ops.Items = Ops.Select(o => (o.Name, o.Disruptive)).ToList();
        _ops.Selected = 1;
        _ops.Picked += i => { if (!_running) { _op = Ops[i]; Prepare(); } else _ops.Selected = Array.IndexOf(Ops, _op); };

        _job.Pause.Click += (_, _) => { _paused = !_paused; _job.Pause.Text = _paused ? "Resume" : "Pause"; };
        _job.CancelRest.Click += (_, _) => _cts?.Cancel();

        _confirm.Controls.Add(_confirmTitle);
        _confirm.Controls.Add(_confirmText);
        _confirm.Controls.Add(_confirmList);
        _confirm.Controls.Add(_understood);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(_run);
        buttons.Controls.Add(_cancel);
        _confirm.Controls.Add(buttons);
        _understood.CheckedChanged += (_, _) => _run.Enabled = !_op.Disruptive || _understood.Checked;
        _run.Click += async (_, _) => await RunAsync();
        _cancel.Click += (_, _) => { _understood.Checked = false; _shell.ShowDevicesToTick(); };

        var right = new Panel { Dock = DockStyle.Right, Width = 340, Padding = new Padding(16, 0, 0, 0) };
        Lay.Stack(right, _ops, Lay.Gap(14), _confirm);
        var left = new Panel { Dock = DockStyle.Fill };
        Lay.Stack(left, _job, Lay.Gap(14), Lay.ListCard(_list));
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(left);
        body.Controls.Add(right);
        Lay.Stack(this, _steps, Lay.Gap(10), body);
    }

    public override void Activated() { if (!_running) Prepare(); }

    /// <summary>The selection and the chosen operation, ready to run.</summary>
    private void Prepare()
    {
        var (devices, ticked) = _host.BulkSelection();
        var cams = devices.Where(d => d.Kind == DeviceKind.Camera).ToList();
        _rows.Clear();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var d in cams)
        {
            var item = Ui.Item(null, _shell.NameOf(d), d.Model ?? "", d.Ip.ToString(), "", "");
            var row = new Row { Device = d, Item = item };
            item.Tag = row;
            _rows.Add(row);
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        string what = cams.Count == 0 ? "No cameras selected" : ticked ? $"{cams.Count} selected camera{(cams.Count == 1 ? "" : "s")}" : $"All {cams.Count} cameras found";
        _steps.Steps = new[] { (what, cams.Count > 0), (_op.Name, true), (_op.Disruptive ? "Confirm below" : "Ready", false) };
        _steps.Invalidate();
        _job.Title = _op.Name;
        _job.Disruptive = _op.Disruptive;
        _job.Facts = Facts(cams);
        _job.Summary = cams.Count == 0 ? "Tick cameras on the Devices page (or leave none ticked to use every camera found)." : $"{cams.Count} queued";
        _job.Progress = 0;
        _job.Pause.Visible = _job.CancelRest.Visible = false;
        _job.Invalidate();
        _confirmTitle.Text = _op.Disruptive ? $"Next: {_op.Name.ToLowerInvariant()} on {cams.Count} camera{(cams.Count == 1 ? "" : "s")}?" : $"{_op.Name} on {cams.Count} camera{(cams.Count == 1 ? "" : "s")}";
        _confirmText.Text = _op.Confirm;
        _confirmList.Text = string.Join("\n", cams.Take(6).Select(d => $"•  {_shell.NameOf(d)} · {d.Ip}")) + (cams.Count > 6 ? $"\n   and {cams.Count - 6} more" : "");
        _understood.Visible = _op.Disruptive;
        _understood.Checked = false;
        _run.Text = _op.Id is "restart" ? $"Restart {cams.Count} camera{(cams.Count == 1 ? "" : "s")}" : _op.Button;
        _run.Danger = _op.Disruptive;
        _run.Primary = !_op.Disruptive;
        _run.Enabled = cams.Count > 0 && (!_op.Disruptive || _understood.Checked);
        _confirm.Height = 190 + Math.Min(cams.Count, 7) * 19 + (_op.Disruptive ? 40 : 0);
    }

    private (string Caption, string Value)[] Facts(List<Device> cams) => _op.Id switch
    {
        "ip" => new[] { ("Range", "You choose it next"), ("Order", "As listed"), ("Safety", "Skips addresses in use"), ("Method", "ONVIF, saved logins") },
        "clock" => new[] { ("Time", "This laptop's clock"), ("Now", DateTime.Now.ToString("HH:mm:ss")), ("Method", "ONVIF, saved logins"), ("Safety", "One at a time") },
        "password" => new[] { ("User", "You choose it next"), ("Rules", "8+ letters and digits"), ("Method", "ONVIF, saved logins"), ("Safety", "One at a time") },
        "restart" => new[] { ("Downtime", "About a minute each"), ("Method", "ONVIF, saved logins"), ("Order", "As listed"), ("Safety", "One at a time") },
        _ => new[] { ("Saved in", "Camera Finder"), ("Cameras", "Not changed"), ("Used by", "List and report"), ("Count", cams.Count.ToString()) },
    };

    private async Task RunAsync()
    {
        var cams = _rows.Select(r => r.Device).ToList();
        if (cams.Count == 0 || _running) return;
        if (_op.Id == "ip") { await _host.SequentialAddressesAsync(cams); Prepare(); return; }
        if (_op.Id == "names") { _host.NameDevices(cams); Prepare(); return; }
        string? user = null, password = null;
        if (_op.Id == "password")
        {
            if (FindForm() is not { } owner || NewPasswordDialog.Ask(owner, cams.Count) is not { } ask) return;
            (user, password) = ask;
        }
        _running = true;
        _paused = false;
        _cts = new CancellationTokenSource();
        _run.Enabled = false;
        _job.Pause.Visible = _job.CancelRest.Visible = true;
        _job.Pause.Text = "Pause";
        _steps.Steps = new[] { (_steps.Steps[0].Text, true), (_op.Name, true), ("Running", false) };
        _steps.Invalidate();
        var ct = _cts.Token;
        try
        {
            foreach (var row in _rows)
            {
                while (_paused && !ct.IsCancellationRequested) await Task.Delay(300);
                if (ct.IsCancellationRequested) { Set(row, RowState.Skipped, "Cancelled before it started"); continue; }
                Set(row, RowState.Running, "Working…");
                if (_host.OnvifTarget(row.Device) is not { } t) { Set(row, RowState.Failed, "Run a scan first"); continue; }
                if (t.Login == null) { Set(row, RowState.Skipped, "No saved login: log in on the camera's page first"); continue; }
                var d = row.Device;
                OnvifChangeResult r;
                try
                {
                    r = _op.Id switch
                    {
                        "clock" => await Task.Run(() => OnvifAdmin.SetClockAsync(d.Ip, t.Port, t.Login, t.Source, ClockChange.ToLaptopTime(), ct)),
                        "restart" => await Task.Run(() => OnvifAdmin.RebootAsync(d.Ip, t.Port, t.Login, t.Source, ct)),
                        _ => await Task.Run(() => OnvifAdmin.SetPasswordAsync(d.Ip, t.Port, t.Login, t.Source, user!, password!, ct)),
                    };
                }
                catch (OperationCanceledException) { Set(row, RowState.Skipped, "Cancelled"); continue; }
                catch (Exception ex) { r = new OnvifChangeResult(false, ex.Message); }
                if (r.Ok && _op.Id == "password" && t.Login.User == user) _host.LoginChanged(d, new Credentials(user!, password!));
                Set(row, r.Ok ? RowState.Done : RowState.Failed, r.Message);
                // Worded like the other tools, so the service report and the change history pick it up.
                _shell.Log(_op.Id switch
                {
                    "clock" => $"{d.Ip}: set clock (to this laptop's time): {r.Message}",
                    "restart" => $"{d.Ip}: restart: {r.Message}",
                    _ => $"{d.Ip}: change password of \"{user}\": {r.Message}",
                });
            }
        }
        finally
        {
            _running = false;
            _cts = null;
            _job.Pause.Visible = _job.CancelRest.Visible = false;
            _steps.Steps = new[] { (_steps.Steps[0].Text, true), (_op.Name, true), ("Finished", true) };
            _steps.Invalidate();
            _run.Enabled = true;
            _understood.Checked = false;
        }
    }

    private void Set(Row row, RowState state, string result)
    {
        row.State = state;
        row.Result = result;
        row.Item.SubItems[4].Text = result;
        row.Item.ToolTipText = result;
        _list.Invalidate(row.Item.Bounds);
        int done = _rows.Count(r => r.State == RowState.Done), failed = _rows.Count(r => r.State == RowState.Failed),
            skipped = _rows.Count(r => r.State == RowState.Skipped), running = _rows.Count(r => r.State == RowState.Running),
            queued = _rows.Count(r => r.State == RowState.Queued);
        _job.Summary = string.Join(" · ", new[]
        {
            $"{done} done", running > 0 ? $"{running} running" : null, queued > 0 ? $"{queued} queued" : null,
            skipped > 0 ? $"{skipped} skipped" : null, failed > 0 ? $"{failed} failed" : null,
        }.Where(x => x != null));
        _job.Failed = failed > 0;
        _job.Progress = (float)(done + failed + skipped) / Math.Max(1, _rows.Count);
        _job.Invalidate();
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>"✓ 8 cameras  ✓ Sync clocks  Running": where the job is.</summary>
    private sealed class StepChips : Control
    {
        public (string Text, bool Done)[] Steps { get; set; } = Array.Empty<(string, bool)>();

        public StepChips() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int x = 0;
            for (int i = 0; i < Steps.Length; i++)
            {
                var (text, done) = Steps[i];
                bool current = !done && Steps.Take(i).All(s => s.Done);
                string t = done ? "✓ " + text : text;
                var font = current ? Theme.BodyStrong : Theme.Body;
                int w = TextRenderer.MeasureText(g, t, font).Width + 22;
                var box = new RectangleF(x + 0.5f, 2.5f, w, Height - 6);
                using (var path = Theme.RoundedRect(box, 6))
                {
                    using var b = new SolidBrush(current ? Theme.SelectedRow : Theme.Card);
                    g.FillPath(b, path);
                    using var p = new Pen(current ? Theme.Accent : Theme.CardBorder);
                    g.DrawPath(p, path);
                }
                TextRenderer.DrawText(g, t, font, Rectangle.Round(box), done ? Theme.Good : Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x += w + 10;
            }
        }
    }

    /// <summary>The job: its name, Pause / Cancel remaining, four facts, and the progress.</summary>
    private sealed class JobCard : Panel
    {
        public string Title { get; set; } = "";
        public bool Disruptive { get; set; }
        public (string Caption, string Value)[] Facts { get; set; } = Array.Empty<(string, string)>();
        public string Summary { get; set; } = "";
        public bool Failed { get; set; }
        public float Progress { get; set; }
        public FluentButton Pause { get; } = new() { Text = "Pause", MinimumSize = new Size(80, 32), Visible = false };
        public FluentButton CancelRest { get; } = new() { Text = "Cancel remaining", MinimumSize = new Size(130, 32), Visible = false };

        public JobCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            var flow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.Transparent, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            flow.Controls.Add(CancelRest);
            flow.Controls.Add(Pause);
            Controls.Add(flow);
            Resize += (_, _) => flow.Location = new Point(Width - flow.Width - 14, 12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Theme.CardBorder);
                g.DrawPath(p, path);
            }
            int tw = TextRenderer.MeasureText(g, Title, Theme.Subtitle).Width;
            TextRenderer.DrawText(g, Title, Theme.Subtitle, new Rectangle(18, 14, tw + 4, 30), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            if (Disruptive) Theme.DrawChip(g, "Disruptive", new Point(18 + tw + 10, 18), 22, Theme.Tone.Warn);
            int n = Math.Max(1, Facts.Length), gap = 8, w = (Width - 36 - gap * (n - 1)) / n;
            for (int i = 0; i < Facts.Length; i++)
            {
                var box = new Rectangle(18 + i * (w + gap), 56, w, 62);
                using (var path = Theme.RoundedRect(box, 8))
                using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x22, 0x2D, 0x3B) : Theme.Tile)) g.FillPath(b, path);
                TextRenderer.DrawText(g, Facts[i].Caption.ToUpperInvariant(), Theme.Caption, new Rectangle(box.X + 12, box.Y + 10, box.Width - 20, 16), Theme.TextSecondary, TextFormatFlags.Left);
                TextRenderer.DrawText(g, Facts[i].Value, Theme.Body, new Rectangle(box.X + 12, box.Y + 28, box.Width - 20, 30), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            }
            int sw = TextRenderer.MeasureText(g, Summary, Theme.Small).Width + 8;
            var bar = new RectangleF(18, 140, Math.Max(40, Width - 36 - sw - 14), 6);
            using (var path = Theme.RoundedRect(bar, 3))
            using (var b = new SolidBrush(Theme.Tile)) g.FillPath(b, path);
            if (Progress > 0)
                using (var path = Theme.RoundedRect(new RectangleF(bar.X, bar.Y, Math.Max(6, bar.Width * Progress), bar.Height), 3))
                using (var b = new SolidBrush(Theme.ToneDot(Theme.Tone.Info))) g.FillPath(b, path);
            TextRenderer.DrawText(g, Summary, Theme.Small, new Rectangle(Width - 18 - sw, 130, sw, 26), Failed ? Theme.Bad : Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>The operations, one per line, the chosen one outlined; "Disruptive" on those that interrupt recording.</summary>
    private sealed class OpList : Control
    {
        public List<(string Name, bool Disruptive)> Items { get; set; } = new();
        public int Selected { get; set; }
        public event Action<int>? Picked;
        private int _hover = -1;

        public OpList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        private Rectangle Box(int i) => new(14, 48 + i * 40, Width - 28, 36);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Enumerable.Range(0, Items.Count).FirstOrDefault(i => Box(i).Contains(e.Location), -1);
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int i = Enumerable.Range(0, Items.Count).FirstOrDefault(k => Box(k).Contains(e.Location), -1);
            if (i < 0) return;
            Selected = i;
            Invalidate();
            Picked?.Invoke(i);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
            {
                using var b = new SolidBrush(Theme.Card);
                g.FillPath(b, path);
                using var p = new Pen(Theme.CardBorder);
                g.DrawPath(p, path);
            }
            TextRenderer.DrawText(g, "Operations", Theme.BodyStrong, new Rectangle(16, 14, Width - 32, 24), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            for (int i = 0; i < Items.Count; i++)
            {
                var box = Box(i);
                if (i == Selected || i == _hover)
                    using (var path = Theme.RoundedRect(box, 7))
                    {
                        using var b = new SolidBrush(i == Selected ? Theme.SelectedRow : Theme.RowHover);
                        g.FillPath(b, path);
                        if (i == Selected) { using var p = new Pen(Theme.Accent); g.DrawPath(p, path); }
                    }
                TextRenderer.DrawText(g, Items[i].Name, Theme.Body, new Rectangle(box.X + 12, box.Y, box.Width - 110, box.Height), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                if (Items[i].Disruptive)
                {
                    int w = TextRenderer.MeasureText(g, "Disruptive", Theme.ChipFont).Width + 16;
                    Theme.DrawChip(g, "Disruptive", new Point(box.Right - w - 10, box.Y + 7), 22, Theme.Tone.Warn);
                }
            }
        }
    }
}
