using System.Net;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>
/// One device in its own window (double-click in the list): its status in plain words, Log in, Open web page, and tabs
/// for the overview, the live video and network numbers, everything known about it, and the full diagnosis.
/// </summary>
internal sealed class DeviceWindow : Form
{
    public Device Device { get; }
    public DevicePanel Panel { get; } = new(full: true);
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };

    public event Action<Device>? OpenWebPage;
    public event Action<Device, IPAddress?>? PingRequested;
    public event Action<Device, IPAddress?>? TraceRequested;

    public DeviceWindow(Device device, DeviceTools tools, bool scanning, Form owner)
    {
        Device = device;
        Text = Title(device);
        Width = 980;
        Height = 780;
        MinimumSize = new Size(720, 560);
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.Body;
        if (owner.Icon != null) Icon = owner.Icon;

        Controls.Add(Panel);
        Theme.Apply(this);
        Panel.ApplyTheme();
        Panel.Tools = tools;
        Panel.OpenWebPage += d => OpenWebPage?.Invoke(d);
        Panel.PingRequested += (d, s) => PingRequested?.Invoke(d, s);
        Panel.TraceRequested += (d, s) => TraceRequested?.Invoke(d, s);

        // The scan may still be filling in the device (name, model, ports): keep the header current.
        _refresh.Tick += (_, _) => { Panel.RefreshInfo(); Text = Title(device); };
        Shown += (_, _) => { Panel.ShowDevice(device, scanning); _refresh.Start(); };
        FormClosed += (_, _) => { _refresh.Stop(); Panel.Stop(); };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    private static string Title(Device d) =>
        (string.IsNullOrWhiteSpace(d.Description) ? d.Ip.ToString() : $"{d.Description} - {d.Ip}") + " - Camera Finder";

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
