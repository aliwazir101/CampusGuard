using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Application.Visitors.Commands;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public class VisitorGateBridgeTests
{
    private const string Gate = "Main Reception Gate";
    private const string Controller = "VisitorDoor_Main";

    private sealed class RealDoor : IDoorControllerAdapter
    {
        public string DeviceId => Controller;
        public string DeviceName => Controller;
        public bool IsConnected { get; set; } = true;
        public bool IsSimulated => false;
        public int OpenCount { get; private set; }
        public Task<DeviceStatus> GetStatusAsync() =>
            Task.FromResult(IsConnected ? DeviceStatus.Online : DeviceStatus.Offline);
        public Task<bool> OpenDoorAsync() { OpenCount++; return Task.FromResult(true); }
        public Task<bool> CloseDoorAsync() => Task.FromResult(true);
    }

    private static RegisterVisitorCommand Request(string cnic, int hostPersonId = 2) => new(
        Name: "Gate Visitor",
        Cnic: cnic,
        Phone: "03001234567",
        Organization: "Test Org",
        Purpose: "Meeting",
        HostPersonId: hostPersonId,
        HostDepartment: "CS",
        Destination: "Reception",
        AllowedArea: "Reception",
        Gate: Gate,
        ValidHours: 4,
        PassType: "Barcode",
        RequestedPassCode: null,
        CheckInNow: false,
        ExpectedAtLocal: DateTime.Now.AddMinutes(5),
        PerformedBy: "operator");

    private static async Task<(MockFaceDatabase Db, ProcessVisitorPassScanCommandHandler Scan, RealDoor Door, VisitorDto Approved)>
        Setup(string cnic, bool mapped = true, bool faceRequired = false, bool simulatedDoor = false)
    {
        var db = new MockFaceDatabase();
        var registry = new MockHardwareRegistry();
        var realDoor = new RealDoor();

        if (faceRequired)
        {
            db.SaveCamera(new CameraDevice
            {
                Name = "VisitorFaceCamera",
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.AccessVerification,
                AssociatedAccessPointId = Gate,
                DoorControllerId = Controller
            });
        }
        else if (mapped)
        {
            db.SaveCamera(new CameraDevice
            {
                Name = Gate,
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.Observation,
                DoorControllerId = Controller
            });
        }

        if (simulatedDoor)
            registry.RegisterAdapter(new MockDoorControllerAdapter(Controller, "Mock Visitor Door"));
        else
            registry.RegisterAdapter(realDoor);

        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request(cnic), default);
        var approved = await new ApproveVisitorCommandHandler(db).Handle(
            new ApproveVisitorCommand(pending.Id, PerformedBy: "admin"), default);
        var scan = new ProcessVisitorPassScanCommandHandler(
            db, registry, NullLogger<ProcessVisitorPassScanCommandHandler>.Instance);
        return (db, scan, realDoor, approved);
    }

    [Fact]
    public async Task Valid_entry_creates_formal_access_and_opens_once()
    {
        var (db, scan, door, approved) = await Setup("P11-ENTRY");
        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reception", "entry-event-1"), default);

        Assert.True(result.Success);
        Assert.Equal(1, door.OpenCount);
        Assert.NotNull(result.AccessLogId);
        var access = db.GetAccessLogById(result.AccessLogId!.Value)!;
        var correlation = db.GetAccessCorrelation(access.Id)!;
        Assert.Equal(EventClassification.Access, access.EventClassification);
        Assert.Equal("Grant", access.Decision);
        Assert.Equal(VerificationLevel.Verified, access.VerificationLevel);
        Assert.Equal("Visitor", access.Category);
        Assert.Null(access.PersonId);
        Assert.Equal(approved.Id, correlation.VisitorId);
        Assert.Equal(DoorCommandState.Succeeded, correlation.DoorCommandState);
        Assert.Equal(VisitorWorkflow.CheckedIn, db.GetVisitorById(approved.Id)!.Status);
    }

    [Fact]
    public async Task Replayed_source_event_reuses_access_and_never_opens_twice()
    {
        var (db, scan, door, approved) = await Setup("P11-REPLAY");
        var first = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "same-source"), default);
        var second = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "same-source"), default);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(first.AccessLogId, second.AccessLogId);
        Assert.Equal(1, door.OpenCount);
        Assert.Single(
            db.GetRecentAccessLogs(100, includeSimulated: true),
            x => x.Id == first.AccessLogId);
    }

    [Fact]
    public async Task Missing_controller_denies_without_changing_visit()
    {
        var (db, scan, door, approved) = await Setup("P11-NOMAP", mapped: false);
        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "no-map"), default);

        Assert.False(result.Success);
        Assert.Equal(0, door.OpenCount);
        var visitor = db.GetVisitorById(approved.Id)!;
        Assert.Equal(VisitorWorkflow.Expected, visitor.Status);
        Assert.Equal(VisitorWorkflow.PassIssued, visitor.PassStatus);
    }

    [Fact]
    public async Task Simulated_controller_is_fail_closed()
    {
        var (db, scan, door, approved) = await Setup(
            "P11-MOCK", mapped: true, simulatedDoor: true);
        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "mock-door"), default);

        Assert.False(result.Success);
        Assert.Equal(0, door.OpenCount);
        Assert.Equal(VisitorWorkflow.Expected, db.GetVisitorById(approved.Id)!.Status);
    }

    [Fact]
    public async Task Face_required_gate_denies_until_visitor_biometric_mapping_exists()
    {
        var (db, scan, door, approved) = await Setup(
            "P11-FACE", mapped: false, faceRequired: true);
        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "face-required"), default);

        Assert.False(result.Success);
        Assert.Contains("face", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, door.OpenCount);
        Assert.Equal(VisitorWorkflow.Expected, db.GetVisitorById(approved.Id)!.Status);
    }

    [Fact]
    public async Task Exit_is_formal_and_allows_safe_egress()
    {
        var (db, scan, door, approved) = await Setup("P11-EXIT");
        var entry = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "exit-entry"), default);
        var exit = await scan.Handle(new(
            approved.PassCode, Gate, "Exit", "reader", "exit-exit"), default);

        Assert.True(entry.Success);
        Assert.True(exit.Success);
        Assert.Equal(2, door.OpenCount);
        Assert.Equal("Exit", db.GetAccessLogById(exit.AccessLogId!.Value)!.Direction);
        Assert.Equal(VisitorWorkflow.CheckedOut, db.GetVisitorById(approved.Id)!.Status);
    }

    [Fact]
    public async Task Enabled_profiles_default_deny_unassigned_visitor()
    {
        var (db, scan, door, approved) = await Setup("P11-PROFILE");
        db.SaveAccessProfileBundle(
            new AccessProfile
            {
                Name = "Other visitor only",
                Enabled = true,
                SubjectType = AccessProfileSubjectType.Visitor,
                SubjectId = approved.Id + 100,
                Priority = 1
            },
            new[] { new AccessProfileTarget { TargetType = AccessProfileTargetType.AccessPoint, TargetKey = Gate } },
            Array.Empty<AccessScheduleWindow>(),
            Array.Empty<AccessBlackoutDate>());

        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "reader", "profile-denied"), default);

        Assert.False(result.Success);
        Assert.Equal(0, door.OpenCount);
        Assert.Equal(VisitorWorkflow.Expected, db.GetVisitorById(approved.Id)!.Status);
    }


    [Fact]
    public async Task Simulated_scan_never_mutates_official_visit_or_creates_access()
    {
        var (db, scan, door, approved) = await Setup("P11-SIMULATED");
        var result = await scan.Handle(new(
            approved.PassCode, Gate, "Entry", "testing", "simulated-event", IsSimulated: true), default);

        Assert.False(result.Success);
        Assert.Equal(0, door.OpenCount);
        Assert.Null(result.AccessLogId);
        var visitor = db.GetVisitorById(approved.Id)!;
        Assert.Equal(VisitorWorkflow.Expected, visitor.Status);
        Assert.Equal(VisitorWorkflow.PassIssued, visitor.PassStatus);
        Assert.DoesNotContain(db.GetRecentAccessLogs(100, includeSimulated: true),
            x => string.Equals(x.Category, "Visitor", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sqlite_entry_commits_visitor_access_and_one_shot_door_claim()
    {
        string path = Path.Combine(Path.GetTempPath(), $"campusguard-p11a-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
            db.SaveCamera(new CameraDevice
            {
                Name = Gate,
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.Observation,
                DoorControllerId = Controller
            });
            var registry = new MockHardwareRegistry();
            var door = new RealDoor();
            registry.RegisterAdapter(door);

            int hostId = db.SavePerson(new Person
            {
                RegistrationNo = "HOST-P11-SQLITE",
                Name = "SQLite Host Employee",
                PersonType = "Employee",
                CampusId = 1,
                DepartmentId = 1,
                Status = "Active",
                ValidFrom = DateTime.UtcNow.AddDays(-1),
                ValidTo = DateTime.UtcNow.AddYears(1),
                CreatedUtc = DateTime.UtcNow
            });
            Assert.True(hostId > 0);

            var pending = await new RegisterVisitorCommandHandler(db).Handle(
                Request("P11-SQLITE", hostId), default);
            var approved = await new ApproveVisitorCommandHandler(db).Handle(
                new ApproveVisitorCommand(pending.Id, PerformedBy: "admin"), default);
            var scan = new ProcessVisitorPassScanCommandHandler(
                db, registry, NullLogger<ProcessVisitorPassScanCommandHandler>.Instance);

            var first = await scan.Handle(new(
                approved.PassCode, Gate, "Entry", "reader", "sqlite-source"), default);
            var replay = await scan.Handle(new(
                approved.PassCode, Gate, "Entry", "reader", "sqlite-source"), default);

            Assert.True(first.Success);
            Assert.True(replay.Success);
            Assert.Equal(first.AccessLogId, replay.AccessLogId);
            Assert.Equal(1, door.OpenCount);
            var access = db.GetAccessLogById(first.AccessLogId!.Value)!;
            var correlation = db.GetAccessCorrelation(access.Id)!;
            Assert.Equal(EventClassification.Access, access.EventClassification);
            Assert.Equal("Visitor", access.Category);
            Assert.Equal(approved.Id, correlation.VisitorId);
            Assert.Equal(DoorCommandState.Succeeded, correlation.DoorCommandState);
            Assert.Equal(VisitorWorkflow.CheckedIn, db.GetVisitorById(approved.Id)!.Status);
        }
        finally
        {
            try { File.Delete(path); } catch { }
            try { File.Delete(path + "-wal"); } catch { }
            try { File.Delete(path + "-shm"); } catch { }
        }
    }

    [Fact]
    public void Database_claim_accepts_valid_visitor_and_rejects_stale_version()
    {
        var db = new MockFaceDatabase();
        var visitor = new Visitor
        {
            PassId = "VIS-CLAIM",
            PassCode = "VP-CLAIM",
            Name = "Claim Visitor",
            Cnic = "P11-CLAIM",
            Gate = Gate,
            ApprovalStatus = VisitorWorkflow.ApprovalApproved,
            PassStatus = VisitorWorkflow.PassActive,
            Status = VisitorWorkflow.CheckedIn,
            ValidUntilUtc = DateTime.UtcNow.AddHours(1)
        };
        int visitorId = db.SaveVisitor(visitor);
        var stored = db.GetVisitorById(visitorId)!;
        var log = new AccessLog
        {
            TimestampUtc = DateTime.UtcNow,
            CameraId = Gate,
            Direction = "Entry",
            IsMatch = true,
            Decision = "Grant",
            Category = "Visitor",
            EventClassification = EventClassification.Access,
            VerificationLevel = VerificationLevel.Verified
        };
        var saved = db.SaveVisitorAccessTransition(stored, log, new AccessCorrelation
        {
            ReplayKey = "visitor-claim",
            CredentialReference = "visitor-ref",
            VisitorId = visitorId,
            AccessPointId = Gate,
            State = AccessCorrelationState.NotRequired,
            StartedUtc = DateTime.UtcNow,
            CompletedUtc = DateTime.UtcNow,
            Version = 2
        });

        Assert.False(db.TryClaimDoorCommand(
            saved.AccessLogId, 1, Controller, "stale", DateTime.UtcNow));
        Assert.True(db.TryClaimDoorCommand(
            saved.AccessLogId, 2, Controller, "current", DateTime.UtcNow));
    }
}
