using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Fact]
    public async Task P42_SameDisplayNameCamerasRemainIndependentAndEpochCannotBypassLimit()
    {
        using var f = new Fixture(); SetSnapshotImage(f); f.Register(1, 2);
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "same-name.db"));
        SeedGroupingCamera(db, Camera); AttachGroupingDatabase(f, db);
        await f.Process(1, T0, detector: SnapshotFaces(2));
        await f.Process(1, T0, detector: SnapshotFaces(2), cameraId: 2);
        await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(2));
        await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(2), cameraId: 2);
        var groups = GroupingAlerts(db).Select(a => db.GetObservationAlertGroup(a.Id)!).ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(2, groups.Select(g => g.CameraKey).Distinct().Count());
        Assert.All(groups, g => Assert.Equal(2, g.ObservationCount));
        Assert.Equal(4, db.GetRecentAccessLogs(100).Count(l => l.CameraId == Camera));
        Assert.Equal(2, db.GetRecentNotifications(100).Count(n => n.RuleKey == "RestrictedAreaViolation"));
        f.Register(2); f.Register(2, 2);
        await f.Process(1, T0.AddSeconds(1), epoch: 2, detector: SnapshotFaces(2));
        await f.Process(1, T0.AddSeconds(1), epoch: 2, detector: SnapshotFaces(2), cameraId: 2);
        await f.Process(2, T0.AddSeconds(1.3), epoch: 2, detector: SnapshotFaces(2));
        await f.Process(2, T0.AddSeconds(1.3), epoch: 2, detector: SnapshotFaces(2), cameraId: 2);
        Assert.Equal(2, GroupingAlerts(db).Length);
        Assert.All(GroupingAlerts(db), a => Assert.Equal(4, db.GetObservationAlertGroup(a.Id)!.ObservationCount));
        Assert.Equal(8, db.GetRecentAccessLogs(100).Count(l => l.CameraId == Camera));
        Assert.Equal(8, db.GetRecentAccessLogs(100).Where(l => l.CameraId == Camera).Select(l => l.SnapshotFile).Distinct().Count());
    }

    [Fact]
    public async Task P42_FailureQualityCancellationAndStaleResultsCannotGrowAnObservationGroup()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "admission.db"));
        SeedGroupingCamera(db, Camera); var mediator = AttachGroupingDatabase(f, db);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
        Assert.Single(mediator.Commands);
        f.Embedder.Mode = "null"; await f.Process(3, T0.AddSeconds(.4));
        f.Embedder.Mode = "healthy";
        await f.Process(4, T0.AddSeconds(.5), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(2, T0.AddSeconds(.6)); // stale
        using var stop = new CancellationTokenSource(); stop.Cancel();
        await f.Process(5, T0.AddSeconds(.7), token: stop.Token);
        Assert.Single(mediator.Commands);
        Assert.Equal(1, db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!.ObservationCount);
        await f.Process(6, T0.AddSeconds(.8)); await f.Process(7, T0.AddSeconds(.9));
        Assert.Single(mediator.Commands); // failed/poor/cancelled frames donate no dwell
        await f.Process(8, T0.AddSeconds(1.1));
        Assert.Equal(2, mediator.Commands.Count);
        Assert.Equal(2, db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!.ObservationCount);
        Assert.Single(db.GetRecentNotifications(100), n => n.RuleKey == "RestrictedAreaViolation");
        Assert.Contains(db.GetRecentAlerts(100), a => a.AlertSource == "Recognition health");
    }

    [Fact]
    public async Task P42_GroupAndSystemNotificationCommitTogetherWithoutErasingObservationOnFailure()
    {
        using var f = new Fixture(); var path = Path.Combine(f.Root, "transaction.db");
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
        SeedGroupingCamera(db, Camera);
        using var connection = new SqliteConnection($"Data Source={path}"); connection.Open();
        using var inject = connection.CreateCommand();
        inject.CommandText = "CREATE TRIGGER P42FailNotification BEFORE INSERT ON NotificationLog BEGIN SELECT RAISE(ABORT,'isolated test failure'); END;";
        inject.ExecuteNonQuery();
        var clock = new GroupingClock(T0);
        await GroupingHandler(db, clock).Handle(GroupingUnknown(), default);
        Assert.Equal("Pending", Assert.Single(db.GetObservationAlertWork()).State);
        var row = Assert.Single(db.GetRecentAccessLogs(100), l => l.CameraId == Camera);
        Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.NotEqual("Grant", row.Decision);
        Assert.Empty(GroupingAlerts(db));
        Assert.Empty(db.GetRecentNotifications(100));
        inject.CommandText = "DROP TRIGGER P42FailNotification;"; inject.ExecuteNonQuery();
        // P4.3 retains the original rollback assertions and repairs from the
        // atomically persisted intent instead of manual alert reconstruction.
        clock.Set(T0.AddSeconds(5));
        Assert.Equal(1, await RecoveryService(db, clock).ProcessPendingAsync(default));
        var repaired = Assert.Single(GroupingAlerts(db));
        Assert.Single(db.GetAlertObservations(repaired.Id));
        Assert.Equal("Completed", Assert.Single(db.GetObservationAlertWork()).State);
        Assert.Single(db.GetRecentNotifications(100));
    }

    [Fact]
    public void P42_LegacySeedGroupingKeyNeverPersistsStreamCredentials()
    {
        Assert.Equal("name:legacy camera", ObservationAlertPolicy.CameraKey("legacy camera", "seed:legacy|rtsp://test-secret@invalid"));
        Assert.Equal("camera:7", ObservationAlertPolicy.CameraKey("old name", "camera:7"));
        Assert.Equal(ObservationAlertPolicy.CameraKey("old name", "camera:7"), ObservationAlertPolicy.CameraKey("renamed", "camera:7"));
    }
}
