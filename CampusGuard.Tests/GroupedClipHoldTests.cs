using System.Reflection;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Retention;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Fact]
    public async Task P7_ReferencedClipHoldProtectsRealFileUntilExplicitAuthorizedRelease()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "p7-clip.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera);
        await GroupingHandler(db, new GroupingClock(T0)).Handle(GroupingUnknown() with { ClipFile = "held.mp4" }, default);
        int incident = await GroupIncident(db, Assert.Single(GroupingAlerts(db)).Id);
        var hold = Assert.Single(db.GetActiveIncidentEvidenceHolds()); Assert.Equal("held.mp4", hold.FileName);
        Assert.False(IncidentFiles(f, path).Inspect(hold.StorageArea, hold.FileName).Exists);
        string clips = Path.Combine(f.Root, "clips"); Directory.CreateDirectory(clips);
        string held = Path.Combine(clips, "held.mp4"), unheld = Path.Combine(clips, "unheld.mp4");
        // Real file IO, not a video-codec test: storage and retention operate on references/bytes.
        byte[] content = { 0, 0, 0, 16, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0 };
        File.WriteAllBytes(held, content); File.WriteAllBytes(unheld, content);
        File.SetLastWriteTimeUtc(held, DateTime.UtcNow.AddDays(-10)); File.SetLastWriteTimeUtc(unheld, DateTime.UtcNow.AddDays(-10));
        await new RefreshIncidentEvidenceCommandHandler(db, IncidentFiles(f, path)).Handle(new(incident, "operator", "Operator"), default);
        Assert.Equal("Held", db.GetIncidentEvidenceById(hold.Id)!.Status);
        using var retention = new RetentionService(NullLogger<RetentionService>.Instance,
            Options.Create(new RecognitionSettings { DatabasePath = path }), Options.Create(new RetentionSettings { ClipRetentionDays = 1 }), db);
        void Sweep() => typeof(RetentionService).GetMethod("RunSweep", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(retention, null);
        Sweep(); Assert.Equal(content, File.ReadAllBytes(held)); Assert.False(File.Exists(unheld));
        await new ReleaseIncidentEvidenceCommandHandler(db).Handle(new(incident, hold.Id, "Investigation completed", "admin", "Admin"), default);
        Sweep(); Assert.False(File.Exists(held));
    }
}
