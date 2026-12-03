using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// Persists honest service heartbeats into the existing DeviceHealth table.
/// The dashboard can therefore distinguish a healthy worker, a disconnected
/// EventHub and a dead/stale process without parsing console log files.
/// </summary>
public sealed class ServiceHealthHeartbeatService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly IFaceDatabase _database;
    private readonly LiveEventBroadcaster _broadcaster;
    private readonly ILogger<ServiceHealthHeartbeatService> _logger;

    public ServiceHealthHeartbeatService(
        IFaceDatabase database,
        LiveEventBroadcaster broadcaster,
        ILogger<ServiceHealthHeartbeatService> logger)
    {
        _database = database;
        _broadcaster = broadcaster;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                WriteHeartbeat(online: true);
                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            WriteHeartbeat(online: false);
        }
    }

    private void WriteHeartbeat(bool online)
    {
        DateTime now = DateTime.UtcNow;

        try
        {
            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = SystemHealthDeviceIds.VisionWorker,
                DeviceType = "Service",
                IsOnline = online,
                Details = online ? "Recognition worker running" : "Recognition worker stopped",
                LastSeenUtc = now
            });

            bool hubOnline = online && _broadcaster.IsConnected;
            string hubDetails = !_broadcaster.IsConfigured
                ? "Shared key not configured"
                : hubOnline
                    ? "Live push connected"
                    : online
                        ? "Live push disconnected; polling fallback remains active"
                        : "Recognition worker stopped";

            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = SystemHealthDeviceIds.EventHub,
                DeviceType = "Service",
                IsOnline = hubOnline,
                Details = hubDetails,
                LastSeenUtc = now
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist service health heartbeat.");
        }
    }
}
