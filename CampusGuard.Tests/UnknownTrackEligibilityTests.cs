using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

// Actual worker -> stabilizer -> RecordAccessEventCommandHandler, with the
// existing isolated database/disabled transports. Boxes test policy, not re-ID.
public sealed partial class RecognitionFailureTests
{
    private static Fixture UnknownEligibilityFixture()
    {
        var f = new Fixture();
        // Event admission is the subject here; P4.1 separately verifies real crops.
        // P4.2 groups alerts without suppressing any admitted observation.
        f.Settings.SaveUnknownSnapshots = false;
        f.Settings.SaveMatchSnapshots = false;
        return f;
    }

    private static FixedDetector TwoUnknownFaces(bool reverse = false) => new(reverse
        ? new[] { FaceAt(200, .99f), FaceAt(50, .99f) }
        : new[] { FaceAt(50, .99f), FaceAt(200, .99f) });

    private static void AssertUnknownAdmissions(Fixture f, int count)
    {
        var commands = f.Mediator.Commands.Where(c => c.Category == "Unknown").ToArray();
        Assert.Equal(count, commands.Length);
        Assert.All(commands, c => { Assert.False(c.IsMatch); Assert.Null(c.PersonId); });
        var rows = f.Db.GetRecentAccessLogs(1000).Where(r => r.CameraId == Camera && r.Category == "Unknown").ToArray();
        Assert.Equal(count, rows.Length);
        Assert.Equal(count, rows.Select(r => r.Id).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.False(row.IsMatch); Assert.Null(row.PersonId);
            Assert.Equal("Reject", row.Decision); // actual restricted-area policy
            var alert = Assert.Single(f.Db.GetRecentAlerts(1000), a =>
                f.Db.GetAlertObservations(a.Id, limit: 100).Any(o => o.AccessLogId == row.Id));
            Assert.Equal(Camera, alert.AlertSource);
            Assert.Contains("RESTRICTED AREA VIOLATION", alert.Message);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P4_TwoEligibleUnknownTracksEachReachHandlerAndAlert(bool reverse)
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(1, T0, detector: TwoUnknownFaces());
        Assert.Empty(f.Mediator.Commands);
        await f.Process(2, T0.AddMilliseconds(300), detector: TwoUnknownFaces(reverse));
        AssertUnknownAdmissions(f, 2);
    }

    [Fact]
    public async Task P4_StaggeredUnknownDoesNotWaitForOtherTracksCooldown()
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        AssertUnknownAdmissions(f, 1);
        await f.Process(3, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 1); // new B has no dwell yet
        await f.Process(4, T0.AddMilliseconds(700), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2); // well inside A's 30-second cooldown
    }

    [Fact]
    public async Task P4_ContinuouslyObservedUnknownDoesNotRepeatEvenAfterCooldown()
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        for (int i = 1; i <= 70; i++) await f.Process(i + 2, T0.AddSeconds(.3 + i * .5));
        AssertUnknownAdmissions(f, 1);
        await f.Process(73, T0.AddSeconds(35.4), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(74, T0.AddSeconds(35.5)); await f.Process(75, T0.AddSeconds(35.8));
        AssertUnknownAdmissions(f, 1); // brief rejection does not re-arm a sent track
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P4_InterruptedTrackEarnsOwnDwellWithoutResettingOtherTrack(bool missing)
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(1, T0, detector: TwoUnknownFaces());
        var interruption = new FixedDetector(missing ? new[] { FaceAt(50, .99f) }
            : new[] { FaceAt(50, .99f), FaceAt(200, .1f) });
        await f.Process(2, T0.AddMilliseconds(100), detector: interruption);
        await f.Process(3, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 1); // A qualified; B starts fresh at .3
        await f.Process(4, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 1);
        await f.Process(5, T0.AddMilliseconds(600), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2);
    }

    [Fact]
    public async Task P4_CamerasKeepIndependentUnknownEligibilityAndEvidence()
    {
        using var f = UnknownEligibilityFixture(); f.Register(1, 2);
        // Deliberately identical display names/boxes; runtime camera keys isolate state.
        await f.Process(1, T0, detector: TwoUnknownFaces());
        await f.Process(1, T0.AddMilliseconds(100), detector: TwoUnknownFaces(), cameraId: 2);
        await f.Process(2, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        f.Embedder.Mode = "null";
        await f.Process(3, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        f.Embedder.Mode = "healthy";
        await f.Process(2, T0.AddMilliseconds(500), detector: TwoUnknownFaces(), cameraId: 2);
        AssertUnknownAdmissions(f, 4);
        Assert.False(f.CurrentHealth()); Assert.True(f.CurrentHealth("camera:2"));
    }

    [Theory]
    [InlineData("expiry")]
    [InlineData("epoch")]
    [InlineData("failure")]
    public async Task P4_NewTrackHasFreshDwellAndNoRetiredUnknownCooldown(string reset)
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        AssertUnknownAdmissions(f, 1);
        long epoch = 1;
        var start = T0.AddSeconds(1.5); // default: old track expires before association
        if (reset == "epoch") { f.Register(2); epoch = 2; start = T0.AddMilliseconds(400); }
        if (reset == "failure")
        {
            f.Embedder.Mode = "null"; await f.Process(3, T0.AddMilliseconds(400));
            f.Embedder.Mode = "healthy"; start = T0.AddMilliseconds(500);
        }
        await f.Process(4, start, epoch: epoch);
        AssertUnknownAdmissions(f, 1);
        await f.Process(5, start.AddMilliseconds(300), epoch: epoch);
        AssertUnknownAdmissions(f, 2);
        // A new geometric track is NOT proof of a different physical person.
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("null")]
    [InlineData("unavailable")]
    public async Task P4_RejectedOrUnavailableFramesCannotEstablishUnknownDwell(string mode)
    {
        using var f = UnknownEligibilityFixture();
        f.Embedder.Mode = mode == "quality" ? "healthy" : mode;
        var detector = mode == "quality"
            ? new FixedDetector(new[] { FaceAt(50, .1f), FaceAt(200, .1f) }) : TwoUnknownFaces();
        await f.Process(1, T0, detector: detector);
        await f.Process(2, T0.AddMilliseconds(300), detector: detector);
        Assert.Empty(f.Mediator.Commands);
        AssertUnknownAdmissions(f, 0);
        f.Embedder.Mode = "healthy";
        await f.Process(3, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(700), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2);
    }

    [Fact]
    public async Task P4_DuplicateDemotionAndHeldLabelsCannotFabricateUnknownEligibility()
    {
        using var f = UnknownEligibilityFixture(); f.Known();
        var known = f.Gallery.Result;
        var unknown = new FaceMatch(null, "Unknown", .1, false, PersonCategory.Normal);
        var gallery = new HandoverGallery(); f.UseGallery(gallery);
        // Both boxes repeatedly claim the same person: weaker one is demoted.
        foreach (var match in new[] { known, known with { Similarity = .8 }, known, known with { Similarity = .8 } })
            gallery.Results.Enqueue(match);
        await f.Process(1, T0, detector: TwoUnknownFaces());
        await f.Process(2, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        AssertUnknownAdmissions(f, 0); // display Unknown is not valid Unknown evidence
        await f.Process(3, T0.AddMilliseconds(400),
            detector: new FixedDetector(new[] { FaceAt(50, .1f), FaceAt(200, .1f) }));
        Assert.Single(f.Mediator.Commands); // held A and rejected B cannot fire
        gallery.Results.Enqueue(known); gallery.Results.Enqueue(unknown);
        await f.Process(4, T0.AddMilliseconds(500), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 0);
        gallery.Results.Enqueue(known); gallery.Results.Enqueue(unknown);
        await f.Process(5, T0.AddMilliseconds(600), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 0);
        gallery.Results.Enqueue(known); gallery.Results.Enqueue(unknown);
        await f.Process(6, T0.AddMilliseconds(800), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 1); Assert.Equal(2, f.Mediator.Commands.Count);
        Assert.Empty(gallery.Results);
    }

    [Fact]
    public async Task P4_ReviewKeepsOwnPolicyAndRepairRequiresFreshUnknownDwell()
    {
        using var f = UnknownEligibilityFixture(); var g = CoverageGallery(f);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        g.Embedder.Probe = CoverageVector(1, 0); g.Embedder.Alternate = true;
        await f.Process(1, T0, detector: TwoUnknownFaces());
        await f.Process(2, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.All(f.Mediator.Commands, AssertReview);
        AssertUnknownAdmissions(f, 0);
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        g.Embedder.Alternate = false; g.Embedder.Probe = CoverageVector(0, 0, 1);
        await f.Process(3, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        Assert.Equal(2, f.Mediator.Commands.Count);
        await f.Process(4, T0.AddMilliseconds(700), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2); Assert.Equal(4, f.Mediator.Commands.Count);
    }

    [Fact]
    public async Task P4_ReviewResetRetainsSameTrackUnknownCooldown()
    {
        using var f = UnknownEligibilityFixture(); var g = CoverageGallery(f);
        g.Embedder.Probe = CoverageVector(0, 0, 1);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        AssertUnknownAdmissions(f, 1);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(3, T0.AddMilliseconds(400)); AssertReview(f.Mediator.Commands[1]);
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(4, T0.AddMilliseconds(500)); await f.Process(5, T0.AddMilliseconds(800));
        AssertUnknownAdmissions(f, 1); // reset evidence must not erase admission history
        for (int i = 1; i <= 60; i++) await f.Process(i + 5, T0.AddSeconds(.8 + i * .5));
        AssertUnknownAdmissions(f, 2);
    }

    [Fact]
    public async Task P4_StaleCancelledAndRetiredResultsCannotQualifyUnknownTracks()
    {
        using var f = UnknownEligibilityFixture();
        await f.Process(10, T0, detector: TwoUnknownFaces());
        await f.Process(9, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await f.Process(11, T0.AddMilliseconds(400), token: cancelled.Token, detector: TwoUnknownFaces());
        Assert.Empty(f.Mediator.Commands);
        f.Register(2);
        await f.Process(12, T0.AddMilliseconds(500), epoch: 1, detector: TwoUnknownFaces());
        await f.Process(1, T0.AddMilliseconds(600), epoch: 2, detector: TwoUnknownFaces());
        Assert.Empty(f.Mediator.Commands);
        await f.Process(2, T0.AddMilliseconds(900), epoch: 2, detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2);
        Assert.Equal(new FrameOrderingStatistics(3, 1, 1, 1, 0), f.Stabilizer.GetOrderingStatistics()["camera:1"]);
    }

    [Fact]
    public async Task P4_ReversedCompletionCannotDonateUnknownDwellToNewerTracks()
    {
        using var f = UnknownEligibilityFixture(); using var delayed = new DelayedDetector();
        var old = Task.Run(() => f.Process(1, T0, detector: delayed));
        try
        {
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await f.Process(2, T0.AddMilliseconds(300), detector: TwoUnknownFaces());
        }
        finally { delayed.Release.Set(); await old.WaitAsync(TimeSpan.FromSeconds(5)); }
        await f.Process(3, T0.AddMilliseconds(400), detector: TwoUnknownFaces());
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(600), detector: TwoUnknownFaces());
        AssertUnknownAdmissions(f, 2);
        Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].StaleResults);
    }

    [Theory]
    [InlineData("expiry")]
    [InlineData("epoch")]
    [InlineData("failure")]
    public async Task P4_KnownCooldownSurvivesTrackReplacementAndUnknownAdmission(string reset)
    {
        using var f = UnknownEligibilityFixture(); f.Known();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        long epoch = 1;
        var start = T0.AddSeconds(1.5);
        if (reset == "epoch") { f.Register(2); epoch = 2; start = T0.AddMilliseconds(200); }
        if (reset == "failure")
        {
            f.Embedder.Mode = "null"; await f.Process(3, T0.AddMilliseconds(200));
            f.Embedder.Mode = "healthy"; start = T0.AddMilliseconds(300);
        }
        HandoverUnknown(f);
        await f.Process(4, start, epoch: epoch); await f.Process(5, start.AddMilliseconds(300), epoch: epoch);
        AssertUnknownAdmissions(f, 1);
        f.Known();
        await f.Process(6, start.AddMilliseconds(400), epoch: epoch);
        await f.Process(7, start.AddMilliseconds(500), epoch: epoch);
        Assert.Single(f.Mediator.Commands, c => c.IsMatch); // fresh confirmation cannot bypass Known cooldown
        await f.Process(8, T0.AddSeconds(31), epoch: epoch);
        Assert.Single(f.Mediator.Commands, c => c.IsMatch); // expired track also needs fresh confirmation
        await f.Process(9, T0.AddSeconds(31.1), epoch: epoch);
        Assert.Equal(2, f.Mediator.Commands.Count(c => c.IsMatch));
        AssertUnknownAdmissions(f, 1);
    }
}
