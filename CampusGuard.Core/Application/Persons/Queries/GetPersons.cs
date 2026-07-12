using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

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

public record GetPersonsQuery : IRequest<List<PersonDto>>;

public class GetPersonsQueryHandler : IRequestHandler<GetPersonsQuery, List<PersonDto>>
{
    private readonly IFaceDatabase _database;

    public GetPersonsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PersonDto>> Handle(GetPersonsQuery request, CancellationToken cancellationToken)
    {
        var persons = _database.GetPersons();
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
