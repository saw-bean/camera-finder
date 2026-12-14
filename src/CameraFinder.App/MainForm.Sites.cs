using System.Net;
using CameraFinder.Core.Data;
using CameraFinder.Core.Export;
using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.App;

/// <summary>
/// Customer sites in the main window: the current site (recognized from the network after a scan, or picked on the
/// Sites page), its login and SNMP community, the service report, site files (encrypted export / import), changing
/// passwords on several cameras, and the new-install helper.
/// </summary>
internal sealed partial class MainForm
{
    private Site? _site;

    public Site? CurrentSite => _site;

    private string _isoFooter = "";

    /// <summary>Bottom of the sidebar: the site being worked on, and isolated mode when it is on.</summary>
    private void UpdateFooter()
    {
        _nav.Footer = string.Join("\n", new[] { _site != null ? "Site: " + _site.Name : null, _isoFooter.Length > 0 ? _isoFooter : null }.Where(x => x != null));
        _nav.Invalidate();
    }

    /// <summary>Makes a site the one being worked on (or none), and says so everywhere.</summary>
    public void SetSite(Site? site)
    {
        _site = site;
        UpdateFooter();
        UpdateHeader();
        _sites.Reload();
        if (_panel.Tools != null && _web != null) _panel.Tools = CreateDeviceTools(); // the site's login and community
    }

    /// <summary>Opens a site: it becomes the current one and Device Manager shows (scan to see its devices).</summary>
    public void OpenSite(Site site)
    {
        SetSite(_svc.Store.GetSite(site.Id) ?? site);
        AppendLog($"Working on the site {site.Name}.");
        ShowPage(_discovery);
        ShowList();
    }

    /// <summary>What the laptop sees of the network it is plugged into, after a scan.</summary>
    public NetworkFingerprint? CurrentNetwork()
    {
        if (_engine == null) return null;
        var adapter = _demoSite?.Laptop ?? _adapterNow?.Invoke() ?? _scanAdapter;
        var gateways = adapter?.Gateways.Select(g => g.ToString()).Distinct().ToList() ?? new List<string>();
        var devices = _engine.Devices.ToList();
        string? gatewayMac = gateways.Select(g => devices.FirstOrDefault(d => d.Ip.ToString() == g)?.Mac).FirstOrDefault(m => m != null);
        var ranges = devices.Where(d => !Ipv4.IsLinkLocal(d.Ip)).Select(d => Subnet.Of(d.Ip, 24))
            .GroupBy(r => r).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(10).ToList();
        if (ranges.Count == 0 && gateways.Count == 0) return null;
        return new NetworkFingerprint(gateways, gatewayMac, ranges);
    }

    /// <summary>
    /// After a scan: which saved site is this? A recognized site becomes the current one and learns what it did not
    /// know yet. A site picked by hand on another network is kept, but not taught that network.
    /// </summary>
    private void RecognizeSite()
    {
        try
        {
            if (CurrentNetwork() is not { } net) return;
            var sites = _svc.Store.Sites();
            var match = SiteMatcher.Match(sites, net);
            if (match != null && match.Site.Id != _site?.Id)
            {
                if (_site != null) AppendLog($"This network looks like the site {match.Site.Name} ({match.Reason}), not {_site.Name}. Switched to {match.Site.Name}.");
                else AppendLog($"Recognized the site {match.Site.Name}: {match.Reason}.");
                _site = match.Site;
            }
            if (_site is { } s)
            {
                bool knowsNothing = s.Gateway == null && s.GatewayMac == null && s.Ranges.Count == 0;
                bool same = match?.Site.Id == s.Id;
                if (!same && !knowsNothing)
                    AppendLog($"This network does not look like {s.Name}. Its devices are filed under {s.Name} anyway; pick another site on Sites if that is wrong.");
                var learned = same || knowsNothing ? SiteMatcher.Learn(s, net) : s;
                SetSite(_svc.Store.SaveSite(learned with { LastVisit = DateTime.Now }));
            }
            else _sites.Suggest(net);
        }
        catch (Exception ex) { _svc.Log.Error("Site recognition: " + ex.Message); }
    }

    // ------------------------------------------------------------------ sites: new, edit, delete

    public void EditSite(Site? site)
    {
        var start = site ?? (CurrentNetwork() is { } net ? SiteMatcher.Learn(new Site(), net) : new Site());
        var saved = SiteDialog.Show(this, start, _svc.Logins, _svc.Store);
        if (saved == null) return;
        AppendLog(site == null ? $"New site: {saved.Name}." : $"Site {saved.Name} saved.");
        if (site == null || _site?.Id == saved.Id) SetSite(saved);
        _sites.Reload();
    }

    public void DeleteSite(Site site)
    {
        if (MessageBox.Show(this, $"Delete the site {site.Name}?\n\nIts {site.DeviceCount} device(s) stay in Saved devices, with their names and notes. " +
                "The site's own login and SNMP community are forgotten.", "Delete site", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _svc.Store.DeleteSite(site.Id);
        _svc.Logins.Forget(CredentialStore.SiteLoginKey(site.Id));
        _svc.Logins.Forget(CredentialStore.SiteSnmpKey(site.Id));
        if (_site?.Id == site.Id) SetSite(null);
        AppendLog($"Site {site.Name} deleted.");
        _sites.Reload();
    }

    // ------------------------------------------------------------------ service report

    /// <summary>The service report for a site visit: the devices checked now (or, before a scan, the site's saved ones).</summary>
    public void ShowReport(Site? site)
    {
        site ??= _site;
        var devices = new List<ReportDevice>();
        var shown = _rows.Values.Select(i => i.Tag).OfType<Device>().ToList();
        foreach (var d in shown)
        {
            var p = _profiles.GetValueOrDefault(ProfileKey(d));
            StatusSummary? s = _plain.GetValueOrDefault(d);
            string name, type, maker, model;
            lock (d) { name = p?.FriendlyName ?? d.Description; type = d.CategoryText; maker = d.Vendor ?? ""; model = d.Model ?? ""; }
            devices.Add(new ReportDevice(name, d.Ip.ToString(), d.Mac, type, maker, model,
                s?.Level ?? StatusLevel.Info, s?.Headline ?? "Not checked", s?.Advice));
        }
        if (devices.Count == 0 && site != null)
            foreach (var p in _svc.Store.SiteDevices(site.Id))
                devices.Add(new ReportDevice(p.DisplayName, p.Ip, p.Mac, p.Category ?? "", p.Vendor, p.Model, StatusLevel.Info, "Not checked on this visit", null));
        var input = new ReportInput
        {
            SiteName = site?.Name ?? "This network",
            Address = site?.Address,
            Contact = site?.Contact,
            Technician = _svc.Settings.Technician,
            Visit = LastScan ?? DateTime.Now,
            Devices = devices,
            Changes = ServiceReport.Changes(_logLines),
        };
        ReportDialog.Show(this, input, technician =>
        {
            if (technician != _svc.Settings.Technician)
                try { _svc.SaveSettings(_svc.Settings with { Technician = technician }); } catch (ArgumentException) { }
        }, AppendLog);
    }

    // ------------------------------------------------------------------ site files

    public void ExportSite(Site site)
    {
        var ask = SiteFilePassword.Ask(this, export: true, site.Name);
        if (ask == null) return;
        var (password, includeLogins) = ask.Value;
        var devices = _svc.Store.SiteDevices(site.Id);
        var logins = new List<SavedLogin>();
        string? community = null;
        if (includeLogins)
        {
            var macs = devices.Where(p => p.Mac != null).Select(p => CredentialStore.KeyFor(p.Mac, p.Ip)).ToHashSet();
            var ips = devices.Where(p => p.Mac == null).Select(p => CredentialStore.KeyFor(null, p.Ip)).ToHashSet();
            foreach (var key in _svc.Logins.Keys())
            {
                string device = key.Split('#')[0];
                bool mine = macs.Contains(device) || ips.Contains(device) || key == CredentialStore.SiteLoginKey(site.Id);
                if (mine && _svc.Logins.Get(key) is { } c) logins.Add(new SavedLogin(key, c.User, c.Password));
            }
            community = _svc.Logins.Get(CredentialStore.SiteSnmpKey(site.Id))?.Password;
        }
        using var dlg = new SaveFileDialog
        {
            Filter = "Camera Finder site (*.cfsite)|*.cfsite", Title = "Export site",
            FileName = string.Concat(site.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + SiteFile.Extension,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var package = new SitePackage { Site = site, Devices = devices, Logins = logins, SnmpCommunity = community, Exported = DateTime.Now };
            File.WriteAllText(dlg.FileName, SiteFile.Write(package, password));
            AppendLog($"Site {site.Name} exported: {devices.Count} device(s), {logins.Count} login(s), encrypted, to {dlg.FileName}.");
            MessageBox.Show(this, $"Saved {Path.GetFileName(dlg.FileName)}: {devices.Count} device(s)" + (includeLogins ? $" and {logins.Count} login(s)" : "") +
                ".\n\nGive the password separately (by phone, not in the same e-mail). Without it the file shows nothing.",
                "Export site", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, "Not saved: " + ex.Message, "Export site", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    public void ImportSite()
    {
        using var dlg = new OpenFileDialog { Filter = "Camera Finder site (*.cfsite)|*.cfsite|All files (*.*)|*.*", Title = "Import site" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string text;
        try { text = File.ReadAllText(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import site", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        while (true)
        {
            var ask = SiteFilePassword.Ask(this, export: false, Path.GetFileNameWithoutExtension(dlg.FileName));
            if (ask == null) return;
            try
            {
                var package = SiteFile.Read(text, ask.Value.Password);
                var (site, skipped) = _svc.Store.ImportSite(package.Site, package.Devices);
                int logins = 0;
                foreach (var l in package.Logins)
                {
                    string key = l.Key.StartsWith("site:", StringComparison.Ordinal) ? CredentialStore.SiteLoginKey(site.Id) : l.Key;
                    if (!CredentialStore.IsDeviceKey(key) && !key.StartsWith("site:", StringComparison.Ordinal)) continue; // only logins this file may hold
                    _svc.Logins.Save(key, new Credentials(l.User, l.Password));
                    logins++;
                }
                if (package.SnmpCommunity is { Length: > 0 } c) _svc.Logins.Save(CredentialStore.SiteSnmpKey(site.Id), new Credentials("snmp", c));
                _profiles = LoadProfiles();
                _sites.Reload();
                AppendLog($"Imported the site {site.Name}: {site.DeviceCount} device(s), {logins} login(s).");
                MessageBox.Show(this, $"Imported {site.Name}: {site.DeviceCount} device(s) and {logins} login(s)." +
                    (skipped.Count > 0 ? $"\n\nNot imported:\n{string.Join("\n", skipped.Take(10))}" : ""), "Import site", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            catch (ArgumentException ex)
            {
                if (MessageBox.Show(this, ex.Message, "Import site", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return;
            }
        }
    }

    // ------------------------------------------------------------------ several cameras: passwords, new install

    /// <summary>Changes one user's password on the selected cameras, with each camera's saved login.</summary>
    private async Task ChangePasswordSeveralAsync(IReadOnlyList<Device> picked)
    {
        if (_engine == null || _panel.Tools is not { } tools) { AppendLog("Run a scan first."); return; }
        var cams = picked.Where(d => d.Kind == DeviceKind.Camera).ToList();
        if (cams.Count == 0) { MessageBox.Show(this, "None of the selected devices is a camera.", "Change password", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        var ask = NewPasswordDialog.Ask(this, cams.Count);
        if (ask == null) return;
        var (user, password) = ask.Value;
        int ok = 0, skipped = 0;
        var failed = new List<string>();
        foreach (var d in cams)
        {
            var t = new CameraTarget(d, DevicePanel.PickLogin(d, tools, LoginService.Onvif), tools.SourceFor(d.Ip));
            if (t.Login == null) { skipped++; AppendLog($"{d.Ip}: password not changed (no saved login)."); continue; }
            var r = await Task.Run(() => OnvifAdmin.SetPasswordAsync(d.Ip, t.OnvifPort, t.Login, t.Source, user, password, CancellationToken.None));
            AppendLog($"{d.Ip}: change password of \"{user}\": {r.Message}");
            if (r.Ok)
            {
                ok++;
                if (t.Login.User == user) DevicePanel.SaveChangedLogin(d, tools, new Credentials(user, password));
            }
            else failed.Add($"{d.Ip}: {r.Message}");
        }
        if (_site != null && ok > 0 && _svc.Logins.Get(CredentialStore.SiteLoginKey(_site.Id)) is { } siteLogin && siteLogin.User == user)
            _svc.Logins.Save(CredentialStore.SiteLoginKey(_site.Id), new Credentials(user, password));
        MessageBox.Show(this, $"Password of \"{user}\" changed on {ok} of {cams.Count} camera(s)." +
            (skipped > 0 ? $"\n{skipped} had no saved login and were skipped (log in on the camera's page first)." : "") +
            (failed.Count > 0 ? "\n\nNot changed:\n" + string.Join("\n", failed.Take(10)) : "") +
            "\n\nRecorders and software that log in to these cameras need the new password too.",
            "Change password", MessageBoxButtons.OK, ok == cams.Count ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    /// <summary>The new-install helper: the usual steps for freshly installed cameras, one button each.</summary>
    private void NewInstall(IReadOnlyList<Device> picked)
    {
        var cams = picked.Where(d => d.Kind == DeviceKind.Camera).ToList();
        if (cams.Count == 0)
        {
            MessageBox.Show(this, "Select the new cameras first (Ctrl-click them, or the Cameras filter and Ctrl+A).", "New install", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        NewInstallWindow.ShowFor(this, cams, new NewInstallSteps
        {
            Addresses = () => BatchCamerasAsync(clocks: false, cams),
            Clocks = () => BatchCamerasAsync(clocks: true, cams),
            Passwords = () => ChangePasswordSeveralAsync(cams),
            Names = () => { NameCamerasDialog.Show(this, cams, d => _profiles.GetValueOrDefault(ProfileKey(d)), SaveProfileQuietly); return Task.CompletedTask; },
            FileUnderSite = () => { FileUnderSite(cams); return Task.CompletedTask; },
            Report = () => { ShowReport(_site); return Task.CompletedTask; },
            SiteName = () => _site?.Name,
        });
    }

    /// <summary>Saves the cameras under the current site (asks for a site first if there is none).</summary>
    private void FileUnderSite(IReadOnlyList<Device> cams)
    {
        if (_site == null)
        {
            if (MessageBox.Show(this, "No site is picked. Make a new site for this network now?", "Save to the site", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            EditSite(null);
            if (_site == null) return;
        }
        int n = 0;
        foreach (var d in cams)
        {
            var existing = _profiles.GetValueOrDefault(ProfileKey(d));
            string? vendor, model, host;
            lock (d) { vendor = d.Vendor; model = d.Model ?? d.Name; host = d.Hostname; }
            var p = (existing ?? new DeviceProfile { Ip = d.Ip.ToString(), Mac = d.Mac }) with
            {
                Saved = true, SiteId = _site.Id, Vendor = existing?.Vendor ?? vendor, Model = existing?.Model ?? model, Hostname = existing?.Hostname ?? host,
                Category = existing?.Category ?? Device.CategoryName(d.Category),
            };
            try { SaveProfileQuietly(p); n++; } catch (ArgumentException ex) { AppendLog($"{d.Ip}: not saved: {ex.Message}"); }
        }
        AppendLog($"{n} camera(s) saved under the site {_site.Name}.");
        SetSite(_svc.Store.GetSite(_site.Id));
        MessageBox.Show(this, $"{n} camera(s) saved under {_site?.Name}.", "Save to the site", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Saves a profile and refreshes its row (no message).</summary>
    private void SaveProfileQuietly(DeviceProfile p)
    {
        var saved = _svc.Store.Save(p with { SiteId = p.SiteId ?? _site?.Id });
        _profiles = LoadProfiles();
        if (_engine?.Devices.FirstOrDefault(d => d.Ip.ToString() == saved.Ip) is { } dev) UpsertRow(dev);
    }

    // ------------------------------------------------------------------ page header

    private readonly Label _pageTitle = new() { AutoSize = true, Margin = Padding.Empty };
    private readonly Label _pageSub = new() { AutoSize = true, Tag = "secondary", Margin = new Padding(1, 2, 0, 0) };

    /// <summary>The title over every page, with one line on what it is for (and the site, where it matters).</summary>
    private void UpdateHeader()
    {
        if (_nav.Current is not { } page) return;
        _pageTitle.Text = page.Title;
        string sub = page.Subtitle;
        if (page == _discovery)
            sub = _site != null ? $"The devices of {_site.Name}. Scan (F5), filter, pick several with Ctrl-click." : sub;
        _pageSub.Text = sub;
        // Device Manager needs every pixel for the list: the sidebar already says where you are.
        _pageHeader.Visible = page != _discovery;
    }
}
