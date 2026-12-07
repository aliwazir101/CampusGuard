using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R2a: a face from a camera event becomes a template of a person.
/// No real faces anywhere: the quality maths runs on fixed landmark sets, the
/// decisions on a fake evaluator's numbers, and the "snapshots" are a few
/// synthetic bytes or flat grey images.
/// </summary>
public sealed partial class Rec1CameraTemplateTests
{
    private const string AccessLogKind = FaceTemplateSourceKinds.AccessLog;
    private const string UnknownKind = FaceTemplateSourceKinds.Unknown;
    private const string Admin = "admin.one";

    // ------------------------------------------------------------ quality maths

    private static readonly CameraTemplateQualityLimits Limits = new();

    /// <summary>Roll 0, yaw 0, pitch 0.5: eyes 40 apart, nose under their middle, mouth 40 below.</summary>
    internal static TemplateLandmark[] Frontal() => new TemplateLandmark[]
    {
        new(40, 40), new(80, 40), new(60, 60), new(50, 80), new(70, 80)
    };

    private static CameraTemplateMeasurement Measured(
        int size = 160, double detection = 0.95, double sharpness = 120, TemplateLandmark[]? landmarks = null) =>
        new(size, detection, sharpness, landmarks ?? Frontal());

    [Fact]
    public void Quality_ScoreIsTheDocumentedWeightedSum()
    {
        // size 100/200, sharpness 75/150, detection (0.9-0.5)/0.5, frontal pose.
        var result = CameraTemplateQuality.Assess(Measured(100, 0.9, 75), Limits);

        Assert.True(result.IsAcceptable);
        Assert.Empty(result.Issues);
        Assert.Equal(69.5, result.Score);            // 100 * (0.30*0.5 + 0.25*0.5 + 0.15*0.8 + 0.30*1)
        Assert.Equal(0, result.Pose!.RollDegrees, 6);
        Assert.Equal(0, result.Pose.YawRatio, 6);
        Assert.Equal(0.5, result.Pose.PitchRatio, 6);

        Assert.Equal(100, CameraTemplateQuality.Assess(Measured(400, 1.0, 900), Limits).Score);
        Assert.True(CameraTemplateQuality.Assess(Measured(180), Limits).Score >
                    CameraTemplateQuality.Assess(Measured(120), Limits).Score);
        Assert.True(CameraTemplateQuality.Assess(Measured(sharpness: 140), Limits).Score >
                    CameraTemplateQuality.Assess(Measured(sharpness: 60), Limits).Score);
    }

    [Fact]
    public void Quality_ArcFaceReferencePoints_AreFrontal()
    {
        // The published 112x112 alignment reference: a frontal face by definition.
        var pose = CameraTemplateQuality.EstimatePose(new TemplateLandmark[]
        {
            new(38.2946, 51.6963), new(73.5318, 51.5014), new(56.0252, 71.7366),
            new(41.5493, 92.3655), new(70.7299, 92.2041)
        })!;

        Assert.InRange(pose.RollDegrees, -1, 1);
        Assert.InRange(pose.YawRatio, -0.02, 0.02);
        Assert.InRange(pose.PitchRatio, 0.47, 0.52);
    }

    [Theory]
    [InlineData(79, 0.95, 120, CameraTemplateQuality.FaceTooSmall)]
    [InlineData(160, 0.79, 120, CameraTemplateQuality.LowDetectionScore)]
    [InlineData(160, 0.95, 24.9, CameraTemplateQuality.Blurred)]
    [InlineData(160, double.NaN, 120, CameraTemplateQuality.LowDetectionScore)]
    public void Quality_RejectsBelowEachLimit_AndAcceptsAtIt(int size, double detection, double sharpness, string code)
    {
        var rejected = CameraTemplateQuality.Assess(Measured(size, detection, sharpness), Limits);
        Assert.False(rejected.IsAcceptable);
        Assert.Equal(code, Assert.Single(rejected.Issues).Code);

        Assert.True(CameraTemplateQuality.Assess(Measured(80, 0.80, 25), Limits).IsAcceptable);
    }

    [Fact]
    public void Quality_PoseLimits_OnFixedLandmarkSets()
    {
        string Only(TemplateLandmark[] points)
        {
            var result = CameraTemplateQuality.Assess(Measured(landmarks: points), Limits);
            Assert.False(result.IsAcceptable);
            return Assert.Single(result.Issues).Code;
        }

        // Head tilted 30 degrees: every point rotated about the eye middle.
        Assert.Equal(CameraTemplateQuality.HeadTilted, Only(Rotate(Frontal(), 30)));
        Assert.True(CameraTemplateQuality.Assess(Measured(landmarks: Rotate(Frontal(), 15)), Limits).IsAcceptable);
        Assert.Equal(15, CameraTemplateQuality.EstimatePose(Rotate(Frontal(), 15))!.RollDegrees, 3);

        // Nose 12 px to the side of the eye middle = 0.30 of the eye distance.
        var turned = Frontal(); turned[2] = new(72, 60);
        Assert.Equal(CameraTemplateQuality.TurnedSideways, Only(turned));
        var slightlyTurned = Frontal(); slightlyTurned[2] = new(68, 60);       // 0.20
        Assert.True(CameraTemplateQuality.Assess(Measured(landmarks: slightlyTurned), Limits).IsAcceptable);

        // Nose at 0.80 (down) and 0.20 (up) of the way from the eyes to the mouth.
        var down = Frontal(); down[2] = new(60, 72);
        var up = Frontal(); up[2] = new(60, 48);
        var downResult = CameraTemplateQuality.Assess(Measured(landmarks: down), Limits);
        var upResult = CameraTemplateQuality.Assess(Measured(landmarks: up), Limits);
        Assert.Equal(CameraTemplateQuality.LookingUpOrDown, Assert.Single(downResult.Issues).Code);
        Assert.Contains("looking down", downResult.Issues[0].Message);
        Assert.Contains("looking up", Assert.Single(upResult.Issues).Message);

        // Whichever eye the detector lists first, the pose is the same.
        var swapped = Frontal(); (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
        Assert.Equal(CameraTemplateQuality.EstimatePose(Frontal()), CameraTemplateQuality.EstimatePose(swapped));
    }

    [Fact]
    public void Quality_UnusableLandmarks_AndSeveralReasonsAtOnce()
    {
        Assert.Null(CameraTemplateQuality.EstimatePose(Frontal().Take(4).ToArray()));
        var broken = Frontal(); broken[2] = new(double.NaN, 60);
        Assert.Null(CameraTemplateQuality.EstimatePose(broken));
        var upsideDown = Frontal(); upsideDown[3] = new(50, 10); upsideDown[4] = new(70, 10);
        Assert.Null(CameraTemplateQuality.EstimatePose(upsideDown));

        var noLandmarks = CameraTemplateQuality.Assess(Measured(landmarks: Array.Empty<TemplateLandmark>()), Limits);
        Assert.Equal(CameraTemplateQuality.LandmarksUnusable, Assert.Single(noLandmarks.Issues).Code);
        Assert.Null(noLandmarks.Pose);

        var several = CameraTemplateQuality.Assess(Measured(60, 0.95, 10), Limits);
        Assert.Equal(new[] { CameraTemplateQuality.FaceTooSmall, CameraTemplateQuality.Blurred },
            several.Issues.Select(i => i.Code));
        Assert.True(several.Score > 0);              // the score is still shown with the reasons
    }

    [Fact]
    public void Quality_MessagesDoNotDependOnTheMachineCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var result = CameraTemplateQuality.Assess(Measured(detection: 0.79), Limits);
            Assert.Contains("0.79", result.Issues[0].Message);
            Assert.Contains("0.80", result.Issues[0].Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Limits_ComeFromTheOptions_AndTheThresholdCannotBeSwitchedOff()
    {
        var options = new RecognitionOptions();
        Assert.Equal(80, options.CameraTemplateMinFacePx);
        Assert.Equal(5, options.CameraTemplateMaxPerPerson);
        Assert.Equal(0.42, options.CameraTemplateSimilarityThreshold);
        Assert.Equal(new CameraTemplateQualityLimits(80, 25, 0.80), CameraTemplateQualityLimits.From(options));

        options.ReviewThreshold = 0.47;
        Assert.Equal(0.47, options.CameraTemplateSimilarityThreshold);
        options.ReviewThreshold = 0;                 // review band off: the camera-template checks stay on
        Assert.Equal(0.42, options.CameraTemplateSimilarityThreshold);
    }

    // ------------------------------------------------------------------ storage

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Storage_RoundTripsEveryField_AndARemovedTemplateKeepsItsRow(bool sqlite)
    {
        using var w = new World(sqlite);
        var added = new DateTime(2026, 12, 7, 9, 30, 15, 123, DateTimeKind.Utc);

        int cameraRow = w.Db.SaveFaceTemplateSource(new FaceTemplateSource
        {
            PersonId = w.Alice, SourceKey = "person-00000001/person_1_cam_x.jpg", FileSha256 = "abcdef0123",
            Origin = FaceTemplateOrigins.Camera, CameraId = w.GateA, CameraName = "Gate A",
            SourceEventKind = AccessLogKind, SourceEventId = 77, QualityScore = 81.5, FaceSizePx = 132,
            Sharpness = 96.25, DetectionScore = 0.93, AddedBy = new string('a', 150), AddedUtc = added
        });
        int photoRow = w.Db.SaveFaceTemplateSource(new FaceTemplateSource
        {
            PersonId = w.Alice, SourceKey = "person-00000001/person_1_0.jpg", FileSha256 = "FF00",
            Origin = FaceTemplateOrigins.Photo, AddedBy = Admin, AddedUtc = added.AddMinutes(1)
        });
        Assert.True(cameraRow > 0);
        Assert.True(photoRow > cameraRow);

        var rows = w.Db.GetFaceTemplateSources(w.Alice);
        Assert.Equal(new[] { cameraRow, photoRow }, rows.Select(r => r.Id));
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Bob));

        var camera = rows[0];
        Assert.Equal(w.Alice, camera.PersonId);
        Assert.Equal("person-00000001/person_1_cam_x.jpg", camera.SourceKey);
        Assert.Equal("ABCDEF0123", camera.FileSha256);               // stored upper-case, like the embedding cache
        Assert.Equal(FaceTemplateOrigins.Camera, camera.Origin);
        Assert.Equal(w.GateA, camera.CameraId);
        Assert.Equal("Gate A", camera.CameraName);
        Assert.Equal(AccessLogKind, camera.SourceEventKind);
        Assert.Equal(77, camera.SourceEventId);
        Assert.Equal(81.5, camera.QualityScore);
        Assert.Equal(132, camera.FaceSizePx);
        Assert.Equal(96.25, camera.Sharpness);
        Assert.Equal(0.93, camera.DetectionScore);
        Assert.Equal(new string('a', 100), camera.AddedBy);          // bounded identically everywhere
        Assert.Equal(added, camera.AddedUtc);
        Assert.Equal(DateTimeKind.Utc, camera.AddedUtc.Kind);
        Assert.False(camera.IsRemoved);

        var photo = rows[1];
        Assert.Equal(FaceTemplateOrigins.Photo, photo.Origin);
        Assert.Null(photo.CameraId);
        Assert.Null(photo.SourceEventId);
        Assert.Null(photo.QualityScore);
        Assert.Equal("", photo.CameraName);

        var removedAt = added.AddHours(1);
        Assert.True(w.Db.MarkFaceTemplateSourceRemoved(cameraRow, Admin, "RemovedByAdministrator", removedAt));
        Assert.False(w.Db.MarkFaceTemplateSourceRemoved(cameraRow, Admin, "again", removedAt));   // already removed
        Assert.False(w.Db.MarkFaceTemplateSourceRemoved(9999, Admin, "missing", removedAt));

        Assert.Equal(new[] { photoRow }, w.Db.GetFaceTemplateSources(w.Alice).Select(r => r.Id));
        Assert.Equal(2, w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true).Count);
        var removed = w.Db.GetFaceTemplateSourceById(cameraRow)!;
        Assert.True(removed.IsRemoved);
        Assert.Equal(removedAt, removed.RemovedUtc);
        Assert.Equal(Admin, removed.RemovedBy);
        Assert.Equal("RemovedByAdministrator", removed.RemovedReason);
        Assert.Null(w.Db.GetFaceTemplateSourceById(9999));

        // An incomplete row is refused, not stored half-empty.
        Assert.Equal(-1, w.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = 0, SourceKey = "k", FileSha256 = "AA" }));
        Assert.Equal(-1, w.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = w.Alice, SourceKey = " ", FileSha256 = "AA" }));
        Assert.Equal(-1, w.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = w.Alice, SourceKey = "k", FileSha256 = "" }));

        // The history survives the person (soft reference).
        w.Db.DeletePerson(w.Alice);
        Assert.Equal(2, w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true).Count);
    }

    [Fact]
    public void Storage_IsAdditive_AnOlderSqliteDatabaseGainsTheEmptyTable()
    {
        string root = TestTempRoot.NewDirectory("R2a-migrate");
        string path = Path.Combine(root, "older.db");
        try
        {
            int person;
            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
            {
                person = db.SavePerson(NewPerson("Synthetic Older", "R2A-OLD"));
                db.SaveFaceTemplateSource(new FaceTemplateSource
                {
                    PersonId = person, SourceKey = "k", FileSha256 = "AA", Origin = FaceTemplateOrigins.Photo, AddedBy = Admin
                });
            }

            // What a database from before R2a looks like: no such table.
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = "DROP TABLE FaceTemplateSources;";
                drop.ExecuteNonQuery();
            }

            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
            {
                Assert.True(db.IsAvailable);
                Assert.Equal("Synthetic Older", db.GetPersonById(person)!.Name);       // nothing else touched
                Assert.Empty(db.GetFaceTemplateSources(person, includeRemoved: true));  // origin not recorded
                Assert.True(db.SaveFaceTemplateSource(new FaceTemplateSource
                {
                    PersonId = person, SourceKey = "k2", FileSha256 = "BB", Origin = FaceTemplateOrigins.Camera, AddedBy = Admin
                }) > 0);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var index = connection.CreateCommand();
                index.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='IX_FaceTemplateSources_Person';";
                Assert.Equal(1L, index.ExecuteScalar());
            }
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Postgres_UsesTheSameSchemaAndStatementsAsSqlite()
    {
        string store = Source("CampusGuard.Infrastructure", "Persistence", "FaceTemplateSourceStore.cs");
        string pg = Source("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");
        string sqlite = Source("CampusGuard.Infrastructure", "Persistence", "SqliteFaceDatabase.cs");
        string mock = Source("CampusGuard.Infrastructure", "Persistence", "MockFaceDatabase.cs");

        // One schema text, two dialects, additive (IF NOT EXISTS), no foreign key.
        Assert.Equal(1, Count(store, "CREATE TABLE IF NOT EXISTS FaceTemplateSources ("));
        Assert.Contains("CREATE INDEX IF NOT EXISTS IX_FaceTemplateSources_Person", store);
        Assert.Contains(".Replace(\"{ID}\", \"SERIAL PRIMARY KEY\")", store);
        Assert.Contains(".Replace(\"{REAL}\", \"DOUBLE PRECISION\")", store);
        Assert.Contains(".Replace(\"{TIME}\", \"TIMESTAMPTZ\")", store);
        Assert.Contains(".Replace(\"{ID}\", \"INTEGER PRIMARY KEY AUTOINCREMENT\")", store);
        Assert.DoesNotContain("REFERENCES", store);
        foreach (string column in new[]
                 {
                     "PersonId INTEGER NOT NULL", "SourceKey TEXT NOT NULL", "FileSha256 TEXT NOT NULL", "Origin TEXT NOT NULL",
                     "CameraId INTEGER NULL", "CameraName TEXT NOT NULL", "SourceEventKind TEXT NOT NULL", "SourceEventId INTEGER NULL",
                     "QualityScore {REAL} NULL", "FaceSizePx INTEGER NULL", "Sharpness {REAL} NULL", "DetectionScore {REAL} NULL",
                     "AddedBy TEXT NOT NULL", "AddedUtc {TIME} NOT NULL", "RemovedUtc {TIME} NULL", "RemovedBy TEXT NOT NULL",
                     "RemovedReason TEXT NOT NULL"
                 })
            Assert.Contains(column, store);

        Assert.Contains("FaceTemplateSourceStore.PostgreSqlSchema", pg);
        Assert.Contains("FaceTemplateSourceStore.SqliteSchema", sqlite);

        foreach (var (signature, call) in new[]
                 {
                     ("public int SaveFaceTemplateSource(FaceTemplateSource source)", "FaceTemplateSourceStore.Save("),
                     ("public IReadOnlyList<FaceTemplateSource> GetFaceTemplateSources(int personId, bool includeRemoved = false)", "FaceTemplateSourceStore.GetForPerson("),
                     ("public FaceTemplateSource? GetFaceTemplateSourceById(int id)", "FaceTemplateSourceStore.GetById("),
                     ("public bool MarkFaceTemplateSourceRemoved(int id, string removedBy, string reason, DateTime removedUtc)", "FaceTemplateSourceStore.MarkRemoved(")
                 })
        {
            string pgMethod = Method(pg, signature, call);
            Assert.Contains("if (!IsAvailable) return", pgMethod);
            Assert.Contains("lock (_sync)", pgMethod);
            Assert.Contains("new NpgsqlConnection(_connectionString)", pgMethod);

            string sqliteMethod = Method(sqlite, signature, call);
            Assert.Contains("if (_connection == null) return", sqliteMethod);
            Assert.Contains("lock (_sync)", sqliteMethod);

            Assert.Contains(signature, mock);
        }
        Assert.Contains("FaceTemplateSourceStore.Save(conn, source, postgres: true);", pg);
        Assert.Contains("FaceTemplateSourceStore.MarkRemoved(conn, id, removedBy, reason, removedUtc, postgres: true);", pg);
        Assert.Contains("FaceTemplateSourceStore.Save(_connection, source, postgres: false);", sqlite);
        Assert.Contains("FaceTemplateSourceStore.MarkRemoved(_connection, id, removedBy, reason, removedUtc, postgres: false);", sqlite);
        Assert.Contains("FaceTemplateSourceStore.Normalize(source)", mock);    // the same normalisation in memory
    }

    // ------------------------------------------------------------ add: accepted

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_FromACameraMatch_WritesTheFileTheRecordAndTheAudit(bool sqlite)
    {
        using var w = new World(sqlite);
        int log = w.Log("match_alice.jpg", w.Alice);
        byte[] detected = Bytes("the bytes detection succeeded on");
        w.Evaluator.TemplateBytes = detected;        // e.g. the enlarged copy

        var result = await w.Add(AccessLogKind, log, w.Alice);

        Assert.True(result.Added);
        Assert.Equal(CameraTemplateOutcome.Accepted, result.Assessment.Outcome);
        Assert.Equal(CameraTemplateCodes.Ok, result.Assessment.Code);
        Assert.Equal(87.5, result.Assessment.Quality!.Score);
        Assert.Equal(0.70, result.Assessment.BestOwnSimilarity);
        Assert.Equal(0.42, result.Assessment.SimilarityThreshold);
        Assert.Null(result.Warning);

        string folder = w.Folder(w.Alice)!;
        string file = Assert.Single(Directory.GetFiles(folder));
        Assert.Equal(result.FileName, Path.GetFileName(file));
        Assert.Matches($"^person_{w.Alice}_cam_\\d{{8}}T\\d{{9}}\\.jpg$", result.FileName!);
        Assert.Equal(detected, File.ReadAllBytes(file));             // exactly what the detector accepted
        Assert.Equal(1, w.Evaluator.Calls);
        Assert.Equal(Bytes("match_alice.jpg"), w.Evaluator.LastImage);  // the event's own snapshot was measured

        var row = Assert.Single(w.Db.GetFaceTemplateSources(w.Alice));
        Assert.Equal(result.TemplateSourceId, row.Id);
        Assert.Equal(EnrollmentFolderIdentity.StableSourceKey(w.Alice, result.FileName!), row.SourceKey);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(detected)), row.FileSha256);
        Assert.Equal(FaceTemplateOrigins.Camera, row.Origin);
        Assert.Equal(w.GateA, row.CameraId);
        Assert.Equal("Gate A", row.CameraName);
        Assert.Equal(AccessLogKind, row.SourceEventKind);
        Assert.Equal(log, row.SourceEventId);
        Assert.Equal(87.5, row.QualityScore);
        Assert.Equal(160, row.FaceSizePx);
        Assert.Equal(Admin, row.AddedBy);
        Assert.InRange(row.AddedUtc, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateAdded));
        Assert.Equal(Admin, audit.Username);
        Assert.Equal($"PersonId {w.Alice}: Synthetic Alice", audit.Target);
        Assert.Contains($"template=#{row.Id} {row.SourceKey}", audit.Details);
        Assert.Contains($"source=AccessLog#{log}", audit.Details);
        Assert.Contains("camera=Gate A", audit.Details);
        Assert.Contains("quality=87.5; face=160px; sharpness=120; detection=0.95", audit.Details);
        Assert.Contains("bestOwn=0.70 of 2", audit.Details);
        Assert.Contains("threshold=0.42", audit.Details);
        Assert.DoesNotContain(w.Root, audit.Details);                // never a path
        Assert.Empty(w.Audit(AuditActions.CameraTemplateRejected));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_FromAnUnknown_AlsoMarksTheUnknownAsThisPerson(bool sqlite)
    {
        using var w = new World(sqlite);
        int unknown = w.Unknown("unknown_alice.jpg", camera: "Gate Without A Camera Row");

        var result = await w.Add(UnknownKind, unknown, w.Alice);

        Assert.True(result.Added);
        var row = Assert.Single(w.Db.GetFaceTemplateSources(w.Alice));
        Assert.Equal(UnknownKind, row.SourceEventKind);
        Assert.Equal(unknown, row.SourceEventId);
        Assert.Null(row.CameraId);                                   // the name no longer resolves...
        Assert.Equal("Gate Without A Camera Row", row.CameraName);   // ...but is recorded

        var record = w.Db.GetUnknownPersonById(unknown)!;
        Assert.Equal("Enrolled", record.Status);
        Assert.Equal(w.Alice, record.EnrolledPersonId);
        Assert.Equal(Admin, record.ReviewedBy);
        Assert.Contains(w.Audit("UnknownEnrolled"), a => a.Target == $"unknown#{unknown}" && a.Details.Contains("cameraTemplate=true"));
    }

    [Fact]
    public async Task Add_ForAPersonWithoutAFolder_KeepsTheirWatchlistCategoryInTheFolderName()
    {
        using var w = new World(sqlite: false);
        int blacklist = w.Db.GetWatchlists().Single(l => l.Name == "Blacklist").Id;
        w.Db.SaveWatchlistEntry(new WatchlistEntry { WatchlistId = blacklist, PersonId = w.Bob });
        w.Evaluator.Own = (0, 0);

        var result = await w.Add(AccessLogKind, w.Log("match_bob.jpg", w.Bob), w.Bob, confirm: true);

        Assert.True(result.Added);
        // A folder named without [BLACKLIST] would make the next gallery load clear the watchlist.
        Assert.EndsWith("[BLACKLIST]", Path.GetFileName(w.Folder(w.Bob)!));
        Assert.Equal(PersonCategory.Blacklist, EnrollmentFolderIdentity.GetCategoryFromDirectory(w.Folder(w.Bob)));
    }

    // ----------------------------------------------- block, warning, quality

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Block_ADifferentPersonAtTheThreshold_HasNoOverride(bool sqlite)
    {
        using var w = new World(sqlite);
        w.Evaluator.Other = new CameraTemplateOtherMatch(w.Bob, "Synthetic Bob", PersonCategory.Normal, 0.42);
        int log = w.Log("match_lookalike.jpg", w.Alice);

        foreach (bool confirm in new[] { false, true })
        {
            var result = await w.Add(AccessLogKind, log, w.Alice, confirm);

            Assert.False(result.Added);
            Assert.Equal(CameraTemplateOutcome.Rejected, result.Assessment.Outcome);
            Assert.Equal(CameraTemplateCodes.MatchesOtherPerson, result.Assessment.Code);
            Assert.Contains($"PersonId {w.Bob}", result.Assessment.Message);
            Assert.Contains("0.42", result.Assessment.Message);
            Assert.Equal(87.5, result.Assessment.Quality!.Score);        // the score is shown with the refusal
        }

        Assert.Null(w.Folder(w.Alice));
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true));
        var audits = w.Audit(AuditActions.CameraTemplateRejected);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a =>
        {
            Assert.Contains("reason=MatchesOtherPerson", a.Details);
            Assert.Contains($"bestOther=0.42 PersonId {w.Bob}", a.Details);
        });
        Assert.Empty(w.Audit(AuditActions.CameraTemplateAdded));

        // Just under the limit is not a block.
        w.Evaluator.Other = new CameraTemplateOtherMatch(w.Bob, "Synthetic Bob", PersonCategory.Normal, 0.4199);
        Assert.True((await w.Add(AccessLogKind, log, w.Alice)).Added);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mismatch_BelowTheThresholdAgainstOwnTemplates_NeedsAConfirmation(bool sqlite)
    {
        using var w = new World(sqlite);
        w.Evaluator.Own = (2, 0.41);
        int log = w.Log("match_changed_look.jpg", w.Alice);

        var asked = await w.Add(AccessLogKind, log, w.Alice);
        Assert.False(asked.Added);
        Assert.Equal(CameraTemplateOutcome.NeedsConfirmation, asked.Assessment.Outcome);
        Assert.Equal(CameraTemplateCodes.MismatchWarning, asked.Assessment.Code);
        Assert.Contains("0.41", asked.Assessment.Message);
        Assert.Null(w.Folder(w.Alice));
        Assert.Empty(w.Audit(AuditActions.CameraTemplateRejected));     // a question is not a refusal
        Assert.Empty(w.Audit(AuditActions.CameraTemplateAdded));

        var confirmed = await w.Add(AccessLogKind, log, w.Alice, confirm: true);
        Assert.True(confirmed.Added);
        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateAdded));
        Assert.Contains("confirmed=MismatchWarning", audit.Details);
        Assert.Contains("bestOwn=0.41 of 2", audit.Details);

        // At the threshold there is nothing to confirm.
        w.Evaluator.Own = (2, 0.42);
        var atLimit = await w.Add(AccessLogKind, w.Log("match_second.jpg", w.Alice), w.Alice);
        Assert.True(atLimit.Added);
        Assert.Equal(CameraTemplateOutcome.Accepted, atLimit.Assessment.Outcome);

        // Nothing to compare with (for example a person whose only photo was rejected).
        w.Evaluator.Own = (0, 0);
        var blind = await w.Add(AccessLogKind, w.Log("match_bob.jpg", w.Bob), w.Bob);
        Assert.False(blind.Added);
        Assert.Equal(CameraTemplateCodes.NoOwnTemplate, blind.Assessment.Code);
        Assert.Null(blind.Assessment.BestOwnSimilarity);
        var first = await w.Add(AccessLogKind, w.Log("match_bob2.jpg", w.Bob), w.Bob, confirm: true);
        Assert.True(first.Added);
        Assert.Contains(w.Audit(AuditActions.CameraTemplateAdded), a => a.Details.Contains("confirmed=NoOwnTemplate") && a.Details.Contains("bestOwn=none"));
    }

    [Fact]
    public async Task QualityRejection_ShowsTheScoreAndEveryReason_AndConfirmingDoesNotHelp()
    {
        using var w = new World(sqlite: false);
        w.Evaluator.Size = 60; w.Evaluator.Sharpness = 10;
        var turned = Frontal(); turned[2] = new(72, 60);
        w.Evaluator.Landmarks = turned;

        var result = await w.Add(AccessLogKind, w.Log("match_far.jpg", w.Alice), w.Alice, confirm: true);

        Assert.False(result.Added);
        Assert.Equal(CameraTemplateCodes.QualityRejected, result.Assessment.Code);
        var quality = result.Assessment.Quality!;
        Assert.Equal(new[] { CameraTemplateQuality.FaceTooSmall, CameraTemplateQuality.Blurred, CameraTemplateQuality.TurnedSideways },
            quality.Issues.Select(i => i.Code));
        Assert.True(quality.Score is > 0 and < 60);
        Assert.StartsWith("The face is 60 px across", result.Assessment.Message);
        Assert.EndsWith("(+2 more)", result.Assessment.Message);
        Assert.Null(w.Folder(w.Alice));
        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateRejected));
        Assert.Contains("reason=QualityRejected", audit.Details);
        Assert.Contains("issues=FaceTooSmall,Blurred,TurnedSideways", audit.Details);
    }

    [Fact]
    public async Task ScreeningThatCannotRun_FailsClosed()
    {
        using var w = new World(sqlite: false);
        int log = w.Log("match_alice.jpg", w.Alice);

        w.Evaluator.Unavailable = "Face AI models are not available in the dashboard process.";
        var unavailable = await w.Add(AccessLogKind, log, w.Alice, confirm: true);
        Assert.False(unavailable.Added);
        Assert.Equal(CameraTemplateCodes.ScreeningUnavailable, unavailable.Assessment.Code);
        Assert.Contains("nothing was added", unavailable.Assessment.Message);

        w.Evaluator.Unavailable = null; w.Evaluator.Throw = true;
        var failed = await w.Add(AccessLogKind, log, w.Alice, confirm: true);
        Assert.Equal(CameraTemplateCodes.ScreeningUnavailable, failed.Assessment.Code);
        Assert.DoesNotContain("sensitive-test-sentinel", failed.Assessment.Message);

        w.Evaluator.Throw = false; w.Evaluator.Problem = ("MultipleFaces", "2 faces were detected in the snapshot; exactly one is required");
        var twoFaces = await w.Add(AccessLogKind, log, w.Alice, confirm: true);
        Assert.Equal("MultipleFaces", twoFaces.Assessment.Code);
        Assert.Equal("2 faces were detected in the snapshot; exactly one is required.", twoFaces.Assessment.Message);

        Assert.Null(w.Folder(w.Alice));
        Assert.Equal(3, w.Audit(AuditActions.CameraTemplateRejected).Count);
    }

    // ------------------------------------------------------------------ evidence

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Evidence_ComesOnlyFromTheEventsOwnRow(bool sqlite)
    {
        using var w = new World(sqlite);

        async Task<string> Code(string kind, int id, int person)
        {
            var result = await w.Add(kind, id, person, confirm: true);
            Assert.False(result.Added);
            Assert.Equal(CameraTemplateOutcome.Rejected, result.Assessment.Outcome);
            return result.Assessment.Code;
        }

        Assert.Equal(CameraTemplateCodes.PersonNotFound, await Code(AccessLogKind, w.Log("match_a.jpg", w.Alice), 987654));
        Assert.Equal(CameraTemplateCodes.SourceNotFound, await Code(AccessLogKind, 987654, w.Alice));
        Assert.Equal(CameraTemplateCodes.SourceNotFound, await Code(UnknownKind, 987654, w.Alice));
        Assert.Equal(CameraTemplateCodes.SourceNotFound, await Code("PlateEvent", 1, w.Alice));

        // No snapshot was ever saved.
        int bare = w.Db.SaveAccessLog(new AccessLog { TimestampUtc = DateTime.UtcNow, PersonId = w.Alice, CameraId = "Gate A", IsMatch = true, Decision = "Granted" });
        Assert.Equal(CameraTemplateCodes.NoEvidence, await Code(AccessLogKind, bare, w.Alice));

        // Retention removed it: expired, never a neighbouring file.
        int expired = w.Log("match_expired.jpg", w.Alice);
        int expiredUnknown = w.Unknown("unknown_expired.jpg");
        Assert.True(w.Db.MarkEvidenceExpired(IncidentEvidenceStorage.Snapshots, new[] { "match_expired.jpg", "unknown_expired.jpg" }, DateTime.UtcNow) > 0);
        Assert.Equal(CameraTemplateCodes.EvidenceExpired, await Code(AccessLogKind, expired, w.Alice));
        Assert.Equal(CameraTemplateCodes.EvidenceExpired, await Code(UnknownKind, expiredUnknown, w.Alice));

        // The row names a file that is not there.
        int gone = w.Log("match_gone.jpg", w.Alice);
        File.Delete(Path.Combine(w.Snapshots, "match_gone.jpg"));
        Assert.Equal(CameraTemplateCodes.EvidenceMissing, await Code(AccessLogKind, gone, w.Alice));

        // A row that points outside the snapshot folder is never opened.
        File.WriteAllBytes(Path.Combine(w.Root, "outside.jpg"), Bytes("outside"));
        int traversal = w.Db.SaveAccessLog(new AccessLog { TimestampUtc = DateTime.UtcNow, PersonId = w.Alice, CameraId = "Gate A", IsMatch = true, Decision = "Granted", SnapshotFile = "..\\outside.jpg" });
        Assert.Equal(CameraTemplateCodes.EvidenceMissing, await Code(AccessLogKind, traversal, w.Alice));
        File.WriteAllBytes(Path.Combine(w.Snapshots, "notes.txt"), Bytes("not an image"));
        int text = w.Db.SaveAccessLog(new AccessLog { TimestampUtc = DateTime.UtcNow, PersonId = w.Alice, CameraId = "Gate A", IsMatch = true, Decision = "Granted", SnapshotFile = "notes.txt" });
        Assert.Equal(CameraTemplateCodes.EvidenceMissing, await Code(AccessLogKind, text, w.Alice));

        int simulated = w.Db.SaveAccessLog(new AccessLog { TimestampUtc = DateTime.UtcNow, PersonId = w.Alice, CameraId = "Gate A", IsMatch = true, Decision = "Granted", SnapshotFile = "match_a.jpg", IsSimulated = true });
        Assert.Equal(CameraTemplateCodes.SimulatedEvent, await Code(AccessLogKind, simulated, w.Alice));

        Assert.Equal(0, w.Evaluator.Calls);                          // nothing above ever reached the face models
        Assert.Null(w.Folder(w.Alice));
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true));
    }

    [Fact]
    public async Task TheSameFaceOrEvent_IsNotAddedTwice()
    {
        using var w = new World(sqlite: false);
        int log = w.Log("match_alice.jpg", w.Alice);
        Assert.True((await w.Add(AccessLogKind, log, w.Alice)).Added);

        var again = await w.Add(AccessLogKind, log, w.Alice);
        Assert.False(again.Added);
        Assert.Equal(CameraTemplateCodes.AlreadyTemplate, again.Assessment.Code);

        // The same bytes copied into the folder by hand (no record) count too.
        int other = w.Log("match_other.jpg", w.Alice);
        File.WriteAllBytes(Path.Combine(w.Folder(w.Alice)!, "copied_by_hand.jpg"), Bytes("match_other.jpg"));
        Assert.Equal(CameraTemplateCodes.AlreadyTemplate, (await w.Add(AccessLogKind, other, w.Alice)).Assessment.Code);

        Assert.Single(w.Db.GetFaceTemplateSources(w.Alice));
    }

    // ----------------------------------------------------------------------- cap

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cap_ABetterTemplateReplacesTheWeakestCameraTemplate_NeverAPhoto(bool sqlite)
    {
        using var w = new World(sqlite);

        // A photo template with the lowest "quality" of all: it must never be the one replaced.
        string folder = EnrollmentFolderIdentity.ResolveDirectoryForWrite(w.Enroll, w.Alice, "Synthetic Alice", PersonCategory.Normal);
        File.WriteAllBytes(Path.Combine(folder, $"person_{w.Alice}_0.jpg"), Bytes("photo"));
        w.Db.SaveFaceTemplateSource(new FaceTemplateSource
        {
            PersonId = w.Alice, SourceKey = EnrollmentFolderIdentity.StableSourceKey(w.Alice, $"person_{w.Alice}_0.jpg"),
            FileSha256 = Convert.ToHexString(SHA256.HashData(Bytes("photo"))), Origin = FaceTemplateOrigins.Photo, QualityScore = 1, AddedBy = Admin
        });

        // Five camera templates: quality 78.5, 80, 81.5, 83, 84.5 (face 100..140 px).
        var added = new List<CameraTemplateResult>();
        foreach (int size in new[] { 100, 110, 120, 130, 140 })
        {
            w.Evaluator.Size = size;
            var result = await w.Add(AccessLogKind, w.Log($"match_{size}.jpg", w.Alice), w.Alice);
            Assert.True(result.Added);
            Assert.Null(result.ReplacedTemplateSourceId);
            added.Add(result);
        }
        Assert.Equal(new[] { 78.5, 80, 81.5, 83, 84.5 }, added.Select(r => r.Assessment.Quality!.Score));
        Assert.Equal(6, Directory.GetFiles(folder).Length);

        // A weaker sixth is refused and says why.
        w.Evaluator.Size = 90;
        var weaker = await w.Add(AccessLogKind, w.Log("match_90.jpg", w.Alice), w.Alice, confirm: true);
        Assert.False(weaker.Added);
        Assert.Equal(CameraTemplateCodes.CapReached, weaker.Assessment.Code);
        Assert.Contains("quality 77.0", weaker.Assessment.Message);
        Assert.Contains("the weakest (78.5)", weaker.Assessment.Message);
        Assert.Equal(5, weaker.Assessment.CameraTemplateCount);
        Assert.Equal(5, weaker.Assessment.CameraTemplateCap);
        Assert.Contains(w.Audit(AuditActions.CameraTemplateRejected), a => a.Details.Contains("reason=CapReached"));

        // An equal one is not "better" either.
        w.Evaluator.Size = 100;
        Assert.Equal(CameraTemplateCodes.CapReached, (await w.Add(AccessLogKind, w.Log("match_100b.jpg", w.Alice), w.Alice)).Assessment.Code);

        // A better sixth replaces the weakest camera template.
        w.Evaluator.Size = 200;
        int betterLog = w.Log("match_200.jpg", w.Alice);
        var preview = await w.Preview(AccessLogKind, betterLog, w.Alice);
        Assert.Equal(added[0].TemplateSourceId, preview.WouldReplace!.TemplateSourceId);
        Assert.Equal(78.5, preview.WouldReplace.QualityScore);

        var better = await w.Add(AccessLogKind, betterLog, w.Alice);
        Assert.True(better.Added);
        Assert.Equal(added[0].TemplateSourceId, better.ReplacedTemplateSourceId);
        Assert.Equal(93.5, better.Assessment.Quality!.Score);

        Assert.False(File.Exists(Path.Combine(folder, added[0].FileName!)));
        Assert.True(File.Exists(Path.Combine(folder, better.FileName!)));
        Assert.True(File.Exists(Path.Combine(folder, $"person_{w.Alice}_0.jpg")));     // the photo stays
        Assert.Equal(6, Directory.GetFiles(folder).Length);

        var replaced = w.Db.GetFaceTemplateSourceById(added[0].TemplateSourceId!.Value)!;
        Assert.True(replaced.IsRemoved);
        Assert.Equal("ReplacedByBetterTemplate", replaced.RemovedReason);
        Assert.Equal(Admin, replaced.RemovedBy);
        var active = w.Db.GetFaceTemplateSources(w.Alice);
        Assert.Equal(5, active.Count(r => r.Origin == FaceTemplateOrigins.Camera));
        Assert.Single(active, r => r.Origin == FaceTemplateOrigins.Photo);

        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateReplaced));
        Assert.Contains($"template=#{better.TemplateSourceId}", audit.Details);
        Assert.Contains($"replaced=#{replaced.Id} {replaced.SourceKey} quality=78.5", audit.Details);
        Assert.Equal(5, w.Audit(AuditActions.CameraTemplateAdded).Count);

        // A template whose file was deleted by hand no longer counts towards the cap.
        File.Delete(Path.Combine(folder, added[1].FileName!));
        w.Evaluator.Size = 90;
        var afterManualDelete = await w.Add(AccessLogKind, w.Log("match_90b.jpg", w.Alice), w.Alice);
        Assert.True(afterManualDelete.Added);
        Assert.Null(afterManualDelete.ReplacedTemplateSourceId);
    }

    // ------------------------------------------------------------ preview, remove

    [Fact]
    public async Task Preview_DecidesTheSameWay_AndWritesNothing()
    {
        using var w = new World(sqlite: false);
        int log = w.Log("match_alice.jpg", w.Alice);

        var accepted = await w.Preview(AccessLogKind, log, w.Alice);
        Assert.Equal(CameraTemplateOutcome.Accepted, accepted.Outcome);
        Assert.Equal(87.5, accepted.Quality!.Score);
        Assert.Equal("Synthetic Alice", accepted.PersonName);
        Assert.Equal("Gate A", accepted.CameraName);
        Assert.Equal(0, accepted.CameraTemplateCount);

        w.Evaluator.Other = new CameraTemplateOtherMatch(w.Bob, "Synthetic Bob", PersonCategory.Blacklist, 0.61);
        var blocked = await w.Preview(AccessLogKind, log, w.Alice);
        Assert.Equal(CameraTemplateCodes.MatchesOtherPerson, blocked.Code);
        Assert.Equal(0.61, blocked.BestOther!.Similarity);

        Assert.Null(w.Folder(w.Alice));
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Alice, includeRemoved: true));
        Assert.Empty(w.Audit(AuditActions.CameraTemplateRejected));
        Assert.Empty(w.Audit(AuditActions.CameraTemplateAdded));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_DeletesTheFile_KeepsTheRecord_AndIsAudited(bool sqlite)
    {
        using var w = new World(sqlite);
        var added = await w.Add(AccessLogKind, w.Log("match_alice.jpg", w.Alice), w.Alice);
        string file = Path.Combine(w.Folder(w.Alice)!, added.FileName!);
        Assert.True(File.Exists(file));
        var remove = new RemoveCameraTemplateCommandHandler(w.Db);

        Assert.True(await remove.Handle(new RemoveCameraTemplateCommand(added.TemplateSourceId!.Value, w.Enroll, Admin, "wrong person in the frame"), default));

        Assert.False(File.Exists(file));                             // the folder watcher drops it from the gallery
        Assert.Empty(w.Db.GetFaceTemplateSources(w.Alice));
        var row = w.Db.GetFaceTemplateSourceById(added.TemplateSourceId.Value)!;
        Assert.True(row.IsRemoved);
        Assert.Equal(Admin, row.RemovedBy);
        Assert.Equal("RemovedByAdministrator", row.RemovedReason);

        var audit = Assert.Single(w.Audit(AuditActions.CameraTemplateRemoved));
        Assert.Equal(Admin, audit.Username);
        Assert.Equal($"PersonId {w.Alice}: Synthetic Alice", audit.Target);
        Assert.Contains($"template=#{row.Id} {row.SourceKey}", audit.Details);
        Assert.Contains("fileDeleted=true", audit.Details);
        Assert.Contains("reason=wrong person in the frame", audit.Details);
        Assert.Contains($"addedBy={Admin}", audit.Details);

        // Not twice, not a missing record, not a photo.
        await Assert.ThrowsAsync<ArgumentException>(() => remove.Handle(new RemoveCameraTemplateCommand(row.Id, w.Enroll, Admin), default));
        await Assert.ThrowsAsync<ArgumentException>(() => remove.Handle(new RemoveCameraTemplateCommand(987654, w.Enroll, Admin), default));
        int photo = w.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = w.Alice, SourceKey = "person-x/p.jpg", FileSha256 = "AA", Origin = FaceTemplateOrigins.Photo, AddedBy = Admin });
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => remove.Handle(new RemoveCameraTemplateCommand(photo, w.Enroll, Admin), default));
        Assert.Contains("photo templates stay", refused.Message);
        Assert.Single(w.Audit(AuditActions.CameraTemplateRemoved));

        // The same event may be added again after a removal.
        Assert.True((await w.Add(AccessLogKind, added.Assessment.SourceId, w.Alice)).Added);

        // A file that is already gone still gets its record closed.
        var second = w.Db.GetFaceTemplateSources(w.Alice).Single(r => r.Origin == FaceTemplateOrigins.Camera);
        File.Delete(Path.Combine(w.Folder(w.Alice)!, Path.GetFileName(second.SourceKey)));
        Assert.True(await remove.Handle(new RemoveCameraTemplateCommand(second.Id, w.Enroll, Admin), default));
        Assert.Contains(w.Audit(AuditActions.CameraTemplateRemoved), a => a.Details.Contains("fileDeleted=false"));
    }

    // -------------------------------------------------------------- permission

    [Fact]
    public void Permission_IsOneConstant_AdminOnlyToday()
    {
        Assert.Equal(AccessControl.Admin, AccessControl.CameraTemplateManager);
        Assert.True(AccessControl.CanManageCameraTemplates(AccessControl.Admin));
        Assert.False(AccessControl.CanManageCameraTemplates(AccessControl.Operator));
        Assert.False(AccessControl.CanManageCameraTemplates(AccessControl.Viewer));
        Assert.False(AccessControl.CanManageCameraTemplates(null));

        foreach (var type in new[] { typeof(PreviewCameraTemplateQuery), typeof(AddCameraTemplateCommand), typeof(RemoveCameraTemplateCommand) })
            Assert.Equal(AccessControl.CameraTemplateManager, RequestAuthorization.RequiredRole(type));

        // Every request names the permission, never a role: granting a supervisor later is one edit.
        string source = Source("CampusGuard.Core", "Application", "Persons", "Commands", "CameraTemplates.cs");
        Assert.Equal(3, Count(source, "[RequiresRole(AccessControl.CameraTemplateManager)]"));
        Assert.Equal(3, Count(source, "[RequiresRole("));
        Assert.Equal(0, Count(source, "AccessControl.Admin"));
        Assert.Equal(0, Count(source, "AccessControl.IsAdmin"));
    }

    [Theory]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public async Task OnlyAnAdministrator_MayPreviewAddOrRemove(string role)
    {
        using var w = new World(sqlite: false);
        int log = w.Log("match_alice.jpg", w.Alice);

        using (var admin = w.Mediator(new CurrentActor(Admin, AccessControl.Admin)))
        {
            var mediator = admin.GetRequiredService<IMediator>();
            Assert.True((await mediator.Send(new AddCameraTemplateCommand(AccessLogKind, log, w.Alice, w.Snapshots, w.Enroll, false, Admin))).Added);
        }
        var row = Assert.Single(w.Db.GetFaceTemplateSources(w.Alice));
        string file = Path.Combine(w.Folder(w.Alice)!, Path.GetFileName(row.SourceKey));
        int callsBefore = w.Evaluator.Calls;

        using (var other = w.Mediator(new CurrentActor("someone.else", role)))
        {
            var mediator = other.GetRequiredService<IMediator>();
            int second = w.Log("match_second.jpg", w.Alice);

            var add = await Assert.ThrowsAsync<AccessDeniedException>(() =>
                mediator.Send(new AddCameraTemplateCommand(AccessLogKind, second, w.Alice, w.Snapshots, w.Enroll, true, "someone.else")));
            Assert.Contains($"role {role}", add.Reason);
            await Assert.ThrowsAsync<AccessDeniedException>(() =>
                mediator.Send(new PreviewCameraTemplateQuery(AccessLogKind, second, w.Alice, w.Snapshots, w.Enroll)));
            await Assert.ThrowsAsync<AccessDeniedException>(() =>
                mediator.Send(new RemoveCameraTemplateCommand(row.Id, w.Enroll, "someone.else")));
        }

        Assert.Equal(callsBefore, w.Evaluator.Calls);                // refused before any face was measured
        Assert.True(File.Exists(file));
        Assert.Single(w.Db.GetFaceTemplateSources(w.Alice));
        var denied = w.Audit(AuditActions.AccessDenied);
        Assert.Equal(3, denied.Count);
        Assert.All(denied, a => Assert.Equal("someone.else", a.Username));
        Assert.Contains(denied, a => a.Target.StartsWith(nameof(AddCameraTemplateCommand), StringComparison.Ordinal));
        Assert.Contains(denied, a => a.Target.StartsWith(nameof(PreviewCameraTemplateQuery), StringComparison.Ordinal));
        Assert.Contains(denied, a => a.Target.StartsWith(nameof(RemoveCameraTemplateCommand), StringComparison.Ordinal));

        using (var admin = w.Mediator(new CurrentActor(Admin, AccessControl.Admin)))
            Assert.True(await admin.GetRequiredService<IMediator>().Send(new RemoveCameraTemplateCommand(row.Id, w.Enroll, Admin)));
        Assert.False(File.Exists(file));
    }

    // ------------------------------------------- photo origin and the listing

    [Fact]
    public async Task PhotoEnrollment_RecordsItsOrigin_AndNeverOverwritesATemplate()
    {
        using var w = new World(sqlite: false);
        w.Db.SaveUser(new User { Username = Admin, Role = AccessControl.Admin, IsActive = true, PasswordHash = "h" });
        var enroll = new EnrollPersonWithPhotosCommandHandler(w.Db, new PassingScreening(), new RecognitionOptions());

        Task<bool> Upload(string content) => enroll.Handle(new EnrollPersonWithPhotosCommand(
            "Synthetic Carol", "R2A-CAROL", "Staff", "Normal",
            new[] { new UploadedPhoto("upload.jpg", Bytes(content)) }, w.Enroll, Admin), default);

        Assert.True(await Upload("first photo"));
        int carol = w.Db.GetPersons().Single(p => p.RegistrationNo == "R2A-CAROL").Id;
        string folder = w.Folder(carol)!;
        var first = Assert.Single(w.Db.GetFaceTemplateSources(carol));
        Assert.Equal(FaceTemplateOrigins.Photo, first.Origin);
        Assert.Equal(EnrollmentFolderIdentity.StableSourceKey(carol, $"person_{carol}_0.jpg"), first.SourceKey);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Bytes("first photo"))), first.FileSha256);
        Assert.Equal(Admin, first.AddedBy);
        Assert.Equal("", first.SourceEventKind);

        // Two files in the folder, but the name "..._2" is taken (an earlier file was removed).
        File.WriteAllBytes(Path.Combine(folder, $"person_{carol}_2.jpg"), Bytes("kept"));
        Assert.True(await Upload("second photo"));
        Assert.Equal(Bytes("kept"), File.ReadAllBytes(Path.Combine(folder, $"person_{carol}_2.jpg")));
        Assert.Equal(Bytes("second photo"), File.ReadAllBytes(Path.Combine(folder, $"person_{carol}_3.jpg")));

        // The listing: two recorded photos, one file with no record, one camera template.
        w.Evaluator.Own = (2, 0.70);
        var camera = await w.Add(AccessLogKind, w.Log("match_carol.jpg", carol), carol);
        Assert.True(camera.Added);
        var list = new GetPersonFaceTemplatesQueryHandler(w.Db);
        var templates = await list.Handle(new GetPersonFaceTemplatesQuery(carol, w.Enroll), default);

        Assert.Equal(4, templates.Count);
        Assert.Equal(FaceTemplateOrigins.Photo, templates.Single(t => t.FileName == $"person_{carol}_0.jpg").Origin);
        Assert.Equal(FaceTemplateOrigins.Photo, templates.Single(t => t.FileName == $"person_{carol}_3.jpg").Origin);
        var unrecorded = templates.Single(t => t.FileName == $"person_{carol}_2.jpg");
        Assert.Equal(PersonFaceTemplateDto.OriginNotRecorded, unrecorded.Origin);
        Assert.Null(unrecorded.TemplateSourceId);
        Assert.False(unrecorded.IsCameraTemplate);
        var cameraDto = templates.Single(t => t.FileName == camera.FileName);
        Assert.True(cameraDto.IsCameraTemplate);
        Assert.Equal(camera.TemplateSourceId, cameraDto.TemplateSourceId);
        Assert.Equal("Gate A", cameraDto.CameraName);
        Assert.Equal(w.GateA, cameraDto.CameraId);
        Assert.Equal(87.5, cameraDto.QualityScore);
        Assert.Equal(Admin, cameraDto.AddedBy);

        // A file changed by hand no longer has a record (the record describes exact bytes).
        File.WriteAllBytes(Path.Combine(folder, $"person_{carol}_0.jpg"), Bytes("edited outside the dashboard"));
        templates = await list.Handle(new GetPersonFaceTemplatesQuery(carol, w.Enroll), default);
        Assert.Equal(PersonFaceTemplateDto.OriginNotRecorded, templates.Single(t => t.FileName == $"person_{carol}_0.jpg").Origin);

        // A sub control room sees the list only for a person in its scope.
        int operatorId = w.Db.SaveUser(new User { Username = "op.gate", Role = AccessControl.Operator, IsActive = true, PasswordHash = "h" });
        var outside = ScopeRules.ForUsername(w.Db, "op.gate");
        Assert.Empty(await list.Handle(new GetPersonFaceTemplatesQuery(carol, w.Enroll, outside), default));
        w.Db.SetUserPersons(operatorId, new[] { carol });
        Assert.Equal(4, (await list.Handle(new GetPersonFaceTemplatesQuery(carol, w.Enroll, ScopeRules.ForUsername(w.Db, "op.gate")), default)).Count);
        Assert.Empty(await list.Handle(new GetPersonFaceTemplatesQuery(987654, w.Enroll), default));
    }

    // ------------------------------------------- the evaluator (synthetic images)

    [Fact]
    public void Evaluator_MeasuresOneFace_AndComparesWithTheCachedGallery()
    {
        using var e = new EvaluatorWorld();
        byte[] image = e.Image(400);
        e.Detector.Faces = _ => new[] { e.Face(120, 120, 160) };

        var result = e.Evaluate(image, e.Alice);

        Assert.True(result.Available);
        Assert.Null(result.ProblemCode);
        Assert.Same(image, result.TemplateBytes);                    // detected as stored: saved as stored
        Assert.Equal(160, result.Measurement!.FaceSizePx);
        Assert.Equal(0.93, result.Measurement.DetectionScore, 3);
        Assert.Equal(5, result.Measurement.Landmarks.Count);
        Assert.Equal(2, result.OwnTemplateCount);
        Assert.Equal(0.8, result.BestOwnSimilarity, 3);              // the better of Alice's two templates
        Assert.Equal(e.Bob, result.BestOther!.PersonId);
        Assert.Equal(0.6, result.BestOther.Similarity, 3);
        Assert.True(CameraTemplateQuality.EstimatePose(result.Measurement.Landmarks) != null);

        // Asked about Bob instead, the same face has Alice as "the other person".
        var asBob = e.Evaluate(image, e.Bob);
        Assert.Equal(1, asBob.OwnTemplateCount);
        Assert.Equal(0.6, asBob.BestOwnSimilarity, 3);
        Assert.Equal(e.Alice, asBob.BestOther!.PersonId);
        Assert.Equal(0.8, asBob.BestOther.Similarity, 3);
    }

    [Fact]
    public void Evaluator_EnlargesASmallCropOnlyForDetection_AndReportsTheStoredSize()
    {
        using var e = new EvaluatorWorld();
        byte[] small = e.Image(120);                 // enlarged 320/120 for detection
        e.Detector.Faces = width => width < 300
            ? Array.Empty<CoreFaceDetection>()
            : new[] { e.Face(80, 80, 160) };

        var result = e.Evaluate(small, e.Alice);

        Assert.Null(result.ProblemCode);
        Assert.Equal(new[] { 120, 320 }, e.Detector.Widths);
        Assert.NotSame(small, result.TemplateBytes);
        using (var saved = Cv2.ImDecode(result.TemplateBytes!, ImreadModes.Color))
            Assert.Equal(320, saved.Width);                          // the bytes detection succeeded on
        Assert.Equal(60, result.Measurement!.FaceSizePx);            // 160 px in the enlarged copy = 60 px stored

        // A large image with no face is not enlarged or rotated: no face is no face.
        e.Detector.Widths.Clear();
        e.Detector.Faces = _ => Array.Empty<CoreFaceDetection>();
        var none = e.Evaluate(e.Image(400), e.Alice);
        Assert.Equal("NoFace", none.ProblemCode);
        Assert.Equal(new[] { 400 }, e.Detector.Widths);
    }

    [Fact]
    public void Evaluator_RefusesWhatItCannotJudge()
    {
        using var e = new EvaluatorWorld();
        byte[] image = e.Image(400);

        e.Detector.Faces = _ => new[] { e.Face(40, 120, 150), e.Face(210, 120, 150) };
        var two = e.Evaluate(image, e.Alice);
        Assert.True(two.Available);
        Assert.Equal("MultipleFaces", two.ProblemCode);
        Assert.Null(two.TemplateBytes);

        Assert.Equal("UnreadableImage", e.Evaluate(Bytes("not an image"), e.Alice).ProblemCode);

        // Landmarks outside the image: a face cut off by the crop.
        e.Detector.Faces = _ => new[] { e.Face(300, 120, 160) };
        Assert.Equal("IncompleteFace", e.Evaluate(image, e.Alice).ProblemCode);

        e.Detector.Faces = _ => new[] { e.Face(120, 120, 160) };
        e.Embedder.Vector = null;
        Assert.Equal("EmbeddingFailed", e.Evaluate(image, e.Alice).ProblemCode);

        // A model whose vectors cannot be compared with the gallery must not look like "matches nobody".
        e.Embedder.Vector = new float[] { 1, 0, 0, 0 };
        var incomparable = e.Evaluate(image, e.Alice);
        Assert.False(incomparable.Available);
        Assert.Contains("not comparable", incomparable.UnavailableReason);

        // Demo AI never screens.
        using var mock = new EvaluatorWorld(mockAi: true);
        var demo = mock.Evaluate(image, mock.Alice);
        Assert.False(demo.Available);
        Assert.Contains("demo AI mode", demo.UnavailableReason);
    }

    // ------------------------------------------------------------------ helpers

    internal static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static Person NewPerson(string name, string registration) => new()
    {
        Name = name, RegistrationNo = registration, PersonType = "Staff", Status = "Active",
        ValidFrom = DateTime.UtcNow.AddDays(-1), ValidTo = DateTime.UtcNow.AddYears(1)
    };

    private static TemplateLandmark[] Rotate(TemplateLandmark[] points, double degrees)
    {
        double radians = degrees * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians);
        const double cx = 60, cy = 40;               // the middle of the eyes
        return points.Select(p => new TemplateLandmark(
            cx + (p.X - cx) * cos - (p.Y - cy) * sin,
            cy + (p.X - cx) * sin + (p.Y - cy) * cos)).ToArray();
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Method(string source, string signature, string call)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int end = source.IndexOf(call, start, StringComparison.Ordinal);
        Assert.True(end > start && end - start < 600, call);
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

    /// <summary>The numbers a real evaluation would produce, set by each test.</summary>
    internal sealed class FakeEvaluator : ICameraTemplateEvaluator
    {
        public int Calls { get; private set; }
        public byte[]? LastImage { get; private set; }
        public byte[]? TemplateBytes { get; set; }
        public int Size { get; set; } = 160;
        public double Detection { get; set; } = 0.95;
        public double Sharpness { get; set; } = 120;
        public TemplateLandmark[] Landmarks { get; set; } = Frontal();
        public (int Count, double Best) Own { get; set; } = (2, 0.70);
        public CameraTemplateOtherMatch? Other { get; set; }
        public string? Unavailable { get; set; }
        public (string Code, string Message)? Problem { get; set; }
        public bool Throw { get; set; }
        public IReadOnlyList<FaceEmbedding>? LastGallery { get; private set; }

        public CameraTemplateEvaluation Evaluate(byte[] imageBytes, int personId, IReadOnlyList<FaceEmbedding> galleryTemplates)
        {
            Calls++;
            LastImage = imageBytes;
            LastGallery = galleryTemplates;
            if (Throw) throw new InvalidOperationException("sensitive-test-sentinel");
            if (Unavailable != null) return new CameraTemplateEvaluation(false, Unavailable);
            if (Problem is { } problem)
                return new CameraTemplateEvaluation(true, ProblemCode: problem.Code, ProblemMessage: problem.Message);

            return new CameraTemplateEvaluation(
                true,
                TemplateBytes: TemplateBytes ?? imageBytes,
                Measurement: new CameraTemplateMeasurement(Size, Detection, Sharpness, Landmarks),
                OwnTemplateCount: Own.Count,
                BestOwnSimilarity: Own.Best,
                BestOther: Other);
        }
    }

    private sealed class PassingScreening : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId) =>
            new(true, Array.Empty<EnrollmentScreeningConflict>());
    }

    private sealed class FixedActor(CurrentActor actor) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
    }

    /// <summary>Two people, one gate camera, a snapshot folder and an Enroll folder under the test root.</summary>
    private sealed class World : IDisposable
    {
        private readonly SqliteFaceDatabase? _file;

        public string Root { get; } = TestTempRoot.NewDirectory("R2a");
        public string Snapshots => Path.Combine(Root, "Data", "snapshots");
        public string Enroll => Path.Combine(Root, "Enroll");
        public IFaceDatabase Db { get; }
        public FakeEvaluator Evaluator { get; } = new();
        public RecognitionOptions Options { get; } = new();
        public int Alice { get; }
        public int Bob { get; }
        public int GateA { get; }

        /// <summary>
        /// R2a.1: true = the Worker's gallery has loaded the Enroll folder as it is
        /// before each call (what a running Worker does within a few seconds).
        /// </summary>
        public bool WorkerCaughtUp { get; set; } = true;

        public World(bool sqlite)
        {
            Directory.CreateDirectory(Snapshots);
            Directory.CreateDirectory(Enroll);
            _file = sqlite
                ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(Root, "Data", "facerec.db"))
                : null;
            Db = _file != null ? _file : new MockFaceDatabase();
            if (_file != null) Assert.True(_file.IsAvailable);

            Alice = Db.SavePerson(NewPerson("Synthetic Alice", "R2A-ALICE"));
            Bob = Db.SavePerson(NewPerson("Synthetic Bob", "R2A-BOB"));
            GateA = Db.SaveCamera(new CameraDevice { Name = "Gate A", Source = "0", Enabled = true });
            Assert.True(Alice > 0 && Bob > 0 && GateA > 0);
        }

        public int Log(string file, int? personId, string camera = "Gate A")
        {
            File.WriteAllBytes(Path.Combine(Snapshots, file), Bytes(file));
            return Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = DateTime.UtcNow, PersonId = personId, CameraId = camera, IsMatch = personId != null,
                Decision = "Granted", SnapshotFile = file
            });
        }

        public int Unknown(string file, string camera = "Gate A")
        {
            File.WriteAllBytes(Path.Combine(Snapshots, file), Bytes(file));
            return Db.SaveUnknownPerson(new UnknownPerson
            {
                FirstSeenUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow, SeenCount = 1,
                BestSnapshotFile = file, CameraId = camera, Status = "New"
            });
        }

        /// <summary>Records a completed gallery load of the folder and cache as they are now.</summary>
        public void GalleryLoaded()
        {
            var now = GalleryScreeningData.Read(Db, Enroll);
            Assert.NotNull(now.CurrentFingerprint);
            Assert.True(Db.SaveGalleryScanState(new GalleryScanState { Fingerprint = now.CurrentFingerprint!, CompletedUtc = DateTime.UtcNow }));
        }

        private void CatchUp() { if (WorkerCaughtUp) GalleryLoaded(); }

        public Task<CameraTemplateResult> Add(string kind, int id, int person, bool confirm = false)
        {
            CatchUp();
            return new AddCameraTemplateCommandHandler(Db, Evaluator, Options).Handle(
                new AddCameraTemplateCommand(kind, id, person, Snapshots, Enroll, confirm, Admin), default);
        }

        public Task<CameraTemplateAssessment> Preview(string kind, int id, int person)
        {
            CatchUp();
            return new PreviewCameraTemplateQueryHandler(Db, Evaluator, Options).Handle(
                new PreviewCameraTemplateQuery(kind, id, person, Snapshots, Enroll), default);
        }

        public string? Folder(int personId) => EnrollmentFolderIdentity.FindDirectory(Enroll, personId);

        public List<AuditEntry> Audit(string action) =>
            Db.GetRecentAuditEntries(500).Where(a => a.Action == action).ToList();

        /// <summary>The real dispatcher with the authorization behavior, as the dashboard uses it.</summary>
        public ServiceProvider Mediator(CurrentActor actor)
        {
            CatchUp();
            var services = new ServiceCollection().AddLogging().AddSingleton(Db);
            services.AddApplicationServices();
            services.AddSingleton<ICameraTemplateEvaluator>(Evaluator);
            services.AddSingleton(Options);
            services.AddSingleton<ICurrentActor>(new FixedActor(actor));
            return services.BuildServiceProvider();
        }

        public void Dispose()
        {
            _file?.Dispose();
            TestTempRoot.TryDelete(Root);
        }
    }

    /// <summary>
    /// The real screening service over synthetic detector, aligner and embedder:
    /// flat grey images, a detector that answers by image width, and a gallery
    /// of three cached unit vectors (two for Alice, one for Bob).
    /// </summary>
    private sealed class EvaluatorWorld : IDisposable
    {
        private readonly ServiceProvider _services;

        public MockFaceDatabase Db { get; } = new();
        public WidthDetector Detector { get; } = new();
        public VectorEmbedder Embedder { get; } = new();
        public EnrollmentScreeningService Service { get; }
        public int Alice { get; }
        public int Bob { get; }

        public EvaluatorWorld(bool mockAi = false)
        {
            foreach (var demo in Db.GetPersons().ToArray()) Db.DeletePerson(demo.Id);
            foreach (var row in Db.LoadActiveEmbeddings().ToArray()) Db.DeleteFaceEmbedding(row.Id);
            Alice = Db.SavePerson(NewPerson("Synthetic Alice", "R2A-E-ALICE"));
            Bob = Db.SavePerson(NewPerson("Synthetic Bob", "R2A-E-BOB"));
            Template(Alice, 0.8f);                   // cosine with the probe (1,0,...) = 0.8
            Template(Alice, 0.3f);
            Template(Bob, 0.6f);

            var services = new ServiceCollection();
            services.AddLogging();
            if (mockAi)
            {
                services.AddSingleton<IFaceDetector, MockFaceDetector>();
                services.AddSingleton<IFaceAligner, MockFaceAligner>();
                services.AddSingleton<IFaceEmbedder, MockFaceEmbedder>();
            }
            else
            {
                services.AddSingleton<IFaceDetector>(Detector);
                services.AddSingleton<IFaceAligner, SameBytesAligner>();
                services.AddSingleton<IFaceEmbedder>(Embedder);
            }
            _services = services.BuildServiceProvider();
            Service = new EnrollmentScreeningService(
                NullLogger<EnrollmentScreeningService>.Instance, _services, Db,
                Microsoft.Extensions.Options.Options.Create(new RecognitionOptions()));
        }

        private void Template(int personId, float cosine)
        {
            int profile = Db.SaveFaceProfile(new FaceProfile { PersonId = personId, EnrollQualityScore = 1, IsDefault = true });
            var vector = new float[128];
            vector[0] = cosine;
            vector[1] = MathF.Sqrt(1 - cosine * cosine);
            Db.SaveFaceEmbedding(new FaceEmbedding { ProfileId = profile, ModelId = 1, SourceFile = $"p{personId}/{cosine}", FileSha256 = "AA", Embedding = vector });
        }

        public byte[] Image(int side)
        {
            using var mat = new Mat(side, side, MatType.CV_8UC3, Scalar.All(120));
            return mat.ToBytes(".jpg");
        }

        /// <summary>A frontal face box with its five points inside it.</summary>
        public CoreFaceDetection Face(int x, int y, int side) => new()
        {
            Box = new FaceRect(x, y, side, side),
            Score = 0.93f,
            Landmarks = new[]
            {
                new FacePoint(x + side * 0.30f, y + side * 0.35f), new FacePoint(x + side * 0.70f, y + side * 0.35f),
                new FacePoint(x + side * 0.50f, y + side * 0.55f),
                new FacePoint(x + side * 0.35f, y + side * 0.75f), new FacePoint(x + side * 0.65f, y + side * 0.75f)
            }
        };

        /// <summary>The cached gallery as the review would hand it over.</summary>
        public CameraTemplateEvaluation Evaluate(byte[] image, int personId) =>
            Service.Evaluate(image, personId, Db.LoadActiveEmbeddings().ToList());

        public void Dispose() => _services.Dispose();
    }

    private sealed class WidthDetector : IFaceDetector
    {
        public List<int> Widths { get; } = new();
        public Func<int, CoreFaceDetection[]> Faces { get; set; } = _ => Array.Empty<CoreFaceDetection>();

        public CoreFaceDetection[] Detect(byte[] frameBytes)
        {
            using var image = Cv2.ImDecode(frameBytes, ImreadModes.Color);
            Widths.Add(image.Width);
            return Faces(image.Width);
        }
    }

    private sealed class SameBytesAligner : IFaceAligner
    {
        public byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face) => frameBytes;
    }

    private sealed class VectorEmbedder : IFaceEmbedder
    {
        public float[]? Vector { get; set; } = Probe();
        public int EmbeddingDimensions => 128;
        public float[]? GetEmbedding(byte[] alignedFaceBytes) => Vector;

        private static float[] Probe()
        {
            var vector = new float[128];
            vector[0] = 1;
            return vector;
        }
    }
}
