using System.IO.Pipes;
using System.Net;
using System.Text.Json;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Service;

/// <summary>
/// <see cref="INetworkManager"/> through the Camera Finder network service, so the app itself never needs
/// administrator rights. Keeps one connection open for the life of the app: the service restores the network when
/// it closes (app exit or crash).
/// </summary>
public sealed class NetworkServiceClient : INetworkManager, IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _id;

    public NetworkStatus Status { get; private set; } = new();
    public int ServiceVersion { get; private set; }

    private NetworkServiceClient(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>Connects to the service, or returns null if it is not installed / not running.</summary>
    public static async Task<NetworkServiceClient?> TryConnectAsync(TimeSpan timeout, CancellationToken ct, string pipeName = PipeProtocol.PipeName)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync((int)timeout.TotalMilliseconds, ct);
            // Another program could create a pipe with this name first: only talk to the Camera Finder exe itself.
            if (OperatingSystem.IsWindows() && !ServerIsCameraFinder(pipe)) { await pipe.DisposeAsync(); return null; }
            var client = new NetworkServiceClient(pipe);
            var hello = await client.CallAsync(new PipeRequest { Method = "hello" }, ct);
            client.ServiceVersion = hello.ServiceVersion;
            return client;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await pipe.DisposeAsync();
            return null;
        }
    }

    public bool Connected => _pipe.IsConnected;

    private static bool ServerIsCameraFinder(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid)) return false;
        string? path = NetworkService.ProcessPath(pid);
        string? self = Environment.ProcessPath;
        return path != null && self != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);

    private async Task<PipeResponse> CallAsync(PipeRequest req, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            req.Id = Interlocked.Increment(ref _id);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(120)); // joins wait for duplicate address detection, a few seconds each
            await PipeProtocol.WriteLineAsync(_pipe, JsonSerializer.Serialize(req, PipeProtocol.Json), limit.Token);
            string? line = await PipeProtocol.ReadLineAsync(_pipe, limit.Token) ?? throw new IOException("The Camera Finder service closed the connection.");
            var resp = JsonSerializer.Deserialize<PipeResponse>(line, PipeProtocol.Json) ?? throw new IOException("Empty answer from the service.");
            if (resp.Status != null) Status = resp.Status;
            if (!resp.Ok) throw new InvalidOperationException(resp.Error ?? "The service refused the request.");
            return resp;
        }
        finally { _gate.Release(); }
    }

    public async Task<NetworkStatus> RefreshAsync(CancellationToken ct) { await CallAsync(new PipeRequest { Method = "status" }, ct); return Status; }

    public async Task<IsolationResult> StartAsync(string adapterId, CancellationToken ct) =>
        (await CallAsync(new PipeRequest { Method = "start", AdapterId = adapterId }, ct)).Result ?? new IsolationResult(false, "No answer.");

    public async Task<IsolationResult> StopAsync(CancellationToken ct) =>
        (await CallAsync(new PipeRequest { Method = "stop" }, ct)).Result ?? new IsolationResult(false, "No answer.");

    public async Task<IsolationResult> AddUserAddressAsync(string adapterId, IPAddress ip, int prefix, CancellationToken ct) =>
        (await CallAsync(new PipeRequest { Method = "addUser", AdapterId = adapterId, Ip = ip.ToString(), Prefix = prefix }, ct)).Result ?? new IsolationResult(false, "No answer.");

    public async Task<IsolationResult> RemoveAddressAsync(IPAddress ip, CancellationToken ct) =>
        (await CallAsync(new PipeRequest { Method = "remove", Ip = ip.ToString() }, ct)).Result ?? new IsolationResult(false, "No answer.");

    public async Task<IPAddress?> AddFreeAddressAsync(Adapter adapter, Subnet subnet, ISet<IPAddress> avoid, CancellationToken ct, IPAddress? near = null)
    {
        var resp = await CallAsync(new PipeRequest
        {
            Method = "join", AdapterId = adapter.Id, Subnet = subnet.ToString(), Near = near?.ToString(),
            Avoid = avoid.Take(RequestValidator.MaxAvoid).Select(a => a.ToString()).ToList(),
        }, ct);
        return resp.Address == null ? null : IPAddress.Parse(resp.Address);
    }

    public async Task<IPAddress?> AddHostRouteAsync(Adapter adapter, IPAddress device, ISet<IPAddress> avoid, CancellationToken ct)
    {
        var resp = await CallAsync(new PipeRequest
        {
            Method = "hostRoute", AdapterId = adapter.Id, Device = device.ToString(),
            Avoid = avoid.Take(RequestValidator.MaxAvoid).Select(a => a.ToString()).ToList(),
        }, ct);
        return resp.Address == null ? null : IPAddress.Parse(resp.Address);
    }

    public async ValueTask DisposeAsync() => await _pipe.DisposeAsync();
}
