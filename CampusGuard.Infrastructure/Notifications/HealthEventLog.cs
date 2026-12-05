using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.Notifications;

public enum HealthEventLevel
{
    Information,
    Warning,
    Error
}

/// <summary>OPS-2c (D9): where health events go besides the Alerts page and email.</summary>
public interface IHealthEventLog
{
    void Write(int eventId, HealthEventLevel level, string message);
}

public sealed class NullHealthEventLog : IHealthEventLog
{
    public static readonly NullHealthEventLog Instance = new();

    public void Write(int eventId, HealthEventLevel level, string message)
    {
    }
}

/// <summary>
/// OPS-2c (D9): health events in the Windows Application log, under the source
/// deploy\Install-Services.ps1 created (AlertSettings:EventLogSource, default
/// CampusGuard; empty turns it off). Site IT can attach a Task Scheduler action to
/// the IDs. It never creates a source (that needs an administrator): when the source
/// does not exist or a write fails, it logs once and stays off until the next start.
/// </summary>
public sealed class WindowsHealthEventLog : IHealthEventLog
{
    // The Event Log refuses messages over 31,839 characters.
    private const int MaxMessageLength = 30000;

    private readonly string _source;
    private readonly ILogger<WindowsHealthEventLog> _logger;
    private readonly object _sync = new();
    private bool? _available;

    public WindowsHealthEventLog(IOptions<AlertSettings> options, ILogger<WindowsHealthEventLog> logger)
    {
        _source = options.Value.EventLogSource?.Trim() ?? "";
        _logger = logger;
    }

    public void Write(int eventId, HealthEventLevel level, string message)
    {
        if (!OperatingSystem.IsWindows() || _source.Length == 0)
            return;

        lock (_sync)
        {
            if (_available == false)
                return;

            try
            {
                if (_available is null)
                {
                    _available = SourceExists(_source);
                    if (_available == false)
                    {
                        _logger.LogWarning(
                            "Event Log source {Source} does not exist, so health events go only to the Alerts page, " +
                            "email and this log. deploy\\Install-Services.ps1 creates it.", _source);
                        return;
                    }
                }

                WriteEntry(_source, eventId, level,
                    message.Length > MaxMessageLength ? message[..MaxMessageLength] : message);
            }
            catch (Exception ex)
            {
                _available = false;
                _logger.LogWarning(
                    "Could not write to Event Log source {Source} ({Error}); Event Log writes are off until the next start.",
                    _source, ex.GetType().Name);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool SourceExists(string source) => EventLog.SourceExists(source);

    [SupportedOSPlatform("windows")]
    private static void WriteEntry(string source, int eventId, HealthEventLevel level, string message) =>
        EventLog.WriteEntry(source, message, level switch
        {
            HealthEventLevel.Error => EventLogEntryType.Error,
            HealthEventLevel.Warning => EventLogEntryType.Warning,
            _ => EventLogEntryType.Information
        }, eventId);
}
