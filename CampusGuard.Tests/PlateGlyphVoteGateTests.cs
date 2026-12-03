using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlateGlyphVoteGateTests
{
    private static PlateGlyphVoteDecision Observe(
        PlateGlyphVoteGate gate,
        string raw,
        PlateGlyphInspection inspection,
        DateTime at) =>
        gate.Observe(
            "Office",
            raw,
            inspection,
            at,
            minimumSamples: 5,
            minimumQVotes: 4,
            minimumQVoteRatio: 0.75,
            minimumAverageQStrength: 0.50);

    private static PlateGlyphInspection Q(string raw, double score = 0.60) =>
        new(
            raw,
            new[]
            {
                PlateGlyphObservation.Available(
                    1,
                    new QTailAnalysis(
                        true,
                        score,
                        0.04,
                        0.22,
                        0.18,
                        "q-tail-confirmed"))
            },
            true,
            "test-q");

    private static PlateGlyphInspection O(string raw) =>
        new(
            raw,
            new[]
            {
                PlateGlyphObservation.Available(
                    1,
                    QTailAnalysis.NotQ("q-tail-threshold-not-met"))
            },
            true,
            "test-o");

    private static PlateGlyphInspection Unavailable(string raw) =>
        PlateGlyphInspection.Unavailable(raw, "test-unavailable", new[] { 1 });

    [Fact]
    public void PlateWithoutOOrQPassesImmediately()
    {
        var gate = new PlateGlyphVoteGate();
        PlateGlyphVoteDecision result = Observe(
            gate,
            "ABC123",
            PlateGlyphInspection.NoCandidates("ABC123", "none"),
            DateTime.UtcNow);

        Assert.Equal(PlateGlyphVoteStatus.Final, result.Status);
        Assert.Equal("ABC123", result.ResolvedPlate);
        Assert.Empty(result.TrustedCharacterIndices);
    }

    [Fact]
    public void WaitsForConfiguredSampleCount()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
        {
            PlateGlyphVoteDecision result = Observe(
                gate,
                "BOE469",
                Q("BOE469", 0.60),
                start.AddSeconds(i));

            Assert.Equal(PlateGlyphVoteStatus.Pending, result.Status);
            Assert.Equal(i + 1, result.SampleCount);
        }
    }

    [Fact]
    public void FourOfFiveStrongQVotesResolveToQ()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.55), start.AddSeconds(i));

        PlateGlyphVoteDecision result = Observe(
            gate,
            "BOE469",
            O("BOE469"),
            start.AddSeconds(5));

        Assert.Equal(PlateGlyphVoteStatus.Final, result.Status);
        Assert.Equal("BQE469", result.ResolvedPlate);
        Assert.Contains(1, result.TrustedCharacterIndices);
        Assert.Equal(4, Assert.Single(result.PositionVotes).QVotes);
    }

    [Fact]
    public void ThreeOfFiveQVotesPreserveO()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 3; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.70), start.AddSeconds(i));
        _ = Observe(gate, "BOE469", O("BOE469"), start.AddSeconds(3));
        PlateGlyphVoteDecision result = Observe(
            gate,
            "BOE469",
            O("BOE469"),
            start.AddSeconds(4));

        Assert.Equal("BOE469", result.ResolvedPlate);
        Assert.Empty(result.TrustedCharacterIndices);
    }

    [Fact]
    public void WeakPositiveScoresPreserveO()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.40), start.AddSeconds(i));

        PlateGlyphVoteDecision result = Observe(
            gate,
            "BOE469",
            O("BOE469"),
            start.AddSeconds(4));

        Assert.Equal("BOE469", result.ResolvedPlate);
        Assert.Empty(result.TrustedCharacterIndices);
        Assert.Equal(0.40, Assert.Single(result.PositionVotes).AverageQStrength, 2);
    }

    [Fact]
    public void GenuineOVotesRemainO()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;
        PlateGlyphVoteDecision result = default!;

        for (int i = 0; i < 5; i++)
            result = Observe(gate, "BOE469", O("BOE469"), start.AddSeconds(i));

        Assert.Equal(PlateGlyphVoteStatus.Final, result.Status);
        Assert.Equal("BOE469", result.ResolvedPlate);
        Assert.Equal(5, Assert.Single(result.PositionVotes).OVotes);
    }

    [Fact]
    public void UnavailableFramesCannotBecomeQVotes()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 3; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.70), start.AddSeconds(i));
        _ = Observe(gate, "BOE469", Unavailable("BOE469"), start.AddSeconds(3));
        PlateGlyphVoteDecision result = Observe(
            gate,
            "BOE469",
            Unavailable("BOE469"),
            start.AddSeconds(4));

        Assert.Equal("BOE469", result.ResolvedPlate);
        Assert.Equal(2, Assert.Single(result.PositionVotes).UnavailableVotes);
    }

    [Fact]
    public void RepeatedDirectOcrQStillRequiresMultipleFrames()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;
        PlateGlyphVoteDecision result = default!;

        for (int i = 0; i < 5; i++)
        {
            result = Observe(
                gate,
                "BQE469",
                PlateGlyphInspection.NoCandidates("BQE469", "raw-q"),
                start.AddSeconds(i));
        }

        Assert.Equal(PlateGlyphVoteStatus.Final, result.Status);
        Assert.Equal("BQE469", result.ResolvedPlate);
        Assert.Equal(5, Assert.Single(result.PositionVotes).DirectOcrQVotes);
    }

    [Fact]
    public void LockedQDecisionCannotBeDowngradedByLaterOFrames()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 5; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.60), start.AddSeconds(i));

        PlateGlyphVoteDecision later = Observe(
            gate,
            "BOE469",
            O("BOE469"),
            start.AddSeconds(10));

        Assert.Equal("BQE469", later.ResolvedPlate);
        Assert.False(later.IsNewDecision);
        Assert.Contains(1, later.TrustedCharacterIndices);
    }

    [Fact]
    public void DifferentPlateStartsFreshVoteSession()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.60), start.AddSeconds(i));

        PlateGlyphVoteDecision different = Observe(
            gate,
            "BOE468",
            O("BOE468"),
            start.AddSeconds(5));

        Assert.Equal(PlateGlyphVoteStatus.Pending, different.Status);
        Assert.Equal(1, different.SampleCount);
    }

    [Fact]
    public void SustainedAbsenceClearsPendingVoteSession()
    {
        var gate = new PlateGlyphVoteGate();
        DateTime start = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
            _ = Observe(gate, "BOE469", Q("BOE469", 0.60), start.AddSeconds(i));

        Assert.False(gate.ObserveNoPlate("Office", start.AddSeconds(5), 12));
        Assert.True(gate.ObserveNoPlate("Office", start.AddSeconds(18), 12));

        PlateGlyphVoteDecision reentry = Observe(
            gate,
            "BOE469",
            Q("BOE469", 0.60),
            start.AddSeconds(19));

        Assert.Equal(PlateGlyphVoteStatus.Pending, reentry.Status);
        Assert.Equal(1, reentry.SampleCount);
    }
}
