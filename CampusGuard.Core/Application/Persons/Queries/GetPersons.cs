using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;

namespace CampusGuard.Core.Application.Persons.Queries;

public record PersonDto(
    int Id,
    string RegistrationNo,
    string Name,
    string PersonType,
    string Status,
    DateTime ValidFrom,
    DateTime ValidTo,
    int EmbeddingCount
);

public record GetPersonsQuery(UserScope? Scope = null) : IRequest<List<PersonDto>>;

public class GetPersonsQueryHandler : IRequestHandler<GetPersonsQuery, List<PersonDto>>
{
    private readonly IFaceDatabase _database;

    public GetPersonsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PersonDto>> Handle(GetPersonsQuery request, CancellationToken cancellationToken)
    {
        IEnumerable<Domain.Entities.Person> persons = _database.GetPersons();

        // A sub control room's Database page lists only its own people.
        if (request.Scope is { IsUnscoped: false })
            persons = persons.Where(p => request.Scope!.AllowsPerson(p.Id));

        var embeddings = _database.LoadActiveEmbeddings();

        // Count embeddings per person profile
        var profileMap = embeddings.GroupBy(e => e.ProfileId).ToDictionary(g => g.Key, g => g.Count());
        
        var list = persons.Select(p =>
        {
            var profiles = _database.GetFaceProfiles(p.Id);
            int count = profiles.Sum(prof => profileMap.TryGetValue(prof.Id, out int c) ? c : 0);

            return new PersonDto(
                p.Id,
                p.RegistrationNo,
                p.Name,
                p.PersonType,
                p.Status,
                p.ValidFrom,
                p.ValidTo,
                count
            );
        }).ToList();

        return Task.FromResult(list);
    }
}

/// <summary>
/// Lightweight identity row for assignment lookups. Unlike PersonDto,
/// this deliberately avoids face-profile and embedding work.
/// </summary>
public sealed record PersonLookupDto(
    int Id,
    string RegistrationNo,
    string Name,
    string PersonType,
    string Status);

public sealed record PersonLookupSearchResult(
    IReadOnlyList<PersonLookupDto> Items,
    int TotalMatches);

public sealed record SearchPersonsQuery(
    string SearchText,
    int Limit = 20,
    UserScope? Scope = null) : IRequest<PersonLookupSearchResult>;

public sealed class SearchPersonsQueryHandler
    : IRequestHandler<SearchPersonsQuery, PersonLookupSearchResult>
{
    private readonly IFaceDatabase _database;

    public SearchPersonsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonLookupSearchResult> Handle(
        SearchPersonsQuery request,
        CancellationToken cancellationToken)
    {
        string token = (request.SearchText ?? string.Empty).Trim();

        if (token.Length < 2)
        {
            return Task.FromResult(
                new PersonLookupSearchResult(
                    Array.Empty<PersonLookupDto>(),
                    0));
        }

        int limit = Math.Clamp(request.Limit, 1, 50);
        IReadOnlyCollection<int>? allowedPersonIds =
            request.Scope is { IsUnscoped: false }
                ? request.Scope.PersonIds
                : null;

        if (allowedPersonIds is { Count: 0 })
        {
            return Task.FromResult(
                new PersonLookupSearchResult(
                    Array.Empty<PersonLookupDto>(),
                    0));
        }

        var items = _database
            .SearchPersons(token, limit, allowedPersonIds)
            .Select(ToLookupDto)
            .ToList();

        int totalMatches = _database.CountPersons(
            token,
            allowedPersonIds);

        return Task.FromResult(
            new PersonLookupSearchResult(items, totalMatches));
    }

    private static PersonLookupDto ToLookupDto(
        Domain.Entities.Person person) =>
        new(
            person.Id,
            person.RegistrationNo,
            person.Name,
            person.PersonType,
            person.Status);
}

public sealed record GetPersonLookupQuery(
    int PersonId,
    UserScope? Scope = null) : IRequest<PersonLookupDto?>;

public sealed class GetPersonLookupQueryHandler
    : IRequestHandler<GetPersonLookupQuery, PersonLookupDto?>
{
    private readonly IFaceDatabase _database;

    public GetPersonLookupQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonLookupDto?> Handle(
        GetPersonLookupQuery request,
        CancellationToken cancellationToken)
    {
        if (
            request.Scope is { IsUnscoped: false } &&
            !request.Scope.AllowsPerson(request.PersonId)
        )
        {
            return Task.FromResult<PersonLookupDto?>(null);
        }

        var person = _database.GetPersonById(request.PersonId);

        return Task.FromResult(
            person == null
                ? null
                : new PersonLookupDto(
                    person.Id,
                    person.RegistrationNo,
                    person.Name,
                    person.PersonType,
                    person.Status));
    }
}

