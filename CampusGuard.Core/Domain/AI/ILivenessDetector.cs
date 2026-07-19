using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Domain.AI;

/// <summary>
/// Result of one passive liveness (presentation-attack-detection) check.
/// IsLive = the fused model vote landed on the genuine class; the score is
/// the averaged genuine-class probability (0..1). Callers apply their own
/// acceptance threshold on top (RecognitionSettings.LivenessThreshold).
/// </summary>
public record LivenessResult(bool IsLive, float LivenessScore);

public interface ILivenessDetector
{
    /// <summary>
    /// True when the detector can actually produce verdicts (models
    /// loaded). When false, callers must record events as NOT CHECKED
    /// (LivenessVerified=false, LivenessScore=null) - never guess.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Verify liveness for one detected face. imageBytes is the FULL
    /// encoded camera frame (not a pre-cropped face) - the detector does
    /// its own scale-aware cropping around detection.Box, because the
    /// MiniFASNet models read recapture context AROUND the face (screen
    /// bezels, print edges, moire), not just the face itself.
    /// </summary>
    Task<LivenessResult> VerifyLivenessAsync(byte[] imageBytes, CoreFaceDetection detection);
}
