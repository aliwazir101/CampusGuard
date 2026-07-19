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
    int ActiveEmbeddings,
    int TotalMovementsToday = 0,
    int EntriesToday = 0,
    int ExitsToday = 0,
    int GrantedToday = 0,
    int ExceptionsToday = 0,
    int FaceToday = 0,
    int CardToday = 0,
    int BarcodeToday = 0,
    int AnprToday = 0,
    int VisitorToday = 0,
    int DeniedToday = 0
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
        // "Today" means the local campus calendar day, converted once to UTC
        // for the persisted event timestamps.
        var localDayStart = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local);
        var dayStartUtc = localDayStart.ToUniversalTime();
        var dayEndUtc = localDayStart.AddDays(1).ToUniversalTime();

        var accessLogs = _database.GetAccessLogsInRange(dayStartUtc, dayEndUtc).ToList();

        var plateEvents = _database.GetPlateEventsInRange(dayStartUtc, dayEndUtc).ToList();

        if (request.Scope is { IsUnscoped: false })
        {
            accessLogs = accessLogs
                .Where(l => request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId))
                .ToList();
            plateEvents = plateEvents
                .Where(p => request.Scope!.AllowsPlateEvent(p.CameraId))
                .ToList();
        }

        var persons = _database.GetPersons().ToDictionary(p => p.Id);

        int eventsToday = accessLogs.Count;
        int knownToday = accessLogs.Count(l => l.IsMatch && l.PersonId.HasValue);
        int unknownToday = accessLogs.Count(l => !l.IsMatch);
        int blacklistToday = accessLogs.Count(l =>
            l.IsMatch && l.Category == PersonCategory.Blacklist);

        int totalMovements = accessLogs.Count + plateEvents.Count;
        int entries = accessLogs.Count(l => IsEntry(l.Direction)) + plateEvents.Count(p => IsEntry(p.Direction));
        int exits = accessLogs.Count(l => IsExit(l.Direction)) + plateEvents.Count(p => IsExit(p.Direction));
        int granted = accessLogs.Count(IsGranted) + plateEvents.Count(IsGranted);
        int exceptions = totalMovements - granted;
        int denied = accessLogs.Count(l => l.Decision.Equals("Reject", StringComparison.OrdinalIgnoreCase)) +
            plateEvents.Count(p => p.Decision.Equals("Reject", StringComparison.OrdinalIgnoreCase));

        int faceToday = 0;
        int cardToday = 0;
        int barcodeToday = 0;
        int visitorToday = 0;

        foreach (var log in accessLogs)
        {
            switch (ResolveAccessMethod(log.CameraId, log.PersonId, persons))
            {
                case "CARD": cardToday++; break;
                case "BARCODE": barcodeToday++; break;
                case "VISITOR": visitorToday++; break;
                default: faceToday++; break;
            }
        }

        int enrolled = request.Scope is { IsUnscoped: false }
            ? persons.Values.Count(p => request.Scope!.AllowsPerson(p.Id))
            : persons.Count;

        int embeddings = _database.CountActiveEmbeddings();

        return Task.FromResult(new DashboardStatsDto(
            eventsToday,
            knownToday,
            unknownToday,
            blacklistToday,
            enrolled,
            embeddings,
            totalMovements,
            entries,
            exits,
            granted,
            exceptions,
            faceToday,
            cardToday,
            barcodeToday,
            plateEvents.Count,
            visitorToday,
            denied
        ));
    }

    private static bool IsEntry(string? direction) =>
        !string.IsNullOrWhiteSpace(direction) &&
        direction.Contains("entry", StringComparison.OrdinalIgnoreCase);

    private static bool IsExit(string? direction) =>
        !string.IsNullOrWhiteSpace(direction) &&
        direction.Contains("exit", StringComparison.OrdinalIgnoreCase);

    private static bool IsGranted(CampusGuard.Core.Domain.Entities.AccessLog log) =>
        log.IsMatch &&
        !log.Category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase) &&
        log.Decision.Equals("Grant", StringComparison.OrdinalIgnoreCase);

    private static bool IsGranted(CampusGuard.Core.Domain.Entities.PlateEvent plate) =>
        !plate.Category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase) &&
        plate.Decision.Equals("Grant", StringComparison.OrdinalIgnoreCase);

    private static string ResolveAccessMethod(
        string? sourceId,
        int? personId,
        IReadOnlyDictionary<int, CampusGuard.Core.Domain.Entities.Person> persons)
    {
        var source = sourceId ?? string.Empty;
        if (source.Contains("barcode", StringComparison.OrdinalIgnoreCase) ||
            source.Contains("qr", StringComparison.OrdinalIgnoreCase))
            return "BARCODE";

        if (source.Contains("rfid", StringComparison.OrdinalIgnoreCase) ||
            source.Contains("card", StringComparison.OrdinalIgnoreCase) ||
            source.Contains("uhf", StringComparison.OrdinalIgnoreCase))
            return "CARD";

        if (personId.HasValue && persons.TryGetValue(personId.Value, out var person) &&
            person.PersonType.Equals("Visitor", StringComparison.OrdinalIgnoreCase))
            return "VISITOR";

        return "FACE";
    }
}
