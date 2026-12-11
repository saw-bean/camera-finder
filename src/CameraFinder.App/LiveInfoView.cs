using System.Drawing.Drawing2D;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Beside the live picture: the stream as it arrives (resolution, codec, frame rate against what the camera is set to,
/// bitrate, key frames, loss), the camera (from ONVIF), and a commissioning checklist the technician ticks off.
/// Nothing here is estimated: a value that is not known yet says so.
/// </summary>
internal sealed class LiveInfoView : FlowLayoutPanel
{
    private readonly Banner _warning = new() { Icon = "warning", Tone = Theme.Tone.Warn, Height = 64, Visible = false, Dock = DockStyle.None };
    private readonly TableLayoutPanel _stream = Pairs();
    private readonly TableLayoutPanel _camera = Pairs();
    private readonly CheckedListBox _checklist = new() { BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false, Height = 120 };
    private static readonly string[] ChecklistItems = { "Focus set", "Field of view matches the plan", "Recording on the recorder", "Night image checked", "Snapshot saved" };
    /// <summary>Ticks per device (by MAC or address), kept while Camera Finder is open.</summary>
    private static readonly Dictionary<string, bool[]> Ticks = new(StringComparer.OrdinalIgnoreCase);
    private string? _key;
    private bool _filling;

    public LiveInfoView()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoScroll = true;
        Width = 320;
        foreach (var t in ChecklistItems) _checklist.Items.Add(t);
        _checklist.ItemCheck += (_, e) =>
        {
            if (_filling || _key == null) return;
            if (!Ticks.TryGetValue(_key, out var ticks)) Ticks[_key] = ticks = new bool[ChecklistItems.Length];
            ticks[e.Index] = e.NewValue == CheckState.Checked;
        };
        Controls.Add(_warning);
        Controls.Add(Card("Stream information", _stream));
        Controls.Add(Card("Camera", _camera));
        Controls.Add(Card("Commissioning checklist", _checklist, new Label { Text = "Kept while Camera Finder is open.", AutoSize = true, Tag = "secondary", Font = Theme.Small }));
        Resize += (_, _) => { foreach (Control c in Controls) c.Width = ClientSize.Width - 4; };
    }

    private static TableLayoutPanel Pairs()
    {
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }

    private static FluentCard Card(string title, params Control[] content)
    {
        var card = new FluentCard { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 12) };
        card.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.BodyStrong, Margin = Padding.Empty });
        foreach (var c in content) { c.Dock = DockStyle.Fill; card.Controls.Add(c); }
        return card;
    }

    private static void Fill(TableLayoutPanel t, IEnumerable<(string Key, string Value, bool Warn)> rows)
    {
        var list = rows.ToList();
        string sig = string.Join("|", list.Select(r => $"{r.Key}={r.Value}={r.Warn}"));
        if (t.Tag as string == sig) return;
        t.Tag = sig;
        t.SuspendLayout();
        t.Controls.Clear();
        t.RowStyles.Clear();
        t.RowCount = 0;
        foreach (var (k, v, warn) in list)
        {
            int r = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(new Label { Text = k, AutoSize = true, ForeColor = Theme.TextSecondary, Margin = new Padding(0, 3, 8, 3) }, 0, r);
            t.Controls.Add(new Label { Text = v, AutoSize = true, ForeColor = warn ? Theme.Warn : Theme.Text, Font = warn ? Theme.BodyStrong : Theme.Body,
                Margin = new Padding(0, 3, 0, 3), MaximumSize = new Size(170, 0) }, 1, r);
        }
        t.ResumeLayout();
    }

    /// <summary>The profile the picked stream most likely is (by its place in the list), or the first.</summary>
    public static OnvifProfile? ProfileFor(OnvifReport? onvif, int streamIndex) =>
        onvif?.Profiles.Count > 0 ? onvif.Profiles[Math.Clamp(streamIndex, 0, onvif.Profiles.Count - 1)] : null;

    public void Show(Device d, LiveStats? live, OnvifReport? onvif, int streamIndex, string? transport)
    {
        string key = d.Mac ?? d.Ip.ToString();
        if (key != _key)
        {
            _key = key;
            _filling = true;
            var ticks = Ticks.GetValueOrDefault(key) ?? new bool[ChecklistItems.Length];
            for (int i = 0; i < ChecklistItems.Length; i++) _checklist.SetItemChecked(i, ticks[i]);
            _filling = false;
        }
        var p = ProfileFor(onvif, streamIndex);
        bool playing = live is { Seconds: > 2 };
        double fps = live?.Fps ?? 0;
        bool slow = playing && p?.FrameRate is > 0 && fps < p.FrameRate.Value * 0.8;
        bool lossy = playing && live!.LossPercent >= 1;
        Fill(_stream, new (string, string, bool)[]
        {
            ("Resolution", p?.Width is { } w && p.Height is { } h ? $"{w} × {h} ({PlainStatus.SizeName(w, h)})" : "not known yet", false),
            ("Codec", live?.Codec ?? p?.Encoding ?? "not known yet", false),
            ("Frame rate", playing ? (p?.FrameRate is { } nominal ? $"{fps:0.#} of {nominal:0.#} fps" : $"{fps:0.#} fps") : p?.FrameRate is { } set ? $"set to {set:0.#} fps" : "plays when measured", slow),
            ("Bitrate", playing ? $"{live!.CurrentKbps / 1000:0.0} Mbit/s now · {live.AverageKbps / 1000:0.0} average" : p?.BitrateKbps is { } b ? $"limit {b / 1000.0:0.0} Mbit/s" : "plays when measured", false),
            ("Key frames", live?.KeyframeInterval is { } k ? $"every {k:0.#} s" : p?.KeyframeSeconds is { } ks ? $"set to every {ks:0.#} s" : "not known yet", live?.KeyframeInterval > 4),
            ("Packet loss", playing ? $"{live!.LossPercent:0.0}%" : "not measured yet", lossy),
            ("Transport", transport ?? "RTSP", false),
        });
        Fill(_camera, new (string, string, bool)[]
        {
            ("Maker", onvif?.Manufacturer ?? d.Vendor ?? "not known", false),
            ("Model", onvif?.Model ?? d.Model ?? "not known", false),
            ("Firmware", onvif?.Firmware ?? d.Firmware ?? "log in to read it", false),
            ("Serial", onvif?.Serial ?? "log in to read it", false),
            ("Clock", onvif?.ClockOffset is { } off ? (Math.Abs(off.TotalSeconds) < 60 ? "right" : $"off by {off.Duration():d\\.hh\\:mm\\:ss}") : "not checked", onvif?.ClockOffset is { } o && Math.Abs(o.TotalSeconds) >= 60),
        });
        if (slow)
        {
            _warning.Lead = "Lower frame rate than set. ";
            _warning.Text = $"The camera is set to {p!.FrameRate:0.#} fps but {fps:0.#} arrive.";
        }
        else if (lossy)
        {
            _warning.Lead = "Packets are lost. ";
            _warning.Text = $"{live!.LossPercent:0.0}% of the video does not arrive: check the cable and the switch port.";
        }
        if (_warning.Visible != (slow || lossy)) _warning.Visible = slow || lossy;
        _warning.Invalidate();
    }
}

/// <summary>Frames received per second over the last minute, against the frame rate the camera is set to.</summary>
internal sealed class FrameChart : Control
{
    private IReadOnlyList<LiveSample> _samples = Array.Empty<LiveSample>();
    private double? _target;

    public FrameChart()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 140;
    }

    public void Show(IReadOnlyList<LiveSample> samples, double? target)
    {
        _samples = samples.TakeLast(60).ToList();
        _target = target;
        Invalidate();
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
        TextRenderer.DrawText(g, "Frames received · last 60 seconds", Theme.BodyStrong, new Rectangle(16, 12, Width - 32, 22), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        if (_target is { } t)
            TextRenderer.DrawText(g, $"Set to {t:0.#} fps", Theme.Small, new Rectangle(16, 12, Width - 32, 22), Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        var area = new RectangleF(16, 44, Width - 32, Height - 58);
        if (_samples.Count == 0)
        {
            TextRenderer.DrawText(g, "Counted once the camera's video stream is known (it starts by itself after the check).", Theme.Small, Rectangle.Round(area), Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        double max = Math.Max(_target ?? 0, _samples.Max(s => s.Frames)) * 1.1;
        if (max <= 0) max = 1;
        if (_target is { } target)
        {
            float ty = area.Bottom - (float)(area.Height * target / max);
            using var dash = new Pen(Theme.ControlBorder) { DashStyle = DashStyle.Dash };
            g.DrawLine(dash, area.Left, ty, area.Right, ty);
        }
        float slot = area.Width / 60f, bw = Math.Max(2, slot - 3);
        int offset = 60 - _samples.Count;
        for (int i = 0; i < _samples.Count; i++)
        {
            var s = _samples[i];
            float h = (float)(area.Height * s.Frames / max);
            double share = _target is > 0 ? s.Frames / _target.Value : 1;
            var tone = share >= 0.9 && s.LostPackets == 0 ? Theme.Tone.Ok : share >= 0.6 ? Theme.Tone.Warn : Theme.Tone.Crit;
            using var b = new SolidBrush(Theme.ToneDot(tone));
            g.FillRectangle(b, area.Left + (offset + i) * slot, area.Bottom - h, bw, Math.Max(1, h));
        }
    }
}
