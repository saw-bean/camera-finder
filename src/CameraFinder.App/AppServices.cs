using System.Security.Principal;
using CameraFinder.Core.Data;
using CameraFinder.Core.Logging;
using CameraFinder.Core.Net;
using CameraFinder.Core.Service;

namespace CameraFinder.App;

/// <summary>How the app changes the network.</summary>
internal enum NetworkMode
{
    /// <summary>Through the Camera Finder network service (normal: the app runs without administrator rights).</summary>
    Service,
    /// <summary>In this process, because it runs as administrator and the service is not installed (portable copy, development).</summary>
    InProcess,
    /// <summary>Neither: only the adapter's own ranges can be reached; isolated mode is not available.</summary>
    None,
}

/// <summary>What every page shares: the inventory database, settings, the network manager, logins and the log.</summary>
internal sealed class AppServices
{
    public required DeviceStore Store { get; init; }
    public required CredentialStore Logins { get; init; }
    public required JsonLog Log { get; init; }
    public AppSettings Settings { get; private set; } = new();

    public INetworkManager? Network { get; private set; }
    public NetworkMode Mode { get; private set; } = NetworkMode.None;
    public string NetworkNote { get; private set; } = "";

    /// <summary>Isolated mode was started, stopped or changed.</summary>
    public event Action? NetworkChanged;
    public event Action? SettingsChanged;

    public static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraFinder", "logs");

    public static AppServices Create()
    {
        var log = new JsonLog(LogDir, "app");
        DeviceStore store;
        try { store = new DeviceStore(); }
        catch (Exception ex)
        {
            // A damaged database must not stop the app on site: keep a copy for support and start a fresh one.
            log.Error("Inventory could not be opened: " + ex.Message);
            string bad = DeviceStore.DefaultPath + $".broken-{DateTime.Now:yyyyMMddHHmmss}";
            try { File.Move(DeviceStore.DefaultPath, bad); } catch { }
            store = new DeviceStore();
        }
        var s = new AppServices { Store = store, Logins = new CredentialStore(), Log = log };
        s.Settings = store.LoadSettings();
        Theme.Preference = s.Settings.Theme;
        Theme.Load();
        log.Info($"Camera Finder {UpdateChecker.CurrentVersion} started.");
        return s;
    }

    public void SaveSettings(AppSettings settings)
    {
        Store.SaveSettings(settings);
        Settings = settings;
        SettingsChanged?.Invoke();
    }

    /// <summary>Connects to the network service (or, as administrator without it, manages the network in this process).</summary>
    public async Task ConnectNetworkAsync()
    {
        if (Network != null) return;
        var client = await NetworkServiceClient.TryConnectAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
        if (client != null)
        {
            Network = client;
            Mode = NetworkMode.Service;
            NetworkNote = "Network service connected.";
            Log.Info(NetworkNote);
        }
        else if (OperatingSystem.IsWindows() && IsAdministrator())
        {
            var local = new IsolatedNetwork(NetshControl.Instance, Log.Info, IsolatedNetwork.DefaultStateDir);
            int n = local.Recover();
            if (n > 0) Log.Info($"Undid {n} network change(s) left behind by an unexpected stop.");
            Network = local;
            Mode = NetworkMode.InProcess;
            NetworkNote = "The Camera Finder network service is not running; using administrator rights instead.";
            Log.Warn(NetworkNote);
        }
        else
        {
            Mode = NetworkMode.None;
            bool running = OperatingSystem.IsWindows() && NetworkServiceClient.ServicePid(ServiceHost.ServiceName) != null;
            NetworkNote = running
                ? $"The Camera Finder network service is running, but Camera Finder could not connect to it: {NetworkServiceClient.LastError} Isolated mode is not available."
                : "The Camera Finder network service is not running, so isolated mode is not available. " +
                  "Start it in Services (\"Camera Finder Network\"), or reinstall Camera Finder (it installs the service).";
            Log.Warn(NetworkNote + $" ({NetworkServiceClient.LastError})");
        }
        NetworkChanged?.Invoke();
    }

    public NetworkStatus NetworkStatus => Network?.Status ?? new NetworkStatus();

    public async Task<IsolationResult> StartIsolationAsync(string adapterId)
    {
        if (Network == null) return new IsolationResult(false, NetworkNote);
        try
        {
            var r = await Network.StartAsync(adapterId, CancellationToken.None);
            Log.Info("Start isolated mode: " + r.Message);
            return r;
        }
        catch (Exception ex) { return new IsolationResult(false, ex.Message); }
        finally { NetworkChanged?.Invoke(); }
    }

    public async Task<IsolationResult> StopIsolationAsync()
    {
        if (Network == null) return new IsolationResult(true, "Isolated mode was not on.");
        try
        {
            var r = await Network.StopAsync(CancellationToken.None);
            Log.Info("Stop isolated mode: " + r.Message);
            return r;
        }
        catch (Exception ex) { return new IsolationResult(false, ex.Message); }
        finally { NetworkChanged?.Invoke(); }
    }

    public async Task RefreshNetworkAsync()
    {
        if (Network == null) return;
        try { await Network.RefreshAsync(CancellationToken.None); } catch (Exception ex) { Log.Warn("Status: " + ex.Message); }
        NetworkChanged?.Invoke();
    }

    public void RaiseNetworkChanged() => NetworkChanged?.Invoke();

    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    /// <summary>On exit: put the network back and close the connection (the service would restore it anyway).</summary>
    public async Task ShutdownAsync()
    {
        if (Network == null) return;
        try
        {
            if (Network.Status.Active || Network.Status.HasChanges) await Network.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception ex) { Log.Warn("Restore on exit: " + ex.Message); }
        if (Network is IAsyncDisposable d) await d.DisposeAsync();
        Store.Dispose();
    }
}
