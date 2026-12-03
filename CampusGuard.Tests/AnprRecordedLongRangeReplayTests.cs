using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

/// <summary>
/// U20.8: deterministic replay of the real Office-camera CZP275 sequence
/// captured at approximately 4-5 metres on 2026-07-26. These tests verify
/// promotion/retention policy only; they do not claim optical range or
/// detector performance without a live plate.
/// </summary>
public sealed class AnprRecordedLongRangeReplayTests
{
    private const string CzpScope = "Office|anpr-spatial-track:recorded-czp";
    private const string MotorcycleScope =
        "Office|anpr-spatial-track:recorded-motorcycle";

    private static readonly RecordedFrame[] CzpFrames =
    {
        new(0, "ACZPZID", 5),
        new(3, "ACZPZID", 5),
        new(8, "GCZP2IS", 6),
        new(10, "SCZP2I", 5),
        new(12, "AICZPYIS", 5),
        new(18, "ECZPZIED", 5)
    };

    [Fact]
    public void RecordedFourToFiveMetreSequenceRetainsCzp275AcrossCrnnJitter()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime start = DateTime.UtcNow;

        for (int index = 0; index < CzpFrames.Length; index++)
        {
            RecordedFrame frame = CzpFrames[index];
            PlatePaddlePromotionDecision decision = Observe(
                gate,
                CzpScope,
                frame.Primary,
                "CZP275",
                start.AddSeconds(frame.OffsetSeconds),
                frame.ExactVotes);

            if (index == 0)
            {
                Assert.Equal(PlatePaddlePromotionStatus.Pending, decision.Status);
                Assert.False(decision.IsTerminal);
                continue;
            }

            Assert.Equal(PlatePaddlePromotionStatus.Promoted, decision.Status);
            Assert.False(decision.IsTerminal);
            Assert.Equal("CZP275", decision.PlateText);
            Assert.DoesNotContain(
                "conflict",
                decision.Reason.ToLowerInvariant());
        }
    }

    [Fact]
    public void RecordedFourToFiveMetreSequenceCompletesExactTerminalConsensus()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime start = DateTime.UtcNow;

        foreach (RecordedFrame frame in CzpFrames)
        {
            _ = Observe(
                gate,
                CzpScope,
                frame.Primary,
                "CZP275",
                start.AddSeconds(frame.OffsetSeconds),
                frame.ExactVotes);
        }

        PlatePaddlePromotionDecision terminal = gate.CompleteConsensus(
            CzpScope,
            "CZP275",
            start.AddSeconds(19),
            6,
            8,
            "recorded-4-to-5-metre-replay");

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, terminal.Status);
        Assert.True(terminal.IsTerminal);
        Assert.Equal("CZP275", terminal.PlateText);
        Assert.Contains(
            "consensus-completed",
            terminal.Reason.ToLowerInvariant());
    }

    [Fact]
    public void RecordedCzpSequenceAndCompactMotorcycleTrackRemainIndependent()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime start = DateTime.UtcNow;

        _ = Observe(
            gate,
            CzpScope,
            "ACZPZID",
            "CZP275",
            start,
            5);
        _ = Observe(
            gate,
            CzpScope,
            "GCZP2IS",
            "CZP275",
            start.AddSeconds(1),
            6);

        _ = Observe(
            gate,
            MotorcycleScope,
            "NPS93",
            "NP993",
            start,
            5);
        _ = Observe(
            gate,
            MotorcycleScope,
            "NP993",
            "NP993",
            start.AddSeconds(1),
            6);

        PlatePaddlePromotionDecision czp = gate.CompleteConsensus(
            CzpScope,
            "CZP275",
            start.AddSeconds(2),
            6,
            8,
            "recorded-czp");
        PlatePaddlePromotionDecision motorcycle = gate.CompleteConsensus(
            MotorcycleScope,
            "NP993",
            start.AddSeconds(2),
            6,
            8,
            "recorded-compact-motorcycle");

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, czp.Status);
        Assert.Equal("CZP275", czp.PlateText);
        Assert.True(czp.IsTerminal);

        Assert.Equal(PlatePaddlePromotionStatus.Promoted, motorcycle.Status);
        Assert.Equal("NP993", motorcycle.PlateText);
        Assert.True(motorcycle.IsTerminal);
    }

    [Fact]
    public void ClearlyUnrelatedNextVehicleStillClearsRecordedCandidate()
    {
        var gate = new PlatePaddlePromotionGate();
        DateTime start = DateTime.UtcNow;

        _ = Observe(
            gate,
            CzpScope,
            "ACZPZID",
            "CZP275",
            start,
            5);
        _ = Observe(
            gate,
            CzpScope,
            "GCZP2IS",
            "CZP275",
            start.AddSeconds(1),
            6);

        PlatePaddlePromotionDecision nextVehicle = gate.GetDecision(
            CzpScope,
            "ABC123",
            start.AddSeconds(2),
            2,
            6,
            6,
            8);

        Assert.Equal(PlatePaddlePromotionStatus.None, nextVehicle.Status);
        Assert.True(nextVehicle.PrimaryIsPlausible);
        Assert.False(nextVehicle.IsTerminal);
    }

    private static PlatePaddlePromotionDecision Observe(
        PlatePaddlePromotionGate gate,
        string scope,
        string? primary,
        string shadow,
        DateTime now,
        int exactVotes) =>
        gate.Observe(
            scope,
            primary,
            Shadow(shadow, exactVotes),
            now,
            minimumVariantVotes: 4,
            minimumConfidence: 0.85,
            minimumFrameConfirmations: 2,
            observationWindowSeconds: 6,
            minimumPlateLength: 6,
            maximumPlateLength: 8);

    private static PlateShadowRead Shadow(
        string text,
        int exactVotes) =>
        new(
            PlateShadowReadStatus.Available,
            text,
            exactVotes >= 6 ? 1.00 : 0.99,
            650,
            "PP-OCRv6_rec_small",
            $"ensemble=exact:{exactVotes}/6",
            new PlateShadowEnsembleEvidence(exactVotes, 6, "exact"));

    private sealed record RecordedFrame(
        int OffsetSeconds,
        string Primary,
        int ExactVotes);
}
