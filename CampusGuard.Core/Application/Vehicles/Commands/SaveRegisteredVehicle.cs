using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Vehicles.Commands;

[RequiresRole(AccessControl.Admin)]
public record SaveRegisteredVehicleCommand(
    int Id,
    string Plate,
    string OwnershipType,
    int? OwnerPersonId,
    string Department,
    string VehicleType,
    string MakeModel,
    string Color,
    string RegistrationNumber,
    DateTime ValidFromLocal,
    DateTime ValidUntilLocal,
    string Status,
    string SecurityCategory,
    string AllowedGates,
    string Notes,
    string Username) : IRequest<int>, IAuthorizedRequest;

public class SaveRegisteredVehicleCommandHandler
    : IRequestHandler<SaveRegisteredVehicleCommand, int>
{
    private readonly IFaceDatabase _database;

    public SaveRegisteredVehicleCommandHandler(
        IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(
        SaveRegisteredVehicleCommand request,
        CancellationToken cancellationToken)
    {
        string plateKey =
            RegisteredVehicleRules.NormalizePlate(
                request.Plate);

        string? ownership =
            RegisteredVehicleRules.CanonicalOwnershipType(
                request.OwnershipType);

        string? vehicleType =
            RegisteredVehicleRules.CanonicalVehicleType(
                request.VehicleType);

        string? status =
            RegisteredVehicleRules.CanonicalStoredStatus(
                request.Status);

        string? security =
            RegisteredVehicleRules.CanonicalSecurityCategory(
                request.SecurityCategory);

        DateTime validFromUtc =
            DateToUtc(request.ValidFromLocal);

        DateTime validUntilUtc =
            DateToUtc(request.ValidUntilLocal);

        string? validationError =
            RegisteredVehicleRules.Validate(
                request.Plate,
                ownership,
                request.OwnerPersonId,
                request.Department,
                vehicleType,
                validFromUtc,
                validUntilUtc,
                status,
                security);

        if (validationError != null)
            throw new ArgumentException(validationError);

        if (request.OwnerPersonId.HasValue &&
            _database.GetPersonById(
                request.OwnerPersonId.Value) == null)
        {
            throw new ArgumentException(
                "The selected owner no longer exists in People.");
        }

        RegisteredVehicle? existing =
            request.Id > 0
                ? _database.GetRegisteredVehicleById(
                    request.Id)
                : null;

        if (request.Id > 0 &&
            existing == null)
        {
            throw new ArgumentException(
                "The registered vehicle no longer exists.");
        }

        RegisteredVehicle? duplicate =
            _database.GetRegisteredVehicleByPlateKey(
                plateKey);

        if (duplicate != null &&
            duplicate.Id != request.Id)
        {
            throw new ArgumentException(
                $"Plate {request.Plate.Trim().ToUpperInvariant()} is already registered.");
        }

        DateTime utcNow = DateTime.UtcNow;
        string username =
            string.IsNullOrWhiteSpace(request.Username)
                ? "unknown"
                : request.Username.Trim();

        var vehicle =
            existing ??
            new RegisteredVehicle
            {
                CreatedBy = username,
                CreatedUtc = utcNow
            };

        vehicle.Plate =
            request.Plate.Trim().ToUpperInvariant();
        vehicle.PlateKey = plateKey;
        vehicle.OwnershipType = ownership!;
        vehicle.OwnerPersonId = request.OwnerPersonId;
        vehicle.Department =
            request.Department?.Trim() ?? "";
        vehicle.VehicleType = vehicleType!;
        vehicle.MakeModel =
            request.MakeModel?.Trim() ?? "";
        vehicle.Color =
            request.Color?.Trim() ?? "";
        vehicle.RegistrationNumber =
            request.RegistrationNumber?.Trim() ?? "";
        vehicle.ValidFromUtc = validFromUtc;
        vehicle.ValidUntilUtc = validUntilUtc;
        vehicle.Status = status!;
        vehicle.SecurityCategory = security!;
        vehicle.AllowedGates =
            request.AllowedGates?.Trim() ?? "";
        vehicle.Notes =
            request.Notes?.Trim() ?? "";
        vehicle.UpdatedBy = username;
        vehicle.UpdatedUtc = utcNow;

        int id = _database.SaveRegisteredVehicle(vehicle);

        if (id <= 0)
            throw new InvalidOperationException(
                "The registered vehicle could not be saved.");

        _database.SaveAuditEntry(
            new AuditEntry
            {
                Username = username,
                Action =
                    request.Id > 0
                        ? "RegisteredVehicleUpdated"
                        : "RegisteredVehicleCreated",
                Target = $"registered-vehicle:{id}",
                Details =
                    $"plateKey={plateKey}; ownership={ownership}; " +
                    $"status={status}; security={security}; " +
                    $"ownerPersonId={request.OwnerPersonId?.ToString() ?? "none"}"
            });

        return Task.FromResult(id);
    }

    private static DateTime DateToUtc(
        DateTime value) =>
        DateTime.SpecifyKind(
            value.Date,
            DateTimeKind.Utc);
}

[RequiresRole(AccessControl.Admin)]
public record SetRegisteredVehicleStatusCommand(
    int Id,
    string Status,
    string Username) : IRequest<bool>, IAuthorizedRequest;

public class SetRegisteredVehicleStatusCommandHandler
    : IRequestHandler<SetRegisteredVehicleStatusCommand, bool>
{
    private readonly IFaceDatabase _database;

    public SetRegisteredVehicleStatusCommandHandler(
        IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(
        SetRegisteredVehicleStatusCommand request,
        CancellationToken cancellationToken)
    {
        string? status =
            RegisteredVehicleRules.CanonicalStoredStatus(
                request.Status);

        if (status == null)
        {
            throw new ArgumentException(
                "Vehicle status is invalid.");
        }

        RegisteredVehicle? vehicle =
            _database.GetRegisteredVehicleById(
                request.Id);

        if (vehicle == null)
            return Task.FromResult(false);

        string username =
            string.IsNullOrWhiteSpace(request.Username)
                ? "unknown"
                : request.Username.Trim();

        string previous = vehicle.Status;
        vehicle.Status = status;
        vehicle.UpdatedBy = username;
        vehicle.UpdatedUtc = DateTime.UtcNow;

        bool saved =
            _database.SaveRegisteredVehicle(vehicle) > 0;

        if (saved)
        {
            _database.SaveAuditEntry(
                new AuditEntry
                {
                    Username = username,
                    Action = "RegisteredVehicleStatusChanged",
                    Target = $"registered-vehicle:{vehicle.Id}",
                    Details =
                        $"plateKey={vehicle.PlateKey}; " +
                        $"from={previous}; to={status}"
                });
        }

        return Task.FromResult(saved);
    }
}
