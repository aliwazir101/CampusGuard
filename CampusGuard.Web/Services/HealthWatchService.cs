using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Notifications;

namespace CampusGuard.Web.Services;

/// <summary>
/// UI-4: what a page needs from the health watch, the snapshot the banner shows
/// and the notice that it moved on, so that Live and Overview read the SAME
/// source as the banner and a test can hand them a snapshot.
/// </summary>
public interface IHealthBannerSource
{
    HealthBannerSnapshot Current { get; }

    event Action? Changed;
}

/// <summary>
/// OPS-2c (D7): the Web's health watch, every 15 s. It raises "Vision Worker not
/// responding" (rule WorkerStale; only the Web can, the Worker being what is down)
/// and its restored notice, and keeps the banner snapshot that every circuit's
/// HealthBanner reads. Camera alerts are raised by the Worker; the banner only shows
/// camera outages (Worker alive, enabled camera, no frame beyond the threshold).
/// </summary>
public sealed class HealthWatchService : BackgroundService, IHealthBannerSource
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly IFaceDatabase _database;
    private readonly AlertNotificationService _alerts;
    private readonly HealthAlertPublisher _publisher;
    private readonly ILogger<HealthWatchService> _logger;
    private readonly object _sync = new();
    private readonly HealthBannerTracker _tracker = new();
    private readonly WorkerStaleWatch _workerWatch = new();
    private HealthBannerSnapshot _snapshot = HealthBannerSnapshot.Empty;

    public HealthWatchService(
        IFaceDatabase database,
        AlertNotificationService alerts,
        HealthAlertPublisher publisher,
        ILogger<HealthWatchService> logger)
    {
        _database = database;
        _alerts = alerts;
        _publisher = publisher;
        _logger = logger;
    }

    /// <summary>The latest evaluation; empty until the first check ran.</summary>
    public HealthBannerSnapshot Current => Volatile.Read(ref _snapshot);

    /// <summary>Raised after every check (the banner's since-times move on).</summary>
    public event Action? Changed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Interval);
            do
            {
                try
                {
                    EvaluateOnce(DateTime.UtcNow);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Health watch check failed; will try again next interval.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One check: reads DeviceHealth and the camera registry, raises what is due.</summary>
    public HealthBannerSnapshot EvaluateOnce(DateTime nowUtc)
    {
        var rows = _database.GetDeviceHealths().ToList();
        var worker = rows.FirstOrDefault(r => r.DeviceId == SystemHealthDeviceIds.VisionWorker);
        // Names and Enabled only: the camera source is never read here.
        var enabledCameras = _database.GetCameras().Where(c => c.Enabled).Select(c => c.Name).ToList();
        int workerThreshold = _alerts.ThresholdMinutes(AlertNotificationService.RuleWorkerStale);
        int cameraThreshold = _alerts.CameraOfflineThresholdMinutes();

        HealthBannerSnapshot snapshot;
        lock (_sync)
        {
            snapshot = _tracker.Evaluate(worker, enabledCameras, rows, nowUtc, workerThreshold, cameraThreshold);
            Apply(_workerWatch.Observe(snapshot.Worker, nowUtc, workerThreshold), snapshot.Worker, workerThreshold);
        }

        Volatile.Write(ref _snapshot, snapshot);
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A health banner subscriber failed.");
        }
        return snapshot;
    }

    private void Apply(HealthConditionStep step, WorkerHealthAssessment worker, int thresholdMinutes)
    {
        if (step.Episode is null)
            return;

        if (step.Change == HealthConditionChange.AlertDue)
        {
            _workerWatch.MarkAlerted();
            string since = HealthAlertPublisher.Local(step.Episode.StartUtc);
            string duration = HealthAlertPublisher.Minutes(step.Duration);
            string message = worker.ReportedStop
                ? $"Vision Worker stopped: it reported a stop at {since} and has not come back ({duration}). "
                : $"Vision Worker not responding: no heartbeat since {since} ({duration}). ";
            _publisher.RaiseOpened(
                step.Episode,
                "Vision Worker",
                message + "Recognition, plate reading and camera alerts are not running.",
                worker.ReportedStop ? "Vision Worker stopped" : "Vision Worker not responding");
        }
        else if (step.Change == HealthConditionChange.Closed &&
                 (step.WasAlerted || step.Duration >= TimeSpan.FromMinutes(thresholdMinutes)))
        {
            // Restored only for a raised episode (here, or by an earlier Web process).
            _publisher.RaiseRestored(
                step.Episode,
                "Vision Worker",
                $"Vision Worker running again: heartbeat back after {HealthAlertPublisher.Minutes(step.Duration)}.",
                "Vision Worker running again");
        }
    }
}
