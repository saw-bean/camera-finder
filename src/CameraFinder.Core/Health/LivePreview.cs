using System.Diagnostics;
using System.Net;
using System.Text;
using CameraFinder.Core.Model;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Health;

/// <summary>
/// Cuts a stream of back-to-back JPEG pictures (what ffmpeg writes with "-f image2pipe -c:v mjpeg") into single
/// pictures. A picture runs from its start marker FF D8 to its end marker FF D9; inside the picture data a real FF
/// byte is always followed by 00, so FF D9 cannot appear before the end.
/// </summary>
public sealed class JpegSplitter
{
    private readonly MemoryStream _buf = new();
    private readonly int _maxBytes;

    public JpegSplitter(int maxBytes = 16 << 20) => _maxBytes = maxBytes;

    /// <summary>Adds bytes and returns every picture they complete.</summary>
    public List<byte[]> Push(ReadOnlySpan<byte> data)
    {
        var frames = new List<byte[]>();
        _buf.Write(data);
        var all = _buf.GetBuffer().AsSpan(0, (int)_buf.Length);
        int consumed = 0;
        while (true)
        {
            int start = IndexOf(all, consumed, 0xD8);
            if (start < 0) { consumed = Math.Max(consumed, all.Length - 1); break; }
            int end = IndexOf(all, start + 2, 0xD9);
            if (end < 0) { consumed = start; break; }
            frames.Add(all.Slice(start, end + 2 - start).ToArray());
            consumed = end + 2;
        }
        // Keep only what is not used yet (a picture still arriving).
        var rest = all[consumed..].ToArray();
        _buf.SetLength(0);
        if (rest.Length <= _maxBytes) _buf.Write(rest);
        return frames;
    }

    private static int IndexOf(ReadOnlySpan<byte> s, int from, byte marker)
    {
        for (int i = Math.Max(0, from); i + 1 < s.Length; i++)
            if (s[i] == 0xFF && s[i + 1] == marker) return i;
        return -1;
    }
}

/// <summary>
/// Shows a camera's live video inside the app, without the camera's web plugin (old ActiveX/NPAPI players that
/// modern browsers cannot load): ffmpeg reads the RTSP stream and hands back small JPEG pictures, a few a second.
/// </summary>
public sealed class FfmpegLivePreview
{
    public const string FfmpegExe = "ffmpeg";
    private readonly string _ffmpeg;

    public FfmpegLivePreview(string ffmpegPath) => _ffmpeg = ffmpegPath;

    /// <summary>The bundled ffmpeg, or null when it is not installed.</summary>
    public static FfmpegLivePreview? Find() => ExternalTool.Find(FfmpegExe) is { } p ? new FfmpegLivePreview(p) : null;

    public static List<string> Arguments(string url, int fps, int maxWidth) => new()
    {
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-rtsp_transport", "tcp",
        "-timeout", "5000000",                         // socket I/O timeout, microseconds
        "-i", url,
        "-an", "-sn", "-dn",
        "-vf", $"fps={fps},scale='min({maxWidth},iw)':-2",
        "-c:v", "mjpeg", "-q:v", "6",
        "-f", "image2pipe", "pipe:1",
    };

    /// <summary>
    /// Plays until <paramref name="ct"/> is cancelled or the stream ends. Each picture goes to <paramref name="onFrame"/>
    /// (on a worker thread). Returns null when stopped, or why the video stopped ("401 Unauthorized"…).
    /// </summary>
    public async Task<string?> RunAsync(string url, Credentials? login, IPAddress? source, Action<byte[]> onFrame,
        CancellationToken ct, int fps = 8, int maxWidth = 960)
    {
        await using var relay = source != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && IPAddress.TryParse(u.Host, out var host)
            ? new TcpRelay(new IPEndPoint(host, u.Port > 0 ? u.Port : 554), source)
            : null;
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in Arguments(FfprobeStreamProber.WithLogin(relay?.Rewrite(url) ?? url, login), fps, maxWidth))
            psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception ex) { return "ffmpeg could not start: " + ex.Message; }

        var errors = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await p.StandardError.ReadLineAsync()) != null)
                if (errors.Length < 4000) errors.AppendLine(line);
        });
        using var kill = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } });
        var splitter = new JpegSplitter();
        var buffer = new byte[64 * 1024];
        int frames = 0;
        try
        {
            var stdout = p.StandardOutput.BaseStream;
            int n;
            while ((n = await stdout.ReadAsync(buffer, CancellationToken.None)) > 0)
                foreach (var f in splitter.Push(buffer.AsSpan(0, n))) { frames++; onFrame(f); }
        }
        catch (IOException) { /* killed */ }
        try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)); } catch (TimeoutException) { }
        try { await errTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch (TimeoutException) { }
        if (ct.IsCancellationRequested) return null;
        return Reason(errors.ToString(), login) ?? (frames == 0 ? "No picture came from the camera." : "The video stopped.");
    }

    /// <summary>The ffmpeg error in plain words.</summary>
    public static string? Reason(string stderr, Credentials? login)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        if (stderr.Contains("401")) return login == null ? "The camera needs its login to show video." : "The camera refused the login.";
        if (stderr.Contains("404")) return "The camera says this stream address does not exist (404).";
        if (stderr.Contains("Connection refused")) return "The camera refused the connection (RTSP may be off).";
        if (stderr.Contains("timed out", StringComparison.OrdinalIgnoreCase)) return "The camera did not answer in time.";
        var first = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first is { Length: > 0 } ? (first.Length > 160 ? first[..160] + "…" : first) : null;
    }
}
