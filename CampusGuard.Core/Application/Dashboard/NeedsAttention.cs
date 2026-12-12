using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.SystemHealth;

namespace CampusGuard.Core.Application.Dashboard;

public enum AttentionKind
{
    /// <summary>The Vision Worker is down: nothing is being recognised.</summary>
    Service,

    /// <summary>
    /// A camera the health banner lists as offline, or (UI-PLAN P4b) one the shared camera
    /// state calls not responding or still waiting for its first picture.
    /// </summary>
    Camera,

    /// <summary>An open alert.</summary>
    Alert
}

/// <summary>One line of "Needs attention".</summary>
/// <param name="Severity">Where it sorts: most serious first.</param>
/// <param name="Badge">The short word in front ("Camera", "Service", or the alert's kind).</param>
/// <param name="AlertId">The alert's id; null for a device.</param>
/// <param name="CameraId">P4b: the camera's id, for "Open camera"; null when it is not known.</param>
/// <param name="CameraState">P4b: the camera's shared state (its colour, as on its tile); null for an alert or a service.</param>
/// <param name="IsWatchlist">WATCH-1: an open watchlist alert (face or plate). It is the first line and red.</param>
public sealed record AttentionItem(
    AttentionKind Kind,
    AlertSeverity Severity,
    string Badge,
    string Title,
    string Line,
    int? AlertId,
    int? CameraId = null,
    CameraTileState? CameraState = null,
    bool IsWatchlist = false);

/// <summary>The items shown (at most <see cref="NeedsAttention.Cap"/>) and how many there are in all.</summary>
public sealed record AttentionList(IReadOnlyList<AttentionItem> Shown, int Total)
{
    public static AttentionList Empty { get; } = new([], 0);

    public int More => Total - Shown.Count;
}

/// <summary>
/// UI-4: what needs a person right now, from two sources: the open alerts
/// (the Alerts page's order and words) and the devices the health banner
/// lists as down. Most serious first; a stopped Worker counts as critical, an
/// offline camera as high. At most four are shown.
/// <para>
/// UI-PLAN P4b (owner's rehearsal note): Live said "All clear" while the top-bar
/// pill said "1 camera not responding". The camera tiles (the state the pill uses,
/// <see cref="CameraTiles.StateOf(string, bool, CampusGuard.Core.Domain.Entities.DeviceHealth?, HealthBannerSnapshot, DateTime)"/>)
/// are a third source: a camera that is not responding (medium) or still waiting for
/// its first picture (low) gets a line too. How the state is worked out does not change.
/// </para>
/// </summary>
public static class NeedsAttention
{
    public const int Cap = 4;

    public const string AllClearTitle = "All clear.";

    /// <summary>WATCH-1: the word in front of an open watchlist alert.</summary>
    public const string WatchlistBadge = "Watchlist";
    public const string AllClearLine = "Nothing needs attention right now.";

    public const string NotAnsweringLine = "Pictures stopped coming. Check the camera's power and network cable.";
    public const string WaitingLine = "Waiting for the first picture. A new camera usually sends one within a minute.";

    /// <param name="alerts">The loaded alerts in scope; acknowledged ones are ignored.</param>
    /// <param name="devices">The banner's items this account may see (<c>VisibleTo(scope)</c>).</param>
    /// <param name="cameras">P4b: the account's camera tiles (<see cref="CameraTiles.Build"/>), the state the top-bar pill uses.</param>
    public static AttentionList Build(
        IEnumerable<AlertItem> alerts, IEnumerable<HealthBannerItem> devices, DateTime nowLocal,
        IEnumerable<CameraTile>? cameras = null)
    {
        var tiles = cameras?.ToList() ?? [];
        var down = devices.ToList();
        bool workerDown = down.Any(item => item.Kind == HealthEpisodeKind.WorkerStale);
        var offlineCameras = down
            .Where(item => item.Kind == HealthEpisodeKind.CameraOffline)
            .Select(item => item.Subject)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offlineNames = offlineCameras
            .Select(ActivityDevices.DisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = new List<AttentionItem>();

        foreach (var device in down)
        {
            string since = CameraTiles.SinceText(device.SinceUtc, nowLocal);

            if (device.Kind == HealthEpisodeKind.CameraOffline)
            {
                var tile = tiles.FirstOrDefault(t => string.Equals(t.Camera.Name, device.Subject, StringComparison.OrdinalIgnoreCase));
                items.Add(new AttentionItem(
                    AttentionKind.Camera, AlertSeverity.High, "Camera",
                    ActivityDevices.DisplayName(device.Subject) + " is offline",
                    $"No picture since {since}.",
                    null, tile?.Camera.Id, CameraTileState.Offline));
            }
            else
            {
                items.Add(new AttentionItem(
                    AttentionKind.Service, AlertSeverity.Critical, "Service",
                    device.Title,
                    $"Since {since}. Faces and plates are not being read.",
                    null));
            }
        }

        // P4b: the cameras the shared state calls not responding or waiting. An offline camera
        // is the banner's line above; a camera the banner lists is never listed twice.
        foreach (var tile in tiles)
        {
            if (offlineCameras.Contains(tile.Camera.Name))
                continue;

            if (tile.State == CameraTileState.NotResponding)
            {
                string? lastPicture = tile.Camera.Health?.LastFrameUtc is { } frame
                    ? CameraTiles.SinceText(frame, nowLocal)
                    : null;
                items.Add(new AttentionItem(
                    AttentionKind.Camera, AlertSeverity.Medium, "Camera",
                    tile.Camera.DisplayName + " is not answering" + (lastPicture != null ? " since " + lastPicture : ""),
                    NotAnsweringLine,
                    null, tile.Camera.Id, CameraTileState.NotResponding));
            }
            else if (tile.State == CameraTileState.Waiting)
            {
                items.Add(new AttentionItem(
                    AttentionKind.Camera, AlertSeverity.Low, "Camera",
                    tile.Camera.DisplayName + " has not sent a picture yet",
                    WaitingLine,
                    null, tile.Camera.Id, CameraTileState.Waiting));
            }
        }

        // The Worker also writes an alert for a device that is down. The device
        // line above already says it, so that alert is not listed a second time.
        foreach (var alert in AlertBoard.Order(alerts.Where(item => item.IsOpen)))
        {
            bool sameCamera = alert.Reading.Kind == AlertKind.CameraOffline &&
                              (offlineCameras.Contains(alert.Alert.AlertSource ?? "") ||
                               offlineCameras.Contains(alert.Reading.Where) ||
                               offlineNames.Contains(alert.Reading.Where));
            bool sameWorker = alert.Reading.Kind == AlertKind.WorkerStopped && workerDown;
            if (sameCamera || sameWorker)
                continue;

            bool watchlist = alert.Reading.IsWatchlist;
            items.Add(new AttentionItem(
                AttentionKind.Alert, alert.Reading.Severity,
                watchlist ? WatchlistBadge : AlertBoard.GroupLabel(alert.Reading.Group),
                alert.Reading.Title,
                alert.Reading.Where + " · " + AlertBoard.AgeLine(alert, nowLocal),
                alert.Alert.Id,
                IsWatchlist: watchlist));
        }

        // WATCH-1: an open watchlist alert is always the first line, before a
        // stopped Worker. Then a stable sort: inside one severity, devices stay
        // before alerts and alerts keep the Alerts page's order (the one waiting
        // longest first).
        var ordered = items
            .Select((item, index) => (item, index))
            .OrderBy(pair => pair.item.IsWatchlist ? 0 : 1)
            .ThenBy(pair => pair.item.Severity)
            .ThenBy(pair => pair.index)
            .Select(pair => pair.item)
            .ToList();

        return new AttentionList(ordered.Take(Cap).ToList(), ordered.Count);
    }
}
