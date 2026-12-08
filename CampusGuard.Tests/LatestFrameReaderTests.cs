using System.Collections.Concurrent;
using System.Reflection;
using CampusGuard.Infrastructure.Hardware;
using OpenCvSharp;

namespace CampusGuard.Tests;

// RTSP backlog correction: the reader drains a source on its own thread and keeps
// only the newest frame; consumers take ownership exactly once.
public class LatestFrameReaderTests
{
    private sealed class FakeFrame(int id) : IDisposable
    {
        public int Id { get; } = id;
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    private static bool WaitUntil(Func<bool> condition) => TestWaits.Until(condition);

    [Fact]
    public void RTSPDRAIN_SlowConsumerReceivesOnlyTheNewestFrameAndStaleFramesAreDisposed()
    {
        var made = new List<FakeFrame>(); int next = 0; int released = 0;
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            if (next >= 50) { Thread.Sleep(5); return null; }
            var f = new FakeFrame(++next); lock (made) made.Add(f); return f;
        }, () => Interlocked.Increment(ref released));
        reader.Start("test-slow-consumer");
        Assert.True(WaitUntil(() => reader.Published == 50));
        Assert.True(reader.TryTake(TestWaits.Signal, out var frame, out long seq, out _));
        Assert.Equal(50, frame!.Id); Assert.Equal(50, seq);
        Assert.Equal(49, reader.Replaced);
        lock (made) Assert.All(made.Where(f => f.Id < 50), f => Assert.Equal(1, f.Disposals));   // stale frames disposed once
        Assert.Equal(0, frame.Disposals);                                                         // ownership transferred
        Assert.False(reader.TryTake(TimeSpan.FromMilliseconds(100), out _, out _, out _));        // nothing new: no re-delivery
        frame.Dispose();
        reader.Stop(); Assert.True(reader.WaitForExit(TestWaits.Signal)); Assert.Equal(1, released);
    }

    [Fact]
    public async Task RTSPDRAIN_ConcurrentPollingNeverHandsOutAFrameTwice()
    {
        using var produce = new SemaphoreSlim(0); int next = 0;
        var reader = new LatestFrameReader<FakeFrame>(() => produce.Wait(50) ? new FakeFrame(Interlocked.Increment(ref next)) : null, () => { });
        reader.Start("test-concurrent");
        var taken = new ConcurrentBag<(int Id, long Seq)>(); using var done = new CancellationTokenSource();
        var pollers = Enumerable.Range(0, 4).Select(poller => Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
                if (reader.TryTake(TimeSpan.FromMilliseconds(20), out var f, out long s, out _)) { taken.Add((f!.Id, s)); f.Dispose(); }
        })).ToArray();
        for (int i = 0; i < 400; i++) { produce.Release(); if (i % 7 == 0) Thread.Sleep(1); }
        Assert.True(WaitUntil(() => reader.Published == 400));
        // The pollers drain the last retained frame on their own schedule. Wait
        // (bounded) until every published frame is taken or replaced instead of a
        // fixed 100 ms grace, which lost that race under full-suite load.
        Assert.True(WaitUntil(() => reader.Published == reader.Taken + reader.Replaced));
        done.Cancel(); await Task.WhenAll(pollers);
        Assert.Equal(taken.Count, taken.Select(t => t.Id).Distinct().Count());                    // no duplicates
        Assert.All(taken, t => Assert.Equal(t.Id, t.Seq));
        Assert.Equal(reader.Published, reader.Taken + reader.Replaced);                           // every frame accounted for
        reader.Stop(); Assert.True(reader.WaitForExit(TestWaits.Signal));
    }

    [Fact]
    public void RTSPDRAIN_StopDuringABlockedNativeReadNeverPublishesAndReleasesOnTheReaderThread()
    {
        using var inRead = new ManualResetEventSlim(); using var unblock = new ManualResetEventSlim();
        int calls = 0, released = 0, releaseThread = -1; FakeFrame? late = null;
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) return new FakeFrame(1);
            inRead.Set(); unblock.Wait(); late = new FakeFrame(2); return late;
        }, () => { Interlocked.Increment(ref released); releaseThread = Environment.CurrentManagedThreadId; });
        reader.Start("test-blocked-read");
        Assert.True(inRead.Wait(TestWaits.Signal));                                         // reader is inside the "native" call
        var sw = System.Diagnostics.Stopwatch.StartNew();
        reader.Stop();
        Assert.True(sw.ElapsedMilliseconds < 500);                                                 // Stop never waits on the native read
        Assert.Equal(0, released);                                                                 // source NOT released under a running read
        Assert.False(reader.IsRunning);
        Assert.False(reader.TryTake(TimeSpan.FromMilliseconds(50), out _, out _, out _));          // retained frame withdrawn by Stop
        Assert.False(reader.WaitForExit(TimeSpan.FromMilliseconds(100)));
        unblock.Set();
        Assert.True(reader.WaitForExit(TestWaits.Signal));
        Assert.Equal(1, late!.Disposals); Assert.Equal(1, reader.DiscardedAfterStop);              // late frame disposed, never published
        Assert.Equal(1, reader.Published); Assert.Equal(1, released);
        Assert.NotEqual(Environment.CurrentManagedThreadId, releaseThread);
    }

    [Fact]
    public void RTSPDRAIN_WaitingConsumerIsWokenByStop()
    {
        var reader = new LatestFrameReader<FakeFrame>(() => { Thread.Sleep(10); return null; }, () => { });
        reader.Start("test-wake");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // The consumer has its own thread and the test never yields, so the < 3 s claim measures
        // the wake-up by Stop, not how long a busy thread pool took to schedule the consumer.
        bool taken = true;
        var consumer = new Thread(() => taken = reader.TryTake(TimeSpan.FromSeconds(10), out _, out _, out _)) { IsBackground = true };
        consumer.Start();
        Thread.Sleep(100); reader.Stop();
        Assert.True(consumer.Join(TestWaits.Signal)); Assert.False(Volatile.Read(ref taken));
        Assert.True(sw.ElapsedMilliseconds < 3000);
        Assert.True(reader.WaitForExit(TestWaits.Signal));
    }

    [Fact]
    public void RTSPDRAIN_ReadExceptionFaultsTheReaderReleasesOnceAndDisposesTheRetainedFrame()
    {
        int calls = 0, released = 0; FakeFrame? retained = null;
        var reader = new LatestFrameReader<FakeFrame>(() =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1) return retained = new FakeFrame(1);
            if (n == 2) { Thread.Sleep(30); throw new InvalidOperationException("native decoder failure"); }
            return null;
        }, () => Interlocked.Increment(ref released));
        reader.Start("test-fault");
        Assert.True(reader.WaitForExit(TestWaits.Signal));
        Assert.True(reader.IsFaulted); Assert.False(reader.IsRunning);
        Assert.Equal(1, released); Assert.Equal(1, retained!.Disposals);
        Assert.False(reader.TryTake(TimeSpan.FromMilliseconds(50), out _, out _, out _));
        reader.Stop(); Assert.Equal(1, released);                                                  // release exactly once
    }

    [Fact]
    public void RTSPDRAIN_EmptyReadsAreCountedAndTheReaderRecovers()
    {
        int calls = 0;
        var reader = new LatestFrameReader<FakeFrame>(() => Interlocked.Increment(ref calls) <= 3 ? null : new FakeFrame(calls), () => { }, failureBackoffMs: 1);
        reader.Start("test-empty");
        Assert.True(reader.TryTake(TestWaits.Signal, out var f, out _, out _));
        Assert.Equal(3, reader.ReadFailures); f!.Dispose();
        reader.Stop(); Assert.True(reader.WaitForExit(TestWaits.Signal));
    }

    [Fact]
    public void RTSPDRAIN_CaptureTimesComeFromDecodeAndIncreaseWithSequence()
    {
        var t = new DateTime(2026, 10, 31, 9, 0, 0, DateTimeKind.Utc); long tick = 0; using var produce = new SemaphoreSlim(0);
        var reader = new LatestFrameReader<FakeFrame>(() => produce.Wait(50) ? new FakeFrame(1) : null, () => { },
            utcNow: () => t.AddMilliseconds(100 * Interlocked.Increment(ref tick)));
        reader.Start("test-clock");
        var seen = new List<(long Seq, DateTime At)>();
        for (int i = 0; i < 5; i++)
        {
            produce.Release();
            Assert.True(reader.TryTake(TestWaits.Signal, out var f, out long s, out DateTime at)); f!.Dispose();
            seen.Add((s, at));
        }
        Assert.Equal(seen.OrderBy(x => x.Seq), seen);
        Assert.True(seen.Zip(seen.Skip(1)).All(p => p.Second.At > p.First.At && p.Second.Seq > p.First.Seq));
        Assert.Equal(t.AddMilliseconds(100), seen[0].At);
        reader.Stop(); Assert.True(reader.WaitForExit(TestWaits.Signal));
    }

    [Theory]
    [InlineData("rtsp://user:pw@192.168.1.108:554/cam/realmonitor?channel=1&subtype=0", true)]
    [InlineData("RTSP://host/stream", true)]
    [InlineData("rtsps://host/stream", true)]
    [InlineData("http://host/video.mjpg", true)]
    [InlineData("https://host/video", true)]
    [InlineData("rtmp://host/live", true)]
    [InlineData("0", false)]
    [InlineData("1", false)]
    [InlineData(@"C:\recordings\gate.mp4", false)]
    [InlineData("gate.mp4", false)]
    [InlineData("file:///C:/recordings/gate.mp4", false)]
    [InlineData("", false)]
    public void RTSPDRAIN_OnlyNetworkStreamsAreDrainedUsbAndFilesKeepSequentialReads(string source, bool drained) =>
        Assert.Equal(drained, OpenCvCameraAdapter.IsNetworkStream(source));

    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static (OpenCvCameraAdapter Adapter, LatestFrameReader<Mat> Reader, SemaphoreSlim Produce, Func<int> Released) AttachReader()
    {
        var adapter = new OpenCvCameraAdapter("rtsp-drain-test", "RTSP drain test");
        var produce = new SemaphoreSlim(0); int released = 0; int shade = 0;
        var reader = new LatestFrameReader<Mat>(
            () => produce.Wait(50) ? new Mat(48, 64, MatType.CV_8UC3, Scalar.All(Interlocked.Add(ref shade, 40) % 250)) : null,
            () => Interlocked.Increment(ref released));
        typeof(OpenCvCameraAdapter).GetField("_reader", Private)!.SetValue(adapter, reader);
        typeof(OpenCvCameraAdapter).GetField("_awaitingFirstFrame", Private)!.SetValue(adapter, true);
        reader.Start("test-adapter");
        return (adapter, reader, produce, () => Volatile.Read(ref released));
    }

    [Fact]
    public async Task RTSPDRAIN_AdapterHandsOffTheNewestFrameOnceWithItsDecodeTime()
    {
        var (adapter, reader, produce, released) = AttachReader();
        try
        {
            Assert.True(adapter.IsConnected); Assert.True(adapter.IsDrainingStream);
            produce.Release(3);
            Assert.True(WaitUntil(() => reader.Published == 3));
            var before = DateTime.UtcNow;
            byte[]? jpeg = await adapter.CaptureFrameAsync();
            Assert.NotNull(jpeg);
            using (var decoded = Cv2.ImDecode(jpeg!, ImreadModes.Color)) { Assert.Equal(64, decoded.Width); Assert.Equal(48, decoded.Height); }
            Assert.NotNull(adapter.LastFrameCapturedUtc); Assert.True(adapter.LastFrameCapturedUtc <= before);
            Assert.Equal((3L, 2L, 1L), adapter.DrainStats);                                       // two stale frames skipped
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(await adapter.CaptureFrameAsync());                                         // no new frame: no re-delivery
            Assert.InRange(sw.ElapsedMilliseconds, 700, 3000);                                      // bounded wait (FrameWait = 1 s)
        }
        finally { await adapter.DisconnectAsync(); produce.Dispose(); }
        Assert.Equal(1, released());
    }

    [Fact]
    public async Task RTSPDRAIN_DisconnectStopsTheReaderAndAnObsoleteReaderCannotPublish()
    {
        var (adapter, reader, produce, released) = AttachReader();
        produce.Release();
        Assert.True(WaitUntil(() => reader.Published == 1));
        await adapter.DisconnectAsync();                                                            // reconnect/retirement/shutdown path
        Assert.False(adapter.IsConnected); Assert.False(adapter.IsDrainingStream);
        Assert.False(reader.IsRunning); Assert.Equal(1, released());
        produce.Release(5);
        Thread.Sleep(150);
        Assert.Equal(1, reader.Published);                                                         // stopped reader publishes nothing more
        Assert.Null(await adapter.CaptureFrameAsync());                                             // and the adapter returns nothing from it
        Assert.Equal((1L, 0L, 0L), adapter.DrainStats);                                             // counters survive the disconnect
        adapter.Dispose(); produce.Dispose();
        Assert.Equal(1, released());
    }
}
