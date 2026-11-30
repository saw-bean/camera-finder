using System.Text;
using CameraFinder.Core.Data;
using CameraFinder.Core.Model;

namespace CameraFinder.App;

/// <summary>Everything known about one device, with the evidence for its type, as copyable text.</summary>
internal sealed class DeviceDetailsWindow : Form
{
    public DeviceDetailsWindow(Device d, DeviceProfile? profile, Form? owner)
    {
        Text = $"Device details - {d.Ip}";
        Width = 720;
        Height = 620;
        StartPosition = FormStartPosition.CenterParent;
        if (owner?.Icon != null) Icon = owner.Icon;
        var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Text = Describe(d, profile) };
        var copy = Ui.Btn("Copy");
        copy.Click += (_, _) => Ui.Copy(box.Text);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        bar.Controls.Add(copy);
        var card = new FluentCard { Dock = DockStyle.Fill, RowCount = 1 };
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(box, 0, 0);
        Padding = new Padding(10);
        Controls.Add(card);
        Controls.Add(bar);
        Theme.Apply(this);
        Shown += (_, _) => { box.SelectionStart = 0; box.SelectionLength = 0; copy.Focus(); };
    }

    public static string Describe(Device d, DeviceProfile? p)
    {
        var sb = new StringBuilder();
        void Line(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.AppendLine($"{k,-22}{v}"); }
        lock (d)
        {
            Line("Name", p?.FriendlyName);
            Line("IPv4 address", d.Ip.ToString());
            Line("IPv6 address", d.Ipv6);
            Line("MAC address", d.Mac);
            Line("Manufacturer", d.Vendor);
            Line("Host name", d.Hostname);
            Line("Model", d.Model);
            Line("Device name", d.Name);
            Line("Type", $"{d.CategoryText} (confidence: {d.Confidence})");
            Line("Operating system", d.OsHint is { } os ? os + " (as stated by the device)" : null);
            Line("Web interface", d.WebUrl);
            Line("Web page title", d.WebTitle);
            Line("Server", d.Server);
            Line("Open ports", d.OpenPortsText);
            Line("RTSP", d.RtspConfirmed ? "yes" + (d.RtspServer != null ? $" ({d.RtspServer})" : "") : d.OpenPorts.Contains(554) ? "port open, not confirmed" : null);
            Line("SNMP", d.SnmpDescription);
            Line("Announced as", d.AnnouncedTypes.Count > 0 ? string.Join(", ", d.AnnouncedTypes) : null);
            Line("Found by", d.FoundBy);
            Line("Reached from", d.ReachedFrom?.ToString());
            Line("Not reachable", d.UnreachableReason);
            Line("IP conflict with", d.ConflictingMacs.Count > 0 ? string.Join(", ", d.ConflictingMacs) : null);
            Line("First seen", d.FirstSeen.ToString("yyyy-MM-dd HH:mm:ss"));
            Line("Last seen", d.LastSeen.ToString("yyyy-MM-dd HH:mm:ss"));
            if (d.Banners.Count > 0)
            {
                sb.AppendLine().AppendLine("Service greetings");
                foreach (var (port, b) in d.Banners) sb.AppendLine($"  {port,-6}{b}");
            }
            sb.AppendLine().AppendLine("Why this type");
            if (d.Evidence.Count == 0) sb.AppendLine("  Nothing points to a particular kind of device.");
            foreach (var e in d.Evidence) sb.AppendLine("  • " + e);
        }
        if (p?.Notes is { Length: > 0 } notes) sb.AppendLine().AppendLine("Notes").AppendLine(notes);
        return sb.ToString();
    }
}
