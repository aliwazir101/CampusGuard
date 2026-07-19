using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.AccessEvents.Queries;

/// <summary>
/// One row of the formal ACCESS stream (Entry/Exit page). This is the
/// three-stream architecture's first stream only: face events whose
/// EventClassification is "Access" (FaceAccess terminals, RFID/reader
/// transactions) plus ANPR plate events, which are vehicle access
/// transactions by definition. General camera observations NEVER appear
/// here - they live on Camera Matches.
/// </summary>
public record AccessEventDto(
    string Key,                 // stable UI key: "F123" / "V45"
    DateTime TimestampLocal,
    string SubjectType,         // Person | Vehicle
    string Subject,             // person name or plate text
    string RegistrationNo,
    int? PersonId,
    string AccessPoint,         // display name of the source device/camera
    string SourceDeviceId,      // raw CameraId/ReaderId (scope + evidence lookups)
    string Source,              // RFID Card | Face Access | ANPR | Access Device
    string Direction,
    string Decision,            // Grant | Review | Reject
    string VerificationLevel,   // Verified | Correlated | Inferred | Unverified
    string Category,            // Normal | VIP | Blacklist | Unknown
    string? ClipFile,
    string EventType            // Face | Plate (evidence snapshot resolution)
);

/// <summary>
/// DateLocal = one LOCAL calendar day filter (null = rolling latest).
/// Count is the internal buffer size (spec: >= 100; UI shows 10).
/// </summary>
public record GetAccessEventsQuery(
    int Count = 100,
    UserScope? Scope = null,
    DateOnly? DateLocal = null) : IRequest<List<AccessEventDto>>;

public class GetAccessEventsQueryHandler : IRequestHandler<GetAccessEventsQuery, List<AccessEventDto>>
{
    private readonly IFaceDatabase _database;

    public GetAccessEventsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AccessEventDto>> Handle(GetAccessEventsQuery request, CancellationToken cancellationToken)
    {
        bool scoped = request.Scope is { IsUnscoped: false };

        var persons = _database.GetPersons().ToDictionary(p => p.Id);
        var cameras = _database.GetCameras().ToList();

        // ---- face-side ACCESS transactions --------------------------------
        IEnumerable<Domain.Entities.AccessLog> logs;
        IEnumerable<Domain.Entities.PlateEvent> plates;

        if (request.DateLocal is { } day)
        {
            var fromUtc = DateTime.SpecifyKind(
                day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Local).ToUniversalTime();
            var toUtc = fromUtc.AddDays(1);
            logs = _database.GetAccessLogsInRange(fromUtc, toUtc);
            try { plates = _database.GetPlateEventsInRange(fromUtc, toUtc); }
            catch { plates = Enumerable.Empty<Domain.Entities.PlateEvent>(); }
        }
        else
        {
            logs = _database.GetRecentAccessLogs(1000);
            try
            {
                plates = _database.GetPlateEventsInRange(
                    DateTime.UtcNow.AddDays(-7), DateTime.UtcNow);
            }
            catch { plates = Enumerable.Empty<Domain.Entities.PlateEvent>(); }
        }

        var faceAccess = logs
            .Where(l => string.Equals(
                l.EventClassification, EventClassification.Access, StringComparison.OrdinalIgnoreCase))
            .Where(l => !scoped || request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId))
            .Select(l =>
            {
                persons.TryGetValue(l.PersonId ?? -1, out var p);
                return new AccessEventDto(
                    Key: $"F{l.Id}",
                    TimestampLocal: l.TimestampUtc.ToLocalTime(),
                    SubjectType: "Person",
                    Subject: p?.Name ?? (l.IsMatch ? "Person" : "Unknown"),
                    RegistrationNo: p?.RegistrationNo ?? "",
                    PersonId: l.PersonId,
                    AccessPoint: DisplayName(l.CameraId),
                    SourceDeviceId: l.CameraId,
                    Source: DeriveFaceSource(l.CameraId, cameras) +
                            (l.RelatedEventId.HasValue ? " + Face" : ""),
                    Direction: l.Direction,
                    Decision: l.Decision,
                    VerificationLevel: l.VerificationLevel,
                    Category: l.Category,
                    ClipFile: l.ClipFile,
                    EventType: "Face");
            });

        // ---- vehicle ACCESS transactions (ANPR) ----------------------------
        var vehicleAccess = plates
            .Where(pe => !scoped || request.Scope!.AllowsPlateEvent(pe.CameraId))
            .Select(pe => new AccessEventDto(
                Key: $"V{pe.Id}",
                TimestampLocal: pe.TimestampUtc.ToLocalTime(),
                SubjectType: "Vehicle",
                Subject: pe.PlateText,
                RegistrationNo: "",
                PersonId: null,
                AccessPoint: DisplayName(pe.CameraId),
                SourceDeviceId: pe.CameraId,
                Source: "ANPR",
                Direction: pe.Direction,
                Decision: pe.Decision,
                // Camera-read plate without a physical barrier handshake:
                // honest level is Verified only for the plate READ; the
                // spec's credential examples list "ANPR Verified".
                VerificationLevel: VerificationLevel.Verified,
                Category: pe.Category,
                ClipFile: pe.ClipFile,
                EventType: "Plate"));

        var list = faceAccess.Concat(vehicleAccess)
            .OrderByDescending(e => e.TimestampLocal)
            .Take(Math.Max(request.Count, 10))
            .ToList();

        return Task.FromResult(list);
    }

    /// <summary>
    /// Source label for a face-side ACCESS transaction. Reader IDs from
    /// the (simulated today, real later) RFID path contain "rfid";
    /// cameras with the FaceAccess role are face terminals; anything
    /// else is a generic access device. Phase 4 (correlation) will add a
    /// real CredentialType when physical readers arrive - deriving is
    /// the honest minimum until then.
    /// </summary>
    private static string DeriveFaceSource(
        string sourceDeviceId, List<Domain.Entities.CameraDevice> cameras)
    {
        if (sourceDeviceId.Contains("rfid", StringComparison.OrdinalIgnoreCase))
            return "RFID Card";

        var cam = cameras.FirstOrDefault(c =>
            string.Equals(c.Name, sourceDeviceId, StringComparison.OrdinalIgnoreCase));

        if (cam != null && string.Equals(
                cam.OperationalPurpose, CameraOperationalPurpose.FaceAccess,
                StringComparison.OrdinalIgnoreCase))
            return "Face Access";

        return "Access Device";
    }

    private static string DisplayName(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return "Access Point";
        int metaStart = deviceId.IndexOf(" [", StringComparison.Ordinal);
        var value = metaStart > 0 ? deviceId[..metaStart].Trim() : deviceId.Trim();
        return string.IsNullOrWhiteSpace(value) ? "Access Point" : value;
    }
}
