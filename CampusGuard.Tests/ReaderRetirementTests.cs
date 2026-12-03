using System.Reflection;
using CampusGuard.Infrastructure.Hardware;
using OpenCvSharp;

namespace CampusGuard.Tests;

[CollectionDefinition("ReaderRetirementBlocking", DisableParallelization = true)]
public sealed class ReaderRetirementBlockingCollection { }

[Collection("ReaderRetirementBlocking")]
public class ReaderRetirementTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly TimeSpan SyncWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task RETIREMENT_BlockedReadsStayBoundedUntilTheyReturnAndFreshCaptureRecovers()
    {
        using var harness = new RetirementHarness();
        var adapter = harness.CreateAdapter();
        var first = harness.Attach(adapter);
        Assert.True(first.ReadEntered.Wait(SyncWait));
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        first.AdvancePastStall();
        Assert.True(adapter.IsStalled);
        Assert.False(adapter.IsConnected);
        Assert.Null(await adapter.CaptureFrameAsync());
        await adapter.DisconnectAsync();
        Assert.Equal(1, adapter.OutstandingStalledReaders);
        adapter.EnsureReaderCapacity();

        var second = harness.Attach(adapter);
        Assert.True(second.ReadEntered.Wait(SyncWait));
        Assert.Equal(2, adapter.OutstandingCaptureReaders);
        second.AdvancePastStall();
        Assert.True(adapter.IsStalled);
        await adapter.DisconnectAsync();
        Assert.Equal(2, adapter.OutstandingStalledReaders);
        await AssertConnectIsBounded(adapter);

        foreach (var source in new[] { first, second })
        {
            Assert.Equal(1, source.ReadCalls);
            Assert.Equal(1, source.ActiveReads);
            Assert.Equal(0, source.ReleaseCalls);
            Assert.Null(source.LateFrame);
            Assert.False(source.Reader.HasExited);
        }

        first.UnblockRead.Set();
        first.Join();
        AssertLateFrameDisposedOnce(first);
        Assert.Equal(1L, first.Reader.StaleDiscarded);
        Assert.Equal(0L, first.Reader.Published);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        Assert.Equal(1, adapter.OutstandingStalledReaders);
        adapter.EnsureReaderCapacity();

        var fresh = harness.Attach(adapter, freshFirst: true);
        Assert.True(fresh.ReadEntered.Wait(SyncWait));
        Assert.True(adapter.IsConnected);
        Assert.False(adapter.IsStalled);
        Assert.Equal(2, adapter.OutstandingCaptureReaders);
        await AssertFreshCapture(adapter);
        Assert.Equal(1L, fresh.Reader.Taken);
        Assert.Equal(1, fresh.FirstFrame!.Disposals);
        Assert.Equal(0, second.ReleaseCalls);

        fresh.Reader.Stop();
        fresh.UnblockRead.Set();
        fresh.Join();
        await adapter.DisconnectAsync();
        AssertLateFrameDisposedOnce(fresh);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);

        second.UnblockRead.Set();
        second.Join();
        AssertLateFrameDisposedOnce(second);
        Assert.Equal(1L, second.Reader.StaleDiscarded);
        Assert.Equal(0L, second.Reader.Published);
        Assert.Equal(0, adapter.OutstandingCaptureReaders);
        Assert.Equal(0, adapter.OutstandingStalledReaders);
        Assert.Null(await adapter.CaptureFrameAsync());
    }

    [Fact]
    public async Task RETIREMENT_ReplacementAdaptersWithTheSameDeviceIdShareAdmission()
    {
        using var harness = new RetirementHarness();
        var original = harness.CreateAdapter();
        var first = harness.Attach(original);
        Assert.True(first.ReadEntered.Wait(SyncWait));
        first.AdvancePastStall();
        Assert.True(original.IsStalled);
        original.Dispose();

        var replacement = harness.CreateAdapter();
        Assert.Equal(original.DeviceId, replacement.DeviceId);
        Assert.Equal(1, replacement.OutstandingCaptureReaders);
        Assert.Equal(0, replacement.OutstandingStalledReaders);
        replacement.EnsureReaderCapacity();
        var second = harness.Attach(replacement);
        Assert.True(second.ReadEntered.Wait(SyncWait));
        second.AdvancePastStall();
        Assert.True(replacement.IsStalled);
        replacement.Dispose();

        OpenCvCameraAdapter latest = replacement;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            latest = harness.CreateAdapter();
            Assert.Equal(original.DeviceId, latest.DeviceId);
            Assert.Equal(0, latest.OutstandingStalledReaders);
            await AssertConnectIsBounded(latest);
        }
        Assert.Equal(1, first.ReadCalls);
        Assert.Equal(1, second.ReadCalls);
        Assert.Equal(0, first.ReleaseCalls);
        Assert.Equal(0, second.ReleaseCalls);

        first.UnblockRead.Set();
        first.Join();
        AssertLateFrameDisposedOnce(first);
        Assert.Equal(1, latest.OutstandingCaptureReaders);
        latest.EnsureReaderCapacity();
        var fresh = harness.Attach(latest, freshFirst: true);
        Assert.True(fresh.ReadEntered.Wait(SyncWait));
        await AssertFreshCapture(latest);
        Assert.Equal(2, latest.OutstandingCaptureReaders);
        fresh.Reader.Stop();
        fresh.UnblockRead.Set();
        fresh.Join();
        await latest.DisconnectAsync();

        second.UnblockRead.Set();
        second.Join();
        AssertLateFrameDisposedOnce(second);
        AssertLateFrameDisposedOnce(fresh);
        Assert.Equal(0, latest.OutstandingCaptureReaders);
        Assert.Equal(0, original.OutstandingCaptureReaders);
        Assert.Equal(0, replacement.OutstandingCaptureReaders);
    }

    [Fact]
    public async Task RETIREMENT_BlockedNativeReleaseKeepsAdmissionUntilItCompletes()
    {
        using var harness = new RetirementHarness();
        var adapter = harness.CreateAdapter();
        var source = harness.Attach(adapter, blockRelease: true);
        Assert.True(source.ReadEntered.Wait(SyncWait));
        source.Reader.Stop();
        source.UnblockRead.Set();
        Assert.True(source.ReleaseEntered.Wait(SyncWait));
        Assert.Equal(0, source.ActiveReads);
        Assert.Equal(1, source.ReleaseCalls);
        Assert.Equal(0, source.CompletedReleases);
        Assert.True(source.Reader.SourceReleased); // This flag means callback entered, not callback completed.
        Assert.False(source.Reader.HasExited);
        Assert.Equal(1, source.LateFrame!.Disposals);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);

        var opening = harness.Reserve(adapter);
        await AssertConnectIsBounded(adapter);
        Assert.Equal(1, adapter.OutstandingStalledReaders);
        Assert.Equal(1, source.ReadCalls);
        Assert.Equal(0, opening.ReadCalls);
        Assert.Equal(0, source.CompletedReleases);
        Assert.Equal(2, adapter.OutstandingCaptureReaders);

        source.UnblockRelease.Set();
        source.Join();
        AssertLateFrameDisposedOnce(source);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        Assert.Equal(0, adapter.OutstandingStalledReaders);
        adapter.EnsureReaderCapacity();
        opening.Reader.Stop();
        Assert.Equal(1, opening.CompletedReleases);
        Assert.Equal(0, adapter.OutstandingCaptureReaders);
    }

    [Fact]
    public async Task RETIREMENT_DisposeForbidsReconnectWithoutReleasingAnActiveRead()
    {
        using var harness = new RetirementHarness();
        var adapter = harness.CreateAdapter();
        var source = harness.Attach(adapter);
        Assert.True(source.ReadEntered.Wait(SyncWait));
        adapter.Dispose();
        adapter.Dispose();

        string missingFile = MissingLocalFile();
        for (int attempt = 0; attempt < 3; attempt++)
            await Assert.ThrowsAsync<ObjectDisposedException>(() => adapter.ConnectAsync(missingFile));
        Assert.False(adapter.IsConnected);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        Assert.Equal(1, adapter.OutstandingStalledReaders);
        Assert.Equal(1, source.ActiveReads);
        Assert.Equal(1, source.ReadCalls);
        Assert.Equal(0, source.ReleaseCalls);
        Assert.Null(source.LateFrame);
        source.Reader.Stop();
        Assert.Equal(0, source.ReleaseCalls);

        source.UnblockRead.Set();
        source.Join();
        AssertLateFrameDisposedOnce(source);
        Assert.Equal(1L, source.Reader.DiscardedAfterStop);
        Assert.Equal(0L, source.Reader.Published);
        Assert.Equal(0, adapter.OutstandingCaptureReaders);
        Assert.Equal(0, adapter.OutstandingStalledReaders);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => adapter.ConnectAsync(missingFile));
    }

    [Fact]
    public async Task RETIREMENT_InProgressOpenReservationsCountBeforeAnyReaderStarts()
    {
        using var harness = new RetirementHarness();
        var firstAdapter = harness.CreateAdapter();
        var secondAdapter = harness.CreateAdapter();
        var replacement = harness.CreateAdapter();
        var firstOpening = harness.Reserve(firstAdapter);
        Assert.Equal(1, replacement.OutstandingCaptureReaders);
        var secondOpening = harness.Reserve(secondAdapter);
        Assert.False(firstAdapter.IsConnected);
        Assert.False(secondAdapter.IsConnected);
        Assert.Equal(0, replacement.OutstandingStalledReaders);
        await AssertConnectIsBounded(replacement);
        Assert.Equal(0, firstOpening.ReadCalls);
        Assert.Equal(0, secondOpening.ReadCalls);
        Assert.Equal(0, firstOpening.ReleaseCalls);
        Assert.Equal(0, secondOpening.ReleaseCalls);

        var independent = harness.CreateAdapter(harness.DeviceId + "-independent");
        var independentOpening = harness.Reserve(independent);
        Assert.Equal(1, independent.OutstandingCaptureReaders);
        Assert.Equal(2, replacement.OutstandingCaptureReaders);
        independentOpening.Reader.Stop();
        Assert.Equal(0, independent.OutstandingCaptureReaders);
        Assert.Equal(2, replacement.OutstandingCaptureReaders);

        firstOpening.Reader.Stop();
        Assert.Equal(1, replacement.OutstandingCaptureReaders);
        replacement.EnsureReaderCapacity();
        secondOpening.Reader.Stop();
        Assert.Equal(1, firstOpening.CompletedReleases);
        Assert.Equal(1, secondOpening.CompletedReleases);
        Assert.Equal(0, replacement.OutstandingCaptureReaders);
        replacement.EnsureReaderCapacity();
    }

    [Fact]
    public void RETIREMENT_ReleaseFailureStillDisposesAndReturnsItsReservationExactlyOnce()
    {
        using var harness = new RetirementHarness();
        var adapter = harness.CreateAdapter();
        var opening = harness.Reserve(adapter);
        var otherOpening = harness.Reserve(adapter);
        var reservation = (Action)typeof(ReservedReader).GetField("_releaseReservation", Private)!.GetValue(opening)!;
        var releaseCapture = typeof(OpenCvCameraAdapter).GetMethod("ReleaseCapture", Private)!
            .CreateDelegate<Action<Action, Action, Action>>(adapter);
        var callbacks = new List<string>();

        releaseCapture(
            () =>
            {
                callbacks.Add("release");
                throw new InvalidOperationException("fake release failed for rtsp://fake:never-log-release-secret@example.invalid/private");
            },
            () => callbacks.Add("dispose"),
            reservation);

        Assert.Equal(new[] { "release", "dispose" }, callbacks);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        Assert.Null(adapter.CaptureCleanupError);
        Assert.Equal(0, opening.ReadCalls);
        opening.Reader.Stop(); // The harness owns the same idempotent reservation; this must not spend another slot.
        Assert.Equal(1, opening.CompletedReleases);
        Assert.Equal(1, adapter.OutstandingCaptureReaders);
        Assert.Equal(0, otherOpening.ReleaseCalls);
        otherOpening.Reader.Stop();
        Assert.Equal(0, adapter.OutstandingCaptureReaders);
        Assert.Null(adapter.CaptureCleanupError);
        adapter.EnsureReaderCapacity();
    }

    [Fact]
    public async Task RETIREMENT_DisposeFailureRetainsSharedAdmissionUntilSuccessfulCleanupRetry()
    {
        using var harness = new RetirementHarness();
        var original = harness.CreateAdapter();
        var opening = harness.Reserve(original);
        var reservation = (Action)typeof(ReservedReader).GetField("_releaseReservation", Private)!.GetValue(opening)!;
        var releaseCapture = typeof(OpenCvCameraAdapter).GetMethod("ReleaseCapture", Private)!
            .CreateDelegate<Action<Action, Action, Action>>(original);
        const string sensitiveMessage = "fake disposal failed for rtsp://fake:never-log-disposal-secret@example.invalid/private";
        var callbacks = new List<string>();

        try
        {
            releaseCapture(
                () => callbacks.Add("release"),
                () =>
                {
                    callbacks.Add("dispose");
                    throw new IOException(sensitiveMessage);
                },
                reservation);

            Assert.Equal(new[] { "release", "dispose" }, callbacks);
            Assert.Equal(1, original.OutstandingCaptureReaders);
            string? cleanupError = original.CaptureCleanupError;
            Assert.NotNull(cleanupError);
            Assert.Contains(nameof(IOException), cleanupError);
            Assert.DoesNotContain(sensitiveMessage, cleanupError);
            Assert.DoesNotContain("never-log-disposal-secret", cleanupError);
            Assert.DoesNotContain("example.invalid", cleanupError);
            original.Dispose();

            var replacement = harness.CreateAdapter();
            Assert.Equal(original.DeviceId, replacement.DeviceId);
            Assert.Equal(1, replacement.OutstandingCaptureReaders);
            Assert.Equal(cleanupError, replacement.CaptureCleanupError);
            var otherOpening = harness.Reserve(replacement);
            var capacityError = Assert.Throws<InvalidOperationException>(() => replacement.EnsureReaderCapacity());
            Assert.Contains(cleanupError, capacityError.Message);
            Assert.DoesNotContain(sensitiveMessage, capacityError.Message);
            Assert.DoesNotContain("never-log-disposal-secret", capacityError.Message);
            await AssertConnectIsBounded(replacement);
            var connectError = await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.ConnectAsync(MissingLocalFile()));
            Assert.Contains(cleanupError, connectError.Message);
            Assert.DoesNotContain(sensitiveMessage, connectError.Message);
            Assert.DoesNotContain("never-log-disposal-secret", connectError.Message);
            Assert.Equal(0, opening.ReadCalls);
            Assert.Equal(0, otherOpening.ReadCalls);
            Assert.Equal(0, opening.ReleaseCalls);

            // Only fake cleanup is retried: invoke production cleanup with successful native delegates.
            releaseCapture(() => { }, () => { }, reservation);
            Assert.Equal(1, replacement.OutstandingCaptureReaders);
            Assert.Equal(cleanupError, replacement.CaptureCleanupError);
            opening.Reader.Stop();
            Assert.Equal(1, replacement.OutstandingCaptureReaders);
            Assert.Equal(cleanupError, replacement.CaptureCleanupError);
            otherOpening.Reader.Stop();
            Assert.Equal(0, replacement.OutstandingCaptureReaders);
            Assert.Equal(0, original.OutstandingCaptureReaders);
            Assert.Null(replacement.CaptureCleanupError);
            Assert.Null(original.CaptureCleanupError);
            replacement.EnsureReaderCapacity();
        }
        finally
        {
            releaseCapture(() => { }, () => { }, reservation);
        }
    }

    private static string MissingLocalFile()
    {
        string path = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,
            $"__CampusGuard.ReaderRetirementTests-{Guid.NewGuid():N}", "missing.avi");
        Assert.True(Path.IsPathRooted(path));
        Assert.False(OpenCvCameraAdapter.IsNetworkStream(path));
        Assert.False(File.Exists(path));
        return path;
    }

    private static async Task AssertConnectIsBounded(OpenCvCameraAdapter adapter)
    {
        string missingFile = MissingLocalFile();
        var capacityError = Assert.Throws<InvalidOperationException>(() => adapter.EnsureReaderCapacity());
        Assert.Contains("bound 2", capacityError.Message);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ConnectAsync(missingFile));
            Assert.Contains("bound 2", error.Message); // An open failure for the local file is not an admission failure.
            Assert.Null(typeof(OpenCvCameraAdapter).GetField("_capture", Private)!.GetValue(adapter));
            Assert.Equal(2, adapter.OutstandingCaptureReaders);
        }
    }

    private static async Task AssertFreshCapture(OpenCvCameraAdapter adapter)
    {
        byte[]? jpeg = await adapter.CaptureFrameAsync();
        Assert.NotNull(jpeg);
        using var decoded = Cv2.ImDecode(jpeg!, ImreadModes.Color);
        Assert.False(decoded.Empty());
        Assert.Equal(64, decoded.Width);
        Assert.Equal(48, decoded.Height);
        Assert.InRange(Cv2.Mean(decoded).Val0, 185d, 195d); // Fresh frames are 190; late frames are 30.
        Assert.NotNull(adapter.LastFrameCapturedUtc);
    }

    private static void AssertLateFrameDisposedOnce(ReservedReader source)
    {
        Assert.True(source.Reader.HasExited);
        Assert.NotNull(source.LateFrame);
        Assert.True(source.LateFrame.IsDisposed);
        Assert.Equal(1, source.LateFrame.Disposals);
        Assert.Equal(1L, source.Reader.StaleDiscarded + source.Reader.DiscardedAfterStop);
        Assert.Equal(1, source.ReleaseCalls);
        Assert.Equal(1, source.CompletedReleases);
        Assert.Equal(0, source.UnsafeReleases);
        Assert.Equal(source.ReadThreadId, source.ReleaseThreadId);
    }

    // Reflection replaces native open/read only: Reserve invokes production admission, and Attach
    // installs a real LatestFrameReader<Mat> under _sync. Reserve alone models an in-progress open.
    // Recovery uses the actual CaptureFrameAsync/JPEG path, not a generated recording or native open.
    private sealed class RetirementHarness : IDisposable
    {
        private readonly List<OpenCvCameraAdapter> _adapters = new();
        private readonly List<ReservedReader> _sources = new();
        public string DeviceId { get; } = $"reader-retirement-{Guid.NewGuid():N}";

        public OpenCvCameraAdapter CreateAdapter(string? id = null)
        {
            var adapter = new OpenCvCameraAdapter(id ?? DeviceId, "Reader retirement test")
            {
                StallTimeout = StallTimeout,
                MaxOutstandingStalledReaders = 2
            };
            _adapters.Add(adapter);
            return adapter;
        }

        public ReservedReader Reserve(OpenCvCameraAdapter adapter, bool freshFirst = false, bool blockRelease = false)
        {
            var reserve = typeof(OpenCvCameraAdapter).GetMethod("ReserveReaderCapacity", Private)!
                .CreateDelegate<Func<Action>>(adapter);
            lock (typeof(OpenCvCameraAdapter).GetField("_sync", Private)!.GetValue(adapter)!)
            {
                var source = new ReservedReader(reserve(), freshFirst, blockRelease);
                _sources.Add(source);
                return source;
            }
        }

        public ReservedReader Attach(OpenCvCameraAdapter adapter, bool freshFirst = false, bool blockRelease = false)
        {
            var source = Reserve(adapter, freshFirst, blockRelease);
            lock (typeof(OpenCvCameraAdapter).GetField("_sync", Private)!.GetValue(adapter)!)
            {
                Assert.Null(typeof(OpenCvCameraAdapter).GetField("_reader", Private)!.GetValue(adapter));
                typeof(OpenCvCameraAdapter).GetField("_reader", Private)!.SetValue(adapter, source.Reader);
                typeof(OpenCvCameraAdapter).GetField("_awaitingFirstFrame", Private)!.SetValue(adapter, true);
                source.Reader.Start($"retirement-{DeviceId}");
            }
            return source;
        }

        public void Dispose()
        {
            // Open release gates first because Stop invokes release synchronously for unstarted readers.
            // Stop every reader before opening read gates; join all threads before disposing any events.
            foreach (var source in _sources) source.UnblockRelease.Set();
            foreach (var source in _sources) source.Reader.Stop();
            foreach (var source in _sources) source.UnblockRead.Set();
            foreach (var source in _sources) source.Join();
            try
            {
                foreach (var adapter in _adapters) adapter.Dispose();
            }
            finally
            {
                foreach (var source in _sources) source.DisposeEvents();
            }
        }
    }

    private sealed class ReservedReader
    {
        private readonly Action _releaseReservation;
        private readonly bool _freshFirst;
        private long _elapsedMs;
        private int _readCalls, _activeReads, _releaseCalls, _completedReleases, _unsafeReleases;
        public readonly ManualResetEventSlim ReadEntered = new();
        public readonly ManualResetEventSlim UnblockRead = new();
        public readonly ManualResetEventSlim ReleaseEntered = new();
        public readonly ManualResetEventSlim UnblockRelease;
        public LatestFrameReader<Mat> Reader { get; }
        public TrackedMat? FirstFrame { get; private set; }
        public TrackedMat? LateFrame { get; private set; }
        public int ReadCalls => Volatile.Read(ref _readCalls);
        public int ActiveReads => Volatile.Read(ref _activeReads);
        public int ReleaseCalls => Volatile.Read(ref _releaseCalls);
        public int CompletedReleases => Volatile.Read(ref _completedReleases);
        public int UnsafeReleases => Volatile.Read(ref _unsafeReleases);
        public int ReadThreadId { get; private set; }
        public int ReleaseThreadId { get; private set; }

        public ReservedReader(Action releaseReservation, bool freshFirst, bool blockRelease)
        {
            _releaseReservation = releaseReservation;
            _freshFirst = freshFirst;
            UnblockRelease = new ManualResetEventSlim(!blockRelease);
            Reader = new LatestFrameReader<Mat>(Read, Release,
                utcNow: () => new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc).AddMilliseconds(Interlocked.Read(ref _elapsedMs)),
                stallTimeout: StallTimeout, monotonicMs: () => Interlocked.Read(ref _elapsedMs));
        }

        public void AdvancePastStall() => Interlocked.Add(ref _elapsedMs, 6000);

        private Mat Read()
        {
            int call = Interlocked.Increment(ref _readCalls);
            Interlocked.Increment(ref _activeReads);
            ReadThreadId = Environment.CurrentManagedThreadId;
            try
            {
                if (_freshFirst && call == 1) return FirstFrame = new TrackedMat(190);
                ReadEntered.Set();
                UnblockRead.Wait(); // Intentionally indefinite: only the test or its cleanup can return this read.
                return LateFrame = new TrackedMat(30);
            }
            finally
            {
                Interlocked.Decrement(ref _activeReads);
            }
        }

        private void Release()
        {
            Interlocked.Increment(ref _releaseCalls);
            if (ActiveReads != 0) Interlocked.Increment(ref _unsafeReleases);
            ReleaseThreadId = Environment.CurrentManagedThreadId;
            ReleaseEntered.Set();
            UnblockRelease.Wait();
            _releaseReservation(); // Admission is returned only after read and native-release work have completed.
            Interlocked.Increment(ref _completedReleases);
        }

        public void Join() => ((Thread?)typeof(LatestFrameReader<Mat>).GetField("_thread", Private)!.GetValue(Reader))?.Join();

        public void DisposeEvents()
        {
            ReadEntered.Dispose();
            UnblockRead.Dispose();
            ReleaseEntered.Dispose();
            UnblockRelease.Dispose();
        }
    }

    private sealed class TrackedMat(int shade) : Mat(48, 64, MatType.CV_8UC3, Scalar.All(shade))
    {
        private int _disposals;
        public int Disposals => Volatile.Read(ref _disposals);

        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref _disposals);
            base.Dispose(disposing);
        }
    }
}
