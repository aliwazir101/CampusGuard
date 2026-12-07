using System.Reflection;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R2a: a camera template reaches, and leaves, the Worker's gallery
/// through the Enroll folder alone - the real OpenCvFaceGallery and the
/// Worker's own reload coordinator, no restart. Synthetic bytes only.
/// R2a.1: each completed load records what it scanned and kept, and the
/// dashboard screens only while that record matches the folder and cache.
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
        Assert.Equal(GalleryScreeningData.NoCompletedLoad, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(1, gallery.TemplateCount);
        Assert.True(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);   // R2a.1: the load recorded itself

        // A camera event with its saved snapshot.
        string snapshots = Path.Combine(f.Root, "snapshots");
        Directory.CreateDirectory(snapshots);
        File.WriteAllBytes(Path.Combine(snapshots, "match_r2a.jpg"), new byte[] { 2, 2, 2 });
        int log = f.Db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = T0, PersonId = f.PersonId, CameraId = Camera, IsMatch = true, Decision = "Granted",
            SnapshotFile = "match_r2a.jpg"
        });
        File.WriteAllBytes(Path.Combine(snapshots, "match_r2a_next.jpg"), new byte[] { 3, 3, 3 });
        int next = f.Db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = T0, PersonId = f.PersonId, CameraId = Camera, IsMatch = true, Decision = "Granted",
            SnapshotFile = "match_r2a_next.jpg"
        });

        var evaluator = new Rec1CameraTemplateTests.FakeEvaluator();
        var added = await new AddCameraTemplateCommandHandler(f.Db, evaluator, new RecognitionOptions())
            .Handle(new AddCameraTemplateCommand(FaceTemplateSourceKinds.AccessLog, log, f.PersonId, snapshots, f.EnrollRoot, false, "admin.one"), default);
        Assert.True(added.Added);
        Assert.True(File.Exists(Path.Combine(folder, added.FileName!)));   // in the person's existing folder
        Assert.Empty(Directory.GetFiles(folder, "*.part"));          // nothing half-written for the watcher to see

        // R2a.1: the new template is not screened in yet, so a second add waits for the load.
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);
        var waiting = await new AddCameraTemplateCommandHandler(f.Db, evaluator, new RecognitionOptions())
            .Handle(new AddCameraTemplateCommand(FaceTemplateSourceKinds.AccessLog, next, f.PersonId, snapshots, f.EnrollRoot, false, "admin.one"), default);
        Assert.False(waiting.Added);
        Assert.Equal(CameraTemplateCodes.GalleryUpdating, waiting.Assessment.Code);
        Assert.Equal(1, evaluator.Calls);

        loader.Request(T0.AddMinutes(1));                            // what the Enroll folder watcher does
        loader.Tick(T0.AddMinutes(1).AddSeconds(1), default);
        Assert.Equal(1, gallery.TemplateCount);                      // two-second settle delay
        loader.Tick(T0.AddMinutes(1).AddSeconds(2), default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(0, gallery.Health.RejectedInputs);              // the Worker accepts the file the dashboard wrote
        Assert.Equal(2, gallery.TemplateCount);
        Assert.Equal(2, f.Db.CountActiveEmbeddings());
        var current = GalleryScreeningData.Read(f.Db, f.EnrollRoot);
        Assert.True(current.IsCurrent);                              // and the next add may be screened
        Assert.Equal(2, current.Templates.Count);
        Assert.Equal(2, current.LastScan!.FileCount);
        Assert.Equal(2, current.LastScan.TemplateCount);

        Assert.True(await new RemoveCameraTemplateCommandHandler(f.Db)
            .Handle(new RemoveCameraTemplateCommand(added.TemplateSourceId!.Value, f.EnrollRoot, "admin.one"), default));
        Assert.False(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);

        loader.Request(T0.AddMinutes(2));
        loader.Tick(T0.AddMinutes(2).AddSeconds(2), default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(1, gallery.TemplateCount);                      // dropped from the gallery
        Assert.Equal(1, f.Db.CountActiveEmbeddings());               // and its cached template row is gone
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);  // the photo template still matches
        Assert.True(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);

        // The gallery load never touched the origin record or the audit trail.
        var row = f.Db.GetFaceTemplateSourceById(added.TemplateSourceId.Value)!;
        Assert.True(row.IsRemoved);
        Assert.Contains(f.Db.GetRecentAuditEntries(50), a => a.Action == AuditActions.CameraTemplateAdded);
        Assert.Contains(f.Db.GetRecentAuditEntries(50), a => a.Action == AuditActions.CameraTemplateRemoved);
    }

    [Fact]
    public void R2a1_APhotoTheGalleryRejected_DoesNotBlock_ButAnUnreadOneDoes()
    {
        using var f = new Fixture();
        string own = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(own);
        File.WriteAllBytes(Path.Combine(own, "good.jpg"), new byte[] { 1 });
        var gallery = f.RealGallery(f.EnrollRoot);
        gallery.Load();
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);

        // A second person whose only photo shows the first person's face: the
        // load's screening rejects it, so it never gets a cached template.
        int twin = f.Db.SavePerson(new Person { Name = "R2a1 Twin", RegistrationNo = "R2A1-TWIN", Status = "Active" });
        string twinFolder = Path.Combine(f.EnrollRoot, EnrollmentFolderIdentity.Build(twin, "R2a1 Twin", PersonCategory.Normal));
        Directory.CreateDirectory(twinFolder);
        File.WriteAllBytes(Path.Combine(twinFolder, "same-face.jpg"), new byte[] { 4 });
        Assert.False(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);

        gallery.Load();
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
        Assert.Equal(1, f.Db.CountActiveEmbeddings());
        var data = GalleryScreeningData.Read(f.Db, f.EnrollRoot);
        Assert.True(data.IsCurrent);                                 // listed as scanned, no row: still current
        Assert.Equal(2, data.LastScan!.FileCount);
        Assert.Equal(1, data.LastScan.TemplateCount);

        // A photo the load could not read stays "not current" until a load reads it.
        string locked = Path.Combine(own, "locked.jpg");
        File.WriteAllBytes(locked, new byte[] { 1, 1 });
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            gallery.Load();
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);
        gallery.Load();
        Assert.True(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);
    }

    [Fact]
    public void R2a1_APhotoThatFailsToReadWhileEmbedding_IsNeverCountedAsScreened()
    {
        using var f = new Fixture();
        string own = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(own);
        File.WriteAllBytes(Path.Combine(own, "good.jpg"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(own, "busy.jpg"), new byte[] { 9 });   // hashed, then locked at detection

        var gallery = new OpenCvFaceGallery(NullLogger<OpenCvFaceGallery>.Instance, new R2a1BusyDetector(), f.Aligner, f.Embedder,
            f.Db, Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        gallery.Load();

        Assert.Equal(1, gallery.TemplateCount);
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);
    }

    private sealed class R2a1BusyDetector : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] bytes) => bytes is [9]
            ? throw new IOException("sharing violation", unchecked((int)0x80070020))
            : new Detector().Detect(bytes);
    }

    [Fact]
    public void R2a1_AStateThatCannotBeSaved_NeverStopsRecognition_AndKeepsAddsRefused()
    {
        using var f = new Fixture();
        string own = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(own);
        File.WriteAllBytes(Path.Combine(own, "good.jpg"), new byte[] { 1 });

        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var fault = (FaultDatabase)(object)db;
        fault.Inner = f.Db;
        fault.FailMethod = nameof(IFaceDatabase.SaveGalleryScanState);

        var gallery = f.RealGallery(f.EnrollRoot, db);
        gallery.Load();
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);     // recognition does not depend on it
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
        Assert.Equal(GalleryScreeningData.NoCompletedLoad, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);

        fault.FailMethod = null;
        gallery.Load();
        Assert.True(GalleryScreeningData.Read(f.Db, f.EnrollRoot).IsCurrent);

        // A failed write after a change leaves the older record, which no longer matches.
        File.WriteAllBytes(Path.Combine(own, "second.jpg"), new byte[] { 1, 2 });
        fault.FailMethod = nameof(IFaceDatabase.SaveGalleryScanState);
        gallery.Load();
        Assert.Equal(2, gallery.TemplateCount);
        Assert.Equal(GalleryScreeningData.Changed, GalleryScreeningData.Read(f.Db, f.EnrollRoot).Reason);
    }
}
