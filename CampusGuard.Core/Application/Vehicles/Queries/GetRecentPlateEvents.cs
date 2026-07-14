using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Vehicles.Queries;

public record PlateEventDto(
    int Id,
    DateTime TimestampLocal,
    string PlateText,
    string CameraId,
    double Score,
    string Category,
    string Decision,
    string? ClipFile,
    // Trailing optional so older positional call sites keep compiling.
    string Direction = "Entry"
);

public record GetRecentPlateEventsQuery(int Count = 50, UserScope? Scope = null) : IRequest<List<PlateEventDto>>;

public class GetRecentPlateEventsQueryHandler : IRequestHandler<GetRecentPlateEventsQuery, List<PlateEventDto>>
{
    private readonly IFaceDatabase _database;

    public GetRecentPlateEventsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PlateEventDto>> Handle(GetRecentPlateEventsQuery request, CancellationToken cancellationToken)
    {
        // Scoped callers over-fetch, filter by camera, then trim (plate
        // events have no person link, so camera is the whole scope).
        bool scoped = request.Scope is { IsUnscoped: false };
        int fetch = scoped ? Math.Max(request.Count * 10, 500) : request.Count;

        IEnumerable<Domain.Entities.PlateEvent> events = _database.GetRecentPlateEvents(fetch);

        if (scoped)
        {
            events = events
                .Where(e => request.Scope!.AllowsPlateEvent(e.CameraId))
                .Take(request.Count);
        }

        // Unlike AccessLogDto, no Person lookup is needed here - plate
        // events (M11) only ever get persisted for watchlist hits, and a
        // plate isn't linked to a Person record the way a face match is.
        var list = events.Select(e => new PlateEventDto(
            e.Id,
            e.TimestampUtc.ToLocalTime(),
            e.PlateText,
            e.CameraId,
            e.Score,
            e.Category,
            e.Decision,
            e.ClipFile,
            e.Direction
        )).ToList();

        return Task.FromResult(list);
    }
}
