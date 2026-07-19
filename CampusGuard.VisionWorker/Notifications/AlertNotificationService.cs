using System.Collections.Concurrent;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Notifications;

/// <summary>
/// Central alert dispatcher. Rules live in the DATABASE (managed from
/// the dashboard's /alerts page; appsettings only seeds an empty table
/// on first run - the same pattern as Cameras). Every send is
/// throttled, fire-and-forget, and recorded to NotificationLog. This
/// service must NEVER throw into the camera pipeline: a broken SMTP
/// server must not cost a single frame of recognition.
/// </summary>
public class AlertNotificationService
{
    public const string RuleBlacklistFace = "BlacklistFace";
    public const string RuleBlacklistPlate = "BlacklistPlate";
    public const string RuleCameraOffline = "CameraOffline";
    public const string RuleSpoofAttempt = "SpoofAttempt";

    private readonly ILogger<AlertNotificationService> _logger;
    private readonly IFaceDatabase _database;
    private readonly INotificationChannel _channel;
    private readonly AlertSettings _settings;

    private readonly ConcurrentDictionary<string, DateTime> _lastSentUtc = new();
    private readonly object _initLock = new();
    private List<AlertRule>? _rules;
    private DateTime _rulesLoadedUtc = DateTime.MinValue;

    public AlertNotificationService(
        ILogger<AlertNotificationService> logger,
        IFaceDatabase database,
        INotificationChannel channel,
        IOptions<AlertSettings> options)
    {
        _logger = logger;
        _database = database;
        _channel = channel;
        _settings = options.Value;
    }

    /// <summary>
    /// Fire an alert. Cheap and non-blocking: rule lookup + throttle
    /// check inline, actual delivery on a background task. Safe to call
    /// from the hot camera pipeline.
    /// </summary>
    public void Notify(string ruleKey, string subject, string body)
    {
        try
        {
            var rule = GetRule(ruleKey);
            if (rule == null || !rule.Enabled)
                return;

            if (!_channel.IsConfigured)
            {
                // Configured-off is a normal state (pilot without SMTP yet):
                // log once per rule per process, don't spam, don't record.
                if (_lastSentUtc.TryAdd("cfg|" + ruleKey, DateTime.UtcNow))
                    _logger.LogInformation(
                        "Alert rule {Rule} matched but the {Channel} channel is not configured - skipping sends.",
                        ruleKey, _channel.Name);
                return;
            }

            string throttleKey = ruleKey + "|" + subject;
            var now = DateTime.UtcNow;
            int cooldown = Math.Max(1, rule.CooldownMinutes);

            if (_lastSentUtc.TryGetValue(throttleKey, out var last) &&
                (now - last) < TimeSpan.FromMinutes(cooldown))
                return;

            _lastSentUtc[throttleKey] = now;

            // Persist as a Pending outbox record FIRST, so a send that
            // fails (or a process that dies mid-send) is never lost -
            // the retry loop will pick it up. Delivery is then attempted
            // immediately on a background task for the common happy path.
            var record = new NotificationRecord
            {
                TimestampUtc = now,
                RuleKey = rule.RuleKey,
                Subject = subject,
                Channel = _channel.Name,
                Status = "Pending",
                Recipients = rule.Recipients,
                Body = body,
                AttemptCount = 0,
                NextAttemptUtc = now
            };

            try
            {
                record.Id = _database.SaveNotification(record);
            }
            catch (Exception ex)
            {
                // If we cannot even persist the outbox row, fall back to
                // a best-effort direct send so the alert is not silently
                // dropped; it just will not be retryable.
                _logger.LogWarning(ex, "Could not persist alert to the outbox - attempting a direct send.");
                _ = Task.Run(() => DirectSendAsync(rule.Recipients, subject, body, rule.RuleKey));
                return;
            }

            _ = Task.Run(() => TryDeliverAsync(record));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Alert dispatch failed for rule {Rule} - pipeline unaffected.", ruleKey);
        }
    }

    /// <summary>Threshold (minutes) for the camera-offline rule, rule-configurable.</summary>
    public int CameraOfflineThresholdMinutes()
    {
        var rule = GetRule(RuleCameraOffline);
        return Math.Max(1, rule?.ThresholdMinutes ?? _settings.CameraOfflineMinutes);
    }

    public bool IsRuleEnabled(string ruleKey) => GetRule(ruleKey)?.Enabled == true;

    /// <summary>
    /// Attempt delivery of a persisted outbox record ONCE, then update
    /// its status: Sent on success, Pending (with a backoff NextAttempt)
    /// while attempts remain, Failed once they run out. Shared by the
    /// immediate post-Notify send and the background retry loop.
    /// </summary>
    public async Task TryDeliverAsync(NotificationRecord record)
    {
        int attempt = record.AttemptCount + 1;
        string? error;
        bool ok;

        try
        {
            (ok, error) = await _channel.SendAsync(record.Recipients, record.Subject, record.Body);
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }

        record.AttemptCount = attempt;

        if (ok)
        {
            record.Status = "Sent";
            record.Error = null;
            record.NextAttemptUtc = null;
            _logger.LogInformation("Alert sent [{Rule}]: {Subject} (attempt {Attempt})",
                record.RuleKey, record.Subject, attempt);
        }
        else if (attempt >= Math.Max(1, _settings.MaxDeliveryAttempts))
        {
            record.Status = "Failed";
            record.Error = error;
            record.NextAttemptUtc = null;
            _logger.LogWarning(
                "Alert permanently FAILED [{Rule}]: {Subject} after {Attempt} attempt(s) - {Error}",
                record.RuleKey, record.Subject, attempt, error);
        }
        else
        {
            record.Status = "Pending";
            record.Error = error;
            record.NextAttemptUtc = DateTime.UtcNow.Add(BackoffFor(attempt, _settings));
            _logger.LogWarning(
                "Alert delivery failed [{Rule}]: {Subject} (attempt {Attempt}) - {Error}; will retry at {Next:o}.",
                record.RuleKey, record.Subject, attempt, error, record.NextAttemptUtc);
        }

        try
        {
            _database.UpdateNotificationStatus(record);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update notification status for id {Id}.", record.Id);
        }
    }

    /// <summary>
    /// Scan for due Pending outbox records and attempt each once. Driven
    /// by the AlertRetryService background loop. Returns the number of
    /// records attempted (for logging/tests).
    /// </summary>
    public async Task<int> ProcessRetryQueueAsync(CancellationToken token)
    {
        List<NotificationRecord> due;
        try
        {
            due = _database.GetPendingNotifications(DateTime.UtcNow, 100).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the notification retry queue.");
            return 0;
        }

        int processed = 0;
        foreach (var record in due)
        {
            if (token.IsCancellationRequested) break;
            await TryDeliverAsync(record);
            processed++;
        }

        if (processed > 0)
            _logger.LogInformation("Notification retry sweep processed {Count} pending record(s).", processed);

        return processed;
    }

    /// <summary>
    /// Exponential backoff for retry attempt N: Base * 2^(N-1) minutes,
    /// clamped to RetryMaxBackoffMinutes. Pure and static so it is unit
    /// tested directly.
    /// </summary>
    public static TimeSpan BackoffFor(int attempt, AlertSettings settings)
    {
        int baseMin = Math.Max(1, settings.RetryBaseBackoffMinutes);
        int capMin = Math.Max(baseMin, settings.RetryMaxBackoffMinutes);

        // 2^(N-1) via bit-shift, guarded against overflow on high N.
        int exp = Math.Min(attempt - 1, 20);
        long minutes = (long)baseMin << exp;

        if (minutes > capMin) minutes = capMin;
        return TimeSpan.FromMinutes(minutes);
    }

    /// <summary>
    /// Best-effort direct send used only when the outbox row could not
    /// be persisted. Records a terminal Sent/Failed row if it can, but
    /// is intentionally not retryable.
    /// </summary>
    private async Task DirectSendAsync(string recipients, string subject, string body, string ruleKey)
    {
        var record = new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = ruleKey,
            Subject = subject,
            Channel = _channel.Name,
            Recipients = recipients,
            Body = body,
            AttemptCount = 1
        };

        try
        {
            var (ok, error) = await _channel.SendAsync(recipients, subject, body);
            record.Status = ok ? "Sent" : "Failed";
            record.Error = error;
        }
        catch (Exception ex)
        {
            record.Status = "Failed";
            record.Error = ex.Message;
        }

        try { _database.SaveNotification(record); } catch { /* history is best-effort here */ }
    }

    private AlertRule? GetRule(string ruleKey)
    {
        EnsureRulesLoaded();
        return _rules?.FirstOrDefault(r => r.RuleKey == ruleKey);
    }

    private void EnsureRulesLoaded()
    {
        // Live refresh: re-read rules once the cache goes stale, so edits
        // on the /alerts page take effect without a worker restart. The
        // first load also seeds an empty table (below).
        if (_rules != null)
        {
            int ttl = Math.Max(5, _settings.RuleRefreshSeconds);
            if ((DateTime.UtcNow - _rulesLoadedUtc) < TimeSpan.FromSeconds(ttl))
                return;

            lock (_initLock)
            {
                if ((DateTime.UtcNow - _rulesLoadedUtc) < TimeSpan.FromSeconds(Math.Max(5, _settings.RuleRefreshSeconds)))
                    return;

                try
                {
                    var refreshed = _database.GetAlertRules().ToList();
                    if (refreshed.Count > 0)
                    {
                        _rules = refreshed;
                        _rulesLoadedUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        // Empty read is almost certainly a transient DB
                        // blip, not a real "all rules deleted" - keep the
                        // existing set and try again next tick.
                        _rulesLoadedUtc = DateTime.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not refresh alert rules; keeping the current set.");
                    _rulesLoadedUtc = DateTime.UtcNow;
                }
            }
            return;
        }

        lock (_initLock)
        {
            if (_rules != null) return;

            List<AlertRule> stored;
            try
            {
                stored = _database.GetAlertRules().ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read alert rules from the database.");
                stored = new List<AlertRule>();
            }

            if (stored.Count > 0)
            {
                // Databases seeded before the liveness feature exist in
                // the field (KUST pilot) - add the spoof rule once; the
                // /alerts page owns it afterwards.
                EnsureRule(stored, RuleSpoofAttempt, "Possible spoof (liveness failed)");

                _rules = stored;
                _rulesLoadedUtc = DateTime.UtcNow;
                _logger.LogInformation(
                    "Alert rules loaded from database: {Count} (manage them on the dashboard's Alerts page).",
                    stored.Count);
                return;
            }

            // First run: seed the three standard rules from appsettings -
            // after this, the /alerts page owns them (worker restart applies).
            var seed = new List<AlertRule>
            {
                new() { RuleKey = RuleBlacklistFace,  DisplayName = "Blacklist face match",
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes },
                new() { RuleKey = RuleBlacklistPlate, DisplayName = "Blacklist plate hit",
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes },
                new() { RuleKey = RuleCameraOffline,  DisplayName = "Camera offline",
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes,
                        ThresholdMinutes = _settings.CameraOfflineMinutes },
                new() { RuleKey = RuleSpoofAttempt,   DisplayName = "Possible spoof (liveness failed)",
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes },
            };

            foreach (var rule in seed)
            {
                try { rule.Id = _database.SaveAlertRule(rule); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not seed alert rule {Rule}.", rule.RuleKey); }
            }

            _rules = seed;
            _rulesLoadedUtc = DateTime.UtcNow;
            _logger.LogInformation("Seeded {Count} alert rule(s) into the database.", seed.Count);
        }
    }

    private void EnsureRule(List<AlertRule> stored, string ruleKey, string displayName)
    {
        if (stored.Any(r => string.Equals(r.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase)))
            return;

        var rule = new AlertRule
        {
            RuleKey = ruleKey,
            DisplayName = displayName,
            Enabled = true,
            Recipients = _settings.DefaultRecipients,
            CooldownMinutes = _settings.DefaultCooldownMinutes
        };

        try
        {
            rule.Id = _database.SaveAlertRule(rule);
            stored.Add(rule);
            _logger.LogInformation(
                "Added missing alert rule {Rule} to an existing database.", ruleKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not add alert rule {Rule}.", ruleKey);
        }
    }
}
