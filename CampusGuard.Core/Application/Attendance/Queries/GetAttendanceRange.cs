using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Attendance.Queries;

/// <summary>One person's presence on one LOCAL calendar day.</summary>
public record AttendanceDayCell(
    DateTime DateLocal,
    bool Present,
    bool Scheduled,
    DateTime? FirstIn,
    DateTime? LastOut,
    int EventsCount,
    bool Late
);

/// <summary>
/// One person's attendance across the whole requested range. Days holds
/// exactly one cell per calendar day, oldest first, so the UI can render
/// a matrix without re-deriving the axis. Aggregates are computed here -
/// single source of truth for every tab and the CSV export.
/// </summary>
public record AttendanceRangeRowDto(
    int PersonId,
    string Name,
    string RegistrationNo,
    string PersonType,
    List<AttendanceDayCell> Days,
    int DaysPresent,
    int LateDays,
    double TotalHours,
    double AvgHoursPerPresentDay
);

/// <summary>
/// Per-person daily attendance over an inclusive LOCAL date range.
/// Built on IFaceDatabase.GetAccessLogsInRange (ONE database call for
/// the whole range) - never on the recent-N window, which silently
/// loses history on a busy site. The range is clamped to MaxRangeDays.
/// </summary>
public record GetAttendanceRangeQuery(
    DateTime FromLocalDate,
    DateTime ToLocalDate,
    UserScope? Scope = null) : IRequest<List<AttendanceRangeRowDto>>;

public class GetAttendanceRangeQueryHandler
    : IRequestHandler<GetAttendanceRangeQuery, List<AttendanceRangeRowDto>>
{
    /// <summary>Inclusive range cap - one semester. Keeps the range
    /// query and the on-screen matrix at a sane size.</summary>
    public const int MaxRangeDays = 92;

    /// <summary>
    /// Kept for compatibility - the single source of truth now lives in
    /// AttendanceRules.LateCutoff (shared with the daily page badge and
    /// every export).
    /// </summary>
    public static readonly TimeSpan LateCutoff = AttendanceRules.LateCutoff;

    private readonly IFaceDatabase _database;

    public GetAttendanceRangeQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AttendanceRangeRowDto>> Handle(
        GetAttendanceRangeQuery request, CancellationToken cancellationToken)
    {
        DateTime from = request.FromLocalDate.Date;
        DateTime to = request.ToLocalDate.Date;
        if (to < from)
            (from, to) = (to, from);
        if ((to - from).TotalDays + 1 > MaxRangeDays)
            to = from.AddDays(MaxRangeDays - 1);

        // Same person-centric scoping as the single-day projection: a
        // sub control room tracks only its assigned people. Presence
        // comes ONLY from formal granted transactions (AttendanceRules).
        var persons = (request.Scope is { IsUnscoped: false }
                ? _database.GetPersons().Where(p => request.Scope!.AllowsPerson(p.Id))
                : _database.GetPersons())
            .Where(p => AttendanceRules.IsAttendancePersonType(p.PersonType))
            .ToList();

        // Local day boundaries -> UTC. GetAccessLogsInRange is
        // from-inclusive / to-EXCLUSIVE, so the upper bound is the
        // midnight AFTER the last requested day.
        DateTime fromUtc = DateTime.SpecifyKind(from, DateTimeKind.Local).ToUniversalTime();
        DateTime toUtcExclusive = DateTime.SpecifyKind(to.AddDays(1), DateTimeKind.Local).ToUniversalTime();

        // Presence = granted formal transactions only (P2b); camera
        // observations are excluded here entirely. FirstIn/LastOut are
        // direction-aware (AttendanceRules), so an entry-only day keeps
        // a null LastOut and claims zero hours.
        // P7b: official attendance is real-only; includeSimulated is
        // spelled out so the guarantee is visible at the call site.
        var byPersonDay = _database.GetAccessLogsInRange(fromUtc, toUtcExclusive, includeSimulated: false)
            .Where(AttendanceRules.IsFormalPresenceEvent)
            .GroupBy(l => (Person: l.PersonId!.Value, Day: l.TimestampUtc.ToLocalTime().Date))
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    FirstIn = AttendanceRules.FirstInUtc(g)?.ToLocalTime(),
                    LastOut = AttendanceRules.LastOutUtc(g)?.ToLocalTime(),
                    Count = g.Count()
                });

        int dayCount = (int)(to - from).TotalDays + 1;

        var rows = new List<AttendanceRangeRowDto>(persons.Count);
        foreach (var p in persons.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var cells = new List<AttendanceDayCell>(dayCount);
            int daysPresent = 0, lateDays = 0;
            double totalHours = 0;

            for (int i = 0; i < dayCount; i++)
            {
                DateTime day = from.AddDays(i);
                bool scheduled = AttendanceRules.IsScheduledAttendanceDay(day);
                if (byPersonDay.TryGetValue((p.Id, day), out var d))
                {
                    bool late = scheduled && AttendanceRules.IsLate(d.FirstIn);
                    daysPresent++;
                    if (late) lateDays++;
                    totalHours += AttendanceRules.PresenceHours(d.FirstIn, d.LastOut);
                    cells.Add(new AttendanceDayCell(day, true, scheduled, d.FirstIn, d.LastOut, d.Count, late));
                }
                else
                {
                    cells.Add(new AttendanceDayCell(day, false, scheduled, null, null, 0, false));
                }
            }

            rows.Add(new AttendanceRangeRowDto(
                p.Id, p.Name, p.RegistrationNo, p.PersonType, cells,
                daysPresent, lateDays,
                Math.Round(totalHours, 2),
                daysPresent > 0 ? Math.Round(totalHours / daysPresent, 2) : 0));
        }

        return Task.FromResult(rows);
    }
}
