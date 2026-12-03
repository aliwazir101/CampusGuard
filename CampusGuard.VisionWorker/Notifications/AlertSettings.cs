namespace CampusGuard.VisionWorker.Notifications;

/// <summary>
/// Alert/notification configuration. The EMAIL section holds the SMTP
/// transport (works with Gmail app-passwords or any company SMTP). The
/// remaining values are only SEEDS for the AlertRules table on first
/// run - after that, rules are managed from the dashboard's /alerts
/// page (same database-is-source-of-truth pattern as Cameras).
/// </summary>
public class AlertSettings
{
    public const string SectionName = "AlertSettings";

    public EmailChannelSettings Email { get; set; } = new();

    /// <summary>Seed recipients for first-run rule creation ("a@x;b@y").</summary>
    public string DefaultRecipients { get; set; } = "";

    /// <summary>Seed cooldown: same rule+subject at most once per this many minutes.</summary>
    public int DefaultCooldownMinutes { get; set; } = 10;

    /// <summary>Seed threshold: camera counts as offline after this many minutes down.</summary>
    public int CameraOfflineMinutes { get; set; } = 5;

    /// <summary>
    /// How often (seconds) the worker re-reads alert RULES from the
    /// database, so edits made on the /alerts page take effect without
    /// a worker restart. Clamped to a 5-second minimum.
    /// </summary>
    public int RuleRefreshSeconds { get; set; } = 30;

    /// <summary>
    /// Max delivery attempts (including the first) before a
    /// notification is marked permanently Failed. Transient SMTP
    /// errors are retried up to this many times.
    /// </summary>
    public int MaxDeliveryAttempts { get; set; } = 5;

    /// <summary>
    /// Base minutes for exponential retry backoff: attempt N waits
    /// Base * 2^(N-1) minutes (2, 4, 8, ...), capped by RetryMaxBackoffMinutes.
    /// </summary>
    public int RetryBaseBackoffMinutes { get; set; } = 2;

    /// <summary>Ceiling (minutes) for a single retry backoff step.</summary>
    public int RetryMaxBackoffMinutes { get; set; } = 60;

    /// <summary>How often (seconds) the retry loop scans for due Pending sends.</summary>
    public int RetrySweepSeconds { get; set; } = 60;

    /// <summary>
    /// Exclusive delivery lease duration. If a worker dies while a row is
    /// Processing, another worker may reclaim it after this many seconds.
    /// Clamped to at least 30 seconds by the dispatcher.
    /// </summary>
    public int DeliveryLeaseSeconds { get; set; } = 120;

    /// <summary>Maximum rows atomically claimed by one retry sweep.</summary>
    public int RetryBatchSize { get; set; } = 100;
}

public class EmailChannelSettings
{
    public bool Enabled { get; set; }
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
}
