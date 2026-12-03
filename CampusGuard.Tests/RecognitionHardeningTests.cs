using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// R1 - Recognition Hardening. Pins the new pure decision logic in both
/// pipelines: face top-2-distinct margin + review band, known-match
/// confirm dwell with identity-switch reset, greedy-CTC sequence
/// confidence, line-band selection that survives tall province headers,
/// confidence + format-aware plate text arbitration, and the
/// per-(camera, plate) event gate that lets a different car through.
/// </summary>
public class RecognitionHardeningTests
{
    private static readonly DateTime T0 = new(2026, 7, 22, 8, 0, 0, DateTimeKind.Utc);

    // ------------------------------------------------------------------
    // FaceMatcher: top-2-distinct scan
    // ------------------------------------------------------------------

    [Fact]
    public void ScanTopTwoDistinct_TracksBestOfDifferentPerson()
    {
        var top = FaceMatcher.ScanTopTwoDistinct(new[]
        {
            (PersonId: 1, Similarity: 0.62),
            (PersonId: 2, Similarity: 0.58),
            (PersonId: 3, Similarity: 0.31)
        });

        Assert.Equal(1, top.BestPersonId);
        Assert.Equal(0.62, top.BestSimilarity, 3);
        Assert.Equal(0.58, top.SecondBestDistinctSimilarity, 3);
    }

    [Fact]
    public void ScanTopTwoDistinct_SamePersonTemplates_NeverCountAgainstEachOther()
    {
        // Five templates of person 7 scoring high must not create a false
        // "second best" that fails the margin; the only distinct rival is
        // person 9 at 0.20.
        var top = FaceMatcher.ScanTopTwoDistinct(new[]
        {
            (7, 0.71), (7, 0.69), (7, 0.68), (9, 0.20), (7, 0.66)
        });

        Assert.Equal(7, top.BestPersonId);
        Assert.Equal(0.71, top.BestSimilarity, 3);
        Assert.Equal(0.20, top.SecondBestDistinctSimilarity, 3);
    }

    [Fact]
    public void ScanTopTwoDistinct_LeaderChange_PromotesOldLeaderToRunnerUp()
    {
        var top = FaceMatcher.ScanTopTwoDistinct(new[]
        {
            (1, 0.55), (2, 0.60)
        });

        Assert.Equal(2, top.BestPersonId);
        Assert.Equal(0.55, top.SecondBestDistinctSimilarity, 3);
    }

    [Fact]
    public void ScanTopTwoDistinct_Empty_HasNoBest()
    {
        var top = FaceMatcher.ScanTopTwoDistinct(Array.Empty<(int, double)>());
        Assert.Null(top.BestPersonId);
    }

    // ------------------------------------------------------------------
    // FaceMatcher: decision policy
    // ------------------------------------------------------------------

    [Fact]
    public void Decide_ClearWinner_IsMatch()
    {
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.66, 0.30), 0.50, 0.05, 0.42);

        Assert.True(d.IsMatch);
        Assert.False(d.ReviewCandidate);
    }

    [Fact]
    public void Decide_AmbiguousLookalikes_RefusedByMargin_AndFlaggedForReview()
    {
        // Both above the accept threshold, 0.02 apart: the old top-1 rule
        // accepted whoever was ahead; the margin refuses (fail-closed).
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.54, 0.52), 0.50, 0.05, 0.42);

        Assert.False(d.IsMatch);
        Assert.True(d.ReviewCandidate);
    }

    [Fact]
    public void Decide_ReviewBand_FlagsButNeverMatches()
    {
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.45, 0.10), 0.50, 0.05, 0.42);

        Assert.False(d.IsMatch);
        Assert.True(d.ReviewCandidate);
    }

    [Fact]
    public void Decide_BelowReviewBand_NotFlagged()
    {
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.30, 0.10), 0.50, 0.05, 0.42);

        Assert.False(d.IsMatch);
        Assert.False(d.ReviewCandidate);
    }

    [Fact]
    public void Decide_MarginZero_IsLegacyTopOne()
    {
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.54, 0.53), 0.50, 0, 0.42);

        Assert.True(d.IsMatch);
    }

    [Fact]
    public void Decide_ReviewThresholdZero_DisablesFlag()
    {
        var d = FaceMatcher.Decide(
            new FaceMatcher.TopTwo(1, 0.45, 0.10), 0.50, 0.05, 0);

        Assert.False(d.IsMatch);
        Assert.False(d.ReviewCandidate);
    }

    // ------------------------------------------------------------------
    // Stabilizer: known-match confirm dwell + identity-switch reset
    // ------------------------------------------------------------------

    private static RecognitionStabilizer Stabilizer(int confirmFrames = 2) =>
        new(Options.Create(new RecognitionSettings
        {
            KnownConfirmFrames = confirmFrames,
            EventCooldownSeconds = 30,
            IdentityHoldSeconds = 2.0,
            UnknownConfirmSeconds = 1.5,
            MinFaceSizePx = 80,
            MinDetectionScore = 0.90
        }));

    private static CoreFaceDetection Det() => new()
    {
        Box = new FaceRect(100, 100, 120, 120),
        Score = 0.95f
    };

    private static FaceMatch Known(int personId, double sim = 0.70) =>
        new(personId, $"Person {personId}", sim, true, PersonCategory.Normal);

    private static StabilizedFace Single(
        RecognitionStabilizer stabilizer, DateTime now, FaceMatch? match)
    {
        var frame = stabilizer.Apply(
            "Cam_A", now,
            new[] { Det() },
            new[] { match },
            new[] { true },
            recognitionActive: true);
        return frame.Faces[0];
    }

    [Fact]
    public void Stabilizer_KnownMatch_DoesNotFireOnFirstFrame_FiresOnSecond()
    {
        var s = Stabilizer(confirmFrames: 2);

        var first = Single(s, T0, Known(5));
        Assert.Equal(FaceState.Confirmed, first.State); // identity shown at once
        Assert.False(first.FireKnownEvent);             // event needs dwell

        var second = Single(s, T0.AddMilliseconds(120), Known(5));
        Assert.True(second.FireKnownEvent);
    }

    [Fact]
    public void Stabilizer_IdentitySwitch_ResetsDwell()
    {
        var s = Stabilizer(confirmFrames: 2);

        Single(s, T0, Known(5));
        Single(s, T0.AddMilliseconds(120), Known(5)); // person 5 fires here

        // The same track now matches person 6: it must NOT fire on its
        // first frame - the switch resets the streak (hysteresis).
        var switched = Single(s, T0.AddMilliseconds(240), Known(6));
        Assert.Equal(6, switched.PersonId);
        Assert.False(switched.FireKnownEvent);

        var confirmed = Single(s, T0.AddMilliseconds(360), Known(6));
        Assert.True(confirmed.FireKnownEvent);
    }

    [Fact]
    public void Stabilizer_ConfirmFramesOne_IsLegacySingleFrameFire()
    {
        var s = Stabilizer(confirmFrames: 1);
        var first = Single(s, T0, Known(5));
        Assert.True(first.FireKnownEvent);
    }

    [Fact]
    public void Stabilizer_CooldownStillAppliesAfterDwell()
    {
        var s = Stabilizer(confirmFrames: 2);

        Single(s, T0, Known(5));
        var eligible = Single(s, T0.AddSeconds(0.2), Known(5));
        Assert.True(eligible.FireKnownEvent);
        Assert.True(s.AcknowledgeEvent(eligible.Reservation!)); // simulated durable success

        // Dwell satisfied again immediately, but the 30s cooldown blocks.
        Assert.False(Single(s, T0.AddSeconds(0.4), Known(5)).FireKnownEvent);
        // P3: a 30-second observation gap expires the track. Cooldown expiry
        // does not substitute for fresh consecutive recognition evidence.
        Assert.False(Single(s, T0.AddSeconds(31), Known(5)).FireKnownEvent);
        Assert.True(Single(s, T0.AddSeconds(31.1), Known(5)).FireKnownEvent);
    }

    // ------------------------------------------------------------------
    // CtcGreedyDecoder: text + sequence confidence
    // ------------------------------------------------------------------

    /// <summary>Builds logits for T timesteps over C classes where the
    /// chosen class gets `hot` and the rest 0 - softmax prob of the
    /// argmax is then exp(hot)/(exp(hot)+C-1).</summary>
    private static float[] Logits(int classes, float hot, params int[] argmax)
    {
        var data = new float[argmax.Length * classes];
        for (int t = 0; t < argmax.Length; t++)
            data[t * classes + argmax[t]] = hot;
        return data;
    }

    [Fact]
    public void Ctc_CollapsesBlanksAndRepeats_WithConfidence()
    {
        // charset "AB": class1=A class2=B. Raw: - A A - B B  => "AB".
        var data = Logits(3, 6f, 0, 1, 1, 0, 2, 2);

        var (text, conf) = CtcGreedyDecoder.Decode(data, 6, 3, "AB");

        Assert.Equal("AB", text);
        double expected = Math.Exp(6) / (Math.Exp(6) + 2); // per emitted step
        Assert.Equal(expected, conf, 3);
        Assert.InRange(conf, 0.9, 1.0);
    }

    [Fact]
    public void Ctc_AllBlank_IsEmptyZeroConfidence()
    {
        var data = Logits(3, 6f, 0, 0, 0, 0);
        var (text, conf) = CtcGreedyDecoder.Decode(data, 4, 3, "AB");
        Assert.Equal("", text);
        Assert.Equal(0, conf);
    }

    [Fact]
    public void Ctc_WeakLogits_LowerConfidence()
    {
        var sharp = CtcGreedyDecoder.Decode(Logits(3, 8f, 1, 2), 2, 3, "AB");
        var weak = CtcGreedyDecoder.Decode(Logits(3, 0.5f, 1, 2), 2, 3, "AB");

        Assert.Equal(sharp.Text, weak.Text);
        Assert.True(weak.Confidence < sharp.Confidence);
        Assert.InRange(weak.Confidence, 0.0, 0.6);
    }

    [Fact]
    public void Ctc_DefectiveInput_IsEmpty()
    {
        Assert.Equal(("", 0.0), CtcGreedyDecoder.Decode(Array.Empty<float>(), 0, 3, "AB"));
        Assert.Equal(("", 0.0), CtcGreedyDecoder.Decode(new float[2], 2, 1, "AB"));
    }

    // ------------------------------------------------------------------
    // PlateLineSplitter: band selection survives tall headers
    // ------------------------------------------------------------------

    [Fact]
    public void SelectLineBands_TallProvinceHeader_CannotDisplaceRealSecondLine()
    {
        const int height = 100;
        var bands = new List<(int Start, int End)>
        {
            (0, 24),   // "PUNJAB" header: tall enough to pass the filter
            (30, 62),  // real line 1 (32 rows)
            (68, 94)   // real line 2 (26 rows)
        };

        var picked = PlateLineSplitter.SelectLineBands(bands, height);

        // Old rule (top two by position) picked header + line1 and lost
        // line 2; the size rule keeps the two largest, in reading order.
        Assert.Equal(new[] { (30, 62), (68, 94) }, picked);
    }

    [Fact]
    public void SelectLineBands_FiltersShortBands_KeepsOrder()
    {
        var bands = new List<(int Start, int End)> { (0, 10), (20, 60), (70, 80) };
        var picked = PlateLineSplitter.SelectLineBands(bands, 100);
        Assert.Single(picked);
        Assert.Equal((20, 60), picked[0]);
    }

    [Fact]
    public void ComputeBands_FindsContiguousInkRegions()
    {
        var rows = new double[40];
        for (int i = 5; i < 15; i++) rows[i] = 30;
        for (int i = 22; i < 34; i++) rows[i] = 28;

        var bands = PlateLineSplitter.ComputeBands(rows, 30, 40);

        Assert.Equal(2, bands.Count);
        Assert.Equal((5, 15), bands[0]);
        Assert.Equal((22, 34), bands[1]);
    }

    // ------------------------------------------------------------------
    // PlateTextArbiter: confidence + format-aware choice
    // ------------------------------------------------------------------

    [Fact]
    public void Arbiter_ConfidentDirectRead_BeatsGarbageLineSplit()
    {
        // The exact failure the old "lines always win" rule caused.
        var choice = PlateTextArbiter.Choose(
            "LEB5700", 0.90,
            new[] { "IIL" }, new[] { 0.22 });

        Assert.Equal("LEB5700", choice.Text);
        Assert.Equal("direct", choice.Source);
    }

    [Fact]
    public void Arbiter_ConfidentTwoLineRead_BeatsWeakDirect()
    {
        var choice = PlateTextArbiter.Choose(
            "E85", 0.30,
            new[] { "LEB", "5700" }, new[] { 0.85, 0.88 });

        Assert.Equal("LEB5700", choice.Text);
        Assert.Equal("lines", choice.Source);
        Assert.Equal(0.85, choice.Confidence, 3); // weakest line
    }

    [Fact]
    public void Arbiter_FormatBonus_BreaksNearTieTowardPlateShapedText()
    {
        // Similar confidence; only the direct read looks like a plate.
        var choice = PlateTextArbiter.Choose(
            "ABC123", 0.60,
            new[] { "AB", "12CD" }, new[] { 0.62, 0.62 });

        Assert.Equal("ABC123", choice.Text);
    }

    [Fact]
    public void Arbiter_SingleAvailablePath_Wins()
    {
        Assert.Equal("lines",
            PlateTextArbiter.Choose("", 0, new[] { "ICT123" }, new[] { 0.5 }).Source);
        Assert.Equal("direct",
            PlateTextArbiter.Choose("ICT123", 0.5,
                Array.Empty<string>(), Array.Empty<double>()).Source);
        Assert.Equal("none",
            PlateTextArbiter.Choose("", 0,
                Array.Empty<string>(), Array.Empty<double>()).Source);
    }

    [Fact]
    public void Arbiter_FormatBonus_Families()
    {
        Assert.Equal(0.15, PlateTextArbiter.FormatBonus("LEB5700"), 3);
        Assert.Equal(0.15, PlateTextArbiter.FormatBonus("ABC123A"), 3);
        Assert.Equal(0.05, PlateTextArbiter.FormatBonus("A12345"), 3);
        Assert.Equal(0.0, PlateTextArbiter.FormatBonus("123ABC"), 3);
        Assert.Equal(0.0, PlateTextArbiter.FormatBonus(""), 3);
    }

    // ------------------------------------------------------------------
    // PlateEventGate: per-(camera, plate) cooldown + per-camera floor
    // ------------------------------------------------------------------

    [Fact]
    public void PlateGate_SamePlate_BlockedForCooldown_DifferentPlatePassesAfterFloor()
    {
        var gate = new PlateEventGate();

        Assert.True(gate.Pass("Gate_1", "LEB5700", T0, 15, 2));

        // Same plate again inside the cooldown: blocked.
        Assert.False(gate.Pass("Gate_1", "LEB5700", T0.AddSeconds(8), 15, 2));

        // DIFFERENT car 8s later: this was dropped entirely before R1.
        Assert.True(gate.Pass("Gate_1", "AFR302", T0.AddSeconds(8), 15, 2));

        // A third plate inside the 2s per-camera floor: absorbed.
        Assert.False(gate.Pass("Gate_1", "XYZ999", T0.AddSeconds(9), 15, 2));

        // Other cameras are independent.
        Assert.True(gate.Pass("Gate_2", "LEB5700", T0.AddSeconds(9), 15, 2));
    }

    [Fact]
    public void PlateGate_BlockedAttempt_DoesNotRefreshCooldown()
    {
        var gate = new PlateEventGate();

        Assert.True(gate.Pass("Gate_1", "LEB5700", T0, 15, 0));
        Assert.False(gate.Pass("Gate_1", "LEB5700", T0.AddSeconds(10), 15, 0));

        // 16s after the ORIGINAL pass (not the blocked attempt).
        Assert.True(gate.Pass("Gate_1", "LEB5700", T0.AddSeconds(16), 15, 0));
    }
}
