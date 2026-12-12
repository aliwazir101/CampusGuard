using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Web.Components.Pages;

/// <summary>What a line of "Needs attention" or "To do" offers: a link, or words only (<see cref="Href"/> is null).</summary>
public sealed record BoardAction(string Label, string? Href);

/// <summary>One of the numbers under "Today". <see cref="Href"/> is null when the number is not a link for this role.</summary>
public sealed record BoardNumber(string Key, string Label, string Value, string Line, string? Href);

/// <summary>
/// UI-4: the words, colours and links of the Live page (and the parts the
/// Overview page shares), as pure functions the tests can read. The rules
/// behind them (what needs attention, a camera's state, today's numbers) are
/// in <c>CampusGuard.Core.Application.Dashboard</c>.
/// </summary>
public static class LiveView
{
    public const string Title = "Live";
    public const string Purpose = "What needs attention now, and what the cameras see.";

    public const string AttentionHeading = "Needs attention";
    public const string CamerasHeading = "Cameras";
    public const string TodayHeading = "Today";
    public const string FeedHeading = "Live feed";

    public const string LoadingLine = "Loading...";
    public const string LoadFailedLine = "The page could not be loaded. What you see may be out of date.";
    public const string NoCamerasTitle = "No cameras to show.";
    public const string NoCamerasScopedLine = "No camera is assigned to your account. Ask an administrator.";
    public const string NoCamerasAdminLine = "No camera is turned on. Add or turn on a camera under Cameras & devices.";
    public const string FeedEmptyTitle = "Nothing seen yet today.";
    public const string FeedEmptyLine = "People and vehicles appear here as the cameras see them.";

    public const string EntriesLine = "Entries and exits appear here when a door terminal or card reader is connected.";
    public const string TellSupervisor = "Tell your supervisor";
    public const string SeeAllActivity = "See all activity";

    /// <summary>The feed shows this many records.</summary>
    public const int FeedCount = 8;

    /// <summary>Each panel is read with this many, so the newest eight of both together are always among them.</summary>
    public const int FeedReadCount = 10;

    public const string KnownKey = "known";
    public const string UnknownKey = "unknown";
    public const string AlertsKey = "alerts";
    public const string VehiclesKey = "vehicles";
    public const string VisitorsKey = "visitors";
    public const string WatchlistKey = "watchlist";
    public const string RaisedKey = "raised";

    // ---- needs attention -----------------------------------------------

    /// <summary>
    /// The one action of a line. An alert opens the Alerts page for a role that
    /// may open it; a camera opens Cameras &amp; devices for an Administrator, with
    /// that camera chosen when its id is known (P4b: "Open camera"); everyone else
    /// is told whom to tell.
    /// </summary>
    public static BoardAction ActionOf(AttentionItem item, string? role)
    {
        string r = NavigationModel.NormalizeRole(role);

        return item.Kind switch
        {
            AttentionKind.Alert when NavigationModel.CanOpen(NavigationModel.AlertsRoute, r) =>
                new("Open alert", item.IsWatchlist && item.AlertId is int alertId
                    ? AlertsView.AlertHref(alertId)
                    : NavigationModel.AlertsRoute),
            AttentionKind.Camera when r == AccessControl.Admin && item.CameraId is int id =>
                new("Open camera", "/cameras?cameraId=" + id.ToString(CultureInfo.InvariantCulture)),
            AttentionKind.Camera when r == AccessControl.Admin => new("Open cameras", "/cameras"),
            AttentionKind.Service when r == AccessControl.Admin => new("Open system health", "/system-health"),
            _ => new(TellSupervisor, null)
        };
    }

    /// <summary>
    /// An alert keeps the colour the Alerts page gives its severity; a camera has its tile's
    /// colour (offline red, not responding amber, waiting blue); a service that is down is red.
    /// </summary>
    public static Tone ToneOf(AttentionItem item) =>
        item.IsWatchlist ? Meanings.ToneOf(Meaning.Watchlist)
        : item.Kind == AttentionKind.Alert ? AlertsView.ToneOf(item.Severity)
        : item.CameraState is { } state ? ToneOf(state)
        : Tone.Danger;

    /// <summary>P4b: the count beside the heading has the colour of the most serious line (a camera waiting for its first picture is not red).</summary>
    public static Tone CountTone(AttentionList list) => list.Shown.Count > 0 ? ToneOf(list.Shown[0]) : Tone.Neutral;

    /// <summary>The line under the four items when there are more; empty when all are shown.</summary>
    public static string MoreLine(AttentionList list) => list.More switch
    {
        <= 0 => "",
        1 => "1 more is not shown here.",
        _ => $"{list.More} more are not shown here."
    };

    // ---- cameras -------------------------------------------------------

    /// <summary>Owner's rule: offline is red, not responding amber, online green, unknown slate. P1: waiting for the first picture is blue, turned off grey.</summary>
    public static Tone ToneOf(CameraTileState state) => state switch
    {
        CameraTileState.Offline => Tone.Danger,
        CameraTileState.NotResponding => Tone.Warning,
        CameraTileState.Online => Tone.Success,
        CameraTileState.Waiting => Tone.Info,
        CameraTileState.TurnedOff => Tone.Neutral,
        _ => Tone.Device
    };

    /// <summary>"Newest picture 10:42"; the tile says <see cref="CameraTiles.NoPictureLine"/> without one.</summary>
    public static string PictureLine(CameraTile tile) => tile.Camera.NewestPicture is { } picture
        ? "Newest picture " + picture.TimestampLocal.ToString("HH:mm", CultureInfo.InvariantCulture)
        : CameraTiles.NoPictureLine;

    public static string? PictureUrl(CameraTile tile) => tile.Camera.NewestPicture is { } picture
        ? ActivityView.EvidenceUrl(picture)
        : null;

    /// <summary>"3 cameras: 1 offline, 2 online".</summary>
    public static string CameraSummary(IReadOnlyList<CameraTile> tiles)
    {
        if (tiles.Count == 0) return "";

        var parts = new List<string>();
        void Add(CameraTileState state, string word)
        {
            int count = tiles.Count(tile => tile.State == state);
            if (count > 0) parts.Add($"{count} {word}");
        }

        Add(CameraTileState.Offline, "offline");
        Add(CameraTileState.NotResponding, "not responding");
        Add(CameraTileState.Waiting, "waiting for first picture");
        Add(CameraTileState.Unknown, "status not known");
        Add(CameraTileState.Online, "online");
        return (tiles.Count == 1 ? "1 camera: " : $"{tiles.Count} cameras: ") + string.Join(", ", parts);
    }

    // ---- today ---------------------------------------------------------

    /// <summary>
    /// The five numbers of Live. <paramref name="openAlerts"/> is counted by the
    /// rule of the shared counter (sidebar badge, Alerts page); it is a link
    /// only for a role that may open Alerts.
    /// </summary>
    public static IReadOnlyList<BoardNumber> Numbers(
        TodayNumbersDto today, int unknownToReview, int openAlerts, int visitorsInside, string? role)
    {
        bool alertsPage = NavigationModel.CanOpen(NavigationModel.AlertsRoute, role);

        return
        [
            new(KnownKey, "Known people seen", Number(today.KnownPeople), "each person counted once", null),
            new(UnknownKey, "Unknown faces to review", Number(unknownToReview), "waiting on Unknown faces", "/unknowns"),
            new(AlertsKey, "Open alerts", Number(openAlerts), "not acknowledged yet", alertsPage ? NavigationModel.AlertsRoute : null),
            new(VehiclesKey, "Vehicles seen", Number(today.PlateReads), "plate reads", null),
            new(VisitorsKey, "Visitors inside now", Number(visitorsInside), "checked in, not checked out", "/visitors")
        ];
    }

    /// <summary>The line under the numbers: real entry and exit counts once access records exist today, else why there are none.</summary>
    public static string EntriesAndExits(TodayNumbersDto today) => today.AccessRecords > 0
        ? $"Entries today: {Number(today.Entries)}. Exits today: {Number(today.Exits)}."
        : EntriesLine;

    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // ---- the feed ------------------------------------------------------

    /// <summary>Both panels of All activity merged, newest first, cut to <see cref="FeedCount"/>.</summary>
    public static List<ActivityRecordDto> Feed(
        IEnumerable<ActivityRecordDto> observations, IEnumerable<ActivityRecordDto> access, int count = FeedCount) =>
        observations.Concat(access)
            .GroupBy(record => record.Key, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(record => record.TimestampLocal)
            .ThenByDescending(record => record.RowId)
            .Take(count)
            .ToList();

    // ---- the header and the footer line --------------------------------

    public static Tone ToneOf(HealthLevel level) => level switch
    {
        HealthLevel.Healthy => Tone.Success,
        HealthLevel.Warning => Tone.Warning,
        HealthLevel.Critical => Tone.Danger,
        _ => Tone.Device
    };

    /// <summary>
    /// The facts of the footer line, each from the health source. A fact
    /// without a source is not in the list.
    /// </summary>
    public static IReadOnlyList<string> HealthFacts(ServiceHealthDto? health, bool workerConnected, int reloadSeconds)
    {
        var facts = new List<string>();
        if (health == null) return facts;

        if (!health.DatabaseAvailable)
        {
            facts.Add("Database: not available");
            return facts;
        }

        // UI-4b: the same state as the Overview's recognition card (RecognitionState): it never
        // says running while recognition itself has not reported.
        if (health.Worker != null)
            facts.Add("Recognition service: " + RecognitionState.Of(health.Worker, health.Recognition).FooterWords);

        facts.Add("Database: available");

        if (health.Delivery != null)
        {
            facts.Add("Alert emails: " + SystemHealthPolicy.EvaluateNotifications(health.Delivery).Level switch
            {
                HealthLevel.Critical => "failing",
                HealthLevel.Warning => "waiting to be sent",
                _ => "working"
            });
        }

        facts.Add(workerConnected ? "Updates: live" : $"Updates: every {reloadSeconds} seconds");
        return facts;
    }
}
