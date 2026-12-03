using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

public class IncidentEvidenceTests
{
    private sealed class Files : IIncidentEvidenceFileStore
    {
        public bool Exists { get; set; } = true;
        public IncidentEvidenceFileInspection Inspect(string storageArea, string fileName, bool includeHash = true) =>
            Exists ? new(true, 1234, new string('a', 64), DateTime.UtcNow) : new(false, 0, "", null);
    }

    [Fact]
    public async Task PreserveLinkedEvidence_CreatesHeldSnapshot()
    {
        var db = new MockFaceDatabase();
        int logId = db.SaveAccessLog(new AccessLog { SnapshotFile = "match_Cam_20260719_120000_Test.jpg", CameraId = "Cam" });
        int incidentId = db.SaveIncident(new Incident { IncidentNumber = "INC-E1", Title = "Case", Category = IncidentWorkflow.Other, Severity = IncidentWorkflow.High, Status = IncidentWorkflow.New });
        db.SaveIncidentLink(new IncidentLink { IncidentId = incidentId, LinkType = IncidentLinkTypes.AccessLog, ReferenceId = logId });

        int count = await new PreserveIncidentEvidenceCommandHandler(db, new Files()).Handle(
            new PreserveIncidentEvidenceCommand(incidentId, "Preserve for investigation", "operator", "Operator"), CancellationToken.None);

        Assert.Equal(1, count);
        var evidence = Assert.Single(db.GetIncidentEvidence(incidentId));
        Assert.Equal(IncidentEvidenceStatuses.Held, evidence.Status);
        Assert.Equal(64, evidence.Sha256.Length);
    }

    [Fact]
    public async Task MissingClip_IsReservedAsPendingHold()
    {
        var db = new MockFaceDatabase();
        int logId = db.SaveAccessLog(new AccessLog { ClipFile = "Cam_20260719_blacklist.mp4", CameraId = "Cam" });
        int incidentId = db.SaveIncident(new Incident { IncidentNumber = "INC-E2", Title = "Case", Category = IncidentWorkflow.Other, Severity = IncidentWorkflow.High, Status = IncidentWorkflow.New });
        db.SaveIncidentLink(new IncidentLink { IncidentId = incidentId, LinkType = IncidentLinkTypes.AccessLog, ReferenceId = logId });

        await new PreserveIncidentEvidenceCommandHandler(db, new Files { Exists = false }).Handle(
            new PreserveIncidentEvidenceCommand(incidentId, "Wait for clip assembly", "operator", "Operator"), CancellationToken.None);

        Assert.Equal(IncidentEvidenceStatuses.Pending, Assert.Single(db.GetIncidentEvidence(incidentId)).Status);
        Assert.Single(db.GetActiveIncidentEvidenceHolds());
    }

    [Fact]
    public async Task Viewer_CannotApplyHold()
    {
        var db = new MockFaceDatabase();
        int id = db.SaveIncident(new Incident { IncidentNumber = "INC-E3", Title = "Case", Category = IncidentWorkflow.Other, Severity = IncidentWorkflow.High, Status = IncidentWorkflow.New });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new PreserveIncidentEvidenceCommandHandler(db, new Files()).Handle(
                new PreserveIncidentEvidenceCommand(id, "Preserve evidence", "viewer", "Viewer"), CancellationToken.None));
    }

    [Fact]
    public async Task OnlyAdmin_CanReleaseHold()
    {
        var db = new MockFaceDatabase();
        int incidentId = db.SaveIncident(new Incident { IncidentNumber = "INC-E4", Title = "Case", Category = IncidentWorkflow.Other, Severity = IncidentWorkflow.High, Status = IncidentWorkflow.New });
        int evidenceId = db.SaveIncidentEvidence(new IncidentEvidence { IncidentId = incidentId, EvidenceType = "Snapshot", StorageArea = "Snapshots", FileName = "match_Cam_1_Test.jpg", Status = "Held", HeldBy = "operator", HoldReason = "Investigation", HeldUtc = DateTime.UtcNow });
        var handler = new ReleaseIncidentEvidenceCommandHandler(db);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(
            new ReleaseIncidentEvidenceCommand(incidentId, evidenceId, "Case complete", "operator", "Operator"), CancellationToken.None));

        Assert.True(await handler.Handle(
            new ReleaseIncidentEvidenceCommand(incidentId, evidenceId, "Retention no longer required", "admin", "Admin"), CancellationToken.None));
        Assert.Equal(IncidentEvidenceStatuses.Released, db.GetIncidentEvidenceById(evidenceId)!.Status);
    }

    [Theory]
    [InlineData("Snapshots", "../secret.jpg", false)]
    [InlineData("Snapshots", "match_Cam_1_Test.jpg", true)]
    [InlineData("Clips", "Cam_1_event.mp4", true)]
    [InlineData("Plates", "plate_Cam_1_ABC.jpg", true)]
    public void EvidenceFilePolicy_BlocksTraversal(string area, string file, bool expected) =>
        Assert.Equal(expected, IncidentEvidencePolicy.IsSafeFile(area, file));
}
