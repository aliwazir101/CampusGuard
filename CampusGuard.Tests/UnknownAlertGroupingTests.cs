using System.Text.Json;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    // Accepted P4/P4.1 production fixture: actual worker, stabilizer, handler,
    // JPEG writes and SQLite. No worker host, real devices or outbound transport.
    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(1, 30)]
    public async Task P42_UnknownObservationsKeepCropsButShareOperatorAlert(int faces, int appearances)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance,
            Path.Combine(f.Root, "p42-grouping.db"));
        SeedGroupingCamera(db, Camera);
        var mediator = AttachGroupingDatabase(f, db);
        for (int i = 0; i < appearances; i++)
        {
            // Missing detections long enough to expire tracks; every reacquisition
            // still earns valid dwell. These are observations, not unique people.
            var start = T0.AddSeconds(i * 2);
            await f.Process(i * 2 + 1, start, detector: SnapshotFaces(faces));
            await f.Process(i * 2 + 2, start.AddMilliseconds(300), detector: SnapshotFaces(faces));
        }
        int expected = faces * appearances;
        var rows = db.GetRecentAccessLogs(1000).Where(r => r.CameraId == Camera).OrderBy(r => r.Id).ToArray();
        Assert.Equal(expected, mediator.Commands.Count);
        Assert.Equal(expected, rows.Length);
        var queue = await new GetUnknownReviewQueueQueryHandler(db).Handle(new(), default);
        Assert.Equal(expected, queue.Count(r => r.CameraId == Camera));
        Assert.Equal(expected, rows.Select(r => r.SnapshotFile).Distinct().Count());
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            Assert.False(row.IsMatch); Assert.Null(row.PersonId);
            Assert.Equal(EventClassification.Observation, row.EventClassification);
            Assert.Equal(VerificationLevel.Unverified, row.VerificationLevel);
            Assert.Equal("Reject", row.Decision);
            var review = Assert.Single(queue, r => r.Id == row.UnknownPersonId);
            Assert.Equal(row.SnapshotFile, review.SnapshotFile);
            AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), row.SnapshotFile!)),
                i % faces, "Grouping must preserve every actual face crop");
        }
        var alerts = db.GetRecentAlerts(1000).Where(a => a.AlertSource == Camera).ToArray();
        var notifications = db.GetRecentNotifications(1000).Where(n => n.RuleKey == "RestrictedAreaViolation").ToArray();
        File.WriteAllText(Path.Combine(f.Root, "p42-counts.json"), JsonSerializer.Serialize(new {
            Faces = faces, Appearances = appearances, Observations = rows.Length,
            ReviewRecords = queue.Count, Alerts = alerts.Length, Notifications = notifications.Length }));
        Assert.Single(alerts);
        Assert.Single(notifications);
    }

    private static void SeedGroupingCamera(IFaceDatabase db, string name)
    {
        int area = db.SaveRestrictedArea(new RestrictedArea { Name = "P42 isolated area", Enabled = true });
        db.SaveCamera(new CameraDevice { Name = name, Enabled = true, Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.RestrictedArea, RestrictedAreaId = area });
    }

    private static RecordingMediator AttachGroupingDatabase(Fixture f, IFaceDatabase db, TimeProvider? clock = null)
    {
        var mediator = new RecordingMediator(new RecordAccessEventCommandHandler(db, new MockHardwareRegistry(),
            NullLogger<RecordAccessEventCommandHandler>.Instance, clock ?? new GroupingClock(T0)));
        typeof(CameraWorker).GetField("_database", SnapshotPrivate)!.SetValue(f.Worker, db);
        typeof(CameraWorker).GetField("_mediator", SnapshotPrivate)!.SetValue(f.Worker, mediator);
        return mediator;
    }
}
