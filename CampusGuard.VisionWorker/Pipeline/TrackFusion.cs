using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>One face of one frame, as track fusion sees it: its embedding and how much it counts.</summary>
public sealed record TrackFusionSample(float[] Embedding, double Weight);

/// <summary>
/// What the worker hands the stabilizer when RecognitionSettings.TrackFusionEnabled
/// is on. Samples[i] belongs to faces[i] (null = no embedding this frame).
/// Match scores a fused embedding against the gallery with the production
/// rules and returns null when there is no valid answer.
/// </summary>
public sealed record TrackFusionInput(TrackFusionSample?[] Samples, Func<float[], FaceMatch?> Match);

/// <summary>
/// REC-1 R4: the maths of per-track embedding fusion. Pure: no image, no
/// model, no state. The buffer, the reset rule and the decision live in
/// RecognitionStabilizer.
/// </summary>
public static class TrackFusion
{
    /// <summary>The smallest weight a frame can have, so the mean always exists.</summary>
    public const double MinWeight = 1.0;

    /// <summary>
    /// The weight of a frame: the camera-template ranking score (face size,
    /// sharpness of the aligned crop, detection score, pose from the five
    /// landmarks), 1..100. An unmeasured sharpness counts as 0.
    /// </summary>
    public static double QualityWeight(CoreFaceDetection face, double? sharpness)
    {
        TemplatePose? pose = null;
        if (face.Landmarks is { Length: 5 } points)
        {
            var landmarks = new TemplateLandmark[5];
            for (int i = 0; i < 5; i++) landmarks[i] = new(points[i].X, points[i].Y);
            pose = CameraTemplateQuality.EstimatePose(landmarks);
        }

        double score = CameraTemplateQuality.Score(
            Math.Min(face.Box.Width, face.Box.Height), face.Score, sharpness ?? 0, pose);
        return double.IsFinite(score) ? Math.Max(MinWeight, score) : MinWeight;
    }

    /// <summary>
    /// The quality-weighted mean of the samples, L2-normalised. Null when the
    /// samples do not have one length or cancel out (no direction to match).
    /// </summary>
    public static float[]? Fuse(IReadOnlyList<TrackFusionSample> samples)
    {
        if (samples.Count == 0) return null;
        int length = samples[0].Embedding.Length;
        if (length == 0) return null;

        var sum = new double[length];
        foreach (var sample in samples)
        {
            if (sample.Embedding.Length != length) return null;
            double weight = double.IsFinite(sample.Weight) ? Math.Max(MinWeight, sample.Weight) : MinWeight;
            for (int i = 0; i < length; i++) sum[i] += weight * sample.Embedding[i];
        }

        double normSquared = 0;
        foreach (double value in sum) normSquared += value * value;
        double norm = Math.Sqrt(normSquared);
        if (!double.IsFinite(norm) || norm < 1e-9) return null;

        var fused = new float[length];
        for (int i = 0; i < length; i++) fused[i] = (float)(sum[i] / norm);
        return fused;
    }
}
