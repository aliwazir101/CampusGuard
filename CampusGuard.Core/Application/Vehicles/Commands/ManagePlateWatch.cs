using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Vehicles.Commands;

[RequiresRole(AccessControl.Admin)]
public record AddPlateWatchEntryCommand(
    string Plate,
    string Category,
    string? Notes = null,
    string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

[RequiresRole(AccessControl.Admin)]
public record DeletePlateWatchEntryCommand(
    int Id,
    string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public class AddPlateWatchEntryCommandHandler
    : IRequestHandler<AddPlateWatchEntryCommand, bool>
{
    private readonly IFaceDatabase _database;

    public AddPlateWatchEntryCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(AddPlateWatchEntryCommand request, CancellationToken cancellationToken)
    {
        string? error = PlateWatchRules.Validate(request.Plate, request.Category);
        if (error != null)
            throw new ArgumentException(error);

        string key = PlateWatchRules.Normalize(request.Plate);
        string category = PlateWatchRules.CanonicalCategory(request.Category)!;

        var existing = _database.GetPlateWatchEntries()
            .FirstOrDefault(e => string.Equals(e.PlateKey, key, StringComparison.Ordinal));
        if (existing != null)
            throw new ArgumentException(
                $"Plate '{existing.Plate}' ({existing.Category}) is already on the watchlist.");

        var entry = new PlateWatchEntry
        {
            Plate = request.Plate.Trim().ToUpperInvariant(),
            PlateKey = key,
            Category = category,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            CreatedBy = request.PerformedBy ?? "system",
            CreatedUtc = DateTime.UtcNow
        };

        if (_database.SavePlateWatchEntry(entry) <= 0)
            throw new InvalidOperationException(
                "The database is unavailable - the plate was NOT added.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "PlateWatchAdded",
            Target = $"plate:{key}",
            Details = $"plate={entry.Plate}, category={category}, notes={entry.Notes ?? ""}"
        });

        return Task.FromResult(true);
    }
}

public class DeletePlateWatchEntryCommandHandler
    : IRequestHandler<DeletePlateWatchEntryCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeletePlateWatchEntryCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeletePlateWatchEntryCommand request, CancellationToken cancellationToken)
    {
        var entry = _database.GetPlateWatchEntries()
            .FirstOrDefault(e => e.Id == request.Id)
            ?? throw new ArgumentException("Watchlist entry not found.");

        if (!_database.DeletePlateWatchEntry(request.Id))
            throw new InvalidOperationException(
                "The database is unavailable - the plate was NOT removed.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "PlateWatchRemoved",
            Target = $"plate:{entry.PlateKey}",
            Details = $"plate={entry.Plate}, category={entry.Category}"
        });

        return Task.FromResult(true);
    }
}
