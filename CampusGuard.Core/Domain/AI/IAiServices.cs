using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Domain.AI;

public record FaceMatch(
    int? PersonId,
    string PersonName,
    double Similarity,
    bool IsMatch,
    string Category,
    // R1: best similarity among templates of a DIFFERENT person (0 when
    // the gallery holds one person or is empty) - the margin evidence.
    double SecondBestSimilarity = 0,
    // R1: true when the score sits in the review band, or cleared the
    // accept threshold but was refused by the second-best margin rule.
    bool ReviewCandidate = false,
    // Snapshot-bound coverage, separate from the score-only review band.
    bool CoverageIncomplete = false,
    long CoverageRevision = 0)
{
    public FaceMatch AsCoverageReview() => this with
    {
        PersonId = null, PersonName = IdentityReview.Label, IsMatch = false,
        Category = IdentityReview.CoverageIncomplete, CoverageIncomplete = true
    };
}

public interface IFaceDetector
{
    void CheckAvailability() { if (!IsAvailable) throw new FaceModelUnavailableException(); }
    bool IsAvailable => true;
    CoreFaceDetection[] Detect(byte[] frameBytes);
}

public interface IFaceAligner
{
    byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face);
}

public interface IFaceEmbedder
{
    bool IsAvailable => true;
    int EmbeddingDimensions => 128;
    float[]? GetEmbedding(byte[] alignedFaceBytes);
}

public interface IFaceGallery
{
    GalleryLoadState LoadState { get; }
    GalleryHealth Health => new(LoadState);
    void Load();
    FaceMatch Match(float[] embedding);
}

/// <summary>One gallery template as the matcher scores it (REC-1 R3 evaluation).</summary>
public sealed record GalleryTemplateVector(int PersonId, float[] Embedding);

/// <summary>
/// REC-1 R3: a read-only copy of the templates the gallery matches against, so
/// the offline harness can re-score probes with the same similarity and the
/// same FaceMatcher rule (threshold sweep, leave-one-out). Never used live.
/// </summary>
public interface IFaceGalleryTemplateSnapshot
{
    IReadOnlyList<GalleryTemplateVector> GetTemplateSnapshot();
}

public static class PersonCategory
{
    public const string Normal = "Normal";
    public const string Vip = "VIP";
    public const string Blacklist = "Blacklist";
}
