using System.Diagnostics;
using System.Net;
using System.Text;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Health;

/// <summary>
/// Records a short clip of a camera's stream to an MP4 file, as the camera sends it (no re-encoding, so the clip is
/// exactly what a recorder would get). Uses the ffmpeg that ships with Camera Finder.
/// </summary>
public static class ClipRecorder
{
    public const int MaxSeconds = 300;

    public static List<string> Arguments(string url, int seconds, string output) => new()
    {
        "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
        "-rtsp_transport", "tcp",
        "-timeout", "5000000",
        "-i", url,
        "-t", Math.Clamp(seconds, 1, MaxSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-map", "0:v:0", "-map", "0:a:0?",
        "-c", "copy",
        "-movflags", "+faststart",
        output,
    };

    /// <summary>Records; returns null when the clip was written, or why not.</summary>
    public static async Task<string?> RecordAsync(string ffmpeg, string url, Credentials? login, IPAddress? source, int seconds, string output, CancellationToken ct)
    {
        await using var relay = source != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && IPAddress.TryParse(u.Host, out var host)
            ? new TcpRelay(new IPEndPoint(host, u.Port > 0 ? u.Port : 554), source)
            : null;
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in Arguments(FfprobeStreamProber.WithLogin(relay?.Rewrite(url) ?? url, login), seconds, output)) psi.ArgumentList.Add(a);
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
        // Stopping early: ask ffmpeg to finish the file ("q"), so what was recorded so far still plays.
        using var stop = ct.Register(() => { try { p.StandardInput.Write('q'); p.StandardInput.Flush(); } catch (Exception) { } });
        try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(seconds + 30)); }
        catch (TimeoutException) { try { p.Kill(true); } catch (InvalidOperationException) { } return "The recording did not finish in time."; }
        try { await errTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch (TimeoutException) { }
        bool written = File.Exists(output) && new FileInfo(output).Length > 1024;
        if (written) return null;
        return FfmpegLivePreview.Reason(errors.ToString(), login) ?? "Nothing was recorded.";
    }
}

/// <summary>
/// Helps aim and focus a camera: how sharp the picture is (from the live frames), and how many pixels per metre
/// the camera gives at a distance (from its resolution and lens angle). Both are measurements or plain arithmetic,
/// not guesses: the angle is what the technician enters or the lens's data sheet says.
/// </summary>
public static class CameraAids
{
    /// <summary>
    /// Sharpness of a grey picture: the variance of the Laplacian (edges) over the middle of the picture. Higher is
    /// sharper. Only comparable between pictures of the same scene: turn the focus and watch it peak.
    /// </summary>
    public static double Sharpness(byte[] grey, int width, int height)
    {
        if (width < 8 || height < 8 || grey.Length < width * height) return 0;
        int x0 = width / 4, x1 = width * 3 / 4, y0 = height / 4, y1 = height * 3 / 4;
        double sum = 0, sumSq = 0;
        long n = 0;
        for (int y = Math.Max(1, y0); y < Math.Min(height - 1, y1); y++)
        {
            int row = y * width;
            for (int x = Math.Max(1, x0); x < Math.Min(width - 1, x1); x++)
            {
                int i = row + x;
                double lap = grey[i - 1] + grey[i + 1] + grey[i - width] + grey[i + width] - 4.0 * grey[i];
                sum += lap;
                sumSq += lap * lap;
                n++;
            }
        }
        if (n == 0) return 0;
        double mean = sum / n;
        return sumSq / n - mean * mean;
    }

    /// <summary>The width the camera sees at a distance, for a horizontal angle of view (degrees).</summary>
    public static double SceneWidth(double distanceMetres, double horizontalAngleDegrees) =>
        2 * distanceMetres * Math.Tan(Math.Clamp(horizontalAngleDegrees, 1, 179) * Math.PI / 360);

    /// <summary>Pixels per metre at a distance.</summary>
    public static double PixelsPerMetre(int horizontalPixels, double distanceMetres, double horizontalAngleDegrees) =>
        distanceMetres <= 0 ? 0 : horizontalPixels / SceneWidth(distanceMetres, horizontalAngleDegrees);

    /// <summary>
    /// What the density is good for, by the usual operational requirements (IEC 62676-4): observe 63 px/m,
    /// recognise 125 px/m, identify 250 px/m.
    /// </summary>
    public static string Purpose(double pixelsPerMetre) => pixelsPerMetre switch
    {
        >= 250 => "Identification",
        >= 125 => "Recognition",
        >= 63 => "Observation",
        >= 25 => "Detection",
        _ => "Monitoring only",
    };

    /// <summary>The horizontal angle of view of a lens, from its focal length and the sensor's width (mm).</summary>
    public static double AngleFromLens(double focalLengthMm, double sensorWidthMm) =>
        focalLengthMm <= 0 ? 0 : 2 * Math.Atan(sensorWidthMm / (2 * focalLengthMm)) * 180 / Math.PI;
}
