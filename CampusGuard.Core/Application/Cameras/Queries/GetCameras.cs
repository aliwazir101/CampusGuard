using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Cameras.Queries;

public record CameraDto(
    int Id,
    string Name,
    string Source,
    bool Enabled,
    bool ShowPreview,
    string Direction,
    string Purpose,
    // Trailing optional keeps older positional constructions compiling.
    string OperationalPurpose = "Observation",
    bool IsEntryExitSource = false,
    string AssociatedAccessPointId = "",
    int? RestrictedAreaId = null,
    string DoorControllerId = ""
);

public record GetCamerasQuery() : IRequest<List<CameraDto>>;

public class GetCamerasQueryHandler : IRequestHandler<GetCamerasQuery, List<CameraDto>>
{
    private readonly IFaceDatabase _database;

    public GetCamerasQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<CameraDto>> Handle(GetCamerasQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetCameras()
            .Select(c => new CameraDto(
                c.Id, c.Name, c.Source, c.Enabled, c.ShowPreview, c.Direction, c.Purpose, c.OperationalPurpose, c.IsEntryExitSource, c.AssociatedAccessPointId, c.RestrictedAreaId, c.DoorControllerId))
            .ToList();

        return Task.FromResult(list);
    }
}
