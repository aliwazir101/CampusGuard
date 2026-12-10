using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI-4: the words, colours and links of the Overview page (the
/// Administrator's first page), as pure functions the tests can read. What is
/// on the lists is decided in <c>CampusGuard.Core.Application.Dashboard</c>
/// (<see cref="OverviewTodo"/>, <see cref="HealthCards"/>) and by
/// <see cref="StaffChanges"/>.
/// </summary>
public static class OverviewView
{
    public const string Title = "Overview";
    public const string Purpose = "What needs fixing today, and how the system is doing.";

    public const string HealthHeading = "System health";
    public const string TodoHeading = "To do";
    public const string TodayHeading = "Today in numbers";
    public const string ChangesHeading = "Recent changes by staff";

    /// <summary>UI-T: the dense table of the newest records (the Live page's feed).</summary>
    public const string RecentHeading = "Recent activity";

    public const string ColumnTime = "Time";
    public const string ColumnWho = "Name or plate";
    public const string ColumnDevice = "Device";
    public const string ColumnMatch = "Match";
    public const string ColumnOutcome = "Outcome";
    public const string ColumnAction = "Action";

    /// <summary>UI-T: how many of today's numbers stand in the first row, beside the cameras card.</summary>
    public const int LeadNumbers = 3;

    public const string LoadingLine = "Loading...";
    public const string LoadFailedLine = "The page could not be loaded. What you see may be out of date.";
    public const string NoChangesTitle = "No changes by staff yet.";
    public const string NoChangesLine = "Enrolments, camera changes and account changes appear here.";

    public const string AddPerson = "Add person";

    /// <summary>The People page's own enrol flow (its Gallery tab holds the form).</summary>
    public const string AddPersonHref = "/persons?tab=gallery";

    public const string OpenDailyReport = "Open daily report";
    public const string OpenAuditLog = "Open audit log";
    public const string OpenSystemHealth = "Open system health";

    /// <summary>How many audit rows are read to find the newest five changes by staff.</summary>
    public const int AuditReadCount = 200;

    public const int ChangesShown = 5;

    // ---- to do ---------------------------------------------------------

    /// <summary>The one action of a "To do" line. Every address is a page an Administrator may open.</summary>
    public static BoardAction ActionOf(TodoItem item, IReadOnlyList<HealthBannerItem> devicesDown) => item.Kind switch
    {
        // Cameras are fixed on Cameras & devices; when only the Vision Worker is down, System health says more.
        TodoKind.DeviceDown => devicesDown.Count > 0 && devicesDown.All(device => device.Kind != HealthEpisodeKind.CameraOffline)
            ? new(OpenSystemHealth, "/system-health")
            : new("Open cameras", "/cameras"),
        TodoKind.OpenAlerts => new("Open alerts", NavigationModel.AlertsRoute),
        TodoKind.UnknownFaces => new("Review", "/unknowns"),
        TodoKind.UnownedIncidents => new("Open incidents", "/incidents"),
        _ => new("Open people", "/persons")
    };

    /// <summary>Red for a device that is down, amber for what waits for a person, blue for the rest.</summary>
    public static Tone ToneOf(TodoKind kind) => kind switch
    {
        TodoKind.DeviceDown => Tone.Danger,
        TodoKind.OpenAlerts or TodoKind.UnknownFaces => Tone.Warning,
        _ => Tone.Info
    };

    // ---- today in numbers ----------------------------------------------

    /// <summary>
    /// The four numbers of Live, then watchlist sightings today and the alerts
    /// raised today. <paramref name="alerts"/> are the loaded alerts (the
    /// newest <paramref name="window"/> in scope).
    /// </summary>
    public static IReadOnlyList<BoardNumber> Numbers(
        TodayNumbersDto today, int unknownToReview, IReadOnlyList<AlertItem> alerts, DateTime nowLocal, int window)
    {
        int open = alerts.Count(item => item.IsOpen);
        var raisedToday = alerts.Where(item => item.Alert.TimestampLocal.Date == nowLocal.Date).ToList();
        int acknowledged = raisedToday.Count(item => !item.IsOpen);

        // The list holds the newest alerts only. When every one of them is from today,
        // there may be more: the number says "or more" instead of pretending to be exact.
        bool cut = alerts.Count >= window && raisedToday.Count == alerts.Count;

        return
        [
            new(LiveView.KnownKey, "Known people seen", LiveView.Number(today.KnownPeople), "each person counted once", null),
            new(LiveView.UnknownKey, "Unknown faces to review", LiveView.Number(unknownToReview), "waiting on Unknown faces", "/unknowns"),
            new(LiveView.AlertsKey, "Open alerts", LiveView.Number(open), "not acknowledged yet", NavigationModel.AlertsRoute),
            new(LiveView.VehiclesKey, "Vehicles seen", LiveView.Number(today.PlateReads), "plate reads", null),
            // UI-4b: the number counts sightings (one person at two cameras is 2), so the label says so.
            new(LiveView.WatchlistKey, "Watchlist sightings", LiveView.Number(today.WatchlistMatches), "faces and plates today", null),
            new(LiveView.RaisedKey, "Alerts raised today",
                LiveView.Number(raisedToday.Count) + (cut ? " or more" : ""),
                $"{LiveView.Number(acknowledged)} acknowledged, {LiveView.Number(raisedToday.Count - acknowledged)} open",
                NavigationModel.AlertsRoute)
        ];
    }

    // ---- recent activity -----------------------------------------------

    /// <summary>The one action of a row: the first link All activity offers an Administrator for the record.</summary>
    public static ActivityLink? ActionOf(ActivityRecordDto record) =>
        ActivityView.Links(record, AccessControl.Admin).FirstOrDefault();

    /// <summary>A watchlist face or plate: the row is marked, as All activity marks the record.</summary>
    public static bool IsFlagged(ActivityRecordDto record) =>
        record.IsWatchlist || record.Outcome == ActivityOutcome.WatchlistPlate;

    /// <summary>
    /// The stored face similarity as All activity shows it to an Administrator
    /// ("0.62"); "-" for a record without one (a plate, an access record). The
    /// outcome beside it is what the system decided; the score decides nothing.
    /// </summary>
    public static string ScoreOf(ActivityRecordDto record) => record.MatchScore is double score
        ? score.ToString("0.00", CultureInfo.InvariantCulture)
        : "-";

    // ---- system health -------------------------------------------------

    public static Tone ToneOf(HealthLevel level) => LiveView.ToneOf(level);

    /// <summary>The word on a health card's badge.</summary>
    public static string LevelWord(HealthLevel level) => level switch
    {
        HealthLevel.Healthy => "OK",
        HealthLevel.Warning => "Check",
        HealthLevel.Critical => "Problem",
        _ => "Not known"
    };

    // ---- recent changes ------------------------------------------------

    /// <summary>"18:20" today, "8 Dec 18:20" for an older change.</summary>
    public static string TimeOf(StaffChange change, DateTime nowLocal) => change.WhenLocal.Date == nowLocal.Date
        ? change.WhenLocal.ToString("HH:mm", CultureInfo.InvariantCulture)
        : change.WhenLocal.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
}
