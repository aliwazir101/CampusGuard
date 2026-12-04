using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Vehicles;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Incidents;

public static class IncidentLinkTypes
{
    public const string Alert = "Alert";
    public const string AccessLog = "AccessLog";
    public const string PlateEvent = "PlateEvent";
    public const string UnknownPerson = "UnknownPerson";
    public const string Person = "Person";
    public const string Visitor = "Visitor";
    public const string VehiclePlate = "VehiclePlate";
    public const string Camera = "Camera";

    public static readonly string[] All =
        { Alert, AccessLog, PlateEvent, UnknownPerson, Person, Visitor, VehiclePlate, Camera };

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        All.Any(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Canonical(string value) =>
        All.First(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase));
}

public record IncidentDto(
    int Id,
    string IncidentNumber,
    string Title,
    string Description,
    string Category,
    string Severity,
    string Status,
    string AssignedTo,
    string CreatedBy,
    DateTime CreatedUtc,
    DateTime CreatedLocal,
    DateTime UpdatedUtc,
    DateTime UpdatedLocal,
    DateTime? ResolvedUtc,
    DateTime? ResolvedLocal,
    string ResolutionSummary,
    int LinkCount,
    int NoteCount);

public record IncidentLinkDto(
    int Id,
    int IncidentId,
    string LinkType,
    int ReferenceId,
    string ReferenceKey,
    string DisplayLabel,
    DateTime CreatedLocal);

public record IncidentNoteDto(
    int Id,
    int IncidentId,
    string NoteType,
    string Text,
    string CreatedBy,
    DateTime CreatedLocal);

public record IncidentDetailsDto(
    IncidentDto Incident,
    List<IncidentLinkDto> Links,
    List<IncidentNoteDto> Notes,
    List<IncidentEvidenceDto> Evidence);

public record AlertIncidentContextDto(
    int AlertId,
    DateTime TimestampLocal,
    string AlertSource,
    string Message,
    string AlertLevel,
    int? AccessLogId,
    int? ExistingIncidentId,
    string? ExistingIncidentNumber);

/// <summary>
/// SEC-1 3b (D13): with a scope, incidents the account created or with a
/// linked record in its scope.
/// </summary>
public record GetIncidentsQuery(int Limit = 500, UserScope? Scope = null) : IRequest<List<IncidentDto>>;

public class GetIncidentsQueryHandler : IRequestHandler<GetIncidentsQuery, List<IncidentDto>>
{
    private readonly IFaceDatabase _database;

    public GetIncidentsQueryHandler(IFaceDatabase database) => _database = database;

    public Task<List<IncidentDto>> Handle(GetIncidentsQuery request, CancellationToken cancellationToken)
    {
        int limit = Math.Clamp(request.Limit, 1, 1000);
        var list = _database.GetIncidents(limit)
            .Where(i => ScopeRules.IsUnscoped(request.Scope) || ScopeRules.AllowsIncident(request.Scope!, _database, i))
            .Select(i => Map(i,
                _database.GetIncidentLinks(i.Id).Count(),
                _database.GetIncidentNotes(i.Id).Count()))
            .OrderByDescending(i => i.UpdatedUtc)
            .ThenByDescending(i => i.Id)
            .ToList();

        return Task.FromResult(list);
    }

    internal static IncidentDto Map(Incident i, int linkCount, int noteCount) => new(
        i.Id,
        i.IncidentNumber,
        i.Title,
        i.Description,
        i.Category,
        i.Severity,
        i.Status,
        i.AssignedTo,
        i.CreatedBy,
        i.CreatedUtc,
        i.CreatedUtc.ToLocalTime(),
        i.UpdatedUtc,
        i.UpdatedUtc.ToLocalTime(),
        i.ResolvedUtc,
        i.ResolvedUtc?.ToLocalTime(),
        i.ResolutionSummary,
        linkCount,
        noteCount);
}

public record GetIncidentDetailsQuery(int Id, UserScope? Scope = null) : IRequest<IncidentDetailsDto?>;

public class GetIncidentDetailsQueryHandler
    : IRequestHandler<GetIncidentDetailsQuery, IncidentDetailsDto?>
{
    private readonly IFaceDatabase _database;
    private readonly IIncidentEvidenceFileStore? _evidenceFiles;

    public GetIncidentDetailsQueryHandler(
        IFaceDatabase database,
        IIncidentEvidenceFileStore? evidenceFiles = null)
    {
        _database = database;
        _evidenceFiles = evidenceFiles;
    }

    public Task<IncidentDetailsDto?> Handle(GetIncidentDetailsQuery request, CancellationToken cancellationToken)
    {
        if (request.Id <= 0) return Task.FromResult<IncidentDetailsDto?>(null);

        var incident = _database.GetIncidentById(request.Id);
        if (incident == null) return Task.FromResult<IncidentDetailsDto?>(null);
        if (!ScopeRules.IsUnscoped(request.Scope) && !ScopeRules.AllowsIncident(request.Scope!, _database, incident))
            return Task.FromResult<IncidentDetailsDto?>(null);

        var links = _database.GetIncidentLinks(incident.Id)
            .Select(l => new IncidentLinkDto(
                l.Id, l.IncidentId, l.LinkType, l.ReferenceId,
                l.ReferenceKey, l.DisplayLabel, l.CreatedUtc.ToLocalTime()))
            .OrderBy(l => l.Id)
            .ToList();

        var notes = _database.GetIncidentNotes(incident.Id)
            .Select(n => new IncidentNoteDto(
                n.Id, n.IncidentId, n.NoteType, n.Text,
                n.CreatedBy, n.CreatedUtc.ToLocalTime()))
            .OrderByDescending(n => n.Id)
            .ToList();

        var evidence = _database.GetIncidentEvidence(incident.Id)
            .Select(e =>
            {
                var inspection = _evidenceFiles?.Inspect(
                    e.StorageArea, e.FileName, includeHash: !string.IsNullOrWhiteSpace(e.Sha256));
                bool exists = inspection?.Exists ?? false;
                string currentHash = inspection?.Sha256 ?? "";
                string integrity = !exists
                    ? (e.Status == IncidentEvidenceStatuses.Pending ? "Pending file" : "Missing")
                    : string.IsNullOrWhiteSpace(e.Sha256)
                        ? "Awaiting baseline"
                        : string.Equals(e.Sha256, currentHash, StringComparison.OrdinalIgnoreCase)
                            ? "Verified"
                            : "Changed";
                return new IncidentEvidenceDto(
                    e.Id, e.IncidentId, e.EvidenceType, e.StorageArea, e.FileName,
                    e.SourceType, e.SourceId, e.DisplayName, e.Status, e.Sha256,
                    e.FileSizeBytes, e.HoldReason, e.HeldBy, e.HeldUtc.ToLocalTime(),
                    e.ReleasedBy, e.ReleasedUtc?.ToLocalTime(), e.ReleaseReason,
                    exists, integrity, currentHash);
            })
            .OrderByDescending(e => IncidentEvidenceStatuses.IsActive(e.Status))
            .ThenByDescending(e => e.Id)
            .ToList();

        return Task.FromResult<IncidentDetailsDto?>(new IncidentDetailsDto(
            GetIncidentsQueryHandler.Map(incident, links.Count, notes.Count),
            links,
            notes,
            evidence));
    }
}

public record GetAlertIncidentContextQuery(int AlertId, UserScope? Scope = null) : IRequest<AlertIncidentContextDto?>;

public class GetAlertIncidentContextQueryHandler
    : IRequestHandler<GetAlertIncidentContextQuery, AlertIncidentContextDto?>
{
    private readonly IFaceDatabase _database;

    public GetAlertIncidentContextQueryHandler(IFaceDatabase database) => _database = database;

    public Task<AlertIncidentContextDto?> Handle(
        GetAlertIncidentContextQuery request,
        CancellationToken cancellationToken)
    {
        if (request.AlertId <= 0) return Task.FromResult<AlertIncidentContextDto?>(null);

        var alert = _database.GetAlertById(request.AlertId);
        if (alert == null) return Task.FromResult<AlertIncidentContextDto?>(null);
        if (!ScopeRules.IsUnscoped(request.Scope) && !ScopeRules.AllowsAlert(request.Scope!, _database, alert))
            return Task.FromResult<AlertIncidentContextDto?>(null);

        var existing = _database.GetIncidentByLink(IncidentLinkTypes.Alert, alert.Id, "");

        return Task.FromResult<AlertIncidentContextDto?>(new AlertIncidentContextDto(
            alert.Id,
            alert.TimestampUtc.ToLocalTime(),
            alert.AlertSource,
            alert.Message,
            alert.AlertLevel,
            alert.AccessLogId,
            existing?.Id,
            existing?.IncidentNumber));
    }
}

[RequiresRole(AccessControl.Operator)]
public record CreateIncidentCommand(
    string Title,
    string Description,
    string Category,
    string Severity,
    string AssignedTo,
    string CreatedBy,
    string ActorRole,
    int? AlertId = null,
    int? AccessLogId = null,
    int? PersonId = null,
    int? UnknownPersonId = null,
    string? VehiclePlate = null,
    string? CameraId = null,
    int? AssignedUserId = null) : IRequest<int>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        (AlertId is not int alert || scope.Alert(alert)) &&
        (AccessLogId is not int log || scope.AccessLog(log)) &&
        (PersonId is not int person || scope.PersonOfEvent(person, AccessLogId, AlertId)) &&
        (UnknownPersonId is not int unknown || scope.Unknown(unknown)) &&
        (string.IsNullOrWhiteSpace(CameraId) || scope.Camera(CameraId));
}

public class CreateIncidentCommandHandler : IRequestHandler<CreateIncidentCommand, int>
{
    private readonly IFaceDatabase _database;

    public CreateIncidentCommandHandler(IFaceDatabase database) => _database = database;

    public Task<int> Handle(CreateIncidentCommand request, CancellationToken cancellationToken)
    {
        EnsureCanManage(request.ActorRole);

        string assignedTo = ResolveAssignee(
            _database, request.AssignedUserId, request.AssignedTo);

        string status = string.IsNullOrWhiteSpace(assignedTo)
            ? IncidentWorkflow.New
            : IncidentWorkflow.Assigned;

        string? error = IncidentWorkflow.Validate(
            request.Title, request.Category, request.Severity, status);
        if (error != null) throw new ArgumentException(error);

        if (request.AlertId.HasValue)
        {
            var alert = _database.GetAlertById(request.AlertId.Value)
                ?? throw new ArgumentException("The source alert no longer exists.");

            var duplicate = _database.GetIncidentByLink(
                IncidentLinkTypes.Alert, alert.Id, "");
            if (duplicate != null)
            {
                // Re-association reconciles existing groups without recreating a case
                // or reactivating released evidence. The database operation is atomic.
                _database.SaveIncidentLink(new IncidentLink { IncidentId = duplicate.Id,
                    LinkType = IncidentLinkTypes.Alert, ReferenceId = alert.Id, CreatedUtc = DateTime.UtcNow });
                _database.SaveAuditEntry(new AuditEntry
                {
                    Username = NormalActor(request.CreatedBy),
                    Action = CampusGuard.Core.Application.Audit.AuditActions.IncidentLinked,
                    Target = string.IsNullOrWhiteSpace(duplicate.IncidentNumber) ? $"incident #{duplicate.Id}" : duplicate.IncidentNumber,
                    Details = $"type={IncidentLinkTypes.Alert}; reference=alert #{alert.Id}; reassociated existing incident"
                });
                return Task.FromResult(duplicate.Id);
            }
        }

        var now = DateTime.UtcNow;
        var incident = new Incident
        {
            IncidentNumber = IncidentWorkflow.BuildIncidentNumber(now, Guid.NewGuid()),
            Title = request.Title.Trim(),
            Description = (request.Description ?? "").Trim(),
            Category = IncidentWorkflow.CanonicalCategory(request.Category)!,
            Severity = IncidentWorkflow.CanonicalSeverity(request.Severity)!,
            Status = status,
            AssignedTo = assignedTo,
            CreatedBy = NormalActor(request.CreatedBy),
            CreatedUtc = now,
            UpdatedUtc = now,
            ResolutionSummary = ""
        };

        int id = _database.SaveIncident(incident);
        if (id <= 0)
            throw new InvalidOperationException("The database is unavailable - the incident was NOT created.");
        incident.Id = id;

        try
        {
            AddInitialLinks(incident, request);
            _database.SaveIncidentNote(new IncidentNote
            {
                IncidentId = id,
                NoteType = "System",
                Text = status == IncidentWorkflow.Assigned
                    ? $"Incident created and assigned to {incident.AssignedTo}."
                    : "Incident created.",
                CreatedBy = incident.CreatedBy,
                CreatedUtc = now
            });
        }
        catch
        {
            _database.DeleteIncident(id);
            throw;
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = incident.CreatedBy,
            Action = "IncidentCreated",
            Target = incident.IncidentNumber,
            Details = $"severity={incident.Severity}, category={incident.Category}, status={incident.Status}, assignedTo={incident.AssignedTo}"
        });

        return Task.FromResult(id);
    }

    private void AddInitialLinks(Incident incident, CreateIncidentCommand request)
    {
        if (request.AlertId.HasValue)
        {
            var alert = _database.GetAlertById(request.AlertId.Value)!;
            SaveLink(incident.Id, IncidentLinkTypes.Alert, alert.Id, "",
                $"Alert #{alert.Id}: {alert.AlertSource}");

            if (alert.AccessLogId.HasValue && !request.AccessLogId.HasValue)
                SaveLink(incident.Id, IncidentLinkTypes.AccessLog,
                    alert.AccessLogId.Value, "", $"Access event #{alert.AccessLogId.Value}");
        }

        if (request.AccessLogId.HasValue)
            SaveLink(incident.Id, IncidentLinkTypes.AccessLog,
                request.AccessLogId.Value, "", $"Access event #{request.AccessLogId.Value}");

        if (request.PersonId.HasValue)
        {
            var person = _database.GetPersonById(request.PersonId.Value);
            SaveLink(incident.Id, IncidentLinkTypes.Person, request.PersonId.Value, "",
                person == null ? $"Person #{request.PersonId.Value}" : person.Name);
        }

        if (request.UnknownPersonId.HasValue)
            SaveLink(incident.Id, IncidentLinkTypes.UnknownPerson,
                request.UnknownPersonId.Value, "", $"Unknown sighting #{request.UnknownPersonId.Value}");

        if (!string.IsNullOrWhiteSpace(request.VehiclePlate))
        {
            string plateKey = PlateWatchRules.Normalize(request.VehiclePlate);
            var watch = _database.GetPlateWatchEntries()
                .FirstOrDefault(x => x.PlateKey == plateKey);
            var recent = _database.GetRecentPlateEvents(500)
                .FirstOrDefault(x => PlateWatchRules.Normalize(x.PlateText) == plateKey);

            if (watch == null && recent == null)
                throw new ArgumentException(
                    "Select a vehicle plate already present in the watchlist or recent ANPR detections.");

            string displayPlate = watch?.Plate ?? recent!.PlateText;
            SaveLink(incident.Id, IncidentLinkTypes.VehiclePlate, watch?.Id ?? 0,
                plateKey, displayPlate);
        }

        if (!string.IsNullOrWhiteSpace(request.CameraId))
        {
            string requestedCamera = request.CameraId.Trim();
            var camera = _database.GetCameras().FirstOrDefault(c =>
                string.Equals(c.Name, requestedCamera, StringComparison.OrdinalIgnoreCase));

            if (camera == null)
                throw new ArgumentException(
                    "Select a camera from the configured Cameras list.");

            SaveLink(incident.Id, IncidentLinkTypes.Camera, camera.Id,
                camera.Id.ToString(), camera.Name);
        }
    }

    private void SaveLink(int incidentId, string type, int referenceId, string key, string label)
    {
        // Group association already creates the representative (and other member) links.
        if (_database.GetIncidentLinks(incidentId).Any(l => l.LinkType == type && l.ReferenceId == referenceId && l.ReferenceKey == key)) return;
        if (_database.SaveIncidentLink(new IncidentLink
            {
                IncidentId = incidentId,
                LinkType = type,
                ReferenceId = referenceId,
                ReferenceKey = key,
                DisplayLabel = label,
                CreatedUtc = DateTime.UtcNow
            }) <= 0)
        {
            throw new InvalidOperationException("A related incident record could not be saved.");
        }
    }

    internal static string ResolveAssignee(
        IFaceDatabase database,
        int? assignedUserId,
        string? assignedTo)
    {
        if (!assignedUserId.HasValue && string.IsNullOrWhiteSpace(assignedTo))
            return "";

        var users = database.GetUsers().Where(u =>
            u.IsActive &&
            (AccessControl.IsAdmin(u.Role) ||
             string.Equals(u.Role, "Operator", StringComparison.OrdinalIgnoreCase)));

        User? selected = assignedUserId.HasValue
            ? users.FirstOrDefault(u => u.Id == assignedUserId.Value)
            : users.FirstOrDefault(u =>
                string.Equals(u.Username, assignedTo?.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(u.DisplayName, assignedTo?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (selected == null)
            throw new ArgumentException(
                "Select an active Admin or Operator from the assignment list.");

        return selected.Username;
    }

    internal static void EnsureCanManage(string? role)
    {
        if (!AccessControl.CanManage(role))
            throw new UnauthorizedAccessException("Your role has read-only incident access.");
    }

    internal static string NormalActor(string? username) =>
        string.IsNullOrWhiteSpace(username) ? "system" : username.Trim();
}

[RequiresRole(AccessControl.Operator)]
public record UpdateIncidentCommand(
    int Id,
    string Title,
    string Description,
    string Category,
    string Severity,
    string Status,
    string AssignedTo,
    string ResolutionSummary,
    string PerformedBy,
    string ActorRole,
    int? AssignedUserId = null,
    int? CameraId = null,
    bool UpdateCameraReference = false) : IRequest<bool>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Incident(Id) &&
        (!UpdateCameraReference || CameraId is not int camera || scope.CameraById(camera));
}

public class UpdateIncidentCommandHandler : IRequestHandler<UpdateIncidentCommand, bool>
{
    private readonly IFaceDatabase _database;

    public UpdateIncidentCommandHandler(IFaceDatabase database) => _database = database;

    public Task<bool> Handle(UpdateIncidentCommand request, CancellationToken cancellationToken)
    {
        CreateIncidentCommandHandler.EnsureCanManage(request.ActorRole);

        var incident = _database.GetIncidentById(request.Id)
            ?? throw new ArgumentException("Incident not found.");

        string status = IncidentWorkflow.CanonicalStatus(request.Status)
            ?? throw new ArgumentException("Invalid incident status.");
        string? error = IncidentWorkflow.Validate(
            request.Title, request.Category, request.Severity, status);
        if (error != null) throw new ArgumentException(error);

        if (!IncidentWorkflow.CanTransition(incident.Status, status))
            throw new ArgumentException(
                $"Incident cannot move from '{incident.Status}' to '{status}'.");

        bool closingOrReopening =
            status == IncidentWorkflow.Closed || incident.Status == IncidentWorkflow.Closed;
        if (closingOrReopening && !AccessControl.IsAdmin(request.ActorRole))
            throw new UnauthorizedAccessException("Only an administrator can close or reopen a closed incident.");

        if (status is IncidentWorkflow.Resolved or IncidentWorkflow.Closed &&
            string.IsNullOrWhiteSpace(request.ResolutionSummary))
        {
            throw new ArgumentException("A resolution summary is required before resolving or closing an incident.");
        }

        IncidentLink? replacementCameraLink = null;
        var existingCameraLink = request.UpdateCameraReference
            ? _database.GetIncidentLinks(incident.Id).FirstOrDefault(l =>
                string.Equals(l.LinkType, IncidentLinkTypes.Camera, StringComparison.Ordinal))
            : null;
        if (request.UpdateCameraReference && request.CameraId.HasValue)
        {
            var selectedCamera = _database.GetCameras().FirstOrDefault(c => c.Id == request.CameraId.Value)
                ?? throw new ArgumentException("Select a camera from the configured Cameras list.");
            replacementCameraLink = new IncidentLink
            {
                IncidentId = incident.Id,
                LinkType = IncidentLinkTypes.Camera,
                ReferenceId = selectedCamera.Id,
                ReferenceKey = selectedCamera.Id.ToString(),
                DisplayLabel = selectedCamera.Name,
                CreatedUtc = DateTime.UtcNow
            };
        }

        var originalIncident = new Incident
        {
            Id = incident.Id,
            IncidentNumber = incident.IncidentNumber,
            Title = incident.Title,
            Description = incident.Description,
            Category = incident.Category,
            Severity = incident.Severity,
            Status = incident.Status,
            AssignedTo = incident.AssignedTo,
            CreatedBy = incident.CreatedBy,
            CreatedUtc = incident.CreatedUtc,
            UpdatedUtc = incident.UpdatedUtc,
            ResolvedUtc = incident.ResolvedUtc,
            ResolutionSummary = incident.ResolutionSummary
        };

        string oldStatus = incident.Status;
        string oldAssignee = incident.AssignedTo;
        var now = DateTime.UtcNow;
        string actor = CreateIncidentCommandHandler.NormalActor(request.PerformedBy);

        incident.Title = request.Title.Trim();
        incident.Description = (request.Description ?? "").Trim();
        incident.Category = IncidentWorkflow.CanonicalCategory(request.Category)!;
        incident.Severity = IncidentWorkflow.CanonicalSeverity(request.Severity)!;
        incident.Status = status;
        incident.AssignedTo = CreateIncidentCommandHandler.ResolveAssignee(
            _database, request.AssignedUserId, request.AssignedTo);
        incident.ResolutionSummary = (request.ResolutionSummary ?? "").Trim();
        incident.UpdatedUtc = now;
        incident.ResolvedUtc = status is IncidentWorkflow.Resolved or IncidentWorkflow.Closed
            ? incident.ResolvedUtc ?? now
            : null;

        if (_database.SaveIncident(incident) <= 0)
            throw new InvalidOperationException("The database is unavailable - the incident was NOT updated.");

        if (request.UpdateCameraReference)
        {
            if (!_database.ReplaceIncidentLink(
                incident.Id, IncidentLinkTypes.Camera, replacementCameraLink))
            {
                _database.SaveIncident(originalIncident);
                throw new InvalidOperationException(
                    "The camera reference could not be changed, so the incident update was rolled back. Please retry.");
            }
        }

        if (!string.Equals(oldStatus, incident.Status, StringComparison.Ordinal))
        {
            _database.SaveIncidentNote(new IncidentNote
            {
                IncidentId = incident.Id,
                NoteType = "Status",
                Text = $"Status changed from {oldStatus} to {incident.Status}.",
                CreatedBy = actor,
                CreatedUtc = now
            });
        }

        if (!string.Equals(oldAssignee, incident.AssignedTo, StringComparison.Ordinal))
        {
            _database.SaveIncidentNote(new IncidentNote
            {
                IncidentId = incident.Id,
                NoteType = "Assignment",
                Text = string.IsNullOrWhiteSpace(incident.AssignedTo)
                    ? "Assignment cleared."
                    : $"Assigned to {incident.AssignedTo}.",
                CreatedBy = actor,
                CreatedUtc = now
            });
        }

        if (request.UpdateCameraReference)
        {
            string oldCamera = existingCameraLink?.DisplayLabel ?? "No camera";
            string newCamera = replacementCameraLink?.DisplayLabel ?? "No camera";
            bool changed = existingCameraLink?.ReferenceId != replacementCameraLink?.ReferenceId ||
                !string.Equals(existingCameraLink?.ReferenceKey ?? "", replacementCameraLink?.ReferenceKey ?? "", StringComparison.Ordinal);
            if (changed)
            {
                _database.SaveIncidentNote(new IncidentNote
                {
                    IncidentId = incident.Id,
                    NoteType = "Reference",
                    Text = replacementCameraLink == null
                        ? $"Primary camera link removed (previously {oldCamera})."
                        : existingCameraLink == null
                            ? $"Primary camera linked: {newCamera}."
                            : $"Primary camera changed from {oldCamera} to {newCamera}.",
                    CreatedBy = actor,
                    CreatedUtc = now
                });
            }
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = "IncidentUpdated",
            Target = incident.IncidentNumber,
            Details = $"status={incident.Status}, severity={incident.Severity}, assignedTo={incident.AssignedTo}, cameraId={(request.UpdateCameraReference ? request.CameraId?.ToString() ?? "none" : "unchanged")}"
        });

        return Task.FromResult(true);
    }
}

[RequiresRole(AccessControl.Operator)]
public record AddIncidentNoteCommand(
    int IncidentId,
    string Text,
    string PerformedBy,
    string ActorRole) : IRequest<int>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Incident(IncidentId);
}

public class AddIncidentNoteCommandHandler : IRequestHandler<AddIncidentNoteCommand, int>
{
    private readonly IFaceDatabase _database;

    public AddIncidentNoteCommandHandler(IFaceDatabase database) => _database = database;

    public Task<int> Handle(AddIncidentNoteCommand request, CancellationToken cancellationToken)
    {
        CreateIncidentCommandHandler.EnsureCanManage(request.ActorRole);

        var incident = _database.GetIncidentById(request.IncidentId)
            ?? throw new ArgumentException("Incident not found.");
        if (incident.Status == IncidentWorkflow.Closed)
            throw new ArgumentException("Closed incidents must be reopened before adding notes.");

        string text = (request.Text ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException("Note text is required.");
        if (text.Length > 2000) throw new ArgumentException("Note text cannot exceed 2000 characters.");

        string actor = CreateIncidentCommandHandler.NormalActor(request.PerformedBy);
        int id = _database.SaveIncidentNote(new IncidentNote
        {
            IncidentId = request.IncidentId,
            NoteType = "Comment",
            Text = text,
            CreatedBy = actor,
            CreatedUtc = DateTime.UtcNow
        });

        if (id <= 0)
            throw new InvalidOperationException("The database is unavailable - the note was NOT saved.");

        incident.UpdatedUtc = DateTime.UtcNow;
        _database.SaveIncident(incident);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = "IncidentNoteAdded",
            Target = incident.IncidentNumber,
            Details = $"noteId={id}"
        });

        return Task.FromResult(id);
    }
}

[RequiresRole(AccessControl.Operator)]
public record AddIncidentLinkCommand(
    int IncidentId,
    string LinkType,
    int ReferenceId,
    string ReferenceKey,
    string DisplayLabel,
    string PerformedBy,
    string ActorRole) : IRequest<int>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Incident(IncidentId) && scope.IncidentLink(LinkType, ReferenceId);
}

public class AddIncidentLinkCommandHandler : IRequestHandler<AddIncidentLinkCommand, int>
{
    private readonly IFaceDatabase _database;

    public AddIncidentLinkCommandHandler(IFaceDatabase database) => _database = database;

    public Task<int> Handle(AddIncidentLinkCommand request, CancellationToken cancellationToken)
    {
        CreateIncidentCommandHandler.EnsureCanManage(request.ActorRole);

        var incident = _database.GetIncidentById(request.IncidentId)
            ?? throw new ArgumentException("Incident not found.");
        if (incident.Status == IncidentWorkflow.Closed)
            throw new ArgumentException("Closed incidents must be reopened before linking records.");
        if (!IncidentLinkTypes.IsValid(request.LinkType))
            throw new ArgumentException("Unsupported incident link type.");
        if (request.ReferenceId <= 0 && string.IsNullOrWhiteSpace(request.ReferenceKey))
            throw new ArgumentException("A reference id or reference key is required.");

        string type = IncidentLinkTypes.Canonical(request.LinkType);
        string key = (request.ReferenceKey ?? "").Trim();
        string label = string.IsNullOrWhiteSpace(request.DisplayLabel)
            ? (request.ReferenceId > 0 ? $"{type} #{request.ReferenceId}" : key)
            : request.DisplayLabel.Trim();

        int id = _database.SaveIncidentLink(new IncidentLink
        {
            IncidentId = request.IncidentId,
            LinkType = type,
            ReferenceId = Math.Max(0, request.ReferenceId),
            ReferenceKey = key,
            DisplayLabel = label,
            CreatedUtc = DateTime.UtcNow
        });

        if (id <= 0)
            throw new InvalidOperationException("The related record is already linked or could not be saved.");

        string actor = CreateIncidentCommandHandler.NormalActor(request.PerformedBy);
        incident.UpdatedUtc = DateTime.UtcNow;
        _database.SaveIncident(incident);
        _database.SaveIncidentNote(new IncidentNote
        {
            IncidentId = incident.Id,
            NoteType = "System",
            Text = $"Linked {type}: {label}.",
            CreatedBy = actor,
            CreatedUtc = DateTime.UtcNow
        });
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = CampusGuard.Core.Application.Audit.AuditActions.IncidentLinked,
            Target = string.IsNullOrWhiteSpace(incident.IncidentNumber) ? $"incident #{incident.Id}" : incident.IncidentNumber,
            Details = request.ReferenceId > 0
                ? $"type={type}; reference=#{request.ReferenceId}"
                : $"type={type}; reference key recorded in the incident link"
        });

        return Task.FromResult(id);
    }
}
