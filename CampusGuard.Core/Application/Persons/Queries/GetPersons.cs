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
