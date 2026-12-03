using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.SystemHealth;

/// <summary>Operator summary based on configuration and fresh producer health, never DB availability alone.</summary>
public static class MonitoringStatusPolicy
{
    public static HealthVerdict Unknown => new(HealthLevel.Unknown, "Monitoring status unknown", "Open System Health to check monitoring readiness.");

    // Same configured camera roles used by the formal access status panel. This
    // selects status rows only; it confers no event classification or access authority.
    public static bool IsAccessPoint(CameraDevice c) =>
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.AiEntryExit, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.Anpr, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.Purpose, "Plate", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Purpose, "Both", StringComparison.OrdinalIgnoreCase);

    public static HealthVerdict Read(IFaceDatabase database, DateTime nowUtc, UserScope? scope = null, bool accessPointsOnly = false)
    {
        try
        {
            if (!database.IsAvailable) return new(HealthLevel.Critical, "Monitoring data unavailable", "Check the database connection in System Health.");
            var cameras = database.GetCameras().Where(c => scope == null || scope.AllowsCamera(c.Name))
                .Where(c => !accessPointsOnly || IsAccessPoint(c)).ToArray();
            if (cameras.Length == 0 && scope is { IsUnscoped: false })
                return new(HealthLevel.Unknown, accessPointsOnly ? "No access points in your scope" : "No cameras in your scope",
                    "Ask an administrator to check your camera assignments.");
            bool recentAlerts = database.GetRecentAlerts(100).Any(a => !a.IsAcknowledged &&
                (scope == null || scope.IsUnscoped || scope.AllowsCamera(a.AlertSource)));
            return Evaluate(cameras, database.GetDeviceHealths(), nowUtc, accessPointsOnly, recentAlerts);
        }
        catch
        {
            // Never show provider/native exception text or credentials in the shell.
            return new(HealthLevel.Unknown, "Monitoring status unavailable", "Open System Health and check component availability.");
        }
    }

    public static HealthVerdict Evaluate(IEnumerable<CameraDevice> configured, IEnumerable<DeviceHealth> reports,
        DateTime nowUtc, bool accessPointsOnly = false, bool recentAlerts = false)
    {
        var cameras = configured.Where(c => !accessPointsOnly || IsAccessPoint(c)).ToArray();
        if (cameras.Length == 0) return new(HealthLevel.Unknown,
            accessPointsOnly ? "No access points configured" : "No cameras configured",
            accessPointsOnly ? "Configure an access point in Cameras. Camera observations do not establish formal access."
                : "Configure cameras before relying on monitoring.");
        var enabled = cameras.Where(c => c.Enabled).ToArray();
        if (enabled.Length == 0) return new(HealthLevel.Warning, "Monitoring disabled", "Enable the intended cameras and check the worker in System Health.");
        var latest = reports.GroupBy(h => h.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.LastSeenUtc).First(), StringComparer.OrdinalIgnoreCase);
        DeviceHealth? Find(string id) => latest.GetValueOrDefault(id);
        var worker = SystemHealthPolicy.EvaluateService(Find(SystemHealthDeviceIds.VisionWorker), nowUtc);
        if (worker.Level != HealthLevel.Healthy) return worker.Level == HealthLevel.Unknown ? Unknown
            : new(worker.Level, "Monitoring worker unavailable", "Check the VisionWorker and its heartbeat in System Health.");
        var faceCameras = enabled.Where(c => !string.Equals(c.Purpose, "Plate", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (faceCameras.Length > 0)
        {
            var gallery = RecognitionSummary(Find(SystemHealthDeviceIds.RecognitionGallery), nowUtc);
            if (gallery != null) return gallery;
        }
        foreach (var camera in enabled)
        {
            var capture = SystemHealthPolicy.EvaluateCamera(Find(camera.Name), nowUtc);
            if (capture.Level != HealthLevel.Healthy)
                return new(capture.Level, "Camera monitoring unavailable", "Check camera connections and fresh heartbeats in System Health.");
        }
        foreach (var camera in faceCameras)
        {
            var recognition = RecognitionSummary(Find($"__recognition:camera:{camera.Id}__"), nowUtc);
            if (recognition != null) return recognition;
        }
        if (enabled.Length != cameras.Length) return new(HealthLevel.Warning, "Monitoring partly disabled", "Some configured cameras are disabled. Check Cameras before relying on full coverage.");
        return new(HealthLevel.Healthy, "Monitoring active", recentAlerts
            ? "Health reports are current. Open Alerts to review recent unacknowledged alerts."
            : "Health reports are current; no unacknowledged alerts in the recent feed.");
    }

    private static HealthVerdict? RecognitionSummary(DeviceHealth? health, DateTime nowUtc)
    {
        var verdict = SystemHealthPolicy.EvaluateRecognition(health, nowUtc);
        if (verdict.Label == "Restart required") return new(HealthLevel.Critical, "Recognition unavailable — restart required", "Repair the recognition setup, then restart the worker. See System Health.");
        if (verdict.Label == "Incomplete / review") return new(HealthLevel.Warning, "Identity review required", "Gallery coverage is incomplete. Review observations and repair enrollment coverage.");
        if (verdict.Label == "Disabled") return new(HealthLevel.Warning, "Recognition disabled", "Check recognition configuration and worker readiness in System Health.");
        if (verdict.Level != HealthLevel.Healthy) return new(verdict.Level, "Recognition unavailable", "Check recognition readiness and health freshness in System Health.");
        if (verdict.Label == "Healthy empty") return new(HealthLevel.Warning, "Recognition gallery empty", "No enrolled identities are available for matching. Check enrollment before relying on identification.");
        return null;
    }
}
