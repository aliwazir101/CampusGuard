using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P2: the People list is paged, filtered, sorted and counted by the
/// database (SQLite and the Mock here; PostgreSQL shares the SQL builder and
/// is checked by its source, as the suite has no PostgreSQL server).
/// </summary>
public class UiPlanP2PeopleQueryTests
{
    // 60 people: 36 Staff, 18 Student, 6 Visitor. Every 10th has no photo,
    // the others 1..4; #5 and #25 on the watchlist, #15 VIP; #7 and #47
    // inactive; #9 and #49 expired (#49 stored with a local-time offset).
    private sealed class World : IDisposable
    {
        public IFaceDatabase Db { get; }
        public List<int> Ids { get; } = new();
        public string? DbPath { get; }
        private readonly string? _root;
        private readonly SqliteFaceDatabase? _file;

        public World(bool sqlite)
        {
            if (sqlite)
            {
                _root = TestTempRoot.NewDirectory("P2-people");
                DbPath = Path.Combine(_root, "people.db");
                _file = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, DbPath);
                Db = _file;
            }
            else
            {
                var mock = new MockFaceDatabase();
                // The Mock's three demo people go, with their photos and marks
                // (its DeletePerson does not cascade as the real databases do).
                foreach (var seeded in mock.GetPersons().Select(p => p.Id).ToList())
                {
                    mock.DeletePerson(seeded);
                    mock.DeleteWatchlistEntriesForPerson(seeded);
                }
                foreach (var embedding in mock.LoadActiveEmbeddings().Select(e => e.Id).ToList())
                    mock.DeleteFaceEmbedding(embedding);
                Db = mock;
            }

            int vip = Db.GetWatchlists().Single(w => w.Name == "VIP").Id;
            int blacklist = Db.GetWatchlists().Single(w => w.Name == "Blacklist").Id;
            DateTime now = DateTime.UtcNow;

            for (int i = 1; i <= 60; i++)
            {
                string type = i % 10 < 6 ? "Staff" : i % 10 < 9 ? "Student" : "Visitor";
                DateTime validTo = i == 9 ? now.AddDays(-2)
                    : i == 49 ? now.AddDays(-1).ToLocalTime()
                    : now.AddYears(4);
                int id = Db.SavePerson(new Person
                {
                    RegistrationNo = $"P2-{i:000}",
                    Name = $"Person {(char)('A' + (i * 7) % 26)}{i:000}",
                    PersonType = type,
                    CampusId = 1,
                    DepartmentId = 1,
                    Status = i is 7 or 47 ? "Inactive" : "Active",
                    ValidFrom = now.AddHours(-1000 + i),
                    ValidTo = validTo,
                    CreatedUtc = now.AddHours(-1000 + i)
                });
                Ids.Add(id);

                int photos = i % 10 == 0 ? 0 : (i % 4) + 1;
                if (photos > 0)
                {
                    int profile = Db.SaveFaceProfile(new FaceProfile { PersonId = id, EnrollQualityScore = 0.9, IsDefault = true, CreatedUtc = now });
                    for (int p = 0; p < photos; p++)
                    {
                        Db.SaveFaceEmbedding(new FaceEmbedding
                        {
                            ProfileId = profile, ModelId = 1, SourceFile = $"p{p}.jpg", FileSha256 = $"{i:000}{p}",
                            Embedding = new float[128], CreatedUtc = now
                        });
                    }
                }

                if (i is 5 or 25) Db.SaveWatchlistEntry(new WatchlistEntry { WatchlistId = blacklist, PersonId = id });
                if (i == 15) Db.SaveWatchlistEntry(new WatchlistEntry { WatchlistId = vip, PersonId = id });
            }
        }

        public int Id(int number) => Ids[number - 1];

        public void Dispose()
        {
            _file?.Dispose();
            if (_root != null) TestTempRoot.TryDelete(_root);
        }
    }

    private static Task<PersonsPageDto> Page(IFaceDatabase db, GetPersonsPageQuery query) =>
        new GetPersonsPageQueryHandler(db).Handle(query, CancellationToken.None);

    private static Task<PersonCountsDto> Counts(IFaceDatabase db, GetPersonCountsQuery query) =>
        new GetPersonCountsQueryHandler(db).Handle(query, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePage_IsCutByTheDatabase_WithTheTotal_AndAPagePastTheEndShowsTheLast(bool sqlite)
    {
        using var w = new World(sqlite);

        var first = await Page(w.Db, new GetPersonsPageQuery(PageSize: 25));
        Assert.Equal(60, first.Total);
        Assert.Equal(25, first.Items.Count);
        Assert.Equal((1, 1, 25, 3), (first.Page, first.First, first.Last, first.PageCount));

        var names = first.Items.Select(r => r.Name).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), names);

        var third = await Page(w.Db, new GetPersonsPageQuery(Page: 3, PageSize: 25));
        Assert.Equal(10, third.Items.Count);
        Assert.Equal((51, 60), (third.First, third.Last));

        var past = await Page(w.Db, new GetPersonsPageQuery(Page: 9, PageSize: 25));
        Assert.Equal(3, past.Page);
        Assert.Equal(third.Items.Select(r => r.Id), past.Items.Select(r => r.Id));

        var all = new List<int>();
        for (int page = 1; page <= 3; page++)
            all.AddRange((await Page(w.Db, new GetPersonsPageQuery(Page: page))).Items.Select(r => r.Id));
        Assert.Equal(60, all.Distinct().Count());

        // Rows per page are 25, 50 or 100; anything else is 25.
        Assert.Equal(50, (await Page(w.Db, new GetPersonsPageQuery(PageSize: 50))).Items.Count);
        Assert.Equal(25, (await Page(w.Db, new GetPersonsPageQuery(PageSize: 7))).PageSize);
        Assert.Equal(60, (await Page(w.Db, new GetPersonsPageQuery(PageSize: 100))).Items.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhotoCounts_Categories_AndStatuses_ComeFromTheDatabase(bool sqlite)
    {
        using var w = new World(sqlite);
        var rows = (await Page(w.Db, new GetPersonsPageQuery(PageSize: 100))).Items.ToDictionary(r => r.Id);

        Assert.Equal(0, rows[w.Id(10)].PhotoCount);
        Assert.Equal(2, rows[w.Id(1)].PhotoCount);
        Assert.Equal(4, rows[w.Id(3)].PhotoCount);
        Assert.Equal("Blacklist", rows[w.Id(5)].Category);
        Assert.Equal("VIP", rows[w.Id(15)].Category);
        Assert.Equal("Normal", rows[w.Id(1)].Category);

        DateTime now = DateTime.UtcNow;
        Assert.Equal(PersonPageStatus.Inactive, PersonPageStatus.Of(rows[w.Id(7)].Status, rows[w.Id(7)].ValidTo, now));
        Assert.Equal(PersonPageStatus.Expired, PersonPageStatus.Of(rows[w.Id(9)].Status, rows[w.Id(9)].ValidTo, now));
        Assert.Equal(PersonPageStatus.Expired, PersonPageStatus.Of(rows[w.Id(49)].Status, rows[w.Id(49)].ValidTo, now));
        Assert.Equal(PersonPageStatus.Active, PersonPageStatus.Of(rows[w.Id(1)].Status, rows[w.Id(1)].ValidTo, now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Filters_Search_AndSorts_AreTheDatabases(bool sqlite)
    {
        using var w = new World(sqlite);

        Assert.Equal(18, (await Page(w.Db, new GetPersonsPageQuery(PersonType: "student"))).Total);
        Assert.Equal(6, (await Page(w.Db, new GetPersonsPageQuery(NeedsPhotos: true))).Total);
        Assert.Equal(2, (await Page(w.Db, new GetPersonsPageQuery(Category: "Watchlist"))).Total);
        Assert.Equal(2, (await Page(w.Db, new GetPersonsPageQuery(Category: "Blacklist"))).Total);
        Assert.Equal(1, (await Page(w.Db, new GetPersonsPageQuery(Category: "VIP"))).Total);
        Assert.Equal(57, (await Page(w.Db, new GetPersonsPageQuery(Category: "Normal"))).Total);
        Assert.Equal(2, (await Page(w.Db, new GetPersonsPageQuery(Status: "Inactive"))).Total);
        Assert.Equal(2, (await Page(w.Db, new GetPersonsPageQuery(Status: "Expired"))).Total);
        Assert.Equal(56, (await Page(w.Db, new GetPersonsPageQuery(Status: "Active"))).Total);

        // Filters combine, as the old Type / Category / Status lists did.
        var studentsWithoutPhotos = await Page(w.Db, new GetPersonsPageQuery(PersonType: "Student", NeedsPhotos: true));
        Assert.All(studentsWithoutPhotos.Items, r => Assert.Equal(("Student", 0), (r.PersonType, r.PhotoCount)));

        // Search on name or ID number, case-insensitive.
        var byNumber = await Page(w.Db, new GetPersonsPageQuery(Search: "p2-02"));
        Assert.Equal(10, byNumber.Total);
        Assert.Equal(w.Id(20), (await Page(w.Db, new GetPersonsPageQuery(Search: "P2-020"))).Items.Single().Id);
        Assert.Equal(60, (await Page(w.Db, new GetPersonsPageQuery(Search: "person"))).Total);

        var photos = (await Page(w.Db, new GetPersonsPageQuery(Sort: "photos", Descending: true, PageSize: 100))).Items;
        Assert.Equal(photos.Select(r => r.PhotoCount).OrderByDescending(c => c), photos.Select(r => r.PhotoCount));

        var types = (await Page(w.Db, new GetPersonsPageQuery(Sort: "type", PageSize: 100))).Items;
        Assert.Equal(new[] { "Staff", "Student", "Visitor" }, types.Select(r => r.PersonType).Distinct());

        var newest = (await Page(w.Db, new GetPersonsPageQuery(Sort: "newest", Descending: true))).Items;
        Assert.Equal(w.Id(60), newest[0].Id);

        var expiry = (await Page(w.Db, new GetPersonsPageQuery(Sort: "expiry"))).Items;
        Assert.Equal(new[] { w.Id(9), w.Id(49) }, expiry.Take(2).Select(r => r.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCounts_FeedTheSummaryAndTheChips_PerType_UnderTheSearch(bool sqlite)
    {
        using var w = new World(sqlite);

        var counts = await Counts(w.Db, new GetPersonCountsQuery());
        Assert.Equal((60, 54, 6, 2, 1, 56, 2, 2),
            (counts.Total, counts.Ready, counts.NeedPhotos, counts.Watchlist, counts.Vip, counts.Active, counts.Inactive, counts.Expired));
        Assert.Equal(new[] { "Staff", "Student", "Visitor" }, counts.Types.Select(t => t.PersonType));
        Assert.Equal(36, counts.For("Staff").Total);
        Assert.Equal(18, counts.For("student").Total);
        Assert.Equal(60, counts.For(null).Total);

        // Each chip's number is what a click on it shows.
        foreach (var type in counts.Types)
        {
            Assert.Equal(type.Total, (await Page(w.Db, new GetPersonsPageQuery(PersonType: type.PersonType))).Total);
            Assert.Equal(type.NeedPhotos, (await Page(w.Db, new GetPersonsPageQuery(PersonType: type.PersonType, NeedsPhotos: true))).Total);
            Assert.Equal(type.Watchlist, (await Page(w.Db, new GetPersonsPageQuery(PersonType: type.PersonType, Category: "Watchlist"))).Total);
            Assert.Equal(type.Inactive, (await Page(w.Db, new GetPersonsPageQuery(PersonType: type.PersonType, Status: "Inactive"))).Total);
        }

        var searched = await Counts(w.Db, new GetPersonCountsQuery(Search: "P2-00"));
        Assert.Equal(9, searched.Total);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AScopedAccount_SeesOnlyItsPeople_AndNobodyWhenNoneIsAssigned(bool sqlite)
    {
        using var w = new World(sqlite);
        var scope = new UserScope(isUnscoped: false, cameraNames: new[] { "Main Gate" }, personIds: new[] { w.Id(1), w.Id(10), w.Id(5) });

        var page = await Page(w.Db, new GetPersonsPageQuery(Scope: scope));
        Assert.Equal(new[] { w.Id(1), w.Id(5), w.Id(10) }.OrderBy(i => i), page.Items.Select(r => r.Id).OrderBy(i => i));
        Assert.Equal(3, (await Counts(w.Db, new GetPersonCountsQuery(Scope: scope))).Total);

        var nobody = new UserScope(isUnscoped: false, cameraNames: new[] { "Main Gate" }, personIds: Array.Empty<int>());
        Assert.Equal(0, (await Page(w.Db, new GetPersonsPageQuery(Scope: nobody))).Total);
        Assert.Empty((await Counts(w.Db, new GetPersonCountsQuery(Scope: nobody))).Types);

        Assert.Equal(60, (await Page(w.Db, new GetPersonsPageQuery(Scope: UserScope.Unscoped))).Total);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnePersonsActivity_IsNewestFirst_SplitsSightingsFromEntries_AndLeavesTestRowsOut(bool sqlite)
    {
        using var w = new World(sqlite);
        int person = w.Id(11); // not 1..3: the Mock keeps demo sightings for its old ids
        DateTime now = DateTime.UtcNow;

        void Log(int minutesAgo, string camera, string classification, bool simulated = false, int? who = null) =>
            w.Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = now.AddMinutes(-minutesAgo), PersonId = who ?? person, CameraId = camera, Similarity = 0.8,
                IsMatch = true, Direction = classification == EventClassification.Access ? "Entry" : "Unknown",
                Decision = "Granted", Category = "Normal", EventClassification = classification,
                VerificationLevel = "Unverified", IsSimulated = simulated
            });

        Log(30, "Main Gate", EventClassification.Observation);
        Log(5, "Library", EventClassification.Observation);
        Log(1, "Test camera", EventClassification.Observation, simulated: true);
        Log(10, "Gate A", EventClassification.Access);
        Log(2, "Main Gate", EventClassification.Observation, who: w.Id(12));

        var handler = new GetPersonActivityQueryHandler(w.Db);
        var activity = await handler.Handle(new GetPersonActivityQuery(person), CancellationToken.None);

        Assert.Equal(new[] { "Library", "Main Gate" }, activity.Sightings.Select(r => r.CameraId));
        Assert.Equal("Gate A", Assert.Single(activity.Entries).CameraId);
        Assert.Equal("Library", activity.LastSeen!.CameraId);

        var outside = new UserScope(isUnscoped: false, cameraNames: new[] { "Main Gate" }, personIds: new[] { w.Id(12) });
        Assert.Same(PersonActivityDto.Empty, await handler.Handle(new GetPersonActivityQuery(person, Scope: outside), CancellationToken.None));
    }

    [Fact]
    public void OnePersonsActivity_ReadsOnlyThatPersonsRows_ThroughItsIndex()
    {
        using var w = new World(sqlite: true);
        using var connection = new SqliteConnection($"Data Source={w.DbPath};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN SELECT Id FROM AccessLogs WHERE PersonId = 1 AND EventClassification = 'Access' " +
                          "AND IsSimulated = 0 ORDER BY TimestampUtc DESC, Id DESC LIMIT 10;";
        var plan = new List<string>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) plan.Add(reader.GetString(3));

        Assert.Contains(plan, line => line.Contains("IX_AccessLogs_PersonId", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN AccessLogs", StringComparison.Ordinal) && !line.Contains("INDEX"));
    }

    [Fact]
    public void PostgreSql_UsesTheSameSqlBuilder_WithItsOwnDialect_AndOnlyParameters()
    {
        string pg = Source("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");
        Assert.Contains("PersonPageStore.GetPage(conn, request, postgres: true)", pg);
        Assert.Contains("PersonPageStore.GetTallies(conn, search, nowUtc, allowedPersonIds, postgres: true)", pg);
        Assert.Contains("PersonPageStore.GetRecentForPerson(conn, personId, eventClassification, limit, postgres: true)", pg);

        string sqlite = Source("CampusGuard.Infrastructure", "Persistence", "SqliteFaceDatabase.cs");
        Assert.Contains("PersonPageStore.GetPage(_connection, request, postgres: false)", sqlite);

        string store = Source("CampusGuard.Infrastructure", "Persistence", "PersonPageStore.cs");
        Assert.Contains("\"p.ValidTo < @now\"", store);
        Assert.Contains("POSITION(LOWER(@search) IN LOWER(p.Name))", store);
        Assert.Contains("\"LOWER(Name)\"", store);
        Assert.Contains("LIMIT @take OFFSET @skip", store);
        Assert.Contains("(postgres ? \"FALSE\" : \"0\")", store);

        // Every value the user can type goes in as a parameter, never into the SQL text.
        foreach (string value in new[] { "token", "request.PersonType", "request.Category", "eventClassification" })
            Assert.DoesNotMatch(new Regex(@"\{" + Regex.Escape(value)), store);
        Assert.Contains("values.Add((\"search\", token))", store);

        // No face vector is read for the list: a grouped count only.
        Assert.DoesNotContain("Embedding,", store);
        Assert.Contains("COUNT(fe.Id) AS Photos", store);
    }

    private static string Source(params string[] parts)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "CampusGuard.slnx")))
            dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("solution root not found");
        return File.ReadAllText(Path.Combine(new[] { dir }.Concat(parts).ToArray()));
    }
}
