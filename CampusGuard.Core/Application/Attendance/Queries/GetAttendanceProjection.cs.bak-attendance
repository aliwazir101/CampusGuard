using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Attendance.Queries;

public record AttendanceRowDto(
    string Name,
    string RegistrationNo,
    string PersonType,
    bool Present,
    DateTime? FirstIn,
    DateTime? LastOut,
    int EventsCount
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
        // its assigned people (presence still counts events from EVERY
        // camera - an assigned person is visible wherever they appear).
        var persons = request.Scope is { IsUnscoped: false }
            ? _database.GetPersons().Where(p => request.Scope!.AllowsPerson(p.Id)).ToList()
            : _database.GetPersons().ToList();

        // Define day range in UTC
        var dayStartLocal = request.LocalDay.Date;
        var dayEndLocal = dayStartLocal.AddDays(1);

        var logs = _database.GetRecentAccessLogs(5000)
            .Where(l => l.IsMatch && l.PersonId.HasValue)
            .Where(l => {
                var local = l.TimestampUtc.ToLocalTime();
                return local >= dayStartLocal && local < dayEndLocal;
            })
            .GroupBy(l => l.PersonId!.Value)
            .ToDictionary(
                g => g.Key,
                g => new {
                    FirstIn = g.Min(l => l.TimestampUtc).ToLocalTime(),
                    LastOut = g.Max(l => l.TimestampUtc).ToLocalTime(),
                    Count = g.Count()
                }
            );

        var list = persons.Select(p =>
        {
            bool present = logs.TryGetValue(p.Id, out var data);

            return new AttendanceRowDto(
                p.Name,
                p.RegistrationNo,
                p.PersonType,
                present,
                present ? data!.FirstIn : null,
                present ? data!.LastOut : null,
                present ? data!.Count : 0
            );
        }).ToList();

        return Task.FromResult(list);
    }
}
