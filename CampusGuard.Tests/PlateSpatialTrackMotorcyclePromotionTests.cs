using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlateSpatialTrackMotorcyclePromotionTests
{
    [Fact]
    public void CompactMotorcyclePlateIsAcceptedBelowConfiguredCarMinimum()
    {
        Assert.True(PlateOperationalFormatValidator.IsPlausible("NP993", 6, 8));
        Assert.True(PlateOperationalFormatValidator.IsCompactMotorcycleFormat("NP993"));
    }

    [Fact]
    public void CompactMotorcyclePlateRejectsTooShortValue()
    {
        Assert.False(PlateOperationalFormatValidator.IsCompactMotorcycleFormat("NP99"));
    }

    [Fact]
    public void CompactMotorcyclePlateRejectsMixedLetterDigitSuffix()
    {
        Assert.False(PlateOperationalFormatValidator.IsCompactMotorcycleFormat("NP9A3"));
    }

    [Fact]
    public void CompactMotorcyclePlateRejectsLetterOnlyValue()
    {
        Assert.False(PlateOperationalFormatValidator.IsCompactMotorcycleFormat("NPABC"));
    }

    [Fact]
    public void SpatialResolverReusesTrackForSmallMotion()
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        DateTime now = DateTime.UtcNow;

        PlateSpatialTrackScope first = resolver.Resolve(
            "Office", 900, 680, 80, 40, 1920, 1080, now);
        PlateSpatialTrackScope second = resolver.Resolve(
            "Office", 908, 684, 82, 41, 1920, 1080, now.AddSeconds(1));

        Assert.Equal(first.ScopeKey, second.ScopeKey);
        Assert.False(second.IsNewTrack);
    }

    [Fact]
    public void SpatialResolverSeparatesDistantPlatesOnSameCamera()
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        DateTime now = DateTime.UtcNow;

        PlateSpatialTrackScope centre = resolver.Resolve(
            "Office", 720, 610, 80, 40, 1920, 1080, now);
        PlateSpatialTrackScope right = resolver.Resolve(
            "Office", 1650, 650, 85, 42, 1920, 1080, now.AddMilliseconds(100));

        Assert.NotEqual(centre.ScopeKey, right.ScopeKey);
        Assert.NotEqual(centre.TrackId, right.TrackId);
    }

    [Fact]
    public void SpatialResolverSeparatesImplausibleSizeJumpAtSameCentre()
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        DateTime now = DateTime.UtcNow;

        PlateSpatialTrackScope small = resolver.Resolve(
            "Office", 950, 600, 70, 35, 1920, 1080, now);
        PlateSpatialTrackScope large = resolver.Resolve(
            "Office", 870, 550, 240, 120, 1920, 1080, now.AddSeconds(1));

        Assert.NotEqual(small.ScopeKey, large.ScopeKey);
    }

    [Fact]
    public void ConfirmedCameraAbsenceReturnsAllSpatialScopes()
    {
        var resolver = new PlateSpatialTrackScopeResolver();
        DateTime now = DateTime.UtcNow;
        PlateSpatialTrackScope first = resolver.Resolve(
            "Office", 700, 600, 80, 40, 1920, 1080, now);
        PlateSpatialTrackScope second = resolver.Resolve(
            "Office", 1600, 620, 80, 40, 1920, 1080, now);

        Assert.Empty(resolver.ObserveNoPlate("Office", now, 2));
        IReadOnlyList<string> departed = resolver.ObserveNoPlate(
            "Office", now.AddSeconds(3), 2);

        Assert.Contains(first.ScopeKey, departed);
        Assert.Contains(second.ScopeKey, departed);
        Assert.Equal(2, departed.Count);
    }

    [Fact]
    public void Np993StrongEvidenceReachesCandidateReady()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;
        const string scope = "Office|anpr-spatial-track:2";

        _ = gate.Observe(scope, null, Shadow("NP993"), now, 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision decision = gate.Observe(
            scope, null, Shadow("NP993"), now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.False(decision.IsTerminal);
        Assert.Equal("NP993", decision.PlateText);
    }

    [Fact]
    public void TerminalConflictOnCzpTrackDoesNotBlockNpTrack()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;
        const string czpScope = "Office|anpr-spatial-track:1";
        const string npScope = "Office|anpr-spatial-track:2";

        _ = gate.Observe(czpScope, null, Shadow("C7P275"), now, 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision conflict = gate.Observe(
            czpScope, null, Shadow("CZP275"), now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);
        _ = gate.Observe(npScope, null, Shadow("NP993"), now.AddSeconds(2), 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision npReady = gate.Observe(
            npScope, null, Shadow("NP993"), now.AddSeconds(3), 4, 0.85, 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Conflict, conflict.Status);
        Assert.True(conflict.IsTerminal);
        Assert.Equal(PlatePaddlePromotionStatus.Promoted, npReady.Status);
        Assert.False(npReady.IsTerminal);
        Assert.Equal("NP993", npReady.PlateText);
    }

    [Fact]
    public void CompletingNpTrackDoesNotChangeCzpTrackOutcome()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;
        const string czpScope = "Office|anpr-spatial-track:1";
        const string npScope = "Office|anpr-spatial-track:2";

        PlatePaddlePromotionDecision czpReview = gate.RequireReview(
            czpScope, now, "strong-shadow-conflict:C7P275,CZP275");
        _ = gate.Observe(npScope, null, Shadow("NP993"), now, 4, 0.85, 2, 6, 6, 8);
        _ = gate.Observe(npScope, null, Shadow("NP993"), now.AddSeconds(1), 4, 0.85, 2, 6, 6, 8);
        PlatePaddlePromotionDecision npPromoted = gate.CompleteConsensus(
            npScope, "NP993", now.AddSeconds(2), 6, 8, "strong-shadow");
        PlatePaddlePromotionDecision czpStillReview = gate.GetDecision(
            czpScope, null, now.AddSeconds(3), 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, npPromoted.Status);
        Assert.True(npPromoted.IsTerminal);
        Assert.Equal(PlatePaddlePromotionStatus.ReviewRequired, czpReview.Status);
        Assert.Equal(czpReview.Reason, czpStillReview.Reason);
    }

    [Fact]
    public void ClearingOnePromotionScopeDoesNotClearAnother()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;
        const string firstScope = "Office|anpr-spatial-track:1";
        const string secondScope = "Office|anpr-spatial-track:2";

        _ = gate.RequireReview(firstScope, now, "review-first");
        _ = gate.Observe(secondScope, null, Shadow("NP993"), now, 4, 0.85, 2, 6, 6, 8);
        Assert.False(gate.ObserveNoPlate(firstScope, now, 2));
        Assert.True(gate.ObserveNoPlate(firstScope, now.AddSeconds(3), 2));

        PlatePaddlePromotionDecision second = gate.GetDecision(
            secondScope, null, now.AddSeconds(3), 2, 6, 6, 8);
        Assert.Equal(PlatePaddlePromotionStatus.Pending, second.Status);
        Assert.Equal("NP993", second.PlateText);
    }

    private static PlateShadowRead Shadow(string text) =>
        new(
            PlateShadowReadStatus.Available,
            text,
            0.96,
            100,
            "PP-OCRv6_rec_small",
            "ensemble=exact:5/6",
            new PlateShadowEnsembleEvidence(5, 6, "exact"));
}
