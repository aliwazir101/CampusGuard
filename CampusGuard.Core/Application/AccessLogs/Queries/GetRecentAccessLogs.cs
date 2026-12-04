using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.AccessLogs.Queries;

public record AccessLogDto(
    int Id,
    DateTime TimestampLocal,
    string PersonName,
    string PersonType,
    string RegistrationNo,
    string CameraId,
    double Similarity,
    bool IsMatch,
    string Direction,
    bool LivenessVerified,
    double? LivenessScore,
    string Decision,
    string Category,
    string? ClipFile,
    // Trailing optional so the worker's positional call sites keep
    // compiling. Carried so scoped dashboards can apply the person half
    // of the UNION rule to live pushes (names are not unique keys).
    int? PersonId = null,
    // Three-stream architecture: lets live consumers separate formal
    // ACCESS transactions from camera OBSERVATIONS without a DB trip.
    string EventClassification = "Observation",
    string VerificationLevel = "Unverified",
    int? RelatedEventId = null,
    // P1b: exact evidence snapshot FILE NAME recorded with the event
    // (served via /snapshots/{name}). Null = none saved / legacy row.
    string? SnapshotFile = null,
    // P7b: TEST/SIMULATED marker. Carried so every live/operational
    // surface can badge test rows (DataIntegrity.TestLabel) - a
    // simulated record must never look identical to a real one.
    bool IsSimulated = false,
    bool AccessAuthorityRevoked = false,
    // SEC-1 retention: the evidence was deleted by the sweep and the pointer
    // cleared. Such a row is expired, not legacy: pages must not guess a file.
    DateTime? EvidenceExpiredUtc = null
)
{
    public string AuthorityStatus => AccessAuthorityProjection.Status(AccessAuthorityRevoked, EventClassification);
    public string DecisionDisplay => AccessAuthorityRevoked
        ? $"Stored decision: {Decision} · {AuthorityStatus}" : Decision;
}

public record GetRecentAccessLogsQuery(int Count = 50, UserScope? Scope = null) : IRequest<List<AccessLogDto>>;

public class GetRecentAccessLogsQueryHandler : IRequestHandler<GetRecentAccessLogsQuery, List<AccessLogDto>>
{
    private readonly IFaceDatabase _database;

    public GetRecentAccessLogsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AccessLogDto>> Handle(GetRecentAccessLogsQuery request, CancellationToken cancellationToken)
    {
        var persons = _database.GetPersons().ToDictionary(p => p.Id);

        // Scoped callers over-fetch, filter, then trim: a sub control
        // room's slice of the most-recent window can be sparse, so a
        // plain "recent N" would return mostly out-of-scope rows.
        bool scoped = request.Scope is { IsUnscoped: false };
        int fetch = scoped ? Math.Max(request.Count * 10, 500) : request.Count;

        // P7b: the live monitor is an OPERATIONAL screen - it may show
        // simulated rows, but only because the DTO carries IsSimulated
        // and the UI badges them with DataIntegrity.TestLabel. Official
        // consumers (attendance/analytics/reports) use the repository's
        // real-only default instead.
        IEnumerable<Domain.Entities.AccessLog> logs = _database.GetRecentAccessLogs(fetch, includeSimulated: true);

        if (scoped)
        {
            logs = logs
                .Where(l => request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId))
                .Take(request.Count);
        }

        logs = logs.ToList();
        var authority = new AccessAuthorityProjection(_database);
        authority.Load(logs);
        var list = logs.Select(l =>
        {
            string name = "Unknown";
            string type = "Visitor";
            string regNo = "-";

            if (IdentityReview.IsCoverageReview(l.Category))
            {
                name = IdentityReview.Label;
                type = IdentityReview.Reason;
            }
            else if (l.PersonId.HasValue && persons.TryGetValue(l.PersonId.Value, out var p))
            {
                name = p.Name;
                type = p.PersonType;
                regNo = p.RegistrationNo;
            }
            else if (l.UnknownPersonId.HasValue)
            {
                name = $"Unknown #{l.UnknownPersonId}";
            }

            return new AccessLogDto(
                l.Id,
                l.TimestampUtc.ToLocalTime(),
                name,
                type,
                regNo,
                l.CameraId,
                l.Similarity,
                l.IsMatch,
                l.Direction,
                l.LivenessVerified,
                l.LivenessScore,
                l.Decision,
                l.Category,
                l.ClipFile,
                l.PersonId,
                l.EventClassification,
                l.VerificationLevel,
                l.RelatedEventId,
                l.SnapshotFile,
                l.IsSimulated,
                authority.IsRevoked(l),
                l.EvidenceExpiredUtc
            );
        }).ToList();

        return Task.FromResult(list);
    }
}
