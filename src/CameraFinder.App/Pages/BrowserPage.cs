using System.Security.Cryptography.X509Certificates;
using CameraFinder.Core.Model;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CameraFinder.App;

/// <summary>
/// The built-in browser (Microsoft Edge WebView2): device pages open here, in tabs. Each device gets its own browser
/// profile, so logins and cookies of one device never leak to another. Certificate errors are never ignored silently:
/// a bar explains the problem and the user can trust that one certificate for that one device (stored by thumbprint).
/// Pages cannot use the camera, microphone, location or notifications, and passwords are never saved by the browser.
/// </summary>
internal sealed class BrowserPage : Page
{
    private readonly IShell _shell;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill, Margin = new Padding(6, 6, 6, 3), MinimumSize = new Size(200, 0), PlaceholderText = "Device address, e.g. 192.168.1.64" };
    private readonly FluentButton _back = IconButton("", "Back"), _forward = IconButton("", "Forward"), _reload = IconButton("", "Refresh"),
        _home = IconButton("", "Home (the device's start page)"), _newTab = IconButton("", "New tab"), _close = IconButton("", "Close tab"),
        _zoomOut = IconButton("", "Zoom out"), _zoomIn = IconButton("", "Zoom in"), _full = IconButton("", "Full screen (Esc to leave)"),
        _external = IconButton("", "Open in your default browser"), _clear = IconButton("", "Clear this device's cookies and logins"),
        _video = IconButton("\uE714", "Video: watch it in Camera Finder, or open the page in compatibility mode for an old plugin");
    // Shown when a camera page wants an old video plugin (ActiveX/NPAPI), which no modern browser can run.
    private readonly Panel _pluginBar = new() { Dock = DockStyle.Top, Height = 0, Padding = new Padding(10, 6, 10, 6) };
    private readonly Label _pluginText = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Text = "This camera's page wants its old video plugin. Modern browsers (this one too) can't run it, so installing it here won't help." };
    private readonly FluentButton _watchLive = Ui.Btn("▶ Watch live in Camera Finder", primary: true, minWidth: 210);
    private readonly FluentButton _compat = Ui.Btn("Open in compatibility mode", minWidth: 190);
    private readonly FluentButton _pluginClose = Ui.Btn("✕", minWidth: 36);
    private readonly ContextMenuStrip _videoMenu = new();
    private readonly Label _zoom = new() { AutoSize = true, Margin = new Padding(4, 9, 4, 0), Tag = "secondary", Text = "100%" };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Top, Height = 3, Style = ProgressBarStyle.Marquee, Visible = false };
    private readonly Panel _certBar = new() { Dock = DockStyle.Top, Height = 0, Padding = new Padding(10, 6, 10, 6) };
    private readonly Label _certText = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly FluentButton _trust = Ui.Btn("Trust this certificate for this device", minWidth: 250);
    private readonly FluentButton _dismiss = Ui.Btn("Don't trust");
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "secondary" };
    private readonly ListBox _downloads = new() { Dock = DockStyle.Bottom, Height = 0, IntegralHeight = false };
    private (string Host, string Thumbprint, string Url)? _pendingCert;
    private CoreWebView2Environment? _env;
    private static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraFinder", "browser");

    public override string Title => "Web pages";
    public override string Subtitle => "Devices' own web pages, each in its own session.";
    public override string Glyph => ""; // globe

    /// <summary>Is the WebView2 runtime installed? (Windows 11 and up-to-date Windows 10 have it.)</summary>
    public static bool Available
    {
        get
        {
            try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (Exception) { return false; }
        }
    }

    private static FluentButton IconButton(string glyph, string tip)
    {
        var b = new FluentButton { MinimumSize = new Size(36, 32), AutoSize = false, Size = new Size(36, 32), Padding = Padding.Empty, Margin = new Padding(2, 3, 2, 3), Text = Theme.Icons != null ? glyph : tip[..1] };
        if (Theme.Icons != null) b.Font = Theme.Icons;
        b.AccessibleName = tip;
        new ToolTip().SetToolTip(b, tip);
        return b;
    }

    public BrowserPage(IShell shell)
    {
        _shell = shell;
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        left.Controls.AddRange(new Control[] { _back, _forward, _reload, _home });
        var right = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _video, _zoomOut, _zoom, _zoomIn, _full, _external, _clear, _newTab, _close });
        bar.Controls.Add(left, 0, 0);
        bar.Controls.Add(_address, 1, 0);
        bar.Controls.Add(right, 2, 0);

        var certButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        certButtons.Controls.AddRange(new Control[] { _trust, _dismiss });
        _certBar.Controls.Add(_certText);
        _certBar.Controls.Add(certButtons);
        var pluginButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        pluginButtons.Controls.AddRange(new Control[] { _watchLive, _compat, _pluginClose });
        _pluginBar.Controls.Add(_pluginText);
        _pluginBar.Controls.Add(pluginButtons);
        _watchLive.Click += async (_, _) => await WatchLiveAsync();
        _compat.Click += (_, _) => OpenCompatibility();
        _pluginClose.Click += (_, _) => _pluginBar.Height = 0;
        _videoMenu.Items.Add("Watch live in Camera Finder (no plugin needed)", null, async (_, _) => await WatchLiveAsync());
        _videoMenu.Items.Add("Open this page in compatibility mode (for the camera's old plugin)", null, (_, _) => OpenCompatibility());
        _video.Click += (_, _) => _videoMenu.Show(_video, new Point(0, _video.Height));

        _empty.Text = Available
            ? "Open a device from Device Manager, or type an address above (for example 192.168.1.64)."
            : "The Microsoft Edge WebView2 runtime is not installed, so device pages open in your default browser.\n\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 to use the built-in browser.";
        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(_tabs);
        content.Controls.Add(_empty);
        _tabs.Visible = false;

        Controls.Add(content);
        Controls.Add(_downloads);
        Controls.Add(_certBar);
        Controls.Add(_pluginBar);
        Controls.Add(_progress);
        Controls.Add(bar);

        _address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(_address.Text); } };
        _back.Click += (_, _) => { if (Current?.CoreWebView2?.CanGoBack == true) Current.CoreWebView2.GoBack(); };
        _forward.Click += (_, _) => { if (Current?.CoreWebView2?.CanGoForward == true) Current.CoreWebView2.GoForward(); };
        _reload.Click += (_, _) => Current?.CoreWebView2?.Reload();
        _home.Click += (_, _) => { if (_tabs.SelectedTab?.Tag is TabInfo t && Current?.CoreWebView2 != null) Current.CoreWebView2.Navigate(t.Home); };
        _newTab.Click += (_, _) => { _ = AddTabAsync("about:blank", null); _address.Focus(); };
        _close.Click += (_, _) => CloseTab(_tabs.SelectedTab);
        _zoomIn.Click += (_, _) => SetZoom(+0.1);
        _zoomOut.Click += (_, _) => SetZoom(-0.1);
        _full.Click += (_, _) => ToggleFullScreen();
        _external.Click += (_, _) => { if (Current?.Source is { } u) MainForm.OpenExternal(u.ToString()); };
        _clear.Click += async (_, _) => await ClearDeviceDataAsync();
        _tabs.SelectedIndexChanged += (_, _) => { _pluginBar.Height = 0; UpdateBar(); };
        _trust.Click += (_, _) => TrustPending();
        _dismiss.Click += (_, _) => HideCertBar();
        UpdateBar();
    }

    private sealed record TabInfo(string Home, string Profile, Device? Device);

    private WebView2? Current => _tabs.SelectedTab?.Controls.OfType<WebView2>().FirstOrDefault();

    /// <summary>Opens <paramref name="url"/> in a tab for that device (reusing its tab if it is already open).</summary>
    public void Open(string url, Device? device)
    {
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        var existing = _tabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Tag is TabInfo ti && ti.Profile == ProfileFor(host));
        if (existing != null)
        {
            _tabs.SelectedTab = existing;
            existing.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2?.Navigate(url);
            return;
        }
        _ = AddTabAsync(url, device);
    }

    /// <summary>One browser profile per device address: its cookies and logins are kept apart from every other device.</summary>
    private static string ProfileFor(string host) => "device-" + new string(host.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    private async Task AddTabAsync(string url, Device? device)
    {
        if (!Available) { if (url != "about:blank") MainForm.OpenExternal(url); return; }
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "blank";
        var info = new TabInfo(url, ProfileFor(host), device);
        var page = new TabPage(device?.Ip.ToString() ?? host) { Tag = info, BackColor = Theme.Card };
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Card };
        page.Controls.Add(view);
        _tabs.TabPages.Add(page);
        _tabs.SelectedTab = page;
        _tabs.Visible = true;
        _empty.Visible = false;
        try
        {
            Directory.CreateDirectory(DataFolder);
            _env ??= await CoreWebView2Environment.CreateAsync(null, DataFolder);
            var options = _env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = info.Profile;
            await view.EnsureCoreWebView2Async(_env, options);
            Configure(view, page, info);
            view.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            _shell.Log("Built-in browser failed (" + ex.Message + "); opening in the default browser instead.");
            CloseTab(page);
            if (url != "about:blank") MainForm.OpenExternal(url);
        }
    }

    private void Configure(WebView2 view, TabPage page, TabInfo info)
    {
        var core = view.CoreWebView2;
        var s = core.Settings;
        s.IsPasswordAutosaveEnabled = false;      // device passwords are never stored by the browser
        s.IsGeneralAutofillEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = true;
        s.AreDefaultContextMenusEnabled = true;

        core.NavigationStarting += (_, e) =>
        {
            // Only web pages: no file://, javascript: or other schemes from a device page.
            if (!e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
                && !e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                _shell.Log($"Blocked a link to {e.Uri.Split(':')[0]}: (only web pages open in the built-in browser).");
                return;
            }
            if (page == _tabs.SelectedTab) _progress.Visible = true;
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (page == _tabs.SelectedTab) _progress.Visible = false;
            if (e.IsSuccess)
            {
                try { _shell.Services.Store.AddVisit(core.Source, core.DocumentTitle); } catch { }
                _ = DetectPluginAsync(core, page);
            }
            else if (e.WebErrorStatus is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.Unknown)
                     && !IsCertError(e.WebErrorStatus))
                _shell.Log($"{core.Source}: page did not load ({e.WebErrorStatus}). Check isolated mode (Network) and the device's Health tab.");
            UpdateBar();
        };
        core.SourceChanged += (_, _) => { if (page == _tabs.SelectedTab) UpdateBar(); };
        core.HistoryChanged += (_, _) => { if (page == _tabs.SelectedTab) UpdateBar(); };
        core.DocumentTitleChanged += (_, _) =>
        {
            string t = string.IsNullOrWhiteSpace(core.DocumentTitle) ? info.Device?.Ip.ToString() ?? "Page" : core.DocumentTitle;
            page.Text = t.Length > 28 ? t[..28] + "…" : t;
        };
        core.NewWindowRequested += (_, e) =>
        {
            // Pop-ups open as a new tab of the same device (same profile, so the login carries over).
            e.Handled = true;
            Open(e.Uri, info.Device);
        };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny; // camera, microphone, location, notifications, clipboard read...
            _shell.Log($"Blocked a request from {e.Uri} to use {e.PermissionKind}.");
        };
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        core.DownloadStarting += (_, e) =>
        {
            string name = Path.GetFileName(e.ResultFilePath);
            if (LooksLikePlugin(name) && page == _tabs.SelectedTab) ShowPluginBar();
            _downloads.Height = 90;
            int index = _downloads.Items.Add($"⬇ {name} - downloading…");
            e.DownloadOperation.StateChanged += (_, _) =>
            {
                string state = e.DownloadOperation.State switch
                {
                    CoreWebView2DownloadState.Completed => "saved to " + e.ResultFilePath,
                    CoreWebView2DownloadState.Interrupted => "failed (" + e.DownloadOperation.InterruptReason + ")",
                    _ => "downloading…",
                };
                if (index < _downloads.Items.Count) _downloads.Items[index] = $"⬇ {name} - {state}";
            };
        };
        core.ServerCertificateErrorDetected += (_, e) => OnCertificateError(core, e);
    }

    // ------------------------------------------------------------------ pages that want an old video plugin

    /// <summary>webplugin.exe, WebComponents.exe, LocalServiceComponents.exe, *.cab, *.ocx…</summary>
    internal static bool LooksLikePlugin(string fileName) =>
        System.Text.RegularExpressions.Regex.IsMatch(fileName,
            @"plug-?in|webcomponent|localservice|activex|npapi|\.cab$|\.ocx$|player.*\.(exe|msi)$|codec.*\.(exe|msi)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Looks at the page text (and same-site frames) for "download/install the plug-in".
    private const string PluginScript = """
        (() => {
          const texts = [];
          const walk = (doc) => {
            try {
              texts.push((doc.body && doc.body.innerText) || '');
              for (const a of doc.querySelectorAll('a[href]')) texts.push(a.getAttribute('href') || '');
              for (const f of doc.querySelectorAll('iframe,frame')) { try { walk(f.contentDocument); } catch (e) {} }
            } catch (e) {}
          };
          walk(document);
          const t = texts.join(' ').toLowerCase();
          return /(download|install)[^.\n]{0,60}plug-?in|plug-?in[^.\n]{0,60}(download|install)|webplugin|webcomponents|localservicecomponents|activex/.test(t);
        })()
        """;

    private async Task DetectPluginAsync(CoreWebView2 core, TabPage page)
    {
        // Camera pages build their player late: look now and again a few seconds later.
        foreach (int wait in new[] { 300, 3000 })
        {
            await Task.Delay(wait);
            try
            {
                if (page != _tabs.SelectedTab) return;
                if (await core.ExecuteScriptAsync(PluginScript) == "true") { ShowPluginBar(); return; }
            }
            catch (Exception) { return; } // tab closed or page gone
        }
    }

    private void ShowPluginBar()
    {
        if (_pluginBar.Height > 0) return;
        _pluginBar.Height = 46;
        _pluginBar.BackColor = Theme.Dark ? Color.FromArgb(58, 50, 20) : Color.FromArgb(255, 244, 206);
        _pluginText.ForeColor = Theme.Text;
    }

    private Device? PageDevice()
    {
        if (_tabs.SelectedTab?.Tag is TabInfo { Device: { } d }) return d;
        if (Current?.Source is { } u && System.Net.IPAddress.TryParse(u.Host, out var ip))
            return _shell.ScannedDevices.FirstOrDefault(x => x.Ip.Equals(ip));
        return null;
    }

    private async Task WatchLiveAsync()
    {
        if (PageDevice() is not { } d)
        {
            MessageBox.Show(FindForm(), "Scan the network first (Device Manager), so Camera Finder knows this camera and its video address.",
                "Watch live", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await _shell.RunDeviceToolAsync(d, DeviceTool.LiveView);
    }

    private void OpenCompatibility()
    {
        if (Current?.Source is { } u && (u.Scheme == "http" || u.Scheme == "https")) _shell.OpenCompatibility(u.ToString());
    }

    private static bool IsCertError(CoreWebView2WebErrorStatus s) => s is CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
        or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors
        or CoreWebView2WebErrorStatus.CertificateRevoked or CoreWebView2WebErrorStatus.CertificateIsInvalid;

    /// <summary>
    /// A device with a self-signed or expired certificate. Allowed only if the user trusted exactly this certificate
    /// (its SHA-256 thumbprint) for this host and port before; otherwise the page is stopped and the bar asks.
    /// </summary>
    private void OnCertificateError(CoreWebView2 core, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        string thumb, subject;
        try
        {
            using var cert = X509Certificate2.CreateFromPem(e.ServerCertificate.ToPemEncoding());
            thumb = cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
            subject = cert.Subject;
        }
        catch (Exception) { e.Action = CoreWebView2ServerCertificateErrorAction.Cancel; return; }
        var uri = new Uri(e.RequestUri);
        string host = $"{uri.Host}:{uri.Port}";
        if (_shell.Services.Store.IsTrusted(host, thumb))
        {
            e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
            return;
        }
        e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        _pendingCert = (host, thumb, e.RequestUri);
        _certText.Text = $"⚠ {uri.Host} has a certificate the browser cannot verify ({Reason(e.ErrorStatus)}). " +
                         $"Issued to {subject}; SHA-256 {thumb[..16]}…  Devices often use self-signed certificates - " +
                         "trust it only if this is the device you plugged in.";
        _certBar.Height = 64;
        _certBar.BackColor = Theme.Dark ? Color.FromArgb(74, 60, 20) : Color.FromArgb(255, 244, 206);
    }

    private static string Reason(CoreWebView2WebErrorStatus s) => s switch
    {
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => "issued for a different name",
        CoreWebView2WebErrorStatus.CertificateExpired => "expired",
        CoreWebView2WebErrorStatus.CertificateRevoked => "revoked",
        _ => "self-signed or from an unknown issuer",
    };

    private void TrustPending()
    {
        if (_pendingCert is not { } p) return;
        _shell.Services.Store.TrustCertificate(p.Host, p.Thumbprint);
        _shell.Log($"Trusted the certificate of {p.Host} (SHA-256 {p.Thumbprint}). Remove it in Settings if needed.");
        HideCertBar();
        Current?.CoreWebView2?.Navigate(p.Url);
    }

    private void HideCertBar() { _pendingCert = null; _certBar.Height = 0; }

    private void Navigate(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (!text.Contains("://")) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            _shell.Log("Only http:// and https:// addresses can be opened.");
            return;
        }
        if (Current?.CoreWebView2 is { } core && _tabs.SelectedTab?.Tag is TabInfo t && t.Profile == ProfileFor(u.Host)) core.Navigate(u.ToString());
        else Open(u.ToString(), null); // another device: its own tab and profile
    }

    private void SetZoom(double delta)
    {
        if (Current is not { } v) return;
        v.ZoomFactor = Math.Clamp(Math.Round(v.ZoomFactor + delta, 1), 0.3, 3.0);
        _zoom.Text = $"{v.ZoomFactor * 100:0}%";
    }

    private FormWindowState _before;
    private bool _fullScreen;

    private void ToggleFullScreen() => SetFullScreen(!_fullScreen);

    private void SetFullScreen(bool on)
    {
        if (FindForm() is not { } f || on == _fullScreen) return;
        _fullScreen = on;
        if (on)
        {
            _before = f.WindowState;
            f.FormBorderStyle = FormBorderStyle.None;
            f.WindowState = FormWindowState.Normal;
            f.WindowState = FormWindowState.Maximized;
            foreach (Control c in f.Controls) if (c is NavBar or StatusStrip) c.Visible = false;
            f.KeyPreview = true;
            f.KeyDown += EscLeaves;
        }
        else
        {
            f.FormBorderStyle = FormBorderStyle.Sizable;
            f.WindowState = _before;
            foreach (Control c in f.Controls) if (c is NavBar or StatusStrip) c.Visible = true;
            f.KeyDown -= EscLeaves;
        }
    }

    private void EscLeaves(object? sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) SetFullScreen(false); }

    private async Task ClearDeviceDataAsync()
    {
        if (Current?.CoreWebView2 is not { } core) return;
        await core.Profile.ClearBrowsingDataAsync();
        _shell.Log($"Cleared cookies and logins of {core.Source} in the built-in browser.");
        core.Reload();
    }

    private void CloseTab(TabPage? page)
    {
        if (page == null) return;
        foreach (var v in page.Controls.OfType<WebView2>()) v.Dispose();
        _tabs.TabPages.Remove(page);
        page.Dispose();
        if (_tabs.TabPages.Count == 0) { _tabs.Visible = false; _empty.Visible = true; }
        UpdateBar();
    }

    /// <summary>Closes every tab (before the network is restored, so no page keeps a dead connection open).</summary>
    public void CloseAll()
    {
        foreach (var p in _tabs.TabPages.Cast<TabPage>().ToList()) CloseTab(p);
        SetFullScreen(false);
        HideCertBar();
    }

    private void UpdateBar()
    {
        var core = Current?.CoreWebView2;
        _address.Text = core?.Source is { } src && src != "about:blank" ? src : "";
        _back.Enabled = core?.CanGoBack == true;
        _forward.Enabled = core?.CanGoForward == true;
        _reload.Enabled = _home.Enabled = _close.Enabled = _external.Enabled = _clear.Enabled = _zoomIn.Enabled = _zoomOut.Enabled = _full.Enabled = core != null;
        _zoom.Text = Current is { } v ? $"{v.ZoomFactor * 100:0}%" : "100%";
    }
}
