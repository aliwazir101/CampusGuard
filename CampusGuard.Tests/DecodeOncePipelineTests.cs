using System.Collections;
using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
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

namespace CampusGuard.Tests;

/// <summary>
/// PERF-1 pipeline contracts through the real CameraWorker.ProcessFrameAsync:
///  - the per-camera detection cap reaches the detector (default 0 = full);
///  - alignment and liveness receive the FULL-RESOLUTION decoded frame and a
///    box in frame coordinates (no per-stage JPEG decode);
///  - exactly one JPEG decode per processed face frame, event frames included;
///  - the shared frame Mat is alive for every awaited stage and disposed when
///    ProcessFrameAsync returns (the decode-once ownership rule);
///  - byte[]-only (mock) implementations keep the legacy path.
/// Synthetic 1280x720 frames, fake AI, in-memory database.
/// </summary>
public sealed class DecodeOncePipelineTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
    private const string Camera = "PERF1-office";

    [Fact]
    public async Task DetectionCap_DefaultsToFullResolution_AndPerCameraOverrideReachesTheDetector()
    {
        using (var f = new Fixture())
        {
            await f.Process(1, T0);
            Assert.Equal(0, f.Detector.LastMaxSide);
            Assert.Equal(1, f.Detector.MatCalls);
            Assert.Equal(0, f.Detector.ByteCalls);
        }

        using (var f = new Fixture(s => s.CameraFaceDetectionMaxSidePx[Camera.ToUpperInvariant()] = 960))
        {
            await f.Process(1, T0);
            Assert.Equal(960, f.Detector.LastMaxSide);
        }

        using (var f = new Fixture(s => { s.FaceDetectionMaxSidePx = 640; s.CameraFaceDetectionMaxSidePx["another camera"] = 320; }))
        {
            await f.Process(1, T0);
            Assert.Equal(640, f.Detector.LastMaxSide);
        }
    }

    [Fact]
    public async Task DetectionCap_ById_WinsOverTheNameEntry_WhenTheFrameCarriesTheCameraId()
    {
        // OPS-2 (D20): the producer stamps Cameras.Id on every frame task.
        using (var f = new Fixture(s => { s.FaceDetectionMaxSidePx = 1280; s.CameraFaceDetectionMaxSidePx[Camera] = 960; s.CameraFaceDetectionMaxSidePxById["1"] = 640; }))
        {
            await f.Process(1, T0, cameraId: 1);
            Assert.Equal(640, f.Detector.LastMaxSide);
        }

        using (var f = new Fixture(s => { s.FaceDetectionMaxSidePx = 1280; s.CameraFaceDetectionMaxSidePx[Camera] = 960; s.CameraFaceDetectionMaxSidePxById["1"] = 640; }))
        {
            await f.Process(1, T0, cameraId: 2);   // another camera's Id entry: the name entry applies
            Assert.Equal(960, f.Detector.LastMaxSide);
        }

        using (var f = new Fixture(s => { s.FaceDetectionMaxSidePx = 1280; s.CameraFaceDetectionMaxSidePxById["1"] = 0; }))
        {
            await f.Process(1, T0, cameraId: 1);   // 0 = full resolution for this camera only
            Assert.Equal(0, f.Detector.LastMaxSide);
        }
    }

    [Theory]
    [InlineData(0.6, 0.7f, true)]    // a valid setting is the gate
    [InlineData(0.6, 0.55f, false)]
    [InlineData(0.3, 0.7f, false)]   // below 0.5: the gate is 0.8, as YuNet's threshold is
    [InlineData(1.5, 0.85f, true)]   // above 0.99: likewise 0.8
    [InlineData(0.8, 0.8f, true)]    // a face YuNet keeps at 0.8 also passes the gate
    public async Task QualityGate_UsesTheValidatedMinDetectionScore(double configured, float score, bool reachesAlignment)
    {
        // OPS-2 (D19): YuNet (DI) and the gate both use FaceDetectionThreshold.From(MinDetectionScore).
        using var f = new Fixture(s => s.MinDetectionScore = configured);
        f.Detector.Score = score;

        await f.Process(1, T0);

        Assert.Equal(reachesAlignment ? 1 : 0, f.Aligner.MatCalls);
    }

    [Fact]
    public async Task InvalidCap_FallsBackToFullResolution()
    {
        using var f = new Fixture(s => { s.FaceDetectionMaxSidePx = -1; s.CameraFaceDetectionMaxSidePx[Camera] = 100; });
        await f.Process(1, T0);
        Assert.Equal(0, f.Detector.LastMaxSide);
    }

    [Fact]
    public async Task Alignment_ReceivesTheFullResolutionFrameAndFrameCoordinates_WhenDetectionIsDownscaled()
    {
        using var f = new Fixture(s => s.CameraFaceDetectionMaxSidePx[Camera] = 640);

        await f.Process(1, T0);

        Assert.Equal(640, f.Detector.LastMaxSide);
        Assert.Equal((1280, 720), f.Detector.LastFrameSize);
        Assert.Equal(1, f.Aligner.MatCalls);
        Assert.Equal(0, f.Aligner.ByteCalls);
        Assert.Equal((1280, 720), f.Aligner.LastFrameSize);       // full resolution, not the 640x360 detector input
        Assert.Equal(FakeDetector.Box, f.Aligner.LastBox);         // frame coordinates as the detector returned them
        Assert.Same(f.Detector.LastFrame, f.Aligner.LastFrame);    // the one shared decoded frame
        Assert.Equal(1, f.DecodeCalls);
    }

    [Fact]
    public async Task EventFrame_DecodesOnce_ForDetectionAlignmentSnapshotAndLiveness()
    {
        using var f = new Fixture(s => s.CameraFaceDetectionMaxSidePx[Camera] = 960);
        f.Known();

        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));

        var command = Assert.Single(f.Mediator.Commands);
        Assert.True(command.IsMatch);
        Assert.False(string.IsNullOrEmpty(command.SnapshotFile));
        Assert.True(command.LivenessVerified);

        Assert.Equal(2, f.DecodeCalls);            // one per frame, event frame included
        Assert.Equal(2, f.Detector.MatCalls);
        Assert.Equal(0, f.Detector.ByteCalls);
        Assert.Equal(2, f.Aligner.MatCalls);
        Assert.Equal(0, f.Aligner.ByteCalls);
        Assert.Equal(1, f.Liveness.MatCalls);
        Assert.Equal(0, f.Liveness.ByteCalls);
        Assert.Single(f.SnapshotWrites);
        Assert.Equal((1280, 720), f.Liveness.LastFrameSize);
    }

    [Fact]
    public async Task SharedFrame_IsAliveForAwaitedStages_AndDisposedWhenProcessingReturns()
    {
        using var f = new Fixture(s => s.CameraFaceDetectionMaxSidePx[Camera] = 960);
        f.Known();

        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(300));

        // The async liveness stage yielded (Task.Delay) before touching the
        // frame: the frame was still alive, so the pipeline awaited it rather
        // than firing and forgetting.
        Assert.Equal(1, f.Liveness.MatCalls);
        Assert.False(f.Liveness.FrameWasDisposedWhenUsed);
        Assert.True(f.Liveness.Completed);

        // The evidence writer ran while the frame was alive, synchronously.
        var write = Assert.Single(f.SnapshotWrites);
        Assert.False(write.ImageWasDisposed);
        Assert.True(write.ImageIsCrop);

        // Nothing outlives ProcessFrameAsync: the owner disposed the frame.
        Assert.NotNull(f.Liveness.LastFrame);
        Assert.True(f.Liveness.LastFrame!.IsDisposed);
        Assert.NotNull(f.Aligner.LastFrame);
        Assert.True(f.Aligner.LastFrame!.IsDisposed);
        Assert.NotNull(f.Detector.LastFrame);
        Assert.True(f.Detector.LastFrame!.IsDisposed);
    }

    [Fact]
    public async Task ByteOnlyImplementations_KeepTheLegacyPath()
    {
        using var f = new Fixture();
        var detector = new ByteOnlyDetector();
        var aligner = new ByteOnlyAligner();

        await f.Process(1, T0, detector, aligner);

        Assert.Equal(1, detector.Calls);
        Assert.Equal(1, aligner.Calls);
        Assert.Equal(0, f.DecodeCalls); // no event, no Mat consumer: nothing decoded

        f.Known();
        await f.Process(2, T0.AddMilliseconds(300), detector, aligner);
        await f.Process(3, T0.AddMilliseconds(600), detector, aligner);

        Assert.Single(f.Mediator.Commands);
        Assert.Equal(1, f.DecodeCalls); // the event frame decoded once for its snapshot, as before
        // The worker's liveness singleton is Mat-capable and the frame was already
        // decoded for the snapshot, so it reuses that Mat instead of decoding again.
        Assert.Equal(0, f.Liveness.ByteCalls);
        Assert.Equal(1, f.Liveness.MatCalls);
    }

    [Fact]
    public void DecodedFrame_DecodesLazilyOnce_AndRefusesUseAfterDispose()
    {
        int decodes = 0;
        using var source = new Mat(360, 640, MatType.CV_8UC3, Scalar.All(50));
        byte[] jpeg = source.ToBytes(".jpg");

        var frame = new DecodedFrame(jpeg, bytes => { decodes++; return Cv2.ImDecode(bytes, ImreadModes.Color); });
        Assert.Equal(0, decodes);

        var first = frame.Mat;
        var second = frame.Mat;
        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(1, decodes);
        Assert.Equal(1, frame.DecodeAttempts);

        frame.Dispose();
        Assert.True(frame.IsDisposed);
        Assert.True(first!.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => frame.Mat);
    }

    [Fact]
    public void DecodedFrame_UndecodableBytes_YieldNullWithoutRetrying()
    {
        int decodes = 0;
        var frame = new DecodedFrame(new byte[] { 1, 2, 3 }, bytes => { decodes++; return Cv2.ImDecode(bytes, ImreadModes.Color); });

        Assert.Null(frame.Mat);
        Assert.Null(frame.Mat);
        Assert.Equal(1, decodes);
        frame.Dispose();
    }

    // ------------------------------------------------------------------------
    // Fakes
    // ------------------------------------------------------------------------

    /// <summary>Mat-path detector: records what the worker asked for, returns one frame-coordinate box.</summary>
    private sealed class FakeDetector : IFaceDetector, IDecodedFrameFaceDetector
    {
        public static readonly FaceRect Box = new(300, 200, 160, 160);
        public int MatCalls, ByteCalls;
        public float Score = .99f;
        public int LastMaxSide = int.MinValue;
        public (int Width, int Height) LastFrameSize;
        public Mat? LastFrame;
        public Size LastDetectionInputSize { get; private set; }

        public CoreFaceDetection[] Detect(byte[] bytes) { ByteCalls++; return new[] { Face() }; }

        public CoreFaceDetection[] Detect(Mat frame, int maxSidePx)
        {
            MatCalls++;
            LastMaxSide = maxSidePx;
            LastFrame = frame;
            LastFrameSize = (frame.Width, frame.Height);
            var (w, h) = FaceDetectionScaling.ResolveInputSize(frame.Width, frame.Height, maxSidePx);
            LastDetectionInputSize = new Size(w, h);
            return new[] { Face() };
        }

        private CoreFaceDetection Face() => new()
        {
            Box = Box, Score = Score,
            Landmarks = new[] { new FacePoint(340, 260), new FacePoint(420, 260), new FacePoint(380, 300), new FacePoint(350, 330), new FacePoint(410, 330) }
        };
    }

    private sealed class FakeAligner : IFaceAligner, IDecodedFrameFaceAligner
    {
        public int MatCalls, ByteCalls;
        public (int Width, int Height) LastFrameSize;
        public FaceRect? LastBox;
        public Mat? LastFrame;

        public byte[] AlignAndCrop(byte[] bytes, CoreFaceDetection face) { ByteCalls++; return new byte[] { 1, 2, 3 }; }

        public byte[] AlignAndCrop(Mat frame, CoreFaceDetection face)
        {
            MatCalls++;
            LastFrame = frame;
            LastFrameSize = (frame.Width, frame.Height);
            LastBox = face.Box;
            return new byte[] { 1, 2, 3 };
        }
    }

    /// <summary>
    /// Mat-path liveness that genuinely yields before touching the frame: if
    /// the worker ever stopped awaiting it, the frame would already be
    /// disposed when the continuation runs.
    /// </summary>
    private sealed class AsyncFakeLiveness : ILivenessDetector, IDecodedFrameLivenessDetector
    {
        public int MatCalls, ByteCalls;
        public bool FrameWasDisposedWhenUsed;
        public bool Completed;
        public Mat? LastFrame;
        public (int Width, int Height) LastFrameSize;
        public bool IsAvailable => true;

        public Task<LivenessResult> VerifyLivenessAsync(byte[] bytes, CoreFaceDetection detection)
        {
            ByteCalls++;
            return Task.FromResult(new LivenessResult(true, 1f));
        }

        public async Task<LivenessResult> VerifyLivenessAsync(Mat frame, CoreFaceDetection detection)
        {
            MatCalls++;
            LastFrame = frame;
            await Task.Delay(40);
            FrameWasDisposedWhenUsed = frame.IsDisposed;
            if (!frame.IsDisposed) LastFrameSize = (frame.Width, frame.Height);
            Completed = true;
            return new LivenessResult(true, 1f);
        }
    }

    private sealed class ByteOnlyDetector : IFaceDetector
    {
        public int Calls;
        public CoreFaceDetection[] Detect(byte[] bytes)
        {
            Calls++;
            return new[] { new CoreFaceDetection { Box = FakeDetector.Box, Score = .99f } };
        }
    }

    private sealed class ByteOnlyAligner : IFaceAligner
    {
        public int Calls;
        public byte[] AlignAndCrop(byte[] bytes, CoreFaceDetection face) { Calls++; return new byte[] { 1, 2, 3 }; }
    }

    private sealed class FakeEmbedder : IFaceEmbedder
    {
        public bool IsAvailable => true;
        public int EmbeddingDimensions => 128;
        public float[]? GetEmbedding(byte[] bytes) { var v = new float[128]; v[0] = 1; return v; }
    }

    private sealed class FakeGallery : IFaceGallery
    {
        public GalleryLoadState LoadState => GalleryLoadState.Ready;
        public FaceMatch Result { get; set; } = new(null, "Unknown", .1, false, PersonCategory.Normal);
        public void Load() { }
        public FaceMatch Match(float[] embedding) => Result;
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

    private sealed class NoNotifications : INotificationChannel
    {
        public string Name => "Disabled PERF-1 test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Test must not send notifications.");
    }

    // ------------------------------------------------------------------------
    // Fixture: real CameraWorker + stabilizer + handler, in-memory database,
    // synthetic 1280x720 frame, counting decode seam and evidence-writer seam.
    // ------------------------------------------------------------------------

    private sealed class Fixture : IDisposable
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        public string Root { get; } = TestTempRoot.NewDirectory("PERF1");
        public MockFaceDatabase Db { get; } = new();
        public FakeDetector Detector { get; } = new();
        public FakeAligner Aligner { get; } = new();
        public AsyncFakeLiveness Liveness { get; } = new();
        public FakeGallery Gallery { get; } = new();
        public RecordingMediator Mediator { get; }
        public RecognitionSettings Settings { get; }
        public CameraWorker Worker { get; }
        public int PersonId { get; }
        public int DecodeCalls => _decodeCalls;
        public List<(bool ImageWasDisposed, bool ImageIsCrop)> SnapshotWrites { get; } = new();

        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly List<CancellationTokenSource> _sessions = new();
        private readonly byte[] _frame;
        private int _decodeCalls;

        public Fixture(Action<RecognitionSettings>? configure = null)
        {
            Directory.CreateDirectory(Root);

            using (var scene = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(90, 100, 110)))
            {
                Cv2.Rectangle(scene, new Rect(300, 200, 160, 160), new Scalar(200, 170, 150), -1);
                Cv2.Circle(scene, new Point(900, 400), 120, new Scalar(40, 180, 220), 3);
                _frame = scene.ToBytes(".jpg");
            }

            PersonId = Db.SavePerson(new Person { Name = "PERF1 Test", RegistrationNo = "PERF1", Status = "Active" });
            foreach (var demo in Db.GetPersons().Where(p => p.Id != PersonId).ToArray()) Db.DeletePerson(demo.Id);
            int area = Db.SaveRestrictedArea(new RestrictedArea { Name = "PERF1 area", Enabled = true });
            Db.SaveCamera(new CameraDevice
            {
                Name = Camera, Enabled = true, Purpose = "Face",
                OperationalPurpose = CameraOperationalPurpose.RestrictedArea, RestrictedAreaId = area
            });

            Settings = new RecognitionSettings
            {
                Enabled = true, KnownConfirmFrames = 2, UnknownConfirmSeconds = .2, EventCooldownSeconds = 30,
                MinAlignedSharpness = 0, ClipsEnabled = false, LivenessEnabled = true, LivenessMinFacePx = 80,
                SaveUnknownSnapshots = true, SaveMatchSnapshots = true, AnprPaddleShadowWriteAudit = false,
                DatabasePath = Path.Combine(Root, "unused.db")
            };
            configure?.Invoke(Settings);
            var options = Options.Create(Settings);

            var stabilizer = new RecognitionStabilizer(options);
            var handler = new RecordAccessEventCommandHandler(Db, new MockHardwareRegistry(), NullLogger<RecordAccessEventCommandHandler>.Instance);
            Mediator = new RecordingMediator(handler);

            Worker = new CameraWorker(NullLogger<CameraWorker>.Instance, _services, Mediator, Db, new FakeEmbedder(), Gallery, stabilizer,
                new ClipService(NullLogger<ClipService>.Instance, options),
                new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance, options, Db),
                new AnprShadowAuditWriter(options, NullLogger<AnprShadowAuditWriter>.Instance),
                Options.Create(new CameraSettings()), Options.Create(new MultiCameraSettings()), options,
                new LiveEventBroadcaster(NullLogger<LiveEventBroadcaster>.Instance, Options.Create(new BroadcastSettings())),
                new AlertNotificationService(NullLogger<AlertNotificationService>.Instance, Db, new NoNotifications(), Options.Create(new AlertSettings())),
                Liveness);

            typeof(CameraWorker).GetField("_recognitionActive", Private)!.SetValue(Worker, true);

            // Count every JPEG decode the worker performs for a face frame.
            Func<byte[], Mat?> decode = bytes =>
            {
                Interlocked.Increment(ref _decodeCalls);
                return Cv2.ImDecode(bytes, ImreadModes.Color);
            };
            typeof(CameraWorker).GetField("_decodeFrame", Private)!.SetValue(Worker, decode);

            // Observe the evidence writer: it must see a live image, and a crop (not the shared frame).
            Func<string, Mat, bool> write = (path, image) =>
            {
                SnapshotWrites.Add((image.IsDisposed, image.Width < 1280 && image.Height < 720));
                return Cv2.ImWrite(path, image);
            };
            typeof(CameraWorker).GetField("_writeFaceImage", Private)!.SetValue(Worker, write);

            Register(1);
        }

        public void Register(long epoch, int cameraId = 1)
        {
            var cancellation = new CancellationTokenSource(); _sessions.Add(cancellation);
            var type = typeof(CameraWorker).GetNestedType("CameraPipelineSession", BindingFlags.NonPublic)!;
            var pipelines = (IDictionary)typeof(CameraWorker).GetField("_cameraPipelines", Private)!.GetValue(Worker)!;
            pipelines[$"camera:{cameraId}"] = Activator.CreateInstance(type, new CameraConfig { Id = cameraId, Name = Camera }, epoch, cancellation)!;
            var stabilizer = (RecognitionStabilizer)typeof(CameraWorker).GetField("_stabilizer", Private)!.GetValue(Worker)!;
            stabilizer.BeginCameraEpoch($"camera:{cameraId}", epoch);
        }

        public Task Process(long sequence, DateTime time, IFaceDetector? detector = null, IFaceAligner? aligner = null,
            int cameraId = 0) =>
            (Task)typeof(CameraWorker).GetMethod("ProcessFrameAsync", Private)!.Invoke(Worker, new object?[]
            {
                new CameraFrameTask(Camera, "Entry", "Face", _frame, time, CameraOperationalPurpose.RestrictedArea,
                    RuntimeKey: "camera:1", PipelineGeneration: 1, CaptureSequence: sequence, CameraId: cameraId),
                detector ?? Detector, aligner ?? Aligner, null, CancellationToken.None
            })!;

        public void Known() => Gallery.Result = new(PersonId, "PERF1 Test", .9, true, PersonCategory.Normal);

        public void Dispose()
        {
            Worker.Dispose();
            foreach (var session in _sessions) session.Dispose();
            _services.Dispose();
            TestTempRoot.TryDelete(Root);
        }
    }
}
