using CampusGuard.Web.Services;

namespace CampusGuard.Tests;

public sealed class AnprRangeBenchmarkRulesTests
{
    [Fact]
    public void NormalizePlateRemovesSpacingAndPunctuation()
    {
        Assert.Equal("CZP275", AnprRangeBenchmarkRules.NormalizePlate(" czp-275 "));
    }

    [Fact]
    public void ValidateAcceptsCompactMotorcyclePlate()
    {
        var input = new AnprRangeSessionInput(
            "Office",
            AnprRangeBenchmarkRules.Motorcycle,
            "NP993",
            5,
            5,
            "Daylight",
            "Clear",
            "tester",
            string.Empty);

        AnprRangeBenchmarkRules.Validate(input);
    }

    [Fact]
    public void ValidateRejectsUnverifiedPlateText()
    {
        var input = new AnprRangeSessionInput(
            "Office",
            AnprRangeBenchmarkRules.Car,
            "1234",
            5,
            5,
            "Daylight",
            "Clear",
            "tester",
            string.Empty);

        Assert.Throws<InvalidOperationException>(() => AnprRangeBenchmarkRules.Validate(input));
    }

    [Fact]
    public void ExactTracksProduceOperationalMetrics()
    {
        DateTime start = DateTime.UtcNow;
        AnprDatasetSample[] samples =
        {
            Sample("track-1", "CZP275", 101, 32, 0.99, start),
            Sample("track-2", "CZP275", 105, 34, 1.00, start.AddSeconds(2)),
            Sample("track-3", "CZP275", 109, 36, 1.00, start.AddSeconds(4))
        };

        AnprRangeSessionMetrics metrics = AnprRangeBenchmarkRules.CalculateMetrics(
            samples,
            "CZP275",
            3,
            "Consensus accepted",
            start,
            start.AddSeconds(8));

        Assert.Equal(3, metrics.ExactReadPasses);
        Assert.Equal(0, metrics.WrongReadPasses);
        Assert.Equal(0, metrics.NoReadPasses);
        Assert.Equal(105, metrics.MedianCropWidth);
        Assert.Equal("Operational", metrics.ReadinessStatus);
    }

    [Fact]
    public void WrongTrackAndMissingPassesRemainFailClosed()
    {
        DateTime start = DateTime.UtcNow;
        AnprDatasetSample[] samples =
        {
            Sample("track-1", "CZP215", 100, 32, 0.90, start)
        };

        AnprRangeSessionMetrics metrics = AnprRangeBenchmarkRules.CalculateMetrics(
            samples,
            "CZP275",
            3,
            "Promotion expired",
            start,
            start.AddSeconds(6));

        Assert.Equal(0, metrics.ExactReadPasses);
        Assert.Equal(1, metrics.WrongReadPasses);
        Assert.Equal(2, metrics.NoReadPasses);
        Assert.Equal("Too Far", metrics.ReadinessStatus);
    }

    [Fact]
    public void HumanReviewedFalseCropsTriggerCalibrationRequired()
    {
        DateTime start = DateTime.UtcNow;
        AnprDatasetSample[] samples =
        {
            Sample("track-1", "CZP275", 105, 34, 1.00, start,
                AnprDatasetRules.ValidPlate),
            Sample("track-2", string.Empty, 130, 50, 0, start.AddSeconds(2),
                AnprDatasetRules.WrongDetectorCrop),
            Sample("track-3", "CZP275", 108, 35, 1.00, start.AddSeconds(4),
                AnprDatasetRules.ValidPlate)
        };

        AnprRangeSessionMetrics metrics = AnprRangeBenchmarkRules.CalculateMetrics(
            samples,
            "CZP275",
            3,
            "Consensus accepted",
            start,
            start.AddSeconds(7));

        Assert.Equal(3, metrics.ReviewedGroups);
        Assert.Equal(1, metrics.FalseCropGroups);
        Assert.Equal(1d / 3d, metrics.FalseCropRate!.Value, 6);
        Assert.Equal("Calibration Required", metrics.ReadinessStatus);
    }

    [Fact]
    public void FewerThanThreePassesRemainEvidencePending()
    {
        AnprRangeReadinessAssessment result = AnprRangeBenchmarkRules.Assess(
            2, 1, 1, 0, 0, "Consensus accepted");

        Assert.Equal("Evidence Pending", result.Status);
    }

    [Fact]
    public void SeventyPercentEvidenceIsBorderline()
    {
        AnprRangeReadinessAssessment result = AnprRangeBenchmarkRules.Assess(
            10, 0.80, 0.70, 0.10, 0.05, "Promotion hook active");

        Assert.Equal("Borderline", result.Status);
    }

    [Fact]
    public void DistanceSummaryCombinesCompletedSessions()
    {
        DateTime now = DateTime.UtcNow;
        AnprRangeBenchmarkSession[] sessions =
        {
            CompletedSession(now, 5, Metrics(3, 3, "Consensus accepted")),
            CompletedSession(now.AddMinutes(1), 5, Metrics(3, 3, "PP-OCR promoted"))
        };

        AnprDistanceBenchmark summary = AnprRangeBenchmarkRules.SummarizeDistance(5, sessions);

        Assert.Equal(2, summary.CompletedSessions);
        Assert.Equal(6, summary.ExpectedPasses);
        Assert.Equal(6, summary.ExactReadPasses);
        Assert.Equal("Operational", summary.Status);
    }

    [Fact]
    public void ExportFileNameValidationBlocksTraversal()
    {
        Assert.True(AnprRangeBenchmarkRules.IsSafeExportFileName(
            "campusguard-anpr-readiness-20260727-120000-000.json"));
        Assert.False(AnprRangeBenchmarkRules.IsSafeExportFileName(
            "../campusguard-anpr-readiness-stolen.json"));
        Assert.False(AnprRangeBenchmarkRules.IsSafeExportFileName("other.json"));
    }

    private static AnprDatasetSample Sample(
        string track,
        string shadow,
        int width,
        int height,
        double confidence,
        DateTime timestamp,
        string? classification = null)
    {
        AnprDatasetReviewEntry? review = classification == null
            ? null
            : new AnprDatasetReviewEntry(
                Guid.NewGuid(),
                track + ".jpg",
                classification == AnprDatasetRules.ValidPlate ? "CZP275" : string.Empty,
                classification,
                Array.Empty<string>(),
                string.Empty,
                "tester",
                timestamp);

        return new AnprDatasetSample
        {
            SampleId = track + ".jpg",
            TimestampUtc = timestamp,
            Camera = "Office",
            DetectorScore = 0.99f,
            CropWidth = width,
            CropHeight = height,
            MeanBrightness = 96,
            Sharpness = 6000,
            PrimaryDirect = string.Empty,
            PrimaryLines = string.Empty,
            PrimaryChosen = string.Empty,
            PrimaryReadConfidence = 0,
            ShadowModel = "PP-OCRv6_rec_small",
            ShadowText = shadow,
            ShadowConfidence = confidence,
            ShadowLatencyMs = 600,
            Status = "Available",
            CropFileName = track + ".jpg",
            CropExists = true,
            SourceTrackId = track,
            Review = review
        };
    }

    private static AnprRangeSessionMetrics Metrics(
        int expected,
        int exact,
        string terminal) => new(
        expected,
        expected,
        exact,
        0,
        expected - exact,
        1,
        (double)exact / expected,
        0,
        105,
        34,
        1,
        expected,
        0,
        0,
        terminal,
        "Operational",
        "test",
        10);

    private static AnprRangeBenchmarkSession CompletedSession(
        DateTime completed,
        double distance,
        AnprRangeSessionMetrics metrics) => new()
        {
            SessionId = Guid.NewGuid(),
            RevisionId = Guid.NewGuid(),
            RevisionUtc = completed,
            Status = AnprRangeBenchmarkRules.Completed,
            StartedUtc = completed.AddSeconds(-10),
            CompletedUtc = completed,
            Camera = "Office",
            PlateType = AnprRangeBenchmarkRules.Motorcycle,
            GroundTruth = "CZP275",
            DistanceMeters = distance,
            ExpectedPasses = metrics.ExpectedPasses,
            Lighting = "Daylight",
            Weather = "Clear",
            Operator = "tester",
            Notes = string.Empty,
            Metrics = metrics
        };
}
