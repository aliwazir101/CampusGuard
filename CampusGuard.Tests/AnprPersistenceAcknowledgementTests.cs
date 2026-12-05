using System.Reflection;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    public class A4FaultProxy : DispatchProxy
    {
        public IFaceDatabase Inner = null!;
        public int Failures;
        public bool Negative;
        public bool AfterCommit;
        public int Saves;
        public int ReceiptFailures;
        public PlateObservation? Envelope;
        public Action? DuringSave;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            bool save = method!.Name is "SavePlateEvent" or "SavePlateObservation";
            if (save)
            {
                Interlocked.Increment(ref Saves);
                if (args![0] is PlateObservation o) Envelope = o;
                DuringSave?.Invoke();
                if (Failures-- > 0)
                {
                    if (AfterCommit) method.Invoke(Inner, args);
                    if (Negative) return -1;
                    throw new IOException("Isolated initial observation failure");
                }
            }
            if (method.Name == "GetPlateObservationReceipt" && ReceiptFailures-- > 0)
                throw new IOException("Isolated receipt read unavailable");
            return method.Invoke(Inner, args);
        }
    }
    private static A4FaultProxy A4Attach(Fixture f, IFaceDatabase db, int failures = 1, bool negative = false)
    {
        typeof(CameraWorker).GetField("_recognitionClock", P9Private)!.SetValue(f.Worker, new A4Clock());
        var proxy = DispatchProxy.Create<IFaceDatabase, A4FaultProxy>();
        var control = (A4FaultProxy)proxy;
        control.Inner = db; control.Failures = failures; control.Negative = negative;
        typeof(CameraWorker).GetField("_database", P9Private)!.SetValue(f.Worker, proxy);
        return control;
    }
    private static Task A4Retry(Fixture f, DateTime now, CancellationToken token = default)
    {
        var method = typeof(CameraWorker).GetMethod("RetryPendingPlateObservationsAsync");
        return method == null ? Task.CompletedTask : (Task)method.Invoke(f.Worker, [now, token])!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA4_InitialFailureRetainsOriginalObservationAndRecovers(bool negative)
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db, negative: negative);
        await A3Warm(f, 5);
        Assert.Empty(db.GetRecentPlateEvents(20));
        var files = Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        await A4Retry(f, T0.AddMinutes(1));
        for (int i = 6; i <= 20; i++) await A3Frame(f, i, i * .1);
        var row = Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Equal(T0.AddSeconds(.4), row.TimestampUtc.ToUniversalTime());
        Assert.Equal("Observed", row.Decision);
        Assert.Equal("PassiveAnpr", row.ObservationSource);
        Assert.Equal(files, Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories));
        Assert.Empty(db.GetRecentAccessLogs(20));
    }

    [Fact]
    public async Task ANPRA4_FailedObservationCannotLeaveAnOrphanBlacklistAlert()
    {
        using var f = new Fixture(); using var db = A3Database(f); A3Watchlist(f, db);
        A4Attach(f, db, failures: 100);
        await A3Warm(f, 5);
        Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Empty(db.GetRecentAlerts(20));
    }

    [Fact]
    public async Task ANPRA4_FloorRefusalDoesNotPermanentlyConsumeCanonicalEligibility()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 5);
        for (int i = 6; i <= 10; i++) await A3Frame(f, i, i * .1, new A2Engine("XYZ789"));
        Assert.Single(db.GetRecentPlateEvents(20));
        for (int i = 11; i <= 25; i++) await A3Frame(f, i, 2 + i * .1, new A2Engine("XYZ789"));
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
    }

    private sealed class A4Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(T0.AddSeconds(1));
    }
    private sealed class A4Sink : CampusGuard.Infrastructure.Notifications.INotificationChannel
    {
        public string Name => "Isolated-A4";
        public bool IsConfigured => true;
        public int Sends;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body)
        { Interlocked.Increment(ref Sends); return Task.FromResult<(bool, string?)>((true, null)); }
    }
    private static CampusGuard.Infrastructure.Notifications.AlertNotificationService A4Notifications(Fixture f, IFaceDatabase db, A4Sink sink)
    {
        db.SaveAlertRule(new AlertRule { RuleKey = "BlacklistPlate", Enabled = true,
            Recipients = "isolated@example.test", CooldownMinutes = 1 });
        var service = new CampusGuard.Infrastructure.Notifications.AlertNotificationService(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CampusGuard.Infrastructure.Notifications.AlertNotificationService>.Instance,
            db, sink, Microsoft.Extensions.Options.Options.Create(new CampusGuard.Infrastructure.Notifications.AlertSettings()));
        typeof(CameraWorker).GetField("_alerts", P9Private)!.SetValue(f.Worker, service);
        return service;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA4_AmbiguousCommitRetriesOneRowAlertAndOutboxAcrossReopen(bool negative)
    {
        using var f = new Fixture(); using var db = A3Database(f); A3Watchlist(f, db);
        var sink = new A4Sink(); var notifications = A4Notifications(f, db, sink);
        var fault = A4Attach(f, db, negative: negative); fault.AfterCommit = true; fault.ReceiptFailures = 1;
        await A3Warm(f, 5);
        var pending = Assert.Single(f.Worker.GetPendingPlateObservations());
        var row = Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Single(db.GetRecentAlerts(20)); Assert.Single(db.GetRecentNotifications(20));
        Assert.Equal(0, sink.Sends);
        using var reopened = RecoveryDatabase(Path.Combine(f.Root, "a3.db"));
        Assert.Equal(row.Id, reopened.SavePlateObservation(fault.Envelope!));
        await A4Retry(f, pending.NextAttemptUtc);
        await A4Retry(f, pending.NextAttemptUtc.AddHours(1));
        Assert.Empty(f.Worker.GetPendingPlateObservations());
        var receipt = reopened.GetPlateObservationReceipt(pending.ObservationId)!;
        Assert.Equal(row.Id, receipt.PlateEventId);
        Assert.Equal(Assert.Single(reopened.GetRecentAlerts(20)).Id, receipt.AlertId);
        Assert.Equal(Assert.Single(reopened.GetRecentNotifications(20)).Id, receipt.NotificationId);
        Assert.Equal(fault.Envelope!.PayloadHash, receipt.PayloadHash);
        await notifications.ProcessRetryQueueAsync(default);
        await notifications.ProcessRetryQueueAsync(default);
        Assert.Equal(1, sink.Sends); // fake delivery; no exactly-once external claim
        Assert.Empty(db.GetRecentAccessLogs(20));
    }

    [Fact]
    public async Task ANPRA4_RepeatedFailureBackoffExhaustionRemainsInspectable()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db, failures: 100);
        await A3Warm(f, 5);
        for (int attempt = 1; attempt < 8; attempt++)
        {
            var pending = Assert.Single(f.Worker.GetPendingPlateObservations());
            Assert.Equal(attempt, pending.Attempts);
            await A4Retry(f, pending.NextAttemptUtc.AddTicks(-1));
            Assert.Equal(attempt, fault.Saves);
            await A4Retry(f, pending.NextAttemptUtc);
        }
        var exhausted = Assert.Single(f.Worker.GetPendingPlateObservations());
        Assert.True(exhausted.Exhausted); Assert.NotNull(exhausted.FailureType);
        await A4Retry(f, T0.AddDays(10));
        await A3Warm(f, 15, 6, 1);
        Assert.Equal(8, fault.Saves); Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Single(f.Worker.GetPendingPlateObservations());
        fault.Failures = 0; f.Register(1, 2);
        await A3Warm(f, 5, camera: 2);
        Assert.Single(db.GetRecentPlateEvents(20)); // independent camera not starved
        Assert.True(f.Worker.ResumeExhaustedPlateObservation(exhausted.ObservationId));
        await A4Retry(f, T0.AddDays(10));
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
        Assert.Empty(f.Worker.GetPendingPlateObservations());
        Assert.False(f.Worker.ResumeExhaustedPlateObservation(exhausted.ObservationId));
    }

    [Fact]
    public async Task ANPRA4_ConcurrentRetryAndFramesDoNotRedispatchPendingObservation()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db);
        await A3Warm(f, 5);
        await A3Warm(f, 10, 6, 1);
        Assert.Equal(1, fault.Saves);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        fault.DuringSave = () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); };
        var first = Task.Run(() => A4Retry(f, T0.AddSeconds(10)));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var second = Task.Run(() => A4Retry(f, T0.AddSeconds(10)));
            release.Set(); await Task.WhenAll(first, second);
        }
        finally { release.Set(); }
        Assert.Equal(2, fault.Saves); Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Empty(f.Worker.GetPendingPlateObservations());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA4_HistoricalRetryCannotAcknowledgeReplacementScopeOrEpoch(bool epoch)
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db); await A3Warm(f, 5);
        if (epoch) f.Register(2);
        long generation = epoch ? 2 : 1;
        long start = epoch ? 1 : 6;
        await A3Warm(f, 4, start, 10, generation);
        await A4Retry(f, T0.AddMinutes(1));
        Assert.Single(db.GetRecentPlateEvents(20));
        await A3Frame(f, start + 4, 10.4, epoch: generation);
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
        await A3Warm(f, 10, start + 5, 11, generation);
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
    }

    [Fact]
    public async Task ANPRA4_LateAcknowledgementCannotConsumeAnotherCanonicalIdentityOrRewindFloor()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        A4Attach(f, db); await A3Warm(f, 5);
        for (int i = 6; i <= 10; i++) await A3Frame(f, i, i * .1, new A2Engine("XYZ789"));
        Assert.Equal("XYZ789", Assert.Single(db.GetRecentPlateEvents(20)).PlateText);
        await A4Retry(f, T0.AddMinutes(1));
        for (int i = 11; i <= 25; i++) await A3Frame(f, i, i * .1, new A2Engine("XYZ789"));
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
        var state = A3State(f);
        var gate = state.GetType().GetField("_plateGate")!.GetValue(state)!;
        var floors = (System.Collections.IDictionary)gate.GetType().GetField("_lastByCamera", P9Private)!.GetValue(gate)!;
        Assert.Equal(T0.AddSeconds(1), Assert.Single(floors.Values.Cast<DateTime>()));
    }

    [Fact]
    public async Task ANPRA4_CancelledSweepRetainsPendingWorkWithoutSaving()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db); await A3Warm(f, 5);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Worker.RetryPendingPlateObservationsAsync(T0.AddMinutes(1), cancelled.Token));
        Assert.Equal(1, fault.Saves); Assert.Single(f.Worker.GetPendingPlateObservations());
        await A4Retry(f, T0.AddMinutes(1)); Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA4_SeparateDatabaseInstancesRaceTheSameImmutableEnvelope()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        A3Watchlist(f, db);
        // Capture the worker-created immutable envelope before any durable write.
        var fault = A4Attach(f, db); await A3Warm(f, 5);
        var o = fault.Envelope! with { Notification = new("Isolated", "body", "Fake", "test@example.test", "a4-key", 1) };
        using var second = RecoveryDatabase(Path.Combine(f.Root, "a3.db"));
        var results = await Task.WhenAll(Task.Run(() => db.SavePlateObservation(o)), Task.Run(() => second.SavePlateObservation(o)));
        Assert.Equal(results[0], results[1]); Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Single(db.GetRecentAlerts(20)); Assert.Single(db.GetRecentNotifications(20));
        Assert.Throws<InvalidOperationException>(() => db.SavePlateObservation(o with { PlateText = "OTHER9" }));
        Assert.Equal("ABC123", Assert.Single(db.GetRecentPlateEvents(20)).PlateText);
    }

    [Fact]
    public async Task ANPRA4_AlertFailureRollsBackObservationAndReceiptTogether()
    {
        using var f = new Fixture(); using var db = A3Database(f); A3Watchlist(f, db);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(f.Root, "a3.db")}"); connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER isolated_alert_failure BEFORE INSERT ON Alerts BEGIN SELECT RAISE(ABORT,'isolated failure'); END;";
        command.ExecuteNonQuery();
        A4Attach(f, db, failures: 0); await A3Warm(f, 5);
        var pending = Assert.Single(f.Worker.GetPendingPlateObservations());
        Assert.Empty(db.GetRecentPlateEvents(20)); Assert.Empty(db.GetRecentAlerts(20));
        Assert.Null(db.GetPlateObservationReceipt(pending.ObservationId));
        command.CommandText = "DROP TRIGGER isolated_alert_failure;"; command.ExecuteNonQuery();
        await A4Retry(f, pending.NextAttemptUtc);
        Assert.Single(db.GetRecentPlateEvents(20)); Assert.Single(db.GetRecentAlerts(20));
        Assert.NotNull(db.GetPlateObservationReceipt(pending.ObservationId));
    }

    [Fact]
    public async Task ANPRA4_PendingBudgetSurvivesEpochChangesAndDoesNotConsumeOverflowEligibility()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db, failures: 1000);
        for (int epoch = 1; epoch <= 65; epoch++)
        {
            f.Register(epoch);
            await A3Warm(f, 5, epoch: epoch);
        }
        Assert.Equal(64, f.Worker.GetPendingPlateObservations().Count);
        Assert.Equal(64, fault.Saves);
        Assert.Equal(1, f.Worker.PlateObservationCapacityRefusals);
        fault.Failures = 0;
        await A4Retry(f, T0.AddSeconds(10)); // bounded sweep: 25 historical observations
        Assert.Equal(25, db.GetRecentPlateEvents(100).Count());
        Assert.Equal(39, f.Worker.GetPendingPlateObservations().Count);
        await A3Warm(f, 5, 6, 1, epoch: 65);
        Assert.Equal(26, db.GetRecentPlateEvents(100).Count());
    }

    [Fact]
    public async Task ANPRA4_DurableReceiptRequiredBeforeEmittedOrFloorState()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        var fault = A4Attach(f, db, failures: 0); fault.ReceiptFailures = 2;
        await A3Warm(f, 5); // save succeeds, both verification reads fail
        Assert.Single(db.GetRecentPlateEvents(20)); Assert.Single(f.Worker.GetPendingPlateObservations());
        var state = A3State(f);
        var gate = state.GetType().GetField("_plateGate")!.GetValue(state)!;
        var floors = (System.Collections.IDictionary)gate.GetType().GetField("_lastByCamera", P9Private)!.GetValue(gate)!;
        Assert.Empty(floors);
        var canonical = state.GetType().GetField("_plateTrack")!.GetValue(state)!;
        var states = (System.Collections.IDictionary)canonical.GetType().GetField("_states", P9Private)!.GetValue(canonical)!;
        var activeState = Assert.Single(states.Values.Cast<object>());
        var active = activeState.GetType().GetProperty("Active")!.GetValue(activeState)!;
        Assert.False((bool)active.GetType().GetProperty("EventEmitted")!.GetValue(active)!);
        await A4Retry(f, T0.AddSeconds(10));
        Assert.True((bool)active.GetType().GetProperty("EventEmitted")!.GetValue(active)!);
        Assert.Single(floors.Values.Cast<object>()); Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA4_AlreadyAdmittedSaveRetainsA3RetirementBoundary()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Register(1, 2);
        var fault = A4Attach(f, db, failures: 0);
        await A3Warm(f); await A3Warm(f, camera: 2);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var retirementEntered = new ManualResetEventSlim();
        fault.DuringSave = () => { if (fault.Envelope!.CameraId == "A3-camera-1") { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); } };
        var save = Task.Run(() => A3Frame(f, 5, .5));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var pipelines = (System.Collections.IDictionary)typeof(CameraWorker).GetField("_cameraPipelines", P9Private)!.GetValue(f.Worker)!;
            var session = pipelines["camera:1"]!;
            var retirement = Task.Run(() => {
                retirementEntered.Set();
                return (bool)typeof(CameraWorker).GetMethod("TryRetireCameraPipeline", P9Private)!.Invoke(f.Worker, ["camera:1", session])!;
            });
            Assert.True(retirementEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(retirement.IsCompleted);
            await A3Frame(f, 5, .5, camera: 2); // another camera continues while first save is gated
            Assert.Single(db.GetRecentPlateEvents(20));
            release.Set(); await save; Assert.True(await retirement);
            Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
            f.Register(2); await A3Warm(f, 4, epoch: 2);
            Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
            await A3Frame(f, 5, .5, epoch: 2);
            Assert.Equal(3, db.GetRecentPlateEvents(20).Count());
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task ANPRA4_NotificationInsertFailureIsAtomicAndRecoveryPreservesEvidence()
    {
        using var f = new Fixture(); using var db = A3Database(f); A3Watchlist(f, db);
        var sink = new A4Sink(); A4Notifications(f, db, sink);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(f.Root, "a3.db")}"); connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER isolated_notification_failure BEFORE INSERT ON NotificationLog BEGIN SELECT RAISE(ABORT,'isolated failure'); END;";
        command.ExecuteNonQuery();
        A4Attach(f, db, failures: 0); await A3Warm(f, 5);
        var files = Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories)
            .ToDictionary(p => p, p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))));
        var pending = Assert.Single(f.Worker.GetPendingPlateObservations());
        Assert.Empty(db.GetRecentPlateEvents(20)); Assert.Empty(db.GetRecentAlerts(20)); Assert.Empty(db.GetRecentNotifications(20));
        Assert.Null(db.GetPlateObservationReceipt(pending.ObservationId));
        command.CommandText = "DROP TRIGGER isolated_notification_failure;"; command.ExecuteNonQuery();
        await A4Retry(f, pending.NextAttemptUtc);
        Assert.Single(db.GetRecentPlateEvents(20)); Assert.Single(db.GetRecentAlerts(20)); Assert.Single(db.GetRecentNotifications(20));
        Assert.Equal(files.Count, Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories).Length);
        foreach (var file in files) Assert.Equal(file.Value, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.Key))));
        Assert.Equal(0, sink.Sends);
    }

    [Fact]
    public void ANPRA4_InMemoryProviderPreservesStableReceiptAndPassiveAuthority()
    {
        var db = new MockFaceDatabase();
        var o = new PlateObservation(Guid.NewGuid(), T0, "A4TEST9", "isolated-A4", .99, "Blacklist", "Entry", "existing-clip.mp4", "test alert");
        var first = db.SavePlateObservation(o); var again = db.SavePlateObservation(o);
        Assert.Equal(first, again);
        Assert.Equal(first, db.GetPlateObservationReceipt(o.ObservationId)!.PlateEventId);
        var row = Assert.Single(db.GetRecentPlateEvents(100), p => p.PlateText == "A4TEST9");
        Assert.Equal("Observed", row.Decision); Assert.Equal("PassiveAnpr", row.ObservationSource);
        Assert.Equal("existing-clip.mp4", row.ClipFile);
        Assert.Throws<InvalidOperationException>(() => db.SavePlateObservation(o with { CameraId = "other" }));
    }
}
