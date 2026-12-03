namespace CampusGuard.Core.Domain.AI;

public enum GalleryLoadState { NotLoaded, Ready, Failed, Empty, Degraded }
public enum GalleryFailure { None, InfrastructureUnavailable, DatabaseUnavailable, IntegrityFailure, InferenceFailed, ModelRestartRequired }

public sealed record GalleryHealth(GalleryLoadState State, GalleryFailure Failure = GalleryFailure.None,
    int RejectedInputs = 0, IReadOnlyList<int>? UncoveredPersonIds = null, long CoverageRevision = 0)
{
    public bool CanMatch => State is GalleryLoadState.Ready or GalleryLoadState.Empty or GalleryLoadState.Degraded;
    public bool HasCoverageGap => UncoveredPersonIds is { Count: > 0 };
    public bool RestartRequired => Failure == GalleryFailure.ModelRestartRequired;
}

// Only this explicit input fault is safe to quarantine. Arbitrary inference
// exceptions remain systemic; native/runtime failures must never be swallowed.
public sealed class InvalidFaceInputException : Exception
{
    public InvalidFaceInputException() : base("Face input cannot be decoded.") { }
}
public sealed class FaceModelUnavailableException : Exception
{
    public FaceModelUnavailableException() : base("Face model unavailable; restart required.") { }
}
public enum RecognitionOutcome { Known, Unknown, QualityRejected, Unavailable, CoverageReview }
public enum RecognitionFailure
{
    None, ModelUnavailable, DetectionFailed, AlignmentFailed,
    EmbeddingFailed, InvalidEmbedding, GalleryUnavailable, GalleryFailed, InvalidMatch
}

/// <summary>Unknown means inference succeeded and matching accepted no identity.</summary>
public sealed record FaceRecognitionResult(
    RecognitionOutcome Outcome, FaceMatch? Match = null,
    RecognitionFailure Failure = RecognitionFailure.None)
{
    public static FaceRecognitionResult Unavailable(RecognitionFailure reason) =>
        new(RecognitionOutcome.Unavailable, Failure: reason);
}

public static class FaceEmbeddingValidation
{
    public static bool IsValid(float[]? embedding, int dimensions)
    {
        if (embedding is null || embedding.Length != dimensions || dimensions <= 0)
            return false;
        double normSquared = 0;
        foreach (float value in embedding)
        {
            if (!float.IsFinite(value)) return false;
            normSquared += (double)value * value;
        }
        return double.IsFinite(normSquared) && normSquared > 0;
    }
}
