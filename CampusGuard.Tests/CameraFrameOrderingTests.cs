using System.Collections;
using System.Reflection;
using System.Threading.Channels;
using CampusGuard.Core.Application.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Notifications;
using CampusGuard.VisionWorker.Plates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed class CameraFrameOrderingTests
{
    private static readonly DateTime T0 = new(2026, 10, 23, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 1)]
    [InlineData(1, 5)]
    [InlineData(5, 0)]
    public async Task ReversedInferenceCompletion_OlderResultDoesNotAdvanceState(
        int olderFaceCount, int newerFaceCount)
    {
        var stabilizer = CreateStabilizer();
        var olderInference = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newerInference = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Both frames have been captured. Completion is controlled explicitly,
        // independent of scheduler speed, timers, models or camera hardware.
        Task<StabilizedFrame> older = CompleteInferenceAsync(
            olderInference.Task, T0, olderFaceCount, 100);
        Task<StabilizedFrame> newer = CompleteInferenceAsync(
            newerInference.Task, T0.AddMilliseconds(150), newerFaceCount, 200);

        newerInference.SetResult();
        StabilizedFrame accepted = await newer.WaitAsync(TimeSpan.FromSeconds(5));
        olderInference.SetResult();
        StabilizedFrame late = await older.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, accepted.FrameNumber);
        Assert.Equal(accepted.FrameNumber, late.FrameNumber);
        Assert.Empty(late.Faces);
        Assert.False(late.ShouldLog);

        if (newerFaceCount > 0)
        {
            // A subsequent recognition dip must hold the newer identity, not
            // the identity from the old inference result that completed last.
            var held = stabilizer.Apply("Camera A", T0.AddMilliseconds(300),
                Faces(1), new FaceMatch?[] { null }, new[] { true }, true);
            Assert.Equal(200, held.Faces[0].PersonId);
        }

        async Task<StabilizedFrame> CompleteInferenceAsync(
            Task inference, DateTime capturedUtc, int count, int firstPersonId)
        {
            await inference;
            return stabilizer.Apply("Camera A", capturedUtc, Faces(count),
                Matches(count, firstPersonId), Enumerable.Repeat(true, count).ToArray(), true);
        }
    }

    [Fact]
    public void CaptureSequence_NotWallClock_DeterminesOrderAndAccountsForDuplicates()
    {
        var s = CreateStabilizer();
        s.BeginCameraEpoch("camera:1", 1);
        Apply(s, "camera:1", 1, 10, T0, 100);
        var next = Apply(s, "camera:1", 1, 12, T0.AddSeconds(-1), 200);
        Assert.Equal(FrameDisposition.Applied, next.Disposition);
        Assert.Equal(FrameDisposition.StaleSequence,
            Apply(s, "camera:1", 1, 11, T0.AddDays(1), 300).Disposition);
        Assert.Equal(FrameDisposition.StaleSequence,
            Apply(s, "camera:1", 1, 12, T0.AddDays(1), 300).Disposition);
        Assert.Equal(new FrameOrderingStatistics(2, 2, 0, 0, 0), s.GetOrderingStatistics()["camera:1"]);
    }

    [Fact]
    public async Task RestartEpoch_RejectsOldInFlightResult_ResetsTracksButNotOtherCameras()
    {
        var s = CreateStabilizer();
        s.BeginCameraEpoch("camera:1", 1);
        s.BeginCameraEpoch("camera:2", 2);
        Apply(s, "camera:1", 1, 100, T0, 100);
        Apply(s, "camera:2", 2, 50, T0, 200);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<StabilizedFrame> old = FinishOldAsync();

        s.EndCameraEpoch("camera:1", 1);
        s.BeginCameraEpoch("camera:1", 3);
        var first = s.Apply("Renamed Camera", T0.AddMilliseconds(150), Faces(1),
            new FaceMatch?[] { null }, new[] { true }, true, new("camera:1", 3, 1));
        Assert.Null(first.Faces[0].PersonId); // no identity hold from the retired epoch
        Assert.Equal(1, first.FrameNumber);
        release.SetResult();
        Assert.Equal(FrameDisposition.InactiveEpoch, (await old).Disposition);

        s.EndCameraEpoch("camera:1", 1); // delayed completion cannot retire the replacement
        s.BeginCameraEpoch("camera:1", 1); // nor can an old activation revive it
        Assert.Equal(FrameDisposition.Applied,
            Apply(s, "camera:1", 3, 2, T0.AddMilliseconds(300), 300).Disposition);
        Assert.Equal(FrameDisposition.Applied,
            Apply(s, "camera:2", 2, 51, T0.AddMilliseconds(300), 200).Disposition);
        Assert.Equal(1, s.GetOrderingStatistics()["camera:1"].InactiveEpochResults);

        async Task<StabilizedFrame> FinishOldAsync()
        {
            await release.Task;
            return Apply(s, "camera:1", 1, 101, T0.AddMilliseconds(100), 100);
        }
    }

    [Fact]
    public void RetiredEpochCannotBeReopenedByLateResultOrDuplicateActivation()
    {
        var s = CreateStabilizer();
        s.BeginCameraEpoch("camera:1", 1);
        s.EndCameraEpoch("camera:1", 1);
        s.BeginCameraEpoch("camera:1", 1);
        Assert.Equal(FrameDisposition.InactiveEpoch,
            Apply(s, "camera:1", 1, 999, T0, 100).Disposition);
        Assert.Equal(0, s.GetOrderingStatistics()["camera:1"].Applied);
    }

    [Fact]
    public void ReconfigurationPreservesExistingEventCooldown()
    {
        var s = new RecognitionStabilizer(Options.Create(new RecognitionSettings
        {
            KnownConfirmFrames = 1,
            EventCooldownSeconds = 30
        }));
        s.BeginCameraEpoch("camera:1", 1);
        var eligible = Apply(s, "camera:1", 1, 1, T0, 100).Faces[0];
        Assert.True(eligible.FireKnownEvent);
        Assert.True(s.AcknowledgeEvent(eligible.Reservation!)); // simulated durable success
        s.BeginCameraEpoch("camera:1", 2);
        Assert.False(Apply(s, "camera:1", 2, 1, T0.AddSeconds(1), 100).Faces[0].FireKnownEvent);
    }

    [Fact]
    public void CancelledResultDoesNotConsumeSequenceOrAdvanceTracking()
    {
        var s = CreateStabilizer();
        s.BeginCameraEpoch("camera:1", 1);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var frame = s.Apply("Camera", T0, Faces(1), Matches(1, 100), new[] { true }, true,
            new("camera:1", 1, 10), cancelled.Token);
        Assert.Equal(FrameDisposition.Cancelled, frame.Disposition);
        Assert.Empty(frame.Faces);
        Assert.Equal(0, frame.FrameNumber);
        Assert.Equal(FrameDisposition.Applied,
            Apply(s, "camera:1", 1, 1, T0, 200).Disposition);
        Assert.Equal(new FrameOrderingStatistics(1, 0, 0, 1, 0), s.GetOrderingStatistics()["camera:1"]);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 1)]
    [InlineData(1, 5)]
    [InlineData(5, 0)]
    public async Task Worker_ReversedInferenceCompletion_DiscardsLateResult(
        int olderFaceCount, int newerFaceCount)
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Camera A", 1);
        using var delayed = new ControlledDetector(olderFaceCount);
        Task old = Task.Run(() => fixture.Process(Frame("camera:1", "Camera A", 1, 1), delayed));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Process(Frame("camera:1", "Camera A", 1, 2), new ImmediateDetector(newerFaceCount));
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new FrameOrderingStatistics(1, 1, 0, 0, 0),
                fixture.Stabilizer.GetOrderingStatistics()["camera:1"]);
        }
        finally
        {
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Worker_BlockedCameraDoesNotBlockIndependentCamera()
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Same display name", 1);
        fixture.Register("camera:2", "Same display name", 2);
        using var delayed = new ControlledDetector(5);
        Task old = Task.Run(() => fixture.Process(Frame("camera:1", "Same display name", 1, 1), delayed));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Process(Frame("camera:2", "Same display name", 2, 1), new ImmediateDetector(1))
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(old.IsCompleted);
            Assert.Equal(1, fixture.Stabilizer.GetOrderingStatistics()["camera:2"].Applied);
        }
        finally
        {
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, fixture.Stabilizer.GetOrderingStatistics()["camera:1"].Applied);
    }

    [Fact]
    public async Task Worker_ReconfigurationDuringInference_FencesOldEpochAfterInference()
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Camera A", 1);
        using var delayed = new ControlledDetector(5);
        Task old = Task.Run(() => fixture.Process(Frame("camera:1", "Camera A", 1, 10), delayed));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Retire("camera:1", 1);
            fixture.Register("camera:1", "Renamed Camera", 2);
            await fixture.Process(Frame("camera:1", "Renamed Camera", 2, 1), new ImmediateDetector(1));
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new FrameOrderingStatistics(1, 0, 1, 0, 0),
                fixture.Stabilizer.GetOrderingStatistics()["camera:1"]);
            // Queued old frames are also counted when rejected before detection.
            await fixture.Process(Frame("camera:1", "Camera A", 1, 11), new NeverDetector());
            Assert.Equal(2, fixture.Stabilizer.GetOrderingStatistics()["camera:1"].InactiveEpochResults);
        }
        finally
        {
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Worker_CancellationDuringInference_DoesNotAdvanceState()
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Camera A", 1);
        using var shutdown = new CancellationTokenSource();
        using var delayed = new ControlledDetector(5);
        Task old = Task.Run(() => fixture.Process(Frame("camera:1", "Camera A", 1, 1), delayed, shutdown.Token));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            shutdown.Cancel();
            fixture.Retire("camera:1", 1);
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Process(Frame("camera:1", "Camera A", 1, 2), new NeverDetector(), shutdown.Token);
            Assert.Equal(new FrameOrderingStatistics(0, 0, 0, 2, 0),
                fixture.Stabilizer.GetOrderingStatistics()["camera:1"]);
        }
        finally
        {
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Worker_ShutdownRetiresAllEpochsAndAccountsForQueuedFrames()
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Camera A", 1);
        fixture.Register("camera:2", "Camera B", 2);
        using var delayed = new ControlledDetector(5);
        Task old = Task.Run(() => fixture.Process(Frame("camera:1", "Camera A", 1, 1), delayed));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.Queue.Writer.TryWrite(Frame("camera:1", "Camera A", 1, 2)));
            Assert.True(fixture.Queue.Writer.TryWrite(Frame("camera:2", "Camera B", 2, 1)));
            // Invoke the real shutdown lifecycle without starting any host or producer.
            await fixture.StopAllPipelines().WaitAsync(TimeSpan.FromSeconds(5));
            fixture.AssertAllPipelinesStopped();
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.DiscardQueuedFrames();
            fixture.DiscardQueuedFrames(); // an empty drain must not double-count
            Assert.False(fixture.Queue.Reader.TryRead(out _));
            Assert.Equal(new FrameOrderingStatistics(0, 0, 1, 1, 0),
                fixture.Stabilizer.GetOrderingStatistics()["camera:1"]);
            Assert.Equal(new FrameOrderingStatistics(0, 0, 0, 1, 0),
                fixture.Stabilizer.GetOrderingStatistics()["camera:2"]);
        }
        finally
        {
            delayed.Release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Worker_QueueOverflowIsCountedWithoutAdvancingRecognition()
    {
        using var fixture = new WorkerFixture();
        fixture.Register("camera:1", "Camera A", 1);
        for (int sequence = 1; sequence <= 10; sequence++)
            Assert.True(fixture.Queue.Writer.TryWrite(Frame("camera:1", "Camera A", 1, sequence)));
        Assert.Equal(new FrameOrderingStatistics(0, 0, 0, 0, 2),
            fixture.Stabilizer.GetOrderingStatistics()["camera:1"]);
        Assert.True(fixture.Queue.Reader.TryRead(out var first));
        Assert.Equal(3, first.CaptureSequence);
    }

    private static StabilizedFrame Apply(RecognitionStabilizer s, string key, long epoch,
        long sequence, DateTime time, int personId) => s.Apply("Camera", time, Faces(1),
            Matches(1, personId), new[] { true }, true, new(key, epoch, sequence));

    private static CameraFrameTask Frame(string key, string name, long epoch, long sequence) =>
        new(name, "Entry", "Face", Array.Empty<byte>(), T0,
            RuntimeKey: key, PipelineGeneration: epoch, CaptureSequence: sequence);

    private sealed class ImmediateDetector(int count) : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] _) => Faces(count);
    }

    private sealed class NeverDetector : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] _) =>
            throw new InvalidOperationException("Discarded frame must not reach detection.");
    }

    private sealed class ControlledDetector(int count) : IFaceDetector, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public CoreFaceDetection[] Detect(byte[] _)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Test did not release inference.");
            return Faces(count);
        }
        public void Dispose() => Release.Dispose();
    }

    // Exercise the real ProcessFrameAsync without ExecuteAsync/host startup.
    // No native AI, camera adapter, database connection, filesystem writes,
    // SignalR connection, notification delivery or relay is created by this fixture.
    private sealed class WorkerFixture : IDisposable
    {
        public RecognitionStabilizer Stabilizer { get; } = CreateStabilizer();
        private readonly CameraWorker _worker;
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly List<CancellationTokenSource> _sessions = new();
        private static readonly Type WorkerType = typeof(CameraWorker);
        private static readonly BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        public Channel<CameraFrameTask> Queue =>
            (Channel<CameraFrameTask>)WorkerType.GetField("_channel", PrivateInstance)!.GetValue(_worker)!;
        private IDictionary Pipelines =>
            (IDictionary)WorkerType.GetField("_cameraPipelines", PrivateInstance)!.GetValue(_worker)!;

        public WorkerFixture()
        {
            var recognition = Options.Create(new RecognitionSettings
            {
                ClipsEnabled = false, LivenessEnabled = false, AnprPaddleShadowWriteAudit = false,
                DatabasePath = Path.Combine(Path.GetTempPath(), "CampusGuard-P1-unused", "unused.db")
            });
            var db = new MockFaceDatabase();
            var alerts = Options.Create(new AlertSettings());
            _worker = new CameraWorker(NullLogger<CameraWorker>.Instance, _services, new NeverMediator(),
                db, new MockFaceEmbedder(), new MockFaceGallery(db), Stabilizer,
                new ClipService(NullLogger<ClipService>.Instance, recognition),
                new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance, recognition, db),
                new AnprShadowAuditWriter(recognition, NullLogger<AnprShadowAuditWriter>.Instance),
                Options.Create(new CameraSettings()), Options.Create(new MultiCameraSettings()), recognition,
                new LiveEventBroadcaster(NullLogger<LiveEventBroadcaster>.Instance, Options.Create(new BroadcastSettings())),
                new AlertNotificationService(NullLogger<AlertNotificationService>.Instance, db, new NeverNotification(), alerts),
                new MockLivenessDetector());
        }

        public void Register(string key, string name, long epoch)
        {
            var cancellation = new CancellationTokenSource();
            _sessions.Add(cancellation);
            var sessionType = WorkerType.GetNestedType("CameraPipelineSession", BindingFlags.NonPublic)!;
            Pipelines[key] = Activator.CreateInstance(sessionType,
                new CameraConfig { Id = int.Parse(key["camera:".Length..]), Name = name }, epoch, cancellation)!;
            Stabilizer.BeginCameraEpoch(key, epoch);
        }

        public void Retire(string key, long epoch)
        {
            Stabilizer.EndCameraEpoch(key, epoch);
            Pipelines.Remove(key);
        }

        public Task StopAllPipelines() =>
            (Task)WorkerType.GetMethod("StopAllCameraPipelinesAsync", PrivateInstance)!.Invoke(_worker, null)!;

        public void AssertAllPipelinesStopped()
        {
            Assert.Empty(Pipelines);
            Assert.All(_sessions, cancellation => Assert.True(cancellation.IsCancellationRequested));
        }

        public void DiscardQueuedFrames() =>
            WorkerType.GetMethod("DiscardQueuedFramesOnShutdown", PrivateInstance)!.Invoke(_worker, null);

        public Task Process(CameraFrameTask frame, IFaceDetector detector, CancellationToken token = default) =>
            (Task)WorkerType.GetMethod("ProcessFrameAsync", PrivateInstance)!.Invoke(_worker,
                new object?[] { frame, detector, new MockFaceAligner(), null, token })!;

        public void Dispose()
        {
            _worker.Dispose();
            foreach (var session in _sessions) session.Dispose();
            _services.Dispose();
        }
    }

    private sealed class NeverMediator : IMediator
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Ordering tests must not persist or actuate.");
    }

    private sealed class NeverNotification : INotificationChannel
    {
        public string Name => "Disabled test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Ordering tests must not send notifications.");
    }

    private static RecognitionStabilizer CreateStabilizer() => new(Options.Create(
        new RecognitionSettings { KnownConfirmFrames = 100, IdentityHoldSeconds = 2 }));

    private static CoreFaceDetection[] Faces(int count) => Enumerable.Range(0, count)
        .Select(i => new CoreFaceDetection
        {
            Box = new FaceRect(100 + i * 200, 100, 120, 120),
            Score = 0.99f
        }).ToArray();

    private static FaceMatch?[] Matches(int count, int firstPersonId) => Enumerable.Range(0, count)
        .Select(i => (FaceMatch?)new FaceMatch(firstPersonId + i, $"Person {firstPersonId + i}",
            0.9, true, PersonCategory.Normal)).ToArray();
}
