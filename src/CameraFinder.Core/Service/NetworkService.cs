using System.ComponentModel;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Service;

/// <summary>
/// The Camera Finder network service: the only part of Camera Finder that runs with administrator rights. It owns
/// <see cref="IsolatedNetwork"/> and answers requests from the app over a local named pipe.
///
/// Security:
/// <list type="bullet">
/// <item>The pipe is local only (network logons are denied) and open to signed-in users.</item>
/// <item>Each connection must come from the Camera Finder program installed next to the service (same exe path);
/// any other program is disconnected. Program Files is only writable by administrators.</item>
/// <item>Every request is checked by <see cref="RequestValidator"/>; there is no way to run a command or reach a
/// file through it.</item>
/// <item>The connection that starts isolated mode owns it: when that app closes or crashes, the network is restored.
/// When the service starts (after a crash or a Windows restart) leftovers are undone.</item>
/// </list>
/// </summary>
public sealed class NetworkService : IAsyncDisposable
{
    private readonly IsolatedNetwork _network;
    private readonly Action<string> _log;
    private readonly string _pipeName;
    private readonly bool _checkCaller;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _connections = new();
    private Task? _accept;
    private int _owner; // connection id that started isolated mode (0 = none)
    private int _nextId;

    /// <param name="checkCaller">Only accept the Camera Finder exe next to this one (always on in the real service; off in tests).</param>
    public NetworkService(IsolatedNetwork network, Action<string> log, string pipeName = PipeProtocol.PipeName, bool checkCaller = true)
    {
        _network = network;
        _log = log;
        _pipeName = pipeName;
        _checkCaller = checkCaller;
    }

    /// <summary>How long after the owning app disconnects the network is restored (a moment, so a quick reconnect is not needed).</summary>
    public TimeSpan OwnerGrace { get; init; } = TimeSpan.FromSeconds(2);

    public void Start()
    {
        int n = _network.Recover();
        if (n > 0) _log($"Undid {n} network change(s) left behind by an unexpected stop.");
        _accept = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = CreatePipe(); }
            catch (Exception ex) { _log("Could not open the service pipe: " + ex.Message); await Task.Delay(2000, _cts.Token).ConfigureAwait(false); continue; }
            try { await pipe.WaitForConnectionAsync(_cts.Token); }
            catch (OperationCanceledException) { await pipe.DisposeAsync(); break; }
            catch (Exception ex) { _log("Pipe error: " + ex.Message); await pipe.DisposeAsync(); continue; }

            int id = Interlocked.Increment(ref _nextId);
            var t = Task.Run(() => ServeAsync(pipe, id));
            lock (_connections) { _connections.RemoveAll(c => c.IsCompleted); _connections.Add(t); }
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        if (!OperatingSystem.IsWindows())
            return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, int id)
    {
        await using var _ = pipe;
        try
        {
            if (_checkCaller && OperatingSystem.IsWindows() && !CallerIsCameraFinder(pipe, out string who))
            {
                _log($"Refused a connection from {who}: only Camera Finder may use this service.");
                return;
            }
            while (!_cts.IsCancellationRequested && pipe.IsConnected)
            {
                string? line = await PipeProtocol.ReadLineAsync(pipe, _cts.Token);
                if (line == null) break;
                PipeResponse resp;
                PipeRequest? req = null;
                try
                {
                    req = JsonSerializer.Deserialize<PipeRequest>(line, PipeProtocol.Json);
                    resp = req == null ? Fail(0, "Empty request.") : await HandleAsync(req, id);
                }
                catch (JsonException) { resp = Fail(0, "Malformed request."); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { resp = Fail(req?.Id ?? 0, ex.Message); _log($"Request {req?.Method} failed: {ex}"); }
                await PipeProtocol.WriteLineAsync(pipe, JsonSerializer.Serialize(resp, PipeProtocol.Json), _cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* app went away */ }
        catch (InvalidDataException ex) { _log("Dropped a connection: " + ex.Message); }
        finally
        {
            if (Interlocked.CompareExchange(ref _owner, 0, id) == id) await OwnerGoneAsync();
        }
    }

    private async Task OwnerGoneAsync()
    {
        try { await Task.Delay(OwnerGrace, _cts.Token); } catch (OperationCanceledException) { }
        if (Volatile.Read(ref _owner) != 0) return; // another app session took over
        if (!_network.Status.Active && !_network.Status.HasChanges) return;
        _log("Camera Finder closed: restoring the network.");
        try { await _network.StopAsync(CancellationToken.None); }
        catch (Exception ex) { _log("Restore failed: " + ex.Message); }
    }

    private async Task<PipeResponse> HandleAsync(PipeRequest r, int connection)
    {
        if (RequestValidator.Validate(r) is { } error) return Fail(r.Id, error);
        var ct = _cts.Token;
        var avoid = (r.Avoid ?? new List<string>()).Select(a => IPAddress.Parse(a)).ToHashSet();
        IsolationResult? result = null;
        IPAddress? address = null;
        switch (r.Method)
        {
            case "hello":
            case "status":
                break;
            case "start":
                result = await _network.StartAsync(r.AdapterId!, ct);
                if (result.Ok) Volatile.Write(ref _owner, connection);
                break;
            case "stop":
                result = await _network.StopAsync(ct);
                Interlocked.CompareExchange(ref _owner, 0, connection);
                break;
            case "join":
            {
                if (AdapterFor(r.AdapterId!) is not { } a) return Fail(r.Id, "Adapter not found.");
                address = await _network.AddFreeAddressAsync(a, Subnet.Parse(r.Subnet!), avoid, ct, r.Near == null ? null : IPAddress.Parse(r.Near));
                break;
            }
            case "hostRoute":
            {
                if (AdapterFor(r.AdapterId!) is not { } a) return Fail(r.Id, "Adapter not found.");
                address = await _network.AddHostRouteAsync(a, IPAddress.Parse(r.Device!), avoid, ct);
                break;
            }
            case "addUser":
                result = await _network.AddUserAddressAsync(r.AdapterId!, IPAddress.Parse(r.Ip!), r.Prefix, ct);
                break;
            case "remove":
                result = await _network.RemoveAddressAsync(IPAddress.Parse(r.Ip!), ct);
                break;
        }
        return new PipeResponse { Id = r.Id, Ok = true, Status = _network.Status, Result = result, Address = address?.ToString() };
    }

    /// <summary>The adapter as Windows reports it now. The app only sends the id: names and addresses are never taken from it.</summary>
    private static Adapter? AdapterFor(string id)
    {
        if (AdapterConfig.Read(id) is not { } c) return null;
        return new Adapter(c.Id, c.Name, c.Description, 0, c.Mac, c.IsWired, c.Dhcp,
            c.Addresses.Select(a => (IPAddress.Parse(a.Ip), a.Prefix)).ToList(), c.Gateways.Select(IPAddress.Parse).ToList());
    }

    private static PipeResponse Fail(int id, string error) => new() { Id = id, Ok = false, Error = error };

    // ------------------------------------------------------------------ caller check

    private static bool CallerIsCameraFinder(NamedPipeServerStream pipe, out string who)
    {
        who = "an unknown program";
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid)) return false;
        string? path = ProcessPath(pid);
        who = path ?? $"process {pid}";
        string? self = Environment.ProcessPath;
        return path != null && self != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase);
    }

    private static string? ProcessPath(uint pid)
    {
        const uint QueryLimitedInformation = 0x1000;
        IntPtr h = OpenProcess(QueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new char[1024];
            int size = sb.Length;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? new string(sb, 0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    // ------------------------------------------------------------------ shutdown

    /// <summary>Stops accepting requests and restores the network (service stop, Windows shutdown, update install).</summary>
    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { if (_accept != null) await _accept; } catch { }
        Task[] open;
        lock (_connections) open = _connections.ToArray();
        try { await Task.WhenAll(open).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        if (_network.Status.Active || _network.Status.HasChanges)
        {
            _log("Service stopping: restoring the network.");
            try { await _network.StopAsync(CancellationToken.None); } catch (Exception ex) { _log("Restore failed: " + ex.Message); }
        }
    }
}
