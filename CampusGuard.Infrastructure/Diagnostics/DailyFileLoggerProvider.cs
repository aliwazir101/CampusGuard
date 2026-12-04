using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace CampusGuard.Infrastructure.Diagnostics;

/// <summary>
/// Small dependency-free file provider for the Web process. The worker
/// continues to use Serilog; both write the same parseable format into
/// the same protected machine data directory.
/// </summary>
public sealed class DailyFileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly string _service;
    private readonly string _prefix;
    private readonly object _writeGate = new();
    private readonly ConcurrentDictionary<string, DailyFileLogger> _loggers = new(StringComparer.Ordinal);
    private readonly int _retentionDays;
    private readonly Func<DateTime> _utcNow;
    private DateTime _cleanedDayUtc;
    private bool _disposed;

    public DailyFileLoggerProvider(
        string directory,
        string service,
        int retentionDays = DiagnosticLogPath.DefaultRetentionDays,
        Func<DateTime>? utcNow = null)
    {
        _directory = directory;
        _service = SanitizeToken(service);
        _prefix = _service.Equals("VisionWorker", StringComparison.OrdinalIgnoreCase) ? "worker" : "web";
        _retentionDays = Math.Max(1, retentionDays);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Directory.CreateDirectory(_directory);
        _cleanedDayUtc = _utcNow().Date;
        CleanupOldFiles(_cleanedDayUtc);
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, category => new DailyFileLogger(this, category));

    public void Dispose()
    {
        _disposed = true;
        _loggers.Clear();
    }

    internal bool IsEnabled(LogLevel level) => !_disposed && level >= LogLevel.Information && level != LogLevel.None;

    internal void Write(LogLevel level, string category, EventId eventId, string message, Exception? exception)
    {
        if (!IsEnabled(level)) return;

        string safeCategory = SanitizeToken(category);
        string safeMessage = message.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        DateTime nowUtc = _utcNow();
        string path = Path.Combine(_directory, $"{_prefix}-{nowUtc:yyyyMMdd}.log");
        string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        string levelCode = LevelCode(level);
        string eventText = eventId.Id == 0 ? string.Empty : $" EventId={eventId.Id}";

        var builder = new StringBuilder();
        builder.Append(timestamp)
            .Append(" [").Append(levelCode).Append("] [")
            .Append(_service).Append("] [")
            .Append(safeCategory).Append("] ")
            .Append(safeMessage)
            .Append(eventText)
            .AppendLine();

        if (exception is not null)
            builder.AppendLine(exception.ToString());

        try
        {
            lock (_writeGate)
            {
                // A long-running Web rolls into a new file every day, so the
                // retention cleanup runs on each day roll, not only at start.
                if (nowUtc.Date != _cleanedDayUtc)
                {
                    _cleanedDayUtc = nowUtc.Date;
                    CleanupOldFiles(_cleanedDayUtc);
                }
                File.AppendAllText(path, builder.ToString(), new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never crash the security dashboard.
        }
    }

    private void CleanupOldFiles(DateTime todayUtc)
    {
        try
        {
            DateTime cutoff = todayUtc.AddDays(-_retentionDays);
            foreach (string path in Directory.EnumerateFiles(_directory, $"{_prefix}-*.log", SearchOption.TopDirectoryOnly))
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                    File.Delete(path);
            }
        }
        catch
        {
            // Best effort only; active logging remains available.
        }
    }

    private static string SanitizeToken(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? "Application"
            : value.Replace(']', ')').Replace('[', '(').Trim();

    private static string LevelCode(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "FTL",
        _ => "INF"
    };

    private sealed class DailyFileLogger(DailyFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => EmptyScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel)) return;
            provider.Write(logLevel, category, eventId, formatter(state, exception), exception);
        }
    }

    private sealed class EmptyScope : IDisposable
    {
        public static readonly EmptyScope Instance = new();
        public void Dispose() { }
    }
}
