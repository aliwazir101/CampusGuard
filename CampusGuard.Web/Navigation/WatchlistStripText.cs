using System.Globalization;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Services;

namespace CampusGuard.Web.Navigation;

/// <summary>
/// WATCH-1 (UI-PLAN 5.10a, P5a): the words and the link of the red strip under
/// the top bar while a watchlist alert is not acknowledged. The alerts come from
/// <see cref="OpenAlertCounter.OpenWatchlist"/>: the bell's own read, with the
/// Alerts page's window and the account's scope.
/// </summary>
public static class WatchlistStripText
{
    public const string OpenOne = "Open alert";
    public const string OpenMany = "Open alerts";

    /// <summary>
    /// One alert: "Watchlist: Attique at Test Gate, 16:18" (an alert from an
    /// earlier day also names the day). More: "2 watchlist alerts not acknowledged".
    /// Empty when there is none.
    /// </summary>
    public static string Line(IReadOnlyList<WatchlistAlert> open, DateTime nowLocal)
    {
        if (open.Count == 0)
            return "";

        if (open.Count > 1)
            return $"{open.Count.ToString(CultureInfo.InvariantCulture)} watchlist alerts not acknowledged";

        var alert = open[0];
        return $"Watchlist: {alert.Who} at {alert.Where}, {TimeOf(alert.TimestampLocal, nowLocal)}";
    }

    /// <summary>"Open alert" for one, "Open alerts" for more.</summary>
    public static string LinkWords(IReadOnlyList<WatchlistAlert> open) => open.Count == 1 ? OpenOne : OpenMany;

    /// <summary>One alert opens with that alert chosen; more open the Alerts page.</summary>
    public static string Href(IReadOnlyList<WatchlistAlert> open) =>
        open.Count == 1 ? AlertsView.AlertHref(open[0].AlertId) : NavigationModel.AlertsRoute;

    private static string TimeOf(DateTime atLocal, DateTime nowLocal) =>
        atLocal.Date == nowLocal.Date
            ? atLocal.ToString("HH:mm", CultureInfo.InvariantCulture)
            : atLocal.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
}
