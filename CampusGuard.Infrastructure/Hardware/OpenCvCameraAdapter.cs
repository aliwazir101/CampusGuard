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

            // Check if RTSP source is an integer index (local webcam)
            if (int.TryParse(rtspSource, out int index))
            {
                _capture = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
            }
            else
            {
                _capture = new VideoCapture(rtspSource);
            }

            if (!_capture.IsOpened())
            {
                throw new InvalidOperationException($"Could not open camera stream source: {rtspSource}");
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

            // Encode frame as JPG bytes
            byte[] bytes = frame.ToBytes(".jpg");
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

    public void Dispose()
    {
        DisconnectInternal();
        GC.SuppressFinalize(this);
    }
}
