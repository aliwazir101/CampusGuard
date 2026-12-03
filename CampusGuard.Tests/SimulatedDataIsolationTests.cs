using CampusGuard.Core.Application.AccessEvents.Queries;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Analytics.Queries;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Core.Application.Search;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// P7b - Simulated Data Isolation. Simulated/test events stay available
/// for demos and troubleshooting but must NEVER contaminate official
/// attendance, analytics, reports, exports, KPIs or search - and must
/// never look identical to a real record. These tests pin both halves:
/// official consumers exclude IsSimulated rows by default, and the
/// explicit include-test-data mode returns them clearly flagged.
/// </summary>
public class SimulatedDataIsolationTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    /// <summary>Fresh EMPTY database per test. MockFaceDatabase seeds
    /// demo rows (by design, for UI demos), so official-data assertions
    /// run against a throwaway SQLite file instead - the same engine the
    /// pilot uses in production.</summary>
    private sealed class TempDb : IDisposable
    {
        public SqliteFaceDatabase Db { get; }
        public string Path { get; }

        public TempDb()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                $"campusguard-p7b-{Guid.NewGuid():N}.db");
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path);
        }

        public void Dispose()
        {
            Db.Dispose();
            try { File.Delete(Path); } catch { /* best effort */ }
        }
    }

    // ------------------------------------------------------------------
    // Builders
    // ------------------------------------------------------------------

    /// <summary>Local wall-clock instant converted exactly the way the
    /// handlers convert day boundaries, so tests pass in any timezone.</summary>
    private static DateTime LocalUtc(DateTime localDay, int hour, int minute = 0)
        => DateTime.SpecifyKind(localDay.Date.AddHours(hour).AddMinutes(minute),
            DateTimeKind.Local).ToUniversalTime();

    private static AccessLog Formal(
        int? personId, DateTime utc, string direction, bool simulated,
        string cameraId = "Rfid_Gate_1") => new()
    {
        TimestampUtc = utc,
        PersonId = personId,
        CameraId = cameraId,
        Similarity = 1.0,
        IsMatch = true,
        Direction = direction,
        Decision = "Grant",
        Category = "Normal",
        EventClassification = EventClassification.Access,
        VerificationLevel = VerificationLevel.Verified,
        IsSimulated = simulated
    };

    private static Person Student(string name, string reg) => new()
    {
        Name = name,
        RegistrationNo = reg,
        PersonType = "Student"
    };

    // ------------------------------------------------------------------
    // 1. Simulated entry does not mark a person Present
    // ------------------------------------------------------------------

    [Fact]
    public async Task SimulatedEntry_DoesNotMarkPersonPresent()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Sim Only", "SIM-001"));
        var today = DateTime.Today;

        db.SaveAccessLog(Formal(pid, LocalUtc(today, 9), "Entry", simulated: true));

        var rows = await new GetAttendanceRangeQueryHandler(db)
            .Handle(new GetAttendanceRangeQuery(today, today), Ct);

        var row = Assert.Single(rows);
        Assert.Equal(0, row.DaysPresent);
        Assert.False(row.Days.Single().Present);
        Assert.Equal(0, row.Days.Single().EventsCount);
    }

    // ------------------------------------------------------------------
    // 2. Simulated exit does not affect first-in / last-out
    // ------------------------------------------------------------------

    [Fact]
    public async Task SimulatedExit_DoesNotAffectFirstInLastOut()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Real Entry", "REG-002"));
        var today = DateTime.Today;

        db.SaveAccessLog(Formal(pid, LocalUtc(today, 9), "Entry", simulated: false));
        db.SaveAccessLog(Formal(pid, LocalUtc(today, 17), "Exit", simulated: true));

        var rows = await new GetAttendanceRangeQueryHandler(db)
            .Handle(new GetAttendanceRangeQuery(today, today), Ct);

        var cell = Assert.Single(Assert.Single(rows).Days);
        Assert.True(cell.Present);
        Assert.NotNull(cell.FirstIn);          // the real entry stands
        Assert.Null(cell.LastOut);             // the simulated exit does not
        Assert.Equal(1, cell.EventsCount);     // only the real event counts
        Assert.Equal(0, rows.Single().TotalHours, 3); // no fake presence-hours
    }

    // ------------------------------------------------------------------
    // 3. Simulated events do not affect attendance KPIs (projection)
    // ------------------------------------------------------------------

    [Fact]
    public async Task AttendanceProjection_KpisIgnoreSimulated()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int real = db.SavePerson(Student("Real Person", "REG-003"));
        int sim = db.SavePerson(Student("Sim Person", "SIM-003"));
        var today = DateTime.Today;

        db.SaveAccessLog(Formal(real, LocalUtc(today, 8, 30), "Entry", simulated: false));
        db.SaveAccessLog(Formal(sim, LocalUtc(today, 8, 30), "Entry", simulated: true));
        db.SaveAccessLog(Formal(sim, LocalUtc(today, 16), "Exit", simulated: true));

        var rows = await new GetAttendanceProjectionQueryHandler(db)
            .Handle(new GetAttendanceProjectionQuery(today), Ct);

        var realRow = rows.Single(r => r.RegistrationNo == "REG-003");
        var simRow = rows.Single(r => r.RegistrationNo == "SIM-003");

        Assert.True(realRow.Present);
        Assert.False(simRow.Present);
        Assert.Equal(0, simRow.EventsCount);
        Assert.Null(simRow.FirstIn);
        Assert.Null(simRow.LastOut);
        Assert.Equal(1, rows.Count(r => r.Present)); // KPI: exactly one present
    }

    // ------------------------------------------------------------------
    // 4. Simulated events do not affect analytics totals
    // ------------------------------------------------------------------

    [Fact]
    public async Task Analytics_TotalsIgnoreSimulated()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Analytics", "REG-004"));
        var now = DateTime.UtcNow;

        db.SaveAccessLog(Formal(pid, now.AddHours(-1), "Entry", simulated: false));
        db.SaveAccessLog(Formal(pid, now.AddHours(-2), "Exit", simulated: false));
        db.SaveAccessLog(Formal(pid, now.AddMinutes(-30), "Entry", simulated: true));
        db.SaveAccessLog(Formal(pid, now.AddMinutes(-20), "Entry", simulated: true));
        db.SaveAccessLog(Formal(pid, now.AddMinutes(-10), "Exit", simulated: true));

        var dto = await new GetAnalyticsQueryHandler(db)
            .Handle(new GetAnalyticsQuery(Days: 7), Ct);

        Assert.Equal(2, dto.TotalEvents);
        Assert.Equal(2, dto.Grants);
        Assert.Equal(2, dto.Daily.Sum(d => d.Count));
    }

    // ------------------------------------------------------------------
    // 5 + 8 + 9. Reports: default real-only; Admin include-mode returns
    //            flagged rows; DTO retains IsSimulated
    // ------------------------------------------------------------------

    [Fact]
    public async Task Reports_DefaultExcludesSimulated_IncludeModeFlagsThem()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Report", "REG-005"));
        var today = DateTime.Today;

        int realId = db.SaveAccessLog(Formal(pid, LocalUtc(today, 10), "Entry", simulated: false));
        int simId = db.SaveAccessLog(Formal(pid, LocalUtc(today, 11), "Entry", simulated: true));

        var handler = new GetReportEventsQueryHandler(db);

        // Official default: real-only.
        var official = await handler.Handle(
            new GetReportEventsQuery(today, today, null, null, "Person"), Ct);
        var onlyReal = Assert.Single(official);
        Assert.Equal(realId, onlyReal.Id);
        Assert.False(onlyReal.IsSimulated);

        // Clearly named Admin test-data mode: both rows, test row flagged.
        var withTest = await handler.Handle(
            new GetReportEventsQuery(today, today, null, null, "Person",
                IncludeSimulated: true), Ct);
        Assert.Equal(2, withTest.Count);
        Assert.True(withTest.Single(e => e.Id == simId).IsSimulated);
        Assert.False(withTest.Single(e => e.Id == realId).IsSimulated);
    }

    // ------------------------------------------------------------------
    // 6. Official CSV paths (raw SQL repository) ignore simulated rows.
    //    /attendance.csv reads EventsRepository.GetAttendance and the
    //    dashboard reads GetStats/GetRecentEvents - all real-only now.
    // ------------------------------------------------------------------

    [Fact]
    public void RawSqlRepository_AttendanceStatsAndFeed_IgnoreSimulated()
    {
        using var tmp = new TempDb();
        {
            var db = tmp.Db;
            string path = tmp.Path;
            int real = db.SavePerson(Student("Csv Real", "REG-006"));
            int sim = db.SavePerson(Student("Csv Sim", "SIM-006"));
            var today = DateTime.Today;

            db.SaveAccessLog(Formal(real, LocalUtc(today, 9), "Entry", simulated: false));
            db.SaveAccessLog(Formal(real, LocalUtc(today, 17), "Exit", simulated: true)); // must not close the day
            db.SaveAccessLog(Formal(sim, LocalUtc(today, 9, 30), "Entry", simulated: true));
            db.SaveAccessLog(Formal(sim, LocalUtc(today, 16), "Exit", simulated: true));

            var repo = new EventsRepository(Options.Create(new DashboardSettings { DatabasePath = path }));

            var attendance = repo.GetAttendance(today);
            var realRow = attendance.Single(r => r.Name == "Csv Real");
            var simRow = attendance.Single(r => r.Name == "Csv Sim");

            Assert.True(realRow.Present);
            Assert.NotNull(realRow.FirstLocal);
            Assert.Null(realRow.LastLocal);          // simulated exit ignored
            Assert.Equal(1, realRow.Events);
            Assert.False(simRow.Present);            // simulated-only person absent
            Assert.Equal(0, simRow.Events);

            var stats = repo.GetStats();
            Assert.Equal(1, stats.EventsToday);      // only the real event
            Assert.Equal(1, stats.KnownToday);
            Assert.Equal(0, stats.UnknownToday);

            var feed = repo.GetRecentEvents(50);
            Assert.Single(feed);                     // raw live feed real-only
        }
    }

    // ------------------------------------------------------------------
    // 7. Global search returns no event rows (simulated or otherwise) -
    //    the entity types it searches are unaffected by test traffic.
    // ------------------------------------------------------------------

    [Fact]
    public async Task GlobalSearch_ReturnsNoEventRows_WithSimulatedPresent()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Search Target", "REG-007"));
        db.SaveAccessLog(Formal(pid, DateTime.UtcNow, "Entry", simulated: true));

        var hits = await new GlobalSearchQueryHandler(db)
            .Handle(new GlobalSearchQuery("Search Target"), Ct);

        var hit = Assert.Single(hits);
        Assert.Equal("Person", hit.Kind);            // the PERSON is real and findable
        Assert.All(hits, h => Assert.DoesNotContain("report", h.Url,
            StringComparison.OrdinalIgnoreCase));    // no deep link into event data
    }

    // ------------------------------------------------------------------
    // 8 + 9 + 10. Operational live feed: simulated rows arrive FLAGGED so
    //             the UI badges them with the single shared TEST label.
    // ------------------------------------------------------------------

    [Fact]
    public async Task LiveFeed_CarriesIsSimulatedFlag_ForTestBadge()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Live", "REG-008"));
        db.SaveAccessLog(Formal(pid, DateTime.UtcNow.AddSeconds(-5), "Entry", simulated: false));
        db.SaveAccessLog(Formal(pid, DateTime.UtcNow, "Entry", simulated: true));

        var feed = await new GetRecentAccessLogsQueryHandler(db)
            .Handle(new GetRecentAccessLogsQuery(10), Ct);

        Assert.Equal(2, feed.Count);
        Assert.True(feed.First().IsSimulated);               // newest = the test row
        Assert.False(feed.Last().IsSimulated);
        Assert.Equal(DataIntegrity.TestLabel, DataIntegrity.Label(feed.First().IsSimulated));
        Assert.Null(DataIntegrity.Label(feed.Last().IsSimulated));
    }

    [Fact]
    public async Task EntryExitStream_DefaultRealOnly_AdminIncludeFlagsRows()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Stream", "REG-009"));
        db.SaveAccessLog(Formal(pid, DateTime.UtcNow.AddMinutes(-2), "Entry", simulated: false));
        db.SaveAccessLog(Formal(pid, DateTime.UtcNow.AddMinutes(-1), "Entry", simulated: true));

        var handler = new GetAccessEventsQueryHandler(db);

        var official = await handler.Handle(new GetAccessEventsQuery(100), Ct);
        Assert.Single(official, e => e.EventType == "Face");
        Assert.All(official, e => Assert.False(e.IsSimulated));

        var withTest = await handler.Handle(
            new GetAccessEventsQuery(100, IncludeSimulated: true), Ct);
        var faces = withTest.Where(e => e.EventType == "Face").ToList();
        Assert.Equal(2, faces.Count);
        Assert.Equal(1, faces.Count(e => e.IsSimulated));
    }

    [Fact]
    public void DataIntegrityLabel_IsSingleUnambiguousContract()
    {
        Assert.Equal("TEST", DataIntegrity.TestLabel);
        Assert.Equal(DataIntegrity.TestLabel, DataIntegrity.Label(isSimulated: true));
        Assert.Null(DataIntegrity.Label(isSimulated: false));
    }

    // ------------------------------------------------------------------
    // 11. Real events remain unchanged when simulated rows exist
    // ------------------------------------------------------------------

    [Fact]
    public async Task RealEvents_RemainUnchanged_WhenSimulatedRowsPresent()
    {
        var today = DateTime.Today;

        static async Task<(AttendanceRangeRowDto Row, AnalyticsDto Analytics)> Run(
            IFaceDatabase db, DateTime day)
        {
            var range = await new GetAttendanceRangeQueryHandler(db)
                .Handle(new GetAttendanceRangeQuery(day, day), Ct);
            var analytics = await new GetAnalyticsQueryHandler(db)
                .Handle(new GetAnalyticsQuery(Days: 7), Ct);
            return (range.Single(), analytics);
        }

        // Baseline: real-only database.
        using var cleanTmp = new TempDb();
        var clean = cleanTmp.Db;
        int p1 = clean.SavePerson(Student("Baseline", "REG-010"));
        clean.SaveAccessLog(Formal(p1, LocalUtc(today, 9), "Entry", simulated: false));
        clean.SaveAccessLog(Formal(p1, LocalUtc(today, 17), "Exit", simulated: false));
        var baseline = await Run(clean, today);

        // Same real data PLUS simulated noise.
        using var noisyTmp = new TempDb();
        var noisy = noisyTmp.Db;
        int p2 = noisy.SavePerson(Student("Baseline", "REG-010"));
        noisy.SaveAccessLog(Formal(p2, LocalUtc(today, 9), "Entry", simulated: false));
        noisy.SaveAccessLog(Formal(p2, LocalUtc(today, 17), "Exit", simulated: false));
        noisy.SaveAccessLog(Formal(p2, LocalUtc(today, 7), "Entry", simulated: true));
        noisy.SaveAccessLog(Formal(p2, LocalUtc(today, 22), "Exit", simulated: true));
        var mixed = await Run(noisy, today);

        Assert.Equal(baseline.Row.DaysPresent, mixed.Row.DaysPresent);
        Assert.Equal(baseline.Row.TotalHours, mixed.Row.TotalHours, 3);
        Assert.Equal(baseline.Row.Days.Single().FirstIn, mixed.Row.Days.Single().FirstIn);
        Assert.Equal(baseline.Row.Days.Single().LastOut, mixed.Row.Days.Single().LastOut);
        Assert.Equal(baseline.Analytics.TotalEvents, mixed.Analytics.TotalEvents);
        Assert.Equal(baseline.Analytics.Grants, mixed.Analytics.Grants);
    }

    // ------------------------------------------------------------------
    // 12. SQLite, PostgreSQL and Mock implementations share semantics.
    //     PostgreSQL runs only when CAMPUSGUARD_PG_TEST_CS is set (a
    //     scratch database); rows are isolated by a unique camera id so
    //     the test is safe on a shared server and needs no cleanup.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("mock")]
    [InlineData("sqlite")]
    [InlineData("postgres")]
    public void AllImplementations_UseEquivalentSimulatedSemantics(string kind)
    {
        string marker = $"Cam_{Guid.NewGuid():N}";
        string? tempPath = null;
        IFaceDatabase? db = null;
        try
        {
            switch (kind)
            {
                case "mock":
                    db = new MockFaceDatabase();
                    break;
                case "sqlite":
                    tempPath = Path.Combine(Path.GetTempPath(), $"campusguard-p7b-{Guid.NewGuid():N}.db");
                    db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, tempPath);
                    break;
                case "postgres":
                    string? cs = Environment.GetEnvironmentVariable("CAMPUSGUARD_PG_TEST_CS");
                    if (string.IsNullOrWhiteSpace(cs))
                        return; // no server configured - PG leg is opt-in
                    db = new PostgreSqlFaceDatabase(NullLogger<PostgreSqlFaceDatabase>.Instance, cs);
                    break;
            }

            var now = DateTime.UtcNow;
            db!.SaveAccessLog(Formal(null, now.AddSeconds(-2), "Entry", simulated: false, cameraId: marker));
            db.SaveAccessLog(Formal(null, now.AddSeconds(-1), "Entry", simulated: true, cameraId: marker));

            List<AccessLog> Mine(IEnumerable<AccessLog> logs) =>
                logs.Where(l => l.CameraId == marker).ToList();

            // Recent: default real-only, explicit include returns both.
            Assert.Single(Mine(db.GetRecentAccessLogs(500)));
            Assert.Equal(2, Mine(db.GetRecentAccessLogs(500, includeSimulated: true)).Count);

            // Range: same contract.
            var from = now.AddMinutes(-1);
            var to = now.AddMinutes(1);
            Assert.Single(Mine(db.GetAccessLogsInRange(from, to)));
            Assert.Equal(2, Mine(db.GetAccessLogsInRange(from, to, includeSimulated: true)).Count);

            // The surviving default row is the real one, and the flag
            // round-trips through storage on every implementation.
            var survivor = Mine(db.GetRecentAccessLogs(500)).Single();
            Assert.False(survivor.IsSimulated);
            var flagged = Mine(db.GetRecentAccessLogs(500, includeSimulated: true))
                .Single(l => l.IsSimulated);
            Assert.True(flagged.IsSimulated);
        }
        finally
        {
            (db as IDisposable)?.Dispose();
            if (tempPath != null)
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }


    [Fact]
    public void SqliteAccessLogRoundTrip_PreservesUtcTimestamp()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        var expectedUtc = new DateTime(2026, 7, 21, 9, 30, 0, DateTimeKind.Utc);

        int id = db.SaveAccessLog(Formal(
            personId: null,
            utc: expectedUtc,
            direction: "Entry",
            simulated: true));

        var loaded = db.GetAccessLogById(id);
        Assert.NotNull(loaded);
        Assert.Equal(DateTimeKind.Utc, loaded!.TimestampUtc.Kind);
        Assert.Equal(expectedUtc, loaded.TimestampUtc);
    }

    // ------------------------------------------------------------------
    // Correlation isolation: a simulated transaction must never link to,
    // upgrade or downgrade a REAL event (and vice versa) - while the
    // demo path (simulated card + simulated face) keeps correlating and
    // real traffic behaves exactly as before P7b.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Correlation_NeverCrossesRealTestBoundary()
    {
        using var tmp = new TempDb();
        var db = tmp.Db;
        int pid = db.SavePerson(Student("Correlate", "REG-012"));
        db.SaveCamera(new CameraDevice
        {
            Name = "Cam_Watcher",
            Source = "demo",
            Enabled = true,
            Direction = "Entry",
            Purpose = "Both",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification,
            AssociatedAccessPointId = "Rfid_Gate_1"
        });

        var handler = new RecordAccessEventCommandHandler(
            db, new MockHardwareRegistry(),
            NullLogger<RecordAccessEventCommandHandler>.Instance);

        RecordAccessEventCommand Access(bool simulated, string sourceEventId) => new(
            PersonId: pid,
            UnknownPersonId: null,
            CameraId: "Rfid_Gate_1",
            Similarity: 1.0,
            IsMatch: true,
            Direction: "Entry",
            LivenessVerified: false,
            LivenessScore: null,
            Category: "Normal",
            ClipFile: null,
            EventClassification: EventClassification.Access,
            VerificationLevel: VerificationLevel.Verified,
            IsSimulated: simulated,
            FaceVerificationRequired: true,
            CorrelationReplayKey: sourceEventId);

        AccessLog Observation(bool simulated) => new()
        {
            TimestampUtc = DateTime.UtcNow,
            PersonId = pid,
            CameraId = "Cam_Watcher",
            Similarity = 0.93,
            IsMatch = true,
            Direction = "Entry",
            Decision = "Grant",
            Category = "Normal",
            EventClassification = EventClassification.Observation,
            VerificationLevel = VerificationLevel.Unverified,
            IsSimulated = simulated
        };

        // A REAL face observation is pending at the watched gate...
        int realObsId = db.SaveAccessLog(Observation(simulated: false));

        // ...and a SIMULATED card scan arrives inside the window.
        var simAccess = await handler.Handle(Access(simulated: true, "sim-card-1"), Ct);

        Assert.Null(simAccess.RelatedEventId);                    // no cross-link
        Assert.Equal(VerificationLevel.Unverified, simAccess.VerificationLevel);
        Assert.Null(db.GetAccessLogById(realObsId)!.RelatedEventId); // real row untouched

        // Demo path still works: simulated card + simulated face correlate.
        db.SaveAccessLog(Observation(simulated: true));
        var simAccess2 = await handler.Handle(Access(simulated: true, "sim-card-2"), Ct);
        Assert.NotNull(simAccess2.RelatedEventId);
        Assert.Equal(VerificationLevel.Correlated, simAccess2.VerificationLevel);

        // Real path unchanged: the pending REAL observation from the start
        // correlates with a REAL card scan exactly as before P7b.
        var realAccess = await handler.Handle(Access(simulated: false, "real-card-1"), Ct);
        Assert.Equal(realObsId, realAccess.RelatedEventId);
        Assert.Equal(VerificationLevel.Correlated, realAccess.VerificationLevel);
    }
}
