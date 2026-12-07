using CampusGuard.Core.Domain.AI;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Evaluation;

// REC-1 R3: the tests drive the offline entry directly.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CampusGuard.Tests")]

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// REC-1 R3: the offline entry of the evaluation harness (--face-eval). It
/// opens a pipeline session exactly as the camera loop does (session plus
/// stabilizer epoch), feeds frames one at a time to the SAME ProcessFrameAsync,
/// and closes the session. No capture loop, hub, retention or camera registry
/// is involved. Never called by the live worker.
/// </summary>
public partial class CameraWorker
{
    private IFaceEvalProbe? _evaluationProbe;

    /// <summary>
    /// Prepares the worker for offline frames: the caller has loaded the
    /// gallery itself. The probe sees every applied frame.
    /// </summary>
    internal void BeginOfflineEvaluation(IFaceEvalProbe? probe)
    {
        _evaluationProbe = probe;
        _recognitionActive = _recognition.Enabled;
        _galleryLoadFailed = !_gallery.Health.CanMatch;
    }

    /// <summary>Registers one offline camera session; returns its runtime key.</summary>
    internal string OpenOfflineSession(CameraConfig camera, long epoch)
    {
        string key = CameraRuntimeConfiguration.RuntimeKey(camera);
        var session = new CameraPipelineSession(camera, epoch, new CancellationTokenSource());
        if (!_cameraPipelines.TryAdd(key, session))
            throw new InvalidOperationException("An offline session with this runtime key is already open.");
        _stabilizer.BeginCameraEpoch(key, epoch);
        return key;
    }

    /// <summary>The real per-frame path (no plate engine).</summary>
    internal Task ProcessOfflineFrameAsync(
        CameraFrameTask task, Core.Domain.AI.IFaceDetector detector, Core.Domain.AI.IFaceAligner aligner,
        CancellationToken cancellationToken = default) =>
        ProcessFrameAsync(task, detector, aligner, null, cancellationToken);

    internal void CloseOfflineSession(string runtimeKey)
    {
        if (_cameraPipelines.TryRemove(runtimeKey, out var session))
            session.Cancellation.Dispose();
    }
}
