using System.Reflection;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P44_HistoricalRetryDoesNotDonateFreshKnownConfirmationOrUnknownDwell(bool known)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "fresh-after-retry.db")); SeedGroupingCamera(db, Camera);
        int personId = db.SavePerson(new Person { Name = "Fresh A", Status = "Active" });
        if (known) f.Gallery.Result = new(personId, "Fresh A", .9, true, "Normal");
        var (effective, fault) = ObservationFault(db, "Before");
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
        Assert.Empty(db.GetRecentAccessLogs(100));
        for (int i = 3; i <= 16; i++) await f.Process(i, T0.AddSeconds(i * .3), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        fault.Mode = ""; clock.Set(T0.AddSeconds(5));
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        var historical = Assert.Single(db.GetRecentAccessLogs(100)); Assert.True(db.IsRecognitionObservationHistorical(historical.Id));
        await f.Process(20, T0.AddSeconds(5.1)); Assert.Single(db.GetRecentAccessLogs(100));
        await f.Process(21, T0.AddSeconds(5.2));
        if (!known)
        {
            Assert.Single(db.GetRecentAccessLogs(100));
            await f.Process(22, T0.AddSeconds(5.4));
        }
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count());
        // Acknowledged fresh evidence keeps the original cooldown/repeat policy.
        for (int i = 23; i < 28; i++) await f.Process(i, T0.AddSeconds(5.5 + (i - 23) * .1));
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count());
    }

    [Fact]
    public async Task P44_RetryAndReceiptAcknowledgementStayBoundedDuringOutageAndCancellation()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "retry-bounds.db")); SeedGroupingCamera(db, Camera);
        var (effective, fault) = ObservationFault(db, "Before");
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
        var key = Assert.Single(f.Worker.GetPendingRecognitionObservations()).EventId;
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), cancel.Token));
        Assert.Equal(1, fault.Saves);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default))));
        Assert.Equal(2, fault.Saves); // one retry, even across concurrent sweeps
        var status = Assert.Single(f.Worker.GetPendingRecognitionObservations());
        Assert.Equal(key, status.EventId); Assert.Equal(2, status.Attempts); Assert.Equal(T0.AddSeconds(15), status.NextAttemptUtc);
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(14.99), default); Assert.Equal(2, fault.Saves);
        Assert.Empty(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetRecentNotifications(100));
        fault.Mode = ""; clock.Set(T0.AddSeconds(15));
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(15), default);
        Assert.Single(db.GetRecentAccessLogs(100)); Assert.Empty(f.Worker.GetPendingRecognitionObservations());
    }

    [Fact]
    public async Task P44_NormalMaintenanceLoopRetriesWithoutANewFaceOrFrame()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "maintenance.db")); SeedGroupingCamera(db, Camera);
        var (effective, fault) = ObservationFault(db, "Before");
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
        Assert.Equal(1, f.Worker.PendingRecognitionObservationCount); fault.Mode = ""; clock.Set(T0.AddSeconds(5));
        using var stop = new CancellationTokenSource();
        // Invoke only the normal worker's retry loop; no host/camera loop starts.
        var loop = (Task)f.Worker.GetType().GetMethod("RunRecognitionObservationRetriesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(f.Worker, new object[] { stop.Token })!;
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (f.Worker.PendingRecognitionObservationCount != 0 && DateTime.UtcNow < deadline) await Task.Delay(25);
            Assert.Equal(0, f.Worker.PendingRecognitionObservationCount); Assert.Single(db.GetRecentAccessLogs(100));
        }
        finally { stop.Cancel(); await loop.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Equal(2, fault.Saves);
    }

    [Fact]
    public async Task P44_UncommittedMemoryIsBoundedAcrossEpochChurnAndCanDrain()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "capacity.db")); SeedGroupingCamera(db, Camera);
        var (effective, fault) = ObservationFault(db, "Before");
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        for (int epoch = 1; epoch <= 66; epoch++)
        {
            if (epoch > 1) f.Register(epoch);
            await f.Process(1, T0.AddSeconds(epoch * 2), epoch: epoch);
            await f.Process(2, T0.AddSeconds(epoch * 2 + .3), epoch: epoch);
        }
        Assert.Equal(64, f.Worker.PendingRecognitionObservationCount); Assert.Equal(64, fault.Saves);
        Assert.Equal(64, db.GetUnknownPersons().Count()); Assert.Empty(db.GetRecentAccessLogs(100));
        fault.Mode = ""; clock.Set(T0.AddSeconds(5));
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        Assert.Equal(39, f.Worker.PendingRecognitionObservationCount);
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount); Assert.Equal(64, db.GetRecentAccessLogs(100).Count());
        // Capacity refusal consumed no cooldown/flags in the current epoch.
        await f.Process(3, T0.AddSeconds(132.6), epoch: 66);
        Assert.Equal(65, db.GetRecentAccessLogs(100).Count());
    }

    [Fact]
    public void P44_DuplicateDemotionReservesOnlyTheExistingWinnerAndCannotManufactureUnknownDwell()
    {
        using var f = new Fixture(); f.Settings.KnownConfirmFrames = 1;
        var faces = new[] { FaceAt(50, .99f), FaceAt(220, .99f) };
        FaceMatch?[] matches = [new(f.PersonId, "A", .7, true, "Normal"), new(f.PersonId, "A", .95, true, "Normal")];
        var frame = f.Stabilizer.Apply(Camera, T0, faces, matches, [true, true], true, new("camera:1", 1, 1));
        Assert.False(frame.Faces[0].FireKnownEvent); Assert.False(frame.Faces[0].FireUnknownEvent); Assert.Null(frame.Faces[0].Reservation);
        Assert.True(frame.Faces[1].FireKnownEvent); Assert.True(f.Stabilizer.AcknowledgeEvent(frame.Faces[1].Reservation!));
        matches[0] = new(null, "Unknown", .1, false, "Normal");
        var first = f.Stabilizer.Apply(Camera, T0.AddSeconds(.1), faces, matches, [true, true], true, new("camera:1", 1, 2));
        Assert.False(first.Faces[0].FireUnknownEvent); Assert.False(first.Faces[1].FireKnownEvent);
        var dwelled = f.Stabilizer.Apply(Camera, T0.AddSeconds(.4), faces, matches, [true, true], true, new("camera:1", 1, 3));
        Assert.True(dwelled.Faces[0].FireUnknownEvent); Assert.False(dwelled.Faces[1].FireKnownEvent);
    }
}
