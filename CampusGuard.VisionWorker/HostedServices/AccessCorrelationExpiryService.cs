using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// Periodically terminalizes face-required access transactions whose
/// correlation window elapsed. Database updates are atomic/idempotent, so
/// multiple worker instances may run this sweep safely.
/// </summary>
public sealed class AccessCorrelationExpiryService : BackgroundService
{
    private readonly IFaceDatabase _database;
    private readonly ILogger<AccessCorrelationExpiryService> _logger;

    public AccessCorrelationExpiryService(
        IFaceDatabase database,
        ILogger<AccessCorrelationExpiryService> logger)
    {
        _database = database;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(CorrelationDefaults.ExpirySweepSeconds));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                int expired = _database.ExpirePendingAccessCorrelations(DateTime.UtcNow);
                if (expired > 0)
                    _logger.LogWarning(
                        "Expired {Count} pending card/face correlation transaction(s); access denied and no door command issued.",
                        expired);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Access-correlation expiry sweep failed; pending transactions remain non-Grant and cannot open doors.");
            }
        }
    }
}
