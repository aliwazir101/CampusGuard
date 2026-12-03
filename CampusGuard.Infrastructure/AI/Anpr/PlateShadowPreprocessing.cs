using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

public sealed class PlateShadowPreprocessingVariant : IDisposable
{
    public PlateShadowPreprocessingVariant(string name, Mat image)
    {
        Name = name;
        Image = image;
    }

    public string Name { get; }
    public Mat Image { get; }

    public void Dispose() => Image.Dispose();
}

public sealed record PlateShadowVariantObservation(
    string Variant,
    string Text,
    double Confidence,
    double LatencyMs,
    PlateShadowReadStatus Status = PlateShadowReadStatus.Available,
    string? Detail = null);

public sealed record PlateShadowEnsembleDecision(
    string Text,
    double Confidence,
    int Votes,
    string Mode,
    string Detail);

/// <summary>
/// U20.1.5: deterministic, shadow-only preprocessing variants for dark,
/// faded and low-contrast Pakistani number plates. All returned images are
/// three-channel BGR so the PP-OCRv6 input contract remains unchanged.
/// </summary>
public static class PlateShadowPreprocessing
{
    public static IReadOnlyList<PlateShadowPreprocessingVariant> Create(Mat source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Empty())
            return Array.Empty<PlateShadowPreprocessingVariant>();

        using Mat bgr = EnsureBgr(source);
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);

        var variants = new List<PlateShadowPreprocessingVariant>
        {
            new("original", bgr.Clone())
        };

        using var claheGray = new Mat();
        using (var clahe = Cv2.CreateCLAHE(2.8, new Size(8, 8)))
            clahe.Apply(gray, claheGray);
        variants.Add(new PlateShadowPreprocessingVariant(
            "clahe",
            GrayToBgr(claheGray)));

        using var gammaGray = ApplyGamma(gray, 0.55);
        variants.Add(new PlateShadowPreprocessingVariant(
            "gamma",
            GrayToBgr(gammaGray)));

        using var invertedGray = new Mat();
        Cv2.BitwiseNot(claheGray, invertedGray);
        variants.Add(new PlateShadowPreprocessingVariant(
            "inverted",
            GrayToBgr(invertedGray)));

        using var adaptiveGray = new Mat();
        int blockSize = ResolveAdaptiveBlockSize(gray.Width, gray.Height);
        Cv2.AdaptiveThreshold(
            claheGray,
            adaptiveGray,
            255,
            AdaptiveThresholdTypes.GaussianC,
            ThresholdTypes.Binary,
            blockSize,
            5);
        variants.Add(new PlateShadowPreprocessingVariant(
            "adaptive",
            GrayToBgr(adaptiveGray)));

        using var topHat = new Mat();
        using (Mat kernel = Cv2.GetStructuringElement(
            MorphShapes.Rect,
            new Size(17, 5)))
        {
            Cv2.MorphologyEx(
                claheGray,
                topHat,
                MorphTypes.TopHat,
                kernel);
        }
        using var topHatNormalized = new Mat();
        Cv2.Normalize(topHat, topHatNormalized, 0, 255, NormTypes.MinMax);
        variants.Add(new PlateShadowPreprocessingVariant(
            "tophat",
            GrayToBgr(topHatNormalized)));

        return variants;
    }

    private static Mat EnsureBgr(Mat source)
    {
        if (source.Channels() == 3)
            return source.Clone();

        var bgr = new Mat();
        ColorConversionCodes conversion = source.Channels() switch
        {
            1 => ColorConversionCodes.GRAY2BGR,
            4 => ColorConversionCodes.BGRA2BGR,
            _ => throw new NotSupportedException(
                $"Unsupported plate crop channel count: {source.Channels()}.")
        };
        Cv2.CvtColor(source, bgr, conversion);
        return bgr;
    }

    private static Mat GrayToBgr(Mat gray)
    {
        var bgr = new Mat();
        Cv2.CvtColor(gray, bgr, ColorConversionCodes.GRAY2BGR);
        return bgr;
    }

    private static Mat ApplyGamma(Mat gray, double gamma)
    {
        gamma = Math.Clamp(gamma, 0.10, 4.0);
        var lut = new Mat(1, 256, MatType.CV_8UC1);
        for (int value = 0; value < 256; value++)
        {
            double corrected = Math.Pow(value / 255.0, gamma) * 255.0;
            lut.Set<byte>(
                0,
                value,
                (byte)Math.Clamp((int)Math.Round(corrected), 0, 255));
        }

        var output = new Mat();
        Cv2.LUT(gray, lut, output);
        lut.Dispose();
        return output;
    }

    private static int ResolveAdaptiveBlockSize(int width, int height)
    {
        int smaller = Math.Max(3, Math.Min(width, height));
        int candidate = Math.Clamp(smaller / 2, 11, 31);
        if (candidate % 2 == 0)
            candidate--;
        return Math.Max(3, candidate);
    }
}

/// <summary>
/// Selects a safe diagnostic answer from multiple preprocessing variants.
/// A single confident hallucination such as "1" or "A" is never selected.
/// Exact agreement is preferred; a conservative one-edit character vote is
/// available only when at least three plausible variants support it.
/// </summary>
public static class PlateShadowEnsembleSelector
{
    public static PlateShadowEnsembleDecision Select(
        IEnumerable<PlateShadowVariantObservation> observations,
        int minimumVotes = 2,
        double minimumAverageConfidence = 0.25,
        bool requireLetterAndDigit = true)
    {
        minimumVotes = Math.Max(2, minimumVotes);
        minimumAverageConfidence = Math.Clamp(minimumAverageConfidence, 0, 1);

        PlateShadowVariantObservation[] all = observations?.ToArray()
            ?? Array.Empty<PlateShadowVariantObservation>();

        var usable = all
            .Where(item => item.Status == PlateShadowReadStatus.Available)
            .Select(item => item with
            {
                Text = PaddleOnnxPlateReader.NormalizePlateText(item.Text),
                Confidence = Math.Clamp(item.Confidence, 0, 1)
            })
            .Where(item => IsPlausible(item.Text, requireLetterAndDigit))
            .GroupBy(item => item.Variant, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(item => item.Confidence)
                .First())
            .ToArray();

        IGrouping<string, PlateShadowVariantObservation>? exact = usable
            .GroupBy(item => item.Text, StringComparer.Ordinal)
            .Where(group => group.Count() >= minimumVotes)
            .Where(group => group.Average(item => item.Confidence) >=
                minimumAverageConfidence)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Average(item => item.Confidence))
            .ThenByDescending(group => group.Key.Length)
            .FirstOrDefault();

        if (exact != null)
        {
            double confidence = exact.Average(item => item.Confidence);
            return new PlateShadowEnsembleDecision(
                exact.Key,
                confidence,
                exact.Count(),
                "exact",
                BuildDetail(all, $"exact:{exact.Count()}/{all.Length}"));
        }

        int nearMinimum = Math.Max(3, minimumVotes + 1);
        PlateShadowEnsembleDecision? near = usable
            .Select(seed => BuildNearDecision(
                seed,
                usable,
                nearMinimum,
                minimumAverageConfidence,
                requireLetterAndDigit,
                all.Length))
            .Where(decision => decision != null)
            .Cast<PlateShadowEnsembleDecision>()
            .OrderByDescending(decision => decision.Votes)
            .ThenByDescending(decision => decision.Confidence)
            .ThenByDescending(decision => decision.Text.Length)
            .FirstOrDefault();

        return near ?? new PlateShadowEnsembleDecision(
            string.Empty,
            0,
            0,
            "no-consensus",
            BuildDetail(all, $"no-consensus:0/{all.Length}"));
    }

    private static PlateShadowEnsembleDecision? BuildNearDecision(
        PlateShadowVariantObservation seed,
        IReadOnlyList<PlateShadowVariantObservation> usable,
        int minimumVotes,
        double minimumAverageConfidence,
        bool requireLetterAndDigit,
        int totalObservations)
    {
        PlateShadowVariantObservation[] cluster = usable
            .Where(item => item.Text.Length == seed.Text.Length)
            .Where(item => LevenshteinDistance(item.Text, seed.Text) <= 1)
            .GroupBy(item => item.Variant, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(item => item.Confidence)
                .First())
            .ToArray();

        if (cluster.Length < minimumVotes ||
            cluster.Average(item => item.Confidence) < minimumAverageConfidence)
        {
            return null;
        }

        var consensus = new char[seed.Text.Length];
        for (int position = 0; position < consensus.Length; position++)
        {
            var winner = cluster
                .GroupBy(item => item.Text[position])
                .Select(group => new
                {
                    Character = group.Key,
                    Count = group.Count(),
                    Weight = group.Sum(item => Math.Max(0.05, item.Confidence))
                })
                .OrderByDescending(item => item.Count)
                .ThenByDescending(item => item.Weight)
                .First();

            if (winner.Count < 2)
                return null;

            consensus[position] = winner.Character;
        }

        string text = new(consensus);
        if (!IsPlausible(text, requireLetterAndDigit))
            return null;

        double confidence = cluster.Average(item => item.Confidence);
        return new PlateShadowEnsembleDecision(
            text,
            confidence,
            cluster.Length,
            "near-edit-vote",
            BuildDetail(cluster, $"near:{cluster.Length}/{totalObservations}"));
    }

    private static bool IsPlausible(string text, bool requireLetterAndDigit)
    {
        if (text.Length is < 4 or > 10)
            return false;

        if (!requireLetterAndDigit)
            return true;

        return text.Any(char.IsAsciiLetterUpper) && text.Any(char.IsAsciiDigit);
    }

    private static string BuildDetail(
        IEnumerable<PlateShadowVariantObservation> observations,
        string decision)
    {
        string variants = string.Join(",", observations.Select(item =>
        {
            string text = PaddleOnnxPlateReader.NormalizePlateText(item.Text);
            string shown = string.IsNullOrWhiteSpace(text) ? "blank" : text;
            return $"{item.Variant}:{shown}@{item.Confidence:0.00}/{item.LatencyMs:0.0}ms";
        }));

        return $"ensemble={decision}; variants=[{variants}]";
    }

    internal static int LevenshteinDistance(string left, string right)
    {
        if (left.Length == 0)
            return right.Length;
        if (right.Length == 0)
            return left.Length;

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++)
            previous[j] = j;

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
}
