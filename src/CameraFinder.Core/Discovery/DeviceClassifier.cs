using CameraFinder.Core.Model;

namespace CameraFinder.Core.Discovery;

/// <summary>
/// Decides what kind of device it is from everything the scan learnt, with a confidence level and the evidence.
/// Each clue adds points to a category; the strongest wins. Weak evidence is shown as "Possibly ...", and a device
/// with nothing telling stays Unknown: a wrong label is worse than none.
///
/// Points: 6+ High, 3-5 Medium, 1-2 Low.
/// </summary>
public static class DeviceClassifier
{
    // Manufacturer name fragments (from the MAC's IEEE registration or the device itself) per category.
    private static readonly (string Key, DeviceCategory Cat, int Points)[] Vendors =
    {
        ("hikvision", DeviceCategory.Camera, 2), ("dahua", DeviceCategory.Camera, 2), ("axis communications", DeviceCategory.Camera, 2),
        ("hanwha", DeviceCategory.Camera, 2), ("samsung techwin", DeviceCategory.Camera, 2), ("avigilon", DeviceCategory.Camera, 2),
        ("vivotek", DeviceCategory.Camera, 2), ("bosch security", DeviceCategory.Camera, 2), ("uniview", DeviceCategory.Camera, 2),
        ("zhejiang uniview", DeviceCategory.Camera, 2), ("mobotix", DeviceCategory.Camera, 2), ("i-pro", DeviceCategory.Camera, 2),
        ("lorex", DeviceCategory.Camera, 2), ("amcrest", DeviceCategory.Camera, 2), ("reolink", DeviceCategory.Camera, 2), ("arecont", DeviceCategory.Camera, 2),
        ("kantech", DeviceCategory.AccessControl, 3), ("hid global", DeviceCategory.AccessControl, 3), ("mercury security", DeviceCategory.AccessControl, 3),
        ("paxton", DeviceCategory.AccessControl, 3), ("genetec", DeviceCategory.AccessControl, 1), ("2n telekomunikace", DeviceCategory.AccessControl, 3),
        ("lenel", DeviceCategory.AccessControl, 3), ("gallagher", DeviceCategory.AccessControl, 3), ("tyco", DeviceCategory.AccessControl, 1),
        ("siemens", DeviceCategory.Plc, 2), ("rockwell", DeviceCategory.Plc, 3), ("allen-bradley", DeviceCategory.Plc, 3), ("schneider", DeviceCategory.Plc, 2),
        ("omron", DeviceCategory.Plc, 2), ("mitsubishi electric", DeviceCategory.Plc, 2), ("beckhoff", DeviceCategory.Plc, 2), ("b&r", DeviceCategory.Plc, 2),
        ("automationdirect", DeviceCategory.Plc, 3), ("unitronics", DeviceCategory.Plc, 3), ("delta electronics", DeviceCategory.Industrial, 1),
        ("wago", DeviceCategory.IoModule, 2), ("moxa", DeviceCategory.IoModule, 2), ("advantech", DeviceCategory.IoModule, 2), ("phoenix contact", DeviceCategory.IoModule, 2),
        ("acromag", DeviceCategory.IoModule, 3), ("opto 22", DeviceCategory.IoModule, 3), ("turck", DeviceCategory.IoModule, 2), ("hms industrial", DeviceCategory.IoModule, 2),
        ("vaisala", DeviceCategory.Sensor, 3), ("endress", DeviceCategory.Sensor, 3), ("sick ag", DeviceCategory.Sensor, 3), ("ifm electronic", DeviceCategory.Sensor, 3),
        ("keyence", DeviceCategory.Sensor, 2), ("cognex", DeviceCategory.Sensor, 2), ("banner engineering", DeviceCategory.Sensor, 3), ("pepperl", DeviceCategory.Sensor, 2),
        ("cisco", DeviceCategory.Switch, 1), ("aruba", DeviceCategory.Switch, 1), ("netgear", DeviceCategory.Switch, 1), ("tp-link", DeviceCategory.Switch, 1),
        ("d-link", DeviceCategory.Switch, 1), ("juniper", DeviceCategory.Switch, 1), ("extreme networks", DeviceCategory.Switch, 2), ("hirschmann", DeviceCategory.Switch, 2),
        ("ubiquiti", DeviceCategory.AccessPoint, 1), ("ruckus", DeviceCategory.AccessPoint, 2), ("mikrotik", DeviceCategory.Router, 2),
        ("routerboard", DeviceCategory.Router, 2), ("fortinet", DeviceCategory.Router, 2), ("sonicwall", DeviceCategory.Router, 2), ("netgate", DeviceCategory.Router, 2),
        ("hewlett packard", DeviceCategory.Printer, 1), ("brother", DeviceCategory.Printer, 2), ("canon", DeviceCategory.Printer, 2), ("epson", DeviceCategory.Printer, 2),
        ("xerox", DeviceCategory.Printer, 3), ("lexmark", DeviceCategory.Printer, 3), ("kyocera", DeviceCategory.Printer, 3), ("zebra technologies", DeviceCategory.Printer, 3),
        ("ricoh", DeviceCategory.Printer, 3), ("raspberry pi", DeviceCategory.EmbeddedLinux, 3), ("synology", DeviceCategory.Server, 3), ("qnap", DeviceCategory.Server, 3),
        ("dell", DeviceCategory.Computer, 1), ("lenovo", DeviceCategory.Computer, 1), ("intel corporate", DeviceCategory.Computer, 1), ("supermicro", DeviceCategory.Server, 2),
    };

    public static void Classify(Device d)
    {
        lock (d)
        {
            var score = new Dictionary<DeviceCategory, int>();
            var why = new List<(DeviceCategory Cat, string Text)>();
            void Add(DeviceCategory c, int points, string text)
            {
                score[c] = score.GetValueOrDefault(c) + points;
                why.Add((c, text));
            }

            string vendor = (d.Vendor ?? "").ToLowerInvariant();
            string text = string.Join(" ", new[] { d.Model, d.Name, d.WebTitle, d.Server, d.RtspServer, d.SnmpDescription }.Where(x => x != null)).ToLowerInvariant();
            var types = d.AnnouncedTypes;
            var ports = d.OpenPorts;

            // ---- video
            bool recorderWords = ContainsWord(text, "nvr", "dvr", "xvr", "recorder", "nvs");
            if (d.Sources.HasFlag(DiscoverySource.Onvif))
            {
                if (types.Any(t => t.Contains("NetworkVideoStorage", StringComparison.OrdinalIgnoreCase)) || recorderWords)
                    Add(DeviceCategory.Recorder, 6, "Answers ONVIF as a video recorder");
                else Add(DeviceCategory.Camera, 6, "Answers ONVIF as a video device");
            }
            else if (d.CameraProtocol) Add(recorderWords ? DeviceCategory.Recorder : DeviceCategory.Camera, 5, "Answers a camera maker's discovery protocol" + (d.Protocols.Count > 0 ? " (" + string.Join(", ", d.Protocols) + ")" : ""));
            if (d.RtspConfirmed) Add(recorderWords ? DeviceCategory.Recorder : DeviceCategory.Camera, 3, "Runs an RTSP video service" + (d.RtspServer != null ? $" ({d.RtspServer})" : ""));
            else if (ports.Contains(554)) Add(DeviceCategory.Camera, 1, "Port 554 (RTSP) is open");
            if (recorderWords) Add(DeviceCategory.Recorder, 2, "Its name says recorder (NVR/DVR)");

            // ---- industrial protocols (ports that only these devices open)
            if (ports.Contains(102)) Add(DeviceCategory.Plc, vendor.Contains("siemens") ? 5 : 3, "Port 102 (Siemens S7 / ISO-TSAP) is open");
            if (ports.Contains(44818)) Add(DeviceCategory.Plc, 3, "Port 44818 (EtherNet/IP) is open");
            if (ports.Contains(502))
            {
                var cat = vendor.Contains("wago") || vendor.Contains("moxa") || vendor.Contains("advantech") || vendor.Contains("acromag") || vendor.Contains("phoenix")
                    ? DeviceCategory.IoModule : DeviceCategory.Plc;
                Add(cat, 2, "Port 502 (Modbus/TCP) is open");
                Add(DeviceCategory.IoModule, 1, "Modbus devices are often I/O modules");
            }
            if (ports.Contains(4840)) Add(DeviceCategory.Industrial, 3, "Port 4840 (OPC UA) is open");
            if (ports.Contains(20000)) Add(DeviceCategory.Industrial, 3, "Port 20000 (DNP3) is open");
            if (ports.Contains(1883)) Add(DeviceCategory.Sensor, 1, "Port 1883 (MQTT) is open");

            // ---- printers
            int printerPorts = new[] { 9100, 631, 515 }.Count(ports.Contains);
            if (printerPorts > 0) Add(DeviceCategory.Printer, printerPorts >= 2 ? 6 : 3, "Printer ports open (" + string.Join(", ", new[] { 9100, 631, 515 }.Where(ports.Contains)) + ")");
            if (types.Any(t => t.Contains("Printer", StringComparison.OrdinalIgnoreCase))) Add(DeviceCategory.Printer, 5, "Announces itself as a printer");

            // ---- network equipment
            if (d.IsGateway) Add(DeviceCategory.Router, 6, "It is this adapter's gateway");
            if (types.Any(t => t.Contains("InternetGatewayDevice", StringComparison.OrdinalIgnoreCase) || t.Contains("WANDevice", StringComparison.OrdinalIgnoreCase)))
                Add(DeviceCategory.Router, 5, "Announces itself as an internet gateway (UPnP)");
            if (ContainsWord(text, "switch")) Add(DeviceCategory.Switch, 4, "Its description says switch");
            if (ContainsWord(text, "router", "gateway", "firewall")) Add(DeviceCategory.Router, 3, "Its description says router/gateway");
            if (ContainsWord(text, "access point", "unifi ap", "wap")) Add(DeviceCategory.AccessPoint, 3, "Its description says access point");
            if (d.SnmpDescription != null && ContainsWord(d.SnmpDescription.ToLowerInvariant(), "ports", "poe")) Add(DeviceCategory.Switch, 2, "SNMP description lists ports");

            // ---- computers and servers
            if (ports.Contains(3389)) Add(DeviceCategory.Computer, 3, "Port 3389 (Remote Desktop) is open");
            if (ports.Contains(445)) Add(DeviceCategory.Computer, 2, "Port 445 (Windows file sharing) is open");
            if (d.Hostname != null && d.Sources.HasFlag(DiscoverySource.WsDiscovery)) Add(DeviceCategory.Computer, 2, "Windows device discovery and a NetBIOS name");
            if (types.Any(t => t.Contains("Computer", StringComparison.OrdinalIgnoreCase))) Add(DeviceCategory.Computer, 4, "Announces itself as a computer");
            if (types.Any(t => t.Contains("MediaServer", StringComparison.OrdinalIgnoreCase))) Add(DeviceCategory.Server, 2, "Announces a media server (UPnP)");

            // ---- embedded Linux
            if (d.OsHint is "Embedded Linux" or "Linux (OpenWrt)") Add(DeviceCategory.EmbeddedLinux, 2, $"Operating system: {d.OsHint}");
            if (d.OsHint is "Linux (Raspberry Pi OS)") Add(DeviceCategory.EmbeddedLinux, 4, "Raspberry Pi OS");

            // ---- access control words
            if (ContainsWord(text, "door", "access control", "controller", "intercom", "reader")) Add(DeviceCategory.AccessControl, 2, "Its name mentions doors/access control");
            if (ContainsWord(text, "plc", "cpu 15", "s7-", "compactlogix", "controllogix", "micro8")) Add(DeviceCategory.Plc, 3, "Its name says PLC");
            if (ContainsWord(text, "hmi", "panel pc")) Add(DeviceCategory.Industrial, 3, "Its name says HMI");

            // ---- manufacturer (supporting evidence only, never enough on its own for High)
            foreach (var (key, cat, points) in Vendors)
                if (vendor.Contains(key)) { Add(cat, points, $"Made by {d.Vendor}"); break; }

            // ---- fallback
            if (d.WebUrl != null) Add(DeviceCategory.WebDevice, 1, "Has a web page");

            if (score.Count == 0)
            {
                d.Category = DeviceCategory.Unknown;
                d.Confidence = Confidence.Low;
                d.Evidence.Clear();
                if (d.Mac != null) d.Evidence.Add("Answers on the network, but gives nothing away about what it is");
                return;
            }
            var best = score.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key == DeviceCategory.WebDevice ? 1 : 0).First();
            // A web page with no other clue is "Web device"; anything better beats it.
            d.Category = best.Key;
            d.Confidence = best.Value >= 6 ? Confidence.High : best.Value >= 3 ? Confidence.Medium : Confidence.Low;
            if (best.Key == DeviceCategory.WebDevice) d.Confidence = Confidence.Medium; // "has a web page" is certain; that is all it claims
            d.Evidence.Clear();
            d.Evidence.AddRange(why.Where(w => w.Cat == best.Key).Select(w => w.Text));
            foreach (var other in why.Where(w => w.Cat != best.Key && w.Cat != DeviceCategory.WebDevice).Select(w => w.Text).Distinct())
                d.Evidence.Add("Also: " + other);
        }
    }

    /// <summary>
    /// What a device that has no IP yet (heard only asking for one over DHCP) probably is, from its MAC's maker, the
    /// name it asks with (DHCP option 12) and its vendor class (option 60). Shown as "Possibly ..." unless clear.
    /// </summary>
    public static (string Text, List<string> Evidence) Describe(Dhcp.DhcpClient c, string? vendor)
    {
        var why = new List<string> { "Has no IP address: it is asking for one (DHCP) and nothing answers" };
        string v = (vendor ?? "").ToLowerInvariant();
        string host = c.Hostname ?? "";
        if (vendor != null) why.Add("MAC made by " + vendor);
        if (c.Hostname != null) why.Add($"Asks with the name \"{c.Hostname}\"");
        if (c.VendorClass != null) why.Add($"Identifies itself as \"{c.VendorClass}\"");
        // Kantech KT-1/KT-400 use names "KT-xx-xx-xx" (last six digits of the MAC) and the 00:50:F9 block.
        bool ktName = host.StartsWith("KT-", StringComparison.OrdinalIgnoreCase);
        if (v.Contains("kantech") || ktName)
            return (ktName && v.Contains("kantech") ? "Access control (Kantech)" : "Possibly access control (Kantech)", why);
        foreach (var (key, cat, points) in Vendors)
            if (v.Contains(key))
                return (points >= 3 ? Device.CategoryName(cat) : "Possibly " + Device.CategoryName(cat).ToLowerInvariant(), why);
        string vc = c.VendorClass ?? "";
        if (vc.StartsWith("MSFT", StringComparison.OrdinalIgnoreCase)) return ("Computer (Windows)", why);
        if (vc.StartsWith("android", StringComparison.OrdinalIgnoreCase)) return ("Phone / tablet (Android)", why);
        if (vc.StartsWith("udhcp", StringComparison.OrdinalIgnoreCase)) return ("Possibly embedded Linux", why);
        return ("Unknown (no IP yet)", why);
    }

    /// <summary>True when any of <paramref name="words"/> appears as a whole word (so "dvr" does not match "advrt").</summary>
    public static bool ContainsWord(string haystack, params string[] words)
    {
        foreach (var w in words)
        {
            int i = 0;
            while ((i = haystack.IndexOf(w, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool startOk = i == 0 || !char.IsLetterOrDigit(haystack[i - 1]);
                int end = i + w.Length;
                bool endOk = end >= haystack.Length || !char.IsLetter(haystack[end]);
                if (startOk && endOk) return true;
                i = end;
            }
        }
        return false;
    }
}
