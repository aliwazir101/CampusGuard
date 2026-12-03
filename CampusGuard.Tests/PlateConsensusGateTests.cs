using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class PlateConsensusGateTests
{
    private static PlateConsensusDecision Observe(
        PlateConsensusGate gate, string text, DateTime at,
        int samples = 5, int support = 3, double ratio = 0.60,
        int distance = 1, double cooldown = 45) =>
        gate.Observe("Office", text, 0.95, 0.90f, at,
            samples, support, ratio, 8, distance, cooldown);

    [Fact]
    public void RequiresMultipleFramesBeforeAcceptance()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;

        Assert.Equal(PlateConsensusStatus.Waiting, Observe(gate, "BOE469", now).Status);
        Assert.Equal(PlateConsensusStatus.Waiting, Observe(gate, "BOE469", now.AddMilliseconds(200)).Status);
    }

    [Fact]
    public void AcceptsStableExactConsensus()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        PlateConsensusDecision result = default!;

        foreach (var text in new[] { "BOE469", "BOE469", "BOE469", "BOE469", "BOE469" })
            result = Observe(gate, text, now = now.AddMilliseconds(200));

        Assert.Equal(PlateConsensusStatus.Accepted, result.Status);
        Assert.Equal("BOE469", result.PlateText);
    }

    [Fact]
    public void AcceptsMajorityDespiteOneCharacterOcrNoise()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        PlateConsensusDecision result = default!;

        foreach (var text in new[] { "BOE469", "BOE4G9", "BOE469", "BOEAGS", "BOE469" })
            result = Observe(gate, text, now = now.AddMilliseconds(250));

        Assert.Equal(PlateConsensusStatus.Accepted, result.Status);
        Assert.Equal("BOE469", result.PlateText);
    }

    [Fact]
    public void DoesNotAcceptFiveUnrelatedReads()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        PlateConsensusDecision result = default!;

        foreach (var text in new[] { "ABC123", "XYZ987", "JKL555", "MNO222", "PQR777" })
            result = Observe(gate, text, now = now.AddMilliseconds(200));

        Assert.Equal(PlateConsensusStatus.Unstable, result.Status);
    }

    [Fact]
    public void RequiresAnExactAnchorAndRejectsPureVariantCluster()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        PlateConsensusDecision result = default!;

        foreach (var text in new[] { "BOE469", "BOE4G9", "BOE46S", "BOE4G8", "BOE468" })
            result = Observe(gate, text, now = now.AddMilliseconds(200));

        Assert.NotEqual(PlateConsensusStatus.Accepted, result.Status);
    }

    [Fact]
    public void SuppressesSamePlateDuringStationaryVehicleCooldown()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        PlateConsensusDecision accepted = default!;
        foreach (var text in new[] { "BOE469", "BOE469", "BOE469", "BOE469", "BOE469" })
            accepted = Observe(gate, text, now = now.AddMilliseconds(200));

        var duplicate = Observe(gate, "BOE469", now.AddSeconds(2));
        Assert.Equal(PlateConsensusStatus.Accepted, accepted.Status);
        Assert.Equal(PlateConsensusStatus.SuppressedDuplicate, duplicate.Status);
    }

    [Fact]
    public void SuppressesCloseOcrVariantDuringCooldown()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        foreach (var text in new[] { "BOE469", "BOE469", "BOE469", "BOE469", "BOE469" })
            _ = Observe(gate, text, now = now.AddMilliseconds(200));

        var duplicate = Observe(gate, "BOE4G9", now.AddSeconds(3));
        Assert.Equal(PlateConsensusStatus.SuppressedDuplicate, duplicate.Status);
        Assert.Equal("BOE469", duplicate.PlateText);
    }

    [Fact]
    public void AllowsSamePlateAgainAfterCooldown()
    {
        var gate = new PlateConsensusGate();
        var now = DateTime.UtcNow;
        foreach (var text in new[] { "BOE469", "BOE469", "BOE469", "BOE469", "BOE469" })
            _ = Observe(gate, text, now = now.AddMilliseconds(200));

        var after = Observe(gate, "BOE469", now.AddSeconds(46));
        Assert.Equal(PlateConsensusStatus.Waiting, after.Status);
    }

    [Theory]
    [InlineData("BOE-469", "BOE469")]
    [InlineData(" boe 469 ", "BOE469")]
    public void NormalizesFormattingBeforeConsensus(string input, string expected)
    {
        Assert.Equal(expected, PlateConsensusGate.Normalize(input));
    }
}
