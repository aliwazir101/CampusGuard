using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static void ObservationClock(Fixture f, GroupingClock clock) =>
        f.Worker.GetType().GetField("_recognitionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f.Worker, clock);

    public class ObservationBoundary : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public string Mode { get; set; } = "";
        public bool HideReceipts { get; set; }
        public int Saves;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "GetRecognitionObservation" && HideReceipts) throw new IOException("Isolated receipt lookup unavailable.");
            bool save = method.Name == "SaveRecognitionObservation";
            if (save)
            {
                Interlocked.Increment(ref Saves);
                if (Mode == "Gate") { Entered.TrySetResult(); if (!Release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException(); }
                if (Mode == "Before") throw new IOException("Isolated pre-commit failure.");
            }
            object? result;
            try { result = method.Invoke(Inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
            if (save && Mode.StartsWith("After"))
            {
                HideReceipts = true;
                if (Mode == "AfterReturn") return new RecognitionObservationSaveResult(-1, false, null);
                throw new IOException("Isolated committed acknowledgement loss.");
            }
            return result;
        }
    }

    private static (IFaceDatabase Db, ObservationBoundary Fault) ObservationFault(IFaceDatabase db, string mode)
    {
        var proxy = DispatchProxy.Create<IFaceDatabase, ObservationBoundary>();
        var fault = (ObservationBoundary)(object)proxy; fault.Inner = db; fault.Mode = mode;
        return (proxy, fault);
    }

    [Theory]
    [InlineData("OutboxMessages")]
    [InlineData("RecognitionObservations")]
    public async Task P44_RealTransactionRollbackRetainsOriginalCropReviewAndStableKey(string table)
    {
        using var f = new Fixture(); SetSnapshotImage(f, 1); string path = Path.Combine(f.Root, "receipt-rollback.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        var clock = new GroupingClock(T0); ObservationClock(f, clock); var mediator = AttachGroupingDatabase(f, db, clock);
        RecoverySql(path, $"CREATE TRIGGER P44FailCommit BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'isolated commit failure'); END;");
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
        var original = Assert.Single(mediator.Commands); var key = original.Recognition!.EventId;
        Assert.Empty(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetObservationAlertWork());
        Assert.Empty(db.GetUnprocessedOutboxMessages()); Assert.Null(db.GetRecognitionObservation(key));
        var review = Assert.Single(db.GetUnknownPersons()); string snapshot = review.BestSnapshotFile!;
        var originalFiles = Directory.GetFiles(SnapshotDirectory(f), "*.jpg").OrderBy(p => p).ToArray();
        Assert.Equal(1, f.Worker.PendingRecognitionObservationCount);
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(4.99), default);
        Assert.Single(mediator.Commands); // backoff is not bypassed by a poll
        RecoverySql(path, "DROP TRIGGER P44FailCommit;");
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        var row = Assert.Single(db.GetRecentAccessLogs(100));
        Assert.Equal(row.Id, db.GetRecognitionObservation(key)!.Id); Assert.Equal(snapshot, row.SnapshotFile);
        Assert.Equal(review.Id, row.UnknownPersonId); Assert.Single(db.GetUnknownPersons());
        Assert.Equal(key, mediator.Commands.Last().Recognition!.EventId);
        Assert.Equal(originalFiles, Directory.GetFiles(SnapshotDirectory(f), "*.jpg").OrderBy(p => p)); // crop + optional full frame, no repeated writes
        AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), snapshot)), 1, "Original prepared evidence");
        await RecoveryService(db, new GroupingClock(T0.AddSeconds(5))).ProcessPendingAsync(default);
        var alert = Assert.Single(GroupingAlerts(db)); Assert.Equal(row.Id, Assert.Single(db.GetAlertObservations(alert.Id)).AccessLogId);
        Assert.Single(db.GetRecentNotifications(100)); Assert.Equal(1, db.GetObservationAlertGroup(alert.Id)!.ObservationCount);
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(100), default);
        Assert.Equal(2, mediator.Commands.Count); Assert.Single(db.GetRecentAccessLogs(100));
    }

    [Theory]
    [InlineData("AfterThrow")]
    [InlineData("AfterReturn")]
    public async Task P44_CommittedButAcknowledgementLostUsesReceiptAcrossHandlerAndDatabaseRestart(string mode)
    {
        using var f = new Fixture(); SetSnapshotImage(f, 2); string path = Path.Combine(f.Root, "lost-ack.db");
        var clock = new GroupingClock(T0); ObservationClock(f, clock); RecordAccessEventCommand original;
        using (var db = RecoveryDatabase(path))
        {
            SeedGroupingCamera(db, Camera); var (effective, fault) = ObservationFault(db, mode);
            var mediator = AttachGroupingDatabase(f, effective, clock);
            await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3));
            original = Assert.Single(mediator.Commands);
            Assert.Single(db.GetRecentAccessLogs(100)); Assert.Single(db.GetObservationAlertWork());
            Assert.Empty(GroupingAlerts(db)); Assert.Equal(1, f.Worker.PendingRecognitionObservationCount);
            for (int i = 3; i < 8; i++) await f.Process(i, T0.AddSeconds(i * .2));
            Assert.Single(mediator.Commands); Assert.Equal(1, fault.Saves);
        }
        using var reopened = RecoveryDatabase(path); var retry = original with { Recognition = new(original.Recognition!.EventId, T0, () => false) { IsRetry = true } };
        var a = await GroupingHandler(reopened, clock).Handle(retry, default);
        var b = await GroupingHandler(reopened, clock).Handle(retry, default);
        Assert.Equal(a.Id, b.Id); Assert.Single(reopened.GetRecentAccessLogs(100)); Assert.Single(reopened.GetUnknownPersons());
        Assert.Equal(original.SnapshotFile, a.SnapshotFile); Assert.True(reopened.IsRecognitionObservationHistorical(a.Id));
        await RecoveryService(reopened, clock).ProcessPendingAsync(default);
        Assert.Equal(1, reopened.GetObservationAlertGroup(Assert.Single(GroupingAlerts(reopened)).Id)!.ObservationCount);
        Assert.Single(reopened.GetRecentNotifications(100)); Assert.Null(a.PersonId); Assert.NotEqual("Grant", a.Decision);
    }

    [Fact]
    public async Task P44_ConcurrentFramesCannotDispatchOnePendingReservationAgainAndOtherCameraProgresses()
    {
        using var f = new Fixture(); SetSnapshotImage(f); f.Register(1, 2);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "pending-frames.db")); SeedGroupingCamera(db, Camera);
        var clock = new GroupingClock(T0); ObservationClock(f, clock);
        var (effective, fault) = ObservationFault(db, "Gate"); var mediator = AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, T0); var pending = Task.Run(() => f.Process(2, T0.AddSeconds(.3)));
        try
        {
            await fault.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 3; i < 8; i++) await f.Process(i, T0.AddSeconds(i * .15));
            Assert.Equal(1, fault.Saves); Assert.Single(mediator.Commands);
            fault.Mode = ""; // only the already-blocked first operation remains gated
            await f.Process(1, T0, cameraId: 2); await f.Process(2, T0.AddSeconds(.3), cameraId: 2);
            Assert.Single(db.GetRecentAccessLogs(100)); Assert.Equal(2, fault.Saves);
        }
        finally { fault.Release.Set(); await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count()); Assert.Equal(2, db.GetUnknownPersons().Count());
        Assert.Equal(2, db.GetRecentNotifications(100).Count()); // independent camera runtime keys
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("identity")]
    [InlineData("epoch")]
    [InlineData("expiry")]
    [InlineData("inference")]
    [InlineData("cancellation")]
    public async Task P44_LateCommitCannotGrantAccessOrConsumeNewEvidence(string transition)
    {
        using var f = new Fixture(); SetSnapshotImage(f); var now = DateTime.UtcNow;
        using var db = RecoveryDatabase(Path.Combine(f.Root, "late-authority.db"));
        int personId = db.SavePerson(new Person { Name = "Historical A", Status = "Active" });
        db.SaveCamera(new CameraDevice { Name = Camera, Enabled = true, Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification, AssociatedAccessPointId = "P44-reader" });
        var clock = new GroupingClock(now); ObservationClock(f, clock); var handler = GroupingHandler(db, clock);
        var card = await handler.Handle(new(personId, null, "P44-reader", 1, true, "Entry", true, 1, "Normal", null,
            EventClassification: EventClassification.Access, FaceVerificationRequired: true,
            CredentialReference: "P44-card", CorrelationReplayKey: "P44-card-1"), default);
        f.Gallery.Result = new(personId, "Historical A", .95, true, "Normal");
        var (effective, fault) = ObservationFault(db, "Gate"); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, now); using var cancelled = new CancellationTokenSource();
        var pending = Task.Run(() => f.Process(2, now.AddSeconds(.1), token: cancelled.Token));
        try
        {
            await fault.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (transition == "cancellation") cancelled.Cancel();
            else if (transition == "epoch") f.Register(2);
            else if (transition == "quality") await f.Process(3, now.AddSeconds(.2), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
            else if (transition == "inference") { f.Embedder.Mode = "null"; await f.Process(3, now.AddSeconds(.2)); f.Embedder.Mode = "healthy"; }
            else if (transition == "expiry") await f.Process(3, now.AddSeconds(2), detector: new EmptyDetector());
            else { f.Gallery.Result = new(null, "Unknown", .1, false, "Normal"); await f.Process(3, now.AddSeconds(.2)); }
        }
        finally { fault.Release.Set(); await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        var row = Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
        Assert.True(db.IsRecognitionObservationHistorical(row.Id));
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        Assert.NotEqual("Grant", db.GetAccessLogById(card.Id)!.Decision);
        // Even direct database finalization must refuse historical evidence.
        Assert.False(db.TryFinalizeAccessCorrelation(card.Id, row.Id, personId, Camera, true,
            db.GetAccessCorrelation(card.Id)!.Version, DateTime.UtcNow, "Isolated stale attempt"));
        // A later fresh handler/card delivery cannot reinterpret the history.
        await handler.Handle(new(personId, null, "P44-reader", 1, true, "Entry", true, 1, "Normal", null,
            EventClassification: EventClassification.Access, FaceVerificationRequired: true,
            CredentialReference: "P44-card", CorrelationReplayKey: "P44-card-1"), default);
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        // The old acknowledgement must not donate confirmation after the interruption.
        f.Gallery.Result = new(personId, "Historical A", .95, true, "Normal");
        long epoch = transition == "epoch" ? 2 : 1;
        await f.Process(10, now.AddSeconds(3), epoch: epoch);
        Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
        await f.Process(11, now.AddSeconds(3.1), epoch: epoch);
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count(r => r.EventClassification == EventClassification.Observation));
    }

    [Fact]
    public async Task P44_GalleryChangesDuringCommitCannotUseOldCoverageForAccessOrAcknowledgement()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        var gallery = CoverageGallery(f); gallery.Embedder.Probe = CoverageVector(1, 0);
        var now = DateTime.UtcNow;
        using var db = RecoveryDatabase(Path.Combine(f.Root, "coverage-during-commit.db"));
        int personId = 0;
        for (int i = 0; i < f.PersonId; i++) personId = db.SavePerson(new Person { Name = "Coverage test", RegistrationNo = "P44-cover-" + i, Status = "Active" });
        Assert.Equal(f.PersonId, personId);
        db.SaveCamera(new CameraDevice { Name = Camera, Enabled = true, Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification, AssociatedAccessPointId = "P44-coverage-reader" });
        var clock = new GroupingClock(now); ObservationClock(f, clock);
        var card = await GroupingHandler(db, clock).Handle(new(personId, null, "P44-coverage-reader", 1, true, "Entry", true, 1, "Normal", null,
            EventClassification: EventClassification.Access, FaceVerificationRequired: true,
            CredentialReference: "P44-coverage-card", CorrelationReplayKey: "P44-coverage-1"), default);
        var (effective, fault) = ObservationFault(db, "Gate"); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, now); var pending = Task.Run(() => f.Process(2, now.AddSeconds(.1)));
        try
        {
            await fault.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            File.Move(gallery.PhotoB, gallery.PhotoB + ".disabled"); f.LoadGallery();
            Assert.True(gallery.Gallery.Health.HasCoverageGap);
            // No newer frame reaches Apply: the commit guard itself must notice reload.
        }
        finally { fault.Release.Set(); await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        var historical = Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
        Assert.True(db.IsRecognitionObservationHistorical(historical.Id));
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        Assert.NotEqual("Grant", db.GetAccessLogById(card.Id)!.Decision);
        File.Move(gallery.PhotoB + ".disabled", gallery.PhotoB); f.LoadGallery();
        await f.Process(3, now.AddSeconds(.2));
        Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
        await f.Process(4, now.AddSeconds(.3));
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count(r => r.EventClassification == EventClassification.Observation));
    }

    [Fact]
    public async Task P44_CancelledPreparationReleasesReservationAndRequiresFreshConfirmation()
    {
        using var f = new Fixture(); f.Known(); f.Settings.LivenessEnabled = true;
        var pad = new PausedLiveness(); f.Worker.GetType().GetField("_liveness", SnapshotPrivate)!.SetValue(f.Worker, pad);
        using var cancel = new CancellationTokenSource();
        await f.Process(1, T0); var pending = f.Process(2, T0.AddSeconds(.1), token: cancel.Token);
        await pad.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        pad.Result.SetResult(new(true, 1)); await pending;
        Assert.Empty(f.Mediator.Commands); Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        await f.Process(3, T0.AddSeconds(.2)); Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddSeconds(.3)); Assert.Single(f.Mediator.Commands);
    }

    [Theory]
    [InlineData("Before")]
    [InlineData("AfterThrow")]
    [InlineData("AfterReturn")]
    public async Task P44_HistoricalKnownRetryCannotGrantEvenWhileOriginalEvidenceLeaseStillExists(string mode)
    {
        using var f = new Fixture(); SetSnapshotImage(f); var now = DateTime.UtcNow;
        using var db = RecoveryDatabase(Path.Combine(f.Root, "known-historical.db"));
        int personId = db.SavePerson(new Person { Name = "Retry Known", Status = "Active" });
        db.SaveCamera(new CameraDevice { Name = Camera, Enabled = true, Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification, AssociatedAccessPointId = "P44-retry-reader" });
        var clock = new GroupingClock(now); ObservationClock(f, clock); var handler = GroupingHandler(db, clock);
        var cardCommand = new RecordAccessEventCommand(personId, null, "P44-retry-reader", 1, true, "Entry", true, 1, "Normal", null,
            EventClassification: EventClassification.Access, FaceVerificationRequired: true,
            CredentialReference: "P44-retry-card", CorrelationReplayKey: "P44-retry-card-1");
        var card = await handler.Handle(cardCommand, default);
        f.Gallery.Result = new(personId, "Retry Known", .95, true, "Normal");
        var (effective, fault) = ObservationFault(db, mode); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, now); await f.Process(2, now.AddSeconds(.1));
        Assert.Equal(1, f.Worker.PendingRecognitionObservationCount);
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        fault.Mode = ""; fault.HideReceipts = false; clock.Set(now.AddSeconds(5));
        await f.Worker.RetryPendingRecognitionObservationsAsync(now.AddSeconds(5), default);
        var observation = Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
        Assert.True(db.IsRecognitionObservationHistorical(observation.Id));
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        await handler.Handle(cardCommand, default);
        Assert.Equal(AccessCorrelationState.AwaitingFace, db.GetAccessCorrelation(card.Id)!.State);
        Assert.NotEqual("Grant", db.GetAccessLogById(card.Id)!.Decision);
        Assert.False(db.TryFinalizeAccessCorrelation(card.Id, observation.Id, personId, Camera, true,
            db.GetAccessCorrelation(card.Id)!.Version, DateTime.UtcNow, "Retry cannot grant"));
        await f.Worker.RetryPendingRecognitionObservationsAsync(now.AddSeconds(40), default);
        Assert.Single(db.GetRecentAccessLogs(100), r => r.EventClassification == EventClassification.Observation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P44_DurableReceiptRejectsConcurrentDuplicateHandlers(bool sqlite)
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "duplicate-key.db");
        using var first = sqlite ? RecoveryDatabase(path) : null;
        using var second = sqlite ? RecoveryDatabase(path) : null;
        IFaceDatabase a = first ?? (IFaceDatabase)f.Db, b = second ?? (IFaceDatabase)f.Db;
        if (sqlite) SeedGroupingCamera(a, Camera);
        Guid key = Guid.NewGuid(); var clock = new GroupingClock(T0);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 12).Select(async i => {
            await gate.Task;
            return await Task.Run(() => GroupingHandler(i % 2 == 0 ? a : b, clock).Handle(GroupingUnknown() with {
                Recognition = new(key, T0, () => true) }, default));
        }).ToArray();
        gate.SetResult(); var rows = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Single(rows.Select(r => r.Id).Distinct());
        Assert.Single(a.GetRecentAccessLogs(100), r => r.CameraId == Camera);
        Assert.Single(a.GetObservationAlertWork()); Assert.Single(GroupingAlerts(a));
        Assert.Equal(1, a.GetObservationAlertGroup(GroupingAlerts(a)[0].Id)!.ObservationCount);
        Assert.Single(a.GetRecentNotifications(100));
    }
}
