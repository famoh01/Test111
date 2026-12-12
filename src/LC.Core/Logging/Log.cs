using System.Collections.Concurrent;
using System.Text;

namespace LC.Core.Logging;

/// <summary>
/// Lightweight, thread-safe file + memory logger. Both applications use this instead of
/// pulling a logging framework so the shipped binaries have no third-party logging surface.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly ConcurrentQueue<string> Tail = new();
    private const int TailLimit = 500;

    private static string? _filePath;
    private static long _maxBytes = 5 * 1024 * 1024;
    private static StreamWriter? _writer;
    private static bool _enabled;

    /// <summary>Raised for every written line. Handlers must be fast and must not throw.</summary>
    public static event Action<string>? LineWritten;

    public static string? CurrentFile => _filePath;

    public static void Initialize(string filePath, long maxBytes = 5 * 1024 * 1024)
    {
        lock (Gate)
        {
            _filePath = filePath;
            _maxBytes = maxBytes;
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            RotateIfNeeded();
            _writer = new StreamWriter(new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
            {
                AutoFlush = true
            };
            _enabled = true;
        }
        Info($"Log initialized at {filePath}");
    }

    public static IReadOnlyList<string> RecentLines => Tail.ToArray();

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message) => Write("WARN ", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);
    public static void Debug(string message) => Write("DEBUG", message, null);

    private static void Write(string level, string message, Exception? ex)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [T{Environment.CurrentManagedThreadId:00}] {message}";
        if (ex is not null)
        {
            line += Environment.NewLine + ex;
        }

        lock (Gate)
        {
            Tail.Enqueue(line);
            while (Tail.Count > TailLimit && Tail.TryDequeue(out _)) { }

            if (_enabled && _writer is not null)
            {
                try
                {
                    _writer.WriteLine(line);
                }
                catch
                {
                    // Logging must never take the application down.
                }
            }
        }

        try
        {
            LineWritten?.Invoke(line);
        }
        catch
        {
            // ignore listener faults
        }
    }

    private static void RotateIfNeeded()
    {
        if (_filePath is null || !File.Exists(_filePath)) return;
        try
        {
            var info = new FileInfo(_filePath);
            if (info.Length < _maxBytes) return;
            var archive = _filePath + ".1";
            if (File.Exists(archive)) File.Delete(archive);
            File.Move(_filePath, archive);
        }
        catch
        {
            // rotation is best effort
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            try { _writer?.Flush(); _writer?.Dispose(); } catch { }
            _writer = null;
            _enabled = false;
        }
    }
}
