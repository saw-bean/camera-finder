using System.Drawing.Drawing2D;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// The network as the scan found it: this laptop, the gateway and the network equipment, and the devices grouped by
/// address range and kind. A logical map (by address), not cabling: which switch port a device is on is only known
/// for devices checked over SNMP, and is shown on the device's page.
/// </summary>
internal sealed class NetworkMap : Control
{
    private sealed record Node(string Title, string Sub, Theme.Tone? Tone, object? Tag, bool Laptop = false);

    private List<Node> _gear = new();
    private List<Node> _ranges = new();
    private Node? _laptop;
    private readonly List<(Rectangle Box, object Tag)> _hits = new();
    private int _hover = -1;

    /// <summary>A range was clicked (its "10.0.5." prefix) or a device.</summary>
    public event Action<object>? Picked;

    public NetworkMap()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 420;
    }

    public void Show(Adapter? adapter, IReadOnlyCollection<Device> devices)
    {
        var list = devices.ToList();
        var own = adapter?.Addresses.FirstOrDefault(a => !Ipv4.IsLinkLocal(a.Address));
        _laptop = new Node("Your laptop", own is { Address: not null } o ? $"{o.Address}/{o.Prefix}" : adapter?.Name ?? "no adapter", null, null, Laptop: true);
        var gateways = adapter?.Gateways.Select(g => g.ToString()).ToHashSet() ?? new HashSet<string>();
        _gear = list.Where(d => gateways.Contains(d.Ip.ToString()) || d.Category is DeviceCategory.Router or DeviceCategory.Switch or DeviceCategory.AccessPoint)
            .OrderByDescending(d => gateways.Contains(d.Ip.ToString())).ThenBy(d => Ipv4.ToUInt(d.Ip)).Take(6)
            .Select(d =>
            {
                string role = gateways.Contains(d.Ip.ToString()) ? "Gateway / router" : d.Category switch
                {
                    DeviceCategory.Switch => "Switch", DeviceCategory.AccessPoint => "Access point", _ => "Router",
                };
                string maker;
                lock (d) maker = d.Vendor ?? "";
                return new Node(role, $"{(maker.Length > 0 ? maker.Split(' ')[0] + " · " : "")}{d.Ip}", d.ConflictingMacs.Count > 0 ? Theme.Tone.Crit : null, d);
            }).ToList();
        _ranges = list.Where(d => !Ipv4.IsLinkLocal(d.Ip)).GroupBy(d => Subnet.Of(d.Ip, 24))
            .Concat(list.Where(d => Ipv4.IsLinkLocal(d.Ip)).GroupBy(_ => Subnet.Parse("169.254.0.0/16")))
            .OrderByDescending(g => g.Count()).Take(8)
            .Select(g =>
            {
                int cams = g.Count(d => d.Kind == DeviceKind.Camera && d.Category != DeviceCategory.Recorder);
                int recs = g.Count(d => d.Category == DeviceCategory.Recorder);
                int other = g.Count() - cams - recs;
                var parts = new List<string>();
                if (cams > 0) parts.Add($"{cams} camera{(cams == 1 ? "" : "s")}");
                if (recs > 0) parts.Add($"{recs} recorder{(recs == 1 ? "" : "s")}");
                if (other > 0) parts.Add($"{other} other");
                bool conflict = g.Any(d => d.ConflictingMacs.Count > 0);
                bool foreign = own is { Address: not null } mine && !Subnet.Of(mine.Address, mine.Prefix).Contains(g.Key.NetworkAddress);
                string sub = string.Join(" · ", parts) + (conflict ? " · IP conflict" : foreign ? " · not this laptop's range" : "");
                return new Node(g.Key.ToString(), sub, conflict ? Theme.Tone.Crit : foreign ? Theme.Tone.Warn : null, g.Key);
            }).ToList();
        Height = Math.Max(300, 90 + Math.Max(_gear.Count, _ranges.Count) * 74);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = _hits.FindIndex(x => x.Box.Contains(e.Location));
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var hit = _hits.FirstOrDefault(x => x.Box.Contains(e.Location));
        if (hit.Tag != null) Picked?.Invoke(hit.Tag);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        _hits.Clear();
        if (_laptop == null)
        {
            TextRenderer.DrawText(g, "Scan first: the map is drawn from what the scan finds.", Theme.Body, ClientRectangle, Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        const int bw = 200, bh = 56, rowH = 74;
        int colGap = Math.Max(40, (Width - 3 * bw) / 4);
        int x0 = colGap, x1 = x0 + bw + colGap, x2 = x1 + bw + colGap;
        int Y(int i, int n) => Math.Max(10, (Height - n * rowH) / 2) + i * rowH;

        var laptopBox = new Rectangle(x0, Y(0, 1), bw, bh);
        int middleCount = Math.Max(1, _gear.Count);
        var gearBoxes = _gear.Select((n, i) => new Rectangle(x1, Y(i, middleCount), bw, bh)).ToList();
        var rangeBoxes = _ranges.Select((n, i) => new Rectangle(x2, Y(i, _ranges.Count), bw, bh)).ToList();
        // Without network equipment the ranges hang off the laptop directly.
        var hub = gearBoxes.Count > 0 ? gearBoxes[0] : laptopBox;

        using (var line = new Pen(Theme.ControlBorder, 1.5f))
        {
            foreach (var b in gearBoxes) Link(g, line, laptopBox, b);
            for (int i = 0; i < rangeBoxes.Count; i++)
            {
                using var p = _ranges[i].Tone == Theme.Tone.Crit ? new Pen(Theme.ToneDot(Theme.Tone.Crit), 1.5f) { DashStyle = DashStyle.Dash }
                    : _ranges[i].Tone == Theme.Tone.Warn ? new Pen(Theme.ToneDot(Theme.Tone.Warn), 1.5f) { DashStyle = DashStyle.Dash } : (Pen)line.Clone();
                Link(g, p, hub, rangeBoxes[i]);
            }
        }
        DrawNode(g, _laptop, laptopBox);
        for (int i = 0; i < gearBoxes.Count; i++) DrawNode(g, _gear[i], gearBoxes[i]);
        for (int i = 0; i < rangeBoxes.Count; i++) DrawNode(g, _ranges[i], rangeBoxes[i]);
        if (_gear.Count == 0)
            TextRenderer.DrawText(g, "No router or switch answered the scan", Theme.Small, new Rectangle(x1, Height / 2 - 10, bw, 20), Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static void Link(Graphics g, Pen pen, Rectangle a, Rectangle b)
    {
        int mx = (a.Right + b.Left) / 2;
        var pts = new[] { new Point(a.Right, a.Y + a.Height / 2), new Point(mx, a.Y + a.Height / 2), new Point(mx, b.Y + b.Height / 2), new Point(b.Left, b.Y + b.Height / 2) };
        g.DrawLines(pen, pts);
    }

    private void DrawNode(Graphics g, Node n, Rectangle box)
    {
        bool hover = n.Tag != null && _hits.Count == _hover;
        if (n.Tag != null) _hits.Add((box, n.Tag));
        using (var path = Theme.RoundedRect(box, 8))
        {
            var back = n.Laptop ? Theme.SelectedRow : hover ? Theme.RowHover : Theme.Dark ? Color.FromArgb(0x22, 0x2D, 0x3B) : Theme.Tile;
            using var b = new SolidBrush(back);
            g.FillPath(b, path);
            using var p = new Pen(n.Tone is { } t ? Theme.ToneDot(t) : n.Laptop ? Theme.Accent : Theme.CardBorder, n.Tone != null ? 1.5f : 1f);
            g.DrawPath(p, path);
        }
        TextRenderer.DrawText(g, n.Title, Theme.BodyStrong, new Rectangle(box.X + 8, box.Y + 8, box.Width - 16, 20), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, n.Sub, Theme.Small, new Rectangle(box.X + 8, box.Y + 29, box.Width - 16, 20), n.Tone is { } tone ? Theme.ToneColors(tone).Fore : Theme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
