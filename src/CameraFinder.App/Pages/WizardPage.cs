using System.Drawing.Drawing2D;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// The new installation wizard: the usual steps for freshly installed cameras, one at a time, with a stepper on top.
/// Each step uses the same tools as the rest of the app (address tool, clocks, passwords, names, site, report), and
/// every step can be skipped.
/// </summary>
internal sealed class WizardPage : Page
{
    private sealed record Step(string Name, string Title, string What, string Why, string? Action);

    private static readonly Step[] Steps =
    {
        new("Discover new cameras", "Discover new cameras",
            "Plug the laptop into the new cameras' switch and scan. Cameras still on their factory addresses are found too (in any range).",
            "A scan finds every camera on the switch, also those on the same factory address, and lists each one by its MAC.", "Scan network"),
        new("Choose cameras", "Choose the new cameras",
            "Tick the cameras that belong to this installation. Every later step works on these.",
            "Existing cameras on the same switch are left alone: only what you tick here is changed.", null),
        new("Assign IP addresses", "Assign IP addresses",
            "Give each camera its own address on the customer's camera network, so the recorder can reach it. The address tool skips addresses in use.",
            "Cameras ship with the same default address. Until each has its own, they fight over it and only one can be seen at a time.", "Open the address tool…"),
        new("Synchronize time", "Synchronize time",
            "Set each camera's clock to this laptop's time (or to the site's time server in the camera's own settings).",
            "Recordings are searched by time. A camera whose clock is off records at the wrong time and is hard to find later.", "Sync clocks"),
        new("Set passwords", "Set passwords",
            "Replace the default or temporary password on every camera with the site's password.",
            "Default passwords are the most common way into a camera. The recorder needs the new password too.", "Change passwords…"),
        new("Name cameras", "Name cameras",
            "Give each camera a name that says where it is (\"Dock Door 1\"). Names show in the list and the report.",
            "A name that says where the camera is saves the next technician from opening every camera to find one.", "Name cameras…"),
        new("Verify video", "Verify video",
            "Open each camera's live view and check the picture: aim, focus and that it plays.",
            "A camera that answers is not yet a camera that records. Seeing the picture is the only proof.", "Open live view"),
        new("Save to the site", "Save to the customer site",
            "Save the cameras to the customer's site, so the next visit recognizes them.",
            "The next visit then shows which cameras are new, missing or moved.", "Save to the site"),
        new("Installation report", "Installation report",
            "Make the report for the customer: the cameras, their addresses and what was done.",
            "The report is the proof of what was installed, and the starting point for the next service visit.", "Make the report…"),
    };

    private readonly IShell _shell;
    private readonly Func<IReadOnlyList<Device>, NewInstallSteps> _stepsFor;
    private readonly HashSet<string> _chosen = new();
    private readonly bool[] _done = new bool[Steps.Length];
    private int _at;
    private DateTime? _started;

    private readonly Stepper _stepper = new() { Dock = DockStyle.Top, Height = 98 };
    private readonly Label _stepOf = new() { AutoSize = true, Font = Theme.Caption, Tag = "secondary", Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _title = new() { AutoSize = true, Font = Theme.Subtitle, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _what = new() { AutoSize = true, MaximumSize = new Size(720, 0), Margin = new Padding(0, 0, 0, 12) };
    private readonly FluentButton _action = new() { Primary = true, MinimumSize = new Size(180, 36) };
    private readonly Label _actionNote = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(12, 10, 0, 0) };
    private readonly FluentListView _list = Ui.Table(("Camera", 26), ("MAC address", 20), ("IP address", 17), ("Model", 17), ("Status", 20));
    private readonly Label _whyText = new() { AutoSize = true, MaximumSize = new Size(270, 0), Margin = new Padding(0, 6, 0, 0) };
    private readonly Label _soFar = new() { AutoSize = true, MaximumSize = new Size(270, 0), Margin = new Padding(0, 6, 0, 0) };
    private readonly FluentButton _back = new() { Text = "Back", Icon = "back", MinimumSize = new Size(120, 36) };
    private readonly FluentButton _next = new() { Primary = true, MinimumSize = new Size(200, 36) };
    private readonly Label _footer = new() { AutoSize = true, Tag = "secondary", Anchor = AnchorStyles.None };

    public override string Title => "New installation wizard";
    public override string NavTitle => "Installation Wizard";
    public override string Glyph => "wizard";
    public override string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (_shell.CurrentSite is { } site) parts.Add(site.Name);
            parts.Add(_chosen.Count == 0 ? "no cameras chosen yet" : $"{_chosen.Count} new camera{(_chosen.Count == 1 ? "" : "s")}");
            if (_started is { } t) parts.Add($"started {t:HH:mm}");
            return string.Join(" · ", parts);
        }
    }

    public WizardPage(IShell shell, Func<IReadOnlyList<Device>, NewInstallSteps> stepsFor)
    {
        _shell = shell;
        _stepsFor = stepsFor;
        var restart = Ui.Btn("Start over");
        restart.Click += (_, _) => { Array.Clear(_done); _chosen.Clear(); _started = null; Go(0); };
        Buttons.Add(restart);

        _stepper.Names = Steps.Select(s => s.Name).ToArray();
        _stepper.Picked += Go;

        _list.TickColumn = 0;
        _list.Ticked = item => item.Tag is Device d && _chosen.Contains(d.Ip.ToString());
        _list.MonoColumns = new HashSet<int> { 1, 2 };
        _list.StrongColumns = new HashSet<int> { 0 };
        _list.ChipColumn = 4;
        _list.Chip = item => item.Tag is Device d ? ChipFor(d) : null;
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, 40) };
        _list.EmptyText = "No cameras found yet. Scan first (step 1).";
        _list.MouseClick += (_, e) =>
        {
            if (_list.GetItemAt(e.X, e.Y)?.Tag is not Device d) return;
            if (_at == 1 || _list.TickHit(e.Location)) { Toggle(d); return; }
            if (_at == 6) _ = _shell.RunDeviceToolAsync(d, DeviceTool.LiveView);
        };

        _action.Click += async (_, _) => await RunStepAsync();
        _back.Click += (_, _) => Go(Math.Max(0, _at - 1));
        _next.Click += (_, _) => { _done[_at] = _done[_at] || _at == 1 && _chosen.Count > 0; Go(Math.Min(Steps.Length - 1, _at + 1)); };

        // The step: its number, title, what to do, the button, and the cameras.
        var head = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var actionRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 14) };
        actionRow.Controls.AddRange(new Control[] { _action, _actionNote });
        head.Controls.AddRange(new Control[] { _stepOf, _title, _what, actionRow });
        var stepCard = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 18) };
        var listCard = Layout.ListCard(_list);
        Layout.Stack(stepCard, head, listCard);
        var stepFrame = new FluentCard { Dock = DockStyle.Fill, RowCount = 1, Padding = new Padding(1) };
        stepFrame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stepFrame.Controls.Add(stepCard, 0, 0);

        // Beside it: why the step matters, and what is done so far.
        var why = SideCard("Why this matters", _whyText);
        var soFar = SideCard("So far", _soFar);
        var note = SideCard(null, new Label { AutoSize = true, MaximumSize = new Size(270, 0), Tag = "secondary",
            Text = "Progress is kept while Camera Finder is open. Every step uses the same tools as the Devices page, so you can also do a step there." });
        var side = new Panel { Dock = DockStyle.Right, Width = 320, Padding = new Padding(16, 0, 0, 0) };
        Layout.Stack(side, why, Layout.Gap(12), soFar, Layout.Gap(12), note);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(stepFrame);
        body.Controls.Add(side);

        // Back, where you are, Continue.
        var foot = new FluentCard { Dock = DockStyle.Bottom, Height = 64, ColumnCount = 3, RowCount = 1, Padding = new Padding(14, 12, 14, 12), Margin = Padding.Empty };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foot.Controls.Add(_back, 0, 0);
        foot.Controls.Add(_footer, 1, 0);
        foot.Controls.Add(_next, 2, 0);

        var gapBottom = Layout.Gap(14);
        gapBottom.Dock = DockStyle.Bottom;
        Controls.Add(body);
        Controls.Add(Layout.Gap(14));
        Controls.Add(_stepper);
        Controls.Add(gapBottom);
        Controls.Add(foot);
    }

    private static FluentCard SideCard(string? title, Control content)
    {
        var card = new FluentCard { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(16, 14, 16, 14) };
        if (title != null) card.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.BodyStrong, Margin = Padding.Empty });
        card.Controls.Add(content);
        return card;
    }

    public override void Activated()
    {
        _started ??= DateTime.Now;
        Go(_at);
    }

    private List<Device> Cameras() => _shell.ScannedDevices.Where(d => d.Kind == DeviceKind.Camera && d.Category != DeviceCategory.Recorder)
        .OrderBy(d => d.Ip.GetAddressBytes(), Comparer<byte[]>.Create((a, b) => a.Zip(b, (x, y) => x.CompareTo(y)).FirstOrDefault(c => c != 0))).ToList();

    private List<Device> Chosen() => Cameras().Where(d => _chosen.Contains(d.Ip.ToString())).ToList();

    private void Toggle(Device d)
    {
        if (!_chosen.Remove(d.Ip.ToString())) _chosen.Add(d.Ip.ToString());
        _list.Invalidate();
        Fill();
    }

    private (string, Theme.Tone, bool)? ChipFor(Device d)
    {
        if (_at <= 1) return _chosen.Contains(d.Ip.ToString()) ? ("New", Theme.Tone.Info, false) : ("Not in this install", Theme.Tone.Unk, false);
        if (d.ConflictingMacs.Count > 0) return ("Same address as another", Theme.Tone.Crit, false);
        if (d.UnreachableReason != null) return ("Not reachable", Theme.Tone.Warn, false);
        return _done[_at] ? ("Done", Theme.Tone.Ok, false) : ("Ready", Theme.Tone.Ok, false);
    }

    /// <summary>Shows a step.</summary>
    private void Go(int step)
    {
        _at = step;
        var s = Steps[step];
        _stepper.Current = step;
        _stepper.Done = _done;
        _stepper.Invalidate();
        _stepOf.Text = $"STEP {step + 1} OF {Steps.Length}";
        _title.Text = s.Title;
        _what.Text = s.What;
        _whyText.Text = s.Why;
        _action.Visible = s.Action != null;
        _action.Text = s.Action ?? "";
        _action.Icon = step == 0 ? "refresh" : null;
        _back.Visible = step > 0;
        _back.Text = step > 0 ? "Back: " + Steps[step - 1].Name : "Back";
        _next.Text = step < Steps.Length - 1 ? "Continue: " + Steps[step + 1].Name + "  →" : "Finish";
        _next.Visible = step < Steps.Length - 1;
        _footer.Text = $"Step {step + 1} of {Steps.Length}";
        Fill();
        HeaderChanged();
    }

    private void Fill()
    {
        var cams = _at <= 1 ? Cameras() : Chosen();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var d in cams)
        {
            string mac, model;
            lock (d) { mac = d.Mac ?? ""; model = string.Join(" ", new[] { d.Vendor, d.Model }.Where(x => !string.IsNullOrWhiteSpace(x))); }
            _list.Items.Add(Ui.Item(d, _shell.NameOf(d), mac, d.Ip.ToString(), model, ""));
        }
        _list.EndUpdate();
        _actionNote.Text = _at switch
        {
            0 => _shell.ScannedDevices.Count == 0 ? "" : $"{Cameras().Count} cameras found in the last scan",
            1 => $"{_chosen.Count} chosen · click a camera to tick it",
            6 => "Or click a camera to open its live view",
            _ when _at >= 2 && _chosen.Count == 0 => "Choose the cameras first (step 2)",
            _ => _done[_at] ? "Done. Run it again if something changed." : "",
        };
        _action.Enabled = _at == 0 || _at == 1 || _chosen.Count > 0;
        var lines = new List<string>();
        for (int i = 0; i < Steps.Length; i++)
            if (_done[i]) lines.Add("✓ " + (i == 0 ? $"{Cameras().Count} cameras found" : i == 1 ? $"{_chosen.Count} cameras chosen" : Steps[i].Name));
        if (_at == 1 && _chosen.Count > 0 && !_done[1]) lines.Add($"{_chosen.Count} cameras ticked");
        lines.Add("Next: " + (Array.FindIndex(_done, d => !d) is var next && next >= 0 ? Steps[next].Name : "nothing left"));
        _soFar.Text = string.Join("\n", lines);
    }

    private async Task RunStepAsync()
    {
        var cams = Chosen();
        try
        {
            switch (_at)
            {
                case 0:
                    await _shell.ScanAsync();
                    _shell.ShowPage(this);
                    _done[0] = _shell.ScannedDevices.Count > 0;
                    break;
                case 6:
                    if (cams.FirstOrDefault() is { } first) await _shell.RunDeviceToolAsync(first, DeviceTool.LiveView);
                    _done[6] = true;
                    break;
                default:
                    if (cams.Count == 0) return;
                    var steps = _stepsFor(cams);
                    var run = _at switch
                    {
                        2 => steps.Addresses, 3 => steps.Clocks, 4 => steps.Passwords, 5 => steps.Names, 7 => steps.FileUnderSite, _ => steps.Report,
                    };
                    await run();
                    _done[_at] = true;
                    break;
            }
        }
        catch (Exception ex) { _shell.Log($"{Steps[_at].Name}: {ex.Message}"); }
        // The address step moves cameras: keep the chosen ones by their new address (same MAC).
        var byMac = _shell.ScannedDevices.Where(d => d.Mac != null).GroupBy(d => d.Mac!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        foreach (var d in cams)
            if (d.Mac != null && byMac.TryGetValue(d.Mac, out var now) && !now.Ip.Equals(d.Ip)) { _chosen.Remove(d.Ip.ToString()); _chosen.Add(now.Ip.ToString()); }
        Go(_at);
    }

    /// <summary>Nine numbered circles joined by lines: done ones ticked, the current one filled, each clickable.</summary>
    private sealed class Stepper : Control
    {
        public string[] Names { get; set; } = Array.Empty<string>();
        public bool[] Done { get; set; } = Array.Empty<bool>();
        public int Current { get; set; }
        public event Action<int>? Picked;

        public Stepper()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        private float Slot => Names.Length == 0 ? 1 : (Width - 36f) / Names.Length;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int i = (int)((e.X - 18) / Slot);
            if (i >= 0 && i < Names.Length) Picked?.Invoke(i);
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
            float slot = Slot;
            const float r = 12, cy = 30;
            for (int i = 0; i < Names.Length; i++)
            {
                float cx = 18 + i * slot + r;
                bool done = i < Done.Length && Done[i], current = i == Current;
                if (i < Names.Length - 1)
                {
                    using var line = new Pen(done ? Theme.ToneDot(Theme.Tone.Ok) : Theme.CardBorder, 2);
                    g.DrawLine(line, cx + r + 6, cy, cx + slot - r - 6, cy);
                }
                var circle = new RectangleF(cx - r, cy - r, 2 * r, 2 * r);
                if (current)
                {
                    using var halo = new SolidBrush(Color.FromArgb(70, Theme.Accent));
                    g.FillEllipse(halo, RectangleF.Inflate(circle, 4, 4));
                }
                using (var b = new SolidBrush(done ? Theme.ToneDot(Theme.Tone.Ok) : current ? Theme.Accent : Theme.Card)) g.FillEllipse(b, circle);
                if (!done && !current) { using var p = new Pen(Theme.ControlBorder, 1.4f); g.DrawEllipse(p, circle); }
                if (done) SvgIcon.Draw(g, "check", RectangleF.Inflate(circle, -6, -6), Color.White, 2.4f);
                else TextRenderer.DrawText(g, (i + 1).ToString(), Theme.ChipFont, Rectangle.Round(circle), current ? Color.White : Theme.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Names[i], current ? Theme.BodyStrong : Theme.Small, new Rectangle((int)(cx - r), 50, (int)slot - 6, 40),
                    current ? Theme.Text : Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }
    }
}
