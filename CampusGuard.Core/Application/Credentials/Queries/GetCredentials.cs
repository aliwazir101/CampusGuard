using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Credentials.Queries;

public record CredentialDto(
    int Id,
    string CredentialId,
    string Type,
    int? PersonId,
    string PersonName,
    string Status,
    DateTime ValidFrom,
    DateTime ValidTo,
    string Notes,
    DateTime CreatedUtc);

/// <summary>SEC-1 3b (D13): a scoped account sees credentials of people in its scope.</summary>
public record GetCredentialsQuery(UserScope? Scope = null) : IRequest<List<CredentialDto>>;

public class GetCredentialsQueryHandler : IRequestHandler<GetCredentialsQuery, List<CredentialDto>>
{
    private readonly IFaceDatabase _database;

    public GetCredentialsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<CredentialDto>> Handle(GetCredentialsQuery request, CancellationToken cancellationToken)
    {
        var personNames = _database.GetPersons().ToDictionary(p => p.Id, p => p.Name);

        var list = _database.GetCredentials()
            .Where(c => ScopeRules.IsUnscoped(request.Scope) || ScopeRules.AllowsCredential(request.Scope!, c))
            .Select(c => new CredentialDto(
                c.Id,
                c.CredentialId,
                c.Type,
                c.PersonId,
                c.PersonId.HasValue
                    ? (personNames.TryGetValue(c.PersonId.Value, out var name)
                        ? name
                        : $"Person #{c.PersonId} (deleted)")
                    : "Unassigned",
                c.Status,
                c.ValidFrom,
                c.ValidTo,
                c.Notes,
                c.CreatedUtc))
            .ToList();

        return Task.FromResult(list);
    }
}
