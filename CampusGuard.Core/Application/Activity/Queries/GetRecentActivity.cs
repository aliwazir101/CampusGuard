using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Vehicles.Queries;

namespace CampusGuard.Core.Application.Activity.Queries;

/// <summary>
/// One unified shape for both a face-recognition event and a plate-
/// recognition event, so the dashboard can show everything that
/// happened - a person AND a vehicle - as one chronological feed
/// instead of two separate pages.
/// </summary>
public record ActivityEventDto(
    int Id,
    DateTime TimestampLocal,
    string EventType,    // "Face" | "Plate"
    string Subject,      // PersonName (face) or PlateText (plate)
    string SubjectType,  // PersonType (face) or "Vehicle" (plate)
    string Category,     // Normal, VIP, Blacklist, Unknown
    bool IsMatch,         // known face, or a plate (plates only ever appear here as watchlist hits, per M11 - always true)
    double Score,         // face Similarity or plate detection Score
    string CameraId,
    string Direction,     // Entry/Exit for faces; "-" for plates (no direction concept)
    string Decision,
    string? ClipFile,
    bool AccessAuthorityRevoked = false,
    string EventClassification = "Observation",
    string ObservationSource = ""
)
{
    public string AuthorityStatus => EventType == "Plate" ? PlateObservationAuthority.Status(ObservationSource)
        : AccessAuthorityProjection.Status(AccessAuthorityRevoked, EventClassification);
    public string DecisionDisplay => EventType == "Plate" ? PlateObservationAuthority.Display(Decision, ObservationSource) : AccessAuthorityRevoked
        ? $"Stored decision: {Decision} · {AuthorityStatus}" : Decision;
}

public record GetRecentActivityQuery(int Count = 25, UserScope? Scope = null) : IRequest<List<ActivityEventDto>>;

/// <summary>
/// Orchestrates the two existing, already-proven queries (faces, plates)
/// rather than duplicating any database access - calls each through the
/// same dispatcher, maps both into the unified shape, and merges by time.
/// </summary>
public class GetRecentActivityQueryHandler : IRequestHandler<GetRecentActivityQuery, List<ActivityEventDto>>
{
    private readonly IMediator _mediator;

    public GetRecentActivityQueryHandler(IMediator mediator)
    {
        _mediator = mediator;
    }

    public async Task<List<ActivityEventDto>> Handle(GetRecentActivityQuery request, CancellationToken cancellationToken)
    {
        var faceEvents = await _mediator.Send(new GetRecentAccessLogsQuery(request.Count, request.Scope), cancellationToken);
        var plateEvents = await _mediator.Send(new GetRecentPlateEventsQuery(request.Count, request.Scope), cancellationToken);

        var merged = new List<ActivityEventDto>(faceEvents.Count + plateEvents.Count);

        merged.AddRange(faceEvents.Select(f => new ActivityEventDto(
            f.Id,
            f.TimestampLocal,
            "Face",
            f.PersonName,
            f.PersonType,
            f.Category,
            f.IsMatch,
            f.Similarity,
            f.CameraId,
            f.Direction,
            f.Decision,
            f.ClipFile,
            f.AccessAuthorityRevoked,
            f.EventClassification
        )));

        merged.AddRange(plateEvents.Select(p => new ActivityEventDto(
            p.Id,
            p.TimestampLocal,
            "Plate",
            p.PlateText,
            "Vehicle",
            p.Category,
            true,
            p.Score,
            p.CameraId,
            p.Direction,
            p.Decision,
            p.ClipFile,
            EventClassification: p.EventClassification,
            ObservationSource: p.ObservationSource
        )));

        return merged
            .OrderByDescending(e => e.TimestampLocal)
            .Take(request.Count)
            .ToList();
    }
}
