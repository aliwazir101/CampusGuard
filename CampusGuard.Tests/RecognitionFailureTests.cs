using System.Collections;
using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.VisionWorker.Plates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static readonly DateTime T0 = new(2026, 10, 23, 10, 0, 0, DateTimeKind.Utc);
    private const string Camera = "P2-isolated-camera";

    [Theory]
    [InlineData("null")]
    [InlineData("throw")]
    [InlineData("empty")]
    [InlineData("zero")]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("dimension")]
    [InlineData("unavailable")]
    [InlineData("alignment-empty")]
    [InlineData("alignment-throw")]
    public async Task FailedRecognitionCannotCreateUnknownEventOrViolation(string mode)
    {
        using var f = new Fixture();
        f.Embedder.Mode = mode;
        f.Aligner.Mode = mode;
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        Assert.DoesNotContain(f.Db.GetRecentAlerts(1000), a => a.AccessLogId.HasValue && a.AlertSource == Camera);
        Assert.Empty(Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public void GalleryMustDistinguishUnloadedFromHealthyEmpty()
    {
        using var f = new Fixture();
        var gallery = f.RealGallery(f.EnrollRoot);
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
        gallery.Load();
        Assert.False(gallery.Match(Vector()).IsMatch);
    }

    [Fact]
    public void GalleryMissingDirectoryIsNotHealthyEmpty()
    {
        using var f = new Fixture();
        var gallery = f.RealGallery(Path.Combine(f.Root, "does-not-exist"));
        gallery.Load();
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
    }

    [Fact]
    public void GalleryPersonReadFailureIsNotHealthyEmpty()
    {
        using var f = new Fixture();
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db;
        proxy.Inner = f.Db;
        proxy.FailMethod = nameof(IFaceDatabase.GetPersons);
        var gallery = f.RealGallery(f.EnrollRoot, db);
        gallery.Load();
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
    }

    [Fact]
    public async Task HealthyUnknownStillUsesProductionEventAndViolationPath()
    {
        using var f = new Fixture();
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        var command = Assert.Single(f.Mediator.Commands);
        Assert.False(command.IsMatch);
        Assert.Contains(f.Db.GetRecentAlerts(1000), a => a.AccessLogId.HasValue && a.AlertSource == Camera);
        Assert.NotEmpty(Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task HealthyKnownStillUsesProductionDecisionPath()
    {
        using var f = new Fixture();
        f.Known();
        await f.Process(1, T0);
        Assert.Empty(f.Mediator.Commands);
        await f.Process(2, T0.AddMilliseconds(100));
        var command = Assert.Single(f.Mediator.Commands);
        Assert.True(command.IsMatch);
        Assert.Equal(f.PersonId, command.PersonId);
    }

    [Fact]
    public async Task FailureBreaksKnownConfirmationAndRecoveryRequiresNewFrames()
    {
        using var f = new Fixture();
        f.Known();
        await f.Process(1, T0);
        f.Embedder.Mode = "null";
        await f.Process(2, T0.AddMilliseconds(100));
        f.Embedder.Mode = "healthy";
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(300));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task FailureAfterKnownDoesNotRefreshHoldOrPreventFreshUnknownEvidence()
    {
        using var f = new Fixture();
        f.Known();
        await f.Process(1, T0);
        f.Embedder.Mode = "throw";
        await f.Process(2, T0.AddMilliseconds(100));
        f.Embedder.Mode = "healthy";
        f.Gallery.Result = new(null, "Unknown", .1, false, PersonCategory.Normal);
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.Contains("Unknown", f.Logger.Entries.Last());
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(500));
        Assert.False(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task UnknownDwellRestartsAtFirstValidRecoveryFrame()
    {
        using var f = new Fixture();
        await f.Process(1, T0);
        f.Embedder.Mode = "null";
        await f.Process(2, T0.AddMilliseconds(150));
        f.Embedder.Mode = "healthy";
        await f.Process(3, T0.AddMilliseconds(300));
        await f.Process(4, T0.AddMilliseconds(450));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(5, T0.AddMilliseconds(600));
        Assert.False(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task RepeatedFailuresAndRapidFlappingHaveBoundedHealthNotifications()
    {
        using var f = new Fixture();
        f.Embedder.Mode = "throw";
        for (int i = 1; i <= 100; i++) await f.Process(i, T0.AddMilliseconds(i));
        Assert.Empty(f.Mediator.Commands);
        Assert.False(f.Health().IsOnline);
        Assert.Single(f.HealthAlerts());
        Assert.Single(f.Logger.Entries, x => x.Contains("recognition degraded"));
        Assert.DoesNotContain(f.Logger.Entries, x => x.Contains("sensitive-test-sentinel"));
        f.Embedder.Mode = "healthy";
        await f.Process(101, T0.AddMilliseconds(101));
        Assert.True(f.CurrentHealth());
        Assert.Equal(2, f.HealthAlerts().Count());
        for (int i = 102; i < 122; i++)
        {
            f.Embedder.Mode = i % 2 == 0 ? "null" : "healthy";
            await f.Process(i, T0.AddMilliseconds(i));
        }
        Assert.Equal(2, f.HealthAlerts().Count());
        Assert.Empty(f.Mediator.Commands);
    }

    [Fact]
    public async Task QualityRejectionIsNotUnknownOrInferenceFailure()
    {
        using var f = new Fixture();
        f.Settings.MinAlignedSharpness = 100; // uniform disposable frame has no sharp edges
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        Assert.Empty(f.HealthAlerts());
        Assert.Contains(f.Logger.Entries, x => x.Contains("Low quality"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("nan")]
    [InlineData("known-without-id")]
    [InlineData("unknown-with-id")]
    [InlineData("throw")]
    [InlineData("unavailable")]
    public async Task InvalidOrUnavailableGalleryCannotProduceEvents(string mode)
    {
        using var f = new Fixture();
        f.Gallery.Result = mode switch
        {
            "null" => null!,
            "nan" => new(null, "Unknown", double.NaN, false, PersonCategory.Normal),
            "known-without-id" => new(null, "Person", .9, true, PersonCategory.Normal),
            "unknown-with-id" => new(f.PersonId, "Unknown", .1, false, PersonCategory.Normal),
            _ => f.Gallery.Result
        };
        f.Gallery.ThrowMatch = mode == "throw";
        if (mode == "unavailable") f.Gallery.LoadState = GalleryLoadState.Failed;
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        Assert.False(f.Health().IsOnline);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MissingAndCorruptModelsFailClosedWithDisposableAssets(bool detectorModel, bool corrupt)
    {
        using var f = new Fixture();
        string asset = Path.Combine(f.Root, "isolated-model.onnx");
        if (corrupt) File.WriteAllBytes(asset, new byte[] { 1, 2, 3, 4 });
        using var embedder = new OpenCvFaceEmbedder(asset);
        using var detector = new OpenCvFaceDetector(asset);
        if (!detectorModel) f.UseEmbedder(embedder);
        await f.Process(1, T0, detector: detectorModel ? detector : null);
        await f.Process(2, T0.AddMilliseconds(300), detector: detectorModel ? detector : null);
        Assert.Empty(f.Mediator.Commands);
        Assert.False(f.Health().IsOnline);
        Assert.Single(f.HealthAlerts());
    }

    [Fact]
    public async Task FailedRealGalleryDisablesWorkerAndEmptyReloadRecovers()
    {
        using var f = new Fixture();
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db;
        proxy.Inner = f.Db; proxy.Available = false;
        var gallery = f.RealGallery(f.EnrollRoot, db);
        f.UseGallery(gallery);
        f.LoadGallery();
        Assert.Equal(GalleryLoadState.Failed, gallery.LoadState);
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        proxy.Available = true;
        f.LoadGallery();
        Assert.Equal(GalleryLoadState.Empty, gallery.LoadState);
        Assert.Equal(0, gallery.TemplateCount);
        await f.Process(3, T0.AddMilliseconds(600));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(900));
        Assert.False(Assert.Single(f.Mediator.Commands).IsMatch);
        Assert.True(f.CurrentHealth());
    }

    [Fact]
    public async Task GalleryLoadExceptionIsContainedAndRequiresSuccessfulReload()
    {
        using var f = new Fixture();
        f.Gallery.ThrowLoad = true;
        f.LoadGallery();
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        Assert.False(f.Health().IsOnline);
        Assert.DoesNotContain(f.Logger.Entries, x => x.Contains("sensitive-test-sentinel"));
        f.Gallery.ThrowLoad = false;
        f.LoadGallery();
        await f.Process(3, T0.AddMilliseconds(600));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(900));
        Assert.Single(f.Mediator.Commands);
    }

    [Fact]
    public void FailedReloadRetainsButDisablesLastGoodSnapshot()
    {
        using var f = new Fixture();
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(folder);
        string photo = Path.Combine(folder, "photo.jpg");
        File.WriteAllBytes(photo, new byte[] { 1 }); // fake detector/aligner/embedder, no decoding
        var gallery = f.RealGallery(f.EnrollRoot);
        gallery.Load();
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
        File.WriteAllBytes(photo, new byte[] { 2 }); // invalidate cache without changing real assets
        f.Embedder.Mode = "throw";
        gallery.Load();
        Assert.Equal(GalleryLoadState.Failed, gallery.LoadState);
        Assert.Equal(1, gallery.TemplateCount); // retained for diagnostics, NOT served
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
        f.Embedder.Mode = "healthy";
        gallery.Load();
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
    }

    [Fact]
    public async Task UnavailableFramesStillHonorSequenceEpochAndCancellation()
    {
        using var f = new Fixture();
        f.Embedder.Mode = "null";
        await f.Process(20, T0);
        f.Embedder.Mode = "healthy"; f.Known();
        await f.Process(19, T0.AddMilliseconds(100)); // late valid result must not undo failure
        f.Register(2);
        await f.Process(21, T0.AddMilliseconds(200), epoch: 1);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await f.Process(1, T0.AddMilliseconds(300), epoch: 2, token: cancelled.Token);
        await f.Process(1, T0.AddMilliseconds(400), epoch: 2);
        Assert.Empty(f.Mediator.Commands);
        await f.Process(2, T0.AddMilliseconds(500), epoch: 2);
        Assert.Single(f.Mediator.Commands);
        Assert.Equal(new FrameOrderingStatistics(3, 1, 1, 1, 0), f.Stabilizer.GetOrderingStatistics()["camera:1"]);
    }

    [Fact]
    public async Task LateFailedInferenceCannotClearNewerValidConfirmationOrHealth()
    {
        using var f = new Fixture(); f.Known();
        using var detector = new DelayedDetector();
        Task older = Task.Run(() => f.Process(1, T0, detector: detector));
        try
        {
            await detector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await f.Process(2, T0.AddMilliseconds(100));
            f.Embedder.Mode = "null";
            detector.Release.Set();
            await older.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(f.CurrentHealth());
            Assert.Empty(f.HealthAlerts());
            f.Embedder.Mode = "healthy";
            await f.Process(3, T0.AddMilliseconds(200));
            Assert.Single(f.Mediator.Commands);
            Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].StaleResults);
        }
        finally { detector.Release.Set(); await older.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task FailedFaceCannotCompletePendingCardCorrelation()
    {
        using var f = new Fixture();
        f.Settings.LivenessEnabled = true;
        f.Db.SaveCamera(new CameraDevice { Id = f.Db.GetCameras().Single(c => c.Name == Camera).Id,
            Name = Camera, Enabled = true, Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification, AssociatedAccessPointId = "P2-reader" });
        var card = await f.Handler.Handle(new RecordAccessEventCommand(f.PersonId, null, "P2-reader", 1,
            true, "Entry", true, 1, PersonCategory.Normal, null,
            EventClassification: EventClassification.Access, FaceVerificationRequired: true,
            CredentialReference: "P2-card", CorrelationReplayKey: "P2-replay"), default);
        f.Known();
        await f.Process(1, T0);
        f.Embedder.Mode = "null";
        await f.Process(2, T0.AddMilliseconds(100));
        Assert.Equal(AccessCorrelationState.AwaitingFace, f.Db.GetAccessCorrelation(card.Id)!.State);
        Assert.Empty(f.Mediator.Commands);
        f.Embedder.Mode = "healthy";
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.Equal(AccessCorrelationState.AwaitingFace, f.Db.GetAccessCorrelation(card.Id)!.State);
        await f.Process(4, T0.AddMilliseconds(300));
        Assert.Equal(AccessCorrelationState.Granted, f.Db.GetAccessCorrelation(card.Id)!.State);
    }

    private sealed class DelayedDetector : IFaceDetector, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public CoreFaceDetection[] Detect(byte[] bytes)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return new Detector().Detect(bytes);
        }
        public void Dispose() => Release.Dispose();
    }

    [Fact]
    public async Task NoFaceOrLowQualityAfterFailureCannotDeclareRecovery()
    {
        using var f = new Fixture();
        f.Embedder.Mode = "null";
        await f.Process(1, T0);
        f.Embedder.Mode = "healthy";
        await f.Process(2, T0.AddMilliseconds(100), detector: new EmptyDetector());
        f.Settings.MinAlignedSharpness = 100;
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.False(f.Health().IsOnline);
        Assert.Single(f.HealthAlerts());
        f.Settings.MinAlignedSharpness = 0;
        await f.Process(4, T0.AddMilliseconds(300));
        Assert.True(f.CurrentHealth());
        await f.Process(5, T0.AddMilliseconds(400));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(6, T0.AddMilliseconds(600));
        Assert.Single(f.Mediator.Commands);
    }

    private sealed class EmptyDetector : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] bytes) => Array.Empty<CoreFaceDetection>();
    }

    [Fact]
    public async Task PartialInferenceFailureSuppressesAllEvidenceFromThatFrame()
    {
        using var f = new Fixture(); f.Known();
        f.Settings.KnownConfirmFrames = 1;
        f.Embedder.FailOnCall = 2;
        await f.Process(1, T0, detector: new FixedDetector(new[] { FaceAt(50, .99f), FaceAt(200, .99f) }));
        Assert.Empty(f.Mediator.Commands);
        Assert.Empty(Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories));
        Assert.False(f.Health().IsOnline);
    }

    [Fact]
    public async Task EachRecoveryTrackNeedsItsOwnFreshValidEvidence()
    {
        using var f = new Fixture();
        f.Embedder.Mode = "null";
        await f.Process(1, T0);
        f.Embedder.Mode = "healthy";
        var mixed = new FixedDetector(new[] { FaceAt(50, .99f), FaceAt(200, .1f) });
        await f.Process(2, T0.AddMilliseconds(100), detector: mixed);
        await f.Process(3, T0.AddMilliseconds(200), detector: mixed);
        var second = new FixedDetector(new[] { FaceAt(200, .99f) });
        await f.Process(4, T0.AddMilliseconds(300), detector: second);
        await f.Process(5, T0.AddMilliseconds(400), detector: second);
        Assert.Empty(f.Mediator.Commands);
        await f.Process(6, T0.AddMilliseconds(600), detector: second);
        Assert.Single(f.Mediator.Commands);
    }

    private static CoreFaceDetection FaceAt(int x, float score) =>
        new() { Box = new FaceRect(x, 50, 120, 120), Score = score };
    private sealed class FixedDetector(CoreFaceDetection[] faces) : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] bytes) => faces;
    }

    private static float[] Vector()
    {
        var result = new float[128];
        result[0] = 1;
        return result;
    }

    public class FaultDatabase : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public string? FailMethod { get; set; }
        public bool Available { get; set; } = true;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "get_IsAvailable") return Available;
            if (method.Name == FailMethod) throw new InvalidOperationException("sensitive-test-sentinel");
            return method.Invoke(Inner, args);
        }
    }

    private sealed class Embedder : IFaceEmbedder
    {
        public string Mode { get; set; } = "healthy";
        public bool IsAvailable => Mode != "unavailable";
        public int EmbeddingDimensions => 128;
        public int FailOnCall { get; set; }
        private int _calls;
        public float[]? GetEmbedding(byte[] bytes)
        {
            if (++_calls == FailOnCall) throw new InvalidOperationException("sensitive-test-sentinel");
            return Mode switch
            {
            "null" or "unavailable" => null,
            "throw" => throw new InvalidOperationException("sensitive-test-sentinel"),
            "empty" => Array.Empty<float>(),
            "zero" => new float[128],
            "nan" => Enumerable.Repeat(float.NaN, 128).ToArray(),
            "infinity" => Enumerable.Repeat(float.PositiveInfinity, 128).ToArray(),
            "dimension" => new float[] { 1, 0 },
                _ => Vector()
            };
        }
    }

    private sealed class Aligner : IFaceAligner
    {
        public string Mode { get; set; } = "healthy";
        public byte[] AlignAndCrop(byte[] bytes, CoreFaceDetection face) => Mode switch
        {
            "alignment-empty" => Array.Empty<byte>(),
            "alignment-throw" => throw new InvalidOperationException("sensitive-test-sentinel"),
            _ => bytes
        };
    }

    private sealed class Detector : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] bytes) => new[]
        {
            new CoreFaceDetection { Box = new FaceRect(50, 50, 120, 120), Score = .99f }
        };
    }

    private sealed class Gallery : IFaceGallery
    {
        public GalleryLoadState LoadState { get; set; } = GalleryLoadState.Ready;
        public FaceMatch Result { get; set; } = new(null, "Unknown", .1, false, PersonCategory.Normal);
        public bool ThrowMatch { get; set; }
        public bool ThrowLoad { get; set; }
        public int LoadCalls { get; private set; }
        public Action? BeforeLoad { get; set; }
        public void Load() { LoadCalls++; BeforeLoad?.Invoke(); if (ThrowLoad) throw new InvalidOperationException("sensitive-test-sentinel"); }
        public FaceMatch Match(float[] embedding) => ThrowMatch
            ? throw new InvalidOperationException("sensitive-test-sentinel") : Result;
    }

    private sealed class RecordingMediator(RecordAccessEventCommandHandler handler) : IMediator
    {
        public List<RecordAccessEventCommand> Commands { get; } = new();
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var command = Assert.IsType<RecordAccessEventCommand>(request);
            Commands.Add(command);
            return (TResponse)(object)await handler.Handle(command, cancellationToken);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add(formatter(state, exception) + exception);
    }

    // Real worker -> stabilizer -> mediator -> RecordAccessEventCommandHandler,
    // with in-memory persistence and no hardware adapters, host or connections.
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = TestTempRoot.NewDirectory("P2");
        public string EnrollRoot => Path.Combine(Root, "enroll");
        public MockFaceDatabase Db { get; } = new();
        public Embedder Embedder { get; } = new();
        public Aligner Aligner { get; } = new();
        public Gallery Gallery { get; } = new();
        public RecordingLogger<CameraWorker> Logger { get; } = new();
        public RecordingMediator Mediator { get; }
        public RecordAccessEventCommandHandler Handler { get; }
        public RecognitionStabilizer Stabilizer { get; }
        public RecognitionSettings Settings { get; }
        public CameraWorker Worker { get; }
        public int PersonId { get; }
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly List<CancellationTokenSource> _sessions = new();
        private readonly byte[] _frame;
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        public Fixture(IFaceGallery? gallery = null, IFaceEmbedder? embedder = null)
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(EnrollRoot);
            using var mat = new Mat(320, 320, MatType.CV_8UC3, Scalar.All(80));
            _frame = mat.ToBytes(".jpg");
            PersonId = Db.SavePerson(new Person { Name = "P2 Test", RegistrationNo = "P2", Status = "Active" });
            foreach (var demo in Db.GetPersons().Where(p => p.Id != PersonId).ToArray()) Db.DeletePerson(demo.Id);
            int area = Db.SaveRestrictedArea(new RestrictedArea { Name = "P2 area", Enabled = true });
            Db.SaveCamera(new CameraDevice { Name = Camera, Enabled = true, Purpose = "Face",
                OperationalPurpose = CameraOperationalPurpose.RestrictedArea, RestrictedAreaId = area });
            Settings = new RecognitionSettings { Enabled = true, KnownConfirmFrames = 2, UnknownConfirmSeconds = .2,
                EventCooldownSeconds = 30, MinAlignedSharpness = 0, ClipsEnabled = false, LivenessEnabled = false,
                SaveUnknownSnapshots = true, SaveMatchSnapshots = true, AnprPaddleShadowWriteAudit = false,
                DatabasePath = Path.Combine(Root, "unused.db") };
            var options = Options.Create(Settings);
            Stabilizer = new RecognitionStabilizer(options);
            Handler = new RecordAccessEventCommandHandler(Db, new MockHardwareRegistry(), NullLogger<RecordAccessEventCommandHandler>.Instance);
            Mediator = new RecordingMediator(Handler);
            Worker = new CameraWorker(Logger, _services, Mediator, Db, embedder ?? Embedder, gallery ?? Gallery, Stabilizer,
                new ClipService(NullLogger<ClipService>.Instance, options),
                new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance, options, Db),
                new AnprShadowAuditWriter(options, NullLogger<AnprShadowAuditWriter>.Instance),
                Options.Create(new CameraSettings()), Options.Create(new MultiCameraSettings()), options,
                new LiveEventBroadcaster(NullLogger<LiveEventBroadcaster>.Instance, Options.Create(new BroadcastSettings())),
                new AlertNotificationService(NullLogger<AlertNotificationService>.Instance, Db, new NoNotifications(), Options.Create(new AlertSettings())),
                new ValidLiveness());
            typeof(CameraWorker).GetField("_recognitionActive", Private)!.SetValue(Worker, true);
            Register(1);
        }

        public void Register(long epoch, int cameraId = 1)
        {
            var cancellation = new CancellationTokenSource(); _sessions.Add(cancellation);
            var type = typeof(CameraWorker).GetNestedType("CameraPipelineSession", BindingFlags.NonPublic)!;
            var pipelines = (IDictionary)typeof(CameraWorker).GetField("_cameraPipelines", Private)!.GetValue(Worker)!;
            pipelines[$"camera:{cameraId}"] = Activator.CreateInstance(type, new CameraConfig { Id = cameraId, Name = Camera }, epoch, cancellation)!;
            Stabilizer.BeginCameraEpoch($"camera:{cameraId}", epoch);
        }

        public Task Process(long sequence, DateTime time, long epoch = 1, CancellationToken token = default, IFaceDetector? detector = null, int cameraId = 1) =>
            (Task)typeof(CameraWorker).GetMethod("ProcessFrameAsync", Private)!.Invoke(Worker, new object?[]
            {
                new CameraFrameTask(Camera, "Entry", "Face", _frame, time, CameraOperationalPurpose.RestrictedArea,
                    RuntimeKey: $"camera:{cameraId}", PipelineGeneration: epoch, CaptureSequence: sequence),
                detector ?? new Detector(), Aligner, null, token
            })!;

        public void Known() => Gallery.Result = new(PersonId, "P2 Test", .9, true, PersonCategory.Normal);
        public bool CurrentHealth(string key = "camera:1")
        {
            var statuses = (IDictionary)typeof(CameraWorker).GetField("_recognitionHealth", Private)!.GetValue(Worker)!;
            var status = statuses[key]!;
            return (bool)status.GetType().GetField("Healthy")!.GetValue(status)!;
        }
        public DeviceHealth Health() => Assert.Single(Db.GetDeviceHealths(), h => h.DeviceId == "__recognition:camera:1__");
        public IEnumerable<Alert> HealthAlerts() => Db.GetRecentAlerts(1000).Where(a => a.AlertSource == "Recognition health");
        public void UseGallery(IFaceGallery gallery) => typeof(CameraWorker).GetField("_gallery", Private)!.SetValue(Worker, gallery);
        public void UseEmbedder(IFaceEmbedder embedder) => typeof(CameraWorker).GetField("_embedder", Private)!.SetValue(Worker, embedder);
        public void LoadGallery() => typeof(CameraWorker).GetMethod("LoadFaceGallery", Private)!.Invoke(Worker, null);

        public OpenCvFaceGallery RealGallery(string root, IFaceDatabase? db = null) => new(
            NullLogger<OpenCvFaceGallery>.Instance, new Detector(), Aligner, Embedder, db ?? Db,
            Options.Create(new RecognitionOptions { EnrollPath = root }));

        public void Dispose()
        {
            Worker.Dispose();
            foreach (var session in _sessions) session.Dispose();
            _services.Dispose();
            // HOUSE-1: the evidence is synthetic and test-owned. Remove it, and any
            // "<root>-..." sibling a test moved out of the enrollment root.
            TestTempRoot.TryDelete(Root, includeSiblings: true);
        }
    }

    private sealed class ValidLiveness : ILivenessDetector
    {
        public bool IsAvailable => true;
        public Task<LivenessResult> VerifyLivenessAsync(byte[] bytes, CoreFaceDetection face) =>
            Task.FromResult(new LivenessResult(true, 1));
    }

    private sealed class NoNotifications : INotificationChannel
    {
        public string Name => "Disabled P2 test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Test must not send notifications.");
    }
}
