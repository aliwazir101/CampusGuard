using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Reports.Queries;

public record ReportEventDto(
    int Id,
    DateTime TimestampLocal,
    string EventType,    // "Person" | "Vehicle"
    string Subject,      // PersonName or PlateText
    string SubjectType,  // PersonType or "Vehicle"
    string Category,     // Normal / VIP / Blacklist / Unknown
    double Score,        // Similarity or Plate Score
    string CameraId,
    string Decision,
    string? ClipFile
);

public record GetReportEventsQuery(
    DateTime FromDate,
    DateTime ToDate,
    string? CameraId,
    string? Category,
    string? EventType,
    UserScope? Scope = null
) : IRequest<List<ReportEventDto>>;

/// <summary>
/// Reads directly from IFaceDatabase's date-range methods (a real SQL
/// WHERE clause) rather than fetching a fixed "most recent N" window and
/// filtering in memory - a range that holds more than a few thousand
/// events, or a range that lies entirely outside the most-recent window,
/// both worked correctly regardless of total table size.
/// </summary>
public class GetReportEventsQueryHandler : IRequestHandler<GetReportEventsQuery, List<ReportEventDto>>
{
    private readonly IFaceDatabase _database;

    public GetReportEventsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<ReportEventDto>> Handle(GetReportEventsQuery request, CancellationToken cancellationToken)
    {
        // The date pickers give local calendar dates ("July 12" to "July
        // 14"). The database stores TimestampUtc. Convert the local-day
        // boundaries to a UTC range using the machine's local timezone,
        // rather than comparing local dates against UTC values directly -
        // for Pakistan (UTC+5) a naive comparison would clip up to 5
        // hours off either end of the range.
        var fromLocal = DateTime.SpecifyKind(request.FromDate.Date, DateTimeKind.Local);
        var toLocalExclusive = DateTime.SpecifyKind(request.ToDate.Date.AddDays(1), DateTimeKind.Local);
        var fromUtc = fromLocal.ToUniversalTime();
        var toUtc = toLocalExclusive.ToUniversalTime();

        var list = new List<ReportEventDto>();

        bool wantPerson = string.IsNullOrEmpty(request.EventType) || request.EventType == "All" || request.EventType == "Person";
        bool wantVehicle = string.IsNullOrEmpty(request.EventType) || request.EventType == "All" || request.EventType == "Vehicle";

        if (wantPerson)
        {
            var persons = _database.GetPersons().ToDictionary(p => p.Id);
            var logs = _database.GetAccessLogsInRange(fromUtc, toUtc);

            foreach (var l in logs)
            {
                // Sub control rooms: assigned camera OR assigned person.
                if (request.Scope is { IsUnscoped: false } &&
                    !request.Scope.AllowsAccessEvent(l.CameraId, l.PersonId))
                {
                    continue;
                }

                string name = "Unknown";
                string type = "Visitor";

                if (l.PersonId.HasValue && persons.TryGetValue(l.PersonId.Value, out var p))
                {
                    name = p.Name;
                    type = p.PersonType;
                }
                else if (l.UnknownPersonId.HasValue)
                {
                    name = $"Unknown #{l.UnknownPersonId}";
                }

                list.Add(new ReportEventDto(
                    l.Id,
                    l.TimestampUtc.ToLocalTime(),
                    "Person",
                    name,
                    type,
                    l.Category,
                    l.Similarity,
                    l.CameraId,
                    l.Decision,
                    l.ClipFile
                ));
            }
        }

        if (wantVehicle)
        {
            var plates = _database.GetPlateEventsInRange(fromUtc, toUtc);

            foreach (var p in plates)
            {
                // Plate events scope by camera only (no person link).
                if (request.Scope is { IsUnscoped: false } &&
                    !request.Scope.AllowsPlateEvent(p.CameraId))
                {
                    continue;
                }

                list.Add(new ReportEventDto(
                    p.Id,
                    p.TimestampUtc.ToLocalTime(),
                    "Vehicle",
                    p.PlateText,
                    "Vehicle",
                    p.Category,
                    p.Score,
                    p.CameraId,
                    p.Decision,
                    p.ClipFile
                ));
            }
        }

        var query = list.AsEnumerable();

        if (!string.IsNullOrEmpty(request.CameraId) && !request.CameraId.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => e.CameraId.Equals(request.CameraId, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(request.Category) && !request.Category.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => e.Category.Equals(request.Category, StringComparison.OrdinalIgnoreCase));
        }

        var result = query.OrderByDescending(e => e.TimestampLocal).ToList();
        return Task.FromResult(result);
    }
}
