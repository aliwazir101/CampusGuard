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

    /// <summary>Nothing is known: no health row, or the Vision Worker itself is down.</summary>
    Unknown,

    Online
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

    public static (CameraTileState State, DateTime? SinceUtc) StateOf(
        string cameraName, DeviceHealth? row, HealthBannerSnapshot snapshot, DateTime nowUtc)
    {
        // The banner says it itself: while the Worker is down, camera states are unknown.
        if (snapshot.Worker.ConditionOpen)
            return (CameraTileState.Unknown, null);

        var listed = snapshot.Items.FirstOrDefault(item =>
            item.Kind == HealthEpisodeKind.CameraOffline &&
            string.Equals(item.Subject, cameraName, StringComparison.OrdinalIgnoreCase));
        if (listed != null)
            return (CameraTileState.Offline, listed.SinceUtc);

        if (row == null)
            return (CameraTileState.Unknown, null);

        return HealthWatchPolicy.IsCameraOutage(row, nowUtc)
            ? (CameraTileState.NotResponding, null)
            : (CameraTileState.Online, null);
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

    /// <summary>"Online", "Not responding", "Offline since 17:52", "Status not known".</summary>
    public static string StatusLine(CameraTile tile, DateTime nowLocal) => tile.State switch
    {
        CameraTileState.Online => "Online",
        CameraTileState.NotResponding => "Not responding",
        CameraTileState.Offline => tile.SinceUtc is { } since ? "Offline since " + SinceText(since, nowLocal) : "Offline",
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
