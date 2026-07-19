using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;
using System;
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
///  - timeout;5000000      socket I/O timeout in microseconds. FFmpeg
///                         5.0+ renamed the old RTSP 'stimeout' option
///                         to 'timeout'; on the FFmpeg bundled with
///                         current OpenCV builds 'stimeout' is silently
///                         ignored, so opens against a dead host could
///                         hang. 'timeout' restores the ~5s fail-fast.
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

    public bool IsConnected => _capture != null && _capture.IsOpened();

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
    private readonly object _sync = new();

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
            DisconnectInternal();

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
        }

        return Task.CompletedTask;
    }

    public Task<byte[]?> CaptureFrameAsync()
    {
        lock (_sync)
        {
            if (_capture == null || !_capture.IsOpened())
                return Task.FromResult<byte[]?>(null);

            using var frame = new Mat();
            bool read = _capture.Read(frame);

            if (!read || frame.Empty())
                return Task.FromResult<byte[]?>(null);

            // Encode frame as JPG bytes (quality 90: visually lossless for
            // detection/OCR, noticeably smaller than the ~95 default).
            byte[] bytes = frame.ToBytes(".jpg",
                new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 90) });

            if (bytes == null || bytes.Length == 0)
                return Task.FromResult<byte[]?>(null);

            return Task.FromResult<byte[]?>(bytes);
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
        if (_capture != null)
        {
            _capture.Release();
            _capture.Dispose();
            _capture = null;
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
        DisconnectInternal();
        GC.SuppressFinalize(this);
    }
}
