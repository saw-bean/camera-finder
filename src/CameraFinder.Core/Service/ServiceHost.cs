using System.Runtime.InteropServices;
using CameraFinder.Core.Logging;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Service;

/// <summary>
/// Runs <see cref="NetworkService"/> as a Windows service ("CameraFinderNetwork", LocalSystem), started by CameraFinder.exe
/// with <c>--service</c>. Talks to the Service Control Manager directly so no extra libraries are needed.
/// <c>--service-console</c> runs the same thing in a console window (administrator), for troubleshooting.
/// </summary>
public static class ServiceHost
{
    public const string ServiceName = "CameraFinderNetwork";

    public static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CameraFinder", "logs");

    /// <summary>Entry point for <c>--service</c>. Returns the process exit code.</summary>
    public static int RunAsService()
    {
        if (!OperatingSystem.IsWindows()) return RunInConsole();
        _main = ServiceMain; // keep the delegates alive for the life of the process
        _handler = Handler;
        var table = new[]
        {
            new ServiceTableEntry { Name = ServiceName, Proc = Marshal.GetFunctionPointerForDelegate(_main) },
            new ServiceTableEntry { Name = null, Proc = IntPtr.Zero },
        };
        return StartServiceCtrlDispatcherW(table) ? 0 : Marshal.GetLastWin32Error();
    }

    /// <summary>Entry point for <c>--service-console</c>: same service, stopped with Ctrl+C.</summary>
    public static int RunInConsole()
    {
        SecureFolders(Console.WriteLine);
        var log = new JsonLog(LogDir, "service", echo: true);
        var service = Create(log);
        service.Start();
        var done = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
        log.Info("Network service running in this console. Ctrl+C restores the network and stops.");
        done.Wait();
        service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }

    public static string BaseDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CameraFinder");

    /// <summary>Locks down %ProgramData%\CameraFinder (and its network and logs folders) before anything is read or written there.</summary>
    private static void SecureFolders(Action<string> log)
    {
        foreach (var dir in new[] { BaseDir, IsolatedNetwork.DefaultStateDir, LogDir })
        {
            try { SecureDirectory.Ensure(dir, log); }
            catch (Exception ex) { log($"Could not secure {dir}: {ex.Message}"); throw; }
        }
    }

    private static NetworkService Create(JsonLog log)
    {
        var network = new IsolatedNetwork(NetshControl.Instance, log.Info, IsolatedNetwork.DefaultStateDir) { RequireTrustedJournal = true };
        LegacyCleanup.Run(log.Info);
        return new NetworkService(network, log.Info);
    }

    // ------------------------------------------------------------------ Service Control Manager

    private static ServiceMainProc? _main;
    private static HandlerProc? _handler;
    private static IntPtr _statusHandle;
    private static readonly ManualResetEventSlim Stop = new();

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerExW(ServiceName, _handler!, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero) return;
        Report(StartPending, 0, 10000);
        var early = new List<string>();
        try { SecureFolders(early.Add); }
        catch (Exception) { Report(Stopped, 1, 0); return; } // never run on folders a user could control
        var log = new JsonLog(LogDir, "service");
        foreach (var line in early) log.Warn(line);
        NetworkService service;
        try
        {
            service = Create(log);
            service.Start();
        }
        catch (Exception ex)
        {
            log.Error("Service failed to start: " + ex);
            Report(Stopped, 1, 0);
            return;
        }
        log.Info($"Network service started (version {typeof(ServiceHost).Assembly.GetName().Version}).");
        Report(Running, 0, 0);
        Stop.Wait();
        Report(StopPending, 0, 20000);
        try { service.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(18)); }
        catch (Exception ex) { log.Error("Error while stopping: " + ex.Message); }
        log.Info("Network service stopped.");
        Report(Stopped, 0, 0);
    }

    private static int Handler(int control, int eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case ControlStop:
            case ControlShutdown:
                Report(StopPending, 0, 20000);
                Stop.Set();
                return 0;
            case ControlInterrogate:
                return 0;
            default:
                return 120; // ERROR_CALL_NOT_IMPLEMENTED
        }
    }

    private static int _checkpoint;

    private static void Report(int state, int exitCode, int waitHint)
    {
        var s = new ServiceStatus
        {
            ServiceType = 0x10, // SERVICE_WIN32_OWN_PROCESS
            CurrentState = state,
            ControlsAccepted = state == StartPending ? 0 : 0x1 | 0x4, // STOP | SHUTDOWN
            Win32ExitCode = exitCode,
            CheckPoint = state is Running or Stopped ? 0 : ++_checkpoint,
            WaitHint = waitHint,
        };
        SetServiceStatus(_statusHandle, ref s);
    }

    private const int Stopped = 1, StartPending = 2, StopPending = 3, Running = 4;
    private const int ControlStop = 1, ControlInterrogate = 4, ControlShutdown = 5;

    private delegate void ServiceMainProc(int argc, IntPtr argv);
    private delegate int HandlerProc(int control, int eventType, IntPtr eventData, IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ServiceTableEntry
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
        public IntPtr Proc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartServiceCtrlDispatcherW([In] ServiceTableEntry[] table);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string name, HandlerProc handler, IntPtr context);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr handle, ref ServiceStatus status);
}

/// <summary>
/// Versions before the service (0.3.x) kept their changes in ProgramData\CameraFinder\temporary-addresses.json and
/// undid them at the next app start. If an old version crashed before this update, undo those here.
/// </summary>
internal static class LegacyCleanup
{
    public static void Run(Action<string> log)
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CameraFinder", "temporary-addresses.json");
        if (!File.Exists(file)) return;
        if (!SecureDirectory.Trusted(file))
        {
            log("Ignored an old state file not written by Camera Finder (not owned by Administrators).");
            try { File.Delete(file); } catch { }
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            var net = NetshControl.Instance;
            int n = 0;
            foreach (string key in new[] { "HostRoutes", "Routes" })
                if (root.TryGetProperty(key, out var routes))
                    foreach (var r in routes.EnumerateArray())
                    {
                        if (r.TryGetProperty("Owned", out var owned) && !owned.GetBoolean()) continue;
                        net.RemoveHostRoute(r.GetProperty("AdapterName").GetString()!, System.Net.IPAddress.Parse(r.GetProperty("Target").GetString()!));
                        n++;
                    }
            if (root.TryGetProperty("Addresses", out var addrs))
                foreach (var a in addrs.EnumerateArray())
                {
                    net.RemoveAddress(a.GetProperty("AdapterName").GetString()!, System.Net.IPAddress.Parse(a.GetProperty("Ip").GetString()!));
                    n++;
                }
            if (root.TryGetProperty("CoexistenceEnabledOn", out var co))
                foreach (var c in co.EnumerateArray()) { net.SetDhcpStaticCoexistence(c.GetString()!, false); n++; }
            File.Delete(file);
            if (n > 0) log($"Undid {n} change(s) left by an older Camera Finder version.");
        }
        catch (Exception ex) { log("Could not read the old state file: " + ex.Message); }
    }
}
