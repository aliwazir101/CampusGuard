using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// Decides whether queued capture work may still be admitted as fresh recognition
/// evidence (review finding F1). Local decode time is not source freshness: a frame
/// from a retired capture connection, or one that waited in the queue past the
/// configured age, must not advance confirmation, cooldowns, observations or access
/// verification. Pixel content is never consulted - stationary scenes repeat.
/// </summary>
public static class CaptureAdmission
{
    /// <summary>
    /// Returns null when the frame is admissible, otherwise the disposition to record.
    /// <paramref name="frameCaptureEpoch"/> 0 means "no capture metadata" (frames not
    /// produced by the camera capture loop, e.g. tests/tools) and is never fenced; the
    /// capture loop always stamps an epoch of 1 or more. A null
    /// <paramref name="currentCaptureEpoch"/> means the camera has no registered
    /// connection (pipeline retired) and is left to the pipeline-generation fence.
    /// </summary>
    public static FrameDisposition? Evaluate(
        long frameCaptureEpoch, long? currentCaptureEpoch, DateTime frameUtc, DateTime nowUtc, TimeSpan maxAge)
    {
        if (frameCaptureEpoch <= 0)
            return null;
        if (currentCaptureEpoch is long current && frameCaptureEpoch != current)
            return FrameDisposition.RetiredCapture;
        if (maxAge > TimeSpan.Zero && nowUtc - frameUtc > maxAge)
            return FrameDisposition.StaleCapture;
        return null;
    }
}
