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
