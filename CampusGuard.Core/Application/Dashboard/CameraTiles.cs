using System.Globalization;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Dashboard;

/// <summary>The state of a camera tile. The order is the display order: what needs a person comes first.</summary>
public enum CameraTileState
{
    /// <summary>The health banner lists the camera: no frames for longer than the CameraOffline threshold.</summary>
    Offline,

    /// <summary>Frames stopped, but not for long enough to count as offline yet.</summary>
    NotResponding,

    /// <summary>
    /// P1: the camera is on and the Vision Worker reports, but the camera has not
    /// sent a picture yet (no health row, or a row without a frame time that says
    /// it is not receiving). A new camera, or one that never connected.
    /// </summary>
    Waiting,

    /// <summary>Nothing is known: no health row and no Worker report, or the Vision Worker itself is down.</summary>
    Unknown,

    Online,

    /// <summary>P1: switched off on the Cameras page. Live and Overview show only cameras that are on.</summary>
    TurnedOff
}

/// <summary>One camera as a tile shows it. <see cref="SinceUtc"/> is set only for an offline camera.</summary>
public sealed record CameraTile(CameraFactsDto Camera, CameraTileState State, DateTime? SinceUtc);

/// <summary>
/// UI-4 (owner's answer c): ONE rule for a camera's state, so a tile, "Needs
/// attention" and the health banner never disagree.
/// <list type="bullet">
/// <item>The banner lists the camera: Offline, since the banner's time.</item>
/// <item>Frames stopped (the banner's own detection rule,
/// <see cref="HealthWatchPolicy.IsCameraOutage"/>) but the banner does not
/// list it yet: Not responding.</item>
/// <item>While the Vision Worker is down, or without a health row: Unknown.
/// Nothing is guessed.</item>
/// </list>
/// </summary>
public static class CameraTiles
{
    public const string NoPictureLine = "No picture yet today";

    public const string WaitingLine = "Waiting for first picture";
    public const string TurnedOffLine = "Turned off";

    /// <summary>A camera that is on (Live, Overview).</summary>
    public static (CameraTileState State, DateTime? SinceUtc) StateOf(
        string cameraName, DeviceHealth? row, HealthBannerSnapshot snapshot, DateTime nowUtc) =>
        StateOf(cameraName, enabled: true, row, snapshot, nowUtc);

    /// <summary>
    /// The one camera state. P1 adds two: a camera that is off is Turned off; a camera
    /// that is on, while the Vision Worker reports, and that never sent a picture is
    /// Waiting (until the banner lists it as offline).
    /// </summary>
    public static (CameraTileState State, DateTime? SinceUtc) StateOf(
        string cameraName, bool enabled, DeviceHealth? row, HealthBannerSnapshot snapshot, DateTime nowUtc)
    {
        if (!enabled)
            return (CameraTileState.TurnedOff, null);

        // The banner says it itself: while the Worker is down, camera states are unknown.
        if (snapshot.Worker.ConditionOpen)
            return (CameraTileState.Unknown, null);

        var listed = snapshot.Items.FirstOrDefault(item =>
            item.Kind == HealthEpisodeKind.CameraOffline &&
            string.Equals(item.Subject, cameraName, StringComparison.OrdinalIgnoreCase));
        if (listed != null)
            return (CameraTileState.Offline, listed.SinceUtc);

        // "The Vision Worker reports": the banner saw a heartbeat and its condition is closed.
        bool workerReports = snapshot.Worker.LastSeenUtc.HasValue;

        if (row == null)
            return (workerReports ? CameraTileState.Waiting : CameraTileState.Unknown, null);

        bool outage = HealthWatchPolicy.IsCameraOutage(row, nowUtc);
        if (!outage)
            return (CameraTileState.Online, null);

        // Frames stopped: a camera that never sent one is still waiting for its first.
        return (workerReports && row.LastFrameUtc == null ? CameraTileState.Waiting : CameraTileState.NotResponding, null);
    }

    /// <summary>The tiles in display order: offline first, then not responding, unknown, online; by name inside each.</summary>
    public static List<CameraTile> Build(
        IEnumerable<CameraFactsDto> cameras, HealthBannerSnapshot snapshot, DateTime nowUtc) => cameras
        .Select(camera =>
        {
            var (state, since) = StateOf(camera.Name, camera.Health, snapshot, nowUtc);
            return new CameraTile(camera, state, since);
        })
        .OrderBy(tile => tile.State)
        .ThenBy(tile => tile.Camera.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(tile => tile.Camera.Id)
        .ToList();

    /// <summary>"Online", "Not responding", "Offline since 17:52", "Waiting for first picture", "Turned off", "Status not known".</summary>
    public static string StatusLine(CameraTile tile, DateTime nowLocal) => StatusLine(tile.State, tile.SinceUtc, nowLocal);

    public static string StatusLine(CameraTileState state, DateTime? sinceUtc, DateTime nowLocal) => state switch
    {
        CameraTileState.Online => "Online",
        CameraTileState.NotResponding => "Not responding",
        CameraTileState.Offline => sinceUtc is { } since ? "Offline since " + SinceText(since, nowLocal) : "Offline",
        CameraTileState.Waiting => WaitingLine,
        CameraTileState.TurnedOff => TurnedOffLine,
        _ => "Status not known"
    };

    /// <summary>"17:52" today, "8 Dec 17:52" on another day.</summary>
    public static string SinceText(DateTime sinceUtc, DateTime nowLocal)
    {
        DateTime local = (sinceUtc.Kind == DateTimeKind.Local
            ? sinceUtc
            : DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToLocalTime();
        return local.Date == nowLocal.Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>"1 sighting today", "14 sightings today", "No sightings today".</summary>
    public static string SightingsLine(int count) => count switch
    {
        0 => "No sightings today",
        1 => "1 sighting today",
        _ => count.ToString("N0", CultureInfo.InvariantCulture) + " sightings today"
    };
}
