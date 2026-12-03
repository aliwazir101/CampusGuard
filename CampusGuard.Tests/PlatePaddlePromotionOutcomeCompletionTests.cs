using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlatePaddlePromotionOutcomeCompletionTests
{
    [Fact]
    public void CandidateReadyIsNotYetTerminal()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "CZP275", now);
        PlatePaddlePromotionDecision decision =
            Observe(gate, "CZP275", now.AddSeconds(1));

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.False(decision.IsTerminal);
        Assert.Contains("awaiting", decision.Reason);
    }

    [Fact]
    public void AmbiguousCandidateTimesOutToReviewRequired()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "BOE469", now, MixedOQDetail());
        _ = Observe(gate, "BOE469", now.AddSeconds(1), MixedOQDetail());
        PlatePaddlePromotionDecision decision = gate.GetDecision(
            "Office", null, now.AddSeconds(17), 2, 6, 6, 8);

        Assert.Equal(
            PlatePaddlePromotionStatus.ReviewRequired,
            decision.Status);
        Assert.True(decision.IsTerminal);
        Assert.Contains("consensus-timeout-with-oq-ambiguity", decision.Reason);
        Assert.Contains("index1", decision.Reason);
    }

    [Fact]
    public void NonAmbiguousCandidateTimesOutToExpired()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "CZP275", now);
        _ = Observe(gate, "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision decision = gate.GetDecision(
            "Office", null, now.AddSeconds(17), 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Expired, decision.Status);
        Assert.True(decision.IsTerminal);
        Assert.Contains("without-terminal-resolution", decision.Reason);
    }

    [Fact]
    public void CompleteConsensusPromotesExactCandidate()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "CZP275", now);
        _ = Observe(gate, "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision decision = gate.CompleteConsensus(
            "Office", "CZP275", now.AddSeconds(2), 6, 8, "glyph-final");

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.True(decision.IsTerminal);
        Assert.Equal("CZP275", decision.PlateText);
    }

    [Fact]
    public void CompleteConsensusAllowsOnlyOQResolution()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "BOE469", now, MixedOQDetail());
        _ = Observe(gate, "BOE469", now.AddSeconds(1), MixedOQDetail());
        PlatePaddlePromotionDecision decision = gate.CompleteConsensus(
            "Office", "BQE469", now.AddSeconds(2), 6, 8, "authoritative");

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.True(decision.IsTerminal);
        Assert.Equal("BQE469", decision.PlateText);
    }

    [Fact]
    public void CompleteConsensusRejectsUnrelatedResolution()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "BOE469", now);
        _ = Observe(gate, "BOE469", now.AddSeconds(1));
        PlatePaddlePromotionDecision decision = gate.CompleteConsensus(
            "Office", "BBE469", now.AddSeconds(2), 6, 8, "bad-resolution");

        Assert.Equal(
            PlatePaddlePromotionStatus.ReviewRequired,
            decision.Status);
        Assert.True(decision.IsTerminal);
        Assert.Contains("consensus-result-conflicts", decision.Reason);
    }

    [Fact]
    public void ExplicitReviewOutcomeIsSticky()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        PlatePaddlePromotionDecision first = gate.RequireReview(
            "Office", now, "manual-fail-closed");
        PlatePaddlePromotionDecision second = gate.GetDecision(
            "Office", "ABC123", now.AddSeconds(1), 2, 6, 6, 8);

        Assert.Equal(
            PlatePaddlePromotionStatus.ReviewRequired,
            first.Status);
        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.Reason, second.Reason);
        Assert.True(second.IsTerminal);
    }

    [Fact]
    public void AdditionalStrongFrameExtendsInactivityDeadline()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "BOE469", now, MixedOQDetail());
        _ = Observe(gate, "BOE469", now.AddSeconds(1), MixedOQDetail());
        _ = Observe(gate, "BOE469", now.AddSeconds(5), MixedOQDetail());

        PlatePaddlePromotionDecision retained = gate.GetDecision(
            "Office", null, now.AddSeconds(17), 2, 6, 6, 8);
        PlatePaddlePromotionDecision expired = gate.GetDecision(
            "Office", null, now.AddSeconds(21), 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, retained.Status);
        Assert.False(retained.IsTerminal);
        Assert.Equal(
            PlatePaddlePromotionStatus.ReviewRequired,
            expired.Status);
        Assert.True(expired.IsTerminal);
    }

    [Fact]
    public void VariantEvidenceParsesMixedOQReads()
    {
        PlatePaddleVariantOQEvidence evidence =
            PlatePaddleVariantOQEvidence.Parse(
                "BOE469",
                MixedOQDetail());

        Assert.True(evidence.Votes.TryGetValue(1, out PlatePaddleOQVote? vote));
        Assert.NotNull(vote);
        Assert.Equal(2, vote.QVotes);
        Assert.Equal(1, vote.OVotes);
    }

    [Fact]
    public void ConfirmedAbsenceClearsTerminalOutcomeForNextVehicle()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = gate.RequireReview("Office", now, "review");
        Assert.False(gate.ObserveNoPlate("Office", now, 2));
        Assert.True(gate.ObserveNoPlate("Office", now.AddSeconds(3), 2));

        PlatePaddlePromotionDecision next = gate.GetDecision(
            "Office", "ABC123", now.AddSeconds(4), 2, 6, 6, 8);
        Assert.Equal(PlatePaddlePromotionStatus.None, next.Status);
    }

    private static PlatePaddlePromotionDecision Observe(
        PlatePaddlePromotionGate gate,
        string plate,
        DateTime now,
        string? detail = null) =>
        gate.Observe(
            "Office",
            null,
            Shadow(plate, detail),
            now,
            4,
            0.85,
            2,
            6,
            6,
            8);

    private static PlateShadowRead Shadow(
        string text,
        string? detail = null) =>
        new(
            PlateShadowReadStatus.Available,
            text,
            0.95,
            100,
            "PP-OCRv6_rec_small",
            detail ?? "ensemble=exact:5/6",
            new PlateShadowEnsembleEvidence(5, 6, "exact"));

    private static string MixedOQDetail() =>
        "ensemble=exact:3/6; variants=[" +
        "original:BQE469@0.86/121.3ms," +
        "clahe:BOE469@0.89/155.2ms," +
        "gamma:BQE469@0.88/94.6ms]";
}
