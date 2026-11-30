using System.Text.Json;

namespace CameraFinder.Core.Logging;

/// <summary>
/// Structured log: one JSON object per line ({"t":"2026-11-30T14:02:11.123Z","level":"info","src":"app","msg":"..."}),
/// in a file that rolls over at 2 MB (one previous file kept). Easy to read in Notepad and to parse when diagnosing.
/// Never throws: logging must not break the app.
/// </summary>
public sealed class JsonLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly string _file;
    private readonly string _source;
    private readonly bool _echo;
    private readonly object _lock = new();

    public JsonLog(string dir, string source, bool echo = false)
    {
        _source = source;
        _echo = echo;
        _file = Path.Combine(dir, source + ".log");
        try { Directory.CreateDirectory(dir); } catch { }
    }

    public string FilePath => _file;

    public void Info(string message) => Write("info", message);
    public void Warn(string message) => Write("warn", message);
    public void Error(string message) => Write("error", message);

    public void Write(string level, string message)
    {
        string line = JsonSerializer.Serialize(new Entry(DateTime.UtcNow.ToString("O"), level, _source, message));
        if (_echo) Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {level}: {message}");
        lock (_lock)
        {
            try
            {
                var fi = new FileInfo(_file);
                if (fi.Exists && fi.Length > MaxBytes) File.Move(_file, _file + ".1", overwrite: true);
                File.AppendAllText(_file, line + Environment.NewLine);
            }
            catch { /* disk full, no rights: carry on */ }
        }
    }

    private sealed record Entry(string t, string level, string src, string msg);
}
