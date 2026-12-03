using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI;

// PERF-1: Infrastructure-only overloads that take an already-decoded BGR
// frame. The Core interfaces (IFaceDetector, IFaceAligner, ILivenessDetector)
// stay byte[]-based and untouched so Core never references OpenCV and the
// mock implementations keep working. The VisionWorker decodes each frame
// ONCE and uses these overloads when the registered implementation offers
// them; otherwise it falls back to the byte[] path.
//
// Ownership contract for every Mat passed in: the caller owns it, it is
// READ-ONLY for the callee, and the callee must not keep a reference past
// the call (or past the awaited task for the liveness overload).

public interface IDecodedFrameFaceDetector
{
    /// <summary>
    /// Detect faces on a decoded frame. <paramref name="maxSidePx"/> caps the
    /// detector INPUT long side (0 = full resolution = legacy behaviour; a
    /// value at or above the frame's long side also means full resolution).
    /// Boxes and landmarks are returned in FRAME coordinates regardless of
    /// the input size used, so downstream crops stay full-resolution.
    /// </summary>
    CoreFaceDetection[] Detect(Mat frame, int maxSidePx);

    /// <summary>Detector input size used by the most recent Detect call (diagnostic).</summary>
    Size LastDetectionInputSize { get; }
}

public interface IDecodedFrameFaceAligner
{
    /// <summary>Same contract as IFaceAligner.AlignAndCrop, from a decoded frame.</summary>
    byte[] AlignAndCrop(Mat frame, CoreFaceDetection face);
}

public interface IDecodedFrameLivenessDetector
{
    /// <summary>Same contract as ILivenessDetector.VerifyLivenessAsync, from a decoded frame.</summary>
    Task<LivenessResult> VerifyLivenessAsync(Mat frame, CoreFaceDetection detection);
}
