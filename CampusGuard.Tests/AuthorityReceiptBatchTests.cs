using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Analytics.Queries;
using CampusGuard.Core.Application.CameraMatches.Queries;
using CampusGuard.Core.Application.Dashboard.Queries;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace CampusGuard.Tests;

public sealed class AuthorityReceiptBatchTests(ITestOutputHelper output)
{
    // This is a real SQLite statement trace, not a count of calls to a new helper.
    private sealed class Storage : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "cg-p91-" + Guid.NewGuid().ToString("N"));
        public SqliteFaceDatabase Db { get; }
        public SqliteConnection Connection { get; }
        public List<string> ReceiptReads { get; } = new();
        private readonly SQLitePCL.strdelegate_trace _trace;
        public Storage(int count = 0)
        {
            Directory.CreateDirectory(_root);
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(_root, "test.db"));
            Assert.True(Db.IsAvailable);
            Connection = (SqliteConnection)typeof(SqliteFaceDatabase).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Db)!;
            if (count > 0) Seed(count);
            _trace = (_, sql) =>
            {
                if (sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                    sql.Contains("FROM RecognitionObservations", StringComparison.OrdinalIgnoreCase)) ReceiptReads.Add(sql);
            };
            SQLitePCL.raw.sqlite3_trace(Connection.Handle, _trace, null);
        }
        private void Seed(int count)
        {
            // Bulk disposable fixture setup, excluded from all timings. No runtime data is read.
            using var tx = Connection.BeginTransaction();
            using var log = Connection.CreateCommand(); log.Transaction = tx;
            log.CommandText = "INSERT INTO AccessLogs(Id,TimestampUtc,CameraId,Similarity,IsMatch,Direction,Decision,Category) VALUES(@id,@time,'P91 Face',0.95,1,'Entry','Grant','Normal');";
            var id = log.Parameters.AddWithValue("@id", 0);
            log.Parameters.AddWithValue("@time", DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local).ToUniversalTime().ToString("O"));
            using var receipt = Connection.CreateCommand(); receipt.Transaction = tx;
            receipt.CommandText = "INSERT INTO RecognitionObservations(EventId,AccessLogId,AccessEligible) VALUES(@key,@id,@eligible);";
            var key = receipt.Parameters.AddWithValue("@key", ""); var rid = receipt.Parameters.AddWithValue("@id", 0); var eligible = receipt.Parameters.AddWithValue("@eligible", 0);
            for (int i = 1; i <= count; i++)
            {
                id.Value = i; log.ExecuteNonQuery();
                if (i % 3 == 0) continue; // genuine legacy row: no receipt
                key.Value = Guid.NewGuid().ToString(); rid.Value = i; eligible.Value = i % 3 == 1 ? 0 : 1; receipt.ExecuteNonQuery();
            }
            tx.Commit();
        }
        public void Dispose()
        {
            SQLitePCL.raw.sqlite3_trace(Connection.Handle, (SQLitePCL.strdelegate_trace)null!, null);
            Db.Dispose(); SqliteConnection.ClearPool(Connection); Directory.Delete(_root, true);
        }
    }

    [Theory]
    [InlineData("Analytics", 10000)]
    [InlineData("CameraMatches", 2311)]
    public async Task P91_ProductionWorkloadUsesBoundedReceiptStatements(string workload, int count)
    {
        using var s = new Storage(count);
        async Task Query()
        {
            if (workload == "Analytics")
            {
                var result = await new GetAnalyticsQueryHandler(s.Db).Handle(new(14), default);
                Assert.Equal(count, result.TotalEvents); Assert.Equal((count + 2) / 3, result.RevokedHistoricalObservations);
                Assert.Equal(count - (count + 2) / 3, result.Grants);
            }
            else
            {
                var result = await new GetCameraMatchesQueryHandler(s.Db).Handle(new(100), default);
                Assert.Equal(count, result.Stats.DetectionsToday); Assert.Equal(100, result.Events.Count);
                Assert.Equal(count - (count + 2) / 3, result.Stats.VerifiedToday);
                Assert.All(result.Events, row => Assert.Equal(row.Id % 3 == 1, row.AccessAuthorityRevoked));
            }
        }
        await Query(); await Query(); // identical warmups before/after
        var milliseconds = new List<double>(); var counts = new List<int>();
        for (int i = 0; i < 9; i++)
        {
            s.ReceiptReads.Clear(); var timer = Stopwatch.StartNew(); await Query(); timer.Stop();
            milliseconds.Add(timer.Elapsed.TotalMilliseconds); counts.Add(s.ReceiptReads.Count);
        }
        output.WriteLine(JsonSerializer.Serialize(new { workload, count, warmups = 2, milliseconds, receiptStatements = counts }));
        Assert.All(counts, n => Assert.Equal((count + 499) / 500, n));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(499)] [InlineData(500)] [InlineData(501)] [InlineData(1001)]
    public async Task P91_QueryGrowthFollowsBatchesAndPreservesMixedStates(int count)
    {
        using var s = new Storage(count);
        var rows = await new GetRecentAccessLogsQueryHandler(s.Db).Handle(new(count), default);
        Assert.Equal(count, rows.Count);
        Assert.All(rows, r => { Assert.Equal(r.Id % 3 == 1, r.AccessAuthorityRevoked); Assert.Equal("Grant", r.Decision); });
        Assert.Equal((count + 499) / 500, s.ReceiptReads.Count);
    }

    [Theory]
    [InlineData("Recent")] [InlineData("Dashboard")] [InlineData("Reports")] [InlineData("Analytics")] [InlineData("CameraMatches")]
    public async Task P91_MissingReceiptTableFailsProjectionInsteadOfInventingGrant(string query)
    {
        using var s = new Storage(2);
        using var cmd = s.Connection.CreateCommand(); cmd.CommandText = "ALTER TABLE RecognitionObservations RENAME TO UnavailableReceipts;"; cmd.ExecuteNonQuery();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            switch (query)
            {
                case "Recent": await new GetRecentAccessLogsQueryHandler(s.Db).Handle(new(), default); break;
                case "Dashboard": await new GetDashboardStatsQueryHandler(s.Db).Handle(new(), default); break;
                case "Reports": await new GetReportEventsQueryHandler(s.Db).Handle(new(DateTime.Today, DateTime.Today, null, null, null), default); break;
                case "Analytics": await new GetAnalyticsQueryHandler(s.Db).Handle(new(), default); break;
                default: await new GetCameraMatchesQueryHandler(s.Db).Handle(new(), default); break;
            }
        });
        Assert.All(s.Db.GetRecentAccessLogs(10), r => Assert.Equal("Grant", r.Decision));
    }

    [Fact]
    public async Task P91_PaginationScopeAndFormalAccessDoNotFetchUnneededReceipts()
    {
        using var s = new Storage(1001);
        var page = await new GetRecentAccessLogsQueryHandler(s.Db).Handle(new(3), default);
        Assert.Equal(new[] { 1001, 1000, 999 }, page.Select(r => r.Id));
        Assert.Single(s.ReceiptReads);
        s.ReceiptReads.Clear();
        Assert.Empty(await new GetRecentAccessLogsQueryHandler(s.Db).Handle(new(50, UserScope.Empty), default));
        Assert.Empty(s.ReceiptReads);
        s.Db.SaveAccessLog(new AccessLog { CameraId = "RFID", TimestampUtc = DateTime.UtcNow, Decision = "Grant", IsMatch = true, EventClassification = EventClassification.Access });
        var formal = Assert.Single(await new GetRecentAccessLogsQueryHandler(s.Db).Handle(new(1), default));
        Assert.False(formal.AccessAuthorityRevoked); Assert.Equal("Grant", formal.DecisionDisplay); Assert.Empty(s.ReceiptReads);
    }

    [Fact]
    public async Task P91_RefreshSeesRevocationWithoutLongLivedAuthorityCache()
    {
        using var s = new Storage(); var key = Guid.NewGuid();
        s.Db.SaveRecognitionObservation(key, new AccessLog { TimestampUtc = DateTime.UtcNow, CameraId = "P91 Face", Decision = "Grant", IsMatch = true }, null, true);
        var query = new GetRecentAccessLogsQueryHandler(s.Db);
        Assert.False(Assert.Single(await query.Handle(new(), default)).AccessAuthorityRevoked);
        s.Db.RevokeRecognitionObservationAuthority(key);
        var row = Assert.Single(await query.Handle(new(), default));
        Assert.True(row.AccessAuthorityRevoked); Assert.Equal("Grant", row.Decision);
        Assert.Contains(AccessAuthorityProjection.RevokedLabel, row.DecisionDisplay);
    }
    [Fact]
    public async Task P91_PartialReceiptReadFailureDoesNotReturnPartialAuthority()
    {
        using var s = new Storage(502);
        s.Connection.CreateFunction<int, int>("P91Fail", _ => throw new InvalidOperationException("isolated receipt failure"));
        using var cmd = s.Connection.CreateCommand();
        cmd.CommandText = "ALTER TABLE RecognitionObservations RENAME TO SavedReceipts; CREATE VIEW RecognitionObservations AS SELECT EventId,AccessLogId,CASE WHEN AccessLogId<3 THEN P91Fail(AccessLogId) ELSE AccessEligible END AS AccessEligible FROM SavedReceipts;";
        cmd.ExecuteNonQuery();
        await Assert.ThrowsAnyAsync<Exception>(() => new GetAnalyticsQueryHandler(s.Db).Handle(new(), default));
        Assert.Equal(2, s.ReceiptReads.Count); // descending IDs: the failure is in the second batch
        cmd.CommandText = "DROP VIEW RecognitionObservations; ALTER TABLE SavedReceipts RENAME TO RecognitionObservations;"; cmd.ExecuteNonQuery();
        var recovered = await new GetAnalyticsQueryHandler(s.Db).Handle(new(), default);
        Assert.Equal(502, recovered.TotalEvents); Assert.Equal(168, recovered.RevokedHistoricalObservations);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void P91_ProvidersDistinguishMissingFreshAndRevokedReceiptsAndDeduplicate(bool sqlite)
    {
        using var storage = sqlite ? new Storage() : null;
        IFaceDatabase db = storage is null ? new MockFaceDatabase() : storage.Db;
        var freshKey = Guid.NewGuid(); var historicalKey = Guid.NewGuid();
        AccessLog Row() => new() { TimestampUtc = DateTime.UtcNow, CameraId = "P91 Face", Decision = "Grant", IsMatch = true };
        int fresh = db.SaveRecognitionObservation(freshKey, Row(), null, true).AccessLogId;
        int historical = db.SaveRecognitionObservation(historicalKey, Row(), null, true).AccessLogId;
        int legacy = db.SaveAccessLog(Row()); db.RevokeRecognitionObservationAuthority(historicalKey);
        storage?.ReceiptReads.Clear(); // exclude receipt checks performed by fixture writes
        var receipts = db.GetRecognitionObservationRevocations(new[] { fresh, historical, legacy, fresh, historical, int.MaxValue }.Concat(Enumerable.Repeat(fresh, 600)).ToArray());
        Assert.Equal(2, receipts.Count); Assert.False(receipts[fresh]); Assert.True(receipts[historical]);
        Assert.False(receipts.ContainsKey(legacy)); Assert.False(receipts.ContainsKey(int.MaxValue));
        if (storage is not null) Assert.Single(storage.ReceiptReads);
        db.RevokeRecognitionObservationAuthority(freshKey);
        Assert.True(db.GetRecognitionObservationRevocations(new[] { fresh })[fresh]);
        Assert.Empty(db.GetRecognitionObservationRevocations(Array.Empty<int>()));
    }

    [Theory]
    [InlineData("Dashboard")] [InlineData("Reports")]
    public async Task P91_OtherBulkProjectionsUseBoundedQueries(string query)
    {
        using var s = new Storage(501);
        if (query == "Dashboard")
        {
            var result = await new GetDashboardStatsQueryHandler(s.Db).Handle(new(), default);
            Assert.Equal(501, result.EventsToday); Assert.Equal(334, result.GrantedToday);
        }
        else
        {
            var rows = await new GetReportEventsQueryHandler(s.Db).Handle(new(DateTime.Today, DateTime.Today, null, null, "Person"), default);
            Assert.Equal(501, rows.Count); Assert.Equal(167, rows.Count(r => r.AccessAuthorityRevoked));
            Assert.All(rows, r => Assert.Equal("Grant", r.Decision));
        }
        Assert.Equal(2, s.ReceiptReads.Count);
    }

    [Fact]
    public async Task P91_CameraRecentPageOutsideTodayIsIncludedAndUnionIsDeduplicated()
    {
        using var s = new Storage(500);
        var overlapping = await new GetCameraMatchesQueryHandler(s.Db).Handle(new(100), default);
        Assert.Equal(100, overlapping.Events.Count); Assert.Single(s.ReceiptReads);
        var key = Guid.NewGuid();
        int yesterday = s.Db.SaveRecognitionObservation(key, new AccessLog { CameraId = "P91 Face", TimestampUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(-1), DateTimeKind.Local).ToUniversalTime(), Decision = "Grant", IsMatch = true }, null, false).AccessLogId;
        s.ReceiptReads.Clear(); // count projection reads, not fixture write idempotency checks
        var result = await new GetCameraMatchesQueryHandler(s.Db).Handle(new(3), default);
        Assert.Equal(500, result.Stats.DetectionsToday);
        Assert.Equal(yesterday, result.Events[0].Id); Assert.True(result.Events[0].AccessAuthorityRevoked);
        Assert.Equal(2, s.ReceiptReads.Count); // 501 distinct IDs, including yesterday, no scalar fallback
        foreach (string sql in s.ReceiptReads)
        {
            string values = sql[(sql.IndexOf(" IN (", StringComparison.Ordinal) + 5)..].TrimEnd(';', ')');
            Assert.InRange(values.Split(',').Length, 1, 500);
        }
    }
}
