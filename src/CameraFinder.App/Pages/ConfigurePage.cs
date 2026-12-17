using System.Net;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// Configure: a camera's settings on their own page, away from the device's information. Pick a camera on the left;
/// its settings (network, time, video, users…) are read and changed on the right.
/// </summary>
internal sealed class ConfigurePage : Page
{
    private readonly IShell _shell;
    private readonly Func<DeviceTools?> _tools;
    private readonly FluentListView _list = Ui.Table(("Camera", 55), ("IP address", 45));
    private readonly ConfigureView _view;
    private readonly Label _pick = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "secondary",
        Text = "Pick a camera on the left to see and change its settings.\n\nThe camera needs to answer over ONVIF with a saved login\n(log in on the device's Tools tab first)." };
    private readonly Label _who = new() { AutoSize = true, Font = Theme.BodyStrong, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _loginNote = new() { AutoSize = true, Tag = "secondary", Margin = Padding.Empty };
    private readonly Panel _right = new() { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 0, 0) };
    private readonly FlowLayoutPanel _head = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 0, 0, 8), Visible = false };
    private Device? _device;
    private bool _filling;

    public override string Title => "Configure";
    /// <summary>The camera's change history, beside its settings.</summary>
    public Func<Device, IReadOnlyList<CameraFinder.Core.Data.DeviceChange>>? History { set => _view.History = value; }
    public override string Glyph => "settings";
    public override string Subtitle => _device == null ? "A camera's settings: network, time, video and users. Changes ask first." :
        $"{_shell.NameOf(_device)} · {_device.Ip}";

    public ConfigurePage(IShell shell, Func<DeviceTools?> tools, Action<Device, IPAddress> moved, Action<Device> openWeb, Action<Device> openCompat)
    {
        _shell = shell;
        _tools = tools;
        _view = new ConfigureView(Target, tools, moved, openWeb, openCompat) { Dock = DockStyle.Fill, Visible = false };
        _view.PasswordChanged += (d, login) => { if (_tools() is { } t) DevicePanel.SaveChangedLogin(d, t, login); };

        _list.MonoColumns = new HashSet<int> { 1 };
        _list.StrongColumns = new HashSet<int> { 0 };
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, 36) };
        _list.EmptyText = "No cameras found yet. Scan first (F5).";
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || _list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not Device d) return;
            Show(d);
        };
        var listCard = Lay.ListCard(_list);
        listCard.Dock = DockStyle.Left;
        listCard.Width = 300;

        _head.Controls.AddRange(new Control[] { _who, _loginNote });
        _right.Controls.Add(_view);
        _right.Controls.Add(_head);
        _right.Controls.Add(_pick);
        Controls.Add(_right);
        Controls.Add(listCard);
    }

    private CameraTarget? Target()
    {
        if (_device is not { } d || _tools() is not { } t) return null;
        return new CameraTarget(d, DevicePanel.PickLogin(d, t, LoginService.Onvif), t.SourceFor(d.Ip));
    }

    public override void Activated()
    {
        Fill();
        if (_device != null) _ = _view.LoadAsync();
    }

    /// <summary>Opens the page on this camera (from the device's Overview).</summary>
    public void Show(Device d)
    {
        bool changed = !ReferenceEquals(d, _device);
        _device = d;
        Fill();
        _who.Text = _shell.NameOf(d);
        bool login = _tools() is { } t && DevicePanel.PickLogin(d, t, LoginService.Onvif) != null;
        _loginNote.Text = $"{d.Ip}" + (login ? " · logged in with the saved login" : " · no saved login: log in on the device's Tools tab first");
        _pick.Visible = false;
        _view.Visible = true;
        _head.Visible = true;
        if (changed) _ = _view.LoadAsync(force: true);
        HeaderChanged();
    }

    private void Fill()
    {
        var cams = _shell.ScannedDevices.Where(d => d.Kind == DeviceKind.Camera || d.Category == DeviceCategory.Recorder)
            .OrderBy(d => _shell.NameOf(d)).ToList();
        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var d in cams)
        {
            var item = Ui.Item(d, _shell.NameOf(d), d.Ip.ToString());
            _list.Items.Add(item);
            if (ReferenceEquals(d, _device)) item.Selected = true;
        }
        _list.EndUpdate();
        _filling = false;
        if (_device == null) { _pick.Visible = true; _view.Visible = false; }
    }
}
