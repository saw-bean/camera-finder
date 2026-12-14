using System.Net;
using System.Text;
using System.Text.Json;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Data;

/// <summary>A device remembered in the inventory: what the scan found plus what the user added.</summary>
/// <summary>One change made to a device, as recorded.</summary>
public sealed record DeviceChange(DateTime Time, string Ip, string Text, string? Technician);

public sealed record DeviceProfile
{
    public long Id { get; init; }
    public string? Mac { get; init; }
    public string Ip { get; init; } = "";
    public string? FriendlyName { get; init; }
    /// <summary>The user's category, or the scan's when the user did not choose one.</summary>
    public string? Category { get; init; }
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    public string? Hostname { get; init; }
    public string? Notes { get; init; }
    public string? WebUrl { get; init; }
    public List<string> CustomUrls { get; init; } = new();
    public List<int> CustomPorts { get; init; } = new();
    /// <summary>Saved by the user (Inventory). Unsaved rows are the scan cache ("seen before").</summary>
    public bool Saved { get; init; }
    /// <summary>The customer site the device was last found at (Sites), or null.</summary>
    public long? SiteId { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastSeen { get; init; }

    public string DisplayName => FriendlyName is { Length: > 0 } ? FriendlyName : Model ?? Hostname ?? Ip;
}

/// <summary>One scan in the discovery history.</summary>
public sealed record ScanRecord(long Id, DateTime Started, DateTime Finished, string Adapter, string Ranges, int Devices, int Cameras, bool SafeMode);

/// <summary>A device as one scan saw it.</summary>
public sealed record ScanDevice(string Ip, string? Mac, string? Vendor, string Category, string Confidence, string Description, string Ports, string FoundBy, string? WebUrl);

public sealed record HistoryEntry(string Url, string Title, DateTime Visited);

/// <summary>
/// The local database (%LOCALAPPDATA%\CameraFinder\inventory.db): saved devices and notes, discovery history,
/// browser history, certificate exceptions and settings. Versioned migrations run on open. No passwords are stored
/// here: logins stay in the DPAPI-encrypted credential file.
/// </summary>
public sealed partial class DeviceStore : IDisposable
{
    private readonly SqliteDb _db;

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraFinder", "inventory.db");

    /// <summary>Schema versions, in order. Never edit a released one: add the next.</summary>
    private static readonly string[] Migrations =
    {
        // 1: first release of the inventory
        """
        CREATE TABLE devices (
            id INTEGER PRIMARY KEY, mac TEXT, ip TEXT NOT NULL, friendly_name TEXT, category TEXT, vendor TEXT, model TEXT,
            hostname TEXT, notes TEXT, web_url TEXT, custom_urls TEXT NOT NULL DEFAULT '[]', custom_ports TEXT NOT NULL DEFAULT '[]',
            saved INTEGER NOT NULL DEFAULT 0, first_seen TEXT NOT NULL, last_seen TEXT NOT NULL);
        CREATE UNIQUE INDEX devices_mac ON devices(mac) WHERE mac IS NOT NULL;
        CREATE INDEX devices_ip ON devices(ip);
        CREATE TABLE scans (
            id INTEGER PRIMARY KEY, started TEXT NOT NULL, finished TEXT NOT NULL, adapter TEXT, ranges TEXT,
            device_count INTEGER NOT NULL, cameras INTEGER NOT NULL, safe_mode INTEGER NOT NULL);
        CREATE TABLE scan_devices (
            scan_id INTEGER NOT NULL REFERENCES scans(id) ON DELETE CASCADE, ip TEXT NOT NULL, mac TEXT, vendor TEXT,
            category TEXT, confidence TEXT, description TEXT, ports TEXT, found_by TEXT, web_url TEXT);
        CREATE INDEX scan_devices_scan ON scan_devices(scan_id);
        CREATE TABLE browser_history (id INTEGER PRIMARY KEY, url TEXT NOT NULL, title TEXT, visited TEXT NOT NULL);
        CREATE TABLE cert_exceptions (host TEXT NOT NULL, thumbprint TEXT NOT NULL, added TEXT NOT NULL, PRIMARY KEY (host, thumbprint));
        CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,
        // 2: customer sites; devices and scans remember the site they were found at
        """
        CREATE TABLE sites (
            id INTEGER PRIMARY KEY, name TEXT NOT NULL, address TEXT, contact TEXT, notes TEXT, gateway TEXT, gateway_mac TEXT,
            ranges TEXT NOT NULL DEFAULT '[]', created TEXT NOT NULL, last_visit TEXT);
        ALTER TABLE devices ADD COLUMN site_id INTEGER;
        ALTER TABLE scans ADD COLUMN site_id INTEGER;
        CREATE INDEX devices_site ON devices(site_id);
        """,
        // 3: change history: what was changed on a device, when and by whom (survives restarts, kept per device)
        """
        CREATE TABLE changes (
            id INTEGER PRIMARY KEY, device_key TEXT NOT NULL, ip TEXT NOT NULL, time TEXT NOT NULL, text TEXT NOT NULL, technician TEXT, site_id INTEGER);
        CREATE INDEX changes_device ON changes(device_key, time);
        """,
    };

    /// <summary>The schema version this Camera Finder writes.</summary>
    public static int LatestSchema => Migrations.Length;

    public DeviceStore(string? path = null)
    {
        _db = SqliteDb.Open(path ?? DefaultPath);
        Migrate();
    }

    public int SchemaVersion => (int)(long)(_db.Scalar("PRAGMA user_version") ?? 0L);

    private void Migrate()
    {
        int version = SchemaVersion;
        if (version > Migrations.Length)
            throw new SqliteException($"The inventory was written by a newer Camera Finder (schema {version}); update Camera Finder.");
        for (int v = version; v < Migrations.Length; v++)
        {
            int next = v + 1;
            _db.InTransaction(() =>
            {
                foreach (var stmt in Migrations[v].Split(';').Select(x => x.Trim()).Where(x => x.Length > 0)) _db.Execute(stmt);
                _db.Execute($"PRAGMA user_version = {next}");
            });
        }
    }

    // ------------------------------------------------------------------ change history

    /// <summary>The key a device's history is kept under: its MAC (it keeps it when its address changes), else its IP.</summary>
    public static string ChangeKey(string? mac, string ip) => mac is { Length: > 0 } m ? "mac:" + m.ToUpperInvariant() : "ip:" + ip;

    /// <summary>Records a change made to a device (a new address, the clock, a restart, settings, a password).</summary>
    public void RecordChange(string? mac, string ip, string text, string? technician, long? siteId, DateTime? when = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _db.Execute("INSERT INTO changes (device_key, ip, time, text, technician, site_id) VALUES (?, ?, ?, ?, ?, ?)",
            ChangeKey(mac, ip), ip, when ?? DateTime.Now, text.Length > 500 ? text[..500] : text, technician, siteId);
    }

    /// <summary>A device's changes, newest first.</summary>
    public List<DeviceChange> Changes(string? mac, string ip, int max = 50)
    {
        var keys = new List<string> { ChangeKey(mac, ip) };
        if (mac != null) keys.Add(ChangeKey(null, ip)); // changes recorded before its MAC was known
        return _db.Query($"SELECT * FROM changes WHERE device_key IN ({string.Join(",", keys.Select(_ => "?"))}) ORDER BY time DESC LIMIT {Math.Clamp(max, 1, 500)}",
                keys.Cast<object?>().ToArray())
            .Select(r => new DeviceChange(Date(r["time"]), (string)r["ip"]!, (string)r["text"]!, r["technician"] as string)).ToList();
    }

    // ------------------------------------------------------------------ devices

    /// <summary>
    /// Records a finished scan in the history and refreshes "last seen" for every device in the inventory cache.
    /// Returns the scan id.
    /// </summary>
    /// <param name="siteId">The customer site the scan was made at: its devices are filed under it.</param>
    public long RecordScan(DateTime started, string adapter, IEnumerable<Subnet> ranges, bool safeMode, IReadOnlyCollection<Device> devices, long? siteId = null)
    {
        long id = 0;
        var now = DateTime.Now;
        _db.InTransaction(() =>
        {
            _db.Execute("INSERT INTO scans (started, finished, adapter, ranges, device_count, cameras, safe_mode, site_id) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                started, now, adapter, string.Join(", ", ranges), devices.Count, devices.Count(d => d.Kind == DeviceKind.Camera), safeMode, siteId);
            id = _db.LastInsertId;
            foreach (var d in devices)
            {
                string category, confidence, description, ports, foundBy;
                string? mac, vendor, model, hostname, web;
                lock (d)
                {
                    category = d.CategoryText; confidence = d.Confidence.ToString(); description = d.Description; ports = d.OpenPortsText;
                    mac = d.Mac?.ToUpperInvariant(); vendor = d.Vendor; model = d.Model ?? d.Name; hostname = d.Hostname; web = d.WebUrl;
                }
                foundBy = d.FoundBy;
                _db.Execute("INSERT INTO scan_devices (scan_id, ip, mac, vendor, category, confidence, description, ports, found_by, web_url) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    id, d.Ip.ToString(), mac, vendor, category, confidence, description, ports, foundBy, web);

                var existing = Find(mac, d.Ip.ToString());
                if (existing == null)
                    _db.Execute("INSERT INTO devices (mac, ip, category, vendor, model, hostname, web_url, first_seen, last_seen, site_id) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                        mac, d.Ip.ToString(), category, vendor, model, hostname, web, now, now, siteId);
                else
                    _db.Execute("UPDATE devices SET ip = ?, mac = COALESCE(mac, ?), vendor = COALESCE(?, vendor), model = COALESCE(?, model), hostname = COALESCE(?, hostname), " +
                                "web_url = COALESCE(?, web_url), category = CASE WHEN saved = 1 AND category IS NOT NULL THEN category ELSE ? END, last_seen = ?, " +
                                "site_id = COALESCE(?, site_id) WHERE id = ?",
                        d.Ip.ToString(), mac, vendor, model, hostname, web, category, now, siteId, existing.Id);
            }
        });
        return id;
    }

    /// <summary>The remembered device with this MAC (preferred) or, for devices without a MAC, this IP.</summary>
    public DeviceProfile? Find(string? mac, string ip)
    {
        var rows = mac != null
            ? _db.Query("SELECT * FROM devices WHERE mac = ?", mac.ToUpperInvariant())
            : _db.Query("SELECT * FROM devices WHERE mac IS NULL AND ip = ?", ip);
        return rows.Select(ToProfile).FirstOrDefault();
    }

    public List<DeviceProfile> Devices(bool savedOnly) =>
        _db.Query("SELECT * FROM devices" + (savedOnly ? " WHERE saved = 1" : "") + " ORDER BY saved DESC, last_seen DESC").Select(ToProfile).ToList();

    public DeviceProfile? Get(long id) => _db.Query("SELECT * FROM devices WHERE id = ?", id).Select(ToProfile).FirstOrDefault();

    /// <summary>Saves the user's details for a device (creates it if new). Returns the stored profile.</summary>
    public DeviceProfile Save(DeviceProfile p)
    {
        Check(p);
        var now = DateTime.Now;
        var existing = p.Id > 0 ? Get(p.Id) : Find(p.Mac, p.Ip);
        string urls = JsonSerializer.Serialize(p.CustomUrls), ports = JsonSerializer.Serialize(p.CustomPorts);
        if (existing == null)
        {
            _db.Execute("INSERT INTO devices (mac, ip, friendly_name, category, vendor, model, hostname, notes, web_url, custom_urls, custom_ports, saved, first_seen, last_seen, site_id) " +
                        "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 1, ?, ?, ?)",
                p.Mac?.ToUpperInvariant(), p.Ip, p.FriendlyName, p.Category, p.Vendor, p.Model, p.Hostname, p.Notes, p.WebUrl, urls, ports,
                p.FirstSeen == default ? now : p.FirstSeen, p.LastSeen == default ? now : p.LastSeen, p.SiteId);
            return Get(_db.LastInsertId)!;
        }
        _db.Execute("UPDATE devices SET friendly_name = ?, category = ?, notes = ?, custom_urls = ?, custom_ports = ?, web_url = COALESCE(?, web_url), " +
                    "site_id = COALESCE(?, site_id), saved = 1 WHERE id = ?",
            p.FriendlyName, p.Category, p.Notes, urls, ports, p.WebUrl, p.SiteId, existing.Id);
        return Get(existing.Id)!;
    }

    /// <summary>Forgets a device: profile, notes and cache entry (the history keeps what each scan saw).</summary>
    public bool Forget(long id) => _db.Execute("DELETE FROM devices WHERE id = ?", id) > 0;

    private static void Check(DeviceProfile p)
    {
        if (RequestIp(p.Ip) == null) throw new ArgumentException($"{p.Ip} is not an IPv4 address.");
        if (p.Mac != null && p.Mac.Count(Uri.IsHexDigit) != 12) throw new ArgumentException($"{p.Mac} is not a MAC address.");
        if ((p.FriendlyName?.Length ?? 0) > 200 || (p.Notes?.Length ?? 0) > 20000 || (p.Category?.Length ?? 0) > 60) throw new ArgumentException("Text too long.");
        if (p.CustomUrls.Count > 50 || p.CustomUrls.Any(u => u.Length > 500 || !Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "rtsp")))
            throw new ArgumentException("Saved links must be http://, https:// or rtsp:// addresses.");
        if (p.CustomPorts.Count > 50 || p.CustomPorts.Any(x => x is < 1 or > 65535)) throw new ArgumentException("Ports must be 1-65535.");
    }

    private static IPAddress? RequestIp(string s) =>
        IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && s.Count(c => c == '.') == 3 ? ip : null;

    private static DeviceProfile ToProfile(Dictionary<string, object?> r) => new()
    {
        Id = (long)r["id"]!,
        Mac = r["mac"] as string,
        Ip = (string)r["ip"]!,
        FriendlyName = r["friendly_name"] as string,
        Category = r["category"] as string,
        Vendor = r["vendor"] as string,
        Model = r["model"] as string,
        Hostname = r["hostname"] as string,
        Notes = r["notes"] as string,
        WebUrl = r["web_url"] as string,
        CustomUrls = JsonSerializer.Deserialize<List<string>>((string?)r["custom_urls"] ?? "[]") ?? new(),
        CustomPorts = JsonSerializer.Deserialize<List<int>>((string?)r["custom_ports"] ?? "[]") ?? new(),
        Saved = (long)r["saved"]! == 1,
        SiteId = r.TryGetValue("site_id", out var site) && site is long sid ? sid : null,
        FirstSeen = Date(r["first_seen"]),
        LastSeen = Date(r["last_seen"]),
    };

    private static DateTime Date(object? v) => v is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : default;

    // ------------------------------------------------------------------ history

    public List<ScanRecord> Scans(int limit = 200) =>
        _db.Query("SELECT * FROM scans ORDER BY id DESC LIMIT ?", limit).Select(r => new ScanRecord(
            (long)r["id"]!, Date(r["started"]), Date(r["finished"]), r["adapter"] as string ?? "", r["ranges"] as string ?? "",
            (int)(long)r["device_count"]!, (int)(long)r["cameras"]!, (long)r["safe_mode"]! == 1)).ToList();

    public List<ScanDevice> ScanDevices(long scanId) =>
        _db.Query("SELECT * FROM scan_devices WHERE scan_id = ? ORDER BY ip", scanId).Select(r => new ScanDevice(
            (string)r["ip"]!, r["mac"] as string, r["vendor"] as string, r["category"] as string ?? "", r["confidence"] as string ?? "",
            r["description"] as string ?? "", r["ports"] as string ?? "", r["found_by"] as string ?? "", r["web_url"] as string))
        .OrderBy(d => IPAddress.TryParse(d.Ip, out var ip) ? Ipv4.ToUInt(ip) : 0).ToList();

    public void DeleteScan(long id) => _db.Execute("DELETE FROM scans WHERE id = ?", id);

    public void ClearHistory() => _db.Execute("DELETE FROM scans");

    // ------------------------------------------------------------------ browser

    public void AddVisit(string url, string title)
    {
        if (url.Length > 2000) return;
        _db.Execute("INSERT INTO browser_history (url, title, visited) VALUES (?, ?, ?)", url, title.Length > 300 ? title[..300] : title, DateTime.Now);
        _db.Execute("DELETE FROM browser_history WHERE id <= (SELECT MAX(id) - 2000 FROM browser_history)");
    }

    public List<HistoryEntry> Visits(int limit = 200) =>
        _db.Query("SELECT url, title, visited FROM browser_history ORDER BY id DESC LIMIT ?", limit)
            .Select(r => new HistoryEntry((string)r["url"]!, r["title"] as string ?? "", Date(r["visited"]))).ToList();

    public void ClearVisits() => _db.Execute("DELETE FROM browser_history");

    /// <summary>The user chose to trust this certificate (SHA-256 thumbprint) for this host:port, and only this one.</summary>
    public void TrustCertificate(string host, string thumbprint) =>
        _db.Execute("INSERT OR REPLACE INTO cert_exceptions (host, thumbprint, added) VALUES (?, ?, ?)", host.ToLowerInvariant(), thumbprint.ToUpperInvariant(), DateTime.Now);

    public bool IsTrusted(string host, string thumbprint) =>
        _db.Scalar("SELECT 1 FROM cert_exceptions WHERE host = ? AND thumbprint = ?", host.ToLowerInvariant(), thumbprint.ToUpperInvariant()) != null;

    public List<(string Host, string Thumbprint, DateTime Added)> TrustedCertificates() =>
        _db.Query("SELECT * FROM cert_exceptions ORDER BY added DESC").Select(r => ((string)r["host"]!, (string)r["thumbprint"]!, Date(r["added"]))).ToList();

    public void RemoveCertificate(string host, string thumbprint) =>
        _db.Execute("DELETE FROM cert_exceptions WHERE host = ? AND thumbprint = ?", host.ToLowerInvariant(), thumbprint.ToUpperInvariant());

    // ------------------------------------------------------------------ settings

    public AppSettings LoadSettings()
    {
        try
        {
            return _db.Scalar("SELECT value FROM settings WHERE key = 'app'") is string json
                ? JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException) { return new AppSettings(); }
    }

    public void SaveSettings(AppSettings s)
    {
        var problems = s.Validate();
        if (problems.Count > 0) throw new ArgumentException(string.Join(" ", problems));
        _db.Execute("INSERT OR REPLACE INTO settings (key, value) VALUES ('app', ?)", JsonSerializer.Serialize(s));
    }

    // ------------------------------------------------------------------ export / import

    private static readonly JsonSerializerOptions JsonExport = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ExportJson(bool savedOnly = true) =>
        JsonSerializer.Serialize(new { format = "camera-finder-inventory", version = 1, exported = DateTime.Now, devices = Devices(savedOnly) }, JsonExport);

    public string ExportCsv(bool savedOnly = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Csv("Name", "IP", "MAC", "Category", "Manufacturer", "Model", "Host name", "Web page", "Links", "Ports", "Notes", "First seen", "Last seen"));
        foreach (var p in Devices(savedOnly))
            sb.AppendLine(Csv(p.FriendlyName ?? "", p.Ip, p.Mac ?? "", p.Category ?? "", p.Vendor ?? "", p.Model ?? "", p.Hostname ?? "", p.WebUrl ?? "",
                string.Join(" ", p.CustomUrls), string.Join(" ", p.CustomPorts), p.Notes ?? "", p.FirstSeen.ToString("yyyy-MM-dd HH:mm"), p.LastSeen.ToString("yyyy-MM-dd HH:mm")));
        return sb.ToString();
    }

    /// <summary>Imports profiles from <see cref="ExportJson"/>. Returns (imported, skipped with the reasons).</summary>
    public (int Imported, List<string> Skipped) ImportJson(string json)
    {
        if (json.Length > 10 * 1024 * 1024) throw new ArgumentException("File too large (over 10 MB).");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement;
        if (!root.TryGetProperty("format", out var f) || f.GetString() != "camera-finder-inventory" || !root.TryGetProperty("devices", out var devices))
            throw new ArgumentException("Not a Camera Finder inventory file.");
        int imported = 0;
        var skipped = new List<string>();
        foreach (var e in devices.EnumerateArray())
        {
            DeviceProfile? p;
            try { p = e.Deserialize<DeviceProfile>(JsonExport); }
            catch (JsonException ex) { skipped.Add(ex.Message); continue; }
            if (p == null) continue;
            try { Save(p with { Id = 0 }); imported++; }
            catch (ArgumentException ex) { skipped.Add($"{p.Ip}: {ex.Message}"); }
        }
        return (imported, skipped);
    }

    private static string Csv(params string[] cells) => string.Join(",", cells.Select(s =>
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s; // no spreadsheet formulas from device text
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }));

    public void Dispose() => _db.Dispose();
}
