using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private sealed class DuplicateGallery : IFaceGallery
    {
        private Queue<FaceMatch> _matches = new();
        public GalleryLoadState LoadState => GalleryLoadState.Ready;
        public void Load() { }
        public void Frame(params FaceMatch[] matches) => _matches = new(matches);
        public FaceMatch Match(float[] embedding) => _matches.Dequeue();
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 2)]
    public async Task P5_DuplicateWinnerPersistsItsOwnCropRegardlessOfOrder(bool weakerFirst, bool reverseNextFrame, int confirmations)
    {
        using var f = new Fixture(); SetSnapshotImage(f); f.Settings.KnownConfirmFrames = confirmations;
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p5-order.db")); SeedGroupingCamera(db, Camera);
        int id = db.SavePerson(new Person { Name = "Duplicate A", Status = "Active" });
        var gallery = new DuplicateGallery(); f.UseGallery(gallery);
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, db, clock);
        async Task Frame(int n, bool weakFirst)
        {
            gallery.Frame(weakFirst ? new(id, "A", .7, true, "Normal") : new(id, "A", .95, true, "Normal"),
                weakFirst ? new(id, "A", .95, true, "Normal") : new(id, "A", .7, true, "Normal"));
            var faces = new[] { FaceAt(50, .99f), FaceAt(310, .99f) };
            await f.Process(n, T0.AddSeconds(n * .1), detector: new FixedDetector(weakFirst ? faces : faces.Reverse().ToArray()));
        }
        await Frame(1, weakerFirst);
        if (confirmations > 1) Assert.Empty(db.GetRecentAccessLogs(100));
        await Frame(2, reverseNextFrame ? !weakerFirst : weakerFirst);
        var winner = Assert.Single(db.GetRecentAccessLogs(100));
        Assert.Equal(id, winner.PersonId); Assert.True(winner.IsMatch); Assert.Equal(.95, winner.Similarity);
        AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), winner.SnapshotFile!)), 1, "Winning second box");
        for (int i = 3; i < 8; i++) await Frame(i, i % 2 == 0);
        Assert.Single(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetUnknownPersons());
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
    }

    [Fact]
    public async Task P5_QualityHeldWinnerDoesNotDonateConfirmationAndDistinctIdentitiesRemainIndependent()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p5-quality.db")); SeedGroupingCamera(db, Camera);
        int a = db.SavePerson(new Person { Name = "Same name", RegistrationNo = "A", Status = "Active" });
        int b = db.SavePerson(new Person { Name = "Same name", RegistrationNo = "B", Status = "Active" });
        var gallery = new DuplicateGallery(); f.UseGallery(gallery);
        AttachGroupingDatabase(f, db, new GroupingClock(T0));
        gallery.Frame(new FaceMatch(a, "Same name", .95, true, "Normal")); await f.Process(1, T0);
        // A held high score still wins the existing ranking, but cannot fire.
        gallery.Frame(new FaceMatch(a, "Same name", .8, true, "Normal"));
        await f.Process(2, T0.AddSeconds(.1), detector: new FixedDetector(new[] { FaceAt(50, .1f), FaceAt(310, .99f) }));
        Assert.Empty(db.GetRecentAccessLogs(100)); Assert.Empty(db.GetUnknownPersons());
        for (int n = 3; n <= 4; n++)
        {
            gallery.Frame(new FaceMatch(a, "Same name", .95, true, "Normal"), new(b, "Same name", .9, true, "Normal"));
            await f.Process(n, T0.AddSeconds(n * .1), detector: SnapshotFaces(2));
            if (n == 3) Assert.Empty(db.GetRecentAccessLogs(100));
        }
        Assert.Equal(new[] { a, b }, db.GetRecentAccessLogs(100).Select(r => r.PersonId!.Value).OrderBy(id => id));
        Assert.Empty(db.GetUnknownPersons());
    }

    [Theory]
    [InlineData("Before")]
    [InlineData("AfterThrow")]
    public async Task P5_PendingDuplicateWinnerReconcilesWithoutStrandingFreshWinnerOrOtherCamera(string failure)
    {
        using var f = new Fixture(); SetSnapshotImage(f); f.Settings.KnownConfirmFrames = 1; f.Register(1, 2);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p5-pending.db")); SeedGroupingCamera(db, Camera);
        int id = db.SavePerson(new Person { Name = "A", Status = "Active" });
        var gallery = new DuplicateGallery(); f.UseGallery(gallery);
        var (effective, fault) = ObservationFault(db, failure);
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        async Task Frame(int n, bool oldWinner, int camera = 1)
        {
            gallery.Frame(new(id, "A", oldWinner ? .95 : .7, true, "Normal"), new(id, "A", oldWinner ? .7 : .95, true, "Normal"));
            await f.Process(n, T0.AddSeconds(n * .1), detector: SnapshotFaces(2), cameraId: camera);
        }
        await Frame(1, true);
        Assert.Equal(1, f.Worker.PendingRecognitionObservationCount);
        var oldKey = Assert.Single(f.Worker.GetPendingRecognitionObservations()).EventId;
        await Frame(2, false); await Frame(3, false);
        Assert.Equal(1, fault.Saves); // unresolved receipt cannot be replaced by a second same-person observation
        fault.Mode = ""; fault.HideReceipts = false;
        await Frame(1, false, 2); Assert.Equal(2, fault.Saves); // other camera remains independent
        await f.Worker.RetryPendingRecognitionObservationsAsync(T0.AddSeconds(5), default);
        Assert.NotNull(db.GetRecognitionObservation(oldKey)); Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        await Frame(4, false); await Frame(5, false);
        Assert.Equal(3, db.GetRecentAccessLogs(100).Count()); // historical + other camera + fresh winner
        Assert.All(db.GetRecentAccessLogs(100), r => { Assert.Equal(id, r.PersonId); Assert.True(r.IsMatch); });
        Assert.Empty(db.GetUnknownPersons());
        Assert.True(db.IsRecognitionObservationHistorical(db.GetRecognitionObservation(oldKey)!.Id));
    }
}
