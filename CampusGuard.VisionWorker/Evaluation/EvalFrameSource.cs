using CampusGuard.Infrastructure.Hardware;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>One frame handed to the worker: its order, its VIDEO time and the JPEG bytes.</summary>
public sealed record EvalFrame(long Sequence, double VideoSeconds, byte[] Jpeg);

/// <summary>Frames of one clip in order. Tests supply synthetic ones.</summary>
public interface IEvalFrameSource : IDisposable
{
    IEnumerable<EvalFrame> Frames(int frameIntervalMs);
}

/// <summary>
/// REC-1 R3: decodes a recorded clip with the same OpenCV FFmpeg backend as the
/// camera loop and encodes each kept frame with the camera adapter's own
/// encoder (JPEG quality 90). It keeps the newest frame at each
/// FrameIntervalMs tick of VIDEO time and drops nothing else, so a run is
/// deterministic and independent of machine speed. A frame is never handed
/// over twice (the live reader does not repeat a frame either).
/// </summary>
public sealed class OpenCvClipFrameSource : IEvalFrameSource
{
    private readonly string _path;

    public OpenCvClipFrameSource(string path)
    {
        _path = path;
    }

    public IEnumerable<EvalFrame> Frames(int frameIntervalMs)
    {
        double interval = Math.Max(1, frameIntervalMs) / 1000.0;
        using var capture = new VideoCapture(_path, VideoCaptureAPIs.FFMPEG);
        if (!capture.IsOpened())
            throw new InvalidOperationException("The clip could not be opened.");

        double fps = capture.Fps > 0 && capture.Fps < 1000 ? capture.Fps : 25;
        using var current = new Mat();
        Mat? pending = null;
        double pendingTime = 0;
        double nextTick = 0;
        long index = -1, sequence = 0;

        try
        {
            while (capture.Read(current) && !current.Empty())
            {
                index++;
                double posMs = capture.Get(VideoCaptureProperties.PosMsec);
                double time = posMs > 0 ? posMs / 1000.0 : index / fps;

                // The newest frame not later than the tick is what a worker polling
                // at the tick would take.
                if (pending != null && time > nextTick)
                {
                    var bytes = OpenCvCameraAdapter.EncodeFrame(pending, null);
                    if (bytes != null)
                        yield return new EvalFrame(++sequence, pendingTime, bytes);
                    pending.Dispose();
                    pending = null;
                    while (nextTick < time) nextTick += interval;
                }

                pending?.Dispose();
                pending = current.Clone();
                pendingTime = time;
            }

            if (pending != null && pendingTime >= nextTick - interval)
            {
                var bytes = OpenCvCameraAdapter.EncodeFrame(pending, null);
                if (bytes != null)
                    yield return new EvalFrame(++sequence, pendingTime, bytes);
            }
        }
        finally
        {
            pending?.Dispose();
        }
    }

    public void Dispose()
    {
    }
}
