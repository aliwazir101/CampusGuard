using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampusGuard.Web.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public sealed record AnprDatasetReviewInput(
    string SampleId,
    string GroundTruth,
    string Classification,
    IReadOnlyList<string> ErrorTags,
    string Notes,
    string Reviewer);

public sealed record AnprDatasetReviewEntry(
    Guid RevisionId,
    string SampleId,
    string GroundTruth,
    string Classification,
    IReadOnlyList<string> ErrorTags,
    string Notes,
    string Reviewer,
    DateTime ReviewedUtc);

public sealed class AnprDatasetSample
{
    public required string SampleId { get; init; }
    public required DateTime TimestampUtc { get; init; }
    public required string Camera { get; init; }
    public required float DetectorScore { get; init; }
    public required int CropWidth { get; init; }
    public required int CropHeight { get; init; }
    public required double MeanBrightness { get; init; }
    public required double Sharpness { get; init; }
    public required string PrimaryDirect { get; init; }
    public required string PrimaryLines { get; init; }
    public required string PrimaryChosen { get; init; }
    public required double PrimaryReadConfidence { get; init; }
    public required string ShadowModel { get; init; }
    public required string ShadowText { get; init; }
    public required double ShadowConfidence { get; init; }
    public required double ShadowLatencyMs { get; init; }
    public required string Status { get; init; }
    public string? Detail { get; init; }
    public required string CropFileName { get; init; }
    public required bool CropExists { get; init; }
    public string? SourceTrackId { get; init; }
    public AnprDatasetReviewEntry? Review { get; set; }

    public bool IsReviewed => Review != null;
    public string AspectRatio => CropHeight <= 0 ? "—" : ((double)CropWidth / CropHeight).ToString("F2");
}


public sealed record AnprDatasetReviewGroup(
    string GroupId,
    IReadOnlyList<AnprDatasetSample> Samples,
    AnprDatasetSample Representative,
    string GroupingBasis)
{
    public int SampleCount => Samples.Count;
    public int ReviewedCount => Samples.Count(sample => sample.IsReviewed);
    public int PendingCount => SampleCount - ReviewedCount;
    public bool IsFullyReviewed => PendingCount == 0;
    public bool IsPartiallyReviewed => ReviewedCount > 0 && PendingCount > 0;
    public bool IsExplicitTrack => string.Equals(GroupingBasis, "ExplicitTrack", StringComparison.Ordinal);
    public bool IsFallbackWindow => string.Equals(GroupingBasis, "OcrWindow", StringComparison.Ordinal);
    public double SpanSeconds => SampleCount <= 1
        ? 0
        : Math.Max(0, (Samples.Max(sample => sample.TimestampUtc) - Samples.Min(sample => sample.TimestampUtc)).TotalSeconds);

    public IReadOnlyList<string> ReviewSignatures => Samples
        .Where(sample => sample.Review != null)
        .Select(sample => AnprDatasetRules.ReviewSignature(sample.Review!))
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    public bool HasConflictingReviews => ReviewSignatures.Count > 1;
    public bool CanBulkApply => PendingCount > 1 && !HasConflictingReviews;
}

public sealed record AnprDatasetSummary(
    int TotalSamples,
    int ReviewedSamples,
    int ValidPlateSamples,
    int WrongCropSamples,
    int PendingSamples,
    int ExistingCropFiles,
    int MissingCropFiles,
    int DistinctCameras);

public sealed record AnprDatasetConfusion(
    string Expected,
    string Observed,
    int Count);

public sealed record AnprDatasetQualitySlice(
    string Name,
    int Samples,
    double PrimaryExactAccuracy,
    double ShadowExactAccuracy);

public sealed record AnprDatasetReadiness(
    string Status,
    string Message,
    int UniquePlateCount,
    int ReviewedCameraCount,
    int MinimumRecommendedSamples,
    bool HasTrainingSamples,
    bool HasValidationSamples);

public sealed record AnprDatasetBenchmark(
    int ReviewedSamples,
    int ValidPlateSamples,
    int FalseDetectorSamples,
    double FalseDetectorRate,
    int UniquePlateCount,
    int ReviewedCameraCount,
    int PrimaryExactMatches,
    double PrimaryExactAccuracy,
    double PrimaryCharacterAccuracy,
    double PrimaryBlankRate,
    int ShadowExactMatches,
    double ShadowExactAccuracy,
    double ShadowCharacterAccuracy,
    double ShadowBlankRate,
    double ShadowExactLift,
    IReadOnlyList<AnprDatasetConfusion> PrimaryConfusions,
    IReadOnlyList<AnprDatasetConfusion> ShadowConfusions,
    IReadOnlyList<AnprDatasetQualitySlice> QualitySlices,
    AnprDatasetReadiness Readiness,
    DateTime GeneratedUtc);

public sealed record AnprDatasetExportResult(
    string FileName,
    int ExportedSamples,
    int TrainingSamples,
    int ValidationSamples,
    int UniquePlates,
    string ReadinessStatus,
    AnprDatasetBenchmark Benchmark);

public static class AnprDatasetRules
{
    public const string ValidPlate = "ValidPlate";
    public const string WrongDetectorCrop = "WrongDetectorCrop";
    public const string Blurred = "Blurred";
    public const string TooSmall = "TooSmall";
    public const string GlareOrNight = "GlareOrNight";
    public const string Occluded = "Occluded";
    public const string NonPlate = "NonPlate";
    public const string Unreadable = "Unreadable";

    public static readonly IReadOnlyList<string> Classifications = new[]
    {
        ValidPlate,
        WrongDetectorCrop,
        Blurred,
        TooSmall,
        GlareOrNight,
        Occluded,
        NonPlate,
        Unreadable
    };

    public static readonly IReadOnlyList<string> ErrorTags = new[]
    {
        "Q/O", "O/0", "B/8", "G/6", "S/5", "I/1", "A/4",
        "Spacing", "MultiLine", "LowContrast", "MotionBlur", "Glare",
        "DetectorMiss", "PartialPlate", "Other"
    };


    public const int DefaultMaximumGapSeconds = 12;
    public const int DefaultMaximumGroupSpanSeconds = 24;
    public const int DefaultMaximumGroupSize = 25;
    public const double DefaultMaximumDimensionDrift = 0.30;

    public static string NormalizePlate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (char ch in value.Normalize(NormalizationForm.FormKD))
        {
            if (char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark)
                continue;

            char upper = char.ToUpperInvariant(ch);
            if (upper is >= 'A' and <= 'Z' or >= '0' and <= '9')
                builder.Append(upper);
        }

        return builder.ToString();
    }

    public static string NewReviewClassification => string.Empty;
    public static string NewReviewGroundTruth => string.Empty;

    public static bool HasLetterAndDigit(string value) =>
        value.Any(char.IsAsciiLetter) && value.Any(char.IsAsciiDigit);

    public static bool IsReviewDraftComplete(string? classification, string? groundTruth)
    {
        if (string.IsNullOrWhiteSpace(classification) ||
            !Classifications.Contains(classification, StringComparer.Ordinal))
        {
            return false;
        }

        if (classification != ValidPlate)
            return true;

        string truth = NormalizePlate(groundTruth);
        return truth.Length is >= 2 and <= 12 && HasLetterAndDigit(truth);
    }

    public static string PreferredGroupingPrediction(AnprDatasetSample sample)
    {
        string shadow = NormalizePlate(sample.ShadowText);
        if (shadow.Length is >= 4 and <= 10 && HasLetterAndDigit(shadow))
            return shadow;

        string primary = NormalizePlate(sample.PrimaryChosen);
        if (primary.Length is >= 4 and <= 10 && HasLetterAndDigit(primary))
            return primary;

        return string.Empty;
    }

    public static IReadOnlyList<AnprDatasetReviewGroup> BuildReviewGroups(
        IEnumerable<AnprDatasetSample> source,
        bool groupDuplicates = true,
        int maximumGapSeconds = DefaultMaximumGapSeconds,
        int maximumGroupSpanSeconds = DefaultMaximumGroupSpanSeconds,
        int maximumGroupSize = DefaultMaximumGroupSize,
        double maximumDimensionDrift = DefaultMaximumDimensionDrift)
    {
        AnprDatasetSample[] ordered = source
            .OrderBy(sample => sample.TimestampUtc)
            .ThenBy(sample => sample.SampleId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!groupDuplicates)
        {
            return ordered
                .OrderByDescending(sample => sample.TimestampUtc)
                .Select(sample => new AnprDatasetReviewGroup(
                    "sample:" + sample.SampleId,
                    new[] { sample },
                    sample,
                    "Single"))
                .ToArray();
        }

        maximumGapSeconds = Math.Clamp(maximumGapSeconds, 2, 60);
        maximumGroupSpanSeconds = Math.Clamp(maximumGroupSpanSeconds, maximumGapSeconds, 120);
        maximumGroupSize = Math.Clamp(maximumGroupSize, 2, 100);
        maximumDimensionDrift = Math.Clamp(maximumDimensionDrift, 0.05, 1.00);

        var groups = new List<(List<AnprDatasetSample> Samples, string Basis)>();
        var active = new Dictionary<string, (List<AnprDatasetSample> Samples, string Basis)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (AnprDatasetSample sample in ordered)
        {
            string explicitTrack = (sample.SourceTrackId ?? string.Empty).Trim();
            string prediction = PreferredGroupingPrediction(sample);
            string key;
            string basis;

            if (explicitTrack.Length > 0)
            {
                key = $"{sample.Camera}|track:{explicitTrack}";
                basis = "ExplicitTrack";
            }
            else if (prediction.Length > 0)
            {
                key = $"{sample.Camera}|prediction:{prediction}";
                basis = "OcrWindow";
            }
            else
            {
                groups.Add((new List<AnprDatasetSample> { sample }, "Single"));
                continue;
            }

            bool createNew = !active.TryGetValue(
                key,
                out (List<AnprDatasetSample> Samples, string Basis) state);

            if (!createNew)
            {
                List<AnprDatasetSample> group = state.Samples;
                AnprDatasetSample anchor = group[0];
                AnprDatasetSample previous = group[^1];

                createNew =
                    (sample.TimestampUtc - previous.TimestampUtc).TotalSeconds > maximumGapSeconds ||
                    (sample.TimestampUtc - anchor.TimestampUtc).TotalSeconds > maximumGroupSpanSeconds ||
                    group.Count >= maximumGroupSize ||
                    (basis == "OcrWindow" &&
                     !HasSimilarCropDimensions(anchor, sample, maximumDimensionDrift));
            }

            if (createNew)
            {
                var next = (new List<AnprDatasetSample>(), basis);
                groups.Add(next);
                active[key] = next;
                state = next;
            }

            state.Samples.Add(sample);
        }

        return groups
            .Select(group => new AnprDatasetReviewGroup(
                BuildGroupId(group.Samples),
                group.Samples.OrderByDescending(sample => sample.TimestampUtc).ToArray(),
                SelectRepresentative(group.Samples),
                group.Basis))
            .OrderByDescending(group => group.Representative.TimestampUtc)
            .ToArray();
    }

    public static bool HasSimilarCropDimensions(
        AnprDatasetSample anchor,
        AnprDatasetSample candidate,
        double maximumDrift = DefaultMaximumDimensionDrift)
    {
        maximumDrift = Math.Clamp(maximumDrift, 0.05, 1.00);
        if (anchor.CropWidth <= 0 || anchor.CropHeight <= 0 ||
            candidate.CropWidth <= 0 || candidate.CropHeight <= 0)
        {
            return false;
        }

        static double RelativeDifference(double left, double right) =>
            Math.Abs(left - right) / Math.Max(left, right);

        double anchorAspect = (double)anchor.CropWidth / anchor.CropHeight;
        double candidateAspect = (double)candidate.CropWidth / candidate.CropHeight;

        return RelativeDifference(anchor.CropWidth, candidate.CropWidth) <= maximumDrift &&
               RelativeDifference(anchor.CropHeight, candidate.CropHeight) <= maximumDrift &&
               RelativeDifference(anchorAspect, candidateAspect) <= maximumDrift;
    }

    public static string ReviewSignature(AnprDatasetReviewEntry review) =>
        $"{review.Classification}|{NormalizePlate(review.GroundTruth)}";

    public static bool IsBulkDraftCompatible(
        AnprDatasetReviewGroup group,
        string? classification,
        string? groundTruth)
    {
        if (!group.CanBulkApply ||
            string.IsNullOrWhiteSpace(classification) ||
            !Classifications.Contains(classification, StringComparer.Ordinal))
        {
            return false;
        }

        string draftSignature = $"{classification}|{NormalizePlate(groundTruth)}";
        return group.ReviewSignatures.Count == 0 ||
               group.ReviewSignatures.All(signature =>
                   string.Equals(signature, draftSignature, StringComparison.Ordinal));
    }

    public static AnprDatasetSample SelectRepresentative(IEnumerable<AnprDatasetSample> source) =>
        source.OrderByDescending(RepresentativeScore)
            .ThenByDescending(sample => sample.TimestampUtc)
            .First();

    private static double RepresentativeScore(AnprDatasetSample sample) =>
        (sample.CropExists ? 1000 : 0) +
        sample.DetectorScore * 200 +
        sample.ShadowConfidence * 140 +
        sample.PrimaryReadConfidence * 60 +
        Math.Min(sample.Sharpness, 5000) / 50 +
        Math.Min(sample.CropWidth * sample.CropHeight, 50000) / 1000d;

    private static string BuildGroupId(IReadOnlyList<AnprDatasetSample> samples)
    {
        AnprDatasetSample first = samples[0];
        string track = (first.SourceTrackId ?? string.Empty).Trim();
        string anchor = track.Length > 0 ? "track-" + track : "ocr-" + PreferredGroupingPrediction(first);
        return $"{first.Camera}|{anchor}|{first.TimestampUtc:yyyyMMddHHmmssfff}|{first.SampleId}";
    }

    public static bool IsSafeFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 240)
            return false;

        return value.IndexOfAny(new[] { '/', '\\' }) < 0 &&
               !value.Contains("..", StringComparison.Ordinal) &&
               value.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase);
    }

    public static void ValidateReview(AnprDatasetReviewInput input)
    {
        if (!IsSafeFileName(input.SampleId))
            throw new InvalidOperationException("The ANPR sample identifier is invalid.");

        if (!Classifications.Contains(input.Classification, StringComparer.Ordinal))
            throw new InvalidOperationException("Select a valid review classification.");

        string truth = NormalizePlate(input.GroundTruth);
        if (input.Classification == ValidPlate &&
            (truth.Length is < 2 or > 12 || !HasLetterAndDigit(truth)))
        {
            throw new InvalidOperationException(
                "A valid plate needs a 2–12 character ground truth containing letters and digits.");
        }

        if ((input.Notes ?? string.Empty).Trim().Length > 500)
            throw new InvalidOperationException("Review notes cannot exceed 500 characters.");

        if (input.ErrorTags.Any(tag => !ErrorTags.Contains(tag, StringComparer.Ordinal)))
            throw new InvalidOperationException("One or more error tags are invalid.");
    }

    public static bool IsFalseDetectorClassification(string? classification) =>
        classification is WrongDetectorCrop or NonPlate;

    public static int Levenshtein(string left, string right)
    {
        left ??= string.Empty;
        right ??= string.Empty;

        int[] previous = Enumerable.Range(0, right.Length + 1).ToArray();
        int[] current = new int[right.Length + 1];

        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    public static AnprDatasetBenchmark Evaluate(IEnumerable<AnprDatasetSample> source)
    {
        AnprDatasetSample[] reviewed = source.Where(sample => sample.Review != null).ToArray();
        AnprDatasetSample[] valid = reviewed
            .Where(sample => sample.Review!.Classification == ValidPlate)
            .Where(sample => !string.IsNullOrWhiteSpace(sample.Review!.GroundTruth))
            .ToArray();

        static (int exact, double charAccuracy, double blankRate) Score(
            IEnumerable<AnprDatasetSample> samples,
            Func<AnprDatasetSample, string> prediction)
        {
            AnprDatasetSample[] values = samples.ToArray();
            if (values.Length == 0)
                return (0, 0, 0);

            int exact = 0;
            int editDistance = 0;
            int groundTruthCharacters = 0;
            int blank = 0;

            foreach (AnprDatasetSample sample in values)
            {
                string truth = NormalizePlate(sample.Review!.GroundTruth);
                string result = NormalizePlate(prediction(sample));
                if (result.Length == 0)
                    blank++;
                if (string.Equals(truth, result, StringComparison.Ordinal))
                    exact++;

                editDistance += Levenshtein(truth, result);
                groundTruthCharacters += truth.Length;
            }

            double accuracy = groundTruthCharacters == 0
                ? 0
                : Math.Clamp(1d - (double)editDistance / groundTruthCharacters, 0, 1);

            return (exact, accuracy, (double)blank / values.Length);
        }

        static IReadOnlyList<AnprDatasetConfusion> Confusions(
            IEnumerable<AnprDatasetSample> samples,
            Func<AnprDatasetSample, string> prediction)
        {
            var counts = new Dictionary<(string Expected, string Observed), int>();
            foreach (AnprDatasetSample sample in samples)
            {
                string truth = NormalizePlate(sample.Review!.GroundTruth);
                string result = NormalizePlate(prediction(sample));
                if (truth.Length == 0)
                    continue;

                if (result.Length == 0)
                {
                    var blankKey = (Expected: "PLATE", Observed: "BLANK");
                    counts[blankKey] = counts.GetValueOrDefault(blankKey) + 1;
                    continue;
                }

                if (truth.Length != result.Length)
                {
                    var lengthKey = (Expected: $"LEN{truth.Length}", Observed: $"LEN{result.Length}");
                    counts[lengthKey] = counts.GetValueOrDefault(lengthKey) + 1;
                    continue;
                }

                for (int index = 0; index < truth.Length; index++)
                {
                    if (truth[index] == result[index])
                        continue;

                    var key = (truth[index].ToString(), result[index].ToString());
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
            }

            return counts
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key.Expected, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Observed, StringComparer.Ordinal)
                .Take(12)
                .Select(pair => new AnprDatasetConfusion(
                    pair.Key.Expected,
                    pair.Key.Observed,
                    pair.Value))
                .ToArray();
        }

        static AnprDatasetQualitySlice Slice(
            string name,
            IEnumerable<AnprDatasetSample> samples)
        {
            AnprDatasetSample[] values = samples.ToArray();
            if (values.Length == 0)
                return new AnprDatasetQualitySlice(name, 0, 0, 0);

            int primaryExact = values.Count(sample =>
                string.Equals(
                    NormalizePlate(sample.Review!.GroundTruth),
                    NormalizePlate(sample.PrimaryChosen),
                    StringComparison.Ordinal));
            int shadowExact = values.Count(sample =>
                string.Equals(
                    NormalizePlate(sample.Review!.GroundTruth),
                    NormalizePlate(sample.ShadowText),
                    StringComparison.Ordinal));

            return new AnprDatasetQualitySlice(
                name,
                values.Length,
                (double)primaryExact / values.Length,
                (double)shadowExact / values.Length);
        }

        var primary = Score(valid, sample => sample.PrimaryChosen);
        var shadow = Score(valid, sample => sample.ShadowText);
        int falseDetector = reviewed.Count(sample =>
            IsFalseDetectorClassification(sample.Review!.Classification));
        int uniquePlateCount = valid
            .Select(sample => NormalizePlate(sample.Review!.GroundTruth))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        int reviewedCameraCount = valid
            .Select(sample => sample.Camera)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        bool hasValidation = valid.Any(sample =>
            IsValidationIdentity(sample.Review!.GroundTruth));
        bool hasTraining = valid.Any(sample =>
            !IsValidationIdentity(sample.Review!.GroundTruth));

        string readinessStatus;
        string readinessMessage;
        if (valid.Length >= 500 && uniquePlateCount >= 100 && reviewedCameraCount >= 3 && hasTraining && hasValidation)
        {
            readinessStatus = "Fine-tuning candidate";
            readinessMessage = "The reviewed set has broad enough identity and camera coverage for a controlled offline fine-tuning experiment. Production promotion still requires an untouched holdout and real-gate validation.";
        }
        else if (valid.Length >= 100 && uniquePlateCount >= 25 && reviewedCameraCount >= 2 && hasTraining && hasValidation)
        {
            readinessStatus = "Pilot only";
            readinessMessage = "The evidence is suitable for a limited offline pilot, but not for a production accuracy claim. Add more unique plates, cameras and untouched validation identities.";
        }
        else
        {
            readinessStatus = "Baseline only";
            readinessMessage = "The reviewed evidence is useful for measuring current errors, but is too narrow for model fine-tuning or a production accuracy claim.";
        }

        var qualitySlices = new[]
        {
            Slice("All valid plates", valid),
            Slice("Low light (<65)", valid.Where(sample => sample.MeanBrightness < 65)),
            Slice("Normal light (>=65)", valid.Where(sample => sample.MeanBrightness >= 65)),
            Slice("Soft detail (<1200)", valid.Where(sample => sample.Sharpness < 1200)),
            Slice("Sharper detail (>=1200)", valid.Where(sample => sample.Sharpness >= 1200)),
            Slice("Small plate height (<70px)", valid.Where(sample => sample.CropHeight < 70)),
            Slice("Usable plate height (>=70px)", valid.Where(sample => sample.CropHeight >= 70))
        };

        var readiness = new AnprDatasetReadiness(
            readinessStatus,
            readinessMessage,
            uniquePlateCount,
            reviewedCameraCount,
            500,
            hasTraining,
            hasValidation);

        return new AnprDatasetBenchmark(
            reviewed.Length,
            valid.Length,
            falseDetector,
            reviewed.Length == 0 ? 0 : (double)falseDetector / reviewed.Length,
            uniquePlateCount,
            reviewedCameraCount,
            primary.exact,
            valid.Length == 0 ? 0 : (double)primary.exact / valid.Length,
            primary.charAccuracy,
            primary.blankRate,
            shadow.exact,
            valid.Length == 0 ? 0 : (double)shadow.exact / valid.Length,
            shadow.charAccuracy,
            shadow.blankRate,
            valid.Length == 0 ? 0 : (double)(shadow.exact - primary.exact) / valid.Length,
            Confusions(valid, sample => sample.PrimaryChosen),
            Confusions(valid, sample => sample.ShadowText),
            qualitySlices,
            readiness,
            DateTime.UtcNow);
    }

    public static string SplitIdentityKey(AnprDatasetSample sample)
    {
        string truth = NormalizePlate(sample.Review?.GroundTruth);
        return truth.Length > 0 ? "plate:" + truth : "sample:" + sample.SampleId;
    }

    public static bool IsValidationIdentity(string? groundTruth)
    {
        string normalized = NormalizePlate(groundTruth);
        if (normalized.Length == 0)
            return false;

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("plate:" + normalized));
        return hash[0] < 51; // approximately 20%, grouped by verified plate identity
    }

    public static bool IsValidationSample(string sampleId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sampleId));
        return hash[0] < 51; // approximately 20%, deterministic across exports
    }
}

public sealed class AnprDatasetReviewService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly object _writeGate = new();
    private readonly string _rootDirectory;
    private readonly string _cropDirectory;
    private readonly string _reviewDirectory;
    private readonly string _reviewLedgerPath;
    private readonly string _exportDirectory;
    private readonly ILogger<AnprDatasetReviewService> _logger;

    public AnprDatasetReviewService(
        IOptions<DashboardSettings> options,
        ILogger<AnprDatasetReviewService> logger)
    {
        _logger = logger;
        string databasePath = options.Value.DatabasePath;
        if (string.IsNullOrWhiteSpace(databasePath))
            databasePath = Path.Combine(AppContext.BaseDirectory, "Data", "facerec.db");
        else if (!Path.IsPathRooted(databasePath))
            databasePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, databasePath));

        string dataDirectory = Path.GetDirectoryName(databasePath) ?? AppContext.BaseDirectory;
        _rootDirectory = Path.Combine(dataDirectory, "anpr-shadow");
        _cropDirectory = Path.Combine(_rootDirectory, "crops");
        _reviewDirectory = Path.Combine(_rootDirectory, "reviews");
        _reviewLedgerPath = Path.Combine(_reviewDirectory, "review-ledger.jsonl");
        _exportDirectory = Path.Combine(_rootDirectory, "exports");
    }

    public Task<IReadOnlyList<AnprDatasetSample>> LoadSamplesAsync(int maximum = 2000)
    {
        maximum = Math.Clamp(maximum, 1, 10000);
        IReadOnlyDictionary<string, AnprDatasetReviewEntry> reviews = LoadLatestReviews();
        var samples = new Dictionary<string, AnprDatasetSample>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(_rootDirectory))
        {
            foreach (string path in Directory.EnumerateFiles(_rootDirectory, "crop-shadow-*.jsonl")
                         .OrderByDescending(file => file, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string line in ReadLinesShared(path))
                {
                    if (samples.Count >= maximum)
                        break;

                    CropAuditDto? audit;
                    try
                    {
                        audit = JsonSerializer.Deserialize<CropAuditDto>(line, JsonOptions);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    if (audit == null || string.IsNullOrWhiteSpace(audit.CropFile))
                        continue;

                    string fileName = Path.GetFileName(audit.CropFile);
                    if (!AnprDatasetRules.IsSafeFileName(fileName) || samples.ContainsKey(fileName))
                        continue;

                    string expectedPath = Path.Combine(_cropDirectory, fileName);
                    var sample = new AnprDatasetSample
                    {
                        SampleId = fileName,
                        TimestampUtc = audit.TimestampUtc,
                        Camera = audit.Camera ?? string.Empty,
                        DetectorScore = audit.DetectorScore,
                        CropWidth = audit.CropWidth,
                        CropHeight = audit.CropHeight,
                        MeanBrightness = audit.MeanBrightness,
                        Sharpness = audit.Sharpness,
                        PrimaryDirect = AnprDatasetRules.NormalizePlate(audit.PrimaryDirect),
                        PrimaryLines = AnprDatasetRules.NormalizePlate(audit.PrimaryLines),
                        PrimaryChosen = AnprDatasetRules.NormalizePlate(audit.PrimaryChosen),
                        PrimaryReadConfidence = audit.PrimaryReadConfidence,
                        ShadowModel = audit.ShadowModel ?? string.Empty,
                        ShadowText = AnprDatasetRules.NormalizePlate(audit.ShadowText),
                        ShadowConfidence = audit.ShadowConfidence,
                        ShadowLatencyMs = audit.ShadowLatencyMs,
                        Status = audit.Status ?? string.Empty,
                        Detail = audit.Detail,
                        CropFileName = fileName,
                        CropExists = File.Exists(expectedPath),
                        SourceTrackId = FirstNonBlank(audit.TrackId, audit.TrackKey, audit.CanonicalTrackId),
                        Review = reviews.GetValueOrDefault(fileName)
                    };

                    samples[fileName] = sample;
                }

                if (samples.Count >= maximum)
                    break;
            }
        }

        return Task.FromResult<IReadOnlyList<AnprDatasetSample>>(
            samples.Values.OrderByDescending(sample => sample.TimestampUtc).ToArray());
    }

    public async Task<AnprDatasetSummary> GetSummaryAsync()
    {
        IReadOnlyList<AnprDatasetSample> samples = await LoadSamplesAsync();
        int reviewed = samples.Count(sample => sample.IsReviewed);
        return new AnprDatasetSummary(
            samples.Count,
            reviewed,
            samples.Count(sample => sample.Review?.Classification == AnprDatasetRules.ValidPlate),
            samples.Count(sample => AnprDatasetRules.IsFalseDetectorClassification(
                sample.Review?.Classification)),
            samples.Count - reviewed,
            samples.Count(sample => sample.CropExists),
            samples.Count(sample => !sample.CropExists),
            samples.Select(sample => sample.Camera).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    public Task<AnprDatasetReviewEntry> SaveReviewAsync(AnprDatasetReviewInput input)
    {
        AnprDatasetRules.ValidateReview(input);
        string[] tags = input.ErrorTags
            .Where(tag => AnprDatasetRules.ErrorTags.Contains(tag, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(tag => tag, StringComparer.Ordinal)
            .ToArray();

        var entry = new AnprDatasetReviewEntry(
            Guid.NewGuid(),
            input.SampleId,
            AnprDatasetRules.NormalizePlate(input.GroundTruth),
            input.Classification,
            tags,
            (input.Notes ?? string.Empty).Trim(),
            string.IsNullOrWhiteSpace(input.Reviewer) ? "unknown" : input.Reviewer.Trim(),
            DateTime.UtcNow);

        lock (_writeGate)
        {
            Directory.CreateDirectory(_reviewDirectory);
            string json = JsonSerializer.Serialize(entry, JsonOptions);
            File.AppendAllText(_reviewLedgerPath, json + Environment.NewLine, Encoding.UTF8);
        }

        _logger.LogInformation(
            "ANPR dataset sample {SampleId} reviewed as {Classification} by {Reviewer}.",
            entry.SampleId,
            entry.Classification,
            entry.Reviewer);

        return Task.FromResult(entry);
    }

    public async Task<AnprDatasetExportResult> CreateExportAsync()
    {
        IReadOnlyList<AnprDatasetSample> samples = await LoadSamplesAsync(10000);
        AnprDatasetSample[] valid = AnprDatasetRules.BuildReviewGroups(samples)
            .SelectMany(group =>
            {
                AnprDatasetSample[] candidates = group.Samples
                    .Where(sample => sample.CropExists)
                    .Where(sample => sample.Review?.Classification == AnprDatasetRules.ValidPlate)
                    .Where(sample => !string.IsNullOrWhiteSpace(sample.Review!.GroundTruth))
                    .ToArray();

                string[] truths = candidates
                    .Select(sample => sample.Review!.GroundTruth)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();

                if (truths.Length != 1)
                    return candidates; // conflicting human labels are never collapsed silently

                AnprDatasetSample? representative = candidates
                    .OrderByDescending(sample => ReferenceEquals(sample, group.Representative))
                    .ThenByDescending(sample => sample.ShadowConfidence)
                    .ThenByDescending(sample => sample.Sharpness)
                    .FirstOrDefault();

                return representative == null
                    ? Array.Empty<AnprDatasetSample>()
                    : new[] { representative };
            })
            .OrderBy(sample => sample.TimestampUtc)
            .ToArray();

        if (valid.Length == 0)
            throw new InvalidOperationException(
                "No reviewed valid-plate samples are available for export yet.");

        Directory.CreateDirectory(_exportDirectory);
        string fileName = $"campusguard-anpr-dataset-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.zip";
        string exportPath = Path.Combine(_exportDirectory, fileName);

        AnprDatasetBenchmark benchmark = AnprDatasetRules.Evaluate(samples);
        int validationCount = 0;
        int trainingCount = 0;

        using (var stream = new FileStream(exportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var labels = new StringBuilder();
            labels.AppendLine(
                "file,groundTruth,camera,timestampUtc,primary,shadow,classification,errorTags,split,splitIdentity,brightness,sharpness,cropWidth,cropHeight,sourceTrackId");
            var train = new StringBuilder();
            var validation = new StringBuilder();
            var reviewLedger = new StringBuilder();

            foreach (AnprDatasetSample sample in valid)
            {
                bool isValidation = AnprDatasetRules.IsValidationIdentity(sample.Review!.GroundTruth);
                string split = isValidation ? "validation" : "train";
                if (isValidation) validationCount++; else trainingCount++;

                string sourcePath = Path.Combine(_cropDirectory, sample.CropFileName);
                ZipArchiveEntry imageEntry = archive.CreateEntry(
                    $"images/{sample.CropFileName}",
                    CompressionLevel.Optimal);
                await using (Stream target = imageEntry.Open())
                await using (var source = new FileStream(
                    sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    await source.CopyToAsync(target);
                }

                string truth = sample.Review!.GroundTruth;
                string line = $"images/{sample.CropFileName}\t{truth}";
                if (isValidation) validation.AppendLine(line); else train.AppendLine(line);

                labels.AppendLine(string.Join(",",
                    Csv(sample.CropFileName),
                    Csv(truth),
                    Csv(sample.Camera),
                    Csv(sample.TimestampUtc.ToString("O")),
                    Csv(sample.PrimaryChosen),
                    Csv(sample.ShadowText),
                    Csv(sample.Review.Classification),
                    Csv(string.Join("|", sample.Review.ErrorTags)),
                    split,
                    Csv(AnprDatasetRules.SplitIdentityKey(sample)),
                    sample.MeanBrightness.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    sample.Sharpness.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    sample.CropWidth.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    sample.CropHeight.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Csv(sample.SourceTrackId)));

                reviewLedger.AppendLine(JsonSerializer.Serialize(sample.Review, JsonOptions));
            }

            WriteText(archive, "labels.csv", labels.ToString());
            WriteText(archive, "train.txt", train.ToString());
            WriteText(archive, "validation.txt", validation.ToString());
            WriteText(archive, "review-ledger.jsonl", reviewLedger.ToString());
            WriteText(archive, "benchmark.json", JsonSerializer.Serialize(
                benchmark,
                new JsonSerializerOptions(JsonOptions) { WriteIndented = true }));
            WriteText(archive, "readiness.json", JsonSerializer.Serialize(
                benchmark.Readiness,
                new JsonSerializerOptions(JsonOptions) { WriteIndented = true }));

            var errors = new StringBuilder();
            errors.AppendLine("engine,expected,observed,count");
            foreach (AnprDatasetConfusion confusion in benchmark.PrimaryConfusions)
                errors.AppendLine($"primary,{Csv(confusion.Expected)},{Csv(confusion.Observed)},{confusion.Count}");
            foreach (AnprDatasetConfusion confusion in benchmark.ShadowConfusions)
                errors.AppendLine($"shadow,{Csv(confusion.Expected)},{Csv(confusion.Observed)},{confusion.Count}");
            WriteText(archive, "error-analysis.csv", errors.ToString());

            WriteText(archive, "README.txt",
                "CampusGuard ANPR reviewed dataset\r\n" +
                "Images are exported only from samples classified ValidPlate.\r\n" +
                "Near-duplicate crops from the same explicit or inferred vehicle track are collapsed to one representative image.\r\n" +
                "The train/validation split is deterministic by verified plate identity, preventing the same plate from leaking across both sets.\r\n" +
                "A narrow dataset can legitimately produce an empty train or validation partition; readiness.json explains that limitation.\r\n" +
                "benchmark.json and error-analysis.csv are descriptive evidence, not a production accuracy claim.\r\n" +
                "Controlled PP-OCR promotion remains governed by the VisionWorker fail-closed policy; this export changes no operational decision.\r\n");
        }

        _logger.LogInformation(
            "ANPR dataset export {FileName} created with {Count} samples ({Train} train, {Validation} validation).",
            fileName,
            valid.Length,
            trainingCount,
            validationCount);

        return new AnprDatasetExportResult(
            fileName,
            valid.Length,
            trainingCount,
            validationCount,
            benchmark.UniquePlateCount,
            benchmark.Readiness.Status,
            benchmark);
    }

    public string? ResolveCropPath(string name)
    {
        if (!AnprDatasetRules.IsSafeFileName(name))
            return null;

        string path = Path.Combine(_cropDirectory, name);
        return File.Exists(path) ? path : null;
    }

    public string? ResolveExportPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            name.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
            name.Contains("..", StringComparison.Ordinal) ||
            !name.StartsWith("campusguard-anpr-dataset-", StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string path = Path.Combine(_exportDirectory, name);
        return File.Exists(path) ? path : null;
    }

    private IReadOnlyDictionary<string, AnprDatasetReviewEntry> LoadLatestReviews()
    {
        var result = new Dictionary<string, AnprDatasetReviewEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_reviewLedgerPath))
            return result;

        foreach (string line in ReadLinesShared(_reviewLedgerPath))
        {
            try
            {
                AnprDatasetReviewEntry? review =
                    JsonSerializer.Deserialize<AnprDatasetReviewEntry>(line, JsonOptions);
                if (review != null && AnprDatasetRules.IsSafeFileName(review.SampleId))
                    result[review.SampleId] = review;
            }
            catch (JsonException)
            {
                // Preserve the append-only ledger and skip only the malformed line.
            }
        }

        return result;
    }

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                yield return line;
        }
    }

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string Csv(string? value)
    {
        value ??= string.Empty;
        value = value.Replace("\r", " ").Replace("\n", " ");
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static void WriteText(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private sealed class CropAuditDto
    {
        public DateTime TimestampUtc { get; set; }
        public string? Camera { get; set; }
        public float DetectorScore { get; set; }
        public int CropWidth { get; set; }
        public int CropHeight { get; set; }
        public double MeanBrightness { get; set; }
        public double Sharpness { get; set; }
        public string? PrimaryDirect { get; set; }
        public string? PrimaryLines { get; set; }
        public string? PrimaryChosen { get; set; }
        public double PrimaryReadConfidence { get; set; }
        public string? ShadowModel { get; set; }
        public string? ShadowText { get; set; }
        public double ShadowConfidence { get; set; }
        public double ShadowLatencyMs { get; set; }
        public string? Status { get; set; }
        public string? Detail { get; set; }
        public string? CropFile { get; set; }
        public string? TrackId { get; set; }
        public string? TrackKey { get; set; }
        public string? CanonicalTrackId { get; set; }
    }
}
