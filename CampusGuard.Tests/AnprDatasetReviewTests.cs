using CampusGuard.Web.Services;

namespace CampusGuard.Tests;

public sealed class AnprDatasetReviewTests
{
    [Fact]
    public void NormalizePlateRemovesFormattingAndAccents()
    {
        Assert.Equal("BQE469", AnprDatasetRules.NormalizePlate(" bqé-469 "));
    }

    [Fact]
    public void NormalizePlateDropsNonLatinCharacters()
    {
        Assert.Equal("KQ5440", AnprDatasetRules.NormalizePlate("KQ 5440 京"));
    }

    [Fact]
    public void SafeFileNameAcceptsDiagnosticJpeg()
    {
        Assert.True(AnprDatasetRules.IsSafeFileName("crop_Office_20260725_crnn-A_paddle-KQ5440.jpg"));
    }

    [Fact]
    public void SafeFileNameRejectsTraversal()
    {
        Assert.False(AnprDatasetRules.IsSafeFileName("../crop.jpg"));
        Assert.False(AnprDatasetRules.IsSafeFileName("folder\\crop.jpg"));
    }

    [Fact]
    public void ValidPlateReviewRequiresGroundTruth()
    {
        var input = new AnprDatasetReviewInput(
            "crop_test.jpg", "", AnprDatasetRules.ValidPlate,
            Array.Empty<string>(), "", "admin");

        Assert.Throws<InvalidOperationException>(() => AnprDatasetRules.ValidateReview(input));
    }

    [Fact]
    public void ValidPlateReviewRequiresLettersAndDigits()
    {
        var input = new AnprDatasetReviewInput(
            "crop_test.jpg", "ABC", AnprDatasetRules.ValidPlate,
            Array.Empty<string>(), "", "admin");

        Assert.Throws<InvalidOperationException>(() => AnprDatasetRules.ValidateReview(input));
    }

    [Fact]
    public void WrongCropReviewCanHaveBlankGroundTruth()
    {
        var input = new AnprDatasetReviewInput(
            "crop_test.jpg", "", AnprDatasetRules.WrongDetectorCrop,
            new[] { "DetectorMiss" }, "wall crop", "operator");

        AnprDatasetRules.ValidateReview(input);
    }

    [Fact]
    public void ReviewRejectsUnknownClassification()
    {
        var input = new AnprDatasetReviewInput(
            "crop_test.jpg", "KQ5440", "UnknownClass",
            Array.Empty<string>(), "", "admin");

        Assert.Throws<InvalidOperationException>(() => AnprDatasetRules.ValidateReview(input));
    }

    [Fact]
    public void ReviewRejectsUnknownErrorTag()
    {
        var input = new AnprDatasetReviewInput(
            "crop_test.jpg", "KQ5440", AnprDatasetRules.ValidPlate,
            new[] { "NotARealTag" }, "", "admin");

        Assert.Throws<InvalidOperationException>(() => AnprDatasetRules.ValidateReview(input));
    }

    [Fact]
    public void FalseDetectorClassificationsAreExplicit()
    {
        Assert.True(AnprDatasetRules.IsFalseDetectorClassification(AnprDatasetRules.WrongDetectorCrop));
        Assert.True(AnprDatasetRules.IsFalseDetectorClassification(AnprDatasetRules.NonPlate));
        Assert.False(AnprDatasetRules.IsFalseDetectorClassification(AnprDatasetRules.Blurred));
    }

    [Fact]
    public void LevenshteinCountsPlateConfusion()
    {
        Assert.Equal(1, AnprDatasetRules.Levenshtein("BQE469", "BOE469"));
    }

    [Fact]
    public void BenchmarkComputesPrimaryAndShadowAccuracy()
    {
        AnprDatasetSample[] samples =
        {
            Sample("one.jpg", "BOE469", "BQE469", "BQE469"),
            Sample("two.jpg", "ABC123", "ABC123", "ABC123")
        };

        AnprDatasetBenchmark result = AnprDatasetRules.Evaluate(samples);

        Assert.Equal(2, result.ValidPlateSamples);
        Assert.Equal(0.5, result.PrimaryExactAccuracy, 6);
        Assert.Equal(1.0, result.ShadowExactAccuracy, 6);
        Assert.Equal(1.0, result.ShadowCharacterAccuracy, 6);
    }

    [Fact]
    public void BenchmarkComputesBlankRates()
    {
        AnprDatasetSample[] samples =
        {
            Sample("one.jpg", "", "BQE469", "BQE469"),
            Sample("two.jpg", "ABC123", "", "ABC123")
        };

        AnprDatasetBenchmark result = AnprDatasetRules.Evaluate(samples);

        Assert.Equal(0.5, result.PrimaryBlankRate, 6);
        Assert.Equal(0.5, result.ShadowBlankRate, 6);
    }

    [Fact]
    public void BenchmarkCountsFalseDetectorReviews()
    {
        AnprDatasetSample valid = Sample("one.jpg", "BQE469", "BQE469", "BQE469");
        AnprDatasetSample wrong = Sample("two.jpg", "", "", "");
        wrong.Review = Review("two.jpg", "", AnprDatasetRules.WrongDetectorCrop);

        AnprDatasetBenchmark result = AnprDatasetRules.Evaluate(new[] { valid, wrong });

        Assert.Equal(2, result.ReviewedSamples);
        Assert.Equal(1, result.FalseDetectorSamples);
        Assert.Equal(0.5, result.FalseDetectorRate, 6);
    }

    [Fact]
    public void DatasetSplitIsDeterministic()
    {
        bool first = AnprDatasetRules.IsValidationSample("crop_example.jpg");
        bool second = AnprDatasetRules.IsValidationSample("crop_example.jpg");

        Assert.Equal(first, second);
    }

    [Fact]
    public void BenchmarkWithoutReviewedSamplesIsZeroSafe()
    {
        AnprDatasetSample sample = Sample("one.jpg", "BQE469", "BQE469", "BQE469");
        sample.Review = null;

        AnprDatasetBenchmark result = AnprDatasetRules.Evaluate(new[] { sample });

        Assert.Equal(0, result.ReviewedSamples);
        Assert.Equal(0, result.PrimaryExactAccuracy);
        Assert.Equal(0, result.ShadowCharacterAccuracy);
    }

    [Fact]
    public void NewReviewStartsWithoutClassification()
    {
        Assert.Equal(string.Empty, AnprDatasetRules.NewReviewClassification);
    }

    [Fact]
    public void NewReviewStartsWithoutGroundTruth()
    {
        Assert.Equal(string.Empty, AnprDatasetRules.NewReviewGroundTruth);
    }

    [Fact]
    public void ReviewDraftRejectsMissingClassification()
    {
        Assert.False(AnprDatasetRules.IsReviewDraftComplete("", "BQE469"));
    }

    [Fact]
    public void ReviewDraftRejectsValidPlateWithoutGroundTruth()
    {
        Assert.False(AnprDatasetRules.IsReviewDraftComplete(
            AnprDatasetRules.ValidPlate,
            ""));
    }

    [Fact]
    public void ReviewDraftRejectsAllLetterGroundTruth()
    {
        Assert.False(AnprDatasetRules.IsReviewDraftComplete(
            AnprDatasetRules.ValidPlate,
            "ABC"));
    }

    [Fact]
    public void ReviewDraftAcceptsNormalizedValidPlate()
    {
        Assert.True(AnprDatasetRules.IsReviewDraftComplete(
            AnprDatasetRules.ValidPlate,
            " bqé-469 "));
    }

    [Fact]
    public void ReviewDraftAcceptsWrongCropWithoutGroundTruth()
    {
        Assert.True(AnprDatasetRules.IsReviewDraftComplete(
            AnprDatasetRules.WrongDetectorCrop,
            ""));
    }

    [Fact]
    public void ReviewDraftRejectsUnknownClassification()
    {
        Assert.False(AnprDatasetRules.IsReviewDraftComplete(
            "MadeUpClassification",
            "BQE469"));
    }


    [Fact]
    public void GroupingCanBeDisabled()
    {
        AnprDatasetSample[] samples = { SampleAt("one.jpg", "ABC123", 0), SampleAt("two.jpg", "ABC123", 2) };
        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(samples, false).Count);
    }

    [Fact]
    public void SamePredictionWithinGapFormsOneGroup()
    {
        AnprDatasetSample[] samples = { SampleAt("one.jpg", "ABC123", 0), SampleAt("two.jpg", "ABC123", 8) };
        AnprDatasetReviewGroup group = Assert.Single(AnprDatasetRules.BuildReviewGroups(samples));
        Assert.Equal(2, group.SampleCount);
    }

    [Fact]
    public void SamePredictionBeyondGapFormsSeparateGroups()
    {
        AnprDatasetSample[] samples = { SampleAt("one.jpg", "ABC123", 0), SampleAt("two.jpg", "ABC123", 20) };
        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(samples).Count);
    }

    [Fact]
    public void DifferentPredictionsDoNotGroup()
    {
        AnprDatasetSample[] samples = { SampleAt("one.jpg", "ABC123", 0), SampleAt("two.jpg", "XYZ789", 2) };
        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(samples).Count);
    }

    [Fact]
    public void BlankPredictionsStayIndependent()
    {
        AnprDatasetSample[] samples = { SampleAt("one.jpg", "", 0), SampleAt("two.jpg", "", 2) };
        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(samples).Count);
    }

    [Fact]
    public void ExplicitTrackIdGroupsEvenWhenPredictionsDiffer()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0, "track-1");
        AnprDatasetSample two = SampleAt("two.jpg", "XYZ789", 2, "track-1");
        Assert.Single(AnprDatasetRules.BuildReviewGroups(new[] { one, two }));
    }

    [Fact]
    public void DifferentCamerasDoNotGroup()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0);
        AnprDatasetSample two = SampleAt("two.jpg", "ABC123", 2);
        two = CloneWith(two, camera: "Gate Two");
        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(new[] { one, two }).Count);
    }

    [Fact]
    public void RepresentativePrefersHigherQualityCrop()
    {
        AnprDatasetSample weak = SampleAt("weak.jpg", "ABC123", 0);
        AnprDatasetSample strong = CloneWith(SampleAt("strong.jpg", "ABC123", 1), detector: 0.99f, sharpness: 2500, shadowConfidence: 0.99);
        Assert.Equal("strong.jpg", AnprDatasetRules.SelectRepresentative(new[] { weak, strong }).SampleId);
    }

    [Fact]
    public void GroupReportsPendingAndReviewedCounts()
    {
        AnprDatasetSample reviewed = SampleAt("reviewed.jpg", "ABC123", 0);
        AnprDatasetSample pending = SampleAt("pending.jpg", "ABC123", 1);
        pending.Review = null;
        AnprDatasetReviewGroup group = Assert.Single(AnprDatasetRules.BuildReviewGroups(new[] { reviewed, pending }));
        Assert.Equal(1, group.ReviewedCount);
        Assert.Equal(1, group.PendingCount);
        Assert.False(group.IsFullyReviewed);
    }

    [Fact]
    public void RollingGapCannotCreateUnboundedFallbackChain()
    {
        AnprDatasetSample[] samples =
        {
            SampleAt("one.jpg", "ABC123", 0),
            SampleAt("two.jpg", "ABC123", 10),
            SampleAt("three.jpg", "ABC123", 20),
            SampleAt("four.jpg", "ABC123", 30)
        };

        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(samples).Count);
    }

    [Fact]
    public void GroupSizeIsCappedAtTwentyFive()
    {
        AnprDatasetSample[] samples = Enumerable.Range(0, 26)
            .Select(index => SampleAt($"{index}.jpg", "ABC123", index))
            .ToArray();

        IReadOnlyList<AnprDatasetReviewGroup> groups = AnprDatasetRules.BuildReviewGroups(samples);

        Assert.Equal(2, groups.Count);
        Assert.Equal(25, groups.Max(group => group.SampleCount));
    }

    [Fact]
    public void FallbackGroupingRejectsLargeDimensionDrift()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0);
        AnprDatasetSample two = CloneWith(SampleAt("two.jpg", "ABC123", 2), width: 300, height: 100);

        Assert.Equal(2, AnprDatasetRules.BuildReviewGroups(new[] { one, two }).Count);
    }

    [Fact]
    public void FallbackGroupingAcceptsSimilarDimensions()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0);
        AnprDatasetSample two = CloneWith(SampleAt("two.jpg", "ABC123", 2), width: 174, height: 43);

        Assert.Single(AnprDatasetRules.BuildReviewGroups(new[] { one, two }));
    }

    [Fact]
    public void ExplicitTrackDoesNotRequireMatchingDimensions()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0, "track-1");
        AnprDatasetSample two = CloneWith(
            SampleAt("two.jpg", "XYZ789", 2, "track-1"),
            width: 300,
            height: 100);

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { one, two }));

        Assert.True(group.IsExplicitTrack);
    }

    [Fact]
    public void PartiallyReviewedGroupIsReportedTruthfully()
    {
        AnprDatasetSample reviewed = SampleAt("reviewed.jpg", "ABC123", 0);
        AnprDatasetSample pending = SampleAt("pending.jpg", "ABC123", 1);
        pending.Review = null;

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { reviewed, pending }));

        Assert.True(group.IsPartiallyReviewed);
        Assert.False(group.IsFullyReviewed);
    }

    [Fact]
    public void ConflictingSavedLabelsBlockBulkApply()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0);
        AnprDatasetSample two = SampleAt("two.jpg", "ABC123", 1);
        two.Review = Review("two.jpg", "ABC124", AnprDatasetRules.ValidPlate);
        AnprDatasetSample pending = SampleAt("pending.jpg", "ABC123", 2);
        pending.Review = null;

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { one, two, pending }));

        Assert.True(group.HasConflictingReviews);
        Assert.False(group.CanBulkApply);
    }

    [Fact]
    public void MatchingExistingLabelAllowsBulkDraft()
    {
        AnprDatasetSample reviewed = SampleAt("reviewed.jpg", "ABC123", 0);
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 1);
        one.Review = null;
        AnprDatasetSample two = SampleAt("two.jpg", "ABC123", 2);
        two.Review = null;

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { reviewed, one, two }));

        Assert.True(AnprDatasetRules.IsBulkDraftCompatible(
            group,
            AnprDatasetRules.ValidPlate,
            "ABC123"));
    }

    [Fact]
    public void DifferentDraftCannotOverwriteGroupConsensus()
    {
        AnprDatasetSample reviewed = SampleAt("reviewed.jpg", "ABC123", 0);
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 1);
        one.Review = null;
        AnprDatasetSample two = SampleAt("two.jpg", "ABC123", 2);
        two.Review = null;

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { reviewed, one, two }));

        Assert.False(AnprDatasetRules.IsBulkDraftCompatible(
            group,
            AnprDatasetRules.ValidPlate,
            "ABC124"));
    }

    [Fact]
    public void AllPendingSafeGroupAllowsOptInBulkDraft()
    {
        AnprDatasetSample one = SampleAt("one.jpg", "ABC123", 0);
        one.Review = null;
        AnprDatasetSample two = SampleAt("two.jpg", "ABC123", 1);
        two.Review = null;

        AnprDatasetReviewGroup group = Assert.Single(
            AnprDatasetRules.BuildReviewGroups(new[] { one, two }));

        Assert.True(AnprDatasetRules.IsBulkDraftCompatible(
            group,
            AnprDatasetRules.ValidPlate,
            "ABC123"));
    }

    [Fact]
    public void PreferredGroupingPredictionUsesShadowBeforePrimary()
    {
        AnprDatasetSample sample = SampleAt("one.jpg", "WRONG1", 0);
        sample = CloneWith(sample, shadow: "RIGHT2");
        Assert.Equal("RIGHT2", AnprDatasetRules.PreferredGroupingPrediction(sample));
    }

    [Fact]
    public void BenchmarkReportsCharacterConfusion()
    {
        AnprDatasetSample sample = Sample("one.jpg", "BOE469", "BOE469", "BQE469");
        AnprDatasetBenchmark benchmark = AnprDatasetRules.Evaluate(new[] { sample });

        AnprDatasetConfusion confusion = Assert.Single(benchmark.ShadowConfusions);
        Assert.Equal("Q", confusion.Expected);
        Assert.Equal("O", confusion.Observed);
        Assert.Equal(1, confusion.Count);
    }

    [Fact]
    public void BenchmarkReportsLengthMismatchWithoutInventingAlignment()
    {
        AnprDatasetSample sample = Sample("one.jpg", "BOE46", "BOE46", "BQE469");
        AnprDatasetBenchmark benchmark = AnprDatasetRules.Evaluate(new[] { sample });

        Assert.Contains(benchmark.ShadowConfusions, value =>
            value.Expected == "LEN6" && value.Observed == "LEN5");
    }

    [Fact]
    public void BenchmarkReportsBlankPrediction()
    {
        AnprDatasetSample sample = Sample("one.jpg", "", "", "BQE469");
        AnprDatasetBenchmark benchmark = AnprDatasetRules.Evaluate(new[] { sample });

        Assert.Contains(benchmark.ShadowConfusions, value =>
            value.Expected == "PLATE" && value.Observed == "BLANK");
    }

    [Fact]
    public void BenchmarkCountsUniqueVerifiedPlateIdentities()
    {
        AnprDatasetSample[] samples =
        {
            Sample("one.jpg", "ABC123", "ABC123", "ABC123"),
            Sample("two.jpg", "ABC123", "ABC123", "ABC123"),
            Sample("three.jpg", "XYZ789", "XYZ789", "XYZ789")
        };

        Assert.Equal(2, AnprDatasetRules.Evaluate(samples).UniquePlateCount);
    }

    [Fact]
    public void BenchmarkCountsReviewedCameraCoverage()
    {
        AnprDatasetSample one = Sample("one.jpg", "ABC123", "ABC123", "ABC123");
        AnprDatasetSample two = CloneWith(
            Sample("two.jpg", "XYZ789", "XYZ789", "XYZ789"),
            camera: "Gate Two");

        Assert.Equal(2, AnprDatasetRules.Evaluate(new[] { one, two }).ReviewedCameraCount);
    }

    [Fact]
    public void NarrowEvidenceRemainsBaselineOnly()
    {
        AnprDatasetSample[] samples = Enumerable.Range(0, 20)
            .Select(index => Sample($"{index}.jpg", "BQE469", "BQE469", "BQE469"))
            .ToArray();

        Assert.Equal("Baseline only", AnprDatasetRules.Evaluate(samples).Readiness.Status);
    }

    [Fact]
    public void PilotReadinessRequiresIdentityAndCameraCoverage()
    {
        string[] identities = BuildIdentitiesWithBothSplits(25);
        AnprDatasetSample[] samples = identities
            .SelectMany((truth, identityIndex) => Enumerable.Range(0, 4)
                .Select(copy => CloneWith(
                    Sample($"{identityIndex}-{copy}.jpg", truth, truth, truth),
                    camera: identityIndex % 2 == 0 ? "Gate One" : "Gate Two")))
            .ToArray();

        Assert.Equal("Pilot only", AnprDatasetRules.Evaluate(samples).Readiness.Status);
    }

    [Fact]
    public void FineTuningCandidateRequiresBroadEvidence()
    {
        string[] identities = BuildIdentitiesWithBothSplits(100);
        AnprDatasetSample[] samples = identities
            .SelectMany((truth, identityIndex) => Enumerable.Range(0, 5)
                .Select(copy => CloneWith(
                    Sample($"{identityIndex}-{copy}.jpg", truth, truth, truth),
                    camera: $"Gate {(identityIndex % 3) + 1}")))
            .ToArray();

        Assert.Equal("Fine-tuning candidate", AnprDatasetRules.Evaluate(samples).Readiness.Status);
    }

    [Fact]
    public void SplitIdentityUsesVerifiedGroundTruthNotFilename()
    {
        AnprDatasetSample one = Sample("random-one.jpg", "BOE469", "BOE469", "BQE469");
        AnprDatasetSample two = Sample("unrelated-name.jpg", "BQE469", "BQE469", "BQE469");

        Assert.Equal(
            AnprDatasetRules.SplitIdentityKey(one),
            AnprDatasetRules.SplitIdentityKey(two));
    }

    [Fact]
    public void ValidationIdentityIsDeterministic()
    {
        bool first = AnprDatasetRules.IsValidationIdentity("BQE-469");
        bool second = AnprDatasetRules.IsValidationIdentity("bqe469");

        Assert.Equal(first, second);
    }

    [Fact]
    public void SameVerifiedPlateCannotLeakAcrossSplits()
    {
        AnprDatasetSample one = Sample("one.jpg", "BQE469", "BQE469", "BQE469");
        AnprDatasetSample two = Sample("two.jpg", "BQE469", "BQE469", "BQE-469");

        Assert.Equal(
            AnprDatasetRules.IsValidationIdentity(one.Review!.GroundTruth),
            AnprDatasetRules.IsValidationIdentity(two.Review!.GroundTruth));
    }

    [Fact]
    public void BenchmarkReportsShadowExactLiftOnSameLabels()
    {
        AnprDatasetSample[] samples =
        {
            Sample("one.jpg", "BOE469", "BQE469", "BQE469"),
            Sample("two.jpg", "ABC123", "ABC123", "ABC123")
        };

        Assert.Equal(0.5, AnprDatasetRules.Evaluate(samples).ShadowExactLift, 6);
    }

    private static string[] BuildIdentitiesWithBothSplits(int count)
    {
        var validation = new List<string>();
        var training = new List<string>();
        int index = 0;
        while (validation.Count + training.Count < count || validation.Count == 0 || training.Count == 0)
        {
            string value = $"PK{index:0000}";
            if (AnprDatasetRules.IsValidationIdentity(value)) validation.Add(value); else training.Add(value);
            index++;
        }

        return validation.Take(1)
            .Concat(training.Take(1))
            .Concat(validation.Skip(1))
            .Concat(training.Skip(1))
            .Take(count)
            .ToArray();
    }

    private static AnprDatasetSample SampleAt(string id, string prediction, int seconds, string? trackId = null)
    {
        AnprDatasetSample sample = Sample(id, prediction, prediction, prediction.Length == 0 ? "ABC123" : prediction);
        return CloneWith(sample, timestamp: DateTime.UnixEpoch.AddSeconds(seconds), trackId: trackId);
    }

    private static AnprDatasetSample CloneWith(
        AnprDatasetSample sample,
        DateTime? timestamp = null,
        string? camera = null,
        float? detector = null,
        double? sharpness = null,
        double? shadowConfidence = null,
        string? shadow = null,
        string? trackId = null,
        int? width = null,
        int? height = null,
        double? brightness = null) => new()
    {
        SampleId = sample.SampleId,
        TimestampUtc = timestamp ?? sample.TimestampUtc,
        Camera = camera ?? sample.Camera,
        DetectorScore = detector ?? sample.DetectorScore,
        CropWidth = width ?? sample.CropWidth,
        CropHeight = height ?? sample.CropHeight,
        MeanBrightness = brightness ?? sample.MeanBrightness,
        Sharpness = sharpness ?? sample.Sharpness,
        PrimaryDirect = sample.PrimaryDirect,
        PrimaryLines = sample.PrimaryLines,
        PrimaryChosen = sample.PrimaryChosen,
        PrimaryReadConfidence = sample.PrimaryReadConfidence,
        ShadowModel = sample.ShadowModel,
        ShadowText = shadow ?? sample.ShadowText,
        ShadowConfidence = shadowConfidence ?? sample.ShadowConfidence,
        ShadowLatencyMs = sample.ShadowLatencyMs,
        Status = sample.Status,
        Detail = sample.Detail,
        CropFileName = sample.CropFileName,
        CropExists = sample.CropExists,
        SourceTrackId = trackId ?? sample.SourceTrackId,
        Review = sample.Review
    };

    private static AnprDatasetSample Sample(
        string id,
        string primary,
        string shadow,
        string truth)
    {
        return new AnprDatasetSample
        {
            SampleId = id,
            TimestampUtc = DateTime.UtcNow,
            Camera = "Office",
            DetectorScore = 0.8f,
            CropWidth = 160,
            CropHeight = 40,
            MeanBrightness = 70,
            Sharpness = 400,
            PrimaryDirect = primary,
            PrimaryLines = primary,
            PrimaryChosen = primary,
            PrimaryReadConfidence = string.IsNullOrEmpty(primary) ? 0 : 0.8,
            ShadowModel = "PP-OCRv6_rec_small",
            ShadowText = shadow,
            ShadowConfidence = string.IsNullOrEmpty(shadow) ? 0 : 0.9,
            ShadowLatencyMs = 75,
            Status = "Available",
            Detail = "exact:3/6",
            CropFileName = id,
            CropExists = true,
            Review = Review(id, truth, AnprDatasetRules.ValidPlate)
        };
    }

    private static AnprDatasetReviewEntry Review(
        string sampleId,
        string truth,
        string classification) =>
        new(
            Guid.NewGuid(),
            sampleId,
            truth,
            classification,
            Array.Empty<string>(),
            string.Empty,
            "tester",
            DateTime.UtcNow);
}
