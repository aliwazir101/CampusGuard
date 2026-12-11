using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Cameras.Queries;

/// <summary>The incident a deep link names, as the Investigation drawer shows it.</summary>
public sealed record CameraIncidentDto(int Id, string Number, string Title, string Status);

/// <summary>One alert that concerns the camera.</summary>
public sealed record CameraAlertDto(int Id, DateTime TimestampLocal, string Level, string Source, string Message, bool Acknowledged);

/// <summary>
/// What the Investigation drawer of /cameras shows for one camera.
/// </summary>
/// <param name="CameraFound">False when no camera has the Id (removed since the page loaded).</param>
/// <param name="Incident">The incident the link named; null when none was named or it no longer exists.</param>
/// <param name="IncidentMissing">True when a link named an incident that no longer exists.</param>
/// <param name="Sightings">The newest sightings and plate reads of the camera, newest first.</param>
/// <param name="Alerts">The newest alerts that concern the camera, newest first.</param>
public sealed record CameraInvestigationDto(
    bool CameraFound,
    CameraIncidentDto? Incident,
    bool IncidentMissing,
    IReadOnlyList<ActivityRecordDto> Sightings,
    IReadOnlyList<CameraAlertDto> Alerts)
{
    public static CameraInvestigationDto NotFound { get; } = new(false, null, false, [], []);
}

/// <summary>
/// UI P1: the Investigation drawer of one camera, read once when the drawer
/// opens. Sightings come from the recent access logs and plate reads of the
/// camera (newest six together); a sighting whose access authority was revoked
/// afterwards carries <see cref="ActivityRecordDto.AuthorityRevoked"/>, so it
/// is never shown as allowed. Alerts are matched as the old page matched them:
/// by a shown sighting, or by the camera's stored or display name in the
/// alert's source or message; a plate alert also by its plate read.
/// The page is Admin only, so the query is not scoped.
/// </summary>
public record GetCameraInvestigationQuery(int CameraId, int? IncidentId = null) : IRequest<CameraInvestigationDto>;

public class GetCameraInvestigationQueryHandler : IRequestHandler<GetCameraInvestigationQuery, CameraInvestigationDto>
{
    /// <summary>How many sightings and alerts the drawer lists.</summary>
    public const int Shown = 6;

    private const int RecentLogs = 1000;
    private const int RecentPlates = 1000;
    private const int RecentAlerts = 500;

    private readonly IFaceDatabase _database;

    public GetCameraInvestigationQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<CameraInvestigationDto> Handle(GetCameraInvestigationQuery request, CancellationToken cancellationToken)
    {
        var cameras = _database.GetCameras().ToList();
        var camera = cameras.FirstOrDefault(item => item.Id == request.CameraId);
        if (camera == null)
        {
            return Task.FromResult(CameraInvestigationDto.NotFound);
        }

        CameraIncidentDto? incident = null;
        bool incidentMissing = false;
        if (request.IncidentId is int incidentId)
        {
            var found = _database.GetIncidentById(incidentId);
            if (found == null) incidentMissing = true;
            else incident = new CameraIncidentDto(found.Id, found.IncidentNumber, found.Title, found.Status);
        }

        var logs = _database.GetRecentAccessLogs(RecentLogs)
            .Where(log => SameCamera(log.CameraId, camera.Name))
            .OrderByDescending(log => log.TimestampUtc)
            .ThenByDescending(log => log.Id)
            .Take(Shown)
            .ToList();

        var plates = _database.GetRecentPlateEvents(RecentPlates)
            .Where(plate => SameCamera(plate.CameraId, camera.Name))
            .OrderByDescending(plate => plate.TimestampUtc)
            .ThenByDescending(plate => plate.Id)
            .Take(Shown)
            .ToList();

        var authority = new AccessAuthorityProjection(_database);
        authority.Load(logs);

        var persons = new Dictionary<int, Person?>();
        Person? PersonOf(AccessLog log)
        {
            if (log.PersonId is not int id) return null;
            if (!persons.TryGetValue(id, out var person))
                persons[id] = person = _database.GetPersonById(id);
            return person;
        }

        var sightings = logs
            .Select(log => ActivityRecordMapper.From(log, PersonOf(log), authority.IsRevoked(log), cameras))
            .Concat(plates.Select(plate => ActivityRecordMapper.From(plate, cameras)))
            .OrderByDescending(record => record.TimestampLocal)
            .ThenByDescending(record => record.RowId)
            .Take(Shown)
            .ToList();

        var logIds = logs.Select(log => log.Id).ToHashSet();
        var plateIds = plates.Select(plate => plate.Id).ToHashSet();
        string displayName = ActivityDevices.DisplayName(camera.Name);

        bool Mentions(string? text) =>
            !string.IsNullOrEmpty(text) &&
            (text.Contains(camera.Name, StringComparison.OrdinalIgnoreCase) ||
             (displayName.Length > 0 && text.Contains(displayName, StringComparison.OrdinalIgnoreCase)));

        var alerts = _database.GetRecentAlerts(RecentAlerts)
            .Where(alert =>
                (alert.AccessLogId is int logId && logIds.Contains(logId)) ||
                (alert.PlateEventId is int plateId && plateIds.Contains(plateId)) ||
                Mentions(alert.AlertSource) ||
                Mentions(alert.Message))
            .OrderByDescending(alert => alert.TimestampUtc)
            .ThenByDescending(alert => alert.Id)
            .Take(Shown)
            .Select(alert => new CameraAlertDto(
                alert.Id,
                alert.TimestampUtc.ToLocalTime(),
                alert.AlertLevel,
                alert.AlertSource,
                alert.Message,
                alert.IsAcknowledged))
            .ToList();

        return Task.FromResult(new CameraInvestigationDto(true, incident, incidentMissing, sightings, alerts));
    }

    private static bool SameCamera(string? stored, string name) =>
        string.Equals(stored, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// UI P1: the newest health row of one camera, for the closed "Details" part
/// of the camera panel. Null when the Worker never reported the camera.
/// </summary>
public record GetCameraHealthQuery(string CameraName) : IRequest<DeviceHealth?>;

public class GetCameraHealthQueryHandler : IRequestHandler<GetCameraHealthQuery, DeviceHealth?>
{
    private readonly IFaceDatabase _database;

    public GetCameraHealthQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<DeviceHealth?> Handle(GetCameraHealthQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(_database.GetDeviceHealths()
            .Where(row => string.Equals(row.DeviceId, request.CameraName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(row => row.LastSeenUtc)
            .FirstOrDefault());
}
