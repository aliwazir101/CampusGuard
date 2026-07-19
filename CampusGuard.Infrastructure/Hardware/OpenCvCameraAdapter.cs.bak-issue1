using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace CampusGuard.Infrastructure.Hardware;

/// <summary>
/// Sets the FFmpeg capture options for THIS PROCESS before the first
/// VideoCapture is created. This is the ONLY reliable way to force
/// RTSP-over-TCP with OpenCV's FFMPEG backend - appending
/// "rtsp_transport=tcp" to the URL is a no-op (it is an FFmpeg option,
/// not a URL parameter; the camera simply ignores it). With this in
/// code, no machine env-vars or launcher scripts are ever needed on any
/// deployment.
///  - tcp:        no packet loss ("bad cseq" torn frames) on real networks
///  - nobuffer +
///    low_delay:  do not queue seconds of latency when we read slower
///                than the camera pushes
///  - stimeout:   unreachable hosts fail in ~5s instead of hanging opens
/// An operator can still override by setting the variable BEFORE launch.
/// </summary>
internal static class FfmpegCaptureDefaults
{
    private const string Key = "OPENCV_FFMPEG_CAPTURE_OPTIONS";
    private const string Defaults =
        "rtsp_transport;tcp|fflags;nobuffer|flags;low_delay|stimeout;5000000";

    static FfmpegCaptureDefaults()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Key)))
            Environment.SetEnvironmentVariable(Key, Defaults);
    }

    /// <summary>Call before creating any VideoCapture (work runs once, in the static ctor).</summary>
    public static void Ensure() { }
}

public class OpenCvCameraAdapter : ICameraAdapter, IDisposable
{
    public string DeviceId { get; }
    public string DeviceName { get; }

    public bool IsConnected => _capture != null && _capture.IsOpened();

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

                // Keep at most one decoded frame queued inside OpenCV: with
                // nobuffer/low_delay above, reads always return the freshest
                // frame instead of a stale queue (the "facial slow" lag).
                _capture?.Set(VideoCaptureProperties.BufferSize, 1);
            }

            if (_capture == null || !_capture.IsOpened())
            {
                throw new InvalidOperationException(
                    $"Could not open camera stream source: {rtspSource}");
            }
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
