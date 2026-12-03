using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static SqliteFaceDatabase RecoveryDatabase(string path) => new(NullLogger<SqliteFaceDatabase>.Instance, path);
    private static ObservationAlertRecoveryService RecoveryService(IFaceDatabase db, TimeProvider clock) =>
        new(db, NullLogger<ObservationAlertRecoveryService>.Instance, clock);
    private static IFaceDatabase StoppingAdmission(IFaceDatabase db, bool after = false)
    {
        var proxy = DispatchProxy.Create<IFaceDatabase, AdmissionStopDatabase>();
        var fault = (AdmissionStopDatabase)(object)proxy; fault.Inner = db; fault.StopAfter = after;
        return proxy;
    }
    private static void RecoverySql(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    private static string RecoveryOutboxError(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT Error FROM OutboxMessages;";
        return (string)command.ExecuteScalar()!;
    }
    private static void FailAdmission(string path) => RecoverySql(path,
        "CREATE TRIGGER P43FailNotification BEFORE INSERT ON NotificationLog BEGIN SELECT RAISE(ABORT,'isolated failure'); END;");

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task P43_RecoveryRetainsEachWorkerCropReviewAndEventWithoutRepeatingRecognition(int faces)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        string path = Path.Combine(f.Root, "evidence-recovery.db"); var clock = new GroupingClock(T0);
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera); FailAdmission(path);
            AttachGroupingDatabase(f, db, clock);
            await f.Process(1, T0, detector: SnapshotFaces(faces));
            await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(faces));
            Assert.Equal(faces, db.GetObservationAlertWork().Count);
            Assert.All(db.GetObservationAlertWork(), w => {
                Assert.Equal("Pending", w.State); Assert.Equal(1, w.Attempts); Assert.Equal(T0.AddSeconds(5), w.NextAttemptUtc);
            });
            clock.Set(T0.AddSeconds(4.999));
            Assert.Equal(0, await RecoveryService(db, clock).ProcessPendingAsync(default));
            Assert.Empty(GroupingAlerts(db));
        }
        RecoverySql(path, "DROP TRIGGER P43FailNotification;");
        clock.Set(T0.AddSeconds(5));
        using var reopened = RecoveryDatabase(path);
        Assert.Equal(faces, await RecoveryService(reopened, clock).ProcessPendingAsync(default));
        var group = reopened.GetObservationAlertGroup(Assert.Single(GroupingAlerts(reopened)).Id)!;
        Assert.Equal(T0.AddSeconds(5), group.OpenedUtc); Assert.Equal(faces, group.ObservationCount);
        var members = reopened.GetAlertObservations(group.AlertId);
        var rows = reopened.GetRecentAccessLogs(100).OrderBy(r => r.Id).ToArray();
        Assert.Equal(faces, rows.Length); Assert.Equal(faces, members.Count);
        for (int i = 0; i < faces; i++)
        {
            var row = rows[i]; var member = members[i];
            Assert.Equal(row.Id, member.AccessLogId); Assert.Equal(row.SnapshotFile, member.SnapshotFile);
            Assert.Equal(row.SnapshotFile, reopened.GetUnknownPersonById(row.UnknownPersonId!.Value)!.BestSnapshotFile);
            Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.NotEqual("Grant", row.Decision);
            Assert.Equal(EventClassification.Observation, row.EventClassification); Assert.Equal(VerificationLevel.Unverified, row.VerificationLevel);
            var served = await RetrieveSnapshot(SnapshotDirectory(f), member.SnapshotFile!);
            Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, i, "Recovered group crop association");
            Assert.Null(reopened.GetAccessCorrelation(row.Id));
        }
        Assert.All(reopened.GetObservationAlertWork(), w => { Assert.Equal("Completed", w.State); Assert.Equal(2, w.Attempts); });
        var sink = new GroupingNotificationSink(); await sink.Poll(reopened); await sink.Poll(reopened);
        Assert.Single(sink.Delivered);
        Assert.Empty(reopened.GetUnprocessedOutboxMessages());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P43_RestartBeforeOrAfterAdmissionCommitIsIdempotent(bool after)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "restart-recovery.db"); var clock = new GroupingClock(T0);
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                GroupingHandler(StoppingAdmission(db, after), clock).Handle(GroupingUnknown() with { CameraRuntimeKey = "camera:17" }, default));
            Assert.Equal(after ? "Completed" : "Pending", Assert.Single(db.GetObservationAlertWork()).State);
            // Change mutable configuration after the observation/intent commit.
            foreach (var camera in db.GetCameras()) db.DeleteCamera(camera.Id);
            foreach (var area in db.GetRestrictedAreas()) { area.Name = "Changed after observation"; area.Enabled = false; db.SaveRestrictedArea(area); }
        }
        for (int restart = 0; restart < 3; restart++)
        {
            clock.Set(T0.AddSeconds(60 + restart * 60));
            using var reopened = RecoveryDatabase(path);
            await RecoveryService(reopened, clock).ProcessPendingAsync(default);
            var work = Assert.Single(reopened.GetObservationAlertWork());
            var duplicate = reopened.TryProcessObservationAlertWork(work.Id, clock);
            Assert.False(duplicate.Attempted); Assert.Equal("Completed", duplicate.State);
            Assert.Equal(1, work.Attempts); Assert.NotNull(work.CompletedUtc);
            var alert = Assert.Single(GroupingAlerts(reopened));
            Assert.Contains("P42 isolated area", alert.Message); Assert.DoesNotContain("Changed after", alert.Message);
            var group = reopened.GetObservationAlertGroup(alert.Id)!;
            Assert.Equal("camera:17", group.CameraKey); Assert.Equal(Camera, group.CameraId);
            Assert.Equal(after ? T0 : T0.AddSeconds(60), group.OpenedUtc);
            Assert.Equal(T0, group.FirstObservedUtc); Assert.Equal(1, group.ObservationCount);
            Assert.Single(reopened.GetAlertObservations(alert.Id)); Assert.Single(reopened.GetRecentNotifications(100));
            Assert.Single(reopened.GetRecentAccessLogs(100)); Assert.Empty(reopened.GetUnprocessedOutboxMessages());
        }
    }

    [Theory]
    [InlineData("ObservationAlertWork", "State='Completed'")]
    [InlineData("OutboxMessages", "ProcessedUtc IS NOT NULL")]
    public async Task P43_CompletionAcknowledgementFailureRollsBackGroupAndNotification(string table, string condition)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "ack.db"); var clock = new GroupingClock(T0);
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera);
            RecoverySql(path, $"CREATE TRIGGER P43FailAck BEFORE UPDATE ON {table} WHEN NEW.{condition} BEGIN SELECT RAISE(ABORT,'isolated acknowledgement failure'); END;");
            await GroupingHandler(db, clock).Handle(GroupingUnknown(), default);
            Assert.Single(db.GetRecentAccessLogs(100)); Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
            var work = Assert.Single(db.GetObservationAlertWork());
            Assert.Equal("Pending", work.State); Assert.Equal(1, work.Attempts); Assert.Null(work.AlertId);
        }
        RecoverySql(path, "DROP TRIGGER P43FailAck;"); clock.Set(T0.AddSeconds(5));
        using var reopened = RecoveryDatabase(path);
        Assert.Equal(1, await RecoveryService(reopened, clock).ProcessPendingAsync(default));
        var alert = Assert.Single(GroupingAlerts(reopened));
        Assert.Equal(1, reopened.GetObservationAlertGroup(alert.Id)!.ObservationCount);
        Assert.Single(reopened.GetAlertObservations(alert.Id)); Assert.Single(reopened.GetRecentNotifications(100));
        Assert.Equal("Completed", Assert.Single(reopened.GetObservationAlertWork()).State);
    }

    [Fact]
    public async Task P43_SeparateDatabaseInstancesRecoverSameWorkOnceAndKeepBatchBound()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "concurrent-recovery.db"); var clock = new GroupingClock(T0);
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera); var handler = GroupingHandler(StoppingAdmission(db), clock);
            for (int i = 0; i < 32; i++) await Assert.ThrowsAsync<OperationCanceledException>(() => handler.Handle(GroupingUnknown(), default));
            Assert.Equal(25, db.GetDueObservationAlertWork(T0).Count);
            Assert.Equal(32, db.GetObservationAlertWork().Count);
        }
        var instances = Enumerable.Range(0, 4).Select(_ => RecoveryDatabase(path)).ToArray();
        try
        {
            var ids = instances[0].GetObservationAlertWork().Select(w => w.Id).ToArray();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = instances.Select(async db => {
                await start.Task;
                return await Task.Run(() => ids.Count(id => db.TryProcessObservationAlertWork(id, clock).Attempted));
            }).ToArray();
            start.SetResult();
            Assert.Equal(32, (await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30))).Sum());
            var db = instances[0]; var alert = Assert.Single(GroupingAlerts(db));
            Assert.Equal(32, db.GetObservationAlertGroup(alert.Id)!.ObservationCount);
            Assert.Equal(32, db.GetAlertObservations(alert.Id).Select(o => o.AccessLogId).Distinct().Count());
            Assert.Single(db.GetRecentNotifications(100)); Assert.Equal(32, db.GetRecentAccessLogs(100).Count());
            Assert.All(db.GetObservationAlertWork(), w => { Assert.Equal("Completed", w.State); Assert.Equal(1, w.Attempts); });
        }
        finally { foreach (var db in instances) db.Dispose(); }
    }

    [Fact]
    public async Task P43_PersistentFailureHasDurableBackoffAndInspectableExhaustion()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "backoff.db"); var clock = new GroupingClock(T0);
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera); FailAdmission(path);
            await GroupingHandler(db, clock).Handle(GroupingUnknown(), default);
        }
        int[] delays = [5, 10, 20, 40, 80, 160, 300]; var now = T0;
        for (int attempt = 1; attempt <= 8; attempt++)
        {
            using var db = RecoveryDatabase(path); var work = Assert.Single(db.GetObservationAlertWork());
            Assert.Equal(attempt, work.Attempts); Assert.Single(db.GetRecentAccessLogs(100));
            Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
            if (attempt == 8)
            {
                Assert.Equal("Failed", work.State); Assert.Equal("RetryExhausted", work.FailureCode); Assert.Null(work.NextAttemptUtc);
                clock.Set(now.AddDays(1)); Assert.Equal(0, await RecoveryService(db, clock).ProcessPendingAsync(default));
                Assert.Single(db.GetUnprocessedOutboxMessages());
                Assert.Equal("RetryExhausted", RecoveryOutboxError(path));
                break;
            }
            Assert.Equal("Pending", work.State); Assert.Equal(now.AddSeconds(delays[attempt - 1]), work.NextAttemptUtc);
            clock.Set(work.NextAttemptUtc!.Value.AddTicks(-1));
            Assert.Equal(0, await RecoveryService(db, clock).ProcessPendingAsync(default));
            now = work.NextAttemptUtc.Value; clock.Set(now);
            Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        }
    }

    [Theory]
    [InlineData("OutboxMessages")]
    [InlineData("ObservationAlertWork")]
    public async Task P43_ObservationAndIntentAreAtomicOnInitialStorageFailure(string table)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "atomic.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        RecoverySql(path, $"CREATE TRIGGER P43FailIntent BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'isolated intent failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => GroupingHandler(db, new GroupingClock(T0)).Handle(GroupingUnknown(), default));
        Assert.Empty(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetObservationAlertWork());
        Assert.Empty(db.GetUnprocessedOutboxMessages()); Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
    }

    [Fact]
    public async Task P43_CancellationAndUnavailableStorageLeaveIntentRecoverable()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "cancel.db"); var clock = new GroupingClock(T0);
        Guid workId;
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera);
            await Assert.ThrowsAsync<OperationCanceledException>(() => GroupingHandler(StoppingAdmission(db), clock).Handle(GroupingUnknown(), default));
            workId = Assert.Single(db.GetObservationAlertWork()).Id;
            using var stop = new CancellationTokenSource(); stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => db.TryProcessObservationAlertWork(workId, clock, stop.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RecoveryService(db, clock).ProcessPendingAsync(stop.Token));
            Assert.Equal(0, Assert.Single(db.GetObservationAlertWork()).Attempts); Assert.Empty(GroupingAlerts(db));
            db.Dispose();
            await Assert.ThrowsAnyAsync<Exception>(() => RecoveryService(db, clock).ProcessPendingAsync(default));
        }
        using var reopened = RecoveryDatabase(path);
        Assert.Equal("Completed", reopened.TryProcessObservationAlertWork(workId, clock).State);
        Assert.Single(GroupingAlerts(reopened)); Assert.Single(reopened.GetRecentNotifications(100));
    }
}
