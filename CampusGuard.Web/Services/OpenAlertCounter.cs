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

    /// <summary>Raised when <see cref="Count"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Recounts from the database. Never throws.</summary>
    public async Task RefreshAsync()
    {
        int refresh = ++_refresh;
        int? count = null;

        try
        {
            var user = await _scope.GetAsync();
            if (!string.IsNullOrEmpty(user.Username) &&
                NavigationModel.CanOpen(NavigationModel.AlertsRoute, user.Role))
            {
                var alerts = await _mediator.Send(new GetRecentAlertsQuery(Window, user.Scope));
                count = CountOpen(alerts);
            }
        }
        catch (Exception ex)
        {
            // No number is better than a stale one. The shell must not fail over a badge.
            _logger.LogDebug(ex, "Open-alert count could not be read.");
        }

        // A slower, older refresh must not overwrite a newer result.
        if (refresh != _refresh || count == Count) return;

        Count = count;
        Changed?.Invoke();
    }

    /// <summary>The rule itself: an alert is open until it is acknowledged.</summary>
    public static int CountOpen(IEnumerable<AlertDto> alerts) => alerts.Count(alert => !alert.IsAcknowledged);
}
