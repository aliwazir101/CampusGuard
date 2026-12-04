using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Audit.Queries;

public record AuditEntryDto(
    int Id,
    DateTime TimestampLocal,
    string Username,
    string Action,
    string Target,
    string Details
);

/// <summary>
/// Recent dashboard/admin actions, newest first. Deliberately NOT
/// scoped: the /audit page is Admin-only (Main Control Room), and an
/// audit trail loses its value if any viewer can see only part of it.
/// </summary>
[RequiresRole(AccessControl.Admin)]
public record GetAuditEntriesQuery(int Count = 200) : IRequest<List<AuditEntryDto>>, IAuthorizedRequest;

public class GetAuditEntriesQueryHandler : IRequestHandler<GetAuditEntriesQuery, List<AuditEntryDto>>
{
    private readonly IFaceDatabase _database;

    public GetAuditEntriesQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AuditEntryDto>> Handle(GetAuditEntriesQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetRecentAuditEntries(request.Count)
            .Select(a => new AuditEntryDto(
                a.Id,
                a.TimestampUtc.ToLocalTime(),
                a.Username,
                a.Action,
                a.Target,
                a.Details))
            .ToList();

        return Task.FromResult(list);
    }
}
