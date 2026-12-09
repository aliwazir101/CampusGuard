using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.SystemHealth;

namespace CampusGuard.Core.Application.Dashboard;

public enum AttentionKind
{
    /// <summary>The Vision Worker is down: nothing is being recognised.</summary>
    Service,

    /// <summary>A camera the health banner lists as offline.</summary>
    Camera,

    /// <summary>An open alert.</summary>
    Alert
}

/// <summary>One line of "Needs attention".</summary>
/// <param name="Severity">Where it sorts: most serious first.</param>
/// <param name="Badge">The short word in front ("Camera", "Service", or the alert's kind).</param>
/// <param name="AlertId">The alert's id; null for a device.</param>
public sealed record AttentionItem(
    AttentionKind Kind,
    AlertSeverity Severity,
    string Badge,
    string Title,
    string Line,
    int? AlertId);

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
/// </summary>
public static class NeedsAttention
{
    public const int Cap = 4;

    public const string AllClearTitle = "All clear.";
    public const string AllClearLine = "Nothing needs attention right now.";

    /// <param name="alerts">The loaded alerts in scope; acknowledged ones are ignored.</param>
    /// <param name="devices">The banner's items this account may see (<c>VisibleTo(scope)</c>).</param>
    public static AttentionList Build(
        IEnumerable<AlertItem> alerts, IEnumerable<HealthBannerItem> devices, DateTime nowLocal)
    {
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
                items.Add(new AttentionItem(
                    AttentionKind.Camera, AlertSeverity.High, "Camera",
                    ActivityDevices.DisplayName(device.Subject) + " is offline",
                    $"No picture since {since}.",
                    null));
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

            items.Add(new AttentionItem(
                AttentionKind.Alert, alert.Reading.Severity,
                AlertBoard.GroupLabel(alert.Reading.Group),
                alert.Reading.Title,
                alert.Reading.Where + " · " + AlertBoard.AgeLine(alert, nowLocal),
                alert.Alert.Id));
        }

        // A stable sort: inside one severity, devices stay before alerts and
        // alerts keep the Alerts page's order (the one waiting longest first).
        var ordered = items
            .Select((item, index) => (item, index))
            .OrderBy(pair => pair.item.Severity)
            .ThenBy(pair => pair.index)
            .Select(pair => pair.item)
            .ToList();

        return new AttentionList(ordered.Take(Cap).ToList(), ordered.Count);
    }
}
