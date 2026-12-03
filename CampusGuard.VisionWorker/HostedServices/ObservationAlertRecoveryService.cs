using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>Retries only durable alert admission. Does not call the observation handler.</summary>
public sealed class ObservationAlertRecoveryService(
    IFaceDatabase database, ILogger<ObservationAlertRecoveryService> logger, TimeProvider? clock = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public const int BatchSize = 25;
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(5);

    // Public isolated sweep also supports deterministic tests without starting hosts.
    public Task<int> ProcessPendingAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var due = database.GetDueObservationAlertWork(_clock.GetUtcNow().UtcDateTime, BatchSize);
        int attempted = 0;
        foreach (var id in due)
        {
            token.ThrowIfCancellationRequested();
            var result = database.TryProcessObservationAlertWork(id, _clock, token);
            if (!result.Attempted) continue;
            attempted++;
            if (result.State == "Failed")
                logger.LogWarning("Alert admission work {WorkId} requires inspection; retries stopped with durable failure metadata.", id);
        }
        return Task.FromResult(attempted);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool storageFault = false;
        try
        {
            do
            {
                try
                {
                    await ProcessPendingAsync(stoppingToken);
                    if (storageFault) logger.LogInformation("Alert admission storage recovered; durable retries resumed.");
                    storageFault = false;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (!storageFault)
                        logger.LogWarning("Alert admission sweep unavailable ({FailureType}); durable work retained, retrying every 5 seconds.", ex.GetType().Name);
                    storageFault = true;
                }
                await Task.Delay(SweepInterval, _clock, stoppingToken);
            } while (!stoppingToken.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
