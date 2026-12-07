namespace CampusGuard.VisionWorker.Evaluation;

public sealed record DistractorFit(
    double A, int D, int TemplatesPerIdentity, double TemplateSigma,
    double TargetMean, double TargetSd, double FittedMean, double FittedSd, double KsDistance);

public sealed record StressPoint(int AddedIdentities, double Fpir, double Fnir, double AnalyticFpir, int ImpostorTrials, int GenuineTrials);

/// <summary>
/// REC-1 R3 gallery-size stress (Annex B section 6). Distractor IDENTITIES are
/// embeddings only, drawn from a two-parameter cone around the mean direction
/// of the real identities: c = normalize(a*mu + sqrt(1-a^2)*u), u a random unit
/// vector in a d-dimensional subspace orthogonal to mu. (a, d) are fitted so
/// that probe-to-distractor scores have the measured impostor mean and
/// standard deviation. A model-based LOWER bound: a Gaussian tail has no
/// siblings or lookalikes in it. No third-party face is used.
/// </summary>
public sealed class DistractorModel
{
    public static readonly int[] DefaultSizes = { 0, 100, 300, 1000, 3000, 10000, 30000 };
    private static readonly double[] GridA = Enumerable.Range(0, 20).Select(i => i * 0.05).ToArray();

    private readonly float[] _mu;
    private readonly float[][] _basis;
    private readonly int _dimensions;

    public DistractorFit Fit { get; }

    private DistractorModel(float[] mu, float[][] basis, DistractorFit fit)
    {
        _mu = mu;
        _basis = basis;
        _dimensions = mu.Length;
        Fit = fit;
    }

    /// <summary>
    /// Fits the cone. impostorScores: real probe-to-other-person template
    /// scores (the target). sameScores: real same-person template-template
    /// scores (template spread). Returns null when the data cannot support a fit.
    /// </summary>
    public static DistractorModel? Create(
        IReadOnlyList<float[]> identityMeans, IReadOnlyList<float[]> probes,
        double[] impostorScores, double sameTemplateMean, int templatesPerIdentity, int seed = 1729)
    {
        if (identityMeans.Count < 2 || probes.Count == 0 || impostorScores.Length < 2) return null;
        int dims = identityMeans[0].Length;
        if (dims < 3) return null;

        var mu = new float[dims];
        foreach (var m in identityMeans)
            for (int i = 0; i < dims; i++) mu[i] += m[i];
        mu = EvalMetrics.Normalize(mu);

        var random = new Random(seed);
        var basis = OrthonormalBasis(mu, dims - 1, random);

        double targetMean = impostorScores.Average();
        double targetSd = StandardDeviation(impostorScores);

        // The fit uses a fixed sample of probes and candidate identities.
        var sampleProbes = probes.Take(400).ToArray();
        var dGrid = new[] { 2, 4, 8, 16, 32, 64, 128, 256, 512 }.Where(d => d <= dims - 1).Append(dims - 1).Distinct().ToArray();
        double bestError = double.MaxValue;
        (double A, int D, double Mean, double Sd) best = (0, dGrid[0], 0, 0);
        foreach (int d in dGrid)
        {
            foreach (double a in GridA)
            {
                var fitRandom = new Random(seed + 1);
                var scores = new List<double>(sampleProbes.Length * 50);
                for (int c = 0; c < 50; c++)
                {
                    var centre = Centre(mu, basis, a, d, fitRandom);
                    foreach (var p in sampleProbes) scores.Add(EvalMetrics.Dot(p, centre));
                }
                double mean = scores.Average(), sd = StandardDeviation(scores);
                double error = Math.Pow(mean - targetMean, 2) + Math.Pow(sd - targetSd, 2);
                if (error < bestError) { bestError = error; best = (a, d, mean, sd); }
            }
        }

        double same = Math.Clamp(sameTemplateMean, 0.05, 0.999);
        double sigma = Math.Sqrt((1 / same - 1) / dims);

        var check = new Random(seed + 2);
        var synthetic = new List<double>();
        for (int c = 0; c < 200; c++)
        {
            var centre = Centre(mu, basis, best.A, best.D, check);
            foreach (var p in sampleProbes) synthetic.Add(EvalMetrics.Dot(p, centre));
        }
        double ks = EvalMetrics.KsDistance(synthetic.ToArray(), impostorScores);

        var fit = new DistractorFit(best.A, best.D, Math.Max(1, templatesPerIdentity), sigma,
            targetMean, targetSd, best.Mean, best.Sd, ks);
        return new DistractorModel(mu, basis, fit);
    }

    /// <summary>
    /// Deterministic distractor identities (same seed, same list); the first N
    /// of a longer list are the list for N, so the galleries are nested.
    /// </summary>
    public IEnumerable<float[][]> Identities(int count, int seed = 4242)
    {
        var random = new Random(seed);
        for (int n = 0; n < count; n++)
        {
            var centre = Centre(_mu, _basis, Fit.A, Fit.D, random);
            var templates = new float[Fit.TemplatesPerIdentity][];
            for (int t = 0; t < templates.Length; t++)
            {
                var v = new float[_dimensions];
                for (int i = 0; i < _dimensions; i++) v[i] = (float)(centre[i] + Fit.TemplateSigma * Gaussian(random));
                templates[t] = EvalMetrics.Normalize(v);
            }
            yield return templates;
        }
    }

    /// <summary>
    /// FPIR and FNIR at one operating point against galleries grown by N
    /// distractor identities. Each probe keeps the best and second-best
    /// distractor score so far, so every N re-decides with FaceMatcher.Decide.
    /// </summary>
    public IReadOnlyList<StressPoint> Stress(
        IReadOnlyList<ScoredProbe> scored, IReadOnlyList<float[]> embeddings, int[] personIds,
        double threshold, double margin, double perComparisonFmr, int[] sizes)
    {
        int count = scored.Count;
        var best = new double[count];
        var second = new double[count];
        Array.Fill(best, double.NaN);
        Array.Fill(second, double.NaN);

        var points = new List<StressPoint>();
        var ordered = sizes.Where(s => s >= 0).Distinct().OrderBy(s => s).ToArray();
        int added = 0;
        using var identities = Identities(ordered.Length == 0 ? 0 : ordered[^1]).GetEnumerator();
        foreach (int size in ordered)
        {
            var batch = new List<float[][]>();
            while (added < size && identities.MoveNext()) { batch.Add(identities.Current); added++; }
            if (batch.Count > 0)
            {
                Parallel.For(0, count, i =>
                {
                    var probe = embeddings[i];
                    double b = best[i], s = second[i];
                    foreach (var identity in batch)
                    {
                        double score = double.MinValue;
                        foreach (var template in identity) score = Math.Max(score, EvalMetrics.Dot(probe, template));
                        if (double.IsNaN(b) || score > b) { s = b; b = score; }
                        else if (double.IsNaN(s) || score > s) s = score;
                    }
                    best[i] = b;
                    second[i] = s;
                });
            }

            var extended = new List<ScoredProbe>(count);
            for (int i = 0; i < count; i++)
            {
                var p = scored[i];
                var max = new double[p.PersonMax.Length + 2];
                Array.Copy(p.PersonMax, max, p.PersonMax.Length);
                max[^2] = best[i];
                max[^1] = second[i];
                extended.Add(p with { PersonMax = max });
            }
            var ids = personIds.Concat(new[] { -1, -2 }).ToArray();
            var result = EvalMetrics.Evaluate(extended, ids, threshold, margin);
            double analytic = 1 - Math.Pow(1 - perComparisonFmr, (double)size * Fit.TemplatesPerIdentity);
            points.Add(new StressPoint(size, result.Fpir, result.Fnir, analytic, result.ImpostorTrials, result.Genuine.Trials));
        }
        return points;
    }

    private static float[] Centre(float[] mu, float[][] basis, double a, int d, Random random)
    {
        var u = new double[mu.Length];
        for (int j = 0; j < d && j < basis.Length; j++)
        {
            double g = Gaussian(random);
            var b = basis[j];
            for (int i = 0; i < u.Length; i++) u[i] += g * b[i];
        }
        double norm = Math.Sqrt(u.Sum(x => x * x));
        var c = new float[mu.Length];
        double r = Math.Sqrt(Math.Max(0, 1 - a * a));
        for (int i = 0; i < c.Length; i++)
            c[i] = (float)(a * mu[i] + (norm > 0 ? r * u[i] / norm : 0));
        return EvalMetrics.Normalize(c);
    }

    private static float[][] OrthonormalBasis(float[] mu, int count, Random random)
    {
        var vectors = new List<double[]> { mu.Select(x => (double)x).ToArray() };
        var basis = new List<float[]>();
        int attempts = 0;
        while (basis.Count < count && attempts++ < count * 4)
        {
            var v = new double[mu.Length];
            for (int i = 0; i < v.Length; i++) v[i] = Gaussian(random);
            foreach (var w in vectors)
            {
                double dot = 0;
                for (int i = 0; i < v.Length; i++) dot += v[i] * w[i];
                for (int i = 0; i < v.Length; i++) v[i] -= dot * w[i];
            }
            double norm = Math.Sqrt(v.Sum(x => x * x));
            if (norm < 1e-6) continue;
            for (int i = 0; i < v.Length; i++) v[i] /= norm;
            vectors.Add(v);
            basis.Add(v.Select(x => (float)x).ToArray());
        }
        return basis.ToArray();
    }

    internal static double Gaussian(Random random)
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    internal static double StandardDeviation(IReadOnlyCollection<double> values)
    {
        if (values.Count < 2) return 0;
        double mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
    }
}
