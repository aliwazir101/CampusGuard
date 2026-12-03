using CampusGuard.VisionWorker.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// Drains the notification outbox: on a fixed interval it asks the
/// AlertNotificationService to re-attempt any Pending sends whose
/// backoff has elapsed. This is what turns a transient SMTP failure
/// into an eventually-delivered alert instead of a lost one. Fail-soft
/// like the rest of the worker - a sweep error is logged and the loop
/// continues; it must never crash the process.
/// </summary>
public sealed class AlertRetryService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    private readonly ILogger<AlertRetryService> _logger;
    private readonly AlertNotificationService _alerts;
    private readonly AlertSettings _settings;

    public AlertRetryService(
        ILogger<AlertRetryService> logger,
        AlertNotificationService alerts,
        IOptions<AlertSettings> options)
    {
        _logger = logger;
        _alerts = alerts;
        _settings = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int seconds = Math.Max(10, _settings.RetrySweepSeconds);

        _logger.LogInformation(
            "Alert outbox lease loop active every {Seconds}s: max {Max} attempts, " +
            "{Lease}s lease, batch {Batch}.",
            seconds,
            Math.Max(1, _settings.MaxDeliveryAttempts),
            Math.Max(30, _settings.DeliveryLeaseSeconds),
            Math.Max(1, _settings.RetryBatchSize));

        try
        {
            // Let the DB and channel settle before the first sweep.
            await Task.Delay(StartupDelay, stoppingToken);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
            do
            {
                try
                {
                    await _alerts.ProcessRetryQueueAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Alert retry sweep failed; will try again next interval.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }
}
