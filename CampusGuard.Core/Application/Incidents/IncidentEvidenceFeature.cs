using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Evidence;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Incidents;

public static class IncidentEvidenceStorage
{
    public const string Snapshots = "Snapshots";
    public const string Clips = "Clips";
    public const string Plates = "Plates";
    public static readonly string[] All = { Snapshots, Clips, Plates };

    public static string Canonical(string value) =>
        All.First(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
}

public static class IncidentEvidenceTypes
{
    public const string Snapshot = "Snapshot";
    public const string Clip = "Clip";
    public const string PlateImage = "PlateImage";
}

public static class IncidentEvidenceStatuses
{
    public const string Pending = "Pending";
    public const string Held = "Held";
    public const string Released = "Released";

    public static bool IsActive(string? status) =>
        string.Equals(status, Pending, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, Held, StringComparison.OrdinalIgnoreCase);
}

public record IncidentEvidenceFileInspection(
    bool Exists,
    long SizeBytes,
    string Sha256,
    DateTime? LastWriteUtc);

public interface IIncidentEvidenceFileStore
{
    IncidentEvidenceFileInspection Inspect(string storageArea, string fileName, bool includeHash = true);
}

public record IncidentEvidenceDto(
    int Id,
    int IncidentId,
    string EvidenceType,
    string StorageArea,
    string FileName,
    string SourceType,
    int SourceId,
    string DisplayName,
    string Status,
    string Sha256,
    long FileSizeBytes,
    string HoldReason,
    string HeldBy,
    DateTime HeldLocal,
    string ReleasedBy,
    DateTime? ReleasedLocal,
    string ReleaseReason,
    bool Exists,
    string IntegrityStatus,
    string CurrentSha256);

internal record IncidentEvidenceCandidate(
    string EvidenceType,
    string StorageArea,
    string FileName,
    string SourceType,
    int SourceId,
    string DisplayName);

internal static class IncidentEvidenceDiscovery
{
    public static List<IncidentEvidenceCandidate> Discover(IFaceDatabase database, int incidentId)
    {
        var result = new Dictionary<string, IncidentEvidenceCandidate>(StringComparer.OrdinalIgnoreCase);
        var links = database.GetIncidentLinks(incidentId).ToList();

        void Add(string type, string area, string? file, string sourceType, int sourceId, string label)
        {
            if (string.IsNullOrWhiteSpace(file)) return;
            string name = Path.GetFileName(file.Trim());
            if (!IncidentEvidencePolicy.IsSafeFile(area, name)) return;
            result[$"{area}:{name}"] = new(type, area, name, sourceType, sourceId, label);
        }

        void AddPlateEvent(int id, string sourceType, int sourceId)
        {
            var plate = database.GetPlateEventById(id);
            Add(IncidentEvidenceTypes.PlateImage, IncidentEvidenceStorage.Plates,
                plate?.CropFile, sourceType, sourceId, $"ANPR plate crop · event #{id}");
            Add(IncidentEvidenceTypes.Clip, IncidentEvidenceStorage.Clips,
                plate?.ClipFile, sourceType, sourceId, $"ANPR evidence clip · event #{id}");
        }

        void AddAccessLog(int id)
        {
            var log = database.GetAccessLogById(id);
            if (log == null) return;
            foreach (var file in ObservationEvidenceReferences.For(log))
                Add(file.EvidenceType, file.StorageArea, file.FileName, IncidentLinkTypes.AccessLog, log.Id, file.DisplayName);
        }

        foreach (var link in links)
        {
            switch (link.LinkType)
            {
                case IncidentLinkTypes.AccessLog when link.ReferenceId > 0:
                    AddAccessLog(link.ReferenceId);
                    break;
                case IncidentLinkTypes.Alert when link.ReferenceId > 0:
                {
                    var alert = database.GetAlertById(link.ReferenceId);
                    if (alert?.AccessLogId is int accessId && accessId > 0) AddAccessLog(accessId);
                    // SEC-1 (D12): a plate alert holds its plate event's crop and clip.
                    if (alert?.PlateEventId is int plateId && plateId > 0)
                        AddPlateEvent(plateId, IncidentLinkTypes.Alert, link.ReferenceId);
                    for (int offset = 0; ; offset += 100)
                    {
                        var page = database.GetAlertObservations(link.ReferenceId, offset, 100);
                        foreach (var observation in page) AddAccessLog(observation.AccessLogId);
                        if (page.Count < 100) break;
                    }
                    break;
                }
                case IncidentLinkTypes.UnknownPerson when link.ReferenceId > 0:
                {
                    var unknown = database.GetUnknownPersonById(link.ReferenceId);
                    Add(IncidentEvidenceTypes.Snapshot, IncidentEvidenceStorage.Snapshots,
                        unknown?.BestSnapshotFile, IncidentLinkTypes.UnknownPerson,
                        link.ReferenceId, $"Unknown-person snapshot · sighting #{link.ReferenceId}");
                    break;
                }
                case IncidentLinkTypes.PlateEvent when link.ReferenceId > 0:
                    AddPlateEvent(link.ReferenceId, IncidentLinkTypes.PlateEvent, link.ReferenceId);
                    break;
            }
        }

        return result.Values.OrderBy(x => x.StorageArea).ThenBy(x => x.FileName).ToList();
    }
}

public static class IncidentEvidencePolicy
{
    public static bool IsSafeFile(string storageArea, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") ||
            fileName.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
            !IncidentEvidenceStorage.All.Any(x => string.Equals(x, storageArea, StringComparison.OrdinalIgnoreCase)))
            return false;

        return storageArea switch
        {
            IncidentEvidenceStorage.Snapshots =>
                FaceSnapshotFiles.IsSupported(fileName),
            IncidentEvidenceStorage.Clips => fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase),
            IncidentEvidenceStorage.Plates =>
                PlateCropFiles.IsSupported(fileName),
            _ => false
        };
    }

    public static string ValidateReason(string? reason, string action)
    {
        string value = (reason ?? "").Trim();
        if (value.Length < 5) throw new ArgumentException($"A {action} reason of at least 5 characters is required.");
        if (value.Length > 500) throw new ArgumentException($"The {action} reason cannot exceed 500 characters.");
        return value;
    }
}

[RequiresRole(AccessControl.Operator)]
public record PreserveIncidentEvidenceCommand(
    int IncidentId,
    string Reason,
    string PerformedBy,
    string ActorRole) : IRequest<int>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Incident(IncidentId);
}

public class PreserveIncidentEvidenceCommandHandler : IRequestHandler<PreserveIncidentEvidenceCommand, int>
{
    private readonly IFaceDatabase _database;
    private readonly IIncidentEvidenceFileStore _files;

    public PreserveIncidentEvidenceCommandHandler(IFaceDatabase database, IIncidentEvidenceFileStore files)
    {
        _database = database;
        _files = files;
    }

    public Task<int> Handle(PreserveIncidentEvidenceCommand request, CancellationToken cancellationToken)
    {
        CreateIncidentCommandHandler.EnsureCanManage(request.ActorRole);
        var incident = _database.GetIncidentById(request.IncidentId)
            ?? throw new ArgumentException("Incident not found.");
        string reason = IncidentEvidencePolicy.ValidateReason(request.Reason, "hold");
        string actor = CreateIncidentCommandHandler.NormalActor(request.PerformedBy);
        var candidates = IncidentEvidenceDiscovery.Discover(_database, incident.Id);
        var existing = _database.GetIncidentEvidence(incident.Id).ToList();
        int changed = 0;
        var now = DateTime.UtcNow;

        foreach (var candidate in candidates)
        {
            var row = existing.FirstOrDefault(x =>
                string.Equals(x.StorageArea, candidate.StorageArea, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.FileName, candidate.FileName, StringComparison.OrdinalIgnoreCase));
            if (row != null && IncidentEvidenceStatuses.IsActive(row.Status)) continue;

            var inspection = _files.Inspect(candidate.StorageArea, candidate.FileName, includeHash: true);
            row ??= new IncidentEvidence
            {
                IncidentId = incident.Id,
                CreatedUtc = now
            };
            row.EvidenceType = candidate.EvidenceType;
            row.StorageArea = candidate.StorageArea;
            row.FileName = candidate.FileName;
            row.SourceType = candidate.SourceType;
            row.SourceId = candidate.SourceId;
            row.DisplayName = candidate.DisplayName;
            row.Status = inspection.Exists ? IncidentEvidenceStatuses.Held : IncidentEvidenceStatuses.Pending;
            row.Sha256 = inspection.Exists ? inspection.Sha256 : "";
            row.FileSizeBytes = inspection.Exists ? inspection.SizeBytes : 0;
            row.HoldReason = reason;
            row.HeldBy = actor;
            row.HeldUtc = now;
            row.ReleasedBy = "";
            row.ReleasedUtc = null;
            row.ReleaseReason = "";
            row.UpdatedUtc = now;
            if (_database.SaveIncidentEvidence(row) > 0) changed++;
        }

        if (changed > 0)
        {
            incident.UpdatedUtc = now;
            _database.SaveIncident(incident);
            _database.SaveIncidentNote(new IncidentNote
            {
                IncidentId = incident.Id,
                NoteType = "EvidenceHold",
                Text = $"Evidence hold applied to {changed} linked file(s). Reason: {reason}",
                CreatedBy = actor,
                CreatedUtc = now
            });
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = actor,
                Action = "IncidentEvidenceHeld",
                Target = incident.IncidentNumber,
                Details = $"count={changed}, reason={reason}"
            });
        }

        return Task.FromResult(changed);
    }
}

[RequiresRole(AccessControl.Operator)]
public record RefreshIncidentEvidenceCommand(
    int IncidentId,
    string PerformedBy,
    string ActorRole) : IRequest<int>, IAuthorizedRequest, IActorRoleRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Incident(IncidentId);
}

public class RefreshIncidentEvidenceCommandHandler : IRequestHandler<RefreshIncidentEvidenceCommand, int>
{
    private readonly IFaceDatabase _database;
    private readonly IIncidentEvidenceFileStore _files;

    public RefreshIncidentEvidenceCommandHandler(IFaceDatabase database, IIncidentEvidenceFileStore files)
    {
        _database = database;
        _files = files;
    }

    public Task<int> Handle(RefreshIncidentEvidenceCommand request, CancellationToken cancellationToken)
    {
        CreateIncidentCommandHandler.EnsureCanManage(request.ActorRole);
        _ = _database.GetIncidentById(request.IncidentId) ?? throw new ArgumentException("Incident not found.");
        int changed = 0;
        foreach (var row in _database.GetIncidentEvidence(request.IncidentId)
                     .Where(x => IncidentEvidenceStatuses.IsActive(x.Status)))
        {
            var inspection = _files.Inspect(row.StorageArea, row.FileName, includeHash: true);
            if (!inspection.Exists || !string.IsNullOrWhiteSpace(row.Sha256)) continue;
            row.Status = IncidentEvidenceStatuses.Held;
            row.Sha256 = inspection.Sha256;
            row.FileSizeBytes = inspection.SizeBytes;
            row.UpdatedUtc = DateTime.UtcNow;
            if (_database.SaveIncidentEvidence(row) > 0) changed++;
        }

        if (changed > 0)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = CreateIncidentCommandHandler.NormalActor(request.PerformedBy),
                Action = CampusGuard.Core.Application.Audit.AuditActions.EvidenceHoldRefreshed,
                Target = $"incident #{request.IncidentId}",
                Details = $"held={changed} (pending items now hashed)"
            });
        }
        return Task.FromResult(changed);
    }
}

[RequiresRole(AccessControl.Admin)]
public record ReleaseIncidentEvidenceCommand(
    int IncidentId,
    int EvidenceId,
    string Reason,
    string PerformedBy,
    string ActorRole) : IRequest<bool>, IAuthorizedRequest, IActorRoleRequest;

public class ReleaseIncidentEvidenceCommandHandler : IRequestHandler<ReleaseIncidentEvidenceCommand, bool>
{
    private readonly IFaceDatabase _database;

    public ReleaseIncidentEvidenceCommandHandler(IFaceDatabase database) => _database = database;

    public Task<bool> Handle(ReleaseIncidentEvidenceCommand request, CancellationToken cancellationToken)
    {
        if (!AccessControl.IsAdmin(request.ActorRole))
            throw new UnauthorizedAccessException("Only an administrator can release an evidence hold.");
        var incident = _database.GetIncidentById(request.IncidentId)
            ?? throw new ArgumentException("Incident not found.");
        var row = _database.GetIncidentEvidenceById(request.EvidenceId)
            ?? throw new ArgumentException("Evidence record not found.");
        if (row.IncidentId != incident.Id) throw new ArgumentException("Evidence does not belong to this incident.");
        if (!IncidentEvidenceStatuses.IsActive(row.Status)) return Task.FromResult(true);

        string reason = IncidentEvidencePolicy.ValidateReason(request.Reason, "release");
        string actor = CreateIncidentCommandHandler.NormalActor(request.PerformedBy);
        var now = DateTime.UtcNow;
        row.Status = IncidentEvidenceStatuses.Released;
        row.ReleasedBy = actor;
        row.ReleasedUtc = now;
        row.ReleaseReason = reason;
        row.UpdatedUtc = now;
        if (_database.SaveIncidentEvidence(row) <= 0)
            throw new InvalidOperationException("The evidence hold could not be released.");

        incident.UpdatedUtc = now;
        _database.SaveIncident(incident);
        _database.SaveIncidentNote(new IncidentNote
        {
            IncidentId = incident.Id,
            NoteType = "EvidenceRelease",
            Text = $"Evidence hold released for {row.DisplayName}. Reason: {reason}",
            CreatedBy = actor,
            CreatedUtc = now
        });
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = "IncidentEvidenceReleased",
            Target = incident.IncidentNumber,
            Details = $"evidenceId={row.Id}, reason={reason}"
        });
        return Task.FromResult(true);
    }
}
