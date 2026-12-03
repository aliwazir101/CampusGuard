using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Attendance.Queries;

public record AttendanceRowDto(
    string Name,
    string RegistrationNo,
    string PersonType,
    bool Present,
    bool Scheduled,
    DateTime? FirstIn,
    DateTime? LastOut,
    int EventsCount,
    int ObservationsCount = 0
);

public record GetAttendanceProjectionQuery(DateTime LocalDay, UserScope? Scope = null) : IRequest<List<AttendanceRowDto>>;

public class GetAttendanceProjectionQueryHandler : IRequestHandler<GetAttendanceProjectionQuery, List<AttendanceRowDto>>
{
    private readonly IFaceDatabase _database;

    public GetAttendanceProjectionQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AttendanceRowDto>> Handle(GetAttendanceProjectionQuery request, CancellationToken cancellationToken)
    {
        // Attendance is person-centric: a sub control room tracks only
        // its assigned people. Presence itself comes ONLY from formal
        // granted transactions (AttendanceRules) - camera sightings are
        // surfaced separately and never count.
        var persons = (request.Scope is { IsUnscoped: false }
                ? _database.GetPersons().Where(p => request.Scope!.AllowsPerson(p.Id))
                : _database.GetPersons())
            .Where(p => AttendanceRules.IsAttendancePersonType(p.PersonType))
            .ToList();

        // Define day range in UTC
        var dayStartLocal = request.LocalDay.Date;
        var dayEndLocal = dayStartLocal.AddDays(1);

        // GetAccessLogsInRange is from-inclusive / to-EXCLUSIVE. The true
        // range query (never a recent-N window) keeps HISTORICAL days
        // correct on a busy site - recent-N silently drops older events
        // once traffic outgrows the window.
        var fromUtc = DateTime.SpecifyKind(dayStartLocal, DateTimeKind.Local).ToUniversalTime();
        var toUtc = DateTime.SpecifyKind(dayEndLocal, DateTimeKind.Local).ToUniversalTime();

        // ONE range call; split it by the AttendanceRules taxonomy.
        // Presence = granted formal transactions only (P2b). Camera
        // sightings are counted separately for honest context and NEVER
        // create presence. FirstIn/LastOut are direction-aware: a person
        // who badged in but never out shows FirstIn with a null LastOut.
        // P7b: official attendance is real-only; includeSimulated is
        // spelled out so the guarantee is visible at the call site.
        var dayLogs = _database.GetAccessLogsInRange(fromUtc, toUtc, includeSimulated: false)
            .Where(l => l.PersonId.HasValue)
            .ToList();

        var formalByPerson = dayLogs
            .Where(AttendanceRules.IsFormalPresenceEvent)
            .GroupBy(l => l.PersonId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var sightingsByPerson = dayLogs
            .Where(AttendanceRules.IsCameraSighting)
            .GroupBy(l => l.PersonId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        bool scheduled = AttendanceRules.IsScheduledAttendanceDay(dayStartLocal);

        var list = persons.Select(p =>
        {
            bool present = formalByPerson.TryGetValue(p.Id, out var events);
            sightingsByPerson.TryGetValue(p.Id, out int sightings);

            return new AttendanceRowDto(
                p.Name,
                p.RegistrationNo,
                p.PersonType,
                present,
                scheduled,
                present ? AttendanceRules.FirstInUtc(events!)?.ToLocalTime() : null,
                present ? AttendanceRules.LastOutUtc(events!)?.ToLocalTime() : null,
                present ? events!.Count : 0,
                sightings
            );
        }).ToList();

        return Task.FromResult(list);
    }
}
