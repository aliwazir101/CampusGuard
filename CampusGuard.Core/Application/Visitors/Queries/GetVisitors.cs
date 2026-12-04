using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Visitors.Queries;

public record VisitorDto(
    int Id,
    string PassId,
    string PassCode,
    string PassType,
    string PassStatus,
    string ApprovalStatus,
    string Name,
    string Cnic,
    string Phone,
    string Organization,
    string Purpose,
    int? HostPersonId,
    string HostRegistrationNo,
    string HostName,
    string HostDepartment,
    string Destination,
    string AllowedArea,
    string Gate,
    string Status,
    int ValidHours,
    DateTime? ExpectedAt,
    DateTime? ValidFrom,
    DateTime? CheckInTime,
    DateTime? CheckOutTime,
    DateTime? ValidUntil,
    string ApprovedBy,
    DateTime? ApprovedAt,
    string RejectedBy,
    DateTime? RejectedAt,
    string RevokedBy,
    DateTime? RevokedAt,
    string DecisionNote,
    int Version,
    DateTime CreatedAt);

/// <summary>SEC-1 3b (D13): a scoped account sees visitors whose host is in its scope.</summary>
public record GetVisitorsQuery(UserScope? Scope = null) : IRequest<List<VisitorDto>>;

public class GetVisitorsQueryHandler : IRequestHandler<GetVisitorsQuery, List<VisitorDto>>
{
    private readonly IFaceDatabase _database;

    public GetVisitorsQueryHandler(IFaceDatabase database) => _database = database;

    public Task<List<VisitorDto>> Handle(GetVisitorsQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetVisitors()
            .Where(v => ScopeRules.IsUnscoped(request.Scope) || ScopeRules.AllowsVisitor(request.Scope!, v))
            .Select(VisitorDtoMapper.Map)
            .ToList();
        return Task.FromResult(list);
    }
}

internal static class VisitorDtoMapper
{
    public static VisitorDto Map(Domain.Entities.Visitor v) => new(
        v.Id,
        v.PassId,
        v.PassCode,
        v.PassType,
        VisitorWorkflow.EffectivePassStatus(v, DateTime.UtcNow),
        v.ApprovalStatus,
        v.Name,
        v.Cnic,
        v.Phone,
        v.Organization,
        v.Purpose,
        v.HostPersonId,
        v.HostRegistrationNo,
        v.HostName,
        v.HostDepartment,
        v.Destination,
        v.AllowedArea,
        v.Gate,
        v.Status,
        v.ValidHours,
        v.ExpectedAtUtc?.ToLocalTime(),
        v.ValidFromUtc?.ToLocalTime(),
        v.CheckInUtc?.ToLocalTime(),
        v.CheckOutUtc?.ToLocalTime(),
        v.ValidUntilUtc?.ToLocalTime(),
        v.ApprovedBy,
        v.ApprovedUtc?.ToLocalTime(),
        v.RejectedBy,
        v.RejectedUtc?.ToLocalTime(),
        v.RevokedBy,
        v.RevokedUtc?.ToLocalTime(),
        v.DecisionNote,
        v.Version,
        v.CreatedUtc.ToLocalTime());
}
