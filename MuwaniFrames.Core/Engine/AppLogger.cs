using System.Text;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Thread-safe rotating file logger (muwaniframes.log) and crash dump writer (crash.log).
/// </summary>
public sealed class AppLogger
{
    private const long MaxLogSizeBytes = 2 * 1024 * 1024; // 2 MB per rotating log file
    private const int MaxBackups = 3;

    private readonly object _gate = new();
    public string LogDirectory { get; }
    public string MainLogPath { get; }
    public string CrashLogPath { get; }

    public AppLogger(string? logDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            LogDirectory = logDirectory;
        }
        else
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            LogDirectory = !string.IsNullOrWhiteSpace(localAppData)
                ? Path.Combine(localAppData, "MuwaniFrames", "logs")
                : AppContext.BaseDirectory;
        }
        MainLogPath = Path.Combine(LogDirectory, "muwaniframes.log");
        CrashLogPath = Path.Combine(LogDirectory, "crash.log");
    }

    public void Info(string message) => WriteLine("INFO", message);
    public void Warn(string message) => WriteLine("WARN", message);
    public void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message}{Environment.NewLine}{ex}";
        WriteLine("ERROR", full);
    }

    public void WriteCrash(string source, Exception? ex)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                var sb = new StringBuilder();
                sb.AppendLine("================================================================");
                sb.AppendLine($"MUWANIFRAMES CRASH REPORT — {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
                sb.AppendLine($"Source: {source}");
                sb.AppendLine($"OS: {Environment.OSVersion} | .NET: {Environment.Version}");
                sb.AppendLine("----------------------------------------------------------------");
                sb.AppendLine(ex?.ToString() ?? "(No exception object available)");
                sb.AppendLine();

                File.AppendAllText(CrashLogPath, sb.ToString(), Encoding.UTF8);
                WriteLineUnsafe("FATAL", $"Crash captured from {source}: {ex?.Message}");
            }
            catch
            {
                // Never throw from crash logger
            }
        }
    }

    private void WriteLine(string level, string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeededUnsafe();
                WriteLineUnsafe(level, message);
            }
            catch
            {
                // Ignore I/O failures in logging
            }
        }
    }

    private void WriteLineUnsafe(string level, string message)
    {
        string line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
        File.AppendAllText(MainLogPath, line, Encoding.UTF8);
    }

    private void RotateIfNeededUnsafe()
    {
        if (!File.Exists(MainLogPath))
        {
            return;
        }

        var info = new FileInfo(MainLogPath);
        if (info.Length < MaxLogSizeBytes)
        {
            return;
        }

        for (int i = MaxBackups; i >= 1; i--)
        {
            string src = i == 1 ? MainLogPath : $"{MainLogPath}.{i - 1}";
            string dst = $"{MainLogPath}.{i}";
            if (File.Exists(dst))
            {
                File.Delete(dst);
            }
            if (File.Exists(src))
            {
                File.Move(src, dst);
            }
        }
    }
}
