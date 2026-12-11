using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.SystemHealth;

/// <summary>
/// The top bar's status (UI-PLAN 5.3), from configuration and fresh producer health, never
/// from database availability alone. UI P1: the Vision Worker and recognition part is
/// <see cref="RecognitionState"/> (the rule of the Overview's card and Live's footer), the
/// camera part is the shared camera state (<see cref="CameraTiles"/>), and the words say how
/// many and what ("All 5 cameras online", "1 camera offline", "No cameras yet").
/// </summary>
public static class MonitoringStatusPolicy
{
    public static HealthVerdict Unknown => new(HealthLevel.Unknown, "Status not known", "Open System health to check the cameras and the Vision Worker.");

    // Same configured camera roles used by the formal access status panel. This
    // selects status rows only; it confers no event classification or access authority.
    public static bool IsAccessPoint(CameraDevice c) =>
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.AiEntryExit, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.OperationalPurpose, CameraOperationalPurpose.Anpr, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.Purpose, "Plate", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Purpose, "Both", StringComparison.OrdinalIgnoreCase);

    /// <param name="snapshot">
    /// The health banner's last check (the Web's <c>IHealthBannerSource</c>): it is what knows a
    /// camera is offline. Without it the camera part still says online, not responding and waiting.
    /// </param>
    public static HealthVerdict Read(IFaceDatabase database, DateTime nowUtc, UserScope? scope = null, bool accessPointsOnly = false,
        HealthBannerSnapshot? snapshot = null)
    {
        try
        {
            if (!database.IsAvailable) return new(HealthLevel.Critical, "Records not available", "The database cannot be read. Check it in System health.");
            var cameras = database.GetCameras().Where(c => scope == null || scope.AllowsCamera(c.Name))
                .Where(c => !accessPointsOnly || IsAccessPoint(c)).ToArray();
            if (cameras.Length == 0 && scope is { IsUnscoped: false })
                return new(HealthLevel.Unknown, accessPointsOnly ? "No access points in your scope" : "No cameras assigned to you",
                    "Ask an administrator to check your camera assignments.");
            bool recentAlerts = database.GetRecentAlerts(100).Any(a => !a.IsAcknowledged &&
                (scope == null || scope.IsUnscoped || scope.AllowsCamera(a.AlertSource)));
            return Evaluate(cameras, database.GetDeviceHealths(), nowUtc, accessPointsOnly, recentAlerts, snapshot);
        }
        catch
        {
            // Never show provider/native exception text or credentials in the shell.
            return new(HealthLevel.Unknown, "Status not known", "The status could not be read. Open System health.");
        }
    }

    public static HealthVerdict Evaluate(IEnumerable<CameraDevice> configured, IEnumerable<DeviceHealth> reports,
        DateTime nowUtc, bool accessPointsOnly = false, bool recentAlerts = false, HealthBannerSnapshot? snapshot = null)
    {
        var cameras = configured.Where(c => !accessPointsOnly || IsAccessPoint(c)).ToArray();
        string one = accessPointsOnly ? "access point" : "camera", many = one + "s";
        string Count(int n) => n == 1 ? "1 " + one : $"{n} {many}";

        if (cameras.Length == 0) return accessPointsOnly
            ? new(HealthLevel.Unknown, "No access points configured", "Configure an access point in Cameras. Camera observations do not establish formal access.")
            : new(HealthLevel.Unknown, "No cameras yet", "Add a camera on Cameras & devices before relying on monitoring.");
        var enabled = cameras.Where(c => c.Enabled).ToArray();
        if (enabled.Length == 0) return new(HealthLevel.Warning, $"All {many} turned off", "Nothing is being watched. Turn the cameras on again on Cameras & devices.");

        var latest = reports.GroupBy(h => h.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.LastSeenUtc).First(), StringComparer.OrdinalIgnoreCase);
        DeviceHealth? Find(string id) => latest.GetValueOrDefault(id);

        // 1. The Vision Worker, in the words of the shared recognition state.
        var workerRow = Find(SystemHealthDeviceIds.VisionWorker);
        var worker = SystemHealthPolicy.EvaluateService(workerRow, nowUtc);
        if (worker.Level != HealthLevel.Healthy)
            return Say(RecognitionState.Of(worker, null));

        // 2. The recognition gallery, when a camera watches faces.
        var faceCameras = enabled.Where(c => !string.Equals(c.Purpose, "Plate", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (faceCameras.Length > 0)
        {
            var gallery = Recognition(worker, Find(SystemHealthDeviceIds.RecognitionGallery), nowUtc);
            if (gallery.TopBar != null) return Say(gallery);
        }

        // 3. The cameras, by the shared camera state: offline first, then not responding, waiting, not known.
        var banner = WithWorkerReporting(snapshot, workerRow, nowUtc);
        var states = enabled.Select(c => CameraTiles.StateOf(c.Name, enabled: true, Find(c.Name), banner, nowUtc).State).ToList();
        int offline = states.Count(s => s == CameraTileState.Offline);
        int stalled = states.Count(s => s == CameraTileState.NotResponding);
        int waiting = states.Count(s => s == CameraTileState.Waiting);
        int unknown = states.Count(s => s == CameraTileState.Unknown);
        if (offline > 0)
            return new(HealthLevel.Critical, $"{Count(offline)} offline", "No picture for several minutes. Open Cameras & devices to see which, and what to do.");
        if (stalled > 0)
            return new(HealthLevel.Warning, $"{Count(stalled)} not responding", "Pictures stopped coming. Open Cameras & devices to see which.");
        if (waiting > 0)
            return new(HealthLevel.Warning, $"{Count(waiting)} waiting", "Waiting for the first picture. A new camera usually sends one within a minute.");
        if (unknown > 0)
            return Unknown;

        // 4. Recognition on each face camera.
        foreach (var camera in faceCameras)
        {
            var recognition = Recognition(worker, Find($"__recognition:camera:{camera.Id}__"), nowUtc);
            if (recognition.TopBar != null) return Say(recognition);
        }

        if (enabled.Length != cameras.Length)
            return new(HealthLevel.Warning, $"Some {many} turned off", "The others report. Check Cameras & devices before relying on full coverage.");
        return new(HealthLevel.Healthy, enabled.Length == 1 ? $"1 {one} online" : $"All {enabled.Length} {many} online", recentAlerts
            ? "Every camera reports. Open Alerts to review recent unacknowledged alerts."
            : "Every camera reports; no unacknowledged alerts in the recent feed.");
    }

    private static RecognitionState Recognition(HealthVerdict worker, DeviceHealth? row, DateTime nowUtc) =>
        RecognitionState.Of(worker, row == null ? null : SystemHealthPolicy.EvaluateRecognition(row, nowUtc));

    private static HealthVerdict Say(RecognitionState state) => new(state.Level, state.TopBar ?? Unknown.Label, state.Line);

    /// <summary>
    /// The banner's offline cameras, with the Worker as reporting: here its heartbeat was just
    /// found fresh. Without a banner check (a page that has none) no camera is listed offline.
    /// </summary>
    private static HealthBannerSnapshot WithWorkerReporting(HealthBannerSnapshot? snapshot, DeviceHealth? workerRow, DateTime nowUtc) =>
        new(snapshot?.EvaluatedUtc ?? nowUtc,
            new WorkerHealthAssessment(false, false, false, null, workerRow?.LastSeenUtc ?? nowUtc),
            snapshot?.Items ?? []);
}
