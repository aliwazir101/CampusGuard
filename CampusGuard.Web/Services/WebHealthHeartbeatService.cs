using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Web.Services;

/// <summary>
/// Writes a small process heartbeat so operators can tell whether the Web
/// application is alive independently of camera/worker status.
/// </summary>
public sealed class WebHealthHeartbeatService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly IFaceDatabase _database;
    private readonly ILogger<WebHealthHeartbeatService> _logger;

    public WebHealthHeartbeatService(
        IFaceDatabase database,
        ILogger<WebHealthHeartbeatService> logger)
    {
        _database = database;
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
        try
        {
            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = SystemHealthDeviceIds.WebApplication,
                DeviceType = "Service",
                IsOnline = online,
                Details = online ? "Dashboard service running" : "Dashboard service stopped",
                LastSeenUtc = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist Web health heartbeat.");
        }
    }
}
