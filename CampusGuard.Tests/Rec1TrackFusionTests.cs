using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R4: per-track embedding fusion in the stabilizer, on hand-made
/// vectors (no faces, no models). Gallery: person 1 = e0, person 2 = e1,
/// threshold 0.50, margin 0.05. A "weak" probe scores 0.45 against its
/// person and carries its own noise direction, so three of them average to
/// 0.6576 and four to 0.7098.
/// </summary>
public sealed class Rec1TrackFusionTests
{
    private const int Dims = 8;
    private static readonly DateTime T0 = new(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);

    private static float[] E(int i) { var v = new float[Dims]; v[i] = 1; return v; }

    /// <summary>0.45 towards a person's template, the rest along one noise axis (2..7).</summary>
    private static float[] Weak(int person, int noiseAxis)
    {
        var v = new float[Dims];
        v[person - 1] = 0.45f;
        v[noiseAxis] = (float)Math.Sqrt(1 - 0.45 * 0.45);
        return v;
    }

    private static double FusedWeakScore(int frames) => 0.45 * frames / Math.Sqrt(0.2025 * frames * frames + 0.7975 * frames);

    private sealed class Gallery
    {
        public int SingleCalls, FusedCalls;
        private static readonly (int Id, string Name, float[] Vector)[] Templates = { (1, "A", E(0)), (2, "B", E(1)) };

        public FaceMatch Single(float[] embedding) { SingleCalls++; return Match(embedding); }
        public FaceMatch? Fused(float[] embedding) { FusedCalls++; return Match(embedding); }

        private static FaceMatch Match(float[] embedding)
        {
            var top = FaceMatcher.ScanTopTwoDistinct(Templates.Select(t => (t.Id, OpenCvFaceGallery.Similarity(embedding, t.Vector))));
            var decision = FaceMatcher.Decide(top, 0.50, 0.05, 0.42);
            return new FaceMatch(decision.IsMatch ? top.BestPersonId : null,
                decision.IsMatch ? Templates.First(t => t.Id == top.BestPersonId).Name : "Unknown",
                top.BestSimilarity, decision.IsMatch, PersonCategory.Normal, top.SecondBestDistinctSimilarity,
                decision.ReviewCandidate, BestCandidateId: top.BestPersonId);
        }
    }

    private sealed class Rig
    {
        public RecognitionSettings Settings { get; } = new()
        {
            KnownConfirmFrames = 2, UnknownConfirmSeconds = 1.5, EventCooldownSeconds = 30, TrackFusionEnabled = true
        };
        public Gallery Gallery { get; } = new();
        public RecognitionStabilizer Stabilizer { get; }
        private int _frame;

        public Rig(Action<RecognitionSettings>? configure = null)
        {
            configure?.Invoke(Settings);
            Stabilizer = new RecognitionStabilizer(Options.Create(Settings));
        }

        /// <summary>One frame, 150 ms after the last, with one face in the same place.</summary>
        public StabilizedFace Step(float[]? embedding, double weight = 50, bool quality = true,
            Func<float[], FaceMatch?>? matcher = null, bool passFusion = true, bool noFace = false)
        {
            DateTime now = T0.AddMilliseconds(150 * _frame++);
            if (noFace)
            {
                Stabilizer.Apply("Cam", now, Array.Empty<CoreFaceDetection>(), Array.Empty<FaceMatch?>(), Array.Empty<bool>(), true,
                    fusion: new TrackFusionInput(Array.Empty<TrackFusionSample?>(), Gallery.Fused));
                return null!;
            }

            var face = new CoreFaceDetection { Box = new FaceRect(100, 100, 120, 120), Score = .95f };
            bool usable = quality && embedding != null;
            FaceMatch? single = usable ? Gallery.Single(embedding!) : null;
            var fusion = passFusion
                ? new TrackFusionInput(new[] { usable ? new TrackFusionSample(embedding!, weight) : null }, matcher ?? Gallery.Fused)
                : null;
            var frame = Stabilizer.Apply("Cam", now, new[] { face }, new[] { single }, new[] { usable }, true, fusion: fusion);
            return Assert.Single(frame.Faces);
        }
    }

    [Fact]
    public void Fuse_IsTheQualityWeightedMean_L2Normalised()
    {
        var fused = TrackFusion.Fuse(new[] { new TrackFusionSample(E(0), 3), new TrackFusionSample(E(1), 1) })!;
        Assert.Equal(3 / Math.Sqrt(10), fused[0], 6);
        Assert.Equal(1 / Math.Sqrt(10), fused[1], 6);
        Assert.Equal(1.0, fused.Sum(v => (double)v * v), 6);

        // A weight below the floor, or not a number, counts as the floor (1).
        var floor = TrackFusion.Fuse(new[] { new TrackFusionSample(E(0), 0), new TrackFusionSample(E(1), double.NaN) })!;
        Assert.Equal(floor[0], floor[1], 6);

        Assert.Null(TrackFusion.Fuse(Array.Empty<TrackFusionSample>()));
        Assert.Null(TrackFusion.Fuse(new[] { new TrackFusionSample(E(0), 1), new TrackFusionSample(new float[4], 1) }));
        var opposite = E(0); opposite[0] = -1;
        Assert.Null(TrackFusion.Fuse(new[] { new TrackFusionSample(E(0), 1), new TrackFusionSample(opposite, 1) }));
    }

    [Fact]
    public void QualityWeight_IsTheCameraTemplateScore_AndNeverBelowOne()
    {
        var frontal = new[] { new FacePoint(40, 40), new FacePoint(80, 40), new FacePoint(60, 62), new FacePoint(45, 84), new FacePoint(75, 84) };
        var best = new CoreFaceDetection { Box = new FaceRect(0, 0, 220, 240), Score = 1f, Landmarks = frontal };
        var small = new CoreFaceDetection { Box = new FaceRect(0, 0, 60, 70), Score = .85f, Landmarks = frontal };
        var bare = new CoreFaceDetection { Box = new FaceRect(0, 0, 0, 0), Score = 0f };

        Assert.Equal(100, TrackFusion.QualityWeight(best, 150), 6);
        Assert.True(TrackFusion.QualityWeight(best, 150) > TrackFusion.QualityWeight(best, 30));
        Assert.True(TrackFusion.QualityWeight(best, 150) > TrackFusion.QualityWeight(small, 150));
        Assert.Equal(TrackFusion.MinWeight, TrackFusion.QualityWeight(bare, null));

        // The same rule as a camera template's score (which is rounded to one decimal).
        var landmarks = frontal.Select(p => new TemplateLandmark(p.X, p.Y)).ToArray();
        var assessed = CameraTemplateQuality.Assess(new CameraTemplateMeasurement(60, .85, 90, landmarks), new CameraTemplateQualityLimits());
        Assert.Equal(assessed.Score, TrackFusion.QualityWeight(small, 90), 1);
    }

    [Fact]
    public void FlagOff_IgnoresTheFusionInput_AndSwitchingOffEmptiesTheBuffer()
    {
        var off = new Rig(s => s.TrackFusionEnabled = false);
        var plain = new Rig(s => s.TrackFusionEnabled = false);
        for (int i = 0; i < 5; i++)
        {
            var a = off.Step(Weak(1, 2 + i));
            var b = plain.Step(Weak(1, 2 + i), passFusion: false);
            Assert.Equal((b.State, b.PersonId, b.Similarity, b.FireKnownEvent, b.FireUnknownEvent, b.Label),
                (a.State, a.PersonId, a.Similarity, a.FireKnownEvent, a.FireUnknownEvent, a.Label));
            Assert.Equal(FaceState.Unknown, a.State);
            Assert.Equal(0, a.FusedFrames);
            Assert.Null(a.FusedEmbedding);
        }
        Assert.Equal(0, off.Gallery.FusedCalls);

        // On, three frames in; off for one frame; on again: the count starts over.
        var rig = new Rig();
        rig.Step(Weak(1, 2)); rig.Step(Weak(1, 3));
        Assert.Equal(3, rig.Step(Weak(1, 4)).FusedFrames);
        rig.Settings.TrackFusionEnabled = false;
        Assert.Equal(0, rig.Step(Weak(1, 5)).FusedFrames);
        rig.Settings.TrackFusionEnabled = true;
        Assert.Equal(0, rig.Step(Weak(1, 6)).FusedFrames);
        Assert.Equal(0, rig.Step(Weak(1, 7)).FusedFrames);
        Assert.Equal(3, rig.Step(Weak(1, 2)).FusedFrames);
    }

    [Fact]
    public void FewerThanThreeFrames_UseTheSingleFrameDecision_ThenTheFusedOneFiresAfterTheDwell()
    {
        var rig = new Rig();

        var first = rig.Step(Weak(1, 2));
        var second = rig.Step(Weak(1, 3));
        Assert.All(new[] { first, second }, f =>
        {
            Assert.Equal(FaceState.Unknown, f.State);          // 0.45 alone is below 0.50
            Assert.Equal(0.45, f.Similarity, 4);
            Assert.Equal(0, f.FusedFrames);
        });
        Assert.Equal(0, rig.Gallery.FusedCalls);               // nothing is matched twice below three frames

        var third = rig.Step(Weak(1, 4));
        Assert.Equal(FaceState.Confirmed, third.State);
        Assert.Equal(1, third.PersonId);
        Assert.Equal(3, third.FusedFrames);
        Assert.Equal(FusedWeakScore(3), third.Similarity, 4);  // 0.6576
        Assert.False(third.FireKnownEvent);                    // KnownConfirmFrames = 2 still applies
        Assert.NotNull(third.FusedEmbedding);
        Assert.Equal(1.0, third.FusedEmbedding!.Sum(v => (double)v * v), 5);

        var fourth = rig.Step(Weak(1, 5));
        Assert.Equal(4, fourth.FusedFrames);
        Assert.Equal(FusedWeakScore(4), fourth.Similarity, 4); // 0.7098
        Assert.True(fourth.FireKnownEvent);

        Assert.Equal(5, rig.Step(Weak(1, 6)).FusedFrames);
        Assert.Equal(5, rig.Step(Weak(1, 7)).FusedFrames);     // never more than TrackFusionMaxFrames
        Assert.Equal(4, rig.Gallery.FusedCalls);
    }

    [Fact]
    public void FusesTheBestFramesByQuality_InsideTheWindow()
    {
        double[] weights = { 10, 90, 20, 80, 30, 70 };
        var probes = Enumerable.Range(0, 6).Select(i => Weak(1, 2 + i)).ToArray();

        var rig = new Rig();
        StabilizedFace last = null!;
        for (int i = 0; i < 6; i++) last = rig.Step(probes[i], weights[i]);
        var expected = TrackFusion.Fuse(Enumerable.Range(1, 5).Select(i => new TrackFusionSample(probes[i], weights[i])).ToList())!;
        Assert.Equal(5, last.FusedFrames);                     // the weight-10 frame is left out
        for (int d = 0; d < Dims; d++) Assert.Equal(expected[d], last.FusedEmbedding![d], 5);

        var two = new Rig(s => { s.TrackFusionMaxFrames = 2; s.TrackFusionMinFrames = 2; });
        for (int i = 0; i < 6; i++) last = two.Step(probes[i], weights[i]);
        var bestTwo = TrackFusion.Fuse(new[] { new TrackFusionSample(probes[1], 90), new TrackFusionSample(probes[3], 80) })!;
        Assert.Equal(2, last.FusedFrames);
        for (int d = 0; d < Dims; d++) Assert.Equal(bestTwo[d], last.FusedEmbedding![d], 5);

        // Window 0.4 s at 150 ms: only this frame and the two before it are young enough.
        var window = new Rig(s => s.TrackFusionWindowSeconds = 0.4);
        for (int i = 0; i < 6; i++) last = window.Step(probes[i], weights[i]);
        var recent = TrackFusion.Fuse(new[] { 3, 4, 5 }.Select(i => new TrackFusionSample(probes[i], weights[i])).ToList())!;
        Assert.Equal(3, last.FusedFrames);
        for (int d = 0; d < Dims; d++) Assert.Equal(recent[d], last.FusedEmbedding![d], 5);
    }

    [Fact]
    public void AFrameThatPointsAtSomeoneElse_ResetsTheBuffer()
    {
        var rig = new Rig();
        rig.Step(Weak(1, 2)); rig.Step(Weak(1, 3));
        Assert.Equal(3, rig.Step(Weak(1, 4)).FusedFrames);

        var other = rig.Step(Weak(2, 5));                      // best candidate: person 2
        Assert.Equal(0, other.FusedFrames);
        Assert.Equal(FaceState.Unknown, other.State);          // its own decision: 0.45 is no match
        Assert.Null(other.PersonId);

        // Back to person 1: that again disagrees with the buffer (now person 2's), so three new frames are needed.
        Assert.Equal(0, rig.Step(Weak(1, 6)).FusedFrames);
        Assert.Equal(0, rig.Step(Weak(1, 7)).FusedFrames);
        var again = rig.Step(Weak(1, 2));
        Assert.Equal(3, again.FusedFrames);
        Assert.Equal(1, again.PersonId);
    }

    [Fact]
    public void AFusedAnswerNamingSomeoneNoFramePointedAt_IsDropped_WithTheBuffer()
    {
        var rig = new Rig();
        FaceMatch? Stranger(float[] _) => new FaceMatch(99, "Other", 0.9, true, PersonCategory.Normal, BestCandidateId: 99);

        rig.Step(Weak(1, 2)); rig.Step(Weak(1, 3));
        var third = rig.Step(Weak(1, 4), matcher: Stranger);
        Assert.Equal(0, third.FusedFrames);
        Assert.Equal(FaceState.Unknown, third.State);          // the frame's own decision
        Assert.Null(third.PersonId);

        Assert.Equal(0, rig.Step(Weak(1, 5)).FusedFrames);     // the buffer started again
        Assert.Equal(0, rig.Step(Weak(1, 6)).FusedFrames);
        Assert.Equal(3, rig.Step(Weak(1, 7)).FusedFrames);
    }

    [Fact]
    public void NoFusedAnswer_OrOneFromAnotherGalleryState_KeepsTheSingleFrameDecision()
    {
        var rig = new Rig();
        rig.Step(Weak(1, 2)); rig.Step(Weak(1, 3));

        var none = rig.Step(Weak(1, 4), matcher: _ => null);
        Assert.Equal((0, FaceState.Unknown), (none.FusedFrames, none.State));

        var stale = rig.Step(Weak(1, 5), matcher: e => rig.Gallery.Fused(e)! with { CoverageRevision = 7 });
        Assert.Equal((0, FaceState.Unknown), (stale.FusedFrames, stale.State));

        var review = rig.Step(Weak(1, 6), matcher: e => rig.Gallery.Fused(e)!.AsCoverageReview());
        Assert.Equal((0, FaceState.Unknown), (review.FusedFrames, review.State));

        Assert.Equal(5, rig.Step(Weak(1, 7)).FusedFrames);     // the buffer itself was kept
    }

    [Fact]
    public void ALowQualityFrameWaits_ButAGapInDetectionStartsOver()
    {
        var blurred = new Rig();
        blurred.Step(Weak(1, 2)); blurred.Step(Weak(1, 3));
        var gated = blurred.Step(Weak(1, 4), quality: false);
        Assert.Equal((0, FaceState.LowQuality), (gated.FusedFrames, gated.State));
        Assert.Equal(3, blurred.Step(Weak(1, 5)).FusedFrames);

        var gap = new Rig();
        gap.Step(Weak(1, 2)); gap.Step(Weak(1, 3));
        gap.Step(null, noFace: true);                          // the face is not detected for one frame
        Assert.Equal(0, gap.Step(Weak(1, 4)).FusedFrames);
        Assert.Equal(0, gap.Step(Weak(1, 5)).FusedFrames);
        Assert.Equal(3, gap.Step(Weak(1, 6)).FusedFrames);
    }

    [Fact]
    public void AGalleryWithoutACandidate_NeverFusesNonMatches()
    {
        // BestCandidateId missing (an older or fake gallery): a non-match names no candidate, so there is nothing to agree on.
        var rig = new Rig();
        for (int i = 0; i < 4; i++)
        {
            DateTime now = T0.AddMilliseconds(150 * i);
            var face = new CoreFaceDetection { Box = new FaceRect(100, 100, 120, 120), Score = .95f };
            var single = new FaceMatch(null, "Unknown", 0.45, false, PersonCategory.Normal);
            var frame = rig.Stabilizer.Apply("Cam", now, new[] { face }, new FaceMatch?[] { single }, new[] { true }, true,
                fusion: new TrackFusionInput(new TrackFusionSample?[] { new(Weak(1, 2 + i), 50) }, rig.Gallery.Fused));
            Assert.Equal(0, frame.Faces[0].FusedFrames);
        }
        Assert.Equal(0, rig.Gallery.FusedCalls);
    }

    [Fact]
    public void ShippedConfiguration_KeepsTrackFusionOff()
    {
        Assert.False(new RecognitionSettings().TrackFusionEnabled);
        Assert.Equal((5, 2.0, 3), (new RecognitionSettings().TrackFusionMaxFrames,
            new RecognitionSettings().TrackFusionWindowSeconds, new RecognitionSettings().TrackFusionMinFrames));

        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "CampusGuard.slnx"))) root = Path.GetDirectoryName(root)!;
        using var json = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "CampusGuard.VisionWorker", "appsettings.json")),
            new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        Assert.False(json.RootElement.GetProperty("RecognitionSettings").GetProperty("TrackFusionEnabled").GetBoolean());
    }
}
