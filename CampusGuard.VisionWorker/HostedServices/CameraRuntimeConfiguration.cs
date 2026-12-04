using CampusGuard.VisionWorker.Configuration;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// Pure camera-registry comparison used by the live VisionWorker
/// reconciler. Keeping the comparison explicit prevents an enabled
/// camera from continuing with stale source, role or pipeline settings.
/// </summary>
public static class CameraRuntimeConfiguration
{
    public static string RuntimeKey(CameraConfig camera)
    {
        ArgumentNullException.ThrowIfNull(camera);

        if (camera.Id > 0)
            return $"camera:{camera.Id}";

        return
            $"seed:{camera.Name.Trim()}|{camera.Source.Trim()}";
    }

    public static bool RequiresRestart(
        CameraConfig running,
        CameraConfig desired)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(desired);

        return
            running.Id != desired.Id ||
            !string.Equals(
                running.Name,
                desired.Name,
                StringComparison.Ordinal) ||
            !string.Equals(
                running.Source,
                desired.Source,
                StringComparison.Ordinal) ||
            // SEC-1: a changed password restarts the pipeline with the new one.
            !string.Equals(
                running.SourceCredential,
                desired.SourceCredential,
                StringComparison.Ordinal) ||
            running.Enabled != desired.Enabled ||
            running.ShowPreview != desired.ShowPreview ||
            !string.Equals(
                running.Direction,
                desired.Direction,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                running.Purpose,
                desired.Purpose,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                running.OperationalPurpose,
                desired.OperationalPurpose,
                StringComparison.OrdinalIgnoreCase) ||
            running.IsEntryExitSource != desired.IsEntryExitSource ||
            !string.Equals(
                running.AssociatedAccessPointId,
                desired.AssociatedAccessPointId,
                StringComparison.Ordinal) ||
            running.RestrictedAreaId != desired.RestrictedAreaId ||
            !string.Equals(
                running.DoorControllerId,
                desired.DoorControllerId,
                StringComparison.Ordinal);
    }
}
