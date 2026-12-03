using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public sealed class AnprDatasetAdmissionGateTests
{
    [Fact]
    public void ExactCarPlateShadowIsAlwaysAdmitted()
    {
        var gate = new AnprDatasetAdmissionGate();
        AnprDatasetAdmissionDecision decision = gate.Evaluate(
            "Office|track:1", 0.50, 70, 35, 100, 100,
            "", "CZP275", 0.99, DateTime.UtcNow);

        Assert.True(decision.AdmitToDataset);
        Assert.False(decision.IsSampledHardNegative);
        Assert.Equal("plate-like-shadow-ocr", decision.Reason);
    }

    [Fact]
    public void CompactMotorcycleShadowIsAlwaysAdmitted()
    {
        var gate = new AnprDatasetAdmissionGate();
        AnprDatasetAdmissionDecision decision = gate.Evaluate(
            "Office|track:2", 0.50, 68, 35, 105, 4000,
            "", "NP993", 0.96, DateTime.UtcNow);

        Assert.True(decision.AdmitToDataset);
        Assert.False(decision.IsSampledHardNegative);
    }

    [Fact]
    public void PlausiblePrimaryReadIsAdmittedWhenShadowIsBlank()
    {
        var gate = new AnprDatasetAdmissionGate();
        AnprDatasetAdmissionDecision decision = gate.Evaluate(
            "Office|track:3", 0.60, 173, 50, 90, 1200,
            "CZP275", "", 0, DateTime.UtcNow);

        Assert.True(decision.AdmitToDataset);
        Assert.Equal("plate-like-primary-ocr", decision.Reason);
    }

    [Fact]
    public void FirstHighQualityBlankCropIsRetainedAsHardExample()
    {
        var gate = new AnprDatasetAdmissionGate();
        AnprDatasetAdmissionDecision decision = gate.Evaluate(
            "Office|track:4", 0.95, 180, 70, 90, 1500,
            "", "", 0, DateTime.UtcNow);

        Assert.True(decision.AdmitToDataset);
        Assert.True(decision.IsSampledHardNegative);
        Assert.Equal("sampled-high-quality-hard-example", decision.Reason);
    }

    [Fact]
    public void RepeatedHighQualityBlankCropIsSuppressedInsideWindow()
    {
        var gate = new AnprDatasetAdmissionGate();
        DateTime now = DateTime.UtcNow;
        _ = gate.Evaluate(
            "Office|track:5", 0.95, 180, 70, 90, 1500,
            "", "", 0, now);
        AnprDatasetAdmissionDecision repeated = gate.Evaluate(
            "Office|track:5", 0.95, 180, 70, 90, 1500,
            "", "", 0, now.AddSeconds(2));

        Assert.False(repeated.AdmitToDataset);
        Assert.Contains("sampling-window", repeated.Reason);
    }

    [Fact]
    public void HighQualityBlankCropIsRetainedAgainAfterWindow()
    {
        var gate = new AnprDatasetAdmissionGate();
        DateTime now = DateTime.UtcNow;
        _ = gate.Evaluate(
            "Office|track:6", 0.95, 180, 70, 90, 1500,
            "", "", 0, now);
        AnprDatasetAdmissionDecision later = gate.Evaluate(
            "Office|track:6", 0.95, 180, 70, 90, 1500,
            "", "", 0, now.AddSeconds(9));

        Assert.True(later.AdmitToDataset);
        Assert.True(later.IsSampledHardNegative);
    }

    [Fact]
    public void LowDetailNoiseIsExplorationSampledThenSuppressed()
    {
        var gate = new AnprDatasetAdmissionGate();
        DateTime now = DateTime.UtcNow;
        AnprDatasetAdmissionDecision first = gate.Evaluate(
            "Office|track:7", 0.45, 280, 120, 160, 180,
            "THE", "", 0, now);
        AnprDatasetAdmissionDecision repeated = gate.Evaluate(
            "Office|track:7", 0.45, 280, 120, 160, 180,
            "THE", "", 0, now.AddSeconds(5));

        Assert.True(first.AdmitToDataset);
        Assert.Equal("sampled-exploration-crop", first.Reason);
        Assert.False(repeated.AdmitToDataset);
        Assert.Contains("low-detail", repeated.Reason);
    }

    [Fact]
    public void SeparateSpatialTracksHaveIndependentSamplingBudgets()
    {
        var gate = new AnprDatasetAdmissionGate();
        DateTime now = DateTime.UtcNow;
        AnprDatasetAdmissionDecision first = gate.Evaluate(
            "Office|track:8", 0.40, 250, 100, 160, 200,
            "", "", 0, now);
        AnprDatasetAdmissionDecision second = gate.Evaluate(
            "Office|track:9", 0.40, 250, 100, 160, 200,
            "", "", 0, now.AddSeconds(1));

        Assert.True(first.AdmitToDataset);
        Assert.True(second.AdmitToDataset);
    }
}
