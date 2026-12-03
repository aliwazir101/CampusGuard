namespace CampusGuard.Infrastructure.AI.Anpr;

public sealed record AnprBenchmarkSample(
    string FileName,
    string Expected,
    string PrimaryText,
    double PrimaryConfidence,
    double PrimaryLatencyMs,
    string ShadowText,
    double ShadowConfidence,
    double ShadowLatencyMs,
    string ShadowStatus);

public sealed record AnprEngineMetrics(
    int Samples,
    int ExactMatches,
    double ExactAccuracy,
    int TotalExpectedCharacters,
    int TotalEditDistance,
    double CharacterAccuracy,
    double AverageLatencyMs,
    double P95LatencyMs,
    int EmptyReads);

public sealed record AnprBenchmarkSummary(
    DateTime GeneratedUtc,
    AnprEngineMetrics Primary,
    AnprEngineMetrics Shadow,
    int Agreements,
    int Disagreements);

public static class AnprBenchmarkEvaluator
{
    public static AnprBenchmarkSummary Evaluate(
        IReadOnlyList<AnprBenchmarkSample> samples)
    {
        AnprEngineMetrics primary = EvaluateEngine(
            samples,
            sample => sample.PrimaryText,
            sample => sample.PrimaryLatencyMs);

        AnprEngineMetrics shadow = EvaluateEngine(
            samples,
            sample => sample.ShadowText,
            sample => sample.ShadowLatencyMs);

        int agreements = samples.Count(sample =>
            Normalize(sample.PrimaryText) == Normalize(sample.ShadowText));

        return new AnprBenchmarkSummary(
            DateTime.UtcNow,
            primary,
            shadow,
            agreements,
            samples.Count - agreements);
    }

    public static AnprEngineMetrics EvaluateEngine(
        IReadOnlyList<AnprBenchmarkSample> samples,
        Func<AnprBenchmarkSample, string> textSelector,
        Func<AnprBenchmarkSample, double> latencySelector)
    {
        int exact = 0;
        int expectedCharacters = 0;
        int editDistance = 0;
        int empty = 0;
        var latencies = new List<double>(samples.Count);

        foreach (AnprBenchmarkSample sample in samples)
        {
            string expected = Normalize(sample.Expected);
            string actual = Normalize(textSelector(sample));

            if (expected == actual)
                exact++;

            if (actual.Length == 0)
                empty++;

            expectedCharacters += expected.Length;
            editDistance += Levenshtein(expected, actual);

            double latency = latencySelector(sample);
            if (latency >= 0 && double.IsFinite(latency))
                latencies.Add(latency);
        }

        latencies.Sort();
        double averageLatency = latencies.Count == 0
            ? 0
            : latencies.Average();
        double p95 = Percentile(latencies, 0.95);

        double exactAccuracy = samples.Count == 0
            ? 0
            : exact / (double)samples.Count;
        double characterAccuracy = expectedCharacters == 0
            ? 0
            : Math.Max(0, 1.0 - editDistance / (double)expectedCharacters);

        return new AnprEngineMetrics(
            samples.Count,
            exact,
            exactAccuracy,
            expectedCharacters,
            editDistance,
            characterAccuracy,
            averageLatency,
            p95,
            empty);
    }

    public static int Levenshtein(string left, string right)
    {
        left = Normalize(left);
        right = Normalize(right);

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
                int substitution = previous[j - 1] +
                    (left[i - 1] == right[j - 1] ? 0 : 1);

                current[j] = Math.Min(
                    Math.Min(previous[j] + 1, current[j - 1] + 1),
                    substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    public static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : new string(value
                .Where(char.IsLetterOrDigit)
                .Select(char.ToUpperInvariant)
                .ToArray());

    private static double Percentile(
        IReadOnlyList<double> sorted,
        double percentile)
    {
        if (sorted.Count == 0)
            return 0;
        if (sorted.Count == 1)
            return sorted[0];

        double position = Math.Clamp(percentile, 0, 1) * (sorted.Count - 1);
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper)
            return sorted[lower];

        double weight = position - lower;
        return sorted[lower] * (1 - weight) + sorted[upper] * weight;
    }
}
