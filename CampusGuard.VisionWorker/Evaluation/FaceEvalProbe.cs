using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// REC-1 R3: observes what the real face pipeline computed for one processed
/// frame. Called by CameraWorker.ProcessFrameAsync once per applied frame,
/// only when the offline harness attached a probe. It must not change
/// anything: it only reads. Production never attaches one.
/// </summary>
public interface IFaceEvalProbe
{
    void OnFaceFrame(FaceEvalFrame frame);
}

/// <summary>
/// One processed frame. Results[i] belongs to Faces[i]; it is null when the
/// face did not reach the embedder (below MinFaceSizePx or MinDetectionScore).
/// Stabilized is the stabilizer's output for the frame, with the fire flags
/// the worker acted on.
/// </summary>
public sealed record FaceEvalFrame(
    CameraFrameTask Task,
    CoreFaceDetection[] Faces,
    FaceRecognitionResult?[] Results,
    StabilizedFrame Stabilized,
    RecognitionFailure Failure);
