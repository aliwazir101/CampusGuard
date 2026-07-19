using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Visitors.Queries;

/// <summary>
/// Times are LOCAL in this DTO (same convention as AccessLogDto's
/// TimestampLocal) and property names match what the Visitors page has
/// always rendered, so persistence lands with minimal markup churn.
/// </summary>
public record VisitorDto(
    int Id,
    string PassId,
    string Name,
    string Cnic,
    string Phone,
    string Organization,
    string Purpose,
    string HostName,
    string HostDepartment,
    string Destination,
    string Gate,
    string Status,
    int ValidHours,
    DateTime? ExpectedAt,
    DateTime? CheckInTime,
    DateTime? CheckOutTime,
    DateTime? ValidUntil,
    DateTime CreatedAt);

public record GetVisitorsQuery() : IRequest<List<VisitorDto>>;

public class GetVisitorsQueryHandler : IRequestHandler<GetVisitorsQuery, List<VisitorDto>>
{
    private readonly IFaceDatabase _database;

    public GetVisitorsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<VisitorDto>> Handle(GetVisitorsQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetVisitors()
            .Select(v => new VisitorDto(
                v.Id,
                v.PassId,
                v.Name,
                v.Cnic,
                v.Phone,
                v.Organization,
                v.Purpose,
                v.HostName,
                v.HostDepartment,
                v.Destination,
                v.Gate,
                v.Status,
                v.ValidHours,
                v.ExpectedAtUtc?.ToLocalTime(),
                v.CheckInUtc?.ToLocalTime(),
                v.CheckOutUtc?.ToLocalTime(),
                v.ValidUntilUtc?.ToLocalTime(),
                v.CreatedUtc.ToLocalTime()))
            .ToList();

        return Task.FromResult(list);
    }
}
