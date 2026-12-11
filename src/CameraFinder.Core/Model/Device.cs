using System.Net;

namespace CameraFinder.Core.Model;

/// <summary>How a device was found. A device can be found several ways.</summary>
[Flags]
public enum DiscoverySource
{
    None = 0,
    Passive = 1,   // heard on the wire (ARP / broadcast) without asking
    ArpSweep = 2,  // answered an ARP request during the range sweep
    Onvif = 4,     // answered an ONVIF WS-Discovery probe
    Ssdp = 8,      // answered a UPnP / SSDP search
    Vendor = 16,   // answered a manufacturer discovery protocol (Hikvision SADP, Dahua, Hanwha, Axis, ...)
    WsDiscovery = 32, // answered WS-Discovery but is not ONVIF (Windows PCs, WSD printers)
    Neighbor = 64,    // already in Windows' neighbor (ARP) table for the adapter
    Ping = 128,       // answered an ICMP echo during the ping sweep
    Manual = 256,     // added by hand (Device Manager → Add by IP)
}

/// <summary>What kind of device it is, as far as the evidence goes (see <see cref="Device.Confidence"/>).</summary>
public enum DeviceCategory
{
    Unknown,
    Camera,
    Recorder,       // NVR / DVR
    AccessControl,  // door controllers, intercoms
    Plc,
    IoModule,       // Ethernet I/O, gateways speaking Modbus/TCP
    Industrial,     // HMIs, drives, other controllers
    Sensor,
    Switch,
    Router,
    AccessPoint,
    Printer,
    Server,
    Computer,
    EmbeddedLinux,
    WebDevice,      // has a web page, nothing more known
}

public enum Confidence { Low, Medium, High }

public enum DeviceKind
{
    Unknown,
    Camera,        // ONVIF video device or RTSP port open
    WebDevice,     // has a web page, type not known
    Other,
}

/// <summary>One device found on the network. Updated in place as more information arrives.</summary>
public sealed class Device
{
    public Device(IPAddress ip) => Ip = ip;

    public IPAddress Ip { get; }
    public string? Mac { get; set; }
    public string? Vendor { get; set; }
    public string? Model { get; set; }
    /// <summary>Firmware version, as the device reported it over ONVIF (null until it was asked).</summary>
    public string? Firmware { get; set; }
    /// <summary>The device's last ONVIF answer (health check), for the security audit; null until it was checked.</summary>
    public CameraFinder.Core.Health.OnvifReport? Onvif { get; set; }
    public string? Name { get; set; }
    public string? WebTitle { get; set; }
    public string? Server { get; set; }
    public DiscoverySource Sources { get; set; }
    public SortedSet<int> OpenPorts { get; } = new();
    public string? WebUrl { get; set; }

    /// <summary>Manufacturer discovery protocols that found the device, e.g. "Hikvision SADP".</summary>
    public SortedSet<string> Protocols { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Set when a camera/recorder-only protocol (ONVIF or a camera maker's own) found the device.</summary>
    public bool CameraProtocol { get; set; }

    /// <summary>WS-Discovery / UPnP device types it announced (e.g. "NetworkVideoStorage", "InternetGatewayDevice", "Printer").</summary>
    public SortedSet<string> AnnouncedTypes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Host name from NetBIOS, reverse DNS or mDNS.</summary>
    public string? Hostname { get; set; }
    /// <summary>An IPv6 address with the same MAC (link-local, from Windows' neighbor table).</summary>
    public string? Ipv6 { get; set; }
    /// <summary>Operating system, only when the device states it (SSH banner, Server header): "Linux (Debian)". Never guessed.</summary>
    public string? OsHint { get; set; }
    /// <summary>First line a service sent on connect (SSH, FTP, Telnet), per port. Read only: nothing is sent.</summary>
    public SortedDictionary<int, string> Banners { get; } = new();
    /// <summary>The device answered an RTSP OPTIONS request (a real video service, not just an open port 554).</summary>
    public bool RtspConfirmed { get; set; }
    public string? RtspServer { get; set; }
    /// <summary>SNMP system description and object id (only when the user turned SNMP on and gave the community).</summary>
    public string? SnmpDescription { get; set; }
    public string? SnmpObjectId { get; set; }
    /// <summary>This address is a gateway of the scan adapter.</summary>
    public bool IsGateway { get; set; }
    /// <summary>Other MACs heard answering for this same IP: an IP address conflict.</summary>
    public SortedSet<string> ConflictingMacs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DeviceCategory Category { get; set; }
    public Confidence Confidence { get; set; }
    /// <summary>Why it was classified like that, in plain words.</summary>
    public List<string> Evidence { get; } = new();

    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;

    /// <summary>The laptop address it was reached from during the scan, or null if it could not be reached (see <see cref="UnreachableReason"/>).</summary>
    public IPAddress? ReachedFrom { get; set; }
    /// <summary>Why the laptop cannot talk to it with the current configuration (safe mode, range limit, ...).</summary>
    public string? UnreachableReason { get; set; }

    /// <summary>"Camera", "Possibly a PLC", "Unknown".</summary>
    public string CategoryText
    {
        get
        {
            lock (this)
            {
                if (Category == DeviceCategory.Unknown) return Mac != null || WebUrl != null ? "Unknown" : "";
                string name = CategoryName(Category);
                return Confidence == Confidence.Low ? "Possibly " + name.ToLowerInvariant() : name;
            }
        }
    }

    public static string CategoryName(DeviceCategory c) => c switch
    {
        DeviceCategory.Recorder => "NVR / DVR",
        DeviceCategory.AccessControl => "Access control",
        DeviceCategory.Plc => "PLC",
        DeviceCategory.IoModule => "I/O module",
        DeviceCategory.Industrial => "Industrial controller",
        DeviceCategory.AccessPoint => "Access point",
        DeviceCategory.EmbeddedLinux => "Embedded Linux",
        DeviceCategory.WebDevice => "Web device",
        _ => c.ToString(),
    };

    // The scan engine updates a device from several threads while holding lock(device); the readers below take the
    // same lock so the UI can show a device mid-scan without "collection was modified" errors.

    /// <summary>How it was found, for the list and CSV: "ArpSweep, Onvif, Hikvision SADP".</summary>
    public string FoundBy
    {
        get
        {
            lock (this)
            {
                var parts = Enum.GetValues<DiscoverySource>()
                    .Where(s => s != DiscoverySource.None && s != DiscoverySource.Vendor && Sources.HasFlag(s))
                    .Select(s => s.ToString())
                    .Concat(Protocols);
                return string.Join(", ", parts);
            }
        }
    }

    /// <summary>Open ports as text, e.g. "80 443 554".</summary>
    public string OpenPortsText
    {
        get { lock (this) return string.Join(" ", OpenPorts); }
    }

    public DeviceKind Kind
    {
        get
        {
            lock (this)
            {
                // A hint (Low confidence) never changes the type; Medium and High evidence does.
                if (Confidence >= Confidence.Medium)
                {
                    if (Category is DeviceCategory.Camera or DeviceCategory.Recorder) return DeviceKind.Camera;
                    if (Category is not DeviceCategory.Unknown and not DeviceCategory.WebDevice) return DeviceKind.Other;
                }
                if (Sources.HasFlag(DiscoverySource.Onvif) || CameraProtocol || OpenPorts.Contains(554)) return DeviceKind.Camera;
                if (WebUrl != null) return DeviceKind.WebDevice;
                return Mac != null ? DeviceKind.Other : DeviceKind.Unknown;
            }
        }
    }

    /// <summary>Best human-readable description: model from ONVIF/SSDP, else web page title, else server header.</summary>
    public string Description =>
        FirstNonEmpty(Model, Name, WebTitle, Hostname, SnmpDescription is { Length: > 0 } sd ? sd.Split('\n')[0] : null, Server) ?? "";

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// True when <paramref name="query"/> identifies this device: its IP ("10.0.5.21"), its full MAC in any format
    /// ("00:40:8C:12:34:56", "00408c123456"), or the end of its MAC as printed on a camera label (at least 4 hex digits, "3456").
    /// </summary>
    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        string q = query.Trim();
        if (q.Count(c => c == '.') == 3)
            return IPAddress.TryParse(q, out var ip) && ip.Equals(Ip);
        if (!q.All(c => Uri.IsHexDigit(c) || c is ':' or '-' or ' ')) return false;
        string hex = new string(q.Where(Uri.IsHexDigit).ToArray());
        string? mac = Mac == null ? null : new string(Mac.Where(Uri.IsHexDigit).ToArray());
        if (mac == null || hex.Length < 4 || hex.Length > 12) return false;
        return mac.EndsWith(hex, StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString() => $"{Ip} {Mac} {Vendor} {Description}";
}
