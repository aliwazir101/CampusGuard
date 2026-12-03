using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlatePaddleLongRangeRetentionTests
{
    private const string Scope = "Office|anpr-spatial-track:1";

    [Fact]
    public void PlausibleCrnnJitterCannotResetLockedShadowCandidate()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "ACZPZID", "CZP275", now);
        PlatePaddlePromotionDecision ready = Observe(
            gate, "ACZPZID", "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision retained = Observe(
            gate, "GCZP2IS", "CZP275", now.AddSeconds(4));

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, ready.Status);
        Assert.Equal(PlatePaddlePromotionStatus.Promoted, retained.Status);
        Assert.Equal("CZP275", retained.PlateText);
        Assert.False(retained.IsTerminal);
    }

    [Fact]
    public void GetDecisionWithDifferentPrimaryPreservesLockedCandidate()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "ACZPZID", "CZP275", now);
        _ = Observe(gate, "ACZPZID", "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision decision = gate.GetDecision(
            Scope,
            "HICZP2I5",
            now.AddSeconds(4),
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
        Assert.Equal("CZP275", decision.PlateText);
        Assert.False(decision.IsTerminal);
    }

    [Fact]
    public void CompletelyUnrelatedPlausiblePrimaryStartsFreshVehicleState()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "ACZPZID", "CZP275", now);
        _ = Observe(gate, "ACZPZID", "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision nextVehicle = gate.GetDecision(
            Scope,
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
    public void FreshStrongEvidenceExtendsLongRangeInactivityWindow()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "ACZPZID", "CZP275", now);
        _ = Observe(gate, "ACZPZID", "CZP275", now.AddSeconds(1));
        _ = Observe(gate, "GCZP2IS", "CZP275", now.AddSeconds(12));
        PlatePaddlePromotionDecision retained = gate.GetDecision(
            Scope,
            null,
            now.AddSeconds(24),
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, retained.Status);
        Assert.False(retained.IsTerminal);
        Assert.Equal("CZP275", retained.PlateText);
    }

    [Fact]
    public void CandidateExpiresAfterLongRangeEvidenceBecomesInactive()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, null, "CZP275", now);
        _ = Observe(gate, null, "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision expired = gate.GetDecision(
            Scope,
            null,
            now.AddSeconds(17),
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.Expired, expired.Status);
        Assert.True(expired.IsTerminal);
        Assert.Contains("idle=", expired.Reason);
    }

    [Fact]
    public void AbsoluteDeadlineStillBoundsContinuousCandidateRetention()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, null, "CZP275", now);
        _ = Observe(gate, null, "CZP275", now.AddSeconds(1));
        foreach (int second in new[] { 10, 20, 30, 40, 50 })
            _ = Observe(gate, null, "CZP275", now.AddSeconds(second));

        PlatePaddlePromotionDecision expired = gate.GetDecision(
            Scope,
            null,
            now.AddSeconds(61),
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.Expired, expired.Status);
        Assert.True(expired.IsTerminal);
        Assert.Contains("absolute=", expired.Reason);
    }

    [Fact]
    public void ConflictingStrongShadowStillFailsClosed()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, "ACZPZID", "CZP275", now);
        _ = Observe(gate, "ACZPZID", "CZP275", now.AddSeconds(1));
        PlatePaddlePromotionDecision conflict = Observe(
            gate, "HC7P2I5", "C7P275", now.AddSeconds(2));

        Assert.Equal(PlatePaddlePromotionStatus.Conflict, conflict.Status);
        Assert.True(conflict.IsTerminal);
        Assert.Contains("post-promotion-strong-conflict", conflict.Reason);
    }

    [Fact]
    public void ConfirmedAbsenceClearsRetainedLongRangeCandidate()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;

        _ = Observe(gate, null, "CZP275", now);
        _ = Observe(gate, null, "CZP275", now.AddSeconds(1));
        Assert.False(gate.ObserveNoPlate(Scope, now.AddSeconds(2), 3));
        Assert.True(gate.ObserveNoPlate(Scope, now.AddSeconds(6), 3));

        PlatePaddlePromotionDecision next = gate.GetDecision(
            Scope,
            null,
            now.AddSeconds(7),
            2,
            6,
            6,
            8);
        Assert.Equal(PlatePaddlePromotionStatus.None, next.Status);
    }

    [Fact]
    public void LongRangeRetentionRemainsIndependentPerSpatialTrack()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime now = DateTime.UtcNow;
        const string secondScope = "Office|anpr-spatial-track:2";

        _ = Observe(gate, null, "CZP275", now, Scope);
        _ = Observe(gate, null, "CZP275", now.AddSeconds(1), Scope);
        _ = Observe(gate, null, "NP993", now, secondScope);
        _ = Observe(gate, null, "NP993", now.AddSeconds(1), secondScope);
        _ = Observe(gate, "GCZP2IS", "CZP275", now.AddSeconds(12), Scope);

        PlatePaddlePromotionDecision first = gate.GetDecision(
            Scope, null, now.AddSeconds(17), 2, 6, 6, 8);
        PlatePaddlePromotionDecision second = gate.GetDecision(
            secondScope, null, now.AddSeconds(17), 2, 6, 6, 8);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, first.Status);
        Assert.False(first.IsTerminal);
        Assert.Equal(PlatePaddlePromotionStatus.Expired, second.Status);
        Assert.True(second.IsTerminal);
    }

    private static PlatePaddlePromotionDecision Observe(
        PlatePaddlePromotionGate gate,
        string? primary,
        string shadow,
        DateTime now,
        string scope = Scope) =>
        gate.Observe(
            scope,
            primary,
            Shadow(shadow),
            now,
            4,
            0.85,
            2,
            6,
            6,
            8);

    private static PlateShadowRead Shadow(string text) =>
        new(
            PlateShadowReadStatus.Available,
            text,
            1.00,
            650,
            "PP-OCRv6_rec_small",
            "ensemble=exact:5/6",
            new PlateShadowEnsembleEvidence(5, 6, "exact"));
}
