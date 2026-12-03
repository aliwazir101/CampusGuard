using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

public class PersonLookupSearchTests
{
    [Fact]
    public async Task Search_is_database_backed_capped_and_reports_total_matches()
    {
        var database = new MockFaceDatabase();

        for (int index = 1; index <= 30; index++)
        {
            database.SavePerson(NewPerson(
                $"U163-{index:000}",
                $"U163 Scale Student {index:000}"));
        }

        var handler = new SearchPersonsQueryHandler(database);
        var result = await handler.Handle(
            new SearchPersonsQuery(
                "U163",
                Limit: 20,
                Scope: UserScope.Unscoped),
            CancellationToken.None);

        Assert.Equal(20, result.Items.Count);
        Assert.Equal(30, result.TotalMatches);
    }

    [Fact]
    public async Task Exact_registration_match_ranks_before_prefix_and_contains_matches()
    {
        var database = new MockFaceDatabase();

        int containsId = database.SavePerson(NewPerson(
            "OTHER-U163-EXACT",
            "Contains Candidate"));

        int prefixId = database.SavePerson(NewPerson(
            "U163-EXACT-02",
            "Prefix Candidate"));

        int exactId = database.SavePerson(NewPerson(
            "U163-EXACT",
            "Exact Candidate"));

        var handler = new SearchPersonsQueryHandler(database);
        var result = await handler.Handle(
            new SearchPersonsQuery(
                "U163-EXACT",
                Limit: 20,
                Scope: UserScope.Unscoped),
            CancellationToken.None);

        Assert.Equal(exactId, result.Items[0].Id);
        Assert.Contains(result.Items, item => item.Id == prefixId);
        Assert.Contains(result.Items, item => item.Id == containsId);
    }

    [Fact]
    public async Task Scoped_search_returns_only_allowed_person_ids()
    {
        var database = new MockFaceDatabase();

        int allowedId = database.SavePerson(NewPerson(
            "U163-SCOPE-01",
            "U163 Scoped Allowed"));

        database.SavePerson(NewPerson(
            "U163-SCOPE-02",
            "U163 Scoped Hidden"));

        var scope = new UserScope(
            isUnscoped: false,
            cameraNames: Array.Empty<string>(),
            personIds: new[] { allowedId });

        var handler = new SearchPersonsQueryHandler(database);
        var result = await handler.Handle(
            new SearchPersonsQuery(
                "U163 Scoped",
                Limit: 20,
                Scope: scope),
            CancellationToken.None);

        PersonLookupDto item = Assert.Single(result.Items);
        Assert.Equal(allowedId, item.Id);
        Assert.Equal(1, result.TotalMatches);
    }

    [Fact]
    public async Task Search_shorter_than_two_characters_does_not_query_directory()
    {
        var database = new MockFaceDatabase();
        var handler = new SearchPersonsQueryHandler(database);

        var result = await handler.Handle(
            new SearchPersonsQuery(
                "A",
                Limit: 20,
                Scope: UserScope.Unscoped),
            CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalMatches);
    }

    [Fact]
    public async Task Exact_person_lookup_respects_scope()
    {
        var database = new MockFaceDatabase();

        int visibleId = database.SavePerson(NewPerson(
            "U163-LOOKUP-01",
            "Visible Identity"));

        int hiddenId = database.SavePerson(NewPerson(
            "U163-LOOKUP-02",
            "Hidden Identity"));

        var scope = new UserScope(
            isUnscoped: false,
            cameraNames: Array.Empty<string>(),
            personIds: new[] { visibleId });

        var handler = new GetPersonLookupQueryHandler(database);

        var visible = await handler.Handle(
            new GetPersonLookupQuery(visibleId, scope),
            CancellationToken.None);

        var hidden = await handler.Handle(
            new GetPersonLookupQuery(hiddenId, scope),
            CancellationToken.None);

        Assert.NotNull(visible);
        Assert.Equal(visibleId, visible!.Id);
        Assert.Null(hidden);
    }

    private static Person NewPerson(
        string registrationNo,
        string name) =>
        new()
        {
            RegistrationNo = registrationNo,
            Name = name,
            PersonType = "Student",
            CampusId = 1,
            DepartmentId = 1,
            Status = "Active",
            ValidFrom = DateTime.UtcNow.Date.AddYears(-1),
            ValidTo = DateTime.UtcNow.Date.AddYears(4),
            CreatedUtc = DateTime.UtcNow
        };
}
