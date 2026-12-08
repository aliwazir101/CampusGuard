using CampusGuard.Infrastructure.AI;

namespace CampusGuard.VisionWorker.Evaluation;

public sealed class FaceEvalAnalysisOptions
{
    public double Threshold { get; init; } = 0.50;
    public double Margin { get; init; } = 0.05;
    public double ReviewThreshold { get; init; } = 0.42;
    public int MinFaceSizePx { get; init; } = 80;
    public double[] Margins { get; init; } = { 0, 0.03, 0.05, 0.08 };
    public int[] StressSizes { get; init; } = DistractorModel.DefaultSizes;
    public int StressMaxProbes { get; init; } = 2000;
    public int MinSubjectsPerCell { get; init; } = 5;
}

/// <summary>One probe used for scoring, with its truth and its factors.</summary>
public sealed record ProbeRow(
    EvalProbe Probe, EvalClip Clip, string SubjectCode, ScoredProbe Scored, string Distance, string Angle,
    FaceMatcher.TopTwo Rescored, string Decision);

public sealed record ClipOutcome(
    EvalClipRun Run, string Kind, string Outcome, int KnownEvents, int UnknownEvents, int ReviewEvents,
    int Tracks, int Recognised, int SetSize, int OutOfSetMatches,
    int LivenessChecked, int LivenessPassed);

public sealed record TimeToFirstRow(
    string ClipId, string SubjectCode, double? FirstAnyS, double? FirstGateS, double? FirstCorrectS,
    double? SecondsFromGate, double? SecondsFromAny, int? FramesFromGate);

/// <summary>
/// EVAL-1: one event the stabilizer fired, with where its face was. Boxes only,
/// never pixels. The path follows the event's face from frame to frame (see
/// FaceEvalAnalysis.BuildEventRows); SamePlaceShare is the share of the clip's
/// frames with a face at about the event face's place and size. A face that
/// stays at one place for most of the clip (a seated bystander) is flagged.
/// </summary>
public sealed record EventRow(
    EvalEvent Event, EvalClip Clip, string PersonCode, bool MatchesClipSubjects,
    double? PathFromS, double? PathToS, double? PathMovedPx, double? PathMovedFaceWidths, double? PathSizeRatio,
    double SamePlaceShare, bool PossibleBystander)
{
    /// <summary>Known events: clip_subject, possible_bystander or other_identity; empty for other kinds.</summary>
    public string Assessment => Event.Kind != "Known" ? ""
        : !MatchesClipSubjects ? "other_identity"
        : PossibleBystander ? "possible_bystander"
        : "clip_subject";
}

public sealed record RecallRow(string Bucket, int Expected, int Detected);

public sealed record BreakdownRow(
    string Factor, string Value, int Subjects, int Clips,
    int GenuineTrials, int Correct, int Rank1, int ImpostorTrials, int FalseMatches,
    int ClipTrials, int ClipCorrect, bool Insufficient);

/// <summary>
/// REC-1 R3: every figure of the report, computed from what the run
/// observed. Probe-level trials come from single-subject clips without
/// bystanders (the largest face of a frame is the subject); group clips are
/// scored by set; frames of one clip are not independent, so intervals
/// resample subjects.
/// </summary>
public sealed class FaceEvalAnalysis
{
    public static readonly string[] SizeBuckets = { "<40", "40-59", "60-79", "80-99", "100-149", "150+" };
    public static readonly string[] Factors = { "distance", "angle", "lighting", "accessories", "motion", "camera", "enroll_set", "face_size" };

    public required FaceEvalAnalysisOptions Options { get; init; }
    public required EvalRunData Data { get; init; }
    public int[] PersonIds { get; private set; } = Array.Empty<int>();
    public string[] PersonCodes { get; private set; } = Array.Empty<string>();
    public List<ProbeRow> Probes { get; } = new();
    public int ProbesNotReachingEmbedder { get; private set; }

    /// <summary>R4: scored probes the pipeline decided from a track's fused embedding.</summary>
    public int FusedProbes { get; private set; }
    public int RescoreDisagreements { get; private set; }
    public OperatingPointResult OperatingPoint { get; private set; } = null!;
    public Interval Rank1Interval { get; private set; } = null!;
    public Interval FnirInterval { get; private set; } = null!;
    public Interval FpirUnknownInterval { get; private set; } = null!;
    public List<OperatingPointResult> Sweep { get; } = new();
    public List<TarAtFar> Verification { get; } = new();
    public double PerComparisonFmr { get; private set; } = double.NaN;
    public List<ClipOutcome> ClipOutcomes { get; } = new();
    public List<TimeToFirstRow> TimeToFirst { get; } = new();

    /// <summary>EVAL-1: every event of every clip, with its face's place and path (bystanders or not).</summary>
    public List<EventRow> Events { get; } = new();
    public List<RecallRow> DetectionRecall { get; } = new();
    public List<BreakdownRow> Breakdowns { get; } = new();
    public DistractorFit? Fit { get; private set; }
    public List<StressPoint> Stress { get; } = new();
    public string StressNote { get; private set; } = "";

    public static FaceEvalAnalysis Compute(EvalRunData data, FaceEvalAnalysisOptions options)
    {
        var analysis = new FaceEvalAnalysis { Data = data, Options = options };
        analysis.Run();
        return analysis;
    }

    private void Run()
    {
        PersonIds = Data.Persons.Select(p => p.PersonId).ToArray();
        PersonCodes = Data.Persons.Select(p => p.SubjectCode).ToArray();
        var genuineHist = new Dictionary<string, (long[] G, long[] I)>(StringComparer.Ordinal);
        var identityImpostor = new List<double>();
        ScoreProbes(genuineHist, identityImpostor);

        var scored = Probes.Select(p => p.Scored).ToList();
        OperatingPoint = EvalMetrics.Evaluate(scored, PersonIds, Options.Threshold, Options.Margin, Options.ReviewThreshold);
        SubjectIntervals();

        for (int step = 20; step <= 90; step++)
            foreach (double margin in Options.Margins.Append(Options.Margin).Distinct().OrderBy(m => m))
                Sweep.Add(EvalMetrics.Evaluate(scored, PersonIds, step / 100.0, margin));

        var perSubject = genuineHist.Values.ToList();
        foreach (double far in new[] { 1e-3, 1e-4 })
            Verification.Add(EvalMetrics.TarAt(far, perSubject));
        PerComparisonFmr = Fmr(perSubject, Options.Threshold);

        Outcomes();
        Events.AddRange(BuildEventRows(Data.Recorder, Data.Clips.Select(c => c.Clip),
            Data.Persons.ToDictionary(p => p.PersonId, p => p.SubjectCode)));
        Recall();
        Breakdown();
        StressTest(identityImpostor);
    }

    // ------------------------------------------------------------------ probes

    private void ScoreProbes(Dictionary<string, (long[] G, long[] I)> histograms, List<double> identityImpostor)
    {
        var index = PersonIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var templates = Data.Templates.Where(t => index.ContainsKey(t.PersonId)).ToArray();
        var means = IdentityMeans(templates, index);
        var codeIndex = PersonCodes.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i, StringComparer.Ordinal);
        var unknownCodes = Data.Dataset.Subjects.Where(s => !s.Enrolled && !s.Withdrawn).Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
        var clips = Data.Clips.ToDictionary(c => c.Clip.ClipId, c => c.Clip, StringComparer.Ordinal);
        int sample = 0;

        foreach (var frame in Data.Recorder.Probes.GroupBy(p => (p.ClipId, p.Sequence)))
        {
            if (!clips.TryGetValue(frame.Key.ClipId, out var clip) || !clip.IsSingleSubject || clip.Bystanders) continue;
            string code = clip.Subjects[0];
            int truth = codeIndex.TryGetValue(code, out int t) ? t : -1;
            if (truth < 0 && !unknownCodes.Contains(code)) continue; // enrolled subject not in this gallery

            var probe = frame.OrderByDescending(p => p.FaceSizePx).ThenBy(p => p.FaceIndex).First();
            // R4: score what the decision was made from: the track's fused
            // embedding when the stabilizer used one, else the frame's own.
            if (probe.EffectiveEmbedding is not { } embedding) { ProbesNotReachingEmbedder++; continue; }
            if (probe.FusedFrames > 0) FusedProbes++;

            var personMax = new double[PersonIds.Length];
            Array.Fill(personMax, double.NaN);
            if (!histograms.TryGetValue(code, out var hist))
                histograms[code] = hist = (new long[EvalMetrics.HistogramBins], new long[EvalMetrics.HistogramBins]);
            foreach (var template in templates)
            {
                int i = index[template.PersonId];
                double score = OpenCvFaceGallery.Similarity(embedding, template.Embedding);
                if (double.IsNaN(personMax[i]) || score > personMax[i]) personMax[i] = score;
                if (i == truth) hist.G[EvalMetrics.Bin(score)]++;
                else hist.I[EvalMetrics.Bin(score)]++;
            }
            for (int i = 0; i < means.Length; i++)
                if (i != truth && means[i] != null && (sample++ % 7) == 0 && identityImpostor.Count < 200_000)
                    identityImpostor.Add(EvalMetrics.Dot(embedding, means[i]!));

            var scoredProbe = new ScoredProbe(code, clip.ClipId, truth, personMax);
            var top = EvalMetrics.TopTwo(personMax, PersonIds);
            if (probe.EffectiveSimilarity is double recorded && top.BestPersonId != null && Math.Abs(recorded - top.BestSimilarity) > 1e-4)
                RescoreDisagreements++;
            var decision = FaceMatcher.Decide(top, Options.Threshold, Options.Margin, Options.ReviewThreshold);
            string label = truth >= 0
                ? (!decision.IsMatch ? "unknown" : top.BestPersonId == PersonIds[truth] ? "correct" : "wrong")
                : (decision.IsMatch ? "false_match" : "rejected");
            var (distance, angle) = FactorsAt(clip, probe.VideoSeconds);
            Probes.Add(new ProbeRow(probe, clip, code, scoredProbe, distance, angle, top, label));
        }
    }

    private static float[]?[] IdentityMeans(Core.Domain.AI.GalleryTemplateVector[] templates, Dictionary<int, int> index)
    {
        var means = new float[]?[index.Count];
        foreach (var group in templates.GroupBy(t => t.PersonId))
        {
            var sum = new float[group.First().Embedding.Length];
            foreach (var t in group)
                for (int i = 0; i < sum.Length && i < t.Embedding.Length; i++) sum[i] += t.Embedding[i];
            means[index[group.Key]] = EvalMetrics.Normalize(sum);
        }
        return means;
    }

    private (string Distance, string Angle) FactorsAt(EvalClip clip, double seconds)
    {
        var segment = Data.Dataset.Segments.FirstOrDefault(s =>
            s.ClipId == clip.ClipId && seconds >= s.StartS && seconds < s.EndS);
        if (segment != null)
            return (Or(segment.DistanceM, clip.DistanceM), Or(segment.AngleDeg, clip.AngleDeg));

        int step = Math.Max(0, (int)Math.Floor(seconds / 8.0));
        switch (clip.Protocol)
        {
            case "ladder8":
            {
                string[] distances = { "8", "6", "4", "3", "2", "1" };
                return (step < distances.Length ? distances[step] : "", "0");
            }
            case "angles8@2m":
            case "angles8@4m":
            {
                string[] angles = { "0", "30", "30", "60", "60" };
                return (clip.Protocol.EndsWith("2m", StringComparison.Ordinal) ? "2" : "4", step < angles.Length ? angles[step] : "");
            }
            default:
                return (clip.DistanceM, clip.AngleDeg);
        }

        static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void SubjectIntervals()
    {
        var genuine = Probes.Where(p => p.Scored.IsEnrolled).GroupBy(p => p.SubjectCode).ToList();
        Rank1Interval = EvalMetrics.BootstrapSubjects(genuine
            .Select(g => (g.Count(p => p.Rescored.BestPersonId == PersonIds[p.Scored.TruthIndex]), g.Count())).ToList());
        FnirInterval = EvalMetrics.BootstrapSubjects(genuine
            .Select(g => (g.Count(p => p.Decision != "correct"), g.Count())).ToList());
        FpirUnknownInterval = EvalMetrics.BootstrapSubjects(Probes.Where(p => !p.Scored.IsEnrolled).GroupBy(p => p.SubjectCode)
            .Select(g => (g.Count(p => p.Decision == "false_match"), g.Count())).ToList());
    }

    private static double Fmr(IReadOnlyList<(long[] G, long[] I)> histograms, double threshold)
    {
        long total = 0, above = 0;
        int from = EvalMetrics.Bin(threshold);
        foreach (var (_, impostor) in histograms)
            for (int b = 0; b < impostor.Length; b++)
            {
                total += impostor[b];
                if (b >= from) above += impostor[b];
            }
        return total == 0 ? double.NaN : (double)above / total;
    }

    // ------------------------------------------------------------- clip level

    private void Outcomes()
    {
        var codeToId = Data.Persons.ToDictionary(p => p.SubjectCode, p => p.PersonId, StringComparer.Ordinal);
        var unknownCodes = Data.Dataset.Subjects.Where(s => !s.Enrolled).Select(s => s.Code).ToHashSet(StringComparer.Ordinal);

        foreach (var run in Data.Clips)
        {
            var clip = run.Clip;
            var events = Data.Recorder.Events.Where(e => e.ClipId == clip.ClipId).OrderBy(e => e.Sequence).ToList();
            var known = events.Where(e => e.Kind == "Known").ToList();
            int unknown = events.Count(e => e.Kind == "Unknown"), review = events.Count(e => e.Kind == "Review");
            int tracks = events.Select(e => e.TrackId).Where(t => t != null).Distinct().Count();
            // Access logs carry the wall clock: a clip's logs are those written while it played.
            var logs = Data.AccessLogs.Where(l => l.TimestampUtc >= run.WallStartUtc && l.TimestampUtc <= run.WallEndUtc).ToList();
            int checkedLive = logs.Count(l => l.LivenessScore != null), passed = logs.Count(l => l.LivenessScore != null && l.LivenessVerified);

            string kind, outcome;
            int recognised = 0, outOfSet = 0;
            var setIds = clip.Subjects.Where(codeToId.ContainsKey).Select(c => codeToId[c]).ToHashSet();
            if (!string.IsNullOrEmpty(run.Error)) { kind = "error"; outcome = "error"; }
            else if (clip.IsSingleSubject)
            {
                string code = clip.Subjects[0];
                if (codeToId.TryGetValue(code, out int id))
                {
                    kind = "enrolled";
                    outcome = known.Any(e => e.PersonId != id) ? "wrong"
                        : known.Any(e => e.PersonId == id) ? "correct"
                        : unknown > 0 ? "missed_unknown_event" : "missed_no_event";
                    recognised = known.Any(e => e.PersonId == id) ? 1 : 0;
                    outOfSet = known.Count(e => e.PersonId != id);
                    if (!clip.Bystanders) TimeToFirstFor(run, code, id, known);
                }
                else if (unknownCodes.Contains(code))
                {
                    kind = "unknown";
                    outcome = known.Count > 0 ? "false_match" : unknown > 0 ? "unknown_event" : "no_event";
                    outOfSet = known.Count;
                }
                else { kind = "not_in_gallery"; outcome = "excluded"; }
            }
            else
            {
                kind = "group";
                recognised = setIds.Count(id => known.Any(e => e.PersonId == id));
                outOfSet = known.Count(e => e.PersonId is not int pid || !setIds.Contains(pid));
                outcome = outOfSet > 0 ? "false_match" : recognised == setIds.Count ? "all_recognised" : "partial";
            }

            ClipOutcomes.Add(new ClipOutcome(run, kind, outcome, known.Count, unknown, review, tracks,
                recognised, clip.IsSingleSubject ? 1 : setIds.Count, outOfSet, checkedLive, passed));
        }
    }

    private void TimeToFirstFor(EvalClipRun run, string code, int id, List<EvalEvent> known)
    {
        string clipId = run.Clip.ClipId;
        var frames = Data.Recorder.Frames.Where(f => f.ClipId == clipId).OrderBy(f => f.Sequence).ToList();
        var any = frames.FirstOrDefault(f => f.MaxFaceSizePx > 0);
        var gate = frames.FirstOrDefault(f => f.MaxFaceSizePx >= Options.MinFaceSizePx);
        var first = known.Where(e => e.PersonId == id).OrderBy(e => e.Sequence).FirstOrDefault();
        double? fromGate = first != null && gate != null ? first.VideoSeconds - gate.VideoSeconds : null;
        double? fromAny = first != null && any != null ? first.VideoSeconds - any.VideoSeconds : null;
        int? count = first != null && gate != null
            ? frames.Count(f => f.Sequence >= gate.Sequence && f.Sequence <= first.Sequence) : null;
        TimeToFirst.Add(new TimeToFirstRow(clipId, code, any?.VideoSeconds, gate?.VideoSeconds, first?.VideoSeconds,
            fromGate, fromAny, count));
    }

    // -------------------------------------------------------- event list (EVAL-1)

    /// <summary>An event face at the same place in at least this share of its clip's frames is a possible bystander.</summary>
    public const double BystanderSamePlaceShare = 0.5;

    /// <summary>Same place: centre within this many widths of the event face ...</summary>
    public const double SamePlaceCentreFaceWidths = 0.5;

    /// <summary>... and a size within this factor of the event face's.</summary>
    public const double SamePlaceSizeFactor = 1.5;

    /// <summary>Path: the next frame's face is the nearest one within this many face widths and the size factor above.</summary>
    public const double PathStepFaceWidths = 1.0;

    /// <summary>Path: the face may be missing for at most this long before the path ends.</summary>
    public const double PathGapSeconds = 2.0;

    /// <summary>
    /// EVAL-1: every recorded event with its face's place. The path is the
    /// event's face followed frame by frame, backwards and forwards from the
    /// event (an approximation of the stabilizer's track built from detection
    /// boxes only). The same-place share counts the clip's frames with any face
    /// at about the event face's place and size, so a person who sits in view
    /// for the whole clip scores near 1 and a subject standing at one ladder
    /// mark scores about the share of the clip spent there.
    /// </summary>
    public static List<EventRow> BuildEventRows(EvalRecorder recorder, IEnumerable<EvalClip> clips, IReadOnlyDictionary<int, string> codes)
    {
        var rows = new List<EventRow>();
        var byId = clips.GroupBy(c => c.ClipId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var clipEvents in recorder.Events.GroupBy(e => e.ClipId, StringComparer.Ordinal))
        {
            if (!byId.TryGetValue(clipEvents.Key, out var clip)) continue;
            var frames = recorder.Frames.Where(f => f.ClipId == clip.ClipId).OrderBy(f => f.Sequence).ToList();
            var boxes = recorder.Probes
                .Where(p => p.ClipId == clip.ClipId && p.Box is { Width: > 0, Height: > 0 })
                .GroupBy(p => p.Sequence)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Box!).ToList());

            foreach (var e in clipEvents.OrderBy(e => e.Sequence))
            {
                string code = e.PersonId is int id && codes.TryGetValue(id, out var c) ? c : "";
                bool matches = e.Kind == "Known" && code.Length > 0 && clip.Subjects.Contains(code, StringComparer.Ordinal);
                if (e.Box is not { Width: > 0, Height: > 0 } box)
                {
                    rows.Add(new EventRow(e, clip, code, matches, null, null, null, null, null, double.NaN, false));
                    continue;
                }

                int samePlace = frames.Count(f => boxes.TryGetValue(f.Sequence, out var list) && list.Any(b => SamePlace(box, b)));
                double share = frames.Count == 0 ? double.NaN : (double)samePlace / frames.Count;
                var path = FollowFace(frames, boxes, e.Sequence, e.VideoSeconds, box);
                double minX = path.Min(p => CentreX(p.Box)), maxX = path.Max(p => CentreX(p.Box));
                double minY = path.Min(p => CentreY(p.Box)), maxY = path.Max(p => CentreY(p.Box));
                double moved = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY));
                double width = EvalMetrics.Percentile(path.Select(p => (double)p.Box.Width).OrderBy(w => w).ToArray(), 0.5);
                double sizeRatio = path.Max(p => Size(p.Box)) / path.Min(p => Size(p.Box));
                rows.Add(new EventRow(e, clip, code, matches, path.Min(p => p.Seconds), path.Max(p => p.Seconds),
                    moved, width > 0 ? moved / width : null, sizeRatio, share, share >= BystanderSamePlaceShare));
            }
        }
        return rows;
    }

    private static List<(double Seconds, Core.Domain.Common.FaceRect Box)> FollowFace(
        List<EvalFrameRecord> frames, Dictionary<long, List<Core.Domain.Common.FaceRect>> boxes, long sequence, double seconds,
        Core.Domain.Common.FaceRect start)
    {
        var path = new List<(double, Core.Domain.Common.FaceRect)> { (seconds, start) };
        int at = frames.FindIndex(f => f.Sequence == sequence);
        if (at < 0) return path;
        foreach (int step in new[] { -1, 1 })
        {
            var current = start;
            double lastSeen = frames[at].VideoSeconds;
            for (int i = at + step; i >= 0 && i < frames.Count; i += step)
            {
                var frame = frames[i];
                if (Math.Abs(frame.VideoSeconds - lastSeen) > PathGapSeconds) break;
                if (!boxes.TryGetValue(frame.Sequence, out var list)) continue;
                var next = list.Where(b => Near(current, b, PathStepFaceWidths)).OrderBy(b => Distance(current, b)).FirstOrDefault();
                if (next == null) continue;
                path.Add((frame.VideoSeconds, next));
                current = next;
                lastSeen = frame.VideoSeconds;
            }
        }
        return path;
    }

    private static bool SamePlace(Core.Domain.Common.FaceRect reference, Core.Domain.Common.FaceRect other) =>
        Near(reference, other, SamePlaceCentreFaceWidths);

    private static bool Near(Core.Domain.Common.FaceRect reference, Core.Domain.Common.FaceRect other, double faceWidths)
    {
        double a = Size(reference), b = Size(other);
        return a > 0 && b > 0 && Math.Max(a, b) / Math.Min(a, b) <= SamePlaceSizeFactor
               && Distance(reference, other) <= faceWidths * reference.Width;
    }

    private static double Distance(Core.Domain.Common.FaceRect a, Core.Domain.Common.FaceRect b)
    {
        double dx = CentreX(a) - CentreX(b), dy = CentreY(a) - CentreY(b);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double CentreX(Core.Domain.Common.FaceRect box) => box.X + box.Width / 2.0;
    private static double CentreY(Core.Domain.Common.FaceRect box) => box.Y + box.Height / 2.0;
    private static double Size(Core.Domain.Common.FaceRect box) => Math.Min(box.Width, box.Height);

    // -------------------------------------------------------- detection recall

    private void Recall()
    {
        var expected = new int[SizeBuckets.Length];
        var detected = new int[SizeBuckets.Length];
        foreach (var run in Data.Clips.Where(c => c.Clip.IsSingleSubject && !c.Clip.Bystanders && string.IsNullOrEmpty(c.Error)))
        {
            var frames = Data.Recorder.Frames.Where(f => f.ClipId == run.Clip.ClipId).OrderBy(f => f.Sequence).ToList();
            var hits = frames.Select((f, i) => (f, i)).Where(x => x.f.MaxFaceSizePx > 0).ToList();
            if (hits.Count == 0) continue;
            int start = hits[0].i, end = hits[^1].i;
            for (int i = start; i <= end; i++)
            {
                var frame = frames[i];
                double size = frame.MaxFaceSizePx;
                if (size <= 0)
                {
                    var before = hits.Last(h => h.i < i);
                    var after = hits.First(h => h.i > i);
                    double w = (double)(i - before.i) / (after.i - before.i);
                    size = before.f.MaxFaceSizePx + w * (after.f.MaxFaceSizePx - before.f.MaxFaceSizePx);
                }
                int bucket = Bucket(size);
                expected[bucket]++;
                if (frame.MaxFaceSizePx > 0) detected[bucket]++;
            }
        }
        for (int b = 0; b < SizeBuckets.Length; b++)
            DetectionRecall.Add(new RecallRow(SizeBuckets[b], expected[b], detected[b]));
    }

    public static int Bucket(double size) =>
        size < 40 ? 0 : size < 60 ? 1 : size < 80 ? 2 : size < 100 ? 3 : size < 150 ? 4 : 5;

    // --------------------------------------------------------------- breakdown

    private void Breakdown()
    {
        string sets = Data.EnrollSets.Count == 0 ? "all" : string.Join("+", Data.EnrollSets.OrderBy(s => s, StringComparer.Ordinal));
        var outcomesByClip = ClipOutcomes.ToDictionary(o => o.Run.Clip.ClipId, StringComparer.Ordinal);

        foreach (string factor in Factors)
        {
            Func<ProbeRow, string> probeValue = factor switch
            {
                "distance" => p => p.Distance,
                "angle" => p => p.Angle,
                "lighting" => p => p.Clip.Lighting,
                "accessories" => p => p.Clip.Accessories,
                "motion" => p => p.Clip.Motion,
                "camera" => p => p.Clip.CameraCode,
                "enroll_set" => _ => sets,
                _ => p => SizeBuckets[Bucket(p.Probe.FaceSizePx)]
            };
            Func<EvalClip, string?> clipValue = factor switch
            {
                "lighting" => c => c.Lighting,
                "accessories" => c => c.Accessories,
                "motion" => c => c.Motion,
                "camera" => c => c.CameraCode,
                "enroll_set" => _ => sets,
                "distance" => c => c.Protocol is "ladder8" ? null : c.DistanceM,
                "angle" => c => c.Protocol.StartsWith("angles", StringComparison.Ordinal) ? null : c.AngleDeg,
                _ => _ => null
            };

            var values = Probes.Select(probeValue)
                .Concat(ClipOutcomes.Select(o => clipValue(o.Run.Clip)).Where(v => v != null).Select(v => v!))
                .Select(v => string.IsNullOrWhiteSpace(v) ? "n/a" : v)
                .Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal);
            foreach (string value in values)
            {
                var rows = Probes.Where(p => Norm(probeValue(p)) == value).ToList();
                var genuine = rows.Where(p => p.Scored.IsEnrolled).ToList();
                var impostor = rows.Where(p => !p.Scored.IsEnrolled).ToList();
                var clips = ClipOutcomes.Where(o => o.Kind == "enrolled" && Norm(clipValue(o.Run.Clip)) == value).ToList();
                int subjects = rows.Select(p => p.SubjectCode).Concat(clips.Select(c => c.Run.Clip.Subjects[0])).Distinct().Count();
                int clipCount = rows.Select(p => p.Clip.ClipId).Concat(clips.Select(c => c.Run.Clip.ClipId)).Distinct().Count();
                Breakdowns.Add(new BreakdownRow(factor, value, subjects, clipCount,
                    genuine.Count, genuine.Count(p => p.Decision == "correct"),
                    genuine.Count(p => p.Rescored.BestPersonId == PersonIds[p.Scored.TruthIndex]),
                    impostor.Count, impostor.Count(p => p.Decision == "false_match"),
                    clips.Count, clips.Count(c => c.Outcome == "correct"),
                    subjects < Options.MinSubjectsPerCell));
            }
        }

        static string Norm(string? v) => string.IsNullOrWhiteSpace(v) ? "n/a" : v;
    }

    // ------------------------------------------------------------------ stress

    private void StressTest(List<double> identityImpostor)
    {
        var eligible = Probes.Where(p => p.Probe.EffectiveEmbedding != null).ToList();
        if (eligible.Count == 0 || PersonIds.Length < 2)
        {
            StressNote = "Not run: needs at least two enrolled identities and one scored probe.";
            return;
        }

        var index = PersonIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var means = IdentityMeans(Data.Templates.ToArray(), index).Where(m => m != null).Select(m => m!).ToList();
        var same = new List<double>();
        foreach (var group in Data.Templates.GroupBy(t => t.PersonId))
        {
            var list = group.ToList();
            for (int a = 0; a < list.Count; a++)
                for (int b = a + 1; b < list.Count; b++)
                    same.Add(EvalMetrics.Dot(list[a].Embedding, list[b].Embedding));
        }
        double sameMean = same.Count > 0 ? same.Average() : 0.7;
        int perIdentity = (int)Math.Round(EvalMetrics.Median(Data.Templates.GroupBy(t => t.PersonId).Select(g => (double)g.Count())));

        int step = Math.Max(1, (int)Math.Ceiling(eligible.Count / (double)Math.Max(1, Options.StressMaxProbes)));
        var chosen = eligible.Where((_, i) => i % step == 0).ToList();
        var model = DistractorModel.Create(means, chosen.Select(p => p.Probe.EffectiveEmbedding!).ToList(),
            identityImpostor.ToArray(), sameMean, Math.Max(1, perIdentity));
        if (model == null)
        {
            StressNote = "Not run: not enough impostor scores to fit the distractor model.";
            return;
        }

        Fit = model.Fit;
        Stress.AddRange(model.Stress(chosen.Select(p => p.Scored).ToList(), chosen.Select(p => p.Probe.EffectiveEmbedding!).ToList(),
            PersonIds, Options.Threshold, Options.Margin, PerComparisonFmr, Options.StressSizes));
        StressNote = (same.Count == 0 ? "No person has two templates: template spread assumed 0.70. " : "") +
                     $"{chosen.Count} of {eligible.Count} probes re-scored.";
    }
}
