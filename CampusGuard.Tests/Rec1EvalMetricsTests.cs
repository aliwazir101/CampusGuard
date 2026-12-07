using CampusGuard.VisionWorker.Evaluation;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R3: the evaluation maths on fixed score tables (no faces, no models).
/// </summary>
public sealed class Rec1EvalMetricsTests
{
    private static readonly int[] Persons = { 10, 20, 30 };

    private static List<ScoredProbe> Table() => new()
    {
        new("S01", "c1", 0, new[] { 0.80, 0.30, 0.20 }), // correct; rotation: 0.30 rejected
        new("S01", "c1", 0, new[] { 0.45, 0.20, 0.10 }), // below threshold: Unknown, rank-1 right
        new("S02", "c2", 1, new[] { 0.60, 0.58, 0.10 }), // wrong leader, margin 0.02: Unknown; rotation 0.60 vs 0.10: false match
        new("S03", "c3", 2, new[] { 0.70, 0.10, 0.55 }), // wrong identity accepted; rotation: false match
        new("U01", "c4", -1, new[] { 0.52, 0.10, 0.10 }), // false match
        new("U02", "c5", -1, new[] { 0.30, 0.20, 0.10 })  // rejected
    };

    [Fact]
    public void OperatingPoint_CountsMissesFalseMatchesAndRotation_WithTheProductionRule()
    {
        var result = EvalMetrics.Evaluate(Table(), Persons, 0.50, 0.05);

        Assert.Equal(new GenuineCounts(4, 1, 2, 1, 2), result.Genuine);
        Assert.Equal(0.75, result.Fnir, 10);
        Assert.Equal(0.5, result.Rank1, 10);
        Assert.Equal((2, 1), (result.UnknownSubjectTrials, result.UnknownSubjectFalseMatches));
        Assert.Equal((4, 2), (result.RotationTrials, result.RotationFalseMatches));
        Assert.Equal(3.0 / 6.0, result.Fpir, 10);
    }

    [Fact]
    public void MarginZero_AcceptsTheAmbiguousLeader()
    {
        var result = EvalMetrics.Evaluate(Table(), Persons, 0.50, 0);
        Assert.Equal(new GenuineCounts(4, 1, 1, 2, 2), result.Genuine);
    }

    [Fact]
    public void TopTwo_MatchesTheGalleryScan()
    {
        var top = EvalMetrics.TopTwo(new[] { 0.6, 0.58, double.NaN }, Persons);
        Assert.Equal(10, top.BestPersonId);
        Assert.Equal(0.6, top.BestSimilarity);
        Assert.Equal(0.58, top.SecondBestDistinctSimilarity);

        var excluded = EvalMetrics.TopTwo(new[] { 0.6, 0.58, 0.1 }, Persons, excludeIndex: 0);
        Assert.Equal(20, excluded.BestPersonId);
        Assert.Equal(0.1, excluded.SecondBestDistinctSimilarity);

        Assert.Null(EvalMetrics.TopTwo(new[] { double.NaN }, new[] { 1 }).BestPersonId);
    }

    [Theory]
    [InlineData(8, 10, 0.4902, 0.9433)]
    [InlineData(0, 20, 0.0, 0.1611)]
    [InlineData(20, 20, 0.8389, 1.0)]
    public void Wilson_MatchesTheClosedForm(int hits, int trials, double low, double high)
    {
        var (l, h) = EvalMetrics.Wilson(hits, trials);
        Assert.Equal(low, l, 3);
        Assert.Equal(high, h, 3);
        Assert.True(double.IsNaN(EvalMetrics.Wilson(0, 0).Low));
    }

    [Fact]
    public void SubjectBootstrap_IsDeterministic_AndResamplesSubjectsNotFrames()
    {
        var perSubject = new List<(int, int)> { (1, 10), (5, 10), (0, 40), (9, 10), (2, 30) };
        var a = EvalMetrics.BootstrapSubjects(perSubject);
        var b = EvalMetrics.BootstrapSubjects(perSubject);
        Assert.Equal(a, b);
        Assert.Equal(17.0 / 100.0, a.Point, 10);
        Assert.Equal(5, a.Subjects);
        Assert.True(a.Low < a.Point && a.Point < a.High);

        var flat = EvalMetrics.BootstrapSubjects(new List<(int, int)> { (2, 10), (4, 20), (1, 5) });
        Assert.Equal(0.2, flat.Low, 10);
        Assert.Equal(0.2, flat.High, 10);
        Assert.Equal(0, EvalMetrics.BootstrapSubjects(new List<(int, int)> { (0, 0) }).Subjects);
    }

    [Fact]
    public void TarAtFar_TakesTheThresholdFromTheImpostorQuantile()
    {
        var genuine = new long[EvalMetrics.HistogramBins];
        var impostor = new long[EvalMetrics.HistogramBins];
        genuine[EvalMetrics.Bin(0.90)] = 50;
        genuine[EvalMetrics.Bin(0.75)] = 50;
        impostor[EvalMetrics.Bin(0.10)] = 9990;
        impostor[EvalMetrics.Bin(0.80)] = 10;
        var subjects = new List<(long[], long[])> { (genuine, impostor) };

        var far3 = EvalMetrics.TarAt(1e-3, subjects);
        Assert.Equal(0.10, far3.Threshold, 4);  // the ten 0.80 impostors are exactly 1e-3
        Assert.Equal(1.0, far3.Tar, 10);
        Assert.False(far3.Insufficient);
        Assert.Equal((100L, 10000L), (far3.GenuinePairs, far3.ImpostorPairs));

        var far4 = EvalMetrics.TarAt(1e-4, subjects);
        Assert.Equal(0.80, far4.Threshold, 4);
        Assert.Equal(0.5, far4.Tar, 10);         // only the 0.90 genuine pairs are above it
        Assert.True(far4.Insufficient);           // one allowed impostor pair: not a measurement
        Assert.True(far4.Indicative);
    }

    [Fact]
    public void KsDistance_AndPercentile()
    {
        Assert.Equal(0, EvalMetrics.KsDistance(new[] { 1.0, 2, 3 }, new[] { 3.0, 2, 1 }), 10);
        Assert.Equal(1, EvalMetrics.KsDistance(new[] { 1.0, 2 }, new[] { 5.0, 6 }), 10);
        Assert.Equal(2.5, EvalMetrics.Percentile(new[] { 1.0, 2, 3, 4 }, 0.5), 10);
        Assert.Equal(4, EvalMetrics.Median(new[] { 9.0, 1, 4 }), 10);
    }

    [Fact]
    public void DistractorModel_FitsTheImpostorMoments_IsDeterministic_AndFpirGrowsWithTheGallery()
    {
        const int dims = 64;
        var random = new Random(7);
        float[] Unit(Func<int, double> f) => EvalMetrics.Normalize(Enumerable.Range(0, dims).Select(i => (float)f(i)).ToArray());
        var shared = Unit(_ => DistractorModel.Gaussian(random));
        var identities = Enumerable.Range(0, 20)
            .Select(_ => Unit(i => 0.5 * shared[i] + DistractorModel.Gaussian(random) / Math.Sqrt(dims))).ToList();
        var probes = new List<float[]>();
        var scored = new List<ScoredProbe>();
        var ids = Enumerable.Range(1, identities.Count).ToArray();
        for (int k = 0; k < identities.Count; k++)
            for (int n = 0; n < 6; n++)
            {
                var probe = Unit(i => identities[k][i] + 0.12 * DistractorModel.Gaussian(random));
                probes.Add(probe);
                var max = identities.Select(t => EvalMetrics.Dot(probe, t)).ToArray();
                scored.Add(new ScoredProbe($"S{k:D2}", "c", k, max));
            }
        var impostor = new List<double>();
        for (int p = 0; p < probes.Count; p++)
            for (int k = 0; k < identities.Count; k++)
                if (k != scored[p].TruthIndex) impostor.Add(EvalMetrics.Dot(probes[p], identities[k]));

        var model = DistractorModel.Create(identities, probes, impostor.ToArray(), 0.9, 3)!;
        Assert.NotNull(model);
        Assert.InRange(Math.Abs(model.Fit.FittedMean - model.Fit.TargetMean), 0, 0.03);
        Assert.InRange(Math.Abs(model.Fit.FittedSd - model.Fit.TargetSd), 0, 0.03);
        Assert.InRange(model.Fit.KsDistance, 0, 0.25);

        int[] sizes = { 0, 100, 300, 1000 };
        double threshold = impostor.OrderBy(v => v).ElementAt((int)(impostor.Count * 0.99));
        var first = model.Stress(scored, probes, ids, threshold, 0, 0.01, sizes);
        var second = DistractorModel.Create(identities, probes, impostor.ToArray(), 0.9, 3)!.Stress(scored, probes, ids, threshold, 0, 0.01, sizes);
        Assert.Equal(first, second);
        Assert.Equal(sizes, first.Select(p => p.AddedIdentities));
        for (int i = 1; i < first.Count; i++)
        {
            Assert.True(first[i].Fpir >= first[i - 1].Fpir);
            Assert.True(first[i].AnalyticFpir >= first[i - 1].AnalyticFpir);
        }
        Assert.True(first[^1].Fpir > first[0].Fpir);
        Assert.Equal(0, first[0].AnalyticFpir, 10);

        var a = model.Identities(5).ToList();
        var b = model.Identities(8).Take(5).ToList();
        Assert.Equal(a.SelectMany(x => x.SelectMany(v => v)), b.SelectMany(x => x.SelectMany(v => v)));
    }

    [Fact]
    public void Csv_ReadsQuotesCommasAndTheExcelBom()
    {
        var rows = EvalCsv.Parse("\uFEFFa,b,c\r\n\"x, y\",\"say \"\"hi\"\"\",\r\n1,2,3");
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "a", "b", "c" }, rows[0]);
        Assert.Equal(new[] { "x, y", "say \"hi\"", "" }, rows[1]);
        Assert.Equal("\"x, y\"", EvalCsv.Escape("x, y"));
    }
}
