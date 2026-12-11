using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// UI P1 (UI-PLAN 5.3): the top-bar pill says how many and what, from the shared camera
/// state and the shared recognition state, and reads again at once after a camera change.
/// </summary>
public sealed class UiP1StatusPillTests
{
    /// <summary>The Worker reports and recognition is ready, on the gallery and on each face camera.</summary>
    private static void Ready(Ui4PageHost t, params int[] cameraIds)
    {
        t.WorkerHeartbeat();
        foreach (string id in cameraIds.Select(c => $"__recognition:camera:{c}__").Append(SystemHealthDeviceIds.RecognitionGallery))
            t.Db.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = id, DeviceType = "Recognition", IsOnline = true, LastSeenUtc = DateTime.UtcNow, Details = "Ready: 3 identities."
            });
    }

    [Fact]
    public void EveryCameraOnline_SaysHowMany()
    {
        using var t = new Ui4PageHost("Admin");
        int a = t.Camera("Gate A"), b = t.Camera("Gate B"), c = t.Camera("Gate C");
        foreach (string name in new[] { "Gate A", "Gate B", "Gate C" }) t.CameraHealth(name);
        Ready(t, a, b, c);

        var pill = MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow, snapshot: t.Banner.Current);

        Assert.Equal("All 3 cameras online", pill.Label);
        Assert.Equal(HealthLevel.Healthy, pill.Level);
    }

    [Fact]
    public void ACameraTheBannerListsOffline_IsCountedAsOffline_InTheDangerTone()
    {
        using var t = new Ui4PageHost("Admin");
        int a = t.Camera("Gate A"), b = t.Camera("Gate B");
        t.CameraHealth("Gate A");
        t.CameraHealth("Gate B", frameAgeSeconds: 600);
        Ready(t, a, b);
        t.Banner.CameraOffline("Gate B", minutesAgo: 10);

        var withBanner = MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow, snapshot: t.Banner.Current);
        Assert.Equal("1 camera offline", withBanner.Label);
        Assert.Equal(HealthLevel.Critical, withBanner.Level);

        // Without the banner's check the same camera is "not responding", never "online".
        var without = MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow);
        Assert.Equal("1 camera not responding", without.Label);
        Assert.Equal(HealthLevel.Warning, without.Level);
    }

    [Fact]
    public void ANewCamera_IsSeenAtOnce_AsWaiting_NeverAsNoCameras()
    {
        using var t = new Ui4PageHost("Admin");
        Ready(t);
        Assert.Equal("No cameras yet", MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow).Label);

        int gate = t.Camera("Gate A");
        Ready(t, gate);

        var pill = MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow, snapshot: t.Banner.Current);
        Assert.Equal("1 camera waiting", pill.Label);
        Assert.NotEqual(HealthLevel.Healthy, pill.Level);
    }

    [Fact]
    public void TurnedOffCameras_AreSaid_AfterTheProblems()
    {
        using var t = new Ui4PageHost("Admin");
        int a = t.Camera("Gate A");
        t.Camera("Gate B", enabled: false);
        t.CameraHealth("Gate A");
        Ready(t, a);

        Assert.Equal("Some cameras turned off", MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow).Label);

        using var off = new Ui4PageHost("Admin");
        off.Camera("Gate A", enabled: false);
        Assert.Equal("All cameras turned off", MonitoringStatusPolicy.Read(off.Db, DateTime.UtcNow).Label);
    }

    [Fact]
    public void TheWordsAreNotTechnical()
    {
        string policy = Ui4PageHost.Source("CampusGuard.Core", "Application", "SystemHealth", "MonitoringStatusPolicy.cs");

        foreach (string old in new[] { "Camera monitoring unavailable", "Monitoring worker unavailable", "Recognition gallery empty",
                     "Identity review required", "Monitoring partly disabled", "No cameras configured", "Monitoring active" })
            Assert.DoesNotContain(old, policy);
        Assert.Contains("CameraTiles.StateOf(", policy);     // the camera part is the shared camera state
        Assert.Contains("RecognitionState.Of(", policy);     // the Worker and recognition part is the shared recognition state
    }

    [Fact]
    public void TheTopBar_ReadsAgainAtOnce_AfterACameraChange()
    {
        string layout = Ui4PageHost.Source("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        string cameras = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Cameras.razor");
        string program = Ui4PageHost.Source("CampusGuard.Web", "Program.cs");

        Assert.Contains("builder.Services.AddScoped<MonitoringStatusSignal>();", program);
        Assert.Contains("StatusSignal.Changed += OnStatusSignal;", layout);
        Assert.Contains("StatusSignal.Changed -= OnStatusSignal;", layout);
        Assert.Contains("MonitoringStatusPolicy.Read(Database, DateTime.UtcNow, snapshot: HealthWatch?.Current)", layout);
        // After a save, a turn off or on, an undo and a removal.
        Assert.Equal(3, cameras.Split("StatusSignal.Notify();").Length - 1);
        // The tooltip and the link to System health stay.
        Assert.Contains("href=\"system-health\" title=\"@(_monitoring.Detail + \" Open System Health.\")\"", layout);
    }
}
