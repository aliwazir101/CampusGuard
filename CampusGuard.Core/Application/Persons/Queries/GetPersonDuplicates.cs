using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Queries;

/// <summary>One person in a "Records to fix" list (UI-PLAN P3).</summary>
public sealed record PersonRef(int Id, string Name, string RegistrationNo);

/// <summary>Records that share one value: an ID number, a name, or a stored photo.</summary>
public sealed record PersonGroup(string Key, IReadOnlyList<PersonRef> People);

/// <summary>
/// UI-PLAN P3: the people an account sees (light rows, no face work) and the ID
/// numbers and names that more than one of them carries. One read of the Persons
/// table, for the People header's "Records to fix (n)" and the Records to fix view,
/// which no longer read every stored face vector (GetPersonsQuery) to find them.
/// </summary>
public sealed record PersonDuplicatesDto(
    IReadOnlyList<PersonRef> People,
    IReadOnlyList<PersonGroup> SameIdNumber,
    IReadOnlyList<PersonGroup> SameName)
{
    public static PersonDuplicatesDto Empty { get; } = new([], [], []);
}

/// <summary>A scoped account sees only its assigned people, and nobody when none is assigned.</summary>
public sealed record GetPersonDuplicatesQuery(UserScope? Scope = null) : IRequest<PersonDuplicatesDto>;

public sealed class GetPersonDuplicatesQueryHandler : IRequestHandler<GetPersonDuplicatesQuery, PersonDuplicatesDto>
{
    private readonly IFaceDatabase _database;

    public GetPersonDuplicatesQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonDuplicatesDto> Handle(GetPersonDuplicatesQuery request, CancellationToken cancellationToken)
    {
        IEnumerable<Domain.Entities.Person> persons = _database.GetPersons();

        if (request.Scope is { IsUnscoped: false })
            persons = persons.Where(p => request.Scope!.AllowsPerson(p.Id));

        var people = persons
            .Select(p => new PersonRef(p.Id, p.Name ?? "", p.RegistrationNo ?? ""))
            .ToList();

        return Task.FromResult(new PersonDuplicatesDto(
            people,
            PersonDuplicateGroups.SameIdNumber(people),
            PersonDuplicateGroups.SameName(people)));
    }
}

/// <summary>
/// The "Records to fix" groups, as the People page has always formed them: the same
/// value after trimming, letter case ignored, carried by two or more records.
/// </summary>
public static class PersonDuplicateGroups
{
    public static IReadOnlyList<PersonGroup> SameIdNumber(IEnumerable<PersonRef> people) =>
        people
            .Where(person => !string.IsNullOrWhiteSpace(person.RegistrationNo))
            .GroupBy(person => person.RegistrationNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PersonGroup(
                group.Key,
                group.OrderBy(person => person.Name, StringComparer.OrdinalIgnoreCase).ThenBy(person => person.Id).ToList()))
            .ToList();

    public static IReadOnlyList<PersonGroup> SameName(IEnumerable<PersonRef> people) =>
        people
            .Where(person => !string.IsNullOrWhiteSpace(person.Name))
            .GroupBy(person => person.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PersonGroup(
                group.Key,
                group.OrderBy(person => person.RegistrationNo, StringComparer.OrdinalIgnoreCase).ThenBy(person => person.Id).ToList()))
            .ToList();

    /// <summary>
    /// Records whose stored photo (the one /enrollment-photo/{id} shows) is the same
    /// file, by its fingerprint. Only people the account sees are listed.
    /// </summary>
    public static IReadOnlyList<PersonGroup> SamePhoto(
        IEnumerable<EnrollmentPhotoFingerprint> fingerprints,
        IEnumerable<PersonRef> people)
    {
        var byId = people.GroupBy(person => person.Id).ToDictionary(group => group.Key, group => group.First());

        return fingerprints
            .GroupBy(fingerprint => fingerprint.Sha256, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .Select(fingerprint => byId.TryGetValue(fingerprint.PersonId, out var person) ? person : null)
                .OfType<PersonRef>()
                .DistinctBy(person => person.Id)
                .OrderBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(person => person.Id)
                .ToList())
            .Where(members => members.Count > 1)
            .OrderBy(members => members[0].Name, StringComparer.OrdinalIgnoreCase)
            .Select((members, index) => new PersonGroup($"Stored photo {index + 1}", members))
            .ToList();
    }
}
