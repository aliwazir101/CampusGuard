using System.Reflection;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R2a.1: a camera template is screened only on current data. Until the
/// Worker's last completed gallery load matches the Enroll folder and the
/// cached templates exactly, the add is refused with one plain message.
/// Synthetic bytes only; the "Worker" here is the recorded scan state.
/// </summary>
public sealed partial class Rec1CameraTemplateTests
{
    private const string UpdatingMessage =
        "The gallery is still updating. Try again in a minute. If this stays, check that the VisionWorker is running.";

    [Fact]
    public void R2a1_Fingerprint_IgnoresOrderAndHashCase_ButSeesEveryChange()
    {
        var files = new[] { (1, "a.jpg", "aa01"), (2, "b.jpg", "BB02") };
        var rows = new[] { (10, "person-00000001/a.jpg", "AA01") };
        string fingerprint = GalleryScanFingerprint.Compute(files, rows);

        Assert.Equal(64, fingerprint.Length);
        Assert.Equal(fingerprint, GalleryScanFingerprint.Compute(files.Reverse(), rows));
        Assert.Equal(fingerprint, GalleryScanFingerprint.Compute(new[] { (2, "b.jpg", "bb02"), (1, "a.jpg", "AA01") }, rows));

        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(files.Append((2, "c.jpg", "CC03")), rows));   // a new photo
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(new[] { (1, "a.jpg", "AA01"), (2, "b.jpg", "BB99") }, rows)); // new bytes
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(files.Take(1), rows));                       // a removed photo
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(files, Array.Empty<(int, string, string)>())); // a row gone
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(files, rows.Append((11, "person-00000002/b.jpg", "BB02"))));
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(
            new[] { (1, "a.jpg", "AA01"), (2, "b.jpg", GalleryScanFingerprint.UnreadableFile) }, rows));    // never matches a real hash
        Assert.NotEqual(fingerprint, GalleryScanFingerprint.Compute(new[] { (1, "a.jpg", "AA01"), (3, "b.jpg", "BB02") }, rows)); // another person
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R2a1_NoCompletedGalleryLoad_RefusesTheAdd_AndScreensNothing(bool sqlite)
    {
        using var w = new World(sqlite) { WorkerCaughtUp = false };
        int log = w.Log("match_r2a1_first.jpg", w.Alice);

        Assert.Equal(GalleryScreeningData.NoCompletedLoad, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);

        var preview = await w.Preview(AccessLogKind, log, w.Alice);
        Assert.Equal(CameraTemplateOutcome.Rejected, preview.Outcome);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, preview.Code);
        Assert.Equal(UpdatingMessage, preview.Message);

        var refused = await w.Add(AccessLogKind, log, w.Alice, confirm: true);
        Assert.False(refused.Added);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, refused.Assessment.Code);
        Assert.Equal(UpdatingMessage, refused.Assessment.Message);
        Assert.Equal(0, w.Evaluator.Calls);                              // nothing was screened at all
        Assert.Null(w.Folder(w.Alice));                                  // nothing was written
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true));
        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateRejected));
        Assert.Contains("reason=GalleryUpdating", audit.Details);

        // Once the Worker has loaded, the same add goes through.
        w.WorkerCaughtUp = true;
        Assert.True((await w.Add(AccessLogKind, log, w.Alice, confirm: true)).Added);
        Assert.Equal(1, w.Evaluator.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R2a1_AnEnrollPhotoTheWorkerHasNotLoaded_RefusesTheAdd(bool sqlite)
    {
        using var w = new World(sqlite);
        string folder = Path.Combine(w.Enroll, EnrollmentFolderIdentity.Build(w.Bob, "Synthetic Bob", PersonCategory.Normal));
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, $"person_{w.Bob}_0.jpg");
        string second = Path.Combine(folder, $"person_{w.Bob}_1.jpg");
        File.WriteAllBytes(first, Bytes("bob photo 0"));
        w.GalleryLoaded();
        Assert.True(GalleryScreeningData.Read(w.Db, w.Enroll).IsCurrent);

        int log = w.Log("match_r2a1_new_photo.jpg", w.Alice);
        w.WorkerCaughtUp = false;

        // A new photo with no cached template yet.
        File.WriteAllBytes(second, Bytes("bob photo 1"));
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Add(AccessLogKind, log, w.Alice)).Assessment.Code);

        // A photo replaced by new bytes under the same name.
        w.GalleryLoaded();
        File.WriteAllBytes(second, Bytes("bob photo 1, taken again"));
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Preview(AccessLogKind, log, w.Alice)).Code);

        // A photo removed.
        w.GalleryLoaded();
        File.Delete(second);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Preview(AccessLogKind, log, w.Alice)).Code);
        Assert.Equal(0, w.Evaluator.Calls);

        w.GalleryLoaded();
        Assert.True((await w.Add(AccessLogKind, log, w.Alice)).Added);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R2a1_TheEvaluatorGetsExactlyTheConfirmedTemplates_AndAChangedCacheRefuses(bool sqlite)
    {
        using var w = new World(sqlite);
        int profile = w.Db.SaveFaceProfile(new FaceProfile { PersonId = w.Bob, EnrollQualityScore = 1, IsDefault = true });
        int row = w.Db.SaveFaceEmbedding(Row(profile, "person-x/bob_0.jpg", "B0"));
        Assert.True(row > 0);

        int first = w.Log("match_r2a1_rows_1.jpg", w.Alice);
        Assert.True((await w.Add(AccessLogKind, first, w.Alice)).Added);
        Assert.Equal(
            w.Db.LoadActiveEmbeddings().Select(r => r.Id).Order(),
            w.Evaluator.LastGallery!.Select(r => r.Id).Order());
        Assert.Contains(w.Evaluator.LastGallery!, r => r.Id == row);

        // A load in progress writes a row the recorded load does not know.
        w.WorkerCaughtUp = false;
        w.GalleryLoaded();
        int extra = w.Db.SaveFaceEmbedding(Row(profile, "person-x/bob_1.jpg", "B1"));
        Assert.True(extra > 0);
        int second = w.Log("match_r2a1_rows_2.jpg", w.Alice);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Add(AccessLogKind, second, w.Alice)).Assessment.Code);

        // ... and one it pruned.
        w.GalleryLoaded();
        w.Db.DeleteFaceEmbedding(row);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Preview(AccessLogKind, second, w.Alice)).Code);
        Assert.Equal(1, w.Evaluator.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R2a1_FoldersTheWorkerHasNotSettled_AreNotCurrent(bool sqlite)
    {
        using var w = new World(sqlite);
        string bob = Path.Combine(w.Enroll, EnrollmentFolderIdentity.Build(w.Bob, "Synthetic Bob", PersonCategory.Normal));
        Directory.CreateDirectory(bob);
        string photo = Path.Combine(bob, $"person_{w.Bob}_0.jpg");
        File.WriteAllBytes(photo, Bytes("bob photo"));
        w.GalleryLoaded();
        int log = w.Log("match_r2a1_folders.jpg", w.Alice);
        w.WorkerCaughtUp = false;

        // A photo that cannot be read cannot be compared.
        using (new FileStream(photo, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(GalleryScreeningData.EnrollNotSettled, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);
            Assert.Equal(CameraTemplateCodes.GalleryUpdating, (await w.Add(AccessLogKind, log, w.Alice)).Assessment.Code);
        }
        Assert.True(GalleryScreeningData.Read(w.Db, w.Enroll).IsCurrent);

        // A name-only folder the Worker has not migrated to a PersonId folder yet.
        string legacy = Path.Combine(w.Enroll, "Synthetic Legacy");
        Directory.CreateDirectory(legacy);
        Assert.Equal(GalleryScreeningData.EnrollNotSettled, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);
        Directory.Delete(legacy);

        // Two folders for one person: the gallery load refuses them.
        string twin = Path.Combine(w.Enroll, EnrollmentFolderIdentity.Build(w.Bob, "Bob again", PersonCategory.Vip));
        Directory.CreateDirectory(twin);
        Assert.Equal(GalleryScreeningData.EnrollNotSettled, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);
        Directory.Delete(twin);

        // A folder of a person who does not exist is ignored, as the load ignores it.
        string orphan = Path.Combine(w.Enroll, EnrollmentFolderIdentity.Build(987654, "Nobody", PersonCategory.Normal));
        Directory.CreateDirectory(orphan);
        File.WriteAllBytes(Path.Combine(orphan, "x.jpg"), Bytes("orphan"));
        Assert.True(GalleryScreeningData.Read(w.Db, w.Enroll).IsCurrent);

        // A person deleted after the load: their photos left the gallery's roster.
        w.Db.DeletePerson(w.Bob);
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(w.Db, w.Enroll).Reason);

        // No Enroll root at all.
        Assert.Equal(GalleryScreeningData.EnrollNotSettled,
            GalleryScreeningData.Read(w.Db, Path.Combine(w.Root, "no-such-enroll")).Reason);
        Assert.Equal(GalleryScreeningData.EnrollNotSettled, GalleryScreeningData.Read(w.Db, " ").Reason);
        Assert.Equal(0, w.Evaluator.Calls);
    }

    [Theory]
    [InlineData("GetGalleryScanState")]
    [InlineData("LoadActiveEmbeddings")]
    [InlineData("GetPersons")]
    public void R2a1_ADatabaseError_IsNotCurrent(string failing)
    {
        using var w = new World(sqlite: false);
        w.GalleryLoaded();
        var db = DispatchProxy.Create<IFaceDatabase, RecognitionFailureTests.FaultDatabase>();
        var fault = (RecognitionFailureTests.FaultDatabase)(object)db;
        fault.Inner = w.Db;
        Assert.True(GalleryScreeningData.Read(db, w.Enroll).IsCurrent);

        fault.FailMethod = failing;
        var data = GalleryScreeningData.Read(db, w.Enroll);
        Assert.False(data.IsCurrent);
        Assert.Equal(GalleryScreeningData.DatabaseUnavailable, data.Reason);
        Assert.Empty(data.Templates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void R2a1_ScanStateStorage_RoundTrips_AndKeepsOneRow(bool sqlite)
    {
        using var w = new World(sqlite);
        Assert.Null(w.Db.GetGalleryScanState());

        var at = new DateTime(2026, 12, 7, 9, 30, 15, DateTimeKind.Utc);
        Assert.True(w.Db.SaveGalleryScanState(new GalleryScanState { Fingerprint = "ab12", FileCount = 3, TemplateCount = 2, CompletedUtc = at }));
        var stored = w.Db.GetGalleryScanState()!;
        Assert.Equal("AB12", stored.Fingerprint);
        Assert.Equal(3, stored.FileCount);
        Assert.Equal(2, stored.TemplateCount);
        Assert.Equal(at, stored.CompletedUtc);
        Assert.Equal(DateTimeKind.Utc, stored.CompletedUtc.Kind);

        // The next load replaces it; a blank fingerprint is never stored.
        Assert.True(w.Db.SaveGalleryScanState(new GalleryScanState { Fingerprint = "CD34", FileCount = 4, TemplateCount = -1, CompletedUtc = at.AddMinutes(1) }));
        Assert.False(w.Db.SaveGalleryScanState(new GalleryScanState { Fingerprint = " ", CompletedUtc = at.AddMinutes(2) }));
        stored = w.Db.GetGalleryScanState()!;
        Assert.Equal("CD34", stored.Fingerprint);
        Assert.Equal(0, stored.TemplateCount);
        Assert.Equal(at.AddMinutes(1), stored.CompletedUtc);

        if (sqlite)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(w.Root, "Data", "facerec.db")};Pooling=False");
            connection.Open();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM GalleryScanState;";
            Assert.Equal(1L, count.ExecuteScalar());
        }
    }

    [Fact]
    public void R2a1_ScanState_IsAdditive_AnOlderSqliteDatabaseGainsTheEmptyTable()
    {
        string root = TestTempRoot.NewDirectory("R2a1-migrate");
        string path = Path.Combine(root, "older.db");
        try
        {
            int person;
            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
                person = db.SavePerson(NewPerson("Synthetic Older", "R2A1-OLD"));

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = "DROP TABLE GalleryScanState;";
                drop.ExecuteNonQuery();
            }

            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
            {
                Assert.True(db.IsAvailable);
                Assert.Equal("Synthetic Older", db.GetPersonById(person)!.Name);
                Assert.Null(db.GetGalleryScanState());                          // "no completed load": refuses
                Assert.True(db.SaveGalleryScanState(new GalleryScanState { Fingerprint = "EF56", CompletedUtc = DateTime.UtcNow }));
                Assert.Equal("EF56", db.GetGalleryScanState()!.Fingerprint);
            }
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void R2a1_Postgres_UsesTheSameScanStateSchemaAndStatements()
    {
        string store = Source("CampusGuard.Infrastructure", "Persistence", "GalleryScanStateStore.cs");
        string pg = Source("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");
        string sqlite = Source("CampusGuard.Infrastructure", "Persistence", "SqliteFaceDatabase.cs");
        string mock = Source("CampusGuard.Infrastructure", "Persistence", "MockFaceDatabase.cs");

        Assert.Equal(1, Count(store, "CREATE TABLE IF NOT EXISTS GalleryScanState ("));
        Assert.Contains("ON CONFLICT (Id) DO UPDATE SET", store);
        Assert.Contains("Schema.Replace(\"{TIME}\", \"TIMESTAMPTZ\")", store);
        Assert.Contains("Schema.Replace(\"{TIME}\", \"TEXT\")", store);
        Assert.DoesNotContain("REFERENCES", store);

        // Added before the plate schema, whose exact tail SEC-1 pins.
        Assert.Contains("GalleryScanStateStore.PostgreSqlSchema + PlateObservationStore.PostgreSqlSchema + AlertPlateEventBackfillSql;", pg);
        Assert.Contains("GalleryScanStateStore.SqliteSchema;", sqlite);

        foreach (var (signature, call) in new[]
                 {
                     ("public bool SaveGalleryScanState(GalleryScanState state)", "GalleryScanStateStore.Save("),
                     ("public GalleryScanState? GetGalleryScanState()", "GalleryScanStateStore.Get(")
                 })
        {
            string pgMethod = Method(pg, signature, call);
            Assert.Contains("if (!IsAvailable) return", pgMethod);
            Assert.Contains("lock (_sync)", pgMethod);
            Assert.Contains("lock (_sync)", Method(sqlite, signature, call));
        }
        Assert.Contains("GalleryScanStateStore.Save(conn, state, postgres: true)", pg);
        Assert.Contains("GalleryScanStateStore.Save(_connection, state, postgres: false)", sqlite);
        Assert.Contains("GalleryScanStateStore.Normalize(state)", mock);
    }

    private static FaceEmbedding Row(int profile, string source, string sha)
    {
        var vector = new float[128];
        vector[0] = 1;
        return new FaceEmbedding { ProfileId = profile, ModelId = 1, SourceFile = source, FileSha256 = sha, Embedding = vector };
    }
}
