using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace CampusGuard.Infrastructure.Hardware;

/// <summary>
/// Single authoritative writer of OPENCV_FFMPEG_CAPTURE_OPTIONS for THIS
/// PROCESS, installed before the first VideoCapture is created. This is
/// the ONLY reliable way to force RTSP-over-TCP with OpenCV's FFMPEG
/// backend - appending "rtsp_transport=tcp" to the URL is a no-op (it is
/// an FFmpeg option, not a URL parameter; the camera simply ignores it).
///
/// Issue #1 (RTSP "bad cseq") diagnostic baseline:
///  - rtsp_transport;tcp   interleave RTP inside the RTSP TCP socket -
///                         no UDP loss/reordering on real networks.
///  - timeout;5000000      intended as the socket I/O timeout. MEASURED
///                         2026-10-31 (review RTSP-DRAIN F1): the FFmpeg
///                         bundled with OpenCV 4.13 is 4.4.6, where the
///                         socket I/O timeout is still spelled 'stimeout'
///                         and 'timeout' is the listen-mode option; and
///                         neither spelling shortened a blocked read. On a
///                         half-open socket VideoCapture.Read blocks ~30 s
///                         (OpenCV's own interrupt callback) and then
///                         returns TRUE with an old buffered picture. No
///                         option here is relied on to bound a native
///                         read - LatestFrameReader's clock-based stall
///                         detection and the worker's reconnect are the
///                         actual recovery path.
///  - buffer_size;1048576  1 MiB protocol socket buffer - headroom for
///                         I-frame bursts instead of demuxer overrun.
///
/// Deliberately REMOVED for the diagnostic run (Issue #1):
///  - fflags;nobuffer + flags;low_delay: these shrink FFmpeg's internal
///    queues and its tolerance for stream jitter. They are latency
///    optimizations, not correctness options - they must stay out until
///    the stream is proven clean, then may be re-added ONE AT A TIME if
///    end-to-end latency measurably regresses (see
///    LegacyLowLatencyDefaults below for the exact previous string).
///
/// Precedence (first decision wins for the process lifetime):
///   1. A machine/launcher environment variable set BEFORE start.
///   2. CameraSettings:FfmpegCaptureOptions from appsettings.json
///      (passed in by Program.cs via Configure()).
///   3. DiagnosticDefaults below.
/// The value is never changed mid-process: OpenCV re-reads the variable
/// at every open, and flipping it between reconnects would make the
/// negotiated transport nondeterministic per camera.
/// </summary>
public static class FfmpegCaptureDefaults
{
    private const string Key = "OPENCV_FFMPEG_CAPTURE_OPTIONS";

    /// <summary>Issue #1 diagnostic baseline (TCP + timeouts, no latency flags).</summary>
    public const string DiagnosticDefaults =
        "rtsp_transport;tcp|timeout;5000000|buffer_size;1048576";

    /// <summary>
    /// The previous aggressive string, kept ONLY as a rollback/reference
    /// value. 'stimeout' is the pre-FFmpeg-5 spelling of 'timeout'.
    /// </summary>
    public const string LegacyLowLatencyDefaults =
        "rtsp_transport;tcp|fflags;nobuffer|flags;low_delay|stimeout;5000000";

    private static readonly object Sync = new();

    /// <summary>The options string actually in force for this process, once decided.</summary>
    public static string? AppliedOptions { get; private set; }

    /// <summary>Where the applied value came from (environment / appsettings / built-in).</summary>
    public static string AppliedSource { get; private set; } = "not-configured";

    /// <summary>
    /// Decide and install the process-wide capture options. Idempotent:
    /// the first call wins, later calls are no-ops. Program.cs calls this
    /// early with the optional appsettings override; every ConnectAsync
    /// also calls Ensure() as a safety net for non-worker entry points
    /// (RTSP validation, enrollment).
    /// </summary>
    public static void Configure(string? overrideOptions)
    {
        lock (Sync)
        {
            if (AppliedOptions != null)
                return;

            string? existing = Environment.GetEnvironmentVariable(Key);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                AppliedOptions = existing;
                AppliedSource = "pre-set environment variable";
                return;
            }

            bool hasOverride = !string.IsNullOrWhiteSpace(overrideOptions);
            string chosen = hasOverride ? overrideOptions!.Trim() : DiagnosticDefaults;

            Environment.SetEnvironmentVariable(Key, chosen);
            AppliedOptions = chosen;
            AppliedSource = hasOverride
                ? "appsettings (CameraSettings:FfmpegCaptureOptions)"
                : "built-in diagnostic default";
        }
    }

    /// <summary>Call before creating any VideoCapture (safety net; see Configure).</summary>
    public static void Ensure() => Configure(null);
}

public class OpenCvCameraAdapter : ICameraAdapter, IDisposable
{
    public string DeviceId { get; }
    public string DeviceName { get; }

    public bool IsConnected
    {
        get
        {
            lock (_sync)
                return _reader != null ? _reader.IsRunning : _capture != null && _capture.IsOpened();
        }
    }
    public bool IsSimulated => false;

    /// <summary>
    /// Explicit opt-in for a live HTTP/HTTPS feed. Hosted recordings remain
    /// sequential by default; neither a URL scheme nor a filename proves liveness.
    /// Applied on the next connection, not to an already-open source.
    /// </summary>
    public bool HttpSourceIsLive { get; set; }

    /// <summary>
    /// PERF-1: optional transform applied to each decoded frame BEFORE JPEG
    /// encoding (the worker's ROI crop-zoom). It replaces the old
    /// decode-crop-re-encode of the freshly encoded frame. Return null or the
    /// same Mat to publish the frame unchanged; a different Mat is encoded
    /// and then disposed by the adapter. Exceptions fall back to the untouched
    /// frame, so a bad ROI can never blank a camera. Set before ConnectAsync.
    /// </summary>
    public Func<Mat, Mat?>? PreEncodeTransform { get; set; }

    // --- Latest-frame draining for network streams (RTSP backlog fix) ----
    // A network camera pushes frames at its own rate; sequential reads at the
    // recognition pace returned ever-older buffered frames. Network sources are
    // drained by a LatestFrameReader thread; USB/file sources keep the original
    // synchronous Read (they do not accumulate a backlog the same way).
    internal static readonly TimeSpan FirstFrameWait = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan FrameWait = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan ReaderExitWait = TimeSpan.FromSeconds(2);

    private LatestFrameReader<Mat>? _reader;
    private bool _awaitingFirstFrame;
    private long _closedDecoded, _closedSkipped, _closedHandedOff;

    /// <summary>True when this connection drains a network stream on a reader thread.</summary>
    public bool IsDrainingStream { get { lock (_sync) return _reader != null; } }

    /// <summary>When the frame last returned by CaptureFrameAsync was decoded (UTC).</summary>
    public DateTime? LastFrameCapturedUtc { get; private set; }

    /// <summary>Milliseconds between decode and hand-off of the last returned frame.</summary>
    public double LastHandoffAgeMs { get; private set; }

    /// <summary>Cumulative drain counters across reconnects: decoded, skipped-as-stale, handed off.</summary>
    public (long Decoded, long SkippedStale, long HandedOff) DrainStats
    {
        get
        {
            lock (_sync)
            {
                var r = _reader;
                return (_closedDecoded + (r?.Published ?? 0),
                        _closedSkipped + (r?.Replaced ?? 0),
                        _closedHandedOff + (r?.Taken ?? 0));
            }
        }
    }

    // --- Stall detection and bounded recovery (review finding F1) ----------
    // A half-open socket blocks the native read ~30 s and then yields an old
    // buffered picture; decode time is therefore not source freshness. The
    // reader latches "stalled" by the clock, IsConnected turns false, the
    // worker reconnects. Retired readers may still sit inside a native read
    // (nothing bounds that call reliably), so they are tracked and capped.
    public static readonly TimeSpan DefaultStallTimeout = LatestFrameReader<Mat>.DefaultStallTimeout;
    public const int DefaultMaxOutstandingStalledReaders = 2;

    /// <summary>Applied to readers created by later ConnectAsync calls.</summary>
    public TimeSpan StallTimeout { get; set; } = DefaultStallTimeout;

    /// <summary>Maximum opening/active/retired captures sharing DeviceId; no native timeout is presumed.</summary>
    public int MaxOutstandingStalledReaders { get; set; } = DefaultMaxOutstandingStalledReaders;

    private readonly List<LatestFrameReader<Mat>> _retired = new();
    private long _closedStale, _stalls;
    private static readonly object ReaderBudgetSync = new();
    private static readonly Dictionary<string, int> ReaderBudgets = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ReaderCleanupErrors = new(StringComparer.Ordinal);

    public string? CaptureCleanupError
    {
        get { lock (ReaderBudgetSync) return ReaderCleanupErrors.GetValueOrDefault(DeviceId); }
    }

    /// <summary>Opening, active and retired native captures for this identity, including replacement adapters.</summary>
    public int OutstandingCaptureReaders
    {
        get { lock (ReaderBudgetSync) return ReaderBudgets.GetValueOrDefault(DeviceId); }
    }

    private Action ReserveReaderCapacity()
    {
        lock (ReaderBudgetSync)
        {
            int count = ReaderBudgets.GetValueOrDefault(DeviceId);
            int max = Math.Max(1, MaxOutstandingStalledReaders);
            if (count >= max)
                throw new InvalidOperationException(
                    $"{count} capture reader(s) still opening, active or retiring for {DeviceName}; " +
                    $"not opening another stream until one releases its source (bound {max}). {ReaderCleanupErrors.GetValueOrDefault(DeviceId)}");
            ReaderBudgets[DeviceId] = count + 1;
        }

        int released = 0;
        return () =>
        {
            if (System.Threading.Interlocked.Exchange(ref released, 1) != 0) return;
            lock (ReaderBudgetSync)
            {
                int remaining = ReaderBudgets[DeviceId] - 1;
                if (remaining == 0)
                {
                    ReaderBudgets.Remove(DeviceId);
                    ReaderCleanupErrors.Remove(DeviceId);
                }
                else ReaderBudgets[DeviceId] = remaining;
            }
        };
    }

    private void ReleaseCapture(Action release, Action dispose, Action releaseCapacity)
    {
        try { release(); }
        catch { /* Dispose must still be attempted if native Release fails. */ }
        try { dispose(); }
        catch (Exception ex)
        {
            lock (ReaderBudgetSync)
                ReaderCleanupErrors[DeviceId] = $"Native disposal failed ({ex.GetType().Name}); capacity remains charged.";
            return;
        }
        releaseCapacity();
    }

    /// <summary>True when the current reader has latched a stall (no fresh frame / blocked native read).</summary>
    public bool IsStalled { get { lock (_sync) return _reader?.IsStalled ?? false; } }

    /// <summary>Why the current reader stalled (null when it has not).</summary>
    public string? StallReason { get { lock (_sync) return _reader?.StallReason; } }

    /// <summary>Retired readers whose native read has not returned yet (each releases its own source when it does).</summary>
    public int OutstandingStalledReaders { get { lock (_sync) { PruneRetiredLocked(); return _retired.Count; } } }

    /// <summary>Cumulative across reconnects: stalls detected, frames discarded as buffered history.</summary>
    public (long Stalls, long StaleDiscarded) StallStats
    {
        get
        {
            lock (_sync)
            {
                PruneRetiredLocked();
                long stale = _closedStale + (_reader?.StaleDiscarded ?? 0);
                foreach (var r in _retired) stale += r.StaleDiscarded;
                return (_stalls, stale);
            }
        }
    }

    /// <summary>
    /// Throws when the outstanding-reader bound is reached. ConnectAsync calls
    /// this before opening a new native stream; the worker's connect-failure
    /// backoff then paces the retry instead of piling up blocked readers.
    /// </summary>
    public void EnsureReaderCapacity()
    {
        lock (_sync)
        {
            PruneRetiredLocked();
            int max = Math.Max(1, MaxOutstandingStalledReaders);
            int count = Math.Max(_retired.Count, OutstandingCaptureReaders);
            if (count >= max)
                throw new InvalidOperationException(
                    $"{count} capture reader(s) still opening, active or retiring for {DeviceName}; " +
                    $"not opening another stream until one releases its source (bound {max}). {CaptureCleanupError}");
        }
    }

    // Under _sync. A retired reader that has exited released its source itself;
    // fold its stale count into the closed total and forget it.
    private void PruneRetiredLocked()
    {
        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (!_retired[i].HasExited) continue;
            _closedStale += _retired[i].StaleDiscarded;
            _retired.RemoveAt(i);
        }
    }

    /// <summary>Recognized network transports; classification alone does not select live draining.</summary>
    public static bool IsNetworkStream(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        int scheme = source.IndexOf("://", StringComparison.Ordinal);
        if (scheme <= 0) return false;
        string s = source[..scheme];
        return s.Equals("rtsp", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("rtsps", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("rtmp", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("http", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("https", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>RTSP/RTMP retain live-camera behavior; HTTP requires an explicit live-source opt-in.</summary>
    public bool ShouldDrainSource(string source) => IsNetworkStream(source) &&
        (HttpSourceIsLive ||
         (!source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
          !source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));

    // --- Connection telemetry (Issue #1 diagnostics) -------------------
    // Populated by ConnectAsync so the caller (CameraWorker) can log ONE
    // informative line per (re)connect instead of the adapter needing a
    // logger dependency of its own.

    /// <summary>OpenCV backend actually opened ("FFMPEG", "DSHOW", ...).</summary>
    public string LastBackendName { get; private set; } = "";

    /// <summary>Whether the backend accepted CAP_PROP_BUFFERSIZE=1 (FFMPEG typically does not).</summary>
    public bool BufferSizeAccepted { get; private set; }

    /// <summary>FPS as reported by the stream/driver (0 when unknown).</summary>
    public double ReportedFps { get; private set; }

    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }

    /// <summary>Wall-clock milliseconds the last ConnectAsync spent opening.</summary>
    public long LastOpenMs { get; private set; }
    // -------------------------------------------------------------------

    private VideoCapture? _capture;
    private Action? _sequentialReservation;
    private readonly object _sync = new();
    private bool _disposed;

    public OpenCvCameraAdapter(string id, string name)
    {
        DeviceId = id;
        DeviceName = name;
    }

    public Task<DeviceStatus> GetStatusAsync()
    {
        return Task.FromResult(IsConnected ? DeviceStatus.Online : DeviceStatus.Offline);
    }

    public Task ConnectAsync(string rtspSource)
    {
        FfmpegCaptureDefaults.Ensure();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DisconnectInternal();

            // Bound outstanding native sessions: retired readers still blocked
            // in a read keep their own VideoCapture alive until it returns.
            EnsureReaderCapacity();

            // Reserve before native open, and keep the reservation through native
            // read AND release. A new adapter with the same identity cannot bypass it.
            bool drain = ShouldDrainSource(rtspSource);
            Action reservation = ReserveReaderCapacity();
            _sequentialReservation = reservation;
            try
            {
                var openTimer = Stopwatch.StartNew();

                // Check if source is an integer index (local webcam)
                if (int.TryParse(rtspSource, out int index))
                {
                    _capture = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
                }
                else
                {
                    // Strip ONVIF-discovery junk: proto=Onvif pulls extra
                    // audio/metadata sub-streams (the RTP PT=60 log noise) and
                    // unicast is the default anyway. Transport (TCP) is handled
                    // by FfmpegCaptureDefaults above - never by URL parameters.
                    string cleanUrl = RemoveQueryParams(rtspSource, "proto", "unicast", "rtsp_transport");

                    _capture = new VideoCapture(cleanUrl, VideoCaptureAPIs.FFMPEG);

                    if (!_capture.IsOpened() && !string.Equals(cleanUrl, rtspSource, StringComparison.Ordinal))
                    {
                        // Defensive fallback for exotic servers that genuinely
                        // require those parameters.
                        _capture.Dispose();
                        _capture = new VideoCapture(rtspSource, VideoCaptureAPIs.FFMPEG);
                    }
                }

                openTimer.Stop();

                if (_capture == null || !_capture.IsOpened())
                {
                    // Mask credentials: this message flows into worker logs and
                    // the dashboard's RTSP test dialog. Never leak the password.
                    throw new InvalidOperationException(
                        $"Could not open camera stream source: {MaskUrl(rtspSource)}");
                }

                // Keep at most one decoded frame queued inside OpenCV so reads
                // return the freshest frame. The FFMPEG backend does not
                // implement CAP_PROP_BUFFERSIZE and returns false here - the
                // result is recorded so the connect log states the truth
                // instead of implying the property took effect.
                BufferSizeAccepted = _capture.Set(VideoCaptureProperties.BufferSize, 1);

                LastBackendName = TryGetBackendName(_capture);
                FrameWidth = (int)_capture.Get(VideoCaptureProperties.FrameWidth);
                FrameHeight = (int)_capture.Get(VideoCaptureProperties.FrameHeight);
                ReportedFps = Math.Round(_capture.Get(VideoCaptureProperties.Fps), 1);
                LastOpenMs = openTimer.ElapsedMilliseconds;

                if (drain)
                {
                    // The reader thread owns this VideoCapture from here on and is the
                    // only code that reads or releases it.
                    var capture = _capture;
                    var reader = new LatestFrameReader<Mat>(
                        read: () =>
                        {
                            var mat = new Mat();
                            try
                            {
                                if (capture.Read(mat) && !mat.Empty())
                                    return mat;
                            }
                            catch
                            {
                                mat.Dispose();
                                throw;
                            }
                            mat.Dispose();
                            return null;
                        },
                        releaseSource: () => ReleaseCapture(capture.Release, capture.Dispose, reservation),
                        stallTimeout: StallTimeout);
                    _reader = reader;
                    _awaitingFirstFrame = true;
                    try { reader.Start($"cg-capture-{DeviceId}"); }
                    catch
                    {
                        _reader = null;
                        throw;
                    }
                    _capture = null;
                    _sequentialReservation = null; // the reader now owns source cleanup and capacity
                }
            }
            catch
            {
                DisconnectInternal();
                throw;
            }
        }

        return Task.CompletedTask;
    }

    public Task<byte[]?> CaptureFrameAsync()
    {
        LatestFrameReader<Mat>? reader;
        TimeSpan wait;
        lock (_sync)
        {
            reader = _reader;
            wait = _awaitingFirstFrame ? FirstFrameWait : FrameWait;

            if (reader == null)
            {
                if (_capture == null || !_capture.IsOpened())
                    return Task.FromResult<byte[]?>(null);

                using var frame = new Mat();
                bool read = _capture.Read(frame);

                if (!read || frame.Empty())
                    return Task.FromResult<byte[]?>(null);

                LastFrameCapturedUtc = DateTime.UtcNow;
                LastHandoffAgeMs = 0;
                return Task.FromResult<byte[]?>(EncodeFrame(frame, PreEncodeTransform));
            }
        }

        // Wait outside the adapter lock so Disconnect/retirement is never blocked
        // behind a consumer; Stop() wakes the wait immediately.
        if (!reader.TryTake(wait, out var taken, out _, out DateTime capturedUtc) || taken == null)
            return Task.FromResult<byte[]?>(null);

        using (taken)
        {
            byte[]? bytes = EncodeFrame(taken, PreEncodeTransform);
            lock (_sync)
            {
                // A frame from a reader that was replaced or stopped meanwhile
                // (reconnect, retirement, shutdown) is never published.
                if (!ReferenceEquals(_reader, reader) || bytes == null)
                    return Task.FromResult<byte[]?>(null);

                _awaitingFirstFrame = false;
                LastFrameCapturedUtc = capturedUtc;
                LastHandoffAgeMs = Math.Max(0, (DateTime.UtcNow - capturedUtc).TotalMilliseconds);
                return Task.FromResult<byte[]?>(bytes);
            }
        }
    }

    // JPG quality 90: visually lossless for detection/OCR, noticeably smaller
    // than the ~95 default.
    private static byte[]? Encode(Mat frame)
    {
        byte[] bytes = frame.ToBytes(".jpg",
            new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 90) });
        return bytes == null || bytes.Length == 0 ? null : bytes;
    }

    /// <summary>
    /// Encode a captured frame, applying <paramref name="transform"/> first
    /// when one is set (see PreEncodeTransform). The transform's output is
    /// disposed here unless it IS the input; the input stays the caller's.
    /// Any transform failure publishes the untouched frame.
    /// </summary>
    public static byte[]? EncodeFrame(Mat frame, Func<Mat, Mat?>? transform)
    {
        if (transform == null)
            return Encode(frame);

        Mat? transformed = null;
        try
        {
            transformed = transform(frame);
        }
        catch
        {
            transformed = null;
        }

        if (transformed == null || transformed.Empty())
        {
            if (transformed != null && !ReferenceEquals(transformed, frame))
                transformed.Dispose();
            return Encode(frame);
        }

        try
        {
            return Encode(transformed);
        }
        finally
        {
            if (!ReferenceEquals(transformed, frame))
                transformed.Dispose();
        }
    }

    public Task DisconnectAsync()
    {
        lock (_sync)
        {
            DisconnectInternal();
        }
        return Task.CompletedTask;
    }

    private void DisconnectInternal()
    {
        if (_reader != null)
        {
            var reader = _reader;
            _reader = null;
            _awaitingFirstFrame = false;
            if (reader.IsStalled) _stalls++;
            reader.Stop();
            // Bounded wait for the reader to leave its in-flight native read and
            // release the capture. If the backend is blocked past this (half-open
            // socket: ~30 s measured), the reader still releases the capture itself
            // when the call returns; it can no longer publish because it is stopped
            // and detached. Until then it is tracked as outstanding so ConnectAsync
            // cannot pile up blocked native sessions (EnsureReaderCapacity).
            if (!reader.WaitForExit(ReaderExitWait))
                _retired.Add(reader);          // its stale count is folded in when it exits (PruneRetiredLocked)
            else
                _closedStale += reader.StaleDiscarded;
            PruneRetiredLocked();
            _closedDecoded += reader.Published;
            _closedSkipped += reader.Replaced;
            _closedHandedOff += reader.Taken;
        }

        if (_capture != null)
        {
            var capture = _capture;
            var reservation = _sequentialReservation;
            _capture = null;
            _sequentialReservation = null;
            ReleaseCapture(capture.Release, capture.Dispose, () => reservation?.Invoke());
        }
        else
        {
            _sequentialReservation?.Invoke(); // native constructor failed before a source was assigned
            _sequentialReservation = null;
        }
    }

    private static string TryGetBackendName(VideoCapture capture)
    {
        try
        {
            return capture.GetBackendName();
        }
        catch
        {
            return "unknown";
        }
    }

    /// <summary>
    /// Masks the userinfo section of a URL for logs/exception text:
    /// rtsp://admin:Secret@10.0.0.5/... becomes rtsp://***:***@10.0.0.5/...
    /// Plain sources (webcam index "0") pass through untouched.
    /// </summary>
    internal static string MaskUrl(string source)
    {
        if (string.IsNullOrEmpty(source))
            return source;

        int schemeEnd = source.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
            return source;

        int at = source.IndexOf('@', schemeEnd + 3);
        if (at < 0)
            return source;

        return source[..(schemeEnd + 3)] + "***:***" + source[at..];
    }

    /// <summary>
    /// Removes query parameters with plain string surgery - deliberately
    /// NOT UriBuilder, whose round-trip re-encodes the userinfo section
    /// and silently corrupts RTSP passwords containing @ # % characters.
    /// </summary>
    private static string RemoveQueryParams(string url, params string[] paramNames)
    {
        int qi = url.IndexOf('?');
        if (qi < 0) return url;

        string head = url[..qi];
        var kept = url[(qi + 1)..]
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p =>
            {
                string key = p.Split('=', 2)[0];
                return !paramNames.Contains(key, StringComparer.OrdinalIgnoreCase);
            })
            .ToArray();

        return kept.Length == 0 ? head : head + "?" + string.Join("&", kept);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            DisconnectInternal();
        }
        GC.SuppressFinalize(this);
    }
}
