using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure.Notifications;

/// <summary>
/// OPS-2c (D7/D9): raises a health episode once, in every channel: an Alerts row
/// (no access log, so Main Control Room only), a Windows Event Log entry and an email
/// through the outbox. The row's message ends with the episode marker
/// <c>[health:...]</c>; a later process (a restart, or the other host) finds it there
/// and does not raise the episode again. The email is deduplicated by the outbox
/// from the episode start. "Restored" is raised only for an episode that was raised.
/// </summary>
public sealed class HealthAlertPublisher
{
    // How far back a process looks for an episode raised by an earlier process.
    private const int AlertLookback = 1000;

    private readonly IFaceDatabase _database;
    private readonly AlertNotificationService _alerts;
    private readonly IHealthEventLog _eventLog;
    private readonly ILogger<HealthAlertPublisher> _logger;
    private readonly object _sync = new();
    private readonly HashSet<string> _raised = new(StringComparer.Ordinal);

    public HealthAlertPublisher(
        IFaceDatabase database,
        AlertNotificationService alerts,
        IHealthEventLog eventLog,
        ILogger<HealthAlertPublisher> logger)
    {
        _database = database;
        _alerts = alerts;
        _eventLog = eventLog;
        _logger = logger;
    }

    /// <summary>
    /// Raises the episode. False when its rule is disabled or the episode was already
    /// raised (here or by an earlier process).
    /// </summary>
    public bool RaiseOpened(HealthEpisode episode, string alertSource, string message, string emailSubject)
    {
        lock (_sync)
        {
            if (!_alerts.IsRuleEnabled(episode.RuleKey))
                return false;
            if (WasRaisedLocked(episode.Key))
                return false;

            _raised.Add(episode.Key);
            SaveAlertRow(alertSource, message, episode.Key,
                episode.Kind == HealthEpisodeKind.WorkerStale ? "Critical" : "High");
            _eventLog.Write(HealthEventIds.Opened(episode.Kind), HealthEventLevel.Error, message);
            _alerts.NotifyEpisode(episode.RuleKey, episode.Key, episode.StartUtc, emailSubject, EmailBody(message, episode.Key));
            _logger.LogWarning("Health alert {EventId}: {Message}", HealthEventIds.Opened(episode.Kind), message);
            return true;
        }
    }

    /// <summary>Raises "restored" once, only for an episode that was raised.</summary>
    public bool RaiseRestored(HealthEpisode episode, string alertSource, string message, string emailSubject)
    {
        lock (_sync)
        {
            if (!WasRaisedLocked(episode.Key) || WasRaisedLocked(episode.RestoredKey))
                return false;

            _raised.Add(episode.RestoredKey);
            SaveAlertRow(alertSource, message, episode.RestoredKey, "Low");
            _eventLog.Write(HealthEventIds.Restored(episode.Kind), HealthEventLevel.Information, message);
            _alerts.NotifyEpisode(episode.RuleKey, episode.RestoredKey, episode.StartUtc, emailSubject,
                EmailBody(message, episode.RestoredKey));
            _logger.LogInformation("Health alert {EventId}: {Message}", HealthEventIds.Restored(episode.Kind), message);
            return true;
        }
    }

    public bool WasRaised(HealthEpisode episode)
    {
        lock (_sync)
            return WasRaisedLocked(episode.Key);
    }

    private bool WasRaisedLocked(string key)
    {
        if (_raised.Contains(key))
            return true;

        try
        {
            string marker = HealthEpisode.Marker(key);
            if (_database.GetRecentAlerts(AlertLookback).Any(a => a.Message.Contains(marker, StringComparison.Ordinal)))
            {
                _raised.Add(key);
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read recent alerts to check a health episode.");
        }
        return false;
    }

    private void SaveAlertRow(string alertSource, string message, string key, string level)
    {
        try
        {
            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = string.IsNullOrWhiteSpace(alertSource) ? "System Health" : alertSource,
                Message = message + " " + HealthEpisode.Marker(key),
                AlertLevel = level,
                IsAcknowledged = false
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the health alert row.");
        }
    }

    private static string EmailBody(string message, string key) =>
        message + Environment.NewLine + Environment.NewLine +
        $"Raised by CampusGuard on {Environment.MachineName} at {DateTime.Now:yyyy-MM-dd HH:mm:ss} (server time). " +
        "Details: System Health and Alerts pages of the dashboard." + Environment.NewLine +
        $"Reference: {key}";

    /// <summary>Server-local time for messages ("yyyy-MM-dd HH:mm:ss").</summary>
    public static string Local(DateTime utc) =>
        (utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime())
            .ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>Whole minutes, at least 1 ("1 minute", "7 minutes").</summary>
    public static string Minutes(TimeSpan duration)
    {
        int minutes = Math.Max(1, (int)Math.Floor(duration.TotalMinutes));
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }
}
