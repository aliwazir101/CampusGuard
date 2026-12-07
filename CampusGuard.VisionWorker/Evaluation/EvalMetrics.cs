using CampusGuard.Infrastructure.AI;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// One probe ready for scoring: its subject, the true PersonId when enrolled,
/// and its best similarity to each gallery person (index = gallery person
/// index). Best-per-person is exactly what FaceMatcher.ScanTopTwoDistinct
/// keeps, so any gallery subset can be re-decided without the templates.
/// </summary>
public sealed record ScoredProbe(string SubjectCode, string ClipId, int TruthIndex, double[] PersonMax)
{
    public bool IsEnrolled => TruthIndex >= 0;
}

public sealed record GenuineCounts(int Trials, int Correct, int Unknown, int Wrong, int Rank1);

public sealed record OperatingPointResult(
    double Threshold, double Margin,
    GenuineCounts Genuine,
    int UnknownSubjectTrials, int UnknownSubjectFalseMatches,
    int RotationTrials, int RotationFalseMatches)
{
    public int ImpostorTrials => UnknownSubjectTrials + RotationTrials;
    public int FalseMatches => UnknownSubjectFalseMatches + RotationFalseMatches;
    public double Fnir => Genuine.Trials == 0 ? double.NaN : 1.0 - (double)Genuine.Correct / Genuine.Trials;
    public double Fpir => ImpostorTrials == 0 ? double.NaN : (double)FalseMatches / ImpostorTrials;
    public double Rank1 => Genuine.Trials == 0 ? double.NaN : (double)Genuine.Rank1 / Genuine.Trials;
}

public sealed record Interval(double Point, double Low, double High, int Subjects);

public sealed record TarAtFar(double Far, double Threshold, double Tar, Interval TarInterval,
    long GenuinePairs, long ImpostorPairs, bool Indicative, bool Insufficient);

/// <summary>
/// REC-1 R3 metric maths (Annex B section 5). Decisions always go through the
/// production FaceMatcher.Decide: threshold plus second-best margin.
/// </summary>
public static class EvalMetrics
{
    public const double Z95 = 1.959963984540054;

    public static (double Low, double High) Wilson(int successes, int trials, double z = Z95)
    {
        if (trials <= 0) return (double.NaN, double.NaN);
        double p = (double)successes / trials;
        double z2 = z * z;
        double denominator = 1 + z2 / trials;
        double centre = (p + z2 / (2.0 * trials)) / denominator;
        double half = z * Math.Sqrt(p * (1 - p) / trials + z2 / (4.0 * trials * trials)) / denominator;
        return (Math.Max(0, centre - half), Math.Min(1, centre + half));
    }

    /// <summary>Top-2-distinct over the gallery persons, leaving one person out (-1: none).</summary>
    public static FaceMatcher.TopTwo TopTwo(double[] personMax, int[] personIds, int excludeIndex = -1)
    {
        int best = -1;
        double bestScore = 0, second = 0;
        for (int i = 0; i < personMax.Length; i++)
        {
            if (i == excludeIndex || double.IsNaN(personMax[i])) continue;
            double score = personMax[i];
            if (best < 0) { best = i; bestScore = score; continue; }
            if (score > bestScore) { second = bestScore; best = i; bestScore = score; }
            else if (score > second) second = score;
        }

        return best < 0
            ? new FaceMatcher.TopTwo(null, 0, 0)
            : new FaceMatcher.TopTwo(personIds[best], bestScore, second);
    }

    public static OperatingPointResult Evaluate(
        IReadOnlyList<ScoredProbe> probes, int[] personIds, double threshold, double margin, double reviewThreshold = 0)
    {
        int trials = 0, correct = 0, unknown = 0, wrong = 0, rank1 = 0;
        int uTrials = 0, uFalse = 0, rTrials = 0, rFalse = 0;

        foreach (var probe in probes)
        {
            var top = TopTwo(probe.PersonMax, personIds);
            var decision = FaceMatcher.Decide(top, threshold, margin, reviewThreshold);
            if (probe.IsEnrolled)
            {
                int truth = personIds[probe.TruthIndex];
                trials++;
                if (top.BestPersonId == truth) rank1++;
                if (!decision.IsMatch) unknown++;
                else if (top.BestPersonId == truth) correct++;
                else wrong++;

                // Leave-one-out rotation: the same probe against a gallery without its subject.
                var rotated = TopTwo(probe.PersonMax, personIds, probe.TruthIndex);
                rTrials++;
                if (FaceMatcher.Decide(rotated, threshold, margin, reviewThreshold).IsMatch) rFalse++;
            }
            else
            {
                uTrials++;
                if (decision.IsMatch) uFalse++;
            }
        }

        return new OperatingPointResult(threshold, margin, new GenuineCounts(trials, correct, unknown, wrong, rank1),
            uTrials, uFalse, rTrials, rFalse);
    }

    /// <summary>
    /// Pooled rate with a percentile interval from resampling SUBJECTS (frames of
    /// one clip are not independent trials). Fixed seed: identical output.
    /// </summary>
    public static Interval BootstrapSubjects(IReadOnlyList<(int Hits, int Trials)> perSubject, int resamples = 1000, int seed = 1729)
    {
        var subjects = perSubject.Where(s => s.Trials > 0).ToArray();
        if (subjects.Length == 0) return new Interval(double.NaN, double.NaN, double.NaN, 0);
        double point = (double)subjects.Sum(s => s.Hits) / subjects.Sum(s => s.Trials);
        var random = new Random(seed);
        var rates = new double[resamples];
        for (int b = 0; b < resamples; b++)
        {
            long hits = 0, trials = 0;
            for (int i = 0; i < subjects.Length; i++)
            {
                var pick = subjects[random.Next(subjects.Length)];
                hits += pick.Hits;
                trials += pick.Trials;
            }
            rates[b] = (double)hits / trials;
        }
        Array.Sort(rates);
        return new Interval(point, Percentile(rates, 0.025), Percentile(rates, 0.975), subjects.Length);
    }

    public static double Percentile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return double.NaN;
        double position = q * (sorted.Length - 1);
        int low = (int)Math.Floor(position), high = (int)Math.Ceiling(position);
        return sorted[low] + (sorted[high] - sorted[low]) * (position - low);
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return Percentile(sorted, 0.5);
    }

    // ------------------------------------------------------------ 1:1 TAR at FAR

    public const int HistogramBins = 20001; // similarity -1..1 in steps of 0.0001

    public static int Bin(double similarity) =>
        Math.Clamp((int)Math.Round((Math.Clamp(similarity, -1, 1) + 1) * 10000), 0, HistogramBins - 1);

    public static double BinValue(int bin) => bin / 10000.0 - 1;

    /// <summary>
    /// TAR at a FAR from per-subject score histograms of probe-template pairs.
    /// The threshold is the lowest score with at most FAR of impostor pairs
    /// ABOVE it; a pair is accepted when its score is above the threshold.
    /// </summary>
    public static TarAtFar TarAt(double far, IReadOnlyList<(long[] Genuine, long[] Impostor)> perSubject,
        int resamples = 200, int seed = 1729)
    {
        var (threshold, tar, genuine, impostor) = TarFrom(far, perSubject);
        bool insufficient = impostor * far < 10 || genuine == 0;
        bool indicative = far <= 1e-4 && perSubject.Count < 30;

        var random = new Random(seed);
        var tars = new List<double>();
        if (!insufficient && perSubject.Count > 1)
        {
            for (int b = 0; b < resamples; b++)
            {
                var sample = new List<(long[], long[])>(perSubject.Count);
                for (int i = 0; i < perSubject.Count; i++) sample.Add(perSubject[random.Next(perSubject.Count)]);
                var (_, t, g, _) = TarFrom(far, sample);
                if (g > 0) tars.Add(t);
            }
        }
        var sorted = tars.OrderBy(v => v).ToArray();
        var interval = new Interval(tar, Percentile(sorted, 0.025), Percentile(sorted, 0.975), perSubject.Count);
        return new TarAtFar(far, threshold, tar, interval, genuine, impostor, indicative, insufficient);
    }

    private static (double Threshold, double Tar, long Genuine, long Impostor) TarFrom(
        double far, IReadOnlyList<(long[] Genuine, long[] Impostor)> subjects)
    {
        var gen = new long[HistogramBins];
        var imp = new long[HistogramBins];
        foreach (var (g, i) in subjects)
            for (int b = 0; b < HistogramBins; b++) { gen[b] += g[b]; imp[b] += i[b]; }
        long genTotal = gen.Sum(), impTotal = imp.Sum();
        if (impTotal == 0 || genTotal == 0) return (double.NaN, double.NaN, genTotal, impTotal);

        long allowed = (long)Math.Floor(far * impTotal);
        long above = 0;
        int thresholdBin = HistogramBins - 1;
        for (int b = HistogramBins - 1; b >= 0; b--)
        {
            if (above + imp[b] > allowed) { thresholdBin = b; break; }
            above += imp[b];
            thresholdBin = b - 1;
        }
        thresholdBin = Math.Max(thresholdBin, 0);
        long accepted = 0;
        for (int b = thresholdBin + 1; b < HistogramBins; b++) accepted += gen[b];
        return (BinValue(thresholdBin), (double)accepted / genTotal, genTotal, impTotal);
    }

    /// <summary>Two-sample Kolmogorov-Smirnov distance.</summary>
    public static double KsDistance(double[] a, double[] b)
    {
        if (a.Length == 0 || b.Length == 0) return double.NaN;
        var x = a.OrderBy(v => v).ToArray();
        var y = b.OrderBy(v => v).ToArray();
        int i = 0, j = 0;
        double d = 0;
        while (i < x.Length && j < y.Length)
        {
            double v = Math.Min(x[i], y[j]);
            while (i < x.Length && x[i] <= v) i++;
            while (j < y.Length && y[j] <= v) j++;
            d = Math.Max(d, Math.Abs((double)i / x.Length - (double)j / y.Length));
        }
        return d;
    }

    public static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) sum += (double)a[i] * b[i];
        return sum;
    }

    public static float[] Normalize(float[] v)
    {
        double norm = Math.Sqrt(v.Sum(x => (double)x * x));
        if (norm <= 0) return v;
        var result = new float[v.Length];
        for (int i = 0; i < v.Length; i++) result[i] = (float)(v[i] / norm);
        return result;
    }
}
