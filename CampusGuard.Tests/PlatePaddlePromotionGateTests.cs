using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlatePaddlePromotionGateTests
{
    [Fact]
    public void OperationalFormatAcceptsLetterDigitPlate()
    {
        Assert.True(PlateOperationalFormatValidator.IsPlausible("CZP-275", 6, 8));
        Assert.True(PlateOperationalFormatValidator.IsPlausible("KQ 5440", 6, 8));
    }

    [Fact]
    public void OperationalFormatRejectsAllLetterCanonical()
    {
        Assert.False(PlateOperationalFormatValidator.IsPlausible("CZPZ", 6, 8));
    }

    [Fact]
    public void OperationalFormatRejectsPartialFiveCharacterRead()
    {
        Assert.False(PlateOperationalFormatValidator.IsPlausible("CZP27", 6, 8));
    }

    [Fact]
    public void StrongEvidenceRequiresExactMinimumVariantVotes()
    {
        PlateShadowRead read = Shadow("CZP275", 0.99, votes: 3, mode: "exact");

        Assert.False(PlatePaddlePromotionGate.IsStrongExactEvidence(
            read, 4, 0.85, 6, 8, out _));
    }

    [Fact]
    public void FirstStrongFrameRemainsPending()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        PlatePaddlePromotionDecision decision = gate.Observe(
            "Office",
            "CZPZ",
            Shadow("CZP275", 1.00, 6),
            now,
            4,
            0.85,
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.Pending, decision.Status);
        Assert.Equal("CZP275", decision.PlateText);
        Assert.Equal(1, decision.Support);
    }

    [Fact]
    public void SecondMatchingStrongFramePromotes()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = gate.Observe(
            "Office", "CZPZ", Shadow("CZP275", 1.00, 6),
            now, 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision decision = gate.Observe(
            "Office", "CZPZ", Shadow("CZP275", 0.99, 5),
            now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.Equal("CZP275", decision.PlateText);
        Assert.Equal(2, decision.Support);
        Assert.True(decision.AverageConfidence >= 0.99);

        PlatePaddlePromotionDecision nextVehicle = gate.GetDecision(
            "Office",
            "ABC123",
            now.AddSeconds(2),
            2,
            6,
            6,
            8);
        Assert.Equal(PlatePaddlePromotionStatus.None, nextVehicle.Status);
        Assert.True(nextVehicle.PrimaryIsPlausible);
    }

    [Fact]
    public void ConflictingStrongFramesRequireReview()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = gate.Observe(
            "Office", "ABC123", Shadow("CZP275", 0.99, 6),
            now, 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision decision = gate.Observe(
            "Office", "ABC123", Shadow("ABC123", 0.98, 6),
            now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Conflict, decision.Status);
        Assert.Contains("strong-shadow-conflict", decision.Reason);
    }

    [Fact]
    public void WeakShadowDoesNotBlockPlausiblePrimary()
    {
        var gate = new PlatePaddlePromotionGate();

        PlatePaddlePromotionDecision decision = gate.Observe(
            "Office",
            "ABC123",
            Shadow("ABC123", 0.50, 6),
            DateTime.UtcNow,
            4,
            0.85,
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.None, decision.Status);
        Assert.True(decision.PrimaryIsPlausible);
    }

    [Fact]
    public void NoEvidenceMarksAllLetterPrimaryImplausible()
    {
        var gate = new PlatePaddlePromotionGate();

        PlatePaddlePromotionDecision decision = gate.GetDecision(
            "Office",
            "CZPZ",
            DateTime.UtcNow,
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.None, decision.Status);
        Assert.False(decision.PrimaryIsPlausible);
    }

    [Fact]
    public void RecognitionSettingsUseStrictPromotionDefaults()
    {
        var settings = new RecognitionSettings();

        Assert.True(settings.AnprPaddlePromotionEnabled);
        Assert.Equal(4, settings.AnprPaddlePromotionMinimumVariantVotes);
        Assert.Equal(0.85, settings.AnprPaddlePromotionMinimumConfidence, 3);
        Assert.Equal(2, settings.AnprPaddlePromotionMinimumFrameConfirmations);
        Assert.Equal(6, settings.AnprOperationalPlateMinimumLength);
        Assert.True(settings.AnprRejectStructurallyInvalidOperationalPlate);
    }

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
