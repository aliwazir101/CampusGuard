using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R2a: a camera template reaches, and leaves, the Worker's gallery
/// through the Enroll folder alone - the real OpenCvFaceGallery and the
/// Worker's own reload coordinator, no restart. Synthetic bytes only.
/// </summary>
public partial class RecognitionFailureTests
{
    [Fact]
    public async Task R2a_CameraTemplateJoinsAndLeavesTheGalleryWithoutARestart()
    {
        using var f = new Fixture();
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });

        var gallery = f.RealGallery(f.EnrollRoot);
        f.UseGallery(gallery);
        var loader = Reload(f);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(1, gallery.TemplateCount);

        // A camera event with its saved snapshot.
        string snapshots = Path.Combine(f.Root, "snapshots");
        Directory.CreateDirectory(snapshots);
        File.WriteAllBytes(Path.Combine(snapshots, "match_r2a.jpg"), new byte[] { 2, 2, 2 });
        int log = f.Db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = T0, PersonId = f.PersonId, CameraId = Camera, IsMatch = true, Decision = "Granted",
            SnapshotFile = "match_r2a.jpg"
        });

        var added = await new AddCameraTemplateCommandHandler(f.Db, new Rec1CameraTemplateTests.FakeEvaluator(), new RecognitionOptions())
            .Handle(new AddCameraTemplateCommand(FaceTemplateSourceKinds.AccessLog, log, f.PersonId, snapshots, f.EnrollRoot, false, "admin.one"), default);
        Assert.True(added.Added);
        Assert.True(File.Exists(Path.Combine(folder, added.FileName!)));   // in the person's existing folder
        Assert.Empty(Directory.GetFiles(folder, "*.part"));          // nothing half-written for the watcher to see

        loader.Request(T0.AddMinutes(1));                            // what the Enroll folder watcher does
        loader.Tick(T0.AddMinutes(1).AddSeconds(1), default);
        Assert.Equal(1, gallery.TemplateCount);                      // two-second settle delay
        loader.Tick(T0.AddMinutes(1).AddSeconds(2), default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(0, gallery.Health.RejectedInputs);              // the Worker accepts the file the dashboard wrote
        Assert.Equal(2, gallery.TemplateCount);
        Assert.Equal(2, f.Db.CountActiveEmbeddings());

        Assert.True(await new RemoveCameraTemplateCommandHandler(f.Db)
            .Handle(new RemoveCameraTemplateCommand(added.TemplateSourceId!.Value, f.EnrollRoot, "admin.one"), default));

        loader.Request(T0.AddMinutes(2));
        loader.Tick(T0.AddMinutes(2).AddSeconds(2), default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(1, gallery.TemplateCount);                      // dropped from the gallery
        Assert.Equal(1, f.Db.CountActiveEmbeddings());               // and its cached template row is gone
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);  // the photo template still matches

        // The gallery load never touched the origin record or the audit trail.
        var row = f.Db.GetFaceTemplateSourceById(added.TemplateSourceId.Value)!;
        Assert.True(row.IsRemoved);
        Assert.Contains(f.Db.GetRecentAuditEntries(50), a => a.Action == AuditActions.CameraTemplateAdded);
        Assert.Contains(f.Db.GetRecentAuditEntries(50), a => a.Action == AuditActions.CameraTemplateRemoved);
    }
}
