using System.Net;
using System.Net.Sockets;

namespace CameraFinder.Core.Health;

/// <summary>What a camera said when asked about one stream address (an RTSP DESCRIBE).</summary>
public enum DescribeOutcome
{
    /// <summary>The stream exists and has video.</summary>
    Video,
    /// <summary>The address exists but has no video track (audio/metadata only).</summary>
    NoVideo,
    /// <summary>No stream at that address (404, 400, 454, 403 ...).</summary>
    NotFound,
    /// <summary>The camera wants a login (none given), or refused the one given.</summary>
    LoginNeeded,
    /// <summary>Nothing answers on the RTSP port (refused, timed out, closed).</summary>
    Unreachable,
}

public interface IRtspDescriber
{
    /// <summary>Asks the camera whether <paramref name="url"/> is a stream. Never plays it.</summary>
    Task<(DescribeOutcome Outcome, string Detail)> DescribeAsync(string url, Credentials? login, IPAddress? source, CancellationToken ct);
}

/// <summary>The result of looking for a camera's stream address.</summary>
/// <param name="Url">The address that has video, or null.</param>
/// <param name="Tried">How many addresses were asked about.</param>
public sealed record StreamSearch(string? Url, DescribeOutcome Stop, int Tried, string Detail);

/// <summary>
/// Finds a camera's RTSP stream address when it did not give one over ONVIF: asks the camera (RTSP DESCRIBE, which
/// only returns the stream's description) about the usual addresses for its brand, then the common addresses of
/// other brands, and keeps the first one that has video.
///
/// It never guesses passwords: with no login it stops at the first "login needed" (most cameras ask for a login on
/// every address, so trying more would tell nothing); with a login it stops as soon as the camera refuses it, so a
/// wrong password is not repeated (cameras lock accounts after a few failures). A wrong address with the right login
/// is answered "404", which is what it steps through.
/// </summary>
public sealed class RtspStreamFinder(IRtspDescriber describer)
{
    public const int MaxTries = 40;

    public async Task<StreamSearch> FindAsync(IReadOnlyList<string> candidates, Credentials? login, IPAddress? source,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        int total = Math.Min(candidates.Count, MaxTries);
        string lastDetail = "";
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((i + 1, total));
            var (outcome, detail) = await describer.DescribeAsync(candidates[i], login, source, ct);
            lastDetail = detail;
            switch (outcome)
            {
                case DescribeOutcome.Video: return new StreamSearch(candidates[i], outcome, i + 1, detail);
                case DescribeOutcome.LoginNeeded:
                case DescribeOutcome.Unreachable: return new StreamSearch(null, outcome, i + 1, detail);
            }
        }
        return new StreamSearch(null, DescribeOutcome.NotFound, total, lastDetail);
    }
}

/// <summary><see cref="IRtspDescriber"/> over a real TCP connection (from the given laptop address), Basic/Digest login.</summary>
public sealed class RtspDescriber : IRtspDescriber
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public async Task<(DescribeOutcome, string)> DescribeAsync(string url, Credentials? login, IPAddress? source, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "rtsp") return (DescribeOutcome.NotFound, "not an RTSP address");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (source != null) socket.Bind(new IPEndPoint(source, 0));
            await socket.ConnectAsync(uri.Host, uri.Port > 0 ? uri.Port : 554, limit.Token);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            var rtsp = new RtspSession(stream, login);
            var resp = await rtsp.RequestAsync("DESCRIBE", url, new() { ["Accept"] = "application/sdp" }, limit.Token);
            return Sdp.Parse(resp.Body).Video != null ? (DescribeOutcome.Video, "200 OK") : (DescribeOutcome.NoVideo, "no video in the stream");
        }
        catch (LiveStreamException ex) when (ex.LoginRefused) { return (DescribeOutcome.LoginNeeded, ex.Message); }
        catch (LiveStreamException ex) { return (DescribeOutcome.NotFound, ex.Message); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (DescribeOutcome.Unreachable, "no answer on the RTSP port"); }
        catch (SocketException ex) { return (DescribeOutcome.Unreachable, ex.SocketErrorCode == SocketError.ConnectionRefused ? "RTSP is off or on another port" : ex.Message); }
        catch (IOException ex) { return (DescribeOutcome.NotFound, "the camera closed the connection: " + ex.Message); }
    }
}
