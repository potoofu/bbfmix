using System.Diagnostics;
using System.Globalization;

namespace Bbfmix.Core.Logging;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>
/// bbfmix's log: a plain text file in the state folder (<c>~/.local/state/bbfmix/bbfmix.log</c>),
/// kept small by rotating to <c>bbfmix.log.1</c>. By default it records what bbfmix changed (device
/// writes, presets, files, system commands) and errors; verbose mode adds the details and can echo
/// to stderr. Logging never throws: a log that can't be written is skipped.
/// </summary>
public static class Log
{
    public const long MaxBytes = 1024 * 1024;

    private static readonly object Lock = new();
    private static readonly AsyncLocal<int> BatchDepth = new();
    private static string? _path;
    private static LogLevel _level = LogLevel.Info;
    private static bool _echo;

    /// <summary>The log file, or null when logging is off (as in tests).</summary>
    public static string? FilePath => _path;

    public static bool IsVerbose => _level == LogLevel.Debug;

    /// <param name="path">The log file; null turns logging off.</param>
    /// <param name="verbose">Also log the details (Debug).</param>
    /// <param name="echo">Also print to stderr (only for the command line: it would draw over the TUI).</param>
    public static void Configure(string? path, bool verbose, bool echo)
    {
        lock (Lock)
        {
            _path = path;
            _level = verbose ? LogLevel.Debug : LogLevel.Info;
            _echo = echo;
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message);

    public static void Info(string message) => Write(LogLevel.Info, message);

    public static void Warning(string message) => Write(LogLevel.Warning, message);

    public static void Error(string message, Exception? exception = null) =>
        Write(LogLevel.Error, exception is null ? message : $"{message}\n{exception}");

    /// <summary>
    /// A device write. Logged as Info, except inside <see cref="Batch"/> (a preset apply writes
    /// hundreds of controls), where it is Debug and the batch logs a summary instead.
    /// </summary>
    public static void DeviceWrite(string control, long? before, long value) =>
        Write(BatchDepth.Value > 0 ? LogLevel.Debug : LogLevel.Info,
            before is { } old ? $"write {control}: {old} → {value}" : $"write {control}: {value}");

    /// <summary>Marks many writes as one action, until disposed.</summary>
    public static IDisposable Batch()
    {
        BatchDepth.Value++;
        return new BatchScope();
    }

    private sealed class BatchScope : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (!_done)
            {
                _done = true;
                BatchDepth.Value--;
            }
        }
    }

    private static void Write(LogLevel level, string message)
    {
        if (level < _level)
        {
            return;
        }

        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz} {Name(level)} [{Environment.ProcessId}] {message}");
        lock (Lock)
        {
            if (_echo)
            {
                Console.Error.WriteLine("bbfmix: " + Name(level).Trim().ToLowerInvariant() + ": " + message);
            }

            if (_path is null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                {
                    File.Move(_path, _path + ".1", overwrite: true);
                }

                File.AppendAllText(_path, line + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The log is a help, never a reason to fail.
            }
        }
    }

    private static string Name(LogLevel level) => level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO ",
        LogLevel.Warning => "WARN ",
        _ => "ERROR",
    };

    /// <summary>The last lines of the log (and of the rotated one, if needed).</summary>
    public static IReadOnlyList<string> Tail(int count)
    {
        if (_path is null)
        {
            return [];
        }

        try
        {
            var lines = new List<string>();
            if (File.Exists(_path + ".1"))
            {
                lines.AddRange(File.ReadAllLines(_path + ".1"));
            }

            if (File.Exists(_path))
            {
                lines.AddRange(File.ReadAllLines(_path));
            }

            return lines.TakeLast(count).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>bbfmix's version, for the log and debug-info.</summary>
    public static string Version =>
        typeof(Log).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>How long something took, for Debug lines.</summary>
    public static string Elapsed(Stopwatch watch) => $"{watch.Elapsed.TotalMilliseconds:0} ms";
}
