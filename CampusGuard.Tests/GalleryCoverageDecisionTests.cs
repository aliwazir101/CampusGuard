using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.CameraMatches.Queries;
using CampusGuard.Core.Application.Dashboard.Queries;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private const string CoverageCategory = "CoverageIncomplete";

    // Orthogonal enrollments and an equidistant probe test policy, not biometrics.
    private static float[] CoverageVector(float a, float b, float c = 0)
    {
        var result = new float[128]; result[0] = a; result[1] = b; result[2] = c;
        return result;
    }

    private sealed class CoverageEmbedder : IFaceEmbedder
    {
        public float[] Probe { get; set; } = CoverageVector(1, 1);
        public bool Alternate { get; set; }
        private int _calls;
        public float[] GetEmbedding(byte[] bytes)
        {
            if (bytes.Length == 1) return bytes[0] == 1 ? CoverageVector(1, 0) : CoverageVector(0, 1);
            return Alternate && ++_calls % 2 == 0 ? CoverageVector(0, 0, 1) : Probe;
        }
    }

    private static (OpenCvFaceGallery Gallery, CoverageEmbedder Embedder, string PhotoB, int PersonB) CoverageGallery(Fixture f)
    {
        // Demo profiles are not part of this disposable enrollment roster.
        foreach (var person in f.Db.GetPersons().Where(p => p.Id != f.PersonId).ToArray()) f.Db.DeletePerson(person.Id);
        int b = f.Db.SavePerson(new Person { Name = "Coverage B", RegistrationNo = "COVER-B", Status = "Active" });
        foreach (var (id, marker) in new[] { (f.PersonId, (byte)1), (b, (byte)2) })
        {
            string folder = Path.Combine(f.EnrollRoot, $"person-{id:D8}"); Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "photo.jpg"), new[] { marker });
        }
        var embedder = new CoverageEmbedder();
        var gallery = new OpenCvFaceGallery(NullLogger<OpenCvFaceGallery>.Instance, new Detector(), f.Aligner,
            embedder, f.Db, Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        f.UseGallery(gallery); f.UseEmbedder(embedder); f.LoadGallery();
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        return (gallery, embedder, Path.Combine(f.EnrollRoot, $"person-{b:D8}", "photo.jpg"), b);
    }

    [Fact]
    public void P22_RemovingCompetitorCannotPromoteAmbiguousProbe()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        var full = g.Gallery.Match(CoverageVector(1, 1));
        Assert.False(full.IsMatch); Assert.True(full.ReviewCandidate);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        Assert.Contains(g.PersonB, g.Gallery.Health.UncoveredPersonIds!);
        var incomplete = g.Gallery.Match(CoverageVector(1, 1));
        Assert.False(incomplete.IsMatch); Assert.Null(incomplete.PersonId);
    }

    [Fact]
    public async Task P22_ReviewCannotGrantPendingCard()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        f.Settings.LivenessEnabled = true;
        f.Db.SaveCamera(new CameraDevice { Id = f.Db.GetCameras().Single(c => c.Name == Camera).Id,
            Name = Camera, Enabled = true, Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.AccessVerification,
            AssociatedAccessPointId = "P22-reader" });
        var card = await f.Handler.Handle(new RecordAccessEventCommand(f.PersonId, null, "P22-reader", 1, true,
            "Entry", true, 1, PersonCategory.Normal, null, EventClassification: EventClassification.Access,
            FaceVerificationRequired: true, CredentialReference: "P22-card", CorrelationReplayKey: "P22-replay"), default);
        Assert.False(g.Gallery.Match(CoverageVector(1, 1)).IsMatch);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(300));
        Assert.Equal(AccessCorrelationState.AwaitingFace, f.Db.GetAccessCorrelation(card.Id)!.State);
        AssertReview(Assert.Single(f.Mediator.Commands));
    }

    [Fact]
    public async Task P22_MixedFacesProduceIndependentReviewEvidenceAndRestrictedMonitoring()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        g.Embedder.Probe = CoverageVector(1, 0); g.Embedder.Alternate = true;
        var detector = new FixedDetector(new[] { FaceAt(50, .99f), FaceAt(200, .99f) });
        await f.Process(1, T0, detector: detector); await f.Process(2, T0.AddMilliseconds(300), detector: detector);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.All(f.Mediator.Commands, AssertReview);
        Assert.All(f.Mediator.Commands, c => Assert.Contains(Directory.GetFiles(f.Root, "*.jpg", SearchOption.AllDirectories), path => Path.GetFileName(path) == c.SnapshotFile));
        var observations = f.Db.GetRecentAccessLogs(100).Where(e => e.CameraId == Camera).ToArray();
        Assert.Equal(2, observations.Length);
        Assert.All(observations, e => { Assert.Equal("Review", e.Decision); Assert.Null(e.PersonId); Assert.Null(e.UnknownPersonId); });
        var alerts = f.Db.GetRecentAlerts(1000).Where(a => observations.Any(e => a.AccessLogId == e.Id)).ToArray();
        // P4.2 operator grouping retains both independent Review observations.
        var groupAlert = Assert.Single(alerts);
        Assert.Equal(2, f.Db.GetObservationAlertGroup(groupAlert.Id)!.ObservationCount);
        Assert.Equal(observations.Select(e => e.Id).OrderBy(id => id),
            f.Db.GetAlertObservations(groupAlert.Id).Select(o => o.AccessLogId).OrderBy(id => id));
        Assert.All(alerts, a => { Assert.Contains("unverified", a.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("VIOLATION", a.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UNKNOWN person", a.Message, StringComparison.OrdinalIgnoreCase); });
        Assert.True(f.CurrentHealth());
    }

    [Fact]
    public void P22_MissingFolderDoesNotEraseExpectedEnrollmentRoster()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        string folder = Path.GetDirectoryName(g.PhotoB)!;
        // Move the test-owned folder outside this test's enrollment root.
        Directory.Move(folder, f.Root + "-missing-B"); f.LoadGallery();
        Assert.Equal(GalleryLoadState.Degraded, g.Gallery.LoadState);
        Assert.Contains(g.PersonB, g.Gallery.Health.UncoveredPersonIds!);
        Assert.False(g.Gallery.Match(CoverageVector(1, 0)).IsMatch);
    }

    [Fact]
    public async Task P22_HeldIdentityCannotBypassReviewAndRecoveryNeedsFreshConfirmation()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        await f.Process(1, T0); // partial confirmation, no event
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(2, T0.AddMilliseconds(100));
        AssertReview(Assert.Single(f.Mediator.Commands));
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(3, T0.AddMilliseconds(200));
        Assert.Single(f.Mediator.Commands);
        await f.Process(4, T0.AddMilliseconds(300));
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.True(f.Mediator.Commands[1].IsMatch);
    }

    [Fact]
    public async Task P22_HandlerCannotReinterpretCoverageReviewAsFormalKnown()
    {
        using var f = new Fixture();
        var log = await f.Handler.Handle(new RecordAccessEventCommand(f.PersonId, 99, Camera, .99, true,
            "Entry", true, 1, CoverageCategory, null, EventClassification: EventClassification.Access,
            VerificationLevel: VerificationLevel.Verified), default);
        Assert.Null(log.PersonId); Assert.Null(log.UnknownPersonId); Assert.False(log.IsMatch);
        Assert.Equal(EventClassification.Observation, log.EventClassification);
        Assert.Equal(VerificationLevel.Unverified, log.VerificationLevel); Assert.Equal("Review", log.Decision);
    }

    [Fact]
    public async Task P22_ReviewSurvivesDifferentFaceCountsAndQualityRejection()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        g.Embedder.Probe = CoverageVector(1, 0);
        await f.Process(1, T0); // held candidate must not bypass review on a low-quality crop
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(2, T0.AddMilliseconds(100), detector: new FixedDetector(new[] { FaceAt(50, .1f), FaceAt(200, .99f) }));
        AssertReview(Assert.Single(f.Mediator.Commands));
        await f.Process(3, T0.AddMilliseconds(200), detector: new FixedDetector(new[] { FaceAt(50, .99f) }));
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.All(f.Mediator.Commands, AssertReview);
        Assert.Contains("Identity unverified", f.Logger.Entries.Last());
    }

    [Fact]
    public async Task P22_RepairBetweenCameraFramesStillResetsConfirmation()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        await f.Process(1, T0);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(2, T0.AddMilliseconds(100)); Assert.Empty(f.Mediator.Commands);
        await f.Process(3, T0.AddMilliseconds(200)); Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task P22_UnknownDwellDoesNotIncludeTimeUnderCoverageReview()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(0, 0, 1);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(1, T0);
        // Keep the review track observed; P3 correctly expires an unobserved
        // track after one second. This test targets dwell across coverage repair.
        for (int i = 1; i <= 20; i++) await f.Process(i + 1, T0.AddSeconds(i * .5));
        AssertReview(Assert.Single(f.Mediator.Commands));
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(22, T0.AddSeconds(10.1)); await f.Process(23, T0.AddSeconds(10.2));
        Assert.Single(f.Mediator.Commands);
        await f.Process(24, T0.AddSeconds(10.4));
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.Equal("Unknown", f.Mediator.Commands[1].Category);
    }

    [Fact]
    public async Task P22_PreviouslyConfirmedIdentityCannotBypassReviewOrExistingCooldown()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(3, T0.AddMilliseconds(200)); AssertReview(f.Mediator.Commands[1]);
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(4, T0.AddMilliseconds(300)); await f.Process(5, T0.AddMilliseconds(400));
        Assert.Equal(2, f.Mediator.Commands.Count); // complete-gallery cooldown survives review
        await f.Process(6, T0.AddSeconds(31)); Assert.Equal(2, f.Mediator.Commands.Count);
        // P3: expired tracks must earn fresh confirmation even after cooldown.
        await f.Process(7, T0.AddSeconds(31.1)); Assert.Equal(3, f.Mediator.Commands.Count);
        Assert.True(f.Mediator.Commands[2].IsMatch);
    }

    [Fact]
    public async Task P22_ReviewKeepsCoverageHealthDegradedWithoutPerFaceFlapping()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); f.Register(1, 2);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        int notices = f.HealthAlerts().Count();
        for (int i = 1; i <= 40; i++)
        {
            g.Embedder.Probe = i % 2 == 0 ? CoverageVector(1, 0) : CoverageVector(0, 0, 1);
            await f.Process(i, T0.AddMilliseconds(i * 10));
        }
        await f.Process(1, T0, cameraId: 2);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.All(f.Mediator.Commands, AssertReview);
        Assert.True(f.CurrentHealth()); Assert.True(f.CurrentHealth("camera:2"));
        Assert.Equal(notices, f.HealthAlerts().Count());
        Assert.StartsWith("Degraded:", f.Health().Details);
        Assert.True(g.Gallery.Health.HasCoverageGap);
    }

    [Fact]
    public async Task P22_ReviewHonorsReversedCompletionEpochAndCancellation()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        using var detector = new DelayedDetector();
        var old = Task.Run(() => f.Process(1, T0, detector: detector));
        try
        {
            await detector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
            await f.Process(2, T0.AddMilliseconds(100));
        }
        finally { detector.Release.Set(); await old.WaitAsync(TimeSpan.FromSeconds(5)); }
        AssertReview(Assert.Single(f.Mediator.Commands));
        Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].StaleResults);
        f.Register(2);
        await f.Process(3, T0.AddMilliseconds(200), epoch: 1);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await f.Process(1, T0.AddMilliseconds(300), epoch: 2, token: cancelled.Token);
        Assert.Single(f.Mediator.Commands);
        File.Move(g.PhotoB + ".disabled", g.PhotoB); f.LoadGallery();
        await f.Process(1, T0.AddMilliseconds(400), epoch: 2); Assert.Single(f.Mediator.Commands);
        await f.Process(2, T0.AddMilliseconds(500), epoch: 2);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.True(f.Mediator.Commands[1].IsMatch);
        Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].InactiveEpochResults);
        Assert.Equal(1, f.Stabilizer.GetOrderingStatistics()["camera:1"].CancelledResults);
    }

    [Fact]
    public async Task P22_UnavailableInferenceStillSuppressesReviewEvidence()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        f.UseEmbedder(f.Embedder); f.Embedder.Mode = "unavailable";
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(1));
        Assert.Empty(f.Mediator.Commands); Assert.False(f.CurrentHealth());
        Assert.Empty(Directory.GetFiles(f.Root, "review_*.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public void P22_ExplicitPersonDeletionRemovesRosterButInactivePersonRemainsRequired()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        var person = f.Db.GetPersonById(g.PersonB)!; person.Status = "Inactive"; f.Db.SavePerson(person);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        Assert.Contains(g.PersonB, g.Gallery.Health.UncoveredPersonIds!);
        f.Db.DeletePerson(g.PersonB); f.LoadGallery();
        Assert.False(g.Gallery.Health.HasCoverageGap);
        Assert.Equal(f.PersonId, g.Gallery.Match(CoverageVector(1, 0)).PersonId);
    }

    [Fact]
    public async Task P22_ReviewRemainsDistinctInQueriesCountsAttendanceAndPresentation()
    {
        using var f = new Fixture(); var g = CoverageGallery(f);
        var dashboard = new GetDashboardStatsQueryHandler(f.Db);
        var before = await dashboard.Handle(new(), default);
        var cameras = new GetCameraMatchesQueryHandler(f.Db);
        var beforeCameras = await cameras.Handle(new(), default);
        File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        await f.Process(1, T0);
        var after = await dashboard.Handle(new(), default);
        Assert.Equal(before.KnownToday, after.KnownToday); Assert.Equal(before.UnknownToday, after.UnknownToday);
        Assert.Equal(before.GrantedToday, after.GrantedToday);
        var cameraResults = await cameras.Handle(new(), default);
        Assert.Equal(beforeCameras.Stats.UnknownToday, cameraResults.Stats.UnknownToday);
        Assert.Equal(beforeCameras.Stats.ReviewToday + 1, cameraResults.Stats.ReviewToday);
        var cameraEvent = Assert.Single(cameraResults.Events, e => e.CameraId == Camera);
        Assert.Equal(IdentityReview.Label, cameraEvent.PersonName); Assert.Equal(IdentityReview.Reason, cameraEvent.PersonType);
        var recent = await new GetRecentAccessLogsQueryHandler(f.Db).Handle(new(), default);
        Assert.Equal(IdentityReview.Label, Assert.Single(recent, e => e.CameraId == Camera).PersonName);
        var reports = await new GetReportEventsQueryHandler(f.Db).Handle(
            new(DateTime.Today, DateTime.Today, Camera, null, "Person"), default);
        Assert.Equal(IdentityReview.Label, Assert.Single(reports).Subject);
        var attendance = await new GetAttendanceRangeQueryHandler(f.Db).Handle(new(DateTime.Today, DateTime.Today), default);
        Assert.All(attendance.Where(row => row.PersonId == f.PersonId), row => Assert.Equal(0, row.DaysPresent));
        Assert.DoesNotContain(f.Db.GetUnknownPersons(), p => p.CameraId == Camera);
        var page = new CampusGuard.Web.Components.Pages.CameraMatches();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (string method in new[] { "PersonTypeLabel", "EffectiveCategoryLabel", "DecisionLabel", "DecisionReason", "FilterStatus" })
        {
            var label = (string)page.GetType().GetMethod(method, flags)!.Invoke(page, new object[] { cameraEvent })!;
            Assert.DoesNotContain("Unknown", label, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("verified identity", label, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class PausedLiveness : ILivenessDetector
    {
        public bool IsAvailable => true;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<LivenessResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LivenessResult> VerifyLivenessAsync(byte[] bytes, CoreFaceDetection face)
        { Entered.TrySetResult(); return Result.Task; }
    }

    [Fact]
    public async Task P22_CoverageChangeDuringLivenessCannotEmitAuthoritativeEvent()
    {
        using var f = new Fixture(); var g = CoverageGallery(f); g.Embedder.Probe = CoverageVector(1, 0);
        f.Settings.LivenessEnabled = true;
        var liveness = new PausedLiveness();
        typeof(CampusGuard.VisionWorker.HostedServices.CameraWorker).GetField("_liveness",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(f.Worker, liveness);
        await f.Process(1, T0);
        var pending = f.Process(2, T0.AddMilliseconds(100));
        try
        {
            await liveness.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        }
        finally { liveness.Result.TrySetResult(new(true, 1)); await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Empty(f.Mediator.Commands);
        await f.Process(3, T0.AddMilliseconds(200)); AssertReview(Assert.Single(f.Mediator.Commands));
    }

    private static void AssertReview(RecordAccessEventCommand c)
    {
        Assert.Equal(CoverageCategory, c.Category); Assert.False(c.IsMatch); Assert.Null(c.PersonId);
        Assert.Null(c.UnknownPersonId); Assert.Equal(EventClassification.Observation, c.EventClassification);
        Assert.Equal(VerificationLevel.Unverified, c.VerificationLevel);
    }
}
