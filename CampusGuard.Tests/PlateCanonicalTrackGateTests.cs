using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlateCanonicalTrackGateTests
{
    private static PlateCanonicalTrackDecision Observe(
        PlateCanonicalTrackGate gate,
        string text,
        DateTime at,
        params int[] trustedIndices) =>
        gate.ObserveCandidate(
            "Office",
            text,
            at,
            trustedCharacterIndices: trustedIndices,
            authoritativeResolution: false);

    [Fact]
    public void AcceptsExactVisuallyResolvedPlateImmediately()
    {
        var gate = new PlateCanonicalTrackGate();
        var result = Observe(gate, "BQE469", DateTime.UtcNow, 1);

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, result.Status);
        Assert.Equal("BQE469", result.CanonicalPlate);
    }

    [Fact]
    public void DefersAmbiguousSUntilNumericAnchorArrives()
    {
        var gate = new PlateCanonicalTrackGate();
        var now = DateTime.UtcNow;

        var first = Observe(gate, "BQE4GS", now, 1);
        var second = Observe(gate, "BQE469", now.AddSeconds(3), 1);

        Assert.Equal(PlateCanonicalTrackStatus.Pending, first.Status);
        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, second.Status);
        Assert.Equal("BQE469", second.CanonicalPlate);
    }

    [Fact]
    public void CanonicalizesUniqueLetterDigitConfusions()
    {
        var gate = new PlateCanonicalTrackGate();
        var result = Observe(gate, "BQEAG9", DateTime.UtcNow, 1);

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, result.Status);
        Assert.Equal("BQE469", result.CanonicalPlate);
    }

    [Fact]
    public void SuppressesVariantsIndefinitelyWhilePlateRemainsVisible()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;
        var accepted = Observe(gate, "BQE469", start, 1);

        for (int seconds = 5; seconds <= 90; seconds += 5)
            _ = gate.ObservePresence("Office", start.AddSeconds(seconds), 12);

        var duplicate = Observe(gate, "BOE4GS", start.AddSeconds(91));

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, accepted.Status);
        Assert.Equal(PlateCanonicalTrackStatus.SuppressedActiveTrack, duplicate.Status);
        Assert.Equal("BQE469", duplicate.CanonicalPlate);
    }

    [Fact]
    public void AllowsSamePlateAfterSustainedLeaveAndReentry()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;
        var first = Observe(gate, "BQE469", start, 1);
        _ = gate.ObserveNoPlate("Office", start.AddSeconds(1), 12);
        var ended = gate.ObserveNoPlate("Office", start.AddSeconds(14), 12);
        var reentry = Observe(gate, "BQE469", start.AddSeconds(15), 1);

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, first.Status);
        Assert.True(ended.TrackEnded);
        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, reentry.Status);
    }

    [Fact]
    public void ShortDetectorMissDoesNotCloseTrack()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;
        _ = Observe(gate, "BQE469", start, 1);

        var absence = gate.ObserveNoPlate("Office", start.AddSeconds(5), 12);
        var duplicate = Observe(gate, "BQE4G9", start.AddSeconds(6), 1);

        Assert.False(absence.TrackEnded);
        Assert.Equal(PlateCanonicalTrackStatus.SuppressedActiveTrack, duplicate.Status);
        Assert.Equal("BQE469", duplicate.CanonicalPlate);
    }

    [Fact]
    public void DifferentPlateStartsFreshTrackWithoutWaitingForLeave()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;
        var first = Observe(gate, "ABC123", start);
        var second = Observe(gate, "XYZ987", start.AddSeconds(3));

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, first.Status);
        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, second.Status);
        Assert.Equal("XYZ987", second.CanonicalPlate);
    }

    [Fact]
    public void TrustedQOutvotesEarlierUnresolvedO()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;

        var unresolved = Observe(gate, "BOE469", start);
        var resolved = Observe(gate, "BQE469", start.AddSeconds(3), 1);

        Assert.Equal(PlateCanonicalTrackStatus.Pending, unresolved.Status);
        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, resolved.Status);
        Assert.Equal("BQE469", resolved.CanonicalPlate);
    }

    [Fact]
    public void ConfusionAwareComparisonSeparatesUnrelatedPlates()
    {
        Assert.True(PlateCanonicalTrackGate.AreEquivalent("BQE469", "BOE4GS"));
        Assert.True(PlateCanonicalTrackGate.AreEquivalent("BQE469", "BQEAG9"));
        Assert.False(PlateCanonicalTrackGate.AreEquivalent("BQE469", "ABC123"));
    }


    [Fact]
    public void StreamGapAloneDoesNotPretendVehicleLeft()
    {
        var gate = new PlateCanonicalTrackGate();
        var start = DateTime.UtcNow;
        _ = Observe(gate, "BQE469", start, 1);

        var afterGap = Observe(gate, "BOE469", start.AddSeconds(90));

        Assert.Equal(PlateCanonicalTrackStatus.SuppressedActiveTrack, afterGap.Status);
        Assert.Equal("BQE469", afterGap.CanonicalPlate);
    }

    [Fact]
    public void NonSixCharacterPlateRetainsConsensusText()
    {
        var gate = new PlateCanonicalTrackGate();
        var result = Observe(gate, "ABC1234", DateTime.UtcNow);

        Assert.Equal(PlateCanonicalTrackStatus.AcceptedNewTrack, result.Status);
        Assert.Equal("ABC1234", result.CanonicalPlate);
    }
}
