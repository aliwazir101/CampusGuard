using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Vehicles.Queries;

public record VehiclePersonOptionDto(
    int Id,
    string Name,
    string RegistrationNo,
    string PersonType,
    string Status);

public record RegisteredVehicleDto(
    int Id,
    string Plate,
    string PlateKey,
    string OwnershipType,
    int? OwnerPersonId,
    string OwnerName,
    string OwnerRegistrationNo,
    string Department,
    string VehicleType,
    string MakeModel,
    string Color,
    string RegistrationNumber,
    DateTime ValidFromLocal,
    DateTime ValidUntilLocal,
    string StoredStatus,
    string EffectiveStatus,
    string SecurityCategory,
    string AllowedGates,
    string Notes,
    string CreatedBy,
    DateTime CreatedLocal,
    string UpdatedBy,
    DateTime UpdatedLocal);

public record RegisteredVehicleDirectoryDto(
    List<RegisteredVehicleDto> Vehicles,
    List<VehiclePersonOptionDto> People);

public record GetRegisteredVehicleDirectoryQuery()
    : IRequest<RegisteredVehicleDirectoryDto>;

public class GetRegisteredVehicleDirectoryQueryHandler
    : IRequestHandler<
        GetRegisteredVehicleDirectoryQuery,
        RegisteredVehicleDirectoryDto>
{
    private readonly IFaceDatabase _database;

    public GetRegisteredVehicleDirectoryQueryHandler(
        IFaceDatabase database)
    {
        _database = database;
    }

    public Task<RegisteredVehicleDirectoryDto> Handle(
        GetRegisteredVehicleDirectoryQuery request,
        CancellationToken cancellationToken)
    {
        var people = _database
            .GetPersons()
            .OrderBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(person => person.RegistrationNo, StringComparer.OrdinalIgnoreCase)
            .Select(person => new VehiclePersonOptionDto(
                person.Id,
                person.Name,
                person.RegistrationNo,
                person.PersonType,
                person.Status))
            .ToList();

        var peopleById = people.ToDictionary(person => person.Id);
        DateTime utcNow = DateTime.UtcNow;

        var vehicles = _database
            .GetRegisteredVehicles()
            .OrderBy(vehicle => vehicle.PlateKey, StringComparer.Ordinal)
            .Select(vehicle =>
            {
                peopleById.TryGetValue(
                    vehicle.OwnerPersonId ?? 0,
                    out var owner);

                string effectiveStatus =
                    RegisteredVehicleRules.EffectiveStatus(
                        new RegisteredVehicleSnapshot(
                            vehicle.Status,
                            vehicle.ValidUntilUtc),
                        utcNow);

                return new RegisteredVehicleDto(
                    vehicle.Id,
                    vehicle.Plate,
                    vehicle.PlateKey,
                    vehicle.OwnershipType,
                    vehicle.OwnerPersonId,
                    owner?.Name ?? "",
                    owner?.RegistrationNo ?? "",
                    vehicle.Department,
                    vehicle.VehicleType,
                    vehicle.MakeModel,
                    vehicle.Color,
                    vehicle.RegistrationNumber,
                    vehicle.ValidFromUtc.Date,
                    vehicle.ValidUntilUtc.Date,
                    vehicle.Status,
                    effectiveStatus,
                    vehicle.SecurityCategory,
                    vehicle.AllowedGates,
                    vehicle.Notes,
                    vehicle.CreatedBy,
                    vehicle.CreatedUtc.ToLocalTime(),
                    vehicle.UpdatedBy,
                    vehicle.UpdatedUtc.ToLocalTime());
            })
            .ToList();

        return Task.FromResult(
            new RegisteredVehicleDirectoryDto(
                vehicles,
                people));
    }
}
