using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Network → Bandwidth: every camera's main stream as set over ONVIF, added up, and what that load means for a
/// 100 Mbit/s or gigabit link to the recorder. Also says when the laptop itself is on Wi-Fi.
/// </summary>
internal sealed class BandwidthView : Panel
{
    private readonly IShell _shell;
    private readonly Label _total = new() { AutoSize = true, Font = Theme.Subtitle, Margin = new Padding(0, 4, 0, 2) };
    private readonly Label _sub = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _notes = new() { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(0, 6, 0, 0) };
    private readonly FluentListView _list = Ui.Table(("Camera", 24), ("IP address", 14), ("Resolution", 14), ("Frame rate", 11), ("Codec", 10), ("Bitrate (set)", 13), ("Key frame", 14));

    public BandwidthView(IShell shell)
    {
        _shell = shell;
        Dock = DockStyle.Fill;
        Padding = new Padding(0, 10, 0, 0);
        _list.MonoColumns = new HashSet<int> { 1 };
        _list.StrongColumns = new HashSet<int> { 0 };
        _list.EmptyText = "No cameras with their stream settings yet. Scan, and log in to cameras so they tell their settings over ONVIF.";
        _list.DoubleClick += (_, _) => { if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is Device d) _shell.Select(d); };
        var summary = Ui.Card("Video load on this network", false, _total, _sub, _notes);
        var listCard = Lay.ListCard(_list);
        Controls.Add(listCard);
        Controls.Add(Lay.Gap(12));
        Controls.Add(summary);
        summary.Dock = DockStyle.Top;
    }

    public void Reload()
    {
        var cams = _shell.ScannedDevices.Where(d => d.Kind == DeviceKind.Camera && d.Category != DeviceCategory.Recorder).ToList();
        var rows = new List<BandwidthCamera>();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var d in cams)
        {
            OnvifProfile? p;
            lock (d) p = d.Onvif?.Profiles.FirstOrDefault();
            var c = new BandwidthCamera(_shell.NameOf(d), d.Ip.ToString(), p?.Width, p?.Height, p?.FrameRate, p?.Encoding, p?.BitrateKbps, null, p?.KeyframeSeconds);
            rows.Add(c);
            _list.Items.Add(Ui.Item(d, c.Name, c.Ip,
                c.Width is { } w && c.Height is { } h ? $"{w} × {h}" : "not known",
                c.FrameRate is { } f ? $"{f:0.#} fps" : "",
                c.Codec ?? "",
                c.SetKbps is { } k ? $"{k / 1000.0:0.#} Mbit/s" : "not known",
                c.KeyframeSeconds is { } ks ? $"every {ks:0.#} s" : ""));
        }
        _list.EndUpdate();
        bool wired = _shell.ChosenAdapter?.IsWired ?? true;
        var plan = LagCheck.Plan(rows, wired);
        _total.Text = plan.TotalKbps > 0 ? $"{plan.TotalKbps / 1000:0.#} Mbit/s from {cams.Count - plan.Unknown} camera{(cams.Count - plan.Unknown == 1 ? "" : "s")}" : "Bitrates not known yet";
        _sub.Text = plan.TotalKbps > 0
            ? $"{plan.Share(100) * 100:0}% of a 100 Mbit/s link · {plan.Share(1000) * 100:0.#}% of a gigabit link (main streams, at their set maximum, all to one recorder)"
            : "Cameras tell their bitrate over ONVIF once they are checked with a login.";
        _notes.Text = plan.Notes.Count == 0 ? "✓ Nothing to worry about." : string.Join("\n", plan.Notes.Select(n => "•  " + n));
    }
}
