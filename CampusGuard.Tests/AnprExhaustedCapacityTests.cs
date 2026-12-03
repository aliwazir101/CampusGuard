using System.Collections;
using System.Reflection;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.HostedServices;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static async Task A41Fill(Fixture f, int count = 64, int startEpoch = 1, int camera = 1)
    {
        for (int epoch = startEpoch; epoch < startEpoch + count; epoch++)
        {
            f.Register(epoch, camera);
            await A3Warm(f, 5, epoch: epoch, camera: camera);
        }
    }
    private static async Task A41Exhaust(Fixture f, DateTime? start = null)
    {
        var now = start ?? T0;
        for (int sweep = 0; sweep < 80 && f.Worker.GetPendingPlateObservations().Any(p => !p.Exhausted); sweep++)
        {
            now = now.AddMinutes(10);
            await f.Worker.RetryPendingPlateObservationsAsync(now, default);
        }
        Assert.All(f.Worker.GetPendingPlateObservations(), p => Assert.True(p.Exhausted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA41_ExhaustedCameraCapacityDoesNotBlockFreshVisitAfterRecovery(bool blacklist)
    {
        using var f = new Fixture(); using var db = A3Database(f);
        if (blacklist) A3Watchlist(f, db);
        f.Settings.SavePlateCrops = false; // crop reliability is a separate task
        var fault = A4Attach(f, db, failures: int.MaxValue);
        await A41Fill(f);
        Assert.Equal(64, f.Worker.GetPendingPlateObservations().Count);
        await A41Exhaust(f);
        Assert.Equal(64 * 8, fault.Saves);
        var ids = f.Worker.GetPendingPlateObservations().Select(p => p.ObservationId).Order().ToArray();
        fault.Failures = 0;
        await f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(1), default);
        Assert.Equal(64 * 8, fault.Saves); // no endless retry or auto-resume
        f.Register(65);
        await A3Warm(f, 5, time: 20, epoch: 65);
        var row = Assert.Single(db.GetRecentPlateEvents(100));
        Assert.Equal("Observed", row.Decision); Assert.Equal("PassiveAnpr", row.ObservationSource);
        Assert.Equal(blacklist ? 1 : 0, db.GetRecentAlerts(100).Count());
        Assert.Empty(db.GetRecentAccessLogs(100));
        Assert.Equal(ids, f.Worker.GetPendingPlateObservations().Select(p => p.ObservationId).Order().ToArray());
        Assert.All(f.Worker.GetPendingPlateObservations(), p => Assert.NotNull(p.FailureType));
        Assert.Equal(0, f.Worker.PlateObservationCapacityRefusals);
    }

    private static object A41Work(Fixture f, Guid key, bool exhausted) =>
        ((IDictionary)typeof(CameraWorker).GetField(exhausted ? "_exhaustedPlateObservations" : "_pendingPlateObservations", P9Private)!
            .GetValue(f.Worker)!)[key]!;
    private static bool A41Complete(Fixture f, object work) =>
        (bool)typeof(CameraWorker).GetMethod("CompletePlateObservation", P9Private)!.Invoke(f.Worker, [work])!;

    [Fact]
    public async Task ANPRA41_RepeatedFullExhaustionKeepsBoundedVisibleHistoryAndRestartsNoWorker()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Settings.SavePlateCrops = false;
        typeof(CameraWorker).GetField("_logger", P9Private)!.SetValue(f.Worker, f.Logger);
        var fault = A4Attach(f, db, failures: int.MaxValue);
        Guid oldest = default;
        for (int cycle = 0; cycle < 3; cycle++)
        {
            fault.Failures = int.MaxValue;
            await A41Fill(f, startEpoch: cycle * 100 + 1);
            Assert.Equal(64, f.Worker.ActivePlateObservationCount);
            await A41Exhaust(f);
            Assert.Equal(0, f.Worker.ActivePlateObservationCount);
            Assert.Equal(64, f.Worker.ExhaustedPlateObservationCount);
            var history = f.Worker.GetPendingPlateObservations();
            Assert.All(history, p => { Assert.True(p.Exhausted); Assert.NotNull(p.ExhaustedUtc); Assert.NotNull(p.FailureType); });
            if (cycle == 0) oldest = history[0].ObservationId;
            fault.Failures = 0; f.Register(cycle * 100 + 65);
            await A3Warm(f, 5, time: 50, epoch: cycle * 100 + 65);
            Assert.Equal(cycle + 1, db.GetRecentPlateEvents(1000).Count());
        }
        Assert.Equal(128, f.Worker.PlateObservationHistoryEvictions);
        Assert.False(f.Worker.ResumeExhaustedPlateObservation(oldest));
        var evictionLogs = f.Logger.Entries.Where(e => e.Contains("history evicted")).ToArray();
        Assert.Equal(128, evictionLogs.Length);
        Assert.Contains(evictionLogs, e => e.Contains(oldest.ToString()) && e.Contains("failure IOException"));
        Assert.All(evictionLogs, e => Assert.DoesNotContain("ABC123", e));
        Assert.Equal(0, f.Worker.ActivePlateObservationCount);
        Assert.Empty(db.GetRecentAccessLogs(100));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA41_ResumeReacquiresBudgetAndOldCompletionCannotReleaseAnotherLease(bool committed)
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Settings.SavePlateCrops = false;
        var fault = A4Attach(f, db, failures: int.MaxValue);
        fault.AfterCommit = committed; fault.ReceiptFailures = committed ? int.MaxValue : 0;
        await A3Warm(f, 5); await A41Exhaust(f);
        var key = Assert.Single(f.Worker.GetPendingPlateObservations()).ObservationId;
        var old = A41Work(f, key, exhausted: true);
        fault.AfterCommit = false; fault.ReceiptFailures = 0;
        await A41Fill(f, startEpoch: 2);
        Assert.Equal(64, f.Worker.ActivePlateObservationCount);
        Assert.False(f.Worker.ResumeExhaustedPlateObservation(key));
        Assert.False(A41Complete(f, old)); // even if a valid durable receipt already exists
        Assert.Equal(64, f.Worker.ActivePlateObservationCount);
        Assert.Equal(1, f.Worker.ExhaustedPlateObservationCount);
        fault.Failures = 0;
        await f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(1), default);
        Assert.Equal(39, f.Worker.ActivePlateObservationCount);
        Assert.True(f.Worker.ResumeExhaustedPlateObservation(key));
        var resumed = A41Work(f, key, exhausted: false);
        Assert.NotSame(old, resumed);
        Assert.Equal(40, f.Worker.ActivePlateObservationCount);
        Assert.False(A41Complete(f, old));
        Assert.Equal(40, f.Worker.ActivePlateObservationCount);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        int saves = fault.Saves;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(2), cancel.Token));
        Assert.Equal(saves, fault.Saves); Assert.Equal(40, f.Worker.ActivePlateObservationCount);
        for (int i = 0; i < 3; i++) await f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(2), default);
        Assert.Equal(65, db.GetRecentPlateEvents(100).Count());
        Assert.NotNull(db.GetPlateObservationReceipt(key));
        Assert.Equal(0, f.Worker.ActivePlateObservationCount);
        Assert.False(A41Complete(f, resumed)); Assert.False(A41Complete(f, old));
        Assert.Equal(0, f.Worker.ActivePlateObservationCount);
        // Negative accounting would incorrectly allow a 65th active observation.
        fault.Failures = int.MaxValue; await A41Fill(f, 65, 100);
        Assert.Equal(64, f.Worker.ActivePlateObservationCount);
        Assert.Equal(65, db.GetRecentPlateEvents(100).Count());
    }

    [Fact]
    public async Task ANPRA41_ConcurrentResumeRetryAndNewEpochRetainOneIdentityAndFreshEvidence()
    {
        using var f = new Fixture(); using var db = A3Database(f); A3Watchlist(f, db); f.Settings.SavePlateCrops = false;
        var fault = A4Attach(f, db, failures: int.MaxValue);
        await A3Warm(f, 5); await A41Exhaust(f);
        var key = Assert.Single(f.Worker.GetPendingPlateObservations()).ObservationId;
        var original = fault.Envelope!;
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => f.Worker.ResumeExhaustedPlateObservation(key))));
        Assert.Single(results, result => result);
        Assert.Equal(1, f.Worker.ActivePlateObservationCount);
        Assert.Equal(0, f.Worker.ExhaustedPlateObservationCount);
        f.Register(2); await A3Warm(f, 4, epoch: 2);
        fault.Failures = 0;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        fault.DuringSave = () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); };
        int saves = fault.Saves;
        var first = Task.Run(() => f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(1), default));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var second = Task.Run(() => f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(1), default));
            release.Set(); await Task.WhenAll(first, second);
        }
        finally { release.Set(); }
        Assert.Equal(saves + 1, fault.Saves);
        Assert.Same(original, fault.Envelope);
        Assert.Equal(original.PayloadHash, db.GetPlateObservationReceipt(key)!.PayloadHash);
        Assert.Single(db.GetRecentPlateEvents(100)); Assert.Single(db.GetRecentAlerts(100));
        await A3Frame(f, 5, .5, epoch: 2);
        Assert.Equal(2, db.GetRecentPlateEvents(100).Count()); Assert.Equal(2, db.GetRecentAlerts(100).Count());
        Assert.Empty(db.GetRecentAccessLogs(100));
        Assert.Equal(0, f.Worker.ActivePlateObservationCount);
    }

    [Fact]
    public async Task ANPRA41_CameraBudgetsRemainIndependentOfOtherCamerasActiveAndExhaustedWork()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Settings.SavePlateCrops = false;
        var fault = A4Attach(f, db, failures: int.MaxValue);
        await A41Fill(f); await A41Exhaust(f);
        await A41Fill(f, camera: 2);
        Assert.Equal(64, f.Worker.ActivePlateObservationCount);
        Assert.Equal(64, f.Worker.ExhaustedPlateObservationCount);
        fault.Failures = 0; f.Register(65);
        await A3Warm(f, 5, epoch: 65);
        Assert.Equal("A3-camera-1", Assert.Single(db.GetRecentPlateEvents(100)).CameraId);
        Assert.Equal(64, f.Worker.ActivePlateObservationCount);
        await f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(1), default);
        Assert.Equal(26, db.GetRecentPlateEvents(100).Count());
        Assert.Equal(39, f.Worker.ActivePlateObservationCount);
        Assert.Equal(64, f.Worker.ExhaustedPlateObservationCount);
    }

    [Fact]
    public async Task ANPRA41_CancellationBeforeExhaustionRetainsLeaseThenReleasesItExactlyOnce()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Settings.SavePlateCrops = false;
        var fault = A4Attach(f, db, failures: int.MaxValue); await A3Warm(f, 5);
        for (int i = 0; i < 6; i++)
        {
            var status = Assert.Single(f.Worker.GetPendingPlateObservations());
            await f.Worker.RetryPendingPlateObservationsAsync(status.NextAttemptUtc, default);
        }
        var seventh = Assert.Single(f.Worker.GetPendingPlateObservations()); Assert.Equal(7, seventh.Attempts);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Worker.RetryPendingPlateObservationsAsync(seventh.NextAttemptUtc, cancel.Token));
        Assert.Equal(1, f.Worker.ActivePlateObservationCount); Assert.Equal(7, fault.Saves);
        await f.Worker.RetryPendingPlateObservationsAsync(seventh.NextAttemptUtc, default);
        Assert.Equal(0, f.Worker.ActivePlateObservationCount); Assert.Equal(1, f.Worker.ExhaustedPlateObservationCount);
        await f.Worker.RetryPendingPlateObservationsAsync(T0.AddDays(2), default);
        Assert.Equal(8, fault.Saves); Assert.Equal(0, f.Worker.ActivePlateObservationCount);
        fault.Failures = 0; f.Register(2); await A3Warm(f, 5, epoch: 2);
        Assert.Single(db.GetRecentPlateEvents(100));
    }

    [Fact]
    public async Task ANPRA41_GlobalFailureHistoryIsBoundedWithoutBlockingRecoveredCameras()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Settings.SavePlateCrops = false;
        var fault = A4Attach(f, db, failures: int.MaxValue);
        for (int camera = 1; camera <= 17; camera++)
        {
            await A41Fill(f, camera: camera); await A41Exhaust(f);
            Assert.Equal(0, f.Worker.ActivePlateObservationCount);
            Assert.Equal(Math.Min(camera * 64, 1024), f.Worker.ExhaustedPlateObservationCount);
        }
        Assert.Equal(64, f.Worker.PlateObservationHistoryEvictions);
        Assert.Equal(17 * 64 * 8, fault.Saves);
        fault.Failures = 0;
        f.Register(65, 1); await A3Warm(f, 5, epoch: 65, camera: 1);
        f.Register(65, 17); await A3Warm(f, 5, epoch: 65, camera: 17);
        Assert.Equal(2, db.GetRecentPlateEvents(100).Count());
        Assert.Equal(1024, f.Worker.ExhaustedPlateObservationCount);
        Assert.Equal(0, f.Worker.ActivePlateObservationCount);
        Assert.Equal(0, f.Worker.PlateObservationCapacityRefusals);
    }
}
