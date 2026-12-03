using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Data.Sqlite;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P43_SimulationAndLegacyRowsAreNeverSweptIntoOperationalGroups(bool sqlite)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "provenance.db");
        using var disk = sqlite ? RecoveryDatabase(path) : null;
        IFaceDatabase db = disk ?? (IFaceDatabase)f.Db;
        if (sqlite) SeedGroupingCamera(db, Camera);
        var clock = new GroupingClock(T0); var handler = GroupingHandler(db, clock);
        foreach (var category in new[] { "Unknown", IdentityReview.CoverageIncomplete })
        {
            var simulated = await handler.Handle(GroupingUnknown(category: category) with { IsSimulated = true }, default);
            Assert.True(db.GetAccessLogById(simulated.Id)!.IsSimulated);
            Assert.Throws<ArgumentException>(() => db.SaveObservationAlert(new Alert { AccessLogId = simulated.Id, AlertSource = Camera },
                category == "Unknown" ? ObservationAlertPolicy.Unknown : ObservationAlertPolicy.Review, clock));
        }
        // A legacy operational observation lacks explicit policy intent. Its
        // missing membership is not permission to infer a historical violation.
        db.SaveAccessLog(new AccessLog { TimestampUtc = T0, CameraId = Camera, Category = "Unknown", Decision = "Review" });
        db.SaveOutboxMessage(new OutboxMessage { Type = "LegacyWork", Content = "{}", CreatedUtc = T0 });
        // Even an orphan typed payload is not swept without explicit work metadata.
        db.SaveOutboxMessage(new OutboxMessage { Type = ObservationAlertIntent.WorkType, Content = "{}", CreatedUtc = T0 });
        Assert.Equal(3, db.GetRecentAccessLogs(100, includeSimulated: true).Count(l => l.CameraId == Camera));
        Assert.Equal(0, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Empty(db.GetObservationAlertWork()); Assert.Equal(2, db.GetUnprocessedOutboxMessages().Count());
        Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
    }

    [Theory]
    [InlineData("UPDATE OutboxMessages SET Content='not json';")]
    [InlineData("UPDATE OutboxMessages SET Content=replace(Content,'\"Version\":1','\"Version\":99');")]
    [InlineData("UPDATE AccessLogs SET IsSimulated=1;")]
    public async Task P43_InvalidOrUnsafeIntentStopsWithInspectableFailure(string corrupt)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "invalid-intent.db"); var clock = new GroupingClock(T0);
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        await Assert.ThrowsAsync<OperationCanceledException>(() => GroupingHandler(StoppingAdmission(db), clock).Handle(GroupingUnknown(), default));
        RecoverySql(path, corrupt);
        Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        var work = Assert.Single(db.GetObservationAlertWork());
        Assert.Equal("Failed", work.State); Assert.Equal("InvalidIntent", work.FailureCode); Assert.Null(work.NextAttemptUtc);
        clock.Set(T0.AddDays(1)); Assert.Equal(0, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Equal(1, Assert.Single(db.GetObservationAlertWork()).Attempts);
        Assert.Single(db.GetRecentAccessLogs(100, includeSimulated: true)); Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
        Assert.Single(db.GetUnprocessedOutboxMessages());
        Assert.Equal("InvalidIntent", RecoveryOutboxError(path));
    }

    private sealed class CancelDuringAdmissionClock(CancellationTokenSource stop) : TimeProvider
    {
        private int _reads;
        public override DateTimeOffset GetUtcNow()
        {
            // First read is retry admission; second is the existing group
            // transaction after its lock. Rollback must undo its SQL writes.
            if (++_reads == 2) stop.Cancel();
            return new DateTimeOffset(T0);
        }
    }

    [Fact]
    public async Task P43_CancellationDuringGroupTransactionRollsBackAdmissionAndAttempt()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "mid-cancel.db"); var clock = new GroupingClock(T0);
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        await Assert.ThrowsAsync<OperationCanceledException>(() => GroupingHandler(StoppingAdmission(db), clock).Handle(GroupingUnknown(), default));
        var work = Assert.Single(db.GetObservationAlertWork()); using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => db.TryProcessObservationAlertWork(work.Id, new CancelDuringAdmissionClock(stop), stop.Token));
        Assert.Empty(GroupingAlerts(db)); Assert.Empty(db.GetRecentNotifications(100));
        work = Assert.Single(db.GetObservationAlertWork()); Assert.Equal("Pending", work.State); Assert.Equal(0, work.Attempts);
        Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Equal(1, db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!.ObservationCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P43_RecoveryPreservesCategoriesAuthorityAndKnownFormalBehavior(bool sqlite)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "authority.db"); var clock = new GroupingClock(DateTime.UtcNow);
        using var disk = sqlite ? RecoveryDatabase(path) : null;
        IFaceDatabase db = disk ?? (IFaceDatabase)f.Db;
        int personId = f.PersonId;
        if (sqlite) { SeedGroupingCamera(db, Camera); personId = db.SavePerson(new Person { Name = "Isolated", Status = "Active" }); }
        var handler = GroupingHandler(db, clock);
        var card = await handler.Handle(new(personId, null, "P43-reader", 1, true, "Entry", true, 1,
            PersonCategory.Normal, null, EventClassification: EventClassification.Access,
            FaceVerificationRequired: true, CredentialReference: "P43-card", CorrelationReplayKey: "P43-card-replay"), default);
        Assert.Empty(db.GetObservationAlertWork());
        var known = await handler.Handle(GroupingUnknown() with { PersonId = personId, IsMatch = true, Category = PersonCategory.Normal,
            VerificationLevel = VerificationLevel.Verified }, default);
        Assert.Empty(db.GetObservationAlertWork()); Assert.Empty(GroupingAlerts(db));
        Assert.Single(db.GetRecentAlerts(100), a => a.AccessLogId == known.Id);
        var stopped = GroupingHandler(StoppingAdmission(db), clock);
        await Assert.ThrowsAsync<OperationCanceledException>(() => stopped.Handle(GroupingUnknown(), default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => stopped.Handle(GroupingUnknown(category: IdentityReview.CoverageIncomplete) with {
            PersonId = personId, IsMatch = true, EventClassification = EventClassification.Access, VerificationLevel = VerificationLevel.Verified }, default));
        var before = db.GetRecentAccessLogs(100).ToDictionary(r => r.Id, r => (r.PersonId, r.Decision, r.VerificationLevel, r.RelatedEventId));
        Assert.Equal(2, await RecoveryService(db, clock).ProcessPendingAsync(default));
        var groups = GroupingAlerts(db).Select(a => db.GetObservationAlertGroup(a.Id)!).ToArray();
        Assert.Equal(2, groups.Length); Assert.Single(groups, g => g.Category == ObservationAlertPolicy.Unknown);
        var review = Assert.Single(groups, g => g.Category == ObservationAlertPolicy.Review);
        Assert.Contains("Identity unverified", db.GetAlertById(review.AlertId)!.Message);
        Assert.All(groups, g => Assert.Equal(1, g.ObservationCount));
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        Assert.NotEqual("Grant", db.GetAccessLogById(card.Id)!.Decision);
        foreach (var row in db.GetRecentAccessLogs(100)) Assert.Equal(before[row.Id], (row.PersonId, row.Decision, row.VerificationLevel, row.RelatedEventId));
        Assert.All(db.GetObservationAlertWork(), w => {
            var row = db.GetAccessLogById(w.AccessLogId)!;
            Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.NotEqual("Grant", row.Decision);
            Assert.Equal(VerificationLevel.Unverified, row.VerificationLevel); Assert.Null(db.GetAccessCorrelation(row.Id));
        });
    }

    [Fact]
    public async Task P43_RecoveredWorkUsesAdmissionWindowAndPreservesAcknowledgement()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "window-recovery.db"); var clock = new GroupingClock(T0);
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); var handler = GroupingHandler(db, clock);
        await handler.Handle(GroupingUnknown(), default);
        var first = Assert.Single(GroupingAlerts(db)); Assert.True(db.AcknowledgeAlert(first.Id));
        clock.Set(T0.AddSeconds(1));
        await Assert.ThrowsAsync<OperationCanceledException>(() => GroupingHandler(StoppingAdmission(db), clock).Handle(GroupingUnknown(), default));
        clock.Set(T0.AddSeconds(29.999)); Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.True(db.GetAlertById(first.Id)!.IsAcknowledged); Assert.Equal(2, db.GetObservationAlertGroup(first.Id)!.ObservationCount);
        clock.Set(T0.AddSeconds(2)); // historical observation, admitted at the boundary
        await Assert.ThrowsAsync<OperationCanceledException>(() => GroupingHandler(StoppingAdmission(db), clock).Handle(GroupingUnknown(), default));
        clock.Set(T0.AddSeconds(30)); Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Equal(new[] { 2, 1 }, GroupingAlerts(db).Select(a => db.GetObservationAlertGroup(a.Id)!.ObservationCount));
        Assert.Equal(new[] { T0, T0.AddSeconds(30) }, db.GetRecentNotifications(100).OrderBy(n => n.TimestampUtc).Select(n => n.TimestampUtc.ToUniversalTime()));
    }

    [Fact]
    public async Task P43_RecoverySweepProcessesAtMostTwentyFiveAndLeavesRemainderDurable()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "batch.db"); var clock = new GroupingClock(T0);
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        var stopped = GroupingHandler(StoppingAdmission(db), clock);
        for (int i = 0; i < 27; i++) await Assert.ThrowsAsync<OperationCanceledException>(() => stopped.Handle(GroupingUnknown(), default));
        Assert.Equal(25, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Equal(2, db.GetObservationAlertWork().Count(w => w.State == "Pending"));
        Assert.Equal(2, await RecoveryService(db, clock).ProcessPendingAsync(default));
        Assert.Equal(27, db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!.ObservationCount);
        Assert.Single(db.GetRecentNotifications(100));
    }

    [Fact]
    public async Task P43_InitialObservationFailureRetainsP44ReservationForRetry()
    {
        using var f = new Fixture(); SetSnapshotImage(f, 1); string path = Path.Combine(f.Root, "initial-gap.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); AttachGroupingDatabase(f, db);
        RecoverySql(path, "CREATE TRIGGER P43FailIntent BEFORE INSERT ON OutboxMessages BEGIN SELECT RAISE(ABORT,'isolated initial commit failure'); END;");
        await f.Process(1, T0, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(1));
        Assert.Equal(1, f.Worker.PendingRecognitionObservationCount);
        RecoverySql(path, "DROP TRIGGER P43FailIntent;");
        await f.Process(3, T0.AddSeconds(.6), detector: SnapshotFaces(1));
        Assert.Empty(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetObservationAlertWork());
        Assert.NotEmpty(Directory.GetFiles(SnapshotDirectory(f), "unknown_*.jpg"));
        // P4.4 now owns the pre-commit retry; P4.3 still starts at commit.
        await f.Worker.RetryPendingRecognitionObservationsAsync(DateTime.UtcNow.AddMinutes(1), default);
        var row = Assert.Single(db.GetRecentAccessLogs(100));
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        Assert.Equal(row.SnapshotFile, db.GetUnknownPersonById(row.UnknownPersonId!.Value)!.BestSnapshotFile);
        Assert.Equal("Pending", Assert.Single(db.GetObservationAlertWork()).State);
    }
}
