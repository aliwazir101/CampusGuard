using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Vehicles.Queries;

public record PlateEventDto(
    int Id,
    DateTime TimestampLocal,
    string PlateText,
    string CameraId,
    double Score,
    string Category,
    string Decision,
    string? ClipFile
);

public record GetRecentPlateEventsQuery(int Count = 50) : IRequest<List<PlateEventDto>>;

public class GetRecentPlateEventsQueryHandler : IRequestHandler<GetRecentPlateEventsQuery, List<PlateEventDto>>
{
    private readonly IFaceDatabase _database;

    public GetRecentPlateEventsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PlateEventDto>> Handle(GetRecentPlateEventsQuery request, CancellationToken cancellationToken)
    {
        var events = _database.GetRecentPlateEvents(request.Count);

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
            e.ClipFile
        )).ToList();

        return Task.FromResult(list);
    }
}
