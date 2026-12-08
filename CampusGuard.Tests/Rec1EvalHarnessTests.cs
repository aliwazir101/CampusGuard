using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.Evaluation;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.VisionWorker.Plates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.Tests;

/// <summary>
/// EVAL-1: the harness tests run the real CameraWorker (and once the real models)
/// on their own, never alongside the timing-sensitive RecognitionFailureTests.
/// </summary>
[CollectionDefinition("Rec1EvalHarness", DisableParallelization = true)]
public sealed class Rec1EvalHarnessCollection { }

/// <summary>
/// REC-1 R3: the evaluation harness through the REAL CameraWorker offline entry.
/// No real faces anywhere: drawn coloured squares stand in for faces, and a fake
/// detector, aligner and embedder turn a square's colour into a known embedding,
/// so every expected figure can be worked out by hand. One test runs the real
/// models on synthetic frames (they find no face).
/// </summary>
[Collection("Rec1EvalHarness")]
public sealed class Rec1EvalHarnessTests
{
    private static readonly DateTime Start = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    private const int Dims = 8;

    // Square colour code per subject. Templates: S01 e0, S02 e1, S03 e2.
    private static readonly Dictionary<string, int> Codes = new()
    {
        ["S01"] = 1, ["S02"] = 2, ["S03"] = 3, ["U01"] = 4, ["U02"] = 5, ["S04"] = 6
    };

    private static float[] E(int i) { var v = new float[Dims]; v[i] = 1; return v; }

    private static float[] Mix(int a, double wa, int b) =>
        EvalMetrics.Normalize(E(a).Zip(E(b), (x, y) => (float)(wa * x + Math.Sqrt(1 - wa * wa) * y)).ToArray());

    // Probe embedding per colour code: S01 1.0 to its template, S02 0.8, S03 0.45
    // (below 0.50), U01 0.70 to S01 (a false match), U02 and S04 orthogonal.
    private static readonly Dictionary<int, float[]> Probe = new()
    {
        [1] = E(0), [2] = Mix(1, 0.8, 4), [3] = Mix(2, 0.45, 5), [4] = Mix(0, 0.7, 6), [5] = E(7), [6] = E(3)
    };

    // --------------------------------------------------------------- tests

    [Fact]
    public async Task SyntheticWorld_ThroughTheRealWorker_ReproducesTheKnownFigures()
    {
        using var world = new World();
        var data = await world.RunSessionAsync();

        Assert.Equal(new[] { "S01", "S02", "S03" }, data.Persons.Select(p => p.SubjectCode));
        Assert.Equal(new[] { "S04" }, data.NotInGallery);              // its photo has no usable "face"
        Assert.Equal(3, data.Templates.Count);
        Assert.Equal(6, data.Clips.Count);
        Assert.All(data.Clips, c => Assert.Equal(5, c.Frames));
        Assert.All(data.Clips, c => Assert.Equal("", c.Error));

        var analysis = FaceEvalAnalysis.Compute(data, new FaceEvalAnalysisOptions
        {
            Threshold = 0.50, Margin = 0.05, ReviewThreshold = 0.42, MinFaceSizePx = 80, StressSizes = new[] { 0, 10 }
        });

        var op = analysis.OperatingPoint;
        Assert.Equal(new GenuineCounts(12, 8, 4, 0, 12), op.Genuine);    // S03's four probes are misses
        Assert.Equal(4.0 / 12.0, op.Fnir, 10);
        Assert.Equal(1.0, op.Rank1, 10);
        Assert.Equal((8, 4), (op.UnknownSubjectTrials, op.UnknownSubjectFalseMatches)); // U01 matches S01
        Assert.Equal((12, 0), (op.RotationTrials, op.RotationFalseMatches));
        Assert.Equal(5, analysis.ProbesNotReachingEmbedder);           // the 60 px first frame of each clip
        Assert.Equal(0, analysis.RescoreDisagreements);

        string Outcome(string subject) => analysis.ClipOutcomes.Single(o => o.Run.Clip.Subjects[0] == subject).Outcome;
        Assert.Equal("correct", Outcome("S01"));
        Assert.Equal("correct", Outcome("S02"));
        Assert.StartsWith("missed", Outcome("S03"));
        Assert.Equal("false_match", Outcome("U01"));
        Assert.NotEqual("false_match", Outcome("U02"));
        Assert.Equal("excluded", Outcome("S04"));

        var s01 = analysis.TimeToFirst.Single(t => t.SubjectCode == "S01");
        Assert.Equal(0.15, s01.SecondsFromGate!.Value, 6);              // first 120 px frame at 0.15 s, event at 0.30 s
        Assert.Equal(0.30, s01.SecondsFromAny!.Value, 6);
        Assert.Equal(2, s01.FramesFromGate);                            // KnownConfirmFrames = 2
        Assert.Null(analysis.TimeToFirst.Single(t => t.SubjectCode == "S03").FirstCorrectS);

        var recall = analysis.DetectionRecall.ToDictionary(r => r.Bucket);
        Assert.Equal((6, 6), (recall["60-79"].Expected, recall["60-79"].Detected));     // six single-subject clips
        Assert.Equal((24, 24), (recall["100-149"].Expected, recall["100-149"].Detected));

        string report = Path.Combine(world.Root, "report");
        FaceEvalReport.Write(analysis, report, "synthetic", "# Synthetic self-test");
        foreach (string file in FaceEvalReport.Files.Append("breakdown-lighting.csv").Append("embeddings-synthetic.bin"))
            Assert.True(File.Exists(Path.Combine(report, file)), file);
        var summary = File.ReadAllLines(Path.Combine(report, "summary.csv"));
        Assert.Contains(summary, l => l.StartsWith("fnir,0.3333,12,3,", StringComparison.Ordinal));
        Assert.Contains(summary, l => l.StartsWith("fpir_unknown_subjects,0.5000,8,2,", StringComparison.Ordinal));
        Assert.Equal(21, File.ReadAllLines(Path.Combine(report, "per-probe.csv")).Length); // header + 20 probes
        Assert.DoesNotContain("person-", File.ReadAllText(Path.Combine(report, "per-probe.csv")));

        // EVAL-1: the event list. Every square sits still, so each Known event's face is at
        // the same place in four of its clip's five frames (the 60 px first frame differs
        // in size) and is flagged; U01's event names S01, outside its clip.
        var known = analysis.Events.Where(e => e.Event.Kind == "Known").ToList();
        Assert.Equal(3, known.Count);
        var s01Event = known.Single(e => e.Clip.Subjects[0] == "S01");
        Assert.Equal(("S01", true, 3L), (s01Event.PersonCode, s01Event.MatchesClipSubjects, s01Event.Event.Sequence));
        Assert.NotNull(s01Event.Event.TrackId);
        Assert.InRange(s01Event.Event.Box!.Width, 116, 124);
        Assert.Equal(0.8, s01Event.SamePlaceShare, 6);
        Assert.Equal("possible_bystander", s01Event.Assessment);
        Assert.Equal((0.15, 0.60), (Math.Round(s01Event.PathFromS!.Value, 6), Math.Round(s01Event.PathToS!.Value, 6)));
        Assert.Equal((0.0, 1.0), (s01Event.PathMovedPx!.Value, s01Event.PathSizeRatio!.Value));
        Assert.Equal("other_identity", known.Single(e => e.Clip.Subjects[0] == "U01").Assessment);

        var events = File.ReadAllLines(Path.Combine(report, "events.csv"));
        Assert.StartsWith("clip_id,sequence,video_s,kind,person,assessment,similarity,fused_frames,track,face_x,", events[0]);
        Assert.EndsWith(",same_place_share,possible_bystander", events[0]);
        Assert.Equal(analysis.Events.Count + 1, events.Length);
        Assert.Contains(events, l => l.StartsWith("GATE_S01_day_C1,3,0.300,Known,S01,possible_bystander,", StringComparison.Ordinal));
        string markdown = File.ReadAllText(Path.Combine(report, "report.md"));
        Assert.Contains("**Clip subject's own recognitions: 0**", markdown);
        Assert.Contains("**Possible bystander matches: 2**", markdown);                 // S01 and S02
        Assert.Contains("**Events naming someone outside the clip's subjects: 1**", markdown); // U01 as S01
    }

    [Fact]
    public async Task Probe_IsNeutral_SameCommandsEventsAndDecodes()
    {
        using var without = new World();
        using var with = new World();
        await without.PlayAsync(probe: null);
        var recorder = new EvalRecorder();
        await with.PlayAsync(recorder);

        Assert.NotEmpty(without.Mediator.Commands);
        Assert.Equal(without.Mediator.Commands, with.Mediator.Commands);
        Assert.Equal(without.DecodeCalls, with.DecodeCalls);
        Assert.Equal(without.Detector.Calls, with.Detector.Calls);
        Assert.Equal(without.Embedder.Calls, with.Embedder.Calls);
        // Access logs carry the wall clock (not the frame's simulated time), so they are compared in order.
        var logsWithout = without.WrittenAccessLogs();
        Assert.NotEmpty(logsWithout);
        Assert.Equal(logsWithout.Select(l => (l.PersonId, l.IsMatch, l.Similarity)),
            with.WrittenAccessLogs().Select(l => (l.PersonId, l.IsMatch, l.Similarity)));
        Assert.Equal(3, recorder.Events.Count(e => e.Kind == "Known"));       // S01, S02 and U01 (as S01)
        Assert.Equal(3, with.Mediator.Commands.Count(c => c.Contains("IsMatch = True", StringComparison.Ordinal)));
        Assert.Contains(recorder.Probes, p => p.Embedding != null && p.Sharpness != null);
        // EVAL-1: every face and every event carries its detection box (coordinates only).
        Assert.All(recorder.Probes, p => Assert.True(p.Box is { Width: > 0, Height: > 0 }));
        Assert.All(recorder.Events, e => Assert.True(e.Box is { Width: > 0, Height: > 0 }));
    }

    [Fact]
    public async Task RealModels_OnSyntheticFrames_FindNoFace_AndWriteAnEmptyValidReport()
    {
        using var world = new World(realModels: true);
        var data = await world.RunSessionAsync(clipFromVideo: true);

        Assert.Empty(data.Persons);                     // no photo holds a face
        Assert.Contains("S01", data.NotInGallery);
        Assert.All(data.Clips, c => Assert.InRange(c.Frames, 10, 16)); // 2 s at 10 fps, taken every 150 ms
        Assert.All(data.Clips, c => Assert.Equal("", c.Error));
        Assert.Empty(data.Recorder.Probes);
        var seconds = data.Recorder.Frames.Where(f => f.ClipId == data.Clips[0].Clip.ClipId).Select(f => f.VideoSeconds).ToList();
        Assert.Equal(seconds.OrderBy(s => s), seconds);

        var analysis = FaceEvalAnalysis.Compute(data, new FaceEvalAnalysisOptions());
        Assert.Empty(analysis.Probes);
        Assert.Equal(0, analysis.OperatingPoint.Genuine.Trials);
        Assert.Empty(analysis.Stress);

        string report = Path.Combine(world.Root, "report");
        FaceEvalReport.Write(analysis, report, ModelName(), "# Empty run");
        foreach (string file in FaceEvalReport.Files)
            Assert.True(File.Exists(Path.Combine(report, file)), file);
        Assert.Single(File.ReadAllLines(Path.Combine(report, "per-probe.csv"))); // header only
        Assert.Equal(1 + data.Clips.Count, File.ReadAllLines(Path.Combine(report, "per-clip.csv")).Length);
    }

    // R3 looked access logs up by the clips' simulated time, but the handler
    // stamps them with the wall clock: the liveness figures were always empty.
    [Fact]
    public async Task Liveness_IsCountedPerClip_FromTheLogsWrittenWhileTheClipPlayed()
    {
        using var world = new World(configure: s => { s.LivenessEnabled = true; s.LivenessMinFacePx = 80; }, liveness: new PassingLiveness());
        var data = await world.RunSessionAsync();
        Assert.All(data.Clips, c => Assert.True(c.WallEndUtc >= c.WallStartUtc && c.WallStartUtc > Start.AddDays(1)));

        var analysis = FaceEvalAnalysis.Compute(data, new FaceEvalAnalysisOptions
        {
            Threshold = 0.50, Margin = 0.05, ReviewThreshold = 0.42, MinFaceSizePx = 80, StressSizes = new[] { 0, 10 }
        });
        ClipOutcome Of(string subject) => analysis.ClipOutcomes.Single(o => o.Run.Clip.Subjects[0] == subject);
        Assert.Equal((1, 1), (Of("S01").LivenessChecked, Of("S01").LivenessPassed));   // its one known event
        Assert.Equal((1, 1), (Of("S02").LivenessChecked, Of("S02").LivenessPassed));
        Assert.True(analysis.ClipOutcomes.Sum(o => o.LivenessChecked) >= 3);           // U01-as-S01 as well
        Assert.Equal(data.AccessLogs.Count(l => l.LivenessScore != null), analysis.ClipOutcomes.Sum(o => o.LivenessChecked)); // none lost, none counted twice
    }

    private static string ModelName() => FaceEvalRunner.ModelLabel;

    // REC-1 R4. S03's probes score 0.45 against its template, each with its own
    // noise direction: alone they miss; three of them average to 0.6576 and four
    // to 0.7098. Everyone else's probe is the same vector in every frame, so
    // fusing changes nothing for them.
    [Fact]
    public async Task FusionComparison_OffThenOn_OnOneGallery_ReportsBothPassesSideBySide()
    {
        using var world = new World(noisyS03: true);
        var passes = await world.RunFusionPassesAsync();

        Assert.Equal(2, passes.Count);
        Assert.False(world.Settings.TrackFusionEnabled);                 // put back after the passes
        Assert.Equal(2, world.GalleryLoads);                             // one enrolment (load, drop S04, load), not one per pass
        Assert.Equal(passes[0].Persons, passes[1].Persons);
        Assert.Equal(passes[0].Templates.Count, passes[1].Templates.Count);
        Assert.All(passes, p => Assert.All(p.Clips, c => Assert.Equal((5, ""), (c.Frames, c.Error))));
        Assert.True(passes[1].Clips.Min(c => c.StartUtc) > passes[0].Clips.Max(c => c.EndUtc).AddHours(1)); // its own stretch of time
        // Each pass holds its own access logs (found by wall clock): S01, S02 and U01-as-S01; with fusion S03 too.
        Assert.Equal((3, 4), (passes[0].AccessLogs.Count(l => l.IsMatch), passes[1].AccessLogs.Count(l => l.IsMatch)));

        var options = new FaceEvalAnalysisOptions
        {
            Threshold = 0.50, Margin = 0.05, ReviewThreshold = 0.42, MinFaceSizePx = 80, StressSizes = new[] { 0, 10 }
        };
        var off = FaceEvalAnalysis.Compute(passes[0], options);
        var on = FaceEvalAnalysis.Compute(passes[1], options);

        // Off: the figures of the plain run.
        Assert.Equal(new GenuineCounts(12, 8, 4, 0, 12), off.OperatingPoint.Genuine);
        Assert.Equal(0, off.FusedProbes);
        Assert.All(passes[0].Recorder.Probes, p => { Assert.Equal(0, p.FusedFrames); Assert.Null(p.FusedEmbedding); });
        Assert.StartsWith("missed", off.ClipOutcomes.Single(o => o.Run.Clip.Subjects[0] == "S03").Outcome);
        Assert.Null(off.TimeToFirst.Single(t => t.SubjectCode == "S03").FirstCorrectS);

        // On: S03's third and fourth frames at the gate are decided from the fused embedding.
        Assert.Equal(new GenuineCounts(12, 10, 2, 0, 12), on.OperatingPoint.Genuine);
        Assert.Equal(10, on.FusedProbes);                                // frames 3 and 4 of five scored clips
        Assert.Equal("correct", on.ClipOutcomes.Single(o => o.Run.Clip.Subjects[0] == "S03").Outcome);
        var s03 = on.TimeToFirst.Single(t => t.SubjectCode == "S03");
        Assert.Equal(0.45, s03.SecondsFromGate!.Value, 6);               // gate frame 0.15 s, event on the fourth frame at 0.60 s
        Assert.Equal(4, s03.FramesFromGate);
        var fused = on.Probes.Where(p => p.SubjectCode == "S03").OrderBy(p => p.Probe.Sequence).Select(p => (p.Probe.FusedFrames, p.Decision)).ToList();
        Assert.Equal(new[] { (0, "unknown"), (0, "unknown"), (3, "correct"), (4, "correct") }, fused);

        // What fusion must not change here.
        foreach (var analysis in new[] { off, on })
        {
            Assert.Equal((8, 4), (analysis.OperatingPoint.UnknownSubjectTrials, analysis.OperatingPoint.UnknownSubjectFalseMatches));
            Assert.Equal(1.0, analysis.OperatingPoint.Rank1, 10);
            Assert.Equal(0, analysis.RescoreDisagreements);              // the re-score of a fused probe agrees with the pipeline
            Assert.Equal(0.15, analysis.TimeToFirst.Single(t => t.SubjectCode == "S01").SecondsFromGate!.Value, 6);
            Assert.Equal("false_match", analysis.ClipOutcomes.Single(o => o.Run.Clip.Subjects[0] == "U01").Outcome);
        }

        var comparison = FaceEvalComparison.Compute("fusion off", off, "fusion on", on);
        Assert.Equal((12, 0.75), (comparison.GenuineA.Count, Math.Round(comparison.GenuineA.Mean, 6)));
        Assert.Equal((4 + 3.2 + 0.45 + 0.45 + 0.657560 + 0.709851) / 12, comparison.GenuineB.Mean, 4);
        Assert.Equal(0.45, comparison.GenuineA.P05, 4);
        Assert.Equal((20, 0.70), (comparison.ImpostorA.Count, Math.Round(comparison.ImpostorA.Max, 4)));
        Assert.Equal(0.70, comparison.ImpostorB.Max, 4);                 // U01 against S01, unchanged
        Assert.Equal(new[] { "GATE_S03_day_C1" }, comparison.RecognisedOnlyInB);
        Assert.Empty(comparison.RecognisedOnlyInA);
        Assert.Equal((2, 0.0), (comparison.RecognisedInBoth, comparison.PairedMedianSeconds));
        var fnir = comparison.Rows.Single(r => r.Metric == "fnir");
        Assert.Equal((4.0 / 12, 2.0 / 12), (fnir.A, fnir.B));
        Assert.Equal(-2.0 / 12, fnir.Change, 10);
        var fpir = comparison.Rows.Single(r => r.Metric == "fpir_unknown_subjects");
        Assert.Equal((0.5, 0.5, 0.0), (fpir.A, fpir.B, fpir.Change));

        string folder = Path.Combine(world.Root, "report");
        FaceEvalReport.Write(off, Path.Combine(folder, FaceEvalRunner.FusionOffFolder), "synthetic", "# Off");
        FaceEvalReport.Write(on, Path.Combine(folder, FaceEvalRunner.FusionOnFolder), "synthetic", "# On");
        comparison.Write(folder, "# Track fusion comparison: synthetic");
        foreach (string file in FaceEvalComparison.Files)
            Assert.True(File.Exists(Path.Combine(folder, file)), file);
        var csv = File.ReadAllLines(Path.Combine(folder, "comparison.csv"));
        Assert.StartsWith("metric,fusion_off,fusion_on,change,", csv[0]);
        Assert.Contains(csv, l => l.StartsWith("fnir,0.3333,0.1667,-0.1667,12,12,", StringComparison.Ordinal));
        Assert.Contains(csv, l => l.StartsWith("fused_probes,0.0000,0.5000,0.5000,20,20,", StringComparison.Ordinal));
        Assert.Contains(csv, l => l.StartsWith("time_to_first_recognised,0.6667,1.0000,", StringComparison.Ordinal));
        string markdown = File.ReadAllText(Path.Combine(folder, "comparison.md"));
        Assert.Contains("| FNIR (miss rate) | 0.3333 | 0.1667 | -0.1667 | 12 |", markdown);
        Assert.Contains("Recognised only with fusion on: 1 (GATE_S03_day_C1)", markdown);
        Assert.Contains("## Known events with fusion off", markdown);
        Assert.Contains("## Known events with fusion on", markdown);
        Assert.DoesNotContain("person-", markdown);
        foreach (string pass in new[] { FaceEvalRunner.FusionOffFolder, FaceEvalRunner.FusionOnFolder })
            Assert.True(File.Exists(Path.Combine(folder, pass, "events.csv")), pass);
        var perProbe = File.ReadAllLines(Path.Combine(folder, FaceEvalRunner.FusionOnFolder, "per-probe.csv"));
        Assert.EndsWith(",fused_frames", perProbe[0]);
        Assert.Equal(10, perProbe.Skip(1).Count(l => !l.EndsWith(",0", StringComparison.Ordinal)));
        Assert.Contains(File.ReadAllLines(Path.Combine(folder, FaceEvalRunner.FusionOnFolder, "summary.csv")),
            l => l.StartsWith("fused_probes,0.5000,20,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FusionOn_ThroughTheRealWorker_FiresTheWeakSubjectOnce_AndKeepsEverythingElse()
    {
        using var off = new World(noisyS03: true);
        using var on = new World(noisyS03: true, configure: s => s.TrackFusionEnabled = true);
        var offRecorder = new EvalRecorder();
        var onRecorder = new EvalRecorder();
        await off.PlayAsync(offRecorder);
        await on.PlayAsync(onRecorder);

        static List<(string, int?)> Known(EvalRecorder r) => r.Events.Where(e => e.Kind == "Known").Select(e => (e.ClipId, e.PersonId)).ToList();
        Assert.Equal(3, Known(offRecorder).Count);                       // S01, S02 and U01 (as S01)
        Assert.Equal(4, Known(onRecorder).Count);                        // plus S03, once
        Assert.Equal(Known(offRecorder), Known(onRecorder).Where(e => e.Item1 != "clip3"));
        Assert.Single(Known(onRecorder), e => e.Item1 == "clip3");
        Assert.Equal(off.Embedder.Calls, on.Embedder.Calls);             // fusion embeds nothing twice
        Assert.Equal(off.DecodeCalls, on.DecodeCalls);
        Assert.Equal(4, on.Mediator.Commands.Count(c => c.Contains("IsMatch = True", StringComparison.Ordinal)));
        var match = on.WrittenAccessLogs().Where(l => l.IsMatch).ToList();
        Assert.Equal(4, match.Count);
        Assert.Contains(match, l => Math.Abs(l.Similarity - 0.7098) < 0.001); // the access log carries the fused score
    }

    // EVAL-1. A seated bystander's face stays at about (1000, 400) for the whole clip
    // with a little head movement; the subject walks across the frame and grows, and is
    // not detected for three frames. Events are hand-built: the list only reads boxes.
    [Fact]
    public void EventList_FlagsAFaceThatStaysInPlace_AndFollowsAMovingOne()
    {
        const string clipId = "GATE_S01_day_C1";
        var clip = new EvalClip(clipId, $"clips/GATE/{clipId}.mkv", "GATE", new[] { "S01" }, "walk", "8-1", "0", "day", "none", "walk",
            1, true, "2026-12-08", "");
        var recorder = new EvalRecorder();
        for (int i = 0; i < 40; i++)
        {
            double seconds = i * 0.15;
            recorder.Frames.Add(new EvalFrameRecord(clipId, i + 1, seconds, 2, 80 + i, "None"));
            recorder.Probes.Add(Face(clipId, i + 1, seconds, 0, new FaceRect(1000 + i % 2 * 3, 400, 60, 60)));
            if (i is < 25 or > 27)
                recorder.Probes.Add(Face(clipId, i + 1, seconds, 1, new FaceRect(200 + 10 * i, 300, 80 + i, 80 + i)));
        }
        Guid subjectTrack = Guid.NewGuid(), bystanderTrack = Guid.NewGuid();
        recorder.Events.Add(new EvalEvent(clipId, 21, 3.0, "Known", 7, 0.61, subjectTrack, new FaceRect(400, 300, 100, 100)));
        recorder.Events.Add(new EvalEvent(clipId, 31, 4.5, "Known", 7, 0.58, bystanderTrack, new FaceRect(1000, 400, 60, 60), FusedFrames: 3));
        recorder.Events.Add(new EvalEvent(clipId, 35, 5.1, "Known", 8, 0.57, bystanderTrack, new FaceRect(1003, 400, 60, 60)));
        recorder.Events.Add(new EvalEvent(clipId, 36, 5.25, "Unknown", null, 0.30, Guid.NewGuid()));

        var rows = FaceEvalAnalysis.BuildEventRows(recorder, new[] { clip }, new Dictionary<int, string> { [7] = "S01", [8] = "S02" });

        Assert.Equal(4, rows.Count);
        var subject = rows[0];                                           // the walking subject
        Assert.Equal(("S01", "clip_subject", false), (subject.PersonCode, subject.Assessment, subject.PossibleBystander));
        Assert.Equal(9 / 40.0, subject.SamePlaceShare, 6);               // within half a face width for frames 17 to 25 only
        Assert.Equal((0.0, 5.85), (Math.Round(subject.PathFromS!.Value, 6), Math.Round(subject.PathToS!.Value, 6))); // the gap is bridged
        Assert.InRange(subject.PathMovedPx!.Value, 400, 420);
        Assert.InRange(subject.PathMovedFaceWidths!.Value, 3.5, 5.0);
        Assert.Equal(119 / 80.0, subject.PathSizeRatio!.Value, 6);

        var bystander = rows[1];                                         // named S01, never moves
        Assert.Equal(("S01", "possible_bystander", true, 3), (bystander.PersonCode, bystander.Assessment, bystander.PossibleBystander, bystander.Event.FusedFrames));
        Assert.Equal(1.0, bystander.SamePlaceShare, 6);
        Assert.Equal((0.0, 5.85), (Math.Round(bystander.PathFromS!.Value, 6), Math.Round(bystander.PathToS!.Value, 6)));
        Assert.Equal((3.0, 1.0), (bystander.PathMovedPx!.Value, bystander.PathSizeRatio!.Value));

        Assert.Equal(("S02", "other_identity", true), (rows[2].PersonCode, rows[2].Assessment, rows[2].PossibleBystander));
        Assert.Equal(("Unknown", "", false), (rows[3].Event.Kind, rows[3].Assessment, rows[3].PossibleBystander)); // no box: no place
        Assert.True(double.IsNaN(rows[3].SamePlaceShare));
        Assert.Null(rows[3].PathFromS);
    }

    private static EvalProbe Face(string clipId, long sequence, double seconds, int index, FaceRect box) =>
        new(clipId, sequence, seconds, index, Math.Min(box.Width, box.Height), 0.9, false, "BelowGate",
            null, null, null, null, null, Box: box);

    [Fact]
    public void Manifest_GoodDataset_IsValid_AndCountsEverything()
    {
        using var world = new World();
        var dataset = EvalDataset.Load(world.DatasetRoot);
        Assert.True(dataset.IsValid, string.Join(" | ", dataset.Errors));
        Assert.Equal(6, dataset.Subjects.Count);
        Assert.Equal(4, dataset.Enroll.Count);
        Assert.Equal(6, dataset.Clips.Count);
        Assert.Empty(dataset.FilesToDelete);
    }

    [Fact]
    public void Manifest_BadRows_AreErrors_WithTheirLine()
    {
        using var world = new World();
        File.AppendAllText(Path.Combine(world.DatasetRoot, "subjects.csv"),
            "X01,yes,C9,no,\r\nU09,yes,C9,no,\r\nS09,yes,,no,\r\nS01,yes,C1,no,\r\n");
        File.AppendAllText(Path.Combine(world.DatasetRoot, "enroll.csv"),
            "enroll/S02/x.png,S01,webcam,,\r\nenroll/S01/missing.png,S01,webcam,,\r\nenroll/S01/S01_1.png,S01,selfie,,\r\n../x.png,S01,webcam,,\r\n");
        File.AppendAllText(Path.Combine(world.DatasetRoot, "clips.csv"),
            "bad id!,clips/GATE/a.mkv,NOPE,S01,ladder8,4,0,day,none,stand,1,no,,\r\n" +
            "GATE_X_1,clips/GATE/GATE_S01_day_C1.mkv,GATE,S01;U01,walk,8-1,,dusk,hat,run,3,maybe,,\r\n" +
            "GATE_X_2,clips/GATE/missing.mkv,GATE,S77,stand,2,45,day,none+cap,stand,1,no,,\r\n");

        var dataset = EvalDataset.Load(world.DatasetRoot);
        Assert.False(dataset.IsValid);
        string all = string.Join("\n", dataset.Errors);
        foreach (string expected in new[]
        {
            "subjects.csv line 8: subject_code 'X01'", "subjects.csv line 9: S codes are enrolled", "line 10: consent_form_no is empty",
            "line 11: subject_code S01 appears twice",
            "file must be under enroll/S01/", "file not found", "enroll_set must be one of", "file must be a relative path under enroll/",
            "clip_id 'bad id!'", "camera_code NOPE", "distance_m stays empty for a ladder clip",
            "lighting must be one of", "accessories must be none", "motion must be stand or walk", "group_size 3 does not match",
            "several subjects need protocol group", "bystanders must be yes or no",
            "subject S77 is not in subjects.csv", "angle_deg must be 0, 30, 60 or empty"
        })
            Assert.Contains(expected, all);
    }

    [Fact]
    public void Manifest_WithdrawnSubject_IsSkipped_AndItsFilesListedForDeletion()
    {
        using var world = new World();
        string subjects = Path.Combine(world.DatasetRoot, "subjects.csv");
        File.WriteAllText(subjects, File.ReadAllText(subjects).Replace("S02,yes,C2,no,", "S02,yes,,yes,"));

        var dataset = EvalDataset.Load(world.DatasetRoot);
        Assert.True(dataset.IsValid, string.Join(" | ", dataset.Errors));
        Assert.Contains("S02", dataset.WithdrawnCodes);
        Assert.DoesNotContain(dataset.Enroll, e => e.SubjectCode == "S02");
        Assert.DoesNotContain(dataset.Clips, c => c.Subjects.Contains("S02"));
        Assert.Contains("enroll/S02/S02_webcam_1.png", dataset.FilesToDelete);
        Assert.Contains("clips/GATE/GATE_S02_day_C1.mkv", dataset.FilesToDelete);
        Assert.Contains(dataset.Warnings, w => w.Contains("S02 is withdrawn", StringComparison.Ordinal));
    }

    [Fact]
    public void PathGuard_RefusesRepositoryTempLiveRuntimeAndDevelopment()
    {
        string root = TestTempRoot.NewDirectory("REC1-R3-guard");
        try
        {
            var guard = new EvalPathGuard(root, Path.Combine(root, "live"), allowTemp: true);
            Assert.True(guard.IsAllowed(Path.Combine(root, "datasets", "d1"), out _));
            Assert.False(guard.IsAllowed(Path.Combine(root, "live", "Data"), out _));
            Assert.False(guard.IsAllowed(Path.GetDirectoryName(root)!, out string outside));
            Assert.Contains("inside the evaluation root", outside);

            Directory.CreateDirectory(Path.Combine(root, "repo"));
            File.WriteAllText(Path.Combine(root, "repo", "CampusGuard.slnx"), "");
            Assert.False(guard.IsAllowed(Path.Combine(root, "repo", "x"), out string repo));
            Assert.Contains("repository", repo);
            Directory.CreateDirectory(Path.Combine(root, "clone", ".git"));
            Assert.False(guard.IsAllowed(Path.Combine(root, "clone", "x"), out _));

            // The public constructor (the command line) has no %TEMP% bypass.
            Assert.False(new EvalPathGuard(root).IsAllowed(Path.Combine(root, "datasets"), out string temp));
            Assert.Contains("protected", temp);

            Assert.False(new EvalPathGuard(@"D:\CampusGuardRuntime").IsAllowed(@"D:\CampusGuardRuntime\x", out _));
            Assert.False(new EvalPathGuard(@"D:\CampusGuardDevelopment").IsAllowed(@"D:\CampusGuardDevelopment\x", out _));
            Assert.False(new EvalPathGuard(null).IsAllowed(@"D:\CampusGuardData\Data\facerec.db", out _));

            string repoRoot = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(repoRoot, "CampusGuard.slnx"))) repoRoot = Path.GetDirectoryName(repoRoot)!;
            Assert.False(new EvalPathGuard(repoRoot).IsAllowed(Path.Combine(repoRoot, "eval"), out _));

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Evaluation:Root"] = root }).Build();
            var output = new StringWriter();
            Assert.Equal(2, FaceEvalRunner.Validate(config, Path.Combine(root, "datasets", "d1"), output));
            Assert.Contains("Refused", output.ToString());
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Command_ParsesTheEvaluationSwitches()
    {
        Assert.Null(FaceEvalCommand.Parse(new[] { "--anpr-test", "x" }));
        var run = FaceEvalCommand.Parse(new[] { "--face-eval", "D1", "--face-eval-label", "cap 1280" })!;
        Assert.True(run.IsEvaluation);
        Assert.Equal(("D1", "cap 1280"), (run.Dataset, run.Label));
        var validate = FaceEvalCommand.Parse(new[] { "--face-eval-validate", "D1" })!;
        Assert.False(validate.IsEvaluation);
        Assert.Equal("cap-1280", FaceEvalReport.Safe("cap 1280"));

        Assert.Null(run.Compare);
        var compare = FaceEvalCommand.Parse(new[] { "--face-eval", "D1", "--face-eval-compare", "fusion" })!;
        Assert.Equal(FaceEvalCommand.CompareFusion, compare.Compare);
        Assert.False(FaceEvalRunner.TryPrepare(new ConfigurationManager(), compare with { Compare = "speed" }, out var prepared, out string error));
        Assert.Null(prepared);
        Assert.Contains("fusion", error);
    }

    // ---------------------------------------------------------- synthetic world

    private static byte[] Scene(int code, int size, string extension = ".jpg")
    {
        using var mat = new Mat(360, 640, MatType.CV_8UC3, Scalar.All(0));
        if (code > 0 && size > 0)
            Cv2.Rectangle(mat, new Rect(100, 100, size, size), new Scalar(40 * code, 200, 50), -1);
        return mat.ToBytes(extension);
    }

    private static (FaceRect Box, int Code)? Find(Mat frame)
    {
        using var green = new Mat();
        Cv2.ExtractChannel(frame, green, 1);
        using var mask = new Mat();
        Cv2.Threshold(green, mask, 100, 255, ThresholdTypes.Binary);
        using var points = new Mat();
        Cv2.FindNonZero(mask, points);
        if (points.Empty()) return null;
        var r = Cv2.BoundingRect(points);
        return (new FaceRect(r.X, r.Y, r.Width, r.Height), CodeIn(frame, new FaceRect(r.X, r.Y, r.Width, r.Height)));
    }

    private static int CodeIn(Mat frame, FaceRect box)
    {
        var inner = new Rect(box.X + box.Width / 4, box.Y + box.Height / 4, Math.Max(1, box.Width / 2), Math.Max(1, box.Height / 2));
        using var roi = new Mat(frame, inner);
        return (int)Math.Round(Cv2.Mean(roi).Val0 / 40);
    }

    private sealed class SquareDetector : IFaceDetector
    {
        public int Calls;
        public CoreFaceDetection[] Detect(byte[] bytes)
        {
            Interlocked.Increment(ref Calls);
            using var frame = Cv2.ImDecode(bytes, ImreadModes.Color);
            return Find(frame) is { } found
                ? new[] { new CoreFaceDetection { Box = found.Box, Score = .99f } }
                : Array.Empty<CoreFaceDetection>();
        }
    }

    private sealed class SquareAligner : IFaceAligner
    {
        public byte[] AlignAndCrop(byte[] bytes, CoreFaceDetection face)
        {
            using var frame = Cv2.ImDecode(bytes, ImreadModes.Color);
            using var crop = new Mat(16, 16, MatType.CV_8UC1, Scalar.All(CodeIn(frame, face.Box) * 10));
            return crop.ToBytes(".png");
        }
    }

    private sealed class CodeEmbedder : IFaceEmbedder
    {
        public int Calls;
        /// <summary>R4: S03's probe keeps 0.45 to its template but takes a new noise axis (3..6) each frame.</summary>
        public bool NoisyS03;
        private int _s03Frames;
        public int EmbeddingDimensions => Dims;
        public float[]? GetEmbedding(byte[] aligned)
        {
            Interlocked.Increment(ref Calls);
            using var crop = Cv2.ImDecode(aligned, ImreadModes.Grayscale);
            int code = (int)Math.Round(crop.At<byte>(0, 0) / 10.0);
            if (NoisyS03 && code == 3)
                return Mix(2, 0.45, 3 + (Interlocked.Increment(ref _s03Frames) - 1) % 4);
            return (float[])Probe[code].Clone();
        }
    }

    /// <summary>Reads the canonical Enroll folders like the real loader and matches with FaceMatcher.</summary>
    private sealed class SquareGallery(string enrollRoot) : IFaceGallery, IFaceGalleryTemplateSnapshot
    {
        private List<(int Id, string Name, float[] Vector)> _templates = new();
        public int Loads;
        public GalleryLoadState LoadState => _templates.Count > 0 ? GalleryLoadState.Ready : GalleryLoadState.Empty;

        public void Load()
        {
            Loads++;
            var templates = new List<(int, string, float[])>();
            foreach (string folder in Directory.Exists(enrollRoot) ? Directory.GetDirectories(enrollRoot) : Array.Empty<string>())
            {
                var info = EnrollmentFolderIdentity.Parse(Path.GetFileName(folder));
                if (info.PersonId is not int id) continue;
                foreach (string file in Directory.GetFiles(folder))
                {
                    using var image = Cv2.ImRead(file, ImreadModes.Color);
                    if (Find(image) is { } found && found.Code is >= 1 and <= 3)
                        templates.Add((id, info.DisplayName, E(found.Code - 1)));
                }
            }
            _templates = templates;
        }

        public void Preset(params (int Id, string Name, float[] Vector)[] templates) => _templates = templates.ToList();

        public FaceMatch Match(float[] embedding)
        {
            var top = FaceMatcher.ScanTopTwoDistinct(_templates.Select(t => (t.Id, OpenCvFaceGallery.Similarity(embedding, t.Vector))));
            var decision = FaceMatcher.Decide(top, 0.50, 0.05, 0.42);
            string name = decision.IsMatch ? _templates.First(t => t.Id == top.BestPersonId).Name : "Unknown";
            return new FaceMatch(decision.IsMatch ? top.BestPersonId : null, name, top.BestSimilarity, decision.IsMatch,
                PersonCategory.Normal, top.SecondBestDistinctSimilarity, decision.ReviewCandidate, BestCandidateId: top.BestPersonId);
        }

        public IReadOnlyList<GalleryTemplateVector> GetTemplateSnapshot() =>
            _templates.Select(t => new GalleryTemplateVector(t.Id, (float[])t.Vector.Clone())).ToList();
    }

    private sealed class SyntheticClip(int code) : IEvalFrameSource
    {
        public IEnumerable<EvalFrame> Frames(int frameIntervalMs)
        {
            for (int i = 0; i < 5; i++)
                yield return new EvalFrame(i + 1, i * frameIntervalMs / 1000.0, Scene(code, i == 0 ? 60 : 120));
        }

        public void Dispose() { }
    }

    private sealed class RecordingMediator(RecordAccessEventCommandHandler handler) : IMediator
    {
        public List<string> Commands { get; } = new();
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var command = Assert.IsType<RecordAccessEventCommand>(request);
            Commands.Add((command with { Recognition = null }).ToString() + "|" + command.Recognition?.ObservedUtc.ToString("O"));
            return (TResponse)(object)await handler.Handle(command, cancellationToken);
        }
    }

    private sealed class NoNotifications : INotificationChannel
    {
        public string Name => "Disabled REC-1 R3 test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Test must not send notifications.");
    }

    private sealed class NoLiveness : ILivenessDetector
    {
        public bool IsAvailable => false;
        public Task<LivenessResult> VerifyLivenessAsync(byte[] bytes, CoreFaceDetection detection) =>
            Task.FromResult(new LivenessResult(false, 0f));
    }

    private sealed class PassingLiveness : ILivenessDetector
    {
        public bool IsAvailable => true;
        public Task<LivenessResult> VerifyLivenessAsync(byte[] bytes, CoreFaceDetection detection) =>
            Task.FromResult(new LivenessResult(true, 0.9f));
    }

    private sealed class World : IDisposable
    {
        private readonly DateTime _createdUtc = DateTime.UtcNow;

        /// <summary>Every access log this world wrote, oldest first (they carry the wall clock).</summary>
        public List<Core.Domain.Entities.AccessLog> WrittenAccessLogs() =>
            Db.GetAccessLogsInRange(_createdUtc.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1), includeSimulated: true)
                .OrderBy(l => l.TimestampUtc).ThenBy(l => l.Id).ToList();
        public string Root { get; } = TestTempRoot.NewDirectory("REC1-R3");
        public string DatasetRoot => Path.Combine(Root, "dataset");
        public string EnrollRoot => Path.Combine(Root, "work", "Enroll");
        public MockFaceDatabase Db { get; } = new();
        public SquareDetector Detector { get; } = new();
        public CodeEmbedder Embedder { get; } = new();
        public RecordingMediator Mediator { get; }
        public CameraWorker Worker { get; }
        public RecognitionSettings Settings { get; }
        public int DecodeCalls => _decodeCalls;
        public int GalleryLoads => (_gallery as SquareGallery)?.Loads ?? 0;

        private readonly IFaceGallery _gallery;
        private readonly IFaceDetector _detector;
        private readonly IFaceAligner _aligner;
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly bool _realModels;
        private int _decodeCalls;

        public World(bool realModels = false, Action<RecognitionSettings>? configure = null, bool noisyS03 = false,
            ILivenessDetector? liveness = null)
        {
            _realModels = realModels;
            Embedder.NoisyS03 = noisyS03;
            foreach (var demo in Db.GetPersons().ToArray()) Db.DeletePerson(demo.Id);
            WriteDataset();

            var settings = new RecognitionSettings
            {
                Enabled = true, KnownConfirmFrames = 2, UnknownConfirmSeconds = .2, EventCooldownSeconds = 30,
                MinAlignedSharpness = 0, ClipsEnabled = false, LivenessEnabled = false, MinFaceSizePx = 80, MinDetectionScore = .9,
                SaveUnknownSnapshots = false, SaveMatchSnapshots = false, SaveUnknownFullFrames = false, AnprPaddleShadowWriteAudit = false,
                DatabasePath = Path.Combine(Root, "work", "Data", "facerec.db"), EnrollPath = EnrollRoot
            };
            configure?.Invoke(settings);
            Settings = settings;
            Directory.CreateDirectory(Path.Combine(Root, "work", "Data"));
            var options = Options.Create(settings);
            IFaceEmbedder embedder = Embedder;
            if (realModels)
            {
                _detector = new OpenCvFaceDetector();
                _aligner = new OpenCvFaceAligner();
                embedder = new OpenCvFaceEmbedder();
                _gallery = new OpenCvFaceGallery(NullLogger<OpenCvFaceGallery>.Instance, new OpenCvFaceDetector(), _aligner, embedder, Db,
                    Options.Create(new RecognitionOptions { EnrollPath = EnrollRoot }));
            }
            else
            {
                _detector = Detector;
                _aligner = new SquareAligner();
                _gallery = new SquareGallery(EnrollRoot);
            }

            var handler = new RecordAccessEventCommandHandler(Db, new MockHardwareRegistry(), NullLogger<RecordAccessEventCommandHandler>.Instance);
            Mediator = new RecordingMediator(handler);
            Worker = new CameraWorker(NullLogger<CameraWorker>.Instance, _services, Mediator, Db, embedder, _gallery,
                new RecognitionStabilizer(options),
                new ClipService(NullLogger<ClipService>.Instance, options),
                new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance, options, Db),
                new AnprShadowAuditWriter(options, NullLogger<AnprShadowAuditWriter>.Instance),
                Options.Create(new CameraSettings()), Options.Create(new MultiCameraSettings()), options,
                new LiveEventBroadcaster(NullLogger<LiveEventBroadcaster>.Instance, Options.Create(new BroadcastSettings())),
                new AlertNotificationService(NullLogger<AlertNotificationService>.Instance, Db, new NoNotifications(), Options.Create(new AlertSettings())),
                liveness ?? new NoLiveness());

            Func<byte[], Mat?> decode = bytes =>
            {
                Interlocked.Increment(ref _decodeCalls);
                return Cv2.ImDecode(bytes, ImreadModes.Color);
            };
            typeof(CameraWorker).GetField("_decodeFrame", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Worker, decode);
        }

        public Task<EvalRunData> RunSessionAsync(bool clipFromVideo = false)
        {
            var (session, dataset) = Session(clipFromVideo);
            return session.RunAsync(dataset);
        }

        /// <summary>REC-1 R4: the runner's comparison: one gallery, track fusion off, then on.</summary>
        public async Task<IReadOnlyList<EvalRunData>> RunFusionPassesAsync()
        {
            var (session, dataset) = Session(false);
            bool configured = Settings.TrackFusionEnabled;
            try
            {
                return await session.RunPassesAsync(dataset, new Action?[]
                {
                    () => Settings.TrackFusionEnabled = false,
                    () => Settings.TrackFusionEnabled = true
                });
            }
            finally
            {
                Settings.TrackFusionEnabled = configured;
            }
        }

        private (FaceEvalSession Session, EvalDataset Dataset) Session(bool clipFromVideo)
        {
            var dataset = EvalDataset.Load(DatasetRoot);
            Assert.True(dataset.IsValid, string.Join(" | ", dataset.Errors));
            var session = new FaceEvalSession(Worker, _gallery, Db, () => _detector, _aligner,
                clip => clipFromVideo ? new OpenCvClipFrameSource(dataset.FullPath(clip.File)) : new SyntheticClip(Codes[clip.Subjects[0]]),
                new FaceEvalSessionOptions
                {
                    EnrollRoot = EnrollRoot, FrameIntervalMs = 150, StartUtc = Start,
                    CameraNames = new Dictionary<string, string> { ["GATE"] = "Eval Gate [Group: Test | Lane 1]" }
                });
            return (session, dataset);
        }

        /// <summary>The same frames straight through the offline entry, with or without a probe.</summary>
        public async Task PlayAsync(IFaceEvalProbe? probe)
        {
            var gallery = (SquareGallery)_gallery;
            int s01 = Db.SavePerson(new Core.Domain.Entities.Person { Name = "S01", RegistrationNo = "S01" });
            int s02 = Db.SavePerson(new Core.Domain.Entities.Person { Name = "S02", RegistrationNo = "S02" });
            int s03 = Db.SavePerson(new Core.Domain.Entities.Person { Name = "S03", RegistrationNo = "S03" });
            gallery.Preset((s01, "S01", E(0)), (s02, "S02", E(1)), (s03, "S03", E(2)));
            Worker.BeginOfflineEvaluation(probe);

            DateTime clipStart = Start;
            int id = 500;
            foreach (int code in new[] { 1, 2, 3, 4, 5 })
            {
                (probe as EvalRecorder)?.BeginClip($"clip{code}");
                string key = Worker.OpenOfflineSession(new CameraConfig { Id = ++id, Name = "Eval Gate", Purpose = "Face" }, 1);
                foreach (var frame in new SyntheticClip(code).Frames(150))
                {
                    (probe as EvalRecorder)?.Expect(frame.Sequence, frame.VideoSeconds);
                    await Worker.ProcessOfflineFrameAsync(new CameraFrameTask("Eval Gate", "Entry", "Face", frame.Jpeg,
                        clipStart.AddSeconds(frame.VideoSeconds), CameraOperationalPurpose.Observation, false, key, 1, frame.Sequence),
                        _detector, _aligner);
                }
                Worker.CloseOfflineSession(key);
                clipStart = clipStart.AddHours(2);
            }
        }

        private void WriteDataset()
        {
            Directory.CreateDirectory(Path.Combine(DatasetRoot, "clips", "GATE"));
            File.WriteAllText(Path.Combine(DatasetRoot, "subjects.csv"),
                "subject_code,enrolled,consent_form_no,withdrawn,attributes\r\n" +
                "S01,yes,C1,no,\r\nS02,yes,C2,no,\r\nS03,yes,C3,no,\r\nS04,yes,C4,no,\r\nU01,no,C5,no,\r\nU02,no,C6,no,\r\n");
            File.WriteAllText(Path.Combine(DatasetRoot, "cameras.csv"),
                "camera_code,model,resolution,fps,codec,bitrate_kbps,lens_mm,mount_height_m,notes\r\nGATE,synthetic,640x360,10,mjpeg,,,,\r\n");

            var enroll = new System.Text.StringBuilder("file,subject_code,enroll_set,camera_code,captured_on\r\n");
            foreach (string code in new[] { "S01", "S02", "S03", "S04" })
            {
                string file = $"enroll/{code}/{code}_webcam_1.png";
                Directory.CreateDirectory(Path.Combine(DatasetRoot, "enroll", code));
                // S04's photo has no square ("no usable face"); with real models none has a face.
                File.WriteAllBytes(Path.Combine(DatasetRoot, file), Scene(code == "S04" ? 0 : Codes[code], 120, ".png"));
                enroll.Append($"{file},{code},webcam,,2026-11-01\r\n");
            }
            File.WriteAllText(Path.Combine(DatasetRoot, "enroll.csv"), enroll.ToString());

            var clips = new System.Text.StringBuilder(
                "clip_id,file,camera_code,subjects,protocol,distance_m,angle_deg,lighting,accessories,motion,group_size,bystanders,recorded_on,notes\r\n");
            foreach (string code in new[] { "S01", "S02", "S03", "S04", "U01", "U02" })
            {
                string id = $"GATE_{code}_day_C1";
                string file = $"clips/GATE/{id}.{(_realModels ? "avi" : "mkv")}";
                if (_realModels) WriteVideo(Path.Combine(DatasetRoot, file), Codes[code]);
                else File.WriteAllText(Path.Combine(DatasetRoot, file), "synthetic placeholder");
                clips.Append($"{id},{file},GATE,{code},stand,2,0,day,none,stand,1,no,2026-11-02,\r\n");
            }
            File.WriteAllText(Path.Combine(DatasetRoot, "clips.csv"), clips.ToString());
        }

        private static void WriteVideo(string path, int code)
        {
            using var writer = new VideoWriter(path, FourCC.MJPG, 10, new OpenCvSharp.Size(320, 240));
            Assert.True(writer.IsOpened());
            for (int i = 0; i < 20; i++)
            {
                using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.All(30));
                Cv2.Rectangle(frame, new Rect(40 + i * 4, 60, 90, 90), new Scalar(40 * code, 200, 50), -1);
                writer.Write(frame);
            }
        }

        public void Dispose()
        {
            Worker.Dispose();
            _services.Dispose();
            (_gallery as IDisposable)?.Dispose();
            (_detector as IDisposable)?.Dispose();
            TestTempRoot.TryDelete(Root);
        }
    }
}
