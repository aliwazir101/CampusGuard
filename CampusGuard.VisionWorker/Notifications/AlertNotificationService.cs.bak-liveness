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

    private readonly ILogger<AlertNotificationService> _logger;
    private readonly IFaceDatabase _database;
    private readonly INotificationChannel _channel;
    private readonly AlertSettings _settings;

    private readonly ConcurrentDictionary<string, DateTime> _lastSentUtc = new();
    private readonly object _initLock = new();
    private List<AlertRule>? _rules;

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

            _ = Task.Run(() => DeliverAsync(rule, subject, body));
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

    private async Task DeliverAsync(AlertRule rule, string subject, string body)
    {
        var record = new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = rule.RuleKey,
            Subject = subject,
            Channel = _channel.Name
        };

        try
        {
            var (ok, error) = await _channel.SendAsync(rule.Recipients, subject, body);
            record.Status = ok ? "Sent" : "Failed";
            record.Error = error;

            if (ok)
                _logger.LogInformation("Alert sent [{Rule}]: {Subject}", rule.RuleKey, subject);
            else
                _logger.LogWarning("Alert FAILED [{Rule}]: {Subject} - {Error}", rule.RuleKey, subject, error);
        }
        catch (Exception ex)
        {
            record.Status = "Failed";
            record.Error = ex.Message;
            _logger.LogWarning("Alert FAILED [{Rule}]: {Subject} - {Error}", rule.RuleKey, subject, ex.Message);
        }

        try
        {
            _database.SaveNotification(record);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record notification history.");
        }
    }

    private AlertRule? GetRule(string ruleKey)
    {
        EnsureRulesLoaded();
        return _rules?.FirstOrDefault(r => r.RuleKey == ruleKey);
    }

    private void EnsureRulesLoaded()
    {
        if (_rules != null) return;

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
                _rules = stored;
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
            };

            foreach (var rule in seed)
            {
                try { rule.Id = _database.SaveAlertRule(rule); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not seed alert rule {Rule}.", rule.RuleKey); }
            }

            _rules = seed;
            _logger.LogInformation("Seeded {Count} alert rule(s) into the database.", seed.Count);
        }
    }
}
