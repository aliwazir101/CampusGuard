using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlatePaddlePromotionHookIntegrityTests
{
    [Fact]
    public void AssessmentAcceptsStrongExactEvidence()
    {
        PlatePaddleEvidenceAssessment result = Assess(
            Shadow("CZP275", 0.95, 5));

        Assert.True(result.IsStrong);
        Assert.Equal("CZP275", result.NormalizedPlate);
        Assert.Equal("strong-exact-evidence", result.Reason);
    }

    [Fact]
    public void AssessmentRejectsNonExactEnsemble()
    {
        PlatePaddleEvidenceAssessment result = Assess(
            Shadow("CZP275", 0.95, 5, "no-consensus"));

        Assert.False(result.IsStrong);
        Assert.Contains("ensemble-not-exact", result.Reason);
    }

    [Fact]
    public void AssessmentRejectsInsufficientVariantVotes()
    {
        PlatePaddleEvidenceAssessment result = Assess(
            Shadow("CZP275", 0.95, 3));

        Assert.False(result.IsStrong);
        Assert.Contains("variant-votes-below-threshold", result.Reason);
    }

    [Fact]
    public void AssessmentRejectsLowConfidence()
    {
        PlatePaddleEvidenceAssessment result = Assess(
            Shadow("CZP275", 0.70, 6));

        Assert.False(result.IsStrong);
        Assert.Contains("confidence-below-threshold", result.Reason);
    }

    [Fact]
    public void AssessmentRejectsStructurallyInvalidPlate()
    {
        PlatePaddleEvidenceAssessment result = Assess(
            Shadow("CZPZ", 0.99, 6));

        Assert.False(result.IsStrong);
        Assert.Contains("operational-format-invalid", result.Reason);
    }

    [Fact]
    public void ConflictingStrongEvidenceAfterLockRequiresReview()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = gate.Observe(
            "Office", null, Shadow("CZP275", 0.99, 6),
            now, 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision promoted = gate.Observe(
            "Office", null, Shadow("CZP275", 0.98, 5),
            now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision conflict = gate.Observe(
            "Office", null, Shadow("ABC123", 0.99, 6),
            now.AddSeconds(2), 4, 0.85, 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, promoted.Status);
        Assert.Equal(PlatePaddlePromotionStatus.Conflict, conflict.Status);
        Assert.Contains("post-promotion-strong-conflict", conflict.Reason);
    }

    [Fact]
    public void AmbiguityGuardDetectsOInAlphabeticPrefix()
    {
        Assert.True(PlatePaddleAmbiguityGuard.HasPotentialOQAmbiguity("BOE469"));
    }

    [Fact]
    public void AmbiguityGuardIgnoresOAfterNumericSectionStarts()
    {
        Assert.False(PlatePaddleAmbiguityGuard.HasPotentialOQAmbiguity("ABC1O3"));
    }

    [Fact]
    public void AmbiguityGuardReturnsExactPrefixIndex()
    {
        IReadOnlyList<int> indices =
            PlatePaddleAmbiguityGuard.PotentialOQIndices("BOE469");

        Assert.Single(indices);
        Assert.Equal(1, indices[0]);
    }

    [Fact]
    public void AmbiguityGuardNormalizesSpacingAndHyphens()
    {
        IReadOnlyList<int> indices =
            PlatePaddleAmbiguityGuard.PotentialOQIndices("B-O E 469");

        Assert.Single(indices);
        Assert.Equal(1, indices[0]);
    }

    private static PlatePaddleEvidenceAssessment Assess(PlateShadowRead read) =>
        PlatePaddlePromotionGate.AssessEvidence(read, 4, 0.85, 6, 8);

    private static PlateShadowRead Shadow(
        string text,
        double confidence,
        int votes,
        string mode = "exact") =>
        new(
            PlateShadowReadStatus.Available,
            text,
            confidence,
            100,
            "PP-OCRv6_rec_small",
            $"ensemble={mode}:{votes}/6",
            new PlateShadowEnsembleEvidence(votes, 6, mode));
}
