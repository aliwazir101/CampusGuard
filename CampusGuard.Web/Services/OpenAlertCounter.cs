using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Web.Services;

/// <summary>
/// UI-1: the ONE number of open alerts the shell shows (sidebar badge, top-bar
/// bell, alert drawer), so they can never differ from each other.
/// <para>
/// "Open" is what the Alerts page counts as open: not acknowledged, among the
/// newest <see cref="Window"/> alerts in the account's control-room scope. It
/// is the page's own query (<see cref="GetRecentAlertsQuery"/>) with the same
/// limit and the same scope, so no new database method is needed. The count
/// always comes from this one query, never from a list a page hands over.
/// </para>
/// <para>
/// One instance per circuit. The layout refreshes it on navigation and about
/// every 30 seconds; the Alerts page calls <see cref="RefreshAsync"/> after an
/// acknowledgement is saved. An account that may not open the Alerts page gets
/// no number at all (<see cref="Count"/> stays null).
/// </para>
/// <para>
/// WATCH-1: the same read also gives the open watchlist alerts
/// (<see cref="OpenWatchlist"/>) for the red strip under the top bar, so the
/// strip, the bell and the Alerts page can never disagree. Read only.
/// </para>
/// </summary>
public sealed class OpenAlertCounter
{
    /// <summary>The Alerts page loads the newest 100 alerts; the count uses the same window.</summary>
    public const int Window = 100;

    private readonly IMediator _mediator;
    private readonly CurrentUserScopeService _scope;
    private readonly ILogger<OpenAlertCounter> _logger;
    private int _refresh;

    public OpenAlertCounter(IMediator mediator, CurrentUserScopeService scope, ILogger<OpenAlertCounter> logger)
    {
        _mediator = mediator;
        _scope = scope;
        _logger = logger;
    }

    /// <summary>Open alerts, or null: not read yet, not allowed, or the read failed.</summary>
    public int? Count { get; private set; }

    /// <summary>
    /// WATCH-1: the open (not acknowledged) watchlist alerts among those counted,
    /// newest first. Empty when there are none, or when <see cref="Count"/> is null.
    /// </summary>
    public IReadOnlyList<WatchlistAlert> OpenWatchlist { get; private set; } = [];

    /// <summary>Raised when <see cref="Count"/> or <see cref="OpenWatchlist"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Recounts from the database. Never throws.</summary>
    public async Task RefreshAsync()
    {
        int refresh = ++_refresh;
        int? count = null;
        IReadOnlyList<WatchlistAlert> watchlist = [];

        try
        {
            var user = await _scope.GetAsync();
            if (!string.IsNullOrEmpty(user.Username) &&
                NavigationModel.CanOpen(NavigationModel.AlertsRoute, user.Role))
            {
                var alerts = await _mediator.Send(new GetRecentAlertsQuery(Window, user.Scope));
                count = CountOpen(alerts);
                watchlist = OpenWatchlistOf(alerts);
            }
        }
        catch (Exception ex)
        {
            // No number is better than a stale one. The shell must not fail over a badge.
            _logger.LogDebug(ex, "Open-alert count could not be read.");
        }

        // A slower, older refresh must not overwrite a newer result.
        if (refresh != _refresh || (count == Count && watchlist.SequenceEqual(OpenWatchlist))) return;

        Count = count;
        OpenWatchlist = watchlist;
        Changed?.Invoke();
    }

    /// <summary>The rule itself: an alert is open until it is acknowledged.</summary>
    public static int CountOpen(IEnumerable<AlertDto> alerts) => alerts.Count(alert => !alert.IsAcknowledged);

    /// <summary>
    /// WATCH-1: the open watchlist alerts (face or plate, read from the stored
    /// message), newest first, with the name or plate, the place and the time.
    /// </summary>
    public static IReadOnlyList<WatchlistAlert> OpenWatchlistOf(IEnumerable<AlertDto> alerts) =>
        alerts
            .Where(alert => !alert.IsAcknowledged)
            .Select(alert => (Alert: alert, Reading: AlertReader.Read(alert)))
            .Where(pair => pair.Reading.IsWatchlist)
            .OrderByDescending(pair => pair.Alert.TimestampUtc)
            .ThenByDescending(pair => pair.Alert.Id)
            .Select(pair => new WatchlistAlert(pair.Alert.Id, WhoOf(pair.Reading), pair.Reading.Where, pair.Alert.TimestampLocal))
            .ToList();

    private static string WhoOf(AlertReading reading) =>
        reading.Facts.FirstOrDefault(fact => fact.Label is "Person" or "Watchlist plate")?.Value is { Length: > 0 } who
            ? who
            : reading.Title;
}

/// <summary>WATCH-1: one open watchlist alert, as the strip under the top bar names it.</summary>
public sealed record WatchlistAlert(int AlertId, string Who, string Where, DateTime TimestampLocal);
