using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.Core.Domain.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R1b: the person-roster fingerprint the Worker compares about once a
/// minute, and the coordinator's change check. Synthetic records only.
/// </summary>
public sealed class Rec1PersonRosterStampTests
{
    private static readonly DateTime T0 = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);
    private const string StampPattern = "^[0-9A-F]{64}\\.[0-9A-F]{64}$";

    [Fact]
    public void AfterLoad_TakesPersonsFromBeforeAndWatchlistsFromAfter()
    {
        var persons = new[] { (1, "Alpha", "Active") };
        string before = PersonRosterStamp.Compute(persons, new[] { ("Blacklist", 1) });
        string after = PersonRosterStamp.Compute(new[] { (1, "Renamed", "Active") }, Array.Empty<(string, int)>());

        string kept = PersonRosterStamp.AfterLoad(before, after);
        Assert.Matches(StampPattern, kept);
        // The load's own watchlist correction is not a change afterwards...
        Assert.Equal(kept, PersonRosterStamp.Compute(persons, Array.Empty<(string, int)>()));
        // ...but a person renamed while the load ran still is.
        Assert.NotEqual(kept, after);

        Assert.Equal(string.Empty, PersonRosterStamp.AfterLoad(string.Empty, after));
        Assert.Equal(string.Empty, PersonRosterStamp.AfterLoad(before, string.Empty));
    }

    [Fact]
    public void Compute_DependsOnContentOnly()
    {
        var persons = new[] { (1, "Alpha", "Active"), (2, "Beta", "Inactive") };
        var lists = new[] { ("VIP", 1), ("Blacklist", 2) };
        string stamp = PersonRosterStamp.Compute(persons, lists);

        Assert.Matches(StampPattern, stamp);
        Assert.DoesNotContain("Alpha", stamp);
        Assert.Equal(stamp, PersonRosterStamp.Compute(persons.Reverse(), lists.Reverse()));

        Assert.NotEqual(stamp, PersonRosterStamp.Compute(new[] { (1, "Alpha", "Active") }, lists));              // deleted
        Assert.NotEqual(stamp, PersonRosterStamp.Compute(new[] { (1, "Alpha2", "Active"), (2, "Beta", "Inactive") }, lists)); // renamed
        Assert.NotEqual(stamp, PersonRosterStamp.Compute(new[] { (1, "Alpha", "Active"), (2, "Beta", "Active") }, lists));    // status
        Assert.NotEqual(stamp, PersonRosterStamp.Compute(persons, new[] { ("VIP", 1) }));                         // list removed
        Assert.NotEqual(stamp, PersonRosterStamp.Compute(persons, new[] { ("VIP", 2), ("Blacklist", 1) }));       // lists swapped

        // Field boundaries cannot be shifted to forge an equal stamp.
        Assert.NotEqual(
            PersonRosterStamp.Compute(new[] { (1, "ab", "c") }, Array.Empty<(string, int)>()),
            PersonRosterStamp.Compute(new[] { (1, "a", "bc") }, Array.Empty<(string, int)>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stamp_ChangesWithEveryPersonChangeAndOnlyThen(bool sqlite)
    {
        string root = TestTempRoot.NewDirectory("R1b-stamp");
        SqliteFaceDatabase? file = sqlite
            ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(root, "roster.db"))
            : null;
        try
        {
            IFaceDatabase db = file != null ? file : new MockFaceDatabase();
            if (file != null) Assert.True(file.IsAvailable);

            string empty = db.GetPersonRosterStamp();
            Assert.Matches(StampPattern, empty);
            Assert.Equal(empty, db.GetPersonRosterStamp());

            int id = db.SavePerson(new Person
            {
                Name = "Synthetic Person", RegistrationNo = "R1B-0001", PersonType = "Staff", Status = "Active",
                ValidFrom = T0, ValidTo = T0.AddYears(1)
            });
            Assert.True(id > 0);
            string added = db.GetPersonRosterStamp();
            Assert.NotEqual(empty, added);

            // Something that is not a person record does not move the stamp.
            db.SaveAuditEntry(new AuditEntry { Username = "test", Action = "R1bUnrelated", Target = "none", Details = "none" });
            Assert.Equal(added, db.GetPersonRosterStamp());

            var person = db.GetPersonById(id)!;
            person.Name = "Synthetic Renamed"; db.SavePerson(person);
            string renamed = db.GetPersonRosterStamp();
            Assert.NotEqual(added, renamed);

            person = db.GetPersonById(id)!;
            person.Status = "Inactive"; db.SavePerson(person);
            string inactive = db.GetPersonRosterStamp();
            Assert.NotEqual(renamed, inactive);

            person = db.GetPersonById(id)!;
            person.Name = "Synthetic Person"; person.Status = "Active"; db.SavePerson(person);
            Assert.Equal(added, db.GetPersonRosterStamp()); // content, not history

            int blacklist = db.GetWatchlists().Single(w => w.Name == "Blacklist").Id;
            db.SaveWatchlistEntry(new WatchlistEntry { WatchlistId = blacklist, PersonId = id });
            Assert.NotEqual(added, db.GetPersonRosterStamp());
            db.DeleteWatchlistEntriesForPerson(id);
            Assert.Equal(added, db.GetPersonRosterStamp());

            db.DeletePerson(id);
            Assert.Equal(empty, db.GetPersonRosterStamp());
        }
        finally
        {
            file?.Dispose();
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Postgres_ReadsTheSameRowsThroughTheSameFunction()
    {
        string pg = Source("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");
        string sqlite = Source("CampusGuard.Infrastructure", "Persistence", "SqliteFaceDatabase.cs");
        string mock = Source("CampusGuard.Infrastructure", "Persistence", "MockFaceDatabase.cs");

        foreach (string source in new[] { pg, sqlite })
        {
            Assert.Contains("public string GetPersonRosterStamp()", source);
            Assert.Contains("SELECT Id, Name, Status FROM Persons ORDER BY Id;", source);
            Assert.Contains("\"SELECT w.Name, e.PersonId FROM WatchlistEntries e \" +", source);
            Assert.Contains("\"JOIN Watchlists w ON w.Id = e.WatchlistId ORDER BY w.Name, e.PersonId;\";", source);
            Assert.Contains("PersonRosterStamp.Compute(persons, entries)", source);
        }
        Assert.Contains("if (!IsAvailable) return string.Empty;", Method(pg));
        Assert.Contains("lock (_sync)", Method(pg));
        Assert.Contains("PersonRosterStamp.Compute(persons, entries)", mock);
    }

    [Fact]
    public void Coordinator_AsksOncePerIntervalAndOnlyAChangeReloads()
    {
        int loads = 0, checks = 0; bool changed = false, fail = false;
        var loader = new GalleryReloadCoordinator(
            () => { loads++; return new GalleryHealth(GalleryLoadState.Ready); }, null,
            () => { checks++; if (fail) throw new InvalidOperationException("synthetic"); return changed; });

        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(1, loads); Assert.Equal(0, checks); // the load itself read the roster

        for (int s = 1; s <= 600; s++) loader.Tick(T0.AddSeconds(s), default);
        Assert.Equal(10, checks); Assert.Equal(1, loads); // one cheap question a minute, no reload

        changed = true;
        for (int s = 601; s <= 660; s++) loader.Tick(T0.AddSeconds(s), default);
        Assert.Equal(11, checks); Assert.Equal(2, loads); // reload in the same tick as the "yes"

        changed = false; fail = true;
        for (int s = 661; s <= 900; s++) loader.Tick(T0.AddSeconds(s), default);
        Assert.Equal(2, loads); // a check that cannot answer never reloads
        Assert.True(checks > 11);
    }

    [Fact]
    public void Coordinator_DoesNotAskWhileARetryIsPending()
    {
        int checks = 0;
        var loader = new GalleryReloadCoordinator(
            () => new GalleryHealth(GalleryLoadState.Failed, GalleryFailure.DatabaseUnavailable), null,
            () => { checks++; return true; });
        loader.Request(T0, immediate: true);
        for (int s = 0; s <= 600; s++) loader.Tick(T0.AddSeconds(s), default);
        Assert.Equal(0, checks); // every retry reads the database anyway
    }

    private static string Method(string source)
    {
        int start = source.IndexOf("public string GetPersonRosterStamp()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = source.IndexOf("PersonRosterStamp.Compute(persons, entries)", start, StringComparison.Ordinal);
        Assert.True(end > start);
        return source[start..end];
    }

    private static string Source(params string[] parts)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        string path = parts.Aggregate(current!.FullName, Path.Combine);
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }
}
