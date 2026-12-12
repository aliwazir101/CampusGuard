using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Web.Components.Pages;

/// <summary>"How sure is the system?": the stored outcome in words, never a score.</summary>
public sealed record AlertConfidence(Tone Tone, string Heading, string Line);

/// <summary>
/// UI-3: the words and the small pure rules of the Alerts page
/// (<c>/alerts</c>), kept out of the markup so the tests can read them: the
/// colour of a severity, the icon of a kind, the filter chips, what a role
/// may do, the links under an alert, and the names of the notification rules.
/// </summary>
public static class AlertsView
{
    public const string Title = "Alerts";
    public const string Purpose = "Things the system found that a person must check. Start from the top.";

    /// <summary>
    /// UI-PLAN P4b: "What to do now" for one alert. The stored message only picks the steps of
    /// an enrolment check (the refusal's reason); the page never shows it outside the
    /// administrator's block.
    /// </summary>
    public static IReadOnlyList<string> StepsOf(AlertItem item) =>
        AlertGuidance.Steps(item.Reading.Kind, item.Alert.Message);
    public const string OrderNote = "Not acknowledged first, then the most serious, then the one waiting longest.";

    public const string DeliveryTitle = "Rules and delivery";
    public const string DeliveryPurpose = "Who gets an email for which alert, and whether the emails went out.";

    /// <summary>The value of <c>?view=</c> that opens the Rules and delivery view.</summary>
    public const string DeliveryViewName = "delivery";
    public const string DeliveryHref = "/alerts?view=" + DeliveryViewName;

    /// <summary>WATCH-1: <c>/alerts?alertId=</c> opens the Alerts page with that alert chosen (when it is loaded and in scope).</summary>
    public const string AlertIdParameter = "alertId";

    /// <summary>WATCH-1: the link to one alert ("Open alert" on the watchlist strip and on Live).</summary>
    public static string AlertHref(int alertId) =>
        "/alerts?" + AlertIdParameter + "=" + alertId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public const string LoadingLine = "Loading alerts...";
    public const string NoOpenTitle = "No open alerts.";
    public const string NoOpenLine = "New alerts appear here by themselves. Nothing is waiting for you.";
    public const string NothingLoadedTitle = "No alerts yet.";
    public const string NothingLoadedLine =
        "An alert appears here when a camera sees a watchlist person or plate, someone enters a restricted area, or a device stops working.";
    public const string FilteredEmptyTitle = "No alert matches these filters.";
    public const string FilteredEmptyLine = "Choose \"Reset\" to see the open alerts again.";
    public const string ChooseAlertTitle = "Choose an alert.";
    public const string ChooseAlertLine = "Its picture, what happened and what to do appear here.";

    public const string RecordNotAvailable = "The record behind this alert is not available.";
    public const string NoPictureForThisKind = "This alert is about a device or a service. It has no picture.";
    public const string PictureExpired = "The picture was removed by the retention rule. The record stays.";
    public const string NoPictureSaved = "No picture was saved for this record.";
    public const string NoPhotoOnRecord = "No photo on record";

    public const string RulesReadOnlyLine = "Only an administrator can change the rules. You can read them.";
    public const string NoRetryLine = "A failed email is not sent again by itself. Fix the cause, then wait for the next alert.";

    /// <summary>How many list items a "Show more" adds.</summary>
    public const int PageStep = 20;

    // ---- colour and icon -----------------------------------------------

    /// <summary>The design guide's rule: Critical red, High amber, Medium blue, Low slate.</summary>
    public static Tone ToneOf(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => Tone.Danger,
        AlertSeverity.High => Tone.Warning,
        AlertSeverity.Low => Tone.Device,
        _ => Tone.Info
    };

    /// <summary>The icon of a kind: the <c>d</c> of stroke paths on a 24 x 24 grid.</summary>
    public static string GroupIcon(AlertGroup group) => group switch
    {
        AlertGroup.Person => "M16 8a4 4 0 1 1-8 0a4 4 0 0 1 8 0zM4 21a8 8 0 0 1 16 0",
        AlertGroup.RestrictedArea => "M12 3 4 7v5c0 5 3.4 8.5 8 10 4.6-1.5 8-5 8-10V7l-8-4ZM9 9l6 6M15 9l-6 6",
        AlertGroup.Unknown =>
            "M21 12a9 9 0 1 1-18 0a9 9 0 0 1 18 0zM9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.7.4-1.1.9-1.1 1.8M12 17h.01",
        AlertGroup.Plate =>
            "M3 13l2-5h14l2 5v5H3zM8.5 18a1.5 1.5 0 1 1-3 0a1.5 1.5 0 0 1 3 0z" +
            "M18.5 18a1.5 1.5 0 1 1-3 0a1.5 1.5 0 0 1 3 0z",
        AlertGroup.Device => "M3 7h12v10H3zM15 10l6-3v10l-6-3M2 3l20 18",
        _ => "M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9M13.7 21a2 2 0 0 1-3.4 0"
    };

    // ---- filter chips --------------------------------------------------

    public const string AllValue = "all";

    /// <summary>Status chips with their counts. Open is first: it is the default.</summary>
    public static IReadOnlyList<ChipOption> StatusChips(IReadOnlyCollection<AlertItem> items)
    {
        int open = AlertBoard.OpenCount(items);
        return
        [
            new("open", "Open", open),
            new("acknowledged", "Acknowledged", items.Count - open),
            new(AllValue, "All", items.Count)
        ];
    }

    public static AlertStatusFilter StatusOf(string? chip) => chip switch
    {
        "acknowledged" => AlertStatusFilter.Acknowledged,
        AllValue => AlertStatusFilter.All,
        _ => AlertStatusFilter.Open
    };

    public static string ChipOf(AlertStatusFilter status) => status switch
    {
        AlertStatusFilter.Acknowledged => "acknowledged",
        AlertStatusFilter.All => AllValue,
        _ => "open"
    };

    public static IReadOnlyList<ChipOption> SeverityChips { get; } =
    [
        new(AllValue, "Any severity"),
        new("critical", "Critical"),
        new("high", "High"),
        new("medium", "Medium"),
        new("low", "Low")
    ];

    public static AlertSeverity? SeverityOf(string? chip) => chip switch
    {
        "critical" => AlertSeverity.Critical,
        "high" => AlertSeverity.High,
        "medium" => AlertSeverity.Medium,
        "low" => AlertSeverity.Low,
        _ => null
    };

    public static string ChipOf(AlertSeverity? severity) =>
        severity is { } value ? AlertSeverities.Label(value).ToLowerInvariant() : AllValue;

    /// <summary>The kind chips. "Other" is offered only when a loaded alert has that kind.</summary>
    public static IReadOnlyList<ChipOption> KindChips(IEnumerable<AlertItem> items)
    {
        var chips = new List<ChipOption> { new(AllValue, "Any kind") };
        foreach (var group in new[]
                 {
                     AlertGroup.Person, AlertGroup.RestrictedArea, AlertGroup.Unknown, AlertGroup.Plate, AlertGroup.Device
                 })
            chips.Add(new ChipOption(ChipOf(group), AlertBoard.GroupLabel(group)));

        if (items.Any(item => item.Reading.Group == AlertGroup.Other))
            chips.Add(new ChipOption(ChipOf(AlertGroup.Other), AlertBoard.GroupLabel(AlertGroup.Other)));
        return chips;
    }

    public static AlertGroup? GroupOf(string? chip) => chip switch
    {
        "person" => AlertGroup.Person,
        "restricted" => AlertGroup.RestrictedArea,
        "unknown" => AlertGroup.Unknown,
        "plate" => AlertGroup.Plate,
        "device" => AlertGroup.Device,
        "other" => AlertGroup.Other,
        _ => null
    };

    public static string ChipOf(AlertGroup? group) => group switch
    {
        AlertGroup.Person => "person",
        AlertGroup.RestrictedArea => "restricted",
        AlertGroup.Unknown => "unknown",
        AlertGroup.Plate => "plate",
        AlertGroup.Device => "device",
        AlertGroup.Other => "other",
        _ => AllValue
    };

    /// <summary>"Last 24 hours" of the old page is gone: Today and 7 days cover it.</summary>
    public static IReadOnlyList<ChipOption> DateChips { get; } =
    [
        new("today", "Today"),
        new("week", "7 days"),
        new(AllValue, "All loaded")
    ];

    public static AlertDateFilter DateOf(string? chip) => chip switch
    {
        "today" => AlertDateFilter.Today,
        "week" => AlertDateFilter.Last7Days,
        _ => AlertDateFilter.AllLoaded
    };

    public static string ChipOf(AlertDateFilter date) => date switch
    {
        AlertDateFilter.Today => "today",
        AlertDateFilter.Last7Days => "week",
        _ => AllValue
    };

    // ---- what a role may do --------------------------------------------

    /// <summary>Acknowledge is an Operator-level command (<c>AcknowledgeAlertCommand</c>).</summary>
    public static bool CanAcknowledge(string? role) => AccessControl.CanManage(role);

    public static bool CanCreateIncident(string? role) => AccessControl.CanManage(role);

    /// <summary>Alert rules are Admin-only (SEC-1 D14); an Operator reads them.</summary>
    public static bool CanEditRules(string? role) => AccessControl.IsAdmin(role);

    /// <summary>The raw score, the internal ids and the stored message: Admin only.</summary>
    public static bool CanSeeAdminDetails(string? role) => AccessControl.IsAdmin(role);

    // ---- a chosen alert ------------------------------------------------

    public static string TimeLabel(DateTime timestampLocal, DateTime nowLocal) =>
        ActivityView.TimeLabel(timestampLocal, nowLocal);

    public static string FullTime(DateTime timestampLocal) =>
        timestampLocal.ToString("dd MMM yyyy, HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Under a list item's heading: "Main Gate · 18:31:07".</summary>
    public static string WhereLine(AlertItem item, DateTime nowLocal) =>
        $"{item.Reading.Where} · {TimeLabel(item.Alert.TimestampLocal, nowLocal)}";

    /// <summary>What a screen reader hears for the button that chooses an alert.</summary>
    public static string OpenLabel(AlertItem item, DateTime nowLocal) =>
        $"{AlertSeverities.Label(item.Reading.Severity)}. {item.Reading.Title}. {item.Reading.Where}. " +
        $"{AlertBoard.AgeLine(item, nowLocal)}. Show details.";

    /// <summary>
    /// The stored outcome of the record behind an alert, in words. It is what
    /// the system decided; no number, and no band made from a number.
    /// </summary>
    public static AlertConfidence? HowSure(ActivityRecordDto? record)
    {
        if (record == null) return null;

        return record.Outcome switch
        {
            ActivityOutcome.WatchlistPlate => new(Tone.Danger, "Read as a watchlist plate",
                "A plate read can be wrong by one letter. Check the picture before you act."),
            ActivityOutcome.PlateRead => new(Tone.Plate, "Plate read",
                "A plate read can be wrong by one letter. Check the picture before you act."),
            ActivityOutcome.Watchlist => new(Tone.Danger, "Named as a watchlist person",
                "The system matched this face to a person on the watchlist. Compare the two pictures before you act."),
            ActivityOutcome.Recognised => new(Tone.Info, "Recognised",
                "The system matched this face to a person on record. Compare the two pictures."),
            ActivityOutcome.UnknownPerson => new(Tone.Warning, "Not recognised",
                "The face matched nobody on record."),
            ActivityOutcome.IdentityUnverified => new(Tone.Warning, "Identity unverified",
                "The system could not be sure who this is, so it gave no name."),
            ActivityOutcome.AuthorityRevoked => new(Tone.Device, "Authority revoked",
                "Access authority was revoked after this sighting. It stays as history."),
            ActivityOutcome.EntryGranted or ActivityOutcome.Exit or ActivityOutcome.Denied =>
                new(ActivityView.ToneOf(record.Outcome), record.OutcomeLabel,
                    "This is what the door or the reader decided."),
            _ => new(Tone.Warning, "Not sure",
                "The system was not sure about this face. A person must check.")
        };
    }

    /// <summary>The route of the enrolled photo. The route checks the account's scope itself.</summary>
    public static string EnrolledPhotoUrl(int personId) =>
        "/enrollment-photo/" + personId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// UI-4b: the address to load for the enrolled photo, or null when the person has
    /// no photo on file. Then nothing is requested and the box says
    /// <see cref="NoPhotoOnRecord"/> at once (no 404 in the browser first).
    /// </summary>
    public static string? EnrolledPhotoSrc(int personId, bool photoOnFile) =>
        photoOnFile ? EnrolledPhotoUrl(personId) : null;

    /// <summary>
    /// The links under a chosen alert, only to pages the role may open.
    /// "Create incident" becomes "Open incident INC-..." when one exists.
    /// </summary>
    public static IReadOnlyList<ActivityLink> Links(AlertItem item, AlertEvidenceDto? evidence, string? role)
    {
        var links = new List<ActivityLink>();
        string id = item.Alert.Id.ToString(CultureInfo.InvariantCulture);

        void Offer(string label, string route, string href)
        {
            if (NavigationModel.CanOpen(route, role))
                links.Add(new ActivityLink(label, href));
        }

        if (evidence?.IncidentId is int incidentId)
            Offer($"Open incident {evidence.IncidentNumber}".TrimEnd(), "/incidents",
                "/incidents?incidentId=" + incidentId.ToString(CultureInfo.InvariantCulture));
        else if (CanCreateIncident(role))
            Offer("Create incident", "/incidents", "/incidents?alertId=" + id);

        var record = evidence?.Record;
        if (record != null)
        {
            if (record.IsFaceRecord)
                Offer("Open the related record", "/camera-matches", "/camera-matches");
            else
                Offer("Open the related record", "/vehicles", "/vehicles");

            if (record.SubjectKind == ActivitySubjectKind.Person)
            {
                string find = string.IsNullOrWhiteSpace(record.RegistrationNo) ? record.DisplayName : record.RegistrationNo;
                Offer("Open person", "/persons", "/persons?q=" + Uri.EscapeDataString(find));
            }
        }
        else if (item.Alert.AccessLogId.HasValue)
        {
            Offer("Open the related record", "/camera-matches", "/camera-matches");
        }

        switch (item.Reading.Kind)
        {
            case AlertKind.RestrictedAreaUnknown or AlertKind.RestrictedAreaReview:
                Offer("Review unknown faces", "/unknowns", "/unknowns");
                break;
            case AlertKind.CameraOffline or AlertKind.CameraRestored:
                Offer("Open cameras", "/cameras", "/cameras");
                Offer("Open system health", "/system-health", "/system-health");
                break;
            case AlertKind.WorkerStopped or AlertKind.WorkerRestored or AlertKind.DashboardUnreachable
                or AlertKind.DashboardRestored or AlertKind.RecognitionDegraded or AlertKind.RecognitionRecovered:
                Offer("Open system health", "/system-health", "/system-health");
                break;
            case AlertKind.EnrolmentScreening or AlertKind.GalleryConflict:
                Offer("Open people", "/persons", "/persons");
                break;
        }

        return links;
    }

    // ---- rules and delivery --------------------------------------------

    public static string RuleName(string? ruleKey) => ruleKey switch
    {
        "BlacklistFace" => "Watchlist face",
        "BlacklistPlate" => "Watchlist plate",
        "CameraOffline" => "Camera offline",
        "SpoofAttempt" => "Possible spoof",
        "WorkerStale" => "Vision Worker not responding",
        "DashboardUnreachable" => "Dashboard unreachable",
        _ => string.IsNullOrWhiteSpace(ruleKey) ? "Unknown rule" : ruleKey.Trim()
    };

    public static string RuleDescription(string? ruleKey) => ruleKey switch
    {
        "BlacklistFace" => "Sends an email when a camera sees a person on the watchlist.",
        "BlacklistPlate" => "Sends an email when a camera reads a plate on the watchlist.",
        "CameraOffline" => "Sends an email when a camera has sent no picture for longer than the threshold.",
        "SpoofAttempt" => "Sends an email when a face fails the liveness check (a photo or a screen held up to the camera).",
        "WorkerStale" => "Sends an email when the Vision Worker has sent no heartbeat for longer than the threshold.",
        "DashboardUnreachable" =>
            "Sends an email when the dashboard has not answered the Vision Worker for longer than the threshold.",
        _ => "Controls who gets an email for this rule."
    };

    public static bool HasThreshold(string? ruleKey) => HealthAlertRules.HasThreshold(ruleKey);

    public static string ThresholdLabel(string? ruleKey) => ruleKey switch
    {
        "WorkerStale" => "Alert after no heartbeat for (minutes)",
        "DashboardUnreachable" => "Alert after no answer for (minutes)",
        _ => "Alert after offline for (minutes)"
    };

    public static string ThresholdHint(string? ruleKey) => ruleKey switch
    {
        "WorkerStale" => "The dashboard opens the alert when the Vision Worker is silent for this long.",
        "DashboardUnreachable" => "The Vision Worker opens the alert when the dashboard does not answer for this long.",
        _ => "Counted from the camera's last picture, so a short break in the stream stays below it."
    };

    public static string ThresholdRangeError =>
        $"The threshold must be between {HealthAlertRules.MinThresholdMinutes} and {HealthAlertRules.MaxThresholdMinutes} minutes.";

    public const string CooldownError = "The waiting time must be at least 1 minute.";

    /// <summary>The page's own check, the same rules as <c>SaveAlertRuleCommand</c>. Null = valid.</summary>
    public static string? ValidateRule(string? ruleKey, int cooldownMinutes, int thresholdMinutes)
    {
        if (cooldownMinutes < 1)
            return CooldownError;
        if (HasThreshold(ruleKey) && !HealthAlertRules.IsValidThreshold(thresholdMinutes))
            return ThresholdRangeError;
        return null;
    }

    public static string RecipientsLine(string? recipients)
    {
        int count = (recipients ?? "")
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        return count switch
        {
            0 => "Nobody gets an email",
            1 => "1 person gets an email",
            _ => $"{count} people get an email"
        };
    }

    /// <summary>Sent, Failed, Pending; anything else is "Unknown".</summary>
    public static string DeliveryStatus(string? status)
    {
        if (string.Equals(status, "Sent", StringComparison.OrdinalIgnoreCase)) return "Sent";
        if (string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase)) return "Failed";
        if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase)) return "Pending";
        return "Unknown";
    }

    public static Tone DeliveryTone(string? status) => DeliveryStatus(status) switch
    {
        "Sent" => Tone.Success,
        "Failed" => Tone.Danger,
        "Pending" => Tone.Warning,
        _ => Tone.Neutral
    };

    public static int FailedCount(IEnumerable<NotificationDto> history) =>
        history.Count(item => DeliveryStatus(item.Status) == "Failed");

    /// <summary>The header button: "Rules and delivery", with the failed count when there is one.</summary>
    public static string DeliveryButtonLabel(int failed) =>
        failed > 0 ? $"{DeliveryTitle} ({failed} failed)" : DeliveryTitle;

    public static IReadOnlyList<ChipOption> DeliveryStatusChips(IReadOnlyCollection<NotificationDto> history) =>
    [
        new(AllValue, "All", history.Count),
        new("sent", "Sent", history.Count(item => DeliveryStatus(item.Status) == "Sent")),
        new("failed", "Failed", history.Count(item => DeliveryStatus(item.Status) == "Failed")),
        new("pending", "Pending", history.Count(item => DeliveryStatus(item.Status) == "Pending"))
    ];

    /// <summary>The delivery list: status chip, rule, channel, date and search, newest first.</summary>
    public static List<NotificationDto> FilterDeliveries(
        IEnumerable<NotificationDto> history, string? statusChip, string? ruleKey, string? channel,
        AlertDateFilter date, string? search, DateTime nowLocal)
    {
        string text = (search ?? "").Trim();
        bool Has(string? value) => (value ?? "").Contains(text, StringComparison.OrdinalIgnoreCase);

        return history
            .Where(item => statusChip is null or AllValue ||
                           string.Equals(DeliveryStatus(item.Status), statusChip, StringComparison.OrdinalIgnoreCase))
            .Where(item => string.IsNullOrEmpty(ruleKey) || ruleKey == AllValue ||
                           string.Equals(item.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase))
            .Where(item => string.IsNullOrEmpty(channel) || channel == AllValue ||
                           string.Equals(Channel(item.Channel), channel, StringComparison.OrdinalIgnoreCase))
            .Where(item => AlertBoard.MatchesDate(item.TimestampLocal, date, nowLocal))
            .Where(item => text.Length == 0 || Has(item.RuleKey) || Has(RuleName(item.RuleKey)) ||
                           Has(item.Subject) || Has(item.Channel))
            .OrderByDescending(item => item.TimestampLocal)
            .ThenByDescending(item => item.Id)
            .ToList();
    }

    public static string Channel(string? channel) => string.IsNullOrWhiteSpace(channel) ? "Unknown" : channel.Trim();
}
