namespace CampusGuard.Infrastructure.Notifications;

/// <summary>
/// Alert/notification configuration. The EMAIL section holds the SMTP
/// transport (works with Gmail app-passwords or any company SMTP). The
/// rule values are only SEEDS for the AlertRules table on first
/// run - after that, rules are managed from the dashboard's /alerts
/// page (same database-is-source-of-truth pattern as Cameras).
/// OPS-2c: read by both hosts; the Worker seeds rules, the Web only reads them.
/// </summary>
public class AlertSettings
{
    public const string SectionName = "AlertSettings";

    public EmailChannelSettings Email { get; set; } = new();

    /// <summary>Seed recipients for first-run rule creation ("a@x;b@y").</summary>
    public string DefaultRecipients { get; set; } = "";

    /// <summary>Seed cooldown: same rule+subject at most once per this many minutes.</summary>
    public int DefaultCooldownMinutes { get; set; } = 10;

    /// <summary>Seed threshold: camera counts as offline after this many minutes without a frame.</summary>
    public int CameraOfflineMinutes { get; set; } = 5;

    /// <summary>OPS-2c seed threshold: the Web alerts after this many minutes without a Worker heartbeat.</summary>
    public int WorkerStaleMinutes { get; set; } = 3;

    /// <summary>OPS-2c seed threshold: the Worker alerts after this many minutes without the dashboard.</summary>
    public int DashboardUnreachableMinutes { get; set; } = 5;

    /// <summary>
    /// OPS-2c (D9): Windows Application Event Log source for health events (IDs
    /// 1001-1003, restored 1101-1103). deploy\Install-Services.ps1 creates it; the
    /// apps never do. Empty turns Event Log writes off.
    /// </summary>
    public string EventLogSource { get; set; } = "CampusGuard";

    /// <summary>
    /// OPS-2c: the URL the Worker probes for "dashboard unreachable". Empty = the
    /// origin of BroadcastSettings:EventHubUrl + /healthz.
    /// </summary>
    public string DashboardHealthUrl { get; set; } = "";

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

    /// <summary>Development only. Production uses <see cref="PasswordFile"/>.</summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// OPS-2c: the SMTP password in a protected file ("enc:v1:", the SEC-1 key
    /// ring), written by deploy\Set-SmtpPassword.ps1. Read at each send; wins over
    /// <see cref="Password"/>.
    /// </summary>
    public string PasswordFile { get; set; } = "";

    public string From { get; set; } = "";
}
