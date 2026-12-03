using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

// Production worker -> stabilizer -> event handler, with isolated data and no
// running host or hardware. Synthetic boxes/matches test state semantics only.
public sealed partial class RecognitionFailureTests
{
    private static void HandoverUnknown(Fixture f) =>
        f.Gallery.Result = new(null, "Unknown", .1, false, PersonCategory.Normal);

    [Theory]
    [InlineData(50)]
    [InlineData(65)]
    public async Task P3_ValidUnknownCannotInheritKnownIdentityAtOverlappingBox(int x)
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        HandoverUnknown(f);
        var detector = new FixedDetector(new[] { FaceAt(x, .99f) });
        await f.Process(3, T0.AddMilliseconds(200), detector: detector);
        Assert.Contains("Unknown", f.Logger.Entries.Last());
        Assert.Single(f.Mediator.Commands); // fresh Unknown dwell, no inherited age
        await f.Process(4, T0.AddMilliseconds(500), detector: detector);
        Assert.Equal(2, f.Mediator.Commands.Count);
        var unknown = f.Mediator.Commands[1];
        Assert.False(unknown.IsMatch); Assert.Null(unknown.PersonId); Assert.Equal("Unknown", unknown.Category);
        Assert.Contains(f.Db.GetRecentAccessLogs(100), row => row.CameraId == Camera && !row.IsMatch && row.PersonId == null);
    }

    [Fact]
    public async Task P3_PreviousKnownCannotPermanentlySuppressUnknownEvent()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        HandoverUnknown(f);
        for (int i = 1; i <= 12; i++) await f.Process(i + 2, T0.AddMilliseconds(100 + i * 300));
        Assert.Single(f.Mediator.Commands, c => c.Category == "Unknown");
        Assert.Single(f.Mediator.Commands, c => c.IsMatch);
    }

    [Fact]
    public async Task P3_ExpiredOverlappingTrackCannotCompleteOldConfirmation()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0);
        await f.Process(2, T0.AddSeconds(2));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(3, T0.AddSeconds(2.1));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task P3_ExpiredTrackCannotBeRevivedByQualityRejectedDetection()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0);
        await f.Process(2, T0.AddSeconds(1.1), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        Assert.Contains("Low quality", f.Logger.Entries.Last());
        Assert.Empty(f.Mediator.Commands);
    }

    [Fact]
    public async Task P3_BriefQualityRejectionRequiresActualConsecutiveKnownMatches()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(100), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(300));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        Assert.DoesNotContain(f.Db.GetUnknownPersons(), row => row.CameraId == Camera);
    }

    [Fact]
    public async Task P3_HeldFramesCannotCompleteNewIdentityCardVerification()
    {
        using var f = new Fixture(); f.Known(); f.Settings.LivenessEnabled = true;
        int b = f.Db.SavePerson(new Person { Name = "Handover B", RegistrationNo = "P3-B", Status = "Active" });
        f.Db.SaveCamera(new CameraDevice { Id = f.Db.GetCameras().Single(c => c.Name == Camera).Id,
            Name = Camera, Enabled = true, Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.AccessVerification,
            AssociatedAccessPointId = "P3-reader" });
        var card = await f.Handler.Handle(new RecordAccessEventCommand(b, null, "P3-reader", 1, true,
            "Entry", true, 1, PersonCategory.Normal, null, EventClassification: EventClassification.Access,
            FaceVerificationRequired: true, CredentialReference: "P3-card", CorrelationReplayKey: "P3-replay"), default);
        await f.Process(1, T0); // A's partial confirmation cannot be donated to B
        f.Gallery.Result = new(b, "Handover B", .9, true, PersonCategory.Normal);
        var overlap = new FixedDetector(new[] { FaceAt(65, .99f) });
        await f.Process(2, T0.AddMilliseconds(100), detector: overlap);
        await f.Process(3, T0.AddMilliseconds(200), detector: new FixedDetector(new[] { FaceAt(65, .1f) }));
        await f.Process(4, T0.AddMilliseconds(300), detector: overlap);
        Assert.Empty(f.Mediator.Commands);
        Assert.Equal(AccessCorrelationState.AwaitingFace, f.Db.GetAccessCorrelation(card.Id)!.State);
        await f.Process(5, T0.AddMilliseconds(400), detector: overlap);
        Assert.Equal(b, Assert.Single(f.Mediator.Commands).PersonId);
        Assert.Equal(AccessCorrelationState.Granted, f.Db.GetAccessCorrelation(card.Id)!.State);
    }

    [Fact]
    public async Task P3_InitialPoorQualityCannotDonateAgeToUnknownDwell()
    {
        using var f = new Fixture();
        await f.Process(1, T0, detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(2, T0.AddMilliseconds(300));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(3, T0.AddMilliseconds(600));
        Assert.Equal("Unknown", Assert.Single(f.Mediator.Commands).Category);
    }

    [Fact]
    public async Task P3_PoorQualityBreaksUnknownDwellWithoutBecomingUnknownEvidence()
    {
        using var f = new Fixture();
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(100), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(3, T0.AddMilliseconds(300)); Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(600));
        Assert.Equal("Unknown", Assert.Single(f.Mediator.Commands).Category);
    }

    [Fact]
    public async Task P3_MissingDetectionBreaksConsecutiveKnownConfirmation()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0);
        await f.Process(2, T0.AddMilliseconds(100), detector: new EmptyDetector());
        await f.Process(3, T0.AddMilliseconds(200)); Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(300)); Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task P3_NewUnknownPeriodDoesNotInheritSentFlagButRetainsSharedCooldown()
    {
        using var f = new Fixture(); f.Settings.EventCooldownSeconds = 1; // test-only shorter clock window
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        Assert.Equal("Unknown", Assert.Single(f.Mediator.Commands).Category);
        f.Known(); await f.Process(3, T0.AddMilliseconds(400)); await f.Process(4, T0.AddMilliseconds(500));
        Assert.Equal(2, f.Mediator.Commands.Count);
        HandoverUnknown(f);
        await f.Process(5, T0.AddMilliseconds(600)); await f.Process(6, T0.AddMilliseconds(900));
        Assert.Equal(2, f.Mediator.Commands.Count); // dwell satisfied, shared Unknown cooldown still blocks
        await f.Process(7, T0.AddMilliseconds(1400));
        Assert.Equal(3, f.Mediator.Commands.Count); Assert.Equal("Unknown", f.Mediator.Commands[2].Category);
    }
    [Fact]
    public async Task P3_ConfirmedKnownToDifferentKnownRequiresFreshConfirmationAndKeepsCooldowns()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        int b = f.Db.SavePerson(new Person { Name = "Second known", RegistrationNo = "P3-KNOWN-B", Status = "Active" });
        f.Gallery.Result = new(b, "Second known", .9, true, PersonCategory.Normal);
        var overlap = new FixedDetector(new[] { FaceAt(65, .99f) });
        await f.Process(3, T0.AddMilliseconds(200), detector: overlap); Assert.Single(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(300), detector: overlap);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.Equal(b, f.Mediator.Commands[1].PersonId);
        f.Known(); await f.Process(5, T0.AddMilliseconds(400)); await f.Process(6, T0.AddMilliseconds(500));
        Assert.Equal(2, f.Mediator.Commands.Count); // returning A cannot bypass A's existing cooldown
        Assert.All(f.Mediator.Commands, c => Assert.True(c.IsMatch));
    }

    [Fact]
    public async Task P3_ConfirmedPersonBriefQualityDipDoesNotCreateUnknownOrDuplicateKnown()
    {
        using var f = new Fixture(); f.Known();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        await f.Process(3, T0.AddMilliseconds(200), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(4, T0.AddMilliseconds(300)); await f.Process(5, T0.AddMilliseconds(400));
        Assert.Equal(f.PersonId, Assert.Single(f.Mediator.Commands).PersonId);
        Assert.DoesNotContain(f.Db.GetUnknownPersons(), row => row.CameraId == Camera);
    }

    [Fact]
    public async Task P3_HandoverOnOneCameraDoesNotResetOtherCameraConfirmation()
    {
        using var f = new Fixture(); f.Known(); f.Register(1, 2);
        await f.Process(1, T0); await f.Process(1, T0, cameraId: 2);
        HandoverUnknown(f); await f.Process(2, T0.AddMilliseconds(100));
        f.Known(); await f.Process(2, T0.AddMilliseconds(200), cameraId: 2);
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        HandoverUnknown(f); await f.Process(3, T0.AddMilliseconds(400));
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.Equal("Unknown", f.Mediator.Commands[1].Category);
    }

    private sealed class HandoverGallery : IFaceGallery
    {
        public GalleryLoadState LoadState => GalleryLoadState.Ready;
        public Queue<FaceMatch> Results { get; } = new();
        public void Load() { }
        public FaceMatch Match(float[] embedding) => Results.Dequeue();
    }

    [Fact]
    public async Task P3_HandoverResetsOnlyAffectedFaceEvidence()
    {
        using var f = new Fixture(); f.Known();
        int b = f.Db.SavePerson(new Person { Name = "Unaffected face", RegistrationNo = "P3-OTHER", Status = "Active" });
        var aMatch = f.Gallery.Result;
        var bMatch = new FaceMatch(b, "Unaffected face", .9, true, PersonCategory.Normal);
        var unknown = new FaceMatch(null, "Unknown", .1, false, PersonCategory.Normal);
        var gallery = new HandoverGallery(); f.UseGallery(gallery);
        foreach (var match in new[] { aMatch, bMatch, unknown, bMatch, unknown, bMatch }) gallery.Results.Enqueue(match);
        var faces = new FixedDetector(new[] { FaceAt(50, .99f), FaceAt(200, .99f) });
        await f.Process(1, T0, detector: faces);
        await f.Process(2, T0.AddMilliseconds(100), detector: faces);
        Assert.Equal(b, Assert.Single(f.Mediator.Commands).PersonId);
        await f.Process(3, T0.AddMilliseconds(400), detector: faces);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.Equal("Unknown", f.Mediator.Commands[1].Category);
        Assert.Empty(gallery.Results);
    }

    [Fact]
    public async Task P3_InferenceFailureAndRejectedRecoveryCannotDonateUnknownDwell()
    {
        using var f = new Fixture(); f.Known(); await f.Process(1, T0);
        f.Embedder.Mode = "null"; await f.Process(2, T0.AddMilliseconds(100));
        Assert.Empty(f.Mediator.Commands); Assert.False(f.CurrentHealth());
        f.Embedder.Mode = "healthy"; HandoverUnknown(f);
        await f.Process(3, T0.AddMilliseconds(200));
        await f.Process(4, T0.AddMilliseconds(300), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        await f.Process(5, T0.AddMilliseconds(600)); Assert.Empty(f.Mediator.Commands);
        await f.Process(6, T0.AddMilliseconds(900));
        Assert.Equal("Unknown", Assert.Single(f.Mediator.Commands).Category);
        Assert.True(f.CurrentHealth());
    }

    [Fact]
    public async Task P3_CoverageReviewCannotInheritKnownOrDonateUnknownDwellAfterRepair()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        g.Embedder.Probe = CoverageVector(0, 0, 1);
        await f.Process(3, T0.AddMilliseconds(200)); AssertReview(f.Mediator.Commands[1]);
        await f.Process(4, T0.AddMilliseconds(300)); Assert.Equal(2, f.Mediator.Commands.Count);
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(5, T0.AddMilliseconds(400)); Assert.Equal(2, f.Mediator.Commands.Count);
        await f.Process(6, T0.AddMilliseconds(700));
        Assert.Equal(3, f.Mediator.Commands.Count); Assert.Equal("Unknown", f.Mediator.Commands[2].Category);
        Assert.Null(f.Mediator.Commands[2].PersonId);
    }

    [Fact]
    public async Task P3_LateUnknownResultCannotResetNewerKnownConfirmation()
    {
        using var f = new Fixture(); using var detector = new DelayedDetector();
        var old = Task.Run(() => f.Process(1, T0, detector: detector));
        try
        {
            await detector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.Known(); await f.Process(2, T0.AddMilliseconds(100));
            HandoverUnknown(f);
        }
        finally { detector.Release.Set(); await old.WaitAsync(TimeSpan.FromSeconds(5)); }
        f.Known(); await f.Process(3, T0.AddMilliseconds(200));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].StaleResults);
    }
}
