using System.Reflection;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Retention;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static Task<int> GroupIncident(IFaceDatabase db, int alert) => new CreateIncidentCommandHandler(db).Handle(
        new("Grouped observations", "Isolated investigation", IncidentWorkflow.UnknownPerson, IncidentWorkflow.High,
            "", "operator", "Operator", AlertId: alert), default);
    private static IncidentEvidenceFileStore IncidentFiles(Fixture f, string dbPath) => new(Options.Create(
        new DashboardSettings { DatabasePath = dbPath, SnapshotsPath = SnapshotDirectory(f) }));

    [Fact]
    public async Task P7_AllPagesAndNewGroupMembersReceiveIdempotentIncidentLinksAndHolds()
    {
        using var f = new Fixture(); SetSnapshotImage(f); string path = Path.Combine(f.Root, "p7-pages.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); var clock = new GroupingClock(T0);
        AttachGroupingDatabase(f, db, clock);
        await f.Process(1, T0, detector: SnapshotFaces(3)); await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(3));
        var original = db.GetRecentAccessLogs(100).OrderBy(r => r.Id).ToArray();
        int alert = Assert.Single(GroupingAlerts(db)).Id;
        for (int i = 3; i < 105; i++)
            await GroupingHandler(db, clock).Handle(GroupingUnknown() with { CameraRuntimeKey = "camera:1", SnapshotFile = $"unknown_page_{i}.jpg" }, default);
        Assert.Equal(105, db.GetObservationAlertGroup(alert)!.ObservationCount);
        int incident = await GroupIncident(db, alert);
        Assert.Equal(105, db.GetIncidentLinks(incident).Count(l => l.LinkType == IncidentLinkTypes.AccessLog));
        Assert.Contains(db.GetIncidentLinks(incident), l => l.ReferenceId == db.GetAlertById(alert)!.AccessLogId && l.LinkType == IncidentLinkTypes.AccessLog);
        Assert.Equal(210, db.GetActiveIncidentEvidenceHolds().Count()); // each crop plus its paired frame, including missing items
        Assert.Equal(incident, await GroupIncident(db, alert));
        var files = IncidentFiles(f, path);
        await new RefreshIncidentEvidenceCommandHandler(db, files).Handle(new(incident, "operator", "Operator"), default);
        var details = (await new GetIncidentDetailsQueryHandler(db, files).Handle(new(incident), default))!;
        Assert.Equal(6, details.Evidence.Count(e => e.Exists)); Assert.Equal(204, details.Evidence.Count(e => !e.Exists));
        for (int i = 0; i < 3; i++)
        {
            Assert.Contains(details.Evidence, e => e.FileName == original[i].SnapshotFile && e.SourceId == original[i].Id);
            var served = await RetrieveSnapshot(SnapshotDirectory(f), original[i].SnapshotFile!);
            Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, i, "Incident member crop");
        }
        // A late member joins the existing group and is protected immediately, before any UI refresh.
        var late = await GroupingHandler(db, clock).Handle(GroupingUnknown() with { CameraRuntimeKey = "camera:1", SnapshotFile = "unknown_late.jpg", ClipFile = "late.mp4" }, default);
        Assert.Equal(106, db.GetIncidentLinks(incident).Count(l => l.LinkType == IncidentLinkTypes.AccessLog));
        Assert.Equal(213, db.GetIncidentEvidence(incident).Count());
        Assert.Contains(db.GetActiveIncidentEvidenceHolds(), e => e.FileName == "late.mp4" && e.SourceId == late.Id);
        db.SaveObservationAlert(new Alert { AccessLogId = late.Id, AlertSource = Camera, TimestampUtc = late.TimestampUtc }, ObservationAlertPolicy.Unknown, clock, "camera:1");
        Assert.Equal(106, db.GetObservationAlertGroup(alert)!.ObservationCount); Assert.Equal(213, db.GetIncidentEvidence(incident).Count());
        Assert.Single(db.GetRecentNotifications(100));
        // Existing retention, isolated files only: held crops and context survive; unrelated old evidence is deleted.
        string unheld = Path.Combine(SnapshotDirectory(f), "unknown_unheld.jpg"); File.Copy(Path.Combine(SnapshotDirectory(f), original[0].SnapshotFile!), unheld);
        foreach (string file in Directory.GetFiles(SnapshotDirectory(f))) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-10));
        using var retention = new RetentionService(NullLogger<RetentionService>.Instance,
            Options.Create(new RecognitionSettings { DatabasePath = path }), Options.Create(new RetentionSettings { SnapshotRetentionDays = 1, ClipRetentionDays = 1 }), db);
        typeof(RetentionService).GetMethod("RunSweep", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(retention, null);
        Assert.False(File.Exists(unheld));
        foreach (var row in original)
        { Assert.True(File.Exists(Path.Combine(SnapshotDirectory(f), row.SnapshotFile!))); Assert.True(File.Exists(Path.Combine(SnapshotDirectory(f), UnknownEvidenceFiles.GetFullFrameFileName(row.SnapshotFile)!))); }
    }

    [Fact]
    public async Task P7_AdmissionRollbackAndRecoveryCannotLeaveAnUnheldGroupMember()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "p7-atomic.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); var clock = new GroupingClock(T0);
        var handler = GroupingHandler(db, clock); await handler.Handle(GroupingUnknown() with { SnapshotFile = "unknown_first.jpg" }, default);
        int alert = Assert.Single(GroupingAlerts(db)).Id; int incident = await GroupIncident(db, alert);
        RecoverySql(path, "CREATE TRIGGER FailHold BEFORE INSERT ON IncidentEvidence WHEN NEW.FileName='unknown_next.jpg' BEGIN SELECT RAISE(ABORT,'isolated hold failure'); END;");
        var next = await handler.Handle(GroupingUnknown() with { SnapshotFile = "unknown_next.jpg" }, default);
        Assert.NotNull(db.GetAccessLogById(next.Id)); // initial observation remains durable; P4.3 retries only admission
        Assert.Equal(1, db.GetObservationAlertGroup(alert)!.ObservationCount);
        Assert.DoesNotContain(db.GetIncidentLinks(incident), l => l.LinkType == IncidentLinkTypes.AccessLog && l.ReferenceId == next.Id);
        RecoverySql(path, "DROP TRIGGER FailHold;"); clock.Set(T0.AddSeconds(10));
        using var reopened = RecoveryDatabase(path); await RecoveryService(reopened, clock).ProcessPendingAsync(default);
        Assert.Equal(2, reopened.GetObservationAlertGroup(alert)!.ObservationCount);
        Assert.Contains(reopened.GetActiveIncidentEvidenceHolds(), e => e.SourceId == next.Id && e.FileName == "unknown_next.jpg");
        Assert.Single(reopened.GetRecentNotifications(100));
    }

    [Fact]
    public async Task P7_ConcurrentIncidentLinkAndAdmissionAcrossSqliteInstancesLoseNoMembers()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "p7-concurrent.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); var clock = new GroupingClock(T0);
        await GroupingHandler(db, clock).Handle(GroupingUnknown() with { SnapshotFile = "unknown_first.jpg" }, default);
        int alert = Assert.Single(GroupingAlerts(db)).Id;
        using var other = RecoveryDatabase(path);
        var incidentTask = Task.Run(() => GroupIncident(other, alert));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            using var instance = RecoveryDatabase(path);
            await GroupingHandler(instance, clock).Handle(GroupingUnknown() with { SnapshotFile = $"unknown_concurrent_{i}.jpg" }, default);
        })));
        int incident = await incidentTask;
        Assert.Equal(9, db.GetObservationAlertGroup(alert)!.ObservationCount);
        Assert.Equal(9, db.GetIncidentLinks(incident).Count(l => l.LinkType == IncidentLinkTypes.AccessLog));
        Assert.Equal(18, db.GetIncidentEvidence(incident).Count()); Assert.Single(db.GetRecentNotifications(100));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P7_ReviewHoldsStayUnverifiedAndReleasedOrClosedCasesAreNotReheld(bool sqlite)
    {
        using var f = new Fixture(); using var disk = sqlite ? RecoveryDatabase(Path.Combine(f.Root, "p7-review.db")) : null;
        IFaceDatabase db = disk ?? (IFaceDatabase)f.Db; SeedGroupingCamera(db, "P7 review"); var clock = new GroupingClock(T0);
        const string file = "review_cam_20261026_100000_123_coverage-review-50-60_1234567890abcdef1234567890abcdef.jpg";
        var row = await GroupingHandler(db, clock).Handle(GroupingUnknown("P7 review", IdentityReview.CoverageIncomplete) with { SnapshotFile = file }, default);
        int alert = GroupingAlerts(db).Single(a => a.AlertSource == "P7 review").Id; int incident = await GroupIncident(db, alert);
        var hold = Assert.Single(db.GetIncidentEvidence(incident)); Assert.Equal(file, hold.FileName); Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.Equal("Review", row.Decision);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new ReleaseIncidentEvidenceCommandHandler(db).Handle(new(incident, hold.Id, "Release evidence", "viewer", "Viewer"), default));
        await new ReleaseIncidentEvidenceCommandHandler(db).Handle(new(incident, hold.Id, "Investigation complete", "admin", "Admin"), default);
        await GroupIncident(db, alert); Assert.Equal("Released", db.GetIncidentEvidenceById(hold.Id)!.Status);
        var closed = db.GetIncidentById(incident)!; closed.Status = IncidentWorkflow.Closed; db.SaveIncident(closed);
        await GroupingHandler(db, clock).Handle(GroupingUnknown("P7 review", IdentityReview.CoverageIncomplete) with { SnapshotFile = file.Replace("50-60", "70-80") }, default);
        Assert.Single(db.GetIncidentEvidence(incident)); Assert.Single(db.GetIncidentLinks(incident), l => l.LinkType == IncidentLinkTypes.AccessLog);
    }
    [Fact]
    public async Task P7_LegacyGroupDiscoveryIncludesEveryPageAndAssociationFailureRollsBack()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "p7-legacy.db");
        using var db = RecoveryDatabase(path); SeedGroupingCamera(db, Camera); var clock = new GroupingClock(T0);
        for (int i = 0; i < 102; i++) await GroupingHandler(db, clock).Handle(GroupingUnknown() with { SnapshotFile = $"unknown_legacy_{i}.jpg" }, default);
        int alert = Assert.Single(GroupingAlerts(db)).Id;
        RecoverySql(path, "CREATE TRIGGER FailLinkHold BEFORE INSERT ON IncidentEvidence BEGIN SELECT RAISE(ABORT,'isolated hold failure'); END;");
        await Assert.ThrowsAnyAsync<Exception>(() => GroupIncident(db, alert));
        Assert.Null(db.GetIncidentByLink(IncidentLinkTypes.Alert, alert, "")); Assert.Empty(db.GetActiveIncidentEvidenceHolds());
        RecoverySql(path, "DROP TRIGGER FailLinkHold;"); int incident = await GroupIncident(db, alert);
        // Simulate a pre-P7 case with only its representative link and no holds.
        RecoverySql(path, $"DELETE FROM IncidentEvidence WHERE IncidentId={incident}; DELETE FROM IncidentLinks WHERE IncidentId={incident} AND LinkType='AccessLog' AND ReferenceId<>(SELECT AccessLogId FROM Alerts WHERE Id={alert});");
        int count = await new PreserveIncidentEvidenceCommandHandler(db, IncidentFiles(f, path)).Handle(new(incident, "Legacy evidence reconciliation", "operator", "Operator"), default);
        Assert.Equal(204, count); Assert.Equal(204, db.GetActiveIncidentEvidenceHolds().Count());
        Assert.All(db.GetIncidentEvidence(incident), e => Assert.Equal("Pending", e.Status));
        await GroupIncident(db, alert); Assert.Equal(102, db.GetIncidentLinks(incident).Count(l => l.LinkType == "AccessLog"));
        Assert.Equal(204, db.GetIncidentEvidence(incident).Count());
    }

}
