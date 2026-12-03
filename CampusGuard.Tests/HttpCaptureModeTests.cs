using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Configuration;
using OpenCvSharp;

namespace CampusGuard.Tests;

[CollectionDefinition("HttpCaptureModeNative", DisableParallelization = true)]
public sealed class HttpCaptureModeNativeCollection { }

[Collection("HttpCaptureModeNative")]
public class HttpCaptureModeTests
{
    private const int RecordingFrames = 48;

    [Theory]
    [InlineData("http://host/recording.avi", true, false, true)]
    [InlineData("https://host/recording.avi", true, false, true)]
    [InlineData("http://host/video", true, false, true)]
    [InlineData("https://host/video", true, false, true)]
    [InlineData("http://host/live.mp4", true, false, true)]
    [InlineData("https://host/live.mp4", true, false, true)]
    [InlineData("HTTP://host/stream.mjpg?live=true", true, false, true)]
    [InlineData("HTTPS://host/camera/mjpeg", true, false, true)]
    [InlineData("RTSP://host/recording.mp4", true, true, true)]
    [InlineData("rtsps://host/stream", true, true, true)]
    [InlineData("rtmp://host/live", true, true, true)]
    [InlineData("0", false, false, false)]
    [InlineData("1", false, false, false)]
    [InlineData(@"C:\recordings\live.mp4", false, false, false)]
    [InlineData("live.mp4", false, false, false)]
    [InlineData("file:///C:/recordings/live.mp4", false, false, false)]
    [InlineData("", false, false, false)]
    [InlineData("ftp://host/live.mp4", false, false, false)]
    public void Policy_HttpRequiresExplicitOptInWithoutChangingTransportClassification(
        string source, bool network, bool defaultDrain, bool optedInDrain)
    {
        using var adapter = new OpenCvCameraAdapter(Guid.NewGuid().ToString("N"), "HTTP policy test");
        Assert.False(adapter.HttpSourceIsLive);
        Assert.Equal(network, OpenCvCameraAdapter.IsNetworkStream(source));
        Assert.Equal(defaultDrain, adapter.ShouldDrainSource(source));
        adapter.HttpSourceIsLive = true;
        Assert.Equal(optedInDrain, adapter.ShouldDrainSource(source));
        adapter.HttpSourceIsLive = false;
        Assert.Equal(defaultDrain, adapter.ShouldDrainSource(source));
    }

    [Fact]
    public void Settings_LiveHttpSourcesDefaultsEmptyAndBindsExactSourceStrings()
    {
        Assert.Empty(new CameraSettings().LiveHttpSources);
        using var defaults = new ConfigurationManager();
        defaults.AddInMemoryCollection(
            new Dictionary<string, string?> { ["CameraSettings:Name"] = "Binding control" });
        Assert.Empty(defaults.GetSection(CameraSettings.SectionName).Get<CameraSettings>()!.LiveHttpSources);

        string[] sources = ["http://localhost/Live.mp4?token=A%2FB", "https://localhost/feed?channel=2"];
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["CameraSettings:LiveHttpSources:0"] = sources[0],
                ["CameraSettings:LiveHttpSources:1"] = sources[1]
            });
        var settings = configuration.GetSection(CameraSettings.SectionName).Get<CameraSettings>();
        Assert.NotNull(settings);
        Assert.Equal(sources, settings.LiveHttpSources);
    }

    [Fact]
    public async Task Native_FiniteHttpRecordingPreservesAll48FramesForASlowConsumer()
    {
        string path = Path.Combine(Path.GetTempPath(), $"http-capture-{Guid.NewGuid():N}.avi");
        try
        {
            WriteRecording(path);
            await using var server = new LoopbackSource(File.ReadAllBytes(path));
            await RunNativeAsync(server.Url, false, server,
                adapter => AssertSequentialRecording(adapter, slowConsumer: true));
            Assert.Contains(server.Requests, request => request.StartsWith("GET ", StringComparison.Ordinal));
            Assert.Empty(server.Errors);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Native_LocalRecordingRemainsSequentialEvenWithHttpLiveOptIn()
    {
        string path = Path.Combine(Path.GetTempPath(), $"http-capture-local-{Guid.NewGuid():N}.avi");
        try
        {
            WriteRecording(path);
            await RunNativeAsync(path, true, null,
                adapter => AssertSequentialRecording(adapter, slowConsumer: false));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Native_ExplicitlyLiveHttpDrainsPacedMjpegWhileSlowConsumerAdvancesToNewerFrames()
    {
        await using var server = new LoopbackSource();
        await RunNativeAsync(server.Url, true, server, adapter =>
        {
            Assert.True(adapter.IsDrainingStream);
            Assert.True(adapter.IsConnected);
            // Allow native probing's buffered frames to drain before measuring the paced window.
            Thread.Sleep(300);
            const int sampleCount = 17;
            var samples = new List<LiveSample>();
            long epoch = Stopwatch.GetTimestamp();
            (long Decoded, long SkippedStale, long HandedOff) baseline = default;
            for (int i = 0; i < sampleCount; i++)
            {
                double remainingMs = i * 250.0 - Milliseconds(Stopwatch.GetTimestamp() - epoch);
                if (remainingMs > 0) Thread.Sleep(TimeSpan.FromMilliseconds(remainingMs));
                byte[]? jpeg = adapter.CaptureFrameAsync().GetAwaiter().GetResult();
                long received = Stopwatch.GetTimestamp();
                Assert.NotNull(jpeg);
                using var frame = Cv2.ImDecode(jpeg!, ImreadModes.Color);
                Assert.False(frame.Empty());
                Assert.Equal(new Size(320, 120), frame.Size());
                var sample = new LiveSample(ReadBits(frame, 72), ReadBits(frame, 8), ReadBits(frame, 40), received);
                Assert.True(server.Connections.TryGetValue(sample.ConnectionId, out var connection));
                Assert.True(connection!.Frames.TryGetValue(sample.Sequence, out var generated));
                Assert.Equal(generated!.SourceMs, sample.SourceMs);
                Assert.Equal((int)Milliseconds(generated.Tick - connection.Origin), sample.SourceMs);
                // Source generation time, not adapter decode time; this is deliberately not a sub-frame latency SLA.
                Assert.InRange(Milliseconds(received - generated.Tick), 0, 1500);
                samples.Add(sample);
                if (i == 0) baseline = adapter.DrainStats;
            }

            Assert.All(samples, sample => Assert.Equal(samples[0].ConnectionId, sample.ConnectionId));
            Assert.All(samples.Zip(samples.Skip(1)), pair =>
            {
                Assert.True(pair.Second.Sequence > pair.First.Sequence);
                Assert.True(pair.Second.SourceMs > pair.First.SourceMs);
            });
            double consumerPeriodMs = Milliseconds(samples[^1].Received - samples[0].Received) / (sampleCount - 1);
            Assert.InRange(consumerPeriodMs, 200, 400);

            var active = server.Connections[samples[0].ConnectionId];
            var generatedDuringConsumption = active.Frames.Values
                .Where(frame => frame.Tick >= samples[0].Received && frame.Tick <= samples[^1].Received)
                .OrderBy(frame => frame.Sequence).ToArray();
            Assert.True(generatedDuringConsumption.Length >= 35, "The source must run faster than the consumer.");
            double[] intervals = generatedDuringConsumption.Zip(generatedDuringConsumption.Skip(1),
                (first, second) => Milliseconds(second.Tick - first.Tick)).ToArray();
            Assert.InRange(intervals.Average(), 50, 90);
            Assert.All(intervals, interval => Assert.InRange(interval, 0, 500));
            Assert.All(generatedDuringConsumption, frame =>
                Assert.InRange(Milliseconds(frame.Tick - active.Origin) - frame.Sequence * 1000.0 / 15, -2, 500));

            var stats = adapter.DrainStats;
            Assert.InRange((double)(stats.Decoded - baseline.Decoded),
                generatedDuringConsumption.Length * 0.65, generatedDuringConsumption.Length + 12.0);
            Assert.True(stats.SkippedStale - baseline.SkippedStale >= sampleCount,
                "The native reader should replace frames while the consumer runs at about 4 fps.");
            Assert.Equal((long)sampleCount, stats.HandedOff);
            Assert.InRange((double)(samples[^1].Sequence - samples[0].Sequence),
                generatedDuringConsumption.Length * 0.65, generatedDuringConsumption.Length + 12.0);
            Assert.True(adapter.IsConnected);
            Assert.False(adapter.IsStalled);
        });
        Assert.Empty(server.Errors);
    }

    [Fact]
    public async Task Native_RepeatedFailedOpensReleaseCapacityBeforeHttpRecoveryAndSameIdReplacement()
    {
        string path = Path.Combine(Path.GetTempPath(), $"http-capture-recovery-{Guid.NewGuid():N}.avi");
        string missing = Path.Combine(Path.GetTempPath(), $"http-capture-missing-{Guid.NewGuid():N}.avi");
        try
        {
            WriteRecording(path);
            await using var server = new LoopbackSource(File.ReadAllBytes(path));
            Task operation = Task.Factory.StartNew(() =>
            {
                using var adapter = new OpenCvCameraAdapter($"http-recovery-{Guid.NewGuid():N}", "Native open recovery")
                {
                    MaxOutstandingStalledReaders = 2
                };
                OpenCvCameraAdapter? replacement = null;
                try
                {
                    var captureField = typeof(OpenCvCameraAdapter).GetField("_capture",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Assert.NotNull(captureField);
                    Assert.False(File.Exists(missing));
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        Assert.Equal(0, adapter.OutstandingCaptureReaders);
                        var error = Assert.Throws<InvalidOperationException>(
                            () => adapter.ConnectAsync(missing).GetAwaiter().GetResult());
                        Assert.StartsWith("Could not open camera stream source:", error.Message);
                        Assert.Contains(missing, error.Message);
                        Assert.Null(captureField.GetValue(adapter));
                        Assert.False(adapter.IsConnected);
                        Assert.False(adapter.IsDrainingStream);
                        Assert.Equal(0, adapter.OutstandingCaptureReaders);
                        Assert.Equal(0, adapter.OutstandingStalledReaders);
                        Assert.Null(adapter.CaptureCleanupError);
                    }

                    for (int connection = 0; connection < 2; connection++)
                    {
                        var current = adapter;
                        if (connection == 1)
                        {
                            replacement = new OpenCvCameraAdapter(adapter.DeviceId, "Same-ID native replacement")
                            {
                                MaxOutstandingStalledReaders = 2
                            };
                            current = replacement;
                        }
                        Assert.Equal(0, current.OutstandingCaptureReaders);
                        current.ConnectAsync(server.Url).GetAwaiter().GetResult();
                        Assert.True(current.IsConnected);
                        Assert.False(current.IsDrainingStream);
                        Assert.Equal(1, current.OutstandingCaptureReaders);
                        Assert.Equal(1, adapter.OutstandingCaptureReaders);
                        for (int sequence = 0; sequence < 3; sequence++)
                        {
                            Thread.Sleep(80);
                            byte[]? jpeg = current.CaptureFrameAsync().GetAwaiter().GetResult();
                            Assert.NotNull(jpeg);
                            using var frame = Cv2.ImDecode(jpeg!, ImreadModes.Color);
                            Assert.False(frame.Empty());
                            Assert.Equal(new Size(96, 64), frame.Size());
                            Assert.Equal(sequence, (int)Math.Round(frame.At<Vec3b>(10, 10).Item0 / 4.0));
                        }
                        Assert.Equal((0L, 0L, 0L), current.DrainStats);
                        current.DisconnectAsync().GetAwaiter().GetResult();
                        Assert.False(current.IsConnected);
                        Assert.Null(captureField.GetValue(current));
                        Assert.Equal(0, current.OutstandingCaptureReaders);
                        Assert.Null(current.CaptureCleanupError);
                    }
                }
                finally
                {
                    server.Stop();
                    try { adapter.DisconnectAsync().GetAwaiter().GetResult(); }
                    finally { replacement?.Dispose(); }
                    Assert.True(SpinWait.SpinUntil(
                        () => adapter.OutstandingCaptureReaders == 0 && adapter.OutstandingStalledReaders == 0,
                        TimeSpan.FromSeconds(35)), "Failed opens and replacement must leave no native reservation.");
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try { await operation.WaitAsync(TimeSpan.FromSeconds(30)); }
            finally
            {
                server.Stop();
                try { await operation.WaitAsync(TimeSpan.FromSeconds(40)); }
                finally { await server.DisposeAsync(); }
            }
            Assert.Empty(server.Errors);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Native_ReconnectSwitchesSequentialHttpToLiveAndBackWithoutLeakingReaders()
    {
        string path = Path.Combine(Path.GetTempPath(), $"http-capture-transition-{Guid.NewGuid():N}.avi");
        try
        {
            WriteRecording(path);
            await using var recording = new LoopbackSource(File.ReadAllBytes(path));
            await using var live = new LoopbackSource();
            Task operation = Task.Factory.StartNew(() =>
            {
                using var adapter = new OpenCvCameraAdapter($"http-transition-{Guid.NewGuid():N}", "Native mode transition")
                {
                    MaxOutstandingStalledReaders = 2
                };
                using var monitorStop = new CancellationTokenSource();
                int peakReaders = 0;
                Task monitor = Task.Factory.StartNew(() =>
                {
                    while (!monitorStop.IsCancellationRequested)
                    {
                        peakReaders = Math.Max(peakReaders, adapter.OutstandingCaptureReaders);
                        Thread.Sleep(5);
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    void AssertRecordingPrefix()
                    {
                        Assert.True(adapter.IsConnected);
                        Assert.False(adapter.IsDrainingStream);
                        Assert.Equal(1, adapter.OutstandingCaptureReaders);
                        var before = adapter.DrainStats;
                        for (int sequence = 0; sequence < 3; sequence++)
                        {
                            Thread.Sleep(80);
                            byte[]? jpeg = adapter.CaptureFrameAsync().GetAwaiter().GetResult();
                            Assert.NotNull(jpeg);
                            using var frame = Cv2.ImDecode(jpeg!, ImreadModes.Color);
                            Assert.False(frame.Empty());
                            Assert.Equal(new Size(96, 64), frame.Size());
                            Assert.Equal(sequence, (int)Math.Round(frame.At<Vec3b>(10, 10).Item0 / 4.0));
                        }
                        Assert.Equal(before, adapter.DrainStats);
                    }

                    adapter.ConnectAsync(recording.Url).GetAwaiter().GetResult();
                    Assert.False(adapter.HttpSourceIsLive);
                    adapter.HttpSourceIsLive = true;
                    Assert.True(adapter.ShouldDrainSource(recording.Url));
                    Assert.False(adapter.IsDrainingStream);
                    AssertRecordingPrefix();

                    adapter.ConnectAsync(live.Url).GetAwaiter().GetResult();
                    Assert.True(adapter.IsDrainingStream);
                    Assert.Equal(1, adapter.OutstandingCaptureReaders);
                    var readerField = typeof(OpenCvCameraAdapter).GetField("_reader",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Assert.NotNull(readerField);
                    var oldReader = Assert.IsType<LatestFrameReader<Mat>>(readerField.GetValue(adapter));
                    adapter.HttpSourceIsLive = false;
                    Assert.False(adapter.ShouldDrainSource(live.Url));
                    Assert.True(adapter.IsDrainingStream);
                    byte[]? liveJpeg = adapter.CaptureFrameAsync().GetAwaiter().GetResult();
                    Assert.NotNull(liveJpeg);
                    using (var frame = Cv2.ImDecode(liveJpeg!, ImreadModes.Color))
                    {
                        Assert.False(frame.Empty());
                        Assert.Equal(new Size(320, 120), frame.Size());
                        Assert.True(live.Connections.TryGetValue(ReadBits(frame, 72), out var connection));
                        Assert.True(connection!.Frames.TryGetValue(ReadBits(frame, 8), out var generation));
                        Assert.Equal(generation!.SourceMs, ReadBits(frame, 40));
                    }
                    var liveStats = adapter.DrainStats;
                    Assert.True(liveStats.Decoded > 0);
                    Assert.Equal(1L, liveStats.HandedOff);
                    int previousRecordingRequests = recording.Requests.Count;

                    // Keep both servers available: ConnectAsync itself must retire the live reader.
                    adapter.ConnectAsync(recording.Url).GetAwaiter().GetResult();
                    Assert.False(adapter.IsDrainingStream);
                    Assert.InRange(adapter.OutstandingCaptureReaders, 1, 2);
                    Assert.True(oldReader.WaitForExit(TimeSpan.FromSeconds(5)));
                    Assert.True(oldReader.SourceReleased);
                    Assert.True(SpinWait.SpinUntil(
                        () => adapter.OutstandingCaptureReaders == 1 && adapter.OutstandingStalledReaders == 0,
                        TimeSpan.FromSeconds(5)), "The old live reader must exit while the recording stays open.");
                    Assert.True(recording.Requests.Count > previousRecordingRequests);
                    var closedStats = adapter.DrainStats;
                    Assert.True(closedStats.Decoded >= liveStats.Decoded);
                    Assert.True(closedStats.SkippedStale >= liveStats.SkippedStale);
                    Assert.Equal(liveStats.HandedOff, closedStats.HandedOff);
                    AssertRecordingPrefix();
                    Assert.Equal(closedStats, adapter.DrainStats);

                    adapter.HttpSourceIsLive = true;
                    Assert.False(adapter.IsDrainingStream);
                    adapter.ConnectAsync(path).GetAwaiter().GetResult();
                    Assert.False(adapter.ShouldDrainSource(path));
                    AssertRecordingPrefix();
                    Assert.Equal(closedStats, adapter.DrainStats);
                    Assert.Null(adapter.CaptureCleanupError);
                }
                finally
                {
                    recording.Stop();
                    live.Stop();
                    try
                    {
                        adapter.DisconnectAsync().GetAwaiter().GetResult();
                        Assert.True(SpinWait.SpinUntil(
                            () => adapter.OutstandingCaptureReaders == 0 && adapter.OutstandingStalledReaders == 0,
                            TimeSpan.FromSeconds(35)), "All transition readers must release their native sources.");
                    }
                    finally
                    {
                        monitorStop.Cancel();
                        Assert.True(monitor.Wait(TimeSpan.FromSeconds(5)), "The budget observer must exit during cleanup.");
                    }
                    Assert.InRange(peakReaders, 1, 2);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try { await operation.WaitAsync(TimeSpan.FromSeconds(30)); }
            finally
            {
                recording.Stop();
                live.Stop();
                try { await operation.WaitAsync(TimeSpan.FromSeconds(40)); }
                finally
                {
                    try { await live.DisposeAsync(); }
                    finally { await recording.DisposeAsync(); }
                }
            }
            Assert.Empty(recording.Errors);
            Assert.Empty(live.Errors);
        }
        finally { File.Delete(path); }
    }

    private static void WriteRecording(string path)
    {
        using var writer = new VideoWriter(path, FourCC.MJPG, 25, new Size(96, 64));
        Assert.True(writer.IsOpened(), "The project's native MJPG writer is required for this control.");
        for (int sequence = 0; sequence < RecordingFrames; sequence++)
        {
            using var frame = new Mat(64, 96, MatType.CV_8UC3, Scalar.All(sequence * 4));
            writer.Write(frame);
        }
    }

    private static void AssertSequentialRecording(OpenCvCameraAdapter adapter, bool slowConsumer)
    {
        Assert.True(adapter.IsConnected);
        Assert.False(adapter.IsDrainingStream);
        Assert.Equal((0L, 0L, 0L), adapter.DrainStats);
        var sequences = new List<int>();
        for (int i = 0; i < RecordingFrames; i++)
        {
            if (slowConsumer) Thread.Sleep(80); // 12.5 fps consumer, 25 fps recording, including before the first read.
            byte[]? jpeg = adapter.CaptureFrameAsync().GetAwaiter().GetResult();
            Assert.NotNull(jpeg);
            using var frame = Cv2.ImDecode(jpeg!, ImreadModes.Color);
            Assert.False(frame.Empty());
            Assert.Equal(new Size(96, 64), frame.Size());
            sequences.Add((int)Math.Round(frame.At<Vec3b>(10, 10).Item0 / 4.0));
            Assert.False(adapter.IsDrainingStream);
            Assert.Equal((0L, 0L, 0L), adapter.DrainStats);
        }
        Assert.Equal(Enumerable.Range(0, RecordingFrames), sequences);
        Assert.Null(adapter.CaptureFrameAsync().GetAwaiter().GetResult());
        Assert.Null(adapter.CaptureFrameAsync().GetAwaiter().GetResult());
        Assert.False(adapter.IsDrainingStream);
        Assert.Equal((0L, 0L, 0L), adapter.DrainStats);
    }

    private static async Task RunNativeAsync(string source, bool liveHttp, LoopbackSource? server,
        Action<OpenCvCameraAdapter> verify)
    {
        var adapter = new OpenCvCameraAdapter($"http-capture-{Guid.NewGuid():N}", "Isolated native HTTP control");
        if (liveHttp) adapter.HttpSourceIsLive = true;
        // ConnectAsync/Read execute native blocking work despite returning Tasks. Keep the test's watchdog independent.
        Task operation = Task.Factory.StartNew(() =>
        {
            try
            {
                adapter.ConnectAsync(source).GetAwaiter().GetResult();
                verify(adapter);
            }
            finally
            {
                // Close our sockets before disconnecting, including on every assertion failure.
                server?.Stop();
                try { adapter.DisconnectAsync().GetAwaiter().GetResult(); }
                finally { adapter.Dispose(); }
                Assert.True(SpinWait.SpinUntil(
                    () => adapter.OutstandingCaptureReaders == 0 && adapter.OutstandingStalledReaders == 0,
                    TimeSpan.FromSeconds(35)), "The native capture reader must release its source during cleanup.");
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { await operation.WaitAsync(TimeSpan.FromSeconds(30)); }
        finally
        {
            server?.Stop();
            // A managed timeout cannot cancel native OpenCV. Close the source, then join rather than abandoning the task.
            try { await operation.WaitAsync(TimeSpan.FromSeconds(40)); }
            finally { if (server != null) await server.DisposeAsync(); }
        }
    }

    private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private static int ReadBits(Mat frame, int y)
    {
        uint value = 0;
        for (int bit = 0; bit < 32; bit++)
            if (frame.At<Vec3b>(y + 12, 12 + bit * 8).Item0 > 127) value |= 1u << bit;
        return checked((int)value);
    }

    private static byte[] EncodeLiveFrame(int connectionId, int sequence, int sourceMs)
    {
        using var frame = new Mat(120, 320, MatType.CV_8UC3, Scalar.All(70));
        int[] values = [sequence, sourceMs, connectionId];
        for (int row = 0; row < values.Length; row++)
            for (int bit = 0; bit < 32; bit++)
                Cv2.Rectangle(frame, new Rect(8 + bit * 8, 8 + row * 32, 8, 24),
                    Scalar.All(((values[row] >> bit) & 1) * 255), -1);
        return frame.ToBytes(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 95));
    }

    private sealed record LiveSample(int ConnectionId, int Sequence, int SourceMs, long Received);
    private sealed record Generation(int Sequence, int SourceMs, long Tick);
    private sealed class LiveConnection
    {
        public long Origin { get; } = Stopwatch.GetTimestamp();
        public ConcurrentDictionary<int, Generation> Frames { get; } = new();
    }

    private sealed class LoopbackSource : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
        private readonly ConcurrentBag<TcpClient> _clients = new();
        private readonly ConcurrentBag<Task> _tasks = new();
        private readonly byte[]? _recording;
        private readonly string _path;
        private readonly Task _accept;
        private int _connectionId, _stopped, _disposed;

        public string Url { get; }
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<Exception> Errors { get; } = new();
        public ConcurrentDictionary<int, LiveConnection> Connections { get; } = new();

        public LoopbackSource(byte[]? recording = null)
        {
            _recording = recording;
            _path = $"/{Guid.NewGuid():N}/" + (recording == null ? "feed.mjpg" : "finite.avi");
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{_path}";
            _accept = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _clients.Add(client);
                    if (_stop.IsCancellationRequested) { client.Dispose(); break; }
                    _tasks.Add(ServeAsync(client));
                }
            }
            catch (Exception exception) when (_stop.IsCancellationRequested &&
                exception is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    client.SendBufferSize = 1024 * 1024;
                    var stream = client.GetStream();
                    using var headerDeadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    headerDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                    var bytes = new List<byte>();
                    var one = new byte[1];
                    bool complete = false;
                    while (bytes.Count < 16384 && await stream.ReadAsync(one, headerDeadline.Token) == 1)
                    {
                        bytes.Add(one[0]);
                        int n = bytes.Count;
                        if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10)
                        { complete = true; break; }
                    }
                    if (!complete) return;
                    string[] lines = Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n");
                    Requests.Enqueue(lines[0]);
                    string[] request = lines[0].Split(' ');
                    if (request.Length < 2 || request[1] != _path || request[0] is not ("GET" or "HEAD"))
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(
                            "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
                        return;
                    }

                    if (_recording != null)
                    {
                        await ServeRecordingAsync(stream, request[0] == "HEAD", lines);
                        return;
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary=captureframe\r\n" +
                        "Cache-Control: no-cache\r\nConnection: close\r\n\r\n"), _stop.Token);
                    if (request[0] == "HEAD") return;

                    // Each native probe/reconnect gets its own embedded identity and independent source ledger.
                    int connectionId = Interlocked.Increment(ref _connectionId);
                    var connection = new LiveConnection();
                    Connections[connectionId] = connection;
                    for (int sequence = 0; !_stop.IsCancellationRequested; sequence++)
                    {
                        double remaining;
                        while ((remaining = sequence * 1000.0 / 15 - Milliseconds(Stopwatch.GetTimestamp() - connection.Origin)) > 0)
                            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, remaining)), _stop.Token);
                        long tick = Stopwatch.GetTimestamp();
                        int sourceMs = (int)Milliseconds(tick - connection.Origin);
                        byte[] jpeg = EncodeLiveFrame(connectionId, sequence, sourceMs);
                        connection.Frames[sequence] = new Generation(sequence, sourceMs, tick);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(
                            $"--captureframe\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n"), _stop.Token);
                        await stream.WriteAsync(jpeg, _stop.Token);
                        await stream.WriteAsync("\r\n"u8.ToArray(), _stop.Token);
                    }
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
                { /* Native probing may close any individual connection; Stop also closes all test sockets. */ }
                catch (Exception exception) { Errors.Enqueue(exception); }
            }
        }

        private async Task ServeRecordingAsync(NetworkStream stream, bool head, string[] lines)
        {
            byte[] recording = _recording!;
            long first = 0, last = recording.Length - 1;
            string? rangeLine = lines.FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
            bool partial = rangeLine != null;
            if (partial)
            {
                if (!RangeHeaderValue.TryParse(rangeLine![6..].Trim(), out var ranges) ||
                    !string.Equals(ranges.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || ranges.Ranges.Count != 1)
                    throw new IOException("Unsupported native HTTP range request.");
                var range = ranges.Ranges.Single();
                first = range.From ?? Math.Max(0, recording.Length - range.To!.Value);
                last = range.From.HasValue ? Math.Min(range.To ?? last, last) : last;
                if (first > last || first >= recording.Length)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{recording.Length}\r\n" +
                        "Content-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
                    return;
                }
            }
            string status = partial ? "206 Partial Content" : "200 OK";
            string rangeHeader = partial ? $"Content-Range: bytes {first}-{last}/{recording.Length}\r\n" : "";
            int length = checked((int)(last - first + 1));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: video/x-msvideo\r\nAccept-Ranges: bytes\r\n" +
                $"Content-Length: {length}\r\n{rangeHeader}Connection: close\r\n\r\n"), _stop.Token);
            if (!head) await stream.WriteAsync(recording.AsMemory(checked((int)first), length), _stop.Token);
        }

        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            _stop.Cancel();
            _listener.Stop();
            foreach (var client in _clients) client.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Stop();
            try { await _accept.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally
            {
                try { await Task.WhenAll(_tasks.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)); }
                finally { _stop.Dispose(); }
            }
        }
    }
}
