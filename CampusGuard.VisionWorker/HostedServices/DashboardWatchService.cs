using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// OPS-2c (D7/D10): "dashboard unreachable", judged by the Worker every 30 s. The
/// condition is the live hub disconnected AND the dashboard's /healthz not answering
/// (a hub blip alone is not an outage). It alerts after the DashboardUnreachable
/// rule's threshold (default 5 min) and raises "restored" when the dashboard answers
/// again. The episode starts at the first failed check in this process, so a Worker
/// restart during an outage starts a new episode.
/// </summary>
public sealed class DashboardWatchService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly LiveEventBroadcaster _broadcaster;
    private readonly AlertNotificationService _alerts;
    private readonly HealthAlertPublisher _publisher;
    private readonly ILogger<DashboardWatchService> _logger;
    private readonly Uri? _healthUrl;
    private readonly HealthConditionTracker _tracker =
        new(HealthEpisodeKind.DashboardUnreachable, HealthWatchPolicy.DashboardSubject);

    public DashboardWatchService(
        LiveEventBroadcaster broadcaster,
        AlertNotificationService alerts,
        HealthAlertPublisher publisher,
        IOptions<AlertSettings> alertOptions,
        IOptions<BroadcastSettings> broadcastOptions,
        ILogger<DashboardWatchService> logger)
    {
        _broadcaster = broadcaster;
        _alerts = alerts;
        _publisher = publisher;
        _logger = logger;
        _healthUrl = ResolveHealthUrl(alertOptions.Value.DashboardHealthUrl, broadcastOptions.Value.EventHubUrl);
    }

    /// <summary>
    /// AlertSettings:DashboardHealthUrl when set, otherwise the origin of the EventHub
    /// URL + /healthz. Null when neither is an absolute http(s) URL.
    /// </summary>
    public static Uri? ResolveHealthUrl(string? configured, string? eventHubUrl)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var explicitUrl) && IsHttp(explicitUrl)
                ? explicitUrl
                : null;

        if (string.IsNullOrWhiteSpace(eventHubUrl) ||
            !Uri.TryCreate(eventHubUrl.Trim(), UriKind.Absolute, out var hub) || !IsHttp(hub))
            return null;

        return new Uri(hub.GetLeftPart(UriPartial.Authority) + "/healthz");
    }

    private static bool IsHttp(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_healthUrl is null)
        {
            _logger.LogWarning(
                "Dashboard watch is off: neither AlertSettings:DashboardHealthUrl nor BroadcastSettings:EventHubUrl is an http(s) URL.");
            return;
        }

        _logger.LogInformation("Dashboard watch active every {Seconds}s on {Url}.", (int)Interval.TotalSeconds, _healthUrl);
        using var http = new HttpClient { Timeout = ProbeTimeout };

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                try
                {
                    bool unreachable = !_broadcaster.IsConnected && !await AnswersAsync(http, stoppingToken);
                    Apply(_tracker.Observe(unreachable, DateTime.UtcNow,
                        _alerts.ThresholdMinutes(AlertNotificationService.RuleDashboardUnreachable)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Dashboard watch check failed; will try again next interval.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task<bool> AnswersAsync(HttpClient http, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync(_healthUrl, token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Apply(HealthConditionStep step)
    {
        if (step.Episode is null)
            return;

        if (step.Change == HealthConditionChange.AlertDue)
        {
            _tracker.MarkAlerted();
            _publisher.RaiseOpened(
                step.Episode,
                "Dashboard",
                $"Dashboard unreachable: no live hub connection and no answer from {_healthUrl} since " +
                $"{HealthAlertPublisher.Local(step.Episode.StartUtc)} ({HealthAlertPublisher.Minutes(step.Duration)}). " +
                "Operators may be looking at a stale page.",
                "Dashboard unreachable");
        }
        else if (step.Change == HealthConditionChange.Closed && step.WasAlerted)
        {
            _publisher.RaiseRestored(
                step.Episode,
                "Dashboard",
                $"Dashboard reachable again after {HealthAlertPublisher.Minutes(step.Duration)}.",
                "Dashboard reachable again");
        }
    }
}
