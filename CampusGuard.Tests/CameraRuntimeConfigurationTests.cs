using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.HostedServices;

namespace CampusGuard.Tests;

public class CameraRuntimeConfigurationTests
{
    [Fact]
    public void RuntimeKey_UsesStableDatabaseId()
    {
        var camera = new CameraConfig
        {
            Id = 42,
            Name = "Main Gate",
            Source = "rtsp://camera/stream"
        };

        Assert.Equal(
            "camera:42",
            CameraRuntimeConfiguration.RuntimeKey(camera));
    }

    [Fact]
    public void RequiresRestart_ReturnsFalseForEquivalentConfiguration()
    {
        var running = CreateCamera();
        var desired = CreateCamera();

        Assert.False(
            CameraRuntimeConfiguration.RequiresRestart(
                running,
                desired));
    }

    [Fact]
    public void RequiresRestart_ReturnsTrueForRuntimeRelevantChanges()
    {
        var running = CreateCamera();

        var changedSource = CreateCamera();
        changedSource.Source =
            "rtsp://camera/new-stream";

        var changedEnabled = CreateCamera();
        changedEnabled.Enabled =
            false;

        var changedPipeline = CreateCamera();
        changedPipeline.Purpose =
            "Both";

        var changedRole = CreateCamera();
        changedRole.OperationalPurpose =
            "RestrictedArea";
        changedRole.RestrictedAreaId =
            7;

        Assert.True(
            CameraRuntimeConfiguration.RequiresRestart(
                running,
                changedSource));

        Assert.True(
            CameraRuntimeConfiguration.RequiresRestart(
                running,
                changedEnabled));

        Assert.True(
            CameraRuntimeConfiguration.RequiresRestart(
                running,
                changedPipeline));

        Assert.True(
            CameraRuntimeConfiguration.RequiresRestart(
                running,
                changedRole));
    }

    private static CameraConfig CreateCamera() =>
        new()
        {
            Id = 3,
            Name = "Office Camera",
            Source = "rtsp://camera/stream",
            Enabled = true,
            ShowPreview = false,
            Direction = "Entry",
            Purpose = "Face",
            OperationalPurpose = "Observation",
            IsEntryExitSource = false,
            AssociatedAccessPointId = "",
            RestrictedAreaId = null,
            DoorControllerId = ""
        };
}
