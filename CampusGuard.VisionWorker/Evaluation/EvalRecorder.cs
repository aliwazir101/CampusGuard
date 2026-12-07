using CampusGuard.Core.Domain.AI;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>One face that reached the embedder, or did not (Embedding null).</summary>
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
    int? MatchedPersonId);

/// <summary>One processed frame of a clip.</summary>
public sealed record EvalFrameRecord(
    string ClipId, long Sequence, double VideoSeconds, int FaceCount, int MaxFaceSizePx, string Failure);

/// <summary>An event the stabilizer fired (and the worker persisted).</summary>
public sealed record EvalEvent(
    string ClipId, long Sequence, double VideoSeconds, string Kind, int? PersonId, double Similarity, Guid? TrackId);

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
                Probes.Add(new EvalProbe(
                    _clipId, sequence, seconds, i, size, face.Score,
                    result?.Embedding != null,
                    result?.Outcome.ToString() ?? "BelowGate",
                    result?.Embedding is { } embedding ? (float[])embedding.Clone() : null,
                    result?.Sharpness,
                    match?.Similarity,
                    match?.SecondBestSimilarity,
                    match is { IsMatch: true } ? match.PersonId : null));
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
                        stabilized.Similarity, stabilized.Reservation?.TrackId));
            }
        }
    }
}
