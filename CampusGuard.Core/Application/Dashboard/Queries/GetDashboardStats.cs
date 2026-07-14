using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Dashboard.Queries;

public record DashboardStatsDto(
    int EventsToday,
    int KnownToday,
    int UnknownToday,
    int BlacklistToday,
    int EnrolledPersons,
    int ActiveEmbeddings
);

public record GetDashboardStatsQuery(UserScope? Scope = null) : IRequest<DashboardStatsDto>;

public class GetDashboardStatsQueryHandler : IRequestHandler<GetDashboardStatsQuery, DashboardStatsDto>
{
    private readonly IFaceDatabase _database;

    public GetDashboardStatsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<DashboardStatsDto> Handle(GetDashboardStatsQuery request, CancellationToken cancellationToken)
    {
        // "Today" means the LOCAL calendar day (Pakistan), not the UTC
        // day - in the evening those differ by several hours.
        var dayStartUtc = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local).ToUniversalTime();

        var logs = _database.GetRecentAccessLogs(1000)
            .Where(l => l.TimestampUtc >= dayStartUtc)
            .ToList();

        // Sub control rooms count only their own slice of the day.
        if (request.Scope is { IsUnscoped: false })
            logs = logs.Where(l => request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId)).ToList();

        int eventsToday = logs.Count;
        int knownToday = logs.Count(l => l.IsMatch && l.PersonId.HasValue);
        int unknownToday = logs.Count(l => !l.IsMatch);

        // Blacklist alerts are watchlist hits, not every Reject
        // (liveness failures and deactivated persons also Reject).
        int blacklistToday = logs.Count(l =>
            l.IsMatch && l.Category == PersonCategory.Blacklist);

        int enrolled = request.Scope is { IsUnscoped: false }
            ? _database.GetPersons().Count(p => request.Scope!.AllowsPerson(p.Id))
            : _database.GetPersons().Count();

        // Embeddings stay a global system stat - it describes the AI
        // gallery, not any control room's slice of it.
        int embeddings = _database.LoadActiveEmbeddings().Count();

        return Task.FromResult(new DashboardStatsDto(
            eventsToday,
            knownToday,
            unknownToday,
            blacklistToday,
            enrolled,
            embeddings
        ));
    }
}
