using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.Hardware;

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
                // Force RTSP over TCP to fix RTP bad cseq / packet loss
                string tcpSource = EnsureRtspTcp(rtspSource);
                _capture = new VideoCapture(tcpSource, VideoCaptureAPIs.FFMPEG);

                // Optional: increase internal buffer to smooth out jitter
                _capture.Set(VideoCaptureProperties.BufferSize, 3);
            }

            if (!_capture.IsOpened())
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

            // Encode frame as high-quality JPG bytes
            byte[] bytes = frame.ToBytes(".jpg");
            // Guard against empty encoding (virtually never, but cheap safety)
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
    /// Ensures the RTSP URL uses TCP interleaved transport.
    /// Appends or modifies the query string without double‑adding.
    /// </summary>
    private static string EnsureRtspTcp(string source)
    {
        // Already has the parameter? don't touch
        if (source.Contains("rtsp_transport=tcp", StringComparison.OrdinalIgnoreCase))
            return source;

        if (source.Contains('?'))
            return source + "&rtsp_transport=tcp";
        else
            return source + "?rtsp_transport=tcp";
    }

    public void Dispose()
    {
        DisconnectInternal();
        GC.SuppressFinalize(this);
    }
}