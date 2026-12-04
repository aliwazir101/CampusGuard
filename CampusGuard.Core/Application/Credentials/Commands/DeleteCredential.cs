using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Credentials.Commands;

[RequiresRole(AccessControl.Operator)]
public record DeleteCredentialCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Credential(Id);
}

public class DeleteCredentialCommandHandler : IRequestHandler<DeleteCredentialCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeleteCredentialCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeleteCredentialCommand request, CancellationToken cancellationToken)
    {
        var target = _database.GetCredentials().FirstOrDefault(c => c.Id == request.Id);
        if (target == null)
            return Task.FromResult(false);

        _database.DeleteCredential(request.Id);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "CredentialDeleted",
            Target = CampusGuard.Core.Application.Audit.AuditText.CredentialLabel(target.Type, target.CredentialId),
            Details = $"type={target.Type}, person={(target.PersonId?.ToString() ?? "unassigned")}"
        });

        return Task.FromResult(true);
    }
}
