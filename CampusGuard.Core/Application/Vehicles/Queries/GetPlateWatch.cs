using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Vehicles.Queries;

public record PlateWatchEntryDto(
    int Id,
    string Plate,
    string PlateKey,
    string Category,
    string? Notes,
    string CreatedBy,
    DateTime CreatedLocal);

public record GetPlateWatchQuery() : IRequest<List<PlateWatchEntryDto>>;

public class GetPlateWatchQueryHandler
    : IRequestHandler<GetPlateWatchQuery, List<PlateWatchEntryDto>>
{
    private readonly IFaceDatabase _database;

    public GetPlateWatchQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PlateWatchEntryDto>> Handle(
        GetPlateWatchQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetPlateWatchEntries()
            .OrderBy(e => e.Category)
            .ThenBy(e => e.Plate, StringComparer.OrdinalIgnoreCase)
            .Select(e => new PlateWatchEntryDto(
                e.Id,
                e.Plate,
                e.PlateKey,
                e.Category,
                string.IsNullOrWhiteSpace(e.Notes) ? null : e.Notes,
                e.CreatedBy,
                e.CreatedUtc.ToLocalTime()))
            .ToList();

        return Task.FromResult(list);
    }
}
