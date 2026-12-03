using System.Reflection;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.Tests;

// Review finding F1 (RTSP-DRAIN): a half-open stream blocks the native read ~30 s and then
// returns TRUE with an old buffered picture; empty-read counting never fires and decode time
// would make that frame look fresh. These tests drive the reader with a deterministic fake
// clock and fake sources - no camera, no sleeping on wall-clock stall timeouts.
public class StallDetectionTests
{
    private sealed class FakeClock
    {
        private long _ticks;
        public FakeClock(DateTime start) { _ticks = start.Ticks; }
        public DateTime Now => new(Interlocked.Read(ref _ticks), DateTimeKind.Utc);
        public long ElapsedMs => (Interlocked.Read(ref _ticks) - T0.Ticks) / TimeSpan.TicksPerMillisecond;
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }

    private sealed class FakeFrame(int id) : IDisposable
    {
        public int Id { get; } = id;
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    private static readonly DateTime T0 = new(2026, 10, 31, 11, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition()) { if (sw.ElapsedMilliseconds > timeoutMs) return false; Thread.Sleep(5); }
        return true;
    }

    // ---------------------------------------------------------------- reader

    [Fact]
    public void RTSPSTALL_HalfOpenStallLatchesByTheClockWhileTheNativeReadIsStillBlocked()
    {
        var clock = new FakeClock(T0);
        using var inRead = new ManualResetEventSlim(); using var unblock = new ManualResetEventSlim();
        int calls = 0, released = 0, releaseThread = -1; FakeFrame? late = null;
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) { clock.Advance(TimeSpan.FromMilliseconds(40)); return new FakeFrame(1); }
            inRead.Set(); unblock.Wait(); late = new FakeFrame(2); return late;           // the half-open socket
        }, () => { Interlocked.Increment(ref released); releaseThread = Environment.CurrentManagedThreadId; },
        utcNow: () => clock.Now, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        reader.Start("stall-half-open");

        Assert.True(reader.TryTake(TimeSpan.FromSeconds(2), out var first, out _, out _)); first!.Dispose();
        Assert.True(inRead.Wait(TimeSpan.FromSeconds(5)));                                // reader is inside the "native" call
        Assert.False(reader.IsStalled); Assert.True(reader.IsRunning);

        clock.Advance(TimeSpan.FromSeconds(6));                                           // no data for longer than the stall timeout
        Assert.True(reader.IsStalled);                                                    // latched by the clock, native call still blocked
        Assert.False(reader.IsRunning);
        Assert.Contains("blocked", reader.StallReason);
        Assert.True(reader.InFlightReadMs >= 6000);
        Assert.False(reader.TryTake(TimeSpan.FromMilliseconds(50), out _, out _, out _)); // nothing is handed out from a stalled reader
        Assert.Equal(0, released);                                                        // source NOT released under a running read
        Assert.False(reader.WaitForExit(TimeSpan.FromMilliseconds(50)));

        unblock.Set();                                                                    // ~30 s later the backend returns TRUE + old picture
        Assert.True(reader.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, late!.Disposals);                                                 // buffered history is discarded, never published
        Assert.Equal(1, reader.StaleDiscarded); Assert.Equal(1, reader.Published); Assert.Equal(0, reader.ReadFailures);
        Assert.Equal(1, released);                                                        // released exactly once, on the reader thread
        Assert.NotEqual(Environment.CurrentManagedThreadId, releaseThread);
        Assert.True(reader.SourceReleased);
    }

    [Fact]
    public void RTSPSTALL_ATrueReturnAfterALongBlockIsDiscardedAndTheReaderNeverPublishesAgain()
    {
        var clock = new FakeClock(T0); int calls = 0, released = 0; FakeFrame? buffered = null;
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1) { clock.Advance(TimeSpan.FromMilliseconds(40)); return new FakeFrame(1); }
            if (n == 2) { clock.Advance(TimeSpan.FromSeconds(30)); return buffered = new FakeFrame(2); } // F1: 30 s block, then true
            clock.Advance(TimeSpan.FromMilliseconds(40)); return new FakeFrame(n);                        // more buffered history, fast
        }, () => Interlocked.Increment(ref released), utcNow: () => clock.Now, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        reader.Start("stall-buffered");

        Assert.True(reader.WaitForExit(TimeSpan.FromSeconds(5)));                        // a stalled reader winds itself down
        Assert.True(reader.IsStalled); Assert.False(reader.IsRunning);
        Assert.Contains("buffered", reader.StallReason);
        Assert.Equal(1, reader.Published);                                                // only the genuinely fresh frame was ever published
        Assert.Equal(1, reader.StaleDiscarded); Assert.Equal(1, buffered!.Disposals);
        Assert.Equal(2, calls);                                                           // never reads the dead source again
        Assert.False(reader.TryTake(TimeSpan.FromMilliseconds(50), out _, out _, out _));
        Assert.Equal(1, released);
        reader.Stop(); Assert.Equal(1, released);
    }

    [Fact]
    public void RTSPSTALL_NoProgressForTheStallTimeoutLatchesEvenWhenReadsKeepReturningFalse()
    {
        var clock = new FakeClock(T0); int released = 0;
        var reader = new LatestFrameReader<FakeFrame>(() => { clock.Advance(TimeSpan.FromMilliseconds(250)); return null; },
            () => Interlocked.Increment(ref released), utcNow: () => clock.Now, failureBackoffMs: 1, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        reader.Start("stall-no-progress");
        Assert.True(reader.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.True(reader.IsStalled); Assert.Contains("no frame", reader.StallReason);
        Assert.InRange(reader.ReadFailures, 20, 21);                                      // 5 s / 250 ms, then stopped reading
        Assert.Equal(0, reader.Published); Assert.Equal(1, released);
    }

    [Fact]
    public void RTSPSTALL_AStationarySceneRepeatingTheSamePictureIsNotAStall()
    {
        var clock = new FakeClock(T0); int released = 0; const int Frames = 300;
        using var gate = new SemaphoreSlim(0);
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            if (!gate.Wait(50)) return null;
            clock.Advance(TimeSpan.FromMilliseconds(66)); return new FakeFrame(7);         // identical content every time, camera cadence
        }, () => Interlocked.Increment(ref released), utcNow: () => clock.Now, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        reader.Start("stall-stationary");
        gate.Release(Frames);
        Assert.True(WaitUntil(() => reader.Published == Frames));                          // 300 x 66 ms ~ 20 s of unchanged picture
        Assert.False(reader.IsStalled); Assert.True(reader.IsRunning);
        Assert.Equal(0, reader.StaleDiscarded);
        Assert.True(reader.TryTake(TimeSpan.FromSeconds(1), out var f, out long seq, out _)); f!.Dispose(); Assert.Equal(Frames, seq);
        reader.Stop(); Assert.True(reader.WaitForExit(TimeSpan.FromSeconds(2))); Assert.Equal(1, released);
    }

    [Fact]
    public void RTSPSTALL_CleanDisconnectDuringNormalFlowIsNotAStallAndReleasesOnce()
    {
        var clock = new FakeClock(T0); int released = 0;
        var reader = new LatestFrameReader<FakeFrame>(() => { Thread.Sleep(2); clock.Advance(TimeSpan.FromMilliseconds(66)); return new FakeFrame(1); },
            () => Interlocked.Increment(ref released), utcNow: () => clock.Now, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        reader.Start("stall-clean");
        Assert.True(WaitUntil(() => reader.Published >= 20));
        reader.Stop();
        Assert.True(reader.WaitForExit(TimeSpan.FromSeconds(2)));
        Assert.False(reader.IsStalled); Assert.Null(reader.StallReason); Assert.Equal(0, reader.StaleDiscarded);
        Assert.Equal(1, released); Assert.InRange(reader.DiscardedAfterStop, 0, 1);
    }

    [Fact]
    public void RTSPSTALL_CamerasAreIndependentAStallOnOneDoesNotTouchTheOther()
    {
        var clockA = new FakeClock(T0); var clockB = new FakeClock(T0); int releasedA = 0, releasedB = 0;
        using var unblockA = new ManualResetEventSlim(); int callsA = 0;
        var a = new LatestFrameReader<FakeFrame>(() =>
        {
            if (Interlocked.Increment(ref callsA) == 1) return new FakeFrame(1);
            unblockA.Wait(); return new FakeFrame(2);
        }, () => Interlocked.Increment(ref releasedA), utcNow: () => clockA.Now, stallTimeout: StallTimeout, monotonicMs: () => clockA.ElapsedMs);
        var b = new LatestFrameReader<FakeFrame>(() => { Thread.Sleep(2); clockB.Advance(TimeSpan.FromMilliseconds(66)); return new FakeFrame(1); },
            () => Interlocked.Increment(ref releasedB), utcNow: () => clockB.Now, stallTimeout: StallTimeout, monotonicMs: () => clockB.ElapsedMs);
        a.Start("stall-cam-a"); b.Start("stall-cam-b");
        Assert.True(WaitUntil(() => a.Published == 1 && b.Published >= 10));
        clockA.Advance(TimeSpan.FromSeconds(6));
        Assert.True(a.IsStalled);
        Assert.False(b.IsStalled); Assert.True(b.IsRunning);
        long before = b.Published; Assert.True(WaitUntil(() => b.Published > before + 10));
        Assert.True(b.TryTake(TimeSpan.FromSeconds(1), out var f, out _, out _)); f!.Dispose();
        unblockA.Set(); Assert.True(a.WaitForExit(TimeSpan.FromSeconds(5)));
        b.Stop(); Assert.True(b.WaitForExit(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, releasedA); Assert.Equal(1, releasedB); Assert.Equal(0, b.StaleDiscarded);
    }

    // ---------------------------------------------------------------- adapter

    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed record Attached(OpenCvCameraAdapter Adapter, LatestFrameReader<Mat> Reader, ManualResetEventSlim Unblock, FakeClock Clock, Func<int> Released);

    // Attaches a reader whose source yields one frame and then blocks (half-open socket) until Unblock is set.
    private static Attached AttachBlockingReader(OpenCvCameraAdapter adapter, FakeClock clock, int[] releasedBox)
    {
        var unblock = new ManualResetEventSlim(); int calls = 0;
        var reader = new LatestFrameReader<Mat>(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) { clock.Advance(TimeSpan.FromMilliseconds(40)); return new Mat(48, 64, MatType.CV_8UC3, Scalar.All(90)); }
            unblock.Wait(); return new Mat(48, 64, MatType.CV_8UC3, Scalar.All(120));
        }, () => Interlocked.Increment(ref releasedBox[0]), utcNow: () => clock.Now, stallTimeout: StallTimeout, monotonicMs: () => clock.ElapsedMs);
        typeof(OpenCvCameraAdapter).GetField("_reader", Private)!.SetValue(adapter, reader);
        typeof(OpenCvCameraAdapter).GetField("_awaitingFirstFrame", Private)!.SetValue(adapter, true);
        reader.Start("stall-adapter");
        Assert.True(WaitUntil(() => reader.Published == 1));
        return new(adapter, reader, unblock, clock, () => Volatile.Read(ref releasedBox[0]));
    }

    [Fact]
    public async Task RTSPSTALL_AdapterReportsDisconnectedOnStallAndRetiresTheBlockedReaderWithinTheBound()
    {
        var adapter = new OpenCvCameraAdapter("stall-test", "Stall test") { StallTimeout = StallTimeout, MaxOutstandingStalledReaders = 2 };
        var released = new int[1]; var clock = new FakeClock(T0);
        var att = AttachBlockingReader(adapter, clock, released);
        try
        {
            Assert.True(adapter.IsConnected); Assert.False(adapter.IsStalled);
            Assert.NotNull(await adapter.CaptureFrameAsync());                              // the one fresh frame
            clock.Advance(TimeSpan.FromSeconds(6));                                          // half-open: nothing arrives
            Assert.False(adapter.IsConnected);                                               // worker loop will reconnect
            Assert.True(adapter.IsStalled); Assert.NotNull(adapter.StallReason);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(await adapter.CaptureFrameAsync());                                  // nothing stale is ever handed out
            Assert.True(sw.ElapsedMilliseconds < 1500);

            await adapter.DisconnectAsync();                                                 // reconnect path: retire the reader
            Assert.Equal(1, adapter.OutstandingStalledReaders);                              // still inside its native read
            Assert.Equal((1L, 0L), adapter.StallStats);
            Assert.Equal(0, att.Released());                                                 // not disposed under the running read
            Assert.False(adapter.IsDrainingStream); Assert.False(adapter.IsConnected);

            att.Unblock.Set();                                                               // the backend finally returns
            Assert.True(WaitUntil(() => adapter.OutstandingStalledReaders == 0));
            Assert.Equal(1, att.Released());
            Assert.Equal((1L, 1L), adapter.StallStats);                                      // the late frame was discarded as buffered history
            Assert.Equal(1, att.Reader.StaleDiscarded);
        }
        finally { adapter.Dispose(); att.Unblock.Set(); att.Unblock.Dispose(); }
    }

    [Fact]
    public async Task RTSPSTALL_ConnectRefusesToPileUpBlockedReadersBeyondTheBound()
    {
        var adapter = new OpenCvCameraAdapter("stall-bound", "Stall bound") { StallTimeout = StallTimeout, MaxOutstandingStalledReaders = 2 };
        var released = new int[1]; var clock = new FakeClock(T0);
        var first = AttachBlockingReader(adapter, clock, released);
        clock.Advance(TimeSpan.FromSeconds(6)); Assert.True(adapter.IsStalled);
        await adapter.DisconnectAsync();
        Assert.Equal(1, adapter.OutstandingStalledReaders);
        adapter.EnsureReaderCapacity();                                                      // one outstanding: a reconnect may proceed

        var second = AttachBlockingReader(adapter, clock, released);
        clock.Advance(TimeSpan.FromSeconds(6)); Assert.True(adapter.IsStalled);
        await adapter.DisconnectAsync();
        Assert.Equal(2, adapter.OutstandingStalledReaders);
        var ex = Assert.Throws<InvalidOperationException>(() => adapter.EnsureReaderCapacity());  // bound reached: no third native session
        Assert.Contains("bound 2", ex.Message);
        Assert.Equal((2L, 0L), adapter.StallStats);

        first.Unblock.Set();
        Assert.True(WaitUntil(() => adapter.OutstandingStalledReaders == 1));
        adapter.EnsureReaderCapacity();                                                      // capacity returns as readers exit
        second.Unblock.Set();
        Assert.True(WaitUntil(() => adapter.OutstandingStalledReaders == 0));
        Assert.Equal(2, first.Released());                                                   // every source released exactly once
        Assert.Equal((2L, 2L), adapter.StallStats);
        adapter.Dispose(); first.Unblock.Dispose(); second.Unblock.Dispose();
    }

    [Fact]
    public async Task RTSPSTALL_RepeatedRecoveryCyclesStayBoundedAndReleaseEverySource()
    {
        var adapter = new OpenCvCameraAdapter("stall-cycles", "Stall cycles") { StallTimeout = StallTimeout, MaxOutstandingStalledReaders = 2 };
        var released = new int[1]; var clock = new FakeClock(T0); var pending = new List<Attached>();
        for (int cycle = 1; cycle <= 4; cycle++)
        {
            var att = AttachBlockingReader(adapter, clock, released);
            Assert.True(adapter.IsConnected);
            clock.Advance(TimeSpan.FromSeconds(6));
            Assert.False(adapter.IsConnected);
            await adapter.DisconnectAsync();
            pending.Add(att);
            Assert.InRange(adapter.OutstandingStalledReaders, 1, 2);
            if (adapter.OutstandingStalledReaders == 2)
            {
                Assert.Throws<InvalidOperationException>(() => adapter.EnsureReaderCapacity());
                pending[0].Unblock.Set(); pending.RemoveAt(0);                                // the oldest native read returns
                Assert.True(WaitUntil(() => adapter.OutstandingStalledReaders == 1));
            }
            adapter.EnsureReaderCapacity();
        }
        foreach (var p in pending) p.Unblock.Set();
        Assert.True(WaitUntil(() => adapter.OutstandingStalledReaders == 0));
        Assert.Equal(4, Volatile.Read(ref released[0]));
        Assert.Equal((4L, 4L), adapter.StallStats);
        adapter.Dispose();
    }

    // ---------------------------------------------------------------- pipeline admission

    [Fact]
    public void RTSPSTALL_AdmissionFencesRetiredCaptureAndLateFramesButNotLegacyOrFreshOnes()
    {
        var maxAge = TimeSpan.FromSeconds(10);
        Assert.Null(CaptureAdmission.Evaluate(3, 3, T0, T0.AddSeconds(2), maxAge));                       // fresh, current connection
        Assert.Null(CaptureAdmission.Evaluate(0, 3, T0, T0.AddSeconds(2), maxAge));                       // no capture metadata: never fenced
        Assert.Null(CaptureAdmission.Evaluate(0, 3, T0, T0.AddHours(1), maxAge));                         // not even by age
        Assert.Null(CaptureAdmission.Evaluate(3, null, T0, T0.AddSeconds(2), maxAge));                    // no registered connection: generation fence decides
        Assert.Equal(FrameDisposition.RetiredCapture, CaptureAdmission.Evaluate(2, 3, T0, T0.AddSeconds(2), maxAge));   // earlier connection
        Assert.Equal(FrameDisposition.StaleCapture, CaptureAdmission.Evaluate(3, 3, T0, T0.AddSeconds(11), maxAge));    // waited too long
        Assert.Equal(FrameDisposition.RetiredCapture, CaptureAdmission.Evaluate(2, 3, T0, T0.AddSeconds(11), maxAge));  // retirement wins
        Assert.Null(CaptureAdmission.Evaluate(3, 3, T0, T0.AddSeconds(10), maxAge));                      // boundary inclusive
    }

    [Fact]
    public void RTSPSTALL_StabilizerAccountsForStaleAndRetiredCaptureDropsSeparately()
    {
        var s = new RecognitionStabilizer(Options.Create(new CampusGuard.VisionWorker.Configuration.RecognitionSettings()));
        var order = new CameraFrameOrder("camera:1", 1, 1);
        s.RecordDroppedFrame(order, FrameDisposition.StaleCapture);
        s.RecordDroppedFrame(order, FrameDisposition.RetiredCapture);
        s.RecordDroppedFrame(order, FrameDisposition.RetiredCapture);
        Assert.Equal(new FrameOrderingStatistics(0, 0, 0, 0, 0, 1, 2), s.GetOrderingStatistics()["camera:1"]);
    }

    [Fact]
    public void RTSPSTALL_FrameTaskCarriesTheCaptureEpochWithoutChangingItsOrder()
    {
        var task = new CameraFrameTask("cam", "Entry", "Face", new byte[1], T0, RuntimeKey: "camera:1", PipelineGeneration: 2, CaptureSequence: 9, CaptureEpoch: 4);
        Assert.Equal(4, task.CaptureEpoch);
        Assert.Equal(new CameraFrameOrder("camera:1", 2, 9), task.Order);
        Assert.Equal(0, new CameraFrameTask("cam", "Entry", "Face", new byte[1], T0).CaptureEpoch);
    }
}
