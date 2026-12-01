using CameraFinder.Core.Service;

namespace CameraFinder.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The same exe is the network service (installed by setup, runs as LocalSystem). No UI in that mode.
        if (args.Contains("--service")) return ServiceHost.RunAsService();
        if (args.Contains("--service-console")) return ServiceHost.RunInConsole();
        // Troubleshooting (and CI): can this user reach the service? Writes the result to the file given, exit code 0 = yes.
        int check = Array.IndexOf(args, "--check-service");
        if (check >= 0) return CheckService(check + 1 < args.Length ? args[check + 1] : null);

        // Only one copy at a time: two copies would fight over isolated mode.
        using var mutex = new Mutex(true, @"Global\CameraFinder.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("Camera Finder is already running.", "Camera Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Hidden: --screenshot <folder> runs a demo scan and saves screenshots of every page (used to check the UI in CI).
        int i = Array.IndexOf(args, "--screenshot");
        string? shots = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var services = AppServices.Create();
        Application.ThreadException += (_, e) => services.Log.Error("UI error: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => services.Log.Error("Unhandled: " + e.ExceptionObject);
        if (shots != null)
        {
            // In the CI smoke test nobody can click an error dialog away: write errors to a file and carry on.
            Directory.CreateDirectory(shots);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => File.AppendAllText(Path.Combine(shots, "ui-errors.txt"), e.Exception + Environment.NewLine + Environment.NewLine);
        }
        // Hidden: --demo shows the simulated training site (no real network is touched). Not part of normal use.
        Application.Run(new MainForm(services) { ScreenshotFolder = shots, DemoAvailable = shots != null || args.Contains("--demo") });
        return 0;
    }

    private static int CheckService(string? outFile)
    {
        var client = NetworkServiceClient.TryConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult();
        string result = client != null
            ? $"OK: connected to the Camera Finder network service (protocol {client.ServiceVersion}) as {Environment.UserName}."
            : $"FAILED as {Environment.UserName}: {NetworkServiceClient.LastError} Service process: {NetworkServiceClient.ServicePid(ServiceHost.ServiceName)?.ToString() ?? "not running"}.";
        client?.DisposeAsync().AsTask().Wait();
        if (outFile != null) File.WriteAllText(outFile, result);
        else MessageBox.Show(result, "Camera Finder", MessageBoxButtons.OK, client != null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return client != null ? 0 : 1;
    }
}
