using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.SystemHealth;

/// <summary>
/// Stable identifiers written into the existing DeviceHealth table by the
/// Web and VisionWorker heartbeat services. They deliberately use a prefix
/// that cannot collide with a configured camera name.
/// </summary>
public static class SystemHealthDeviceIds
{
    public const string WebApplication = "__service:web__";
    public const string VisionWorker = "__service:vision-worker__";
    public const string RecognitionGallery = "__recognition:gallery__";
    public const string EventHub = "__service:event-hub__";
}

public enum HealthLevel
{
    Healthy,
    Warning,
    Critical,
    Unknown
}

public sealed record HealthVerdict(
    HealthLevel Level,
    string Label,
    string Detail,
    DateTime? LastSeenUtc = null);

public sealed record NotificationHealthSummary(
    int Total,
    int Pending,
    int Sent,
    int Failed,
    int DueNow,
    int Exhausted);

/// <summary>
/// Pure, deterministic health rules shared by the dashboard and tests.
/// No status is guessed: a missing heartbeat is Unknown, an explicit
/// offline row is Critical, and stale rows are classified by age.
/// </summary>
public static class SystemHealthPolicy
{
    public const int ServiceWarningAfterSeconds = 45;
    public const int ServiceCriticalAfterSeconds = 120;
    public const int CameraWarningAfterSeconds = 90;
    public const int CameraCriticalAfterSeconds = 180;

    // SQLite's DateTime.Parse can return Local for persisted UTC text. Compare
    // instants, not local wall-clock fields, when assessing heartbeat freshness.
    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static HealthVerdict EvaluateHeartbeat(
        DeviceHealth? health,
        DateTime nowUtc,
        int warningAfterSeconds,
        int criticalAfterSeconds)
    {
        if (health is null)
        {
            return new HealthVerdict(
                HealthLevel.Unknown,
                "No heartbeat",
                "No health record has been written yet.");
        }

        double ageSeconds = Math.Max(0, (AsUtc(nowUtc) - AsUtc(health.LastSeenUtc)).TotalSeconds);
        string age = FormatAge(ageSeconds);

        if (!health.IsOnline)
        {
            return new HealthVerdict(
                HealthLevel.Critical,
                "Offline",
                $"The component reported offline {age} ago.",
                health.LastSeenUtc);
        }

        if (ageSeconds > criticalAfterSeconds)
        {
            return new HealthVerdict(
                HealthLevel.Critical,
                "Heartbeat lost",
                $"No fresh heartbeat for {age}.",
                health.LastSeenUtc);
        }

        if (ageSeconds > warningAfterSeconds)
        {
            return new HealthVerdict(
                HealthLevel.Warning,
                "Stale",
                $"Last heartbeat was {age} ago.",
                health.LastSeenUtc);
        }

        return new HealthVerdict(
            HealthLevel.Healthy,
            "Healthy",
            $"Heartbeat received {age} ago.",
            health.LastSeenUtc);
    }

    public static HealthVerdict EvaluateService(DeviceHealth? health, DateTime nowUtc) =>
        EvaluateHeartbeat(
            health,
            nowUtc,
            ServiceWarningAfterSeconds,
            ServiceCriticalAfterSeconds);

    /// <summary>
    /// EventHub live push is an acceleration channel: database persistence
    /// and dashboard polling remain available when it disconnects. A fresh
    /// explicit disconnect is therefore Warning, while a lost/stale status
    /// heartbeat is Critical because the worker may be gone entirely.
    /// </summary>
    public static HealthVerdict EvaluateEventHub(DeviceHealth? health, DateTime nowUtc)
    {
        if (health is null)
            return new HealthVerdict(HealthLevel.Unknown, "No heartbeat", "No EventHub status has been reported yet.");

        double ageSeconds = Math.Max(0, (AsUtc(nowUtc) - AsUtc(health.LastSeenUtc)).TotalSeconds);
        if (ageSeconds > ServiceCriticalAfterSeconds)
        {
            return new HealthVerdict(
                HealthLevel.Critical,
                "Status lost",
                $"No EventHub status heartbeat for {FormatAge(ageSeconds)}.",
                health.LastSeenUtc);
        }

        if (ageSeconds > ServiceWarningAfterSeconds)
        {
            return new HealthVerdict(
                HealthLevel.Warning,
                "Status stale",
                $"Last EventHub status was {FormatAge(ageSeconds)} ago.",
                health.LastSeenUtc);
        }

        if (!health.IsOnline)
        {
            return new HealthVerdict(
                HealthLevel.Warning,
                "Polling fallback",
                string.IsNullOrWhiteSpace(health.Details)
                    ? "Live push is disconnected; persisted events remain available through polling."
                    : health.Details!,
                health.LastSeenUtc);
        }

        return new HealthVerdict(
            HealthLevel.Healthy,
            "Connected",
            string.IsNullOrWhiteSpace(health.Details) ? "Live push is connected." : health.Details!,
            health.LastSeenUtc);
    }

    // Recognition producers use these stable state prefixes in Details. Preserve
    // freshness checks even for an explicit degradation/restart requirement.
    public static HealthVerdict EvaluateRecognition(DeviceHealth? health, DateTime nowUtc)
    {
        if (health is null) return new(HealthLevel.Unknown, "No recognition health", "Worker has not published recognition readiness.");
        double age = Math.Max(0, (AsUtc(nowUtc) - AsUtc(health.LastSeenUtc)).TotalSeconds);
        if (age > ServiceWarningAfterSeconds) return EvaluateService(health, nowUtc);
        string detail = health.Details ?? "Recognition status unavailable";
        if (detail.StartsWith("Restart required:", StringComparison.Ordinal))
            return new(HealthLevel.Critical, "Restart required", detail, health.LastSeenUtc);
        if (detail.StartsWith("Degraded:", StringComparison.Ordinal))
            return new(HealthLevel.Warning, "Incomplete / review", detail, health.LastSeenUtc);
        if (!health.IsOnline) return new(HealthLevel.Critical, "Unavailable", detail, health.LastSeenUtc);
        return new(HealthLevel.Healthy, detail.StartsWith("Empty:", StringComparison.Ordinal) ? "Healthy empty"
            : detail.StartsWith("Disabled:", StringComparison.Ordinal) ? "Disabled" : "Ready", detail, health.LastSeenUtc);
    }

    public static HealthVerdict EvaluateCamera(DeviceHealth? health, DateTime nowUtc) =>
        EvaluateHeartbeat(
            health,
            nowUtc,
            CameraWarningAfterSeconds,
            CameraCriticalAfterSeconds);

    public static HealthVerdict EvaluateDatabase(bool isAvailable) => isAvailable
        ? new HealthVerdict(HealthLevel.Healthy, "Available", "Database connection is available.")
        : new HealthVerdict(HealthLevel.Critical, "Unavailable", "Database connection is unavailable.");

    public static NotificationHealthSummary SummarizeNotifications(
        IEnumerable<NotificationRecord> records,
        DateTime nowUtc,
        int maxAttempts = 5)
    {
        var list = records.ToList();
        int pending = list.Count(r =>
            string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.Status, "Processing", StringComparison.OrdinalIgnoreCase));
        int sent = list.Count(r => string.Equals(r.Status, "Sent", StringComparison.OrdinalIgnoreCase));
        int failed = list.Count(r => string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase));
        int dueNow = list.Count(r =>
            (string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase) &&
             (!r.NextAttemptUtc.HasValue || r.NextAttemptUtc.Value <= nowUtc)) ||
            (string.Equals(r.Status, "Processing", StringComparison.OrdinalIgnoreCase) &&
             r.LeaseExpiresUtc.HasValue && r.LeaseExpiresUtc.Value <= nowUtc));
        int exhausted = list.Count(r =>
            string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) ||
            r.AttemptCount >= maxAttempts);

        return new NotificationHealthSummary(list.Count, pending, sent, failed, dueNow, exhausted);
    }

    public static HealthVerdict EvaluateNotifications(NotificationHealthSummary summary)
    {
        if (summary.Failed > 0 || summary.Exhausted > 0)
        {
            return new HealthVerdict(
                HealthLevel.Critical,
                "Delivery failures",
                $"{summary.Failed} failed and {summary.Pending} pending notification(s)." );
        }

        if (summary.DueNow > 0 || summary.Pending > 0)
        {
            return new HealthVerdict(
                HealthLevel.Warning,
                "Delivery pending",
                $"{summary.Pending} notification(s) are waiting for delivery." );
        }

        return new HealthVerdict(
            HealthLevel.Healthy,
            "Delivery healthy",
            summary.Total == 0
                ? "No notification delivery records are available yet."
                : $"{summary.Sent} recent notification(s) were sent successfully.");
    }

    public static HealthLevel Overall(IEnumerable<HealthLevel> levels)
    {
        var list = levels.ToList();
        if (list.Count == 0 || list.All(l => l == HealthLevel.Unknown))
            return HealthLevel.Unknown;
        if (list.Any(l => l == HealthLevel.Critical))
            return HealthLevel.Critical;
        if (list.Any(l => l is HealthLevel.Warning or HealthLevel.Unknown))
            return HealthLevel.Warning;
        return HealthLevel.Healthy;
    }

    public static string FormatAge(double totalSeconds)
    {
        if (totalSeconds < 60)
            return $"{Math.Max(0, (int)Math.Round(totalSeconds))}s";
        if (totalSeconds < 3600)
            return $"{(int)Math.Floor(totalSeconds / 60)}m";
        if (totalSeconds < 86400)
            return $"{(int)Math.Floor(totalSeconds / 3600)}h";
        return $"{(int)Math.Floor(totalSeconds / 86400)}d";
    }
}
