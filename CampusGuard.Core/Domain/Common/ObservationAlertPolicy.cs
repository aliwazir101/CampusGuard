using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Domain.Common;

public static class ObservationAlertPolicy
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    public const string Unknown = "RestrictedAreaUnknown";
    public const string Review = "RestrictedAreaReview";

    // Runtime identity excludes pipeline epoch and display name. Legacy callers
    // lacking a runtime key retain name-based grouping in a separate namespace.
    public static string CameraKey(string displayName, string? runtimeKey)
    {
        // Seed keys can contain stream URLs. Never persist those credentials.
        if (runtimeKey?.StartsWith("camera:", StringComparison.Ordinal) == true &&
            int.TryParse(runtimeKey.AsSpan(7), out int id) && id > 0)
            return $"camera:{id}";
        return "name:" + displayName;
    }

    public static string? CategoryFor(AccessLog log) =>
        log.IsMatch || log.PersonId.HasValue || log.EventClassification != EventClassification.Observation
            ? null
            : IdentityReview.IsCoverageReview(log.Category) ? Review
            : log.Category == "Unknown" ? Unknown : null;

    public static NotificationRecord Notification(Alert alert, string category, DateTime nowUtc, int alertId) => new()
    {
        TimestampUtc = nowUtc,
        RuleKey = category == Review ? "RestrictedAreaReview" : "RestrictedAreaViolation",
        Subject = alert.Message,
        Body = $"Alert #{alertId}: observations from this camera/category are grouped for 30 seconds. " +
            "Open Alerts to review every associated observation. A group does not identify a single person.",
        Channel = "System",
        Status = "Sent"
    };
}
