using CampusGuard.Core.Domain.AI;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// One face that reached the embedder, or did not (Embedding null). REC-1 R4:
/// FusedFrames above 0 means the stabilizer decided this face from a track's
/// fused embedding (FusedEmbedding, best similarity FusedSimilarity) instead
/// of the frame's own. EVAL-1: Box is the face's detection box (coordinates
/// and size only, never pixels); every detected face of a frame is recorded,
/// so the event list can follow a face from frame to frame.
/// </summary>
public sealed record EvalProbe(
    string ClipId,
    long Sequence,
    double VideoSeconds,
    int FaceIndex,
    int FaceSizePx,
    double DetectionScore,
    bool ReachedEmbedder,
    string Outcome,
    float[]? Embedding,
    double? Sharpness,
    double? BestSimilarity,
    double? SecondBestSimilarity,
    int? MatchedPersonId,
    int FusedFrames = 0,
    double? FusedSimilarity = null,
    float[]? FusedEmbedding = null,
    Core.Domain.Common.FaceRect? Box = null)
{
    /// <summary>The embedding the pipeline's decision was made from.</summary>
    public float[]? EffectiveEmbedding => FusedFrames > 0 && FusedEmbedding != null ? FusedEmbedding : Embedding;

    /// <summary>The pipeline's best similarity for the decision it used.</summary>
    public double? EffectiveSimilarity => FusedFrames > 0 && FusedEmbedding != null ? FusedSimilarity : BestSimilarity;
}

/// <summary>One processed frame of a clip.</summary>
public sealed record EvalFrameRecord(
    string ClipId, long Sequence, double VideoSeconds, int FaceCount, int MaxFaceSizePx, string Failure);

/// <summary>
/// An event the stabilizer fired (and the worker persisted). EVAL-1: Box is the
/// detection box of the face that fired it (coordinates and size only), and
/// FusedFrames the frames behind a fused decision (0 = single frame).
/// </summary>
public sealed record EvalEvent(
    string ClipId, long Sequence, double VideoSeconds, string Kind, int? PersonId, double Similarity, Guid? TrackId,
    Core.Domain.Common.FaceRect? Box = null, int FusedFrames = 0);

/// <summary>
/// REC-1 R3: the probe the harness attaches to the worker. It copies what the
/// pipeline computed, tagged with the clip being played; it never changes the
/// frame, the faces or the decisions.
/// </summary>
public sealed class EvalRecorder : IFaceEvalProbe
{
    private readonly object _sync = new();
    private string _clipId = "";
    private readonly Dictionary<long, double> _videoSeconds = new();

    public List<EvalProbe> Probes { get; } = new();
    public List<EvalFrameRecord> Frames { get; } = new();
    public List<EvalEvent> Events { get; } = new();

    public void BeginClip(string clipId)
    {
        lock (_sync)
        {
            _clipId = clipId;
            _videoSeconds.Clear();
        }
    }

    /// <summary>The video time of a sequence number of the current clip.</summary>
    public void Expect(long sequence, double videoSeconds)
    {
        lock (_sync) _videoSeconds[sequence] = videoSeconds;
    }

    public void OnFaceFrame(FaceEvalFrame frame)
    {
        lock (_sync)
        {
            long sequence = frame.Task.CaptureSequence;
            double seconds = _videoSeconds.TryGetValue(sequence, out double s) ? s : 0;
            var faces = frame.Faces ?? Array.Empty<Core.Domain.Common.CoreFaceDetection>();

            int maxSize = 0;
            for (int i = 0; i < faces.Length; i++)
            {
                var face = faces[i];
                int size = (int)Math.Min(face.Box.Width, face.Box.Height);
                maxSize = Math.Max(maxSize, size);
                var result = frame.Results != null && i < frame.Results.Length ? frame.Results[i] : null;
                var match = result?.Match;
                // The stabilizer's faces are index-aligned with the detections.
                var decided = i < frame.Stabilized.Faces.Length ? frame.Stabilized.Faces[i] : null;
                bool fused = decided is { FusedFrames: > 0, FusedEmbedding: not null };
                Probes.Add(new EvalProbe(
                    _clipId, sequence, seconds, i, size, face.Score,
                    result?.Embedding != null,
                    result?.Outcome.ToString() ?? "BelowGate",
                    result?.Embedding is { } embedding ? (float[])embedding.Clone() : null,
                    result?.Sharpness,
                    match?.Similarity,
                    match?.SecondBestSimilarity,
                    match is { IsMatch: true } ? match.PersonId : null,
                    fused ? decided!.FusedFrames : 0,
                    fused ? decided!.Similarity : null,
                    fused ? (float[])decided!.FusedEmbedding!.Clone() : null,
                    face.Box));
            }

            Frames.Add(new EvalFrameRecord(_clipId, sequence, seconds, faces.Length, maxSize, frame.Failure.ToString()));

            foreach (var stabilized in frame.Stabilized.Faces)
            {
                string? kind = stabilized.FireKnownEvent ? "Known"
                    : stabilized.FireUnknownEvent ? "Unknown"
                    : stabilized.FireReviewEvent ? "Review"
                    : null;
                if (kind != null)
                    Events.Add(new EvalEvent(_clipId, sequence, seconds, kind, stabilized.PersonId,
                        stabilized.Similarity, stabilized.Reservation?.TrackId, stabilized.Face.Box,
                        stabilized.FusedFrames > 0 && stabilized.FusedEmbedding != null ? stabilized.FusedFrames : 0));
            }
        }
    }
}
