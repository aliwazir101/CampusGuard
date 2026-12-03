using System.Reflection;
using System.Collections;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    // Real worker, real JPEG decode and disposable SQLite. Synthetic OCR tests
    // admission/lifecycle semantics, not plate-reading accuracy.
    private sealed class A3Engine(Action? duringInference = null, bool empty = false) : IAnprEngine
    {
        public bool IsShadowAvailable => false;
        public string ShadowModelName => "isolated-A3";
        public AnprFrameAnalysis AnalyzeDetailed(Mat mat, PlateDetectionRoi? roi = null)
        {
            duringInference?.Invoke();
            return new(empty ? [] : [new(new Rect(80, 150, 140, 40), .99f, "ABC123", [], .99)],
                [], empty ? 0 : 1, PlateDetectionRoiPlanner.Create(mat.Width, mat.Height, null));
        }
        public PlateShadowRead ReadShadow(Mat mat, PlateResult plate) => throw new InvalidOperationException("Disabled");
        public void Dispose() { }
    }

    private static SqliteFaceDatabase A3Database(Fixture f)
    {
        var db = RecoveryDatabase(Path.Combine(f.Root, "a3.db"));
        A2Attach(f, db, f.Handler);
        typeof(CameraWorker).GetField("_logger", P9Private)!.SetValue(f.Worker, NullLogger<CameraWorker>.Instance);
        return db;
    }

    private static void A3Watchlist(Fixture f, SqliteFaceDatabase db)
    {
        db.SavePlateWatchEntry(new PlateWatchEntry
        {
            Plate = "ABC123", PlateKey = "ABC123", Category = "Blacklist",
            CreatedBy = "isolated-A3", CreatedUtc = T0
        });
        A2Attach(f, db, f.Handler); // reload the real service against this disposable directory
    }

    private static Task A3Frame(Fixture f, long sequence, double seconds, IAnprEngine? engine = null,
        long epoch = 1, int camera = 1, CancellationToken token = default)
    {
        using var image = new Mat(360, 640, MatType.CV_8UC3, new Scalar(20, 80, 180));
        return (Task)typeof(CameraWorker).GetMethod("ProcessFrameAsync", P9Private)!.Invoke(f.Worker,
            [new CameraFrameTask("A3-camera-" + camera, "Entry", "Plate", image.ToBytes(".jpg"), T0.AddSeconds(seconds),
                RuntimeKey: "camera:" + camera, PipelineGeneration: epoch, CaptureSequence: sequence),
                new Detector(), f.Aligner, engine ?? new A3Engine(), token])!;
    }

    private static async Task A3Warm(Fixture f, int count = 4, long start = 1, double time = 0, long epoch = 1, int camera = 1)
    {
        for (int i = 0; i < count; i++) await A3Frame(f, start + i, time + i * .1, epoch: epoch, camera: camera);
    }

    public class A3DirectoryProxy : DispatchProxy
    {
        public IFaceDatabase Inner = null!;
        public Action DuringRead = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IFaceDatabase.GetRegisteredVehicles)) DuringRead();
            return method.Invoke(Inner, args);
        }
    }

    private static object A3State(Fixture f, int camera = 1)
    {
        var pipelines = (IDictionary)typeof(CameraWorker).GetField("_cameraPipelines", P9Private)!.GetValue(f.Worker)!;
        var session = pipelines["camera:" + camera]!;
        return session.GetType().GetProperty("Anpr")!.GetValue(session)!;
    }

    private sealed class A3ShadowEngine(Action duringShadow) : IAnprEngine
    {
        public bool IsShadowAvailable => true;
        public string ShadowModelName => "isolated-A3-secondary";
        public AnprFrameAnalysis AnalyzeDetailed(Mat mat, PlateDetectionRoi? roi = null) => new A3Engine().AnalyzeDetailed(mat, roi);
        public PlateShadowRead ReadShadow(Mat mat, PlateResult plate)
        {
            duringShadow();
            return new(PlateShadowReadStatus.Available, "ABC123", .50, 1, ShadowModelName, "synthetic weak evidence");
        }
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA3_CancellationOrRestartDuringDirectoryLoadCannotConsumeEvidence(bool restart)
    {
        using var f = new Fixture(); using var db = A3Database(f); using var cancel = new CancellationTokenSource();
        A3Watchlist(f, db);
        await A3Warm(f);
        var proxy = DispatchProxy.Create<IFaceDatabase, A3DirectoryProxy>();
        var control = (A3DirectoryProxy)proxy;
        control.Inner = db;
        control.DuringRead = () => { if (restart) f.Register(2); else cancel.Cancel(); };
        typeof(CameraWorker).GetField("_database", P9Private)!.SetValue(f.Worker, proxy);
        await A3Frame(f, 5, .5, token: cancel.Token);
        Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Empty(db.GetRecentAlerts(20));
        typeof(CameraWorker).GetField("_database", P9Private)!.SetValue(f.Worker, db);
        if (restart)
        {
            await A3Warm(f, 4, 1, .6, epoch: 2);
            Assert.Empty(db.GetRecentPlateEvents(20));
            await A3Frame(f, 5, 1, epoch: 2);
        }
        else await A3Frame(f, 6, .6);
        Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Single(db.GetRecentAlerts(20));
    }

    [Fact]
    public async Task ANPRA3_SecondaryInferenceRemainsParallelAndRechecksAdmission()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Register(1, 2);
        f.Settings.AnprPaddlePromotionEnabled = true;
        f.Settings.AnprPaddleShadowEveryCropDiagnosticsEnabled = false;
        await A3Warm(f); await A3Warm(f, camera: 2);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var old = Task.Run(() => A3Frame(f, 5, .5, new A3ShadowEngine(() => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); })));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            await A3Frame(f, 6, .6, new A3Engine(empty: true));
            await A3Frame(f, 5, .5, camera: 2);
            Assert.Equal("A3-camera-2", Assert.Single(db.GetRecentPlateEvents(20)).CameraId);
        }
        finally { release.Set(); }
        await old;
        Assert.Single(db.GetRecentPlateEvents(20));
        await A3Frame(f, 7, .7);
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
    }

    [Fact]
    public async Task ANPRA3_CancellationDuringSecondaryInferenceDoesNotConsumeConfirmation()
    {
        using var f = new Fixture(); using var db = A3Database(f); using var cancel = new CancellationTokenSource();
        f.Settings.AnprPaddlePromotionEnabled = true;
        f.Settings.AnprPaddleShadowEveryCropDiagnosticsEnabled = false;
        await A3Warm(f, 3);
        f.Settings.AnprPaddleShadowEveryCropDiagnosticsEnabled = true;
        await A3Frame(f, 4, .4, new A3ShadowEngine(cancel.Cancel), token: cancel.Token);
        await A3Frame(f, 5, .5);
        Assert.Empty(db.GetRecentPlateEvents(20));
        await A3Frame(f, 6, .6);
        Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA3_ShutdownRejectsLateInferenceAndReplacementStartsFresh()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var old = Task.Run(() => A3Frame(f, 5, .5, new A3Engine(() => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); })));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            await (Task)typeof(CameraWorker).GetMethod("StopAllCameraPipelinesAsync", P9Private)!.Invoke(f.Worker, null)!;
        }
        finally { release.Set(); }
        await old;
        Assert.Empty(db.GetRecentPlateEvents(20));
        f.Register(2);
        await A3Warm(f, epoch: 2);
        Assert.Empty(db.GetRecentPlateEvents(20));
        await A3Frame(f, 5, 1, epoch: 2);
        Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA3_RetirementBoundsDependentGateState()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        for (int visit = 0; visit < 12; visit++)
            await A3Warm(f, 5, visit * 5 + 1, visit * 14);
        Assert.Equal(12, db.GetRecentPlateEvents(100).Count());
        var state = A3State(f);
        foreach (string field in new[] { "_plateConsensus", "_plateGlyphVotes", "_plateTrack", "_paddlePromotion" })
        {
            var gate = state.GetType().GetField(field)!.GetValue(state)!;
            var entries = (IDictionary)gate.GetType().GetField("_states", P9Private)!.GetValue(gate)!;
            Assert.InRange(entries.Count, 0, 1);
        }
        var floor = state.GetType().GetField("_plateGate")!.GetValue(state)!;
        Assert.Single((IDictionary)floor.GetType().GetField("_lastByCamera", P9Private)!.GetValue(floor)!);
    }

    [Fact]
    public async Task ANPRA3_StaleNoPlateAndDuplicateResultsCannotRetireActiveTrack()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 5);
        await A3Frame(f, 4, 20, new A3Engine(empty: true));
        await A3Frame(f, 5, 40, new A3Engine(empty: true));
        await A3Warm(f, 5, 6, .6);
        Assert.Single(db.GetRecentPlateEvents(20));
        var state = A3State(f);
        Assert.Equal(2L, state.GetType().GetField("StaleOrDuplicate")!.GetValue(state));
        Assert.Equal(10L, state.GetType().GetField("Admitted")!.GetValue(state));
    }

    [Fact]
    public async Task ANPRA3_ReversedCompletionCannotSupplyTheFifthSample()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        A3Watchlist(f, db);
        await A3Warm(f, 3);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var old = Task.Run(() => A3Frame(f, 4, .4, new A3Engine(() => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); })));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            await A3Frame(f, 5, .5); // newer inference completes while older inference remains blocked
        }
        finally { release.Set(); }
        await old;
        Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Empty(db.GetRecentAlerts(20));
        Assert.Empty(Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories));
        await A3Frame(f, 6, .6);
        Assert.Equal(T0.AddSeconds(.6), Assert.Single(db.GetRecentPlateEvents(20)).TimestampUtc.ToUniversalTime());
        Assert.Single(db.GetRecentAlerts(20));
    }

    [Fact]
    public async Task ANPRA3_DuplicateSequenceCannotConfirm()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        A3Watchlist(f, db);
        await A3Warm(f);
        await A3Frame(f, 4, .4);
        Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Empty(db.GetRecentAlerts(20));
        await A3Frame(f, 5, .5);
        Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Single(db.GetRecentAlerts(20));
    }

    [Fact]
    public async Task ANPRA3_CancellationDuringInferenceDoesNotAdvanceConfirmation()
    {
        using var f = new Fixture(); using var db = A3Database(f); using var cancelled = new CancellationTokenSource();
        A3Watchlist(f, db);
        await A3Warm(f, 3);
        await A3Frame(f, 4, .4, new A3Engine(cancelled.Cancel), token: cancelled.Token);
        await A3Frame(f, 5, .5);
        Assert.Empty(db.GetRecentPlateEvents(20));
        Assert.Empty(db.GetRecentAlerts(20));
        await A3Frame(f, 6, .6);
        Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Single(db.GetRecentAlerts(20));
    }

    [Fact]
    public async Task ANPRA3_NewEpochRequiresItsOwnEvidence()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f); f.Register(2);
        await A3Frame(f, 1, .5, epoch: 2);
        Assert.Empty(db.GetRecentPlateEvents(20));
        await A3Warm(f, 4, 2, .6, epoch: 2);
        Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA3_RetiredInFlightEpochCannotContaminateReplacement()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f);
        await A3Frame(f, 5, .5, new A3Engine(() => f.Register(2)));
        await A3Frame(f, 1, .6, epoch: 2);
        Assert.Empty(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA3_OtherCameraCanCompleteWhileInferenceIsBlocked()
    {
        using var f = new Fixture(); using var db = A3Database(f); f.Register(1, 2);
        await A3Warm(f); await A3Warm(f, camera: 2);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var blocked = Task.Run(() => A3Frame(f, 5, .5, new A3Engine(() => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); })));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            await A3Frame(f, 5, .5, camera: 2);
            Assert.Equal("A3-camera-2", Assert.Single(db.GetRecentPlateEvents(20)).CameraId);
        }
        finally { release.Set(); }
        await blocked;
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
        Assert.All(db.GetRecentPlateEvents(20), row => { Assert.Equal("Observed", row.Decision); Assert.Equal("PassiveAnpr", row.ObservationSource); });
        var mediator = (RecordingMediator)typeof(CameraWorker).GetField("_mediator", P9Private)!.GetValue(f.Worker)!;
        Assert.Empty(mediator.Commands);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANPRA3_ExpiredOrDepartedTrackRequiresFreshConfirmationAndCanReenter(bool explicitNoPlate)
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 5);
        if (explicitNoPlate)
        {
            await A3Frame(f, 6, 1, new A3Engine(empty: true));
            await A3Frame(f, 7, 13, new A3Engine(empty: true));
        }
        await A3Warm(f, 4, 8, 14);
        Assert.Single(db.GetRecentPlateEvents(20));
        await A3Frame(f, 12, 14.4);
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
    }

    [Fact]
    public async Task ANPRA3_ContinuousTrackAndBriefGapRemainSuppressed()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 5);
        await A3Frame(f, 6, 1, new A3Engine(empty: true));
        for (int i = 7; i < 90; i++) await A3Frame(f, i, i);
        Assert.Single(db.GetRecentPlateEvents(100));
    }

    [Fact]
    public async Task ANPRA3_ConcurrentDuplicateCompletionsContributeOnlyOneSample()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 3);
        using var entered = new CountdownEvent(2); using var release = new ManualResetEventSlim();
        var engine = new A3Engine(() => { entered.Signal(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); });
        var first = Task.Run(() => A3Frame(f, 4, .4, engine));
        var second = Task.Run(() => A3Frame(f, 4, .4, engine));
        try { Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); }
        finally { release.Set(); }
        await Task.WhenAll(first, second);
        Assert.Empty(db.GetRecentPlateEvents(20));
        await A3Frame(f, 5, .5);
        Assert.Single(db.GetRecentPlateEvents(20));
    }

    [Fact]
    public async Task ANPRA3_CompletedEpochCannotSuppressANewEpochVisit()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f, 5);
        f.Register(2);
        await A3Warm(f, 4, 1, .5, epoch: 2);
        Assert.Single(db.GetRecentPlateEvents(20));
        await A3Frame(f, 5, 1, epoch: 2);
        Assert.Equal(2, db.GetRecentPlateEvents(20).Count());
    }

    [Fact]
    public void ANPRA3_SpatialScopeIsNotReusedAfterDeparture()
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        var first = resolver.Resolve("camera", 10, 10, 100, 30, 640, 360, T0);
        Assert.Empty(resolver.ObserveNoPlate("camera", T0.AddSeconds(1), 12));
        Assert.Single(resolver.ObserveNoPlate("camera", T0.AddSeconds(13), 12));
        var next = resolver.Resolve("camera", 10, 10, 100, 30, 640, 360, T0.AddSeconds(14));
        Assert.NotEqual(first.ScopeKey, next.ScopeKey);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8.001, true)]
    public void ANPRA3_SpatialExpiryBoundaryIsPreserved(double gap, bool newTrack)
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        var first = resolver.Resolve("camera", 10, 10, 100, 30, 640, 360, T0);
        var next = resolver.Resolve("camera", 10, 10, 100, 30, 640, 360, T0.AddSeconds(gap));
        Assert.Equal(newTrack, next.IsNewTrack);
        Assert.Equal(!newTrack, first.ScopeKey == next.ScopeKey);
    }
}
