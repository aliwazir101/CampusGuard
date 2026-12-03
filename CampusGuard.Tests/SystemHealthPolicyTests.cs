using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

public class SystemHealthPolicyTests
{
    private static readonly DateTime Now = new(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MissingHeartbeat_IsUnknown()
    {
        var result = SystemHealthPolicy.EvaluateService(null, Now);
        Assert.Equal(HealthLevel.Unknown, result.Level);
    }

    [Fact]
    public void FreshOnlineHeartbeat_IsHealthy()
    {
        var row = new DeviceHealth { IsOnline = true, LastSeenUtc = Now.AddSeconds(-10) };
        var result = SystemHealthPolicy.EvaluateService(row, Now);
        Assert.Equal(HealthLevel.Healthy, result.Level);
    }

    [Fact]
    public void ExplicitOfflineHeartbeat_IsCritical()
    {
        var row = new DeviceHealth { IsOnline = false, LastSeenUtc = Now.AddSeconds(-2) };
        var result = SystemHealthPolicy.EvaluateService(row, Now);
        Assert.Equal(HealthLevel.Critical, result.Level);
    }

    [Fact]
    public void StaleServiceHeartbeat_IsWarning()
    {
        var row = new DeviceHealth { IsOnline = true, LastSeenUtc = Now.AddSeconds(-60) };
        var result = SystemHealthPolicy.EvaluateService(row, Now);
        Assert.Equal(HealthLevel.Warning, result.Level);
    }

    [Fact]
    public void LostServiceHeartbeat_IsCritical()
    {
        var row = new DeviceHealth { IsOnline = true, LastSeenUtc = Now.AddSeconds(-180) };
        var result = SystemHealthPolicy.EvaluateService(row, Now);
        Assert.Equal(HealthLevel.Critical, result.Level);
    }

    [Fact]
    public void CameraUsesLongerFreshnessWindow()
    {
        var row = new DeviceHealth { IsOnline = true, LastSeenUtc = Now.AddSeconds(-70) };
        var result = SystemHealthPolicy.EvaluateCamera(row, Now);
        Assert.Equal(HealthLevel.Healthy, result.Level);
    }

    [Fact]
    public void FreshEventHubDisconnect_IsWarningBecausePollingRemains()
    {
        var row = new DeviceHealth
        {
            IsOnline = false,
            Details = "Live push disconnected; polling fallback remains active",
            LastSeenUtc = Now.AddSeconds(-5)
        };
        var result = SystemHealthPolicy.EvaluateEventHub(row, Now);
        Assert.Equal(HealthLevel.Warning, result.Level);
    }

    [Fact]
    public void LostEventHubStatus_IsCritical()
    {
        var row = new DeviceHealth { IsOnline = true, LastSeenUtc = Now.AddMinutes(-3) };
        var result = SystemHealthPolicy.EvaluateEventHub(row, Now);
        Assert.Equal(HealthLevel.Critical, result.Level);
    }

    [Fact]
    public void PendingNotification_IsWarning()
    {
        var summary = SystemHealthPolicy.SummarizeNotifications(new[]
        {
            new NotificationRecord { Status = "Pending", NextAttemptUtc = Now.AddMinutes(1) }
        }, Now);

        Assert.Equal(HealthLevel.Warning, SystemHealthPolicy.EvaluateNotifications(summary).Level);
    }

    [Fact]
    public void FailedNotification_IsCritical()
    {
        var summary = SystemHealthPolicy.SummarizeNotifications(new[]
        {
            new NotificationRecord { Status = "Failed", AttemptCount = 5 }
        }, Now);

        Assert.Equal(HealthLevel.Critical, SystemHealthPolicy.EvaluateNotifications(summary).Level);
    }

    [Fact]
    public void OverallCriticalWins()
    {
        var level = SystemHealthPolicy.Overall(new[]
        {
            HealthLevel.Healthy,
            HealthLevel.Warning,
            HealthLevel.Critical
        });

        Assert.Equal(HealthLevel.Critical, level);
    }

    [Theory]
    [InlineData(10, "10s")]
    [InlineData(90, "1m")]
    [InlineData(7200, "2h")]
    [InlineData(172800, "2d")]
    public void AgeFormatting_IsCompact(double seconds, string expected)
        => Assert.Equal(expected, SystemHealthPolicy.FormatAge(seconds));
}
