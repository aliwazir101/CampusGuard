using System.Globalization;
using System.Text;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// REC-1 R3: writes a run's report folder (Annex B section 4). Subject CODES
/// only, never names or images. The embeddings file is biometric: it stays in
/// the run folder under the evaluation root.
/// </summary>
public static class FaceEvalReport
{
    public static readonly string[] Files =
    {
        "report.md", "summary.csv", "det-curve.csv", "verification.csv", "detection-recall.csv",
        "time-to-first.csv", "gallery-stress.csv", "per-clip.csv", "per-probe.csv", "events.csv"
    };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Write(FaceEvalAnalysis a, string folder, string modelName, string header)
    {
        Directory.CreateDirectory(folder);
        var op = a.OperatingPoint;
        var codes = a.PersonIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => a.PersonCodes[x.i]);
        string Code(int? id) => id is int v && codes.TryGetValue(v, out var c) ? c : "";

        // summary.csv
        var summary = new Csv("metric", "value", "n_trials", "n_subjects", "ci_low", "ci_high", "interval", "note");
        int sSubjects = a.Probes.Where(p => p.Scored.IsEnrolled).Select(p => p.SubjectCode).Distinct().Count();
        int uSubjects = a.Probes.Where(p => !p.Scored.IsEnrolled).Select(p => p.SubjectCode).Distinct().Count();
        AddRate(summary, "rank1", op.Genuine.Rank1, op.Genuine.Trials, sSubjects, a.Rank1Interval, "probe level, no threshold");
        AddRate(summary, "fnir", op.Genuine.Trials - op.Genuine.Correct, op.Genuine.Trials, sSubjects, a.FnirInterval, "probe level, threshold and margin");
        AddRate(summary, "fnir_unknown", op.Genuine.Unknown, op.Genuine.Trials, sSubjects, null, "returned as nobody");
        AddRate(summary, "fnir_wrong_identity", op.Genuine.Wrong, op.Genuine.Trials, sSubjects, null, "returned as someone else");
        AddRate(summary, "fpir_unknown_subjects", op.UnknownSubjectFalseMatches, op.UnknownSubjectTrials, uSubjects, a.FpirUnknownInterval, "never-enrolled subjects");
        AddRate(summary, "fpir_rotation", op.RotationFalseMatches, op.RotationTrials, sSubjects, null, "each enrolled subject removed from the gallery in turn");
        AddRate(summary, "fpir", op.FalseMatches, op.ImpostorTrials, sSubjects + uSubjects, null, "both sources");
        var enrolledClips = a.ClipOutcomes.Where(o => o.Kind == "enrolled").ToList();
        var unknownClips = a.ClipOutcomes.Where(o => o.Kind == "unknown").ToList();
        AddRate(summary, "clip_correct", enrolledClips.Count(o => o.Outcome == "correct"), enrolledClips.Count,
            enrolledClips.Select(o => o.Run.Clip.Subjects[0]).Distinct().Count(), null, "system level: a correct known event");
        AddRate(summary, "clip_wrong_identity", enrolledClips.Count(o => o.Outcome == "wrong"), enrolledClips.Count,
            enrolledClips.Select(o => o.Run.Clip.Subjects[0]).Distinct().Count(), null, "system level");
        AddRate(summary, "clip_false_match_unknown_subjects", unknownClips.Count(o => o.Outcome == "false_match"), unknownClips.Count,
            unknownClips.Select(o => o.Run.Clip.Subjects[0]).Distinct().Count(), null, "system level");
        var ttf = a.TimeToFirst.Where(t => t.SecondsFromGate != null).Select(t => t.SecondsFromGate!.Value).OrderBy(v => v).ToArray();
        summary.Row("time_to_first_median_s", F(EvalMetrics.Percentile(ttf, 0.5)), a.TimeToFirst.Count.ToString(Inv), "", "", "", "", "from the first face at or above MinFaceSizePx");
        summary.Row("time_to_first_p90_s", F(EvalMetrics.Percentile(ttf, 0.9)), a.TimeToFirst.Count.ToString(Inv), "", "", "", "", "");
        AddRate(summary, "time_to_first_never", a.TimeToFirst.Count(t => t.FirstCorrectS == null), a.TimeToFirst.Count,
            a.TimeToFirst.Select(t => t.SubjectCode).Distinct().Count(), null, "no correct known event in the clip");
        int liveChecked = a.ClipOutcomes.Sum(o => o.LivenessChecked);
        AddRate(summary, "liveness_pass", a.ClipOutcomes.Sum(o => o.LivenessPassed), liveChecked, 0, null, "events of live subjects with a liveness check");
        summary.Row("rescore_disagreements", a.RescoreDisagreements.ToString(Inv), a.Probes.Count.ToString(Inv), "", "", "", "",
            "re-scored best similarity differs from the pipeline's by more than 1e-4 (expected 0)");
        AddRate(summary, "fused_probes", a.FusedProbes, a.Probes.Count, 0, null,
            "R4: probes decided from a track's fused embedding (0 with TrackFusionEnabled off)");
        summary.Write(Path.Combine(folder, "summary.csv"));

        // det-curve.csv
        var det = new Csv("threshold", "margin", "fnir", "fnir_unknown", "fnir_wrong", "fpir", "fpir_unknown_subjects", "fpir_rotation", "rank1", "genuine_trials", "impostor_trials", "operating_point");
        foreach (var p in a.Sweep)
            det.Row(F(p.Threshold, 2), F(p.Margin, 2), F(p.Fnir), F(Div(p.Genuine.Unknown, p.Genuine.Trials)), F(Div(p.Genuine.Wrong, p.Genuine.Trials)),
                F(p.Fpir), F(Div(p.UnknownSubjectFalseMatches, p.UnknownSubjectTrials)), F(Div(p.RotationFalseMatches, p.RotationTrials)),
                F(p.Rank1), p.Genuine.Trials.ToString(Inv), p.ImpostorTrials.ToString(Inv),
                Math.Abs(p.Threshold - a.Options.Threshold) < 0.005 && Math.Abs(p.Margin - a.Options.Margin) < 1e-9 ? "yes" : "");
        det.Write(Path.Combine(folder, "det-curve.csv"));

        // verification.csv
        var ver = new Csv("far", "threshold", "tar", "tar_low", "tar_high", "genuine_pairs", "impostor_pairs", "subjects", "note");
        foreach (var v in a.Verification)
            ver.Row(v.Far.ToString("0e0", Inv), F(v.Threshold), F(v.Tar), F(v.TarInterval.Low), F(v.TarInterval.High),
                v.GenuinePairs.ToString(Inv), v.ImpostorPairs.ToString(Inv), v.TarInterval.Subjects.ToString(Inv),
                v.Insufficient ? "insufficient: fewer than 10 impostor pairs above the threshold" : v.Indicative ? "indicative: fewer than 30 subjects" : "");
        ver.Write(Path.Combine(folder, "verification.csv"));

        // breakdown-<factor>.csv
        foreach (var group in a.Breakdowns.GroupBy(b => b.Factor))
        {
            var csv = new Csv("value", "subjects", "clips", "genuine_trials", "fnir", "fnir_low", "fnir_high", "rank1",
                "impostor_trials", "fpir", "fpir_low", "fpir_high", "clip_trials", "clip_correct", "clip_correct_low", "clip_correct_high", "note");
            foreach (var b in group)
            {
                var fn = EvalMetrics.Wilson(b.GenuineTrials - b.Correct, b.GenuineTrials);
                var fp = EvalMetrics.Wilson(b.FalseMatches, b.ImpostorTrials);
                var cc = EvalMetrics.Wilson(b.ClipCorrect, b.ClipTrials);
                csv.Row(b.Value, b.Subjects.ToString(Inv), b.Clips.ToString(Inv), b.GenuineTrials.ToString(Inv),
                    F(Div(b.GenuineTrials - b.Correct, b.GenuineTrials)), F(fn.Low), F(fn.High), F(Div(b.Rank1, b.GenuineTrials)),
                    b.ImpostorTrials.ToString(Inv), F(Div(b.FalseMatches, b.ImpostorTrials)), F(fp.Low), F(fp.High),
                    b.ClipTrials.ToString(Inv), F(Div(b.ClipCorrect, b.ClipTrials)), F(cc.Low), F(cc.High),
                    b.Insufficient ? "insufficient (fewer than 5 subjects)" : "");
            }
            csv.Write(Path.Combine(folder, $"breakdown-{group.Key}.csv"));
        }

        // detection-recall.csv
        var recall = new Csv("face_px", "expected_frames", "detected_frames", "recall", "recall_low", "recall_high");
        foreach (var r in a.DetectionRecall)
        {
            var ci = EvalMetrics.Wilson(r.Detected, r.Expected);
            recall.Row(r.Bucket, r.Expected.ToString(Inv), r.Detected.ToString(Inv), F(Div(r.Detected, r.Expected)), F(ci.Low), F(ci.High));
        }
        recall.Write(Path.Combine(folder, "detection-recall.csv"));

        // time-to-first.csv
        var first = new Csv("clip_id", "subject", "first_face_s", "first_face_at_gate_s", "first_correct_event_s", "seconds_from_gate", "seconds_from_first_face", "frames_from_gate");
        foreach (var t in a.TimeToFirst)
            first.Row(t.ClipId, t.SubjectCode, F(t.FirstAnyS), F(t.FirstGateS), F(t.FirstCorrectS), F(t.SecondsFromGate), F(t.SecondsFromAny),
                t.FramesFromGate?.ToString(Inv) ?? "never");
        first.Write(Path.Combine(folder, "time-to-first.csv"));

        // gallery-stress.csv
        var stress = new Csv("added_identities", "fpir", "fnir", "analytic_fpir", "impostor_trials", "genuine_trials");
        foreach (var s in a.Stress)
            stress.Row(s.AddedIdentities.ToString(Inv), F(s.Fpir), F(s.Fnir), F(s.AnalyticFpir), s.ImpostorTrials.ToString(Inv), s.GenuineTrials.ToString(Inv));
        stress.Write(Path.Combine(folder, "gallery-stress.csv"));

        // per-clip.csv
        var perClip = new Csv("clip_id", "camera", "subjects", "protocol", "lighting", "accessories", "motion", "frames", "kind", "outcome",
            "known_events", "unknown_events", "review_events", "tracks", "recognised", "set_size", "out_of_set_matches", "liveness_checked", "liveness_passed", "error");
        foreach (var o in a.ClipOutcomes)
        {
            var c = o.Run.Clip;
            perClip.Row(c.ClipId, c.CameraCode, string.Join(";", c.Subjects), c.Protocol, c.Lighting, c.Accessories, c.Motion,
                o.Run.Frames.ToString(Inv), o.Kind, o.Outcome, o.KnownEvents.ToString(Inv), o.UnknownEvents.ToString(Inv),
                o.ReviewEvents.ToString(Inv), o.Tracks.ToString(Inv), o.Recognised.ToString(Inv), o.SetSize.ToString(Inv),
                o.OutOfSetMatches.ToString(Inv), o.LivenessChecked.ToString(Inv), o.LivenessPassed.ToString(Inv), o.Run.Error);
        }
        perClip.Write(Path.Combine(folder, "per-clip.csv"));

        // per-probe.csv
        var perProbe = new Csv("clip_id", "subject", "sequence", "video_s", "face_px", "detection_score", "sharpness", "pipeline_outcome",
            "pipeline_match", "pipeline_best", "pipeline_second", "best", "best_similarity", "second_similarity", "distance_m", "angle_deg", "decision",
            "fused_frames");
        foreach (var p in a.Probes)
            perProbe.Row(p.Clip.ClipId, p.SubjectCode, p.Probe.Sequence.ToString(Inv), F(p.Probe.VideoSeconds, 3),
                p.Probe.FaceSizePx.ToString(Inv), F(p.Probe.DetectionScore), F(p.Probe.Sharpness), p.Probe.Outcome,
                Code(p.Probe.MatchedPersonId), F(p.Probe.BestSimilarity), F(p.Probe.SecondBestSimilarity),
                Code(p.Rescored.BestPersonId), F(p.Rescored.BestSimilarity), F(p.Rescored.SecondBestDistinctSimilarity),
                p.Distance, p.Angle, p.Decision, p.Probe.FusedFrames.ToString(Inv));
        perProbe.Write(Path.Combine(folder, "per-probe.csv"));

        // events.csv (EVAL-1): boxes and figures only, never pixels.
        var events = new Csv("clip_id", "sequence", "video_s", "kind", "person", "assessment", "similarity", "fused_frames", "track",
            "face_x", "face_y", "face_w", "face_h", "path_from_s", "path_to_s", "path_moved_px", "path_moved_face_widths", "path_size_ratio",
            "same_place_share", "possible_bystander");
        foreach (var e in a.Events)
        {
            var box = e.Event.Box;
            events.Row(e.Clip.ClipId, e.Event.Sequence.ToString(Inv), F(e.Event.VideoSeconds, 3), e.Event.Kind, e.PersonCode, e.Assessment,
                F(e.Event.Similarity), e.Event.FusedFrames.ToString(Inv), Track(e.Event.TrackId),
                box?.X.ToString(Inv) ?? "", box?.Y.ToString(Inv) ?? "", box?.Width.ToString(Inv) ?? "", box?.Height.ToString(Inv) ?? "",
                F(e.PathFromS, 3), F(e.PathToS, 3), F(e.PathMovedPx, 1), F(e.PathMovedFaceWidths, 2), F(e.PathSizeRatio, 2),
                F(e.SamePlaceShare, 3), e.PossibleBystander ? "yes" : "no");
        }
        events.Write(Path.Combine(folder, "events.csv"));

        WriteEmbeddings(a, Path.Combine(folder, $"embeddings-{Safe(modelName)}.bin"));
        File.WriteAllText(Path.Combine(folder, "report.md"), Markdown(a, header, sSubjects, uSubjects, ttf), new UTF8Encoding(false));
    }

    private static string Markdown(FaceEvalAnalysis a, string header, int sSubjects, int uSubjects, double[] ttf)
    {
        var op = a.OperatingPoint;
        var sb = new StringBuilder();
        sb.Append(header.TrimEnd()).Append("\r\n\r\n");
        sb.Append("## Honest limits\r\n\r\n");
        sb.Append($"- Gallery: {a.PersonIds.Length} enrolled identities. Probe-level trials: {op.Genuine.Trials} from {sSubjects} enrolled subjects, ")
          .Append($"{op.UnknownSubjectTrials} from {uSubjects} never-enrolled subjects, {op.RotationTrials} rotation trials.\r\n");
        sb.Append("- Frames of one clip are not independent trials: the intervals resample SUBJECTS (bootstrap, fixed seed), or are Wilson intervals over trials where marked.\r\n");
        sb.Append("- FAR 1e-4 is indicative below about 30 subjects. Cells with fewer than 5 subjects are marked insufficient.\r\n");
        sb.Append("- The gallery-size stress uses synthetic embeddings (no third-party faces): a model-based lower bound with no lookalikes in it.\r\n");
        if (a.Data.NotInGallery.Count > 0)
            sb.Append($"- Enrolled subjects left out of this gallery (no usable template or no photo in the chosen sets): {string.Join(", ", a.Data.NotInGallery)}.\r\n");
        if (a.ProbesNotReachingEmbedder > 0)
            sb.Append($"- {a.ProbesNotReachingEmbedder} frames had the subject's face below the size or score gate: they count for detection only.\r\n");
        sb.Append($"- Re-scoring agreement: {a.RescoreDisagreements} of {a.Probes.Count} probes differ from the pipeline's own best score (expected 0).\r\n");
        if (a.FusedProbes > 0)
            sb.Append($"- Track fusion (R4) was on: {a.FusedProbes} of {a.Probes.Count} probes were decided from a track's fused embedding and are scored with it ")
              .Append("(`pipeline_*` columns of `per-probe.csv` stay single-frame; `embeddings-*.bin` holds the single-frame embeddings).\r\n");
        sb.Append("\r\n");

        sb.Append($"## Operating point (threshold {F(a.Options.Threshold, 2)}, margin {F(a.Options.Margin, 2)})\r\n\r\n");
        sb.Append("| metric | value | trials | 95% interval |\r\n|---|---:|---:|---|\r\n");
        Line(sb, "Rank-1 (no threshold)", op.Rank1, op.Genuine.Trials, a.Rank1Interval);
        Line(sb, "FNIR (miss rate)", op.Fnir, op.Genuine.Trials, a.FnirInterval);
        Line(sb, "  of which returned as Unknown", Div(op.Genuine.Unknown, op.Genuine.Trials), op.Genuine.Trials, null);
        Line(sb, "  of which wrong identity", Div(op.Genuine.Wrong, op.Genuine.Trials), op.Genuine.Trials, null);
        Line(sb, "FPIR, never-enrolled subjects", Div(op.UnknownSubjectFalseMatches, op.UnknownSubjectTrials), op.UnknownSubjectTrials, a.FpirUnknownInterval);
        Line(sb, "FPIR, rotation", Div(op.RotationFalseMatches, op.RotationTrials), op.RotationTrials, null);
        sb.Append("\r\n");

        var enrolled = a.ClipOutcomes.Where(o => o.Kind == "enrolled").ToList();
        var unknown = a.ClipOutcomes.Where(o => o.Kind == "unknown").ToList();
        var groups = a.ClipOutcomes.Where(o => o.Kind == "group").ToList();
        sb.Append("## System outcome per clip (what the worker fired)\r\n\r\n");
        sb.Append($"- Enrolled-subject clips: {enrolled.Count}: correct {enrolled.Count(o => o.Outcome == "correct")}, wrong identity {enrolled.Count(o => o.Outcome == "wrong")}, ")
          .Append($"missed {enrolled.Count(o => o.Outcome.StartsWith("missed", StringComparison.Ordinal))}.\r\n");
        sb.Append($"- Never-enrolled clips: {unknown.Count}: false match {unknown.Count(o => o.Outcome == "false_match")}, Unknown event {unknown.Count(o => o.Outcome == "unknown_event")}, ")
          .Append($"no event {unknown.Count(o => o.Outcome == "no_event")}.\r\n");
        sb.Append($"- Group clips: {groups.Count}: identities recognised {groups.Sum(o => o.Recognised)} of {groups.Sum(o => o.SetSize)}, matches outside the clip's set {groups.Sum(o => o.OutOfSetMatches)}.\r\n");
        sb.Append($"- Time to first correct recognition (from the first face at or above MinFaceSizePx): median {F(EvalMetrics.Percentile(ttf, 0.5), 2)} s, ")
          .Append($"p90 {F(EvalMetrics.Percentile(ttf, 0.9), 2)} s, never {a.TimeToFirst.Count(t => t.FirstCorrectS == null)} of {a.TimeToFirst.Count} clips.\r\n");
        sb.Append($"- Errors while reading clips: {a.ClipOutcomes.Count(o => o.Kind == "error")}.\r\n\r\n");

        AppendKnownEvents(sb, a.Events, "## Known events (where the face was)");

        sb.Append("## 1:1 verification\r\n\r\n| FAR | threshold | TAR | 95% interval | note |\r\n|---|---:|---:|---|---|\r\n");
        foreach (var v in a.Verification)
            sb.Append($"| {v.Far.ToString("0e0", Inv)} | {F(v.Threshold)} | {F(v.Tar)} | {F(v.TarInterval.Low)} to {F(v.TarInterval.High)} | ")
              .Append(v.Insufficient ? "insufficient" : v.Indicative ? "indicative" : "").Append(" |\r\n");

        sb.Append("\r\n## Detection recall by face size\r\n\r\n| face px | expected frames | recall |\r\n|---|---:|---:|\r\n");
        foreach (var r in a.DetectionRecall)
            sb.Append($"| {r.Bucket} | {r.Expected} | {F(Div(r.Detected, r.Expected))} |\r\n");
        sb.Append("\r\nExpected frames lie between the first and last detection of a single-subject clip; missed frames take the size interpolated from their neighbours.\r\n");

        sb.Append("\r\n## Gallery-size stress (synthetic distractors)\r\n\r\n");
        if (a.Fit is { } fit)
        {
            sb.Append($"Cone fit: a = {F(fit.A, 2)}, d = {fit.D}, {fit.TemplatesPerIdentity} templates per identity, template noise {F(fit.TemplateSigma)}. ")
              .Append($"Impostor score mean/sd target {F(fit.TargetMean)}/{F(fit.TargetSd)}, fitted {F(fit.FittedMean)}/{F(fit.FittedSd)}, KS distance {F(fit.KsDistance)}. {a.StressNote}\r\n\r\n");
            sb.Append("| added identities | FPIR | FNIR | analytic FPIR |\r\n|---:|---:|---:|---:|\r\n");
            foreach (var s in a.Stress)
                sb.Append($"| {s.AddedIdentities} | {F(s.Fpir)} | {F(s.Fnir)} | {F(s.AnalyticFpir)} |\r\n");
        }
        else sb.Append(a.StressNote).Append("\r\n");

        sb.Append("\r\nBreak-downs by distance, angle, lighting, accessories, motion, camera, enrollment set and face size: `breakdown-*.csv`.\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// EVAL-1: the Known events in three lists: the clip subject's own
    /// recognitions, possible bystander matches (the same face place for most of
    /// the clip), and events naming someone outside the clip's subjects.
    /// </summary>
    internal static void AppendKnownEvents(StringBuilder sb, IReadOnlyList<EventRow> events, string heading, int maxRows = 50)
    {
        var known = events.Where(e => e.Event.Kind == "Known").ToList();
        sb.Append(heading).Append("\r\n\r\n");
        sb.Append($"A Known event whose face is at about the same place and size (centre within {F(FaceEvalAnalysis.SamePlaceCentreFaceWidths, 1)} face widths, ")
          .Append($"size within a factor {F(FaceEvalAnalysis.SamePlaceSizeFactor, 1)}) in at least {F(FaceEvalAnalysis.BystanderSamePlaceShare * 100, 0)} % of its clip's frames ")
          .Append("is listed as a possible bystander match, apart from the clip subject's own recognitions. Path: the event's face followed frame to frame ")
          .Append("(an approximation of the stabilizer's track, from detection boxes). `events.csv` lists every event.\r\n\r\n");
        foreach (var (title, assessment) in new[]
                 {
                     ("Clip subject's own recognitions", "clip_subject"),
                     ("Possible bystander matches", "possible_bystander"),
                     ("Events naming someone outside the clip's subjects", "other_identity")
                 })
        {
            var rows = known.Where(e => e.Assessment == assessment).ToList();
            sb.Append($"**{title}: {rows.Count}**\r\n\r\n");
            if (rows.Count == 0) continue;
            sb.Append("| clip | time (s) | person | score | fused frames | track | face px | path (s) | moved (face widths) | same place |\r\n")
              .Append("|---|---:|---|---:|---:|---|---:|---|---:|---:|\r\n");
            foreach (var e in rows.Take(maxRows))
            {
                string size = e.Event.Box is { } box ? Math.Min(box.Width, box.Height).ToString(Inv) : "";
                sb.Append($"| {e.Clip.ClipId} | {F(e.Event.VideoSeconds, 2)} | {e.PersonCode} | {F(e.Event.Similarity)} | {e.Event.FusedFrames} | ")
                  .Append($"{Track(e.Event.TrackId)} | {size} | {F(e.PathFromS, 2)} to {F(e.PathToS, 2)} | {F(e.PathMovedFaceWidths, 2)} | {F(e.SamePlaceShare, 3)} |\r\n");
            }
            if (rows.Count > maxRows) sb.Append($"\r\n... and {rows.Count - maxRows} more in `events.csv`.\r\n");
            sb.Append("\r\n");
        }
    }

    internal static string Track(Guid? track) => track is Guid g ? g.ToString("N")[..8] : "";

    private static void Line(StringBuilder sb, string name, double value, int trials, Interval? interval)
    {
        string ci = interval != null && !double.IsNaN(interval.Low)
            ? $"{F(interval.Low)} to {F(interval.High)} ({interval.Subjects} subjects)"
            : trials > 0 ? Wilson(value, trials) : "";
        sb.Append($"| {name} | {F(value)} | {trials} | {ci} |\r\n");
    }

    private static string Wilson(double rate, int trials)
    {
        var (low, high) = EvalMetrics.Wilson((int)Math.Round(rate * trials), trials);
        return $"{F(low)} to {F(high)} (Wilson)";
    }

    private static void AddRate(Csv csv, string name, int hits, int trials, int subjects, Interval? interval, string note)
    {
        var (low, high) = interval != null && !double.IsNaN(interval.Low)
            ? (interval.Low, interval.High) : EvalMetrics.Wilson(hits, trials);
        csv.Row(name, F(Div(hits, trials)), trials.ToString(Inv), subjects.ToString(Inv), F(low), F(high),
            interval != null && !double.IsNaN(interval.Low) ? "subject bootstrap" : "wilson", note);
    }

    private static void WriteEmbeddings(FaceEvalAnalysis a, string path)
    {
        var codes = a.PersonIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => a.PersonCodes[x.i]);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("CGEVAL1");
        var templates = a.Data.Templates;
        int dims = templates.Count > 0 ? templates[0].Embedding.Length : a.Probes.FirstOrDefault()?.Probe.Embedding?.Length ?? 0;
        writer.Write(dims);
        writer.Write(templates.Count);
        foreach (var t in templates)
        {
            writer.Write(codes.TryGetValue(t.PersonId, out var code) ? code : "");
            foreach (float v in t.Embedding) writer.Write(v);
        }
        writer.Write(a.Probes.Count);
        foreach (var p in a.Probes)
        {
            writer.Write(p.Clip.ClipId);
            writer.Write(p.SubjectCode);
            writer.Write(p.Probe.Sequence);
            writer.Write(p.Probe.FaceIndex);
            foreach (float v in p.Probe.Embedding!) writer.Write(v);
        }
    }

    public static string Safe(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text.Trim())
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-');
        string result = sb.ToString().Trim('-', '.');
        return result.Length == 0 ? "run" : result.Length > 40 ? result[..40] : result;
    }

    internal static double Div(int a, int b) => b == 0 ? double.NaN : (double)a / b;

    internal static string F(double? value, int digits = 4) =>
        value is not double v || double.IsNaN(v) ? "" : v.ToString("F" + digits, Inv);

    internal sealed class Csv
    {
        private readonly StringBuilder _sb = new();
        private readonly int _columns;

        public Csv(params string[] header)
        {
            _columns = header.Length;
            Row(header);
        }

        public void Row(params string[] values)
        {
            if (values.Length != _columns) throw new InvalidOperationException("CSV row width.");
            _sb.Append(string.Join(",", values.Select(EvalCsv.Escape))).Append("\r\n");
        }

        public void Write(string path) => File.WriteAllText(path, _sb.ToString(), new UTF8Encoding(false));
    }
}
