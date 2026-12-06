using CampusGuard.Core.Domain.AI;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// One worker-wide gallery loader. Events coalesce; transient failures retry at
/// 5, 10, 20, 40, then 60-second intervals indefinitely. Events cannot bypass
/// backoff. A native model fault is restart-required. Tick is also a deterministic
/// test seam: production calls the same method from a cancellable one-second loop.
/// REC-1 R1: a gallery that can match is retried only while it reports inputs
/// another load can heal (<see cref="GalleryHealth.RetryableInputs"/>). A photo
/// rejected for its content leaves the gallery Degraded but settled: reloading
/// it every minute found the same rejection every time.
/// REC-1 R1b: while nothing is pending, <paramref name="sourceChanged"/> is asked
/// every <paramref name="changeCheckSeconds"/> whether something the gallery
/// depends on changed outside the Enroll folder (person records in the
/// database). Only a "yes" reloads; a check that throws counts as "no".
/// </summary>
public sealed class GalleryReloadCoordinator(Func<GalleryHealth> reload, Func<DateTime>? utcNow = null,
    Func<bool>? sourceChanged = null, int changeCheckSeconds = 60)
{
    private readonly object _sync = new();
    private bool _requested;
    private bool _running;
    private bool _restartRequired;
    private DateTime _due = DateTime.MaxValue;
    private int _failures;
    private DateTime _nextChangeCheck = DateTime.MinValue;

    private bool ChangeCheckDue(DateTime now, CancellationToken token)
    {
        lock (_sync)
        {
            // A pending load or retry reads the database anyway.
            if (sourceChanged == null || token.IsCancellationRequested || _running || _restartRequired ||
                _failures != 0 || _due != DateTime.MaxValue || now < _nextChangeCheck) return false;
            _nextChangeCheck = now.AddSeconds(Math.Max(1, changeCheckSeconds));
            return true;
        }
    }

    private bool SourceChanged()
    {
        try { return sourceChanged!(); }
        catch { return false; }
    }

    public void Request(DateTime now, bool immediate = false)
    {
        lock (_sync)
        {
            if (_restartRequired) return;
            _requested = true;
            if (_failures == 0 && _due == DateTime.MaxValue)
                _due = immediate ? now : now.AddSeconds(2);
        }
    }

    public void Tick(DateTime now, CancellationToken token)
    {
        if (ChangeCheckDue(now, token) && SourceChanged()) Request(now, immediate: true);
        lock (_sync)
        {
            if (token.IsCancellationRequested || _running || _restartRequired || now < _due) return;
            _running = true;
            _requested = false;
            _due = DateTime.MaxValue;
        }
        GalleryHealth health;
        try { health = reload(); }
        catch { health = new(GalleryLoadState.Failed, GalleryFailure.InfrastructureUnavailable); }
        now = utcNow?.Invoke() ?? now; // backoff starts after the load completes
        lock (_sync)
        {
            _running = false;
            _nextChangeCheck = now.AddSeconds(Math.Max(1, changeCheckSeconds)); // the load just read it
            _restartRequired = health.RestartRequired;
            if (token.IsCancellationRequested || _restartRequired)
            {
                _due = DateTime.MaxValue;
                return;
            }
            if (!health.CanMatch || health.RetryableInputs > 0)
            {
                _failures = Math.Min(_failures + 1, 5);
                _due = now.AddSeconds(Math.Min(60, 5 * (1 << (_failures - 1))));
            }
            else
            {
                _failures = 0;
                _due = _requested ? now.AddSeconds(2) : DateTime.MaxValue;
            }
        }
    }

    public async Task RunAsync(TimeProvider clock, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) Tick(clock.GetUtcNow().UtcDateTime, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
