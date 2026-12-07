using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CameraFinder.Legacy;

/// <summary>
/// Opens one device page in the Internet Explorer engine (WebBrowser control), so a camera's old video plugin
/// (ActiveX) can install and play. Usage: CameraFinder.Legacy.exe http://192.168.1.64/
/// Only that device is browsed: links to other hosts are not followed.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var url) || (url.Scheme != "http" && url.Scheme != "https"))
        {
            MessageBox.Show("Usage: CameraFinder.Legacy.exe http://device-address/", "Camera Finder - compatibility mode");
            return 2;
        }
        Prepare(url);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new LegacyForm(url));
        return 0;
    }

    /// <summary>
    /// Current-user settings only (no administrator rights): render as IE11 (not IE7, the control's default), and put
    /// this one device in the Trusted sites zone so its plugin may run. Nothing else is trusted.
    /// </summary>
    private static void Prepare(Uri url)
    {
        try
        {
            using var emu = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION");
            emu?.SetValue("CameraFinder.Legacy.exe", 11001, RegistryValueKind.DWord);
            using var gpu = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_GPU_RENDERING");
            gpu?.SetValue("CameraFinder.Legacy.exe", 1, RegistryValueKind.DWord);

            const string zoneMap = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\ZoneMap";
            if (System.Net.IPAddress.TryParse(url.Host, out _))
            {
                // IP addresses are "ranges" in the zone map.
                string key = zoneMap + @"\Ranges\CameraFinder-" + url.Host.Replace(':', '-');
                using var range = Registry.CurrentUser.CreateSubKey(key);
                range?.SetValue(":Range", url.Host, RegistryValueKind.String);
                range?.SetValue(url.Scheme, 2, RegistryValueKind.DWord); // 2 = Trusted sites
            }
            else
            {
                using var dom = Registry.CurrentUser.CreateSubKey(zoneMap + @"\Domains\" + url.Host);
                dom?.SetValue(url.Scheme, 2, RegistryValueKind.DWord);
            }
        }
        catch (Exception) { /* still opens; the plugin may then be blocked */ }
    }
}

internal sealed class LegacyForm : Form
{
    private readonly WebBrowser _web = new() { Dock = DockStyle.Fill, ScriptErrorsSuppressed = true, IsWebBrowserContextMenuEnabled = true };
    private readonly Label _address = new() { AutoSize = true, Margin = new Padding(8, 9, 8, 0) };
    private readonly Uri _home;

    public LegacyForm(Uri home)
    {
        _home = home;
        Text = $"{home.Host} - Camera Finder (compatibility mode)";
        Width = 1280;
        Height = 860;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var back = new Button { Text = "← Back", AutoSize = true };
        var reload = new Button { Text = "↻ Refresh", AutoSize = true };
        var homeBtn = new Button { Text = "Home", AutoSize = true };
        back.Click += (_, _) => { if (_web.CanGoBack) _web.GoBack(); };
        reload.Click += (_, _) => _web.Refresh(WebBrowserRefreshOption.Completely);
        homeBtn.Click += (_, _) => _web.Navigate(_home);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4), WrapContents = false };
        bar.Controls.AddRange(new Control[] { back, reload, homeBtn, _address });
        var note = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = 40, Padding = new Padding(10, 4, 10, 4), BackColor = Color.FromArgb(255, 244, 206),
            Text = "Compatibility mode (Internet Explorer engine) for pages that need the camera's own video plugin. " +
                   "If the page asks, install its plugin (it comes from the camera), then press Refresh. Only this device opens here.",
        };
        Controls.Add(_web);
        Controls.Add(note);
        Controls.Add(bar);

        _web.Navigating += (_, e) =>
        {
            // Stay on this device: other sites open in the normal browser instead of the old engine.
            if (e.Url == null || e.Url.Scheme is "about" or "javascript" or "res") return;
            if (!string.Equals(e.Url.Host, _home.Host, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                if (e.Url.Scheme is "http" or "https")
                    try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + e.Url + "\"") { UseShellExecute = false }); } catch { }
            }
        };
        _web.Navigated += (_, _) => _address.Text = _web.Url?.ToString() ?? "";
        _web.DocumentTitleChanged += (_, _) =>
            Text = (string.IsNullOrWhiteSpace(_web.DocumentTitle) ? _home.Host : $"{_web.DocumentTitle} - {_home.Host}") + " - Camera Finder (compatibility mode)";
        _web.NewWindow += (_, e) =>
        {
            // Pop-ups (plugin download, playback windows) stay in this window.
            e.Cancel = true;
            if (_web.StatusText is { Length: > 0 } s && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Host == _home.Host) _web.Navigate(u);
        };
        Shown += (_, _) => _web.Navigate(_home);
    }
}
