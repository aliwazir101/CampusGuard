using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Credentials.Queries;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Credentials.Commands;

[RequiresRole(AccessControl.Operator)]
public record SaveCredentialCommand(CredentialDto Credential, string? PerformedBy = null) : IRequest<int>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        (Credential.Id <= 0 || scope.Credential(Credential.Id)) && scope.Person(Credential.PersonId);
}

public class SaveCredentialCommandHandler : IRequestHandler<SaveCredentialCommand, int>
{
    private static readonly string[] ValidTypes = { "RfidCard", "Fob", "QrCode" };
    private static readonly string[] ValidStatuses = { "Active", "Revoked" };

    private readonly IFaceDatabase _database;

    public SaveCredentialCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(SaveCredentialCommand request, CancellationToken cancellationToken)
    {
        var dto = request.Credential;
        string credentialId = (dto.CredentialId ?? "").Trim();

        if (string.IsNullOrWhiteSpace(credentialId))
            throw new ArgumentException("Credential id (the physical card/fob id) is required.");

        if (!ValidTypes.Contains(dto.Type))
            throw new ArgumentException("Type must be RfidCard, Fob or QrCode.");

        if (!ValidStatuses.Contains(dto.Status))
            throw new ArgumentException("Status must be Active or Revoked.");

        if (dto.ValidTo <= dto.ValidFrom)
            throw new ArgumentException("Valid-to must be after valid-from.");

        // One physical credential = one row (lookup is case-insensitive,
        // matching the scan path).
        var existing = _database.GetCredentialByCredentialId(credentialId);
        if (existing != null && existing.Id != dto.Id)
            throw new ArgumentException(
                $"Credential '{credentialId}' is already registered" +
                (existing.PersonId.HasValue ? $" (person #{existing.PersonId})." : "."));

        int id = _database.SaveCredential(new Credential
        {
            Id = dto.Id,
            CredentialId = credentialId,
            Type = dto.Type,
            PersonId = dto.PersonId,
            Status = dto.Status,
            ValidFrom = dto.ValidFrom,
            ValidTo = dto.ValidTo,
            Notes = (dto.Notes ?? "").Trim(),
            CreatedUtc = DateTime.UtcNow // insert path only; updates keep the stored value
        });

        if (id <= 0)
            throw new InvalidOperationException(
                "The database is unavailable - the credential was NOT saved.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = dto.Id == 0 ? "CredentialCreated" : "CredentialUpdated",
            Target = CampusGuard.Core.Application.Audit.AuditText.CredentialLabel(dto.Type, credentialId),
            Details = $"type={dto.Type}, person={(dto.PersonId?.ToString() ?? "unassigned")}, " +
                      $"status={dto.Status}, validTo={dto.ValidTo:yyyy-MM-dd}"
        });

        return Task.FromResult(id);
    }
}
