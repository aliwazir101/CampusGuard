using System.Reflection;
using System.Text.Json;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Diagnostics;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Incidents;
using CampusGuard.VisionWorker.Retention;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// SEC-1 commit 4 (D8-D12, addition 5): per-category evidence retention,
/// incident holds reloaded per category, dry run, pointer expiry in all
/// three databases, plate-alert holds, shipped off, and 90-day logs.
/// Evidence files are synthetic text bytes under TestTempRoot.
/// </summary>
public sealed class Sec1RetentionTests : IDisposable
{
    private const string PersonToken = "AliceExample";
    private readonly string _root = TestTempRoot.NewDirectory("sec1-retention");

    private string Data => Path.Combine(_root, "Data");
    private string DbPath => Path.Combine(Data, "facerec.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TestTempRoot.TryDelete(_root);
    }

    [Fact]
    public void EachCategory_DeletesOnlyAfterItsOwnAge_AndNeverTouchesOtherFiles()
    {
        var settings = Real(s =>
        {
            s.FaceMatchDays = 10; s.UnknownFaceDays = 20; s.ReviewFaceDays = 30; s.PlateCropDays = 40;
            s.ClipDays = 50; s.AnprDiagnosticsDays = 5; s.AnprExportDays = 3; s.StagingOrphanHours = 12;
        });
        var gone = new[]
        {
            Evidence("unknown", $"match_Gate_20261001_120000_000_{PersonToken}_{Guid.NewGuid():N}.jpg", 11),
            Evidence("unknown", "unknown_Gate_old.jpg", 21),
            Evidence("unknown", "unknown_full_Gate_old.jpg", 21),
            Evidence("unknown", $"review_Gate_20261001_120000_000_coverage-review-10-20_{Guid.NewGuid():N}.jpg", 31),
            Evidence("plates", $"plate_20261001_120000_000_{Guid.NewGuid():N}.jpg", 41),
            Evidence("clips", "Gate_20261001_120000_unknown.mp4", 51),
            Evidence(Path.Combine("anpr-shadow", "crops"), "crop_Gate_x_crnn-AB1_paddle-AB1.jpg", 6),
            Evidence(Path.Combine("anpr-shadow", "rejected"), "rejected_Gate_x_small.jpg", 6),
            Evidence(Path.Combine("anpr-shadow", "roi"), "roi_Gate_x_main.jpg", 6),
            Evidence("anpr-shadow", "shadow-20261001.jsonl", 6),
            Evidence("anpr-shadow", "crop-shadow-20261001.jsonl", 6),
            Evidence(Path.Combine("anpr-shadow", "exports"), "campusguard-anpr-dataset-old.zip", 4),
            Evidence("unknown", $".face-{Guid.NewGuid():N}.jpg", 13 / 24.0),
            Evidence("plates", $".plate-{Guid.NewGuid():N}.jpg", 13 / 24.0),
            Evidence("clips", $".Gate_x.{Guid.NewGuid():N}.source.mp4", 13 / 24.0)
        };
        var kept = new[]
        {
            Evidence("unknown", $"match_Gate_20261002_120000_000_{PersonToken}_{Guid.NewGuid():N}.jpg", 9),
            Evidence("unknown", "unknown_Gate_young.jpg", 19),
            Evidence("unknown", "unknown_full_Gate_young.jpg", 19),
            Evidence("unknown", $"review_Gate_20261002_120000_000_coverage-review-1-2_{Guid.NewGuid():N}.jpg", 29),
            Evidence("plates", $"plate_20261002_120000_000_{Guid.NewGuid():N}.jpg", 39),
            Evidence("clips", "Gate_20261002_120000_unknown.mp4", 49),
            Evidence(Path.Combine("anpr-shadow", "crops"), "crop_Gate_y.jpg", 4),
            Evidence("anpr-shadow", "shadow-20261002.jsonl", 4),
            Evidence(Path.Combine("anpr-shadow", "exports"), "campusguard-anpr-dataset-new.zip", 2),
            Evidence("unknown", $".face-{Guid.NewGuid():N}.jpg", 11 / 24.0),
            Evidence("clips", $".Gate_y.{Guid.NewGuid():N}.source.mp4", 11 / 24.0),
            // Never swept, however old: other names, the review ledger, benchmarks, Enroll, logs.
            Evidence("unknown", "other_Gate.jpg", 400),
            Evidence("unknown", "match_Gate_wrong.png", 400),
            Evidence("clips", "notes.txt", 400),
            Evidence(Path.Combine("anpr-shadow", "reviews"), "review-ledger.jsonl", 400),
            Evidence("anpr-benchmarks", "range-session-ledger.jsonl", 400),
            Evidence(".", "PlateWatchlist.json", 400),
            Outside(Path.Combine("Enroll", "person-00000001 - Test"), "person_1_1.jpg", 400),
            Outside("Logs", "worker-20250101.log", 400)
        };

        var result = Sweep(new MockFaceDatabase(), settings);

        Assert.All(gone, f => Assert.False(File.Exists(f), Path.GetFileName(f)));
        Assert.All(kept, f => Assert.True(File.Exists(f), Path.GetFileName(f)));
        Assert.Equal(
            new[] { "FaceMatch:1", "UnknownFace:2", "ReviewFace:1", "PlateCrop:1", "Clip:1", "AnprDiagnostics:5", "AnprExport:1", "Staging:3" },
            result.Categories.Select(c => $"{c.Category.Name}:{c.Files}"));
        Assert.Null(result.SkippedReason);
    }

    [Fact]
    public void ZeroOrNegative_MeansNeverDelete()
    {
        var settings = Real(s =>
        {
            s.FaceMatchDays = 0; s.UnknownFaceDays = -1; s.ReviewFaceDays = 0; s.PlateCropDays = 0;
            s.ClipDays = 0; s.AnprDiagnosticsDays = 0; s.AnprExportDays = 0; s.StagingOrphanHours = 0;
        });
        var files = new[]
        {
            Evidence("unknown", "match_Gate_a.jpg", 1000), Evidence("unknown", "unknown_Gate_a.jpg", 1000),
            Evidence("plates", "plate_a.jpg", 1000), Evidence("clips", "Gate_a.mp4", 1000),
            Evidence(Path.Combine("anpr-shadow", "roi"), "roi_a.jpg", 1000), Evidence("unknown", ".face-a.jpg", 1000)
        };
        var db = new MockFaceDatabase();

        var result = Sweep(db, settings);

        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.Empty(result.Categories);
        Assert.Single(Audit(db, AuditActions.RetentionSweep));
        Assert.All(RetentionSweeper.Categories(settings), c => Assert.Null(c.MaxAge));
    }

    [Fact]
    public void HeldFiles_Survive_AndHoldsAreReloadedBeforeEveryCategory()
    {
        var inner = new MockFaceDatabase();
        inner.SaveIncidentEvidence(Hold(IncidentEvidenceStorage.Snapshots, "match_Gate_held.jpg", IncidentEvidenceStatuses.Held));
        inner.SaveIncidentEvidence(Hold(IncidentEvidenceStorage.Snapshots, "match_Gate_released.jpg", IncidentEvidenceStatuses.Released));
        inner.SaveIncidentEvidence(Hold(IncidentEvidenceStorage.Plates, "plate_pending.jpg", IncidentEvidenceStatuses.Pending));
        inner.SaveIncidentEvidence(Hold(IncidentEvidenceStorage.Clips, "match_Gate_late.jpg", IncidentEvidenceStatuses.Held));
        var (db, hook) = HookDatabase.Wrap(inner);
        // The second load (before UnknownFace) sees a hold created after the
        // sweep began; one load at sweep start would have missed it.
        hook.BeforeHolds = call =>
        {
            if (call == 2)
                inner.SaveIncidentEvidence(Hold(IncidentEvidenceStorage.Snapshots, "unknown_Gate_late.jpg", IncidentEvidenceStatuses.Pending));
        };
        string held = Evidence("unknown", "match_Gate_held.jpg", 40);
        string released = Evidence("unknown", "match_Gate_released.jpg", 40);
        string pending = Evidence("plates", "plate_pending.jpg", 40);
        string late = Evidence("unknown", "unknown_Gate_late.jpg", 40);
        string otherArea = Evidence("unknown", "match_Gate_late.jpg", 40);
        string free = Evidence("unknown", "unknown_Gate_free.jpg", 40);

        var result = Sweep(db, Real());

        Assert.True(File.Exists(held));
        Assert.True(File.Exists(pending));
        Assert.True(File.Exists(late));
        Assert.False(File.Exists(released));
        Assert.False(File.Exists(otherArea)); // a Clips hold does not protect a snapshot of the same name
        Assert.False(File.Exists(free));
        Assert.Equal(5, hook.HoldCalls); // FaceMatch, UnknownFace, ReviewFace, PlateCrop, Clip
        Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "FaceMatch").Held);
        Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "UnknownFace").Held);
        Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "PlateCrop").Held);
    }

    [Fact]
    public void DryRun_DeletesNothing_ChangesNoRow_AndWritesOneSummaryRow()
    {
        var db = new MockFaceDatabase();
        string match = Evidence("unknown", $"match_Gate_20261001_120000_000_{PersonToken}_{Guid.NewGuid():N}.jpg", 40);
        string plate = Evidence("plates", "plate_dry.jpg", 40);
        int logId = db.SaveAccessLog(new AccessLog { CameraId = "Gate", SnapshotFile = Path.GetFileName(match) });
        var logger = new ListLogger<RetentionSweeper>();

        var result = new RetentionSweeper(db, new RetentionSettings { Enabled = true }, Data, logger).Run();

        Assert.True(result.DryRun);
        Assert.Equal(2, result.Files);
        Assert.True(File.Exists(match));
        Assert.True(File.Exists(plate));
        Assert.Equal(Path.GetFileName(match), db.GetAccessLogById(logId)!.SnapshotFile);
        Assert.Null(db.GetAccessLogById(logId)!.EvidenceExpiredUtc);
        var row = Assert.Single(Audit(db, AuditActions.RetentionDryRun));
        Assert.Empty(Audit(db, AuditActions.RetentionSweep));
        Assert.Equal(RetentionSweeper.AuditUser, row.Username);
        Assert.StartsWith("dry run, nothing deleted", row.Details);
        Assert.Contains("FaceMatch>30d: 1 files", row.Details);
        Assert.Contains("PlateCrop>30d: 1 files", row.Details);
        Assert.DoesNotContain(PersonToken, row.Details);
        Assert.DoesNotContain("match_", row.Details);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("dry run, would delete FaceMatch"));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains(PersonToken) || e.Message.Contains("plate_dry"));
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mock")]
    public void RealSweep_ClearsPointers_KeepsRows_AndStampsExpiry(string kind)
    {
        string match = Path.GetFileName(Evidence("unknown", "match_Gate_A.jpg", 40));
        string clip = Path.GetFileName(Evidence("clips", "Gate_A.mp4", 40));
        string young = Path.GetFileName(Evidence("unknown", "unknown_Gate_young.jpg", 2));
        string unknown = Path.GetFileName(Evidence("unknown", "unknown_Gate_U.jpg", 40));
        string crop = Path.GetFileName(Evidence("plates", $"plate_20261001_120000_000_{Guid.NewGuid():N}.jpg", 40));
        string plateClip = Path.GetFileName(Evidence("clips", "Gate_P.mp4", 40));
        int a, b, u, p;
        var logger = new ListLogger<RetentionSweeper>();
        DateTime before = DateTime.UtcNow.AddSeconds(-1);

        using (var opened = Open(kind))
        {
            var db = opened.Db;
            a = db.SaveAccessLog(new AccessLog { CameraId = "Gate", SnapshotFile = match, ClipFile = clip });
            b = db.SaveAccessLog(new AccessLog { CameraId = "Gate", SnapshotFile = young });
            u = db.SaveUnknownPerson(new UnknownPerson { CameraId = "Gate", BestSnapshotFile = unknown });
            p = db.SavePlateEvent(new PlateEvent
            {
                PlateText = "ABC123", CameraId = "Gate", Category = "Normal", Decision = "Observed",
                Direction = "Entry", ObservationSource = "PassiveAnpr", CropFile = crop, CropStatus = "Available", ClipFile = plateClip
            });
            Assert.Equal(0, db.MarkEvidenceExpired("Elsewhere", new[] { match }, DateTime.UtcNow));
            Assert.Equal(0, db.MarkEvidenceExpired(IncidentEvidenceStorage.Snapshots, new[] { @"..\" + match, "" }, DateTime.UtcNow));

            var result = new RetentionSweeper(db, Real(), Data, logger).Run();

            Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "FaceMatch").RowsUpdated);
            Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "UnknownFace").RowsUpdated);
            Assert.Equal(1, result.Categories.Single(c => c.Category.Name == "PlateCrop").RowsUpdated);
            Assert.Equal(2, result.Categories.Single(c => c.Category.Name == "Clip").RowsUpdated);
            Assert.Single(Audit(db, AuditActions.RetentionSweep));
            if (kind == "mock") AssertExpired(db);
        }

        if (kind == "sqlite")
        {
            using var reopened = Open(kind);
            AssertExpired(reopened.Db);
        }

        Assert.False(File.Exists(Path.Combine(Data, "unknown", match)));
        Assert.True(File.Exists(Path.Combine(Data, "unknown", young)));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("Gate_A") || e.Message.Contains("plate_2026"));

        void AssertExpired(IFaceDatabase db)
        {
            var logA = db.GetAccessLogById(a)!;
            Assert.Null(logA.SnapshotFile);
            Assert.Null(logA.ClipFile);
            Assert.InRange(logA.EvidenceExpiredUtc!.Value, before, DateTime.UtcNow.AddSeconds(1));
            Assert.Equal(DateTimeKind.Utc, logA.EvidenceExpiredUtc.Value.Kind);

            var logB = db.GetAccessLogById(b)!;
            Assert.Equal(young, logB.SnapshotFile);
            Assert.Null(logB.EvidenceExpiredUtc);

            var person = db.GetUnknownPersonById(u)!;
            Assert.Equal("", person.BestSnapshotFile);
            Assert.NotNull(person.EvidenceExpiredUtc);

            var plate = db.GetPlateEventById(p)!;
            Assert.Null(plate.CropFile);
            Assert.Null(plate.ClipFile);
            Assert.Equal("Expired", plate.CropStatus);
            Assert.NotNull(plate.EvidenceExpiredUtc);
        }
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mock")]
    public async Task PlateAlertIncident_HoldsTheCropAndClip(string kind)
    {
        string crop = $"plate_20261001_120000_000_{Guid.NewGuid():N}.jpg";
        const string clip = "Gate_20261001_120000_plate-blacklist.mp4";
        Evidence("plates", crop, 40);
        Evidence("clips", clip, 40);
        using var opened = Open(kind);
        var db = opened.Db;
        var observation = new PlateObservation(Guid.NewGuid(), DateTime.UtcNow.AddDays(-40), "ABC123", "Gate", 0.99,
            "Blacklist", "Entry", clip, AlertMessage: "Blacklisted plate ABC123")
        { CropFile = crop, CropStatus = "Available" };
        int eventId = db.SavePlateObservation(observation);
        int alertId = db.GetPlateObservationReceipt(observation.ObservationId)!.AlertId!.Value;
        Assert.Equal(eventId, db.GetAlertById(alertId)!.PlateEventId);

        int incident = db.SaveIncident(new Incident { IncidentNumber = "INC-RET-1", Title = "Plate alert", CreatedBy = "admin" });
        db.SaveIncidentLink(new IncidentLink
        {
            IncidentId = incident, LinkType = IncidentLinkTypes.Alert, ReferenceId = alertId,
            ReferenceKey = alertId.ToString(), DisplayLabel = "Plate alert"
        });
        var files = new WorkerIncidentEvidenceFileStore(Options.Create(new RecognitionSettings { DatabasePath = DbPath }));
        await new PreserveIncidentEvidenceCommandHandler(db, files).Handle(new(incident, "Plate alert evidence", "admin", "Admin"), default);

        var holds = db.GetActiveIncidentEvidenceHolds().Select(h => $"{h.StorageArea}:{h.FileName}").ToList();
        Assert.Contains($"{IncidentEvidenceStorage.Plates}:{crop}", holds);
        Assert.Contains($"{IncidentEvidenceStorage.Clips}:{clip}", holds);

        Sweep(db, Real());

        Assert.True(File.Exists(Path.Combine(Data, "plates", crop)));
        Assert.True(File.Exists(Path.Combine(Data, "clips", clip)));
        Assert.Equal(crop, db.GetPlateEventById(eventId)!.CropFile);
    }

    [Fact]
    public void Sqlite_AddsTheColumns_AndBackfillsExistingPlateAlerts()
    {
        Directory.CreateDirectory(Data);
        var observation = new PlateObservation(Guid.NewGuid(), DateTime.UtcNow, "ABC123", "Gate", 0.99,
            "Blacklist", "Entry", null, AlertMessage: "Blacklisted plate ABC123");
        int eventId, alertId;
        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, DbPath))
        {
            eventId = db.SavePlateObservation(observation);
            alertId = db.GetPlateObservationReceipt(observation.ObservationId)!.AlertId!.Value;
        }
        SqliteConnection.ClearAllPools();
        Sql("UPDATE Alerts SET PlateEventId = NULL;");

        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, DbPath))
            Assert.Equal(eventId, db.GetAlertById(alertId)!.PlateEventId);

        SqliteConnection.ClearAllPools();
        foreach (var (table, column) in new[] { ("AccessLogs", "EvidenceExpiredUtc"), ("UnknownPersons", "EvidenceExpiredUtc"), ("PlateEvents", "EvidenceExpiredUtc"), ("Alerts", "PlateEventId") })
            Assert.Contains(column, Columns(table));
    }

    [Fact]
    public void Postgres_HasTheSameColumns_Backfill_Readers_AndExpiry()
    {
        string pg = RepoText("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");
        foreach (string table in new[] { "AccessLogs", "UnknownPersons", "PlateEvents" })
            Assert.Contains($"ALTER TABLE {table} ADD COLUMN IF NOT EXISTS EvidenceExpiredUtc TIMESTAMP WITH TIME ZONE NULL;", pg);
        Assert.Contains("ALTER TABLE Alerts ADD COLUMN IF NOT EXISTS PlateEventId INTEGER NULL;", pg);
        Assert.Contains("UPDATE Alerts a SET PlateEventId = r.PlateEventId FROM PlateObservationReceipts r", pg);
        Assert.Contains("+ PlateObservationStore.PostgreSqlSchema + AlertPlateEventBackfillSql;", pg);
        Assert.Contains("public int MarkEvidenceExpired(string storageArea, IReadOnlyCollection<string> fileNames, DateTime expiredUtc)", pg);
        Assert.Contains("EvidenceExpiryStatements.For(storageArea)", pg);
        Assert.Equal(3, Count(pg, "IsSimulated, SnapshotFile, EvidenceExpiredUtc"));
        Assert.Equal(2, Count(pg, "EvidenceExpiredUtc = reader.IsDBNull(18) ? null : reader.GetDateTime(18)"));
        Assert.Contains("EvidenceExpiredUtc=r.IsDBNull(18)?null:r.GetDateTime(18)", pg);
        Assert.Equal(3, Count(pg, "CropStatus, EvidenceExpiredUtc"));
        Assert.Equal(2, Count(pg, "EvidenceExpiredUtc = reader.IsDBNull(12) ? null : reader.GetDateTime(12)"));
        Assert.Contains("EvidenceExpiredUtc=r.IsDBNull(12)?null:r.GetDateTime(12)", pg);
        Assert.Equal(2, Count(pg, "AccessLogId, PlateEventId FROM Alerts"));
        Assert.Contains("EvidenceExpiredUtc = reader.IsDBNull(11) ? null : reader.GetDateTime(11)", pg);
        Assert.Contains("INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId)", pg);

        string store = RepoText("CampusGuard.Infrastructure", "Persistence", "PlateObservationStore.cs");
        Assert.Contains("IsAcknowledged,AccessLogId,PlateEventId)", store);
        Assert.Contains("(\"plateEvent\", eventId)", store);
    }

    [Fact]
    public void HoldsThatFailToLoad_OrNoDatabase_DeleteNothing()
    {
        var files = new[]
        {
            Evidence("unknown", "match_Gate_x.jpg", 40), Evidence("plates", "plate_x.jpg", 40),
            Evidence(Path.Combine("anpr-shadow", "roi"), "roi_x.jpg", 40), Evidence("unknown", ".face-x.jpg", 40)
        };
        var inner = new MockFaceDatabase();
        var (failing, hook) = HookDatabase.Wrap(inner);
        hook.ThrowOnHolds = true;

        var result = Sweep(failing, Real());

        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.StartsWith("active holds could not be loaded before FaceMatch", result.SkippedReason);
        var row = Assert.Single(Audit(inner, AuditActions.RetentionSweepSkipped));
        Assert.Contains("skipped: active holds could not be loaded", row.Details);

        var (offline, offlineHook) = HookDatabase.Wrap(new MockFaceDatabase());
        offlineHook.Available = false;
        var offlineResult = Sweep(offline, Real());
        Assert.Equal("database unavailable", offlineResult.SkippedReason);
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.Equal(0, offlineHook.HoldCalls);
    }

    [Fact]
    public void SettingsAudit_IsWrittenOnlyWhenTheSettingsChange()
    {
        var db = new MockFaceDatabase();
        var settings = new RetentionSettings();

        Assert.True(RetentionSweeper.RecordSettingsIfChanged(db, settings, NullLogger.Instance));
        Assert.False(RetentionSweeper.RecordSettingsIfChanged(db, settings, NullLogger.Instance));
        settings.DryRun = false;
        Assert.True(RetentionSweeper.RecordSettingsIfChanged(db, settings, NullLogger.Instance));

        var rows = Audit(db, AuditActions.RetentionSettingsChanged);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Details == "Enabled=False; DryRun=True; FaceMatchDays=30; UnknownFaceDays=30; ReviewFaceDays=30; PlateCropDays=30; ClipDays=30; AnprDiagnosticsDays=14; AnprExportDays=7; StagingOrphanHours=24; SweepIntervalHours=6");
    }

    [Fact]
    public async Task Service_WarnsAboutObsoleteKeys_AuditsSettings_AndIdlesWhenDisabled()
    {
        var db = new MockFaceDatabase();
        string old = Evidence("unknown", "match_Gate_old.jpg", 400);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Retention:Enabled"] = "false",
            ["Retention:SnapshotRetentionDays"] = "1",
            ["Retention:ClipRetentionDays"] = "1"
        }).Build();
        var settings = new RetentionSettings();
        configuration.GetSection(RetentionSettings.SectionName).Bind(settings);
        var logger = new ListLogger<RetentionService>();
        using var service = new RetentionService(logger, Options.Create(new RecognitionSettings { DatabasePath = DbPath }),
            Options.Create(settings), db, configuration);

        await service.StartAsync(default);
        await service.ExecuteTask!;

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("SnapshotRetentionDays, ClipRetentionDays"));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Retention is DISABLED"));
        Assert.Single(Audit(db, AuditActions.RetentionSettingsChanged));
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void ShippedConfigs_AndCodeDefaults_AreOffAndDryRun()
    {
        var defaults = new RetentionSettings();
        Assert.False(defaults.Enabled);
        Assert.True(defaults.DryRun);
        Assert.Equal((30, 30, 30, 30, 30, 14, 7, 24, 6),
            (defaults.FaceMatchDays, defaults.UnknownFaceDays, defaults.ReviewFaceDays, defaults.PlateCropDays, defaults.ClipDays,
             defaults.AnprDiagnosticsDays, defaults.AnprExportDays, defaults.StagingOrphanHours, defaults.SweepIntervalHours));

        foreach (var parts in new[]
        {
            new[] { "CampusGuard.VisionWorker", "appsettings.json" },
            new[] { "deploy", "config", "production", "worker.json" }
        })
        {
            using var json = JsonDocument.Parse(RepoText(parts), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var retention = json.RootElement.GetProperty("Retention");
            Assert.False(retention.GetProperty("Enabled").GetBoolean());
            Assert.True(retention.GetProperty("DryRun").GetBoolean());
            foreach (string key in RetentionSettings.ObsoleteKeys)
                Assert.False(retention.TryGetProperty(key, out _), key);
        }

        Assert.Contains("--Retention:Enabled=false", RepoText(".claude", "skills", "verify", "SKILL.md"));
    }

    [Fact]
    public void Logs_AreKept90Days_ByTheLoggersThemselves()
    {
        Assert.Equal(90, DiagnosticLogPath.DefaultRetentionDays);
        string worker = RepoText("CampusGuard.VisionWorker", "Program.cs");
        Assert.Contains("retainedFileCountLimit: null,", worker);
        Assert.Contains("retainedFileTimeLimit: DiagnosticLogPath.DefaultRetention,", worker);
        Assert.Contains("DiagnosticLogPath.DefaultRetentionDays));", RepoText("CampusGuard.Web", "Program.cs"));

        string logs = Path.Combine(_root, "Logs");
        DateTime now = DateTime.UtcNow;
        string ancient = Outside("Logs", "web-20250101.log", 100);
        string recent = Outside("Logs", "web-20250201.log", 80);
        string workerLog = Outside("Logs", "worker-20250101.log", 100);
        DateTime clock = now;
        var provider = new DailyFileLoggerProvider(logs, "Web", DiagnosticLogPath.DefaultRetentionDays, () => clock);
        try
        {
            Assert.False(File.Exists(ancient));
            Assert.True(File.Exists(recent));

            // The Web runs for weeks: the next day roll applies the same 90 days.
            clock = now.AddDays(15);
            provider.CreateLogger("Test").LogInformation("day roll");
            Assert.False(File.Exists(recent));
            Assert.True(File.Exists(Path.Combine(logs, $"web-{clock:yyyyMMdd}.log")));
            Assert.True(File.Exists(workerLog)); // the worker's files belong to Serilog
        }
        finally
        {
            provider.Dispose();
        }
    }

    [Fact]
    public void ExpiredRows_AreNeverMatchedToANeighbouringFile()
    {
        string page = RepoText("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");
        int method = page.IndexOf("private string ResolveCaptureUrl(AccessLogDto item)", StringComparison.Ordinal);
        int expired = page.IndexOf("if (item.EvidenceExpiredUtc != null)", Math.Max(0, method), StringComparison.Ordinal);
        int guess = page.IndexOf("Directory.GetFiles(directory, $\"{prefix}_{camera}_*.jpg\")", Math.Max(0, method), StringComparison.Ordinal);
        Assert.True(method > 0 && expired > method && guess > expired);
        Assert.Contains("Evidence expired by retention", page);
        Assert.Contains("Plate crop expired by retention",
            RepoText("CampusGuard.Web", "Components", "Shared", "PlateCropEvidence.razor"));
    }

    // --- helpers ---

    private static RetentionSettings Real(Action<RetentionSettings>? configure = null)
    {
        var settings = new RetentionSettings { Enabled = true, DryRun = false };
        configure?.Invoke(settings);
        return settings;
    }

    private RetentionSweepResult Sweep(IFaceDatabase db, RetentionSettings settings) =>
        new RetentionSweeper(db, settings, Data, NullLogger.Instance).Run();

    private string Evidence(string folder, string name, double ageDays) => Write(Path.Combine(Data, folder), name, ageDays);

    private string Outside(string folder, string name, double ageDays) => Write(Path.Combine(_root, folder), name, ageDays);

    private static string Write(string directory, string name, double ageDays)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "synthetic evidence bytes");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    private static IncidentEvidence Hold(string area, string file, string status) => new()
    {
        IncidentId = 1, EvidenceType = IncidentEvidenceTypes.Snapshot, StorageArea = area, FileName = file,
        SourceType = IncidentLinkTypes.AccessLog, SourceId = 1, Status = status, HoldReason = "test hold"
    };

    private static List<AuditEntry> Audit(IFaceDatabase db, string action) =>
        db.GetRecentAuditEntries(500).Where(a => a.Action == action).ToList();

    private sealed record OpenedDatabase(IFaceDatabase Db) : IDisposable
    {
        public void Dispose() => (Db as IDisposable)?.Dispose();
    }

    private OpenedDatabase Open(string kind)
    {
        Directory.CreateDirectory(Data);
        return new OpenedDatabase(kind == "sqlite"
            ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, DbPath)
            : new MockFaceDatabase());
    }

    private void Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private HashSet<string> Columns(string table)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) columns.Add(reader.GetString(1));
        return columns;
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string RepoText(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// <summary>Passes every call through, with hooks on availability and hold loads.</summary>
    public class HookDatabase : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public bool Available { get; set; } = true;
        public bool ThrowOnHolds { get; set; }
        public int HoldCalls { get; private set; }
        public Action<int>? BeforeHolds { get; set; }

        public static (IFaceDatabase Db, HookDatabase Hook) Wrap(IFaceDatabase inner)
        {
            var proxy = Create<IFaceDatabase, HookDatabase>();
            var hook = (HookDatabase)(object)proxy;
            hook.Inner = inner;
            return (proxy, hook);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "get_" + nameof(IFaceDatabase.IsAvailable))
                return Available && Inner.IsAvailable;
            if (targetMethod.Name == nameof(IFaceDatabase.GetActiveIncidentEvidenceHolds))
            {
                HoldCalls++;
                BeforeHolds?.Invoke(HoldCalls);
                if (ThrowOnHolds) throw new InvalidOperationException("holds unavailable");
            }
            try { return targetMethod.Invoke(Inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
