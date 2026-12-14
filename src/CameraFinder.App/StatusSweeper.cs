using CameraFinder.Core.Health;
using CameraFinder.Core.Model;
using CameraFinder.Core.Discovery;

namespace CameraFinder.App;

/// <summary>
/// Fills the device list's Status column: after a scan, checks every device in the background (a few at a time) and
/// says in plain words how it is doing: online, the login, the clock, what the camera's own log shows (reboots,
/// dropped links), whatever the health check finds. Video is left to the device view (it is slower and heavier).
/// It never adds a temporary IP: a device in another range is marked "open it to check it".
/// </summary>
internal sealed class StatusSweeper
{
    private readonly Func<DeviceTools?> _tools;
    private readonly Action<Device, StatusSummary> _report;
    private CancellationTokenSource? _cts;
    private SemaphoreSlim _gate = new(3);

    public StatusSweeper(Func<DeviceTools?> tools, Action<Device, StatusSummary> report)
    {
        _tools = tools;
        _report = report;
    }

    /// <summary>A new scan: forget the old checks.</summary>
    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        _gate = new SemaphoreSlim(3);
    }

    /// <summary>Checks these devices (in the background).</summary>
    public void Check(IEnumerable<Device> devices)
    {
        _cts ??= new CancellationTokenSource();
        var ct = _cts.Token;
        var gate = _gate;
        foreach (var d in devices.ToList())
            _ = Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try { await CheckOneAsync(d, ct); }
                catch (OperationCanceledException) { }
                catch (Exception) { /* a device that errors keeps its old status */ }
                finally { gate.Release(); }
            }, ct);
    }

    private async Task CheckOneAsync(Device d, CancellationToken ct)
    {
        if (_tools() is not { } tools) return;
        bool camera = d.Kind == DeviceKind.Camera;
        StatusSummary Info(StatusLevel level, string text, string? advice = null) => new(level, text, advice, Array.Empty<StatusItem>());

        var reach = await tools.Reach(d, false);
        ct.ThrowIfCancellationRequested();
        if (reach.Status == WebPageStatus.NeedsTemporaryAddress)
        {
            _report(d, Info(StatusLevel.Info, $"In another address range ({reach.Range}): open it to check it",
                "Opening it adds a temporary address on this laptop (unless Safe mode is on)."));
            return;
        }
        if (reach.Status == WebPageStatus.NotJoinable) return;

        var login = camera ? DevicePanel.PickLogin(d, tools, LoginService.Onvif) : null;
        var options = new HealthCheckOptions
        {
            Login = login, CheckStream = false, CheckOnvif = camera, SourceIsTemporary = tools.IsTemporary(reach.Source),
            PingCount = 8, PingInterval = TimeSpan.FromMilliseconds(150), TraceRounds = 1,
        };
        var result = await tools.Health().RunAsync(d, reach.Source, options, null, ct);
        ct.ThrowIfCancellationRequested();
        string[] evidence;
        DiscoverySource sources;
        lock (d)
        {
            evidence = d.Evidence.ToArray();
            sources = d.Sources;
            if (result.Snapshot.Onvif?.Firmware is { Length: > 0 } fw) d.Firmware = fw;
            if (result.Snapshot.Onvif is { Answered: true } onvif) d.Onvif = onvif;
            if (d.Model == null && result.Snapshot.Onvif?.Model is { Length: > 0 } model) d.Model = model;
        }
        _report(d, PlainStatus.Build(new PlainStatusInput
        {
            Result = result,
            IsCamera = camera,
            Category = d.Category,
            Confidence = d.Confidence,
            Vendor = result.Snapshot.Onvif?.Manufacturer ?? d.Vendor,
            Model = result.Snapshot.Onvif?.Model ?? d.Model,
            Evidence = evidence,
            LoginUser = login?.User,
            Video = new VideoState { Phase = VideoPhase.Skipped },
            Sources = sources,
        }));
    }
}
