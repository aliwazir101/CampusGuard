using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Unknowns.Queries;

/// <summary>
/// One reviewable unknown-face sighting. Times are LOCAL (same
/// convention as the other dashboard DTOs). SnapshotFile may point to a
/// file that retention has already purged - the record and its review
/// decision outlive the image on purpose.
/// </summary>
public record UnknownReviewDto(
    int Id,
    DateTime FirstSeenLocal,
    string CameraId,
    string SnapshotFile,
    string Status,
    string Note,
    string? ReviewedBy,
    DateTime? ReviewedLocal,
    int? EnrolledPersonId,
    string? EnrolledPersonName);

/// <summary>SEC-1 3b (D13): a scoped account sees unknowns from its cameras.</summary>
public record GetUnknownReviewQueueQuery(UserScope? Scope = null) : IRequest<List<UnknownReviewDto>>;

public class GetUnknownReviewQueueQueryHandler
    : IRequestHandler<GetUnknownReviewQueueQuery, List<UnknownReviewDto>>
{
    private readonly IFaceDatabase _database;

    public GetUnknownReviewQueueQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<UnknownReviewDto>> Handle(
        GetUnknownReviewQueueQuery request, CancellationToken cancellationToken)
    {
        // Name lookup for enrolled records - one persons pass, no N+1.
        var personNames = _database.GetPersons()
            .ToDictionary(p => p.Id, p => p.Name);

        var list = _database.GetUnknownPersons()
            .Where(u => ScopeRules.IsUnscoped(request.Scope) || ScopeRules.AllowsUnknown(request.Scope!, u))
            .Select(u => new UnknownReviewDto(
                u.Id,
                u.FirstSeenUtc.ToLocalTime(),
                u.CameraId,
                u.BestSnapshotFile,
                u.Status,
                u.Note,
                u.ReviewedBy,
                u.ReviewedUtc?.ToLocalTime(),
                u.EnrolledPersonId,
                u.EnrolledPersonId.HasValue &&
                    personNames.TryGetValue(u.EnrolledPersonId.Value, out var name)
                        ? name
                        : null))
            .ToList();

        return Task.FromResult(list);
    }
}
