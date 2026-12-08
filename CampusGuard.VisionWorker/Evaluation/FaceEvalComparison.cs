using System.Globalization;
using System.Text;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>Scores of one kind in one pass.</summary>
public sealed record ScoreSummary(int Count, double Mean, double Median, double P05, double P95, double P99, double Max, double ShareAtThreshold);

/// <summary>
/// One line of the side-by-side table. A and B are the two passes; Change is
/// B minus A. A line with Paired set carries one figure about both passes.
/// </summary>
public sealed record ComparisonRow(
    string Metric, string Title, double A, double B, int TrialsA, int TrialsB,
    double LowA, double HighA, double LowB, double HighB, int Digits, string Note, bool Paired = false)
{
    public double Change => Paired ? B : B - A;
}

/// <summary>
/// REC-1 R4: two passes over ONE dataset and ONE gallery, side by side. The
/// passes differ in one setting only (track fusion off and on), so every
/// difference in this table is that setting's effect on these clips.
/// </summary>
public sealed class FaceEvalComparison
{
    public static readonly string[] Files = { "comparison.md", "comparison.csv" };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public required string LabelA { get; init; }
    public required string LabelB { get; init; }
    public required FaceEvalAnalysis A { get; init; }
    public required FaceEvalAnalysis B { get; init; }
    public List<ComparisonRow> Rows { get; } = new();
    public ScoreSummary GenuineA { get; private set; } = null!;
    public ScoreSummary GenuineB { get; private set; } = null!;
    public ScoreSummary ImpostorA { get; private set; } = null!;
    public ScoreSummary ImpostorB { get; private set; } = null!;
    public List<string> RecognisedOnlyInA { get; } = new();
    public List<string> RecognisedOnlyInB { get; } = new();
    public int RecognisedInBoth { get; private set; }
    public double PairedMedianSeconds { get; private set; } = double.NaN;

    public static FaceEvalComparison Compute(string labelA, FaceEvalAnalysis a, string labelB, FaceEvalAnalysis b)
    {
        var comparison = new FaceEvalComparison { LabelA = labelA, LabelB = labelB, A = a, B = b };
        comparison.Run();
        return comparison;
    }

    /// <summary>Genuine: each enrolled probe's best score against its OWN identity.</summary>
    public static ScoreSummary GenuineScores(FaceEvalAnalysis analysis) => Summarise(
        analysis.Probes.Where(p => p.Scored.IsEnrolled).Select(p => p.Scored.PersonMax[p.Scored.TruthIndex]),
        analysis.Options.Threshold);

    /// <summary>
    /// Impostor: each probe's best score against any OTHER identity (for a
    /// never-enrolled subject: against anyone). This is the score a false
    /// match has to come from.
    /// </summary>
    public static ScoreSummary ImpostorScores(FaceEvalAnalysis analysis) => Summarise(
        analysis.Probes.Select(p =>
        {
            double best = double.NaN;
            for (int i = 0; i < p.Scored.PersonMax.Length; i++)
            {
                double score = p.Scored.PersonMax[i];
                if (i == p.Scored.TruthIndex || double.IsNaN(score)) continue;
                if (double.IsNaN(best) || score > best) best = score;
            }
            return best;
        }),
        analysis.Options.Threshold);

    private static ScoreSummary Summarise(IEnumerable<double> scores, double threshold)
    {
        var values = scores.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
        if (values.Length == 0)
            return new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        return new(values.Length, values.Average(), EvalMetrics.Percentile(values, 0.5),
            EvalMetrics.Percentile(values, 0.05), EvalMetrics.Percentile(values, 0.95), EvalMetrics.Percentile(values, 0.99),
            values[^1], values.Count(v => v >= threshold) / (double)values.Length);
    }

    private void Run()
    {
        GenuineA = GenuineScores(A); GenuineB = GenuineScores(B);
        ImpostorA = ImpostorScores(A); ImpostorB = ImpostorScores(B);
        var a = A.OperatingPoint; var b = B.OperatingPoint;

        Count("probes", "Scored probes", A.Probes.Count, B.Probes.Count, "largest face of a frame that reached the embedder");
        Rate("fused_probes", "Probes decided from a fused embedding", A.FusedProbes, A.Probes.Count, B.FusedProbes, B.Probes.Count, null, null,
            "the others used the single-frame decision (fewer than the minimum frames, or the buffer was reset)");

        Score("genuine_score_mean", "Genuine score, mean", GenuineA.Mean, GenuineB.Mean, GenuineA.Count, GenuineB.Count, "probe against its own identity");
        Score("genuine_score_median", "Genuine score, median", GenuineA.Median, GenuineB.Median, GenuineA.Count, GenuineB.Count, "");
        Score("genuine_score_p05", "Genuine score, 5th percentile", GenuineA.P05, GenuineB.P05, GenuineA.Count, GenuineB.Count, "the weak end: where misses come from");
        Score("genuine_score_at_threshold", "Genuine scores at or above the threshold", GenuineA.ShareAtThreshold, GenuineB.ShareAtThreshold, GenuineA.Count, GenuineB.Count, "before the margin rule");
        Score("impostor_score_mean", "Impostor score, mean", ImpostorA.Mean, ImpostorB.Mean, ImpostorA.Count, ImpostorB.Count, "probe against its best OTHER identity");
        Score("impostor_score_median", "Impostor score, median", ImpostorA.Median, ImpostorB.Median, ImpostorA.Count, ImpostorB.Count, "");
        Score("impostor_score_p95", "Impostor score, 95th percentile", ImpostorA.P95, ImpostorB.P95, ImpostorA.Count, ImpostorB.Count, "");
        Score("impostor_score_p99", "Impostor score, 99th percentile", ImpostorA.P99, ImpostorB.P99, ImpostorA.Count, ImpostorB.Count, "the strong end: where false matches come from");
        Score("impostor_score_max", "Impostor score, highest", ImpostorA.Max, ImpostorB.Max, ImpostorA.Count, ImpostorB.Count, "");
        Score("impostor_score_at_threshold", "Impostor scores at or above the threshold", ImpostorA.ShareAtThreshold, ImpostorB.ShareAtThreshold, ImpostorA.Count, ImpostorB.Count, "before the margin rule");

        Rate("rank1", "Rank-1 (no threshold)", a.Genuine.Rank1, a.Genuine.Trials, b.Genuine.Rank1, b.Genuine.Trials, A.Rank1Interval, B.Rank1Interval, "");
        Rate("fnir", "FNIR (miss rate)", a.Genuine.Trials - a.Genuine.Correct, a.Genuine.Trials, b.Genuine.Trials - b.Genuine.Correct, b.Genuine.Trials,
            A.FnirInterval, B.FnirInterval, "threshold and margin");
        Rate("fnir_unknown", "  returned as Unknown", a.Genuine.Unknown, a.Genuine.Trials, b.Genuine.Unknown, b.Genuine.Trials, null, null, "");
        Rate("fnir_wrong_identity", "  returned as someone else", a.Genuine.Wrong, a.Genuine.Trials, b.Genuine.Wrong, b.Genuine.Trials, null, null, "");
        Rate("fpir_unknown_subjects", "FPIR, never-enrolled subjects", a.UnknownSubjectFalseMatches, a.UnknownSubjectTrials,
            b.UnknownSubjectFalseMatches, b.UnknownSubjectTrials, A.FpirUnknownInterval, B.FpirUnknownInterval, "");
        Rate("fpir_rotation", "FPIR, rotation", a.RotationFalseMatches, a.RotationTrials, b.RotationFalseMatches, b.RotationTrials, null, null,
            "each enrolled subject removed from the gallery in turn");
        Rate("fpir", "FPIR, both sources", a.FalseMatches, a.ImpostorTrials, b.FalseMatches, b.ImpostorTrials, null, null, "");

        var enrolledA = A.ClipOutcomes.Where(o => o.Kind == "enrolled").ToList();
        var enrolledB = B.ClipOutcomes.Where(o => o.Kind == "enrolled").ToList();
        var unknownA = A.ClipOutcomes.Where(o => o.Kind == "unknown").ToList();
        var unknownB = B.ClipOutcomes.Where(o => o.Kind == "unknown").ToList();
        Rate("clip_correct", "Enrolled clips with a correct known event", enrolledA.Count(o => o.Outcome == "correct"), enrolledA.Count,
            enrolledB.Count(o => o.Outcome == "correct"), enrolledB.Count, null, null, "system level: what the worker fired");
        Rate("clip_wrong_identity", "Enrolled clips with a wrong-identity event", enrolledA.Count(o => o.Outcome == "wrong"), enrolledA.Count,
            enrolledB.Count(o => o.Outcome == "wrong"), enrolledB.Count, null, null, "");
        Rate("clip_missed", "Enrolled clips missed", enrolledA.Count(Missed), enrolledA.Count, enrolledB.Count(Missed), enrolledB.Count, null, null, "");
        Rate("clip_false_match_unknown_subjects", "Never-enrolled clips with a false match", unknownA.Count(o => o.Outcome == "false_match"), unknownA.Count,
            unknownB.Count(o => o.Outcome == "false_match"), unknownB.Count, null, null, "");

        var secondsA = Seconds(A); var secondsB = Seconds(B);
        Rate("time_to_first_recognised", "Clips with a first correct recognition", secondsA.Length, A.TimeToFirst.Count, secondsB.Length, B.TimeToFirst.Count,
            null, null, "single-subject enrolled clips without bystanders");
        Score("time_to_first_median_s", "Time to first correct recognition, median (s)", EvalMetrics.Percentile(secondsA, 0.5), EvalMetrics.Percentile(secondsB, 0.5),
            secondsA.Length, secondsB.Length, "from the first face at or above MinFaceSizePx; recognised clips only", 2);
        Score("time_to_first_mean_s", "Time to first correct recognition, mean (s)", Mean(secondsA), Mean(secondsB), secondsA.Length, secondsB.Length, "", 2);
        Score("time_to_first_p90_s", "Time to first correct recognition, p90 (s)", EvalMetrics.Percentile(secondsA, 0.9), EvalMetrics.Percentile(secondsB, 0.9),
            secondsA.Length, secondsB.Length, "", 2);

        var byClipA = A.TimeToFirst.Where(t => t.SecondsFromGate != null).ToDictionary(t => t.ClipId, t => t.SecondsFromGate!.Value, StringComparer.Ordinal);
        var byClipB = B.TimeToFirst.Where(t => t.SecondsFromGate != null).ToDictionary(t => t.ClipId, t => t.SecondsFromGate!.Value, StringComparer.Ordinal);
        var deltas = byClipA.Keys.Where(byClipB.ContainsKey).Select(id => byClipB[id] - byClipA[id]).OrderBy(v => v).ToArray();
        RecognisedInBoth = deltas.Length;
        PairedMedianSeconds = EvalMetrics.Percentile(deltas, 0.5);
        RecognisedOnlyInA.AddRange(byClipA.Keys.Where(id => !byClipB.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal));
        RecognisedOnlyInB.AddRange(byClipB.Keys.Where(id => !byClipA.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal));
        Rows.Add(new("time_to_first_paired_median_change_s", "Time to first, median change in clips recognised in both (s)",
            double.NaN, PairedMedianSeconds, deltas.Length, deltas.Length, double.NaN, double.NaN, double.NaN, double.NaN, 2,
            "negative = sooner in the second pass", Paired: true));

        int framesA = A.Data.Clips.Sum(c => c.Frames), framesB = B.Data.Clips.Sum(c => c.Frames);
        Score("play_ms_per_frame", "Processing time per frame (ms, wall clock)", PerFrame(A.Data.PlayTime, framesA), PerFrame(B.Data.PlayTime, framesB),
            framesA, framesB, "decode included; one run on this machine, not a benchmark", 1);

        static bool Missed(ClipOutcome o) => o.Outcome.StartsWith("missed", StringComparison.Ordinal);
        static double[] Seconds(FaceEvalAnalysis x) =>
            x.TimeToFirst.Where(t => t.SecondsFromGate != null).Select(t => t.SecondsFromGate!.Value).OrderBy(v => v).ToArray();
        static double Mean(double[] values) => values.Length == 0 ? double.NaN : values.Average();
        static double PerFrame(TimeSpan time, int frames) => frames == 0 ? double.NaN : time.TotalMilliseconds / frames;
    }

    private void Count(string metric, string title, int a, int b, string note) =>
        Rows.Add(new(metric, title, a, b, a, b, double.NaN, double.NaN, double.NaN, double.NaN, 0, note));

    private void Score(string metric, string title, double a, double b, int trialsA, int trialsB, string note, int digits = 4) =>
        Rows.Add(new(metric, title, a, b, trialsA, trialsB, double.NaN, double.NaN, double.NaN, double.NaN, digits, note));

    private void Rate(string metric, string title, int hitsA, int trialsA, int hitsB, int trialsB, Interval? intervalA, Interval? intervalB, string note)
    {
        var (lowA, highA) = Bounds(hitsA, trialsA, intervalA);
        var (lowB, highB) = Bounds(hitsB, trialsB, intervalB);
        bool bootstrap = intervalA != null && !double.IsNaN(intervalA.Low);
        Rows.Add(new(metric, title, FaceEvalReport.Div(hitsA, trialsA), FaceEvalReport.Div(hitsB, trialsB), trialsA, trialsB,
            lowA, highA, lowB, highB, 4, (bootstrap ? "interval: subject bootstrap" : "interval: Wilson") + (note.Length > 0 ? "; " + note : "")));

        static (double, double) Bounds(int hits, int trials, Interval? interval) =>
            interval != null && !double.IsNaN(interval.Low) ? (interval.Low, interval.High) : EvalMetrics.Wilson(hits, trials);
    }

    public void Write(string folder, string header)
    {
        Directory.CreateDirectory(folder);

        var csv = new FaceEvalReport.Csv("metric", Column(LabelA), Column(LabelB), "change", "n_" + Column(LabelA), "n_" + Column(LabelB),
            "ci_low_" + Column(LabelA), "ci_high_" + Column(LabelA), "ci_low_" + Column(LabelB), "ci_high_" + Column(LabelB), "note");
        foreach (var row in Rows)
            csv.Row(row.Metric, row.Paired ? "" : F(row.A, row.Digits), row.Paired ? "" : F(row.B, row.Digits), F(row.Change, row.Digits),
                row.TrialsA.ToString(Inv), row.TrialsB.ToString(Inv), F(row.LowA, 4), F(row.HighA, 4), F(row.LowB, 4), F(row.HighB, 4), row.Note);
        csv.Write(Path.Combine(folder, "comparison.csv"));

        var sb = new StringBuilder();
        sb.Append(header.TrimEnd()).Append("\r\n\r\n");
        sb.Append($"Two passes over the same dataset: **{LabelA}** and **{LabelB}**. Same gallery (enrolled once), same clips, same frames, same order. ")
          .Append("Only `RecognitionSettings:TrackFusionEnabled` differs. The full report of each pass is in its own folder.\r\n\r\n");

        sb.Append("## Honest limits\r\n\r\n");
        sb.Append($"- Probe-level trials: {A.OperatingPoint.Genuine.Trials} from enrolled subjects, {A.OperatingPoint.UnknownSubjectTrials} from never-enrolled subjects ")
          .Append($"({A.OperatingPoint.RotationTrials} rotation trials); {A.PersonIds.Length} identities in the gallery.\r\n");
        sb.Append("- Frames of one clip are not independent trials, and a fused embedding shares frames with its neighbours: read the intervals, not the last digit.\r\n");
        sb.Append($"- With fusion on, a probe is scored with the embedding its decision was made from: the track's fused embedding ({B.FusedProbes} of {B.Probes.Count} probes), else the frame's own.\r\n");
        sb.Append("- Averaging raises impostor scores as well as genuine ones. The FPIR rows and the strong end of the impostor scores are the price; FNIR and time to first are the gain.\r\n");
        sb.Append("- The processing time is one run on this machine with decoding included. The perf harness measures the fusion step itself.\r\n\r\n");

        sb.Append($"## Side by side (threshold {F(A.Options.Threshold, 2)}, margin {F(A.Options.Margin, 2)})\r\n\r\n");
        sb.Append($"| metric | {LabelA} | {LabelB} | change | trials | 95% interval ({LabelA}; {LabelB}) |\r\n|---|---:|---:|---:|---:|---|\r\n");
        foreach (var row in Rows)
        {
            string interval = double.IsNaN(row.LowA) && double.IsNaN(row.LowB) ? ""
                : $"{F(row.LowA, 4)} to {F(row.HighA, 4)}; {F(row.LowB, 4)} to {F(row.HighB, 4)}";
            string trials = row.TrialsA == row.TrialsB ? row.TrialsA.ToString(Inv) : $"{row.TrialsA}; {row.TrialsB}";
            sb.Append($"| {row.Title} | {(row.Paired ? "" : F(row.A, row.Digits))} | {(row.Paired ? "" : F(row.B, row.Digits))} | {Signed(row.Change, row.Digits)} | {trials} | {interval} |\r\n");
        }

        sb.Append("\r\n## Time to first correct recognition, clip by clip\r\n\r\n");
        sb.Append($"- Recognised in both passes: {RecognisedInBoth} clips; median change {Signed(PairedMedianSeconds, 2)} s (negative = sooner with {LabelB}).\r\n");
        sb.Append($"- Recognised only with {LabelA}: {RecognisedOnlyInA.Count}{List(RecognisedOnlyInA)}.\r\n");
        sb.Append($"- Recognised only with {LabelB}: {RecognisedOnlyInB.Count}{List(RecognisedOnlyInB)}.\r\n\r\n");
        FaceEvalReport.AppendKnownEvents(sb, A.Events, $"## Known events with {LabelA}");
        FaceEvalReport.AppendKnownEvents(sb, B.Events, $"## Known events with {LabelB}");
        sb.Append("The shipped configuration keeps track fusion off. Switching it on is the owner's decision, on these figures from real recordings.\r\n");
        File.WriteAllText(Path.Combine(folder, "comparison.md"), sb.ToString(), new UTF8Encoding(false));

        static string List(List<string> ids) => ids.Count == 0 ? "" : " (" + string.Join(", ", ids.Take(20)) + (ids.Count > 20 ? ", ..." : "") + ")";
    }

    private static string Column(string label) => FaceEvalReport.Safe(label).Replace('-', '_').ToLowerInvariant();

    private static string F(double value, int digits) => FaceEvalReport.F(value, digits);

    private static string Signed(double value, int digits) =>
        double.IsNaN(value) ? "" : (value > 0 ? "+" : "") + value.ToString("F" + digits, Inv);
}
