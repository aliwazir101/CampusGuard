using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Dashboard;

// ---- To do -------------------------------------------------------------

public enum TodoKind
{
    DeviceDown,
    OpenAlerts,
    UnknownFaces,
    UnownedIncidents,
    NoCameraPhoto
}

/// <summary>One line of the Overview's "To do". The page adds the action (one link per kind).</summary>
public sealed record TodoItem(TodoKind Kind, string Title, string Line);

/// <summary>The real counts "To do" is built from. A null count was not read and makes no item.</summary>
public sealed record TodoCounts(
    IReadOnlyList<HealthBannerItem> DevicesDown,
    int? OpenAlerts,
    int UnknownToReview,
    int UnownedIncidents,
    int? PeopleWithoutCameraPhoto)
{
    public static TodoCounts None { get; } = new([], 0, 0, 0, 0);
}

/// <summary>
/// UI-4: the administrator's "To do", built only from counts the system has.
/// A count of zero makes no item; with every count at zero the list is empty
/// and the page says <see cref="EmptyLine"/>.
/// </summary>
public static class OverviewTodo
{
    public const string EmptyLine = "Nothing to fix today.";

    public static List<TodoItem> Build(TodoCounts counts, DateTime nowLocal)
    {
        var items = new List<TodoItem>();

        if (counts.DevicesDown.Count == 1)
        {
            var device = counts.DevicesDown[0];
            string since = CameraTiles.SinceText(device.SinceUtc, nowLocal);
            items.Add(device.Kind == HealthEpisodeKind.CameraOffline
                ? new TodoItem(TodoKind.DeviceDown,
                    ActivityDevices.DisplayName(device.Subject) + " is offline",
                    $"No picture since {since}. Check its power and cable.")
                : new TodoItem(TodoKind.DeviceDown,
                    device.Title,
                    $"Since {since}. Faces and plates are not being read."));
        }
        else if (counts.DevicesDown.Count > 1)
        {
            items.Add(new TodoItem(TodoKind.DeviceDown,
                $"{Number(counts.DevicesDown.Count)} devices are offline",
                string.Join(", ", counts.DevicesDown.Select(device =>
                    device.Kind == HealthEpisodeKind.CameraOffline ? ActivityDevices.DisplayName(device.Subject) : "Vision Worker"))));
        }

        if (counts.OpenAlerts is > 0 and int alerts)
            items.Add(new TodoItem(TodoKind.OpenAlerts,
                alerts == 1 ? "1 open alert" : $"{Number(alerts)} open alerts",
                "Check each one and acknowledge it."));

        if (counts.UnknownToReview > 0)
            items.Add(new TodoItem(TodoKind.UnknownFaces,
                counts.UnknownToReview == 1 ? "1 unknown face to review" : $"{Number(counts.UnknownToReview)} unknown faces to review",
                "Enrol, flag or dismiss each one."));

        if (counts.UnownedIncidents > 0)
            items.Add(new TodoItem(TodoKind.UnownedIncidents,
                counts.UnownedIncidents == 1 ? "1 open incident has no owner" : $"{Number(counts.UnownedIncidents)} open incidents have no owner",
                "Assign each one to a person."));

        if (counts.PeopleWithoutCameraPhoto is > 0 and int people)
            items.Add(new TodoItem(TodoKind.NoCameraPhoto,
                people == 1 ? "1 person has no camera photo yet" : $"{Number(people)} people have no camera photo yet",
                "Adding one makes recognition faster."));

        return items;
    }

    /// <summary>Incidents that are still open (not resolved, not closed) and assigned to nobody.</summary>
    public static int UnownedOpen(IEnumerable<IncidentDto> incidents) => incidents.Count(incident =>
        string.IsNullOrWhiteSpace(incident.AssignedTo) &&
        !string.Equals(incident.Status, IncidentWorkflow.Resolved, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(incident.Status, IncidentWorkflow.Closed, StringComparison.OrdinalIgnoreCase));

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}

// ---- system health -----------------------------------------------------

/// <summary>
/// What the health rows say about the services. A null member has no source:
/// its card, or its footer line, is left out.
/// </summary>
/// <param name="Worker">The Vision Worker's heartbeat; Unknown level when it never reported.</param>
/// <param name="Recognition">The recognition gallery's state; null when the Worker never published it.</param>
/// <param name="Delivery">Alert email delivery; null when no delivery was ever recorded.</param>
public sealed record ServiceHealthDto(
    bool DatabaseAvailable,
    HealthVerdict? Worker,
    HealthVerdict? Recognition,
    NotificationHealthSummary? Delivery)
{
    public static ServiceHealthDto DatabaseDown { get; } = new(false, null, null, null);
}

/// <summary>UI-4: the service health the Overview cards and the Live footer show. Not scoped: it names no camera and no person.</summary>
public record GetServiceHealthQuery : IRequest<ServiceHealthDto>;

public class GetServiceHealthQueryHandler : IRequestHandler<GetServiceHealthQuery, ServiceHealthDto>
{
    private readonly IFaceDatabase _database;

    public GetServiceHealthQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<ServiceHealthDto> Handle(GetServiceHealthQuery request, CancellationToken cancellationToken)
    {
        if (!_database.IsAvailable)
            return Task.FromResult(ServiceHealthDto.DatabaseDown);

        DateTime nowUtc = DateTime.UtcNow;
        var latest = _database.GetDeviceHealths()
            .GroupBy(row => row.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(row => row.LastSeenUtc).First(),
                StringComparer.OrdinalIgnoreCase);

        var gallery = latest.GetValueOrDefault(SystemHealthDeviceIds.RecognitionGallery);
        var delivery = SystemHealthPolicy.SummarizeNotifications(_database.GetRecentNotifications(500), nowUtc);

        return Task.FromResult(new ServiceHealthDto(
            true,
            SystemHealthPolicy.EvaluateService(latest.GetValueOrDefault(SystemHealthDeviceIds.VisionWorker), nowUtc),
            gallery == null ? null : SystemHealthPolicy.EvaluateRecognition(gallery, nowUtc),
            delivery.Total == 0 ? null : delivery));
    }
}

/// <summary>One card of the Overview's "System health".</summary>
public sealed record HealthCard(string Key, string Heading, string Value, string Line, HealthLevel Level);

/// <summary>
/// UI-4 (owner's answer d): up to four cards (cameras, recognition, database,
/// alert delivery), each from a source the system has. A card whose source is
/// missing is left out, never faked.
/// </summary>
public static class HealthCards
{
    public const string CamerasKey = "cameras";
    public const string RecognitionKey = "recognition";
    public const string DatabaseKey = "database";
    public const string DeliveryKey = "delivery";

    /// <param name="cameras">The tiles of the enabled cameras; null when the camera list could not be read.</param>
    /// <param name="turnedOff">Registered cameras that are disabled.</param>
    public static List<HealthCard> Build(
        ServiceHealthDto health, IReadOnlyList<CameraTile>? cameras, int turnedOff, DateTime nowLocal)
    {
        var cards = new List<HealthCard>();

        if (health.DatabaseAvailable && cameras != null && cameras.Count + turnedOff > 0)
            cards.Add(Cameras(cameras, turnedOff, nowLocal));

        if (health.DatabaseAvailable && health.Worker != null)
            cards.Add(Recognition(health.Worker, health.Recognition));

        cards.Add(health.DatabaseAvailable
            ? new HealthCard(DatabaseKey, "Database", "Available", "Records are being saved.", HealthLevel.Healthy)
            : new HealthCard(DatabaseKey, "Database", "Unavailable", "Nothing can be read or saved. Check the database connection.", HealthLevel.Critical));

        if (health.DatabaseAvailable && health.Delivery != null)
            cards.Add(Delivery(health.Delivery));

        return cards;
    }

    private static HealthCard Cameras(IReadOnlyList<CameraTile> cameras, int turnedOff, DateTime nowLocal)
    {
        int online = cameras.Count(tile => tile.State == CameraTileState.Online);
        string value = cameras.Count == 0 ? "None turned on" : $"{online} of {cameras.Count} online";

        var parts = new List<string>();
        foreach (var tile in cameras.Where(tile => tile.State == CameraTileState.Offline))
            parts.Add($"{tile.Camera.DisplayName} offline" +
                      (tile.SinceUtc is { } since ? " since " + CameraTiles.SinceText(since, nowLocal) : ""));
        foreach (var tile in cameras.Where(tile => tile.State == CameraTileState.NotResponding))
            parts.Add($"{tile.Camera.DisplayName} not responding");

        int unknown = cameras.Count(tile => tile.State == CameraTileState.Unknown);
        if (unknown > 0)
            parts.Add(unknown == 1 ? "1 with no status yet" : $"{unknown} with no status yet");
        if (parts.Count == 0 && cameras.Count > 0)
            parts.Add("All cameras are sending pictures");
        if (turnedOff > 0)
            parts.Add($"{turnedOff} turned off");

        var level = cameras.Any(tile => tile.State == CameraTileState.Offline) ? HealthLevel.Critical
            : cameras.Count == 0 || online < cameras.Count ? HealthLevel.Warning
            : HealthLevel.Healthy;

        return new HealthCard(CamerasKey, "Cameras", value, string.Join(" · ", parts), level);
    }

    private static HealthCard Recognition(HealthVerdict worker, HealthVerdict? recognition)
    {
        const string heading = "Recognition";

        switch (worker.Level)
        {
            case HealthLevel.Critical:
                return new(RecognitionKey, heading, "Not running",
                    "The Vision Worker stopped reporting. Faces and plates are not being read.", HealthLevel.Critical);
            case HealthLevel.Warning:
                return new(RecognitionKey, heading, "Slow to report",
                    "The Vision Worker's last report is late.", HealthLevel.Warning);
            case HealthLevel.Unknown:
                return new(RecognitionKey, heading, "No report yet",
                    "The Vision Worker has not reported to this database.", HealthLevel.Unknown);
        }

        // The Worker reports, but recognition has not said whether it is ready. The top bar's
        // status says "Recognition unavailable" for this; the card must not say "OK" beside it.
        if (recognition == null)
            return new(RecognitionKey, heading, "State not known",
                "The Vision Worker is reporting, but recognition has not reported its state. Open System health.",
                HealthLevel.Warning);

        return recognition.Label switch
        {
            "Ready" => new(RecognitionKey, heading, "Running", "Faces and plates are being read.", HealthLevel.Healthy),
            "Healthy empty" => new(RecognitionKey, heading, "Running",
                "Nobody is enrolled yet, so nobody can be recognised.", HealthLevel.Warning),
            "Disabled" => new(RecognitionKey, heading, "Running",
                "Face recognition is turned off in the Worker's settings.", HealthLevel.Warning),
            "Incomplete / review" => new(RecognitionKey, heading, "Running",
                "Some enrolled photos could not be loaded. Open System health.", HealthLevel.Warning),
            "Restart required" => new(RecognitionKey, heading, "Needs a restart",
                "Recognition is waiting for the Vision Worker to be restarted.", HealthLevel.Critical),
            _ => new(RecognitionKey, heading, "Running",
                "Recognition is not ready. Open System health.",
                recognition.Level == HealthLevel.Healthy ? HealthLevel.Warning : recognition.Level)
        };
    }

    private static HealthCard Delivery(NotificationHealthSummary summary)
    {
        const string heading = "Alert delivery";
        var verdict = SystemHealthPolicy.EvaluateNotifications(summary);

        return verdict.Level switch
        {
            HealthLevel.Critical => new(DeliveryKey, heading, "Failing",
                $"{Messages(summary.Failed)} could not be sent, {summary.Pending} waiting.", HealthLevel.Critical),
            HealthLevel.Warning => new(DeliveryKey, heading, "Waiting",
                $"{Messages(summary.Pending)} waiting to be sent.", HealthLevel.Warning),
            _ => new(DeliveryKey, heading, "Working",
                $"{Messages(summary.Sent)} sent, none failed.", HealthLevel.Healthy)
        };
    }

    private static string Messages(int count) => count == 1 ? "1 message" : $"{count} messages";
}

// ---- people without a camera photo -------------------------------------

/// <summary>
/// UI-4 (owner's answer e): how many active people have no face template
/// that came from a camera. Read from <c>FaceTemplateSources</c>, one read per
/// person (there is no bulk method), so a page asks on open and on Refresh
/// only, never on a timer. A template added before that table existed has no
/// row: its origin is not recorded, and it does not count as a camera photo.
/// </summary>
public record GetPeopleWithoutCameraPhotoQuery(UserScope? Scope = null) : IRequest<int>;

public class GetPeopleWithoutCameraPhotoQueryHandler : IRequestHandler<GetPeopleWithoutCameraPhotoQuery, int>
{
    private readonly IFaceDatabase _database;

    public GetPeopleWithoutCameraPhotoQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(GetPeopleWithoutCameraPhotoQuery request, CancellationToken cancellationToken)
    {
        var scope = request.Scope is { IsUnscoped: false } ? request.Scope : null;

        int count = _database.GetPersons()
            .Where(person => string.Equals(person.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .Where(person => scope == null || scope.AllowsPerson(person.Id))
            .Count(person => !_database.GetFaceTemplateSources(person.Id).Any(source =>
                string.Equals(source.Origin, FaceTemplateOrigins.Camera, StringComparison.OrdinalIgnoreCase)));

        return Task.FromResult(count);
    }
}
