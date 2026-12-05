using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.Notifications;

/// <summary>
/// Durable alert dispatcher. P6a makes the database the concurrency
/// authority: enqueue is deduplicated transactionally, every send requires
/// an expiring claim lease, and completion is accepted only from the lease
/// owner. This prevents two VisionWorker processes from draining the same
/// row concurrently while still recovering a worker that dies mid-attempt.
/// OPS-2c (D8): it runs in both hosts. Only the Worker seeds rules
/// (<see cref="AlertRuleSeeding.Seed"/>); the Web reads them and uses the
/// health-rule defaults for a row the Worker has not created yet.
/// </summary>
public class AlertNotificationService
{
    public const string RuleBlacklistFace = "BlacklistFace";
    public const string RuleBlacklistPlate = "BlacklistPlate";
    public const string RuleCameraOffline = HealthAlertRules.CameraOffline;
    public const string RuleSpoofAttempt = "SpoofAttempt";
    public const string RuleWorkerStale = HealthAlertRules.WorkerStale;
    public const string RuleDashboardUnreachable = HealthAlertRules.DashboardUnreachable;

    private readonly ILogger<AlertNotificationService> _logger;
    private readonly IFaceDatabase _database;
    private readonly INotificationChannel _channel;
    private readonly AlertSettings _settings;
    private readonly bool _seedRules;
    private readonly string _workerId =
        $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    // Fast in-process suppression remains an optimization only. The
    // database enqueue transaction is authoritative across processes.
    private readonly ConcurrentDictionary<string, DateTime> _lastSentUtc = new();
    private readonly object _initLock = new();
    private List<AlertRule>? _rules;
    private DateTime _rulesLoadedUtc = DateTime.MinValue;

    public AlertNotificationService(
        ILogger<AlertNotificationService> logger,
        IFaceDatabase database,
        INotificationChannel channel,
        IOptions<AlertSettings> options,
        AlertRuleSeeding seeding = AlertRuleSeeding.Seed)
    {
        _logger = logger;
        _database = database;
        _channel = channel;
        _settings = options.Value;
        // AlertRules.RuleKey is not unique: two seeding hosts could duplicate rows.
        _seedRules = seeding == AlertRuleSeeding.Seed;
    }

    // Preparation only. ANPR atomically persists this with its observation;
    // the normal leased outbox dispatcher delivers it. No direct-send fallback.
    public PlateNotification? PreparePlateNotification(string subject, string body)
    {
        var rule = GetRule(RuleBlacklistPlate);
        if (rule?.Enabled != true || !_channel.IsConfigured) return null;
        return new(subject, body, _channel.Name, rule.Recipients,
            BuildIdempotencyKey(_channel.Name, rule.RuleKey, subject), Math.Max(1, rule.CooldownMinutes));
    }

    public void Notify(string ruleKey, string subject, string body)
    {
        try
        {
            var rule = GetRule(ruleKey);
            if (rule == null || !rule.Enabled)
                return;

            if (!ChannelReady(ruleKey))
                return;

            var now = DateTime.UtcNow;
            int cooldown = Math.Max(1, rule.CooldownMinutes);
            string throttleKey = ruleKey + "|" + subject;

            if (_lastSentUtc.TryGetValue(throttleKey, out var last) &&
                (now - last) < TimeSpan.FromMinutes(cooldown))
                return;

            Enqueue(rule, subject, body,
                BuildIdempotencyKey(_channel.Name, rule.RuleKey, subject),
                now.AddMinutes(-cooldown), throttleKey, now);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Alert dispatch failed for rule {Rule} - pipeline unaffected.", ruleKey);
        }
    }

    /// <summary>
    /// OPS-2c: one email per health episode. The idempotency key comes from the
    /// episode key and the database dedupes from the episode start, so another
    /// process or a restart that raises the same episode never sends it twice.
    /// </summary>
    public void NotifyEpisode(string ruleKey, string episodeKey, DateTime episodeStartUtc, string subject, string body)
    {
        try
        {
            var rule = GetRuleOrDefault(ruleKey);
            if (rule == null || !rule.Enabled)
                return;

            if (!ChannelReady(ruleKey))
                return;

            var now = DateTime.UtcNow;
            string throttleKey = "episode|" + episodeKey;
            if (_lastSentUtc.ContainsKey(throttleKey))
                return;

            DateTime since = episodeStartUtc.Kind == DateTimeKind.Local
                ? episodeStartUtc.ToUniversalTime()
                : DateTime.SpecifyKind(episodeStartUtc, DateTimeKind.Utc);
            if (since > now) since = now;

            Enqueue(rule, subject, body,
                BuildIdempotencyKey(_channel.Name, rule.RuleKey, episodeKey),
                since, throttleKey, now);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Alert dispatch failed for rule {Rule} - pipeline unaffected.", ruleKey);
        }
    }

    private bool ChannelReady(string ruleKey)
    {
        if (_channel.IsConfigured)
            return true;

        if (_lastSentUtc.TryAdd("cfg|" + ruleKey, DateTime.UtcNow))
            _logger.LogInformation(
                "Alert rule {Rule} matched but the {Channel} channel is not configured - skipping sends.",
                ruleKey, _channel.Name);
        return false;
    }

    private void Enqueue(
        AlertRule rule,
        string subject,
        string body,
        string idempotencyKey,
        DateTime dedupeSinceUtc,
        string throttleKey,
        DateTime now)
    {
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
            NextAttemptUtc = now,
            IdempotencyKey = idempotencyKey
        };

        NotificationEnqueueResult enqueue;
        try
        {
            enqueue = _database.EnqueueNotification(
                record,
                dedupeSinceUtc);
            if (enqueue.NotificationId <= 0)
                throw new InvalidOperationException("The notification outbox is unavailable.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not persist alert to the durable outbox - attempting a direct send.");
            _ = Task.Run(() => DirectSendAsync(rule.Recipients, subject, body, rule.RuleKey, idempotencyKey));
            return;
        }

        _lastSentUtc[throttleKey] = now;

        if (!enqueue.Created)
        {
            _logger.LogDebug(
                "Duplicate alert suppressed by database cooldown [{Rule}]: {Subject} (existing id {Id}).",
                rule.RuleKey, subject, enqueue.NotificationId);
            return;
        }

        _ = Task.Run(() => TryDeliverNotificationAsync(enqueue.NotificationId, CancellationToken.None));
    }

    public int CameraOfflineThresholdMinutes() => ThresholdMinutes(RuleCameraOffline);

    /// <summary>
    /// OPS-2c: the rule's threshold (1..1440 minutes), or the AlertSettings seed
    /// value when the row is missing or holds none.
    /// </summary>
    public int ThresholdMinutes(string ruleKey) =>
        HealthAlertRules.EffectiveThresholdMinutes(GetRule(ruleKey)?.ThresholdMinutes, SeedThresholdMinutes(ruleKey));

    public bool IsRuleEnabled(string ruleKey) => GetRuleOrDefault(ruleKey)?.Enabled == true;

    private int SeedThresholdMinutes(string ruleKey) => ruleKey switch
    {
        RuleWorkerStale => _settings.WorkerStaleMinutes,
        RuleDashboardUnreachable => _settings.DashboardUnreachableMinutes,
        _ => _settings.CameraOfflineMinutes
    };

    /// <summary>Claim and deliver one specific notification, normally the row just enqueued.</summary>
    public async Task<bool> TryDeliverNotificationAsync(int notificationId, CancellationToken token)
    {
        NotificationRecord? claimed;
        var now = DateTime.UtcNow;
        try
        {
            claimed = _database.TryClaimNotification(
                notificationId,
                _workerId,
                now,
                now.Add(LeaseDuration(_settings)));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not claim notification id {Id}.", notificationId);
            return false;
        }

        if (claimed == null)
            return false;

        await DeliverClaimedAsync(claimed, token);
        return true;
    }

    /// <summary>
    /// Atomically claim due Pending rows plus expired Processing leases.
    /// SKIP LOCKED/transactional claims let multiple worker instances run
    /// safely without selecting and sending the same row together.
    /// </summary>
    public async Task<int> ProcessRetryQueueAsync(CancellationToken token)
    {
        List<NotificationRecord> claimed;
        var now = DateTime.UtcNow;
        try
        {
            claimed = _database.ClaimPendingNotifications(
                now,
                Math.Max(1, _settings.RetryBatchSize),
                _workerId,
                now.Add(LeaseDuration(_settings))).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not claim the notification retry queue.");
            return 0;
        }

        int processed = 0;
        foreach (var record in claimed)
        {
            if (token.IsCancellationRequested) break;
            await DeliverClaimedAsync(record, token);
            processed++;
        }

        if (processed > 0)
            _logger.LogInformation(
                "Notification retry sweep exclusively claimed and processed {Count} record(s).",
                processed);

        return processed;
    }

    private async Task DeliverClaimedAsync(NotificationRecord record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        bool ok = false;
        string? error = null;
        bool exhaustedBeforeSend = record.AttemptCount > Math.Max(1, _settings.MaxDeliveryAttempts);
        if (!exhaustedBeforeSend)
        {
            try
            {
                (ok, error) = await _channel.SendAsync(record.Recipients, record.Subject, record.Body);
            }
            catch (Exception ex)
            {
                ok = false;
                error = ex.Message;
            }
        }
        else
        {
            error = "Delivery lease recovery exceeded the configured maximum attempts.";
        }

        var completedUtc = DateTime.UtcNow;
        string outcome;
        string? failureKind = null;

        if (ok)
        {
            record.Status = "Sent";
            record.Error = null;
            record.NextAttemptUtc = null;
            record.CompletedUtc = completedUtc;
            outcome = "Sent";
            _logger.LogInformation(
                "Alert sent [{Rule}]: {Subject} (attempt {Attempt}, id {Id})",
                record.RuleKey, record.Subject, record.AttemptCount, record.Id);
        }
        else if (exhaustedBeforeSend)
        {
            record.Status = "Failed";
            record.Error = error;
            record.NextAttemptUtc = null;
            record.CompletedUtc = completedUtc;
            failureKind = "TransientExhausted";
            outcome = "Exhausted";
            _logger.LogWarning(
                "Alert id {Id} exhausted before send after {Attempt} claimed attempt(s).",
                record.Id, record.AttemptCount);
        }
        else if (IsPermanentFailure(error))
        {
            record.Status = "Failed";
            record.Error = error;
            record.NextAttemptUtc = null;
            record.CompletedUtc = completedUtc;
            failureKind = "Permanent";
            outcome = "PermanentFailure";
            _logger.LogWarning(
                "Alert permanently rejected [{Rule}]: {Subject} on attempt {Attempt} - {Error}",
                record.RuleKey, record.Subject, record.AttemptCount, error);
        }
        else if (record.AttemptCount >= Math.Max(1, _settings.MaxDeliveryAttempts))
        {
            record.Status = "Failed";
            record.Error = error;
            record.NextAttemptUtc = null;
            record.CompletedUtc = completedUtc;
            failureKind = "TransientExhausted";
            outcome = "Exhausted";
            _logger.LogWarning(
                "Alert permanently FAILED [{Rule}]: {Subject} after {Attempt} transient attempt(s) - {Error}",
                record.RuleKey, record.Subject, record.AttemptCount, error);
        }
        else
        {
            record.Status = "Pending";
            record.Error = error;
            record.NextAttemptUtc = completedUtc.Add(BackoffFor(record.AttemptCount, _settings));
            record.CompletedUtc = null;
            failureKind = "Transient";
            outcome = "RetryScheduled";
            _logger.LogWarning(
                "Alert delivery failed transiently [{Rule}]: {Subject} (attempt {Attempt}) - {Error}; retry at {Next:o}.",
                record.RuleKey, record.Subject, record.AttemptCount, error, record.NextAttemptUtc);
        }

        record.FailureKind = failureKind;

        var attempt = new NotificationDeliveryAttempt
        {
            NotificationId = record.Id,
            AttemptNumber = record.AttemptCount,
            StartedUtc = record.LastAttemptUtc ?? completedUtc,
            CompletedUtc = completedUtc,
            WorkerId = _workerId,
            Outcome = outcome,
            FailureKind = failureKind,
            Error = error,
            LeaseRecovered = record.LeaseRecovered
        };

        try
        {
            if (!_database.CompleteNotificationAttempt(record, _workerId, attempt))
            {
                _logger.LogWarning(
                    "Notification completion rejected for id {Id}; its lease was lost or claimed by another worker.",
                    record.Id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not complete notification id {Id}; the lease will expire for recovery.",
                record.Id);
        }
    }

    public static TimeSpan BackoffFor(int attempt, AlertSettings settings)
    {
        int baseMin = Math.Max(1, settings.RetryBaseBackoffMinutes);
        int capMin = Math.Max(baseMin, settings.RetryMaxBackoffMinutes);
        int exp = Math.Min(Math.Max(0, attempt - 1), 20);
        long minutes = (long)baseMin << exp;
        if (minutes > capMin) minutes = capMin;
        return TimeSpan.FromMinutes(minutes);
    }

    public static TimeSpan LeaseDuration(AlertSettings settings) =>
        TimeSpan.FromSeconds(Math.Max(30, settings.DeliveryLeaseSeconds));

    public static string BuildIdempotencyKey(string channel, string ruleKey, string subject)
    {
        string canonical = string.Join("|",
            (channel ?? "").Trim().ToUpperInvariant(),
            (ruleKey ?? "").Trim().ToUpperInvariant(),
            NormalizeWhitespace(subject).ToUpperInvariant());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static bool IsPermanentFailure(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return false;

        string value = error.ToLowerInvariant();
        string[] permanentMarkers =
        {
            "not configured",
            "no recipients",
            "no valid recipient",
            "invalid recipient",
            "invalid address",
            "mailbox unavailable",
            "recipient rejected",
            "authentication failed",
            "authentication required",
            "client not permitted",
            "syntax error",
            "command not implemented",
            "5.1.1",
            "5.7."
        };
        return permanentMarkers.Any(value.Contains);
    }

    private async Task DirectSendAsync(string recipients, string subject, string body, string ruleKey, string idempotencyKey)
    {
        var record = new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = ruleKey,
            Subject = subject,
            Channel = _channel.Name,
            Recipients = recipients,
            Body = body,
            AttemptCount = 1,
            LastAttemptUtc = DateTime.UtcNow,
            IdempotencyKey = idempotencyKey
        };

        try
        {
            var (ok, error) = await _channel.SendAsync(recipients, subject, body);
            record.Status = ok ? "Sent" : "Failed";
            record.Error = error;
            record.FailureKind = ok ? null : (IsPermanentFailure(error) ? "Permanent" : "Transient");
            record.CompletedUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            record.Status = "Failed";
            record.Error = ex.Message;
            record.FailureKind = IsPermanentFailure(ex.Message) ? "Permanent" : "Transient";
            record.CompletedUtc = DateTime.UtcNow;
        }

        try { _database.SaveNotification(record); } catch { }
    }

    private static string NormalizeWhitespace(string? value) =>
        string.Join(" ", (value ?? "").Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private AlertRule? GetRule(string ruleKey)
    {
        EnsureRulesLoaded();
        return _rules?.FirstOrDefault(r => r.RuleKey == ruleKey);
    }

    // OPS-2c: a health rule the Worker has not seeded yet (the Web may start
    // first, or the Worker may never start) still alerts, with the seed values.
    private AlertRule? GetRuleOrDefault(string ruleKey)
    {
        var rule = GetRule(ruleKey);
        if (rule != null || !HealthAlertRules.HasThreshold(ruleKey))
            return rule;

        return new AlertRule
        {
            RuleKey = ruleKey,
            DisplayName = HealthRuleDisplayName(ruleKey),
            Enabled = true,
            Recipients = _settings.DefaultRecipients,
            CooldownMinutes = Math.Max(1, _settings.DefaultCooldownMinutes),
            ThresholdMinutes = SeedThresholdMinutes(ruleKey)
        };
    }

    private static string HealthRuleDisplayName(string ruleKey) => ruleKey switch
    {
        RuleWorkerStale => "Vision Worker not responding",
        RuleDashboardUnreachable => "Dashboard unreachable",
        _ => "Camera offline"
    };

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

            if (!_seedRules)
            {
                // The Web: the Worker seeds and completes the rules; the
                // refresh above picks them up. Health rules use defaults meanwhile.
                _rules = stored;
                _rulesLoadedUtc = DateTime.UtcNow;
                _logger.LogInformation(
                    "Alert rules loaded from database: {Count} (the Vision Worker seeds missing rules).",
                    stored.Count);
                return;
            }

            if (stored.Count > 0)
            {
                // Databases seeded before the liveness feature exist in
                // the field (KUST pilot) - add the spoof rule once; the
                // /alerts page owns it afterwards.
                EnsureRule(stored, RuleSpoofAttempt, "Possible spoof (liveness failed)");
                // OPS-2c: the health rules, likewise once, with their thresholds.
                EnsureRule(stored, RuleWorkerStale, HealthRuleDisplayName(RuleWorkerStale), _settings.WorkerStaleMinutes);
                EnsureRule(stored, RuleDashboardUnreachable, HealthRuleDisplayName(RuleDashboardUnreachable),
                    _settings.DashboardUnreachableMinutes);

                _rules = stored;
                _rulesLoadedUtc = DateTime.UtcNow;
                _logger.LogInformation(
                    "Alert rules loaded from database: {Count} (manage them on the dashboard's Alerts page).",
                    stored.Count);
                return;
            }

            // First run: seed the standard rules from appsettings - after
            // this, the /alerts page owns them (re-read every RuleRefreshSeconds).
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
                new() { RuleKey = RuleWorkerStale,    DisplayName = HealthRuleDisplayName(RuleWorkerStale),
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes,
                        ThresholdMinutes = _settings.WorkerStaleMinutes },
                new() { RuleKey = RuleDashboardUnreachable, DisplayName = HealthRuleDisplayName(RuleDashboardUnreachable),
                        Enabled = true, Recipients = _settings.DefaultRecipients,
                        CooldownMinutes = _settings.DefaultCooldownMinutes,
                        ThresholdMinutes = _settings.DashboardUnreachableMinutes },
            };

            foreach (var rule in seed)
            {
                try { rule.Id = _database.SaveAlertRule(rule); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not seed alert rule {Rule}.", rule.RuleKey); }
            }

            AuditSeed(seed.Where(r => r.Id > 0).Select(r => r.RuleKey));

            _rules = seed;
            _rulesLoadedUtc = DateTime.UtcNow;
            _logger.LogInformation("Seeded {Count} alert rule(s) into the database.", seed.Count);
        }
    }

    private void AuditSeed(IEnumerable<string> ruleKeys)
    {
        var keys = ruleKeys.ToList();
        if (keys.Count == 0) return;
        try
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = CampusGuard.Core.Application.Audit.AuditActions.AlertRulesSeeded,
                Target = string.Join(", ", keys),
                Details = $"{keys.Count} rule(s) created with default settings"
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not audit seeded alert rules.");
        }
    }

    private void EnsureRule(List<AlertRule> stored, string ruleKey, string displayName, int thresholdMinutes = 0)
    {
        if (stored.Any(r => string.Equals(r.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase)))
            return;

        var rule = new AlertRule
        {
            RuleKey = ruleKey,
            DisplayName = displayName,
            Enabled = true,
            Recipients = _settings.DefaultRecipients,
            CooldownMinutes = _settings.DefaultCooldownMinutes,
            ThresholdMinutes = thresholdMinutes
        };

        try
        {
            rule.Id = _database.SaveAlertRule(rule);
            stored.Add(rule);
            _logger.LogInformation(
                "Added missing alert rule {Rule} to an existing database.", ruleKey);
            if (rule.Id > 0) AuditSeed(new[] { ruleKey });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not add alert rule {Rule}.", ruleKey);
        }
    }
}

/// <summary>OPS-2c: whether this host seeds the AlertRules table (the Worker) or only reads it (the Web).</summary>
public enum AlertRuleSeeding
{
    Seed,
    ReadOnly
}
